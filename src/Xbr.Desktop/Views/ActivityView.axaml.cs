using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ActivityView : UserControl, IAsyncDisposable
{
    private readonly CancellationTokenSource stopping = new();
    private Task? observing;
    private ActivityViewModel? model;
    public ActivityView()
    {
        InitializeComponent();
        MonitorScroll.SizeChanged += (_, e) =>
        {
            MonitorBody.Width = Math.Max(626, e.NewSize.Width - 32);
            MonitorBody.Height = Math.Max(464, e.NewSize.Height - 27);
        };
    }

    public void Start(ActivityViewModel vm)
    {
        DataContext = model = vm;
        observing = Observe(vm, stopping.Token);
    }
    public void Reveal(ActivityDocument? target)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (target == null || model?.Activity != true || !model.Documents.Contains(target)) return;
            model.Selected = target;
            ActiveDocuments.SelectedItem = target;
            ActiveDocuments.ScrollIntoView(target, null);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private async Task Observe(ActivityViewModel vm, CancellationToken cancellation)
    {
        try
        {
            using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            while (await tick.WaitForNextTickAsync(cancellation))
            {
                var old = vm.Current;
                vm.Refresh(IsEffectivelyVisible && TopLevel.GetTopLevel(this) != null);
                if (vm.Follow && vm.Journal && old != vm.Current && vm.Current != null && IsEffectivelyVisible)
                    ActivityLogs.ScrollIntoView(vm.Current, null);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { vm.Notice = "监视刷新失败 · " + ex.Message; }
    }

    private void DocumentDoubleClick(object? sender, TappedEventArgs args)
    {
        if (args.Source is Control c && c.FindAncestorOfType<DataGridRow>() != null) model?.OpenSelectedCommand.Execute(null);
    }
    private void LogDoubleClick(object? sender, TappedEventArgs args)
    {
        if (args.Source is Control c && c.FindAncestorOfType<DataGridRow>() != null) model?.OpenSourceCommand.Execute(null);
    }
    private async void ExportLog(object? sender, RoutedEventArgs args) => await Save(false);
    private async void StartLog(object? sender, RoutedEventArgs args) => await Save(true);
    private async Task Save(bool live)
    {
        if (model is not { } vm || !vm.CanSave || TopLevel.GetTopLevel(this) is not { } owner) return;
        try
        {
            if (live && owner is Window window && !await StudioDialog.Confirm(window, "持续写入日志",
                "将所有文档中符合级别的新记录追加到文件末尾。文档、方向和搜索条件仅影响显示。报文可能包含设备数据。暂停显示会暂停写入，关闭监视页后停止。", "选择文件")) return;
            if (stopping.IsCancellationRequested) return;
            var text = live ? "" : vm.VisibleText();
            if (!live && text.Length == 0) return;
            using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = live ? "选择持续写入的日志文件" : "导出筛选结果",
                SuggestedFileName = $"XBR-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                FileTypeChoices = [new FilePickerFileType("日志文件") { Patterns = ["*.log", "*.txt"] }],
                ShowOverwritePrompt = !live
            });
            if (file == null || stopping.IsCancellationRequested) return;
            var stream = live
                ? new FileStream(file.TryGetLocalPath() ?? throw new IOException("持续写入需要本机文件。"),
                    FileMode.Append, FileAccess.Write, FileShare.Read, 32768, FileOptions.Asynchronous)
                : await file.OpenWriteAsync();
            bool handoff = false;
            try
            {
                if (stopping.IsCancellationRequested) return;
                if (!live && stream.CanSeek) stream.SetLength(0);
                if (live) { vm.StartFile(stream, file.Name); handoff = true; }
                else
                {
                    await stream.WriteAsync(new UTF8Encoding(false).GetBytes(text + Environment.NewLine));
                    vm.Notice = "已导出筛选结果 · " + file.Name;
                }
            }
            finally { if (!handoff) await stream.DisposeAsync(); }
        }
        catch (Exception ex) { vm.Notice = "写入日志失败 · " + ex.Message; }
    }

    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        var target = model;
        model = null;
        DataContext = null;
        if (observing != null) await observing;
        if (target != null) await target.DisposeAsync();
        stopping.Dispose();
    }
}
