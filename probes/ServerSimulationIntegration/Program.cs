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
    if (driver.IsMotor) continue; // MotorIntegration checks its asymmetric input/output images and UDP lifecycle.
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
            // The 13.0.4 LS CPU encoder expands a negative word to a longer frame.
            // Verify rejection before the socket, then run the usual table and simulation checks.
            string initial = driver.IsLsCpu ? "32767" : "-123";
            await plc.WriteAsync(address, "Int16", initial);
            Equal(initial, await plc.ReadAsync(address, "Int16", 1, true));
            if (driver.IsLsCpu)
            {
                long sent = plc.Simulator.Traffic.Counters.Received;
                await MustFail(() => plc.WriteAsync(address, "Int16", "-123"));
                if (sent != plc.Simulator.Traffic.Counters.Received) throw new Exception("Negative LS CPU write sent");
                Equal(initial, await plc.ReadAsync(address, "Int16", 1));
            }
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
async Task TestPair(string form, string operation, Func<IndustrialPlcService, Task> test, Func<PlcOptions, PlcOptions>? change = null)
{
    var driver = PlcDrivers.Find(form);
    var options = PlcDrivers.All[driver].Defaults() with { ReceiveTimeout = 1400 };
    if (change != null) options = change(options);
    await Check(PlcDrivers.All[driver].Label + " / " + operation, async () =>
    {
        var device = new IndustrialPlcService();
        var port = FreePort();
        try
        {
            await device.StartServerAsync(driver, port, options);
            await device.ConnectAsync(driver, "127.0.0.1", port, options);
            await test(device);
        }
        finally
        {
            await device.DisconnectAsync();
            await device.StopServerAsync();
        }
    });
}
static async Task MustFail(Func<Task> operation)
{
    try { await operation(); }
    catch (Exception ex) when (ex is ArgumentException or FormatException or HslOperationException or InvalidDataException) { return; }
    throw new Exception("Invalid operation was accepted");
}

await TestPair("FormAllenBrandlySLC", "SLC 文件隔离、位掩码和浮点数", async plc =>
{
    await plc.WriteAsync("N7:4", "UInt16", "1234");
    await plc.WriteAsync("B7:4", "UInt16", "5");
    await plc.WriteAsync("B7:4/1", "Bool", "true");
    Equal("7", await plc.ReadAsync("B7:4", "UInt16", 1));
    Equal("True", await plc.ReadAsync("B7:4/1", "Bool", 1));
    await plc.WriteAsync("B7:4/0", "Bool", "false");
    Equal("6", await plc.ReadAsync("B7:4", "UInt16", 1, true));
    Equal("1234", await plc.ReadAsync("N7:4", "UInt16", 1));
    await plc.WriteAsync("F8:0", "Float", "[1.25,2.5]");
    Equal("2.5", await plc.ReadAsync("F8:1", "Float", 1));
});
await TestPair("FormAllenBradleyDF1Serial", "DF1 站号16、非默认节点、扩展地址、DLE转义", async plc =>
{
    await plc.WriteAsync("N300:300", "UInt16", "[4112,784,16]");
    Equal("4112, 784, 16", await plc.ReadAsync("N300:300", "UInt16", 3));
    Equal("784", await plc.ReadAsync("N300:301", "UInt16", 1, true));
    Equal("0", await plc.ReadAsync("N300:299", "UInt16", 1));
}, o => o with { Station = 16, Source = 19, Destination = 16 });

