using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HslCommunication.Profinet.Siemens;
using HslCommunication.Profinet.Siemens.S7PlusHelper;
using Xbr.Communication;

int checks = 0;
void Test(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException("S7-PLUS · " + label);
    checks++;
}
async Task Reject(Func<Task> run, string label, string contains = "")
{
    try { await run(); }
    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or HslOperationException or NotSupportedException)
    {
        Test(ex.Message.Contains(contains, StringComparison.Ordinal), label + " · " + ex.Message);
        return;
    }
    throw new InvalidOperationException("S7-PLUS should reject " + label);
}

const string host = "127.0.0.1";
int index = PlcDrivers.Find("FormSiemensS7Plus");
var driver = PlcDrivers.All[index];
var settings = driver.Defaults() with { ConnectTimeout = 1600, ReceiveTimeout = 1600 };
Test(driver.IsS7 && driver.IsS7Plus && !driver.IsSerial && driver.Port == 102, "driver");
Test(driver.ReadAddress == S7Training.First && driver.BatchAddress == S7Training.First, "default address");
using (var live = driver.CreateClient(settings))
    Test(live is SiemensS7Plus, "manual client");
var db = new S7Object { Name = "A", RelationId = 0x8A0E0001 };
var raw = new S7Tag { LID = [10], Name = "B", ArrayLength = -1, TypeCode = 5 };
var member = S7Project.BlockMember(db, raw);
Test(member.GetLIDText() == S7Training.First && member.Tag == "'A'.'B'" && member.GetTypeText() == "Int(short)", "block LID");
var array = new S7Tag { LID = [0x8A0E0001, 21], Name = "C", ArrayLength = 20, TypeCode = 5, Tag = "'A'.'C'" };
var value = S7Project.ArrayElement(array, 16);
Test(value.GetLIDText() == "8A0E0001.15.10" && value.Tag == "'A'.'C'[16]" && value.ArrayLength < 0, "scalar array");
array.TypeCode = 0x11;
var nested = S7Project.ArrayElement(array, 7);
Test(nested.GetLIDText() == "8A0E0001.15.7.1" && nested.Name == "C[7]", "structure array");
var leaf = S7Project.StructureMember(nested, raw);
Test(leaf.GetLIDText() == "8A0E0001.15.7.1.A" && leaf.Tag == "'A'.'C'[7].'B'", "nested member");
Test(raw.GetLIDText() == "A" && array.GetLIDText() == "8A0E0001.15" && array.ArrayLength == 20, "do not mutate driver metadata");
await Reject(() => Task.FromResult(S7Project.ArrayElement(array, 20)), "array overflow");
await Reject(() => Task.FromResult(S7Project.ArrayElement(array, -1)), "negative index");

