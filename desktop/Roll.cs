using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Collections.Generic;

namespace Rotor
{
public sealed class Roll : ScrollableControl
{
    public Score Song = new Score();
    public Tone Selected;
    public int Grid = 125, Position = -1;
    public float ScaleX = 0.13f;
    public float DpiScale = 1f;
    // 绘制、滚动与鼠标坐标统一使用屏幕像素，缩放显示时保持编辑位置一致。
    int H { get { return Px(22); } }
    int L { get { return Px(66); } }
    int TopBar { get { return Px(32); } }
    float PixelsPerMs { get { return ScaleX * DpiScale; } }
    int high = Score.MaxMotorKey, low = Score.MinMotorKey;
    Score before;
    Tone original;
    int downX, downY;
    bool resize, drag;
    public Action<Score> Changed;
    public Action Selection;
    public Roll()
    {
        DoubleBuffered = true;
        AutoScroll = true;
        BackColor = Color.White;
        TabStop = true;
        Font = new Font("Microsoft YaHei UI", 10);
    }
    int Px(int logical)
    {
        return (int)Math.Round(logical * DpiScale);
    }
    public void RefreshBounds(bool center)
    {
        high = Math.Max(Score.MaxMotorKey, Song.Notes.Select(n => n.Key).DefaultIfEmpty(Score.MaxMotorKey).Max());
        low = Math.Min(Score.MinMotorKey, Song.Notes.Select(n => n.Key).DefaultIfEmpty(Score.MinMotorKey).Min());
        AutoScrollMinSize = new Size((int)(PixelsPerMs * Song.Duration) + Px(850), TopBar + H * (high - low + 1));
        if (center)
        {
            // 优先将整段旋律的音域置于画面中央，方便查看高低音符。
            int min = Song.Notes.Select(t => t.Key).DefaultIfEmpty(66).Min();
            int max = Song.Notes.Select(t => t.Key).DefaultIfEmpty(66).Max();
            int middle = (min + max) / 2;
            AutoScrollPosition = new Point(0, Math.Max(0, (high - middle) * H + H / 2 - (ClientSize.Height - TopBar) / 2));
        }
        Invalidate();
    }
    public void CursorAt(int ms)
    {
        Position = ms;
        float x = ms * PixelsPerMs;
        if (ms >= 0 && (x + AutoScrollPosition.X > Width - Px(110) || x + AutoScrollPosition.X < 0))
            AutoScrollPosition = new Point((int)x, -AutoScrollPosition.Y);
        Invalidate();
    }
    protected override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int x0 = L + AutoScrollPosition.X, y0 = TopBar + AutoScrollPosition.Y;
        using (var dark = new SolidBrush(Color.FromArgb(36, 53, 78))) using (
            var mint = new SolidBrush(Color.FromArgb(
                15, 142, 123))) using (var selected =
                                           new SolidBrush(Color.FromArgb(
                                               49, 86,
                                               198))) using (var stripe =
                                                                 new SolidBrush(Color.FromArgb(
                                                                     242, 246,
                                                                     251))) using (var line =
                                                                                       new Pen(Color.FromArgb(
                                                                                           222, 229, 237)))
        {
            for (int k = high; k >= low; k--)
            {
                int y = y0 + (high - k) * H;
                if (y < -H || y > Height)
                    continue;
                if (Score.Pitch(k).Contains("#"))
                    g.FillRectangle(stripe, 0, y, Width, H);
                g.DrawLine(line, 0, y + H - 1, Width, y + H - 1);
            }
            int unit = ScaleX < 0.065 ? 2000 : 1000;
            for (int i = Math.Max(0, (L - x0) / unitToPixel(unit));; i++)
            {
                int x = x0 + (int)(i * unit * PixelsPerMs);
                if (x >= Width)
                    break;
                g.DrawLine(line, x, TopBar, x, Height);
            }
            foreach (var n in Song.Notes)
            {
                float x = x0 + n.Start * PixelsPerMs, y = y0 + (high - n.Key) * H,
                      w = Math.Max(Px(3), n.Length * PixelsPerMs - Px(1));
                if (x + w < L || x > Width || y + H < TopBar || y > Height)
                    continue;
                g.FillRectangle(n.Key < Score.MinMotorKey || n.Key > Score.MaxMotorKey ? Brushes.IndianRed
                                                                                     : (n == Selected ? selected : mint),
                                x, y + Px(1), w, H - Px(2));
                if (w > Px(39))
                    g.DrawString(Score.Pitch(n.Key), Font, Brushes.White, x + Px(3), y + Px(1));
            }
            if (Position >= 0)
                g.DrawLine(Pens.OrangeRed, x0 + Position * PixelsPerMs, 0, x0 + Position * PixelsPerMs, Height);
            g.FillRectangle(Brushes.White, 0, 0, L, Height);
            for (int k = high; k >= low; k--)
            {
                int y = y0 + (high - k) * H;
                if (y < -H || y > Height)
                    continue;
                if (Score.Pitch(k).Contains("#"))
                    g.FillRectangle(dark, 0, y, L - Px(7), H - Px(1));
                g.DrawString(Score.Pitch(k), Font, Score.Pitch(k).Contains("#") ? Brushes.White : dark, Px(8), y);
            }
            g.FillRectangle(stripe, 0, 0, Width, TopBar);
            for (int i = Math.Max(0, (L - x0) / unitToPixel(unit));; i++)
            {
                int x = x0 + (int)(i * unit * PixelsPerMs);
                if (x >= Width)
                    break;
                if (x >= L && x < ClientSize.Width - Px(48))
                    g.DrawString(Score.Time(i * unit), Font, dark, x, Px(6));
            }
            g.DrawString("音高", Font, dark, Px(6), Px(6));
        }
    }
    int unitToPixel(int unit)
    {
        return Math.Max(1, (int)(unit * PixelsPerMs));
    }
    int Snap(double ms)
    {
        return (int)Math.Round(ms / Grid) * Grid;
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.X < L || e.Y < TopBar)
            return;
        int x = e.X - L - AutoScrollPosition.X;
        int key = high - (e.Y - TopBar - AutoScrollPosition.Y) / H;
        if (key < low || key > high)
            return;
        Selected =
            Song.Notes.LastOrDefault(n => n.Key == key && x >= n.Start * PixelsPerMs && x <= n.End * PixelsPerMs + Px(2));
        if (e.Button == MouseButtons.Right)
        {
            Remove();
            return;
        }
        before = Song.Clone();
        downX = e.X;
        downY = e.Y;
        if (Selected == null)
        {
            Selected = new Tone { Key = key, Velocity = 100, Start = Snap(x / PixelsPerMs), Length = Grid * 2 };
            Song.Notes.Add(Selected);
        }
        resize = x >= Selected.End * PixelsPerMs - Px(7);
        original = Selected.Copy();
        Capture = drag = true;
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!drag || Selected == null)
            return;
        int d = Snap((e.X - downX) / PixelsPerMs);
        if (resize)
            Selected.Length = Math.Max(1, original.Length + d);
        else
        {
            Selected.Start = Math.Max(0, original.Start + d);
            Selected.Key = Math.Min(high, Math.Max(low, original.Key + (downY - e.Y) / H));
        }
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!drag)
            return;
        drag = Capture = false;
        if (before.Notes.Count != Song.Notes.Count || Selected.Start != original.Start ||
            Selected.Key != original.Key || Selected.Length != original.Length)
            Changed(before);
        else
            Selection();
    }
    public void Remove()
    {
        if (Selected == null)
            return;
        var old = Song.Clone();
        Song.Notes.Remove(Selected);
        Selected = null;
        Changed(old);
    }
}
}
