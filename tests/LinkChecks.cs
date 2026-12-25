using System;
using System.Threading;
using System.IO;
using System.Linq;
using System.Diagnostics;
using Rotor;

// 不访问 COM 口。让实际 Device 线程与 C 模拟板交换帧，可以有选择地丢弃一次应答。
sealed class LinkChecks : ILink
{
    Process child;
    BinaryWriter input;
    BinaryReader output;
    byte[] ack;
    int pos;
    long previous;
    readonly Stopwatch timer = Stopwatch.StartNew();
    public bool IsOpen { get; private set; }
    public string PortName
    {
        get {
            return "SIM";
        }
    }
    public volatile int Drop = -1;
    public volatile int Stops;
    public volatile Status Current;
    public void Open()
    {
        child = Process.Start(new ProcessStartInfo(
            @"build\sim.exe", "pipe") { UseShellExecute = false, RedirectStandardInput = true,
                                        RedirectStandardOutput = true, CreateNoWindow = true });
        input = new BinaryWriter(child.StandardInput.BaseStream);
        output = new BinaryReader(child.StandardOutput.BaseStream);
        IsOpen = true;
    }
    public void Write(byte[] frame)
    {
        long now = timer.ElapsedMilliseconds;
        input.Write((uint)(now - previous));
        previous = now;
        input.Write((ushort)frame.Length);
        input.Write(frame);
        input.Flush();
        ack = output.ReadBytes(34);
        pos = 0;
        if (frame[3] == 19)
            Stops++;
        if (frame[3] == Drop)
        {
            pos = 34;
            Drop = -1;
        }
    }
    public int ReadByte()
    {
        if (pos >= 34)
        {
            Thread.Sleep(10);
            throw new TimeoutException();
        }
        return ack[pos++];
    }
    public void Dispose()
    {
        IsOpen = false;
        input.Close();
        child.WaitForExit(1000);
        output.Close();
        child.Dispose();
    }
    static void Wait(Func<bool> predicate, string name)
    {
        if (!SpinWait.SpinUntil(predicate, 3500))
            throw new Exception("Device regression: " + name);
    }
    public static void Run()
    {
        var link = new LinkChecks();
        using (var d = new Device(link, s => link.Current = s, s => Console.WriteLine("SIM " + s)))
        {
            Wait(() => d.Online && link.Current != null, "connect");
            link.Drop = 2;
            Wait(() => link.Drop == -1, "dropped STATUS reply");
            d.Stop();
            Wait(() => link.Stops > 0 && link.Current != null && link.Current.Mode == 0,
                 "lost STOP during read timeout");
            d.Send(22, 9, 6);
            Wait(() => link.Current != null && link.Current.Level == 9 && link.Current.Minutes == 6,
                 "save both settings");
            var notes = Score.Parse(string.Join(" ", Enumerable.Repeat("1 2 3 4", 60)), 240, 60).Encode(true);
            link.Drop = 49;
            d.Upload(notes, true);
            Wait(() => link.Current != null && link.Current.Custom && link.Current.Hash == Frames.Hash(notes) &&
                       link.Current.Mode == 1, "chunk retry and play after verified upload");
            d.Stream(notes);
            Wait(() => link.Current != null && link.Current.Mode == 2, "stream");
            Thread.Sleep(550);
            if (link.Current.Mode != 2)
                throw new Exception("heartbeat");
            d.Send(17);
            Wait(() => link.Current.Mode == 3, "pause");
            d.Send(18);
            Wait(() => link.Current.Mode == 2, "resume");
            d.Stop();
            Wait(() => link.Current.Mode == 0, "live stop");
        }
        Console.WriteLine("PASS Device worker: lost reply + STOP, upload retry, stream heartbeat, pause/resume");
    }
}
