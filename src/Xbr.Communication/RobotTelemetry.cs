using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using HslCommunication.Robot.EFORT;
using HslCommunication.Robot.Hyundai;

namespace Xbr.Communication;

public sealed record RobotCoordinates(string Summary, double[] Pose, double[] Joints);

// Hyundai is a passive UDP receiver. Only the loopback fixture below emits synthetic P frames.
internal sealed class HyundaiReceiver : IDisposable
{
    private readonly HyundaiUdpNet server;
    private readonly object sync = new();
    private HyundaiData? latest;
    private bool disposed;
    public HyundaiReceiver(IPAddress address, int port)
    {
        server = new() { LocalAddress = address };
        server.OnHyundaiMessageReceive += Receive;
        try { server.ServerStart(port, modeTcp: false); }
        catch { Dispose(); throw; }
    }

    private void Receive(HyundaiData sample)
    {
        lock (sync)
        {
            if (disposed || sample.Data?.Length != 6) return;
            latest = sample;
            Monitor.PulseAll(sync);
        }
    }

    public HyundaiData Sample(int timeout, Action? send)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (send != null)
            {
                latest = null;
                send();
            }
            if (latest == null) Monitor.Wait(sync, timeout);
            ObjectDisposedException.ThrowIf(disposed, this);
            return latest ?? throw new TimeoutException("未收到现代机器人 UDP 位姿帧。请检查本地监听地址、端口及发送端。");
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            Monitor.PulseAll(sync);
        }
        server.OnHyundaiMessageReceive -= Receive;
        server.ServerClose();
    }
}

public sealed partial class RobotService
{
    private HyundaiReceiver? hyundai;
    private bool usingSimulator;
    private int hyundaiTimeout;
    public RobotCoordinates? Coordinates { get; private set; }

    internal static readonly RobotRequest[] EfortRequests =
    [
        new("运行状态", "STATE"), new("关节角与速度", "AXIS"), new("笛卡尔坐标", "CART"),
        new("输入与输出", "IO"), new("工程与程序", "PROGRAM"), new("完整状态包", "ALL")
    ];
    internal static readonly RobotRequest[] HyundaiRequests = [new("位姿数据", "POSE"), new("完整接收包", "PACKET")];

    private void ListenHyundai(string host, int port, int timeout)
    {
        if (!IPAddress.TryParse(host, out var local) || local.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("请填写本机 IPv4 监听地址。");
        usingSimulator = local.Equals(IPAddress.Loopback) && port == Simulator.Port && Simulator.Hyundai != null;
        hyundai = usingSimulator ? Simulator.Hyundai : new HyundaiReceiver(local, port);
        hyundaiTimeout = timeout;
    }

    private string HyundaiResult(string key)
    {
        var data = hyundai!.Sample(hyundaiTimeout, usingSimulator ? Simulator.SendHyundaiSample : null);
        Coordinates = new($"UDP · {data.Command} 帧 · 序号 {data.Count} · 状态 {data.State}", data.Data.ToArray(), []);
        return key switch
        {
            "POSE" => Render(new
            {
                data.Command,
                data.Count,
                data.State,
                X = data.Data[0],
                Y = data.Data[1],
                Z = data.Data[2],
                Rx = data.Data[3],
                Ry = data.Data[4],
                Rz = data.Data[5]
            }),
            "PACKET" => Render(data),
            _ => throw new ArgumentException("请选择位姿数据或完整接收包。")
        };
    }

    private string EfortResult(EfortData data, string key)
    {
        Coordinates = new($"{data.ProjectName} / {data.ProgramName}  ·  心跳 {data.PacketHeartbeat}  ·  速度 {data.SpeedStatus}%",
            data.DbCartPos.Select(v => (double)v).ToArray(), data.DbAxisPos.Select(v => (double)v).ToArray());
        return key switch
        {
            "STATE" => Render(new
            {
                data.PacketHeartbeat,
                data.ServoStatus,
                data.ModeStatus,
                data.SpeedStatus,
                data.ProgMoveStatus,
                data.ProgLoadStatus,
                data.ProgHoldStatus,
                data.ErrorStatus,
                data.HstopStatus,
                data.ErrorText
            }),
            "AXIS" => Render(new { data.DbAxisPos, data.DbAxisSpeed, data.DbAxisAcc, data.DbAxisAccAcc, data.DbAxisTorque, data.DbAxisDirCnt, data.DbAxisTime }),
            "CART" => Render(data.DbCartPos),
            "IO" => Render(new { DigitalInputs = Convert.ToHexString(data.IoDIn), DigitalOutputs = Convert.ToHexString(data.IoDOut), data.IoIIn, data.IoIOut }),
            "PROGRAM" => Render(new { data.ProjectName, data.ProgramName, data.AuthorityStatus, data.DbDeviceTime }),
            "ALL" => Render(data),
            _ => throw new ArgumentException("请选择 EFORT 数据项目。")
        };
    }
}

public sealed partial class RobotSimulator
{
    internal HyundaiReceiver? Hyundai { get; private set; }
    private UdpClient? sampleSource;
    private int sequence;

