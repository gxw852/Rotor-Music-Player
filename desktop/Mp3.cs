using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Rotor
{
public sealed class Mp3
{
    const int Pitches = 88, Rest = Pitches, FirstKey = 21;
    public const int Capacity = 1272;
    public static readonly string[] MelodyNames = { "原旋律优先（推荐）", "偏高声部", "偏中声部", "快速识别（Basic Pitch）", "响度优先（适配电机）" };

    // 在隔离的本地进程中解码并识别，取消时终止推理，且始终清理临时结果。
    public static Score Import(string path, string engineDirectory, CancellationToken cancel, Action<int> progress)
    {
        return AdaptMelody(ImportCore(path, engineDirectory, cancel, progress, 1, false)[0]);
    }

    public static bool HasInstrumentModel(string folder)
    {
        return File.Exists(Path.Combine(folder, "TranscribeMulti.exe")) &&
               File.Exists(Path.Combine(folder, "muscriptor-small-f16.gguf"));
    }

    public static bool HasSeparationModel(string folder)
    {
        return File.Exists(Path.Combine(folder, "Separate.exe")) &&
               File.Exists(Path.Combine(folder, "htdemucs_6s_fp16weights.onnx"));
    }

    public static Score[] ImportAlternatives(string path, string engineDirectory, CancellationToken cancel,
                                             Action<int> progress, out string engineName)
    {
        string[] names;
        return ImportAlternatives(path, engineDirectory, cancel, progress, out engineName, out names);
    }

    public static Score[] ImportAlternatives(string path, string engineDirectory, CancellationToken cancel,
                                             Action<int> progress, out string engineName, out string[] names)
    {
        string separationError = null;
        if (HasSeparationModel(engineDirectory))
        {
            string temp = Path.Combine(Path.GetTempPath(), "rotor-stems-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                RunEngine(Path.Combine(engineDirectory, "Separate.exe"), engineDirectory, path, temp,
                          cancel, value => progress(value * 56 / 100));
                var results = AnalyzeSeparated(path, engineDirectory, temp, cancel, progress, out names);
                engineName = "Demucs 分轨 + 主旋律识别";
                return results;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { separationError = error.Message; }
            finally { Directory.Delete(temp, true); }
        }
        var direct = ImportDirect(path, engineDirectory, cancel, progress, out engineName);
        names = MelodyNames.Take(direct.Length).ToArray();
        if (separationError != null)
            engineName += "（分轨未完成，已采用直接识别）";
        return direct;
    }

    static Score[] ImportDirect(string path, string engineDirectory, CancellationToken cancel,
                                Action<int> progress, out string engineName)
    {
        engineName = "Basic Pitch 优化识别";
        bool hasMulti = HasInstrumentModel(engineDirectory);
        Score[] basic = null;
        try
        {
            basic = ImportCore(path, engineDirectory, cancel, v => progress(hasMulti ? v * 12 / 100 : v), 3, false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { if (!hasMulti) throw; }
        if (!hasMulti)
            return basic.Select(AdaptMelody).ToArray();
        try
        {
            var multi = ImportCore(path, engineDirectory, cancel, v => progress(12 + v * 84 / 100), 3, true);
            if (basic == null)
            {
                engineName = "MuScriptor 多乐器识别";
                return multi.Select(AdaptMelody).ToArray();
            }
            var merged = new Score[5];
            for (int i = 0; i < 3; i++)
            {
                Score raw = MergeMelodyRaw(multi[i], basic[i]);
                merged[i] = AdaptMelody(raw);
                if (i == 0)
                {
                    // 给用户保留靠近电机响度优势音区的方案，同时默认保留旋律的原始音程。
                    merged[4] = raw.Clone();
                    FitMelodyRegister(merged[4]);
                    merged[4].Validate();
                }
            }
            merged[3] = AdaptMelody(basic[0]);
            engineName = "MuScriptor + Basic Pitch 融合识别";
            progress(98);
            return merged;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (basic == null) throw;
            engineName = "Basic Pitch 优化识别（多乐器引擎未能完成）";
            progress(98);
            return basic.Select(AdaptMelody).ToArray();
        }
    }

    const int PhraseMs = 6000;
    sealed class StemTrack
    {
        public string Name;
        public Score Song;
        public Score ModelNotes;
        public double[] Energy;
        public bool Mixed, InstrumentModel;
    }

    // 从工作进程生成的标准 PCM WAV 计算每个乐句的实际声部能量，避免放大分轨泄漏的微弱伴奏。
    static double[] StemEnergy(string path)
    {
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            if (reader.BaseStream.Length < 44 || Encoding.ASCII.GetString(reader.ReadBytes(4)) != "RIFF")
                throw new Exception("分轨音频格式异常。");
            reader.BaseStream.Position = 22;
            if (reader.ReadUInt16() != 1 || reader.ReadInt32() != 44100)
                throw new Exception("分轨音频采样格式异常。");
            reader.BaseStream.Position = 34;
            if (reader.ReadUInt16() != 16 || Encoding.ASCII.GetString(reader.ReadBytes(4)) != "data")
                throw new Exception("分轨音频格式异常。");
            int data = reader.ReadInt32();
            if (data < 2 || (data & 1) != 0 || data != reader.BaseStream.Length - 44)
                throw new Exception("分轨音频长度异常。");
            var energy = new List<double>();
            const int samplesPerBlock = 44100 * PhraseMs / 1000;
            while (data > 0)
            {
                int count = Math.Min(data / 2, samplesPerBlock);
                var bytes = reader.ReadBytes(count * 2);
                if (bytes.Length != count * 2) throw new EndOfStreamException();
                double sum = 0;
                for (int i = 0; i < bytes.Length; i += 2)
                {
                    double value = (short)(bytes[i] | (bytes[i + 1] << 8)) / 32768.0;
                    sum += value * value;
                }
                energy.Add(Math.Sqrt(sum / count));
                data -= count * 2;
            }
            return energy.ToArray();
        }
    }

    static int FirstAfter(List<Tone> notes, int time)
    {
        int low = 0, high = notes.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (notes[mid].End <= time) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    static IEnumerable<Tone> InPhrase(Score song, int from, int to)
    {
        for (int i = FirstAfter(song.Notes, from); i < song.Notes.Count && song.Notes[i].Start < to; i++)
            yield return song.Notes[i];
    }

    static double PhraseRank(StemTrack track, Score reference, int block, int from, int to, double strongest)
    {
        double energy = block < track.Energy.Length ? track.Energy[block] : 0;
        if (energy < Math.Max(0.00015, strongest * 0.06)) return -4;
        var notes = InPhrase(track.Song, from, to).ToArray();
        if (notes.Length == 0) return -4;
        int active = notes.Sum(n => Math.Min(n.End, to) - Math.Max(n.Start, from));
        double coverage = (double)active / (to - from);
        double density = notes.Length * 1000.0 / Math.Max(1, active);
        double small = notes.Count(n => n.Length < 110) / (double)notes.Length;
        double agreement = 0;
        if (!track.Mixed)
        {
            int matched = 0;
            foreach (Tone note in notes)
            {
                int start = Math.Max(from, note.Start), end = Math.Min(to, note.End);
                foreach (Tone other in InPhrase(reference, start, end))
                    if (note.Key % 12 == other.Key % 12)
                        matched += Math.Min(end, other.End) - Math.Max(start, other.Start);
            }
            agreement = (double)matched / Math.Max(1, active);
        }
        // 长音覆盖、适当的音符活动和实际声部能量共同决定优先级；跨模型一致的旋律更可信。
        double modelCoverage = track.ModelNotes == null ? 0 : InPhrase(track.ModelNotes, from, to)
            .Sum(n => Math.Min(n.End, to) - Math.Max(n.Start, from)) / (double)(to - from);
        return 1.3 * coverage + Math.Sqrt(Math.Min(1, energy / Math.Max(0.00015, strongest))) +
            0.15 * Math.Min(5, density) - 0.60 * small + 0.50 * agreement +
            (track.InstrumentModel ? 0.20 + 1.15 * modelCoverage : track.Mixed ? -0.12 : 0);
    }

    static int CutCost(Score song, int time)
    {
        int index = FirstAfter(song.Notes, time);
        if (index >= song.Notes.Count || song.Notes[index].Start >= time) return 0;
        Tone note = song.Notes[index];
        return Math.Min(time - note.Start, note.End - time);
    }

    // 按六秒乐句动态规划选择一个声部。切换成本抑制在声部间频繁跳转，边界尽量贴近自然起音或休止。
    static Score SelectStemPhrases(List<StemTrack> tracks, CancellationToken cancel)
    {
        int duration = tracks[0].Song.Duration, blocks = (duration + PhraseMs - 1) / PhraseMs;
        int count = tracks.Count;
        var back = new int[blocks, count];
        var previous = new double[count];
        for (int block = 0; block < blocks; block++)
        {
            cancel.ThrowIfCancellationRequested();
            int from = block * PhraseMs, to = Math.Min(duration, from + PhraseMs);
            double strongest = tracks.Where(t => !t.Mixed && block < t.Energy.Length)
                .Select(t => t.Energy[block]).DefaultIfEmpty(0).Max();
            if (strongest < 0.00015 && block < tracks[0].Energy.Length) strongest = tracks[0].Energy[block];
            var next = new double[count];
            for (int t = 0; t < count; t++)
            {
                double rank = PhraseRank(tracks[t], tracks[0].Song, block, from, to, strongest);
                int best = 0;
                double bestValue = double.NegativeInfinity;
                for (int p = 0; p < count; p++)
                {
                    double value = previous[p] - (block > 0 && p != t ? 0.70 : 0);
                    if (value > bestValue) { bestValue = value; best = p; }
                }
                back[block, t] = best;
                next[t] = bestValue + rank;
            }
            previous = next;
        }
        int current = Array.IndexOf(previous, previous.Max());
        var path = new int[blocks];
        for (int i = blocks - 1; i >= 0; i--)
        {
            path[i] = current;
            current = back[i, current];
        }
        var result = new Score { Tail = duration };
        int start = 0;
        for (int block = 0; block < blocks; block++)
        {
            if (block + 1 < blocks && path[block] == path[block + 1]) continue;
            Score source = tracks[path[block]].Song;
            int nominal = Math.Min(duration, (block + 1) * PhraseMs), end = nominal;
            if (block + 1 < blocks)
            {
                Score following = tracks[path[block + 1]].Song;
                double best = double.MaxValue;
                for (int t = Math.Max(start + 1, nominal - 300); t <= Math.Min(duration, nominal + 300); t += 20)
                {
                    double cost = CutCost(source, t) + CutCost(following, t) + Math.Abs(t - nominal) * 0.10;
                    if (cost < best) { best = cost; end = t; }
                }
            }
            foreach (Tone note in InPhrase(source, start, end))
            {
                int from = Math.Max(start, note.Start), to = Math.Min(end, note.End);
                if (to - from >= 55)
                    result.Notes.Add(new Tone { Start = from, Length = to - from, Key = note.Key, Velocity = note.Velocity });
            }
            start = end;
        }
        if (result.Notes.Count == 0) return tracks[0].Song.Clone();
        JoinGaps(result, 35, false);
        result.Validate();
        return result;
    }

    static void AddCandidate(List<Score> scores, List<string> names, Score score, string name)
    {
        if (scores.Any(s => s.Notes.Count == score.Notes.Count && s.Notes.Zip(score.Notes,
            (a, b) => a.Key == b.Key && a.Start == b.Start && a.Length == b.Length).All(equal => equal))) return;
        scores.Add(score);
        names.Add(name);
    }

    // 分轨后逐声部转谱。默认按乐句组合主奏，保留干净混音和独立乐器的试听候选。
    static Score[] AnalyzeSeparated(string original, string engineDirectory, string temp, CancellationToken cancel,
                                    Action<int> progress, out string[] names)
    {
        string[] ids = { "other", "vocals", "guitar", "piano" };
        string[] labels = { "其他乐器（弦乐、管乐等）", "人声或类似音色", "吉他声部", "钢琴声部" };
        var rms = new Dictionary<string, double>();
        foreach (string line in File.ReadAllLines(Path.Combine(temp, "stems.txt")))
        {
            string[] parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            double value;
            if (parts.Length == 3 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                rms[parts[0]] = value;
        }
        string mixPath = Path.Combine(temp, "melodic.wav");
        var clean = ImportCore(mixPath, engineDirectory, cancel, v => progress(51 + v * 3 / 100), 3, false);
        var tracks = new List<StemTrack>();
        var mixed = new StemTrack { Name = "分轨混合主旋律", Song = clean[0], Energy = StemEnergy(mixPath), Mixed = true };
        tracks.Add(mixed);
        double maxRms = ids.Where(rms.ContainsKey).Select(id => rms[id]).DefaultIfEmpty(0).Max();
        for (int i = 0; i < ids.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            double strength;
            if (!rms.TryGetValue(ids[i], out strength) || strength < Math.Max(0.00015, maxRms * 0.065)) continue;
            int current = i;
            string file = Path.Combine(temp, ids[i] + ".wav");
            try
            {
                Score score = ImportCore(file, engineDirectory, cancel, v => progress(54 + current * 3 + v * 3 / 100), 1, false)[0];
                tracks.Add(new StemTrack { Name = labels[i], Song = score, Energy = StemEnergy(file) });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { } // 某个弱声部没有有效音符时继续处理其他声部。
        }
        Score[] multi = null;
        Score[] direct = null;
        double originalEnergy, removedEnergy;
        bool lowInterference = rms.TryGetValue("original", out originalEnergy) && originalEnergy > 0 &&
            rms.TryGetValue("removed", out removedEnergy) && removedEnergy < originalEnergy * 0.20;
        if (HasInstrumentModel(engineDirectory))
        {
            try
            {
                // 分轨后若几乎没有鼓与贝斯，直接使用原音的乐器模型，避免分离损伤真实八度或重复音。
                if (lowInterference)
                    direct = ImportCore(original, engineDirectory, cancel, v => progress(66 + v * 3 / 100), 3, false);
                multi = ImportCore(lowInterference ? original : mixPath, engineDirectory, cancel,
                    v => progress(69 + v * 23 / 100), 3, true);
                if (!lowInterference)
                {
                    mixed.Song = MergeMelodyRaw(multi[0], clean[0]);
                    mixed.InstrumentModel = true;
                    mixed.ModelNotes = multi[0];
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { }
        }
        // 按重叠同音估计声部之间的整体八度差，保留每个声部自身的旋律音程。
        foreach (StemTrack track in tracks.Where(t => !t.Mixed))
        {
            int shift = AlignOctave(mixed.Song, track.Song);
            foreach (Tone note in track.Song.Notes)
            {
                int key = note.Key + shift;
                while (key < 0) key += 12;
                while (key > 127) key -= 12;
                note.Key = key;
            }
        }
        var result = new List<Score>();
        var titles = new List<string>();
        Score selected = SelectStemPhrases(tracks, cancel);
        bool useOriginal = lowInterference && multi != null && direct != null;
        if (useOriginal)
        {
            // 原曲干净时保留双模型直接识别的候选；分轨结果仍可通过旋律切换试听。
            Score originalMelody = MergeMelodyRaw(multi[0], direct[0]);
            AddCandidate(result, titles, AdaptMelody(originalMelody), "清晰原曲主旋律（推荐）");
            AddCandidate(result, titles, AdaptMelody(selected), "分轨智能主旋律");
            selected = originalMelody;
        }
        else
            AddCandidate(result, titles, AdaptMelody(selected), "分轨智能主旋律（推荐）");
        AddCandidate(result, titles, AdaptMelody(mixed.Song), "分轨混合主旋律");
        if (multi != null)
        {
            Score[] companion = useOriginal ? direct : clean;
            string prefix = useOriginal ? "原曲" : "分轨";
            AddCandidate(result, titles, AdaptMelody(MergeMelodyRaw(multi[1], companion[1])), prefix + "偏高声部");
            AddCandidate(result, titles, AdaptMelody(MergeMelodyRaw(multi[2], companion[2])), prefix + "偏中声部");
        }
        foreach (StemTrack track in tracks.Where(t => !t.Mixed))
            AddCandidate(result, titles, AdaptMelody(track.Song), track.Name);
        try
        {
            if (direct == null)
                direct = ImportCore(original, engineDirectory, cancel, v => progress(93 + v * 4 / 100), 1, false);
            AddCandidate(result, titles, AdaptMelody(direct[0]), "原曲直接识别（对照）");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }
        var loud = selected.Clone();
        FitMelodyRegister(loud);
        AddCandidate(result, titles, loud, "响度优先（适配电机）");
        names = titles.ToArray();
        progress(98);
        return result.ToArray();
    }

    // 多乐器模型有时会漏掉整段难识别的配乐；使用另一模型补齐长空缺，保留已识别的主奏与原曲时间线。
    // 连续短休止保留，以免把和弦伴奏插入每个音符间。组合后再次平滑八度与发声音区。
    public static Score MergeMelody(Score instrument, Score basic)
    {
        return AdaptMelody(MergeMelodyRaw(instrument, basic));
    }

    // 重叠音符的音名一致但八度可能不同。以时间重叠量投票决定备选模型的整体八度，保持备选乐句内部音程。
    static int AlignOctave(Score instrument, Score basic)
    {
        var votes = new Dictionary<int, int>();
        int i = 0, j = 0;
        while (i < instrument.Notes.Count && j < basic.Notes.Count)
        {
            Tone a = instrument.Notes[i], b = basic.Notes[j];
            int duration = Math.Min(a.End, b.End) - Math.Max(a.Start, b.Start);
            int shift = a.Key - b.Key;
            if (duration >= 65 && shift % 12 == 0 && Math.Abs(shift) <= 36)
            {
                int value;
                votes.TryGetValue(shift, out value);
                votes[shift] = value + duration;
            }
            if (a.End <= b.End) i++;
            else j++;
        }
        if (votes.Count == 0)
            return 0;
        var best = votes.OrderByDescending(v => v.Value).ThenBy(v => Math.Abs(v.Key)).First();
        return best.Value >= 400 ? best.Key : 0;
    }

    static Score MergeMelodyRaw(Score instrument, Score basic)
    {
        var result = new Score { Tail = basic.Duration };
        int end = 0, index = 0;
        int backupShift = AlignOctave(instrument, basic);
        Action<int, int> fill = (from, to) =>
        {
            // 普通换气和节拍停顿保留，只有明显较长的识别空缺才从其他模型补入乐句。
            if (to - from < 600) return;
            while (index < basic.Notes.Count && basic.Notes[index].End <= from) index++;
            for (int i = index; i < basic.Notes.Count && basic.Notes[i].Start < to; i++)
            {
                Tone n = basic.Notes[i];
                int start = Math.Max(n.Start, from), finish = Math.Min(n.End, to);
                if (finish - start >= 80)
                {
                    int key = n.Key + backupShift;
                    while (key < 0) key += 12;
                    while (key > 127) key -= 12;
                    result.Notes.Add(new Tone { Start = start, Length = finish - start, Key = key, Velocity = n.Velocity });
                }
            }
        };
        foreach (Tone note in instrument.Notes)
        {
            int start = Math.Min(note.Start, result.Tail), finish = Math.Min(note.End, result.Tail);
            if (finish - start < 55) continue;
            fill(end, start);
            result.Notes.Add(new Tone { Start = start, Length = finish - start, Key = note.Key, Velocity = note.Velocity });
            end = finish;
        }
        fill(end, result.Tail);
        if (result.Notes.Count == 0)
            return basic.Clone();
        RemoveIsolatedSpikes(result);
        JoinGaps(result, 35, false);
        result.Validate();
        return result;
    }

    static Score[] ImportCore(string path, string engineDirectory, CancellationToken cancel, Action<int> progress,
                              int modes, bool instrumentModel)
    {
        string engine = Path.Combine(engineDirectory, instrumentModel ? "TranscribeMulti.exe" : "Transcribe.exe");
        if (!File.Exists(engine) || (!instrumentModel && (!File.Exists(Path.Combine(engineDirectory, "nmp.onnx")) ||
            !File.Exists(Path.Combine(engineDirectory, "onnxruntime.dll")))))
            throw new Exception("缺少 MP3 转谱组件，请使用完整发布目录。");
        cancel.ThrowIfCancellationRequested();
        string result = Path.Combine(Path.GetTempPath(), "rotor-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            RunEngine(engine, engineDirectory, path, result, cancel, progress);
            progress(91);
            return ReadMelody(result, cancel, progress, modes);
        }
        finally { if (File.Exists(result)) File.Delete(result); }
    }

    // 所有本地音频工作进程统一处理取消、退出码及标准输出中的进度。
    static void RunEngine(string engine, string folder, string input, string output,
                          CancellationToken cancel, Action<int> progress)
    {
        cancel.ThrowIfCancellationRequested();
        var errors = new StringBuilder();
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo(engine, "\"" + input + "\" \"" + output + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = folder
            };
            process.OutputDataReceived += (sender, e) =>
            {
                int value;
                if (int.TryParse(e.Data, out value) && value >= 0 && value <= 90) progress(value);
            };
            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data != null && errors.Length < 2000) errors.AppendLine(e.Data);
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                while (!process.WaitForExit(100)) cancel.ThrowIfCancellationRequested();
                process.WaitForExit();
                cancel.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                    throw new Exception("音频识别失败，请检查文件是否有效。\n" + errors.ToString().Trim());
            }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    process.WaitForExit();
                }
            }
        }
    }

    static Score[] ReadMelody(string path, CancellationToken cancel, Action<int> progress, int modes)
    {
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            string signature = Encoding.ASCII.GetString(reader.ReadBytes(4));
            if (signature == "RM01")
                return ReadInstrumentMelodies(reader, cancel, progress, modes);
            if (signature != "RP01")
                throw new Exception("转谱结果格式不正确。");
            int duration = reader.ReadInt32(), frames = reader.ReadInt32();
            if (duration <= 0 || duration > 1800000 || frames < 1 || frames > 160000 ||
                reader.BaseStream.Length != 12L + frames * Pitches * 2L)
                throw new Exception("转谱结果长度不正确。");
            byte[] values = reader.ReadBytes(frames * Pitches * 2);
            var scores = new Score[modes];
            for (int mode = 0; mode < modes; mode++)
            {
                int selectedMode = mode;
                try
                {
                    scores[mode] = SelectMelody(values, frames, duration, mode, cancel,
                        value => progress(91 + (selectedMode * 8 + value - 91) / modes));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    if (mode == 0) throw;
                    scores[mode] = scores[0].Clone();
                }
            }
            progress(98);
            return scores;
        }
    }

    class Voice
    {
        public int Program;
        public List<Tone> Source;
        public Score Song;
        public double Rank, MeanKey;
    }

    // MuScriptor 给出独立的乐器事件。先在各乐器内提取单音，再根据覆盖、乐句活动和音区挑选主奏。
    static Score[] ReadInstrumentMelodies(BinaryReader reader, CancellationToken cancel, Action<int> progress, int modes)
    {
        int duration = reader.ReadInt32(), count = reader.ReadInt32();
        if (duration <= 0 || duration > 1800000 || count < 1 || count > 100000 ||
            reader.BaseStream.Length != 12L + count * 16L)
            throw new Exception("多乐器转谱结果为空或长度异常。");
        var groups = new Dictionary<int, List<Tone>>();
        for (int i = 0; i < count; i++)
        {
            int from = reader.ReadInt32(), to = reader.ReadInt32(), key = reader.ReadInt32(), instrument = reader.ReadInt32();
            if (from < 0 || to > duration || key < 0 || key > 127 || instrument < 0 || instrument >= 128 || to - from < 55)
                continue;
            List<Tone> notes;
            if (!groups.TryGetValue(instrument, out notes))
                groups[instrument] = notes = new List<Tone>();
            notes.Add(new Tone { Start = from, Length = to - from, Key = key, Velocity = 120 });
        }
        var voices = new List<Voice>();
        foreach (var group in groups)
        {
            cancel.ThrowIfCancellationRequested();
            Score song = ExtractVoice(group.Value, duration, 0);
            if (song.Notes.Count == 0)
                continue;
            double active = song.Notes.Sum(n => (double)n.Length);
            double mean = song.Notes.Sum(n => n.Key * (double)n.Length) / active;
            double density = song.Notes.Count * 1000 / active;
            double polyphony = group.Value.Sum(n => (double)n.Length) / active;
            // 低音提琴、贝司和合成铺底通常充当伴奏，音域与节奏变化均纳入主奏评分。
            int program = group.Key;
            double role = (program >= 32 && program <= 39) || program == 43 || program == 58 ||
                (program >= 88 && program <= 95) ? -0.85 :
                ((program >= 40 && program <= 42) || (program >= 56 && program <= 79) ||
                (program >= 80 && program <= 87) ? 0.22 : 0);
            double rank = active / duration * 2.0 + Math.Min(4.0, density) * 0.18 +
                Math.Min(0.75, (mean - 52) * 0.033) + role - Math.Max(0, polyphony - 1.5) * 0.27;
            if (density < 0.65) rank -= 0.40;
            voices.Add(new Voice { Program = program, Source = group.Value, Song = song, Rank = rank, MeanKey = mean });
        }
        if (voices.Count == 0)
            throw new Exception("未找到有效乐器旋律。");
        var result = new Score[modes];
        var used = new HashSet<int>();
        for (int mode = 0; mode < modes; mode++)
        {
            cancel.ThrowIfCancellationRequested();
            var ordered = voices.OrderByDescending(v => v.Rank + (mode == 1 ? (v.MeanKey - 64) * 0.04 :
                mode == 2 ? -Math.Abs(v.MeanKey - 66) * 0.045 : 0)).ToList();
            Voice best = ordered[0];
            if (mode != 0 && used.Contains(best.Program))
                best = ordered.FirstOrDefault(v => !used.Contains(v.Program) && v.Rank >= ordered[0].Rank - 0.85) ?? best;
            used.Add(best.Program);
            Score lead = mode == 0 ? best.Song : ExtractVoice(best.Source, duration, mode);
            var joined = new Score { Tail = duration };
            int end = 0;
            foreach (Tone note in lead.Notes)
            {
                FillInstrumentGap(joined.Notes, voices, best.Program, end, note.Start);
                joined.Notes.Add(note.Copy());
                end = note.End;
            }
            FillInstrumentGap(joined.Notes, voices, best.Program, end, duration);
            RemoveIsolatedSpikes(joined);
            JoinGaps(joined, 35, false);
            joined.Validate();
            result[mode] = joined;
            progress(91 + 7 * (mode + 1) / modes);
        }
        return result;
    }

    static Score ExtractVoice(List<Tone> notes, int duration, int mode)
    {
        var changes = new SortedDictionary<int, List<Tone>>();
        foreach (Tone n in notes)
        {
            if (!changes.ContainsKey(n.Start)) changes[n.Start] = new List<Tone>();
            if (!changes.ContainsKey(n.End)) changes[n.End] = new List<Tone>();
            changes[n.Start].Add(n);
        }
        int[] times = changes.Keys.ToArray();
        var playing = new List<Tone>();
        var score = new Score { Tail = duration };
        Tone chosen = null;
        int lastKey = 67;
        for (int i = 0; i + 1 < times.Length; i++)
        {
            int time = times[i];
            playing.RemoveAll(n => n.End <= time);
            playing.AddRange(changes[time]);
            if (playing.Count == 0)
            {
                chosen = null;
                continue;
            }
            Tone best = null;
            double weight = double.NegativeInfinity;
            foreach (Tone n in playing)
            {
                // 同一乐器将旋律同时演奏在高低八度时，取上方的原旋律线，避免在齐奏的两个八度间反复跳转。
                if (playing.Any(o => o.Key > n.Key && (o.Key - n.Key) % 12 == 0 &&
                    Math.Abs(o.Start - n.Start) <= 40 && Math.Abs(o.End - n.End) <= 80))
                    continue;
                double register = mode == 2 ? -Math.Abs(n.Key - 67) * 0.24 : n.Key * (mode == 1 ? 0.25 : 0.18);
                double value = register - Math.Abs(n.Key - lastKey) * 0.16 + (n.Start == time ? 1.4 : 0) + (n == chosen ? 1.1 : 0);
                if (value > weight) { weight = value; best = n; }
            }
            int length = times[i + 1] - time;
            if (best == chosen)
                score.Notes.Last().Length += length;
            else
                score.Notes.Add(new Tone { Start = time, Length = length, Key = best.Key, Velocity = 120 });
            chosen = best;
            lastKey = best.Key;
        }
        score.Notes.RemoveAll(n => n.Length < 65);
        return score;
    }

    // 只在较长的主奏空隙里选择一个覆盖率高的乐器补齐乐句，避免在几毫秒间隙频繁切换乐器。
    static void FillInstrumentGap(List<Tone> output, List<Voice> voices, int program, int from, int to)
    {
        if (to - from < 600)
            return;
        List<Tone> best = null;
        double bestWeight = 0;
        foreach (Voice voice in voices.Where(v => v.Program != program))
        {
            List<Tone> notes = voice.Song.Notes;
            int lo = 0, hi = notes.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (notes[mid].End <= from) lo = mid + 1;
                else hi = mid;
            }
            var pieces = new List<Tone>();
            double active = 0;
            for (int i = lo; i < notes.Count && notes[i].Start < to; i++)
            {
                Tone n = notes[i];
                int start = Math.Max(n.Start, from), end = Math.Min(n.End, to);
                if (end - start < 90) continue;
                pieces.Add(new Tone { Start = start, Length = end - start, Key = n.Key, Velocity = n.Velocity });
                active += end - start;
            }
            double weight = active / (to - from) * Math.Max(0.25, 1.0 + voice.Rank * 0.5);
            if (weight > bestWeight) { best = pieces; bestWeight = weight; }
        }
        if (best != null)
            output.AddRange(best);
    }

    // 全曲动态规划：持续音有优势，在有明确起音时允许切换；同时惩罚不自然的大跳、低音伴奏和碎音。
    // 模型输出的是音高/起音激活，并不表示实测力度，因此输出统一使用电机适合的力度。
    static Score SelectMelody(byte[] data, int frames, int duration, int mode, CancellationToken cancel, Action<int> progress)
    {
        var back = new byte[frames * (Pitches + 1)];
        var prev = new float[Pitches + 1];
        var next = new float[Pitches + 1];
        var oldKeys = new int[Pitches + 1];
        var keys = new int[Pitches + 1];
        var lastAttack = Enumerable.Repeat(-1000, Pitches).ToArray();
        int oldCount = 1;
        oldKeys[0] = Rest;
        for (int frame = 0; frame < frames; frame++)
        {
            if ((frame & 255) == 0)
            {
                cancel.ThrowIfCancellationRequested();
                progress(91 + 7 * frame / frames);
            }
            int offset = frame * Pitches * 2;
            int peak = 0, highest = 0;
            for (int p = 0; p < Pitches; p++)
                peak = Math.Max(peak, data[offset + p]);
            // 找到可信的上方音区。低音伴奏很强时仍给高声部留下候选，避免只追随瞬间最大值。
            for (int p = 0; p < Pitches; p++)
                if (p + FirstKey <= 96 && data[offset + p] >= Math.Max(80, peak * 40 / 100))
                    highest = p + FirstKey;
            int count = 0;
            // 允许低音独奏和弱音候选，混音中则忽略相对很弱的谐波和伴奏残留。
            int threshold = Math.Max(43, peak * 24 / 100);
            for (int p = 0; p < Pitches; p++)
            {
                if (data[offset + Pitches + p] >= 135 && data[offset + p] >= 45)
                    lastAttack[p] = frame;
                if (data[offset + p] >= threshold || (data[offset + p] >= 32 && data[offset + Pitches + p] >= 155))
                    keys[count++] = p;
            }
            keys[count++] = Rest;
            float bestFrame = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                int p = keys[i];
                float onset = p == Rest ? 0 : data[offset + Pitches + p] / 255f;
                int key = p + FirstKey;
                // 持续音仍由绝对置信度决定，但对靠近旋律音区、近期有起音的音符增加权重。
                // 提供高声部和中声部两种偏好，用于混音中主奏与伴奏音量相近的曲目。
                float emission = 0.045f;
                if (p != Rest)
                {
                    float probability = data[offset + p] / 255f;
                    float fresh = Math.Max(0, 1f - (frame - lastAttack[p]) / 28f);
                    float register = mode == 2 ? -Math.Max(0, Math.Abs(key - 67) - 7) * 0.025f + 0.24f :
                        Math.Min(mode == 1 ? 0.57f : 0.36f, (key - 53) * (mode == 1 ? 0.035f : 0.022f)) -
                        Math.Max(0, key - 92) * 0.045f;
                    float belowLead = mode == 2 ? 0 : Math.Min(0.62f, Math.Max(0, highest - key - 8) * (mode == 1 ? 0.028f : 0.021f));
                    emission = ((float)Math.Sqrt(probability) - 0.50f) * 1.65f + register - belowLead + fresh * 0.30f;
                }
                float best = float.NegativeInfinity;
                int source = Rest;
                for (int j = 0; j < oldCount; j++)
                {
                    int q = oldKeys[j];
                    float transition = p == q ? 0 : p == Rest || q == Rest ? 0.60f :
                        0.95f + Math.Min(2.5f, Math.Abs(p - q) * 0.10f) + (onset < 0.25f ? 0.75f : 0f);
                    float value = prev[q] - transition + emission + (p == q ? 0 : onset * 1.0f);
                    if (value > best)
                    {
                        best = value;
                        source = q;
                    }
                }
                next[p] = best;
                back[frame * (Pitches + 1) + p] = (byte)source;
                bestFrame = Math.Max(bestFrame, best);
            }
            for (int i = 0; i < count; i++)
                next[keys[i]] -= bestFrame;
            var swapValues = prev; prev = next; next = swapValues;
            var swapKeys = oldKeys; oldKeys = keys; keys = swapKeys;
            oldCount = count;
        }
        int state = oldKeys[0];
        for (int i = 1; i < oldCount; i++)
            if (prev[oldKeys[i]] > prev[state])
                state = oldKeys[i];
        var melody = new byte[frames];
        for (int frame = frames - 1; frame >= 0; frame--)
        {
            melody[frame] = (byte)state;
            state = back[frame * (Pitches + 1) + state];
        }
        var score = new Score { Tail = duration };
        int start = 0;
        for (int frame = 1; frame <= frames; frame++)
        {
            int p = melody[start];
            bool repeat = false;
            if (frame < frames && p != Rest && melody[frame] == p && frame - start >= 9 && frame + 6 < frames)
            {
                int offset = frame * Pitches * 2 + Pitches + p;
                int onset = data[offset];
                repeat = onset >= 150 && data[offset - Pitches * 2] < 115 && data[offset + Pitches * 2] >= 110;
            }
            if (frame != frames && melody[frame] == p && !repeat)
                continue;
            int from = (int)Math.Round((double)start * duration / frames);
            int to = (int)Math.Round((double)frame * duration / frames);
            if (p != Rest && to - from >= 65)
                score.Notes.Add(new Tone { Start = from, Length = to - from, Key = p + FirstKey, Velocity = 120 });
            start = frame;
        }
        if (score.Notes.Count == 0)
            throw new Exception("未检测到清晰的旋律，请尝试其他纯音乐。");
        RemoveIsolatedSpikes(score);
        // 适当补齐极短间隙，防止连续音符出现不必要的停顿。长休止保持原曲节奏。
        JoinGaps(score, 35, false);
        score.Validate();
        progress(98);
        return score;
    }

    static int PitchDistance(int a, int b)
    {
        int distance = Math.Abs(a - b) % 12;
        return Math.Min(distance, 12 - distance);
    }

    // 极短的孤立八度错识别优先修正八度，不删除有明确节奏的短音。长音和真实的八度跳进保留。
    static void RemoveIsolatedSpikes(Score score)
    {
        var output = new List<Tone>();
        for (int i = 0; i < score.Notes.Count; i++)
        {
            Tone note = score.Notes[i];
            if (output.Count > 0 && i + 1 < score.Notes.Count && note.Length <= 100)
            {
                Tone a = output[output.Count - 1], b = score.Notes[i + 1];
                if (a.Length >= note.Length * 2 && b.Length >= note.Length * 2 &&
                    note.Start - a.End <= 75 && b.Start - note.End <= 75 &&
                    PitchDistance(a.Key, b.Key) <= 2 && Math.Abs(a.Key - note.Key) >= 7 &&
                    Math.Abs(b.Key - note.Key) >= 7)
                {
                    int target = (a.Key + b.Key) / 2;
                    int adjusted = note.Key + 12 * (int)Math.Round((target - note.Key) / 12.0);
                    if (adjusted >= 0 && adjusted <= 127 && Math.Abs(adjusted - target) <= 3)
                        note.Key = adjusted;
                }
            }
            output.Add(note);
        }
        score.Notes = output;
    }

    // 优先完整保留相对音程，包括真正的八度跳进。只在设备实际音域不足时对越界音做八度折叠。
    internal static Score AdaptMelody(Score raw)
    {
        var score = raw.Clone();
        score.Validate();
        int bestShift = 0;
        int bestOutside = int.MaxValue;
        double bestCost = double.MaxValue;
        for (int shift = -120; shift <= 120; shift += 12)
        {
            double cost = 0;
            int outside = 0;
            foreach (Tone n in score.Notes)
            {
                int key = n.Key + shift;
                int fitted = Score.MotorOctave(key);
                if (fitted != key) outside++;
                // 首先容纳所有原始音高，随后在可用的整体移调中靠近响度较高的音区。
                cost += (double)n.Length * (Math.Abs(fitted - 80) + (fitted != key ? 1000 : 0));
            }
            if (outside < bestOutside || (outside == bestOutside &&
                (cost < bestCost || (cost == bestCost && Math.Abs(shift) < Math.Abs(bestShift)))))
            {
                bestOutside = outside;
                bestCost = cost;
                bestShift = shift;
            }
        }
        foreach (Tone note in score.Notes)
            note.Key = Score.MotorOctave(note.Key + bestShift);
        score.Validate();
        return score;
    }

    // 每个候选音只变换整八度。用全曲路径避开无意义换八度，同时优先靠近响度较高的 D5～D6。
    static void FitMelodyRegister(Score score)
    {
        int count = score.Notes.Count;
        var choices = new int[count][];
        var back = new int[count][];
        double[] previous = null;
        for (int i = 0; i < count; i++)
        {
            Tone n = score.Notes[i];
            choices[i] = Enumerable.Range(67, 27).Where(k => k % 12 == n.Key % 12).ToArray();
            back[i] = new int[choices[i].Length];
            var cost = new double[choices[i].Length];
            for (int j = 0; j < choices[i].Length; j++)
            {
                int key = choices[i][j];
                double registerCost = Math.Abs(key - 80) * 0.12 + (key < 74 || key > 86 ? 1.4 : 0);
                if (i == 0)
                {
                    cost[j] = registerCost;
                    continue;
                }
                Tone before = score.Notes[i - 1];
                int interval = n.Key - before.Key;
                // 大跳常来自不同乐器或者同音的谐波，只折叠超过八度的音程。
                if (Math.Abs(interval) >= 12)
                    interval = ((interval + 6) % 12 + 12) % 12 - 6;
                double continuity = n.Start - before.End > 350 ? 0.30 : 1.0;
                double best = double.MaxValue;
                for (int k = 0; k < choices[i - 1].Length; k++)
                {
                    int change = key - choices[i - 1][k];
                    double transition = (Math.Abs(change) * 0.18 + Math.Max(0, Math.Abs(change) - 7) * 0.55 +
                                         Math.Min(12, Math.Abs(change - interval)) * 0.27) * continuity;
                    double value = previous[k] + transition + registerCost;
                    if (value < best)
                    {
                        best = value;
                        back[i][j] = k;
                    }
                }
                cost[j] = best;
            }
            previous = cost;
        }
        int choice = Array.IndexOf(previous, previous.Min());
        for (int i = count - 1; i >= 0; i--)
        {
            score.Notes[i].Key = choices[i][choice];
            choice = back[i][choice];
        }
    }

    public static int Records(Score score)
    {
        int count = 0, end = 0;
        foreach (Tone note in score.Notes)
        {
            count += Units(note.Start - end) + Units(note.Length);
            end = note.End;
        }
        return count + Units(Math.Max(score.Tail, end) - end);
    }

    static int Units(int length)
    {
        return (length + 65534) / 65535;
    }

    static void JoinGaps(Score score, int maximumGap, bool mergeSamePitch, int capacity = 0)
    {
        int remaining = Records(score) - capacity;
        var output = new List<Tone>();
        foreach (Tone note in score.Notes)
        {
            if (output.Count != 0 && remaining > 0)
            {
                Tone previous = output[output.Count - 1];
                int gap = note.Start - previous.End;
                if (gap <= maximumGap)
                {
                    int before = Units(previous.Length) + Units(gap);
                    if (mergeSamePitch && previous.Key == note.Key)
                    {
                        previous.Length = note.End - previous.Start;
                        remaining -= before + Units(note.Length) - Units(previous.Length);
                        continue;
                    }
                    if (gap > 0)
                    {
                        previous.Length += gap;
                        remaining -= before - Units(previous.Length);
                    }
                }
            }
            output.Add(note);
        }
        score.Notes = output;
    }

    // 容量不足时先减少休止，再优先合并短装饰音。保持曲目原有时间线，避免压缩整曲速度。
    public static Score Simplify(Score original, int capacity, CancellationToken cancel)
    {
        original.Validate();
        var score = original.Clone();
        score.Tail = original.Duration;
        foreach (int gap in new[] { 12, 35, 70, 110, 160 })
        {
            cancel.ThrowIfCancellationRequested();
            if (Records(score) <= capacity)
                return score;
            JoinGaps(score, gap, false, capacity);
        }
        // 休止优化不足时再合并相邻同音，避免仅为省少量空间丢掉原曲的重复起音。
        JoinGaps(score, 0, true, capacity);
        foreach (int limit in new[] { 110, 170, 260, 400, 600 })
        {
            cancel.ThrowIfCancellationRequested();
            int extra = Records(score) - capacity;
            if (extra <= 0)
                break;
            int gapLimit = Math.Min(220, Math.Max(100, limit / 2));
            var candidates = new List<Tuple<int, double>>();
            for (int i = 0; i + 1 < score.Notes.Count; i++)
            {
                Tone a = score.Notes[i], b = score.Notes[i + 1];
                int gap = b.Start - a.End;
                int length = Math.Min(a.Length, b.Length);
                if (length <= limit && gap <= gapLimit && b.End - a.Start <= limit * 2 + gapLimit)
                    candidates.Add(Tuple.Create(i, length * (1 + Math.Abs(a.Key - b.Key) / 24.0) + gap * 2.0));
            }
            var merged = new bool[score.Notes.Count];
            var removed = new bool[score.Notes.Count];
            foreach (var candidate in candidates.OrderBy(c => c.Item2))
            {
                int index = candidate.Item1;
                if (merged[index] || merged[index + 1])
                    continue;
                Tone a = score.Notes[index], b = score.Notes[index + 1];
                int gap = b.Start - a.End;
                if (b.Length > a.Length)
                {
                    a.Key = b.Key;
                    a.Velocity = b.Velocity;
                }
                a.Length = b.End - a.Start;
                merged[index] = merged[index + 1] = removed[index + 1] = true;
                extra -= gap > 0 ? 2 : 1;
                if (extra <= 0)
                    break;
            }
            score.Notes = score.Notes.Where((n, i) => !removed[i]).ToList();
        }
        score.Validate();
        return score;
    }

    public static Score Clip(Score score, int from, int to)
    {
        var segment = new Score { Tail = to - from };
        foreach (Tone note in score.Notes)
        {
            int start = Math.Max(from, note.Start), end = Math.Min(to, note.End);
            if (end > start)
                segment.Notes.Add(new Tone { Start = start - from, Length = end - start, Key = note.Key, Velocity = note.Velocity });
        }
        return segment;
    }

    // 选择起点后的最长可存储片段，按编码记录计数（包括长休止与长音符的分段）。
    public static Score LongestClip(Score score, int start, int capacity)
    {
        int low = start, high = score.Duration;
        while (low < high)
        {
            int mid = low + (high - low + 1) / 2;
            if (Records(Clip(score, start, mid)) <= capacity)
                low = mid;
            else
                high = mid - 1;
        }
        return Clip(score, start, low);
    }
}
}
