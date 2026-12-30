using System.Diagnostics;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed partial class TemperatureCell(int channel) : ObservableObject
{
    public int Channel { get; } = channel;
    public string Label => $"温度 {Channel:D2}";
    public string Address => $"x=4;{Channel - (Zero ? 1 : 0)}";
    public string Status => $"{Label}  ·  {Address}  ·  {Display} °C";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status), nameof(Address))] private bool zero = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status))] private string display = "—";
    [ObservableProperty] private string change = "—";
    [ObservableProperty] private IBrush? tint;
    [ObservableProperty] private bool selected;
    public float? Current { get; private set; }

    public void SetValue(float? value, float min, float max)
    {
        Change = value.HasValue && Current.HasValue ? (value.Value - Current.Value).ToString("+0.####;-0.####;0") : "—";
        Current = value;
        Display = value?.ToString("0.####") ?? "—";
        if (value == null) { Tint = null; return; }
        // Relative colour only. These are not application alarm limits.
        var p = max == min ? .5 : ((double)value.Value - min) / (max - min);
        Tint = Palette[Math.Clamp((int)Math.Round(p * 32), 0, 32)];
    }

    private static readonly IBrush[] Palette = Enumerable.Range(0, 33).Select(i =>
        (IBrush)new ImmutableSolidColorBrush(Color.FromArgb((byte)(27 + Math.Abs(i - 16) * 3),
            (byte)(40 + 6 * i), (byte)(151 - Math.Abs(i - 16) * 2), (byte)(219 - 5 * i)))).ToArray();
}

public partial class MainViewModel
{
    public string TemperatureButtonTitle => ExpandCurve ? "还原" : "全览";
    public bool IsDam => Page.Key == "FormDAM3601";
    public string ReadPanelTitle => IsDam ? "温度数据" : "读写";
    public bool SupportsBatchPage => !IsDam && !IsRkc && !IsSiemensApi;

    private TemperatureCell[]? thermalCells;
    public TemperatureCell[] TemperatureCells => thermalCells ??= Enumerable.Range(1, IndustrialPlcService.TemperatureChannels)
        .Select(i => new TemperatureCell(i) { Selected = i == 1, Zero = AddressZero }).ToArray();
    private readonly Queue<(DateTime When, float[] Readings)> thermalHistory = [];
    [ObservableProperty] private string thermalInterval = "2000";
    [ObservableProperty] private bool readingThermal;
    [ObservableProperty] private string temperatureTime = "等待读取";
    [ObservableProperty] private string temperatureMin = "—";
    [ObservableProperty] private string temperatureMean = "—";
    [ObservableProperty] private string temperatureMax = "—";
    [ObservableProperty] private string temperatureRange = "—";
    [ObservableProperty] private string temperatureTable = "";
    [ObservableProperty] private string channelCaption = "温度 01";
    [ObservableProperty] private SignalPlot? temperaturePlot;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTemperature))] private int temperatureCount;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ThermalGrid), nameof(ThermalTable), nameof(ThermalTrend))] private int thermalTab;
    public bool HasTemperature => TemperatureCount > 0;
    public bool ThermalGrid => ThermalTab == 0;
    public bool ThermalTable => ThermalTab == 1;
    public bool ThermalTrend => ThermalTab == 2;
    public int SelectedChannel { get; private set; } = 1;
    public int ChannelIndex => SelectedChannel - 1;

    public void InspectTemperature(TemperatureCell cell)
    {
        if (!TemperatureCells.Contains(cell)) return;
        TemperatureCells[SelectedChannel - 1].Selected = false;
        SelectedChannel = cell.Channel;
        cell.Selected = true;
        OnPropertyChanged(nameof(ChannelIndex));
        ThermalTab = 2;
        RefreshTemperaturePlot();
    }

    private void RefreshTemperaturePlot()
    {
        ChannelCaption = TemperatureCells[SelectedChannel - 1].Status;
        if (!ThermalTrend) return;
        TemperaturePlot = new(thermalHistory.Select(x => x.When.ToString("HH:mm:ss")).ToArray(),
            new SignalTrace(TemperatureCells[SelectedChannel - 1].Label,
                thermalHistory.Select(x => (double)x.Readings[SelectedChannel - 1]).ToArray(), "#3182F6"));
    }

    partial void OnThermalTabChanged(int value)
    {
        if (value != 0 && SelectedTab == 0) ExpandCurve = false;
        if (value == 2) RefreshTemperaturePlot();
    }

    private void ResetTemperatures()
    {
        thermalHistory.Clear();
        SelectedChannel = 1;
        OnPropertyChanged(nameof(ChannelIndex));
        foreach (var cell in TemperatureCells)
        {
            cell.Zero = AddressZero;
            cell.SetValue(null, 0, 0);
            cell.Selected = cell.Channel == SelectedChannel;
        }
        TemperatureCount = 0;
        TemperatureTime = "等待读取";
        TemperatureTable = "";
        TemperatureMin = TemperatureMax = TemperatureMean = TemperatureRange = "—";
        RefreshTemperaturePlot();
    }

    [RelayCommand]
    private Task ReadTemperatures() =>
        IsDam && CanOperate ? Run(RefreshTemperatures) : Task.CompletedTask;

    private async Task RefreshTemperatures()
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var data = await industrial.ReadTemperaturesAsync();
            var now = DateTime.Now;
            float min = data.Min(), max = data.Max();
            TemperatureMin = $"{min:0.####} °C · {Array.IndexOf(data, min) + 1:D2}";
            TemperatureMax = $"{max:0.####} °C · {Array.IndexOf(data, max) + 1:D2}";
            TemperatureMean = $"{data.Average():0.###} °C";
            TemperatureRange = $"{max - min:0.####} °C";
            for (int i = 0; i < data.Length; i++) TemperatureCells[i].SetValue(data[i], min, max);
            TemperatureTable = "通道\t地址\t温度 (°C)\r\n" + string.Join("\r\n", TemperatureCells.Select(c =>
                $"{c.Channel}\t{c.Address}\t{c.Current!.Value.ToString("0.####", CultureInfo.InvariantCulture)}"));
            if (thermalHistory.Count >= 240) thermalHistory.Dequeue();
            thermalHistory.Enqueue((now, data));
            RefreshTemperaturePlot();
            TemperatureCount++;
            TemperatureTime = $"{now:HH:mm:ss.fff}   ·   第 {TemperatureCount} 轮   ·   {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms";
            Log($"已读取 {data.Length} 路温度 · {min:0.####} 至 {max:0.####} °C");
        }
        catch
        {
            TemperatureTime = HasTemperature ? "读取失败，保留上次完整数据" : "读取失败";
            throw;
        }
    }

    [RelayCommand]
    private void StartTemperatures()
    {
        if (!CanOperate || !IsDam) return;
        if (!int.TryParse(ThermalInterval, out int ms) || ms < 1)
        {
            HasError = true;
            Log("请填写正整数采集间隔。");
            return;
        }
        polling?.Dispose();
        polling = new();
        HasError = false;
        ReadingThermal = IsPolling = true;
        pollingTask = SensorLoop(ms, polling.Token, RefreshTemperatures, "温度", () => ReadingThermal = false);
    }
}
