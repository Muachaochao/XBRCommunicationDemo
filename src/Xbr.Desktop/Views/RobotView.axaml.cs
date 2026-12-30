using Avalonia.Controls;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class RobotView : UserControl
{
    public RobotView() => InitializeComponent();
    private async void WriteChecked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || TopLevel.GetTopLevel(this) is not Window owner || !vm.CanOperate) return;
        var local = vm.IsServerRunning && vm.Host == "127.0.0.1" && vm.ServerPort == vm.Port;
        if (!local && !await StudioDialog.Confirm(owner, "写入机器人变量",
            $"确认向 {vm.Host} 的 {vm.WriteVariable} 写入 {vm.RobotValue}？", "写入")) return;
        if (!vm.CanOperate) return;
        if (vm.IsKuka && sender is Control { Name: "KukaWriteOnce" })
            await vm.WriteKukaOnlyCommand.ExecuteAsync(null);
        else await vm.WriteRobotCommand.ExecuteAsync(null);
    }
}
