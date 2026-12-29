using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public static partial class HslDeviceList
{
    private static bool StreamGroup(string name) =>
        name.Length is >= 2 and <= 4 && name[0] == 'S' && byte.TryParse(name.AsSpan(1), NumberStyles.None,
            CultureInfo.InvariantCulture, out byte stream) && stream is > 0 and <= 127;

    private static SecsTemplate[]? ReadTree(XElement element)
    {
        var rules = new Dictionary<string, SecsTemplate>();
        foreach (var group in element.Elements().Where(e => StreamGroup(e.Name.LocalName)))
        {
            foreach (var entry in group.Elements("SecsTreeItem"))
            {
                var item = SecsTemplate.FromXml(entry);
                if (rules.Count >= 256 || group.Name != "S" + item.Stream || !rules.TryAdd(item.Key, item))
                    throw new InvalidDataException("请检查 SECS 消息树的分组、数量和重复 S/F 编号。");
            }
        }
        return rules.Count == 0 && !element.Elements().Any(e => StreamGroup(e.Name.LocalName)) ? null : rules.Values.ToArray();
    }

    private static SecsBookmark ReadSecs(XElement element, bool server)
    {
        var fields = new Fields(element);
        var current = ReadTree(element);
        SecsTemplate[]? other = null;
        if (fields.Text("XbrPeerTree") is { Length: > 0 } tree)
        {
            using var reader = XmlReader.Create(new StringReader(tree), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 524288
            });
            other = ReadTree(XElement.Load(reader));
        }
        ushort Id(string key) => (ushort)fields.Number(key, 1, 0, 65535);
        var max = fields.Value("SessionsMax");
        uint? limit = max.Length == 0 ? null : uint.Parse(max);
        if (limit == 0) throw new InvalidDataException("最大连接数必须为正数或留空。");
        return new(Id(server ? "XbrDeviceId" : "Station"), Id(server ? "DeviceId" : "XbrEquipmentId"),
            fields.Number(server ? "XbrHostEncoding" : "Encoding", 1, 0, 4),
            fields.Number(server ? "Encoding" : "XbrEquipmentEncoding", 1, 0, 4),
            fields.Flag("S0F0"), fields.Flag("AutoBack", true), limit,
            server ? other : current, server ? current : other, fields.Flag("XbrPractice"),
            fields.Number("XbrSecsTab", server ? 3 : 0, 0, 5));
    }

    private static void WriteTree(XElement root, SecsTemplate[] rules)
    {
        if (rules.Length == 0) root.Add(new XElement("S1"));
        foreach (var group in rules.GroupBy(x => x.Stream))
            root.Add(new XElement("S" + group.Key, group.Select(x => x.ToXml())));
    }

    private static void WriteSecs(XElement element, ConnectionBookmark entry, SecsBookmark state, bool server)
    {
        var set = element.SetAttributeValue;
        // FormSecsGem uses XmlBaudRate for its TCP port. The server uses XmlPort.
        if (!server) set("BaudRate", entry.Port);
        set(server ? "XbrDeviceId" : "Station", state.DeviceId);
        set(server ? "DeviceId" : "XbrEquipmentId", state.ServerId);
        set(server ? "XbrHostEncoding" : "Encoding", state.Encoding);
        set(server ? "Encoding" : "XbrEquipmentEncoding", state.ServerEncoding);
        set("S0F0", state.InitializeSelect);
        set("AutoBack", state.AutoBack);
        set("SessionsMax", state.MaxSessions?.ToString() ?? "");
        set("XbrPractice", state.Practice);
        set("XbrSecsTab", state.Tab);
        WriteTree(element, server ? state.Equipment ?? SecsTemplates.Equipment() : state.Hosts ?? SecsTemplates.Host());
        var other = server ? state.Hosts : state.Equipment;
        if (other != null)
        {
            var root = new XElement("Messages");
            WriteTree(root, other);
            string xml = root.ToString(SaveOptions.DisableFormatting);
            if (xml.Length > 524288) throw new InvalidDataException("配套 SECS 消息树内容过长。");
            set("XbrPeerTree", xml);
        }
    }
}
