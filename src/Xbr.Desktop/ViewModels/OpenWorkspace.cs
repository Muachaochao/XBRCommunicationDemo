using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsOpenProtocol => OpenProtocolService.Supports(Page.Key);
    public OpenWorkspace? Tightening { get; private set; }

    private void InitializeTightening()
    {
        Port = ServerPort = "4545";
        Tightening = new(this, Run, Log);
    }

    private async Task StartTighteningDemo()
    {
        LoopbackOnly = true;
        ServerTransportIndex = 0;
        ServerIpv6 = false;
        await StartDemoServer();
        try
        {
            UseSimulatorAsClient();
            await ConnectCore();
            await Tightening!.ReadCore(new(10));
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }
}

public partial class OpenFieldEditor : ViewModelBase
{
    [ObservableProperty] private string name = "";
    [ObservableProperty] private string range = "";
    [ObservableProperty] private string description = "";
}

public sealed partial class OpenWorkspace : ViewModelBase, IProtocolFeed
{
    private readonly Func<Func<Task>, Task> run;
    private readonly Action<string> log;
    private readonly OpenRequest[] drafts = [new(10), new(10, 10, 0, 0)];
    private long version = -1;
    private int lastPeers = -1;
    private int editing;
    private bool changing;
    private (OpenRequest Request, long At)? pending;
    private OpenFrame? reply;
    public event Action? Changed
    {
        add => Service.Inbox.Changed += value;
        remove => Service.Inbox.Changed -= value;
    }
    public OpenProtocolService Service { get; } = new();
    public MainViewModel Owner { get; }

