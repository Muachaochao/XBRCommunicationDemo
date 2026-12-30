using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public string[] TextEncodings { get; } = ["ASCII", "Unicode", "Unicode-big", "UTF8", "UTF32", "ANSI", "GB2312"];
    public ObservableCollection<string> AddressHistory { get; } = [];
    [ObservableProperty] private string readEncoding = "ASCII";
    [ObservableProperty] private string writeEncoding = "ASCII";
    [ObservableProperty] private string stringLength = "10";
    [ObservableProperty] private bool separateWriteAddress;
    [ObservableProperty] private string writeAddress = "";
    [ObservableProperty] private int readSuccessCount;
    [ObservableProperty] private int readFailureCount;
    [ObservableProperty] private int writeSuccessCount;
    [ObservableProperty] private int writeFailureCount;
    public bool IsStringType => DataType == "String";
    public bool LengthEditable => !IsLsCpu && DataType != "S7 STRING";
    public string WriteTarget => SeparateWriteAddress ? WriteAddress : Address;
    public bool CanSubmitWrite => CanOperate && (!IsLsCpu || WriteTarget.Trim() is "D100" or "T100");
    public string WriteHint => IsLsCpu ? "仅支持 D100、T100 单个整数，范围 0–32767" : DataType switch
    {
        "String" or "S7 STRING" => "输入要写入的文本",
        "Byte" => "0 至 255 或字节数组 [1,2,3]",
        "Bool" => "True、False、1、0 或数组 [On,Off]",
        "Hex" => "十六进制字节，例如 01 02 0A FF",
        _ => "单值、[1,2,3]、区间 [1:5] 或重复 [7*4]"
    };
    public string InputLength
    {
        get => IsStringType ? StringLength : Length;
        set
        {
            if (IsStringType) StringLength = value;
            else Length = value;
        }
    }

    [RelayCommand]
    private void ChooseLsSample(string address)
    {
        if (!IsLsCpu || address is not ("D100" or "T100" or "MB100")) return;
        Address = address;
        Length = "1";
        DataType = "Int16";
    }

    private void NotifyWriteTarget()
    {
        OnPropertyChanged(nameof(WriteTarget));
        if (IsLsCpu) OnPropertyChanged(nameof(CanSubmitWrite));
    }

    partial void OnSeparateWriteAddressChanged(bool value)
    {
        if (value && string.IsNullOrWhiteSpace(WriteAddress)) WriteAddress = Address;
        NotifyWriteTarget();
    }
    partial void OnAddressChanged(string value) => NotifyWriteTarget();
    partial void OnWriteAddressChanged(string value) { NotifyWriteTarget(); if (IsFreedom) OnPropertyChanged(nameof(FreeTxPreview)); }
    partial void OnLengthChanged(string value) => OnPropertyChanged(nameof(InputLength));
    partial void OnStringLengthChanged(string value) => OnPropertyChanged(nameof(InputLength));
    partial void OnDataTypeChanged(string value)
    {
        OnPropertyChanged(nameof(NumericWrite));
        OnPropertyChanged(nameof(IsStringType));
        OnPropertyChanged(nameof(LengthEditable));
        OnPropertyChanged(nameof(InputLength));
        OnPropertyChanged(nameof(WriteHint));
    }

    private void RememberAddress(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        AddressHistory.Remove(value);
        AddressHistory.Insert(0, value);
        while (AddressHistory.Count > 12) AddressHistory.RemoveAt(AddressHistory.Count - 1);
    }

    [RelayCommand]
    private void ResetCounters()
    {
        ReadSuccessCount = ReadFailureCount = WriteSuccessCount = WriteFailureCount = 0;
        registerLog.ResetTiming();
        OnPropertyChanged(nameof(IoStats));
    }

    private async Task<string> ReadDevice(string address, string type, ushort count, string? encoding)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await ReadValue(address, type, count, encoding);
            ReadSuccessCount++;
            RecordIo(address, type, count, encoding, null, result, false, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            ReadFailureCount++;
            RecordIo(address, type, count, encoding, null, ex.Message, true, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    private async Task<string> ReadValue(string address, string type, ushort count, string? encoding)
    {
        if (freedom != null)
        {
            FreeResponse = FreeInfo = "";
            var exchange = await freedom.ExchangeAsync(address, type, count, encoding);
            CaptureFreedom(exchange, false, address, type, count, encoding);
            return exchange.Result;
        }
        var value = instrument != null ? await instrument.ReadAsync(address, type, count, encoding) : IsIndustrial
            ? await industrial.ReadAsync(address, type, count, encoding: encoding)
            : await service.ReadAsync(address, type, count, encoding);
        return type == "String" ? value.Replace("\0", "\\0") : value;
    }

    [RelayCommand]
    private Task Read() => Run(async () =>
    {
        var address = Address;
        var type = DataType;
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("请输入读取地址。");
        if (!ushort.TryParse(LengthEditable ? InputLength : "1", out var count) || count == 0)
            throw new ArgumentException("读取长度必须是 1 至 65535。");
        Result = await ReadDevice(address, type, count, IsStringType ? ReadEncoding : null);
        RememberAddress(address);
        Log($"读 {address} [{type}] → {Result}");
    });

    [RelayCommand]
    private Task Write() => Run(async () =>
    {
        var address = IsFreedom ? WriteAddress : WriteTarget;
        var type = DataType;
        var encoding = IsStringType ? WriteEncoding : null;
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("请输入写入地址。");
        await WriteValueCore(address, type, WriteValue, encoding);
        if (HasTypeButtons) WriteAccepted?.Invoke(this, address);
    });

    private async Task WriteValueCore(string address, string type, string text, string? encoding)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (freedom != null)
            {
                FreeResponse = FreeInfo = "";
                var exchange = await freedom.ExchangeAsync(address, type, write: true);
                CaptureFreedom(exchange, true, address);
                Result = exchange.Result;
            }
            else if (IsCjt)
            {
                if (type != "Hex") throw new InvalidOperationException("CJ/T 188 写入需要 Hex 数据。");
                await Cjt.WriteAsync(address, text);
                Result = "已收到写应答，请读取确认设备值";
            }
            else if (IsIndustrial)
            {
                await industrial.WriteAsync(address, type, text, encoding: encoding);
                Result = IsDlt ? "写后回读一致" : "写入成功";
            }
            else Result = await service.WriteAsync(address, type, text, encoding);
            WriteSuccessCount++;
            RecordIo(address, type, 1, encoding, text, Result, false, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            WriteFailureCount++;
            RecordIo(address, type, 1, encoding, text, ex.Message, true, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
        RememberAddress(address);
        Log($"写 {address} [{type}] → {Result}");
    }

    [RelayCommand]
    private void StartPolling()
    {
        if (!CanOperate) return;
        if (!int.TryParse(Interval, out var delay) || delay < 1) { Log("轮询间隔必须是正整数，单位 ms。"); return; }
        if (!ushort.TryParse(LengthEditable ? InputLength : "1", out var count) || count == 0)
        { Log("读取长度必须是 1 至 65535。"); return; }
        if (string.IsNullOrWhiteSpace(Address)) { Log("请输入读取地址。"); return; }
        CancelRepeatedWrite();
        ReadSuccessCount = ReadFailureCount = 0;
        polling?.Dispose();
        polling = new();
        IsPolling = true;
        HasError = false;
        RememberAddress(Address);
        pollingTask = PollAsync(Address, DataType, count, IsStringType ? ReadEncoding : null, delay, polling.Token);
    }

    private async Task PollAsync(string address, string type, ushort count, string? encoding, int delay, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var timer = Stopwatch.StartNew();
                try
                {
                    Result = await ReadDevice(address, type, count, encoding);
                    HasError = false;
                    Log($"轮询 {address} → {Result}");
                }
                catch (Exception ex) when (ContinueReadErrors && !token.IsCancellationRequested)
                {
                    HasError = true;
                    Result = ex.Message;
                    Log($"轮询 {address} 失败 · {ex.Message}");
                }
                Elapsed = $"{timer.Elapsed.TotalMilliseconds:F1} ms";
                await Task.Delay(Math.Max(1, delay - (int)timer.ElapsedMilliseconds), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { HasError = true; Result = ex.Message; Log("轮询停止 · " + ex.Message); }
        finally { IsPolling = false; }
    }
    [RelayCommand] private Task StopPolling() => StopPollingAsync();
    private async Task StopPollingAsync()
    {
        polling?.Cancel();
        if (pollingTask != null) await pollingTask;
        polling?.Dispose();
        polling = null;
        pollingTask = null;
        IsPolling = false;
    }
}
