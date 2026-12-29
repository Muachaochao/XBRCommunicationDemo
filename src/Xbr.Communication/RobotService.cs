using HslCommunication;
using HslCommunication.Core.Net;
using HslCommunication.Robot.ABB;
using HslCommunication.Robot.KUKA;
using HslCommunication.Robot.EFORT;
using HslCommunication.Robot.YASKAWA;
using HslCommunication.Robot.YAMAHA;

namespace Xbr.Communication;

public enum RobotProtocol { KukaProxy, KukaTcp, AbbWeb, Yrc1000, YrcUdp, YamahaRcx, Efort, EfortPrevious, Hyundai }

public sealed record RobotDefinition(RobotProtocol Protocol, string Title, int Port)
{
    public static RobotDefinition? ForPage(string form) => form switch
    {
        "FormEfort" => new(RobotProtocol.Efort, "EFORT ER7 · 新版", 8008),
        "FormEfortPrevious" => new(RobotProtocol.EfortPrevious, "EFORT ER7 · 旧版", 8008),
        "FormHyundaiUdp" => new(RobotProtocol.Hyundai, "现代机器人 UDP", 8000),
        "FormKuka" => new(RobotProtocol.KukaProxy, "KUKA 变量代理", 7000),
        "FormKukaTcp" => new(RobotProtocol.KukaTcp, "KUKA TCP", 9999),
        "FormYRC1000" => new(RobotProtocol.Yrc1000, "安川 YRC1000", 80),
        "FormYRCHighEthernet" => new(RobotProtocol.YrcUdp, "安川高速以太网", 10040),
        "FormYamahaRCX" => new(RobotProtocol.YamahaRcx, "雅马哈 RCX", 5000),
        "FormABBWebApi" or "FormAbbServer" => new(RobotProtocol.AbbWeb, "ABB Robot Web Services", 80),
        _ => null
    };
}

public sealed record RobotRequest(string Name, string Address);

public sealed partial class RobotService
{
    // Commands mirror FormABBWebApi and the two KUKA variable clients. Never issue a motion command.
    public static readonly RobotRequest[] AbbRequests =
    [
        new("控制器状态", "ctrlstate"), new("运行模式", "opmode"), new("速度倍率", "speedratio"),
        new("机械单元", "mechunits"), new("关节坐标", "jointtarget"), new("末端位姿", "robtarget"),
        new("运动错误状态", "errorstate"), new("系统信息", "system"), new("RAPID 执行状态", "execution"),
        new("RAPID 任务", "tasks"), new("伺服使能", "servo"), new("事件日志", "log"),
        new("数字量输入", "ioin"), new("数字量输出", "ioout"), new("自定义地址", "")
    ];
    public static readonly RobotRequest[] KukaRequests =
    [
        new("运行模式", "$MODE_OP"), new("程序倍率", "$OV_PRO"), new("点动倍率", "$OV_JOG"),
        new("当前轴位置", "$AXIS_ACT"), new("实际位置", "$POS_ACT"), new("当前工具", "$ACT_TOOL"),
        new("输出位 1", "$OUT[1]"), new("用户变量", "R1"), new("自定义变量", "")
    ];
    private readonly SemaphoreSlim gate = new(1, 1);
    private NetworkDoubleBase? tcp;
    private ABBWebApiClient? abb;
    public RobotSimulator Simulator { get; } = new();

