using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xbr.Communication;

await LsCpuChecks.Run(args.Contains("--baseline"));
if (args.Contains("--ls-cpu")) return;

var index = PlcDrivers.Find("FormSiemensMPI");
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
static async Task Wait(Func<Task<bool>> predicate, string label, int ms = 4000)
{
    var t = Stopwatch.StartNew();
    do
    {
        if (await predicate()) return;
        await Task.Delay(15);
    } while (t.ElapsedMilliseconds < ms);
    throw new TimeoutException(label);
}
const string local = "127.0.0.1";
var plc = new IndustrialPlcService();
int port = LoopbackPort.Select(false);
var options = driver.Defaults() with { ReceiveTimeout = 1200, ConnectTimeout = 1100 };
Test(options.Station == 2 && driver.Address == "M100" && options.MpiHandshake, "station and handshake defaults");
Test(SerialSettings.Defaults(driver.Form) == new SerialSettings("", 9600, 8, "One", "Even"), "9600 8E1");

async Task Replay(ClientFrame[] messages, string variant)
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var token = cts.Token;
    var receive = Task.Run(async () =>
    {
        using var peer = await listener.AcceptTcpClientAsync(token);
        peer.NoDelay = true;
        await using var socket = peer.GetStream();
        for (int i = 0; i < messages.Length; i++)
        {
            var frame = messages[i];
            var bytes = Convert.FromHexString(frame.Content.Replace(" ", ""));
            if (frame.IsTx)
            {
                var received = new byte[bytes.Length];
                await socket.ReadExactlyAsync(received, token);
                if (!received.SequenceEqual(bytes)) throw new IOException($"Replay TX {i} mismatch.");
                continue;
            }
            if (variant == "timeout" && i == 0) { await Task.Delay(450, token); return; }
            if (variant == "handshake" && i == 0) { await socket.WriteAsync(new byte[] { 0xdc, 0, 2 }, token); return; }
            if (variant == "early-end" && i == 5) { await socket.WriteAsync(new byte[] { 0xdc, 2, 2 }, token); return; }
            if (i == 10 && variant != "fragments")
            {
                if (variant == "checksum") bytes[^3] ^= 0x80;
                if (variant == "length") { bytes[28]--; bytes[^3]--; }
                if (variant == "type") { bytes[26]--; bytes[^3]--; }
                if (variant == "short") bytes = bytes[..^6];
                await socket.WriteAsync(bytes, token);
                return;
            }
            // Split the header and the payload independently. The normal peer
            // deliberately writes confirmation + response in one TCP send.
            await socket.WriteAsync(bytes.AsMemory(0, 1), token);
            await Task.Delay(4, token);
            await socket.WriteAsync(bytes.AsMemory(1, 2), token);
            if (bytes.Length > 3)
            {
                await Task.Delay(4, token);
                await socket.WriteAsync(bytes.AsMemory(3), token);
            }
        }
    }, token);
    var client = new IndustrialPlcService();
    async Task<string> Invoke()
    {
        await client.ConnectAsync(index, local, ((IPEndPoint)listener.LocalEndpoint).Port,
            options with { ReceiveTimeout = variant == "timeout" ? 120 : 1200 });
        await client.WriteAsync("M100", "Int16", "313");
        return await client.ReadAsync("M100", "Int16", 1);
    }
    try
    {
        if (variant == "fragments") Test(await Invoke() == "313", "read split frames");
        else await Reject(Invoke, variant);
        if (variant is "timeout" or "handshake") Test(!client.IsConnected, variant + " left no active client");
        await receive.WaitAsync(token);
    }
    finally
    {
        await client.DisconnectAsync();
        await cts.CancelAsync();
    }
}

