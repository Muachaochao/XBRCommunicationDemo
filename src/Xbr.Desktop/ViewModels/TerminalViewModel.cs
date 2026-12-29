using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Xml;
using System.Xml.Linq;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsTerminal => DeviceCatalog.TerminalTitle(Page.Key) != null;
    public bool HasClientFields => !IsReceiver && !IsUtility && !(IsTerminal && (Page.IsServer || IsConnected));
    public bool ShowSerialFields => IsSerial && HasClientFields;
    public TerminalViewModel? Terminal { get; private set; }

    private void InitializeTerminal()
    {
        ServerPort = Port = "502";
        if (Page.IsServer) SelectedTab = ServerTab;
        if (IsSerial)
        {
            PopulateSerialPorts();
            ApplySerial(SerialSettings.Defaults(Page.Key, SerialPorts.FirstOrDefault() ?? ""));
        }
        Terminal = new(this);
    }

    internal SerialSettings? TerminalCom => UsingCom ? ComSettings() : null;

    internal void TerminalStatus(bool connected, bool listening, string status)
    {
        IsConnected = connected;
        IsServerRunning = listening;
        OnPropertyChanged(nameof(HasClientFields));
        OnPropertyChanged(nameof(ShowSerialFields));
        Status = status;
        ServerStatus = listening ? status : "已停止";
        Negotiated = connected || listening ? status : "";
        OnPropertyChanged(nameof(IdleLabel));
        Log(status);
    }
    internal void ApplyTerminalCom(SerialSettings settings) => ApplySerial(settings);
}

public sealed record TerminalRow(long Id, string Time, string Direction, string Endpoint, int Length, string Content, string Hex, bool Truncated)
{
    public bool IsRx => Direction == "RX";
    public string Preview => (Content.Length > 100 ? Content[..100] + "…" : Content).Replace("\r", "\\r").Replace("\n", "\\n");
}
public sealed record PacketPreset(string Name, string Message, string Description);

public sealed partial class TerminalViewModel(MainViewModel session) : ObservableObject
{
    private TerminalLink? active;
    private TerminalLink? partner;
    private CancellationTokenSource? opening;
    private CancellationTokenSource? sender;
    private Task? sending;
    private long displayRevision = -1;
    private string? priorError;
    private DispatcherTimer? timer;
    private int nextPacket;
    private Task? stopTask;
    private bool stopping;
    private TerminalSnapshot? lastFrame;
    private readonly Dictionary<long, TerminalRow> rendered = [];
    public MainViewModel Session { get; } = session;
    public bool Server => Session.Page.IsServer;
    public bool Network => !Session.IsSerial;
    public bool HasHandshake => !Server && !Session.IsSerial;
    public bool CanEdit => !Online && !Session.IsBusy;
    public bool CanSend => Online && !IsSending && !Session.IsBusy;
    public bool IsUdp => Network && Transport == 1;
    public string[] FlowOptions { get; } = ["无", "XOn / XOff", "RTS / CTS", "RTS + XOn / XOff"];
    private static readonly string[] FlowNames = ["None", "XOnXOff", "RequestToSend", "RequestToSendXOnXOff"];
    public string[] Encodings => FrameCodec.Encodings;
    public string[] Endings => FrameCodec.Endings;
    public string[] Directions { get; } = ["全部", "RX", "TX"];
    public string PayloadHint => SendEncoding == "Hex" ? "十六进制字节，如 01 03 00 00 00 01" : "输入要发送的文本，ASCII 支持 \\0D 等控制字符";
    public string AddressHint => IsUdp ? "UDP 对端来自最近接收的报文" : "TCP 每行对应一次读写，数据可能分段或合并";
    public ObservableCollection<PacketPreset> Packets { get; } = [];
    public string CurrentText => SelectedFrame?.Content ?? "";
    public string CurrentHex => SelectedFrame?.Hex ?? "";
    public string CurrentSize => SelectedFrame is not { } frame ? "选择记录查看完整内容" :
        $"{frame.Direction}   ·   {frame.Endpoint}   ·   {frame.Length:N0} 字节" + (frame.Truncated ? "   ·   仅保留前段" : "");

