using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private sealed record WritePreview(int Generation, string Address, string Type, string? Encoding,
        string Value, RepeatedValue Sequence, bool ContinueErrors);

    private WritePreview? writePreview;
    [ObservableProperty] private string writeInterval = "1000";
    [ObservableProperty] private string writeLimit = "10";
    [ObservableProperty] private string writePreviewText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWriteProgress))] private string writeProgress = "";
    [ObservableProperty] private bool writeReview;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWriteProgress))] private bool writingPeriodically;
    public bool ShowWriteProgress => !WritingPeriodically && !string.IsNullOrEmpty(WriteProgress);
    [ObservableProperty] private bool continueReadErrors;
    public bool CanRepeatWrites => HasTypeButtons && !IsFanuc && !IsRfid;
    public bool ShowRepeatSettings => CanRepeatWrites && !WriteReview && !IsPolling;
    public bool ShowPollingStop => IsPolling && !WritingPeriodically;

    private void RefreshRepeats()
    {
        OnPropertyChanged(nameof(ShowRepeatSettings));
        OnPropertyChanged(nameof(ShowPollingStop));
    }
    partial void OnWriteReviewChanged(bool value) => RefreshRepeats();
    partial void OnWritingPeriodicallyChanged(bool value) => RefreshRepeats();

    [RelayCommand]
    private void ReviewRepeatedWrite()
    {
        if (!CanOperate || !CanRepeatWrites || WriteReview) return;
        try
        {
            if (string.IsNullOrWhiteSpace(WriteTarget)) throw new ArgumentException("请填写写入地址。");
            if (DataType == "Byte" && !Monitor.SupportsByteWrite)
                throw new NotSupportedException("此协议没有单字节写入方法，请先核对类型。");
            var sequence = new RepeatedValue(DataType, WriteValue);
            writePreview = new(connectionGeneration, WriteTarget, DataType, IsStringType ? WriteEncoding : null, WriteValue, sequence, continueWriteErrors);
            var station = HasStation ? $"  ·  站号 {Station}" : "";
            var encoding = writePreview.Encoding is { } name ? $"  ·  {name}" : "";
            WritePreviewText = $"{DeviceTitle}  ·  {Status}{station}\n地址 {WriteTarget}  ·  {DataType}{encoding}  ·  值 {WriteValue}";
            if (continueWriteErrors) WritePreviewText += "\n已开启失败继续。失败也计入次数，下一次按序列发送。";
            WriteProgress = "";
            HasError = false;
            WriteReview = true;
        }
        catch (OverflowException) { RepeatError($"输入值超出 {DataType} 范围，未启动定时写入。"); }
        catch (FormatException) { RepeatError($"请检查 {DataType} 格式。动态写入可填 {{1:100}}。"); }
        catch (Exception ex) { RepeatError(ex.Message); }
    }

    [RelayCommand]
    private void CancelRepeatedWrite()
    {
        writePreview = null;
        WritePreviewText = "";
        WriteReview = false;
    }

    private void RepeatError(string message)
    {
        HasError = true;
        WriteProgress = message;
        Log(message);
    }

    [RelayCommand]
    private void ConfirmRepeatedWrite()
    {
        if (!CanOperate || !WriteReview || writePreview is not { } job) return;
        if (job.Generation != connectionGeneration || job.Type != DataType || job.Address != WriteTarget ||
            job.Value != WriteValue || job.Encoding != (IsStringType ? WriteEncoding : null))
        {
            CancelRepeatedWrite();
            RepeatError("写入条件已变更，请重新核对。");
            return;
        }
        if (!int.TryParse(WriteInterval, out var delay) || delay < 1) { RepeatError("定时间隔必须是正整数，单位 ms。"); return; }
        if (!int.TryParse(WriteLimit, out var times) || times < 0) { RepeatError("次数必须是非负整数，0 表示持续写入。"); return; }
        polling?.Dispose();
        polling = new();
        HasError = false;
        WriteSuccessCount = WriteFailureCount = 0;
        WritingPeriodically = true;
        IsPolling = true;
        WriteReview = false;
        writePreview = null;
        pollingTask = RepeatWriteAsync(job, delay, times, polling.Token);
    }

    private async Task RepeatWriteAsync(WritePreview job, int interval, int times, CancellationToken token)
    {
        long completed = 0;
        var failed = false;
        var target = times == 0 ? "持续" : times.ToString();
        try
        {
            WriteProgress = $"定时写入 {job.Address}  ·  每 {interval} ms  ·  0 / {target}";
            long attempts = 0;
            while (!token.IsCancellationRequested && !closing && IsConnected && job.Generation == connectionGeneration &&
                   (times == 0 || attempts < times))
            {
                long start = Stopwatch.GetTimestamp();
                var value = job.Sequence.At(attempts);
                attempts++;
                try
                {
                    await WriteValueCore(job.Address, job.Type, value, job.Encoding);
                    completed++;
                    HasError = false;
                }
                catch (Exception ex) when (job.ContinueErrors && continueWriteErrors && IsConnected &&
                    job.Generation == connectionGeneration && !token.IsCancellationRequested && !closing)
                {
                    Result = ex.Message;
                    HasError = true;
                    Log($"定时写入第 {attempts} 次失败 · {ex.Message}");
                }
                var elapsedTime = Stopwatch.GetElapsedTime(start);
                Elapsed = $"{elapsedTime.TotalMilliseconds:F1} ms";
                var failures = WriteFailureCount == 0 ? "" : $"  ·  失败 {WriteFailureCount} 次";
                WriteProgress = $"定时写入 {job.Address}  ·  每 {interval} ms  ·  {attempts} / {target}  ·  上次值 {value}{failures}";
                if (times > 0 && attempts == times) break;
                // Never overlap requests or queue missed ticks behind a slow response.
                await Task.Delay(Math.Max(1, interval - (int)elapsedTime.TotalMilliseconds), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            failed = true;
            Result = ex.Message;
            RepeatError($"第 {completed + WriteFailureCount} 次写入失败，已停止  ·  {ex.Message}");
            return;
        }
        finally
        {
            if (!failed)
            {
                WriteProgress = times > 0 && completed == times ? $"定时写入完成，共 {completed} 次" : $"已停止定时写入，共成功 {completed} 次";
                if (WriteFailureCount > 0)
                {
                    HasError = true;
                    WriteProgress = $"定时写入结束 · 成功 {completed} 次 · 失败 {WriteFailureCount} 次";
                }
                Log(WriteProgress);
            }
            WritingPeriodically = false;
            IsPolling = false;
            WritePreviewText = "";
        }
    }
}
