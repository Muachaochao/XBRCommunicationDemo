using System.Xml.Linq;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public static partial class HslDeviceList
{
    private static OpenBookmark ReadOpen(XElement element, bool server)
    {
        var f = new Fields(element);
        OpenRequest ReadMessage(string key, bool publish)
        {
            var msg = new OpenRequest(f.Number(key + "MID", 10, 0, 9999),
                f.Number(key + "Revision", publish ? 10 : 1, 0, 999),
                f.Number(key + "StationID", publish ? 0 : -1, -1, 9),
                f.Number(key + "SpindleID", publish ? 0 : -1, -1, 99),
                f.Text(key + "DataField").ReplaceLineEndings("\n"));
            msg.Bytes(publish);
            return msg;
        }
        var rules = new List<OpenRule>();
        foreach (var row in element.Elements("OpenParseRules"))
        {
            if (rules.Count >= 100) throw new InvalidDataException("解析规则过多。");
            var meta = new Fields(row);
            var fields = row.Elements("OpenParseRuleItem").Take(129).Select(x =>
            {
                var item = new Fields(x);
                return new OpenField(item.Text("Name"), item.Text("DataIndex"), item.Text("Decs"));
            }).ToArray();
            var rule = new OpenRule(meta.Number("MID", 0, 0, 9999), meta.Number("Revision", 0, 0, 999),
                meta.Flag("WithIndex"), fields);
            rule.Validate();
            rules.Add(rule);
        }
        var extra = f.Text("SubMID");
        if (extra.Length > 2048) throw new InvalidDataException("订阅字段过长。");
        return new(f.Number("RevisonConnect", 1, -1, 999).ToString(), f.Flag("AutoAckControllerMessage"),
            f.Flag("MID9999", true), extra, ReadMessage("Read", false), ReadMessage("XbrPublish", true),
            f.Number("XbrOpenTab", server ? 4 : f.Number("SelectedTab", 0, 0, 3), 0, 5),
            f.Flag("SubStop"), f.Flag("SubFormat", true), rules.ToArray());
    }

    private static void WriteOpen(XElement element, OpenBookmark state)
    {
        var set = element.SetAttributeValue;
        void Put(string key, OpenRequest request)
        {
            set(key + "MID", request.Mid);
            set(key + "Revision", request.Revision);
            set(key + "StationID", request.Station);
            set(key + "SpindleID", request.Spindle);
            set(key + "DataField", request.Fields.ReplaceLineEndings("\n"));
        }
        set("RevisonConnect", state.ConnectRevision);
        set("AutoAckControllerMessage", state.AutomaticAck);
        set("MID9999", state.KeepAlive);
        set("SubMID", state.Extra);
        set("SubStop", state.Pause);
        set("SubFormat", state.Formatted);
        set("SelectedTab", state.Tab is >= 0 and <= 3 ? state.Tab : 0);
        set("XbrOpenTab", state.Tab);
        Put("Read", state.Read);
        Put("XbrPublish", state.Publish);
        foreach (var rule in state.Rules)
        {
            rule.Validate();
            element.Add(new XElement("OpenParseRules", new XAttribute("MID", rule.Mid),
                new XAttribute("Revision", rule.Revision), new XAttribute("WithIndex", rule.WithIndex),
                rule.Fields.Select(item => new XElement("OpenParseRuleItem", new XAttribute("Name", item.Name),
                    new XAttribute("DataIndex", item.Range), new XAttribute("Decs", item.Description)))));
        }
    }
}
