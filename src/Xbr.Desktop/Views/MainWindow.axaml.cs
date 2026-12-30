using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using TKCode.Arc.Motion;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly ExplorerView explorer;
    private readonly HomeView launchpad;
    private readonly DockPane devicePane;
    private readonly DockPane bookmarkPane;
    private readonly DockPane home;
    private DockPane? serverCenter;
    private readonly Dictionary<DockPane, MainViewModel> documents = [];
    private readonly HashSet<Task> pendingClosures = [];
    private bool closing;
    private bool canClose;
    private string initialLayout = "";
    private DockPane? activeDocument;
    public WorkspaceViewModel Model { get; }
    public DockLayout Dock => Workbench;

    public MainWindow() : this(new WorkspaceViewModel()) { }
    public MainWindow(WorkspaceViewModel model)
    {
        Model = model;
        DataContext = model;
        InitializeComponent();
        ApplyTheme();
        InitializeWindowOptions();
        explorer = new ExplorerView { DataContext = model };
        explorer.ServerRequested += key =>
        {
            if (Model.Servers.Locate(key)) OpenServerCenter();
        };
        explorer.ClassicRequested += LaunchClassic;
        explorer.SavedRequested += key =>
        {
            Model.SavedQuery = key;
            BookmarksClicked(this, new RoutedEventArgs());
        };
        launchpad = new HomeView { DataContext = model };
        launchpad.BrowseRequested += Search;
        launchpad.ServerCenterRequested += OpenServerCenter;
        model.Servers.AddDocument += AttachServerDocument;
        model.Servers.ShowDocument += ActivateSession;
        devicePane = Tool("devices", "设备列表", explorer, LucideIconKind.Network);
        bookmarkPane = Tool("saved", "保存列表", new BookmarksView { DataContext = model }, LucideIconKind.Bookmark);
        home = new DockPane("home", "起始页", launchpad)
        {
            Icon = Lucide.Geometry(LucideIconKind.House),
            CanClose = false,
            CanMove = false,
            CanFloat = false,
            CanAutoHide = false
        };
        Workbench.Root = new DockSplit(Orientation.Horizontal,
            new DockGroup(devicePane, bookmarkPane) { Size = .205, MinSize = 254, ActivePane = devicePane },
            new DockDocumentArea { Root = new DockGroup(home), Size = .795, MinSize = 430 });
        initialLayout = Workbench.SaveLayout();
        if (!string.IsNullOrWhiteSpace(model.Layout))
        {
            try
            {
                if (!Workbench.LoadLayout(model.Layout) || Workbench.Workspace.FindPane("home") == null)
                    Workbench.LoadLayout(initialLayout);
            }
            catch (Exception) { Workbench.LoadLayout(initialLayout); }
        }

        QuickOpen.PropertyChanged += (_, args) =>
        {
            if (args.Property == CommandPaletteDialog.QueryProperty && QuickOpen.IsOpen) FilterQuickItems();
        };
        QuickOpen.Closed += (_, _) =>
        {
            QuickOpen.ItemsSource = null;
            quickItems.Clear();
        };
        model.OpenRequested += OpenPage;
        model.SavedSessionRequested += ActivateSession;
        model.SavedNameChanged += RenameSavedPane;
        model.ThemeRequested += ApplyTheme;
        TrackDocumentSizes();
        Workbench.PaneClosed += PaneClosed;
        Workbench.ActivePaneChanged += (_, args) => ActivateDocument(args.Pane);
        Workbench.Activate(home);
        AddHandler(KeyDownEvent, KeyShortcut, RoutingStrategies.Tunnel);
        var counterTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        counterTimer.Tick += (_, _) => Model.SampleRuntime();
        Opened += (_, _) => { Model.SampleRuntime(); counterTimer.Start(); };
        Closed += (_, _) => counterTimer.Stop();
        CounterSlot.SizeChanged += (_, args) => RuntimeStats.IsVisible = args.NewSize.Width >= 255;
        Closing += ClosingWindow;
    }

    private static DockPane Tool(string key, string title, Control view, LucideIconKind icon) =>
        new(key, title, view)
        {
            CanClose = false,
            CanDockAsDocument = false,
            Icon = Lucide.Geometry(icon),
            PreferredSide = DockSide.Left,
            PreferredSize = 270
        };

    private void ApplyTheme()
    {
        var theme = Model.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (Application.Current != null) Application.Current.RequestedThemeVariant = theme;
        RequestedThemeVariant = theme;
        ArcTheme.Apply(t => t.Appearance(Model.Dark ? ArcAppearance.Dark : ArcAppearance.Light)
            .Accent(ArcAccentPreset.Blue).Compact().MotionLevel(Model.ReduceMotion ? ArcMotionLevel.Reduced : ArcMotionLevel.Full));
    }

    private void ActivateDocument(DockPane? pane)
    {
        if (pane == null || pane == home || pane == serverCenter || pane == activityPane) { activeDocument = null; Model.ActiveSession = null; }
        else if (documents.TryGetValue(pane, out var session))
        {
            activeDocument = pane;
            Model.ActiveSession = session;
        }
        SetWindowTitle();
        QueueTitleLayout();
    }

    public MainViewModel OpenDevice(string key, ConnectionBookmark? bookmark = null, string? documentFolder = null, bool restoreClosed = false)
    {
        if (closing) throw new InvalidOperationException("工作台正在关闭。");
        var page = DeviceCatalog.Page(key);
        var vm = new MainViewModel(page, documentFolder);
        if (bookmark != null)
        {
            vm.Restore(bookmark);
            if (restoreClosed && !Model.Saved.Any(s => s.Id == bookmark.Id && s.Form == key)) vm.BookmarkId = null;
        }
        AttachDocument(vm, true);
        return vm;
    }

    private void OpenSignalDocument(SignalSnapshot snapshot)
    {
        if (closing) return;
        var vm = new MainViewModel(DeviceCatalog.Page("FourierFilter"))
        {
            DisplayName = "FFT · " + (string.IsNullOrWhiteSpace(snapshot.Tag.Name) ? snapshot.Tag.Address : snapshot.Tag.Name),
            ShowLog = false
        };
        vm.Signals!.LoadHistory(snapshot);
        AttachDocument(vm,true);
    }

    private void RenameSavedPane(MainViewModel session)
    {
        var pane = documents.FirstOrDefault(pair => pair.Value == session).Key;
        if (pane != null) AssignTitle(pane, session, session.DisplayName);
    }

    private string UniqueTitle(string title, DockPane? except = null)
    {
        string candidate = title;
        for (int suffix = 2; documents.Keys.Any(other => other != except && FullTitle(other) == candidate); suffix++)
            candidate = $"{title}  ·  {suffix}";
        return candidate;
    }

    private void ActivateSession(MainViewModel session)
    {
        var pane = documents.FirstOrDefault(pair => pair.Value == session).Key;
        if (pane != null) { Workbench.Activate(pane); ActivateDocument(pane); }
    }

    private void AttachServerDocument(MainViewModel session, bool activate)
    {
        if (closing) throw new InvalidOperationException("工作台正在关闭。");
        AttachDocument(session, activate, session.IsServerRunning || (!session.Page.IsServer && !session.CenterListener));
    }

    private void AttachDocument(MainViewModel vm, bool activate, bool showPort = false)
    {
        var page = vm.Page;
        var previous = Workbench.ActivePane;
        var group = activeDocument?.Group is { IsDocumentGroup: true } current ? current : home.Group;
        var view = new DeviceView
        {
            InitialPaneWidth = (group?.ActivePane?.Content as Control)?.Bounds.Width ?? 0,
            DataContext = vm
        };
        var title = showPort ? $"{(vm.CenterListener ? vm.DisplayName : vm.DeviceTitle)}  ·  {(vm.IsServerRunning ? vm.ServerPort : vm.Port)}" : vm.DisplayName;
        LogicalChildren.Add(view);
        var pane = new DockPane("session-" + Guid.NewGuid().ToString("N"), title, new DocumentSurface(view))
        {
            Icon = Lucide.Geometry(page.IsServer ? LucideIconKind.Server : vm.HasRobotData || vm.IsRobot ? LucideIconKind.Bot : LucideIconKind.Cpu),
            CanAutoHide = false,
            CanClose = true,
            CanMove = true,
            CanFloat = true
        };
        view.ZoomRequested += () =>
        {
            if (Model.LockLayout || pane.Group is not { IsDocumentGroup: true } currentGroup || pane.State != DockPaneState.Docked) return false;
            Workbench.Activate(pane);
            Workbench.ToggleMaximize(currentGroup);
            return true;
        };
        view.DemoRequested += () => OpenPage(page, null, true);
        view.SaveRequested += () => SaveDocument(pane, vm, false);
        view.OriginalRequested += () => LaunchClassic(page);
        vm.InspectSnapshot += OpenSignalDocument;
        vm.WriteAccepted += OnWriteAccepted;
        documents.Add(pane, vm);
        AssignTitle(pane, vm, title);
        view.SizeChanged += (_, _) => QueueTitleLayout();
        Model.Track(vm);
        ActivityMonitor?.Add(vm, () => FullTitle(pane));
        Workbench.Open(pane, group != null ? DockTarget.Into(group) : DockTarget.DocumentArea(DockPosition.Center));
        var selected = activate || previous == null ? pane : previous;
        if (Workbench.ActivePane != selected) Workbench.Activate(selected);
        if (activeDocument != selected) ActivateDocument(selected);
        Model.Remember(page);
        Model.Notify($"已打开 {FullTitle(pane)}  ·  {page.Group}");
    }
    private async void OpenPage(DeviceNode page, ConnectionBookmark? saved, bool simulate)
    {
        try
        {
            if (!page.IsNative) { LaunchClassic(page); return; }
            var prior = Model.ActiveSession;
            var vm = OpenDevice(page.Key, saved);
            if (simulate)
            {
                if (prior?.Page.Key == page.Key && vm.IsMpi) vm.MpiHandshake = prior.MpiHandshake;
                if (prior?.Page.Key == page.Key && vm.HasSeries) vm.PlcSeries = prior.PlcSeries;
                if (prior?.Page.Key == page.Key && prior.Terminal is { } debug && vm.Terminal != null)
                    vm.Terminal.Transport = debug.Transport;
                Model.Notify(vm.IsUtility ? "正在运行示例…" : "正在启动本机联调…");
                await vm.StartDemoAsync();
                if (!closing) Model.ShowDemoState(vm);
            }
        }
        catch (Exception ex) { Model.Notify(ex.GetBaseException().Message, true); }
    }

    private void LaunchClassic(DeviceNode page)
    {
        if (!page.HasClassicPage)
        {
            Model.Notify("此版本的 FANUC 0i 服务端由工作台直接打开。");
            if (Model.ActiveSession?.Page != page) Model.OpenCommand.Execute(page.Key);
            return;
        }
        if (!Model.HasClassic)
        {
            Model.Notify("未安装经典窗口组件。请用完整的 HSL 示例依赖生成桌面应用。", true);
            return;
        }
        try
        {
            // The executable is fixed and only IDs from the compiled catalog can reach it.
            var start = new ProcessStartInfo(Model.ClassicPath)
            {
                WorkingDirectory = Path.GetDirectoryName(Model.ClassicPath)!,
                UseShellExecute = false,
                ArgumentList = { "--page", DeviceCatalog.Page(page.Key).Key }
            };
            using var process = Process.Start(start);
            if (process == null) throw new InvalidOperationException("无法启动经典窗口。");
            Model.Remember(page);
            Model.Notify($"正在经典窗口打开 {page.Label}");
        }
        catch (Exception ex) { Model.Notify(ex.Message, true); }
    }

    private async void SaveDocument(DockPane pane, MainViewModel session, bool copy)
    {
        try
        {
            if (session.SheetOpen) { Model.Notify("请先核对并应用点表草稿，或取消编辑。"); return; }
            if (session.IsUtility) { Model.Notify("本地工具不保存连接。可以在工具页复制结果。"); return; }
            var name = session.DisplayName;
            if (copy || session.BookmarkId == null)
            {
                name = await StudioDialog.Prompt(this, "保存连接", "保存连接、点表和曲线。用英文冒号分组，例如 车间一:一号线:主控。", "保存", name);
                if (name == null || !documents.ContainsKey(pane)) return;
            }
            Model.Save(session, name, copy);
            AssignTitle(pane, session, session.DisplayName);
        }
        catch (Exception ex) { Model.Notify("保存失败 · " + ex.Message, true); }
    }

    private async void PaneClosed(object? sender, DockPaneEventArgs e)
    {
        if (e.Pane != null && e.Pane == activityPane) { await ReleaseActivityAsync(e.Pane); return; }
        if (e.Pane != null && e.Pane == serverCenter)
        {
            serverCenter.Content = null;
            serverCenter = null;
            ActivateDocument(Workbench.ActivePane);
            return;
        }
        if (e.Pane == null || !documents.Remove(e.Pane, out var vm)) return;
        RememberClosed(vm);
        titles.Remove(e.Pane);
        QueueTitleLayout();
        vm.InspectSnapshot -= OpenSignalDocument;
        vm.WriteAccepted -= OnWriteAccepted;
        ActivityMonitor?.Remove(vm);
        Model.Release(vm);
        if (activeDocument == e.Pane) ActivateDocument(Workbench.ActivePane);
        var task = vm.CloseAsync();
        pendingClosures.Add(task);
        try { await task; }
        catch (Exception ex) { Model.Notify(ex.Message, true); }
        finally
        {
            pendingClosures.Remove(task);
            if (e.Pane.Content is DocumentSurface surface)
            {
                surface.Disconnect();
                LogicalChildren.Remove(surface.View);
                surface.View.DataContext = null;
            }
            e.Pane.Content = null;
        }
    }
    // Arc's layout lock also disables Close. The File menu and Ctrl+W should still
    // release a document while preserving the user's layout preference.
    private void CloseDocument(DockPane pane)
    {
        bool locked = Workbench.IsLocked;
        try
        {
            if (locked) Workbench.SetCurrentValue(DockLayout.IsLockedProperty, false);
            if (!Workbench.Close(pane)) Model.Notify("无法关闭此文档。", true);
        }
        finally { if (locked) Workbench.SetCurrentValue(DockLayout.IsLockedProperty, true); }
    }
    public async Task CloseDocumentsAsync()
    {
        if (activityPane != null) CloseDocument(activityPane);
        if (serverCenter != null) CloseDocument(serverCenter);
        foreach (var pane in documents.Keys.ToArray()) CloseDocument(pane);
        await Task.WhenAll(pendingClosures.ToArray());
    }

    private async void ClosingWindow(object? sender, WindowClosingEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (closing || AskBeforeClosing(e)) return;
        RememberWindow();
        closing = true;
        IsEnabled = false;
        try
        {
            await Model.Servers.ShutdownAsync();
            Model.Layout = Workbench.SaveLayout();
            Model.Persist();
            await CloseDocumentsAsync();
        }
        catch (Exception ex) { Model.Notify(ex.Message, true); }
        finally
        {
            foreach (var vm in documents.Values.ToArray())
            {
                try { await vm.CloseAsync(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
            Model.Servers.AddDocument -= AttachServerDocument;
            Model.Servers.ShowDocument -= ActivateSession;
            Model.OpenRequested -= OpenPage;
            Model.SavedSessionRequested -= ActivateSession;
            Model.SavedNameChanged -= RenameSavedPane;
            Model.ThemeRequested -= ApplyTheme;
            canClose = true;
            Dispatcher.UIThread.Post(Close);
        }
    }
    private void Search(string query)
    {
        Model.ClearFilterCommand.Execute(null);
        Model.Query = query;
        Workbench.Activate(devicePane);
        explorer.FocusSearch();
    }
    private sealed record ShortcutItem(string Id, string Label, string Group, string Detail, string Keys, string Hint, Action Run);
    private List<ShortcutItem> quickItems = [];

    // Rebuild this list only when requested. A result can point to an open document, a saved profile or an entry in the original catalog.
    private void QuickOpenClicked(object? sender, RoutedEventArgs e)
    {
        if (QuickOpen.IsOpen) { QuickOpen.Close(); return; }
        quickItems.Clear();
        void Add(string id, string label, string group, string detail, Action run, string hint = "", string keys = "") =>
            quickItems.Add(new(id, label, group, detail, NormalizeQuery($"{label} {detail} {keys}"), hint, run));
        Add("find", "查找设备", "工作台", "在左侧设备列表中筛选", () => Search(""), "Ctrl K");
        Add("favorites", "常用设备", "工作台", "查看星标协议", () => { Search(""); Model.OnlyFavorites = true; }, keys: "收藏");
        Add("monitor", "活动文档", "工作台", "定位连接、服务端、采集和异常", () => OpenActivity(), "F7", "通信监视 文档列表");
        if (recentClosed.Count > 0) Add("restore", "重新打开上次关闭的设备", "窗口", "恢复参数，保持断开", () => ReopenClosed(this,e), "Ctrl Shift T");
        if (Model.ActiveSession is { IsUtility:false }) Add("copy-active", "复制当前连接", "窗口", "在独立文档中打开，不自动连接", () => CopyActive(this,e), "Ctrl Shift D");
        Add("journal", "报文日志", "工作台", "查看各页收发报文及运行事件", () => OpenActivity(1), "Ctrl L", "通信日志 TX RX");
        Add("servers", "虚拟服务器", "工作台", "管理本机服务、端口与配套客户端", OpenServerCenter, "F6", "模拟器");
        Add("start", "启动本机联调", "工作台", "在新文档中启动模拟器并回读", () => DemoClicked(this, e), "F5");
        Add("home", "起始页", "工作台", "查看常用设备和打开记录", () => HomeClicked(this, e), "Ctrl Home");
        Add("options", "工作台设置", "工作台", "窗口、时间、Bool 显示和读写行为", OpenSettings, "Ctrl ,", "置顶 失败继续 毫秒 记住窗口 退出");
        Add("theme", Model.ThemeHint, "工作台", "更改工作台外观", () => Model.ToggleThemeCommand.Execute(null));
        Add("saved", "保存列表", "工作台", "管理已保存的连接", () => Workbench.Activate(bookmarkPane));
        Add("hsl-start", "HSL 起始页", "视图", "设备图谱和版本记录", () => SelectHome(true), "", "经典布局");
        Add("quick-start", "联调工作台", "视图", "常用设备与最近打开", () => SelectHome(false));
        Add("classic-tree", Model.ClassicTree ? "使用宽松设备栏" : "使用经典设备栏", "视图", "切换设备行高和搜索栏位置",
            () => Model.ClassicTree = !Model.ClassicTree, keys: "紧凑 经典设备栏 宽松 底部搜索");
        Add("map", "设备图谱", "帮助", "按品牌筛选 PLC 和机器人", () => MapClicked(this, e));
        Add("keys", "快捷键", "帮助", "查找工作台快捷键", () => KeysClicked(this, e), "Ctrl Shift K");
        Add("about", "版本与更新", "帮助", "查看 HSL 更新说明", () => InfoClicked(this, e), "F1");
        foreach (var (pane, vm) in documents)
            Add("tab-" + pane.Id, FullTitle(pane), "已打开", vm.MonitorEndpoint + " · " + (vm.IsMonitoring || vm.IsPolling ? "采集中" : vm.IsConnected ? "已连接" : vm.IsServerRunning ? "服务中" : "空闲"), () => ActivateSession(vm), keys: vm.Page.Group);
        foreach (var item in Model.Saved)
            Add("saved-" + item.Id, item.Name, "已保存", DeviceCatalog.Page(item.Form).Label, () => Model.OpenBookmark(item));
        foreach (var page in DeviceCatalog.Pages.Values.OrderByDescending(page => Model.IsFavorite(page.Key)))
            Add(page.Key, page.Label, Model.IsFavorite(page.Key) ? "常用设备" : page.Group, page.IsNative ? "原生页面" : "经典窗口",
                () => Model.OpenNode(page), keys: page.Key + " " + page.Group);
        QuickOpen.Query = "";
        FilterQuickItems();
        QuickOpen.Open();
    }

    private static string NormalizeQuery(string input) =>
        DeviceCatalog.NormalizeQuery(input);
    private void FilterQuickItems()
    {
        var query = NormalizeQuery(QuickOpen.Query ?? "");
        var results = quickItems.Where(item => item.Keys.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (query.Length > 0)
            results = results.OrderByDescending(item => NormalizeQuery(item.Label).Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => NormalizeQuery(item.Label).StartsWith(query, StringComparison.OrdinalIgnoreCase));
        QuickOpen.ItemsSource = results.Take(query.Length > 0 ? quickItems.Count : 32).Select(item => new CommandPaletteItem
        {
            Id = item.Id,
            Label = item.Label,
            Description = item.Detail,
            Group = item.Group,
            Shortcut = item.Hint,
            Tag = item,
            Icon = DeviceCatalog.Pages.TryGetValue(item.Id, out var device) ?
                new Image { Source = device.Icon, Width = 17, Height = 17 } :
                new LucideIcon
                {
                    Size = 16,
                    Kind = item.Id switch
                    {
                        "find" => LucideIconKind.Search,
                        "start" => LucideIconKind.Play,
                        "servers" => LucideIconKind.Server,
                        "home" => LucideIconKind.House,
                        "theme" => Model.Dark ? LucideIconKind.Sun : LucideIconKind.Moon,
                        _ when item.Id.StartsWith("tab-") => LucideIconKind.PanelsTopLeft,
                        _ => LucideIconKind.Bookmark
                    }
                }
        }).ToList();
    }
    private void QuickSelected(object? sender, CommandPaletteItemSelectedEventArgs args)
    {
        if (args.Item.Tag is not ShortcutItem selection) return;
        QuickOpen.Close();
        Dispatcher.UIThread.Post(() =>
        {
            if (!closing) selection.Run();
        });
    }
    private void KeyShortcut(object? sender, KeyEventArgs e)
    {
        if (QuickOpen.IsOpen || OptionsDrawer.IsOpen || QuitDialog.IsOpen) return;
        if (Model.ActiveSession?.Inspection is { } info && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            info.BackCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (Model.ActiveSession?.SheetOpen == true && e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) return;
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.OemComma: OpenSettings(); break;
                case Key.M: ToggleGroup(sender, e); break;
                case Key.L: OpenActivity(1); break;
                case Key.Tab: CycleDocument(1); break;
                case Key.P: QuickOpenClicked(sender, e); break;
                case Key.K: case Key.F: FindDevice(sender, e); break;
                case Key.B: BookmarksClicked(sender, e); break;
                case Key.S: SaveClicked(sender, e); break;
                case Key.W: CloseClicked(sender, e); break;
                case Key.Home: HomeClicked(sender, e); break;
                default: return;
            }
        }
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.T) ReopenClosed(sender, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.D) CopyActive(sender, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.S) SaveCopyClicked(sender, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.K) KeysClicked(sender, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Tab) CycleDocument(-1);
        else if (e.Key == Key.F7 && e.KeyModifiers == KeyModifiers.None) OpenActivity();
        else if (e.Key == Key.F1) InfoClicked(sender, e);
        else if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.None && Model.ActiveSession is { CanExpandPlot: true } plot)
            plot.TogglePlotCommand.Execute(null);
        else if (e.Key == Key.F6 && e.KeyModifiers == KeyModifiers.None) OpenServerCenter();
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None) DemoClicked(sender, e);
        else return;
        e.Handled = true;
    }
    private void SaveClicked(object? sender, RoutedEventArgs e) => SaveActive(false);
    private void SaveCopyClicked(object? sender, RoutedEventArgs e) => SaveActive(true);
    private void SaveActive(bool copy)
    {
        if (activeDocument != null && Model.ActiveSession is { } vm) SaveDocument(activeDocument, vm, copy);
        else { Workbench.Activate(bookmarkPane); Model.Notify("打开一个设备文档后即可保存连接。"); }
    }
    private void OriginalClicked(object? sender, RoutedEventArgs e)
    {
        if (Model.ActiveSession is { } vm) LaunchClassic(vm.Page);
        else if (Model.Selection is { IsGroup: false } page) LaunchClassic(page);
        else Model.Notify("请先选中一个设备。");
    }
    private void FindDevice(object? sender, RoutedEventArgs e) => Search("");
    private void ExplorerClicked(object? sender, RoutedEventArgs e) => Workbench.Activate(devicePane);
    private void BookmarksClicked(object? sender, RoutedEventArgs e)
    {
        Workbench.Activate(bookmarkPane);
        Dispatcher.UIThread.Post(() => (bookmarkPane.Content as BookmarksView)?.FocusSearch(), DispatcherPriority.Loaded);
    }
    private void SelectHome(bool reference) { Workbench.Activate(home); launchpad.SetLayout(reference); }
    private void ReferenceClicked(object? sender, RoutedEventArgs e) => SelectHome(true);
    private void ModernClicked(object? sender, RoutedEventArgs e) => SelectHome(false);
    private void HomeClicked(object? sender, RoutedEventArgs e) { Workbench.Activate(home); launchpad.Navigate(0); Model.Notify("就绪"); }
    private void MapClicked(object? sender, RoutedEventArgs e) { Workbench.Activate(home); launchpad.Navigate(1); }
    private void InfoClicked(object? sender, RoutedEventArgs e) { Workbench.Activate(home); launchpad.Navigate(2); }
    private void DemoClicked(object? sender, RoutedEventArgs e)
    {
        var page = Model.ActiveSession?.Page ?? Model.Selection;
        if (page is null || page.IsGroup) page = DeviceCatalog.Page("FormModbus");
        if (!page.IsNative || (page.Key == "FormCncFanuc" && !FanucCncService.Available))
        {
            Model.Notify("此设备没有内置联调示例，请在设备列表中筛选支持的原生设备。");
            return;
        }
        Model.SimulateCommand.Execute(page.Key);
    }
    private void ServerCenterClicked(object? sender, RoutedEventArgs e) => OpenServerCenter();
    public void OpenServerCenter()
    {
        if (closing) return;
        if (serverCenter == null)
        {
            var center = new ServerCenterView { DataContext = Model.Servers };
            serverCenter = new DockPane("server-center", "虚拟服务器", center)
            {
                Icon = Lucide.Geometry(LucideIconKind.Server),
                CanAutoHide = false,
                CanMove = true,
                CanFloat = true,
                CanClose = true
            };
            var group = activeDocument?.Group is { IsDocumentGroup: true } current ? current : home.Group;
            Workbench.Open(serverCenter, group != null ? DockTarget.Into(group) : DockTarget.DocumentArea(DockPosition.Center));
        }
        Workbench.Activate(serverCenter);
        ActivateDocument(serverCenter);
        if (serverCenter.Content is ServerCenterView view) view.Reveal();
        Model.Notify("虚拟服务器");
    }
    private void CloseClicked(object? sender, RoutedEventArgs e)
    {
        if (activeDocument != null) CloseDocument(activeDocument);
        else if (activityPane != null && Workbench.ActivePane == activityPane) CloseDocument(activityPane);
        else if (serverCenter != null && Workbench.ActivePane == serverCenter) CloseDocument(serverCenter);
    }
    private async void CloseAllClicked(object? sender, RoutedEventArgs e)
    {
        try { await CloseDocumentsAsync(); }
        catch (Exception ex) { Model.Notify(ex.Message, true); }
    }
    private void ExitClicked(object? sender, RoutedEventArgs e) => Close();
    private void ResetLayout(object? sender, RoutedEventArgs e)
    {
        var active = Workbench.ActivePane == activityPane ? activityPane : Workbench.ActivePane == serverCenter ? serverCenter : activeDocument;
        Model.LockLayout = false;
        Workbench.LoadLayout(initialLayout);
        Workbench.Activate(active ?? home);
        ActivateDocument(Workbench.ActivePane);
        Model.Layout = null;
        Model.Persist();
        Model.Notify("已恢复默认布局");
    }
    private void KeysClicked(object? sender, RoutedEventArgs e)
    {
        Workbench.Activate(home);
        launchpad.Navigate(3);
        Model.Notify("工作台快捷键");
    }
    private void AboutClicked(object? sender, RoutedEventArgs e)
    {
        InfoClicked(sender, e);
        Model.Notify($"XBR Communication Studio    ·    {Model.Version}    ·    {Model.Coverage}");
    }
}
