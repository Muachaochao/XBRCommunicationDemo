using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public FieldWorkspace? Field { get; private set; }
    public bool IsField => FieldDeviceService.KindOf(Page.Key) != null;
    private void InitializeField()
    {
        Field = new(this, FieldDeviceService.KindOf(Page.Key)!.Value);
        Port = ServerPort = FieldDeviceService.Port(Field.Kind).ToString();
        Station = ServerStation = "1";
        if (IsSerial)
        {
            PopulateSerialPorts();
            ApplySerial(SerialSettings.Defaults(Page.Key, SerialPorts.FirstOrDefault() ?? ""));
        }
    }

    private Task ConnectFieldAsync() => Field!.ConnectAsync(DeviceChannelOptions());

    private async Task DemoField()
    {
        await StartDemoServer();
        try
        {
            UseSimulatorAsClient();
            await ConnectCore();
            await Field!.TrySampleAsync();
        }
        catch
        {
            await DisconnectCore();
            await StopSimulatorAsync();
            throw;
        }
    }

    internal async Task FieldDisconnectedAsync(string reason)
    {
        if (closing || !IsConnected || IsBusy || Field == null) return;
        bool retry = Field.AutoReconnect && pairedServer == null && !IsServerRunning;
        await Run(DisconnectCore);
        if (closing) return;
        HasError = true;
        Log("传感器已断开 · " + reason);
        if (retry && !IsConnected) Field.ScheduleRetry();
    }

    internal bool CanRetryField => CanEditConnection && !closing;
}

public sealed record FieldHistory(int Number, string Time, string Action, string Result, string Cost);
public sealed record VibrationAxes(string Item, string X, string Y, string Z);

