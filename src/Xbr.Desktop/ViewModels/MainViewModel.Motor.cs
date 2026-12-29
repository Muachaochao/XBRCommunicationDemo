using System.Diagnostics;
using System.Globalization;
using System.Buffers.Binary;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsMotor => Driver?.IsMotor == true;
    public const int MotorTab = 16;
    public const int MotorRefreshMilliseconds = 100;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotorCode))] private string motorRunIdle = "1";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotorCode))] private string motorRpi = "100";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotorCode))] private string motorTimeout = "2";
    [ObservableProperty] private bool motorHardware;
    [ObservableProperty] private bool motorPaused;
    [ObservableProperty] private bool motorStale;
    [ObservableProperty] private string motorState = "等待本机联调";
    [ObservableProperty] private string motorPort = "—";
    [ObservableProperty] private long motorCount;
    [ObservableProperty] private string motorRate = "—";
    [ObservableProperty] private string motorLength = "0 B";
    [ObservableProperty] private string motorAge = "—";
    [ObservableProperty] private string motorSequence = "—";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotorHex), nameof(MotorValue), nameof(MotorImage), nameof(MotorRegion), nameof(MotorExample), nameof(MotorOffset))] private int motorDisplay;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotorHex), nameof(MotorValue), nameof(MotorImage))] private byte[] motorInputs = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotorHex), nameof(MotorValue), nameof(MotorImage))] private byte[] motorOutputs = [];
    private long motorSampleTime, motorSampleCount;
    public bool MotorExample => MotorDisplay == 2;
    public string MotorRegion => MotorDisplay == 1 ? "输出缓存   ·   随下一周期回复" : "输入区   ·   控制器 → 客户端";
    public byte[] MotorImage => MotorDisplay == 1 ? MotorOutputs : MotorInputs;
    public string MotorHex => BitConverter.ToString(MotorImage).Replace('-', ' ');
    private int inputCursor = 48;
    private int outputCursor;
    private int ActiveCursor => MotorDisplay == 1 ? outputCursor : inputCursor;
    public double MotorOffset
    {
        get => ActiveCursor;
        set
        {
            if (!double.IsFinite(value)) return;
            int position = Math.Clamp((int)value, 0, 171);
            if (position == ActiveCursor) return;
            if (MotorDisplay == 1) outputCursor = position; else inputCursor = position;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MotorValue));
        }
    }
    public sealed record MotorInspection(string Address, string Hex, string Bits, string Unsigned, string Signed16, string Signed32, string Real);
    public MotorInspection MotorValue
    {
        get
        {
            int offset = ActiveCursor;
            string area = (MotorDisplay == 1 ? "output" : "input") + "[" + offset + "]";
            if (offset >= MotorImage.Length) return new(area, "—", "—", "—", "—", "—", "—");
            var data = MotorImage.AsSpan(offset);
            string bits = Convert.ToString(data[0], 2).PadLeft(8, '0');
            return new(area, "0x" + data[0].ToString("X2"), bits[..4] + " " + bits[4..], data[0].ToString(),
                data.Length >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(data).ToString() : "—",
                data.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(data).ToString() : "—",
                data.Length >= 4 ? BinaryPrimitives.ReadSingleLittleEndian(data).ToString("G6", CultureInfo.InvariantCulture) : "—");
        }
    }
    public string MotorCode
    {
        get
        {
            try
            {
                var options = MrcSettings.Parse(MotorRunIdle, MotorRpi, MotorTimeout);
                return "using HslCommunication.Profinet.OrientalMotor;\n\n" +
                    "// 现场驱动示例。只对已连接的控制器读取输入缓存。\n" +
                    "static byte[] ReadInput(OrientalMotorEipNet motor)\n{\n" +
                    "    var data = motor.Read(\"input[48]\", 4);\n" +
                    "    if (!data.IsSuccess) throw new System.InvalidOperationException(data.Message);\n" +
                    "    return data.Content;\n}\n\n" +
                    "// 连接前设置参数。连接后驱动将持续回复输出区。\n" +
                    "static void Configure(OrientalMotorEipNet motor)\n{\n" +
                    $"    motor.RunIdleHeader = {options.RunIdleHeader}u;\n" +
                    $"    motor.RPITime = {options.RPITime}u;\n" +
                    $"    motor.ActualTimeout = {options.ActualTimeout};\n" +
                    "    motor.OnReceiveData += (_, e) => System.Console.WriteLine(e.Content.Length);\n}";
            }
            catch (ArgumentException ex) { return "// " + ex.Message; }
        }
    }
    private void MotorConnection(bool connected)
    {
        MotorPaused = false;
        MotorStale = false;
        MotorCount = 0;
        MotorInputs = MotorOutputs = [];
        MotorRate = MotorPort = MotorAge = MotorSequence = "—";
        MotorLength = "0 B";
        motorSampleCount = 0; motorSampleTime = Stopwatch.GetTimestamp();
        if (connected) RefreshMotor();
        else { MotorHardware = false; MotorState = "已断开，周期数据已停止"; }
    }
    internal void RefreshMotor()
    {
        if (!IsMotor || !IsConnected) return;
        var snapshot = industrial.MotorData;
        var duration = Stopwatch.GetElapsedTime(motorSampleTime);
        if (duration.TotalMilliseconds >= 1000)
        {
            MotorRate = ((snapshot.Count - motorSampleCount) / duration.TotalSeconds).ToString("0.#", CultureInfo.InvariantCulture) + " 次/s";
            motorSampleCount = snapshot.Count; motorSampleTime = Stopwatch.GetTimestamp();
        }
        MotorAge = snapshot.AgeMilliseconds < 0 ? "—" : $"{snapshot.AgeMilliseconds:N0} ms";
        MotorPort = snapshot.Port == 0 ? "—" : snapshot.Port.ToString();
        MotorStale = snapshot.Error.Length > 0 || (snapshot.AgeMilliseconds >= 0 && int.TryParse(ReceiveTimeout, out int limit) && snapshot.AgeMilliseconds > limit);
        MotorState = snapshot.Error.Length > 0 ? snapshot.Error : MotorStale ? "周期数据超时，以下为最后一帧" : MotorPaused ? "显示已暂停，通信继续" :
            snapshot.Count > 0 ? "正在接收" : "等待首帧";
        if (MotorPaused || MotorCount == snapshot.Count) return;
        MotorCount = snapshot.Count;
        MotorLength = snapshot.Input.Length + " B";
        MotorSequence = snapshot.Sequence?.ToString() ?? "—";
        if (!MotorInputs.AsSpan().SequenceEqual(snapshot.Input)) MotorInputs = snapshot.Input;
        if (!MotorOutputs.AsSpan().SequenceEqual(snapshot.Output)) MotorOutputs = snapshot.Output;
    }
    partial void OnMotorPausedChanged(bool value) { if (IsMotor && IsConnected) RefreshMotor(); }
    [RelayCommand]
    private void MotorReadTarget()
    {
        Address = $"input[{inputCursor}]"; Length = Math.Min(4, 172 - inputCursor).ToString(); DataType = "Byte"; SelectedTab = 0;
    }
    [RelayCommand]
    private void MotorWriteTarget()
    {
        SeparateWriteAddress = true; WriteAddress = $"output[{outputCursor}]"; DataType = outputCursor == 171 ? "Byte" : "Int16"; SelectedTab = 0;
    }
}
