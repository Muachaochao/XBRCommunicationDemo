using System.Net;
using System.Text;
using HslCommunication;
using HslCommunication.MQTT;
using HslCommunication.WebSocket;

namespace Xbr.Communication;

public enum MessagingProtocol { Mqtt, MqttSync, WebSocket, WebSocketQa }

public sealed record MessagingDefinition(string Title, MessagingProtocol Protocol)
{
    public bool IsMqtt => Protocol is MessagingProtocol.Mqtt or MessagingProtocol.MqttSync;
    public bool IsSession => Protocol is MessagingProtocol.Mqtt or MessagingProtocol.WebSocket;
    public static MessagingDefinition? ForPage(string form) => form switch
    {
        "FormMqttClient" or "FormMqttServer" => new("MQTT", MessagingProtocol.Mqtt),
        "FormMqttSyncClient" => new("MQTT 同步通信", MessagingProtocol.MqttSync),
        "FormWebsocketClient" or "FormWebsocketServer" => new("WebSocket", MessagingProtocol.WebSocket),
        "FormWebsocketQANet" => new("WebSocket 问答", MessagingProtocol.WebSocketQa),
        _ => null
    };
}

public sealed record MessagingOptions(string Host, int Port, string Id, int ConnectTimeout = 5000, int ReadTimeout = 5000,
    string Path = "/", string User = "", string Password = "", bool Clean = true, int KeepAlive = 60);
public sealed record MessagePeer(string Name, string Protocol, string Topics);
public sealed record PacketRecord(DateTime At, string Direction, string Topic, byte[] Data)
{
    public string Clock => At.ToString("HH:mm:ss.fff");
    public int Size => Data.Length;
    public string Preview => Encoding.UTF8.GetString(Data.AsSpan(0, Math.Min(200, Size))).ReplaceLineEndings(" ");
    public string Text => Encoding.UTF8.GetString(Data);
    public string Hex => Convert.ToHexString(Data);
}

