using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsReceiver => InputReceiver.Title(Page.Key) != null;
    public bool IsScale => Page.Key == "FormToledoTcpServer";
    public bool IsSick => Page.Key == "FormSickBarCode";
    public string ReceiverCaption => IsScale ? "称重监视" : "条码记录";
    public string DemoInputTitle => IsScale ? "样例重量 / kg" : "样例条码";
    public bool CanUseScalePort => IsScale && !CenterListener;
    public bool CanChangeBinding => !CenterListener && !IsServerRunning && !IsBusy;
    public bool CanSampleInput => IsServerRunning && LoopbackOnly && !IsBusy;
    private InputReceiver? incoming;
    private InputReceiver Incoming => incoming ??= new(IsScale);

    [ObservableProperty] private int receiverTab;
    [ObservableProperty] private string inputSample = "";
    [ObservableProperty] private string inputRemote = "192.168.1.100";
    [ObservableProperty] private string inputRemotePort = "3004";
    [ObservableProperty] private string scalePort = "COM1-9600-8-N-1";
    [ObservableProperty] private string inputSearch = "";
    [ObservableProperty] private bool scaleSerialActive;
    [ObservableProperty] private bool includeScaleTime = true;
    [ObservableProperty] private string scaleMaximum = "100";
    [ObservableProperty] private double scaleLimit = 100;
    [ObservableProperty] private string inputDisplay = "等待数据";
    [ObservableProperty] private string inputSource = "—";
    [ObservableProperty] private string inputTimestamp = "—";
    [ObservableProperty] private string inputSummary = "已接收 0 条";
    [ObservableProperty] private string inputCounter = "0";
    [ObservableProperty] private string inputOnline = "0";
    [ObservableProperty] private string[] inputSessions = [];
    [ObservableProperty] private InboundValue[] inputRows = [];
    [ObservableProperty] private InputFrame[] inputFrames = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FrameHex), nameof(FrameAscii))]
    private InputFrame? inputFrame;
    [ObservableProperty] private double scaleValue;
    [ObservableProperty] private string scaleUnit = "kg";
    [ObservableProperty] private string scaleTare = "—";
    [ObservableProperty] private string scaleState = "等待数据";
    [ObservableProperty] private string scaleDetail = "";
    [ObservableProperty] private string scaleJson = "";
    [ObservableProperty] private DateTime[] scaleTimes = [];
    public double[] ScaleWeights { get; private set; } = [];
    public string FrameHex => InputFrame?.Hex ?? "";
    public string FrameAscii => InputFrame?.Ascii ?? "";
    private int InputPortForCode => ushort.TryParse(ServerPort, out var p) && p > 0 ? p : IsScale ? 6000 : 2004;
    public string ReceiverSnippet => IsScale ?
        "using HslCommunication.Profinet.Toledo;\nvar server = new ToledoTcpServer();\nserver.LocalAddress = System.Net.IPAddress.Loopback;\nserver.OnToledoStandardDataReceived += (_, x) =>\n    Console.WriteLine($\"{x.Weight} {x.Unit}\");\nserver.ServerStart(" + InputPortForCode + ");" :
        "using HslCommunication.Profinet.Sick;\nvar server = new SickIcrTcpServer();\nserver.LocalAddress = System.Net.IPAddress.Loopback;\nserver.OnReceivedBarCode += (ip, code) =>\n    Console.WriteLine($\"{ip} {code}\");\nserver.ServerStart(" + InputPortForCode + ", " + (IsUdp ? "false" : "true") + ");";

    private long inputRevision = -1;
    private InboundValue[] recentValues = [];
    private void InitializeReceiver()
    {
        SelectedTab = ServerTab;
        Port = ServerPort = IsScale ? "6000" : "2004";
        InputSample = IsScale ? "12.34" : "XBR-26_0042";
        InputDisplay = IsScale ? "—" : "等待条码";
    }

    private void ReceiverChanged()
    {
        if (!IsReceiver) return;
        OnPropertyChanged(nameof(IdleLabel));
        OnPropertyChanged(nameof(CanSampleInput));
        OnPropertyChanged(nameof(CanChangeBinding));
        OnPropertyChanged(nameof(ReceiverSnippet));
        OnPropertyChanged(nameof(IsUdp));
        OnPropertyChanged(nameof(CanQuickStart));
    }

    partial void OnLoopbackOnlyChanged(bool value) => ReceiverChanged();
    partial void OnServerPortChanged(string value) => OnPropertyChanged(nameof(ReceiverSnippet));
    partial void OnScaleSerialActiveChanged(bool value) => ReceiverChanged();
    partial void OnInputSearchChanged(string value) => FilterInput();
    partial void OnIncludeScaleTimeChanged(bool value) => FormatScale();
    private void FilterInput()
    {
        string text = (InputSearch ?? "").Trim();
        InputRows = text.Length == 0 ? recentValues : recentValues.Where(x =>
            x.Display.Contains(text, StringComparison.OrdinalIgnoreCase) || x.Source.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public void RefreshInput(bool force = false)
    {
        if (incoming == null || !force && Incoming.Revision == inputRevision && ReceiverTab != 2) return;
        var view = Incoming.Snapshot();
        InputOnline = view.Sessions.Length.ToString();
        var sessionText = view.Sessions.Concat(view.Remotes).ToArray();
        if (!InputSessions.SequenceEqual(sessionText)) InputSessions = sessionText;
        if (view.Revision == inputRevision) return;
        inputRevision = view.Revision;
        InputCounter = view.Count.ToString("N0");
        InputSummary = $"已接收 {view.Count:N0} 条    ·    {view.Packets:N0} 帧    ·    {view.Sessions.Length} 个通道";
        recentValues = view.Values;
        FilterInput();
        bool latest = InputFrame == null || InputFrame == InputFrames.FirstOrDefault();
        var selected = InputFrame;
        InputFrames = view.Frames;
        InputFrame = latest || selected == null || !InputFrames.Contains(selected) ? InputFrames.FirstOrDefault() : selected;
        var last = recentValues.FirstOrDefault();
        InputDisplay = last?.Display ?? (IsScale ? "—" : "等待条码");
        InputSource = last?.Source ?? "—";
        InputTimestamp = last?.Received.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "—";
        if (!IsScale) return;
        var reading = last?.Reading;
        ScaleValue = reading?.Weight ?? 0;
        ScaleUnit = reading?.Unit ?? "kg";
        ScaleTare = reading == null ? "—" : $"{reading.Tare} {ScaleUnit}";
        ScaleState = last?.State ?? "等待数据";
        ScaleDetail = reading == null ? "" :
            $"{(reading.Suttle ? "净重" : "毛重")}    ·    {(reading.Symbol ? "负值" : "正值")}    ·    " +
            (reading.IsExpandOutput ? $"扩展输出    ·    {(reading.DataValid ? "有效" : "无效")}" : "标准输出");
        FormatScale();

        var points = view.Values.TakeWhile(row => row.Reading?.Unit == ScaleUnit).Take(160).Reverse().ToArray();
        ScaleWeights = points.Select(x => (double)x.Reading!.Weight).ToArray();
        ScaleTimes = points.Select(x => x.Received).ToArray();
    }

    private void FormatScale()
    {
        var sample = recentValues.FirstOrDefault();
        ScaleJson = sample?.Reading == null ? "" :
            (IncludeScaleTime ? sample.Received.ToString("yyyy-MM-dd HH:mm:ss.fff") + Environment.NewLine : "") + sample.Reading.Json();
    }

    [RelayCommand] private Task SampleInput() => !CanSampleInput ? Task.CompletedTask : Run(SendInput);
    private async Task SendInput()
    {
        await Incoming.SendSampleAsync(InputSample);
        RefreshInput(true);
        Host = "127.0.0.1";
        Port = ServerPort;
        IsConnected = true;
        Status = $"本机样例 · {Host}:{Port}";
        Log("本机接收  ·  " + InputDisplay);
    }

    private async Task StartReceiverDemo()
    {
        LoopbackOnly = true;
        if (IsScale) ServerTransportIndex = 0;
        await StartDemoServer();
        try
        {
            if (IsScale)
                foreach (string weight in new[] { "0.00", "2.12", "7.39", "12.85", "11.92", "12.40", "12.32" })
                    await Incoming.SendSampleAsync(weight);
            await SendInput();
        }
        catch { await StopSimulatorAsync(); throw; }
    }

    [RelayCommand]
    private Task AddInputRemote() => Run(async () =>
    {
        await Incoming.AddRemoteAsync(InputRemote, int.Parse(InputRemotePort));
        RefreshInput(true);
        Log($"已添加条码远端  ·  {InputRemote}:{InputRemotePort}");
    });

    [RelayCommand]
    private Task OpenScalePort() => Run(async () =>
    {
        if (CenterListener) throw new InvalidOperationException("请从设备列表单独打开托利多接收页使用串口。");
        await Incoming.StartSerialAsync(ScalePort);
        ScaleSerialActive = true;
        RefreshInput(true);
        Log("已打开串口  ·  " + ScalePort);
    });

    [RelayCommand]
    private Task CloseScalePort() => Run(async () =>
    {
        await StopScaleSerial();
        Log("已关闭称重串口。");
    });

    private async Task StopScaleSerial()
    {
        if (!ScaleSerialActive || incoming == null) return;
        await Incoming.StopSerialAsync();
        ScaleSerialActive = false;
        RefreshInput(true);
    }

    [RelayCommand]
    private void ApplyScaleLimit()
    {
        if (!double.TryParse(ScaleMaximum, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !double.IsFinite(value) || value is <= 0 or > 1e9)
        {
            HasError = true;
            Log("量程上限应大于 0 且不超过 10 亿。");
            return;
        }
        ScaleLimit = value;
        HasError = false;
        Log($"仪表和曲线量程已设为 {ScaleLimit} {ScaleUnit}");
    }

    [RelayCommand]
    private void ClearInput()
    {
        Incoming.Clear();
        RefreshInput(true);
        Log("已清空接收记录。");
    }
}
