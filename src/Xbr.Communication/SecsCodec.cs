using System.Text;
using System.Xml;
using System.Xml.Linq;
using HslCommunication.Secs.Types;

namespace Xbr.Communication;

public sealed record SecsTemplate(byte Stream, byte Function, bool Wait, string Title, string Xml, string? Alternate = null)
{
    public string Key => $"S{Stream}F{Function}";
    public string Label => Key + (Wait ? " W" : "");
    public string Display => Label + "    " + Title;
    public bool HasAlternate => Alternate != null;

    public void Validate()
    {
        if (Stream is 0 or > 127 || Function == 0 || Title.Length > 180 || Title.Any(c => char.IsControl(c) && c != '\t'))
            throw new ArgumentException("Stream 范围 1–127，Function 范围 1–255，名称最多 180 字。");
        SecsCodec.Read(Xml);
        if (HasAlternate) SecsCodec.Read(Alternate!);
    }

    public XElement ToXml()
    {
        var item = new XElement("SecsTreeItem", new XAttribute("S", Stream), new XAttribute("F", Function),
            new XAttribute("W", Wait), new XAttribute("Description", Title));
        if (!string.IsNullOrWhiteSpace(Xml)) item.Add(new XElement("Value", SecsCodec.Parse(Xml)));
        if (Alternate != null) item.Add(new XElement("ValueSingular", SecsCodec.Parse(Alternate)));
        return item;
    }

    public static SecsTemplate FromXml(XElement item)
    {
        if (item.Name != "SecsTreeItem") throw new InvalidDataException("消息节点应为 SecsTreeItem。");
        if (item.Elements("Value").Skip(1).Any() || item.Elements("ValueSingular").Skip(1).Any() ||
            item.Elements().Any(x => x.Elements().Skip(1).Any()))
            throw new InvalidDataException("消息体需要唯一的根数据项。");
        var template = new SecsTemplate(byte.Parse((string?)item.Attribute("S") ?? ""),
            byte.Parse((string?)item.Attribute("F") ?? ""), (bool?)item.Attribute("W") ?? false,
            (string?)item.Attribute("Description") ?? "", item.Element("Value")?.Elements().SingleOrDefault()?.ToString() ?? "",
            item.Element("ValueSingular")?.Elements().SingleOrDefault()?.ToString());
        template.Validate();
        return template;
    }
}

public sealed record SecsRender(string Xml, string Code, string CompactCode, string Sml, string Hex, int Size)
{
    public string Get(int format) => format switch { 1 => Code, 2 => CompactCode, 3 => Sml, 4 => Hex, _ => Xml };
    public static SecsRender Empty { get; } = new("", "", "", "", "", 0);
}

public static class SecsCodec
{
    public static string[] Formats { get; } = ["XML", "Code", "Code-lite", "SML", "Hex"];
    public static string[] Encodings { get; } = ["ASCII", "Default", "UTF8", "Unicode", "GB2312"];
    private static readonly HashSet<string> Types =
    [
        "List", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double",
        "Bool", "ASCII", "Binary", "JIS8", "None"
    ];

    static SecsCodec() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding Resolve(int index) => index switch
    {
        0 => Encoding.ASCII,
        // The reference demo is .NET Framework. Use its Windows ANSI code page for Default.
        1 => CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Default,
        2 => Encoding.UTF8,
        3 => Encoding.Unicode,
        4 => Encoding.GetEncoding("GB2312"),
        _ => throw new ArgumentException("请选择编码。")
    };

    internal static XElement Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new XElement("None", new XAttribute("Length", 0));
        if (text.Length > 65536) throw new ArgumentException("单条消息 XML 最多 65536 个字符。");
        using var input = new StringReader(text);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 65536
        });
        var root = XElement.Load(reader);
        int count = 0;
        foreach (var node in root.DescendantsAndSelf())
        {
            if (++count > 2048 || node.Ancestors().Take(33).Count() > 32)
                throw new InvalidDataException("消息最多允许 32 层、2048 个数据项。");
            if (node.Name.NamespaceName != "" || !Types.Contains(node.Name.LocalName) ||
                (node.Name != "List" && node.HasElements) ||
                node.Attributes().Any(a => a.Name != "Length" && a.Name != "Value") ||
                node.Nodes().OfType<XText>().Any(x => !string.IsNullOrWhiteSpace(x.Value)))
                throw new InvalidDataException($"无效的 SECS 数据项 {node.Name}，请按示例使用 Value 属性。");
            if (node.Name.LocalName is "Binary" or "JIS8")
            {
                var hex = ((string?)node.Attribute("Value") ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray();
                if (hex.Length % 2 != 0 || hex.Any(c => !char.IsAsciiHexDigit(c)))
                    throw new InvalidDataException("Binary 和 JIS8 数据项需填写完整的十六进制字节。");
            }
        }
        return root;
    }

    internal static SecsValue Read(string text) =>
        string.IsNullOrWhiteSpace(text) ? SecsValue.EmptySecsValue() : new SecsValue(Parse(text));

    public static SecsRender Preview(string text, int encoding) => Render(Read(text), Resolve(encoding));

    internal static SecsRender Render(SecsValue? value, Encoding encoding)
    {
        if (value == null || value.ItemType == SecsItemType.None)
            return new("<None Length=\"0\" />", "SecsValue.EmptySecsValue()", "SecsValue.EmptySecsValue()", "", "", 0);
        var bytes = value.ToSourceBytes(encoding);
        return new(value.ToXElement().ToString(), value.ToSourceCode(true), value.ToSourceCode(),
            value.ToSMLString(), BitConverter.ToString(bytes).Replace('-', ' '), bytes.Length);
    }
}

public sealed record SecsOptions(string Host, int Port, ushort DeviceId = 1, int EncodingIndex = 1, int ConnectTimeout = 5000,
    int ReceiveTimeout = 10000, bool Select = false, bool AutoBack = true, uint? MaxSessions = null);

public sealed record SecsEntry(long Number, string Time, string Side, string Direction, string Header, uint? MessageId,
    SecsRender Body, string Info = "")
{
    public string Size => Body.Size.ToString("N0");
    public string Message => MessageId?.ToString() ?? "—";
    public string Status => string.IsNullOrEmpty(Info) ? Header : $"{Header}  ·  {Info}";
}

public sealed record SecsTraffic(long Version, long Received, long Sent, int Sessions, SecsEntry[] Items);