    [ObservableProperty] private string connectRevision = "1";
    [ObservableProperty] private bool automaticAck;
    [ObservableProperty] private bool keepAlive = true;
    [ObservableProperty] private string extra = "";
    [ObservableProperty] private string connectionHint = "连接后自动订阅最新拧紧结果 MID 0060";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Editing), nameof(Publishing), nameof(Subscribing), nameof(AlarmsVisible), nameof(Parsing), nameof(Examples))]
    private int tab;
    public string ConnectionSummary => "Rev " + ConnectRevision + "   ·   " + (KeepAlive ? "心跳开启" : "心跳关闭") +
        (AutomaticAck ? "   ·   自动应答" : "");
    public bool Editing => Tab is 0 or 4;
    public bool Subscribing => Tab == 1;
    public bool AlarmsVisible => Tab == 2;
    public bool Parsing => Tab == 3;
    public bool Publishing => Tab == 4;
    public bool Examples => Tab == 5;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private OpenPreset[] presets = [];
    [ObservableProperty] private OpenPreset? selected;
    [ObservableProperty] private string mid = "10";
    [ObservableProperty] private string revision = "1";
    [ObservableProperty] private string station = "-1";
    [ObservableProperty] private string spindle = "-1";
    [ObservableProperty] private string fields = "";
    [ObservableProperty] private string code = "";
    [ObservableProperty] private string summary = "等待读取";
    [ObservableProperty] private string sendLabel = "发送 MID";
    [ObservableProperty] private long reads;
    [ObservableProperty] private bool alarmSubscribed;
    [ObservableProperty] private string alarmStatus = "未订阅";
    [ObservableProperty] private string alarmCount = "0 / 1000";
    [ObservableProperty] private OpenAlarm[] alarms = [];
    [ObservableProperty] private OpenAlarm? alarm;
    [ObservableProperty] private string alarmDetail = "";
    [ObservableProperty] private bool pause;
    [ObservableProperty] private bool formatted = true;
    [ObservableProperty] private string subscriptionsHint = "等待控制器推送";
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private OpenSubscription[] subscriptions = [];
    private OpenSubscription[] latest = [];
    [ObservableProperty] private OpenSubscription? subscription;
    [ObservableProperty] private string listener = "等待服务启动";
    [ObservableProperty] private OpenTraffic[] traffic = [];
    [ObservableProperty] private OpenTraffic? packet;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Parsed))]
    private int display;
    public bool Parsed => Display == 0;
    [ObservableProperty] private OpenCell[] cells = [];
    [ObservableProperty] private string raw = "";
    [ObservableProperty] private string header = "暂无报文";
    [ObservableProperty] private string ruleMid = "0060";
    [ObservableProperty] private string ruleRevision = "3";
    [ObservableProperty] private bool indexed = true;
    [ObservableProperty] private OpenFieldEditor? editField;
    [ObservableProperty] private OpenRule? editRule;
    public ObservableCollection<OpenFieldEditor> Editors { get; } = [];
    public ObservableCollection<OpenRule> Rules { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CurrentTitle), nameof(CurrentDetails), nameof(CanAcknowledge))]
    private OpenAlarm? current;
    [ObservableProperty] private bool asking;
    private long confirming;
    public bool CanSubscribe => Owner.CanOperate && !AlarmSubscribed;
    public bool CanUnsubscribe => Owner.CanOperate && AlarmSubscribed;
    public bool CanAcknowledge => Owner.CanOperate && Current is { ConfirmedAt: null };
    public string CurrentTitle => Current == null ? "当前无活动报警" : $"当前报警   {Current.Code}   ·   {Current.Confirmation}";
    public string CurrentDetails => Current == null ? "订阅后将在此显示控制器和工具就绪状态。" :
        $"站 / 轴  {Current.Device}   ·   控制器就绪  {Current.Controller}   ·   工具就绪  {Current.Tool}   ·   {Current.DeviceTime}";
    partial void OnAlarmSubscribedChanged(bool value) => RefreshAlarmActions();
    private void RefreshAlarmActions()
    {
        OnPropertyChanged(nameof(CanSubscribe));
        OnPropertyChanged(nameof(CanUnsubscribe));
        OnPropertyChanged(nameof(CanAcknowledge));
    }
    [RelayCommand]
    private void AskConfirmation()
    {
        if (CanAcknowledge && Current != null)
        {
            confirming = Current.Sequence;
            Asking = true;
        }
    }
    [RelayCommand] private void CancelConfirmation() => Asking = false;
    [RelayCommand]
    private Task ConfirmAlarm() => run(async () =>
    {
        if (!Asking) return;
        Asking = false;
        var current = Service.Snapshot().Alarms.FirstOrDefault(a => a.Frame.Mid is 71 or 76);
        if (current == null || current.Sequence != confirming || current.ConfirmedAt != null)
            throw new InvalidOperationException("当前报警已更新，请重新确认。");
        await Service.ReadAsync(new(78));
        log($"MID 0078 · 已确认报警 {current.Code}");
        if (!Service.Inbox.MarkConfirmed(confirming))
            log("控制器已接受 MID 0078，期间有新报警到达。");
        Refresh(true);
    });

    public OpenWorkspace(MainViewModel owner, Func<Func<Task>, Task> run, Action<string> log)
    {
        Owner = owner;
        owner.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CanOperate)) RefreshAlarmActions();
            if (e.PropertyName == nameof(MainViewModel.IsConnected) && !owner.IsConnected) Asking = false;
        };
        this.run = run;
        this.log = log;
        if (owner.Page.IsServer) Tab = 4;
        else FilterPresets();
        Editors.Add(new());
        Example(drafts[editing]);
    }

    partial void OnTabChanged(int value)
    {
        Asking = false;
        Owner.SelectedTab = value == 4 ? MainViewModel.ServerTab : 0;
        pending = null;
        SendLabel = "发送 MID";
        if (value is 0 or 4 && editing != (value == 4 ? 1 : 0))
        {
            int target = value == 4 ? 1 : 0;
            if (TryRequest(out var draft)) drafts[editing] = draft!;
            editing = target;
            Search = "";
            Fill(drafts[editing]);
            FilterPresets();
        }
        ShowFrame();
    }

    private void FilterPresets()
    {
        changing = true;
        var catalog = editing == 1 ? OpenPreset.Server : OpenPreset.Client;
        var text = Search.Trim();
        Presets = catalog.Where(p => (p.Hint + " " + p.Title).Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        Selected = Presets.FirstOrDefault(p => p.Mid.ToString() == Mid && p.EffectiveMid == null);
        changing = false;
    }
    partial void OnSearchChanged(string value) => FilterPresets();
    partial void OnSelectedChanged(OpenPreset? value)
    {
        if (changing || value == null) return;
        Fill(new(value.EffectiveMid ?? value.Mid, Fields: value.InitialFields));
    }

    private void Fill(OpenRequest value)
    {
        Mid = value.Mid.ToString();
        Revision = value.Revision.ToString();
        Station = value.Station.ToString();
        Spindle = value.Spindle.ToString();
        Fields = value.Fields;
    }

    private OpenRequest Request() => new(int.Parse(Mid), int.Parse(Revision), int.Parse(Station), int.Parse(Spindle), Fields);

    private bool TryRequest(out OpenRequest? value)
    {
        value = null;
        if (!int.TryParse(Mid, out var mid) || !int.TryParse(Revision, out var revision) ||
            !int.TryParse(Station, out var station) || !int.TryParse(Spindle, out var spindle)) return false;
        value = new(mid, revision, station, spindle, Fields);
        return true;
    }

    internal async Task ConnectAsync()
    {
        OnPropertyChanged(nameof(ConnectionSummary));
        pending = null;
        SendLabel = "发送 MID";
        await Service.ConnectAsync(new(Owner.Host, int.Parse(Owner.Port), int.Parse(Owner.ConnectTimeout),
            int.Parse(Owner.ReceiveTimeout), int.Parse(ConnectRevision), AutomaticAck, KeepAlive, Extra));
        Refresh(true);
    }

    internal async Task DisconnectAsync()
    {
        await Service.DisconnectAsync();
        Refresh(true);
        ConnectionHint = "已断开，重新连接时自动订阅 MID 0060";
    }

    private void Example(OpenRequest request)
    {
        string host = System.Text.Json.JsonSerializer.Serialize(Owner.Host);
        string port = ushort.TryParse(Owner.Port, out var p) ? p.ToString() : "4545";
        Code = "using HslCommunication.Profinet.OpenProtocol;\n\n" + (Publishing
            ? "var server = new OpenProtocolServer { LocalAddress = System.Net.IPAddress.Loopback };\n" +
              $"server.ServerStart({(ushort.TryParse(Owner.ServerPort, out var serverPort) ? serverPort : 4545)});\n" +
              "// 有客户端连接后调用\n" + request.Example(true) + "\nserver.ServerClose();"
            : $"var client = new OpenProtocolNet({host}, {port});\n" +
              "client.OnReceivedOpenMessage += (_, e) => Console.WriteLine(e.Content);\n" +
              "client.OnConnected += (_, e) => client.ReadCustomer(60, 1, -1, -1, new List<string>());\n" +
              "var connection = client.ConnectServer();\nif (connection.IsSuccess)\n{\n    try\n    {\n        " +
              request.Example() + "\n    }\n    finally { client.ConnectClose(); }\n}");
    }

    [RelayCommand] private Task Send() => run(() => ReadCore(Request()));
    [RelayCommand]
    private Task ChangeAlarm(string value) => run(async () =>
    {
        if (value is not ("70" or "73")) throw new InvalidOperationException("无效的报警订阅命令。");
        await Service.ReadAsync(new(int.Parse(value)));
        Refresh(true);
        log(value == "70" ? "MID 0070 · 已订阅报警" : "MID 0073 · 已取消报警订阅");
    });
    internal async Task ReadCore(OpenRequest request)
    {
        request.Bytes();
        Example(request);
        // Only a client paired to this document's own simulator skips confirmation for state-changing MIDs.
        bool local = Owner.IsServerRunning && Owner.LoopbackOnly && Owner.Host == "127.0.0.1" && Owner.Port == Owner.ServerPort;
        if (!local && request.Mid is not (8 or 9 or 10 or 12 or 14 or 17 or 30 or 32 or 34 or 37 or 40 or 51 or 54 or 60 or 63 or 64 or 70 or 73 or 80 or 90 or 93 or 100 or 103 or 105 or 109) &&
            (pending == null || pending.Value.Request != request || Stopwatch.GetElapsedTime(pending.Value.At).TotalSeconds > 8))
        {
            pending = (request, Stopwatch.GetTimestamp());
            SendLabel = "确认发送";
            log($"MID {request.Mid:D4} 可能改变设备状态。请核对目标 {Owner.Host}:{Owner.Port}，8 秒内再次按同一按钮确认。");
            return;
        }
        pending = null;
        SendLabel = "发送 MID";
        var watch = Stopwatch.StartNew();
        try { reply = await Service.ReadAsync(request); }
        catch { reply = null; Summary = "读取失败"; ShowFrame(); throw; }
        Reads++;
        Summary = $"{reply.Time}   ·   {watch.Elapsed.TotalMilliseconds:F1} ms   ·   {reply.Size} 字节   ·   第 {Reads} 次";
        Owner.Result = reply.Content;
        Refresh(true);
        log($"MID {request.Mid:D4} → {reply.Number}    {Summary}");
    }

    [RelayCommand]
    private Task Publish() => run(async () =>
    {
        var request = Request();
        Example(request);
        await Service.PublishAsync(request);
        log($"已发布 MID {request.Mid:D4}  ·  {Service.Peers} 个客户端");
        Refresh(true);
    });

    public void Refresh(bool force = false)
    {
        int peers = Service.Peers;
        var state = Service.Inbox.Snapshot(peers, force || peers != lastPeers ? -1 : version);
        if (state == null) return;
        version = state.Version;
        lastPeers = peers;
        if (Owner.IsConnected || force) ConnectionHint = state.Connection;
        AlarmSubscribed = state.Subscribed;
        AlarmStatus = state.Subscribed ? "已订阅 MID 0070" : "未订阅";
        AlarmCount = $"{state.Alarms.Length} / 1000";
        if (!Alarms.SequenceEqual(state.Alarms))
        {
            long? previous = Alarm?.Sequence;
            bool follow = Alarm == null || Alarm == Alarms.FirstOrDefault();
            Alarms = state.Alarms;
            Alarm = (follow ? null : Alarms.FirstOrDefault(a => a.Sequence == previous)) ?? Alarms.FirstOrDefault();
            Current = Alarms.FirstOrDefault(a => a.Frame.Mid is 71 or 76);
            if (Asking && Current?.Sequence != confirming) Asking = false;
        }
        var packet = Packet;
        Traffic = state.Traffic;
        Packet = packet != null && Traffic.Contains(packet) ? packet : Traffic.FirstOrDefault();
        Listener = $"{state.Peers} 个连接    ·    RX {state.Received:N0}    TX {state.Sent:N0}";
        SubscriptionsHint = $"{state.Last.Length} 种 MID    ·    累计 {state.Total:N0} 次";
        if (!Pause && !latest.SequenceEqual(state.Last))
        {
            latest = state.Last;
            FilterSubscriptions();
        }
        ShowFrame();
    }

    private void FilterSubscriptions()
    {
        var mid = Subscription?.Frame.Mid;
        Subscriptions = latest.Where(r => r.Number.Contains(Filter.Trim(), StringComparison.Ordinal)).ToArray();
        Subscription = Subscriptions.FirstOrDefault(s => s.Frame.Mid == mid) ?? Subscriptions.FirstOrDefault();
    }

    partial void OnPauseChanged(bool value) { if (!value) Refresh(true); }
    partial void OnFilterChanged(string value) => FilterSubscriptions();
    partial void OnSubscriptionChanged(OpenSubscription? value) => ShowFrame();
    partial void OnFormattedChanged(bool value) { if (Subscribing && value != Parsed) Display = value ? 0 : 1; }
    partial void OnDisplayChanged(int value)
    {
        if (Subscribing && Formatted != (value == 0)) Formatted = value == 0;
        ShowFrame();
    }
    partial void OnAlarmChanged(OpenAlarm? value)
    {
        AlarmDetail = value == null ? "" : value.Frame.Ascii;
        ShowFrame();
    }

    private void ShowFrame()
    {
        var frame = Tab switch { 0 => reply, 1 => Subscription?.Frame, 2 => Alarm?.Frame, _ => null };
        if (frame == null)
        {
            Header = "暂无报文";
            Raw = "";
            Cells = [];
            return;
        }
        string ack = frame.Raw[11] switch { '0' => "需应答", '1' => "免应答", _ => "—" };
        Header = $"MID {frame.Number}   ·   Rev {frame.Revision:D3}" + (ack == "—" ? "" : "   ·   " + ack);
        Raw = Display == 2 ? frame.Hex : frame.Ascii;
        Cells = OpenRule.Read(frame, Rules);
    }

    [RelayCommand] private void ClearAlarms() { Service.Inbox.ClearAlarms(); Refresh(true); }

    private void LoadRule(OpenRule item)
    {
        RuleMid = item.Mid.ToString("D4");
        RuleRevision = item.Revision.ToString();
        Indexed = item.WithIndex;
        Editors.Clear();
        foreach (var field in item.Fields)
            Editors.Add(new() { Name = field.Name, Range = field.Range, Description = field.Description });
        EditField = Editors.FirstOrDefault();
    }
    partial void OnEditRuleChanged(OpenRule? value) { if (value != null) LoadRule(value); }
    [RelayCommand]
    private void AddField()
    {
        if (Editors.Count >= 128) { log("最多可添加 128 个字段。"); return; }
        var row = new OpenFieldEditor();
        Editors.Add(row);
        EditField = row;
    }
    [RelayCommand]
    private void RemoveField()
    {
        if (EditField != null) Editors.Remove(EditField);
    }
    [RelayCommand]
    private void RuleExample()
    {
        EditRule = null;
        if (reply is { } frame && OpenRule.Match(frame) is { } rule)
            LoadRule(rule with { Revision = frame.Revision });
        else LoadRule(new(11, 1, false, [new("参数集数量", "21-23"), new("编号", "24-N")]));
    }
    [RelayCommand]
    private void SaveRule()
    {
        try
        {
            var item = new OpenRule(int.Parse(RuleMid), int.Parse(RuleRevision), Indexed,
                Editors.Where(e => !string.IsNullOrWhiteSpace(e.Name) || !string.IsNullOrWhiteSpace(e.Range))
                    .Select(e => new OpenField(e.Name.Trim(), e.Range.Trim(), e.Description)).ToArray());
            item.Validate();
            var old = Rules.FirstOrDefault(r => r.Mid == item.Mid && r.Revision == item.Revision);
            if (old != null) Rules.Remove(old);
            else if (Rules.Count >= 100) throw new ArgumentException("最多可配置 100 条解析规则。");
            Rules.Add(item);
            EditRule = item;
            ShowFrame();
            Owner.HasError = false;
            log(item.Label + " 已启用。按 Ctrl+S 保存到连接。");
        }
        catch (Exception ex) { Owner.HasError = true; log(ex.Message); }
    }
    [RelayCommand]
    private void RemoveRule()
    {
        if (EditRule == null) return;
        Rules.Remove(EditRule);
        EditRule = null;
        Editors.Clear();
        Editors.Add(new());
        ShowFrame();
        log("已移除自定义解析规则。");
    }

    public OpenBookmark Snapshot()
    {
        drafts[editing] = Request();
        drafts[editing].Bytes(editing == 1);
        return new(ConnectRevision, AutomaticAck, KeepAlive, Extra, drafts[0], drafts[1], Tab, Pause, Formatted, Rules.ToArray());
    }

    public void Restore(OpenBookmark saved)
    {
        ConnectRevision = saved.ConnectRevision;
        AutomaticAck = saved.AutomaticAck;
        KeepAlive = saved.KeepAlive;
        Extra = saved.Extra;
        Pause = saved.Pause;
        Formatted = saved.Formatted;
        Rules.Clear();
        foreach (var item in saved.Rules.Take(100))
        {
            item.Validate();
            Rules.Add(item);
        }
        Tab = Math.Clamp(saved.Tab, 0, 5);
        drafts[0] = saved.Read;
        drafts[1] = saved.Publish;
        Fill(drafts[editing]);
        FilterPresets();
        Example(drafts[editing]);
    }
}
