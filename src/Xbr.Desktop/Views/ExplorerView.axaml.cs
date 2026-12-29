using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ExplorerView : UserControl
{
    private WorkspaceViewModel Model => (WorkspaceViewModel)DataContext!;
    public ExplorerView()
    {
        InitializeComponent();
        SearchBox.AddHandler(KeyDownEvent, SearchKeyDown, RoutingStrategies.Tunnel);
        DeviceTree.AddHandler(KeyDownEvent, TreeKeyDown, RoutingStrategies.Tunnel);
    }

    public void FocusSearch()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }
    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Model.ClearFilterCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            var page = Model.VisibleGroups.SelectMany(root => root.Children).FirstOrDefault();
            if (page != null) Model.OpenNode(page);
            e.Handled = true;
        }
        else if (e.Key == Key.Down) { DeviceTree.Focus(); e.Handled = true; }
    }
    private void TreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Model.OpenNode(Model.Selection); e.Handled = true; }
    }
    private void NodeTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Grid { DataContext: DeviceNode { IsGroup: true } group }) return;
        if (group.Children.Count == 0) Model.Notify("插件列表由经典窗口中的本地插件提供。");
        else group.IsExpanded = !group.IsExpanded;
        e.Handled = true;
    }
    private void NodeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Grid { DataContext: DeviceNode { IsGroup: false } page }) Model.OpenNode(page);
        e.Handled = true;
    }
}
