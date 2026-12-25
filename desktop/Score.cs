using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Rotor
{
public class Tone
{
    public int Start, Length, Key, Velocity;
    public int End
    {
        get {
            return Start + Length;
        }
    }
    public Tone Copy()
    {
        return (Tone)MemberwiseClone();
    }
}
public class Score
{
    public const int MinMotorKey = 55, MaxMotorKey = 96;
    public List<Tone> Notes = new List<Tone>();
    public int Tail;
    public bool NeedsMotorRangeFit
    {
        get { return Notes.Any(n => n.Key < MinMotorKey || n.Key > MaxMotorKey); }
    }
    public int Duration
    {
        get {
            return Math.Max(Tail, Notes.Count == 0 ? 0 : Notes.Max(x => x.End));
        }
    }
    public Score Clone()
    {
        return new Score { Tail = Tail, Notes = Notes.Select(n => n.Copy()).ToList() };
    }
    public static string Pitch(int k)
    {
        return new[] { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" }[k % 12] + (k / 12 - 1);
    }
    public static string Time(int t)
    {
        return (t / 60000).ToString("00") + ":" + (t / 1000 % 60).ToString("00");
    }
    // 保留音名，将越界音升降到最近的可用八度。
    public static int MotorOctave(int key)
    {
        while (key < MinMotorKey)
            key += 12;
        while (key > MaxMotorKey)
            key -= 12;
        return key;
    }
    // 保留绝对毫秒位置，空隙导出为休止。电脑工程允许超出电机音域，以便移调后再发送。
    public void Validate()
    {
        int prev = 0;
        Notes.Sort((a, b) => a.Start.CompareTo(b.Start));
        foreach (var t in Notes)
        {
            if (t.Start < prev || t.Length < 1 || t.Start > 1800000 || t.Length > 1800000 || t.End > 1800000 ||
                t.Key < 0 || t.Key > 127 || t.Velocity < 1 || t.Velocity > 127)
                throw new Exception("音符重叠或超出范围，请调整位置和时长（最长 30 分钟）。");
            prev = t.End;
        }
        if (Tail < 0 || Tail > 1800000 || Notes.Count > 50000)
            throw new Exception("工程超出编辑范围。");
    }
    // 自动适配电机音域。优先保持整首曲目的相对音程与原调，再对无法整体容纳的音符做八度调整。
    // 返回实际改变音高的音符数，另返回整体移调的半音数和整体移调后仍需单独调整的音符数。
    public int FitMotorRange(out int transpose, out int octaveAdjusted)
    {
        Validate();
        transpose = octaveAdjusted = 0;
        if (!NeedsMotorRangeFit)
            return 0;

        int lowest = Notes.Min(n => n.Key), highest = Notes.Max(n => n.Key);
        int minShift = MinMotorKey - lowest, maxShift = MaxMotorKey - highest;
        if (minShift <= maxShift)
        {
            // 若整个旋律可以容纳，优先找距离原音高最近的整八度移调。
            // 如果没有整数八度可用，选择最小的整体半音移调，避免改变旋律内部音程。
            int minOctave = (int)Math.Ceiling(minShift / 12.0) * 12;
            int maxOctave = (int)Math.Floor(maxShift / 12.0) * 12;
            transpose = minOctave <= maxOctave ? Math.Max(minOctave, Math.Min(0, maxOctave))
                                               : Math.Max(minShift, Math.Min(0, maxShift));
        }
        else
        {
            // 曲目跨度超过 41 个半音时，寻找让最多音符落在电机范围内的整体八度。
            // 并列时选择距离原音高最近的八度，减少对原曲的改动。
            int bestOutside = Notes.Count + 1;
            for (int shift = -120; shift <= 120; shift += 12)
            {
                int outside = Notes.Count(n => n.Key + shift < MinMotorKey || n.Key + shift > MaxMotorKey);
                if (outside < bestOutside || (outside == bestOutside && Math.Abs(shift) < Math.Abs(transpose)))
                {
                    bestOutside = outside;
                    transpose = shift;
                }
            }
        }

        int changed = 0;
        foreach (var n in Notes)
        {
            int key = n.Key + transpose;
            if (key < MinMotorKey || key > MaxMotorKey)
            {
                octaveAdjusted++;
                // 越界音逐次升降八度，保持音名一致；起点、时长、力度均继续使用原值。
                key = MotorOctave(key);
            }
            if (key != n.Key)
                changed++;
            n.Key = key;
        }
        return changed;
    }
    // 适配音域后比较整八度移调，尽量接近已试响的 D5～D6，同时惩罚单独跨八度的音符。
    public void OptimizeMotorRegister()
    {
        int transpose, folded;
        FitMotorRange(out transpose, out folded);
        int bestShift = 0;
        double bestCost = double.MaxValue;
        for (int shift = -48; shift <= 48; shift += 12)
        {
            double cost = 0;
            foreach (Tone note in Notes)
            {
                int shifted = note.Key + shift, fitted = MotorOctave(shifted);
                cost += (double)note.Length * (Math.Abs(fitted - 81) + Math.Abs(fitted - shifted));
            }
            if (cost < bestCost || (cost == bestCost && Math.Abs(shift) < Math.Abs(bestShift)))
            {
                bestCost = cost;
                bestShift = shift;
            }
        }
        foreach (Tone note in Notes)
            note.Key = MotorOctave(note.Key + bestShift);
    }
    static void Append(List<byte> b, int key, int vel, int length)
    {
        while (length > 0)
        {
            int d = Math.Min(65535, length);
            b.Add((byte)key);
            b.Add((byte)vel);
            b.Add((byte)d);
            b.Add((byte)(d >> 8));
            length -= d;
        }
    }
    public byte[] Encode(bool motor)
    {
        Validate();
        if (Notes.Count == 0)
            throw new Exception("请先添加旋律。");
        var b = new List<byte>();
        int last = 0;
        foreach (var t in Notes)
        {
            if (motor && (t.Key < MinMotorKey || t.Key > MaxMotorKey))
                throw new Exception(Time(t.Start) + " 的 " + Pitch(t.Key) + " 超出 G3–C7，请移调或编辑。");
            Append(b, 255, 0, t.Start - last);
            Append(b, t.Key, t.Velocity, t.Length);
            last = t.End;
        }
        Append(b, 255, 0, Duration - last);
        return b.ToArray();
    }
    public void Save(string path)
    {
        Validate();
        var s = new StringBuilder("ROTOR1 " + Tail + "\r\n");
        foreach (var t in Notes)
            s.AppendLine(t.Start + " " + t.Length + " " + t.Key + " " + t.Velocity);
        File.WriteAllText(path, s.ToString(), Encoding.UTF8);
    }
    public static Score Read(string path)
    {
        if (new FileInfo(path).Length > 4000000)
            throw new Exception("工程文件过大。");
        var lines = File.ReadAllLines(path);
        var s = new Score();
        if (lines.Length == 0 || !lines[0].StartsWith("ROTOR1 "))
            throw new Exception("工程头不匹配。");
        s.Tail = int.Parse(lines[0].Substring(7));
        foreach (string row in lines.Skip(1))
        {
            var a = row.Split(' ').Select(int.Parse).ToArray();
            if (a.Length != 4)
                throw new Exception("音符行格式不正确。");
            s.Notes.Add(new Tone { Start = a[0], Length = a[1], Key = a[2], Velocity = a[3] });
        }
        s.Validate();
        return s;
    }
    // 用累计拍数映射到毫秒，避免奇数速度时每个音的舍入误差累加。
    public static Score Parse(string text, int bpm, int root)
    {
        var s = new Score();
        double time = 0;
        int[] scale = { 0, 2, 4, 5, 7, 9, 11 };
        var pattern = new Regex(@"^([#b]?)([0-7])([,']*)(?:/([248]))?(\.?)$");
        foreach (Match m in Regex.Matches(text.Replace('|', ' '), @"\S+"))
        {
            string word = m.Value;
            int start = (int)Math.Round(time);
            if (word == "-" && start > 0)
            {
                time += 60000.0 / bpm;
                if (s.Notes.Count > 0 && s.Notes.Last().End == start)
                    s.Notes.Last().Length = (int)Math.Round(time) - s.Notes.Last().Start;
                continue;
            }
            var p = pattern.Match(word);
            if (!p.Success)
                throw new Exception("第 " + (m.Index + 1) + " 个字符附近无法解析 “" + word +
                                    "”。音符之间需有空格。");
            int degree = int.Parse(p.Groups[2].Value);
            time += 60000.0 / bpm / (p.Groups[4].Success ? int.Parse(p.Groups[4].Value) : 1) *
                    (p.Groups[5].Value == "." ? 1.5 : 1);
            if (time > 1800000)
                throw new Exception("简谱超过 30 分钟。");
            if (degree == 0)
                continue;
            int key = root + scale[degree - 1] +
                      (p.Groups[1].Value == "#"   ? 1
                       : p.Groups[1].Value == "b" ? -1
                                                  : 0);
            foreach (char c in p.Groups[3].Value)
                key += c == '\'' ? 12 : -12;
            s.Notes.Add(
                new Tone { Key = key, Velocity = 104, Start = start, Length = (int)Math.Round(time) - start });
        }
        s.Tail = (int)Math.Round(time);
        s.Validate();
        return s;
    }
    // 生成单声道 PCM，仅供节奏、音高试听；采用短包络减小爆音。
    public MemoryStream Audio()
    {
        Validate();
        if (Notes.Count == 0)
            throw new Exception("请先添加音符。");
        const int rate = 16000;
        int bytes = Duration * 32;
        var mem = new MemoryStream(44 + bytes);
        var w = new BinaryWriter(mem);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + bytes);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(bytes);
        mem.SetLength(bytes + 44);
        foreach (var n in Notes)
        {
            mem.Position = 44 + n.Start * 32;
            double step = 2 * Math.PI * 440 * Math.Pow(2, (n.Key - 69) / 12.0) / rate;
            int samples = n.Length * 16;
            for (int i = 0; i < samples; i++)
                w.Write((short)(Math.Sin(i * step) * n.Velocity * Math.Min(64, Math.Min(i, samples - 1 - i))));
        }
        mem.Position = 0;
        return mem;
    }
}
}
