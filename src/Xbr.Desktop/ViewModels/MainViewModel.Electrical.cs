using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty] private string powerInterval = "1000";
    [ObservableProperty] private string powerTime = "等待读取";
    [ObservableProperty] private bool readingPower;
    [ObservableProperty] private int powerCount;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPower), nameof(GridHz), nameof(ActivePower),
        nameof(PowerFactor), nameof(ElectricalTable))]
    private ElectricalReading? electrical;

    public bool HasPower => Electrical != null;
    public double GridHz => Electrical?.Frequency ?? 0;
    public double ActivePower => Electrical?.Phases[2].Total ?? 0;
    public double PowerFactor => Electrical?.Phases[5].Total ?? 0;
    public string ElectricalTable => Electrical?.ToDelimited() ?? "";

    [RelayCommand]
    private Task ReadPower() => !CanOperate || !IsDelixi ? Task.CompletedTask : Run(RefreshPower);

    private async Task RefreshPower()
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            Electrical = await industrial.ReadElectricalAsync();
            PowerCount++;
            PowerTime = $"{DateTime.Now:HH:mm:ss.fff}  ·  第 {PowerCount} 次  ·  {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms";
            Log($"电参数 {Electrical.Frequency} Hz  ·  {ActivePower:G5} kW  ·  功率因数 {PowerFactor:G5}");
        }
        catch
        {
            PowerTime = "读取失败，保留上次成功值";
            throw;
        }
    }

    [RelayCommand]
    private void StartPower()
    {
        if (!CanOperate || !IsDelixi) return;
        if (!int.TryParse(PowerInterval, out var delay) || delay < 1)
        {
            Log("请输入正整数时间间隔。");
            return;
        }
        polling?.Dispose();
        polling = new();
        ReadingPower = IsPolling = true;
        HasError = false;
        pollingTask = SensorLoop(delay, polling.Token, RefreshPower, "电参数", () => ReadingPower = false);
    }

    private async Task SensorLoop(int delay, CancellationToken token, Func<Task> read, string source, Action stopped)
    {
        try
        {
            while (!token.IsCancellationRequested && !closing)
            {
                var started = Stopwatch.GetTimestamp();
                await read();
                await Task.Delay(Math.Max(1, delay - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { HasError = true; Log(source + "定时读取已停止 · " + ex.Message); }
        finally { stopped(); IsPolling = false; }
    }

    private void ResetPower()
    {
        Electrical = null;
        PowerTime = "等待读取";
        PowerCount = 0;
    }
}
