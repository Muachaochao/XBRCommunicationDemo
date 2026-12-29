namespace Xbr.Communication;

/// <summary>Fields use the one-based inclusive byte positions shown in the Open Protocol dialog.</summary>
public sealed record OpenField(string Name, string Range, string Description = "")
{
    public (int Offset, int End) Bounds(bool indexed)
    {
        var parts = Range.Trim().Trim('[', ']').Split('-', StringSplitOptions.TrimEntries);
        if (Name.Trim().Length is 0 or > 96 || Description.Length > 512 || parts.Length != 2 ||
            !int.TryParse(parts[0], out int first) || first is < 1 or > 9999)
            throw new FormatException($"字段 {Name} 需要名称和范围，例如 21-26 或 27-N。");
        int last = 9999;
        if (parts[1] is not ("N" or "n") && !int.TryParse(parts[1], out last) ||
            last > 9999 || last < first + (indexed ? 2 : 0))
            throw new FormatException($"字段 {Name} 的范围 {Range} 无效，请检查两位索引。");
        return (first - 1, last);
    }
}

public sealed record OpenCell(string Name, string Range, string Index, string Value, string Note);

public sealed record OpenRule(int Mid, int Revision, bool WithIndex, OpenField[] Fields)
{
    public string Label => $"MID {Mid:D4}    Rev {Revision:D3}    {Fields.Length} 项";

    public void Validate()
    {
        if (Mid is < 0 or > 9999 || Revision is < 0 or > 999 || Fields.Length is < 1 or > 128)
            throw new ArgumentException("请设置正确的 MID 和版本，并填写 1–128 行解析字段。");
        foreach (var field in Fields) field.Bounds(WithIndex);
    }

    public static OpenRule? Match(OpenFrame frame, IEnumerable<OpenRule>? custom = null) =>
        custom?.FirstOrDefault(r => r.Mid == frame.Mid && r.Revision == frame.Revision)
        ?? BuiltIns.FirstOrDefault(r => r.Mid == frame.Mid && (r.Revision == 0 || r.Revision == frame.Revision));

    public static OpenCell[] Read(OpenFrame frame, IEnumerable<OpenRule>? custom = null)
    {
        var rule = Match(frame, custom);
        var body = frame.Content;
        if (rule == null)
            return [new("数据域", "21-N", "", body[20..], "未配置字段")];
        var rows = new List<OpenCell>();
        foreach (var field in rule.Fields)
        {
            var (start, end) = field.Bounds(rule.WithIndex);
            if (start >= body.Length) continue;
            int next = start + (rule.WithIndex ? 2 : 0);
            var index = rule.WithIndex ? OpenFrame.Slice(body, start, 2) : "";
            string value = next < body.Length ? body[next..Math.Min(end, body.Length)].TrimEnd() : "";
            string note = (end < 9999 && end > body.Length ? "字段不完整 " : "") + field.Description;
            if (rule.Mid == 4 && start == 24 && int.TryParse(value, out var err))
                note = HslCommunication.Profinet.OpenProtocol.OpenProtocolNet.GetErrorText(err);
            rows.Add(new(field.Name, field.Range, index, value, note));
        }
        return rows.ToArray();
    }

