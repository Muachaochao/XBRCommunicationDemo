using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public MessagingDefinition? Messaging { get; private set; }
    public bool IsMessaging => Messaging != null;
    public bool IsMqtt => Messaging?.IsMqtt == true;
    public bool IsSubscriber => Messaging?.Protocol == MessagingProtocol.Mqtt;
    public bool IsWebSocket => Messaging?.Protocol == MessagingProtocol.WebSocket;
    public bool SupportsBinary => Messaging?.Protocol != MessagingProtocol.WebSocketQa;
    public string SendLabel => IsSubscriber ? "发布消息" : IsWebSocket ? "发送消息" : "发送请求";
    private MessagingService? messagingService;
    private MessagingService Messenger => messagingService ?? throw new InvalidOperationException("请打开消息通信设备。");
    private long storedBytes;
    private int pendingPackets;

    [ObservableProperty] private int messageTab;
    [ObservableProperty] private string clientId = "XBR-" + Guid.NewGuid().ToString("N")[..8];
    [ObservableProperty] private string messageUser = "";
    [ObservableProperty] private string messagePassword = "";
    [ObservableProperty] private string messagePath = "/";
    [ObservableProperty] private string keepAlive = "60";
    [ObservableProperty] private bool cleanSession = true;
    [ObservableProperty] private string topicFilter = "A";
    [ObservableProperty] private string publishTopic = "A";
    [ObservableProperty] private string messageText = "XBR Communication Studio";
    [ObservableProperty] private string serverPayload = "本机服务端消息";
    [ObservableProperty] private bool messageHex;
    [ObservableProperty] private bool retained;
    [ObservableProperty] private bool echo = true;
    [ObservableProperty] private bool receiveHex;
    [ObservableProperty] private bool pausePackets;
    [ObservableProperty] private int qosIndex;
    [ObservableProperty] private MessagePeer? selectedPeer;
    [ObservableProperty] private PacketRecord? selectedPacket;
    [ObservableProperty] private string receivedBody = "";
    [ObservableProperty] private string subscriptionStatus = "尚未订阅";
    [ObservableProperty] private string packetStatus = "等待消息";
    public ObservableCollection<MessagePeer> Peers { get; } = [];
    public ObservableCollection<PacketRecord> Packets { get; } = [];
    public string[] QosLevels { get; } = ["0 · 至多一次", "1 · 至少一次", "2 · 恰好一次"];
    private readonly HashSet<string> topics = new(StringComparer.Ordinal);

    partial void OnMessageTabChanged(int value)
    {
        if (IsMessaging) SelectedTab = value == 0 ? 0 : ServerTab;
    }
    partial void OnSelectedPacketChanged(PacketRecord? value) => DisplayPacket();
    partial void OnReceiveHexChanged(bool value) => DisplayPacket();
    partial void OnEchoChanged(bool value) { if (messagingService != null) Messenger.Echo = value; }

    private void DisplayPacket()
    {
        if (SelectedPacket is not { } item) { ReceivedBody = ""; return; }
        const int limit = 32768;
        var data = item.Data.AsSpan(0, Math.Min(item.Size, limit));
        ReceivedBody = (ReceiveHex ? Convert.ToHexString(data) : Encoding.UTF8.GetString(data)) +
            (item.Size > limit ? Environment.NewLine + "仅显示前 32 KiB" : "");
    }

    private void InitializeMessaging()
    {
        messagingService = new(Messaging!);
        Messenger.Message += message => Dispatcher.UIThread.Post(() =>
        {
            if (!closing) AppendSimulationLog(message);
        });
        Messenger.Lost += () => Dispatcher.UIThread.Post(() =>
        {
            if (closing || !IsConnected) return;
            IsConnected = false;
            HasError = true;
            ResetSubscriptions();
            Status = "连接已断开";
            Log("消息连接已断开，请检查参数后重新连接。");
        });
        Messenger.Packet += ReceivePacket;
        Port = ServerPort = "1883";
        Address = PublishTopic;
        DataType = "String";
        MessageTab = Page.IsServer ? 1 : 0;
    }

    private void ReceivePacket(PacketRecord item)
    {
        if (Interlocked.Increment(ref pendingPackets) > 250)
        {
            Interlocked.Decrement(ref pendingPackets);
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Decrement(ref pendingPackets);
            if (closing || PausePackets) return;
            var follow = SelectedPacket == null || SelectedPacket == Packets.FirstOrDefault();
            Packets.Insert(0, item);
            storedBytes += item.Size;
            while (Packets.Count > 1 && (Packets.Count > 250 || storedBytes > 4 * 1024 * 1024))
            {
                storedBytes -= Packets[^1].Size;
                Packets.RemoveAt(Packets.Count - 1);
            }
            if (follow || SelectedPacket == null) SelectedPacket = item;
            PacketStatus = $"{Packets.Count} 条 · {storedBytes:N0} 字节";
        });
    }

    private MessagingOptions MessageOptions() => new(Host.Trim(), int.Parse(Port), ClientId.Trim(),
        int.Parse(ConnectTimeout), int.Parse(ReceiveTimeout), MessagePath, MessageUser, MessagePassword,
        CleanSession, IsMqtt ? int.Parse(KeepAlive) : 60);

    private Task StartMessageServer(int port) => Messenger.StartAsync(port,
        IsMqtt ? MessageUser : "", IsMqtt ? MessagePassword : "");

    private async Task StartMessagingDemo()
    {
        try
        {
            await StartDemoServer();
            UseSimulatorAsClient();
            await ConnectCore();
            if (IsSubscriber)
            {
                await ChangeSubscription(false);
                await Task.Delay(100);
            }
            await SendMessageCore();
        }
        catch
        {
            await DisconnectCore();
            await StopSimulatorAsync();
            throw;
        }
    }

    private void ResetSubscriptions()
    {
        topics.Clear();
        SubscriptionStatus = "尚未订阅";
    }

    [RelayCommand] private Task Subscribe() => Run(() => ChangeSubscription(false));
    [RelayCommand] private Task Unsubscribe() => Run(() => ChangeSubscription(true));
    private async Task ChangeSubscription(bool remove)
    {
        var topic = TopicFilter.Trim();
        await Messenger.SubscribeAsync(topic, remove);
        if (remove) topics.Remove(topic); else topics.Add(topic);
        SubscriptionStatus = topics.Count == 0 ? "尚未订阅" : "已订阅 " + string.Join("、", topics);
        Log((remove ? "取消订阅 " : "订阅 ") + topic);
    }

    private byte[] Payload(string text) => MessageHex
        ? Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))))
        : Encoding.UTF8.GetBytes(text);

    [RelayCommand] private Task SendMessage() => Run(SendMessageCore);
    private async Task SendMessageCore()
    {
        var data = Payload(MessageText);
        await Messenger.SendAsync(PublishTopic.Trim(), data, QosIndex, Retained, MessageHex);
        Log($"客户端已发送 {data.Length} 字节");
    }
    [RelayCommand]
    private Task RefreshPeers() => Run(async () =>
    {
        var sessions = await Messenger.SessionsAsync();
        Peers.Clear();
        foreach (var peer in sessions) Peers.Add(peer);
        SelectedPeer = Peers.FirstOrDefault();
        Log($"在线客户端 {sessions.Length} 个");
    });
    [RelayCommand]
    private Task PushMessage(string destination) => Run(async () =>
    {
        var target = destination == "one" ? SelectedPeer?.Name ?? throw new ArgumentException("请先刷新并选择客户端。") : null;
        await Messenger.BroadcastAsync(PublishTopic, Payload(ServerPayload), Retained, MessageHex, target);
        Log(target == null ? "服务端已发布消息" : $"服务端已发送到 {target}");
    });
    [RelayCommand]
    private void ClearPackets()
    {
        Packets.Clear();
        SelectedPacket = null;
        storedBytes = 0;
        PacketStatus = "等待消息";
    }
}
