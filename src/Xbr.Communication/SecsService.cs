using System.Net;
using System.Text;
using HslCommunication;
using HslCommunication.Core.Net;
using HslCommunication.Secs;
using HslCommunication.Secs.Types;
using Newtonsoft.Json;

namespace Xbr.Communication;

public sealed class SecsService
{
    public static bool Supports(string form) => form is "FormSecsGem" or "FormSecsHsmsServer";

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private readonly Queue<SecsEntry> history = [];
    private long version, total, received, sent, bytes;
    private volatile SecsHsms? client;
    private volatile SecsHsmsServer? server;
    private volatile Dictionary<(byte, byte), SecsTemplate> hostRules = [];
    private volatile Dictionary<(byte, byte), SecsTemplate> equipmentRules = [];
    public int Sessions => server?.GetPipeSessions().Length ?? 0;
    public event Action? Changed;

    public void SetRules(bool equipment, IEnumerable<SecsTemplate> rules)
    {
        var next = new Dictionary<(byte, byte), SecsTemplate>();
        foreach (var item in rules)
        {
            item.Validate();
            if (next.Count >= 256) throw new ArgumentException("最多可配置 256 条 SECS 消息。");
            if (!next.TryAdd((item.Stream, item.Function), item))
                throw new ArgumentException("S/F 组合重复：" + item.Key);
        }
        if (equipment) equipmentRules = next; else hostRules = next;
    }

    private static void Check(SecsOptions settings)
    {
        if (settings.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(settings.Host) ||
            settings.ReceiveTimeout is < 1 or > 120000 || settings.ConnectTimeout is < 1 or > 120000 ||
            settings.MaxSessions is 0)
            throw new ArgumentException("请核对地址、端口、超时以及最大连接数。");
    }

    public (long Received, long Sent) ServerCounters { get { lock (sync) return (received, sent); } }

    public SecsTraffic? Snapshot(long since = -1)
    {
        int count = Sessions;
        lock (sync) return version == since ? null : new(version, received, sent, count, history.Reverse().ToArray());
    }

    public void Clear()
    {
        lock (sync) { history.Clear(); bytes = 0; version++; }
        Changed?.Invoke();
    }

    private static int Weight(SecsRender data) => data.Xml.Length + data.Code.Length +
        data.CompactCode.Length + data.Sml.Length + data.Hex.Length;

    private void Append(bool equipment, bool inbound, string header, uint? id, SecsRender body, string info = "")
    {
        lock (sync)
        {
            long weight = Weight(body);
            while (history.Count > 0 && (history.Count >= 300 || bytes + weight > 2_000_000))
                bytes -= Weight(history.Dequeue().Body);
            if (equipment) { if (inbound) received++; else sent++; }
            bytes += weight;
            history.Enqueue(new(++total, DateTime.Now.ToString("HH:mm:ss.fff"), equipment ? "设备" : "主机",
                inbound ? "RX" : "TX", header, id, body, info));
            version++;
        }
        Changed?.Invoke();
    }

    private static string Key(byte s, byte f, bool wait) => $"S{s}F{f}" + (wait ? " W" : "");
    private void Record(bool equipment, SecsMessage item, SecsRender body)
    {
        bool control = item.StreamNo == 0 && item.FunctionNo == 0;
        string name = control ? $"控制帧 {item.BlockNo >> 8}/{item.BlockNo & 255}" : Key(item.StreamNo, item.FunctionNo, item.W);
        Append(equipment, true, name, item.MessageID, body);
        if (control && (item.BlockNo & 1) == 1)
            Append(equipment, false, $"控制帧 {item.BlockNo >> 8}/{(item.BlockNo + 1) & 255}",
                item.MessageID, SecsRender.Empty, "HSL 自动应答");
    }

    public Task StartAsync(SecsOptions options) => gate.LockAsync(() => Task.Run(() =>
    {
        Check(options);
        if (server != null) throw new InvalidOperationException("HSMS 服务已启动。");
        var next = new SecsHsmsServer
        {
            LocalAddress = IPAddress.Loopback,
            DeviceId = options.DeviceId,
            StringEncoding = SecsCodec.Resolve(options.EncodingIndex)
        };
        if (options.MaxSessions is uint max) next.SessionsMax = max;
        next.OnSecsMessageReceived += ReceivePrimary;
        lock (sync) { received = sent = 0; version++; }
        server = next;
        try { next.ServerStart(options.Port); }
        catch { Stop(); throw; }
    }));

