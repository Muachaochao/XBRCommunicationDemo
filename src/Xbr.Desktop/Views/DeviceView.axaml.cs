using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class DeviceView : UserControl
{
    public event Func<bool>? ZoomRequested;
    private bool keepFullPage;
    public event Action? DemoRequested;
    private void RunLocalDemo(object? sender, RoutedEventArgs e) => DemoRequested?.Invoke();
    public event Action? SaveRequested;
    public event Action? OriginalRequested;
    private MainViewModel? boundViewModel;
    public DeviceView()
    {
        InitializeComponent();
        // Constrain the page to the dock viewport. Wide grids scroll inside their own bounds.
        BodyScroll.SizeChanged += (_, e) =>
        {
            if (boundViewModel is { } vm) vm.PlotViewport = e.NewSize.Height;
            FitDocument();
            Classes.Set("compact", e.NewSize.Width < 870);
            Classes.Set("short", e.NewSize.Height < 615);
            HeaderTitle.MaxWidth = e.NewSize.Width < 870 ? 218 : 258;
        };
        SizeChanged += (_, e) =>
        {
            UpdateTile();
            if (e.NewSize.Height > 0 && !logSizeChosen && boundViewModel != null)
                boundViewModel.ShowLog = e.NewSize.Height >= 665;
        };
        DataContextChanged += (_, _) => AttachViewModel(DataContext as MainViewModel);
        Loaded += (_, _) => AttachPlot();
        Unloaded += (_, _) => boundViewModel?.TrackCurveView(IsChartVisible, false);
    }

    private bool logSizeChosen;
    private void LogSizeChosen(object? sender, RoutedEventArgs args) => logSizeChosen = true;
    private async void CopyLog(object? sender, RoutedEventArgs args)
    {
        if (boundViewModel is not { } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (vm.Logs.Count == 0) { vm.LastAction = "当前页暂无日志。"; return; }
        try
        {
            var lines = vm.Logs.Reverse().ToArray();
            await clipboard.SetTextAsync(string.Join(Environment.NewLine, lines));
            vm.LastAction = $"已复制 {lines.Length} 条运行日志。";
        }
        catch (Exception ex) { vm.HasError = true; vm.LastAction = ex.Message; }
    }
    private void SaveDevice(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke();
    private void OpenOriginal(object? sender, RoutedEventArgs e) => OriginalRequested?.Invoke();
    internal double InitialPaneWidth { get; init; }

    private void FitDocument()
    {
        // Reuse the visible tab's width until our first arrange. This avoids
        // measuring a full-width register table at its minimum first.
        double width = BodyScroll.Bounds.Width > 0 ? BodyScroll.Bounds.Width : InitialPaneWidth;
        var available = Math.Max(654, width - 32);
        PageBody.Width = boundViewModel is { FixedPanel: true, ExpandCurve: false } ? Math.Min(960, available) : available;
    }

    private void UpdateTile()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        bool narrow = Bounds.Width < 688 || Bounds.Height < 432;
        if (!narrow) keepFullPage = false;
        bool enabled = narrow && !keepFullPage &&
            boundViewModel is { SelectedTab: 3, ShowRegisterTabs: true, TableOverlay: false, ExpandCurve: false, WritingPeriodically: false };
        if (TileHost.IsVisible == enabled) return;
        if (enabled)
        {
            ReturnToPair.IsVisible = false;
            var tile = new TrendTile { DataContext = boundViewModel };
            tile.Zoom += ShowWholePage;
            TileHost.Child = tile;
        }
        else if (TileHost.Child is TrendTile prior)
        {
            prior.Zoom -= ShowWholePage;
            prior.DataContext = null;
            TileHost.Child = null;
        }
        DocumentContent.IsVisible = !enabled;
        TileHost.IsVisible = enabled;
    }
    private void ShowWholePage()
    {
        if (ZoomRequested?.Invoke() != true)
        {
            keepFullPage = true;
            UpdateTile();
        }
        ReturnToPair.IsVisible = true;
    }
    private void ReturnToTiles(object? sender, RoutedEventArgs e)
    {
        if (keepFullPage)
        {
            keepFullPage = false;
            UpdateTile();
        }
        else if (ZoomRequested?.Invoke() != true) return;
        ReturnToPair.IsVisible = false;
    }
    private void PageOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.SelectedTab) or nameof(MainViewModel.ExpandCurve) or nameof(MainViewModel.TableOverlay) or nameof(MainViewModel.WritingPeriodically)) UpdateTile();
        if (args.PropertyName is nameof(MainViewModel.FixedPanel) or nameof(MainViewModel.ExpandCurve)) FitDocument();
    }
    private bool IsChartVisible() => IsLoaded && IsEffectivelyVisible && boundViewModel is
        { SelectedTab: 3, ShowRegisterTabs: true, TableOverlay: false };

    private void AttachPlot()
    {
        if (boundViewModel is not { ShowRegisterTabs: true } vm || !IsLoaded) return;
        vm.TrackCurveView(IsChartVisible, true);
        if (IsChartVisible()) vm.EnsureProjection();
    }

    private void AttachViewModel(MainViewModel? viewModel)
    {
        if (ReferenceEquals(boundViewModel, viewModel)) return;
        if (boundViewModel != null)
        {
            boundViewModel.TrackCurveView(IsChartVisible, false);
            boundViewModel.PropertyChanged -= PageOptionChanged;
        }
        boundViewModel = viewModel;
        if (viewModel != null) viewModel.PropertyChanged += PageOptionChanged;
        AttachPlot();
        UpdateTile();
        FitDocument();
        if (boundViewModel != null) boundViewModel.PlotViewport = BodyScroll.Bounds.Height;
        ProtocolHost.Child = viewModel switch
        {
            null => null,
            { Terminal: { } terminal } => new TerminalView { DataContext = terminal },
            { LogTool: { } logs } => new LogWorkshopView { DataContext = logs },
            { Signals: { } signals } => new SignalsView { DataContext = signals },
            { Utility: { } utility } => new UtilityView { DataContext = utility },
            { Web: { } web } => new HttpView { DataContext = web },
            { Secs: { } secs } => new SecsView { DataContext = secs },
            { Tightening: { } open } => new OpenProtocolView { DataContext = open },
            { IsReceiver: true } => new ReceiverView(),
            { Field: { } field } => new FieldView { DataContext = field },
            { IsReader: true } => new ReaderView(),
            { Redis: { } redis } => new RedisView { DataContext = redis },
            { Knx: { } knx } => new KnxView { DataContext = knx },
            { IsIec: true } => new Iec104View(),
            { IsMessaging: true } => new MessagingView(),
            { IsCnc: true } => new CncView(),
            { IsRobot: true } => new RobotView(),
            _ => new RegisterView()
        };
    }
}
