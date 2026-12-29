using System.Net;
using System.Reflection;
using System.Text;
using HslCommunication.LogNet;
using HslCommunication.Profinet.OpenProtocol;

namespace Xbr.Communication;

public sealed record OpenSettings(string Host, int Port, int ConnectTimeout = 5000, int ReceiveTimeout = 5000,
    int Revision = 1, bool AutoAck = false, bool KeepAlive = true, string Extra = "");

public sealed record OpenSubscription(OpenFrame Frame, long Count)
{
    public string Number => Frame.Number;
    public int Revision => Frame.Revision;
    public string Time => Frame.Time;
}

public sealed record OpenTraffic(string Time, string Direction, string Number, string Text);
public sealed record OpenSnapshot(long Version, long Total, OpenSubscription[] Last, OpenAlarm[] Alarms,
    OpenTraffic[] Traffic, bool Subscribed, int Peers, long Received, long Sent, string Connection);

public sealed class OpenInbox
{
    private readonly object sync = new();
    private readonly Dictionary<int, OpenSubscription> messages = [];
    private readonly Queue<int> order = [];
    private readonly LinkedList<OpenAlarm> alarms = [];
    private LinkedListNode<OpenAlarm>? current;
    private long alarmId;
    public event Action? Changed;
    private readonly Queue<OpenTraffic> traffic = [];
    private long version, total, rx, tx;
    private bool subscribed;
    private string connection = "尚未建立连接";

    public void Accept(string text)
    {
        if (text.Length is < 20 or > 10000 || !int.TryParse(text.AsSpan(4, 4), out _)) return;
        var item = OpenFrame.Parse(text);
        lock (sync)
        {
            total++;
            if (OpenAlarm.From(alarmId + 1, item) is { } alarm)
            {
                subscribed = true;
                if (item.Mid is 71 or 76 && current != null && current.Value.Code == alarm.Code &&
                    current.Value.DeviceTime == alarm.DeviceTime)
                {
                    // A repeated current alarm refreshes the timestamp without resetting acknowledgement.
                    current.Value = current.Value with { Frame = current.Value.Frame with { At = item.At } };
                }
                else
                {
                    alarmId++;
                    var node = alarms.AddFirst(alarm);
                    if (item.Mid is 71 or 76) current = node;
                    if (alarms.Count > 1000)
                    {
                        if (alarms.Last == current) current = null;
                        alarms.RemoveLast();
                    }
                }
            }
            if (!messages.TryGetValue(item.Mid, out var row))
            {
                if (order.Count >= 200) messages.Remove(order.Dequeue());
                order.Enqueue(item.Mid);
            }
            messages[item.Mid] = new(item, (row?.Count ?? 0) + 1);
            version++;
        }
        Changed?.Invoke();
    }

    internal void Log(bool inbound, string text)
    {
        lock (sync)
        {
            if (inbound) rx++; else tx++;
            if (traffic.Count >= 200) traffic.Dequeue();
            string mid = text.Length >= 8 ? text.Substring(4, 4) : "—";
            traffic.Enqueue(new(DateTime.Now.ToString("HH:mm:ss.fff"), inbound ? "RX" : "TX", mid,
                text[..Math.Min(text.Length, 10000)].TrimEnd('\0')));
            version++;
        }
        Changed?.Invoke();
    }

    internal void Connected(string status)
    {
        lock (sync)
        {
            order.Clear();
            messages.Clear();
            total = 0;
            subscribed = false;
            connection = status;
            version++;
        }
        Changed?.Invoke();
    }

    internal void SetAlarm(bool enabled)
    {
        lock (sync) { subscribed = enabled; version++; }
    }

    public bool MarkConfirmed(long sequence)
    {
        lock (sync)
        {
            if (current?.Value.Sequence != sequence || current.Value.ConfirmedAt != null) return false;
            current.Value = current.Value with { ConfirmedAt = DateTime.Now };
            version++;
        }
        Changed?.Invoke();
        return true;
    }

    public void ClearAlarms()
    {
        lock (sync) { alarms.Clear(); current = null; version++; }
    }

    internal void ClearTraffic()
    {
        lock (sync) { traffic.Clear(); rx = tx = 0; version++; }
    }

    public (long Received, long Sent) Counts { get { lock (sync) return (rx, tx); } }

    public OpenSnapshot? Snapshot(int peers = 0, long since = -1)
    {
        lock (sync)
        {
            if (version == since) return null;
            return new(version, total, order.Select(k => messages[k]).ToArray(), alarms.ToArray(),
                traffic.Reverse().ToArray(), subscribed, peers, rx, tx, connection);
        }
    }
}

public sealed class OpenProtocolService
{
    public static bool Supports(string key) => key is "FormOpenProtocol" or "FormOpenProtocolServer";
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile OpenProtocolNet? client;
    private volatile OpenProtocolServer? server;
    private LogNetSingle? log;
    public OpenInbox Inbox { get; } = new();
    public int Peers => server?.GetPipeSessions().Length ?? 0;
    public OpenSnapshot Snapshot() => Inbox.Snapshot(Peers)!;