    private void ReceivePrimary(object sender, PipeSession pipe, SecsMessage message)
    {
        if (sender is not SecsHsmsServer target || server != target) return;
        try
        {
            var encoding = target.StringEncoding;
            var request = message.FunctionNo == 0 ? SecsRender.Empty : SecsCodec.Render(message.GetItemValues(), encoding);
            Record(true, message, request);
            if (!equipmentRules.TryGetValue((message.StreamNo, message.FunctionNo), out var item)) return;
            var reply = SecsCodec.Read(item.Xml);
            byte function = checked((byte)(message.FunctionNo + 1));
            DeviceValues.Check(target.SendByCommand(pipe, message, item.Stream, function, reply));
            Append(true, false, Key(item.Stream, function, false), message.MessageID, SecsCodec.Render(reply, encoding));
        }
        catch (Exception ex) { Append(true, true, "设备消息错误", message.MessageID, SecsRender.Empty, ex.Message); }
    }

    private void Stop()
    {
        var old = server;
        server = null;
        if (old == null) return;
        old.OnSecsMessageReceived -= ReceivePrimary;
        old.ServerClose();
    }

    public Task StopAsync() => gate.LockAsync(() => Task.Run(Stop));

    public Task ConnectAsync(SecsOptions options) => gate.LockAsync(() => Task.Run(() =>
    {
        Check(options);
        Disconnect();
        var next = new SecsHsms(options.Host, options.Port)
        {
            DeviceID = options.DeviceId,
            StringEncoding = SecsCodec.Resolve(options.EncodingIndex),
            AutoBackS1F1 = options.AutoBack,
            InitializationS0F0 = options.Select,
            ConnectTimeOut = options.ConnectTimeout,
            ReceiveTimeOut = options.ReceiveTimeout
        };
        next.OnSecsMessageReceived += ReceiveHost;
        client = next;
        try { DeviceValues.Check(next.ConnectServer()); }
        catch { Disconnect(); throw; }
    }));

    private void ReceiveHost(object sender, SecsMessage message)
    {
        if (sender is not SecsHsms source || client != source) return;
        try
        {
            var encoding = source.StringEncoding;
            Record(false, message, message.FunctionNo == 0 ? SecsRender.Empty : SecsCodec.Render(message.GetItemValues(), encoding));
            if (message.FunctionNo % 2 == 0 || !hostRules.TryGetValue((message.StreamNo, message.FunctionNo), out var item)
                || item.Alternate == null) return;
            var reply = SecsCodec.Read(item.Alternate);
            DeviceValues.Check(source.SendByCommand(message, reply, item.Wait));
            Append(false, false, Key(item.Stream, (byte)(item.Function + 1), item.Wait), message.MessageID,
                SecsCodec.Render(reply, encoding));
        }
        catch (Exception ex) { Append(false, true, "主机消息错误", message.MessageID, SecsRender.Empty, ex.Message); }
    }

    private void Disconnect()
    {
        var old = client;
        client = null;
        if (old == null) return;
        old.OnSecsMessageReceived -= ReceiveHost;
        old.ConnectClose();
    }

    public Task DisconnectAsync() => gate.LockAsync(() => Task.Run(Disconnect));

    private SecsHsms Connected => client ?? throw new InvalidOperationException("请先连接设备。");

