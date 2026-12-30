using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xbr.Communication;
using Xbr.Serial;
using Xbr.Simulation;

namespace Xbr.Studio;

internal sealed record ConnectionPlan(string DriverId, DeviceSettings Settings, SerialLink? Serial = null)
{
    public PlcDriver Driver => XbrDrivers.Get(DriverId);
    public string Target => Serial == null ? $"{Settings.Host}:{Settings.Port}" :
        $"{Serial.PortName} · {Serial.BaudRate} / {Serial.DataBits} / {Serial.Parity} / {Serial.StopBits}";

    internal void Validate()
    {
        var s = Settings ?? throw new InvalidDataException("缺少连接参数。");
        if (s.TimeoutMs is < 100 or > 120000 || !Enum.IsDefined(s.Order)) throw new InvalidDataException("请检查超时或字节序。");
        if (Serial is { } port)
        {
            if (!Driver.SupportsStream || string.IsNullOrWhiteSpace(port.PortName) || port.PortName.Length > 128 ||
                port.PortName.Any(char.IsControl) || port.BaudRate is < 50 or > 4000000 ||
                port.DataBits is < 5 or > 8 || !Enum.IsDefined(port.Parity) || !Enum.IsDefined(port.StopBits) ||
                port.StopBits == StopBits.None || !Enum.IsDefined(port.Handshake)) throw new InvalidDataException("请检查串口参数。");
        }
        else if (string.IsNullOrWhiteSpace(s.Host) || s.Host.Length > 255 || s.Host.Any(char.IsWhiteSpace) ||
                 s.Host.Any(char.IsControl) || s.Port is < 1 or > 65535)
            throw new InvalidDataException("请检查主机和端口。");
    }
}

internal sealed record WorkspaceFile(int Version, string DriverId, DeviceSettings Settings, SerialLink? Serial,
    int Period, PlcPoint[] Points)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    internal string ToJson() => JsonSerializer.Serialize(this, Options);
    internal static WorkspaceFile FromJson(string json)
    {
        if (json.Length > 131072) throw new InvalidDataException("配置文件过大。");
        var f = JsonSerializer.Deserialize<WorkspaceFile>(json, Options) ?? throw new InvalidDataException("配置为空。");
        if (f.Version != 1 || f.Period is < 100 or > 60000 || f.Points is not { Length: >= 1 and <= 128 })
            throw new InvalidDataException("不支持的配置版本、周期或点表大小。");
        new ConnectionPlan(f.DriverId, f.Settings, f.Serial).Validate();
        foreach (var t in f.Points)
            if (t == null || string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 48 || t.Name.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(t.Address) || t.Address.Length > 96 || t.Address.Any(char.IsControl) ||
                !Enum.IsDefined(t.Type) || t.Count is < 1 or > 512) throw new InvalidDataException("存在无效点位。");
        return f;
    }
}

internal sealed record WriteIntent(Guid Session, PlcPoint Point, string Text);

/// <summary>Owns exactly one endpoint. A lab is always constructed from the driver's clean defaults.</summary>
internal sealed class StudioSession : IAsyncDisposable
{
    private readonly PlcClient device;
    private readonly DeviceLab? lab;
    private readonly Guid generation = Guid.NewGuid();
    private readonly Queue<FrameTrace> frames = new();
    private long sent, received;
    private bool disposed;
    private long sequence;
    private double simulatedSpeed = 1110;
    private short setPoint = 1200;

    private StudioSession(ConnectionPlan plan, PlcClient client, DeviceLab? local)
    {
        Plan = plan;
        device = client;
        lab = local;
        client.Frame += Track;
    }

    internal ConnectionPlan Plan { get; }
    internal bool IsLocal => lab != null;
    internal bool Connected => !disposed && device.IsConnected;
    internal long Requests => lab?.RequestCount ?? 0;
    internal long Sent => Interlocked.Read(ref sent);
    internal long Received => Interlocked.Read(ref received);
    internal int FrameCount { get { lock (frames) return frames.Count; } }
    internal FrameTrace[] Frames { get { lock (frames) return frames.ToArray(); } }
    internal void ClearFrames() { lock (frames) frames.Clear(); }

    private void Track(FrameTrace frame)
    {
        lock (frames)
        {
            if (frames.Count == 500) frames.Dequeue();
            frames.Enqueue(frame);
        }
        if (frame.Direction == FrameDirection.Sent) Interlocked.Increment(ref sent);
        else Interlocked.Increment(ref received);
    }