    // Revision zero denotes the form's default layout for all revisions of that MID.
    public static IReadOnlyList<OpenRule> BuiltIns { get; } = new OpenRule[]
    {
        new(4, 0, false, [new("命令 MID", "21-24"), new("错误码", "25-26")]),
        new(5, 0, false,
        [
            new("已接受 MID", "21-24"),
        ]),
        new(11, 0, false,
        [
            new("参数集数量", "21-23"),
            new("参数集列表", "24-N"),
        ]),
        new(13, 0, true,
        [
            new("参数集 ID", "21-25"),
            new("参数集名称", "26-52"),
            new("旋转方向", "53-55"),
            new("批次数量", "56-59"),
            new("最小扭矩", "60-67"),
            new("最大扭矩", "68-75"),
            new("目标扭矩", "76-83"),
            new("最小角度", "84-90"),
            new("最大角度", "91-97"),
            new("目标角度", "98-104"),
        ]),
        new(15, 0, false,
        [
            new("参数集 ID", "21-23"),
            new("修改日期", "21-42"),
        ]),
        new(31, 1, false,
        [
            new("任务数量", "21-22"),
            new("任务 ID 列表", "23-N"),
        ]),
        new(31, 2, false,
        [
            new("任务数量", "21-24"),
            new("任务 ID 列表", "25-N"),
        ]),
        new(33, 0, true,
        [
            new("任务 ID", "21-24"),
            new("任务名", "25-51"),
            new("固定顺序", "52-54"),
            new("首次拧紧时限", "55-60"),
            new("任务时限", "61-67"),
            new("任务批模式", "68-70"),
            new("任务结束锁定", "71-73"),
            new("产线控制", "74-76"),
            new("重复任务", "77-79"),
            new("工具松开", "80-82"),
            new("保留", "83-85"),
            new("参数集数量", "86-89"),
            new("任务列表", "90-N"),
        ]),
        new(35, 1, true,
        [
            new("任务 ID", "21-24"),
            new("任务状态", "25-27"),
            new("任务批模式", "28-30"),
            new("任务批量", "31-36"),
            new("任务批次计数", "37-42"),
            new("时间戳", "43-63"),
        ]),
        new(41, 0, true,
        [
            new("工具序列号", "21-36"),
            new("拧紧次数", "37-48"),
            new("上次校准", "49-69"),
            new("控制器序列号", "70-81"),
            new("校准值", "82-89"),
            new("上次保养", "90-110"),
            new("保养后拧紧次数", "111-122"),
            new("工具类型", "123-126"),
            new("电机规格", "127-130"),
            new("开口端数据", "131-135"),
            new("控制器版本", "136-156"),
        ]),
        new(52, 0, true,
        [
            new("VIN", "21-47"),
            new("标识 2", "48-74"),
            new("标识 3", "75-91"),
            new("标识 4", "92-128"),
        ]),
        new(61, 1, true,
        [
            new("单元 ID", "21-26"),
            new("通道 ID", "27-30"),
            new("扭矩控制器", "31-57"),
            new("VIN", "58-84"),
            new("任务 ID", "85-88"),
            new("参数集 ID", "89-93"),
            new("批次数量", "94-99"),
            new("批次计数", "100-105"),
            new("拧紧状态", "106-108"),
            new("扭矩状态", "109-111"),
            new("角度状态", "112-114"),
            new("扭矩下限", "115-122"),
            new("扭矩上限", "123-130"),
            new("目标扭矩", "131-138"),
            new("扭矩", "139-146"),
            new("角度下限", "147-153"),
            new("角度上限", "154-160"),
            new("目标角度", "161-167"),
            new("角度", "168-174"),
            new("时间戳", "175-195"),
            new("修改时间", "196-216"),
            new("批次状态", "217-219"),
            new("拧紧 ID", "220-231"),
        ]),
        new(61, 2, true,
        [
            new("单元 ID", "21-26"),
            new("通道 ID", "27-30"),
            new("扭矩控制器", "31-57"),
            new("VIN", "58-84"),
            new("任务 ID", "85-90"),
            new("参数集编号", "91-95"),
            new("策略", "96-99"),
            new("策略选项", "100-106"),
            new("批次数量", "107-112"),
            new("批次计数", "113-118"),
            new("拧紧状态", "119-121"),
            new("批次状态", "122-124"),
            new("扭矩状态", "125-127"),
            new("角度状态", "128-130"),
            new("旋入角状态", "131-133"),
            new("电流监测状态", "134-136"),
            new("自攻状态", "137-139"),
            new("阻力矩监控状态", "140-142"),
            new("阻力矩补偿状态", "143-145"),
            new("拧紧错误", "146-157"),
            new("扭矩下限", "158-165"),
            new("扭矩上限", "166-173"),
            new("目标扭矩", "174-181"),
            new("扭矩", "182-189"),
            new("角度下限", "190-196"),
            new("角度上限", "197-203"),
            new("目标角度", "204-210"),
            new("角度", "211-217"),
            new("旋入角下限", "218-224"),
            new("旋入角上限", "225-231"),
            new("旋入角", "232-238"),
            new("电流下限", "239-243"),
            new("电流上限", "244-248"),
            new("电流", "249-253"),
            new("自攻扭矩下限", "254-261"),
            new("自攻扭矩上限", "262-269"),
            new("自攻扭矩", "270-277"),
            new("阻力矩下限", "278-285"),
            new("阻力矩上限", "286-293"),
            new("阻力矩", "294-301"),
            new("拧紧 ID", "302-313"),
            new("任务序号", "314-320"),
            new("同步拧紧 ID", "321-327"),
            new("工具序列号", "328-343"),
            new("时间戳", "344-364"),
            new("参数修改时间", "365-385"),
        ]),
        new(61, 999, false,
        [
            new("VIN", "21-45"),
            new("任务 ID", "46-47"),
            new("参数集 ID", "48-50"),
            new("批次数量", "51-54"),
            new("批次计数", "55-58"),
            new("批次状态", "59-59"),
            new("拧紧状态", "60-60"),
            new("扭矩状态", "61-61"),
            new("角度状态", "62-62"),
            new("扭矩", "63-68"),
            new("角度", "69-73"),
            new("时间戳", "74-92"),
            new("修改时间", "93-111"),
            new("拧紧 ID", "112-121"),
        ]),
        new(65, 1, true,
        [
            new("拧紧 ID", "21-32"),
            new("VIN", "33-59"),
            new("参数集 ID", "60-64"),
            new("批次计数", "65-70"),
            new("拧紧状态", "71-73"),
            new("扭矩状态", "74-76"),
            new("角度状态", "77-79"),
            new("扭矩", "80-87"),
            new("角度", "88-94"),
            new("时间戳", "95-115"),
            new("批次状态", "116-118"),
        ]),
        new(71, 0, true,
        [
            new("错误码", "21-26"),
            new("控制器就绪", "27-29"),
            new("工具就绪", "30-32"),
            new("时间", "33-53"),
        ]),
        new(74, 0, false,
        [
            new("错误码", "21-24"),
        ]),
        new(76, 0, true,
        [
            new("报警状态", "21-23"),
            new("错误码", "24-29"),
            new("控制器就绪", "30-32"),
            new("工具就绪", "33-35"),
            new("时间", "36-56"),
        ]),
        new(81, 0, false,
        [
            new("时间", "21-39"),
        ]),
        new(106, 0, true,
        [
            new("总消息数", "21-24"),
            new("消息序号", "25-28"),
            new("系统编号", "29-40"),
            new("站号", "41-44"),
            new("站名", "45-66"),
            new("时间", "67-87"),
            new("模式编号", "88-91"),
            new("模式名", "92-113"),
            new("状态", "114-116"),
            new("PM 状态", "117-119"),
            new("工件 ID", "120-161"),
            new("螺栓数量", "162-165"),
        ]),
        new(107, 0, true,
        [
            new("总消息数", "21-24"),
            new("消息序号", "25-28"),
            new("系统编号", "29-40"),
            new("站号", "41-44"),
            new("时间", "45-55"),
            new("螺栓号", "56-61"),
            new("螺栓名", "62-83"),
            new("程序名", "84-105"),
            new("PM 状态", "106-108"),
            new("错误信息", "109-160"),
            new("用户错误码", "161-166"),
            new("螺栓结果数", "167-170"),
        ]),
    };
}
