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

public partial class RegisterView : UserControl
{
    private MainViewModel? boundViewModel;
    private LineChart? curveChart;

    public RegisterView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel(DataContext as MainViewModel);
    }

    private void FollowReplies(object? sender, Avalonia.Controls.TextChangedEventArgs args)
    {
        if (sender is not TextBox box || box.IsFocused || boundViewModel?.ShowReplyHistory != true) return;
        box.CaretIndex = box.Text?.Length ?? 0;
    }

    private async void CopyPoints(object? sender, RoutedEventArgs args)
    {
        if (boundViewModel is not { } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var csv = vm.PointClipboardFormat == 1;
        try
        {
            await clipboard.SetTextAsync(vm.TableClipboardText(csv));
            vm.PointsCopied(csv);
        }
        catch (Exception ex) { vm.ReportSheetError(ex); }
    }
    private async void PastePoints(object? sender, RoutedEventArgs args)
    {
        if (boundViewModel is not { CanEditTable: true } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var csv = vm.PointClipboardFormat == 1;
        try
        {
            string? content = await clipboard.TryGetTextAsync();
            if (vm == boundViewModel && vm.CanEditTable) vm.AppendPoints(content ?? "", csv);
        }
        catch (Exception ex) { vm.ReportSheetError(ex); }
    }
    private void AnalyzeTagClick(object? sender, RoutedEventArgs e)
    {
        if (boundViewModel is { } vm && sender is Control { DataContext: TagRow row })
            vm.AnalyzeCurve(row);
    }

    private void EditCurve(object? sender, RoutedEventArgs e)
    {
        if (boundViewModel is { } vm && sender is Control { DataContext: TagRow row })
            vm.EditingCurve = row;
    }

    private void CloseCurveEditor(object? sender, RoutedEventArgs e)
    {
        if (boundViewModel is { } vm) vm.EditingCurve = null;
    }

    private void ResetCurveWindow(object? sender, RoutedEventArgs e)
    {
        if (boundViewModel is { } vm) vm.CurveWindowMinutes = "0";
    }

    private void SizeCurve(object? sender, SizeChangedEventArgs e)
    {
        if (sender is LineChart chart && e.NewSize.Height > 0)
            chart.PlotHeight = Math.Max(60, e.NewSize.Height - 96);
    }

    private void CurveReady(object? sender, RoutedEventArgs e)
    {
        curveChart = (LineChart)sender!;
        curveChart.XAxisFormatter = value => value is DateTime time
            ? time.ToString(boundViewModel?.CurveCategories is { Count: > 1 } times && (times[^1] - times[0]).TotalSeconds >= 12 ? "HH:mm:ss" : "HH:mm:ss.f")
            : value?.ToString() ?? "";
        curveChart.XLabelFormatter = value => value is DateTime time ? time.ToString("HH:mm:ss.fff") : value?.ToString() ?? "";
        ApplyCurveStyle();
        SyncCurveSeries();
    }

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
            source.FindAncestorOfType<Avalonia.Controls.DataGridRow>()?.DataContext is not HslCommunicationDemo.DemoControl.DeviceAddressExample row ||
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
        if (boundViewModel is null || curveChart is null) return;
        UpdateSeries(curveChart, boundViewModel);
    }
    internal static void UpdateSeries(LineChart curveChart, MainViewModel boundViewModel)
    {
        var desired = boundViewModel.CurveSeries;
        if (curveChart.Series.Count == desired.Count &&
           Enumerable.Range(0, desired.Count).All(index => ReferenceEquals(curveChart.Series[index], desired[index]))) return;
        curveChart.Series.Clear();
        foreach (var series in desired) curveChart.Series.Add(series);
    }
    private void ApplyCurveStyle()
    {
        if (boundViewModel is null || curveChart is null) return;
        UpdateStyle(curveChart, boundViewModel);
    }
    internal static void UpdateStyle(LineChart curveChart, MainViewModel boundViewModel)
    {
        curveChart.Curve = boundViewModel.CurveSmooth ? ChartCurve.Smooth : ChartCurve.Linear;
        var property = typeof(ChartBase).GetField("StrokeWidthProperty", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as Avalonia.StyledProperty<double>;
        if (property is not null) curveChart.SetValue(property, Math.Clamp(boundViewModel.CurveStrokeWidth, 1, 8));
    }
    private async void ChangeWaterStation(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (boundViewModel is not { IsCjt: true, CanOperate: true } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var target = vm.CjtNextStation;
        if (string.IsNullOrWhiteSpace(target)) { vm.LastAction = "请填写新表地址。"; return; }
        if (await StudioDialog.Confirm(owner, "写入表地址", $"将当前表地址 {vm.Station} 修改为 {target} 并回读确认。", "写入并回读") &&
            vm == boundViewModel && vm.CanOperate && target == vm.CjtNextStation)
            await vm.CjtActionCommand.ExecuteAsync("assign");
    }

    private async void ValueDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (boundViewModel is not { } session || sender is not Border { DataContext: TagRow row } ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        e.Handled = true;
        if (!session.HasValueWrite)
        {
            session.Address = row.Address;
            session.SelectedTab = 0;
            session.LastAction = "已填入读取地址，尚未发送。";
            return;
        }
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
