using System.Collections.ObjectModel;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly ModbusService service = new();
    private CancellationTokenSource? polling;
    private Task? pollingTask;
    private XElement? imported;
    public string[] Formats { get; } = ["ABCD", "BADC", "CDAB", "DCBA"];
    public string[] AddressMappings { get; } = ModbusAddressMappings.Names;
    public string[] Types { get; } = ["Bool", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float", "Double", "String", "Hex"];
    public ObservableCollection<string> Logs { get; } = new();
    [ObservableProperty] private string host = "127.0.0.1";
    [ObservableProperty] private string port = "502";
    [ObservableProperty] private string station = "1";
    [ObservableProperty] private string connectTimeout = "5000";
    [ObservableProperty] private string receiveTimeout = "10000";
    [ObservableProperty] private int formatIndex = 2;
    [ObservableProperty] private int addressMappingIndex;
    [ObservableProperty] private bool addressZero = true;
    [ObservableProperty] private bool stringReverse;
    [ObservableProperty] private bool messageCheck = true;
    [ObservableProperty] private bool stationCheck = true;
    [ObservableProperty] private bool disable06;
    [ObservableProperty] private string broadcast = "";
    [ObservableProperty] private string batchLength = "";
    [ObservableProperty] private string address = "100";
    [ObservableProperty] private string dataType = "UInt16";
    [ObservableProperty] private string length = "1";
    [ObservableProperty] private string writeValue = "0";
    [ObservableProperty] private string result = "等待读取";
    [ObservableProperty] private string rawHex = "01 03 00 00 00 02";
    [ObservableProperty] private bool coreMessage = true;
    [ObservableProperty] private string interval = "500";
    [ObservableProperty] private string configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XbrCommunicationDemo", "modbus.xml");
    [ObservableProperty] private string status = "未连接";
    [ObservableProperty] private bool isConnected;
    [ObservableProperty] private bool isPolling;
    [ObservableProperty] private bool isBusy;
    public bool CanEditConnection => !IsConnected && !IsBusy && !closing;
    public bool CanOperate => !closing && IsConnected && !IsBusy && !IsPolling && !IsSearching && !IsMonitoring;
    public bool CanDisconnect => IsConnected && !IsBusy;
    partial void OnIsConnectedChanged(bool value)
    {
        connectionGeneration++;
        if (value) { LastBatchSource = ""; BatchInfo = "未读取"; }
        if (value && IsDelixi) ResetPower();
        if (value && IsDam) ResetTemperatures();
        if (IsMotor) MotorConnection(value);
        if (IsSiemensApi) ApiSessionChanged(value);
        Browser?.ConnectionChanged();
        if (!value) CipTags?.Reset();
        CompactConnection = value && (IsCipBrowser || IsRedis || IsKnx || IsSiemensApi || IsS7Plus || IsKuka || IsLsCpu);
        Kuka?.ConnectionChanged();
        OnPropertyChanged(nameof(CanFoldConnection));
        OnPropertyChanged(nameof(ConnectionSummary));
        OnPropertyChanged(nameof(ReadActions));
        OnPropertyChanged(nameof(WriteActions));
        if (!value) { CancelRepeatedWrite(); ReleasePair(); }
        Refresh();
    }
    partial void OnIsBusyChanged(bool value) => Refresh();
    partial void OnIsPollingChanged(bool value) { Refresh(); RefreshRepeats(); }
    private void Refresh() { CipTags?.Update(); Redis?.RefreshState(); Knx?.RefreshState(); Browser?.RefreshState(); Kuka?.RefreshState(); ReceiverChanged(); Terminal?.Requery(); OnPropertyChanged(nameof(CanQuickStart)); OnPropertyChanged(nameof(CanEditTable)); OnPropertyChanged(nameof(CanEditConnection)); OnPropertyChanged(nameof(CanOperate)); OnPropertyChanged(nameof(CanSubmitWrite)); OnPropertyChanged(nameof(CanDisconnect)); OnPropertyChanged(nameof(CanUseApi)); }
    private void Log(string value)
    {
        LastAction = value;
        Logs.Insert(0, DateTime.Now.ToString(ClockPattern) + value);
        while (Logs.Count > 500) Logs.RemoveAt(Logs.Count - 1);
        Journal?.Message(value, HasError ? JournalSeverity.ERROR : JournalSeverity.INFO);
    }
    private ConnectionOptions Options() => new() { Host = Host, Port = int.Parse(Port), Station = byte.Parse(Station), ConnectTimeout = int.Parse(ConnectTimeout), ReceiveTimeout = int.Parse(ReceiveTimeout), DataFormat = FormatIndex, AddressStartWithZero = AddressZero, StringReverse = StringReverse, CheckMessageId = MessageCheck, StationCheck = StationCheck, DisableFunctionCode06 = Disable06, BroadcastStation = string.IsNullOrWhiteSpace(Broadcast) ? -1 : int.Parse(Broadcast), WordReadBatchLength = string.IsNullOrWhiteSpace(BatchLength) ? 120 : int.Parse(BatchLength), AddressMapping = AddressMappings[AddressMappingIndex] };
    [ObservableProperty] private string lastAction = "就绪";
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool showLog = true;
    [ObservableProperty] private string elapsed = "—";
    private bool closing;
    private TaskCompletionSource? pending;
    private async Task Run(Func<Task> action)
    {
        if (IsBusy || closing) return;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending = completed;
        IsBusy = true;
        HasError = false;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try { await action(); }
        catch (Exception ex)
        {
            HasError = true;
            Result = ex.Message;
            Log(ex.Message);
            if (SelectedTab == ServerTab) AppendSimulationLog(ex.Message);
        }
        finally
        {
            Elapsed = $"{timer.Elapsed.TotalMilliseconds:F1} ms";
            IsBusy = false;
            pending = null;
            completed.TrySetResult();
        }
    }
    [RelayCommand] private void ClearLog() { Logs.Clear(); LastAction = "就绪"; HasError = false; }
    [RelayCommand] private void ToggleLog() => ShowLog = !ShowLog;
    [RelayCommand] private Task Connect() => Run(ConnectCore);
    private async Task ConnectCore()
    {
        if (Terminal != null) { await Terminal.StartAsync(); return; }
        if (IsReceiver) throw new InvalidOperationException("请在接收页启动服务。");
        if (Web != null) await Web.ConnectAsync();
        else if (Secs != null) await Secs.ConnectAsync();
        else if (Tightening != null) await Tightening.ConnectAsync();
        else if (Field!=null) await ConnectFieldAsync();
        else if (IsReader) await ConnectReader();
        else if (IsCjt) await Cjt.ConnectAsync(IsSerial, Host, int.Parse(Port), DeviceChannelOptions(), WaterOptions());
        else if (freedom != null) await freedom.ConnectAsync(Page.Key, Host, int.Parse(Port), DeviceChannelOptions());
        else if (Redis != null) await Redis.ConnectAsync();
        else if (Knx != null) await Knx.ConnectAsync();
        else if (IsIec)
        {
            await Iec.ConnectAsync(Host, int.Parse(Port), ushort.Parse(Station), int.Parse(ConnectTimeout), int.Parse(ReceiveTimeout));
            RefreshIec(true);
        }
        else if (IsMessaging) await Messenger.ConnectAsync(MessageOptions());
        else if (IsCnc)
            await Cnc.ConnectAsync(Host, int.Parse(Port), int.Parse(ConnectTimeout), int.Parse(ReceiveTimeout));
        else if (IsRobot)
        {
            await Controller.ConnectAsync(Robot!.Protocol, Host, int.Parse(Port), RobotUser, RobotPassword,
                int.Parse(ConnectTimeout), int.Parse(ReceiveTimeout));
        }
        else if (IsIndustrial)
        {
            var options = IndustrialOptions();
            if (IsMotor && MotorHardware && options.Motor is { } settings)
                options = options with { Motor = settings with { UseHardware = true } };
            try
            {
                await industrial.ConnectAsync(driverIndex, Host, int.Parse(Port), options,
                    IsDlt2007 ? MeterPassword : null, IsDlt2007 ? MeterOperator : null,
                    IsSiemensApi ? ApiUser : null, IsSiemensApi ? ApiPassword : null);
            }
            finally { if (IsSiemensApi) ApiPassword = ""; }
            Negotiated = industrial.Negotiated;
        }
        else await service.ConnectAsync(Options(), IsModbusUdp);
        if (HasClientTrace) ResetTraceAfterConnect();
        IsConnected = true;
        Status = Redis?.ShortConnection == true ? $"短连接就绪 · {Host}:{Port}" : IsHttp ? $"已启用 HTTP 客户端 · {Host}:{Port}" : IsHyundai ? $"监听中 · {Host}:{Port}" : UsingCom ? $"已连接 · {SerialName} · {BaudRate}" : $"已连接 · {Host}:{Port}";
        Log(Status);
        if (CipTags != null && (IsCipBrowser || SelectedTab == CipBrowserTab)) await CipTags.RefreshCore();
    }
    [RelayCommand] private Task Disconnect() => Run(DisconnectCore);
    private async Task DisconnectCore()
    {
        if (Terminal != null) { await Terminal.StopAsync(); return; }
        if (IsUtility) return;
        await StopTableAsync();
        await StopPollingAsync();
        if (Web != null) Web.Disconnect();
        else if (Secs != null) await Secs.Service.DisconnectAsync();
        else if (Tightening != null) await Tightening.DisconnectAsync();
        else if (IsReceiver) { if (incoming != null) await incoming.StopDemoAsync(); }
        else if (Field!=null) await Field.DisconnectAsync();
        else if (IsReader) { if (scanner != null) await scanner.DisconnectAsync(); }
        else if (instrument != null) await instrument.DisconnectAsync();
        else if (freedom != null) await freedom.DisconnectAsync();
        else if (Redis != null) await Redis.DisconnectAsync();
        else if (Knx != null) await Knx.DisconnectAsync();
        else if (IsIec) await Iec.DisconnectAsync();
        else if (IsMessaging) { await Messenger.DisconnectAsync(); ResetSubscriptions(); }
        else if (IsCnc) await Cnc.DisconnectAsync();
        else if (IsRobot) await Controller.DisconnectAsync();
        else if (IsIndustrial) await industrial.DisconnectAsync();
        else await service.DisconnectAsync();
        if (HasClientTrace) { TraceRecording = false; TracePaused = false; RefreshClientDisplay(); }
        IsConnected = false;
        if (IsRfid) ClearRfid();
        Negotiated = "";
        Status = "未连接";
        Log("连接已关闭");
    }
    [RelayCommand]
    private Task SendRaw() => Run(async () =>
    {
        Result = instrument != null ? await instrument.RawAsync(RawHex, CoreMessage) : freedom != null ? await freedom.RawAsync(RawHex) : IsIndustrial ? await industrial.RawAsync(RawHex, CoreMessage) : await service.RawAsync(RawHex, CoreMessage);
        Log($"报文响应 → {Result}");
    });
    [RelayCommand] private void SaveConfig() { try { var o = Options(); o.Validate(); var file = Path.GetFullPath(ConfigPath); Directory.CreateDirectory(Path.GetDirectoryName(file)!); if (File.Exists(file)) File.Copy(file, file + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak"); TableSnapshot().Save(ConfigurationStore.Save(o, imported)).Save(file); Log("配置已保存；消息号校验按原版不写入 XML。"); } catch (Exception ex) { Log(ex.Message); } }
    [RelayCommand] private void LoadConfig() { if (!CanEditConnection) return; try { var e = XElement.Load(ConfigPath); var o = ConfigurationStore.Load(e); var loadedTable = TableDefinition.Load(e); imported = e; ApplyTable(loadedTable); ApplyModbus(o); Log("单设备配置已加载"); } catch (Exception ex) { Log(ex.Message); } }
    private Task? closingTask;
    public Task CloseAsync() => closingTask ??= ShutdownCore();
    private async Task ShutdownCore()
    {
        closing = true;
        ReleasePair();
        cncTesting?.Cancel();
        cjtScan?.Cancel();
        Signals?.Dispose();
        LogTool?.Cancel();
        Field?.Dispose();
        Utility?.Cancel();
        Terminal?.Cancel();
        Redis?.Cancel();
        CipTags?.Cancel();
        Refresh();
        await StopSearch();
        if (pending != null) await pending.Task;
        try { await DisconnectCore(); }
        finally { try { await StopSimulatorAsync(); } finally { await StopScaleSerial(); } }
        MeterPassword = MeterOperator = RobotPassword = MessagePassword = "";
        searchCancellation?.Dispose();
        Utility?.Dispose();
        LogTool?.Dispose();
    }
}
