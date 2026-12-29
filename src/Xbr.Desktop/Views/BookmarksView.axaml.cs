using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class BookmarksView : UserControl
{
    public BookmarksView() => InitializeComponent();
    private WorkspaceViewModel Model => (WorkspaceViewModel)DataContext!;
    private void OpenSelected(object? sender, RoutedEventArgs e)
    {
        if (Model.SelectedBookmark is { } bookmark) Model.OpenBookmark(bookmark);
    }
    private void BookmarkKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected(sender, e);
        if (e.Key == Key.Delete) DeleteSelected(sender, e);
    }
    private async void DeleteSelected(object? sender, RoutedEventArgs e)
    {
        if (Model.SelectedBookmark is not { } item || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (await StudioDialog.Confirm(owner, "移除保存记录", $"从列表中移除“{item.Name}”？已打开的设备页会保留。", "移除"))
            Model.Delete(item);
    }
}
