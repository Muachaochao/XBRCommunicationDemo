using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed record MeterReading(string Index, string Identifier, string Name, string Value, string Unit);

public partial class MainViewModel
{
    public bool NumericWrite => IsCjt ? DataType == "Hex" : !IsDlt || DataType == "Double";
    public bool IsDlt => Driver?.IsDlt == true;
    public bool IsDlt698 => Driver?.IsDlt698 == true;
    public bool IsDlt1997 => Driver?.IsDlt1997 == true;
    public bool IsDlt2007 => IsDlt && !IsDlt698 && !IsDlt1997;
    public string MeterField => IsDlt698 ? "对象属性 OAD" : "数据标识 DI";
    public string MeterHint => IsDlt698 ? "用分号分隔多个 OAD，单次最多 32 项。多项查询显示 HSL 直接返回的文本。" :
        IsDlt1997 ? "示例 B6-11 读取 A 相电压，90-10 读取正向有功总电能。" : "示例 00-00-00-00 读取组合有功电能，02-01-01-00 读取 A 相电压。";
    public string MeterWriteHint => IsDlt698 ? "电压 20-00-02-00 输入 [222,223,224]，功率 20-04-02-00 或 20-05-02-00 输入单个数值。" :
        IsDlt1997 ? "B6-11 至 B6-13 电压为整数。数值写入会自动回读。" : "写入 Double 后会自动回读校验。其他命令可在经典窗口操作。";
    [ObservableProperty] private bool meterFe;
    [ObservableProperty] private bool serverMeterFe;
    [ObservableProperty] private bool serverMeterMatch;
    [ObservableProperty] private bool meterIdentifierCheck = true;
    [ObservableProperty] private bool meterSecurity = true;
    [ObservableProperty] private string meterCa = "0";
    [ObservableProperty] private string meterPassword = "";
    [ObservableProperty] private string meterOperator = "";
    [ObservableProperty] private string meterIdentifiers = "";
    [ObservableProperty] private string meterApdu = "05 01 01 20 10 02 00 00";
    [ObservableProperty] private string meterResponse = "";
    [ObservableProperty] private string meterAddressResult = "";
    [ObservableProperty] private MeterReading[] meterValues = [];

    private DltOptions MeterOptions(bool server)
    {
        var options = new DltOptions(
            (server ? ServerStation : Station).Trim(), server ? ServerMeterFe : MeterFe,
            MeterIdentifierCheck, ServerMeterMatch, MeterSecurity,
            IsDlt698 && !server ? byte.Parse(MeterCa) : (byte)0);
        options.Validate();
        return options;
    }

    private void RestoreMeter(PlcOptions client, PlcOptions? server)
    {
        if (client.Meter is { } values)
        {
            values.Validate();
            Station = values.Station;
            MeterFe = values.WakeUp;
            MeterSecurity = values.SecurityRequest;
            MeterCa = values.ClientAddress.ToString();
            MeterIdentifierCheck = values.CheckIdentifier;
        }
        if (server?.Meter is { } listener)
        {
            listener.Validate();
            ServerStation = listener.Station;
            ServerMeterMatch = listener.MatchStation;
            ServerMeterFe = listener.WakeUp;
        }
        MeterIdentifiers = Address;
    }

    [RelayCommand] private void UseReadIdentifier() => MeterIdentifiers = Address;

    [RelayCommand]
    private Task ReadMeterAddress() => Run(async () =>
    {
        MeterAddressResult = "";
        MeterAddressResult = await industrial.ReadMeterAddressAsync();
        Log("表地址  " + MeterAddressResult);
    });

    private string[] Identifiers() => MeterIdentifiers.Split([';', '；', '\r', '\n'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    [RelayCommand]
    private Task ReadMeterDetails() => Run(async () =>
    {
        var ids = Identifiers();
        MeterValues = [];
        var values = await industrial.ReadMeterValuesAsync(MeterIdentifiers);
        var items = examples.Values.SelectMany(v => v).Where(x => !x.IsHeader).ToArray();
        var rows = new List<MeterReading>();
        for (var i = 0; i < values.Length; i++)
        {
            // Multiple OADs can return nested arrays flattened by HSL. Only claim labels with an unambiguous match.
            var id = ids.Length == 1 ? ids[0] : ids.Length == values.Length ? ids[i] : "";
            var item = items.FirstOrDefault(x => x.Address.Equals(id, StringComparison.OrdinalIgnoreCase));
            var name = item?.Meaning ?? "返回项";
            if (ids.Length == 1 && values.Length == 3 && id is "20-00-02-00" or "20-01-02-00")
                name = (char)('A' + i) + " 相" + name;
            var display = values[i];
            if (ids.Length == 1 && IsDlt698 && double.TryParse(display, out var n))
                display = n.ToString("G12");
            rows.Add(new((i + 1).ToString("00"), id, name, display, ids.Length == 1 ? item?.Unit ?? "" : ""));
        }
        MeterValues = rows.ToArray();
        MeterResponse = string.Join(Environment.NewLine, values);
        Log($"电表读取完成  ·  {ids.Length} 个标识  ·  {rows.Count} 个返回值");
    });

    [RelayCommand]
    private Task ReadMeterApdu() => Run(async () =>
    {
        MeterResponse = "";
        MeterResponse = await industrial.ReadMeterApduAsync(MeterApdu);
        Log($"读取 APDU  ·  收到 {(MeterResponse.Length + 1) / 3} 字节");
    });

    private SimulationRow[] MeterSamples()
    {
        string[] locations = IsDlt698 ? ["20-04-02-00", "20-05-02-00"] :
            IsDlt1997 ? ["B6-11", "B6-12"] : ["02-01-01-00", "02-01-02-00"];
        return [
            new() { Name = IsDlt698 ? "有功功率" : "A 相电压", Address = locations[0], TimeMilliseconds = "400",
                Expression = "Math.Round(223 + 4 * Math.Sin(x / 6.0), " + (IsDlt1997 ? 0 : 1) + ")", Mark = IsDlt698 ? "W" : "V" },
            new() { Name = IsDlt698 ? "无功功率" : "B 相电压", Address = locations[1], TimeMilliseconds = "400",
                Expression = "Math.Round(215 + 6 * Math.Cos(x / 5.0), " + (IsDlt1997 ? 0 : 1) + ")", Mark = IsDlt698 ? "Var" : "V" }
        ];
    }
}