    private void StartHyundai(int port)
    {
        var actual = port == 0 ? LoopbackPort.Select(true) : port;
        var receiver = new HyundaiReceiver(IPAddress.Loopback, actual);
        try { sampleSource = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); }
        catch { receiver.Dispose(); throw; }
        Port = actual;
        sequence = 0;
        Hyundai = receiver;
        Message?.Invoke($"现代机器人 UDP · 127.0.0.1:{Port}");
    }
    internal void SendHyundaiSample()
    {
        var count = Interlocked.Increment(ref sequence);
        var sample = new HyundaiData
        {
            Command = 'P',
            CharDummy = "XBR",
            State = 1,
            Count = count,
            Data = [431.5, 120.75, 512.25, -180, 0, 90]
        }.ToBytes();
        sampleSource!.Send(sample, sample.Length, new IPEndPoint(IPAddress.Loopback, Port));
        Message?.Invoke($"UDP · 模拟位姿帧 {count} · {sample.Length} B");
    }

    private async Task EfortRequestAsync(NetworkStream stream, bool previous, CancellationToken token)
    {
        var request = new byte[previous ? 36 : 38];
        await stream.ReadExactlyAsync(request, token).ConfigureAwait(false);
        var header = previous ? 15 : 16;
        if (!request.AsSpan().StartsWith("MessageHead"u8) || BinaryPrimitives.ReadInt16LittleEndian(request.AsSpan(header)) != request.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(header + 2)) != 1001)
            throw new InvalidDataException("无效的 EFORT 状态请求。");
        // Versions differ in the header width and 32-bit field alignment.
        var reply = new byte[previous ? 784 : 788];
        Array.Fill(reply, (byte)' ', 0, header);
        "MessageHead"u8.CopyTo(reply);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(header), (ushort)reply.Length);
        request.AsSpan(header + 2, 4).CopyTo(reply.AsSpan(header + 2));
        reply[header + 9] = 1;
        reply[header + 12] = 1;
        reply[header + 14] = 2;
        reply[header + 16] = 45;
        reply[header + 18] = 0x55;
        var project = previous ? 353 : 356;
        "XBR_LINE"u8.CopyTo(reply.AsSpan(project));
        "DEMO_01"u8.CopyTo(reply.AsSpan(project + 32));
        var axis = previous ? 545 : 548;
        float[] joints = [12.5f, -40, 58, 0, 70, 15, 0];
        float[] pose = [452.5f, 140, 306.25f, 180, 0, -90];
        for (int i = 0; i < joints.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(reply.AsSpan(axis + 4 * i), joints[i]);
        for (int i = 0; i < pose.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(reply.AsSpan(axis + 28 + 4 * i), pose[i]);
        BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(axis + 220), 3600);
        Array.Fill(reply, (byte)' ', reply.Length - header, header);
        "MessageTail"u8.CopyTo(reply.AsSpan(reply.Length - header));
        await stream.WriteAsync(reply, token).ConfigureAwait(false);
        Message?.Invoke($"EFORT 状态 · 收 {request.Length} B · 发 {reply.Length} B");
    }
}