int port = LoopbackPort.Select(false);
var plc = new IndustrialPlcService();
var second = new IndustrialPlcService();
var variables = new List<S7Symbol>();
try
{
    await Reject(() => plc.BrowseS7BlocksAsync(), "before connect", "先连接");
    await Reject(() => plc.StartServerAsync(index, port, settings with { LoopbackOnly = false }), "wildcard", "回环");
    await plc.StartServerAsync(index, port, settings);
    await plc.SetTraceAsync(true);
    await plc.ConnectAsync(index, host, port, settings);
    Test(plc.S7Connection is { Practice: true, Pdu: > 0, SessionId: "—" } && plc.Negotiated == S7Training.Notice, "practice banner");
    var roots = await plc.BrowseS7BlocksAsync();
    Test(roots.Select(r => r.Name).SequenceEqual(["过程数据", "能耗"]), "DB listing");
    var process = await plc.BrowseS7SymbolsAsync(roots[0]);
    Test(process.Total == 7 && process.Entries.Length == 7, "DB1");
    variables.AddRange(process.Entries.Where(row => !row.IsBranch));
    var samples = process.Entries.Single(row => row.Kind == S7SymbolKind.Array);
    var equipment = process.Entries.Single(row => row.Kind == S7SymbolKind.Structure);
    var head = await plc.BrowseS7SymbolsAsync(samples, 0, 3);
    var tail = await plc.BrowseS7SymbolsAsync(samples, 3, 3);
    Test(head.Total == 4 && head.Entries.Length == 3 && head.Offset == 0 && samples.Count == 4, "array head");
    Test(tail.Total == 4 && tail.Entries.Length == 1 && tail.Entries[0].Name == "采样[3]" && tail.Offset == 3, "array tail");
    Test((await plc.BrowseS7SymbolsAsync(samples, 4)).Entries.Length == 0, "past end");
    variables.AddRange(head.Entries);
    variables.AddRange(tail.Entries);
    variables.AddRange((await plc.BrowseS7SymbolsAsync(equipment)).Entries);
    variables.AddRange((await plc.BrowseS7SymbolsAsync(roots[1])).Entries);
    Test(variables.Count == 13 && variables.Select(v => v.Address).Distinct().Count() == 13, "all leaf addresses");
    Test(variables.All(v => !v.IsBranch && !string.IsNullOrWhiteSpace(v.ValueType)), "all mapped");
    await Reject(() => plc.BrowseS7SymbolsAsync(samples, -1), "negative offset");
    await Reject(() => plc.BrowseS7SymbolsAsync(samples, 0, 257), "page too large");
    await Reject(() => plc.BrowseS7SymbolsAsync(samples, 0, 0), "empty page");
    await Reject(() => plc.BrowseS7SymbolsAsync(variables[0]), "leaf");
    await Reject(() => plc.ReadS7SymbolsAsync(roots[0]), "read branch");
    await Reject(() => plc.ReadS7SymbolsAsync(), "empty read");
    await Reject(() => plc.ReadS7SymbolsAsync(Enumerable.Repeat(variables[0], 65).ToArray()), "read too many");
    await Reject(() => plc.ResolveS7NameAsync(""), "empty name");
    await Reject(() => plc.ResolveS7NameAsync("'noSuchBlock'.'noSuchField'"), "invalid name");
    string[] initial = ["52", "35", "True", "12.5", "123456", "200", "201", "202", "203", "50001", "9728", "8.25", "12800"];
    string[] updates = ["-12", "32767", "False", "-1.25", "-123456", "456", "-78", "0", "283", "60000", "16728", "3.5", "19800"];
    var actual = await plc.ReadS7SymbolsAsync([.. variables]);
    Test(actual.SequenceEqual(initial), "initial data " + string.Join(", ", actual));
    for (int i = 0; i < variables.Count; i++)
    {
        var row = variables[i];
        string type = row.ValueType!;
        Test(await plc.ResolveS7NameAsync(row.Path) == row.Address, "resolve " + i);
        Test(await plc.ReadAsync(row.Path, type, 1) == initial[i], "symbolic read " + i);
        await plc.WriteAsync(row.Address, type, updates[i]);
        Test((await plc.ReadS7SymbolsAsync(row)).Single() == updates[i], "browser after typed write " + i);
        Test(await plc.ReadAsync(row.Address, type, 1, true) == updates[i], "data pool " + i);
    }
    Test((await plc.ReadS7SymbolsAsync([.. variables])).SequenceEqual(updates), "independent addresses");
    Test((await plc.ReadBatchAsync(S7Training.First, 2, "Int16")).Trim() == "-12", "batch");
    var first = new TagDefinition("入口", S7Training.First, "short");
    var flags = new TagDefinition("就绪", variables[2].Address, "bool");
    await plc.WriteTableCellAsync(first, "400");
    await plc.WriteTableCellAsync(flags, "True");
    var table = await plc.ReadTableAsync([first, flags, new("bad", S7Training.First, "ushort")]);
    Test(table[0].Success && table[0].Value == "400" && table[1].Success && table[1].Value == "True" && !table[2].Success, "table rows");
    long received = plc.Simulator.Traffic.Counters.Received;
    Test(received > 0, "S7-1200 protocol traffic");
    await Reject(() => plc.ReadAsync("DB1.0", "Int16", 1), "unknown physical address", "示例变量");
    await Reject(() => plc.ReadAsync(S7Training.First, "Int16", 2), "wrong size", "示例变量");
    await Reject(() => plc.ReadAsync(S7Training.First, "UInt16", 1), "wrong type", "示例变量");
    await Reject(() => plc.ReadBatchAsync(S7Training.First, 4, "Int16"), "oversized batch", "示例变量");
    await Reject(() => plc.WriteAsync(S7Training.First, "Int16", "[1,2]"), "oversized write", "示例变量");
    await Reject(() => plc.WriteAsync(S7Training.First, "UInt16", "5"), "wrong type write", "示例变量");
    await Reject(() => plc.WriteAsync(variables[2].Address, "Byte", "255", true), "pool type", "示例变量");
    Test(received == plc.Simulator.Traffic.Counters.Received, "no extra traffic after invalid calls");
    await second.ConnectAsync(index, "localhost", port, settings);
    await Reject(() => second.ReadS7SymbolsAsync(variables[0]), "other connection", "之前的连接");
    Test(await second.ReadAsync(S7Training.First, "Int16", 1) == "400", "shared pool");
    await plc.DisconnectAsync();
    Test(plc.S7Connection == null && plc.IsServerRunning, "disconnect leaves local service");
    await plc.ConnectAsync(index, host, port, settings);
    await Reject(() => plc.BrowseS7SymbolsAsync(roots[0]), "stale root", "之前的连接");
    await Reject(() => plc.ReadS7SymbolsAsync(variables[1]), "stale variable", "之前的连接");
    await second.DisconnectAsync();
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
    Test(!S7TrainingServer.IsLocal(host, port), "registration removed");
    await plc.StartServerAsync(index, port, settings with { RemoteWrite = false });
    await plc.ConnectAsync(index, host, port, settings);
    await Reject(() => plc.WriteAsync(S7Training.First, "Int16", "13"), "write disabled");
    Test(await plc.ReadAsync(S7Training.First, "Int16", 1) == "52", "read-only unchanged");
}
finally
{
    await second.DisconnectAsync();
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
}
using (var listener = new TcpListener(IPAddress.Loopback, port)) { listener.Start(); Test(true, "port released"); }
if (args.Contains("--baseline"))
    File.WriteAllText("docs/baseline/s7-plus.json", JsonSerializer.Serialize(new
    {
        checks, hardware = false, driver = "HSL 13.0.4 SiemensS7Plus", protocolExercised = "HSL S7-1200 on loopback, synthetic project only",
        pathSamples = new[] { member, value, nested, leaf }.Select(tag => tag.GetLIDText()),
        variables = variables.Select(v => new { v.Name, v.Path, v.Address, v.ValueType }),
        plusWireComparison = false
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
Console.WriteLine($"S7-PLUS · {checks} checks passed · paths and local S7-1200 exercise, no S7-PLUS wire comparison.");
