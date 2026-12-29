using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class TerminalView : UserControl
{
    public TerminalView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Classes.Set("compact", e.NewSize.Width < 800);
    }
    private void FrameDetails(object? sender, TappedEventArgs e)
    {
        if (DataContext is TerminalViewModel { SelectedFrame: not null } vm) vm.Tab = 1;
    }
    private void LoadSelected(object? sender, TappedEventArgs e)
    {
        if (DataContext is TerminalViewModel vm) vm.LoadPacketCommand.Execute(null);
    }
    private void ImportPackets(object? sender, RoutedEventArgs e) => SelectFile(false);
    private void ExportPackets(object? sender, RoutedEventArgs e) => SelectFile(true);
    private async void SelectFile(bool save)
    {
        if (DataContext is not TerminalViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            var type = new FilePickerFileType("数据包 XML") { Patterns = ["*.xml"] };
            using var file = save
                ? await storage.SaveFilePickerAsync(new() { Title = "导出数据包", SuggestedFileName = "packets.xml", FileTypeChoices = [type], ShowOverwritePrompt = true })
                : (await storage.OpenFilePickerAsync(new() { Title = "载入数据包", FileTypeFilter = [type], AllowMultiple = false })).FirstOrDefault();
            if (file == null || DataContext != vm) return;
            var path = file.TryGetLocalPath() ?? throw new ArgumentException("请选择本机文件。");
            if (save) await vm.SavePacketsAsync(path);
            else await vm.LoadPacketsAsync(path);
        }
        catch (Exception ex) { vm.Session.HasError = true; vm.Session.ToolMessage(ex.Message); }
    }
}
