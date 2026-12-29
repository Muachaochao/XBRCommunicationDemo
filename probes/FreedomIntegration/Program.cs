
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


static async Task Reject(Func<Task> operation)
{
    try { await operation(); }
    catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or HslOperationException) { return; }
    throw new Exception("Unexpected success");
}

foreach (var key in new[] { "FormFreedomTcpNet", "FormFreedomUdpNet", "FormFreedomSerial" })
{
    bool udp = key == "FormFreedomUdpNet";
    var server = new ModbusServerService();
    var client = new FreedomService();
    int port = LoopbackPort.Select(udp);
    await server.StartAsync(new(Port: port, Transport: udp ? "UDP" : "TCP"));
    try
    {
        await server.WriteLocalAsync("0", "UInt16", "123");
        await server.WriteLocalAsync("1", "UInt16", "456");
        var cfg = new PlcOptions { DataFormat = 0, ConnectTimeout = 3000, ReceiveTimeout = 2000 };
        await client.ConnectAsync(key, "127.0.0.1", port, cfg);
        await Verify(key + " full TX and RX", async () =>
        {
            var x = await client.ExchangeAsync(FreedomService.ReadRegister, "UInt16");
            Same("00 01 00 00 00 06 01 03 00 00 00 01", x.Request);
            Same("00 01 00 00 00 05 01 03 02 00 7B", x.Response);
            Same("123", x.Result);
            Assert(x.Skip == 9, "Skip");
        });
        await Verify(key + " stx=6 and raw", async () =>
        {
            var cmd = "00 00 00 00 00 06 01 03 00 00 00 01";
            Same("010302007B", (await client.ExchangeAsync("stx=6;" + cmd, "Hex")).Result);
            Same("00 00 00 00 00 05 01 03 02 00 7B", await client.RawAsync(cmd));
        });
        await Verify(key + " array and batch", async () =>
        {
            Same("123, 456", (await client.ExchangeAsync(FreedomService.ReadPair, "UInt16", 2)).Result);
            var r = await client.ReadBatchAsync(FreedomService.ReadPair, 2, "Hex");
            Same("007B01C8", r.Replace(" ", "").Trim());
        });
        await Verify(key + " table read-only", async () =>
        {
            var tag = new TagDefinition("register", FreedomService.ReadRegister, "ushort");
            Same("123", (await client.ReadTableAsync([tag])).Single().Value);
            await Reject(() => client.WriteTagAsync(tag, "1"));
            await Reject(() => client.WriteBatchAsync(FreedomService.ReadRegister, "Hex", "01"));
        });
        await Verify(key + " invalid offset and partial command", async () =>
        {
            await Reject(() => client.ExchangeAsync("stx=65536;01 02", "Hex"));
            await Reject(() => client.ExchangeAsync("stx=1;01 a", "Hex"));
            await Reject(() => client.ExchangeAsync(FreedomService.ReadRegister.Replace("=9", "=11"), "Hex"));
        });
        await Verify(key + " actual FC06 write, server memory and read-back", async () =>
        {
            var sent = await client.ExchangeAsync(FreedomService.WriteRegister, "Hex", write: true);
            Same(FreedomService.WriteRegister, sent.Request);
            Same(sent.Request, sent.Response);
            Same("456", await server.ReadLocalAsync("0", "UInt16", 1));
            Same("456", (await client.ExchangeAsync(FreedomService.ReadRegister, "UInt16")).Result);
        });
        await Verify(key + " reconnect DCBA", async () =>
        {
            await client.DisconnectAsync();
            await client.ConnectAsync(key, "127.0.0.1", port, cfg with { DataFormat = 3 });
            await server.WriteLocalAsync("0", "UInt16", "4660");
            Same("13330", (await client.ExchangeAsync(FreedomService.ReadRegister, "UInt16")).Result);
        });
    }
    finally { await client.DisconnectAsync(); await server.StopAsync(); }
    await Verify(key + " release", () => { Assert(!client.IsConnected && !server.IsRunning, "Not released"); return Task.CompletedTask; });
}
Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/freedom.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Freedom protocols: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
