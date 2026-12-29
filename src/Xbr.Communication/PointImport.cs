using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Xbr.Communication;

// HSL calls its tab-delimited clipboard command "CSV". A table is appended,
// and timing is changed only when the corresponding XML attribute exists.
public sealed record PointImport(TagDefinition[] Tags, int? Interval = null, int? Sleep = null, XElement? Source = null)
{
    public const int Limit = 200;
    public const int MaxText = 4 * 1024 * 1024;
    public const string Header = "数据名\t设备地址\t数据类型\t字符编码\t长度\t单位\t表达式\t注释";
    private const string EnglishHeader = "Name\tAddress\tType\tCoding\tLen\tUnit\tExpress\tDescription";
    private static readonly string[] Encodings = ["ASCII", "UTF8", "UTF16", "UTF16Big", "GB2312", "ANSI"];

    private static TagDefinition Checked(TagDefinition tag, int index)
    {
        var encoding = tag.StringEncoding == "UFT16" ? "UTF16" : tag.StringEncoding;
        if (tag.Length is < -1 or > 65535) throw new FormatException($"第 {index} 项长度无效。");
        if (!Encodings.Contains(encoding)) throw new FormatException($"第 {index} 项编码不受支持。");
        if (tag.Address.IndexOfAny(['\r', '\n', '\t']) >= 0) throw new FormatException($"第 {index} 项地址不能跨行。");
        var normalized = tag with { StringEncoding = encoding, DataTypeCode = tag.DataTypeCode.ToLowerInvariant() };
        normalized.Validate();
        return normalized;
    }
    public static PointImport Parse(string input, bool csv)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new FormatException("剪贴板中没有点表内容。");
        if (input.Length > MaxText) throw new FormatException("单次导入文本不能超过 4 Mi 字符。");
        string text = input.TrimStart('\uFEFF');
        return csv ? FromDelimited(text) : FromXml(text);
    }
    private static PointImport FromXml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxText
        });
        var xml = XElement.Load(reader);
        if (xml.Name != "DataTable") throw new FormatException("需要 DataTable XML，请检查点表格式。");
        int? Time(string name)
        {
            if (xml.Attribute(name) is not { } attr) return null;
            if (!int.TryParse(attr.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var result))
                throw new FormatException($"无效的 {name} 间隔。");
            return result;
        }
        var items = xml.Elements("DataTableItem").Take(Limit + 1).ToArray();
        if (items.Length is 0 or > Limit) throw new FormatException("请导入包含 1 到 200 项的点表。");
        var tags = items.Select((item, i) =>
        {
            if (item.Attribute("Length") is { } length && !int.TryParse(length.Value, out _))
                throw new FormatException($"第 {i + 1} 项长度无效。");
            return Checked(TagDefinition.FromXml(item), i + 1);
        }).ToArray();
        return new(tags, Time("Interval"), Time("SleepTime"), xml);
    }

    private static PointImport FromDelimited(string text)
    {
        using var input = new StringReader(text);
        var header = input.ReadLine();
        if (header == null || !(header == Header || header == EnglishHeader ||
            header.StartsWith("数据名\t设备地址\t数据类型\t", StringComparison.Ordinal) ||
            header.StartsWith("Name\tAddress\tType\t", StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("需要 HSL 的 CSV 表头和制表符分隔数据。无表头内容可在电子表格内粘贴。");
        var tags = new List<TagDefinition>();
        while (input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (tags.Count >= Limit) throw new FormatException("单次导入最多 200 项。");
            var cells = line.Split('\t');
            var n = tags.Count + 1;
            if (cells.Length is < 4 or > 8) throw new FormatException($"第 {n} 项字段数无效。");
            string Field(int i) => i < cells.Length ? cells[i] : "";
            var length = -1;
            if (Field(4) != "" && !int.TryParse(Field(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out length))
                throw new FormatException($"第 {n} 项长度无效。");
            tags.Add(Checked(new(Field(0), Field(1), Field(2), length, Field(3) == "" ? "ASCII" : Field(3),
                Field(6), Field(5), Field(7)), n));
        }
        if (tags.Count == 0) throw new FormatException("CSV 没有点位。");
        return new(tags.ToArray());
    }

    public static string ToDelimited(IEnumerable<TagDefinition> rows)
    {
        var result = new StringBuilder(Header + "\r\n");
        int count = 0;
        foreach (var source in rows)
        {
            var row = Checked(source, ++count);
            if (count > Limit) throw new FormatException("单次最多 200 项。");
            var values = new[]{row.Name,row.Address,row.DataTypeCode,row.DataTypeCode=="string" ? row.StringEncoding : "ASCII",
                row.Length.ToString(CultureInfo.InvariantCulture),row.Unit,row.Expression,row.Description};
            for (int i = 0; i < values.Length; i++)
            {
                if (i == 4) continue;
                if (values[i].IndexOfAny(['\r', '\n', '\t']) >= 0)
                    throw new FormatException($"第 {count} 项包含换行或制表符，请用 XML 复制。");
                if (values[i].TrimStart() is ['=' or '+' or '-' or '@', ..])
                    throw new FormatException($"第 {count} 项可能被表格软件解释为公式，请用 XML 复制。");
            }
            result.AppendJoin('\t', values).Append("\r\n");
        }
        return result.ToString();
    }

    internal static string QuoteCell(string text)
    {
        if (text.TrimStart() is ['=' or '+' or '-' or '@', ..] && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
