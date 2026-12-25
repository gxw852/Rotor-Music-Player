using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Linq;
namespace Rotor
{
public static class Frames
{
    public static ushort Crc(byte[] a, int start, int count)
    {
        ushort c = 65535;
        for (int i = start; i < start + count; i++)
        {
            c ^= (ushort)(a[i] << 8);
            for (int j = 0; j < 8; j++)
                c = (ushort)((c << 1) ^ ((c & 32768) != 0 ? 0x1021 : 0));
        }
        return c;
    }
    public static uint Hash(byte[] a)
    {
        uint c = uint.MaxValue;
        foreach (byte b in a)
        {
            c ^= b;
            for (int i = 0; i < 8; i++)
                c = (c >> 1) ^ ((c & 1) != 0 ? 0xedb88320u : 0u);
        }
        return ~c;
    }
    public static byte[] Pack(byte op, ushort seq, byte[] data)
    {
        if (data.Length > 256)
            throw new Exception("发送数据过长。");
        byte[] a = new byte[data.Length + 10];
        a[0] = 165;
        a[1] = 90;
        a[2] = 1;
        a[3] = op;
        BitConverter.GetBytes(seq).CopyTo(a, 4);
        BitConverter.GetBytes((ushort)data.Length).CopyTo(a, 6);
        data.CopyTo(a, 8);
        BitConverter.GetBytes(Crc(a, 2, a.Length - 4)).CopyTo(a, a.Length - 2);
        return a;
    }
}
public sealed class Status
{
    public int Mode, Level, Minutes, Fault, Reason, Free, Mv, Count, Index, Capacity, Seconds;
    public bool Custom;
    public uint Hash;
    public Status(byte[] b)
    {
        Mode = b[9];
        Level = b[10];
        Minutes = b[11];
        Fault = b[12];
        Reason = b[13];
        Custom = b[14] != 0;
        Free = b[15];
        Mv = BitConverter.ToUInt16(b, 16);
        Count = BitConverter.ToUInt16(b, 18);
        Index = BitConverter.ToUInt16(b, 20);
        Capacity = BitConverter.ToUInt16(b, 22);
        Seconds = (int)(BitConverter.ToUInt32(b, 24) / 1000);
        Hash = BitConverter.ToUInt32(b, 28);
        if (Mode > 5 || Level > 100 || Minutes < 1 || Minutes > 10 || Free > 128 || Capacity != 1272)
            throw new InvalidDataException("设备返回的状态不符合协议，请核对串口和固件版本。");
    }
    public string State
    {
        get {
            return new[] { "待机", "本地循环", "实时试听", "已暂停", "写入中", "故障锁定" }[Mode];
        }
    }
    public string Detail
    {
        get {
            if (Fault != 0)
                return ((Fault & 1) != 0 ? "驱动故障 " : "") + ((Fault & 2) != 0 ? "电压越界 " : "") +
                       ((Fault & 4) != 0 ? "看门狗复位 " : "") + ((Fault & 8) != 0 ? "采样异常 " : "");
            return Reason < 6 ? new[] { "", "定时结束", "通信超时", "缓冲耗尽", "试听完毕", "故障" }[Reason] : "";
        }
    }
}
// 仅替换字节运输层即可用固件模拟板测试真正的工作线程、超时和重试逻辑。
internal interface ILink : IDisposable
{
    void Open();
    bool IsOpen { get; }
    string PortName { get; }
    int ReadByte();
    void Write(byte[] frame);
}
internal sealed class SerialLink : ILink
{
    readonly SerialPort port;
    public SerialLink(string name)
    {
        port =
            new SerialPort(name, 115200, Parity.None, 8, StopBits.One) { ReadTimeout = 25, WriteTimeout = 250 };
    }
    public void Open()
    {
        port.Open();
        port.DiscardInBuffer();
    }
    public bool IsOpen
    {
        get {
            return port.IsOpen;
        }
    }
    public string PortName
    {
        get {
            return port.PortName;
        }
    }
    public int ReadByte()
    {
        return port.ReadByte();
    }
    public void Write(byte[] frame)
    {
        port.Write(frame, 0, frame.Length);
    }
    public void Dispose()
    {
        port.Dispose();
    }
}
// 只有工作线程访问串口。UI 阻塞或弹窗不会打断心跳，停止优先于后续数据。
public sealed class Device : IDisposable
{
    readonly ILink port;
    readonly ConcurrentQueue<Action> pending = new ConcurrentQueue<Action>();
    readonly Action<Status> report;
    readonly Action<string> log;
    readonly Thread worker;
    public volatile bool Online;
    volatile bool exit, stop;
    int volume = -1;
    ushort seq = (ushort)Environment.TickCount;
    Status status;
    byte[] live;
    int offset;
    bool ended;
    public Device(string name, Action<Status> updated, Action<string> message)
        : this(new SerialLink(name), updated, message)
    {
    }
    internal Device(ILink link, Action<Status> updated, Action<string> message)
    {
        port = link;
        report = updated;
        log = message;
        worker = new Thread(Run) { IsBackground = true };
        worker.Start();
    }
    static readonly string[] errors = { "",
                                        "参数不合法",
                                        "当前状态不允许",
                                        "容量不足",
                                        "曲谱校验失败",
                                        "设备故障锁定",
                                        "写入失败，请检查电压和 Flash",
                                        "分块顺序错误",
                                        "版本不兼容" };
    byte[] ReadReply(byte op, int timeout)
    {
        byte[] r = new byte[34];
        int i = 0;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeout)
        {
            // 非停止请求的应答可以放弃，随后凭序号忽略迟到的旧回复。
            if (stop && op != 0x13)
                throw new OperationCanceledException();
            try
            {
                byte b = (byte)port.ReadByte();
                if (i == 0 && b != 165)
                    continue;
                if (i == 1 && b != 90)
                {
                    i = b == 165 ? 1 : 0;
                    continue;
                }
                r[i++] = b;
                if (i == 34)
                {
                    if (r[2] == 1 && r[3] == (op | 128) && BitConverter.ToUInt16(r, 4) == seq &&
                        BitConverter.ToUInt16(r, 6) == 24 && Frames.Crc(r, 2, 30) == BitConverter.ToUInt16(r, 32))
                        return r;
                    i = 0;
                }
            }
            catch (TimeoutException)
            {
            }
        }
        throw new TimeoutException("串口无有效应答。");
    }
    Status Call(byte op, params byte[] data)
    {
        byte[] f = Frames.Pack(op, ++seq, data);
        for (int attempt = 0;; attempt++)
        {
            try
            {
                if (stop && op != 0x13)
                    throw new OperationCanceledException();
                port.Write(f);
                var r = ReadReply(op, op == 48 || op == 22 ? 800 : 140);
                status = new Status(r);
                if (r[8] != 0)
                    throw new InvalidOperationException(r[8] < errors.Length ? errors[r[8]] : "设备拒绝指令");
                return status;
            }
            catch (TimeoutException)
            {
                if (stop && op != 0x13)
                    throw new OperationCanceledException();
                if (attempt >= 2 || exit)
                    throw;
            }
        }
    }
    public void Send(byte op, params byte[] data)
    {
        pending.Enqueue(delegate {
            if (op == 16 || op == 22)
                live = null;
            Call(op, data);
            if (op == 22)
                log("设置已保存 · 音量 " + status.Level + "，定时 " + status.Minutes + " 分钟");
        });
    }
    public void SetVolume(int n)
    {
        Interlocked.Exchange(ref volume, n);
    }
    public void Stop()
    {
        stop = true;
    }
    public void Stream(byte[] data)
    {
        pending.Enqueue(delegate {
            Call(32);
            live = data;
            offset = 0;
            ended = false;
            Feed();
        });
    }
    static byte[] Block(byte[] src, int at, int length, int number)
    {
        var b = new byte[length + 2];
        BitConverter.GetBytes((ushort)number).CopyTo(b, 0);
        Array.Copy(src, at, b, 2, length);
        return b;
    }
    void Feed()
    {
        if (status.Mode != 2 && status.Mode != 3)
        {
            live = null;
            return;
        }
        if (offset < live.Length && status.Free > 0)
        {
            int n = Math.Min(Math.Min(63, status.Free) * 4, live.Length - offset);
            Call(33, Block(live, offset, n, offset / 4));
            offset += n;
        }
        if (offset == live.Length && !ended)
        {
            Call(34);
            ended = true;
        }
    }
    public void Upload(byte[] data, bool playAfter = false)
    {
        pending.Enqueue(delegate {
            if (data.Length / 4 > status.Capacity)
                throw new InvalidOperationException("乐谱超出设备容量。");
            live = null;
            uint hash = Frames.Hash(data);
            Call(48,
                 BitConverter.GetBytes((ushort)(data.Length / 4)).Concat(BitConverter.GetBytes(hash)).ToArray());
            for (int i = 0; i < data.Length && !exit && !stop; i += 252)
            {
                int n = Math.Min(252, data.Length - i);
                Call(49, Block(data, i, n, i));
                log("写入备用区  " + ((i + n) * 100 / data.Length) + "%");
            }
            if (exit || stop)
            {
                Call(51);
                return;
            }
            if (Call(50).Hash != hash)
                throw new InvalidOperationException("读回曲目校验值错误。");
            // 只有提交与校验成功、且用户没有停止或断开时才启动新曲。
            if (playAfter && !exit && !stop)
            {
                Call(16);
                log("写入并校验成功 · 正在播放新曲");
            }
            else
                log("写入并校验成功 · 可点击本地播放");
        });
    }
    void Run()
    {
        try
        {
            port.Open();
            Call(1);
            Online = true;
            log("已连接 " + port.PortName);
            report(status);
            var clock = Stopwatch.StartNew();
            long next = 0, last = 0;
            while (!exit || stop)
            {
                try
                {
                    Action action;
                    if (stop)
                    {
                        stop = false;
                        live = null;
                        while (pending.TryDequeue(out action))
                        {
                        }
                        Interlocked.Exchange(ref volume, -1);
                        Status stopped = Call(0x13);
                        if (stopped.Mode != 0 && stopped.Mode != 5)
                            throw new IOException("未确认停机，请检查设备并断电。");
                        report(stopped);
                        log("设备已应答停机");
                        continue;
                    }
                    int level = Interlocked.Exchange(ref volume, -1);
                    if (level >= 0)
                        Call(20, (byte)level);
                    if (pending.TryDequeue(out action))
                        action();
                    if (live != null)
                    {
                        if (clock.ElapsedMilliseconds >= next || next - clock.ElapsedMilliseconds > 100)
                        {
                            Call(35);
                            next = clock.ElapsedMilliseconds + 90;
                        }
                        Feed();
                    }
                    else if (clock.ElapsedMilliseconds >= next)
                    {
                        Call(2);
                        next = clock.ElapsedMilliseconds + 300;
                    }
                    if (clock.ElapsedMilliseconds - last >= 100)
                    {
                        report(status);
                        last = clock.ElapsedMilliseconds;
                    }
                }
                catch (OperationCanceledException)
                {
                    // 不关闭端口，回到循环顶部先发 STOP。
                    continue;
                }
                catch (InvalidOperationException e)
                {
                    if (!port.IsOpen)
                        throw;
                    if ((live != null || status.Mode == 4) && !stop)
                    {
                        live = null;
                        Call(19);
                    }
                    log(e.Message);
                    report(status);
                }
                Thread.Sleep(10);
            }
            if (live != null)
                Call(19);
        }
        catch (Exception e)
        {
            log("连接结束 · " + e.Message + (Online ? " 未确认电机状态，必要时断电。" : ""));
        }
        finally
        {
            Online = false;
            port.Dispose();
            report(null);
        }
    }
    public void Dispose()
    {
        exit = true;
        if (Thread.CurrentThread != worker)
            worker.Join(1200);
    }
}
}
