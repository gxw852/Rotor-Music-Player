using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;

namespace Rotor
{
// 按轨道和通道配对起止事件。速度图独立于用户选轨，格式 1 中的指挥轨始终生效。
public sealed class Midi
{
    class Raw
    {
        public long From, To;
        public int Key, Vel, Part;
    }
    class Tempo
    {
        public long Tick;
        public int Us;
        public double Ms;
    }
    readonly List<Raw> raw = new List<Raw>();
    readonly List<Tempo> map = new List<Tempo> { new Tempo { Us = 500000 } };
    public readonly Dictionary<int, string> Parts = new Dictionary<int, string>();
    byte[] data;
    int at, limit, ppq;
    int Read()
    {
        if (at >= limit)
            throw new InvalidDataException("MIDI 数据不完整。");
        return data[at++];
    }
    int Word()
    {
        return (Read() << 8) | Read();
    }
    int Long()
    {
        return (Word() << 16) | Word();
    }
    int Var()
    {
        int n = 0;
        for (int i = 0; i < 4; i++)
        {
            int b = Read();
            n = (n << 7) | (b & 127);
            if (b < 128)
                return n;
        }
        throw new InvalidDataException("MIDI 变长数值越界。");
    }
    void Skip(int count)
    {
        if (count < 0 || count > limit - at)
            throw new InvalidDataException("MIDI 块长度错误。");
        at += count;
    }
    public Midi(string path)
    {
        if (new FileInfo(path).Length > 8000000)
            throw new Exception("MIDI 超过 8 MB。");
        data = File.ReadAllBytes(path);
        limit = data.Length;
        if (Long() != 0x4d546864)
            throw new Exception("缺少 MThd 文件头。");
        int len = Long(), fmt = Word(), tracks = Word();
        ppq = Word();
        if (len < 6 || fmt > 1 || tracks < 1 || tracks > 512 || ppq == 0 || ppq >= 32768)
            throw new Exception("仅支持 PPQ 计时的 MIDI 格式 0 / 1。");
        Skip(len - 6);
        for (int track = 0; track < tracks; track++)
        {
            if (Long() != 0x4d54726b)
                throw new Exception("缺少 MTrk 音轨。");
            int size = Long();
            if (size < 0 || size > limit - at)
                throw new Exception("音轨长度错误。");
            limit = at + size;
            Track(track);
            at = limit;
            limit = data.Length;
        }
        map = map.OrderBy(x => x.Tick).ToList();
        for (int i = 1; i < map.Count; i++)
        {
            Tempo prev = map[i - 1];
            map[i].Ms = prev.Ms + (map[i].Tick - prev.Tick) * (double)prev.Us / (ppq * 1000.0);
        }
        if (raw.Count == 0)
            throw new Exception("没有找到完整音符。");
    }
    void Track(int track)
    {
        var held = new Dictionary<int, Queue<Raw>>();
        int last = 0;
        long tick = 0;
        string name = "";
        while (at < limit)
        {
            tick += Var();
            int st = Read();
            if (st < 128)
            {
                if (last == 0)
                    throw new Exception("无效的运行状态。");
                at--;
                st = last;
            }
            if (st == 255)
            {
                int kind = Read(), len = Var();
                last = 0;
                if (kind == 81 && len == 3)
                {
                    int us = Read() * 65536 + Word();
                    if (us == 0 || map.Count > 50000)
                        throw new Exception("速度图错误。");
                    map.Add(new Tempo { Tick = tick, Us = us });
                }
                else
                {
                    int start = at;
                    Skip(len);
                    if (kind == 3 && len < 128)
                        name = Encoding.UTF8.GetString(data, start, len).Trim();
                    if (kind == 47)
                        break;
                }
                continue;
            }
            if (st == 240 || st == 247)
            {
                last = 0;
                Skip(Var());
                continue;
            }
            if (st >= 240)
                throw new Exception("不支持的 MIDI 事件。");
            last = st;
            int kindHi = st >> 4, ch = st & 15, key = Read(), vel = (kindHi == 12 || kindHi == 13) ? 0 : Read();
            if (key > 127 || vel > 127)
                throw new Exception("MIDI 音符越界。");
            int code = ch * 128 + key, part = track * 16 + ch;
            if (kindHi == 9 && vel != 0)
            {
                if (!held.ContainsKey(code))
                    held[code] = new Queue<Raw>();
                held[code].Enqueue(new Raw { From = tick, Key = key, Vel = vel, Part = part });
            }
            else if ((kindHi == 8 || kindHi == 9) && held.ContainsKey(code) && held[code].Count > 0)
            {
                Raw n = held[code].Dequeue();
                n.To = tick;
                if (n.To > n.From)
                {
                    if (raw.Count >= 100000)
                        throw new Exception("源音符太多，请先裁剪。");
                    raw.Add(n);
                    Parts[part] = string.Format("轨 {0}  /  通道 {1}   {2}", track + 1, ch + 1, name);
                }
            }
        }
    }
    int ToMs(long tick)
    {
        int a = 0, b = map.Count;
        while (b - a > 1)
        {
            int m = (a + b) / 2;
            if (map[m].Tick <= tick)
                a = m;
            else
                b = m;
        }
        var t = map[a];
        double ms = t.Ms + (tick - t.Tick) * (double)t.Us / (ppq * 1000.0);
        if (ms > 1800000)
            throw new Exception("文件长于 30 分钟。");
        return (int)Math.Round(ms);
    }
    // 按起止时间扫描重叠音，偏好旋律音区和相邻音，抑制伴奏的大跳。保留变速和休止。
    public Score Extract(int part, out int overlaps)
    {
        var changes = new SortedDictionary<int, List<Tone>>();
        foreach (var r in raw.Where(x => part < 0 ? x.Part % 16 != 9 : x.Part == part))
        {
            int start = ToMs(r.From), end = ToMs(r.To);
            if (end <= start)
                continue;
            if (!changes.ContainsKey(start))
                changes[start] = new List<Tone>();
            if (!changes.ContainsKey(end))
                changes[end] = new List<Tone>();
            changes[start].Add(new Tone { Start = start, Length = end - start, Key = r.Key, Velocity = r.Vel });
        }
        var s = new Score();
        var playing = new List<Tone>();
        int prev = 67;
        Tone chosen = null;
        overlaps = 0;
        int[] times = changes.Keys.ToArray();
        for (int i = 0; i + 1 < times.Length; i++)
        {
            int time = times[i], dur = times[i + 1] - time;
            playing.RemoveAll(x => x.End <= time);
            playing.AddRange(changes[time]);
            if (playing.Count == 0)
            {
                chosen = null;
                continue;
            }
            if (playing.Count > 512)
                throw new Exception("同一时刻声部过多。");
            if (playing.Count > 1)
                overlaps++;
            Tone best = null;
            int max = int.MinValue;
            foreach (var n in playing)
            {
                int weight = n.Key * 4 + n.Velocity - Math.Abs(n.Key - prev) * 2 -
                             (n.Key > 88 ? (n.Key - 88) * 6 : 0) + (n.Start == time ? 12 : 0);
                if (weight > max)
                {
                    max = weight;
                    best = n;
                }
            }
            if (chosen == best)
                s.Notes.Last().Length += dur;
            else
                s.Notes.Add(new Tone { Key = best.Key, Velocity = best.Velocity, Start = time, Length = dur });
            chosen = best;
            prev = best.Key;
        }
        if (s.Notes.Count == 0)
            throw new Exception("未找到可播放的旋律，请选取其他通道。");
        s.Validate();
        return s;
    }

