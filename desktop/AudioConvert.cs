using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Rotor
{
public static class AudioConvert
{
    public const string FileFilter = "音乐和音频文件|*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aif;*.aiff;*.alac;*.ape;*.ac3;*.amr;*.mp2;*.mka;*.wv;*.mp3|所有文件|*.*";

    // 使用本地 FFmpeg 解码首个音轨，统一输出 44.1 kHz、双声道、256 kbps MP3，便于后续转谱。
    public static void ToMp3(string source, string destination, string engineDirectory, CancellationToken cancel)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("输入和输出文件不能相同，请选择另一个保存位置。");
        if (!File.Exists(source))
            throw new FileNotFoundException("找不到待转换的音频文件。", source);
        if (!string.Equals(Path.GetExtension(destination), ".mp3", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用 .mp3 扩展名保存输出文件。");

        string engine = Path.Combine(engineDirectory, "ffmpeg.exe");
        if (!File.Exists(engine))
            throw new FileNotFoundException("缺少音频转换组件 FFmpeg，请解压完整上位机包。", engine);

        // 临时文件与目标在同一目录。编码失败或取消时，原有目标文件不会被覆盖。
        string staged = Path.Combine(Path.GetDirectoryName(destination), ".rotor-" + Guid.NewGuid().ToString("N") + ".mp3");
        try
        {
            cancel.ThrowIfCancellationRequested();
            var errors = new StringBuilder();
            var start = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(engine),
                Arguments = "-nostdin -hide_banner -loglevel error -xerror -abort_on empty_output " +
                    "-protocol_whitelist file,pipe -i \"" + source + "\" -map 0:a:0 -vn -sn -dn " +
                    "-c:a libmp3lame -b:a 256k -ar 44100 -ac 2 -id3v2_version 3 -f mp3 -n \"" + staged + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var process = new Process { StartInfo = start })
            {
                process.ErrorDataReceived += (o, e) =>
                {
                    if (e.Data != null && errors.Length < 4000)
                        errors.AppendLine(e.Data);
                };
                process.Start();
                try
                {
                    process.BeginErrorReadLine();
                    while (!process.WaitForExit(100))
                        cancel.ThrowIfCancellationRequested();
                    process.WaitForExit();
                    cancel.ThrowIfCancellationRequested();
                }
                finally
                {
                    // 退出工作进程后再清理临时文件，防止取消时仍占用文件。
                    if (!process.HasExited)
                    {
                        try { process.Kill(); }
                        catch (InvalidOperationException) { }
                        process.WaitForExit();
                    }
                }
                if (process.ExitCode != 0 || !File.Exists(staged) || new FileInfo(staged).Length == 0)
                    throw new IOException("音频转换失败，请检查文件格式或文件完整性。\r\n" + errors.ToString().Trim());
            }
            cancel.ThrowIfCancellationRequested();
            if (File.Exists(destination))
                File.Replace(staged, destination, null);
            else
                File.Move(staged, destination);
        }
        finally
        {
            if (File.Exists(staged))
                File.Delete(staged);
        }
    }
}
}
