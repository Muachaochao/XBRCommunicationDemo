using System.Globalization;
using System.Text;
using System.Text.Json;
using HslCommunication.Profinet.OpenProtocol;

namespace Xbr.Communication;

public sealed record OpenPreset(int Mid, string Title, string English, string Data = "", int? EffectiveMid = null)
{
    public string Number => Mid.ToString("D4");
    public string Display => Number + "   " + Title;
    public string Hint => "MID " + Number + "  " + English;
    public string InitialFields => Mid == 82 ? DateTime.Now.ToString("yyyy-MM-dd:HH:mm:ss", CultureInfo.InvariantCulture) : Data;

    // Original form labels and ASCII widths are part of the device template, including leading zeroes.
    public static IReadOnlyList<OpenPreset> Client { get; } = new OpenPreset[]
    {
        new(8, "订阅数据", "Data message subscription", "0900"),
        new(9, "取消数据订阅", "Data message unsubscribe", "0900"),
        new(10, "参数集编号", "Parameter set ID upload"),
        new(12, "参数集数据", "Parameter set data upload", "000"),
        new(14, "订阅参数集选择", "Parameter set selected subscribe"),
        new(17, "取消参数集选择订阅", "Parameter set selected unsubscribe"),
        new(18, "选择参数集", "Select Parameter set", "000"),
        new(19, "设置批量", "Set Parameter set batch size", "000\n00"),
        new(20, "重置批次计数", "Reset Parameter set batch counter", "000"),
        new(30, "任务编号", "Job ID upload"),
        new(32, "任务数据", "Job data upload", "01"),
        new(34, "订阅任务", "Job info subscribe"),
        new(37, "取消任务订阅", "Job info unsubscribe"),
        new(38, "选择任务", "Select Job", "01"),
        new(39, "重启任务", "Job restart", "00"),
        new(40, "工具数据", "Tool data upload"),
        new(42, "禁用工具", "Disable tool"),
        new(43, "启用工具", "Enable tool"),
        new(44, "断开工具", "Disconnect tool"),
        new(45, "校准值", "Set calibration value", "011\n02003550"),
        new(50, "下载 VIN", "Vehicle ID Number download", "0000000000000000000000000"),
        new(51, "订阅 VIN", "Vehicle ID Number subscribe"),
        new(54, "取消 VIN 订阅", "Vehicle ID Number unsubscribe"),
        new(60, "订阅拧紧结果", "Last tightening result data subscribe"),
        new(63, "取消拧紧结果订阅", "Last tightening result data unsubscribe"),
        new(64, "历史拧紧结果", "Old tightening result upload", "0000000000"),
        new(70, "订阅报警", "Alarm subscribe"),
        new(73, "取消报警订阅", "Alarm unsubscribe"),
        new(78, "远程确认报警", "Acknowledge alarm remotely on controller"),
        new(80, "读取时间", "Read time upload"),
        new(82, "设置时间", "Set Time"),
        new(90, "订阅多轴状态", "Multi-spindle status subscribe"),
        new(93, "取消多轴状态订阅", "Multi-spindle status unsubscribe"),
        new(100, "订阅多轴结果", "Multi-spindle result subscribe"),
        new(103, "取消多轴结果订阅", "Multi spindle result unsubscribe"),
        new(105, "订阅 PowerMACS 结果", "Last PowerMACS tightening result data subscribe"),
        new(109, "取消 PowerMACS 订阅", "Last PowerMACS tightening result data unsubscribe"),
    };

    public static IReadOnlyList<OpenPreset> Server { get; } = Client
        .Where(p => p.Mid is >= 10 and <= 82)
        .Select(p => p.Mid switch
        {
            18 => p with { Data = "000\n00" },
            32 or 64 => p with { Data = "" },
            38 => p with { Data = "00" },
            // The reference server's 0045 template actually fills in 0044.
            45 => p with { Title = "校准值（原版填 0044）", EffectiveMid = 44 },
            _ => p
        }).Append(new(74, "控制器确认报警", "Alarm acknowledged on controller", "E406"))
          .Append(new(76, "报警状态", "Alarm status", "011\n02E404\n031\n041\n052024-07-03:17:08:12"))
          .OrderBy(p => p.Mid).ToArray();
}

