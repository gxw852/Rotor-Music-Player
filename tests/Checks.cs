using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Rotor;
class Checks
{
    static void Check(bool pass, string msg)
    {
        if (!pass)
            throw new Exception(msg);
    }
    static Process sim;
    static ushort seq;
    // 发送由上位机生成的原始协议帧，经真实固件逻辑返回状态。不打开物理 COM 口。
    static Status Exchange(byte op, byte[] data, uint delta = 0, bool retry = false)
    {
        byte[] f = Frames.Pack(op, retry ? seq : ++seq, data);
        var w = new BinaryWriter(sim.StandardInput.BaseStream);
        w.Write(delta);
        w.Write((ushort)f.Length);
        w.Write(f);
        w.Flush();
        byte[] r = new BinaryReader(sim.StandardOutput.BaseStream).ReadBytes(34);
        Check(r.Length == 34 && r[0] == 165 && r[1] == 90 && r[3] == (op | 128) && r[8] == 0 &&
                  BitConverter.ToUInt16(r, 4) == seq && BitConverter.ToUInt16(r, 32) == Frames.Crc(r, 2, 30),
              "wire " + op);
        return new Status(r);
    }
    static void Wire(byte[] song)
    {
        sim = Process.Start(new ProcessStartInfo(
            @"build\sim.exe", "pipe") { UseShellExecute = false, RedirectStandardInput = true,
                                        RedirectStandardOutput = true, CreateNoWindow = true });
        var blank = new byte[0];
        try
        {
            var a = Exchange(1, blank);
            Check(a.Mode == 1 && a.Capacity == 1272 && !a.Custom, "startup");
            Exchange(32, blank);
            var b = new byte[2].Concat(song.Take(12)).ToArray();
            var s = Exchange(33, b);
            Check(Exchange(33, b, 1, true).Free == s.Free, "replay");
            for (int i = 0; i < 4; i++)
                Check(Exchange(35, blank, 100).Mode == 2, "heartbeat");
            Check(Exchange(2, blank, 351).Mode == 0, "timeout");
            uint hash = Frames.Hash(song);
            Exchange(
                48,
                BitConverter.GetBytes((ushort)(song.Length / 4)).Concat(BitConverter.GetBytes(hash)).ToArray());
            for (int i = 0; i < song.Length; i += 252)
                Exchange(49, BitConverter.GetBytes((ushort)i).Concat(song.Skip(i).Take(252)).ToArray());
            Check(Exchange(50, blank).Hash == hash, "commit");
            var loaded = Exchange(1, blank, uint.MaxValue);
            Check(loaded.Custom && loaded.Count * 4 == song.Length && loaded.Hash == hash, "reload");
            Exchange(20, new byte[] { 22 });
            Exchange(21, new byte[] { 2 });
            Exchange(22, blank);
            loaded = Exchange(1, blank, uint.MaxValue);
            Check(loaded.Minutes == 2 && loaded.Level == 22, "save");
            Check(Exchange(2, blank, 120000).Mode == 0, "timer");
            Console.WriteLine("PASS C# <-> C: handshake, heartbeat, disconnect, retry, chunked write, reboot, " +
                              "settings, timeout");
        }
        finally
        {
            sim.StandardInput.Close();
            sim.WaitForExit(1000);
            sim.Dispose();
        }
    }
    static void MidiTest()
    {
        // 轨 0 在第 2 拍将速度减半。轨 1 有和弦、运行状态和力度为零的收音。
        byte[] tempo = { 0, 255, 81, 3, 7, 161, 32, 96, 255, 81, 3, 15, 66, 64, 0, 255, 47, 0 };
        byte[] melody = { 0, 144, 60, 50, 0, 67, 100, 96, 60, 0, 0, 67, 0, 0, 69, 99, 96, 69, 0, 0, 255, 47, 0 };
        using (var w = new BinaryWriter(File.Create(@"build\sample.mid")))
        {
            w.Write(Encoding.ASCII.GetBytes("MThd"));
            w.Write(new byte[] { 0, 0, 0, 6, 0, 1, 0, 2, 0, 96 });
            foreach (var a in new[] { tempo, melody })
            {
                w.Write(Encoding.ASCII.GetBytes("MTrk"));
                w.Write(new byte[] { 0, 0, 0, (byte)a.Length });
                w.Write(a);
            }
        }
        int overlaps;
        var midi = new Midi(@"build\sample.mid").Extract(16, out overlaps);
        Check(overlaps == 1 && midi.Notes.Count == 2 && midi.Notes[0].Key == 67 && midi.Duration == 1500 &&
                  midi.Notes[1].Start == 500,
              "MIDI tempo");
    }
    static void MidiMotorTest()
    {
        // PPQ=100，默认每拍 500 ms。右手两处休止有 5 ms 碎音和 150 ms 伴奏可选。
        byte[] right = { 0,255,3,10,82,105,103,104,116,32,72,97,110,100,
                         0,144,60,80,20,128,60,0,10,144,64,80,20,128,64,0,
                         40,144,67,80,20,128,67,0,0,255,47,0 };
        byte[] left = { 0,255,3,9,76,101,102,116,32,72,97,110,100,
                        20,145,36,100,1,129,36,0,29,145,40,90,30,129,40,0,0,255,47,0 };
        using (var w = new BinaryWriter(File.Create(@"build\motor-midi.mid")))
        {
            w.Write(Encoding.ASCII.GetBytes("MThd"));
            w.Write(new byte[] { 0,0,0,6,0,1,0,2,0,100 });
            foreach (var a in new[] { right, left })
            {
                w.Write(Encoding.ASCII.GetBytes("MTrk"));
                w.Write(new byte[] { 0,0,0,(byte)a.Length });
                w.Write(a);
            }
        }
        var midi = new Midi(@"build\motor-midi.mid");
        int overlaps;
        string source;
        var raw = midi.Extract(-1, out overlaps);
        var motor = midi.ExtractMotor(-1, out overlaps, out source);
        Check(raw.Notes.Any(n => n.Length == 5) && source.Contains("Right Hand"), "automatic melody selection");
        Check(motor.Notes.Count == 4 && motor.Notes.All(n => n.Length >= 80) && motor.Duration == raw.Duration,
              "filter short accompaniment fragments, preserve length");
        Check(motor.Notes.Any(n => n.Start == 250) && motor.Notes.Any(n => n.Start == 450) &&
              !motor.NeedsMotorRangeFit && motor.Notes.Max(n => n.Velocity) == 127, "motor MIDI optimization");
        Check(motor.Encode(true).Length < raw.Encode(false).Length, "motor MIDI record reduction");
        Console.WriteLine("PASS motor MIDI: auto melody, accompaniment gaps, articulation, velocity and octave fit");
    }
    static void MotorRangeTest()
    {
        // D2 与较高音符的整体移调：整八度适配可以保留旋律的全部相对音程。
        var low = Score.Parse("1 5 1'", 120, 38);
        int shift, folded;
        Check(low.FitMotorRange(out shift, out folded) == 3 && shift == 24 && folded == 0 &&
                  low.Notes.Select(n => n.Key).SequenceEqual(new[] { 62, 69, 74 }), "low octave fit");
        var high = Score.Parse("1 7 1'", 120, 100);
        Check(high.FitMotorRange(out shift, out folded) == 3 && shift == -24 && folded == 0, "high octave fit");
        var tight = Score.Parse("1 1'''", 120, 38);
        Check(tight.FitMotorRange(out shift, out folded) == 2 && shift == 17 && folded == 0 &&
                  tight.Notes[1].Key - tight.Notes[0].Key == 36, "fit by minimum semitone transposition");

        // 覆盖 MIDI 的完整音高范围，检查八度映射、节奏、力度、休止和重复适配的稳定性。
        var wide = new Score { Tail = 260 };
        for (int key = 0; key <= 127; key++)
            wide.Notes.Add(new Tone { Key = key, Start = key * 2, Length = 1, Velocity = key % 127 + 1 });
        var original = wide.Clone();
        int records = wide.Encode(false).Length;
        Check(wide.FitMotorRange(out shift, out folded) > 0 && folded > 0 && shift % 12 == 0, "wide octave fit");
        Check(!wide.NeedsMotorRangeFit && wide.Encode(true).Length == records && wide.Duration == original.Duration,
              "fit preserves length and record count");
        for (int i = 0; i < original.Notes.Count; i++)
        {
            Tone a = original.Notes[i], b = wide.Notes[i];
            Check(a.Key % 12 == b.Key % 12 && a.Start == b.Start && a.Length == b.Length && a.Velocity == b.Velocity,
                  "fit preserves pitch class, timing and velocity");
        }
        Check(wide.FitMotorRange(out shift, out folded) == 0 && shift == 0 && folded == 0, "fit idempotent");
        Console.WriteLine("PASS motor range: D2, high notes, full MIDI range, interval and rhythm preservation");
    }
    [STAThread]
    public static int Main()
    {
        try
        {
            MidiTest();
            MidiMotorTest();
            MotorRangeTest();
            var convertedMp3 = Mp3Checks.Run();
            var sample = Score.Parse("1 2 3 0", 120, 60);
            Check(sample.Duration == 2000 && sample.Encode(true).Length == 16 && sample.Audio().Length == 64044,
                  "score");
            sample.Save(@"build\round.rotor");
            Check(Score.Read(@"build\round.rotor").Encode(true).SequenceEqual(sample.Encode(true)), "roundtrip");
            bool invalid = false;
            try
            {
                Score.Parse("1 wrong", 120, 60);
            }
            catch
            {
                invalid = true;
            }
            Check(invalid, "invalid");
            var full = Score.Parse(string.Join(" ", Enumerable.Repeat("1 2 3 0", 300)), 240, 60);
            Check(full.Duration == 300000 && full.Encode(true).Length == 4800, "5 minute score");
            var longNote = new Score();
            longNote.Notes.Add(new Tone { Key = 69, Start = 0, Length = 65536, Velocity = 60 });
            var parts = longNote.Encode(true);
            Check(parts.Length == 8 && BitConverter.ToUInt16(parts, 2) == 65535 &&
                      BitConverter.ToUInt16(parts, 6) == 1,
                  "split duration");
            var high = Score.Parse("1'", 120, 90);
            invalid = false;
            try
            {
                high.Encode(true);
            }
            catch
            {
                invalid = true;
            }
            Check(invalid, "pitch range");
            Console.WriteLine("PASS 5 minute capacity, 65536 ms split, pitch limits");
            Console.WriteLine(
                "PASS desktop: MIDI tempo/running status/chords, notation, rests, PCM and project roundtrip");
            Wire(Score.Parse(string.Join(" ", Enumerable.Repeat("1 2 3 0", 256)), 240, 60).Encode(true));
            Wire(convertedMp3.Encode(true));
            LinkChecks.Run();
            Application.EnableVisualStyles();
            using (var win = new MainWindow())
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-16000, -16000);
                win.ShowInTaskbar = false;
                win.Show();
                Application.DoEvents();
                var roll = win.Controls.OfType<Roll>().First();
                Check(roll.Song.Notes.Count == 25, "birthday");
                var slider = win.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<TrackBar>()).Single();
                Check(slider.Minimum == 0 && slider.Maximum == 100 && slider.Value == 50 &&
                      slider.Parent.Controls.OfType<Label>().Any(l => l.Text == "50 / 100"), "volume midpoint");
                Check(!win.ShouldWarnVolume(70) && win.ShouldWarnVolume(71) && !win.ShouldWarnVolume(100) &&
                      !win.ShouldWarnVolume(70) && win.ShouldWarnVolume(71), "high volume warning crossing");
                slider.Value = 71;
                Check(slider.Parent.Controls.OfType<Label>().Any(l => l.Text == "71 / 100" && l.ForeColor == Color.Firebrick),
                      "high volume warning readout");
                slider.Value = 50;
                roll.Song.Save(@"build\Birthday.rotor");
                File.WriteAllBytes(@"build\Birthday.wav", roll.Song.Audio().ToArray());
                using (var bitmap = new Bitmap(win.Width, win.Height))
                {
                    win.DrawToBitmap(bitmap, new Rectangle(Point.Empty, win.Size));
                    bitmap.Save(@"build\screen.png");
                }
                var buttons = win.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Button>()).ToList();
                Check(!roll.Visible && buttons.First(b => b.Text == "导入 MIDI").Visible &&
                      buttons.First(b => b.Text == "导入 MP3").Visible &&
                      buttons.First(b => b.Text == "音频转 MP3").Visible, "player page");
                Check(!buttons.First(b => b.Text == "应用简谱").Visible, "editor controls hidden on player page");
                Check(!buttons.First(b => b.Text == "写入并播放").Enabled, "offline");
                buttons.First(b => b.Text == "乐谱编辑").PerformClick();
                Application.DoEvents();
                Check(roll.Visible && buttons.First(b => b.Text == "应用简谱").Visible, "editor page");
                using (var bitmap = new Bitmap(win.Width, win.Height))
                {
                    win.DrawToBitmap(bitmap, new Rectangle(Point.Empty, win.Size));
                    bitmap.Save(@"build\editor-screen.png");
                }
                int initial = roll.Song.Notes[0].Key;
                buttons.First(b => b.Text == "移调 +1").PerformClick();
                Check(roll.Song.Notes[0].Key == initial + 1, "transpose");
                buttons.First(b => b.Text == "播放器").PerformClick();
                Check(!roll.Visible && roll.Song.Notes[0].Key == initial + 1, "page switch preserves score");
                buttons.First(b => b.Text == "乐谱编辑").PerformClick();
                buttons.First(b => b.Text == "撤销").PerformClick();
                Check(roll.Song.Notes[0].Key == initial, "undo");
                win.Size = win.MinimumSize;
                Application.DoEvents();
                Check(roll.Height > 0 && roll.Width > 0, "editor minimum size");
                using (var bitmap = new Bitmap(win.Width, win.Height))
                {
                    win.DrawToBitmap(bitmap, new Rectangle(Point.Empty, win.Size));
                    bitmap.Save(@"build\editor-small.png");
                }
                buttons.First(b => b.Text == "播放器").PerformClick();
                using (var bitmap = new Bitmap(win.Width, win.Height))
                {
                    win.DrawToBitmap(bitmap, new Rectangle(Point.Empty, win.Size));
                    bitmap.Save(@"build\player-small.png");
                }
                buttons.First(b => b.Text == "乐谱编辑").PerformClick();
                roll.Song.Notes[0].Key = 38;
                buttons.First(b => b.Text == "自动适配音域").PerformClick();
                Check(!roll.Song.NeedsMotorRangeFit && roll.Song.Encode(true).Length > 0, "editor auto fit");
                buttons.First(b => b.Text == "撤销").PerformClick();
                Check(roll.Song.Notes[0].Key == 38, "undo auto fit");
                win.Hide();
            }
            using (var win = new MainWindow())
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-16000, -16000);
                win.ShowInTaskbar = false;
                win.Show();
                Application.DoEvents();
                string engine = Path.GetFullPath(@"dist\mp3");
                string output = Path.GetFullPath(@"build\界面转换输出.mp3");
                Check(win.ConvertAudioFile(Path.GetFullPath(@"build\待转换音乐.flac"), output, engine),
                      "FLAC to MP3 through the player conversion dialog");
                win.ImportMp3File(output, engine);
                var roll = win.Controls.OfType<Roll>().First();
                Check(Math.Abs(roll.Song.Duration - 8000) < 150 && !roll.Song.NeedsMotorRangeFit &&
                      roll.Song.Notes.Count >= 12, "MP3 import through player and progress dialog");
                Check(win.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Button>()).Any(b =>
                    b.Text == "切换旋律" && b.Visible), "MP3 alternative melody available");
                if (Mp3.HasSeparationModel(Path.GetFullPath(@"dist\mp3")))
                {
                    Check(win.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Label>()).Any(l =>
                        l.Text.Contains("Demucs 分轨")), "MP3 separation worked through the actual player entry point");
                    int[] expected = {72,74,76,79,77,76,74,72,76,79,81,79,77,74,72,72};
                    int hits = 0;
                    for (int i = 0; i < expected.Length; i++)
                    {
                        int time = i * 500 + 250;
                        Tone note = roll.Song.Notes.FirstOrDefault(n => n.Start <= time && n.End > time);
                        if (note != null && note.Key % 12 == expected[i] % 12) hits++;
                    }
                    Console.WriteLine("MP3 separated player fixture: {0}/16 pitch classes", hits);
                    Check(hits >= 12, "separated main melody retains known lead");
                }
                win.Hide();
            }
            Console.WriteLine("PASS WinForms: main window initialized and rendered");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
