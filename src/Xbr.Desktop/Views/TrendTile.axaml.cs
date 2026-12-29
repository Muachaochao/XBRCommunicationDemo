using Avalonia.Controls;
using Avalonia.Interactivity;
using System.ComponentModel;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class TrendTile : UserControl
{
    private MainViewModel? target;
    internal event Action? Zoom;
    public TrendTile()
    {
        InitializeComponent();
        TileChart.XAxisFormatter = v => v is DateTime t ? t.ToString("HH:mm:ss") : v?.ToString() ?? "";
        TileChart.XLabelFormatter = v => v is DateTime t ? t.ToString("HH:mm:ss.fff") : v?.ToString() ?? "";
        SizeChanged += (_, e) =>
        {
            TilePoints.MaxHeight = e.NewSize.Height < 410 ? 65 : 116;
            TileChart.ShowLegend = e.NewSize.Height >= 480 && e.NewSize.Width > 410;
        };
        DataContextChanged += (_, _) => BindView(DataContext as MainViewModel);
    }
    private void FitPlot(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0) TileChart.PlotHeight = Math.Max(44, e.NewSize.Height - (TileChart.ShowLegend == true ? 98 : 60));
    }
    private void BindView(MainViewModel? vm)
    {
        if (target != null) target.PropertyChanged -= Refresh;
        target = vm;
        if (target == null) { TileChart.Series.Clear(); return; }
        target.PropertyChanged += Refresh;
        TileRemote.Text = target.MonitorEndpoint;
        RegisterView.UpdateSeries(TileChart, target);
        RegisterView.UpdateStyle(TileChart, target);
    }
    private void Refresh(object? sender, PropertyChangedEventArgs args)
    {
        if (target == null) return;
        switch (args.PropertyName)
        {
            case nameof(MainViewModel.CurveSeries): RegisterView.UpdateSeries(TileChart, target); break;
            case nameof(MainViewModel.CurveSmooth):
            case nameof(MainViewModel.CurveStrokeWidth): RegisterView.UpdateStyle(TileChart, target); break;
            case nameof(MainViewModel.Host):
            case nameof(MainViewModel.Port):
            case nameof(MainViewModel.Station):
            case nameof(MainViewModel.IsConnected):
            case nameof(MainViewModel.IsServerRunning): TileRemote.Text = target.MonitorEndpoint; break;
        }
    }
    private void OpenDocument(object? sender, RoutedEventArgs e) => Zoom?.Invoke();
}
