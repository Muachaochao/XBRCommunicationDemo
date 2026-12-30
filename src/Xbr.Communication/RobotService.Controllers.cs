using System.Globalization;
using System.Text;
using System.Text.Json;
using HslCommunication.Robot.YAMAHA;
using HslCommunication.Robot.YASKAWA;

namespace Xbr.Communication;

public sealed partial class RobotService
{
    private YRCHighEthernet? yrcUdp;
    private YamahaRCX? rcx;
    public static readonly RobotRequest[] YrcRequests =
    [
        new("报警信息", "RALARM"), new("关节脉冲", "RPOSJ"), new("当前位置", "RPOSC"),
        new("控制器状态", "RSTATS"), new("当前作业", "RJSEQ"), new("字节变量 B", "B"),
        new("整数变量 I", "I"), new("双整数变量 D", "D"), new("实数变量 R", "R"), new("字符串变量 S", "S")
    ];
    public static readonly RobotRequest[] YrcUdpRequests =
    [
        new("控制器状态", "RSTATS"), new("当前位置", "POSE"), new("作业信息", "RJSEQ"),
        new("系统信息", "SYSTEM"), new("各轴扭矩", "TORQUE"), new("位置变量 P", "P"),
        new("字节变量 B", "B"), new("整数变量 I", "I"), new("双整数变量 D", "D"),
        new("实数变量 R", "R"), new("字符串变量 S", "S")
    ];
    public static readonly RobotRequest[] YamahaRequests =
    [
        new("电机状态", "MOTOR"), new("运行模式", "MODE"), new("急停状态", "EMG"),
        new("各轴坐标", "WHERE"), new("数字量输入", "DI"), new("数字量输出", "DO")
    ];
    public static RobotRequest[] Requests(RobotProtocol protocol) => protocol switch
    {
        RobotProtocol.Efort or RobotProtocol.EfortPrevious => EfortRequests,
        RobotProtocol.Hyundai => HyundaiRequests,
        RobotProtocol.AbbWeb => AbbRequests,
        RobotProtocol.Yrc1000 => YrcRequests,
        RobotProtocol.YrcUdp => YrcUdpRequests,
        RobotProtocol.YamahaRcx => YamahaRequests,
        RobotProtocol.KukaProxy => KukaProxyRequests,
        _ => KukaRequests
    };

    private static string Render(object data) => JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
    private static string YrcQuery(YRC1000TcpNet robot, string key, string unit) => key switch
    {
        "RALARM" => Value(robot.ReadALARM()),
        "RPOSJ" => Value(robot.ReadPOSJ()),
        "RPOSC" => Render(Value(robot.ReadPOSC(int.Parse(unit), true))),
        "RSTATS" => Render(Value(robot.ReadStats())),
        "RJSEQ" => Value(robot.ReadJSeq()),
        "B" => Value(robot.ReadByteVariable(Index(unit))),
        "I" => Value(robot.ReadIntegerVariable(Index(unit))),
        "D" => Value(robot.ReadDoubleIntegerVariable(Index(unit))),
        "R" => Value(robot.ReadRealVariable(Index(unit))),
        "S" => Value(robot.ReadStringVariable(Index(unit))),
        _ => throw new ArgumentException("请选择 YRC1000 数据项目。")
    };
    private static string Index(string unit) => ushort.Parse(unit, CultureInfo.InvariantCulture).ToString("D3");
    private static string YamahaQuery(YamahaRCX robot, string key, string unit) => key switch
    {
        "MOTOR" => Render(Value(robot.ReadMotorStatus())),
        "MODE" => Render(Value(robot.ReadModeStatus())),
        "EMG" => Render(Value(robot.ReadEmergencyStatus())),
        "WHERE" => Render(Value(robot.ReadJoints())),
        "DI" => Render(Value(robot.ReadDI(ushort.Parse(unit)))),
        "DO" => Render(Value(robot.ReadDO(ushort.Parse(unit)))),
        _ => throw new ArgumentException("请选择 RCX 数据项目。")
    };
    private static (char Type, ushort Index) YrcVariable(string key)
    {
        if (key.Length < 2 || !"BIDRS".Contains(key[0]) || !ushort.TryParse(key.AsSpan(1), out var index))
            throw new FormatException("变量格式为 B000、I000、D000、R000 或 S000。");
        return (key[0], index);
    }
    private static string YrcUdpQuery(YRCHighEthernet robot, string key, string unit)
    {
        switch (key)
        {
            case "RSTATS": return Render(Value(robot.ReadStats()));
            case "POSE": return Render(Value(robot.ReadPose()));
            case "RJSEQ": return Render(Value(robot.ReadJSeq()));
            case "SYSTEM": return Render(Value(robot.ReadSystemInfo(11)));
            case "TORQUE": return Render(Value(robot.ReadTorqueData(ushort.Parse(unit))));
            case "P": return Render(Value(robot.ReadPositionVariable(ushort.Parse(unit))));
        }
        var (type, index) = YrcVariable(key.Length == 1 ? key + unit : key);
        return type switch
        {
            'B' => Render(Value(robot.ReadByteVariable(index))),
            'I' => Render(Value(robot.ReadIntegerVariable(index))),
            'D' => Render(Value(robot.ReadDoubleIntegerVariable(index))),
            'R' => Render(Value(robot.ReadRealVariable(index))),
            'S' => Value(robot.ReadStringVariable(index)).TrimEnd('\0'),
            _ => throw new ArgumentException("不支持的变量。")
        };
    }
    private static void YrcUdpWrite(YRCHighEthernet robot, string key, string text)
    {
        var (type, index) = YrcVariable(key);
        var culture = CultureInfo.InvariantCulture;
        DeviceValues.Check(type switch
        {
            'B' => robot.WriteByteVariable(index, byte.Parse(text, culture)),
            'I' => robot.WriteIntegerVariable(index, short.Parse(text, culture)),
            'D' => robot.WriteDoubleIntegerVariable(index, int.Parse(text, culture)),
            'R' => robot.WriteRealVariable(index, float.Parse(text, culture)),
            'S' when Encoding.ASCII.GetByteCount(text) <= 16 && text.All(char.IsAscii) => robot.WriteStringVariable(index, text),
            _ => throw new ArgumentException("字符串变量最多 16 个 ASCII 字符。")
        });
    }
}
