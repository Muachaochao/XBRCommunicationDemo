using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ReaderView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    public ReaderView()
    {
        InitializeComponent();
        timer.Tick += (_, _) =>
        {
            if (IsEffectivelyVisible && DataContext is MainViewModel { ReaderTab: 1 or 2 } vm) vm.RefreshReader();
        };
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    private async void CopyResult(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(vm.Result); vm.LastAction = "已复制当前结果。"; }
        catch (Exception ex) { vm.HasError = true; vm.LastAction = ex.Message; }
    }
}