    public Task StartAsync(int port, bool loopbackOnly = true) => gate.LockAsync(() => Task.Run(() =>
    {
        if (port is < 1 or > 65535) throw new ArgumentException("请输入 1–65535 的端口号。");
        if (server != null) throw new InvalidOperationException("服务已启动。");
        var sink = new LogNetSingle("") { MaxCacheCount = 512, ConsoleOutput = false };
        var next = new OpenProtocolServer
        {
            LocalAddress = loopbackOnly ? IPAddress.Loopback : IPAddress.Any,
            LogNet = sink
        };
        next.OnPipeMessageReceived += (_, packet) =>
        {
            if (server == next) Inbox.Log(true, Encoding.ASCII.GetString(packet));
        };
        // Only count actual outgoing HSL log lines, including automatic replies and pushes.
        sink.BeforeSaveToFile += (_, e) =>
        {
            e.HslMessage.Cancel = true;
            string line = e.HslMessage.Text ?? "";
            const string token = " Send: ";
            int at = line.IndexOf(token, StringComparison.Ordinal);
            if (server != next || at < 0) return;
            var data = line[(at + token.Length)..];
            if (data.Length >= 20 && int.TryParse(data.AsSpan(0, 4), out int size) && size is >= 20 and <= 9999)
                Inbox.Log(false, data[..Math.Min(data.Length, size)]);
        };
        Inbox.ClearTraffic();
        server = next;
        log = sink;
        try { next.ServerStart(port); }
        catch { CloseServer(); throw; }
    }));

    private void CloseServer()
    {
        var current = server;
        server = null;
        if (current == null) return;
        try { current.ServerClose(); }
        finally
        {
            // 13.0.4 starts a private push timer in the constructor. ServerClose closes sockets only.
            // Stop that instance's timer so repeatedly opening the panel cannot retain stopped servers.
            if (typeof(OpenProtocolServer).GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(current) is System.Threading.Timer timer)
                timer.Dispose();
            log?.Dispose();
            log = null;
        }
    }

    public Task StopAsync() => gate.LockAsync(() => Task.Run(CloseServer));

    private static void Validate(OpenSettings options)
    {
        if (string.IsNullOrWhiteSpace(options.Host) || options.Port is < 1 or > 65535 ||
            options.ConnectTimeout is < 1 or > 120000 || options.ReceiveTimeout is < 1 or > 120000 ||
            options.Revision is < -1 or > 999)
            throw new ArgumentException("请检查地址、端口、连接版本和超时（1–120000 ms）。");
        if (options.Extra.Length > 2048) throw new ArgumentException("额外订阅内容过长。");
        foreach (var item in options.Extra.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('-', StringSplitOptions.TrimEntries);
            if (pair.Length > 2 || pair.Any(s => !int.TryParse(s, out var n) || n is < 1 or > 9999) ||
                (pair.Length == 1 && int.Parse(pair[0]) == 9999))
                throw new ArgumentException("额外订阅格式为 MID 或 MID-应答MID，多个以逗号分隔。");
        }
    }

    public Task ConnectAsync(OpenSettings options) => gate.LockAsync(() => Task.Run(() =>
    {
        Validate(options);
        Disconnect();
        var next = new OpenProtocolNet(options.Host, options.Port)
        {
            ConnectTimeOut = options.ConnectTimeout,
            ReceiveTimeOut = options.ReceiveTimeout,
            KeepAliveMessageEnable = options.KeepAlive,
            AutoAckControllerMessage = options.AutoAck,
            RevisonOnConnected = options.Revision
        };
        next.SetExtraSubscribeMID(options.Extra);
        next.OnReceivedOpenMessage += (sender, e) =>
        {
            if (ReferenceEquals(sender, client) && !string.IsNullOrEmpty(e.Content)) Inbox.Accept(e.Content);
        };
        next.OnConnected += (_, e) =>
        {
            if (client != next) return;
            // FormOpenProtocol always issues MID 0060 after handshake, including reconnects.
            string label = e.IsReconnect ? "重新连接" : "已连接";
            try
            {
                var result = next.ReadCustomer(60, 1, -1, -1, [""]);
                if (client == next) Inbox.Connected(label + "  ·  MID 0060 " + (result.IsSuccess ? "已订阅" : result.Message));
            }
            catch (Exception ex) { if (client == next) Inbox.Connected(label + "  ·  " + ex.Message); }
        };
        client = next;
        try { DeviceValues.Check(next.ConnectServer()); }
        catch { Disconnect(); throw; }
    }));

    public Task<OpenFrame> ReadAsync(OpenRequest request) => gate.LockAsync(() => Task.Run(() =>
    {
        var active = client ?? throw new InvalidOperationException("请先连接控制器。");
        request.Bytes();
        var result = active.ReadCustomer(request.Mid, request.Revision, request.Station, request.Spindle, request.Parameters);
        DeviceValues.Check(result);
        if (request.Mid is 70 or 73) Inbox.SetAlarm(request.Mid == 70);
        return OpenFrame.Parse(result.Content);
    }));

    public Task PublishAsync(OpenRequest request) => gate.LockAsync(() => Task.Run(() =>
    {
        var active = server ?? throw new InvalidOperationException("请先启动服务。");
        request.Bytes(true);
        active.Publish(request.Mid, request.Revision, request.Station, request.Spindle, request.Parameters);
    }));

    private void Disconnect()
    {
        var current = client;
        client = null;
        if (current == null) return;
        current.ConnectClose();
        Inbox.SetAlarm(false);
    }

    public Task DisconnectAsync() => gate.LockAsync(() => Task.Run(Disconnect));
}
