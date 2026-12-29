using System.Globalization;
using System.Net;
using HslCommunication.Instrument.IEC;

namespace Xbr.Communication;

public sealed record IecPoint(int Station, int Kind, int Address, string Value, string Quality, string Time, string Cause)
{
    public string Name => Iec104Service.Kinds[Kind];
}

public sealed record IecFrame(long Sequence, string Time, int Station, byte Type, string TypeName, string Cause, int Count, string Hex);
public sealed record IecStatus(long Revision, long Received, int Points, int Completed, int Peers, string Error);

public sealed class Iec104Service
{
    public static string[] Kinds { get; } = ["单点遥信", "双点遥信", "归一化遥测", "标度化遥测", "短浮点遥测", "32 位比特串"];
    private readonly object sync = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Queue<IecFrame> history = new();
    private readonly Dictionary<(int Station, int Kind, int Address), IecPoint> values = [];
    private IEC104? client;
    private IEC104Server? server;
    private string lastError = "";
    private long revision, received;
    private int completed;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private IEC104 Client => client ?? throw new InvalidOperationException("请先连接 IEC 104 站点。");
    private IEC104Server Server => server ?? throw new InvalidOperationException("请先启动 IEC 104 模拟站。");

    public IecStatus Status
    {
        get { lock (sync) return new(revision, received, values.Count, completed, server?.OnlineCount ?? 0, lastError); }
    }
    public IecFrame[] Frames() { lock (sync) return history.Reverse().ToArray(); }
    public IecPoint[] Points(int kind = -1)
    {
        lock (sync)
        {
            return values.Values.Where(v => kind < 0 || v.Kind == kind)
                .OrderBy(v => v.Station).ThenBy(v => v.Kind).ThenBy(v => v.Address).ToArray();
        }
    }
    private Task Execute(Action work) => gate.LockAsync(() => Task.Run(work));
    private void Reset()
    {
        lock (sync)
        {
            received = completed = 0;
            values.Clear(); history.Clear();
            lastError = "";
            revision++;
        }
    }

    public Task StartAsync(int port, byte station, int count, bool loopback = true, bool remoteWrite = true) => Execute(() =>
    {
        if (server != null) throw new InvalidOperationException("模拟站正在运行。");
        if (port is < 1 or > 65535 || station == 0 || count is < 1 or > 32767)
            throw new ArgumentException("端口须为 1–65535，站号 1–255，每类点数 1–32767。");
        var next = new IEC104Server
        {
            LocalAddress = loopback ? IPAddress.Loopback : IPAddress.Any,
            PubAddress = station,
            EnableWrite = remoteWrite
        };
        try
        {
            next.SingleYaoXin.SetValues(0, count);
            next.DoubleYaoXin.SetValues(0, count);
            next.YaoCeA.SetValues(0, count);
            next.YaoCeB.SetValues(0, count);
            next.YaoCeC.SetValues(0, count);
            next.BitArray.SetValues(0, count);
            next.ServerStart(port, true);
            lock (sync) { server = next; revision++; }
        }
        catch { next.ServerClose(); next.Dispose(); throw; }
    });

    public Task StopAsync() => Execute(() =>
    {
        IEC104Server? previous;
        lock (sync) { previous = server; server = null; revision++; }
        if (previous == null) return;
        try { previous.ServerClose(); }
        finally { previous.Dispose(); }
    });

