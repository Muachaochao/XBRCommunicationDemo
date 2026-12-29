using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Xbr.Communication;
namespace Xbr.Desktop.Models;

public partial class TagRow : ObservableObject
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string[] AvailableTypes { get; } = ["bool", "byte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double", "string"];
    public string[] AvailableEncodings => SupportedEncodings;
    public static readonly string[] SupportedEncodings = ["ASCII", "ANSI", "UTF8", "UTF16", "UTF16Big", "GB2312"];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))] private string name = "点位";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))] private string address = "100";
    [ObservableProperty] private string dataTypeCode = "ushort";
    [ObservableProperty] private string length = "";
    [ObservableProperty] private string encoding = "ASCII";
    [ObservableProperty] private string expression = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplaySample))] private string unit = "";
    [ObservableProperty] private string description = "";
    [ObservableProperty] private string defaultValue = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplaySample))] private string value = "";
    [ObservableProperty] private string lastUpdated = "";
    [ObservableProperty] private string error = "";
    [ObservableProperty] private bool isPlotted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CurveStroke), nameof(LineColor))] private string curveColor = "#4EA1F7";
    [ObservableProperty] private bool curveDashed;
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Address : Name;
    public string DisplaySample => string.IsNullOrEmpty(Value) ? "—" : string.IsNullOrWhiteSpace(Unit) ? Value : $"{Value} {Unit}";
    public Color LineColor
    {
        get => Color.TryParse(CurveColor, out var color) ? color : Color.Parse("#2875ED");
        set
        {
            if (value != LineColor) CurveColor = value.A == 255
                ? $"#{value.R:X2}{value.G:X2}{value.B:X2}"
                : $"#{value.A:X2}{value.R:X2}{value.G:X2}{value.B:X2}";
        }
    }
    public IBrush CurveStroke => new SolidColorBrush(LineColor);
    public TagDefinition Definition()
    {
        var tag = new TagDefinition(Name, Address, DataTypeCode.Trim().ToLowerInvariant(), string.IsNullOrWhiteSpace(Length) ? -1 : int.Parse(Length), Encoding, Expression, Unit, Description, DefaultValue); tag.Validate(); return tag;
    }
    public static TagRow From(TagDefinition t) => new() { Name = t.Name, Address = t.Address, DataTypeCode = t.DataTypeCode, Length = t.Length == -1 ? "" : t.Length.ToString(), Encoding = t.StringEncoding, Expression = t.Expression, Unit = t.Unit, Description = t.Description, DefaultValue = t.DefaultValue ?? "" };
}
