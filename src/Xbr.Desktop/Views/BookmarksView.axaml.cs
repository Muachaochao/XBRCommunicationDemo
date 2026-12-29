using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class BookmarksView : UserControl
{
    private static readonly FilePickerFileType XmlType = new("HSL 设备列表") { Patterns = ["*.xml"] };
    public BookmarksView()
    {
        InitializeComponent();
        SearchBookmarks.AddHandler(KeyDownEvent, SearchKeyDown, RoutingStrategies.Tunnel);
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        var first = Model.SavedRows.FirstOrDefault(row => row.Entry is not null);
        switch (e.Key)
        {
            case Key.Escape: Model.SavedQuery = ""; break;
            case Key.Down: FocusRow(first ?? Model.SavedRows.FirstOrDefault()); break;
            case Key.Enter when first?.Entry is { } entry:
                if (string.IsNullOrWhiteSpace(Model.SavedQuery)) FocusRow(first);
                else Model.OpenBookmark(entry, e.KeyModifiers.HasFlag(KeyModifiers.Control));
                break;
            default: return;
        }
        e.Handled = true;
    }

    public void FocusSearch()
    {
        SearchBookmarks.Focus();
        SearchBookmarks.SelectAll();
    }
    private WorkspaceViewModel Model => (WorkspaceViewModel)DataContext!;

    private void OpenSelected(object? sender, RoutedEventArgs e)
    {
        if (Model.SelectedSavedRow is { } row) Activate(row);
    }

    private void OpenCopy(object? sender, RoutedEventArgs e)
    {
        if (Model.SelectedBookmark is { } item) Model.OpenBookmark(item, true);
    }

    private void Activate(SavedRow row)
    {
        if (row.Entry != null) Model.OpenBookmark(row.Entry);
        else { Model.ToggleSaved(row); FocusRow(Model.SelectedSavedRow); }
    }

    private void SelectRightClick(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsRightButtonPressed && sender is Grid { DataContext: SavedRow row })
            Model.SelectedSavedRow = row;
    }

    private void RowTapped(object? sender, TappedEventArgs args)
    {
        if (sender is not Grid { DataContext: SavedRow { Group: true } row }) return;
        Activate(row);
        args.Handled = true;
    }

    private void RowDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (sender is Grid { DataContext: SavedRow { Group: false } row }) Activate(row);
        args.Handled = true;
    }

    private void FocusRow(SavedRow? row)
    {
        if (row == null) return;
        Model.SelectedSavedRow = row;
        SavedTree.ScrollIntoView(row);
        Dispatcher.UIThread.Post(() => SavedTree.ContainerFromItem(row)?.Focus(), DispatcherPriority.Loaded);
    }

    private void BookmarkKeyDown(object? sender, KeyEventArgs e)
    {
        if (Model.SelectedSavedRow is not { } row) return;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.Control: OpenCopy(sender, e); break;
            case Key.Enter: Activate(row); break;
            case Key.Delete: DeleteSelected(sender, e); break;
            case Key.F2: RenameSelected(sender, e); break;
            case Key.Right when row.Group && !row.Expanded: Activate(row); break;
            case Key.Right when row.Group && row.Expanded:
                FocusRow(Model.SavedRows.SkipWhile(x => x != row).Skip(1).FirstOrDefault()); break;
            case Key.Left when row.Group && row.Expanded: Activate(row); break;
            case Key.Left:
                FocusRow(Model.SavedRows.TakeWhile(x => x != row).LastOrDefault(x => x.Group && x.Depth < row.Depth)); break;
            default: return;
        }
        e.Handled = true;
    }

    private async void RenameSelected(object? sender, RoutedEventArgs e)
    {
        if (Model.SelectedSavedRow is not { } row || TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = await StudioDialog.Prompt(owner, row.Group ? "重命名分组" : "重命名连接",
            "用英文冒号分隔组名和设备名，例如 车间一:一号线:主控。", "重命名", row.Path);
        if (name == null) return;
        try { Model.RenameSaved(row, name); FocusRow(Model.SelectedSavedRow); }
        catch (Exception error) { Model.Notify(error.Message, true); }
    }

    private async void DeleteSelected(object? sender, RoutedEventArgs e)
    {
        if (Model.SelectedSavedRow is not { } row || TopLevel.GetTopLevel(this) is not Window owner) return;
        var question = row.Group ? $"移除分组“{row.Path}”和其中的全部 {Model.CountInFolder(row)} 条记录？" :
            $"从保存列表中移除“{row.Path}”？";
        if (await StudioDialog.Confirm(owner, "移除保存记录", question + "已打开的设备页会保留。", "移除"))
            Model.RemoveSaved(row);
    }

    private async void ImportList(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = "导入 HSL 设备列表", AllowMultiple = false, FileTypeFilter = [XmlType] });
            if (files.Count == 0) return;
            using var selected = files[0];
            await using var stream = await selected.OpenReadAsync();
            var plan = await HslDeviceList.ReadAsync(stream);
            if (plan.Items.Count == 0)
            {
                await StudioDialog.Confirm(owner, "没有可导入的设备", plan.Describe(), "知道了");
                return;
            }
            var summary = Model.DescribeImport(plan);
            if (!await StudioDialog.Confirm(owner, "导入设备列表", summary, "导入")) return;
            Model.ImportSaved(plan);
            FocusRow(Model.SelectedSavedRow);
        }
        catch (Exception error) { Model.Notify("导入失败 · " + error.GetBaseException().Message, true); }
    }

    private async void ExportList(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            var export = HslDeviceList.Export(Model.Saved);
            if (export.Count == 0)
            {
                await StudioDialog.Confirm(owner, "没有可导出的设备", export.Describe(), "知道了");
                return;
            }
            if (!await StudioDialog.Confirm(owner, "导出设备列表", export.Describe(), "选择文件")) return;
            using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "另存为 HSL 设备列表",
                SuggestedFileName = "XBR-devices.xml",
                DefaultExtension = "xml",
                FileTypeChoices = [XmlType],
                ShowOverwritePrompt = true
            });
            if (file == null) return;
            if (file.TryGetLocalPath() is { } path) await export.SaveAsync(path);
            else
            {
                await using var stream = await file.OpenWriteAsync();
                if (stream.CanSeek) stream.SetLength(0);
                await export.WriteAsync(stream);
            }
            Model.Notify($"已导出 {export.Count} 条设备记录 · {file.Name}");
        }
        catch (Exception error) { Model.Notify("导出失败 · " + error.GetBaseException().Message, true); }
    }
}
