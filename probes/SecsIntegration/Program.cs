using System.Net;
using System.Net.Sockets;
using System.Xml;
using System.Xml.Linq;
using Xbr.Communication;

int passed = 0;
void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
    passed++;
}
async Task Wait(Func<bool> done, string name)
{
    for (int i = 0; i < 180; i++)
    {
        if (done()) { Check(true, name); return; }
        await Task.Delay(25);
    }
    throw new TimeoutException(name);
}

var hosts = SecsTemplates.Host();
var replies = SecsTemplates.Equipment();
Check(hosts.Length == 71 && SecsTemplates.ProgramExamples().Length == 2 && replies.Length == 56, "HSMS catalog");
foreach (var item in hosts.Concat(SecsTemplates.ProgramExamples()).Concat(replies))
{
    item.Validate();
    var roundTrip = SecsTemplate.FromXml(XElement.Parse(item.ToXml().ToString()));
    Check(roundTrip == item, item.Display + " XML round-trip");
    var formatted = SecsCodec.Preview(item.Xml, 0);
    Check(SecsCodec.Preview(formatted.Xml, 0).Hex == formatted.Hex, item.Display + " body");
    if (item.Alternate != null) SecsCodec.Preview(item.Alternate, 0);
}

foreach (var bad in new[] { "<foo />", "<List>text</List>", "<UInt32 Value=\"-1\"/>",
    "<Binary Value=\"0XGG\"/>", "<!DOCTYPE a><List/>", new string('x', 65537),
    string.Concat(Enumerable.Repeat("<List>", 36)) + string.Concat(Enumerable.Repeat("</List>", 36)) })
{
    try { SecsCodec.Preview(bad, 0); throw new Exception("Invalid SECS XML accepted: " + bad[..Math.Min(18, bad.Length)]); }
    catch (Exception e) when (e is InvalidDataException or XmlException or ArgumentException or FormatException or OverflowException)
    { Check(true, "Bad XML rejected"); }
}
foreach (int index in Enumerable.Range(0, 5))
    Check(SecsCodec.Preview("<ASCII Value=\"ABC\"/>", index).Hex.Length > 0, "Encoding " + index);

