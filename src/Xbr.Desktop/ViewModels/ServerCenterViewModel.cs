using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed record ServerChoice(DeviceNode Page)
{
    private readonly int driverIndex = PlcDrivers.Find(Page.Key);
    public static bool Available(DeviceNode page)
    {
        if (!page.IsNative) return false;
        if (page.IsServer || DeviceCatalog.RedisTitle(page.Key) != null || page.Key == "FormKnx" || FieldDeviceService.KindOf(page.Key)!=null || ReaderService.Title(page.Key) != null) return true;
        int index = PlcDrivers.Find(page.Key);
        if (index >= 0) return PlcDrivers.All[index].ServerForm == null;
        if (DeviceCatalog.ModbusMapping(page.Key) != null) return page.Key != "FormModbus";
        if (FreedomService.Title(page.Key) != null || CjtMeterService.Title(page.Key) != null) return true;
        return RobotDefinition.ForPage(page.Key) is { Protocol: not (RobotProtocol.AbbWeb or RobotProtocol.Hyundai) };
    }

    public bool Derived => !Page.IsServer;
    public string Kind => Derived ? "联调模拟" : "独立服务端";
    public string Description => $"{Title}  ·  {Kind}\n{Hint}";
    public string Hint => !Derived ? "按原版独立服务端创建，本机回环访问。" :
        driverIndex >= 0 && PlcDrivers.All[driverIndex].IsSerial || Page.Key is "FormShineInLight" or "FormEcFanMachine" or "FormCJT188" or "FormFreedomSerial"
            ? "串口协议通过本机 TCP 透传，无需打开 COM 口。" :
        Page.Key == "FormRedisCopy" ? "启动两个独立的 Redis 练习库，分别监听本机 TCP 端口。" :
        DeviceCatalog.RedisTitle(Page.Key) != null ? "本机 Redis 练习库，含 16 个数据库、5 种值类型和频道订阅。" :
        Page.Key == "FormKnx" ? "本机 UDP 网关及布尔组值，配对时自动创建本机 Modbus TCP 映射。" :
        Page.Key == "FormSiemensS7Plus" ? "使用本机 S7-1200 回环和示例工程练习 Browser。不能作为 S7-PLUS 协议服务端。" :
        Page.Key == "FormOrientalMotorCip" ? "TCP 连接与 UDP 周期数据。输入和输出各 172 字节，仅限本机。" :
        FreedomService.Title(Page.Key) != null ? "用本机 Modbus 示例收发原始报文。" :
        RobotDefinition.ForPage(Page.Key) != null ? "只模拟数据交互，不执行机械手运动。" :
        "用于本机数据联调，仅覆盖已验证的协议操作。";
    public string Title => driverIndex >= 0 ? PlcDrivers.All[driverIndex].Label : Page.Key switch
    {
        "FormModbusServer" => "Modbus TCP",
        "FormMqttServer" => "MQTT",
        "FormWebsocketServer" => "WebSocket",
        "FormAbbServer" => "ABB Web API",
        "FormHttpServer" => "HTTP · Web API",
        "FormSecsHsmsServer" => "SECS/GEM · HSMS",
        "FormOpenProtocolServer" => "Open Protocol · 拧紧控制器",
        "FormKnx" => "KNX · UDP",
        "FormIEC104Server" => "IEC 60870-5-104",
        "FormFanucCncServer" => "FANUC 0i CNC",
        "FormTcpServer" => "TCP / UDP 调试",
        _ => DeviceCatalog.RedisTitle(Page.Key) ?? FieldDeviceService.Title(Page.Key) ?? InputReceiver.Title(Page.Key) ?? ReaderService.Title(Page.Key) ?? RobotDefinition.ForPage(Page.Key)?.Title ?? CjtMeterService.Title(Page.Key) ?? FreedomService.Title(Page.Key) ?? Page.Label
    };

    public bool Matches(string normalized) => DeviceCatalog.NormalizeQuery(
        $"{Title} {Page.Key} {Page.Label} {Page.Group}").Contains(normalized, StringComparison.OrdinalIgnoreCase);
}

public sealed partial class ServerInstance(MainViewModel session) : ObservableObject
{
    private readonly Stopwatch uptime = new();
    public MainViewModel Session { get; } = session;
    [ObservableProperty] private string duration = "—";
    [ObservableProperty] private string endpoint = "";
    [ObservableProperty] private string summary = "";
    [ObservableProperty] private string online = "";
    [ObservableProperty] private string received = "";
    [ObservableProperty] private string sent = "";
    public bool SupportsTraffic => Session.HasServerCounters;
    [ObservableProperty] private string state = "";
    [ObservableProperty] private bool canStop;
    [ObservableProperty] private bool canRestart;
    [ObservableProperty] private bool canPair;

