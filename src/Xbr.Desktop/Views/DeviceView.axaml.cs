using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class DeviceView : UserControl
{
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
            if (e.NewSize.Height > 0 && !logSizeChosen && boundViewModel != null)
                boundViewModel.ShowLog = e.NewSize.Height >= 665;
        };
        DataContextChanged += (_, _) => AttachViewModel(DataContext as MainViewModel);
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
    private void FitDocument()
    {
        var available = Math.Max(654, BodyScroll.Bounds.Width - 32);
        PageBody.Width = boundViewModel is { FixedPanel: true, ExpandCurve: false } ? Math.Min(960, available) : available;
    }

    private void PageOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.FixedPanel) or nameof(MainViewModel.ExpandCurve)) FitDocument();
    }
    private void AttachViewModel(MainViewModel? viewModel)
    {
        if (ReferenceEquals(boundViewModel, viewModel)) return;
        if (boundViewModel != null) boundViewModel.PropertyChanged -= PageOptionChanged;
        boundViewModel = viewModel;
        if (viewModel != null) viewModel.PropertyChanged += PageOptionChanged;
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
            { Field: { } field } => new FieldView { DataContext=field },
            { IsReader: true } => new ReaderView(),
            { IsIec: true } => new Iec104View(),
            { IsMessaging: true } => new MessagingView(),
            { IsCnc: true } => new CncView(),
            { IsRobot: true } => new RobotView(),
            _ => new RegisterView()
        };
    }
}