public sealed record OpenRequest(int Mid, int Revision = 1, int Station = -1, int Spindle = -1, string Fields = "")
{
    public List<string> Parameters => Fields.Length == 0 ? [] : Fields.ReplaceLineEndings("\n").Split('\n').ToList();

    public byte[] Bytes(bool publish = false)
    {
        if (Mid is < 0 or > 9999 || Revision is < 0 or > 999 || Station is < -1 or > 9 || Spindle is < -1 or > 99)
            throw new ArgumentException("MID 范围为 0–9999，版本 0–999，站号 -1–9，主轴 -1–99。");
        if (Fields.Any(c => c > 127 || c == '\0') || Fields.Length > 20000)
            throw new ArgumentException("数据域仅接受 ASCII，不能包含空字符。");
        var args = Parameters;
        if (args.Sum(s => s.Length) > 9979) throw new ArgumentException("数据域超出 4 位长度上限。");
        var result = publish
            ? OpenProtocolNet.BuildOpenProtocolMessage(Mid, Revision, 0, Station, Spindle, false, args.ToArray())
            : OpenProtocolNet.BuildReadCommand(Mid, Revision, Station, Spindle, args);
        DeviceValues.Check(result);
        return result.Content;
    }

    public string Example(bool publish = false)
    {
        var values = string.Join(", ", Parameters.Select(s => JsonSerializer.Serialize(s)));
        string call = publish ? "server.Publish" : "var reply = client.ReadCustomer";
        return $"{call}({Mid}, {Revision}, {Station}, {Spindle}, new List<string> {{ {values} }});";
    }
}

public sealed record OpenFrame(DateTime At, string Raw, int Mid, int Revision, string Station, string Spindle)
{
    public string Number => Mid.ToString("D4");
    public string Time => At.ToString("HH:mm:ss.fff");
    public int Size => Raw.Length;
    public string Content => Raw.TrimEnd('\0');
    public string Ascii => Raw.Replace("\0", "␀");
    public string Hex => BitConverter.ToString(Encoding.ASCII.GetBytes(Raw)).Replace('-', ' ');

    internal static string Slice(string value, int start, int count) =>
        start >= 0 && count >= 0 && start + count <= value.Length ? value.Substring(start, count).Trim() : "";

    public static OpenFrame Parse(string raw)
    {
        if (raw.Length < 20 || !int.TryParse(Slice(raw, 4, 4), out var mid))
            throw new FormatException("报文头不足 20 字节或 MID 无效。");
        int.TryParse(Slice(raw, 8, 3), out var revision);
        return new(DateTime.Now, raw, mid, revision, Slice(raw, 12, 2), Slice(raw, 14, 2));
    }
}

public sealed record OpenAlarm(long Sequence, OpenFrame Frame, string Code, string Status, string Controller, string Tool, string DeviceTime,
    DateTime? ConfirmedAt = null)
{
    public string Number => Frame.Number;
    public string Time => Frame.Time;
    public string Confirmation => Frame.Mid == 74 ? "—" : ConfirmedAt != null ? "已确认" : "未确认";
    public string Device => $"{(Frame.Station.Length == 0 ? "—" : Frame.Station)} / {(Frame.Spindle.Length == 0 ? "—" : Frame.Spindle)}";
    public static OpenAlarm? From(long id, OpenFrame data)
    {
        string At(int offset, int count) => OpenFrame.Slice(data.Content, offset, count);
        return data.Mid switch
        {
            71 => new(id, data, At(22, 4), "报警", At(28, 1), At(31, 1), At(34, 19)),
            74 => new(id, data, At(20, 4), "已确认", "", "", ""),
            76 => new(id, data, At(25, 4), At(22, 1), At(31, 1), At(34, 1), At(37, 19)),
            _ => null
        };
    }
}