    internal void Refresh()
    {
        if (Session.IsServerRunning && !uptime.IsRunning) uptime.Restart();
        if (!Session.IsServerRunning && uptime.IsRunning) uptime.Reset();
        var elapsed = uptime.Elapsed;
        Duration = uptime.IsRunning ? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}" : "—";
        Endpoint = Session.ListenerEndpoint;
        (Online, Received, Sent) = Session.ListenerStats();
        Summary = !Session.IsServerRunning ? "已停止" : !SupportsTraffic ? Session.ServerStatus :
            $"在线  {Online}     RX  {Received} 帧     TX  {Sent} 帧";
        State = Session.IsServerRunning ? "运行中" : Session.HasError ? "异常" : "已停止";
        CanStop = Session.IsServerRunning && !Session.IsBusy;
        CanRestart = (Session.Page.IsServer || Session.CenterListener) && Session.LoopbackOnly && Session.CanQuickStart;
        CanPair = CanStop && Session.LocalClientForm != null;
    }
}

public sealed partial class ServerCenterViewModel : ObservableObject
{
    private readonly ServerChoice[] choices = DeviceCatalog.Pages.Values
        .Where(ServerChoice.Available).OrderByDescending(page => page.IsServer)
        .Select(page => new ServerChoice(page)).ToArray();
    public ObservableCollection<ServerInstance> Instances { get; } = [];
    [ObservableProperty] private ServerInstance? selected;
    [ObservableProperty] private int catalogFilter;
    [ObservableProperty] private ServerChoice? choice;
    [ObservableProperty] private ServerChoice[] matches = [];
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string port = "";
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string notice = "新服务仅监听本机，可同时运行多个相同协议的实例。";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private int filter;
    [ObservableProperty] private ServerInstance[] rows = [];
    public bool Empty => Instances.Count == 0;
    public bool NoRows => Rows.Length == 0;
    public string EmptyTitle => Empty ? "选择协议，启动第一台模拟器" : Filter == 1 ? "暂无运行中的服务" : "暂无已停止的服务";

