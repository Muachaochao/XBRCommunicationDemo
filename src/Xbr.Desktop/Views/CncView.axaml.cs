using Avalonia.Controls;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class CncView : UserControl
{
    public CncView() => InitializeComponent();

    private async void Remove(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { SelectedCncNode: { } row } vm && TopLevel.GetTopLevel(this) is Window owner &&
            await StudioDialog.Confirm(owner, "删除响应节点", $"从当前列表删除“{row.Name}”？应用后服务端才会更新。", "删除"))
            vm.DeleteCncNodeCommand.Execute(null);
    }
    private async void Reset(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && TopLevel.GetTopLevel(this) is Window owner &&
            await StudioDialog.Confirm(owner, "恢复默认节点", "当前节点和未保存的更改将被原版节点替换。", "恢复默认"))
            vm.ResetCncNodesCommand.Execute(null);
    }
}