    // 电机只能发出单音。优先选择旋律声部，避免在短暂的断奏空隙中切入低音伴奏。
    int MelodyPart()
    {
        var groups = raw.Where(n => n.Part % 16 != 9).GroupBy(n => n.Part).ToList();
        if (groups.Count == 0)
            throw new Exception("未找到非鼓声部，请手动选择音轨。");
        int minimum = Math.Min(8, groups.Max(g => g.Count()));
        return groups.Where(g => g.Count() >= minimum)
            .OrderByDescending(g => IsMelodyName(Parts[g.Key]))
            .ThenByDescending(g => g.Average(n => n.Key))
            .ThenByDescending(g => g.Count()).First().Key;
    }
    static bool IsMelodyName(string name)
    {
        name = name.ToLowerInvariant();
        return name.Contains("right hand") || name.Contains("melody") || name.Contains("lead") ||
               name.Contains("主旋律") || name.Contains("右手");
    }
    // 仅在较长的主旋律空隙中补入其他声部；片段至少 80 ms，并按八度靠近主旋律音区。
    static void FillGap(List<Tone> output, List<Tone> backing, ref int index, int from, int to, int target)
    {
        if (to - from < 100)
            return;
        while (index < backing.Count && backing[index].End <= from)
            index++;
        for (int i = index; i < backing.Count && backing[i].Start < to; i++)
        {
            Tone n = backing[i];
            int start = Math.Max(from, n.Start), end = Math.Min(to, n.End);
            if (end - start < 80)
                continue;
            int key = n.Key;
            while (key < target - 6 && key <= 115)
                key += 12;
            while (key > target + 6 && key >= 12)
                key -= 12;
            output.Add(new Tone { Start = start, Length = end - start, Key = key, Velocity = n.Velocity });
        }
    }