string[] variants = ["fragments", "handshake", "timeout", "early-end", "checksum", "type", "length", "short"];
ClientFrame[] trace;
try
{
    await Reject(() => plc.StartServerAsync(index, port, options with { LoopbackOnly = false }), "wildcard bind");
    await plc.StartServerAsync(index, port, options);
    await plc.SetTraceAsync(true);
    await plc.ConnectAsync(index, local, port, options);
    await plc.WriteAsync("M100", "Int16", "313");
    Test(await plc.ReadAsync("M100", "Int16", 1) == "313", "M100");
    await Wait(() => Task.FromResult(plc.Traffic.Snapshot().Total >= 12 && plc.Simulator.Traffic.Counters.Received >= 6), "handshake and confirmations");
    trace = plc.Traffic.Snapshot().Items.Reverse().ToArray();
    Test(trace.Length == 12 && trace.All(x => x.Binary && !x.Truncated), "whole capture");
    Test(string.Join("|", trace.Take(4).Select(x => x.Direction + " " + x.Content)) == "RX DC 02 02|TX DC 00 00|RX DC 00 02|TX DC 02 00", "handshake order");
    var server = plc.Simulator.Traffic.Counters;
    Test(server.Sent == 4 && server.Received == 6 && server.SentBytes == trace.Where(x => !x.IsTx).Sum(x => x.Length)
        && server.ReceivedBytes == trace.Where(x => x.IsTx).Sum(x => x.Length), "coalesced replies and handshake totals");
    Test(await plc.ReadAsync("M100", "Hex", 2, true) == "0139", "S7 memory map big endian");
    Test(await plc.ReadAsync("M100.0", "Bool", 1) == "True", "byte bit 0");
    Test(await plc.ReadAsync("M100.1", "Bool", 1) == "False", "byte bit 1");
    Test((await plc.ReadAsync("M100.7", "Bool", 9)).Split(", ").Length == 9, "bit range across bytes");
    await plc.WriteAsync("DB1.100", "Int32", "-920147");
    await plc.WriteAsync("DB2.100", "Int32", "809555");
    Test(await plc.ReadAsync("V100", "Int32", 1) == "-920147", "V100 and DB1.100");
    Test(await plc.ReadAsync("DB2.100", "Int32", 1, true) == "809555", "DB2 write byte order");
    await plc.WriteAsync("V102", "UInt16", "65535");
    Test(await plc.ReadAsync("DB1.102", "UInt16", 1) == "65535", "DB1 read byte order");
    foreach (string area in new[] { "I", "Q", "M" })
    {
        await plc.WriteAsync(area + "14", "Byte", "133");
        Test(await plc.ReadAsync(area + "14", "Byte", 1) == "133", area + " byte");
    }
    await plc.WriteAsync("M200", "Int16", "[-6,200,2500,-32768]");
    Test(await plc.ReadAsync("M200", "Int16", 4) == "-6, 200, 2500, -32768", "array");
    Test((await plc.ReadBatchAsync("M200", 8, "Int16")).Contains("2500") && plc.BatchByteCount == 8, "batch");
    await plc.WriteTableCellAsync(new("slide", "M202", "short"), "812");
    var table = await plc.ReadTableAsync([new("one", "M200", "short"), new("two", "M202", "short"), new("three", "M204", "short")]);
    Test(table.All(item => item.Success) && table.Select(item => item.Value).SequenceEqual(new[] { "-6", "812", "2500" }), "tag write and scan");
    await plc.WriteAsync("M400", "Hex", new string('C', 438));
    Test(await plc.ReadAsync("M400", "Hex", 220) == new string('C', 438) + "00", "byte limits");
    Test((await plc.ReadAsync("M400.0", "Bool", 1760)).Split(", ").Length == 1760, "bit limit");
    long before = plc.Traffic.Snapshot().Tx;
    await Reject(() => plc.ReadAsync("M400", "Hex", 221), "oversize read");
    await Reject(() => plc.ReadAsync("M400.0", "Bool", 1761), "oversize bit range");
    await Reject(() => plc.WriteAsync("M400", "Hex", new string('F', 440)), "oversize write");
    Test(plc.Traffic.Snapshot().Tx == before, "reject before send");
    await Reject(() => plc.ReadAsync("M65535", "Int16", 1), "past end");
    Test(await plc.ReadAsync("M400", "Hex", 1) == "CC", "usable after range error");
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
    Test(!plc.IsConnected && !plc.IsServerRunning, "stop");
    var second = options with { MpiHandshake = false, Station = 7, RemoteWrite = false };
    await plc.StartServerAsync(index, port, second);
    await plc.WriteAsync("M100", "Int16", "712", true);
    await plc.ConnectAsync(index, local, port, second);
    Test(await plc.ReadAsync("M100", "Int16", 1) == "712", "station 7 without handshake");
    await Reject(() => plc.WriteAsync("M100", "Int16", "52"), "read-only server");
    Test(await plc.ReadAsync("M100", "Int16", 1) == "712", "read-only unchanged");
    await plc.DisconnectAsync();
    await plc.ConnectAsync(index, local, port, second with { Station = 2 });
    await Reject(() => plc.ReadAsync("M100", "Int16", 1), "wrong station");
    await plc.DisconnectAsync();
    await plc.ConnectAsync(index, local, port, second);
    Test(await plc.ReadAsync("M100", "Int16", 1) == "712", "reconnected");
    await plc.StopServerAsync();
    await Reject(() => plc.ReadAsync("M100", "Int16", 1), "disconnected peer");
}
finally
{
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
}
using (var listener = new TcpListener(IPAddress.Loopback, port)) { listener.Start(); Test(true, "released port"); }
foreach (var variant in variants) await Replay(trace, variant);
if (args.Contains("--baseline")) File.WriteAllText("docs/baseline/serial-plc.json", JsonSerializer.Serialize(new
{
    total,
    protocol = "Siemens MPI experimental loopback only",
    hardware = false,
    variants,
    byteReadLimit = 220,
    byteWriteLimit = 219,
    bitReadLimit = 1760,
    sample = trace.Select(f => new { f.Direction, f.Content, f.Length })
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"MPI · {total} checks passed.");
