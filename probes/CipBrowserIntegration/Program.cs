using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xbr.Communication;

const string host = "127.0.0.1";
var checks = new List<string>();
void Test(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException("CIP Browser · " + label);
    checks.Add(label);
}
async Task Reject(Func<Task> run, string label, string expected = "")
{
    try { await run(); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or FormatException
                                  or OperationCanceledException or HslOperationException or InvalidDataException)
    {
        Test(error.Message.Contains(expected, StringComparison.Ordinal), label);
        return;
    }
    throw new InvalidOperationException("Unexpected success · " + label);
}
int index = PlcDrivers.Find("FormAllenBrandlyBrowser");
int standard = PlcDrivers.Find("FormAllenBrandly");
var driver = PlcDrivers.All[index];
var settings = driver.Defaults() with { ConnectTimeout = 1600, ReceiveTimeout = 1600 };
var plc = new IndustrialPlcService();
var other = new IndustrialPlcService();
int port = LoopbackPort.Select();
CipCatalog catalog = new([], 0);
CipValue[] rootValues = [];
var blocks = new Dictionary<string, CipValue[]>();
Test(driver.IsCipBrowser && driver.IsCip && driver.Port == 44818 && driver.ServerForm == null, "driver metadata");
Test(settings.Slot == 0 && settings.CipRoute.Length == 0, "slot and route defaults");
Test(PlcDrivers.All[standard].HasCipBrowser && !PlcDrivers.All[PlcDrivers.Find("FormOmronCip")].HasCipBrowser, "driver scope");
async Task<CipValue[]> Fields(CipSymbol block)
{
    long before = plc.Simulator.Traffic.Counters.Received;
    var values = await plc.ReadCipAsync(block.Children, block);
    Test(values.All(v => v.Error == ""), block.Path + " member read · " + string.Join(",", values.Select(v => v.Error)));
    Test(plc.Simulator.Traffic.Counters.Received == before + 1, block.Path + " one request per structure");
    return values;
}
string Value(CipValue[] values, string name) => values.Single(x => x.Symbol.Name == name).Text;
CipSymbol Tag(string path) => catalog.Roots.Single(x => x.Path == path);
try
{
    await Reject(() => plc.BrowseCipAsync(), "disconnected");
    await Reject(() => plc.StartServerAsync(index, port, settings with { LoopbackOnly = false }), "loopback only", "回环");
    await plc.StartServerAsync(index, port, settings);
    await Reject(() => plc.ConnectAsync(index, host, port, settings with { CipRoute = new string('0', 257) }), "route length");
    await plc.ConnectAsync(index, host, port, settings);
    long start = plc.Simulator.Traffic.Counters.Received;
    await Reject(() => plc.BrowseCipAsync("("), "regex syntax");
    await Reject(() => plc.BrowseCipAsync(new string('a', 513)), "regex length");
    using var stop = new CancellationTokenSource();
    stop.Cancel();
    await Reject(() => plc.BrowseCipAsync(token: stop.Token), "cancelled enumeration");
    Test(start == plc.Simulator.Traffic.Counters.Received, "invalid filters send no request");

    catalog = await plc.BrowseCipAsync();
    Test(catalog.Roots.Length == 20 && catalog.TemplateCount == 5, "20 symbols, 5 templates");
    Test(plc.Simulator.Traffic.Counters.Received == start + 13, "3 enumeration and 10 template messages");
    foreach (var tag in catalog.Roots)
    {
        Test(tag.Visible && tag.Warning == "" && tag.Instance > 0 && tag.Path == tag.Name, "symbol " + tag.Path);
        if (tag.IsStructure)
        {
            Test(tag.Children.Length >= 3, tag.Path + " template available");
            blocks[tag.Path] = await Fields(tag);
        }
    }
    rootValues = await plc.ReadCipAsync(catalog.Roots);
    foreach (var read in rootValues)
        Test(read.Error.Length == 0 && (read.Text.Length == 0) == read.Symbol.IsStructure, read.Symbol.Path + " " + read.Text);
    Test(Value(rootValues, "OUT") == "100" && Value(rootValues, "Program:MainProgram.BA") == "True", "scalar and program scope");
    Test(Tag("INTTEST").Length == 1 && Value(rootValues, "INTTEST").Contains("640"), "single-element DINT array");
    Test(Value(rootValues, "Selector_Switch") == "True" && Value(rootValues, "SelectorSwitch") == "True", "packed boolean tags");

    Test(Value(blocks["TEST"], "Temperature") == "23.5" && Value(blocks["TEST"], "Flow").Contains("1.75"), "float and float array");
    Test(Value(blocks["TEST"], "Ready") == "True" && Value(blocks["TEST"], "Alarm") == "False", "shared byte flags");
    Test(Value(blocks["TIMER1"], "EN") == "True" && Value(blocks["TIMER1"], "DN") == "False", "bits 31 and 29");
    Test(Value(blocks["COUNT"], "ACC") == "219" && Value(blocks["COUNT"], "CU") == "True", "counter");
    Test(Value(blocks["Program:MainProgram.SCL_01"], "Output") == "30", "program structure");
    var test = Tag("TEST");
    var rpm = test.Children.Single(t => t.Name == "RPM");
    var rpmPage = rpm.Elements(1, 2);
    Test(rpmPage.Length == 2 && rpmPage[0].Path == "TEST.RPM[1]" && rpmPage[1].IsLeaf, "array page");
    Test((await plc.ReadCipAsync(rpmPage))[0].Text == "820", "indexed member");
    var stage = Tag("peifangs").Children.Single(t => t.Name == "Stages");
    var stages = stage.Elements();
    Test(stages.Length == 2 && stages[1].Path == "peifangs.Stages[1]" && stages[0].IsStructure && !stages[0].IsArray,
        "nested structure array");
    var preset = stages[1].Children.Single(t => t.Name == "PRE");
    Test(preset.Path == "peifangs.Stages[1].PRE" && preset.Offset == 6 && preset.ValueType == "Int32", "qualified path and offset");
    blocks[stages[1].Path] = await Fields(stages[1]);
    Test(Value(blocks[stages[1].Path], "PRE") == "1500", "second timer");

    long before = plc.Simulator.Traffic.Counters.Received;
    await Reject(() => plc.ReadCipAsync(stages[0].Children, stages[1]), "other structure");
    await Reject(() => plc.ReadCipAsync([preset], token: stop.Token), "cancelled read");
    await Reject(() => plc.WriteCipAsync(rpm, "400"), "array write needs index");
    await Reject(() => plc.WriteCipAsync(test, "400"), "no whole structure write");
    await Reject(() => plc.WriteCipAsync(preset, "[1,2]"), "no array in scalar write");
    await Reject(() => Task.FromResult(stage.Elements(-1)), "negative index");
    await Reject(() => Task.FromResult(stage.Elements(2)), "index boundary");
    await Reject(() => Task.FromResult(stage.Elements(0, 257)), "page upper bound");
    Test(before == plc.Simulator.Traffic.Counters.Received, "invalid reads and writes leave wires idle");

    Test((await plc.WriteCipAsync(preset, "1875")).Text == "1875", "write nested preset");
    Test(Value(await Fields(stages[0]), "PRE") == "1500" && Value(await Fields(stages[1]), "PRE") == "1875", "stage isolation");
    Test((await plc.WriteCipAsync(rpmPage[0], "920")).Text == "920", "indexed word write");
    Test(Value(await Fields(test), "RPM").Contains("920"), "array field reflected");
    Test((await plc.WriteCipAsync(test.Children[0], "25.25")).Text == "25.25", "float write");
    Test((await plc.WriteCipAsync(test.Children.Single(x => x.Name == "Alarm"), "true")).Text == "True", "bit write");
    var changed = await Fields(test);
    Test(Value(changed, "Temperature") == "25.25" && Value(changed, "Ready") == "True" && Value(changed, "Alarm") == "True",
        "updated structure and adjacent bit");
    Test((await plc.WriteCipAsync(Tag("OUT"), "405")).Text == "405", "write output");
    Test(await plc.ReadAsync("OUT", "Int32", 1) == "405", "generic pane reads browser value");
    await plc.WriteAsync("OUT", "Int32", "406");
    Test((await plc.ReadCipAsync([Tag("OUT")]))[0].Text == "406", "browser reads generic pane value");

    before = plc.Simulator.Traffic.Counters.Received;
    var filtered = await plc.BrowseCipAsync("^(TEST|TIMER1)$");
    Test(filtered.Roots.Length == 20 && filtered.Roots.Count(t => t.Visible) == 2 &&
        filtered.Roots.Single(t => t.Path == "COUNT").Children.Length == 0, "regex tree only");
    Test(plc.Simulator.Traffic.Counters.Received == before + 3, "session caches templates by type ID");
    await other.ConnectAsync(standard, host, port, settings);
    await Reject(() => other.ReadCipAsync([preset]), "cross connection node");
    await Reject(() => other.WriteCipAsync(preset, "1"), "cross connection write");
    Test(await other.ReadAsync("peifangs.Stages[1].PRE", "Int32", 1) == "1875", "second client");
    Test((await other.BrowseCipAsync()).TemplateCount == 5, "standard EtherNet/IP browser");
    await other.DisconnectAsync();
    await plc.DisconnectAsync();
    await plc.ConnectAsync(index, host, port, settings);
    await Reject(() => plc.ReadCipAsync([preset]), "stale node");
    Test((await plc.BrowseCipAsync("^TEST$")).TemplateCount == 1, "reconnect drops template cache");
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
    await plc.StartServerAsync(standard, port, settings with { RemoteWrite = false });
    await plc.ConnectAsync(index, host, port, settings);
    var restricted = (await plc.BrowseCipAsync("^OUT$")).Roots.Single(t => t.Visible);
    await Reject(() => plc.WriteCipAsync(restricted, "777"), "read-only service");
    Test((await plc.ReadCipAsync([restricted]))[0].Text == "100", "restart resets data and read-only value retained");
}
finally
{
    await other.DisconnectAsync();
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
}
using (var listener = new TcpListener(IPAddress.Loopback, port)) { listener.Start(); Test(true, "port released"); }
object Report(CipValue v) => new { v.Symbol.Name, v.Symbol.Path, v.Symbol.Code, v.Symbol.TypeName, v.Symbol.Offset, v.Text };
if (args.Contains("--baseline"))
    File.WriteAllText("docs/baseline/cip-browser.json", JsonSerializer.Serialize(new
    {
        count = checks.Count, checks, hardware = false, protocol = "HSL 13.0.4 AllenBradleyNet, 127.0.0.1, five synthetic local templates",
        roots = rootValues.Select(Report), structures = blocks.ToDictionary(k => k.Key, k => k.Value.Select(Report))
    }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"CIP Browser · {checks.Count} checks passed · {catalog.Roots.Length} symbols · {catalog.TemplateCount} templates.");
