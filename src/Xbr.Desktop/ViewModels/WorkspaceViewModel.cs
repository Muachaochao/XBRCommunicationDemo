using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel : ViewModelBase
{
    private readonly WorkspaceStore store;
    private readonly WebHistory requests;
    private readonly HashSet<MainViewModel> documents = [];
    private bool initialized;
    private bool settingsRecovered;
    // A connection can be temporarily unavailable when optional demo assemblies are missing.
    private readonly List<ConnectionBookmark> unavailable = [];
    public string? Layout { get; set; }
    public ObservableCollection<ConnectionBookmark> Saved { get; } = [];
    public ObservableCollection<RecentDevice> Recent { get; } = [];
    public DeviceNode[] Shortcuts { get; } = new[] {
        DeviceCatalog.Page("FormSiemensS1200"),
        DeviceCatalog.Page("FormMelsecBinary"),
        DeviceCatalog.Page("FormModbus"),
        DeviceCatalog.Page("FormOmron"),
        DeviceCatalog.Page("FormInovanceTcpNet"),
        DeviceCatalog.Page("FormBeckhoffAdsNet"),
        DeviceCatalog.Page("FormFanucRobot"),
        DeviceCatalog.Page("FormKuka"),
        DeviceCatalog.Page("FormABBWebApi"),
        DeviceCatalog.Page("FormYRC1000"),
        DeviceCatalog.Page("FormMqttClient"),
        DeviceCatalog.Page("FormWebsocketClient")
    };
    private static readonly (string Form, string Label)[] Demos =
    [
        ("FormModbus", "Modbus TCP"), ("FormSiemensS1200", "西门子 S7-1200"),
        ("FormMelsecBinary", "三菱 MC 3E"), ("FormOmron", "欧姆龙 FINS TCP"),
        ("FormFanucRobot", "FANUC 机器人"), ("FormBeckhoffAdsNet", "倍福 ADS"),
        ("FormKuka", "KUKA 变量代理"), ("FormKukaTcp", "KUKA TCP"), ("FormABBWebApi", "ABB Web"),
        ("FormYRC1000", "安川 YRC1000"), ("FormYRCHighEthernet", "安川高速以太网"), ("FormYamahaRCX", "雅马哈 RCX"), ("FormEstunTcp", "埃斯顿 Estun"),
        ("FormEfort", "EFORT 新版"), ("FormEfortPrevious", "EFORT 旧版"), ("FormHyundaiUdp", "现代机器人 UDP"),
        ("FormHttpClient", "HTTP 与虚拟 PLC"),
        ("FormSecsGem", "SECS/GEM 虚拟设备"),
        ("FormOpenProtocol", "Open Protocol 拧紧控制器"),
        ("FormIEC104", "IEC 104 模拟站"),
        ("FormKeyenceSR2000", "基恩士 SR2000"), ("FormKeyenceDLEN1", "基恩士 DL-EN1"),
        ("FormSickBarCode", "SICK 条码接收"), ("FormToledoTcpServer", "托利多称重"),
        ("FormShineInLight","光源控制器"), ("FormEcFanMachine","EC 风机"), ("FormVibrationSensorClient","振动传感器"),
        ("FormDAM3601", "DAM3601 温度采集"), ("FormDTSU6606", "德力西电参数"), ("FormYuDianAIBus", "宇电 AIBUS"),
        ("FormDLT645OverTcp", "电表 DL/T 645-2007"), ("FormDLT645With1997OverTcp", "电表 DL/T 645-1997"), ("FormDLT698OverTcp", "电表 DL/T 698"),
        ("FormMqttClient", "MQTT 发布订阅"), ("FormMqttSyncClient", "MQTT 同步通信"),
        ("FormWebsocketClient", "WebSocket"), ("FormWebsocketQANet", "WebSocket 问答"),
        .. FanucCncService.Available ? new[] { ("FormCncFanuc", "FANUC 0i CNC") } : []
    ];
    public string[] DemoForms { get; } = Demos.Select(d => d.Form).ToArray();
    public string[] DemoLabels { get; } = Demos.Select(d => d.Label).ToArray();
    private readonly HslRuntimeCounters runtime = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RuntimeHelp))]
    private string counters = "";
    public string RuntimeHelp => Version + "    " + Counters +
        "\nTimeout  检查中的超时对象 / 上个采样周期处理的对象数（并非故障数）" +
        "\nLock  进入的锁数    Wait  正在等待的锁数    每秒刷新";
    public void SampleRuntime()
    {
        var current = runtime.Sample();
        Counters = $"Timeout:{current.Checked}/{current.Processed}  Lock:{current.Locks}  Wait:{current.Waiting}";
    }

    public string Version => "HSL  " + PlcDrivers.LibraryVersion;
    public int PageCount => DeviceCatalog.Pages.Count;
    public int NativeCount => DeviceCatalog.Pages.Values.Count(page => page.IsNative);
    public string Coverage => $"{FamilyCount} 组设备  ·  {PageCount} 个入口  ·  {NativeCount} 个原生页面  ·  {PageCount - NativeCount} 个经典窗口入口";
    public int FamilyCount => DeviceCatalog.Groups.Count;
    public int DocumentCount => documents.Count;
    public int ConnectedCount => documents.Count(doc => doc.IsConnected);
    public ServerCenterViewModel Servers { get; } = new();
    public int ServerCount => documents.Count(doc => doc.IsServerRunning);
    public int MonitoringCount => documents.Count(doc => doc.IsMonitoring || doc.IsPolling);
    public bool HasRecent => Recent.Count != 0;
    public bool HasSaved => Saved.Count != 0;
    public string SortHint => SortOrder switch { 1 => "名称升序", 2 => "名称降序", _ => "原版顺序" };
    public bool Empty => VisibleGroups.Count == 0;
    public string ThemeHint => Dark ? "切换浅色主题" : "切换深色主题";
    public string CountLabel => $"{VisibleGroups.Count} 组  ·  {VisibleGroups.Sum(g => g.Children.Count)} 项";
    public string ClassicPath => Path.Combine(AppContext.BaseDirectory, "Classic", "Xbr.Classic.exe");
    public bool HasClassic => File.Exists(ClassicPath);
    [ObservableProperty] private IReadOnlyList<DeviceNode> visibleGroups = [];
    [ObservableProperty] private IReadOnlyList<DeviceNode> visibleRows = [];
    [ObservableProperty] private string query = "";
    [ObservableProperty] private bool useRegex;
    [ObservableProperty] private bool onlyNative;
    [ObservableProperty] private bool onlyServers;
    [ObservableProperty] private bool classicTree = true;
    [ObservableProperty] private bool hslStart = true;
    [ObservableProperty] private bool dark;
    [ObservableProperty] private bool reduceMotion;
    [ObservableProperty] private bool lockLayout;
    [ObservableProperty] private int sortOrder;
    [ObservableProperty] private string searchError = "";
    [ObservableProperty] private string status = "就绪";
    [ObservableProperty] private bool isError;
    [ObservableProperty] private DeviceNode? selection;
    [ObservableProperty] private ConnectionBookmark? selectedBookmark;
    [ObservableProperty] private MainViewModel? activeSession;
    public event Action<DeviceNode, ConnectionBookmark?, bool>? OpenRequested;
    public event Action? ThemeRequested;

    public WorkspaceViewModel(WorkspaceStore? workspace = null)
    {
        store = workspace ?? new();
        requests = new(Path.ChangeExtension(store.PathName, "http-history.json"));
        InitializeOptions();
        try
        {
            var state = store.Load();
            Options.Load(state.Preferences ?? new());
            foreach (var item in state.Saved)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Form) || item.Table?.Tags == null ||
                    item.Series == null || string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Id))
                {
                    settingsRecovered = true;
                    continue;
                }
                if (DeviceCatalog.Pages.TryGetValue(item.Form, out var page) && page.IsNative) Saved.Add(item);
                else unavailable.Add(item);
            }
            if (settingsRecovered) Notify("部分连接格式无效，下次保存前会备份原配置。", true);
            else if (unavailable.Count > 0) Notify($"已保留 {unavailable.Count} 个暂缺对应组件的连接。");
            foreach (var item in state.History.Where(item => !string.IsNullOrWhiteSpace(item?.Form) && DeviceCatalog.Pages.ContainsKey(item.Form)).Take(8))
                Recent.Add(item);
            foreach (var key in state.Favorites ?? [])
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                favorites.Add(key);
                if (catalogRows.TryGetValue(key, out var entry)) entry.IsFavorite = true;
            }
            Dark = state.Dark;
            HslStart = state.HslStart;
            ClassicTree = state.ClassicTree;
            ReduceMotion = state.ReduceMotion;
            LockLayout = state.LockLayout;
            SortOrder = Math.Clamp(state.SortOrder, 0, 2);
            Layout = state.Layout;
        }
        catch (Exception ex)
        {
            settingsRecovered = true;
            Notify($"工作台配置无法读取，已使用默认值 · {ex.Message}", true);
        }
        RefreshSaved();
        initialized = true;
        Filter();
    }

    // Only recent-device updates are coalesced. An explicit save, preference
    // change or normal window close immediately persists the latest snapshot.
    private long recentRevision;

    private async Task SaveRecentLaterAsync()
    {
        var revision = ++recentRevision;
        await Task.Delay(400).ConfigureAwait(false);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (revision == recentRevision) Persist();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    public void Persist()
    {
        recentRevision++;
        if (!initialized) return;
        try
        {
            if (settingsRecovered && File.Exists(store.PathName))
            {
                File.Copy(store.PathName, store.PathName + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak");
                settingsRecovered = false;
            }
            store.Save(new()
            {
                Saved = [.. Saved, .. unavailable],
                History = Recent.ToList(),
                Favorites = favorites.Order(StringComparer.Ordinal).ToList(),
                Dark = Dark,
                Preferences = Options.Save(),
                HslStart = HslStart,
                ClassicTree = ClassicTree,
                ReduceMotion = ReduceMotion,
                SortOrder = SortOrder,
                Layout = Layout,
                LockLayout = LockLayout
            });
        }
        catch (Exception ex) { Notify("保存工作台配置失败 · " + ex.Message, true); }
    }

    private MainViewModel? statusSource;

    public void Notify(string message, bool error = false)
    {
        statusSource = null;
        Status = message;
        IsError = error;
    }

    public void ShowDemoState(MainViewModel document)
    {
        if (ActiveSession != document) return;
        if (document.HasError || !document.ShowRegisterTabs || !document.IsMonitoring)
        {
            Notify(document.LastAction, document.HasError);
            return;
        }
        statusSource = document;
        IsError = false;
        UpdateDemoState(document);
    }

    private void UpdateDemoState(MainViewModel document)
    {
        string service = !document.IsServerRunning ? "服务已停" :
            document.IsSimulating ? "模拟运行中" : "模拟已暂停";
        string monitor = document.IsMonitoring ? $"采集周期 {document.TableInterval} ms" :
            document.IsPolling ? "轮询中" : "采集已停";
        string client = document.IsConnected ? "已连接" : "已断开";
        Status = $"{document.Page.Label} · {client} · {service} · {monitor}";
    }

    partial void OnActiveSessionChanged(MainViewModel? value)
    {
        if (statusSource != null && value != statusSource) Notify(value?.Page.Label ?? "就绪");
    }
    public void Track(MainViewModel document)
    {
        if (!documents.Add(document)) return;
        if (document.Web != null) document.Web.Recent = requests;
        document.ApplyOptions(Options);
        Servers.Observe(document);
        document.PropertyChanged += DocumentChanged;
        if (document.BookmarkId != null) RefreshSaved();
        RefreshTotals();
    }
    public void Release(MainViewModel document)
    {
        Servers.Release(document);
        document.PropertyChanged -= DocumentChanged;
        documents.Remove(document);
        if (document.BookmarkId != null) RefreshSaved();
        if (ActiveSession == document) ActiveSession = null;
        RefreshTotals();
    }
    private void DocumentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (statusSource is { } source && sender == source && args.PropertyName is nameof(MainViewModel.IsConnected)
            or nameof(MainViewModel.IsServerRunning) or nameof(MainViewModel.IsSimulating)
            or nameof(MainViewModel.IsMonitoring) or nameof(MainViewModel.IsPolling))
            UpdateDemoState(source);
        if (sender is MainViewModel vm && args.PropertyName is nameof(MainViewModel.IsServerRunning)
            or nameof(MainViewModel.ServerStatus) or nameof(MainViewModel.IsBusy) or nameof(MainViewModel.ServerPort)
            or nameof(MainViewModel.ServerTransportIndex) or nameof(MainViewModel.LoopbackOnly) or nameof(MainViewModel.IsConnected))
            Servers.Observe(vm);
        if (args.PropertyName is nameof(MainViewModel.IsConnected) or nameof(MainViewModel.IsServerRunning)
            or nameof(MainViewModel.IsMonitoring) or nameof(MainViewModel.IsPolling)) RefreshTotals();
    }
    private void RefreshTotals()
    {
        OnPropertyChanged(nameof(DocumentCount));
        OnPropertyChanged(nameof(ConnectedCount));
        OnPropertyChanged(nameof(ServerCount));
        OnPropertyChanged(nameof(MonitoringCount));
    }

    public void Remember(DeviceNode page)
    {
        var previous = Recent.FirstOrDefault(recent => recent.Form == page.Key);
        if (previous != null) Recent.Remove(previous);
        Recent.Insert(0, new(page.Key, DateTimeOffset.Now));
        while (Recent.Count > 8) Recent.RemoveAt(Recent.Count - 1);
        OnPropertyChanged(nameof(HasRecent));
        _ = SaveRecentLaterAsync();
    }

    public void Save(MainViewModel document, string name, bool copy = false)
    {
        name = ValidateSavedName(name);
        var id = copy ? Guid.NewGuid().ToString("N") : document.BookmarkId ?? Guid.NewGuid().ToString("N");
        var bookmark = document.Snapshot(id, name);
        var existing = Saved.FirstOrDefault(item => item.Id == id);
        if (existing != null) Saved.Remove(existing);
        Saved.Insert(0, bookmark);
        document.BookmarkId = id;
        document.DisplayName = bookmark.Name;
        SavedQuery = "";
        RefreshSaved("item:" + id);
        Notify("已保存 · " + bookmark.Name);
        Persist();
    }

    public void Delete(ConnectionBookmark bookmark)
    {
        Saved.Remove(bookmark);
        foreach (var document in documents.Where(document => document.BookmarkId == bookmark.Id)) document.BookmarkId = null;
        RefreshSaved();
        Notify("已从保存列表移除 · " + bookmark.Name);
        Persist();
    }

    [RelayCommand]
    private void ClearRecent()
    {
        Recent.Clear();
        OnPropertyChanged(nameof(HasRecent));
        Persist();
    }
    [RelayCommand] private void ChangeSort() => SortOrder = (SortOrder + 1) % 3;
    [RelayCommand] private void ClearFilter() { Query = ""; OnlyNative = OnlyServers = OnlyFavorites = UseRegex = false; }
    [RelayCommand]
    private void CollapseGroups()
    {
        foreach (var group in VisibleGroups)
        {
            group.PropertyChanged -= ExpansionChanged;
            group.IsExpanded = false;
            if (!lastSearch) expandedGroups.Remove(group.Key);
            group.PropertyChanged += ExpansionChanged;
        }
        RebuildRows();
    }
    private void ExpansionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(DeviceNode.IsExpanded) || sender is not DeviceNode group) return;
        if (!lastSearch)
        {
            if (group.IsExpanded) expandedGroups.Add(group.Key);
            else expandedGroups.Remove(group.Key);
        }
        OnPropertyChanged(nameof(OpenAction));
        RebuildRows();
    }
    private void RebuildRows()
    {
        var selected = Selection;
        var rows = new List<DeviceNode>(VisibleGroups.Count);
        foreach (var group in VisibleGroups)
        {
            if (!FlatResults) rows.Add(group);
            if (FlatResults || group.IsExpanded) rows.AddRange(group.Children);
        }
        VisibleRows = rows;
        Selection = selected != null && rows.Contains(selected) ? selected : null;
    }
    [RelayCommand] private void ToggleTheme() => Dark = !Dark;
    [RelayCommand]
    private void Open(string key)
    {
        if (DeviceCatalog.Pages.TryGetValue(key, out var page)) OpenRequested?.Invoke(page, null, false);
    }
    [RelayCommand]
    private void Simulate(string key)
    {
        if (DeviceCatalog.Pages.TryGetValue(key, out var page) && page.IsNative) OpenRequested?.Invoke(page, null, true);
    }
    public void OpenNode(DeviceNode? node)
    {
        if (node == null) return;
        if (node.IsGroup) node.IsExpanded = !node.IsExpanded;
        else Open(node.Key);
    }
    partial void OnQueryChanged(string value) => Filter();
    partial void OnOnlyNativeChanged(bool value) => Filter();
    partial void OnOnlyServersChanged(bool value) => Filter();
    partial void OnUseRegexChanged(bool value) => Filter();
    partial void OnSortOrderChanged(int value) { OnPropertyChanged(nameof(SortHint)); Filter(); Persist(); }
    partial void OnDarkChanged(bool value) { OnPropertyChanged(nameof(ThemeHint)); ThemeRequested?.Invoke(); Persist(); }
    partial void OnReduceMotionChanged(bool value) { ThemeRequested?.Invoke(); Persist(); }
    partial void OnClassicTreeChanged(bool value) => Persist();
    partial void OnHslStartChanged(bool value) => Persist();
    partial void OnLockLayoutChanged(bool value) => Persist();

    private void Filter()
    {
        if (!initialized) return;
        SearchError = "";
        OnPropertyChanged(nameof(FlatResults));
        OnPropertyChanged(nameof(EmptyPrompt));
        var search = Query?.Trim() ?? "";
        Regex? regex = null;
        if (UseRegex && search.Length > 0)
        {
            try { regex = new(search, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(30)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            { SearchError = "表达式无效，已按普通文本查找"; }
        }
        var shorthand = DeviceCatalog.NormalizeQuery(search);
        bool Matches(string text) => regex?.IsMatch(text) ?? (text.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            !UseRegex && shorthand.Length > 0 && DeviceCatalog.NormalizeQuery(text).Contains(shorthand, StringComparison.OrdinalIgnoreCase));
        IEnumerable<DeviceNode> Sorted(IEnumerable<DeviceNode> entries) => SortOrder switch
        {
            1 => entries.OrderBy(node => node.Label, StringComparer.CurrentCultureIgnoreCase),
            2 => entries.OrderByDescending(node => node.Label, StringComparer.CurrentCultureIgnoreCase),
            _ => entries
        };
        var filtered = new List<DeviceNode>();
        try
        {
            foreach (var root in FlatResults ? DeviceCatalog.Groups : Sorted(DeviceCatalog.Groups))
            {
                var matched = search.Length == 0 || !UseRegex && Matches(root.Label);
                var branch = new DeviceNode(root.Key, root.Label, root.IconKey)
                {
                    IsExpanded = FlatResults || OnlyServers || expandedGroups.Contains(root.Key)
                };
                foreach (var page in root.Children)
                {
                    var row = catalogRows[page.Key];
                    if ((OnlyNative && !page.IsNative) || (OnlyServers && !page.IsServer) || (OnlyFavorites && !row.IsFavorite)) continue;
                    if (!matched && !Matches(page.Label) && (UseRegex || !Matches(page.Key))) continue;
                    row.IsSearchResult = FlatResults;
                    branch.Children.Add(row);
                }
                if (branch.Children.Count > 0 || (matched && !FlatResults && !OnlyServers && !OnlyNative && root.Children.Count == 0))
                    filtered.Add(branch);
            }
        }
        catch (RegexMatchTimeoutException) { filtered.Clear(); SearchError = "匹配时间过长，请缩短表达式"; }
        lastSearch = FlatResults || OnlyServers;
        Selection = null;
        foreach (var previous in VisibleGroups) previous.PropertyChanged -= ExpansionChanged;
        VisibleGroups = filtered;
        foreach (var branch in VisibleGroups) branch.PropertyChanged += ExpansionChanged;
        RebuildRows();
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(Empty));
    }
    private bool lastSearch;
}
