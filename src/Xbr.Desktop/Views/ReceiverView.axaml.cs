using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TKCode.Arc;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ReceiverView : UserControl
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly ChartSeries weight = new() { Key = "weight", Name = "重量", HasArea = true };
    private double[]? last;

    public ReceiverView()
    {
        InitializeComponent();
        WeightChart.XAxisFormatter = value => value is DateTime time
            ? time.ToString(DataContext is MainViewModel { ScaleTimes: { Length: > 1 } times } && (times[^1] - times[0]).TotalSeconds > 10 ? "HH:mm:ss" : "ss.fff")
            : value?.ToString() ?? "";
        WeightChart.XLabelFormatter = value => value is DateTime time ? time.ToString("HH:mm:ss.fff") : value?.ToString() ?? "";
        WeightChart.Series.Add(weight);
        refresh.Tick += (_, _) => RenderInput();
        AttachedToVisualTree += (_, _) => { refresh.Start(); RenderInput(); };
        DetachedFromVisualTree += (_, _) => refresh.Stop();
    }

    private void RenderInput()
    {
        if (!IsEffectivelyVisible || DataContext is not MainViewModel vm) return;
        vm.RefreshInput();
        if (vm.IsScale && !ReferenceEquals(last, vm.ScaleWeights))
        {
            last = vm.ScaleWeights;
            weight.Values = last;
        }
    }

    private async void CopyLatest(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (vm.InputCounter == "0") { vm.LastAction = "暂无接收记录。"; return; }
        try { await clipboard.SetTextAsync(vm.InputDisplay); vm.LastAction = "已复制最新值。"; }
        catch (Exception ex) { vm.HasError = true; vm.LastAction = ex.Message; }
    }
}