foreach (var fileClient in new[] { "FormAllenBrandlySLC", "FormAllenBradleyDF1Serial" })
{
    await TestPair(fileClient, "数据池存档恢复、异常文件保留旧值", async plc =>
    {
        string path = Path.Combine(Path.GetTempPath(), "xbr-slc-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            await plc.WriteAsync("N7:2", "Int16", "123");
            await plc.SaveMemoryAsync(path);
            await plc.WriteAsync("N7:2", "Int16", "456");
            await plc.LoadMemoryAsync(path);
            Equal("123", await plc.ReadAsync("N7:2", "Int16", 1));
            await File.WriteAllBytesAsync(path, [1,2,3,4,5,6,7,8]);
            await MustFail(() => plc.LoadMemoryAsync(path));
            Equal("123", await plc.ReadAsync("N7:2", "Int16", 1));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    });
}
await TestPair("FormDcsNanJingAuto", "状态握手、非默认站号和从 1 开始寻址", async plc =>
{
    await plc.WriteAsync("1", "UInt16", "300");
    Equal("300", await plc.ReadAsync("0", "UInt16", 1, true));
    Equal("300", await plc.ReadAsync("1", "UInt16", 1));
}, o => o with { Station = 14, AddressStartWithZero = false });

await TestPair("FormYuDianAIBus", "PV、SV、状态、参数、一次写一个字", async plc =>
{
    await plc.WriteAsync("1000", "Int16", "235", true);
    await plc.WriteAsync("1001", "Int16", "51", true);
    await plc.WriteAsync("0", "Int16", "240");
    await plc.WriteAsync("10", "Int16", "-10");
    Equal("235, 240, 51, -10", await plc.ReadAsync("10", "Int16", 4));
    await MustFail(() => plc.WriteAsync("10", "Int16", "[998,999]"));
    Equal("-10", await plc.ReadAsync("10", "Int16", 1));
}, o => o with { Station = 18 });

await TestPair("FormMelsecRBinary", "扩展软元件、奇数位和 32 位数组", async plc =>
{
    await plc.WriteAsync("M200", "Bool", "[true,false,true]");
    Equal("True, False, True", await plc.ReadAsync("M200", "Bool", 3, true));
    await plc.WriteAsync("D120", "Int32", "[-32502,78412]");
    Equal("-32502, 78412", await plc.ReadAsync("D120", "Int32", 2, true));
    Equal("-32502, 78412", await plc.ReadAsync("D120", "Int32", 2));
});
foreach (string form in new[] { "FormLsisCnet", "FormLsisCnetOverTcp" })
{
    await TestPair(form, "站号 12、非零偏移、字节数组、跨通道回读", async plc =>
    {
        await plc.WriteAsync("MB101", "Hex", "20 21 30 42 53");
        Equal("2021304253", await plc.ReadAsync("MB101", "Hex", 5, true));
        await plc.WriteAsync("MB101", "Int32", "-20502040", true);
        Equal("-20502040", await plc.ReadAsync("MB101", "Int32", 1));
    }, o => o with { Station = 12 });
}
await TestPair("FormKeyenceKvOld", "DM 数组与继电器", async plc =>
{
    await plc.WriteAsync("DM200", "UInt16", "[34567,43210]");
    Equal("34567, 43210", await plc.ReadAsync("DM200", "UInt16", 2, true));
    Equal("34567, 43210", await plc.ReadAsync("DM200", "UInt16", 2));
    await plc.WriteAsync("DM202", "Double", "-123.625");
    Equal("-123.625", await plc.ReadAsync("DM202", "Double", 1));
    await MustFail(() => plc.WriteAsync("DM210", "Hex", "01 02 03"));
    await MustFail(() => plc.WriteAsync("DM65535", "UInt16", "[1,2]"));
    await plc.WriteAsync("R100", "Bool", "true");
    Equal("True", await plc.ReadAsync("R100", "Bool", 1));
    await plc.WriteAsync("R1.15", "Bool", "[true,false,true]");
    Equal("True, False, True", await plc.ReadAsync("R1.15", "Bool", 3));
});
foreach (string form in new[] { "FormAllenBrandlyMicroCip", "FormkossiCip" })
{
    await TestPair(form, "带索引的 CIP 标记和上下文", async plc =>
    {
        await plc.WriteAsync("A1[3]", "Int16", "[10,20,30]");
        Equal("10, 20, 30", await plc.ReadAsync("A1[3]", "Int16", 3, true));
        Equal("10, 20, 30", await plc.ReadAsync("A1[3]", "Int16", 3));
    }, o => o with { ContextCheck = true, ContextAutoIncrement = true });
}
foreach (var width in new[] { 4, 8, 16, 64 })
{
    await TestPair("FormTurckReaderNet", $"{width} B/块 · 载码体、跨块、分包、越界拦截", async plc =>
    {
        var info = await plc.ReadRfidAsync();
        if (info.Uid.Length != 16 || info.BlockSize != width || info.Blocks != 249) throw new Exception("Bad tag dimensions");
        await plc.WriteAsync((width - 1).ToString(), "Hex", "41 42 43 44");
        var rows = (await plc.ReadRfidAsync(0, 18)).Rows;
        Equal("18", rows.Count.ToString());
        Equal("A", rows[0].Text[^1].ToString());
        Equal("BCD", rows[1].Text[..3]);
        Equal("41424344", await plc.ReadAsync((width - 1).ToString(), "Hex", 4, true));
        await plc.WriteAsync("100.1", "Bool", "true");
        Equal("True", await plc.ReadAsync("100.1", "Bool", 1, true));
        await MustFail(() => plc.ReadRfidAsync(info.Blocks - 1, 2));
        await MustFail(() => plc.WriteAsync((width * info.Blocks - 1).ToString(), "Int16", "1"));
        await MustFail(() => plc.ReadAsync("32768.7", "Bool", 1));
        await MustFail(() => plc.ReadAsync("100.8", "Bool", 1));
    }, o => o with { ReaderBlockSize = width });
}
await Check("图尔克 / 非法块大小拒绝监听", async () =>
{
    var plc = new IndustrialPlcService();
    try
    {
        foreach (int size in new[] { 0, 65 })
            await MustFail(() => plc.StartServerAsync(PlcDrivers.Find("FormTurckReaderServer"), FreePort(), new() { ReaderBlockSize = size }));
    }
    finally { await plc.StopServerAsync(); }
});
foreach (var form in new[] { "FormMelsecRBinary", "FormLsisCnetOverTcp", "FormAllenBrandlyMicroCip", "FormTurckReaderNet" })
{
    await TestPair(form, "只读模式拒绝写入", async plc =>
    {
        var address = PlcDrivers.All[PlcDrivers.Find(form)].Address;
        await MustFail(() => plc.WriteAsync(address, "Int16", "45"));
        Equal("0", await plc.ReadAsync(address, "Int16", 1, true));
    }, o => o with { RemoteWrite = false });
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
