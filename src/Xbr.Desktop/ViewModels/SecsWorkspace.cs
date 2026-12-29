using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsSecs => SecsService.Supports(Page.Key);
    public SecsWorkspace? Secs { get; private set; }

    private void InitializeSecs()
    {
        Port = ServerPort = "5000";
        Secs = new(this, Run, Log);
    }

    private async Task StartSecsDemo()
    {
        LoopbackOnly = true;
        ServerTransportIndex = 0;
        ServerIpv6 = false;
        await StartDemoServer();
        try
        {
            UseSimulatorAsClient();
            await ConnectCore();
            await Secs!.TrySample();
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }
}

public sealed partial class SecsWorkspace : ViewModelBase, IProtocolFeed
{
    private readonly Func<Func<Task>, Task> run;
    private readonly Action<string> log;
    private readonly SecsTemplate?[] drafts = new SecsTemplate?[2];
    private SecsTemplate[] hosts = SecsTemplates.Host();
    private SecsTemplate[] equipment = SecsTemplates.Equipment();
    private bool changedHost, changedEquipment, filtering;
    private int editing;
    private long version = -1;
    private int sessions = -1;
    private SecsEntry[] all = [];
    private readonly (SecsRender Body, string Caption)[] answers =
        [(SecsRender.Empty, "响应内容"), (SecsRender.Empty, "设备发送结果")];
    private SecsRender Data => answers[editing].Body;

    private void Display(int side, SecsRender body, string caption)
    {
        answers[side] = (body, caption);
        if (side != editing) return;
        ResultTitle = caption;
        Output = body.Get(Format);
    }
    private string? pending;
    private long requested;

