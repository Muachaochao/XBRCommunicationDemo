using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed record AxisReading(string Axis, string Value);

public partial class MainViewModel
{
    public RobotDefinition? Robot { get; private set; }
    public bool IsRobot => Robot != null;
    public bool IsAbb => Robot?.Protocol == RobotProtocol.AbbWeb;
    public bool IsKuka => Robot?.Protocol is RobotProtocol.KukaProxy or RobotProtocol.KukaTcp;
    public bool IsYrcUdp => Robot?.Protocol == RobotProtocol.YrcUdp;
    public bool CanWriteVariable => IsKuka || IsYrcUdp;
    public bool IsHyundai => Robot?.Protocol == RobotProtocol.Hyundai;
    public bool IsTelemetry => IsHyundai || Robot?.Protocol is RobotProtocol.Efort or RobotProtocol.EfortPrevious;
    public bool HasRobotUnit => IsRobot && !IsKuka && !IsTelemetry;
    public string EndpointLabel => IsHyundai ? "本地监听地址" : "主机地址";
    public string ActiveLabel => IsHttp ? "已启用" : "已连接";
    public string ConnectLabel => IsKnx ? "启动系统" : IsHttp ? "启用客户端" : IsHyundai ? "开始接收" : "连接设备";
    public string DisconnectLabel => IsHttp ? "关闭客户端" : IsHyundai ? "停止接收" : "断开连接";
    public bool HasPose => RobotPose.Length != 0;
    public bool HasJoints => RobotJoints.Length != 0;
    [ObservableProperty] private string poseSummary = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPose))] private AxisReading[] robotPose = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasJoints))] private AxisReading[] robotJoints = [];
    public string RobotUnitLabel => IsAbb ? "机械单元" : Robot?.Protocol == RobotProtocol.YamahaRcx ? "I/O 编号" : IsYrcUdp ? "索引 / 轴组" : "索引 / 坐标系";
    public string VariableHint => IsKuka ? "本机联调可读写 R1。现场写入前请确认目标和值。"
        : "变量格式为 B000、I000、D000、R000 或 S000。现场写入前请确认目标和值。";
    private RobotService? robotService;
    private RobotService Controller => robotService ?? throw new InvalidOperationException("请先打开机器人设备。");
    public RobotRequest[] RobotRequests => Robot == null ? [] : RobotService.Requests(Robot.Protocol);
    public string RobotAddressLabel => IsAbb ? "查询标识 / 地址" : IsKuka ? "变量名称" : "查询命令";
    public string RobotSimulationHint => IsHyundai ? "本机联调收发 UDP 位姿样本。接收现场数据时，请填写本机 IPv4 地址并点开始接收。此页不下发运动指令。"
        : IsAbb
        ? "本机 RWS 服务使用原版示例的状态数据。账号或口令留空时会为本次联调生成临时值。"
        : IsYrcUdp ? "本机 UDP 变量区按类型和索引独立存储，可在客户端写入 I000 并回读。"
        : IsKuka ? "本机使用独立的变量表。可以改写 R1，再从客户端读取验证。"
        : "本机服务返回预设的状态和坐标数据，仅用于通信调试。";

    [ObservableProperty] private int robotTab;
    [ObservableProperty] private int robotIndex;
    [ObservableProperty] private string robotUser = "";
    [ObservableProperty] private string robotPassword = "";
    [ObservableProperty] private string robotUnit = "ROB_1";
    [ObservableProperty] private string writeVariable = "R1";
    [ObservableProperty] private string robotValue = "25";
    [ObservableProperty] private string localVariable = "R1";
    [ObservableProperty] private string variableValue = "10";

    partial void OnRobotIndexChanged(int value)
    {
        if (value >= 0 && value < RobotRequests.Length) Address = RobotRequests[value].Address;
    }
    partial void OnRobotTabChanged(int value) => SelectedTab = value == 1 ? ServerTab : 0;

    private void InitializeRobot()
    {
        robotService = new();
        robotService.Simulator.Message += message => Dispatcher.UIThread.Post(() =>
        {
            if (!closing) AppendSimulationLog(message);
        });
        Host = "127.0.0.1";
        Port = Robot!.Port.ToString();
        ServerPort = IsAbb ? "18080" : Port;
        if (!IsAbb) RobotUnit = Robot.Protocol == RobotProtocol.Yrc1000 ? "000" : "1";
        if (IsTelemetry)
        {
            Interval = "1000";
            if (IsHyundai) ServerTransportIndex = 1;
            else ConnectTimeout = "2000";
        }
        if (IsYrcUdp)
        {
            ServerTransportIndex = 1;
            WriteVariable = "I000";
        }
        if (IsKuka) InitializeKuka();
        Address = RobotRequests[0].Address;
        DataType = "String";
        RobotTab = Page.IsServer ? 1 : 0;
    }

    private async Task StartRobotServer(int port)
    {
        if (IsAbb)
        {
            if (string.IsNullOrWhiteSpace(RobotUser)) RobotUser = "XBR";
            if (string.IsNullOrEmpty(RobotPassword)) RobotPassword = Guid.NewGuid().ToString("N");
        }
        await Controller.Simulator.StartAsync(Robot!.Protocol, port, RobotUser, RobotPassword);
        ServerPort = Controller.Simulator.Port.ToString();
    }

    private async Task StartRobotDemo()
    {
        try
        {
            ServerPort = "0";
            await StartServerCore();
            UseSimulatorAsClient();
            await ConnectCore();
            await ReadRobotCore();
        }
        catch
        {
            await DisconnectCore();
            await StopSimulatorAsync();
            throw;
        }
    }

    [RelayCommand] private Task ReadRobot() => Run(ReadRobotCore);
    private async Task ReadRobotCore()
    {
        var key = Address.Trim();
        Result = await ReadRobotVariable(key);
        if (Controller.Coordinates is { } data)
        {
            string[] labels = ["X", "Y", "Z", "Rx", "Ry", "Rz"];
            RobotPose = data.Pose.Select((v, i) => new AxisReading(labels[i], v.ToString("0.###"))).ToArray();
            RobotJoints = data.Joints.Select((v, i) => new AxisReading("J" + (i + 1), v.ToString("0.###"))).ToArray();
            PoseSummary = data.Summary;
        }
        Log($"读取 {key} · {Result.Length} 个字符");
    }

    [RelayCommand]
    private void StartRobotRefresh()
    {
        if (!CanOperate || !IsTelemetry && !IsKuka) return;
        if (!int.TryParse(Interval, out var delay) || delay < 50)
        {
            HasError = true;
            Log("刷新间隔至少 50 ms。");
            return;
        }
        polling?.Dispose();
        polling = new();
        IsPolling = true;
        HasError = false;
        pollingTask = RefreshRobotAsync(delay, polling.Token);
    }

    private async Task RefreshRobotAsync(int delay, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                if (Kuka != null) await Kuka.ReadOverviewAsync(Controller, token);
                else await ReadRobotCore();
                Elapsed = $"{timer.Elapsed.TotalMilliseconds:F1} ms";
                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { HasError = true; Log("刷新停止 · " + ex.Message); }
        finally { IsPolling = false; }
    }

    [RelayCommand]
    private Task WriteRobot() => Run(async () =>
    {
        string key = WriteVariable.Trim();
        await WriteRobotVariable(key, RobotValue);
        Result = await ReadRobotVariable(key);
        Log($"写入并回读 {key} → {Result}");
    });

    [RelayCommand]
    private Task ReadLocalVariable() => Run(() =>
    {
        VariableValue = Controller.Simulator.GetVariable(LocalVariable);
        AppendSimulationLog($"本机变量 {LocalVariable} → {VariableValue}");
        return Task.CompletedTask;
    });
    [RelayCommand]
    private Task WriteLocalVariable() => Run(() =>
    {
        Controller.Simulator.SetVariable(LocalVariable, VariableValue);
        AppendSimulationLog($"已设置本机变量 {LocalVariable}");
        return Task.CompletedTask;
    });
    [RelayCommand]
    private void ResetVariables()
    {
        Controller.Simulator.Reset();
        if (Kuka != null) Kuka.ProgramState = "未启动";
        LocalVariable = "R1";
        VariableValue = Controller.Simulator.GetVariable(LocalVariable);
        AppendSimulationLog("已恢复默认变量");
    }
}
