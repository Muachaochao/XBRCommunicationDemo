using System.Text;
using Xbr.Communication;

int passed = 0;
void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
    passed++;
}

async Task Wait(Func<bool> done, string name)
{
    for (int i = 0; i < 120; i++)
    {
        if (done()) { Check(true, name); return; }
        await Task.Delay(50);
    }
    throw new TimeoutException(name);
}

void Reject(Action action, string name)
{
    try { action(); }
    catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
    {
        Check(true, name);
        return;
    }
    throw new Exception(name);
}

Check(OpenPreset.Client.Count == 37 && OpenPreset.Server.Count == 31, "template count");
foreach (var option in OpenPreset.Client.Concat(OpenPreset.Server))
{
    var packet = new OpenRequest(option.EffectiveMid ?? option.Mid, Fields: option.InitialFields).Bytes();
    Check(packet[^1] == 0 && int.Parse(Encoding.ASCII.GetString(packet, 0, 4)) == packet.Length - 1, option.Display);
}
foreach (var rule in OpenRule.BuiltIns)
{
    rule.Validate();
    string payload = "0400" + rule.Mid.ToString("D4") + rule.Revision.ToString("D3") + "0" + new string('1', 388);
    var frame = OpenFrame.Parse(payload);
    Check(OpenRule.Read(frame).Length == rule.Fields.Length, "Layout " + rule.Label);
}
Reject(() => new OpenRequest(10000).Bytes(), "MID");
Reject(() => new OpenRequest(10, 1000).Bytes(), "Revision");
Reject(() => new OpenRequest(10, Station: 10).Bytes(), "Station");
Reject(() => new OpenRequest(10, Spindle: 100).Bytes(), "Spindle");
Reject(() => new OpenRequest(10, Fields: "中文").Bytes(), "Non ASCII");
Reject(() => new OpenRequest(10, Fields: "abc\0").Bytes(), "Null");
Reject(() => new OpenRequest(10, Fields: new string('0', 9980)).Bytes(), "Length overflow");
Reject(() => new OpenField("x", "21-22").Bounds(true), "Empty indexed field");
Reject(() => new OpenField("x", "20-2").Bounds(false), "Reversed field");
Check(new OpenRequest(10, Fields: new string('0', 9979)).Bytes().Length == 10000, "Largest message");
var inbox = new OpenInbox();
for (int i = 1; i <= 201; i++) inbox.Accept($"0020{i:D4}0010        ");
Check(inbox.Snapshot()!.Last is { Length: 200 } rows && rows[0].Number == "0002", "200 MIDs");
for (int i = 0; i < 1001; i++) inbox.Accept("002400740010        " + i.ToString("D4"));
var alarms = inbox.Snapshot()!.Alarms;
Check(alarms.Length == 1000 && alarms[0].Code == "1000" && alarms[^1].Code == "0001", "1000 alarms FIFO");
inbox.ClearAlarms();
Check(inbox.Snapshot()!.Alarms.Length == 0, "clear alarms");
const string active = "005300710010        01E406021031042024-07-03:17:08:12";
inbox.Accept(active);
var firstAlarm = inbox.Snapshot()!.Alarms.Single();
Check(inbox.MarkConfirmed(firstAlarm.Sequence), "Acknowledge current");
inbox.Accept(active);
Check(inbox.Snapshot()!.Alarms.Single().ConfirmedAt != null, "Repeat current alarm must keep confirmation");
inbox.Accept(active.Replace("E406", "E407"));
Check(inbox.Snapshot()!.Alarms.Length == 2 && !inbox.MarkConfirmed(firstAlarm.Sequence), "Stale confirmation");
var host = new OpenProtocolService();
var peer = new OpenProtocolService();
var port = LoopbackPort.Select();
try
{
    await host.StartAsync(port);
    await peer.ConnectAsync(new("127.0.0.1", port, 2000, 2000));
    Console.WriteLine(peer.Snapshot().Connection);
    Check(host.Peers == 1 && peer.Snapshot().Connection.Contains("已订阅"), "Handshake + 0060");
    var ids = await peer.ReadAsync(new(10));
    Check(ids.Mid == 11 && OpenRule.Read(ids).Select(row => row.Value).SequenceEqual(["002", "001002"]), "Parameter sets");
    var parameters = await peer.ReadAsync(new(12, Fields: "001"));
    Check(parameters.Mid == 13 && OpenRule.Read(parameters)[0].Value == "001", "Read parameter");
    var result = await peer.ReadAsync(new(70));
    Check(result.Mid == 5 && peer.Snapshot().Subscribed, "Subscribe alarms");
    try { await peer.ReadAsync(new(70)); throw new Exception("Duplicate subscription accepted"); }
    catch (HslOperationException) { Check(true, "Duplicate subscription rejected"); }
    await Wait(() => peer.Snapshot().Alarms.Any(x => x is { Code: "E404", Controller: "1", Tool: "1" }), "Alarm push");
    await Wait(() => peer.Snapshot().Last.Any(x => x.Frame.Mid == 61), "Tightening data");
    var custom = new OpenRule(11, 1, false, [new(" IDs", "[24-N]")]);
    Check(OpenRule.Read(ids, [custom]).Single().Value == "001002", "Custom decoder");
    await host.PublishAsync(new(74, Fields: "E406"));
    await host.PublishAsync(new(76, Fields: "011\n02E404\n031\n041\n052024-07-03:17:08:12"));
    await Wait(() => peer.Snapshot().Alarms.Any(x => x.Frame.Mid == 74 && x.Code == "E406"), "Alarm acknowledgement");
    await Wait(() => peer.Snapshot().Alarms.Any(x => x.Frame.Mid == 76 && x.DeviceTime == "2024-07-03:17:08:12"), "Alarm status");
    Check((await peer.ReadAsync(new(78))).Mid == 5, "Local 0078");
    Check((await peer.ReadAsync(new(73))).Mid == 5 && !peer.Snapshot().Subscribed, "Unsubscribe");
    await Wait(() => host.Snapshot() is { Received: >= 8, Sent: >= 6 }, "Server traffic");
    await peer.DisconnectAsync();
    await Wait(() => host.Peers == 0, "Client released");
    await peer.ConnectAsync(new("127.0.0.1", port, Extra: "900-901,902"));
    Check((await peer.ReadAsync(new(80))).Mid == 81, "Reconnect and read time");
    await host.PublishAsync(new(900, Fields: "T0001"));
    await Wait(() => peer.Snapshot().Last.Any(s => s.Frame.Mid == 900), "Extra push");
}
finally
{
    await peer.DisconnectAsync();
    Console.WriteLine($"Server {host.Inbox.Counts}, last " + string.Join(" ", host.Snapshot().Traffic.Take(12).Select(p => p.Direction + p.Number)));
    await host.StopAsync();
}
await host.StartAsync(port);
await host.StopAsync();
Check(host.Peers == 0, "Port released");
Console.WriteLine($"Open Protocol tests passed: {passed}.");
