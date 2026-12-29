using System.Text.Json;
using Xbr.Communication;

var checks = new List<object>();
var failures = 0;
var drivers = PlcDrivers.All.Where(d => d.IsDlt).ToArray();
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
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or OverflowException or FormatException) { return; }
    throw new Exception("Unsupported input was accepted");
}

await Verify("Original 645, 1997, 698 form mappings and address tables", () =>
{
    Assert(drivers.Length == 7 && drivers.Count(d => d.ServerForm != null) == 3, "Wrong number of device pages");
    foreach (var driver in drivers)
    {
        Assert(driver.Defaults().Meter?.Station == "1", driver.Form);
        Assert(AddressExamples.For(driver.Form).SelectMany(g => g.Value).Any(r => r.Address == driver.Address), driver.Address);
        Assert(driver.Port == (driver.Form == "FormDLT645With1997" ? 502 : 2000), driver.Label);
        if (driver.IsSerial)
        {
            var defaults = SerialSettings.Defaults(driver.Form, "COM1");
            Assert(defaults.BaudRate == 9600 && defaults.DataBits == 8 && defaults.StopBits == "One", "Serial 9600 8x1");
            Same(driver.IsDlt1997 ? "None" : "Even", defaults.Parity);
        }
    }
    return Task.CompletedTask;
});
foreach (var driver in drivers)
{
    var meter = new IndustrialPlcService();
    var index = PlcDrivers.Find(driver.Form);
    var code = driver.IsDlt698 ? "20-04-02-00" : driver.IsDlt1997 ? "B6-11" : "02-01-01-00";
    var port = LoopbackPort.Select();
    var settings = driver.Defaults() with { Meter = new("000000002301", MatchStation: true), ReceiveTimeout = 1400 };
    async Task Open()
    {
        await meter.StartServerAsync(index, port, settings);
        await meter.ConnectAsync(index, "127.0.0.1", port, settings);
    }
    async Task Close() { await meter.DisconnectAsync(); await meter.StopServerAsync(); }
    try
    {
        await Verify(driver.Form + " / TCP loopback with configured station", async () =>
        {
            await Open();
            Assert(meter.IsConnected && meter.IsServerRunning, "Not connected");
            Assert((await meter.ReadMeterValuesAsync(driver.Address)).Length > 0, "No value for original default");
            if (driver.IsDlt1997) await Reject(() => meter.ReadMeterAddressAsync());
            else Same("000000002301", await meter.ReadMeterAddressAsync());
            Assert(!meter.Simulator.Traffic.Recording, "Do not log meter credentials by default");
        });
        await Verify(driver.Form + " / local setter, network verification", async () =>
        {
            await meter.WriteAsync(code, "Double", "221", true);
            Same("221", await meter.ReadAsync(code, "Double", 1));
        });
        await Verify(driver.Form + " / remote write, local verification", async () =>
        {
            await meter.WriteAsync(code, "Double", "234");
            Same("234", await meter.ReadAsync(code, "Double", 1, true));
            Assert(!string.IsNullOrEmpty(await meter.ReadAsync(code, "Hex", 1)), "No raw response");
        });
        await Verify(driver.Form + " / point table and simulation", async () =>
        {
            var tag = new TagDefinition("reading", code, "double");
            await meter.WriteTagAsync(tag, "238");
            Same("238", (await meter.ReadTableAsync([tag])).Single().Value);
            await meter.Simulator.RunSimulationOnceAsync([new("meter", code, 500, "221.0")],
                result => Assert(result.Error.Length == 0, result.Error));
            Same("221", await meter.ReadAsync(code, "Double", 1));
        });
        await Verify(driver.Form + " / invalid input rejected before TX", async () =>
        {
            await Task.Delay(30);
            var before = meter.Simulator.Traffic.Counters.Received;
            await Reject(() => meter.WriteAsync(code, "Double", "[1,2]"));
            await Reject(() => meter.WriteAsync(code, "String", "1"));
            await Reject(() => meter.WriteAsync(code, "Double", "NaN"));
            await Reject(() => meter.WriteBatchAsync(code, "Int16", "42"));
            if (driver.IsDlt1997) await Reject(() => meter.WriteAsync(code, "Double", "220.7"));
            if (driver.IsDlt698) await Reject(() => meter.WriteAsync(code, "Double", "123.45"));
            Assert(before == meter.Simulator.Traffic.Counters.Received, "Rejected request sent a frame");
        });
        if (driver.IsDlt698)
        {
            await Verify(driver.Form + " / A-XDR three phase voltage", async () =>
            {
                await meter.WriteAsync(driver.Address, "Double", "[222,223,224]");
                Same("222, 223, 224", await meter.ReadAsync(driver.Address, "Double", 3, true));
                await meter.WriteAsync(driver.Address, "Double", "[228,227,226]", true);
                Same("228, 227, 226", await meter.ReadAsync(driver.Address, "Double", 3));
            });
            await Verify(driver.Form + " / OAD list and read APDU", async () =>
            {
                var values = await meter.ReadMeterValuesAsync("20-04-02-00;20-05-02-00");
                Assert(values.Length == 2, "Expected two OAD items");
                var response = await meter.ReadMeterApduAsync("05 01 01 20 10 02 00 00");
                Assert(response.StartsWith("85 01 01 20 10 02 00"), "Unexpected GET response");
                await Reject(() => meter.ReadMeterApduAsync("06 01 01"));
            });
        }
        else
        {
            await Verify(driver.Form + " / active energy", async () =>
            {
                var energy = driver.IsDlt1997 ? "90-10" : "00-00-00-00";
                await meter.WriteAsync(energy, "Double", "1234.56");
                Same("1234.56", await meter.ReadAsync(energy, "Double", 1));
                await Reject(() => meter.ReadMeterValuesAsync(code + ";" + energy));
            });
        }
        await Verify(driver.Form + " / restart and FE prefix", async () =>
        {
            await Close();
            settings = settings with { Meter = settings.Meter! with { WakeUp = true } };
            await Open();
            Assert((await meter.ReadMeterValuesAsync(code)).Length > 0, "FE prefix affected the reply");
        });
    }
    finally { await Close(); }
}
await Verify("Input validation on saved meter address", async () =>
{
    var meter = new IndustrialPlcService();
    var driver = drivers.First();
    var index = PlcDrivers.Find(driver.Form);
    foreach (var station in new[] { "", "1122AB", "1000000000001" })
        await Reject(() => meter.StartServerAsync(index, LoopbackPort.Select(), driver.Defaults() with { Meter = new(station) }));
    Assert(!meter.IsServerRunning, "Invalid meter started");
});
Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/meters.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"DL/T meters: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