var peer = new SecsService();
var host = new SecsService();
peer.SetRules(true, replies);
host.SetRules(false, hosts);
int port = LoopbackPort.Select();
var options = new SecsOptions("127.0.0.1", port, ConnectTimeout: 2200, ReceiveTimeout: 2200);
try
{
    await peer.StartAsync(options);
    await host.ConnectAsync(options);
    await Wait(() => peer.Sessions == 1, "Connect");
    SecsTemplate Find(string key) => hosts.Single(x => x.Key == key);
    var result = await host.SendAsync(Find("S1F1"), true);
    Check(result.Xml.Contains("MDLN") && result.Xml.Contains("SOFTRev"), "S1F1 read");
    await Wait(() => peer.Snapshot()!.Items.Length >= 2, "S1F2 TX logged");
    var trace = peer.Snapshot()!.Items;
    Check(trace[0].MessageId == trace[1].MessageId && trace[0].Header == "S1F2", "S1F2 ID");
    Check((await host.GemAsync("S1F1", [])).Contains("MDLN"), "GEM online");
    try { await host.GemAsync("S1F11", []); throw new Exception("Reference SVID accepted"); }
    catch (FormatException) { Check(true, "Original non-numeric SVID"); }
    try { await host.GemAsync("S1F13", []); throw new Exception("Original S1F13 accepted"); }
    catch (HslOperationException ex) { Check(ex.Message.Contains("denied"), ex.Message); }
    var refused = host.Snapshot()!.Items;
    Check(refused[0] is { Direction: "RX", Header: "S1F14" } && refused[1] is { Direction: "TX", Header: "S1F13 W" }
        && refused[0].MessageId == refused[1].MessageId && refused[0].Body.Hex.Contains("01"), "GEM denial trace");
    Check(await host.GemAsync("S1F15", []) == "1", "S1F15 denied");
    Check(await host.GemAsync("S1F17", []) == "1", "S1F17 denied");
    Check((await host.GemAsync("S2F13", [])).Contains("List"), "S2F13 constants");
    peer.SetRules(true, SecsTemplates.Practice(replies));
    var names = await host.GemAsync("S1F11", []);
    Check(names.Contains("Temperature") && names.Contains("Pressure"), names);
    Check((await host.GemAsync("S1F11", [1, 2])).Contains("kPa"), "S1F11 with IDs");
    Check(host.Snapshot()!.Items[1].Body.Size > 0 && host.Snapshot()!.Items[0].Body.Xml.Contains("Pressure"), "GEM data trace");
    Check((await host.GemAsync("S1F13", [])).Contains("gemsim"), "S1F13 accepted");
    Check(await host.GemAsync("S1F15", []) == "0", "S1F15 allowed");
    Check(await host.GemAsync("S1F17", []) == "0", "S1F17 allowed");

    // Exercise each canned response and match both ID and function number.
    foreach (var equipment in replies)
    {
        var request = hosts.FirstOrDefault(x => x.Key == equipment.Key) ?? equipment with { Xml = "", Alternate = null };
        var answer = await host.SendAsync(request, true);
        var id = host.Snapshot()!.Items[0].MessageId;
        await Wait(() => peer.Snapshot()!.Items[0] is { Direction: "TX" } tx && tx.MessageId == id,
            equipment.Key + " missing TX " + id);
        var pair = peer.Snapshot()!.Items;
        Check(pair[0].MessageId == pair[1].MessageId && pair[0].Direction == "TX" && pair[1].Direction == "RX" &&
            pair[0].Header == $"S{equipment.Stream}F{equipment.Function + 1}" &&
            pair[0].Body.Hex == answer.Hex, equipment.Key + $" paired response: {pair[0].MessageId}/{pair[1].MessageId} {pair[0].Body.Hex} / {answer.Hex}");
    }

    foreach (byte stype in new byte[] { 1, 5, 9 })
    {
        await host.ControlAsync(0, stype);
        await Wait(() => peer.Snapshot()!.Items.Any(x => x.Header == $"控制帧 0/{stype}"), "Control " + stype);
    }
    var deviceRead = await peer.SendAsync(Find("S1F1"), true, true, 2200);
    Check(deviceRead.Xml.Contains("List"), "Equipment S1F1 auto reply");
    await peer.SendAsync(Find("S5F3"), false, true);
    await Wait(() => host.Snapshot()!.Items.Any(x => x.Header.StartsWith("S5F3")), "Push from equipment");
    await host.DisconnectAsync();
    await Wait(() => peer.Sessions == 0, "Disconnect releases session");
    await host.ConnectAsync(options with { Select = true, AutoBack = false, EncodingIndex = 2 });
    await Wait(() => peer.Snapshot()!.Items[0].Header == "控制帧 0/2", "S0F0 initialization");
    // A custom host reply is used when the built-in HSL responder is off.
    host.SetRules(false, [Find("S1F1") with { Alternate = "<List><ASCII Value=\"HOST\" /></List>", Wait = false }]);
    var manual = await peer.SendAsync(Find("S1F1"), true, true, 1600);
    Check(manual.Xml.Contains("HOST"), "Custom host reply");
    await host.DisconnectAsync();
    await peer.StopAsync();
    var unicode = options with { EncodingIndex = 2 };
    const string data = "<List><ASCII Value=\"工位 A\" /><UInt32 Value=\"42\" /></List>";
    peer.SetRules(true, [new(8, 1, true, "回读", data)]);
    await peer.StartAsync(unicode);
    await host.ConnectAsync(unicode);
    var customReply = await host.SendAsync(new(8, 1, true, "查询", ""), true);
    Check(customReply.Xml.Contains("工位 A") && customReply.Hex.Contains("00 00 00 2A"), "UTF8 and UInt32");
    await peer.SendAsync(new(8, 3, false, "广播", data), false, true);
    await Wait(() => host.Snapshot()!.Items.Any(x => x.Header == "S8F3" && x.Body.Xml.Contains("工位 A")), "UTF8 broadcast");
    peer.Clear();
    Check(peer.Snapshot()!.Items.Length == 0 && peer.ServerCounters.Sent > 0, "Clear retains traffic counters");
}
finally
{
    await host.DisconnectAsync();
    await peer.StopAsync();
}
using var check = new TcpListener(IPAddress.Loopback, port);
check.Start();
check.Stop();
Console.WriteLine("SECS pass " + passed);
