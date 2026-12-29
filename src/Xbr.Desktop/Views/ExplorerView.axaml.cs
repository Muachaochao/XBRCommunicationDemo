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
    public event Action<string>? ServerRequested;
    public event Action<DeviceNode>? ClassicRequested;
    public event Action<string>? SavedRequested;

    private void SelectRightClick(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsRightButtonPressed && sender is Grid { DataContext: DeviceNode row })
            Model.Selection = row;
    }
    private void OpenSelected(object? sender, RoutedEventArgs args) => Model.OpenNode(Model.Selection);
    private void DemoSelected(object? sender, RoutedEventArgs args)
    {
        if (Model.CanDemoSelection && Model.Selection is { } row) Model.SimulateCommand.Execute(row.Key);
    }
    private void ServerSelected(object? sender, RoutedEventArgs args)
    {
        if (Model.SelectedServerKey is { } key) ServerRequested?.Invoke(key);
    }
    private void ClassicSelected(object? sender, RoutedEventArgs args)
    {
        if (Model.CanOpenOriginal && Model.Selection is { } row) ClassicRequested?.Invoke(DeviceCatalog.Page(row.Key));
    }
    private void SavedSelected(object? sender, RoutedEventArgs args)
    {
        if (Model.Selection is { IsGroup: false } row) SavedRequested?.Invoke(row.Key);
    }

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
        else if (e.Key == Key.Down && Model.VisibleRows.Count > 0)
        {
            FocusNode(Model.VisibleRows.FirstOrDefault(n => !n.IsGroup) ?? Model.VisibleRows[0]);
            e.Handled = true;
        }
    }
    private void TreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (Model.Selection is not { } row) return;
        if (e.Key == Key.D && e.KeyModifiers == KeyModifiers.Control && !row.IsGroup)
        {
            Model.ToggleFavoriteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter) { Model.OpenNode(row); e.Handled = true; }
        else if (e.Key == Key.Right && row.Expandable)
        {
            if (row.IsExpanded) FocusNode(row.Children[0]);
            else { row.IsExpanded = true; FocusNode(row); }
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            if (Model.FlatResults) FocusSearch();
            else if (row.IsGroup) { row.IsExpanded = false; FocusNode(row); }
            else if (Model.VisibleGroups.FirstOrDefault(group => group.Children.Contains(row)) is { } parent)
                FocusNode(parent);
            e.Handled = true;
        }
    }
    private void FocusNode(DeviceNode row)
    {
        Model.Selection = row;
        DeviceTree.ScrollIntoView(row);
        Dispatcher.UIThread.Post(() => DeviceTree.ContainerFromItem(row)?.Focus(), DispatcherPriority.Loaded);
    }
    private void NodeTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Grid { DataContext: DeviceNode { IsGroup: true } group }) return;
        if (group.Children.Count == 0) Model.Notify("插件列表由经典窗口中的本地插件提供。");
        else { group.IsExpanded = !group.IsExpanded; Model.Selection = group; }
        e.Handled = true;
    }
    private void NodeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Grid { DataContext: DeviceNode { IsGroup: false } page }) Model.OpenNode(page);
        e.Handled = true;
    }
}