    [ObservableProperty] private int tab;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsUdp), nameof(AddressHint))] private int transport;
    [ObservableProperty] private string bufferSize = "2048";
    [ObservableProperty] private string bindPort = "";
    [ObservableProperty] private int flow;
    [ObservableProperty] private bool untilEmpty = true;
    [ObservableProperty] private string handshake = "";
    [ObservableProperty] private string txText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PayloadHint))] private string sendEncoding = "Hex";
    [ObservableProperty] private string receiveEncoding = "Hex";
    [ObservableProperty] private string ending = "无";
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private int direction;
    [ObservableProperty] private bool paused;
    [ObservableProperty] private bool broadcast;
    [ObservableProperty] private bool useList;
    [ObservableProperty] private bool cycle;
    [ObservableProperty] private string interval = "1000";
    [ObservableProperty] private bool autoReply;
    [ObservableProperty] private string[] peers = [];
    [ObservableProperty] private string? peer;
    [ObservableProperty] private string endpointSummary = "";
    [ObservableProperty] private string counts = "RX  0 B     TX  0 B";
    [ObservableProperty] private string peerStatus = "0 个会话";
    [ObservableProperty] private string packetName = "";
    [ObservableProperty] private string packetDescription = "";
    [ObservableProperty] private PacketPreset? selectedPacket;
    [ObservableProperty] private TerminalRow[] frames = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CurrentHex), nameof(CurrentText), nameof(CurrentSize))]
    private TerminalRow? selectedFrame;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanSend))] private bool online;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSend))] private bool isSending;

    partial void OnPausedChanged(bool value) { if (!value) Refresh(true); }
    partial void OnFilterChanged(string value) => RenderRows();
    partial void OnDirectionChanged(int value) => RenderRows();
    partial void OnReceiveEncodingChanged(string value) => ResetRows();
    partial void OnSendEncodingChanged(string value) => ResetRows();
    partial void OnAutoReplyChanged(bool value)
    {
        if (active == null || !value) { active?.SetReply(null); return; }
        try
        {
            active.SetReply(FrameCodec.Encode(TxText, SendEncoding, Ending));
            Session.ToolMessage("已锁定当前发送框为自动返回内容，再次开启可更新。");
        }
        catch (Exception ex) { AutoReply = false; Fail(ex.Message); }
    }

    internal void Requery() { OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanSend)); }
    private void Fail(string message) { Session.HasError = true; Session.ToolMessage(message); }

    private int LocalPort() => string.IsNullOrWhiteSpace(BindPort) ? 0 : int.Parse(BindPort);
    private TerminalOptions Settings() => new(Session.Host, int.Parse(Server ? Session.ServerPort : Session.Port),
        Server, IsUdp, Session.LoopbackOnly, LocalPort(), int.Parse(BufferSize), int.Parse(Session.ConnectTimeout),
        Session.TerminalCom, FlowNames[Flow], UntilEmpty);

    public TerminalBookmark Snapshot()
    {
        var config = Settings();
        if (!Session.IsSerial || config.Serial is not { Name.Length: 0 }) config.Validate();
        return new(Transport, BindPort, BufferSize, Flow, UntilEmpty, Session.SerialKindIndex, config.Serial, SendEncoding,
            ReceiveEncoding, Ending, Interval);
    }

    public void Restore(TerminalBookmark? saved)
    {
        if (saved == null) return;
        Transport = Math.Clamp(saved.Transport, 0, 1);
        BindPort = saved.BindPort;
        BufferSize = saved.BufferSize;
        Flow = Math.Clamp(saved.Flow, 0, 3);
        UntilEmpty = saved.UntilEmpty;
        Session.SerialKindIndex = Math.Clamp(saved.SerialKind, 0, 1);
        if (saved.Com != null) Session.ApplyTerminalCom(saved.Com);
        SendEncoding = Encodings.Contains(saved.Tx) ? saved.Tx : "Hex";
        ReceiveEncoding = Encodings.Contains(saved.Rx) ? saved.Rx : "Hex";
        Ending = Endings.Contains(saved.Ending) ? saved.Ending : "无";
        Interval = saved.Interval;
    }

    public async Task StartAsync(bool demo = false)
    {
        if (stopping || active != null) throw new InvalidOperationException("已打开调试会话。");
        stopTask = null;
        opening = new();
        var token = opening.Token;
        try
        {
            if (demo)
            {
                Session.LoopbackOnly = true;
                Session.Host = "127.0.0.1";
                if (Session.IsSerial) Session.SerialKindIndex = 1;
            }
            var settings = Settings();
            var handshakes = !demo && HasHandshake ? Handshake.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(DataConversion.ParseHex).ToArray() : [];
            if (handshakes.Length > 16) throw new ArgumentException("握手序列最多 16 行。");
            if (demo)
            {
                var server = await TerminalLink.OpenAsync(new("127.0.0.1", 0, Server: true, Udp: IsUdp, BufferSize: settings.BufferSize), token);
                if (Server) active = server;
                else partner = server;
                Session.ServerPort = Session.Port = server.LocalPort.ToString();
                var client = await TerminalLink.OpenAsync(new("127.0.0.1", server.LocalPort, Udp: IsUdp, BufferSize: settings.BufferSize), token);
                if (Server) partner = client;
                else active = client;
                const string request = "01 03 00 00 00 01";
                const string response = "01 03 02 00 7B";
                server.SetReply(FrameCodec.Encode(response, "Hex", "CRC16"));
                TxText = Server ? response : request;
                Ending = "CRC16";
                await client.HandshakeAsync([FrameCodec.Encode(request, "Hex", "CRC16")], 3000, token);
                if (Server) server.SetReply(null);
            }
            else
            {
                active = await TerminalLink.OpenAsync(settings, token);
                if (handshakes.Length != 0) await active.HandshakeAsync(handshakes, int.Parse(Session.ReceiveTimeout), token);
            }
            token.ThrowIfCancellationRequested();
            Online = true;
            displayRevision = -1;
            rendered.Clear();
            SelectedFrame = null;
            priorError = null;
            Paused = false;
            Refresh(true);
            var address = active!.LocalAddress;
            var kind = Session.UsingCom ? "串口" : IsUdp ? "UDP" : Session.IsSerial ? "TCP 透传" : "TCP";
            EndpointSummary = (Server ? "监听 " + address : Session.UsingCom ? Session.SerialName + "  ·  " + Session.BaudRate : "目标 " + Session.Host + ":" + Session.Port) + $"  ·  缓冲 {settings.BufferSize:N0} B";
            Session.TerminalStatus(demo || !Server, demo || Server, $"{kind}  ·  {address}");
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += OnTick;
            timer.Start();
        }
        catch { await StopAsync(); throw; }
        finally { opening?.Dispose(); opening = null; }
    }
    private async void OnTick(object? sender, EventArgs e)
    {
        if (active == null || stopping) return;
        try
        {
            Refresh();
            if (!active.Running && !stopping)
            {
                string detail = active.Error ?? "对端已关闭";
                await StopAsync();
                Fail(detail);
            }
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    public void Refresh(bool force = false)
    {
        if (active == null) return;
        if (active.Error is { } error && error != priorError) { priorError = error; Fail(error); }
        if (!force && active.Revision == displayRevision) return;
        var snapshot = active.Snapshot();
        if (!Peers.SequenceEqual(snapshot.Peers))
        {
            string? selected = Peer;
            Peers = snapshot.Peers;
            Peer = selected != null && Peers.Contains(selected) ? selected : Peers.FirstOrDefault();
            PeerStatus = $"{Peers.Length} 个会话";
        }
        var c = snapshot.Counts;
        Counts = $"RX  {c.Received:N0} 次 / {c.ReceivedBytes:N0} B      TX  {c.Sent:N0} 次 / {c.SentBytes:N0} B";
        displayRevision = c.Revision;
        if (Paused && !force) return;
        lastFrame = snapshot;
        RenderRows();
    }

    private void ResetRows() { rendered.Clear(); RenderRows(); }
    private TerminalRow GetRow(TerminalChunk chunk)
    {
        if (rendered.TryGetValue(chunk.Id, out var item)) return item;
        string format = chunk.Direction == "RX" ? ReceiveEncoding : SendEncoding;
        string hex = FrameCodec.Decode(chunk.Data, "Hex");
        string text = format == "Hex" ? hex : FrameCodec.Decode(chunk.Data, format);
        return rendered[chunk.Id] = new(chunk.Id, chunk.Time, chunk.Direction, chunk.Endpoint, chunk.Length, text, hex, chunk.Truncated);
    }

    private void RenderRows()
    {
        if (lastFrame == null || string.IsNullOrEmpty(SendEncoding) || string.IsNullOrEmpty(ReceiveEncoding)) return;
        if (lastFrame.Data.Length == 0) rendered.Clear();
        else foreach (var id in rendered.Keys.Where(id => id < lastFrame.Data[^1].Id).ToArray()) rendered.Remove(id);
        long? selected = SelectedFrame?.Id;
        Frames = lastFrame.Data.Where(c => Direction == 0 || c.Direction == (Direction == 1 ? "RX" : "TX"))
            .Select(GetRow)
            .Where(row => string.IsNullOrWhiteSpace(Filter) || row.Content.Contains(Filter, StringComparison.OrdinalIgnoreCase)
                || row.Hex.Contains(Filter, StringComparison.OrdinalIgnoreCase) || row.Endpoint.Contains(Filter, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        SelectedFrame = Frames.FirstOrDefault(f => f.Id == selected) ?? Frames.FirstOrDefault();
    }

    [RelayCommand]
    private void ClearFrames()
    {
        active?.Clear(); lastFrame = null; rendered.Clear();
        Frames = []; SelectedFrame = null; Counts = "RX  0 B     TX  0 B"; Refresh(true);
    }

    [RelayCommand]
    private void CopyToSend()
    {
        if (SelectedFrame == null) return;
        if (SelectedFrame.Truncated) { Fail("该记录仅保留了前段，无法作为完整报文。"); return; }
        SendEncoding = "Hex"; Ending = "无";
        TxText = SelectedFrame.Hex;
    }

    [RelayCommand]
    private void AddPacket()
    {
        if (string.IsNullOrEmpty(TxText)) { Fail("请在收发区输入报文。"); return; }
        if (Packets.Count >= 100) { Fail("每页最多保存 100 组报文。"); return; }
        var name = string.IsNullOrWhiteSpace(PacketName) ? $"数据包 {Packets.Count + 1}" : PacketName.Trim();
        Packets.Add(new(name, TxText, PacketDescription));
        SelectedPacket = Packets[^1]; PacketName = PacketDescription = "";
        Session.ToolMessage($"已加入数据包列表 · {name}");
    }
    [RelayCommand]
    private void DeletePacket()
    {
        if (SelectedPacket != null) Packets.Remove(SelectedPacket);
    }
    [RelayCommand]
    private void LoadPacket()
    {
        if (SelectedPacket == null) return;
        TxText = SelectedPacket.Message;
        PacketName = SelectedPacket.Name;
        PacketDescription = SelectedPacket.Description;
        Tab = 0;
    }

    public Task LoadPacketsAsync(string file) => Session.RunTool(async () =>
    {
        var list = await Task.Run(() =>
        {
            using var reader = XmlReader.Create(file, new XmlReaderSettings { MaxCharactersInDocument = 2_000_000, DtdProcessing = DtdProcessing.Prohibit });
            return XElement.Load(reader).DescendantsAndSelf("PacketMessageItem").Take(101)
                .Select(p => new PacketPreset((string?)p.Attribute("Name") ?? "", (string?)p.Attribute("Message") ?? "", (string?)p.Attribute("Description") ?? "")).ToArray();
        });
        if (list.Length is 0 or > 100 || list.Any(p => p.Message.Length is 0 or > 131072)) throw new InvalidDataException("文件应包含 1 至 100 个非空 PacketMessageItem。");
        nextPacket = 0;
        Packets.Clear();
        foreach (var item in list) Packets.Add(item);
        SelectedPacket = list[0];
        Session.ToolMessage($"已载入 {list.Length} 项报文，未发送。");
    });

    public Task SavePacketsAsync(string file) => Session.RunTool(async () =>
    {
        if (Packets.Count == 0) throw new InvalidOperationException("数据包列表为空。");
        var root = new XElement("Packets", Packets.Select(p => new XElement("PacketMessageItem", new XAttribute("Name", p.Name),
            new XAttribute("Description", p.Description), new XAttribute("Message", p.Message))));
        if (root.ToString().Length >= 1_999_000) throw new InvalidOperationException("文件过大，请分批导出。");
        await Task.Run(() =>
        {
            if (File.Exists(file) && new FileInfo(file).Length > 0)
                File.Copy(file, file + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak");
            root.Save(file);
        });
        Session.ToolMessage($"已导出 {Packets.Count} 项报文。");
    });

    [RelayCommand]
    private Task Send()
    {
        if (!CanSend || active == null) return Task.CompletedTask;
        return sending = SendCore(active);
    }
    private async Task SendCore(TerminalLink link)
    {
        sender = new();
        var token = sender.Token;
        IsSending = true;
        Session.HasError = false;
        try
        {
            int interval = Cycle ? int.Parse(Interval) : 1000;
            if (interval is < 10 or > 3600000) throw new ArgumentException("循环间隔需为 10 至 3,600,000 ms。");
            bool repeat = Cycle, all = Server && Broadcast;
            string? target = Server ? Peer : null;
            if (Server && target == null && !all) throw new InvalidOperationException("请先选择要发送的会话。");
            bool rotate = repeat && UseList;
            string[] items = rotate ? Packets.Select(p => p.Message).ToArray() : [TxText];
            if (items.Length == 0) throw new ArgumentException("请先加入数据包。");
            var plans = items.Select(text => FrameCodec.Plan(text, SendEncoding, Ending)).ToArray();
            int index = rotate ? nextPacket % plans.Length : 0, count = 0;
            do
            {
                if (rotate) TxText = items[index];
                foreach (var step in plans[index])
                {
                    if (step.DelayBefore > 0) await Task.Delay(step.DelayBefore, token);
                    await link.SendAsync(step.Payload, target, all, token);
                    count++;
                }
                if (!repeat) break;
                index = (index + 1) % plans.Length;
                if (rotate) nextPacket = index;
                await Task.Delay(interval, token);
            } while (!token.IsCancellationRequested);
            Session.ToolMessage($"发送完成 · {count} 段");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Session.ToolMessage("发送已停止"); }
        catch (Exception ex) { Fail(ex.Message); }
        finally
        {
            sender.Dispose();
            sender = null;
            IsSending = false;
            Refresh();
        }
    }

    [RelayCommand] public void StopSending() => sender?.Cancel();
    public void Cancel() { opening?.Cancel(); sender?.Cancel(); }
    public Task StopAsync() => stopTask ??= StopCoreAsync();
    private async Task StopCoreAsync()
    {
        if (stopping) return;
        stopping = true;
        try
        {
            timer?.Stop();
            if (timer != null) timer.Tick -= OnTick;
            timer = null;
            Cancel();
            if (sending != null) await sending;
            sending = null;
            AutoReply = false;
            Cycle = false;
            Broadcast = false;
            Online = false;
            if (active != null) await active.DisposeAsync();
            if (partner != null) await partner.DisposeAsync();
            active = partner = null;
            Peers = []; Peer = null; PeerStatus = "0 个会话";
            if (Session.IsConnected || Session.IsServerRunning) Session.TerminalStatus(false, false, "会话已关闭");
        }
        finally { stopping = false; }
    }
}
