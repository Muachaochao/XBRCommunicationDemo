using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xbr.Communication;

int FreePort() => LoopbackPort.Select();
void Equal(string expected, string actual) { if (expected != actual) throw new Exception($"Expected {expected}, actual {actual}"); }
var checks = new List<object>(); var failures = 0;
async Task Check(string name, Func<Task> action)
{
    try { await action(); checks.Add(new { name, passed = true, error = "" }); }
    catch (Exception ex) { failures++; checks.Add(new { name, passed = false, error = ex.ToString() }); Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
var messages = new ConcurrentQueue<string>();
var server = new ModbusServerService(); var client = new ModbusService(); server.Message += messages.Enqueue;
try
{
    var port = FreePort(); await server.StartAsync(new(Port: port));
    await client.ConnectAsync(new() { Host = "127.0.0.1", Port = port, ReceiveTimeout = 1000 });
    await Check("Modbus expression simulation and cancellation", async () =>
    {
        await server.StartSimulationAsync([new("counter", "100", 20, "x * 10"), new("random", "104", 40, "r.Next(0, 1000)")], _ => { });
        await Task.Delay(250);
        if (long.Parse(await client.ReadAsync("100", "Int64", 1)) <= 0) throw new Exception("Counter did not advance");
        await server.StopSimulationAsync(); var frozen = await client.ReadAsync("100", "Int64", 1);
        await Task.Delay(80); Equal(frozen, await client.ReadAsync("100", "Int64", 1));
    });
    await Check("Modbus client write/read", async () => { await client.WriteAsync("200", "UInt16", "4321"); Equal("4321", await client.ReadAsync("200", "UInt16", 1)); });
    await Check("Live RX and TX callbacks, peer identity, counters", async () =>
    {
        await Task.Delay(40);
        var counters = server.Traffic.Counters;
        var frames = server.Traffic.Frames();
        var peers = server.Traffic.Peers();
        if (counters.Sent == 0 || counters.Received == 0 || counters.SentBytes == 0 || counters.ReceivedBytes == 0)
            throw new Exception("No data in server callbacks");
        if (!frames.Any(f => f.IsReceive && f.Hex.EndsWith("01 03 00 C8 00 01")) ||
            !frames.Any(f => !f.IsReceive && f.Hex.EndsWith("01 03 02 10 E1")))
            throw new Exception("Read 4321 not found in actual request and response");
        if (peers.Length != 1 || frames.Where(f => f.IsReceive).Any(f => f.Endpoint != peers[0].Endpoint))
            throw new Exception("Missing address of connected TCP peer");
    });
    await Check("Capture pause and clear leave counters running", async () =>
    {
        var trace = server.Traffic;
        trace.Recording = false;
        trace.ClearFrames();
        var last = trace.Counters;
        Equal("4321", await client.ReadAsync("200", "UInt16", 1));
        await Task.Delay(40);
        var now = trace.Counters;
        if (trace.Frames().Length != 0 || now.Sent <= last.Sent || now.Received <= last.Received)
            throw new Exception("Paused capture must not retain payloads");
        trace.Recording = true;
    });
    await Check("Event ring bound and latest sequence", async () =>
    {
        for (int i = 0; i < ServerTraffic.MaxFrames / 2 + 6; i++)
            Equal("4321", await client.ReadAsync("200", "UInt16", 1));
        await Task.Delay(40);
        var frames = server.Traffic.Frames();
        if (frames.Length != ServerTraffic.MaxFrames || frames[0].Sequence - frames[^1].Sequence != frames.Length - 1)
            throw new Exception("Traffic ring buffer mismatch");
    });
    await Check("Modbus simulation stops on first write failure", async () =>
    {
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await server.StartSimulationAsync([new("bad", "INVALID_ADDRESS", 0, "1"), new("untouched", "220", 0, "999")], snapshot => { if (snapshot.Error.Length > 0) failure.TrySetResult(); });
        await failure.Task.WaitAsync(TimeSpan.FromSeconds(2)); await server.StopSimulationAsync();
        Equal("0", await client.ReadAsync("220", "UInt16", 1));
        if (server.IsSimulating) throw new Exception("Simulation did not stop after an error");
    });
}
finally { await client.DisconnectAsync(); await server.StopAsync(); }
await Check("Stop clears peers and a restart creates a new capture", async () =>
{
    var previous = server.Traffic;
    if (previous.Peers().Length != 0) throw new Exception("Stale TCP client");
    try
    {
        await server.StartAsync(new(Port: FreePort()));
        if (server.Traffic == previous || server.Traffic.Counters.Buffered != 0 || server.Traffic.Counters.Received != 0)
            throw new Exception("New listener retained old traffic");
    }
    finally { await server.StopAsync(); }
});
foreach (var mapping in ModbusAddressMappings.Names)
{
    await Check($"Modbus mapping: {mapping}", async () =>
    {
        var port = FreePort();
        try
        {
            await server.StartAsync(new(Port: port, AddressMapping: mapping));
            await client.ConnectAsync(new() { Host = "127.0.0.1", Port = port, AddressMapping = mapping, ReceiveTimeout = 1000 });
            var address = mapping switch { "No Address Mapping" => "100", "Inovance AM" or "Inovance EVO" => "MW100", _ => "D100" };
            await client.WriteAsync(address, "UInt16", "2468"); Equal("2468", await client.ReadAsync(address, "UInt16", 1));
        }
        finally { await client.DisconnectAsync(); await server.StopAsync(); }
    });
}
await Check("Modbus UDP / local data / table / client", async () =>
{
    try
    {
        var port = LoopbackPort.Select(true);
        await server.StartAsync(new(Port: port, Transport: "UDP"));
        await client.ConnectAsync(new() { Host = "127.0.0.1", Port = port, ReceiveTimeout = 1200 }, useUdp: true);
        await client.WriteAsync("100", "UInt16", "987");
        Equal("987", await server.ReadLocalAsync("100", "UInt16", 1));
        await server.WriteLocalAsync("100", "UInt16", "321");
        Equal("321", (await client.ReadTableAsync([new("UDP", "100", "ushort")])).Single().Value);
        if (server.Traffic.Peers().Length != 0 || !server.Traffic.Frames().Any(f => f.IsReceive && f.Endpoint.StartsWith("127.0.0.1:")))
            throw new Exception("UDP endpoint missing or counted as a TCP session");
    }
    finally { await client.DisconnectAsync(); await server.StopAsync(); }
});
await Check("Modbus remote writes disabled", async () =>
{
    try
    {
        var port = FreePort(); await server.StartAsync(new(Port: port, RemoteWrite: false));
        await client.ConnectAsync(new() { Host = "127.0.0.1", Port = port, ReceiveTimeout = 1000 });
        try { await client.WriteAsync("100", "UInt16", "123"); } catch (HslOperationException) { return; }
        throw new Exception("Remote write unexpectedly succeeded");
    }
    finally { await client.DisconnectAsync(); await server.StopAsync(); }
});
for (int protocol = 0; protocol < 3; protocol++)
{
    var plc = new IndustrialPlcService(); plc.Message += messages.Enqueue;
    var address = IndustrialPlcService.DefaultAddress(protocol); var label = IndustrialPlcService.Protocols[protocol];
    try
    {
        await Check(label + " connect native HSL simulator", async () =>
        {
            var port = FreePort(); await plc.StartServerAsync(protocol, port); await plc.ConnectAsync(protocol, "127.0.0.1", port);
        });
        foreach (var (type, text, count) in new[]{("Int16","-123",1),("UInt16","54321",1),("Int32","-123456",1),("UInt32","3234567890",1),
            ("Int64","-1234567890123",1),("UInt64","12345678901234",1),("Float","12.5",1),("Double","-1234.125",1),
            ("Int16","[1,-2,3]",3),("Float","[1.25,-2.5,3.75]",3)})
        {
            await Check(label + " " + type + " " + text, async () =>
            {
                var expected = text.Trim('[', ']').Replace(",", ", ");
                await plc.WriteAsync(address, type, text); Equal(expected, await plc.ReadAsync(address, type, (ushort)count, true));
                await plc.WriteAsync(address, type, text, true); Equal(expected, await plc.ReadAsync(address, type, (ushort)count));
            });
        }
        await Check(label + " Bool array", async () =>
        {
            var bitAddress = protocol switch { 0 => "M100", 1 => "M200.0", _ => "D200.0" };
            await plc.WriteAsync(bitAddress, "Bool", "[true,false,true]"); Equal("True, False, True", await plc.ReadAsync(bitAddress, "Bool", 3, true));
            Equal("True, False, True", await plc.ReadAsync(bitAddress, "Bool", 3));
        });
        await Check(label + " UTF-8 string", async () =>
        {
            await plc.WriteAsync(address, "String", "HELLO!");
            // Fixed-length S7 reads include the header written by HSL Write(string).
            Equal("HELLO!", await plc.ReadAsync(protocol == 1 ? "M102" : address, "String", (ushort)(protocol == 1 ? 6 : 3)));
        });
        if (protocol == 1) await Check(label + " S7 STRING length header and UTF-8", async () =>
        {
            // Reserve a 32-byte STRING in the simulator. M200 is used for the preceding bit array.
            await plc.WriteAsync("M300", "Hex", "20 00", true);
            await plc.WriteAsync("M300", "S7 STRING", "XBR-测试");
            Equal("XBR-测试", await plc.ReadAsync("M300", "S7 STRING", 1));
        });
        if (protocol == 1) await Check(label + " S7 STRING capacity", async () =>
        {
            await plc.WriteAsync("M350", "Hex", "04 00", true);
            try { await plc.WriteAsync("M350", "S7 STRING", "ABCDE"); }
            catch (HslOperationException) { return; }
            throw new Exception("String larger than configured capacity was accepted");
        });
        await Check(label + " data pool save/restore", async () =>
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".plc-memory");
            try
            {
                await plc.WriteAsync(address, "Int16", "789", true); await plc.SaveMemoryAsync(path);
                await plc.WriteAsync(address, "Int16", "0", true); await plc.LoadMemoryAsync(path);
                Equal("789", await plc.ReadAsync(address, "Int16", 1));
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
        await Check(label + " invalid address", async () =>
        {
            try { await plc.ReadAsync("INVALID_ADDRESS", "Int16", 1); } catch (HslOperationException) { return; }
            throw new Exception("Invalid address was accepted");
        });
    }
    finally { await plc.DisconnectAsync(); await plc.StopServerAsync(); }
}
for (var index = 0; index < PlcDrivers.All.Length; index++)
{
    var driver = PlcDrivers.All[index];
    if (driver.IsDlt) continue; // MeterIntegration verifies typed values and the original DI/OAD defaults.
    var plc = new IndustrialPlcService();
    var address = driver.Address;
    foreach (var series in driver.SeriesNames)
    {
        await Check($"{driver.Label} / {series} / 地址映射与 32 位回读", async () =>
        {
            try
            {
                var port = FreePort();
                var settings = driver.Defaults() with { Series = series, Station = 3 };
                var mapped = driver.ExampleAddress(series);
                await plc.StartServerAsync(index, port, settings);
                await plc.ConnectAsync(index, "127.0.0.1", port, settings);
                await plc.WriteAsync(mapped, "Int32", "1234567");
                Equal("1234567", await plc.ReadAsync(mapped, "Int32", 1, true));
                await plc.WriteAsync(mapped, "Int32", "-7654321", true);
                Equal("-7654321", await plc.ReadAsync(mapped, "Int32", 1));
            }
            finally { await plc.DisconnectAsync(); await plc.StopServerAsync(); }
        });
    }
    await Check(driver.Label + (driver.Udp ? " UDP / 本地内存 / 点表 / 批量 / 模拟" : driver.IsRkc ? " Double / 本地内存 / 点表 / 模拟" : driver.IsSerial ? " 串口协议经 TCP / 本地内存 / 点表 / 模拟" : " TCP / 本地内存 / 点表 / 批量 / 模拟"), async () =>
    {
        try
        {
            var port = LoopbackPort.Select(driver.Udp);
            await plc.StartServerAsync(index, port);
            await plc.ConnectAsync(index, "127.0.0.1", port);
            if (driver.IsEstun && !(await plc.ReadEstunAsync()).Contains("ManualMode"))
                throw new Exception("Missing Estun robot status");
            if (driver.IsRkc)
            {
                await plc.WriteAsync(address, "Double", "24.5");
                Equal("24.5", await plc.ReadAsync(address, "Double", 1, true));
                await plc.WriteAsync(address, "Double", "32.5", true);
                Equal("32.5", await plc.ReadAsync(address, "Double", 1));
                var temperature = new TagDefinition("PV", address, "double");
                await plc.WriteTagAsync(temperature, "31.5");
                Equal("31.5", (await plc.ReadTableAsync([temperature])).Single().Value);
                await plc.Simulator.RunSimulationOnceAsync([new("PV", address, 100, "22.5")],
                    snapshot => { if (snapshot.Error.Length > 0) throw new Exception(snapshot.Error); });
                Equal("22.5", await plc.ReadAsync(address, "Double", 1));
                return;
            }
            await plc.WriteAsync(address, "Int16", "-123");
            Equal("-123", await plc.ReadAsync(address, "Int16", 1, true));
            await plc.WriteAsync(address, "Int16", "654", true);
            Equal("654", await plc.ReadAsync(address, "Int16", 1));
            var tag = new TagDefinition("value", address, "short");
            var sample = (await plc.ReadTableAsync([tag])).Single();
            if (sample.Error.Length > 0) throw new Exception(sample.Error);
            Equal("654", sample.Value);
            await plc.WriteTagAsync(tag, "712");
            Equal("712", await plc.ReadAsync(address, "Int16", 1, true));
            var batch = await plc.ReadBatchAsync(address, 2, "Int16");
            if (!batch.Contains("712")) throw new Exception("Batch data mismatch: " + batch);
            await plc.Simulator.RunSimulationOnceAsync([new("sample", address, 200, "(short)(x + 42)")],
                snapshot => { if (snapshot.Error.Length > 0) throw new Exception(snapshot.Error); });
            var value = await plc.ReadAsync(address, "Int16", 1);
            if (value is not ("42" or "43")) throw new Exception("Simulation data mismatch: " + value);
        }
        finally
        {
            await plc.DisconnectAsync();
            await plc.StopServerAsync();
        }
    });
}
Directory.CreateDirectory("docs/baseline");
await File.WriteAllTextAsync("docs/baseline/server-simulation.json", JsonSerializer.Serialize(new
{
    passed = failures == 0,
    total = checks.Count,
    failures,
    checks,
    receivedFrames = messages.Count(message => message.StartsWith("RX ") || message.StartsWith("客户端报文 ")),
    messages = messages.Take(80).ToArray()
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Server simulation: {checks.Count - failures}/{checks.Count} passed");
return failures == 0 ? 0 : 1;