// One independent broker and client for each document. All demo servers bind to IPv4 loopback.
public sealed class MessagingService(MessagingDefinition definition)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private MqttClient? mqtt;
    private MqttSyncClient? sync;
    private WebSocketClient? socket;
    private WebSocketQANet? qa;
    private MqttServer? broker;
    private WebSocketServer? server;
    public event Action<string>? Message;
    public event Action<PacketRecord>? Packet;
    public event Action? Lost;
    public int Port { get; private set; }
    public bool Echo { get; set; } = true;
    public int Count => broker?.OnlineCount ?? server?.OnlineCount ?? 0;

    private void Record(string direction, string topic, byte[] bytes) =>
        Packet?.Invoke(new(DateTime.Now, direction, topic, bytes));

    public Task StartAsync(int port, string user = "", string password = "") => gate.LockAsync(() => Task.Run(() =>
    {
        if (server != null || broker != null) throw new InvalidOperationException("服务已经运行。");
        if (port is < 1 or > 65535) throw new ArgumentException("端口范围为 1–65535。");
        if (definition.IsMqtt)
        {
            var next = new MqttServer { LocalAddress = IPAddress.Loopback };
            if (user.Length != 0 || password.Length != 0)
            {
                if (user.Length == 0 || password.Length == 0) throw new ArgumentException("请同时填写账号和口令，或全部留空。");
                next.ClientVerification += (_, _, name, secret) => user == name && password == secret ? 0 : 5;
            }
            next.OnClientConnected += peer => Message?.Invoke($"上线 · {peer.ClientId}");
            next.OnClientDisConnected += peer => Message?.Invoke($"离线 · {peer.ClientId}");
            next.OnClientApplicationMessageReceive += (peer, packet) =>
            {
                Record("服务端收到", packet.Topic, packet.Payload);
                if (peer.Protocol != "HUSL") return;
                var sample = packet.Topic == "A";
                var response = sample ? Encoding.UTF8.GetBytes("这是回传的一条测试数据") : packet.Payload;
                next.PublishTopicPayload(peer, sample ? "B" : packet.Topic, response);
            };
            try { next.ServerStart(port); broker = next; }
            catch { next.ServerClose(); throw; }
        }
        else
        {
            var next = new WebSocketServer { LocalAddress = IPAddress.Loopback };
            next.OnClientConnected += peer => Message?.Invoke($"上线 · {peer.Remote} · {peer.Url}");
            next.OnClientDisConnected += peer => Message?.Invoke($"离线 · {peer.Remote}");
            next.OnClientApplicationMessageReceive += (peer, packet) =>
            {
                Record("服务端收到", peer.Url, packet.Payload);
                if (!Echo && !peer.IsQASession) return;
                if (packet.OpCode == 2) next.SendClientPayload(peer, packet.Payload);
                else next.SendClientPayload(peer, Encoding.UTF8.GetString(packet.Payload));
            };
            try { next.ServerStart(port); server = next; }
            catch { next.ServerClose(); throw; }
        }
        Port = port;
        Message?.Invoke($"监听 127.0.0.1:{Port}");
    }));

    public Task StopAsync() => gate.ReleaseResourceAsync(() => server != null || broker != null, () =>
    {
        var prior = broker;
        var old = server;
        server = null;
        broker = null;
        Port = 0;
        prior?.ServerClose();
        old?.ServerClose();
    });

    public Task ConnectAsync(MessagingOptions options) => gate.LockAsync(() => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(options.Host) || options.Port is < 1 or > 65535 ||
            options.ConnectTimeout <= 0 || options.ReadTimeout <= 0) throw new ArgumentException("请检查主机、端口和超时时间。");
        Disconnect();
        if (definition.IsMqtt)
        {
            if (string.IsNullOrWhiteSpace(options.Id)) throw new ArgumentException("请输入客户端 ID。");
            if (options.KeepAlive is < 2 or > 65535) throw new ArgumentException("保活时间应为 2–65535 秒。");
            var settings = new MqttConnectionOptions
            {
                IpAddress = options.Host,
                Port = options.Port,
                ClientId = options.Id,
                ConnectTimeout = options.ConnectTimeout,
                CleanSession = options.Clean,
                KeepAlivePeriod = TimeSpan.FromSeconds(options.KeepAlive),
                KeepAliveSendInterval = TimeSpan.FromSeconds(options.KeepAlive / 2.0)
            };
            if (options.User.Length != 0) settings.Credentials = new MqttCredential(options.User, options.Password);
            if (definition.Protocol == MessagingProtocol.MqttSync)
            {
                var next = new MqttSyncClient(settings) { ReceiveTimeOut = options.ReadTimeout };
                try { DeviceValues.Check(next.ConnectServer()); sync = next; }
                catch { next.ConnectClose(); throw; }
            }
            else
            {
                var next = new MqttClient(settings);
                next.OnMqttMessageReceived += (_, packet) => Record("订阅收到", packet.Topic, packet.Payload);
                next.OnNetworkError += (_, _) => { if (mqtt == next) Lost?.Invoke(); };
                try { DeviceValues.Check(next.ConnectServer()); mqtt = next; }
                catch { next.ConnectClose(); throw; }
            }
        }
        else if (definition.Protocol == MessagingProtocol.WebSocketQa)
        {
            var next = new WebSocketQANet(options.Host, options.Port)
            { ConnectTimeOut = options.ConnectTimeout, ReceiveTimeOut = options.ReadTimeout };
            try { DeviceValues.Check(next.ConnectServer()); qa = next; }
            catch { next.ConnectClose(); throw; }
        }
        else
        {
            var next = new WebSocketClient(options.Host, options.Port, options.Path) { ConnectTimeOut = options.ConnectTimeout };
            next.OnClientApplicationMessageReceive += packet => Record("客户端收到", options.Path, packet.Payload);
            next.OnNetworkError += (_, _) => { if (socket == next) Lost?.Invoke(); };
            try { DeviceValues.Check(next.ConnectServer()); socket = next; }
            catch { next.ConnectClose(); throw; }
        }
    }));

    public Task DisconnectAsync() => gate.ReleaseResourceAsync(
        () => mqtt != null || socket != null || sync != null || qa != null, Disconnect);
    private void Disconnect()
    {
        var oldMqtt = mqtt; mqtt = null;
        var oldWs = socket; socket = null;
        oldMqtt?.ConnectClose();
        oldWs?.ConnectClose();
        sync?.ConnectClose(); sync = null;
        qa?.ConnectClose(); qa = null;
    }

    private static string TopicName(string value, bool subscription = false)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > 65535)
            throw new ArgumentException("请填写有效的主题名称。");
        if (!subscription && value.IndexOfAny(['#', '+']) >= 0) throw new ArgumentException("发布主题不能含有通配符。");
        var levels = value.Split('/');
        for (var i = 0; i < levels.Length; i++)
            if ((levels[i].Contains('#') && (i != levels.Length - 1 || levels[i] != "#")) ||
                (levels[i].Contains('+') && levels[i] != "+")) throw new ArgumentException("主题通配符应独占一层，# 只能放在末尾。");
        return value;
    }

    public Task SubscribeAsync(string topic, bool remove = false) => gate.LockAsync(() => Task.Run(() =>
    {
        var client = mqtt ?? throw new InvalidOperationException("请连接 MQTT 客户端。");
        var filter = TopicName(topic, true);
        DeviceValues.Check(remove ? client.UnSubscribeMessage(filter) : client.SubscribeMessage(filter));
    }));

    public Task SendAsync(string topic, byte[] data, int qos = 0, bool retain = false, bool binary = false) =>
        gate.LockAsync(() => Task.Run(() =>
        {
            if (qos is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(qos));
            if (mqtt != null)
                DeviceValues.Check(mqtt.PublishMessage(new MqttApplicationMessage
                {
                    Topic = TopicName(topic),
                    Payload = data,
                    Retain = retain,
                    QualityOfServiceLevel = (MqttQualityOfServiceLevel)qos
                }));
            else if (sync != null)
            {
                var reply = sync.Read(TopicName(topic), data);
                DeviceValues.Check(reply);
                Record("同步应答", reply.Content1, reply.Content2);
            }
            else if (socket != null)
                DeviceValues.Check(binary ? socket.SendServer(2, false, data) : socket.SendServer(Encoding.UTF8.GetString(data)));
            else if (qa != null)
            {
                if (binary) throw new InvalidOperationException("WebSocket 问答仅支持文本。");
                var reply = qa.ReadFromServer(Encoding.UTF8.GetString(data));
                DeviceValues.Check(reply);
                Record("问答返回", "/", Encoding.UTF8.GetBytes(reply.Content));
            }
            else throw new InvalidOperationException("请先连接消息服务。");
            Message?.Invoke($"发送 {data.Length} 字节 · {topic}");
        }));

    public Task BroadcastAsync(string topic, byte[] data, bool retain, bool binary, string? target = null) =>
        gate.LockAsync(() => Task.Run(() =>
        {
            if (broker != null)
            {
                if (target == null) broker.PublishTopicPayload(TopicName(topic), data, retain);
                else broker.PublishTopicPayload(target, TopicName(topic), data, retain);
            }
            else if (server != null)
            {
                if (target != null)
                {
                    var peer = server.OnlineSessions.FirstOrDefault(p => p.Remote.ToString() == target)
                        ?? throw new InvalidOperationException("该客户端已断开。");
                    if (binary) server.SendClientPayload(peer, data);
                    else server.SendClientPayload(peer, Encoding.UTF8.GetString(data));
                }
                else if (binary) server.PublishAllClientPayload(data);
                else server.PublishAllClientPayload(Encoding.UTF8.GetString(data));
            }
            else throw new InvalidOperationException("请先启动本机服务。");
            Message?.Invoke($"服务端发送 {data.Length} 字节");
        }));

    public Task<MessagePeer[]> SessionsAsync() => gate.LockAsync(() => Task.Run(() =>
    {
        if (broker != null) return broker.OnlineSessions.Select(peer =>
            new MessagePeer(peer.ClientId, peer.Protocol, string.Join(", ", peer.GetTopics()))).ToArray();
        return server?.OnlineSessions.Select(peer =>
            new MessagePeer(peer.Remote.ToString(), peer.IsQASession ? "问答" : "WebSocket", peer.Url)).ToArray() ?? [];
    }));
}
