using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HslCommunicationDemo.DemoControl;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private Dictionary<string, DeviceAddressExample[]> examples = [];
    public bool HasExamples => examples.Count > 0;
    public bool HasExampleFamilies => examples.Count > 1;
    [ObservableProperty] private string[] addressFamilies = [];
    [ObservableProperty] private string? addressFamily;
    [ObservableProperty] private string addressQuery = "";
    [ObservableProperty] private DeviceAddressExample[] addressResults = [];
    [ObservableProperty] private DeviceAddressExample? selectedExample;

    private void InitializeExamples()
    {
        var mapping = IsModbus && AddressMappingIndex >= 0 ? AddressMappings[AddressMappingIndex] : "";
        var form = mapping.Split(' ')[0] switch
        {
            "Inovance" => "FormInovanceTcpNet",
            "Delta" => "FormDeltaDvpTcpNet",
            "XinJE" => "FormXinJETcpNet",
            "MegMeet" => "FormMegMeetTcpNet",
            "WeCon" => "FormWeConModbus",
            "INVT" => "FormInvtModbus",
            "No" => "FormModbus",
            _ => Page.Key
        };
        examples = AddressExamples.For(form);
        AddressFamilies = examples.Keys.ToArray();
        var preferred = mapping switch
        {
            "Inovance H3U" => "H3U",
            "Inovance H5U/Easy" => "H5U",
            "Inovance EVO" => "EVO",
            "XinJE XD/XL" => "XD",
            "Delta DVP" => "Dvp",
            _ => ""
        };
        if (HasSeries) preferred = PlcSeries switch
        {
            "Easy" => "H5U",
            "XL" => "XD",
            "Dvp" => "Dvp",
            _ => PlcSeries
        };
        AddressFamily = AddressFamilies.FirstOrDefault(name => name.StartsWith(preferred)) ?? AddressFamilies.FirstOrDefault();
        OnPropertyChanged(nameof(HasExamples));
        OnPropertyChanged(nameof(HasExampleFamilies));
        FindExamples();
    }

    partial void OnAddressMappingIndexChanged(int value)
    {
        if (IsModbus && value >= 0 && value < AddressMappings.Length) InitializeExamples();
    }
    partial void OnAddressFamilyChanged(string? value) => FindExamples();
    partial void OnAddressQueryChanged(string value) => FindExamples();
    private void FindExamples()
    {
        var entries = examples.GetValueOrDefault(AddressFamily ?? "") ?? [];
        var query = AddressQuery.Trim();
        AddressResults = query.Length == 0 ? entries : entries.Where(row =>
            (row.Address + " " + row.Meaning + " " + row.Note).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        SelectedExample = AddressResults.FirstOrDefault(row => !row.IsHeader);
    }

    [RelayCommand] private void BrowseExamples() => SelectedTab = 10;
    [RelayCommand] private void UseExample() => ApplyExample(false);
    [RelayCommand] private void AddExample() => ApplyExample(true);
    private void ApplyExample(bool add)
    {
        if (!CanEditTable || IsPolling || SelectedExample is not { IsHeader: false } row ||
            string.IsNullOrWhiteSpace(row.Address)) return;
        Address = IsMotor ? row.Address.Split(' ')[0] : row.Address;
        if (IsMotor && Address.StartsWith("output", StringComparison.OrdinalIgnoreCase))
        {
            SeparateWriteAddress = true;
            WriteAddress = Address;
        }
        if (IsDlt || IsCjt) MeterIdentifiers = row.Address;
        var hint = row.DataType.ToLowerInvariant() switch
        {
            "short" => "Int16",
            "ushort" => "UInt16",
            "int" => "Int32",
            "uint" => "UInt32",
            "long" => "Int64",
            "ulong" => "UInt64",
            "single" => "Float",
            _ => Types.FirstOrDefault(t => t.Equals(row.DataType, StringComparison.OrdinalIgnoreCase))
        };
        DataType = IsRkc || IsCjt ? "Double" : hint ?? (row.Bit && !row.Word ? "Bool" : (DataType == "Bool" && !row.Bit ? "Int16" : DataType));
        Length = IsDlt698 && Address is "20-00-02-00" or "20-01-02-00" ? "3" : "1";
        if (IsMotor && DataType == "Byte" && row.Address.Contains('~'))
        {
            string[] parts = row.Address.Split('~');
            static int Offset(string area) => int.Parse(area.Trim().Split('[')[1].TrimEnd(']'));
            Length = (1 + Offset(parts[1]) - Offset(parts[0])).ToString();
        }
        if (IsFreedom && Address == FreedomService.ReadPair) Length = "2";
        if (add) AddCurrentTag(row);
        else SelectedTab = 0;
        Log($"已填入 {Address} · {row.Meaning}");
    }

    [RelayCommand] private void AddToTable() => AddCurrentTag(null);
    private void AddCurrentTag(DeviceAddressExample? example)
    {
        if (!CanEditTable) return;
        var type = DataType switch
        {
            "Bool" => "bool",
            "Byte" => "byte",
            "Int16" => "short",
            "UInt16" => "ushort",
            "Int32" => "int",
            "UInt32" => "uint",
            "Int64" => "long",
            "UInt64" => "ulong",
            "Float" => "float",
            "Double" => "double",
            "String" => "string",
            _ => null
        };
        if (type == null)
        {
            LastAction = "请选择数据表支持的基本类型。";
            return;
        }
        if (type == "string" && ReadEncoding == "UTF32")
        {
            LastAction = "原版点表没有 UTF32 编码，请改用普通读取或选用其他编码。";
            return;
        }
        var oldCount = Tags.Count;
        AddTagCommand.Execute(null);
        if (Tags.Count > oldCount && SelectedTag is { } row)
        {
            row.Name = example?.FillName == true && example.Meaning.Length != 0 ? example.Meaning : Address;
            row.Unit = example?.Unit ?? "";
            row.DataTypeCode = type;
            row.Length = InputLength == "1" && type != "string" ? "" : InputLength;
            row.Encoding = type == "string" ? ReadEncoding switch
            {
                "Unicode" => "UTF16",
                "Unicode-big" => "UTF16BIG",
                _ => ReadEncoding
            } : "UTF8";
            row.IsPlotted = row.Length == "";
            SelectedTab = 2;
        }
    }
}