    public MainViewModel Owner { get; }
    public SecsService Service { get; } = new();
    public event Action? Changed
    {
        add => Service.Changed += value;
        remove => Service.Changed -= value;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Editing), nameof(GemVisible), nameof(ControlVisible), nameof(Device),
        nameof(ShowingLogs), nameof(Examples), nameof(NotDevice), nameof(PrimaryLabel), nameof(AlternateLabel))]
    private int tab;
    public bool Editing => Tab is 0 or 3;
    public bool GemVisible => Tab == 1;
    public bool ControlVisible => Tab == 2;
    public bool Device => Tab == 3;
    public bool NotDevice => !Device;
    public bool ShowingLogs => Tab == 4;
    public bool Examples => Tab == 5;
    public string PrimaryLabel => Device ? "自动应答内容" : "主机发送内容";
    public string AlternateLabel => Device ? "设备主动发送" : "主机自动应答";
    public string[] Encodings => SecsCodec.Encodings;
    public string[] Formats => SecsCodec.Formats;
    [ObservableProperty] private string deviceId = "1";
    [ObservableProperty] private string serverId = "1";
    [ObservableProperty] private string maxSessions = "";
    [ObservableProperty] private int encodingIndex = 1;
    [ObservableProperty] private int serverEncoding = 1;
    [ObservableProperty] private bool initializeSelect;
    [ObservableProperty] private bool autoBack = true;
    [ObservableProperty] private string hostSummary = "";
    [ObservableProperty] private string equipmentSummary = "";
    [ObservableProperty] private bool practice;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string variableIds = "";
    [ObservableProperty] private string protocolType = "0";
    [ObservableProperty] private string sessionType = "1";
    [ObservableProperty] private string templateHint = "";
    [ObservableProperty] private SecsTemplate[] templates = [];
    [ObservableProperty] private SecsTemplate? selected;
    [ObservableProperty] private string stream = "1";
    [ObservableProperty] private string function = "1";
    [ObservableProperty] private bool wait;
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string xml = "";
    [ObservableProperty] private string alternate = "";
    [ObservableProperty] private int format;
    [ObservableProperty] private string output = "";
    [ObservableProperty] private string resultTitle = "响应内容";
    [ObservableProperty] private string gemOutput = "";
    [ObservableProperty] private string gemHint = "请选择 GEM 消息";
    [ObservableProperty] private string code = "";
    [ObservableProperty] private bool pause;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private int direction;
    [ObservableProperty] private string counters = "尚无报文";
    [ObservableProperty] private string lastControl = "尚未发送控制消息";
    [ObservableProperty] private string lastEvent = "暂无记录";
    [ObservableProperty] private SecsEntry[] items = [];
    [ObservableProperty] private SecsEntry? current;
    [ObservableProperty] private string details = "";

    public SecsWorkspace(MainViewModel owner, Func<Func<Task>, Task> run, Action<string> log)
    {
        Owner = owner;
        this.run = run;
        this.log = log;
        FilterTemplates();
        if (owner.Page.IsServer) Tab = 3;
        // The original blank editor has S1F1, W off. Selecting its tree entry sets W on.
        Example(new(1, 1, true, "Are You Online", ""));
    }

    partial void OnTabChanged(int value)
    {
        pending = null;
        Owner.SelectedTab = Device ? MainViewModel.ServerTab : 0;
        if (!Editing || (Device ? 1 : 0) == editing) return;
        if (byte.TryParse(Stream, out var s) && byte.TryParse(Function, out var f))
            drafts[editing] = new(s, f, Wait, Title, Xml, Alt);
        editing = Device ? 1 : 0;
        Display(editing, Data, answers[editing].Caption);
        Search = "";
        FilterTemplates();
        Load(drafts[editing] ?? (Device ? CurrentCatalog.FirstOrDefault() : null) ?? new(1, 1, false, "", ""));
    }

    private string? Alt => string.IsNullOrWhiteSpace(Alternate) ? null : Alternate;
    private SecsTemplate[] CurrentCatalog => editing == 0 ? hosts :
        Practice ? SecsTemplates.Practice(equipment) : equipment;

    partial void OnSearchChanged(string value) => FilterTemplates();
    partial void OnSelectedChanged(SecsTemplate? value) { if (!filtering && value != null) Load(value); }
    partial void OnPracticeChanged(bool value)
    {
        Service.SetRules(true, value ? SecsTemplates.Practice(equipment) : equipment);
        if (!Device) return;
        string key = $"S{Stream}F{Function}";
        FilterTemplates();
        if (CurrentCatalog.FirstOrDefault(t => t.Key == key) is { } selected) Load(selected);
    }

    private void FilterTemplates()
    {
        filtering = true;
        var list = CurrentCatalog;
        string term = Search.Trim().Replace(" ", "");
        Templates = list.Where(item => item.Display.Replace(" ", "").Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        TemplateHint = $"{Templates.Length} / {list.Length}  条消息";
        Selected = Templates.FirstOrDefault(t => t.Key == $"S{Stream}F{Function}" && t.Title == Title);
        filtering = false;
    }

    private void Load(SecsTemplate template)
    {
        Stream = template.Stream.ToString();
        Function = template.Function.ToString();
        Wait = template.Wait;
        Title = template.Title;
        Xml = template.Xml;
        Alternate = template.Alternate ?? "";
        pending = null;
        filtering = true;
        Selected = Templates.FirstOrDefault(x => x.Key == template.Key && x.Title == template.Title);
        filtering = false;
    }

    private SecsTemplate Template() => new(byte.Parse(Stream), byte.Parse(Function), Wait, Title, Xml, Alt);

    private void ChangeCatalog(SecsTemplate[] next)
    {
        if (Device && Practice) throw new InvalidOperationException("请先关闭练习应答，再编辑自定义设备模板。");
        Service.SetRules(Device, next);
        if (Device) { equipment = next; changedEquipment = true; }
        else { hosts = next; changedHost = true; }
        FilterTemplates();
    }

    [RelayCommand]
    private void AddPrograms()
    {
        if (Device) return;
        try
        {
            var examples = SecsTemplates.ProgramExamples().Where(e => hosts.All(h => h.Key != e.Key)).ToArray();
            if (examples.Length > 0)
                ChangeCatalog(hosts.Concat(examples).OrderBy(t => t.Stream).ThenBy(t => t.Function).ToArray());
            Search = "S7F";
            if (Templates.FirstOrDefault() is { } first) Load(first);
            Owner.HasError = false;
            log($"已补入 {examples.Length} 条 S7 示例，保留已有定义。");
        }
        catch (Exception e) { Owner.HasError = true; log(e.Message); }
    }

    [RelayCommand]
    private void SaveItem()
    {
        try
        {
            var item = Template();
            item.Validate();
            var next = CurrentCatalog.Where(x => x.Key != item.Key).Append(item).OrderBy(x => x.Stream).ThenBy(x => x.Function);
            ChangeCatalog(next.ToArray());
            Load(item);
            Owner.HasError = false;
            log(item.Label + " 已应用。按 Ctrl+S 将消息树随连接保存。");
        }
        catch (Exception e) { Owner.HasError = true; log(e.Message); }
    }

    [RelayCommand]
    private void DeleteItem()
    {
        if (Selected == null) return;
        try
        {
            string removed = Selected.Key;
            ChangeCatalog(CurrentCatalog.Where(x => x.Key != removed).ToArray());
            Load(Templates.FirstOrDefault() ?? new(1, 1, false, "", ""));
            Owner.HasError = false;
            log(removed + " 已从本页消息树移除。");
        }
        catch (Exception e) { Owner.HasError = true; log(e.Message); }
    }

    private SecsOptions Options(bool device) => new(Owner.Host, int.Parse(device ? Owner.ServerPort : Owner.Port),
        ushort.Parse(device ? ServerId : DeviceId), device ? ServerEncoding : EncodingIndex,
        int.Parse(Owner.ConnectTimeout), int.Parse(Owner.ReceiveTimeout), InitializeSelect, AutoBack,
        device && !string.IsNullOrWhiteSpace(MaxSessions) ? uint.Parse(MaxSessions) : null);

    internal async Task ConnectAsync()
    {
        pending = null;
        Service.SetRules(false, hosts);
        var options = Options(false);
        await Service.ConnectAsync(options);
        HostSummary = $"设备 ID  {options.DeviceId}     ·     {Encodings[options.EncodingIndex]}     ·     S0F0 {(InitializeSelect ? "开启" : "关闭")}     ·     自动应答 {(AutoBack ? "开启" : "关闭")}";
        Refresh(true);
    }

    internal async Task StartServerAsync()
    {
        Service.SetRules(true, Practice ? SecsTemplates.Practice(equipment) : equipment);
        var options = Options(true);
        await Service.StartAsync(options);
        EquipmentSummary = $"127.0.0.1:{options.Port}     ·     ID  {options.DeviceId}     ·     {Encodings[options.EncodingIndex]}     ·     最大连接数  {options.MaxSessions?.ToString() ?? "默认"}";
        Refresh(true);
    }

    internal async Task TrySample()
    {
        var item = hosts.FirstOrDefault(x => x.Key == "S1F1") ?? new(1, 1, true, "Are You Online", "");
        Load(item);
        await Exchange(item, true, false);
    }

    private bool Confirm(string id, string message)
    {
        if (Owner.IsServerRunning && Owner.LoopbackOnly && Owner.Host == "127.0.0.1" && Owner.ServerPort == Owner.Port)
            return true;
        if (pending == id && Stopwatch.GetElapsedTime(requested).TotalSeconds < 8)
        {
            pending = null;
            return true;
        }
        pending = id;
        requested = Stopwatch.GetTimestamp();
        log($"{message}，请核对目标 {Owner.Host}:{Owner.Port}，8 秒内再按一次确认。");
        return false;
    }

    [RelayCommand]
    private Task Send(string mode) => run(async () =>
    {
        var item = Template();
        bool read = mode == "read";
        if (Device) item = item with { Xml = Alternate, Alternate = null };
        else if (item.Key is not ("S1F1" or "S1F3" or "S1F11" or "S2F13" or "S2F17" or "S2F25") &&
            !Confirm(JsonSerializer.Serialize(item) + mode, item.Key + " 可能改变设备状态")) return;
        await Exchange(item, read, Device);
    });

    private async Task Exchange(SecsTemplate item, bool read, bool device)
    {
        var watch = Stopwatch.StartNew();
        Example(item, read);
        try
        {
            var data = await Service.SendAsync(item, read, device, int.Parse(Owner.ReceiveTimeout));
            string caption = $"{item.Key} " + (read ? $"→ S{item.Stream}F{item.Function + 1}" : "已发送") +
                $"   ·   {data.Size} 字节   ·   {watch.Elapsed.TotalMilliseconds:F1} ms";
            Display(device ? 1 : 0, data, caption);
            Owner.Result = data.Xml;
            log(caption);
        }
        catch
        {
            Display(device ? 1 : 0, SecsRender.Empty, item.Key + " 失败");
            throw;
        }
        finally { Refresh(true); }
    }

    [RelayCommand]
    private void Preview(string key)
    {
        try
        {
            var item = Template();
            if (key == "alternate") item = item with { Xml = Alternate };
            var data = SecsCodec.Preview(item.Xml, Device ? ServerEncoding : EncodingIndex);
            Display(editing, data, $"本地预览   ·   {data.Size} 字节");
            Example(item);
            Owner.HasError = false;
            log("XML 通过本地解析，没有发送报文。");
        }
        catch (Exception ex) { Owner.HasError = true; log(ex.Message); }
    }

    [RelayCommand]
    private Task Gem(string name) => run(async () =>
    {
        if (name is "S1F15" or "S1F17" && !Confirm(name, name + " 将请求更改设备在线状态")) return;
        try
        {
            var ids = name == "S1F11" ? VariableIds.Split([',', ' ', ';', '，'], StringSplitOptions.RemoveEmptyEntries)
                .Select(int.Parse).ToArray() : [];
            GemOutput = await Service.GemAsync(name, ids);
            string detail = name is "S1F15" or "S1F17" ? GemOutput switch
            {
                "0" => "允许",
                "1" => "拒绝",
                "2" => "已经在线",
                _ => "控制器返回值"
            } : "已接收";
            GemHint = $"{name}   ·   {detail}";
            Owner.Result = GemOutput;
            log(GemHint);
        }
        catch (Exception ex)
        {
            GemHint = name + "   ·   未完成";
            GemOutput = ex is FormatException && ex.Message.Contains("SVID", StringComparison.OrdinalIgnoreCase)
                ? "SVID 需要数值，原版示例使用字符串占位符。可在本机虚拟设备中开启“练习应答”。" : ex.Message;
            throw;
        }
        finally { Refresh(true); }
    });

    [RelayCommand]
    private Task Control(string command) => run(async () =>
    {
        if (command != "custom") { ProtocolType = "0"; SessionType = command; }
        byte p = byte.Parse(ProtocolType), s = byte.Parse(SessionType);
        if ((p != 0 || s is not (1 or 5)) && !Confirm($"control-{p}-{s}", "控制帧可能改变会话状态")) return;
        await Service.ControlAsync(p, s);
        LastControl = $"已发送   PType {p}   ·   SType {s}";
        log(LastControl);
        Refresh(true);
    });

    private void Example(SecsTemplate item, bool read = true)
    {
        string value = string.IsNullOrEmpty(item.Xml) ? "SecsValue.EmptySecsValue()" :
            $"new SecsValue(XElement.Parse({JsonSerializer.Serialize(item.Xml)}))";
        string wait = item.Wait ? "true" : "false";
        string intro = "using System.Xml.Linq;\nusing HslCommunication.Secs;\nusing HslCommunication.Secs.Types;\n\n";
        Code = intro + (Device
            ? "var server = new SecsHsmsServer { LocalAddress = System.Net.IPAddress.Loopback };\n" +
              $"server.ServerStart({(ushort.TryParse(Owner.ServerPort, out var sp) ? sp : 5000)});\n" +
              "// 等待主机连接后调用\n" +
              $"var body = {value};\nvar result = server.PublishSecsMessage({item.Stream}, {item.Function}, body, {wait});\nserver.ServerClose();"
            : $"var host = new SecsHsms({JsonSerializer.Serialize(Owner.Host)}, {(ushort.TryParse(Owner.Port, out var hp) ? hp : 5000)});\n" +
              $"host.DeviceID = {(ushort.TryParse(DeviceId, out var id) ? id : 1)};\n" +
              "if (host.ConnectServer().IsSuccess)\n{\n    try\n    {\n" +
              $"        var body = {value};\n        var result = host.{(read ? "ReadSecsMessage" : "SendByCommand")}({item.Stream}, {item.Function}, body, {wait});\n" +
              "    }\n    finally { host.ConnectClose(); }\n}");
    }

    public void Refresh(bool force = false)
    {
        var state = Service.Snapshot(force || Service.Sessions != sessions ? -1 : version);
        if (state == null) return;
        sessions = state.Sessions;
        version = state.Version;
        Counters = $"{sessions} 个主机   ·   RX {state.Received:N0}   TX {state.Sent:N0}";
        if (Pause) return;
        all = state.Items;
        var last = all.FirstOrDefault();
        LastEvent = last == null ? "暂无记录" : $"{last.Time}   {last.Side} {last.Direction}   {last.Status}";
        ApplyFilter();
    }

    partial void OnPauseChanged(bool value) { if (!value) Refresh(true); }
    partial void OnFilterChanged(string value) => ApplyFilter();
    partial void OnDirectionChanged(int value) => ApplyFilter();
    partial void OnFormatChanged(int value)
    {
        Output = Data.Get(value);
        Details = Current?.Body.Get(value) ?? "";
    }
    partial void OnCurrentChanged(SecsEntry? value) => Details = value?.Body.Get(Format) ?? "";
    private void ApplyFilter()
    {
        bool follow = Current == Items.FirstOrDefault();
        var previous = Current;
        Items = all.Where(item => (Direction == 0 || Direction == 1 && item.Direction == "RX" ||
            Direction == 2 && item.Direction == "TX") &&
            (item.Status + " " + item.Message + " " + item.Side).Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Current = !follow && previous != null && Items.Contains(previous) ? previous : Items.FirstOrDefault();
    }
    [RelayCommand] private void ClearHistory() { Pause = false; Service.Clear(); Refresh(true); }

    public SecsBookmark Snapshot() => new(ushort.Parse(DeviceId), ushort.Parse(ServerId), EncodingIndex, ServerEncoding,
        InitializeSelect, AutoBack, MaxSessions.Length > 0 ? uint.Parse(MaxSessions) : null,
        changedHost ? hosts : null, changedEquipment ? equipment : null, Practice, Tab);

    public void Restore(SecsBookmark saved)
    {
        DeviceId = saved.DeviceId.ToString();
        ServerId = saved.ServerId.ToString();
        EncodingIndex = saved.Encoding;
        ServerEncoding = saved.ServerEncoding;
        InitializeSelect = saved.InitializeSelect;
        AutoBack = saved.AutoBack;
        MaxSessions = saved.MaxSessions?.ToString() ?? "";
        changedHost = saved.Hosts != null;
        changedEquipment = saved.Equipment != null;
        if (changedHost) { Service.SetRules(false, saved.Hosts!); hosts = saved.Hosts!; }
        if (changedEquipment) { Service.SetRules(true, saved.Equipment!); equipment = saved.Equipment!; }
        Tab = Math.Clamp(saved.Tab, 0, 5);
        Practice = saved.Practice;
        FilterTemplates();
        if (CurrentCatalog.FirstOrDefault() is { } item) Load(item);
    }
}