    partial void OnFilterChanged(int value) => FilterInstances();
    private void FilterInstances()
    {
        var rows = Instances.Where(item => Filter == 0 || item.Session.IsServerRunning == (Filter == 1)).ToArray();
        if (!rows.SequenceEqual(Rows))
        {
            var selected = Selected;
            Rows = rows;
            Selected = selected != null && rows.Contains(selected) ? selected : rows.FirstOrDefault();
        }
        OnPropertyChanged(nameof(NoRows));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(Empty));
        OnPropertyChanged(nameof(RunningLabel));
    }
    public string Overview => $"{choices.Count(c => !c.Derived)} 个服务端 · {choices.Count(c => c.Derived)} 个联调模拟 · F6";
    public bool Locate(string key)
    {
        var target = choices.FirstOrDefault(choice => choice.Page.Key == key);
        if (target == null) return false;
        Search = "";
        if (!Matches.Contains(target)) CatalogFilter = 0;
        Choice = target;
        return true;
    }

    public string CatalogTitle => $"协议  ·  {Matches.Length} / {choices.Length}";
    public string RunningLabel => $"{Instances.Count(row => row.Session.IsServerRunning)} 个运行中";
    public bool HasChoice => Choice != null;
    public bool HasSelection => Selected != null;
    public bool NoMatches => Matches.Length == 0;
    public event Action<MainViewModel, bool>? AddDocument;
    public event Action<MainViewModel>? ShowDocument;
    private bool closing;

    public ServerCenterViewModel()
    {
        Matches = choices;
        Choice = choices.FirstOrDefault(x => x.Page.Key == "FormModbusServer") ?? choices.FirstOrDefault();
    }

    partial void OnSelectedChanged(ServerInstance? value) => OnPropertyChanged(nameof(HasSelection));
    partial void OnChoiceChanged(ServerChoice? value) => OnPropertyChanged(nameof(HasChoice));
    partial void OnCatalogFilterChanged(int value) => ApplySearch();
    partial void OnSearchChanged(string value) => ApplySearch();
    private void ApplySearch()
    {
        var previous = Choice;
        var input = DeviceCatalog.NormalizeQuery(Search ?? "");
        Matches = choices.Where(choice => (CatalogFilter == 0 || choice.Derived == (CatalogFilter == 2)) &&
            (input.Length == 0 || choice.Matches(input))).ToArray();
        Choice = previous != null && Matches.Contains(previous) ? previous : Matches.FirstOrDefault();
        OnPropertyChanged(nameof(CatalogTitle));
        OnPropertyChanged(nameof(NoMatches));
    }

    internal void Observe(MainViewModel vm)
    {
        var row = Instances.FirstOrDefault(item => item.Session == vm);
        var added = false;
        if (row == null)
        {
            if (!vm.Page.IsServer && !vm.CenterListener && !vm.IsServerRunning) return;
            row = new ServerInstance(vm);
            Instances.Add(row);
            added = true;
        }
        var previous = row.State;
        row.Refresh();
        if (added || previous != row.State) FilterInstances();
    }

    internal void Release(MainViewModel vm)
    {
        var row = Instances.FirstOrDefault(item => item.Session == vm);
        if (row != null && Instances.Remove(row)) FilterInstances();
    }

    public void Refresh()
    {
        foreach (var item in Instances) item.Refresh();
    }

    private async Task Run(Func<Task> action)
    {
        if (closing || IsBusy) return;
        IsBusy = true;
        HasError = false;
        try { await action(); }
        catch (Exception error) { HasError = true; Notice = error.GetBaseException().Message; }
        finally { IsBusy = false; Refresh(); }
    }

    [RelayCommand]
    private Task Create() => Run(async () =>
    {
        if (Choice is not { } choice) throw new InvalidOperationException("请先选择协议。");
        int? requested = null;
        if (!string.IsNullOrWhiteSpace(Port))
        {
            if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
                throw new ArgumentException("端口范围为 1 至 65535，留空时自动分配。");
            requested = port;
        }
        var server = new MainViewModel(choice.Page);
        server.PrepareCenterListener();
        bool added = false;
        try
        {
            if (requested.HasValue && Instances.Any(item => item.Session.IsServerRunning &&
                item.Session.ServerPort == requested.Value.ToString() && item.Session.IsUdp == server.IsUdp))
                throw new InvalidOperationException($"端口 {requested} 已有服务在运行。请更换端口或留空。");
            await server.CreateLocalListenerAsync(requested);
            if (closing || AddDocument == null) return;
            AddDocument(server, false);
            added = true;
            if (Filter == 2) Filter = 0;
            Selected = Instances.Single(row => row.Session == server);
            Notice = $"{choice.Title}  ·  已启动  {server.ServerStatus}";
        }
        finally { if (!added) await server.CloseAsync(); }
    });

    [RelayCommand]
    private void OpenSettings()
    {
        if (!closing && Choice != null && AddDocument != null)
        {
            var server = new MainViewModel(Choice.Page);
            server.PrepareCenterListener();
            AddDocument(server, true);
        }
    }

    [RelayCommand]
    private void Show()
    {
        if (Selected == null) return;
        Selected.Session.ShowListenerSettings();
        ShowDocument?.Invoke(Selected.Session);
    }

    [RelayCommand]
    private void Inspect(string section)
    {
        if (Selected is not { SupportsTraffic: true } row) return;
        if (row.Session.Web is { } web)
        {
            web.Tab = 3;
            ShowDocument?.Invoke(row.Session);
            return;
        }
        if (row.Session.Secs is { } secs)
        {
            secs.Tab = 4;
            ShowDocument?.Invoke(row.Session);
            return;
        }
        if (row.Session.Tightening is { } op)
        {
            op.Tab = 4;
            ShowDocument?.Invoke(row.Session);
            return;
        }
        if (row.Session.IsReceiver)
        {
            row.Session.ReceiverTab = 1;
            ShowDocument?.Invoke(row.Session);
            return;
        }
        row.Session.ServerPane = section == "log" ? 4 : 2;
        Show();
    }

    [RelayCommand]
    private Task Pair() => Run(async () =>
    {
        if (Selected is not { CanPair: true } row || AddDocument == null) return;
        var client = row.Session.CreateLocalClient();
        AddDocument(client, true);
        await client.ConnectCommand.ExecuteAsync(null);
        if (!client.IsConnected) throw new InvalidOperationException(client.LastAction);
        await row.Session.RegisterLocalClientAsync(client);
        Notice = $"已连接 {client.DeviceTitle}  ·  {client.Host}:{client.Port}";
    });

    [RelayCommand]
    private Task Stop() => Run(async () =>
    {
        if (Selected is not { CanStop: true } row) return;
        if (Filter == 1) Filter = 0;
        await row.Session.StopServerCommand.ExecuteAsync(null);
        if (row.Session.HasError) throw new InvalidOperationException(row.Session.LastAction);
        Notice = $"已停止 {row.Session.DeviceTitle}  ·  {row.Session.ServerPort}";
    });

    [RelayCommand]
    private Task Restart() => Run(async () =>
    {
        if (Selected is not { CanRestart: true } row) return;
        if (Filter == 2) Filter = 0;
        await row.Session.StartServerCommand.ExecuteAsync(null);
        if (!row.Session.IsServerRunning) throw new InvalidOperationException(row.Session.LastAction);
        Notice = $"已启动 {row.Session.DeviceTitle}  ·  {row.Session.ServerStatus}";
    });

    internal async Task ShutdownAsync()
    {
        closing = true;
        await Task.WhenAll(new[]{CreateCommand.ExecutionTask,PairCommand.ExecutionTask,
            StopCommand.ExecutionTask,RestartCommand.ExecutionTask}.OfType<Task>());
    }
}
