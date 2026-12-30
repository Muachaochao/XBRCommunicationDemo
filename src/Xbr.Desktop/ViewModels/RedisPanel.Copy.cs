using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed partial class RedisPanel
{
    public ObservableCollection<string> CopyLog { get; } = [];
    [ObservableProperty] private string targetHost = "";
    [ObservableProperty] private string targetPort = "6379";
    [ObservableProperty] private string targetDb = "0";
    [ObservableProperty] private string targetPassword = "";
    [ObservableProperty] private string targetStatus = "未连接";
    [ObservableProperty] private string pattern = "*";
    [ObservableProperty] private string interval = "1000";
    [ObservableProperty] private string copySummary = "先核对源库和目标库，目标库中的同名键会被替换。";
    [ObservableProperty] private string confirmation = "";
    [ObservableProperty] private bool syncing;
    [ObservableProperty] private int syncCount;
    public bool HasConfirmation => confirmationAction != null;
    public string SourceLabel => $"{Owner.Host}:{Owner.Port}    DB{Database}";
    private Func<Task>? confirmationAction;
    private CancellationTokenSource? transfer;
    private DispatcherTimer? syncTimer;

    partial void OnSyncingChanged(bool value) => RefreshState();
    partial void OnDatabaseChanged(string value) => OnPropertyChanged(nameof(SourceLabel));

    private Task Ask(string prompt, Func<Task> action)
    {
        confirmationAction = action;
        Confirmation = prompt;
        OnPropertyChanged(nameof(HasConfirmation));
        return Task.CompletedTask;
    }

    [RelayCommand] private void CancelConfirmation()
    {
        confirmationAction = null;
        Confirmation = "";
        OnPropertyChanged(nameof(HasConfirmation));
    }

    [RelayCommand] private Task Confirm() => Invoke(async () =>
    {
        var action = confirmationAction;
        CancelConfirmation();
        if (action != null) await action();
    });

    private async Task ConnectDestination()
    {
        string secret = TargetPassword;
        TargetPassword = "";
        var settings = Options(TargetHost, TargetPort, TargetDb);
        if (Source.Options is { } source && settings.Database == source.Database && source.Port == settings.Port &&
            settings.Host.Equals(source.Host, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("源库与目标库相同。");
        await Destination.OpenAsync(settings, secret);
        TargetStatus = $"已连接   {settings.Host}:{settings.Port}   DB{settings.Database}";
        RefreshState();
    }
    [RelayCommand] private Task OpenTarget() => Invoke(ConnectDestination);
    [RelayCommand] private Task CloseTarget() => Invoke(async () =>
    {
        StopSync(); CancelConfirmation();
        await Destination.CloseAsync();
        TargetStatus = "未连接";
        RefreshState();
    });

    private async Task TransferCore(CancellationToken token)
    {
        var report = await RedisCopy.TransferAsync(Source, Destination, Pattern, token);
        SyncCount++;
        CopySummary = report.Summary;
        var now = DateTime.Now.ToString("HH:mm:ss");
        foreach (string error in report.Errors) CopyLog.Insert(0, $"{now}    {error}");
        CopyLog.Insert(0, $"{now}    第 {SyncCount} 轮    {CopySummary}");
        while (CopyLog.Count > 200) CopyLog.RemoveAt(CopyLog.Count - 1);
        Owner.RedisMessage(CopySummary);
        if (report.Errors.Length > 0) throw new InvalidOperationException(report.Errors[0]);
    }

    private Task PrepareSync(bool repeat)
    {
        var source = Source.Options ?? throw new InvalidOperationException("请先连接源库。");
        var target = Destination.Options ?? throw new InvalidOperationException("请连接目标库。");
        string filter = Pattern, period = Interval;
        int ms = repeat ? Number(Interval, "同步间隔", 250, 86400000) : 0;
        string schedule = repeat ? $"每 {ms} ms 同步" : "同步一次";
        return Ask($"{schedule}   ·   {source.Host}:{source.Port} DB{source.Database}  →  {target.Host}:{target.Port} DB{target.Database}。匹配 {filter} 的同名键会被替换。", async () =>
        {
            if (source != Source.Options || target != Destination.Options || filter != Pattern || repeat && period != Interval)
                throw new InvalidOperationException("同步选项已变化，请重新确认。");
            transfer?.Dispose();
            transfer = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            Syncing = true;
            try
            {
                await TransferCore(transfer.Token);
                if (!repeat || transfer.IsCancellationRequested) { StopSync(); return; }
                syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                syncTimer.Tick += SyncTick;
                syncTimer.Start();
            }
            catch (OperationCanceledException) { StopSync(); }
            catch { StopSync(); throw; }
        });
    }

    private async void SyncTick(object? sender, EventArgs args)
    {
        if (Owner.IsBusy || !Syncing || transfer == null) return;
        await Invoke(async () =>
        {
            try { await TransferCore(transfer.Token); }
            catch (OperationCanceledException) { StopSync(); }
            catch { StopSync(); throw; }
        });
    }

    [RelayCommand] private Task CopyOnce() => Invoke(() => PrepareSync(false));
    [RelayCommand] private Task StartSync() => Invoke(() => PrepareSync(true));
    [RelayCommand] private void StopSync()
    {
        if (syncTimer != null)
        {
            syncTimer.Stop();
            syncTimer.Tick -= SyncTick;
            syncTimer = null;
        }
        transfer?.Cancel();
        Syncing = false;
    }

    [RelayCommand] private Task ClearDb(string side) => Invoke(() =>
    {
        var link = side == "target" ? Destination : Source;
        var address = link.Options ?? throw new InvalidOperationException("请先连接。");
        return Ask($"清空{(side == "target" ? "目标" : "源")}库 {address.Host}:{address.Port} 的 DB{address.Database} 中全部键？不可撤销。", async () =>
        {
            await link.ClearConfirmedAsync(address);
            CopySummary = $"已清空 {address.Host}:{address.Port} DB{address.Database}";
            CopyLog.Insert(0, CopySummary);
            Owner.RedisMessage(CopySummary);
            if (side != "target") { ResetEditor(); Keys = []; KeyInfo = $"DB{Source.Database}    0 个键"; }
        });
    });
    [RelayCommand] private void ClearCopyLog() => CopyLog.Clear();
}