    public Task ConnectAsync(string host, int port, ushort station, int connectMs = 2000, int receiveMs = 2000) => Execute(() =>
    {
        if (client != null) throw new InvalidOperationException("请先断开当前站点。");
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 || station == 0 || connectMs <= 0 || receiveMs <= 0)
            throw new ArgumentException("请检查主机、端口、站号和超时。");
        Reset();
        var next = new IEC104(host, port) { Station = station, ConnectTimeOut = connectMs, ReceiveTimeOut = receiveMs };
        lock (sync) client = next;
        next.OnIEC104MessageReceived += Receive;
        try { DeviceValues.Check(next.ConnectServer()); }
        catch { DisconnectClient(); throw; }
    });

    public Task DisconnectAsync() => Execute(DisconnectClient);
    private void DisconnectClient()
    {
        IEC104? previous;
        lock (sync) { previous = client; client = null; }
        if (previous == null) return;
        previous.OnIEC104MessageReceived -= Receive;
        try { previous.ConnectClose(); }
        finally { previous.Dispose(); }
    }
    public void ClearFrames()
    {
        lock (sync) { history.Clear(); revision++; }
    }

    public Task InterrogateAsync(int mode = 0) => Execute(() =>
    {
        var c = Client;
        DeviceValues.Check(mode switch
        {
            0 => c.TotalSubscriptions(),
            1 => c.TotalSubscriptions(0x01),
            2 => c.TotalSubscriptions(0x03),
            3 => c.SendFrameIMessage([0x65, 0x01, 0x07, 0x00, (byte)c.Station, (byte)(c.Station >> 8), 0, 0, 0, 1]),
            _ => throw new ArgumentException("请选择总召类型。")
        });
    });

    public Task SendUAsync(byte function) => Execute(() =>
    {
        if (function is not (0x07 or 0x13 or 0x43)) throw new ArgumentException("未知 U 帧。");
        DeviceValues.Check(Client.SendFrameUMessage(function));
    });

    public Task SendIAsync(string text) => Execute(() =>
    {
        var bytes = Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
        if (bytes.Length is < 6 or > 249) throw new ArgumentException("ASDU 长度须为 6–249 字节。");
        DeviceValues.Check(Client.SendFrameIMessage(bytes));
    });

    private static byte State(string input, int max)
    {
        if (input.Equals("true", StringComparison.OrdinalIgnoreCase)) return 1;
        if (input.Equals("false", StringComparison.OrdinalIgnoreCase)) return 0;
        if (!byte.TryParse(input, out var n) || n > max) throw new ArgumentException($"状态须为 0–{max}。");
        return n;
    }

    private static float SingleValue(string value)
    {
        if (!float.TryParse(value, NumberStyles.Float, Invariant, out var n) || !float.IsFinite(n))
            throw new ArgumentException("请输入有效浮点数。");
        return n;
    }
    private static uint Bits(string value) => value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? uint.Parse(value[2..], NumberStyles.HexNumber, Invariant) : uint.Parse(value, Invariant);

    public Task SendControlAsync(byte type, ushort reason, ushort address, string value) => Execute(() =>
    {
        if (reason is < 1 or > 10) throw new ArgumentException("传送原因范围为 1–10。");
        var c = Client;
        DeviceValues.Check(type switch
        {
            45 => c.WriteIec(type, reason, address, State(value, 1) == 1),
            46 or 47 => c.WriteIec(type, reason, address, new[] { State(value, 3) }),
            48 or 49 => c.WriteIec(type, reason, address, short.Parse(value, Invariant)),
            50 => c.WriteIec(type, reason, address, SingleValue(value)),
            51 => c.WriteIec(type, reason, address, BitConverter.GetBytes(Bits(value))),
            _ => throw new ArgumentException("请选择类型 45–51。")
        });
    });

    public Task SetPointAsync(int kind, int address, string value) => Execute(() =>
    {
        var target = Server;
        if (address < 0 || address >= target.SingleYaoXin.Values.Count)
            throw new ArgumentOutOfRangeException(nameof(address), "信息体地址超出模拟站范围。");
        switch (kind)
        {
            case 0: target.SingleYaoXin.Values[address].Value = State(value, 1); break;
            case 1: target.DoubleYaoXin.Values[address].Value = State(value, 3); break;
            case 2: target.YaoCeA.Values[address].Value = short.Parse(value, Invariant); break;
            case 3: target.YaoCeB.Values[address].Value = short.Parse(value, Invariant); break;
            case 4: target.YaoCeC.Values[address].Value = SingleValue(value); break;
            case 5: target.BitArray.Values[address].Value = Bits(value); break;
            default: throw new ArgumentException("未知测点类型。");
        }
        lock (sync) revision++;
    });

    private static IecPoint[] Rows<T>(IEnumerable<IecValueObject<T>> points, int station, int kind, string cause, bool withTime)
        => points.Select(point => new IecPoint(station, kind, point.Address,
            Convert.ToString(point.Value, Invariant) ?? "", $"0x{point.Quality:X2}",
            withTime && point.Time != default ? point.Time.ToString("MM-dd HH:mm:ss.fff") : "—", cause)).ToArray();

    public IecPoint[] ServerPoints(int kind)
    {
        lock (sync)
        {
            var s = server;
            if (s == null) return [];
            return kind switch
            {
                0 => Rows(s.SingleYaoXin.Values, s.PubAddress, kind, "模拟站", false),
                1 => Rows(s.DoubleYaoXin.Values, s.PubAddress, kind, "模拟站", false),
                2 => Rows(s.YaoCeA.Values, s.PubAddress, kind, "模拟站", false),
                3 => Rows(s.YaoCeB.Values, s.PubAddress, kind, "模拟站", false),
                4 => Rows(s.YaoCeC.Values, s.PubAddress, kind, "模拟站", false),
                5 => Rows(s.BitArray.Values, s.PubAddress, kind, "模拟站", false),
                _ => throw new ArgumentException("未知测点类型。")
            };
        }
    }

    private void Receive(object? sender, IEC104MessageEventArgs e)
    {
        try
        {
            string cause = $"{e.TransmissionReason} · {e.GetTransmissionReasonText()}";
            int id = e.StationAddress;
            var timed = e.WithTimeInfo();
            IecPoint[] updates = e.TypeID switch
            {
                1 or 30 => Rows(IecValueObject<byte>.ParseYaoXinValue(e), id, 0, cause, timed),
                3 or 31 => Rows(IecValueObject<byte>.ParseYaoXinValue(e), id, 1, cause, timed),
                9 or 21 or 34 => Rows(IecValueObject<short>.ParseInt16Value(e), id, 2, cause, timed),
                11 or 35 => Rows(IecValueObject<short>.ParseInt16Value(e), id, 3, cause, timed),
                13 or 36 => Rows(IecValueObject<float>.ParseFloatValue(e), id, 4, cause, timed),
                7 or 33 => Rows(IecValueObject<uint>.ParseUInt32Value(e), id, 5, cause, timed),
                _ => []
            };
            lock (sync)
            {
                if (sender != client || client == null) return;
                if (history.Count == 200) history.Dequeue();
                history.Enqueue(new(++received, DateTime.Now.ToString("HH:mm:ss.fff"), id, e.TypeID,
                    e.GetTypeIDText(), cause, e.InfoObjectCount, BitConverter.ToString(e.ASDU).Replace('-', ' ')));
                if (e.TypeID == 100 && e.TransmissionReason == 10) completed++;
                foreach (var p in updates)
                {
                    var key = (p.Station, p.Kind, p.Address);
                    if (values.Count >= 200_000 && !values.ContainsKey(key)) { lastError = "测点缓存已达 20 万项。"; break; }
                    values[key] = p;
                }
                revision++;
            }
        }
        catch (Exception ex) { lock (sync) { lastError = ex.Message; revision++; } }
    }
}
