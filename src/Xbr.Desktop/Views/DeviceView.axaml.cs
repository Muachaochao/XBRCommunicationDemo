using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Layout;
using System.ComponentModel;
using System.Reflection;
using TKCode.Arc;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;
namespace Xbr.Desktop.Views;

public partial class DeviceView : UserControl
{
    public event Action? DemoRequested;
    private void RunLocalDemo(object? sender, RoutedEventArgs e) => DemoRequested?.Invoke();
    public event Action? SaveRequested;
    public event Action? OriginalRequested;
    private MainViewModel? boundViewModel;
    private readonly LineChart curveChart;
    public DeviceView()
    {
        InitializeComponent();
        curveChart = this.FindControl<LineChart>("CurveChart") ?? throw new InvalidOperationException("CurveChart was not loaded.");
        // Constrain the page to the dock viewport. Wide grids scroll inside their own bounds.
        BodyScroll.SizeChanged += (_, e) =>
        {
            PageBody.Width = Math.Max(654, e.NewSize.Width - 32);
            Classes.Set("compact", e.NewSize.Width < 870);
            HeaderTitle.MaxWidth = e.NewSize.Width < 870 ? 218 : 258;
        };
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Height > 0 && !logSizeChosen && boundViewModel != null)
                boundViewModel.ShowLog = e.NewSize.Height >= 665;
        };
        curveChart.XAxisFormatter = value => value is DateTime time
            ? time.ToString(boundViewModel?.CurveCategories is { Count: > 1 } times && (times[^1] - times[0]).TotalSeconds >= 12 ? "HH:mm:ss" : "HH:mm:ss.f")
            : value?.ToString() ?? "";
        curveChart.XLabelFormatter = value => value is DateTime time ? time.ToString("HH:mm:ss.fff") : value?.ToString() ?? "";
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
    private async void CopyExample(object? sender, RoutedEventArgs args)
    {
        if (boundViewModel is not { SelectedExample: { IsHeader: false } item } vm ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetTextAsync(item.Address);
            vm.LastAction = "已复制 " + item.Address;
        }
        catch (Exception ex) { vm.LastAction = ex.Message; }
    }
    private void ExampleDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is not Avalonia.Visual source ||
            source.FindAncestorOfType<DataGridRow>()?.DataContext is not HslCommunicationDemo.DemoControl.DeviceAddressExample row ||
            boundViewModel is not { } vm) return;
        args.Handled = true;
        vm.SelectedExample = row;
        vm.UseExampleCommand.Execute(null);
    }
    private void AttachViewModel(MainViewModel? viewModel)
    {
        if (boundViewModel is not null) boundViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        boundViewModel = viewModel;
        if (boundViewModel is not null) boundViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ApplyCurveStyle();
        SyncCurveSeries();
    }
    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurveSeries)) SyncCurveSeries();
        if (e.PropertyName is nameof(MainViewModel.CurveSmooth) or nameof(MainViewModel.CurveStrokeWidth)) ApplyCurveStyle();
    }
    private void SyncCurveSeries()
    {
        if (boundViewModel is null) return;
        var desired = boundViewModel.CurveSeries;
        if (curveChart.Series.Count == desired.Count &&
           Enumerable.Range(0, desired.Count).All(index => ReferenceEquals(curveChart.Series[index], desired[index]))) return;
        curveChart.Series.Clear();
        foreach (var series in desired) curveChart.Series.Add(series);
    }
    private void ApplyCurveStyle()
    {
        if (boundViewModel is null) return;
        curveChart.Curve = boundViewModel.CurveSmooth ? ChartCurve.Smooth : ChartCurve.Linear;
        var property = typeof(ChartBase).GetField("StrokeWidthProperty", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as Avalonia.StyledProperty<double>;
        if (property is not null) curveChart.SetValue(property, Math.Clamp(boundViewModel.CurveStrokeWidth, 1, 8));
    }
    private async void ValueDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (boundViewModel is not { } session || sender is not Border { DataContext: TagRow row } ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        e.Handled = true;
        if (!session.CanOperate)
        {
            session.LastAction = session.IsConnected ? "请暂停采集后再写入。" : "请先连接设备。";
            return;
        }
        var input = new TextBox { Text = row.Value, PlaceholderText = "输入新值，数组用逗号分隔" };
        var resultText = new TextBlock { Text = row.Error, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var dialog = new Window { Title = $"写入 {CurveName(row)}", Width = 480, Height = 220, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = new Avalonia.Controls.Button { Content = "写入", IsDefault = true };
        var cancel = new Avalonia.Controls.Button { Content = "取消", IsCancel = true };
        ok.Click += (_, _) => dialog.Close(input.Text ?? "");
        cancel.Click += (_, _) => dialog.Close(null);
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 12,
            Children ={
                new TextBlock{Text=$"{row.Address} · {row.DataTypeCode} · {row.Unit}"},
                input,
                resultText,
                new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=8,Children={cancel,ok}}
            }
        };
        var value = await dialog.ShowDialog<string?>(owner);
        if (value is not null && session.CanOperate) await session.WriteTagValueAsync(row, value);
    }
    private static string CurveName(TagRow row) => string.IsNullOrWhiteSpace(row.Name) ? row.Address : row.Name;
}
