using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TKCode.Arc;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

/// Reuse the native Arc chart and series while a PID run is in progress.
public sealed class WavePlot : Decorator
{
    public static readonly StyledProperty<SignalPlot?> PlotProperty =
        AvaloniaProperty.Register<WavePlot, SignalPlot?>(nameof(Plot));

    public SignalPlot? Plot { get => GetValue(PlotProperty); set => SetValue(PlotProperty, value); }

    private readonly LineChart chart = new()
    {
        MinHeight = 120,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        Curve = ChartCurve.Linear,
        ShowLegend = false,
        ShowGrid = true,
        EmptyLabel = "暂无数据",
        ValueFormat = "0.####"
    };

    public WavePlot()
    {
        Child = chart;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Arc's drawing surface is measured independently of the outer chart.
        if (double.IsFinite(availableSize.Height))
            chart.PlotHeight = Math.Max(60, availableSize.Height - 40);
        return base.MeasureOverride(availableSize);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PlotProperty) return;
        var data = Plot;
        if (data == null) { chart.ItemsSource = null; chart.Series.Clear(); return; }
        while (chart.Series.Count > data.Traces.Length) chart.Series.RemoveAt(chart.Series.Count - 1);
        for (var index = 0; index < data.Traces.Length; index++)
        {
            var line = data.Traces[index];
            if (index >= chart.Series.Count)
                chart.Series.Add(new ChartSeries
                {
                    Key = index.ToString(),
                    Name = line.Name,
                    HasArea = false,
                    IsDashed = line.Dashed,
                    Color = Color.Parse(line.Color)
                });
            chart.Series[index].Values = line.Values;
        }
        chart.ItemsSource = data.Labels;
    }
}

public partial class SignalsView : UserControl
{
    public SignalsView() => InitializeComponent();

    private async void SaveCsv(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SignalWorkspace vm) return;
        var band = (sender as Control)?.DataContext as SignalBand ?? vm.SelectedBand;
        if (!vm.IsPid && band == null) return;
        string text = vm.IsPid ? vm.Pid.Csv() : band!.Csv();
        await Save(vm, (band?.Title ?? "PID") + ".csv", Encoding.UTF8.GetBytes("\uFEFF" + text), "CSV", "*.csv");
    }
    private async void SavePng(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SignalWorkspace { Png: { } png } vm)
            await Save(vm, vm.ImageTitle + ".png", png, "PNG", "*.png");
    }
    private async Task Save(SignalWorkspace vm, string filename, byte[] content, string type, string pattern)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            var file = await storage.SaveFilePickerAsync(new()
            {
                Title = "导出" + type,
                SuggestedFileName = filename,
                ShowOverwritePrompt = true,
                DefaultExtension = type.ToLowerInvariant(),
                FileTypeChoices = [new(type) { Patterns = [pattern] }]
            });
            if (file == null) return;
            await using var output = await file.OpenWriteAsync();
            if (output.CanSeek) output.SetLength(0);
            await output.WriteAsync(content);
            vm.Session.HasError = false;
            vm.Session.ToolMessage($"已导出 {file.Name} · {content.Length:N0} 字节");
        }
        catch (Exception ex)
        {
            vm.Session.HasError = true;
            vm.Session.ToolMessage(ex.Message);
        }
    }
}
