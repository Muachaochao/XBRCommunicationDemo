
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

static async Task<FrameSnapshot> WaitFor(ClientTraffic traffic, long target)
{
    var end = DateTime.UtcNow.AddSeconds(4);
    while (DateTime.UtcNow < end)
    {
        var state = traffic.Snapshot();
        if (state.Total >= target) return state;
        await Task.Delay(15);
    }
    throw new Exception($"Expected {target} trace records, got {traffic.Snapshot().Total}");
}

foreach (bool udp in new[] { false, true })
{
    string protocol = udp ? "UDP" : "TCP";
    await Verify($"Modbus {protocol} / capture opt-in, real requests and replies match listener", async () =>
    {
        var server = new ModbusServerService();
        var client = new ModbusService();
        int port = LoopbackPort.Select(udp);
        try
        {
            await server.StartAsync(new(Port: port, Transport: protocol));
            await client.ConnectAsync(new() { Host = "127.0.0.1", Port = port }, udp);
            await client.WriteAsync("100", "UInt16", "1044");
            Assert(!client.Traffic.Recording && client.Traffic.Snapshot().Total == 0, "recorded without opt-in");
            server.Traffic.ClearFrames();
            await client.SetTraceAsync(true);
            await client.WriteAsync("100", "UInt16", "5678");
            Same("5678", await client.ReadAsync("100", "UInt16", 1));
            var state = await WaitFor(client.Traffic, 4);
            Assert(state is { Rx: 2, Tx: 2, Dropped: 0 } && state.Items.All(i => i.Binary && !i.Truncated), "bad traffic counters");
            var frames = server.Traffic.Frames();
            foreach (var item in state.Items)
            {
                Assert(frames.Any(f => item.Content == f.Hex && f.Direction != item.Direction), "No pair " + item.Content);
                Assert(item.CanFill == (item.Direction == "TX"), "only complete requests may be filled");
            }
            await client.SetTraceAsync(false);
            await client.ReadAsync("100", "UInt16", 1);
            await Task.Delay(35);
            Assert(client.Traffic.Snapshot().Total == 4, "trace still running");
            client.Traffic.Clear();
            Assert(client.Traffic.Snapshot() is { Total: 0, Items.Length: 0 }, "failed to clear");
        }
        finally
        {
            await client.DisconnectAsync();
            await server.StopAsync();
        }
    });
}

await Verify("Modbus TCP / exception identified and matched to independent responder", async () =>
{
    await using var fixture = new Fixture("exception");
    var client = new ModbusService();
    try
    {
        await client.SetTraceAsync(true);
        await client.ConnectAsync(new() { Host = "127.0.0.1", Port = fixture.Port });
        try { await client.ReadAsync("12", "UInt16", 1); } catch (HslOperationException) { }
        var frames = await WaitFor(client.Traffic, 2);
        var rx = frames.Items.Single(f => f.Direction == "RX");
        var tx = frames.Items.Single(f => f.Direction == "TX");
        Same(fixture.Frames.Single(), tx.Content.Replace(" ", "")[4..]);
        Assert(ModbusFrameInfo.Describe(rx.Content, false).Contains("非法数据地址"), rx.Content);
        Assert(ModbusFrameInfo.Describe(tx.Content, true).Contains("地址 12"), tx.Content);
    }
    finally { await client.DisconnectAsync(); }
    Assert(!client.Traffic.Recording, "capture survived disconnect");
});

await Verify("Modbus TCP / buffer bound and ordering", async () =>
{
    await using var fixture = new Fixture("normal");
    var device = new ModbusService();
    try
    {
        await device.SetTraceAsync(true);
        await device.ConnectAsync(new() { Host = "127.0.0.1", Port = fixture.Port });
        for (int n = 0; n < 120; n++) await device.ReadAsync(n.ToString(), "UInt16", 1);
        var state = await WaitFor(device.Traffic, 240);
        Assert(state is { Tx: 120, Rx: 120, Dropped: 0 }, "unexpected counters");
        Assert(state.Items.Length == ClientTraffic.MaxRecords && state.Items[^1].No == 41 && state.Items[0].No == 240, "buffer not bounded");
    }
    finally { await device.DisconnectAsync(); }
});
foreach (var form in new[] { "FormSiemensS1200", "FormMelsecRBinary", "FormKeyenceKvOld", "FormLsisCnetOverTcp" })
{
    await Verify(form + " / handshake and payload log", async () =>
    {
        var client = new IndustrialPlcService();
        var index = PlcDrivers.Find(form);
        string address = PlcDrivers.All[index].Address;
        try
        {
            int port = LoopbackPort.Select();
            await client.StartServerAsync(index, port);
            await client.SetTraceAsync(true);
            await client.ConnectAsync(index, "127.0.0.1", port);
            await client.WriteAsync(address, "Int16", "999");
            Same("999", await client.ReadAsync(address, "Int16", 1));
            var trace = await WaitFor(client.Traffic, 4);
            Assert(trace.Items.Any(f => f.Direction == "TX") && trace.Items.Any(f => f.Direction == "RX"), "direction missing");
            if (form == "FormKeyenceKvOld")
            {
                Assert(trace.Items.All(f => !f.CanFill), "do not replay textual logs");
                Assert(trace.Items.Any(f => f.Content.Contains("DM100")), "missing text value");
            }
            if (form == "FormMelsecRBinary") Assert(trace.Items.Any(f => f.Content.Contains("01 04 02 00 64 00 00 00 A8 00")), "missing MC R request");
        }
        finally { await client.DisconnectAsync(); await client.StopServerAsync(); }
    });
}
await Verify("Meter / never capture credential-bearing exchanges", async () =>
{
    var client = new IndustrialPlcService();
    try
    {
        int index = PlcDrivers.Find("FormDLT645OverTcp");
        int port = LoopbackPort.Select();
        await client.StartServerAsync(index, port);
        await client.SetTraceAsync(true);
        await client.ConnectAsync(index, "127.0.0.1", port);
        Assert(!client.Traffic.Recording && client.Traffic.Snapshot().Total == 0, "capture enabled for meter");
        try { await client.SetTraceAsync(true); } catch (InvalidOperationException) { return; }
        throw new Exception("meter capture allowed");
    }
    finally { await client.DisconnectAsync(); await client.StopServerAsync(); }
});

foreach (var item in new (string frame, bool tx, string description)[]
{
    ("000100000006010100650008",true,"读线圈"),
    ("000100000006010200650008",true,"读离散输入"),
    ("000100000006010300640004",true,"读保持寄存器"),
    ("000100000005010402FFEE",false,"返回 2 B"),
    ("00010000000601050010FF00",true,"开"),
    ("000100000006010600101234",false,"值 4660"),
    ("000100000008010F006500080101",true,"写多线圈"),
    ("00010000000B0110006400020400110022",true,"写多寄存器"),
    ("00010000000801160064FF00AA00",true,"掩码写寄存器"),
    ("00010000000D01170064000100C80001020009",true,"写 200 × 1")
})
{
    await Verify("MBAP / " + item.description, () =>
    {
        string label = ModbusFrameInfo.Describe(item.frame, item.tx);
        Assert(label.Contains(item.description), label);
        return Task.CompletedTask;
    });
}
await Verify("MBAP / malformed, truncated and unknown frames", () =>
{
    foreach (string frame in new[] { "", "00", "000000010006010300120002", "000100000003010300640001", "00010000000201FF", "0001000000020103", "FF ZZ", "00F" })
        Same("", ModbusFrameInfo.Describe(frame, true));
    return Task.CompletedTask;
});

Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/client-traffic.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Client trace: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