public sealed partial class FieldWorkspace : ObservableObject, IDisposable
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private bool refreshing;
    private int logNo;
    private long lastTrace = -1, lastExchange = -1, received, updates;
    private CancellationTokenSource? retrySource;
    private Func<Task>? write;
    public FieldDeviceService Service { get; } = new();
    public MainViewModel Owner { get; }
    public FieldDevice Kind { get; }
    public bool IsFan => Kind == FieldDevice.Fan;
    public bool IsLight => Kind == FieldDevice.Light;
    public bool IsVibration => Kind == FieldDevice.Vibration;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Actions), nameof(Server), nameof(Wire), nameof(SampleCode))]
    private int tab;
    public bool Actions => Tab == 0;
    public bool Server => Tab == 1;
    public bool Wire => Tab == 2;
    public bool SampleCode => Tab == 3;

    [ObservableProperty] private string code = "";
    [ObservableProperty] private string current = "等待读取";
    [ObservableProperty] private string lastReply = "—";
    [ObservableProperty] private string serverSummary = "未启动";
    [ObservableProperty] private string state = "在线 0   ·   已处理 0";
    [ObservableProperty] private string packets = "发送 0   ·   接收 0";
    [ObservableProperty] private string? confirmation;
    [ObservableProperty] private bool confirming;
    [ObservableProperty] private bool showHistory;
    [ObservableProperty] private bool pause;
    [ObservableProperty] private bool autoReconnect = true;
    [ObservableProperty] private string retry = "";
    [ObservableProperty] private bool waiting;
    [ObservableProperty] private ClientFrame[] frames = [];
    [ObservableProperty] private ClientFrame? pickedFrame;
    [ObservableProperty] private FieldExchange[] exchanges = [];
    public System.Collections.ObjectModel.ObservableCollection<FieldHistory> History { get; } = [];

    public FieldWorkspace(MainViewModel owner, FieldDevice kind)
    {
        Owner = owner;
        Kind = kind;
        Code = IsFan ? "var result = machine.ReadSpeedEmergency();" : IsLight ? "var read = lightSourceController.Read(1);" :
            "var status = client.SetReadStatus();";
        refresh.Tick += OnRefresh;
    }

    public async Task ConnectAsync(PlcOptions options)
    {
        CancelRetry();
        var address = IsLight ? 1 : int.Parse(Owner.Station);
        await Service.ConnectAsync(Kind, Owner.Host, int.Parse(Owner.Port), address, options);
        Current = "等待读取";
        LastReply = "—";
        LastLight = null;
        LiveSpeed = 0;
        FanResult = null;
        Emergency = Minimum = Maximum = "—";
        StatusValues = [];
        VibrationPlot = null;
        ReceivedPoints = 0;
        LastPoint = "等待实时数据";
        Temperature = Voltage = Seconds = "—";
        updates = received = 0;
        History.Clear();
        logNo = 0;
        lastTrace = -1;
        Frames = [];
        PickedFrame = null;
        refresh.Start();
        UpdateSnapshot();
    }

    public async Task DisconnectAsync()
    {
        CancelRetry();
        CancelWrite();
        await Service.DisconnectAsync();
        if (!Owner.IsServerRunning) refresh.Stop();
    }

    public async Task StartServerAsync(int port)
    {
        Owner.LoopbackOnly = true;
        Owner.ServerTransportIndex = 0;
        await Service.Simulator.StartAsync(Kind, port, IsLight ? 1 : int.Parse(Owner.ServerStation));
        lastExchange = -1;
        refresh.Start();
        UpdateSnapshot();
    }

    public async Task StopServerAsync()
    {
        await Service.Simulator.StopAsync();
        if (!Owner.IsConnected && !Waiting) refresh.Stop();
        State = "已停止";
        ServerSummary = "模拟服务已关闭";
    }

    public async Task TrySampleAsync()
    {
        if (IsLight) await ReadLight();
        else if (IsFan) for (int type = 0; type < 3; type++) await ReadSpeed(type);
        else
        {
            await SendSensor("status");
            await SendSensor("actual");
            var timeout = Stopwatch.StartNew();
            while (timeout.ElapsedMilliseconds < 7500)
            {
                UpdateSnapshot();
                if (ReceivedPoints >= FieldSimulator.BurstSize && StatusValues.Length > 0) return;
                await Task.Delay(20);
            }
            throw new TimeoutException("未能收到完整的模拟采样。");
        }
    }

    private void Record(string action, string result, string snippet, long start)
    {
        Code = snippet;
        Current = result;
        LastReply = $"{DateTime.Now:HH:mm:ss.fff}   ·   {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms";
        Owner.ToolMessage(action + " · " + result);
        if (History.Count >= 200) History.RemoveAt(History.Count - 1);
        History.Insert(0, new(++logNo, DateTime.Now.ToString("HH:mm:ss.fff"), action, result, $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms"));
    }

    [RelayCommand]
    private Task Execute(string name) => !Owner.CanOperate || Confirming ? Task.CompletedTask :
        Owner.RunTool(() => name switch
        {
            "read-light" => ReadLight(),
            "emergency" => ReadSpeed(0),
            "min" => ReadSpeed(1),
            "max" => ReadSpeed(2),
            "status" or "actual" => SendSensor(name),
            "light" or "control" or "station" or "interval" => PrepareWrite(name),
            _ => throw new ArgumentException("操作无效。")
        });

    private Task PrepareWrite(string name)
    {
        var endpoint = Owner.UsingCom ? Owner.SerialName : $"{Owner.Host}:{Owner.Port}";
        switch (name)
        {
            case "light":
                var setup = new LightSetup((byte)(ColorIndex + 1), Byte(Brightness), Byte(Level), (byte)ModeIndex, Byte(Address), Byte(Width), Byte(WriteChannel));
                Confirmation = $"向 {endpoint} 的通道 {setup.Channel} 写入{Colors[ColorIndex]}，亮度 {setup.Brightness}，模式 {Modes[ModeIndex]}？";
                write = () => WriteLight(setup);
                break;
            case "control":
                int speed = Whole(Speed);
                bool run = RunFan, emergency = EmergencyMode;
                Confirmation = $"向 {endpoint} 的 {Owner.Station} 号风机发送{(run ? "运行" : "停止")}指令，设定转速 {speed} rpm" + (emergency ? "，并切换应急模式。" : "。");
                write = () => ControlFan(run, emergency, speed);
                break;
            case "station":
                var station = Byte(NewStation);
                Confirmation = $"将 {endpoint} 的站号从 {Owner.Station} 改为 {station}？";
                write = () => SetStation(station);
                break;
            default:
                int sec = Whole(Interval);
                if (sec <= 0) throw new ArgumentException("时间间隔必须大于零。");
                Confirmation = $"将 {endpoint} 的状态发送间隔设为 {sec} 秒？";
                write = () => SendSensor("interval", sec);
                break;
        }
        Confirming = true;
        return Task.CompletedTask;
    }

    private static int Whole(decimal value) => decimal.Truncate(value) == value ? checked((int)value) : throw new ArgumentException("请输入整数。");
    private static byte Byte(decimal value) => checked((byte)Whole(value));
    [RelayCommand] private void CancelWrite() { write = null; Confirming = false; Confirmation = null; }
    [RelayCommand]
    private Task ConfirmWrite()
    {
        var send = write;
        CancelWrite();
        return Owner.CanOperate && send != null ? Owner.RunTool(send) : Task.CompletedTask;
    }
    partial void OnTabChanged(int value) { CancelWrite(); UpdateSnapshot(); }

    public string[] Colors { get; } = ["红色", "绿色", "蓝色", "白色"];
    public string[] Modes { get; } = ["延时常亮", "通道一频闪", "通道二频闪", "通道一二频闪", "普通常亮", "关闭"];
    [ObservableProperty] private decimal readChannel = 1;
    [ObservableProperty] private decimal writeChannel = 1;
    [ObservableProperty] private int colorIndex;
    [ObservableProperty] private int modeIndex;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SliderLevel))] private decimal brightness;
    public double SliderLevel
    {
        get => (double)Brightness;
        set => Brightness = (decimal)Math.Clamp(Math.Round(value), 0, 255);
    }
    [ObservableProperty] private decimal level = 1;
    [ObservableProperty] private decimal address;
    [ObservableProperty] private decimal width = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLight), nameof(LightText), nameof(LightParameters))]
    private LightSetup? lastLight;
    public bool HasLight => LastLight != null;
    public string LightText => LastLight is { } r ? $"通道 {r.Channel}   ·   {(r.Color is >= 1 and <= 4 ? Colors[r.Color - 1] : r.Color.ToString())}   ·   {(r.Mode < Modes.Length ? Modes[r.Mode] : r.Mode.ToString())}" : "等待读取";
    public string LightParameters => LastLight is { } r ? $"亮度 {r.Brightness}     等级 {r.Level}     地址 {r.Address}     脉宽 {r.Width}" : "—";

    private async Task ReadLight()
    {
        var begin = Stopwatch.GetTimestamp();
        byte channel = Byte(ReadChannel);
        LastLight = await Service.ReadLightAsync(channel);
        Record("读取光源", LightText, $"var read = lightSourceController.Read({channel});", begin);
    }
    [RelayCommand]
    private void CopyLight()
    {
        if (LastLight is not { } r) return;
        ColorIndex = Math.Clamp(r.Color - 1, 0, 3);
        ModeIndex = Math.Clamp((int)r.Mode, 0, 5);
        Brightness = r.Brightness;
        Level = r.Level;
        Address = r.Address;
        Width = r.Width;
        WriteChannel = r.Channel;
    }
    private async Task WriteLight(LightSetup data)
    {
        var begin = Stopwatch.GetTimestamp();
        await Service.WriteLightAsync(data);
        Record("光源写入", $"通道 {data.Channel}  ·  已写入，请读取核对",
            "using HslCommunication.Instrument.Light;\n\nvar data = new ShineInLightData\n{\n" +
            $"    Channel = {data.Channel}, Color = {data.Color}, Light = {data.Brightness}, LightDegree = {data.Level},\n" +
            $"    WorkMode = {data.Mode}, Address = {data.Address}, PulseWidth = {data.Width}\n" +
            "};\nvar result = lightSourceController.Write(data);", begin);
    }

    [ObservableProperty] private string emergency = "—";
    [ObservableProperty] private string minimum = "—";
    [ObservableProperty] private string maximum = "—";
    [ObservableProperty] private decimal newStation = 2;
    [ObservableProperty] private decimal speed = 100;
    [ObservableProperty] private bool runFan = true;
    [ObservableProperty] private bool emergencyMode;
    [ObservableProperty] private double liveSpeed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FanText))]
    private FanReply? fanResult;
    public string FanText => FanResult?.Text ?? "调速后显示风机返回的运行与异常状态。";

    private async Task ReadSpeed(int type)
    {
        var begin = Stopwatch.GetTimestamp();
        string reading = (await Service.FanSpeedAsync(type)).ToString();
        if (type == 0) Emergency = reading;
        if (type == 1) Minimum = reading;
        if (type == 2) Maximum = reading;
        string op = new[] { "Emergency", "Min", "Max" }[type];
        Record(new[] { "应急模式速度", "最低转速", "最高转速" }[type], reading + " rpm", $"var read = machine.ReadSpeed{op}();", begin);
    }
    private async Task ControlFan(bool run, bool emergency, int speed)
    {
        var begin = Stopwatch.GetTimestamp();
        FanResult = await Service.ControlFanAsync(run, emergency, speed);
        LiveSpeed = FanResult.Speed;
        Record("调速", $"{(FanResult.Running ? "运行" : "停止")} · {FanResult.Speed} rpm",
            $"var state = machine.ControlSpeed({run.ToString().ToLowerInvariant()}, {emergency.ToString().ToLowerInvariant()}, {speed});", begin);
    }
    private async Task SetStation(byte station)
    {
        var begin = Stopwatch.GetTimestamp();
        await Service.StationAsync(station);
        Owner.Station = station.ToString();
        if (Owner.IsServerRunning && Owner.Port == Owner.ServerPort && Owner.Host == "127.0.0.1") Owner.ServerStation = Owner.Station;
        Record("设置站号", Owner.Station, $"var result = machine.SetStation({station});", begin);
    }

    [ObservableProperty] private decimal interval = 2;
    [ObservableProperty] private string temperature = "—";
    [ObservableProperty] private string voltage = "—";
    [ObservableProperty] private string seconds = "—";
    [ObservableProperty] private string lastPoint = "等待实时数据";
    [ObservableProperty] private long receivedPoints;
    [ObservableProperty] private VibrationAxes[] statusValues = [];
    [ObservableProperty] private SignalPlot? vibrationPlot;

    private async Task SendSensor(string action, int seconds = 0)
    {
        long begin = Stopwatch.GetTimestamp();
        string method;
        if (action == "status") { await Service.StatusAsync(); method = "SetReadStatus()"; }
        else if (action == "actual") { await Service.StreamAsync(); method = "SetReadActual()"; }
        else { await Service.IntervalAsync(seconds); method = $"SetReadStatusInterval({seconds})"; }
        Record(action == "status" ? "读取状态" : action == "actual" ? "读取实时加速度" : "设置时间",
            "命令已发送", $"var send = client.{method};", begin);
    }

    [RelayCommand] private void ClearFrames() { Service.Traffic.Clear(); lastTrace = -1; UpdateSnapshot(); }
    [RelayCommand] private void ClearHistory() => History.Clear();
    public void UpdateSnapshot()
    {
        if (Owner.IsServerRunning && (Server || IsFan))
        {
            var state = Service.Simulator.Snapshot();
            State = $"在线 {state.Clients}   ·   已处理 {state.Count} 条请求";
            ServerSummary = state.Summary;
            if (IsFan) Owner.ServerStation = state.Station.ToString();
            if (lastExchange != state.Count)
            {
                lastExchange = state.Count;
                Exchanges = state.Exchanges;
            }
        }
        if (Pause) return;
        if (Wire && Service.Traffic.Revision != lastTrace)
        {
            var data = Service.Traffic.Snapshot();
            lastTrace = data.Revision;
            Packets = $"TX {data.Tx:N0}    RX {data.Rx:N0}   ·   保留 {data.Items.Length} 条";
            var number = PickedFrame?.No;
            Frames = data.Items;
            PickedFrame = Frames.FirstOrDefault(f => f.No == number) ?? Frames.FirstOrDefault();
        }
        if (!IsVibration) return;
        var snap = Service.Snapshot(received);
        if (snap.Status is { } r && updates != snap.Updates)
        {
            updates = snap.Updates;
            StatusValues = [
                new("加速度",r.AccX.ToString(),r.AccY.ToString(),r.AccZ.ToString()),
                new("速度",r.SpeedX.ToString(),r.SpeedY.ToString(),r.SpeedZ.ToString()),
                new("位移",r.OffsetX.ToString(),r.OffsetY.ToString(),r.OffsetZ.ToString())];
            Temperature = $"{r.Temperature:0.##} °C";
            Voltage = $"{r.Voltage:0.##} V";
            Seconds = $"{r.Seconds} s";
        }
        if (snap.Recent.Length > 0)
        {
            ReceivedPoints = received = snap.Received;
            var points = snap.Recent;
            var p = points[^1];
            LastPoint = $"X  {p.X:G6}     Y  {p.Y:G6}     Z  {p.Z:G6}";
            VibrationPlot = new(points.Select(v => v.Number.ToString()).ToArray(),
                new SignalTrace("加速度 X", points.Select(v => (double)v.X).ToArray(), "#3685FF"),
                new SignalTrace("加速度 Y", points.Select(v => (double)v.Y).ToArray(), "#13A686"),
                new SignalTrace("加速度 Z", points.Select(v => (double)v.Z).ToArray(), "#ED9445"));
        }
    }

    internal void ScheduleRetry()
    {
        CancelRetry();
        var source = new CancellationTokenSource();
        retrySource = source;
        Waiting = true;
        _ = RetryConnectionAsync(source);
    }

    private async Task RetryConnectionAsync(CancellationTokenSource source)
    {
        // Network recovery must keep time independently of plot refresh and hidden tabs.
        var destination = (Owner.Host, Owner.Port, Owner.Station);
        var timer = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                source.Token.ThrowIfCancellationRequested();
                if (!Owner.CanRetryField || !AutoReconnect || destination != (Owner.Host, Owner.Port, Owner.Station)) return;
                var remaining = TimeSpan.FromSeconds(10) - timer.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                Retry = $"{Math.Ceiling(remaining.TotalSeconds)} 秒后重连";
                await Task.Delay(remaining > TimeSpan.FromMilliseconds(250) ? TimeSpan.FromMilliseconds(250) : remaining, source.Token);
            }
            CancelRetry();
            await Owner.ConnectCommand.ExecuteAsync(null);
            if (Owner.CanRetryField && AutoReconnect && !Owner.IsConnected &&
                destination == (Owner.Host, Owner.Port, Owner.Station)) ScheduleRetry();
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) { Owner.HasError = true; Owner.LastAction = ex.Message; }
        finally
        {
            if (retrySource == source) CancelRetry();
            source.Dispose();
        }
    }

    [RelayCommand]
    private void CancelRetry()
    {
        var source = retrySource;
        retrySource = null;
        Retry = "";
        Waiting = false;
        source?.Cancel();
    }

    partial void OnAutoReconnectChanged(bool value) { if (!value) CancelRetry(); }

    private async void OnRefresh(object? sender, EventArgs args)
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            if (Owner.IsConnected && IsVibration && Service.Offline)
            {
                await Owner.FieldDisconnectedAsync(Service.LastNetworkError);
                return;
            }
            if (Actions || Server || Wire) UpdateSnapshot();
        }
        catch (Exception ex) { Owner.HasError = true; Owner.LastAction = ex.Message; }
        finally { refreshing = false; }
    }
    public void Dispose() { CancelRetry(); refresh.Stop(); refresh.Tick -= OnRefresh; CancelWrite(); }
}