    public Task<SecsRender> SendAsync(SecsTemplate item, bool read, bool equipment = false, int timeout = 5000) =>
        gate.LockAsync(() => Task.Run(() =>
        {
            item.Validate();
            if (timeout is < 1 or > 120000) throw new ArgumentOutOfRangeException(nameof(timeout));
            var data = SecsCodec.Read(item.Xml);
            if (equipment)
            {
                var active = server ?? throw new InvalidOperationException("请先启动 HSMS 虚拟设备。");
                var session = active.GetPipeSessions().FirstOrDefault() ?? throw new InvalidOperationException("尚无客户端。");
                var outgoing = SecsCodec.Render(data, active.StringEncoding);
                if (read)
                {
                    Append(true, false, item.Label, null, outgoing);
                    var reply = active.ReadSecsMessage(session, item.Stream, item.Function, data, item.Wait, timeout);
                    DeviceValues.Check(reply);
                    return SecsCodec.Render(reply.Content.GetItemValues(), active.StringEncoding);
                }
                var result = active.PublishSecsMessage(item.Stream, item.Function, data, item.Wait);
                DeviceValues.Check(result);
                Append(true, false, item.Label, result.Content, outgoing);
                return outgoing;
            }

            var host = Connected;
            var sentBody = SecsCodec.Render(data, host.StringEncoding);
            if (read)
            {
                Append(false, false, item.Label, null, sentBody);
                var reply = host.ReadSecsMessage(item.Stream, item.Function, data, item.Wait);
                DeviceValues.Check(reply);
                var answer = SecsCodec.Render(reply.Content.GetItemValues(), host.StringEncoding);
                Record(false, reply.Content, answer);
                return answer;
            }
            var tx = host.SendByCommand(item.Stream, item.Function, data, item.Wait);
            DeviceValues.Check(tx);
            Append(false, false, item.Label, tx.Content, sentBody);
            return sentBody;
        }));

    public Task ControlAsync(byte p, byte s) => gate.LockAsync(() => Task.Run(() =>
    {
        DeviceValues.Check(Connected.SendControlMessage(p, s));
        Append(false, false, $"控制帧 {p}/{s}", null, SecsRender.Empty);
    }));

    // GEM uses ISecs internally. Capture the typed request and its reply before GEM parses
    // the payload, including a denied command or a response containing invalid SVIDs.
    private sealed class GemTrace(SecsService service, SecsHsms host) : ISecs
    {
        private SecsRender Body(byte[] data) => data.Length == 0 ? SecsRender.Empty :
            SecsCodec.Render(SecsValue.ParseFromSource(data, host.StringEncoding), host.StringEncoding);

        public OperateResult<uint> SendByCommand(byte s, byte f, byte[] data, bool wait)
        {
            var sent = host.SendByCommand(s, f, data, wait);
            service.Append(false, false, Key(s, f, wait), sent.IsSuccess ? sent.Content : null,
                Body(data), sent.IsSuccess ? "GEM" : sent.Message);
            return sent;
        }

        public OperateResult<uint> SendByCommand(byte s, byte f, SecsValue data, bool wait) =>
            SendByCommand(s, f, data.ToSourceBytes(host.StringEncoding), wait);

        public OperateResult<SecsMessage> ReadSecsMessage(byte s, byte f, byte[] data, bool wait)
        {
            var result = host.ReadSecsMessage(s, f, data, wait);
            service.Append(false, false, Key(s, f, wait), result.IsSuccess ? result.Content.MessageID : null,
                Body(data), result.IsSuccess ? "GEM" : result.Message);
            if (result.IsSuccess)
                service.Record(false, result.Content, SecsCodec.Render(result.Content.GetItemValues(), host.StringEncoding));
            return result;
        }

        public OperateResult<SecsMessage> ReadSecsMessage(byte s, byte f, SecsValue data, bool wait) =>
            ReadSecsMessage(s, f, data.ToSourceBytes(host.StringEncoding), wait);
    }

    public Task<string> GemAsync(string name, int[] variables) => gate.LockAsync(() => Task.Run(() =>
    {
        if (variables.Length > 512) throw new ArgumentException("最多输入 512 个状态变量编号。");
        var gem = new Gem(new GemTrace(this, Connected));
        static T Result<T>(OperateResult<T> result)
        {
            DeviceValues.Check(result);
            return result.Content;
        }
        static string Json(object? value) => JsonConvert.SerializeObject(value, Formatting.Indented);
        return name switch
        {
            "S1F1" => Json(Result(gem.S1F1_AreYouThere())),
            "S1F11" => Json(Result(variables.Length == 0 ? gem.S1F11_StatusVariableNamelist() : gem.S1F11_StatusVariableNamelist(variables))),
            "S1F13" => Json(Result(gem.S1F13_EstablishCommunications())),
            "S1F15" => Result(gem.S1F15_OfflineRequest()).ToString(),
            "S1F17" => Result(gem.S1F17_OnlineRequest()).ToString(),
            "S2F13" => Result(gem.S2F13_EquipmentConstantRequest()).ToString(),
            _ => throw new ArgumentException("未知的 GEM 命令。")
        };
    }));
}
