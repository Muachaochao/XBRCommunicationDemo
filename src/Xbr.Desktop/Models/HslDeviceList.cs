using System.Xml;
using System.Xml.Linq;

namespace Xbr.Desktop.Models;

// Only explicit file-picker actions use this exchange format. The private
// workspace keeps its own JSON and never looks for the original devices.xml.
public sealed record DeviceListImport(IReadOnlyList<ConnectionBookmark> Items, int Encrypted, int Unsupported,
    int Invalid, int Duplicate, int OtherElements)
{
    public string Describe() => $"可识别 {Items.Count} 条，文件内重复 {Duplicate} 条。\n" +
        $"已跳过加密 {Encrypted} 条、暂不支持 {Unsupported} 条、参数异常 {Invalid} 条。" +
        (OtherElements > 0 ? $"\n忽略 {OtherElements} 个非设备节点。" : "");
}

public sealed class DeviceListExport
{
    private readonly XElement root = new("DeviceList");
    private int skipped;
    public int Count { get; private set; }

    internal DeviceListExport(IEnumerable<ConnectionBookmark> items)
    {
        foreach (var entry in items)
        {
            try
            {
                var element = HslDeviceList.WriteItem(entry);
                root.Add(element);
                Count++;
            }
            catch (Exception ex) when (HslDeviceList.IsInvalidEntry(ex)) { skipped++; }
        }
    }

    public string Describe() => $"可导出 {Count} 条，跳过 {skipped} 条不兼容记录。\n" +
        "XML 是明文，包含设备名称、地址、常用通信参数和点表，可能含点表表达式。不会保存密码、收发记录和数据池内容。" +
        "\n请另存为新文件。覆盖本地文件前会保留一份 .bak 备份。";

    public async Task WriteAsync(Stream stream)
    {
        if (Count == 0) throw new InvalidOperationException("没有可导出的设备。");
        if (Count > HslDeviceList.MaxDevices) throw new InvalidOperationException("设备数超出单个文件的上限。");
        await root.SaveAsync(stream, SaveOptions.None, CancellationToken.None);
    }

    public async Task SaveAsync(string path)
    {
        var full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(full), ".xml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .xml 文件。");
        var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await WriteAsync(stream);
            if (File.Exists(full))
                File.Replace(temporary, full, full + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..6] + ".bak");
            else File.Move(temporary, full);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public static partial class HslDeviceList
{
    internal const int MaxDevices = 2000;
    public static DeviceListExport Export(IEnumerable<ConnectionBookmark> items) => new(items);

    internal static bool IsInvalidEntry(Exception ex) =>
        ex is NotSupportedException or ArgumentException or FormatException or OverflowException or InvalidDataException or XmlException;

    // Never instantiate classes based on XML type names. Retain only known settings
    // and Open Protocol, HTTP and SECS definitions and leave all other payloads out of the model.
    public static async Task<DeviceListImport> ReadAsync(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            XmlResolver = null,
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 12 * 1024 * 1024,
            IgnoreComments = true,
            IgnoreWhitespace = true
        });
        var result = new List<ConnectionBookmark>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int tagCount = 0, parseCount = 0;
        int encrypted = 0, unsupported = 0, invalid = 0, duplicate = 0, ignored = 0, count = 0;
        bool validRoot = false, tooMany = false;
        XElement? device = null, openRule = null, branch = null;
        int nestedCount = 0;
        int ruleCount = 0, ruleFields = 0;
        void Complete()
        {
            if (device == null) return;
            var row = device;
            device = null;
            if (row.Attributes().Any(a => a.Name.LocalName is "Encrypt" or "Encrypt2" or "EncryptXml" or "EncryptKeyXml"))
            { encrypted++; return; }
            if (tooMany) { invalid++; return; }
            try
            {
                var entry = ReadItem(row);
                if (!known.Add(entry.Id)) duplicate++;
                else result.Add(entry);
            }
            catch (NotSupportedException) { unsupported++; }
            catch (Exception ex) when (IsInvalidEntry(ex)) { invalid++; }
        }
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            if (reader.Depth > 24) throw new InvalidDataException("XML 层级过深。");
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1) { Complete(); continue; }
            if (reader.Depth <= 2) openRule = branch = null;
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth > 2) branch = branch?.Parent;
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.Depth == 0)
            {
                validRoot = reader.Name == "DeviceList" && reader.NamespaceURI.Length == 0;
                if (!validRoot) throw new InvalidDataException("需要 DeviceList 根节点，请选择设备列表 XML。");
            }
            else if (reader.Depth == 1)
            {
                if (reader.Name != "Device" || reader.NamespaceURI.Length != 0) { ignored++; continue; }
                if (++count > MaxDevices) throw new InvalidDataException($"每个文件最多支持 {MaxDevices} 条设备记录。");
                device = Attributes(reader);
                tooMany = false;
                tagCount = parseCount = ruleCount = nestedCount = 0;
                if (reader.IsEmptyElement) Complete();
            }
            else if (reader.Depth == 2 && device != null && reader.NamespaceURI.Length == 0 &&
                     ((StreamGroup(reader.Name) && (string?)device.Attribute("Type") is ("FormSecsGem" or "FormSecsHsmsServer")) ||
                      WebGroup((string?)device.Attribute("Type"), reader.Name)))
            {
                if (++nestedCount > 16384) tooMany = true;
                if (tooMany) continue;
                var group = Attributes(reader);
                device.Add(group);
                if (!reader.IsEmptyElement) branch = group;
            }
            else if (reader.Depth > 2 && branch != null)
            {
                if (++nestedCount > 16384 || reader.NamespaceURI.Length != 0) tooMany = true;
                if (tooMany) continue;
                var item = Attributes(reader);
                branch.Add(item);
                if (!reader.IsEmptyElement) branch = item;
            }
            else if (reader.Depth == 2 && device != null && reader.Name == "OpenParseRules" && reader.NamespaceURI.Length == 0)
            {
                if (++ruleCount > 100) tooMany = true;
                else if (!tooMany)
                {
                    openRule = Attributes(reader);
                    device.Add(openRule);
                    ruleFields = 0;
                }
            }
            else if (reader.Depth == 3 && openRule != null && reader.Name == "OpenParseRuleItem" && reader.NamespaceURI.Length == 0)
            {
                if (++ruleFields > 128) tooMany = true;
                else if (!tooMany) openRule.Add(Attributes(reader));
            }
            else if (reader.Depth == 2 && device != null && reader.Name is ("DataTableItem" or "XbrParse") && reader.NamespaceURI.Length == 0)
            {
                if (reader.Name == "DataTableItem" ? ++tagCount > 200 : ++parseCount > 500) tooMany = true;
                else if (!tooMany) device.Add(Attributes(reader));
            }
        }
        if (!validRoot) throw new InvalidDataException("缺少 DeviceList 根节点。");
        return new(result, encrypted, unsupported, invalid, duplicate, ignored);
    }

    private static XElement Attributes(XmlReader reader)
    {
        var element = new XElement(reader.Name);
        if (reader.AttributeCount > 256) throw new InvalidDataException("XML 属性过多。");
        for (int i = 0; i < reader.AttributeCount; i++)
        {
            reader.MoveToAttribute(i);
            if (reader.NamespaceURI.Length == 0)
                element.SetAttributeValue(reader.Name, reader.Value);
        }
        reader.MoveToElement();
        return element;
    }
}
