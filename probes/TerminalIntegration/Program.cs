using System.Net;
using System.Net.Sockets;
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


static async Task Wait(Func<bool> ready, string reason)
{
    var end = Environment.TickCount64 + 3000;
    while (!ready() && Environment.TickCount64 < end) await Task.Delay(10);
    Assert(ready(), reason);
}

static async Task Reject(Func<Task> operation)
{
    try { await operation(); }
    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or SocketException or TimeoutException or OperationCanceledException) { return; }
    throw new Exception("Invalid operation unexpectedly succeeded");
}

static TerminalOptions Local(bool udp, int port = 0) => new("127.0.0.1", port, Server: true, Udp: udp);
static TerminalOptions Client(int port, bool udp) => new("127.0.0.1", port, Udp: udp);
var request = FrameCodec.Encode("01 03 00 00 00 01", "Hex", "CRC16");
var sample = FrameCodec.Encode("01 03 02 00 7B", "Hex", "CRC16");

foreach (bool udp in new[] { false, true })
{
    string label = udp ? "UDP " : "TCP ";
    await Verify(label + "loopback request, direct response, counters, clear", async () =>
    {
        await using var server = await TerminalLink.OpenAsync(Local(udp));
        await using var client = await TerminalLink.OpenAsync(Client(server.LocalPort, udp));
        Assert(server.LocalAddress.StartsWith("127.0.0.1:"), "Unexpected listener");
        await client.SendAsync(request);
        await Wait(() => server.Received == 1, "Server did not receive a request");
        var frame = server.Snapshot();
        Assert(frame.Data.Single().Data.SequenceEqual(request), "Request bytes");
        Assert(frame.Peers.Length == 1 && frame.Peers[0].EndsWith(":" + client.LocalPort), "Session address");
        await server.SendAsync(sample, frame.Peers[0]);
        await Wait(() => client.Received == 1, "Client did not receive a reply");
        var response = client.Snapshot();
        Assert(response.Data.Single(d => d.Direction == "RX").Data.SequenceEqual(sample), "Response bytes");
        Assert(response.Counts.ReceivedBytes == sample.Length && response.Counts.SentBytes == request.Length, "Counter mismatch");
        client.Clear();
        Assert(client.Snapshot().Counts is { Buffered: 0, SentBytes: 0, ReceivedBytes: 0 } && client.Running, "Clearing records closed client");
    });

    await Verify(label + "two peers, unicast and broadcast", async () =>
    {
        await using var server = await TerminalLink.OpenAsync(Local(udp));
        await using var a = await TerminalLink.OpenAsync(Client(server.LocalPort, udp));
        await using var b = await TerminalLink.OpenAsync(Client(server.LocalPort, udp));
        await a.SendAsync([65]); await b.SendAsync([66]);
        await Wait(() => server.Received == 2, "Missing peer");
        var peers = server.Snapshot().Peers;
        Assert(peers.Length == 2, "Expected 2 peers");
        await Reject(() => server.SendAsync(sample));
        await server.SendAsync([13], peers.Single(k => k.EndsWith(":" + a.LocalPort)));
        await Wait(() => a.Received == 1, "Missing unicast");
        Assert(b.Received == 0, "Unicast reached the wrong terminal");
        await server.SendAsync([10], all: true);
        await Wait(() => a.Received == 2 && b.Received == 1, "Broadcast failed");
        await Reject(() => server.SendAsync([10], "missing"));
    });

    await Verify(label + "handshake, no reply timeout, cancellation", async () =>
    {
        await using var server = await TerminalLink.OpenAsync(Local(udp));
        await using var terminal = await TerminalLink.OpenAsync(Client(server.LocalPort, udp));
        server.SetReply(sample);
        await terminal.HandshakeAsync([request], 1500);
        Assert(terminal.Snapshot().Data.Any(row => row.Direction == "RX" && row.Data.SequenceEqual(sample)), "Wrong handshake");
        server.SetReply(null);
        await Reject(() => terminal.HandshakeAsync([request], 100));
        using var timeout = new CancellationTokenSource(80);
        await Reject(() => terminal.HandshakeAsync([request], 3000, timeout.Token));
    });

    await Verify(label + "collision detection and rebind", async () =>
    {
        int port;
        await using (var server = await TerminalLink.OpenAsync(Local(udp)))
        {
            port = server.LocalPort;
            await Reject(async () => { await using var other = await TerminalLink.OpenAsync(Local(udp, port)); });
        }
        await using var retry = await TerminalLink.OpenAsync(Local(udp, port));
        Assert(retry.LocalPort == port, "Did not release the port");
    });

    await Verify(label + "client bind port and bounded history", async () =>
    {
        await using var server = await TerminalLink.OpenAsync(Local(udp));
        var port = LoopbackPort.Select(udp);
        await using var client = await TerminalLink.OpenAsync(Client(server.LocalPort, udp) with { BindPort = port });
        Assert(client.LocalPort == port, "Failed local bind");
        for (int i = 0; i < 266; i++)
        {
            await client.SendAsync([(byte)i]);
            if ((i % 20) == 0) await Task.Delay(5);
        }
        var logged = client.Snapshot();
        Assert(logged.Data.Length == 256 && logged.Counts.Sent == 266 && logged.Data[0].Id == 266, "Bad history trim");
    });
}
await Verify("TCP disconnect visible and released", async () =>
{
    await using var server = await TerminalLink.OpenAsync(Local(false));
    await using var client = await TerminalLink.OpenAsync(Client(server.LocalPort, false));
    await Wait(() => server.Snapshot().Peers.Length == 1, "Accept");
    await server.DisposeAsync();
    await Wait(() => !client.Running, "Remote close did not propagate");
    await Reject(() => client.SendAsync(sample));
});
await Verify("TCP stream segmented into 2-byte reads", async () =>
{
    await using var server = await TerminalLink.OpenAsync(Local(false) with { BufferSize = 2 });
    await using var client = await TerminalLink.OpenAsync(Client(server.LocalPort, false));
    await client.SendAsync(request);
    await Wait(() => server.Snapshot().Counts.ReceivedBytes == request.Length, "Missing TCP data");
    Assert(server.Snapshot().Data.Reverse().SelectMany(r => r.Data).SequenceEqual(request), "Bad read boundary");
});
await Verify("UDP short preview preserves datagram count", async () =>
{
    await using var server = await TerminalLink.OpenAsync(Local(true) with { BufferSize = 3 });
    await using var client = await TerminalLink.OpenAsync(Client(server.LocalPort, true));
    await client.SendAsync(sample);
    await Wait(() => server.Received == 1, "UDP times out");
    Assert(server.Snapshot().Data.Single().Truncated && server.Snapshot().Counts.ReceivedBytes == sample.Length, "Truncation");
});
await Verify("Serial and terminal validation before opening hardware", async () =>
{
    foreach (var config in new[] { Local(false) with { BufferSize = 0 }, Client(-1,true), Client(502,false) with { BindPort = 99999 },
        Client(502,false) with { Serial = new("invalid") }, Client(502,false) with { Serial = new("COM1"), Flow = "Unknown" } })
        await Reject(async () => { await using var terminal = await TerminalLink.OpenAsync(config); });
});
await Verify("Encodings, suffixes, delay lines", async () =>
{
    Same("010300000001840A", Convert.ToHexString(request));
    Same("544553540D0A", Convert.ToHexString(FrameCodec.Encode("TEST", "ASCII", @"\r\n")));
    Same("580D", Convert.ToHexString(FrameCodec.Encode(@"X\0D", "ASCII")));
    foreach (string encoding in FrameCodec.Encodings)
    {
        string value = encoding switch { "ASCII" or "ANSI" => "Test", "Hex" => "01 02 AB", _ => "温度" };
        Same(value, FrameCodec.Decode(FrameCodec.Encode(value, encoding), encoding));
    }
    var plan = FrameCodec.Plan("01 02\r\n<sleep=100>\r\n03 04", "Hex", @"\r");
    Assert(plan.Length == 2 && plan[0].DelayBefore == 0 && plan[1].DelayBefore == 100, "Delay");
    Same("03040D", Convert.ToHexString(plan[1].Payload));
    await Reject(() => Task.FromResult(FrameCodec.Plan("01\n<sleep=90000>\n02", "Hex", "无")));
});
Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/terminal.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"TCP, UDP and serial terminal: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
