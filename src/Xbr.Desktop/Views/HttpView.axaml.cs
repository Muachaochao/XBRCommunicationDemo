using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class HttpView : UserControl
{
    public HttpView()
    {
        InitializeComponent();
        _ = new ProtocolRefresh(this);
    }

    private void HistoryTapped(object? sender, TappedEventArgs args)
    {
        if (DataContext is HttpWorkspace vm) vm.LoadHistoryCommand.Execute(null);
    }
    private void SavedTapped(object? sender, TappedEventArgs args)
    {
        if (DataContext is HttpWorkspace vm) vm.LoadSavedCommand.Execute(null);
    }
    private void RpcTapped(object? sender, TappedEventArgs args)
    {
        if (DataContext is HttpWorkspace vm) vm.UseRpcCommand.Execute(null);
    }

    private static void Failed(HttpWorkspace vm, Exception error)
    {
        vm.Owner.HasError = true;
        vm.Owner.LastAction = error.Message;
    }

    private async void OpenFile(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not HttpWorkspace vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            var file = (await storage.OpenFilePickerAsync(new() { Title = "选择请求体文件", AllowMultiple = false })).FirstOrDefault();
            if (file == null) return;
            using var input = await file.OpenReadAsync();
            using var output = new MemoryStream();
            byte[] buffer = new byte[16384];
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                if (output.Length + read > WebClientSession.FileLimit) throw new InvalidDataException("文件不能超过 8 MiB。");
                output.Write(buffer, 0, read);
            }
            vm.SetFile(new(file.Name, output.ToArray()));
            vm.Owner.HasError = false;
        }
        catch (Exception ex) { Failed(vm, ex); }
    }

    private async void ExportResponse(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not HttpWorkspace vm || vm.Bytes is not { } bytes || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            var destination = await storage.SaveFilePickerAsync(new()
            {
                Title = "保存原始响应字节",
                SuggestedFileName = "response.bin",
                ShowOverwritePrompt = true
            });
            if (destination == null) return;
            await using var output = await destination.OpenWriteAsync();
            if (output.CanSeek) output.SetLength(0);
            await output.WriteAsync(bytes);
            vm.Owner.HasError = false;
            vm.Owner.LastAction = $"已保存 {bytes.Length:N0} 字节";
        }
        catch (Exception ex) { Failed(vm, ex); }
    }

    private async void CopyResponse(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not HttpWorkspace vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetTextAsync(vm.Output);
            vm.Owner.HasError = false;
            vm.Owner.LastAction = "已复制响应预览";
        }
        catch (Exception ex) { Failed(vm, ex); }
    }
}
