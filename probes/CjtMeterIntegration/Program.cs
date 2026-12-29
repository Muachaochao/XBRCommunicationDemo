
using System.Text.Json;
using Xbr.Communication;

var checks = new List<object>();
var failures = 0;
static void Assert(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}
static void Same(string expected, string actual) => Assert(expected == actual, $"Expected {expected}, got {actual}");

async Task Verify(string name, Func<Task> test)
{
    try
    {
        await test();
        checks.Add(new { name, passed = true });
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {error.GetBaseException().Message}");
        checks.Add(new { name, passed = false, error = error.GetBaseException().Message });
    }
}


static async Task Reject(Func<Task> action)
{
    try { await action(); }
    catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or HslOperationException or OperationCanceledException) { return; }
    throw new Exception("Invalid request was accepted");
}

foreach (bool serial in new[] { false, true })
{
    var label = serial ? "Serial over TCP" : "TCP";
    var m = new CjtMeterService();
    var opt = new PlcOptions { ReceiveTimeout = 1200, ConnectTimeout = 2000 };
    await using var host = new CjtMeterSimulator();
    var defaults = new CjtOptions(Fe: !serial);
    await m.ConnectAsync(serial, "127.0.0.1", host.Port, opt, defaults);
    try
    {
        await Verify(label + " 90-1F, two values, unit and time", async () =>
        {
            var result = await m.ReadItemsAsync("90-1F");
            Same("1234.56", result[0]);
            Same("m³", result[1]);
            Same("1200", result[2]);
            Assert(DateTime.TryParse(result[4], out _), result[4]);
            Same("1234.56", await m.ReadAsync("90-1F", "Double"));
        });
        await Verify(label + " 17 queries, 27 rows", async () =>
        {
            long start = host.Host.Requests;
            var rows = await m.ReadListAsync();
            Assert(rows.Length == 27 && rows.All(r => r.Status == "成功"), "Rows " + string.Join(",", rows.Where(r => r.Status != "成功").Select(r => r.Identifier + " " + r.Status)));
            Assert(host.Host.Requests == start + 17, "Data list request count");
            Same("D1-2B", rows[14].Identifier);
            Same("89.5", rows[16].Value);
            Same("3", rows[20].Value);
            Same("20", rows[25].Value);
            Same("23", rows[26].Value);
        });
        await Verify(label + " explicit station and dynamic sample", async () =>
        {
            host.SetFlow(55.03m, 50.2m);
            Same("55.03", await m.ReadAsync("s=78330015040963;90-1F", "Double"));
            await Reject(() => Task.Run(() => host.SetFlow(2.009m, 10m)));
            await Reject(() => m.ReadItemsAsync("90"));
            await Reject(() => m.ReadItemsAsync("s=xxxx;90-1F"));
        });
        await Verify(label + " batch and table", async () =>
        {
            var tag = new TagDefinition("flow", "90-1F", "double");
            Same("55.03", (await m.ReadTableAsync([tag])).Single().Value);
            Assert((await m.ReadBatchAsync("90-1F", 1, "Hex")).StartsWith("03 55"), "Wrong BCD");
            await Reject(() => m.WriteTagAsync(tag, "4"));
        });
        await Verify(label + " wake and re-read", async () =>
        {
            await m.WakeAsync();
            Same("55.03", await m.ReadAsync("90-1F", "Double"));
        });
        await Verify(label + " station change and verification", async () =>
        {
            Same(CjtMeterSimulator.ExampleStation, await m.ReadAddressAsync());
            await Reject(() => m.WriteAddressAsync("AAAAAAAAAAAAAA"));
            Same("00000000000317", await m.WriteAddressAsync("317"));
            Same("00000000000317", host.Station);
            Same("55.03", await m.ReadAsync("90-1F", "Double"));
        });
        await Verify(label + " identifier write and read-back", async () =>
        {
            await m.WriteAsync("81-03", "15");
            Same("15", (await m.ReadItemsAsync("81-03")).Single());
            await Reject(() => m.WriteAsync("81-03", "01 02"));
        });
        await Verify(label + " error response, canceled list", async () =>
        {
            await Reject(() => m.ReadItemsAsync("01-02"));
            await Reject(() => m.ReadListAsync(new CancellationToken(true)));
        });
        await Verify(label + " station match and new connection", async () =>
        {
            await m.DisconnectAsync();
            await m.ConnectAsync(serial, "127.0.0.1", host.Port, opt, defaults with { Station = host.Station, Match = true, Fe = true });
            Same("55.03", await m.ReadAsync("90-1F", "Double"));
        });
        if (!serial)
        {
            await Verify("TCP FE-enabled matching rejects a valid reply from a different station", async () =>
            {
                var invalid = host.Host.LastResponse.ToArray();
                Assert(invalid.Length > 20 && invalid[0] == 0x68, "Missing valid response");
                invalid[2] = 0x18;
                invalid[^2] = (byte)invalid.Take(invalid.Length - 2).Sum(b => (int)b);
                await using var other = new LocalDeviceHost(0, async (stream, token) =>
                {
                    byte[] input = new byte[18];
                    await stream.ReadExactlyAsync(input.AsMemory(), token);
                    return input;
                }, _ => invalid);
                await m.DisconnectAsync();
                await m.ConnectAsync(false, "127.0.0.1", other.Port, opt with { ReceiveTimeout = 450 }, defaults with { Station = host.Station, Match = true, Fe = true });
                await Reject(() => m.ReadAsync("90-1F", "Double"));
                Assert(other.Requests > 0 && other.LastRequest[0] == 0xfe && other.LastRequest[4] == 0x17, "Unexpected station on TX");
                await m.DisconnectAsync();
                await m.ConnectAsync(false, "127.0.0.1", other.Port, opt, defaults with { Station = host.Station, Match = false, Fe = true });
                Same("55.03", await m.ReadAsync("90-1F", "Double"));
            });
        }
    }
    finally { await m.DisconnectAsync(); }
    await Verify(label + " release", async () =>
    {
        int port = host.Port;
        await host.DisposeAsync();
        Assert(!m.IsConnected && host.Host.ClientCount == 0, "Not released");
        await using var next = new CjtMeterSimulator(port);
        Assert(next.Port == port, "Port not available");
    });
}
Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/cjt188.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Water and gas meters: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
