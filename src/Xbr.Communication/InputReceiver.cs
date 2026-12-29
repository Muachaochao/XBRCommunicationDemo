using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using HslCommunication.BasicFramework;
using HslCommunication.Core.Net;
using HslCommunication.Profinet.Sick;
using HslCommunication.Profinet.Toledo;

namespace Xbr.Communication;

public sealed record ScaleReading(float Weight, float Tare, string Unit, bool Suttle, bool Symbol, bool BeyondScope,
    bool DynamicState, bool IsPrint, bool IsTenExtend, int TareType, bool DataValid, bool IsExpandOutput)
{
    internal static ScaleReading From(ToledoStandardData data) => new(data.Weight, data.Tare, data.Unit ?? "",
        data.Suttle, data.Symbol, data.BeyondScope, data.DynamicState, data.IsPrint, data.IsTenExtend, data.TareType,
        data.DataValid, data.IsExpandOutput);
    public string Json() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
}

public sealed record InboundValue(long Number, DateTime Received, string Source, string Display, ScaleReading? Reading)
{
    public string Time => Received.ToString("HH:mm:ss.fff");
    public string State => Reading == null ? "条码" :
        Reading.BeyondScope ? "超量程" : Reading.DynamicState ? "动态" : "稳定";
}

public sealed record InputFrame(long Number, string Time, string Source, string Hex, string Ascii, int Size);
public sealed record InputSnapshot(long Revision, long Count, long Packets, InboundValue[] Values, InputFrame[] Frames,
    string[] Sessions, string[] Remotes);

/// <summary>HSL owns packet decoding. The view reads a bounded snapshot outside receive callbacks.</summary>
public sealed class InputReceiver(bool scale)
{
    public static string? Title(string form) => form switch
    {
        "FormSickBarCode" => "SICK 条码接收",
        "FormToledoTcpServer" => "托利多称重接收",
        _ => null
    };

    private readonly object sync = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Queue<InboundValue> samples = new();
    private readonly Queue<InputFrame> frames = new();
    private readonly List<RemoteConnectInfo> remotes = [];
    private long count, packets, revision;
    private CommunicationServer? server;
    private ToledoTcpServer? serial;
    private TerminalLink? demo;
    private bool udp;

    private void Push(string source, string value, ScaleReading? data)
    {
        lock (sync)
        {
            if (samples.Count >= 400) samples.Dequeue();
            samples.Enqueue(new(++count, DateTime.Now, source, value, data));
            revision++;
        }
    }

    private void Raw(PipeSession session, byte[] bytes)
    {
        var capture = bytes.Length > 2048 ? bytes[..2048] : bytes;
        var truncated = bytes.Length > capture.Length ? " …" : "";
        lock (sync)
        {
            if (frames.Count >= 200) frames.Dequeue();
            frames.Enqueue(new(++packets, DateTime.Now.ToString("HH:mm:ss.fff"),
                session.Communication.ToString() ?? "", BitConverter.ToString(capture).Replace('-', ' ') + truncated,
                SoftBasic.GetAsciiStringRender(capture) + truncated, bytes.Length));
            revision++;
        }
    }

    private ToledoTcpServer Scale()
    {
        var receiver = new ToledoTcpServer();
        receiver.OnToledoStandardDataReceived += (sender, data) =>
        {
            if (data.SourceData == null || !float.IsFinite(data.Weight) || !float.IsFinite(data.Tare)) return;
            string source = sender is PipeSession pipe ? pipe.Communication.ToString() ?? "" : "";
            Push(source, $"{data.Weight} {data.Unit}", ScaleReading.From(data));
        };
        return receiver;
    }

    public Task StartAsync(int port, bool useUdp, bool loopbackOnly) => gate.LockAsync(() => Task.Run(() =>
    {
        if (server != null) throw new InvalidOperationException("该接收服务已经启动。");
        if (port is < 1 or > 65535) throw new ArgumentException("端口范围为 1 至 65535。");
        if (scale && useUdp) throw new ArgumentException("称重接收支持 TCP 和串口。");
        CommunicationServer next;
        if (scale) next = Scale();
        else
        {
            var sick = new SickIcrTcpServer();
            sick.OnReceivedBarCode += (address, code) =>
                Push(address.Length != 0 ? address : useUdp ? "UDP" : "TCP", code, null);
            next = sick;
        }
        next.OnPipeMessageReceived += Raw;
        next.OnClientOnline += (_, _) => { lock (sync) revision++; };
        next.OnClientOffline += (_, _) => { lock (sync) revision++; };
        next.LocalAddress = loopbackOnly ? IPAddress.Loopback : IPAddress.Any;
        try { next.ServerStart(port, !useUdp); }
        catch { next.ServerClose(); throw; }
        lock (sync) { server = next; udp = useUdp; revision++; }
    }));