    internal static async Task<StudioSession> StartAsync(ConnectionPlan plan, bool useLab, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DeviceLab? lab = null;
        PlcClient? client = null;
        try
        {
            var driver = plan.Driver;
            if (useLab)
            {
                lab = driver.StartLab();
                lab.SetWords(0, 1200, 1110, 38, 760);
                plan = new(driver.Id, driver.Defaults with { Port = lab.Port, Host = "127.0.0.1" });
            }
            plan.Validate();
            client = plan.Serial == null ? driver.Create(plan.Settings) : driver.CreateStream(plan.Settings, plan.Serial.OpenAsync);
            var instance = new StudioSession(plan, client, lab);
            await client.ConnectAsync(token);
            return instance;
        }
        catch
        {
            try { if (client != null) await client.DisposeAsync(); }
            finally { if (lab != null) await lab.DisposeAsync(); }
            throw;
        }
    }

    internal async Task<PlcScan> ScanAsync(IReadOnlyList<PlcPoint> points, CancellationToken token)
    {
        var n = ++sequence;
        if (lab != null)
        {
            // Only the three process variables evolve. The target word remains under operator control.
            simulatedSpeed += (setPoint - simulatedSpeed) * 0.16;
            double wave = Math.Sin(n * .27) * 25 + Math.Cos(n * .83) * 7 + Math.Sin(n * .08) * 11;
            lab.SetWords(1, (short)Math.Clamp(Math.Round(simulatedSpeed + wave), short.MinValue, short.MaxValue),
                (short)(38 + Math.Round(Math.Sin(n * .13) * 4)), (short)((760 + n / 4) % 32000));
        }
        var scan = await device.ReadScanAsync(points, n, token);
        if (lab != null)
        {
            var first = scan.Readings.FirstOrDefault(x => x.Point.Address == Plan.Driver.Examples[0] &&
                x.Point.Type == PlcDataType.Int16 && x.Point.Count == 1 && x.Success);
            if (first != null && short.TryParse(first.Value, CultureInfo.InvariantCulture, out var next)) setPoint = next;
        }
        return scan;
    }

    internal Task<string> ReadAsync(PlcPoint point, CancellationToken token) =>
        device.ReadTextAsync(point.Address, point.Type, point.Count, cancellationToken: token);

    internal WriteIntent PrepareWrite(PlcPoint point, string text)
    {
        if (!Connected) throw new InvalidOperationException("请先连接。");
        if (text.Length > 4096 || text.Any(char.IsControl)) throw new FormatException("写入值太长或包含控制字符。");
        if (point.Count is < 1 or > 512 || string.IsNullOrWhiteSpace(point.Address)) throw new FormatException("无效的地址或数量。");
        int count;
        if (point.Type == PlcDataType.String)
        {
            if (Encoding.UTF8.GetByteCount(text) > point.Count * 2) throw new FormatException("UTF-8 数据超出字数。");
            count = point.Count;
        }
        else if (point.Type == PlcDataType.Hex)
        {
            var bytes = PlcValues.ParseHex(text);
            if ((bytes.Length & 1) != 0) throw new FormatException("十六进制数据需要完整的字。");
            count = bytes.Length / 2;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("请输入写入值。");
            if (text.Contains('*') || text.Contains(':')) throw new FormatException("多值写入请逐一列出，如 [11,22,33]。");
            count = text.TrimStart().StartsWith('[') ? text.Count(c => c == ',') + 1 : 1;
        }
        if (point.Count != count) throw new FormatException($"写入值包含 {count} 项，请核对数量。");
        return new(generation, point, text);
    }

    internal async Task<string> ApplyWriteAsync(WriteIntent intent, bool confirmed, CancellationToken token)
    {
        if (!Connected || intent.Session != generation) throw new InvalidOperationException("连接已更换，写入已取消。");
        if (!IsLocal && !confirmed) throw new InvalidOperationException("请先确认目标设备、地址和数值。");
        var p = intent.Point;
        await device.WriteTextAsync(p.Address, p.Type, intent.Text, p.Type == PlcDataType.String ? p.Count : null,
            cancellationToken: token);
        try { return await ReadAsync(p, token); }
        catch (Exception ex) { throw new IOException($"设备已应答写入，回读失败。请核实现场值，避免重复写入。{ex.Message}", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try { await device.DisposeAsync(); }
        finally { if (lab != null) await lab.DisposeAsync(); }
    }
}
