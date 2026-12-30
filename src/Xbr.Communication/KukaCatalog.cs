using System.Globalization;
using System.Text.RegularExpressions;

namespace Xbr.Communication;

public sealed record KukaVariable(string Address, string Caption, string Category, string Sample, string Note)
{
    public string Example => Address.Replace("[n]", "[1]", StringComparison.Ordinal);
}

public sealed record KukaField(string Name, string Value, string Unit);
public sealed record KukaFrame(long Sequence, string Direction, string Address, string Request, string Response);

// Match the original FormKuka address list. All values here are
// synthetic examples belonging to an isolated in-process variable store.
public static partial class KukaCatalog
{
    public static readonly KukaVariable[] Variables =
    [
        new("$OV_PRO", "程序倍率", "状态", "60", "程序运行倍率，单位 %"),
        new("$OV_JOG", "点动倍率", "状态", "25", "手动点动倍率，单位 %"),
        new("$AXIS_ACT", "当前轴位置", "位姿", "{A1 0.0,A2 -90.0,A3 90.0,A4 0.0,A5 45.0,A6 0.0}", "A1 至 A6 的轴角度"),
        new("$AUT", "自动信号", "状态", "FALSE", "自动运行模式信号"),
        new("$AXIS_INT", "中断轴位置", "位姿", "{A1 1.0,A2 -85.0,A3 88.0,A4 -2.0,A5 40.0,A6 3.0}", "上次中断时记录的轴角度"),
        new("$MODE_OP", "运行模式", "状态", "#T1", "控制器当前操作模式"),
        new("$OUT[1]", "输出位 1", "状态", "FALSE", "数字输出 1 的当前值"),
        new("$ACC_C", "路径加速度", "位姿", "{CP 1.25,ORI1 120.0,ORI2 100.0}", "主程序路径与旋转加速度"),
        new("$ACT_TOOL", "当前工具", "设备", "1", "当前工具坐标系编号"),
        new("$COSYS", "点动坐标系", "位姿", "#WORLD", "当前手动操作坐标系"),
        new("$COUNT_I[32]", "用户计数器", "程序", "128", "整数变量第 32 项"),
        new("$PHGINFO", "示教器信息", "设备", "XBR SIM KCP 1.0", "操作面板硬件与软件信息"),
        new("$POS_ACT", "实际位置", "位姿", "{X 515.0,Y 0.0,Z 712.0,A 90.0,B 0.0,C 0.0}", "当前笛卡尔坐标与欧拉角"),
        new("$POS_FOR", "目标位置", "位姿", "{X 640.0,Y -150.0,Z 700.0,A 88.0,B 0.0,C 15.0}", "当前运动段的目标坐标"),
        new("$PRO_IP.NAME[32]", "程序段名称", "程序", "MAIN", "主运行程序段名称"),
        new("$PRO_IP.SNR_C", "程序段编号", "程序", "42", "提前运行的程序段号"),
        new("$PRO_START", "程序运行信号", "程序", "FALSE", "程序执行状态信号"),
        new("$ROBROOT", "机器人基坐标", "位姿", "{X 100.0,Y 0.0,Z 20.0,A 0.0,B 0.0,C 0.0}", "机器人在世界坐标系中的位置"),
        new("$ROBTRAFO", "机器人名称", "设备", "XBR_CELL_A", "变换模型名称"),
        new("$TIME_POS[n]", "轴定位时间", "程序", "350", "n 为索引，示例取 1"),
        new("$TOOL.A", "工具角 A", "位姿", "90.0", "工具坐标系绕 Z 轴的旋转角"),
        new("$KR_SERIALNO", "机器人序号", "设备", "SIM-0001", "合成编号，仅供联调"),
        new("$MODEL_NAME", "机器人型号", "设备", "XBR_SIM_6", "机器人型号或机型"),
        new("$JUS_TOOL_NO", "校准工具号", "设备", "2", "EMT 校准工具编号"),
        new("tool_data[1]", "工具坐标 1", "位姿", "{X 0.0,Y 0.0,Z 155.0,A 0.0,B 45.0,C 0.0}", "工具 1 的 FRAME 数据")
    ];

    internal static RobotRequest[] Requests(bool proxy)
    {
        var rows = Variables.Select(v => new RobotRequest(v.Caption, v.Example));
        if (!proxy) rows = rows.OrderByDescending(v => v.Address == "$MODE_OP");
        return [.. rows, new("用户变量", "R1"), new("自定义变量", "")];
    }

    private static readonly string[] JointNames = ["A1", "A2", "A3", "A4", "A5", "A6"];
    private static readonly string[] PoseNames = ["X", "Y", "Z", "A", "B", "C"];

    public static KukaField[] ParseAxes(string text) => Ordered(text, JointNames);
    public static KukaField[] ParsePosition(string text) => Ordered(text, PoseNames);

    private static KukaField[] Ordered(string text, string[] names)
    {
        var fields = ParseFields(text);
        if (fields.Length != names.Length) return [];
        var result = new KukaField[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            int index = Array.FindIndex(fields, f => f.Name == names[i]);
            if (index < 0) return [];
            result[i] = fields[index];
        }
        return result;
    }

    public static KukaField[] ParseFields(string text)
    {
        if (text.Length > 8192 || !text.Contains('{') || !text.Contains('}')) return [];
        var fields = new List<KukaField>();
        foreach (Match match in Coordinate().Matches(text))
        {
            string key = match.Groups[1].Value.ToUpperInvariant();
            if (!double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.IsFinite(value) || fields.Any(f => f.Name == key)) return [];
            fields.Add(new(key, value.ToString("0.###", CultureInfo.InvariantCulture), key is "X" or "Y" or "Z" ? "mm" : "°"));
        }
        return fields.ToArray();
    }

    [GeneratedRegex(@"(?:^|[\s{,:])([XYZABC]|A[1-6])\s*(?:[:=]\s*|\s+)([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)(?=\s|,|}|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Coordinate();
}

public sealed partial class RobotSimulator
{
    private readonly Queue<KukaFrame> kukaFrames = new(200);
    private long kukaSequence;
    public KukaFrame[] KukaFrames { get { lock (kukaFrames) return kukaFrames.ToArray(); } }

    private void TraceKuka(bool writing, string key, byte[] request, byte[] reply)
    {
        lock (kukaFrames)
        {
            if (kukaFrames.Count == 200) kukaFrames.Dequeue();
            kukaFrames.Enqueue(new(++kukaSequence, writing ? "写入" : "读取", key, Convert.ToHexString(request), Convert.ToHexString(reply)));
        }
    }

    private void SeedKukaVariables()
    {
        lock (kukaFrames)
        {
            kukaFrames.Clear();
            kukaSequence = 0;
        }
        foreach (var item in KukaCatalog.Variables) variables[item.Example] = item.Sample;
        variables["R1"] = "10";
    }
}