    public Task AddRemoteAsync(string ip, int port) => gate.LockAsync(() =>
    {
        if (scale || server == null) throw new InvalidOperationException("请先启动条码服务。");
        if (!IPAddress.TryParse(ip, out var address) || port is < 1 or > 65535)
            throw new ArgumentException("请填写有效的远端 IP 与端口。");
        if (IPAddress.IsLoopback(server.LocalAddress) && !IPAddress.IsLoopback(address))
            throw new InvalidOperationException("本机模式仅允许连接回环地址。");
        var endpoint = new IPEndPoint(address, port);
        lock (sync)
        {
            if (remotes.Count >= 32 || remotes.Any(peer => peer.EndPoint.Equals(endpoint)))
                throw new InvalidOperationException("远端重复或已达到 32 个连接。");
            remotes.Add(server.ConnectRemoteServer(address.ToString(), port));
            revision++;
        }
        return Task.CompletedTask;
    });

    public Task StartSerialAsync(string port) => gate.LockAsync(() => Task.Run(() =>
    {
        if (!scale || serial != null) throw new InvalidOperationException("仅可在托利多页打开一个串口。");
        if (string.IsNullOrWhiteSpace(port) || !port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("串口格式示例 COM1-9600-8-N-1。");
        var receiver = Scale();
        receiver.OnPipeMessageReceived += Raw;
        try { DeviceValues.Check(receiver.StartSerialSlave(port.Trim())); }
        catch { receiver.CloseSerialSlave(); throw; }
        lock (sync) { serial = receiver; revision++; }
    }));

    public Task StopSerialAsync() => gate.LockAsync(() => Task.Run(() =>
    {
        var previous = serial;
        lock (sync) { serial = null; revision++; }
        previous?.CloseSerialSlave();
    }));

    private async Task CloseDemo()
    {
        if (demo != null) { await demo.DisposeAsync().ConfigureAwait(false); demo = null; }
    }
    public Task StopDemoAsync() => gate.LockAsync(CloseDemo);

    public Task StopAsync() => gate.LockAsync(async () =>
    {
        await CloseDemo().ConfigureAwait(false);
        var previous = server;
        RemoteConnectInfo[] active;
        lock (sync)
        {
            active = remotes.ToArray();
            remotes.Clear();
            server = null;
            revision++;
        }
        foreach (var connection in active) connection.Close();
        previous?.ServerClose();
    });

    public static byte[] SampleTelegram(bool scale, string text)
    {
        if (!scale)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 256 || text.Any(c => c is < ' ' or > '~') ||
                !text.Any(char.IsAsciiLetterOrDigit))
                throw new ArgumentException("条码请使用 1 至 256 个可打印 ASCII 字符，包含字母或数字。");
            return Encoding.ASCII.GetBytes("\u0002" + text + "\u0003");
        }

        if (!decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
            out var weight) || Math.Abs(weight) > 9999.99m || decimal.Round(weight, 2) != weight)
            throw new ArgumentException("模拟重量范围为 -9999.99 至 9999.99 kg，最多两位小数。");

        var digits = (Math.Abs(weight) * 100).ToString("000000", CultureInfo.InvariantCulture);
        // STX, status A/B/C (0.01 kg), 6 digits each for weight and tare, CR, checksum.
        var bytes = Encoding.ASCII.GetBytes("\u0002$1 " + digits + "000075\r\0");
        if (weight < 0) bytes[2] |= 2;
        bytes[^1] = (byte)(-bytes[..^1].Sum(x => (int)x) & 0x7f);
        return bytes;
    }

    public Task SendSampleAsync(string text) => gate.LockAsync(async () =>
    {
        if (server == null || !IPAddress.IsLoopback(server.LocalAddress))
            throw new InvalidOperationException("请先在本机启动接收服务。");
        var bytes = SampleTelegram(scale, text);
        long before;
        lock (sync) before = count;
        demo ??= await TerminalLink.OpenAsync(new("127.0.0.1", server.Port, Udp: udp)).ConfigureAwait(false);
        await demo.SendAsync(bytes).ConfigureAwait(false);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 3000)
        {
            lock (sync) if (count > before) return;
            await Task.Delay(8).ConfigureAwait(false);
        }
        throw new TimeoutException("等待本机接收事件超时。");
    });

    public void Clear()
    {
        lock (sync)
        {
            samples.Clear();
            frames.Clear();
            count = packets = 0;
            revision++;
        }
    }

    public long Revision { get { lock (sync) return revision; } }
    public InputSnapshot Snapshot()
    {
        // HSL takes its own session lock while closing, outside our receive lock.
        var active = server;
        var localSerial = serial;
        var sessions = (active?.GetPipeSessions() ?? []).Concat(localSerial?.GetPipeSessions() ?? [])
            .Select(p => $"{p.Communication}    ·    {p.OnlineTime:HH:mm:ss} 上线    ·    {p.HeartTime:HH:mm:ss} 最近活动").ToArray();
        lock (sync)
            return new(revision, count, packets, samples.Reverse().ToArray(), frames.Reverse().ToArray(), sessions,
                remotes.Select(x => x.EndPoint + "    ·    " + x.Status).ToArray());
    }
}
