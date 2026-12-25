using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Rotor;

static class Mp3Checks
{
    static void Check(bool pass, string msg)
    {
        if (!pass) throw new Exception("MP3: " + msg);
    }

    // 使用相同合奏生成多种封装，验证真实 MP3 编码、中文路径及后续转谱。
    static void CheckAudioConversion(string engine)
    {
        string source = Path.GetFullPath(@"build\合奏测试 1.mp3");
        string output = Path.GetFullPath(@"build\格式转换输出.mp3");
        var formats = new[] { new[] { "wav", "pcm_s16le" }, new[] { "flac", "flac" }, new[] { "m4a", "aac" },
            new[] { "aac", "aac" }, new[] { "ogg", "libvorbis" }, new[] { "opus", "libopus" },
            new[] { "wma", "wmav2" }, new[] { "aiff", "pcm_s16be" } };
        foreach (var format in formats)
        {
            string input = Path.GetFullPath(@"build\待转换音乐." + format[0]);
            using (var process = Process.Start(new ProcessStartInfo(Path.Combine(engine, "ffmpeg.exe"),
                "-nostdin -hide_banner -loglevel error -y -i \"" + source + "\" -c:a " + format[1] + " \"" + input + "\"")
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                process.WaitForExit();
                Check(process.ExitCode == 0, "generate " + format[0]);
            }
            AudioConvert.ToMp3(input, output, engine, CancellationToken.None);
            Score score = Mp3.Import(output, engine, CancellationToken.None, v => { });
            Check(Math.Abs(score.Duration - 8000) < 200 && score.Notes.Count >= 12,
                "converted " + format[0] + " is playable and importable");
            Console.WriteLine("PASS audio conversion {0} -> MP3 ({1} notes, {2} ms)", format[0], score.Notes.Count, score.Duration);
        }
        byte[] before = File.ReadAllBytes(output);
        string invalid = Path.GetFullPath(@"build\invalid-conversion.flac");
        File.WriteAllText(invalid, "not an audio file");
        bool refused = false;
        try { AudioConvert.ToMp3(invalid, output, engine, CancellationToken.None); }
        catch (IOException) { refused = true; }
        Check(refused && File.ReadAllBytes(output).SequenceEqual(before), "failed conversion preserves destination");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            bool cancelled = false;
            try { AudioConvert.ToMp3(source, output, engine, cancel.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && File.ReadAllBytes(output).SequenceEqual(before), "cancelled conversion preserves destination");
        }
        refused = false;
        try { AudioConvert.ToMp3(output, output, engine, CancellationToken.None); }
        catch (IOException) { refused = true; }
        Check(refused && File.ReadAllBytes(output).SequenceEqual(before), "conversion refuses identical input and output");
    }

    public static Score Run()
    {
        string engine = Path.GetFullPath(@"dist\mp3");
        CheckAudioConversion(engine);
        int[][] expected = {
            new[] {72,74,76,79,77,76,74,72,76,79,81,79,77,74,72,72},
            new[] {67,69,72,71,69,67,64,67,72,74,76,74,71,69,67,67}
        };
        for (int i = 0; i < expected.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            var score = Mp3.Import(Path.GetFullPath(@"build\合奏测试 " + (i + 1) + ".mp3"), engine,
                                   CancellationToken.None, value => { });
            int step = i == 0 ? 500 : 420;
            int correct = 0;
            for (int beat = 0; beat < 16; beat++)
            {
                int point = beat * step + step / 2;
                Tone note = score.Notes.FirstOrDefault(n => n.Start <= point && n.End > point);
                if (note != null && note.Key % 12 == expected[i][beat] % 12)
                    correct++;
            }
            Console.WriteLine("MP3 fixture {0}: {1}/16 pitch classes; {2} ms audio, {3} ms conversion", i + 1,
                              correct, score.Duration, watch.ElapsedMilliseconds);
            Check(correct >= 13, "mixed melody pitch accuracy");
            Check(Math.Abs(score.Duration - 16 * step) < 150 && !score.NeedsMotorRangeFit &&
                  Mp3.Records(score) == score.Encode(true).Length / 4, "duration, pitch range and record count");
        }

        // 音名正确但八度错误也会改变熟悉的旋律，验收完整的相对音程与原始节奏。
        int[] octaveKeys = {67,67,69,67,72,71,67,67,79,76,72,71,69,77,76,74};
        var octaveSong = new Score { Tail = 8000 };
        for (int i = 0; i < octaveKeys.Length; i++)
            octaveSong.Notes.Add(new Tone { Start = i * 500, Length = 470, Key = octaveKeys[i], Velocity = 120 });
        var mapped = Mp3.AdaptMelody(octaveSong);
        int octaveShift = mapped.Notes[0].Key - octaveKeys[0];
        Check(octaveShift % 12 == 0 && !mapped.NeedsMotorRangeFit &&
              mapped.Notes.Select(n => n.Key).SequenceEqual(octaveKeys.Select(k => k + octaveShift)) &&
              mapped.Notes.Select(n => n.Start).SequenceEqual(octaveSong.Notes.Select(n => n.Start)) &&
              mapped.Notes.Select(n => n.Length).SequenceEqual(octaveSong.Notes.Select(n => n.Length)),
              "global octave fit preserves melodic intervals, true octave leap and exact timing");
        var octaveAudio = Mp3.Import(Path.GetFullPath(@"build\八度旋律测试.mp3"), engine, CancellationToken.None, value => { });
        int octaveCorrect = 0;
        for (int i = 0; i < octaveKeys.Length; i++)
        {
            int point = i * 420 + 210;
            Tone note = octaveAudio.Notes.FirstOrDefault(n => n.Start <= point && n.End > point);
            if (note != null && (note.Key - octaveKeys[i]) % 12 == 0)
                octaveCorrect++;
        }
        var beforeLeap = octaveAudio.Notes.FirstOrDefault(n => n.Start <= 7 * 420 + 210 && n.End > 7 * 420 + 210);
        var afterLeap = octaveAudio.Notes.FirstOrDefault(n => n.Start <= 8 * 420 + 210 && n.End > 8 * 420 + 210);
        Check(octaveCorrect >= 14 && beforeLeap != null && afterLeap != null && afterLeap.Key - beforeLeap.Key == 12,
            "MP3 true octave step retained through decoding and pitch adaptation");

        var longWatch = Stopwatch.StartNew();
        var longSong = Mp3.Import(Path.GetFullPath(@"build\长曲测试.mp3"), engine, CancellationToken.None, value => { });
        var fittedLongSong = Mp3.Simplify(longSong, Mp3.Capacity, CancellationToken.None);
        Console.WriteLine("MP3 long fixture: {0} -> {1} records; {2} ms audio, {3} ms conversion", Mp3.Records(longSong),
                          Mp3.Records(fittedLongSong), fittedLongSong.Duration, longWatch.ElapsedMilliseconds);
        Check(Mp3.Records(longSong) > Mp3.Capacity && Mp3.Records(fittedLongSong) <= Mp3.Capacity &&
              fittedLongSong.Duration == longSong.Duration && Math.Abs(fittedLongSong.Duration - 368000) < 150,
              "long MP3 automatic simplification");

        // 极密乐谱需要删减次要音符；保持时间线，且记录计算必须与真实固件编码完全一致。
        var dense = new Score { Tail = 400000 };
        for (int i = 0; i < 2000; i++)
            dense.Notes.Add(new Tone { Start = i * 200, Length = i % 2 == 0 ? 65 : 180, Key = 72 + i % 7, Velocity = 120 });
        var simplified = Mp3.Simplify(dense, Mp3.Capacity, CancellationToken.None);
        Check(simplified.Duration == dense.Duration && dense.Notes.Count == 2000 &&
              Mp3.Records(simplified) == simplified.Encode(true).Length / 4 && Mp3.Records(simplified) <= Mp3.Capacity,
              "automatic full-length simplification");
        var spaced = new Score { Tail = 1000000 };
        for (int i = 0; i < 1400; i++)
            spaced.Notes.Add(new Tone { Start = i * 700, Length = 210, Key = 67 + i % 5, Velocity = 120 });
        var full = Mp3.Simplify(spaced, Mp3.Capacity, CancellationToken.None);
        var clip = Mp3.LongestClip(full, 2000, Mp3.Capacity);
        Check(full.Duration == spaced.Duration && Mp3.Records(full) > Mp3.Capacity && clip.Notes.Count > 0 &&
              Mp3.Records(clip) == clip.Encode(true).Length / 4 && Mp3.Records(clip) <= Mp3.Capacity &&
              clip.Duration < full.Duration, "select bounded clip after simplification");
        var split = new Score { Tail = 200000 };
        split.Notes.Add(new Tone { Start = 65536, Length = 65536, Key = 81, Velocity = 100 });
        Check(Mp3.Records(split) == split.Encode(true).Length / 4, "long note and rest count");

        // 多乐器引擎漏掉整段时，快速模型负责补齐。优先保留主奏，不能产生重叠或缩短歌曲。
        var main = new Score { Tail = 5000 };
        main.Notes.Add(new Tone { Start = 2000, Length = 500, Key = 74, Velocity = 120 });
        main.Notes.Add(new Tone { Start = 3000, Length = 500, Key = 77, Velocity = 120 });
        var backup = new Score { Tail = 5000 };
        for (int i = 0; i < 10; i++)
            backup.Notes.Add(new Tone { Start = i * 500, Length = 480, Key = 81, Velocity = 120 });
        var combined = Mp3.MergeMelody(main, backup);
        Check(combined.Duration == 5000 && combined.Notes.Count >= 8 && combined.Notes.First().Start == 0 &&
              combined.Notes.Any(n => n.Start == 2000 && n.Key % 12 == 74 % 12) &&
              combined.Notes.Last().End >= 4950 && !combined.NeedsMotorRangeFit,
              "hybrid model fills missing phrases and retains lead");

        string invalid = Path.GetFullPath(@"build\invalid-audio.mp3");
        File.WriteAllText(invalid, "bad audio");
        bool refused = false;
        try { Mp3.Import(invalid, engine, CancellationToken.None, value => { }); }
        catch (Exception) { refused = true; }
        Check(refused, "invalid audio refused");
        refused = false;
        try { Mp3.Import(Path.GetFullPath(@"build\静音测试.mp3"), engine, CancellationToken.None, value => { }); }
        catch (Exception) { refused = true; }
        Check(refused, "silent audio refused");
        using (var cancel = new CancellationTokenSource())
        {
            bool cancelled = false;
            try
            {
                Mp3.Import(Path.GetFullPath(@"build\合奏测试 1.mp3"), engine, cancel.Token, v => cancel.Cancel());
            }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "background cancellation");
        }
        if (Mp3.HasSeparationModel(engine))
        {
            using (var cancel = new CancellationTokenSource())
            {
                bool cancelled = false;
                try
                {
                    string model;
                    string[] names;
                    Mp3.ImportAlternatives(Path.GetFullPath(@"build\合奏测试 1.mp3"), engine, cancel.Token,
                        v => { if (v > 0) cancel.Cancel(); }, out model, out names);
                }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled, "separation process cancellation");
            }
        }
        Console.WriteLine("PASS MP3: mixed instruments, Unicode paths, capacity, clipping, corrupt/silent audio and cancel");
        return fittedLongSong;
    }
}
