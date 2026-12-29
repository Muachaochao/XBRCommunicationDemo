using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Xbr.Desktop.Models;

public sealed partial class CncNodeRow : ObservableObject
{
    private XElement? source;
    [ObservableProperty] private string name = "新节点";
    [ObservableProperty] private string english = "New node";
    [ObservableProperty] private string method = "";
    [ObservableProperty] private string condition = "cmd == 0x21 && count == 1 && code[0] == 0x0000";
    [ObservableProperty] private string note = "";
    [ObservableProperty] private string delay = "0";
    [ObservableProperty] private bool close;
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private string frames = "";

    public static CncNodeRow FromXml(XElement xml) => new()
    {
        source = new XElement(xml),
        Name = (string?)xml.Attribute("name") ?? "",
        English = (string?)xml.Attribute("nameEn") ?? "",
        Method = (string?)xml.Attribute("method") ?? "",
        Condition = (string?)xml.Attribute("condition") ?? "",
        Note = (string?)xml.Attribute("note") ?? "",
        Delay = (string?)xml.Attribute("delay") ?? "0",
        Close = (bool?)xml.Attribute("close") ?? false,
        Enabled = (bool?)xml.Attribute("enabled") ?? true,
        Frames = string.Join(Environment.NewLine, xml.Elements("Frame").Select(frame => frame.Value))
    };

    public XElement ToXml()
    {
        var node = source == null ? new XElement("Node") : new XElement(source);
        node.SetAttributeValue("name", Name.Trim());
        node.SetAttributeValue("nameEn", English);
        node.SetAttributeValue("method", Method);
        node.SetAttributeValue("condition", Condition);
        node.SetAttributeValue("note", Note);
        node.SetAttributeValue("delay", Delay);
        node.SetAttributeValue("close", Close);
        node.SetAttributeValue("enabled", Enabled);
        node.Elements("Frame").Remove();
        foreach (var line in Frames.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            node.Add(new XElement("Frame", line));
        return node;
    }
}
