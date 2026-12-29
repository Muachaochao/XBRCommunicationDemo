using Avalonia.Controls;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class MotorView : UserControl
{
    private CancellationTokenSource? refresh;
    public MotorView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Start();
        DetachedFromVisualTree += (_, _) => { refresh?.Cancel(); refresh = null; };
    }

    private async void Start()
    {
        refresh?.Cancel();
        using var source = refresh = new();
        using var ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(MainViewModel.MotorRefreshMilliseconds));
        try
        {
            do
            {
                if (IsEffectivelyVisible && DataContext is MainViewModel model) model.RefreshMotor();
            }
            while (await ticks.WaitForNextTickAsync(source.Token));
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally { if (source == refresh) refresh = null; }
    }
}
