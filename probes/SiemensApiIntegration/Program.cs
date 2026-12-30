using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xbr.Communication;

var index = PlcDrivers.Find("FormSiemensWebApi");
var driver = PlcDrivers.All[index];
int total = 0;
void Test(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    total++;
}
async Task Reject(Func<Task> operation, string label)
{
    try { await operation(); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or HslOperationException or FormatException or NotSupportedException)
    {
        total++; return;
    }
    throw new InvalidOperationException("Should reject " + label);
}
const string local = "127.0.0.1";
var plc = new IndustrialPlcService();
int port = LoopbackPort.Select(false);
var options = driver.Defaults() with { ReceiveTimeout = 1200, ConnectTimeout = 1100 };
Test(driver.IsSiemensApi && driver.Address == SiemensApi.Sample && driver.Port == 443, "defaults");
SiemensApiEvent[] history;
var memory = Path.Combine(Path.GetTempPath(), $"xbr-api-{Guid.NewGuid():N}.bin");
try
{
    await Reject(() => plc.StartServerAsync(index, port, options with { LoopbackOnly = false }), "wildcard bind");
    await plc.StartServerAsync(index, port, options);
    plc.Simulator.Traffic.Recording = true;
    await plc.SetTraceAsync(true);
    await plc.ConnectAsync(index, local, port, options, webUser: "test-name", webPassword: "test-never-sent");
    Test(plc.Negotiated == "本机模拟 · HTTP", "local transport");
    var first = await plc.ReadAsync(SiemensApi.Sample, "Int16", 1);
    Test(first == "123", "sample = " + first);
    await plc.WriteAsync(SiemensApi.Sample, "Int16", "-140");
    Test(await plc.ReadAsync(SiemensApi.Sample, "Int16", 1) == "-140", "negative");
    var data = await plc.ReadApiVariablesAsync(SiemensApi.Sample + "; " + SiemensApi.Second + ";" + SiemensApi.Label + ";" + SiemensApi.Temperature + ";" + SiemensApi.Flag);
    Test(data.Select(x => x.Display).SequenceEqual(["-140", "456", "装配线 A", "25.5", "true"]), "typed results " + string.Join(",", data.Select(x => x.Display)));
    Test(await plc.ReadApiModeAsync() == "RUN", "mode");
    Test(await plc.ReadApiVersionAsync() == "2.0", "version");
    await plc.PingApiAsync();
    Test(await plc.ReadApiClockAsync(SiemensApi.Clock) == new DateTime(2026, 1, 2, 10, 20, 30), "seed date");
    Test(data.Select(x => x.Type).SequenceEqual(["Integer", "Integer", "String", "Float", "Boolean"]), "typed values");
    Test(plc.Simulator.SiemensApiHistory.GroupBy(x => x.Batch).Count(g => g.Count() == 5) == 1, "one request for five variables");
    Test((await plc.ReadApiRawAsync(SiemensApi.Temperature)).SequenceEqual(new byte[] { 65, 204, 0, 0 }), "raw float");
    var time = new DateTime(2024, 2, 29, 23, 59, 58, 678);
    await plc.WriteApiClockAsync(SiemensApi.Clock, time);
    Test(await plc.ReadApiClockAsync(SiemensApi.Clock) == time, "date down to milliseconds");
    Test(Convert.ToHexString(await plc.ReadApiRawAsync(SiemensApi.Clock)).StartsWith("24022923595867"), "S7 BCD");
    int count = plc.Simulator.SiemensApiHistory.Length;
    await Reject(() => plc.WriteApiClockAsync(SiemensApi.Clock, time.AddYears(70)), "unsupported date");
    await Reject(() => plc.ReadApiVariablesAsync(" ; "), "empty batch");
    await Reject(() => plc.ReadApiVariablesAsync(string.Join(';', Enumerable.Repeat(SiemensApi.Sample, 65))), "batch too large");
    Test(plc.Simulator.SiemensApiHistory.Length == count, "local validation without send");
    await Reject(() => plc.ReadApiVariablesAsync(SiemensApi.Sample + ";missing"), "invalid variable in batch");
    await Reject(() => plc.ReadApiRawAsync("missing"), "unknown raw variable");
    foreach (var (kind, value, expected, amount) in new (string, string, string, ushort)[]
    {
        ("Int16", "[-10,20,30]", "-10, 20, 30", 3),
        ("UInt16", "65535", "65535", 1),
        ("UInt32", "4294967295", "4294967295", 1),
        ("Int32", "-1234567", "-1234567", 1),
        ("Int64", "-123456789012", "-123456789012", 1),
        ("UInt64", "18312345678901234567", "18312345678901234567", 1),
        ("Float", "-12.5", "-12.5", 1),
        ("Double", "12.875", "12.875", 1),
        ("Hex", "A5 88 77 12", "A5887712", 4),
        ("Byte", "205", "205", 1),
        ("Byte", "[255,0,45]", "255, 0, 45", 3),
        ("String", "ABC · 生产线 2", "ABC · 生产线 2", 1),
        ("Bool", "true", "True", 1),
        ("Bool", "[true,false,true]", "True, False, True", 3)
    })
    {
        string address = "\"测试\"." + kind;
        await plc.WriteAsync(address, kind, value);
        var remote = await plc.ReadAsync(address, kind, amount);
        Test(remote == expected, kind + " client = " + remote);
        var server = await plc.ReadAsync(address, kind, amount, true);
        Test(server == expected, kind + " local = " + server);
        await plc.WriteAsync(address, kind, value, true);
        Test(await plc.ReadAsync(address, kind, amount) == expected, kind + " local write");
    }
    await plc.SaveMemoryAsync(memory);
    await plc.WriteAsync(SiemensApi.Sample, "Int16", "345");
    await plc.LoadMemoryAsync(memory);
    Test(await plc.ReadAsync(SiemensApi.Sample, "Int16", 1) == "-140", "memory restored");
    await plc.DisconnectAsync();
    Test(plc.Simulator.SiemensApiHistory[^1].Method == "Api.Logout", "logout");
    history = plc.Simulator.SiemensApiHistory;
    Test(!JsonSerializer.Serialize(history).Contains("test-") && history[0] == new SiemensApiEvent(1, "Api.Login", "", "", "", ""), "no login parameters in history");
    Test(!plc.Simulator.Traffic.Recording && plc.Simulator.Traffic.Counters.Buffered == 0 && plc.Simulator.Traffic.Counters.Received > 10, "counters but no raw traffic");
    Test(!plc.Traffic.Recording && plc.Traffic.Snapshot().Total == 0, "no client recording");
    await plc.StopServerAsync();
    await plc.StartServerAsync(index, port, options with { RemoteWrite = false });
    await plc.ConnectAsync(index, "localhost", port, options);
    await Reject(() => plc.WriteAsync(SiemensApi.Sample, "Int16", "313"), "remote write disabled");
    await Reject(() => plc.WriteApiClockAsync(SiemensApi.Clock, time), "clock write disabled");
    Test(await plc.ReadAsync(SiemensApi.Sample, "Int16", 1) == "123", "failed remote write unchanged");
    await plc.WriteAsync(SiemensApi.Sample, "Int16", "222", true);
    Test(await plc.ReadAsync(SiemensApi.Sample, "Int16", 1) == "222", "read-only still allows local seed");
}
finally
{
    if (File.Exists(memory)) File.Delete(memory);
    try { await plc.DisconnectAsync(); }
    finally { await plc.StopServerAsync(); }
}
using (var listener = new TcpListener(IPAddress.Loopback, port)) { listener.Start(); Test(true, "released"); }
if (args.Contains("--baseline")) File.WriteAllText("docs/baseline/siemens-api.json", JsonSerializer.Serialize(new
{
    total, protocol = "Siemens Web API", hardware = false, loopback = true,
    observed = history.Take(16), count = history.Length
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Siemens Web API · {total} checks passed.");
