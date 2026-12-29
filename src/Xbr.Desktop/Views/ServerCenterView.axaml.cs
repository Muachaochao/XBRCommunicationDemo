using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ServerCenterView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    public ServerCenterView()
    {
        InitializeComponent();
        Viewport.SizeChanged += (_, args) =>
        {
            Body.Width = Math.Max(640, args.NewSize.Width - 30);
            Body.Height = Math.Max(507, args.NewSize.Height - 30);
        };
        RunningServers.SizeChanged += (_, args) =>
        {
            for (int i = 2; i < 5; i++) RunningServers.Columns[i].IsVisible = args.NewSize.Width >= 634;
        };
        timer.Tick += (_, _) => { if (IsEffectivelyVisible && DataContext is ServerCenterViewModel vm) vm.Refresh(); };
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }
    public void Reveal()
    {
        if (DataContext is not ServerCenterViewModel vm) return;
        vm.Refresh();
        Dispatcher.UIThread.Post(() =>
        {
            if (vm.Choice != null) ServerKinds.ScrollIntoView(vm.Choice);
            if (vm.Selected != null) RunningServers.ScrollIntoView(vm.Selected, null);
        }, DispatcherPriority.Background);
    }
    private void ShowSelected(object? sender, TappedEventArgs args)
    {
        if (args.Source is Control target && target.FindAncestorOfType<DataGridRow>() != null &&
            DataContext is ServerCenterViewModel vm) vm.ShowCommand.Execute(null);
    }
}
