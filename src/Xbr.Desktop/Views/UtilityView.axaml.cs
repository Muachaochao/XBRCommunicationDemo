using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class UtilityView : UserControl
{
    public UtilityView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Classes.Set("compact", e.NewSize.Width < 800);
        AddHandler(DragDrop.DropEvent, DropFile);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not UtilityViewModel vm) return;
            DragDrop.SetAllowDrop(this, vm.IsBytes);
            ResultsGrid.ColumnDefinitions = new ColumnDefinitions(vm.IsOrder ? "0,*" : "*,*");
            ResultsGrid.ColumnSpacing = vm.IsOrder ? 0 : 16;
        };
    }

    private void OpenFile(object? sender, RoutedEventArgs e) => PickFile(false, false);
    private void DigestFile(object? sender, RoutedEventArgs e) => PickFile(false, true);
    private void SaveFile(object? sender, RoutedEventArgs e) => PickFile(true, false);
    private async void PickFile(bool save, bool digest)
    {
        if (DataContext is not UtilityViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            using var file = save
                ? await storage.SaveFilePickerAsync(new() { Title = "保存字节", SuggestedFileName = "data.bin", ShowOverwritePrompt = true })
                : (await storage.OpenFilePickerAsync(new() { Title = digest ? "文件 MD5 校验" : "读取字节", AllowMultiple = false })).FirstOrDefault();
            if (file == null || DataContext != vm) return;
            string path = file.TryGetLocalPath() ?? throw new InvalidOperationException("请选择本机文件。");
            if (save) await vm.SaveFileAsync(path);
            else await vm.OpenFileAsync(path, digest);
        }
        catch (Exception ex) { vm.Session.HasError = true; vm.Session.ToolMessage(ex.Message); }
    }

    private async void DropFile(object? sender, DragEventArgs e)
    {
        if (DataContext is not UtilityViewModel { IsBytes: true } vm) return;
        if (e.DataTransfer.TryGetFiles()?.FirstOrDefault() is IStorageFile f && f.TryGetLocalPath() is { } path)
        {
            e.Handled = true;
            await vm.OpenFileAsync(path, false);
        }
    }

    private async void PasteImage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UtilityViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await vm.ReadImageAsync(async () =>
        {
            using var image = await clipboard.TryGetBitmapAsync() ?? throw new InvalidOperationException("剪贴板中没有图片。");
            using var stream = new MemoryStream();
            image.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            return stream.ToArray();
        });
    }
}
