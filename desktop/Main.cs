using System;
using System.Drawing;
using System.Windows.Forms;
using System.Media;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rotor
{
public class MainWindow : Form
{
    readonly Color Ink = Color.FromArgb(23, 38, 52), Teal = Color.FromArgb(0, 116, 104),
                   Blue = Color.FromArgb(48, 83, 164), Muted = Color.FromArgb(91, 106, 119),
                   Quiet = Color.FromArgb(235, 240, 244);
    readonly Roll roll = new Roll();
    readonly List<Score> history = new List<Score>();
    readonly Panel top = new Panel(), home = new Panel(), audition = new Panel(), side = new Panel(),
                   editor = new Panel(), bottom = new Panel(), footer = new Panel();
    readonly List<Control> needsDevice = new List<Control>();
    readonly ComboBox ports = new ComboBox();
    readonly TrackBar volume = new TrackBar();
    readonly TextBox notation = new TextBox();
    readonly Timer timer = new Timer();
    NumericUpDown bpm, root, minutes, velocity, length, start, pitch;
    readonly ProgressBar progress = new ProgressBar();
    Label info, status, detail, hint, notice, level, project, elapsed, editorProject, editorInfo, editorStatus;
    Button connect, preview, motorPreview, writeButton, editorPreview, editorMotor, navPlayer, navEditor, navConvert, editorNew,
           editorSave, editorStop, editorImport, homeMidi, homeMp3, homeOpen, homeMelody;
    SoundPlayer audio;
    Stopwatch clock;
    Device device;
    Status last;
    bool dirty, sync, editing, editorOpened, highVolumeWarned;
    readonly float dpiScale;
    string name = "生日快乐";
    string path;
    Score[] mp3Alternatives;
    string[] mp3MelodyNames;
    int mp3Choice;
    public MainWindow()
    {
        Text = "弦动 · 无刷电机音乐播放器";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Microsoft YaHei UI", 10.5f);
        // 以 96 DPI 下的逻辑尺寸布局，转换为屏幕像素，而非放大低分辨率窗口截图。
        using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
            dpiScale = graphics.DpiX / 96f;
        AutoScaleMode = AutoScaleMode.None;
        var area = Screen.PrimaryScreen.WorkingArea;
        ClientSize = new Size(Math.Min(Px(1320), area.Width - Px(32)), Math.Min(Px(780), area.Height - Px(64)));
        MinimumSize = new Size(Math.Min(Px(960), area.Width), Math.Min(Px(680), area.Height));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(243, 246, 248);
        ForeColor = Ink;
        top.BackColor = home.BackColor = audition.BackColor = side.BackColor = editor.BackColor = bottom.BackColor =
            Color.White;
        Controls.AddRange(new Control[] { top, home, audition, side, editor, roll, bottom, footer });
        roll.DpiScale = dpiScale;
        LabelAt(top, "弦动", 24, 8, 84, 48, 21, true);
        LabelAt(top, "无刷电机音乐播放器", 110, 12, 246, 40, 11).ForeColor = Muted;
        navPlayer = Btn(top, "播放器", 0, 0, 102, () => ShowPage(false));
        navEditor = Btn(top, "乐谱编辑", 0, 0, 112, () => ShowPage(true));
        navConvert = Btn(top, "音频转 MP3", 0, 0, 132, ConvertAudio);

        BuildHome();
        BuildEditor();
        BuildSide();
        notice = LabelAt(footer, "", 0, 0, 720, 28, 9.5f);
        notice.ForeColor = Muted;
        Resize += (o, e) => LayoutAll();
        ShowPage(false);

        timer.Interval = 40;
        timer.Tick += (o, e) =>
        {
            if (clock != null)
            {
                int pos = (int)clock.ElapsedMilliseconds;
                if (pos >= roll.Song.Duration)
                    StopAudio();
                else
                {
                    roll.CursorAt(pos);
                    progress.Value = pos;
                    elapsed.Text = "电脑试听进度   " + Score.Time(pos) + " / " + Score.Time(roll.Song.Duration);
                }
            }
        };
        timer.Start();
        Shown += (o, e) => Scan();
        FormClosing += (o, e) =>
        {
            if (!Discard())
            {
                e.Cancel = true;
                return;
            }
            StopAudio();
            Disconnect();
        };
        roll.Song = Score.Parse(notation.Text, 120, 67);
        RefreshScore();
        EnableDevice(false);
        Log("示例乐谱已就绪");
    }
    void BuildHome()
    {
        LabelAt(home, "当前乐谱", 23, 16, 240, 30, 11, true).ForeColor = Muted;
        project = LabelAt(home, "", 23, 51, 480, 57, 28, true);
        info = LabelAt(home, "", 24, 114, 480, 61, 11);
        homeMidi = Btn(home, "导入 MIDI", 24, 188, 148, () => Import(false), Blue);
        homeMp3 = Btn(home, "导入 MP3", 184, 188, 148, ImportMp3, Teal);
        homeOpen = Btn(home, "打开工程", 344, 188, 132, Open);
        homeMelody = Btn(home, "切换旋律", 0, 188, 132, SelectMp3Melody);
        homeMelody.Visible = false;

        LabelAt(audition, "试听与写入", 23, 13, 220, 35, 13, true);
        elapsed = LabelAt(audition, "电脑试听进度   00:00 / 00:00", 24, 45, 300, 26, 10);
        elapsed.ForeColor = Muted;
        progress.SetBounds(Px(24), Px(75), Px(460), Px(8));
        audition.Controls.Add(progress);
        preview = Btn(audition, "电脑试听", 24, 103, 142, Listen, Teal);
        motorPreview = DeviceButton(audition, "电机试听", 178, 103, 142, ListenMotor, Teal);
        writeButton = DeviceButton(audition, "写入并播放", 332, 103, 142, WriteDevice, Blue);
    }
    void BuildEditor()
    {
        editorProject = LabelAt(editor, "", 16, 8, 420, 34, 17, true);
        editorInfo = LabelAt(editor, "", 16, 42, 650, 24, 9.5f);
        editorInfo.ForeColor = Muted;
        editorStatus = LabelAt(editor, "未连接设备", 0, 42, 240, 24, 9.5f);
        editorStatus.TextAlign = ContentAlignment.MiddleRight;
        editorStatus.ForeColor = Muted;
        editorNew = Btn(editor, "新建乐谱", 0, 0, 100,
            () =>
            {
                var blank = new Score();
                Replace(blank, "未命名", null);
                if (roll.Song == blank)
                {
                    notation.Clear();
                    dirty = false;
                    RefreshScore();
                }
            });
        editorSave = Btn(editor, "保存工程", 0, 0, 100, Save);
        editorImport = Btn(editor, "MIDI 选轨", 0, 0, 100, () => Import(true));
        editorPreview = Btn(editor, "电脑试听", 0, 0, 100, Listen);
        editorMotor = DeviceButton(editor, "电机试听", 0, 0, 100, ListenMotor, Teal);
        editorStop = DeviceButton(editor, "停止电机", 0, 0, 100, () => device.Stop(), Color.FromArgb(178, 52, 59));

        LabelAt(editor, "数字简谱", 16, 68, 98, 27, 11, true);
        LabelAt(editor, "速度", 114, 69, 46, 26);
        bpm = Number(editor, 159, 69, 66, 30, 300, 120);
        LabelAt(editor, "1 = MIDI", 240, 69, 80, 26);
        root = Number(editor, 320, 69, 65, 24, 96, 67);
        LabelAt(editor, "空格分音 · 0 休止 · ' 升八度 · , 降八度 · /2 半拍 · - 延长", 398, 68, 520, 28, 9);
        notation.Multiline = true;
        notation.ScrollBars = ScrollBars.Vertical;
        notation.Font = new Font("Consolas", 11);
        notation.Text = "5,/2. 5,/4 6, 5, 1 7, - | 5,/2. 5,/4 6, 5, 2 1 - |\r\n5,/2. 5,/4 5 3 1 7, 6, - | 4/2. " +
                        "4/4 3 1 2 1 - - 0";
        editor.Controls.Add(notation);
        Btn(editor, "应用简谱", 16, 158, 100,
            () => Replace(Score.Parse(notation.Text, (int)bpm.Value, (int)root.Value), "简谱", null), Blue);
        Btn(editor, "撤销", 124, 158, 62, Undo);
        Btn(editor, "删除音符", 193, 158, 94, roll.Remove);
        Btn(editor, "移调 −1", 295, 158, 85, () => Transpose(-1));
        Btn(editor, "移调 +1", 387, 158, 85, () => Transpose(1));
        Btn(editor, "缩小", 480, 158, 60, () => Zoom(0.75f));
        Btn(editor, "放大", 547, 158, 60, () => Zoom(1.3333f));
        LabelAt(editor, "网格 ms", 619, 159, 74, 30);
        var grid = Number(editor, 696, 161, 72, 1, 1000, 125);
        grid.ValueChanged += (o, e) => roll.Grid = (int)grid.Value;
        Btn(editor, "自动适配音域", 778, 158, 112,
            () => Log(FitCurrentRange() ?? "当前乐谱已在 G3–C7 音域内"));
        roll.Changed = Changed;
        roll.Selection = SelectNote;
        LabelAt(bottom, "起点 ms", 10, 9, 68, 28);
        start = Number(bottom, 82, 10, 86, 0, 1800000, 0);
        LabelAt(bottom, "时长 ms", 176, 9, 70, 28);
        length = Number(bottom, 248, 10, 86, 1, 1800000, 250);
        LabelAt(bottom, "音高", 343, 9, 44, 28);
        pitch = Number(bottom, 388, 10, 64, 0, 127, 60);
        LabelAt(bottom, "力度", 460, 9, 43, 28);
        velocity = Number(bottom, 506, 10, 64, 1, 127, 100);
        Btn(bottom, "更新选中音符", 584, 6, 129, EditNote, Blue);
        hint = LabelAt(bottom, "", 12, 46, 740, 25, 9.5f);
        hint.ForeColor = Muted;
    }
    // 两个页面使用同一份乐谱与同一个串口会话，切换页面不会改变播放状态。
    void ShowPage(bool showEditor)
    {
        editing = showEditor;
        home.Visible = audition.Visible = side.Visible = !editing;
        editor.Visible = roll.Visible = bottom.Visible = editing;
        navPlayer.BackColor = editing ? Quiet : Ink;
        navPlayer.ForeColor = editing ? Ink : Color.White;
        navEditor.BackColor = editing ? Ink : Quiet;
        navEditor.ForeColor = editing ? Color.White : Ink;
        LayoutAll();
        if (editing)
        {
            roll.RefreshBounds(!editorOpened);
            editorOpened = true;
        }
    }
    int Px(float logical)
    {
        return (int)Math.Round(logical * dpiScale);
    }
    void Place(Control c, float x, float y, float w, float h)
    {
        c.SetBounds(Px(x), Px(y), Px(Math.Max(0, w)), Px(Math.Max(0, h)));
    }
    void LayoutAll()
    {
        float w = ClientSize.Width / dpiScale, h = ClientSize.Height / dpiScale;
        const int margin = 22, header = 66, sideWidth = 336;
        float full = w - margin * 2, left = full - sideWidth - 16;
        Place(top, 0, 0, w, header);
        Place(navConvert, w - 396, 15, 132, 36);
        Place(navPlayer, w - 252, 15, 102, 36);
        Place(navEditor, w - 140, 15, 118, 36);
        Place(home, margin, 82, left, 242);
        Place(project, 23, 51, left - 46, 57);
        Place(info, 24, 114, left - 48, 62);
        bool hasMelodies = mp3Alternatives != null;
        homeMelody.Visible = hasMelodies;
        float importWidth = Math.Min(148, (left - (hasMelodies ? 84 : 72)) / (hasMelodies ? 4 : 3));
        Place(homeMidi, 24, 188, importWidth, 36);
        Place(homeMp3, 36 + importWidth, 188, importWidth, 36);
        Place(homeOpen, 48 + importWidth * 2, 188, importWidth, 36);
        Place(homeMelody, 60 + importWidth * 3, 188, importWidth, 36);
        Place(audition, margin, 340, left, 194);
        Place(progress, 24, 75, left - 48, 8);
        float actionWidth = (left - 72) / 3;
        Place(preview, 24, 103, actionWidth, 44);
        Place(motorPreview, 36 + actionWidth, 103, actionWidth, 44);
        Place(writeButton, 48 + 2 * actionWidth, 103, actionWidth, 44);
        Place(side, w - margin - sideWidth, 82, sideWidth, Math.Min(h - 120, 452));
        Place(editor, margin, 82, full, 204);
        Place(editorProject, 16, 8, full - 600, 34);
        Place(editorInfo, 16, 42, full - 262, 24);
        Place(editorStatus, full - 252, 42, 240, 24);
        Place(editorNew, full - 584, 8, 88, 34);
        Place(editorSave, full - 488, 8, 88, 34);
        Place(editorImport, full - 392, 8, 88, 34);
        Place(editorPreview, full - 296, 8, 88, 34);
        Place(editorMotor, full - 200, 8, 88, 34);
        Place(editorStop, full - 104, 8, 88, 34);
        Place(notation, 16, 100, full - 32, 50);
        Place(roll, margin, 298, full, h - 420);
        Place(bottom, margin, h - 111, full, 76);
        Place(hint, 12, 46, full - 24, 25);
        Place(footer, margin, h - 30, full, 28);
        Place(notice, 0, 0, full, 28);
        roll.Invalidate();
    }
    Label LabelAt(Control p, string s, int x, int y, int w, int h, float size = 9.5f, bool bold = false)
    {
        Label l = new Label { Text = s, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                              Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
                              UseMnemonic = false };
        Place(l, x, y, w, h);
        p.Controls.Add(l);
        return l;
    }
    Button Btn(Control p, string s, int x, int y, int w, Action action, Color? c = null)
    {
        var b = new Button { FlatStyle = FlatStyle.Flat, BackColor = c ?? Quiet,
                             ForeColor = c.HasValue ? Color.White : Ink, Text = s, Cursor = Cursors.Hand,
                             UseVisualStyleBackColor = false, Tag = c };
        b.FlatAppearance.BorderSize = 0;
        Place(b, x, y, w, 36);
        b.Click += (o, e) => Safe(action);
        p.Controls.Add(b);
        return b;
    }
    NumericUpDown Number(Control p, int x, int y, int w, int lo, int hi, int v)
    {
        var n = new NumericUpDown { Minimum = lo, Maximum = hi, Value = v };
        Place(n, x, y, w, 28);
        p.Controls.Add(n);
        return n;
    }
    void BuildSide()
    {
        side.AutoScroll = true;
        side.AutoScrollMinSize = new Size(0, Px(450));
        LabelAt(side, "设备控制", 16, 12, 260, 35, 13, true);
        ports.DropDownStyle = ComboBoxStyle.DropDownList;
        Place(ports, 16, 50, 200, 30);
        side.Controls.Add(ports);
        Btn(side, "刷新", 226, 46, 90, Scan);
        connect = Btn(side, "连接设备", 16, 86, 300, Connect, Blue);
        status = LabelAt(side, "未连接", 16, 125, 300, 30, 11, true);
        detail = LabelAt(side, "连接后显示板载曲目与电压", 16, 155, 300, 57, 10);
        detail.ForeColor = Muted;
        DeviceButton(side, "本地播放", 16, 215, 144, () => device.Send(16));
        DeviceButton(side, "暂停 / 继续", 172, 215, 144, () => device.Send((byte)(last.Mode == 3 ? 18 : 17)));
        DeviceButton(side, "停止电机", 16, 255, 300, () => device.Stop(), Color.FromArgb(178, 52, 59));
        LabelAt(side, "电机音量", 16, 299, 132, 30, 11, true);
        const int initialVolume = 50;
        level = LabelAt(side, initialVolume + " / 100", 220, 299, 96, 30);
        level.TextAlign = ContentAlignment.MiddleRight;
        Place(volume, 11, 329, 303, 36);
        volume.Minimum = 0;
        volume.Maximum = 100;
        volume.Value = initialVolume;
        volume.TickStyle = TickStyle.None;
        volume.ValueChanged += (o, e) =>
        {
            level.Text = volume.Value + " / 100";
            level.ForeColor = volume.Value > 70 ? Color.Firebrick : Ink;
            if (volume.Value <= 70)
                highVolumeWarned = false;
            if (!sync && device != null)
            {
                // 每次从正常区跨入高音量区只提示一次，避免拖动滑块时反复弹窗。
                if (ShouldWarnVolume(volume.Value))
                    MessageBox.Show(this, "高音量不可长时间播放，高音量可能会损坏电机。", "高音量警告",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (device != null && last != null && last.Fault == 0)
                    device.SetVolume(volume.Value);
            }
        };
        side.Controls.Add(volume);
        needsDevice.Add(volume);
        LabelAt(side, "定时停止（分钟）", 16, 368, 180, 30);
        minutes = Number(side, 234, 370, 82, 1, 10, 10);
        needsDevice.Add(minutes);
        minutes.ValueChanged += (o, e) =>
        {
            if (!sync && device != null)
                device.Send(21, (byte)minutes.Value);
        };
        DeviceButton(side, "保存音量与定时 · 停播", 16, 408, 300,
                     () => device.Send(22, (byte)volume.Value, (byte)minutes.Value));
    }
    internal bool ShouldWarnVolume(int value)
    {
        if (value <= 70)
        {
            highVolumeWarned = false;
            return false;
        }
        if (highVolumeWarned)
            return false;
        highVolumeWarned = true;
        return true;
    }
    Button DeviceButton(Control parent, string s, int x, int y, int w, Action a, Color? c = null)
    {
        var button = Btn(parent, s, x, y, w, a, c);
        needsDevice.Add(button);
        return button;
    }
    void EnableDevice(bool ok)
    {
        foreach (Control c in needsDevice)
        {
            c.Enabled = ok;
            var button = c as Button;
            if (button != null)
            {
                var accent = button.Tag as Color?;
                button.BackColor = ok && accent.HasValue ? accent.Value : Quiet;
                button.ForeColor = ok && accent.HasValue ? Color.White : (ok ? Ink : Muted);
            }
        }
    }
    void Log(string s)
    {
        notice.Text = s;
    }
    void Safe(Action a)
    {
        try
        {
            a();
        }
        catch (Exception e)
        {
            Log(e.Message);
            MessageBox.Show(this, e.Message, "弦动", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
    void Scan()
    {
        if (device != null)
            return;
        ports.Items.Clear();
        ports.Items.AddRange(System.IO.Ports.SerialPort.GetPortNames());
        if (ports.Items.Count > 0)
            ports.SelectedIndex = 0;
    }
    void Disconnect()
    {
        highVolumeWarned = false;
        var d = device;
        device = null;
        if (d != null)
            d.Dispose();
        ports.Enabled = true;
        connect.Text = "连接设备";
        EnableDevice(false);
        status.Text = "未连接";
        status.ForeColor = Ink;
        editorStatus.Text = "未连接设备";
        editorStatus.ForeColor = Muted;
        detail.Text = "连接后显示板载曲目与电压";
        last = null;
    }
    // 回调只更新当前会话，防止旧串口的延迟消息覆盖重连后的状态。
    void Connect()
    {
        if (device != null)
        {
            Disconnect();
            return;
        }
        if (ports.SelectedItem == null)
            throw new Exception("未选择串口，请检查 CH340N 连接并刷新。");
        ports.Enabled = false;
        connect.Text = "断开连接";
        status.Text = "握手中…";
        editorStatus.Text = "设备握手中…";
        editorStatus.ForeColor = Muted;
        Device d = null;
        d = new Device(ports.Text,
                       s => Post(() =>
                                 {
                                     if (device == d)
                                         UpdateDevice(s);
                                 }),
                       s => Post(() =>
                                 {
                                     if (device == d)
                                         Log(s);
                                 }));
        device = d;
    }
    void Post(Action a)
    {
        if (!IsDisposed && IsHandleCreated)
            try
            {
                BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
            }
    }
    void UpdateDevice(Status s)
    {
        if (s == null)
        {
            Disconnect();
            return;
        }
        if (last == null)
        {
            sync = true;
            volume.Value = s.Level;
            minutes.Value = s.Minutes;
            sync = false;
        }
        last = s;
        EnableDevice(s.Fault == 0);
        status.Text = s.State + "  " + s.Detail;
        status.ForeColor = s.Fault != 0 ? Color.Firebrick : Teal;
        editorStatus.Text = status.Text;
        editorStatus.ForeColor = status.ForeColor;
        detail.Text =
            string.Format("{0}   ·   {1} 条记录\n电压估计 {2:F2} V   剩余 {3}\n当前音量 {4}   定时 {5} 分钟",
                          s.Custom ? "用户曲目" : "生日快乐", s.Count, s.Mv / 1000.0,
                          Score.Time(Math.Max(0, s.Minutes * 60 - s.Seconds) * 1000), s.Level, s.Minutes);
    }
    void WriteDevice()
    {
        var data = EncodeForMotor();
        int duration = roll.Song.Duration;
        string title = name;
        if (data.Length / 4 > last.Capacity)
        {
            Score clip = SelectClip(roll.Song, last.Capacity);
            if (clip == null)
                return;
            data = clip.Encode(true);
            duration = clip.Duration;
            title += "（所选片段）";
        }
        string timerNote = duration > (int)minutes.Value * 60000
            ? "\n当前定时 " + minutes.Value + " 分钟，短于乐曲时长，达到定时将停止播放。" : "";
        var choice = MessageBox.Show(this, "将停止电机并替换板载曲目。\n" + title + " · " + data.Length / 4 +
                                  " 条记录" + timerNote + "\n\n是：写入后播放\n否：仅写入，保持待机",
                                     "写入并播放", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information);
        if (choice == DialogResult.Cancel)
            return;
        device.Upload(data, choice == DialogResult.Yes);
    }
    // 自动简化之后仍超限的长歌可选择写入片段，电脑上的完整乐谱保留供试听和编辑。
    Score SelectClip(Score song, int capacity)
    {
        Score segment = null;
        using (var dlg = new Form { Text = "选择可写入片段", StartPosition = FormStartPosition.CenterParent,
                                    Font = Font, ClientSize = new Size(Px(490), Px(170)),
                                    FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                                    MinimizeBox = false })
        {
            LabelAt(dlg, "完整曲目超过设备容量，请选择片段起点。", 20, 12, 450, 28, 10.5f, true);
            LabelAt(dlg, "起点（秒）", 20, 49, 110, 30);
            var clipStart = Number(dlg, 136, 50, 110, 0, Math.Max(0, (song.Duration - 1) / 1000), 0);
            var details = LabelAt(dlg, "", 20, 85, 450, 30, 10);
            var ok = Btn(dlg, "使用此片段", 330, 122, 140, () => dlg.DialogResult = DialogResult.OK, Blue);
            Btn(dlg, "取消", 225, 122, 92, () => dlg.DialogResult = DialogResult.Cancel);
            Action update = () =>
            {
                int from = (int)clipStart.Value * 1000;
                segment = Mp3.LongestClip(song, from, capacity);
                details.Text = Score.Time(from) + " – " + Score.Time(from + segment.Duration) + "   ·   " +
                               Mp3.Records(segment) + " / " + capacity + " 条记录";
                ok.Enabled = segment.Notes.Count > 0;
            };
            clipStart.ValueChanged += (o, e) => update();
            update();
            return dlg.ShowDialog(this) == DialogResult.OK ? segment : null;
        }
    }
    void ListenMotor()
    {
        StopAudio();
        device.Stream(EncodeForMotor());
    }
    // MIDI 导入、手动适配及发送给电机共用同一套规则，可在编辑页撤销音高修改。
    string FitCurrentRange()
    {
        if (!roll.Song.NeedsMotorRangeFit)
            return null;
        var old = roll.Song.Clone();
        int shift, folded;
        int changed = roll.Song.FitMotorRange(out shift, out folded);
        Changed(old);
        if (editing)
            roll.RefreshBounds(true);
        else
            editorOpened = false;
        string message = "已自动适配 " + changed + " 个音符至 G3–C7";
        if (shift != 0)
            message += " · 整体" + (shift > 0 ? "升高 " : "降低 ") + Math.Abs(shift) + " 半音";
        if (folded > 0)
            message += " · " + folded + " 个音符按八度调整";
        return message;
    }
    byte[] EncodeForMotor()
    {
        var message = FitCurrentRange();
        if (message != null)
            Log(message);
        return roll.Song.Encode(true);
    }
    void StopAudio()
    {
        clock = null;
        if (audio != null)
        {
            audio.Stop();
            audio.Stream.Dispose();
            audio.Dispose();
            audio = null;
        }
        preview.Text = editorPreview.Text = "电脑试听";
        progress.Maximum = Math.Max(1, roll.Song.Duration);
        progress.Value = 0;
        elapsed.Text = "电脑试听进度   00:00 / " + Score.Time(roll.Song.Duration);
        roll.CursorAt(-1);
    }
    void Listen()
    {
        if (clock != null)
        {
            StopAudio();
            return;
        }
        audio = new SoundPlayer(roll.Song.Audio());
        audio.Play();
        clock = Stopwatch.StartNew();
        preview.Text = editorPreview.Text = "停止试听";
    }
    void SelectNote()
    {
        var n = roll.Selected;
        if (n == null)
            return;
        pitch.Value = n.Key;
        start.Value = n.Start;
        length.Value = n.Length;
        velocity.Value = n.Velocity;
    }
    void EditNote()
    {
        var n = roll.Selected;
        if (n == null)
            throw new Exception("请先选中一个音符。");
        var old = roll.Song.Clone();
        n.Key = (int)pitch.Value;
        n.Length = (int)length.Value;
        n.Start = (int)start.Value;
        n.Velocity = (int)velocity.Value;
        Changed(old);
    }
    void Changed(Score old)
    {
        try
        {
            roll.Song.Validate();
            history.Add(old);
            if (history.Count > 40)
                history.RemoveAt(0);
            dirty = true;
        }
        catch (Exception e)
        {
            roll.Song = old;
            roll.Selected = null;
            Log(e.Message);
        }
        RefreshScore();
    }
    void RefreshScore()
    {
        StopAudio();
        roll.RefreshBounds(false);
        SelectNote();
        project.Text = editorProject.Text = name + (dirty ? " *" : "");
        int count = roll.Song.Notes.Count == 0 ? 0 : roll.Song.Encode(false).Length / 4;
        string summary = string.Format("总时长 {0}    ·    {1} 个音符\n{2} / 1272 条记录    ·    {3}",
                                  Score.Time(roll.Song.Duration), roll.Song.Notes.Count, count,
                                  count > 1272                                         ? "超出存储容量"
                                  : roll.Song.NeedsMotorRangeFit                         ? "音域超限，电机试听或写入时自动适配"
                                                                                       : "设备范围 G3 – C7");
        info.Text = summary;
        editorInfo.Text = summary.Replace("\n", "    ·    ");
        hint.Text = "单击添加音符 · 拖动移动 · 拖右端改变时长 · 右键删除";
    }
    void Transpose(int step)
    {
        var old = roll.Song.Clone();
        foreach (var n in roll.Song.Notes)
            n.Key += step;
        Changed(old);
    }
    void Zoom(float ratio)
    {
        roll.ScaleX = Math.Max(0.025f, Math.Min(0.65f, roll.ScaleX * ratio));
        roll.RefreshBounds(false);
    }
    void Undo()
    {
        if (history.Count == 0)
            return;
        roll.Song = history.Last();
        history.RemoveAt(history.Count - 1);
        roll.Selected = null;
        dirty = true;
        RefreshScore();
    }
    bool Discard()
    {
        return !dirty || MessageBox.Show(this, "放弃当前卷帘中未保存的修改？", "弦动", MessageBoxButtons.YesNo) ==
                             DialogResult.Yes;
    }
    void Replace(Score s, string title, string file)
    {
        if (!Discard())
            return;
        // 工程与 MIDI 都是事件列表，不能把上一首歌的简谱误当成它们的源码。
        if (file != null || title != "简谱")
            notation.Clear();
        roll.Selected = null;
        mp3Alternatives = null;
        mp3MelodyNames = null;
        roll.Song = s;
        history.Clear();
        name = title;
        path = file;
        dirty = file == null;
        RefreshScore();
        LayoutAll();
        if (editing)
            roll.RefreshBounds(true);
        else
            editorOpened = false;
    }
    void Open()
    {
        using (var f = new OpenFileDialog { Filter = "弦动工程|*.rotor" }) if (f.ShowDialog() == DialogResult.OK)
            Replace(Score.Read(f.FileName), Path.GetFileNameWithoutExtension(f.FileName), f.FileName);
    }
    void Save()
    {
        using (var f = new SaveFileDialog { Filter = "弦动工程|*.rotor",
                                            FileName = path ?? name + ".rotor" }) if (f.ShowDialog() ==
                                                                                        DialogResult.OK)
        {
            roll.Song.Save(f.FileName);
            path = f.FileName;
            name = Path.GetFileNameWithoutExtension(path);
            dirty = false;
            RefreshScore();
            Log("已保存 " + path);
        }
    }
    void ConvertAudio()
    {
        string source, destination;
        using (var picker = new OpenFileDialog { Title = "选择待转换的音频", Filter = AudioConvert.FileFilter })
        {
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            source = picker.FileName;
        }
        using (var saver = new SaveFileDialog { Title = "保存 MP3", Filter = "MP3 音频|*.mp3", DefaultExt = "mp3",
            InitialDirectory = Path.GetDirectoryName(source), FileName = Path.GetFileNameWithoutExtension(source) + ".mp3",
            AddExtension = true, OverwritePrompt = true })
        {
            if (saver.ShowDialog(this) != DialogResult.OK) return;
            destination = saver.FileName;
        }
        string engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mp3");
        if (!ConvertAudioFile(source, destination, engine)) return;
        if (MessageBox.Show(this, "MP3 已保存到：\r\n" + destination + "\r\n\r\n是否立即导入并识别为电机乐谱？",
            "转换完成", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            ImportMp3File(destination, engine);
    }

    internal bool ConvertAudioFile(string source, string destination, string engine)
    {
        Exception failure = null;
        bool converted = false, done = false;
        using (var cancellation = new System.Threading.CancellationTokenSource())
        using (var dlg = new Form { Text = "音频转 MP3", StartPosition = FormStartPosition.CenterParent,
                                    Font = Font, ClientSize = new Size(Px(490), Px(154)),
                                    FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                                    MinimizeBox = false })
        {
            var caption = LabelAt(dlg, "正在转换为 MP3…", 20, 12, 450, 35, 12, true);
            var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
            Place(bar, 20, 55, 450, 20);
            dlg.Controls.Add(bar);
            LabelAt(dlg, "44.1 kHz · 双声道 · 256 kbps · 本地转换", 20, 83, 330, 45, 10);
            var cancelButton = Btn(dlg, "取消", 350, 100, 120, () => dlg.Close());
            dlg.FormClosing += (o, e) =>
            {
                if (done) return;
                e.Cancel = true;
                cancellation.Cancel();
                cancelButton.Enabled = false;
                caption.Text = "正在取消…";
            };
            dlg.Shown += async (o, e) =>
            {
                try
                {
                    await Task.Run(() => AudioConvert.ToMp3(source, destination, engine, cancellation.Token));
                    converted = true;
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { failure = error; }
                finally { done = true; dlg.Close(); }
            };
            dlg.ShowDialog(this);
        }
        if (failure != null) throw failure;
        if (converted) Log("音频转换完成 · " + Path.GetFileName(destination));
        return converted;
    }

    void ImportMp3()
    {
        string file;
        using (var picker = new OpenFileDialog { Filter = "MP3 纯音乐|*.mp3" })
        {
            if (picker.ShowDialog(this) != DialogResult.OK)
                return;
            file = picker.FileName;
        }
        ImportMp3File(file, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mp3"));
    }
    internal void ImportMp3File(string file, string engine)
    {
        Score converted = null;
        Score[] candidates = null;
        string[] candidateNames = null;
        string engineName = "";
        int originalCount = 0;
        Exception failure = null;
        int capacity = last != null && last.Capacity > 0 ? Math.Min(last.Capacity, Mp3.Capacity) : Mp3.Capacity;
        using (var cancellation = new System.Threading.CancellationTokenSource())
        using (var dlg = new Form { Text = "导入 MP3", StartPosition = FormStartPosition.CenterParent,
                                    Font = Font, ClientSize = new Size(Px(490), Px(154)),
                                    FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                                    MinimizeBox = false })
        {
            var caption = LabelAt(dlg, "正在本地识别音乐…", 20, 12, 450, 35, 12, true);
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Continuous };
            Place(bar, 20, 55, 450, 20);
            dlg.Controls.Add(bar);
            var detailText = LabelAt(dlg, "解码音频与读取旋律", 20, 83, 330, 45, 10);
            bool done = false;
            var cancelButton = Btn(dlg, "取消", 350, 100, 120, () => dlg.Close());
            dlg.FormClosing += (o, e) =>
            {
                if (!done)
                {
                    e.Cancel = true;
                    cancellation.Cancel();
                    cancelButton.Enabled = false;
                    caption.Text = "正在取消…";
                }
            };
            var reporter = new Progress<int>(value =>
            {
                if (dlg.IsDisposed || cancellation.IsCancellationRequested)
                    return;
                bar.Value = Math.Max(bar.Value, value);
                detailText.Text = (Mp3.HasSeparationModel(engine) && bar.Value < 51 ? "分离鼓、贝司及旋律声部" :
                    bar.Value < 93 ? "识别各声部旋律" : "提取主旋律与适配容量") + "  ·  " + bar.Value + "%";
            });
            dlg.Shown += async (o, e) =>
            {
                try
                {
                    converted = await Task.Run(() =>
                    {
                        var songs = Mp3.ImportAlternatives(file, engine, cancellation.Token,
                            v => ((IProgress<int>)reporter).Report(v), out engineName, out candidateNames);
                        originalCount = Mp3.Records(songs[0]);
                        candidates = songs.Select(song => Mp3.Simplify(song, capacity, cancellation.Token)).ToArray();
                        cancellation.Token.ThrowIfCancellationRequested();
                        return candidates[0].Clone();
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { failure = error; }
                finally
                {
                    done = true;
                    dlg.Close();
                }
            };
            dlg.ShowDialog(this);
            if (cancellation.IsCancellationRequested)
                return;
        }
        if (failure != null)
            throw new Exception(failure.Message);
        if (converted == null)
            return;
        Replace(converted, Path.GetFileNameWithoutExtension(file), null);
        if (roll.Song != converted)
            return;
        mp3Alternatives = candidates;
        mp3MelodyNames = candidateNames;
        mp3Choice = 0;
        LayoutAll();
        int records = Mp3.Records(converted);
        string message = "MP3 离线转换完成 · " + engineName + " · " + records + " 条记录";
        if (records < originalCount)
            message += " · 已自动简化，保留全曲时长";
        if (records > capacity)
            message += " · 容量超限，写入时可选择片段";
        Log(message);
    }
    // 一次识别生成多个声部偏好。默认直接采用主旋律；需要时可试听并切换，无需重新推理。
    void SelectMp3Melody()
    {
        if (mp3Alternatives == null)
            return;
        StopAudio();
        using (var dlg = new Form { Text = "选择 MP3 旋律方案", StartPosition = FormStartPosition.CenterParent,
                                    Font = Font, ClientSize = new Size(Px(485), Px(186)),
                                    FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                                    MinimizeBox = false })
        {
            LabelAt(dlg, "试听不同声部，挑选更接近原曲的旋律。", 20, 12, 445, 30, 10.5f, true);
            var choices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            choices.Items.AddRange(mp3MelodyNames);
            choices.SelectedIndex = mp3Choice;
            Place(choices, 20, 50, 445, 30);
            dlg.Controls.Add(choices);
            var details = LabelAt(dlg, "", 20, 84, 445, 30, 10);
            SoundPlayer auditionPlayer = null;
            Button listen = null;
            Action stop = () =>
            {
                if (auditionPlayer != null)
                {
                    auditionPlayer.Stop();
                    auditionPlayer.Stream.Dispose();
                    auditionPlayer.Dispose();
                    auditionPlayer = null;
                }
                if (listen != null)
                    listen.Text = "试听方案";
            };
            Action update = () =>
            {
                stop();
                Score song = mp3Alternatives[choices.SelectedIndex];
                details.Text = "时长 " + Score.Time(song.Duration) + "   ·   " + Mp3.Records(song) + " 条记录";
            };
            listen = Btn(dlg, "试听方案", 20, 130, 132, () =>
            {
                if (auditionPlayer != null)
                    stop();
                else
                {
                    auditionPlayer = new SoundPlayer(mp3Alternatives[choices.SelectedIndex].Audio());
                    auditionPlayer.Play();
                    listen.Text = "停止试听";
                }
            }, Teal);
            Btn(dlg, "取消", 230, 130, 100, () => dlg.DialogResult = DialogResult.Cancel);
            Btn(dlg, "采用方案", 342, 130, 123, () => dlg.DialogResult = DialogResult.OK, Blue);
            choices.SelectedIndexChanged += (o, e) => update();
            update();
            DialogResult result;
            try { result = dlg.ShowDialog(this); }
            finally { stop(); }
            if (result == DialogResult.OK && choices.SelectedIndex != mp3Choice)
            {
                var old = roll.Song.Clone();
                mp3Choice = choices.SelectedIndex;
                roll.Selected = null;
                roll.Song = mp3Alternatives[mp3Choice].Clone();
                Changed(old);
                Log("已采用 " + mp3MelodyNames[mp3Choice]);
            }
        }
    }
    void Import(bool selectTrack)
    {
        using (var f = new OpenFileDialog { Filter = "标准 MIDI 乐谱|*.mid;*.midi" })
        {
            if (f.ShowDialog() != DialogResult.OK)
                return;
            var midi = new Midi(f.FileName);
            int part = -1;
            bool motorOptimize = true;
            // 首页默认直接导入，只有编辑页的选轨入口才显示高级设置。
            if (selectTrack)
            using (var dlg = new Form { Text = "提取单音旋律", StartPosition = FormStartPosition.CenterParent,
                                        Font = Font, ClientSize = new Size(Px(455), Px(185)),
                                        FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                                        MinimizeBox = false })
            {
                var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                Place(c, 20, 48, 415, 30);
                LabelAt(dlg, "选择旋律来源，自动提取单音并适配电机音域。", 20, 8, 415, 30);
                c.Items.Add("全部音轨 · 跳过鼓通道 10");
                var keys = midi.Parts.Keys.OrderBy(x => x).ToArray();
                foreach (int k in keys)
                    c.Items.Add(midi.Parts[k]);
                c.SelectedIndex = 0;
                dlg.Controls.Add(c);
                var optimize = new CheckBox { Text = "电机优化（优先主旋律、连音与力度）", Checked = true };
                Place(optimize, 20, 87, 415, 30);
                dlg.Controls.Add(optimize);
                Btn(dlg, "提取旋律", 306, 133, 129, () => dlg.DialogResult = DialogResult.OK, Teal);
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;
                part = c.SelectedIndex == 0 ? -1 : keys[c.SelectedIndex - 1];
                motorOptimize = optimize.Checked;
            }
            int overlaps;
            string source = null;
            var s = motorOptimize ? midi.ExtractMotor(part, out overlaps, out source) : midi.Extract(part, out overlaps);
            Replace(s, Path.GetFileNameWithoutExtension(f.FileName), null);
            if (roll.Song == s)
            {
                string adapted = FitCurrentRange();
                string message = motorOptimize ? "电机优化完成 · 主旋律 " + source
                                               : "MIDI 已导入 · " + overlaps + " 个重叠区间已处理";
                Log(adapted == null ? message : message + " · " + adapted);
            }
        }
    }
    [STAThread]
    public static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainWindow());
    }
}
}
