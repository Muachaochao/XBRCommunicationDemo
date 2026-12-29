using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class LogWorkshopView : UserControl
{
    public LogWorkshopView() => InitializeComponent();

    private async void OpenLog(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not LogWorkspace vm || TopLevel.GetTopLevel(this) is not { } owner) return;
        try
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "只读打开日志",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("日志文件") { Patterns = ["*.log", "*.txt", "*.bak"] }, FilePickerFileTypes.All]
            });
            using var file = files.FirstOrDefault();
            if (file == null) return;
            await using var input = await file.OpenReadAsync();
            await vm.LoadExternalAsync(input, file.Name);
        }
        catch (Exception ex) { vm.Summary = "读取日志失败 · " + ex.Message; }
    }
}