    public Task ConnectAsync(RobotProtocol protocol, string host, int port, string user, string password, int connectTimeout, int receiveTimeout) =>
        gate.LockAsync(() => Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 || connectTimeout <= 0 || receiveTimeout <= 0)
                throw new ArgumentException("请检查主机、端口和超时时间。");
            DisconnectCore();
            if (protocol == RobotProtocol.Hyundai)
            {
                ListenHyundai(host, port, receiveTimeout);
                return;
            }
            if (protocol == RobotProtocol.AbbWeb)
            {
                var next = new ABBWebApiClient(host, port, user, password) { Timeout = receiveTimeout };
                // RWS has no persistent TCP session. Authenticate with a read-only state query.
                DeviceValues.Check(next.GetCtrlState());
                abb = next;
                return;
            }
            if (protocol == RobotProtocol.YrcUdp)
            {
                var next = new YRCHighEthernet(host, port) { ReceiveTimeout = receiveTimeout };
                DeviceValues.Check(next.ReadStats());
                yrcUdp = next;
                return;
            }
            if (protocol == RobotProtocol.YamahaRcx)
            {
                var next = new YamahaRCX(host, port) { ConnectTimeOut = connectTimeout, ReceiveTimeOut = receiveTimeout };
                try { DeviceValues.Check(next.ConnectServer()); rcx = next; }
                catch { next.ConnectClose(); throw; }
                return;
            }
            NetworkDoubleBase transport = protocol switch
            {
                RobotProtocol.Efort => new ER7BC10(host, port),
                RobotProtocol.EfortPrevious => new ER7BC10Previous(host, port),
                RobotProtocol.Yrc1000 => new YRC1000TcpNet(host, port),
                RobotProtocol.KukaProxy => new KukaAvarProxyNet(host, port),
                _ => new KukaTcpNet(host, port)
            };
            transport.ConnectTimeOut = connectTimeout;
            transport.ReceiveTimeOut = receiveTimeout;
            try { DeviceValues.Check(transport.ConnectServer()); tcp = transport; }
            catch { transport.ConnectClose(); throw; }
        }));

    public Task<string> ReadAsync(string key, string unit = "ROB_1") => gate.LockAsync(() => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("请填写变量名或请求地址。");
        if (hyundai != null) return HyundaiResult(key);
        if (abb is { } web)
        {
            if (key == "mechunits") return string.Join(Environment.NewLine, Value(web.GetMechunits()));
            var result = key switch
            {
                "ctrlstate" => web.GetCtrlState(),
                "opmode" => web.GetOperationMode(),
                "speedratio" => web.GetSpeedRatio(),
                "jointtarget" => web.GetJointTarget(unit),
                "robtarget" => web.GetRobotTarget(unit),
                "errorstate" => web.GetErrorState(),
                "system" => web.GetSystem(),
                "execution" => web.GetRapidExecution(),
                "tasks" => web.GetRapidTasks(),
                "servo" => web.GetServoEnable(),
                "log" => web.GetLog(10),
                "ioin" => web.GetIOIn(),
                "ioout" => web.GetIOOut(),
                _ => web.ReadString(key)
            };
            return Value(result);
        }
        if (rcx != null) return YamahaQuery(rcx, key, unit);
        if (yrcUdp != null) return YrcUdpQuery(yrcUdp, key, unit);
        return tcp switch
        {
            ER7BC10 robot => EfortResult(Value(robot.ReadEfortData()), key),
            ER7BC10Previous robot => EfortResult(Value(robot.ReadEfortData()), key),
            YRC1000TcpNet yrc => YrcQuery(yrc, key, unit),
            KukaAvarProxyNet proxy => Value(proxy.ReadString(key)),
            KukaTcpNet controller => Value(controller.ReadString(key)).TrimEnd('\r', '\n'),
            _ => throw new InvalidOperationException("请先连接机器人。")
        };
    }));

    public Task WriteAsync(string name, string value) => gate.LockAsync(() => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请填写变量名。");
        if (yrcUdp != null) { YrcUdpWrite(yrcUdp, name, value); return; }
        if (abb != null || rcx != null || hyundai != null || tcp is YRC1000TcpNet or ER7BC10 or ER7BC10Previous) throw new InvalidOperationException("该控制器状态页仅提供查询。");
        var result = tcp switch
        {
            KukaAvarProxyNet proxy => proxy.Write(name, value),
            KukaTcpNet controller => controller.Write(name, value),
            _ => throw new InvalidOperationException("请先连接机器人。")
        };
        DeviceValues.Check(result);
    }));

    public Task DisconnectAsync() => gate.LockAsync(() => Task.Run(DisconnectCore));
    private void DisconnectCore()
    {
        if (!usingSimulator) hyundai?.Dispose();
        hyundai = null;
        usingSimulator = false;
        Coordinates = null;
        var previous = tcp;
        tcp = null;
        abb = null;
        previous?.ConnectClose();
        rcx?.ConnectClose();
        rcx = null;
        yrcUdp = null;
    }
    private static T Value<T>(OperateResult<T> result) { DeviceValues.Check(result); return result.Content; }
}