    public Score ExtractMotor(int part, out int overlaps, out string source)
    {
        int mainPart = part < 0 ? MelodyPart() : part;
        Score score = Extract(mainPart, out overlaps);
        source = Parts[mainPart];
        if (part < 0 && raw.Any(n => n.Part != mainPart && n.Part % 16 != 9))
        {
            int allOverlaps;
            Score all = Extract(-1, out allOverlaps);
            overlaps = allOverlaps;
            var merged = new List<Tone>();
            int index = 0, end = 0, previous = score.Notes[0].Key;
            foreach (Tone note in score.Notes)
            {
                FillGap(merged, all.Notes, ref index, end, note.Start, (previous + note.Key) / 2);
                merged.Add(note);
                end = note.End;
                previous = note.Key;
            }
            FillGap(merged, all.Notes, ref index, end, all.Duration, previous);
            score.Notes = merged;
            score.Tail = all.Duration;
        }

        // 缩短短断奏间隙，不改变后续音符起点或较长休止；相邻音之间仍有固件自身的收音包络。
        for (int i = 1; i < score.Notes.Count; i++)
        {
            Tone previous = score.Notes[i - 1];
            int gap = score.Notes[i].Start - previous.End;
            if (gap > 0 && gap <= 60)
                previous.Length += gap <= 8 ? gap : gap - 8;
        }

        // 按比例归一化力度，保留曲目内强弱关系，并将音区尽量放到实机已试响的频段附近。
        int maxVelocity = score.Notes.Max(n => n.Velocity);
        foreach (Tone note in score.Notes)
            note.Velocity = Math.Max(1, (note.Velocity * 127 + maxVelocity / 2) / maxVelocity);
        score.OptimizeMotorRegister();

        // 接近 Flash 记录上限时，优先消除已经很短的发声间隔，减少休止记录；不删除旋律音符。
        if (score.Encode(true).Length / 4 > 1272)
        {
            for (int i = 1; i < score.Notes.Count; i++)
            {
                Tone previous = score.Notes[i - 1];
                int gap = score.Notes[i].Start - previous.End;
                if (gap > 0 && gap <= 12)
                    previous.Length += gap;
            }
        }
        score.Validate();
        return score;
    }
}
}
