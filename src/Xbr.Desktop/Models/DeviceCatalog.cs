using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

// The TSV is a snapshot of the original tree. A label can change without breaking a saved session.
public sealed partial class DeviceNode(string key, string label, string iconKey, string group = "") : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string IconKey { get; } = iconKey;
    public string Group { get; } = group;
    public Bitmap Icon => DeviceCatalog.Image(IconKey);
    public bool IsGroup => Group.Length == 0;
    public bool Expandable => IsGroup && Children.Count != 0;
    public bool IsClassic => !IsGroup && !IsNative;
    public bool IsNative => DeviceCatalog.IsNative(Key);
    public bool HasClassicPage => Key != "FormFanucCncServer";
    public bool IsServer => Key == "FormSickBarCode" || Key != "FormSqlServer" && Key.EndsWith("Server", StringComparison.Ordinal);
    public List<DeviceNode> Children { get; } = [];
    public string Description => IsGroup ? $"{Label}  ·  {Children.Count} 项" :
        $"{Group}  /  {Label}  ·  {(IsNative ? "在工作台打开" : "在经典窗口打开")}";
    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isFavorite;
    [ObservableProperty] private bool isSearchResult;
}

public static class DeviceCatalog
{
    private static readonly Dictionary<string, Bitmap> images = new();
    public static IReadOnlyList<DeviceNode> Groups { get; } = Load();
    public static IReadOnlyDictionary<string, DeviceNode> Pages { get; } =
        Groups.SelectMany(group => group.Children).ToDictionary(page => page.Key, StringComparer.Ordinal);
    public static DeviceNode Page(string key) => Pages[key];
    public static string NormalizeQuery(string input) =>
        string.Concat(input.Where(char.IsLetterOrDigit)).Replace("S7S", "S7", StringComparison.OrdinalIgnoreCase);

    public static string? ModbusMapping(string form) => form switch
    {
        "FormModbus" or "FormModbusUdp" or "FormModbusServer" => "No Address Mapping",
        "FormInovanceTcpNet" => "Inovance H3U",
        "FormDeltaDvpTcpNet" => "Delta DVP",
        "FormXinJETcpNet" => "XinJE XC",
        "FormInvtModbus" => "INVT TS",
        "FormMegMeetTcpNet" => "MegMeet",
        "FormWeConModbus" => "WeCon LX5V",
        _ => null
    };
    public static string? TerminalTitle(string form) => form switch
    {
        "FormTcpDebug" => "TCP / UDP 调试",
        "FormTcpServer" => "TCP / UDP 调试",
        "FormSerialDebug" => "串口调试",
        _ => null
    };
    public static string? UtilityTitle(string form) => form switch
    {
        "FourierTransform" => "傅立叶变换",
        "FourierFilter" => "傅立叶滤波",
        "FormPid" => "PID 调节",
        "FormLogNet" => "日志记录",
        "FormByteTransfer" => "字节转换",
        "FormRegexTest" => "正则表达式",
        "FormCheck" => "报文校验",
        "FormSeqCreate" => "流水号生成器",
        _ => null
    };
    public static string? RedisTitle(string key) => key switch
    {
        "FormRedisClient" => "Redis · 客户端",
        "FormRedisMain" => "Redis · 浏览器",
        "FormRedisSubscribe" => "Redis · 订阅",
        "FormRedisCopy" => "Redis · 数据复制",
        _ => null
    };
    public static bool IsNative(string form) => RedisTitle(form) != null || FieldDeviceService.KindOf(form)!=null || WebDeviceServer.Supports(form) || SecsService.Supports(form) || OpenProtocolService.Supports(form) || InputReceiver.Title(form) != null || ReaderService.Title(form) != null || CjtMeterService.Title(form) != null || FreedomService.Title(form) != null || TerminalTitle(form) != null || UtilityTitle(form) != null || ModbusMapping(form) != null || PlcDrivers.Find(form) >= 0 || RobotDefinition.ForPage(form) != null ||
        MessagingDefinition.ForPage(form) != null || form is "FormIEC104" or "FormIEC104Server" or "FormKnx" ||
        form == "FormCncFanuc" || form == "FormFanucCncServer" && FanucCncService.Available;

    public static Bitmap Image(string key)
    {
        if (images.TryGetValue(key, out var cached)) return cached;
        using var stream = typeof(DeviceCatalog).Assembly.GetManifestResourceStream("DeviceIcons." + key)
            ?? throw new InvalidDataException($"设备图标缺失，{key}");
        return images[key] = new Bitmap(stream);
    }

    private static IReadOnlyList<DeviceNode> Load()
    {
        using var input = AssetLoader.Open(new Uri("avares://Xbr.Desktop/Assets/Devices.tsv"));
        using var reader = new StreamReader(input);
        List<DeviceNode> groups = [];
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            if (fields.Length != 4) throw new InvalidDataException(line);
            if (fields[0] == "group") groups.Add(new(fields[1], fields[2], fields[3]));
            else if (fields[0] == "page") groups[^1].Children.Add(new(fields[1], fields[2], fields[3], groups[^1].Label));
            else throw new InvalidDataException(line);
        }
        if (FanucCncService.Available)
        {
            // This entry was added by the 13.0.4 release after the bundled WinForms source snapshot.
            var cnc = groups.Single(node => node.Key == "cncNode");
            cnc.Children.Add(new("FormFanucCncServer", "Fanuc 0i Server [测试]", cnc.Children[0].IconKey, cnc.Label));
        }
        return groups;
    }
}
