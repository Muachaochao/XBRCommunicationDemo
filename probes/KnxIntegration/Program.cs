using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HslCommunication.ModBus;
using HslCommunication.Profinet.Knx;
using Xbr.Communication;

var checks = 0;
void Test(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException("KNX · " + label);
    checks++;
}
async Task WaitFor(Func<bool> ready, string name)
{
    var deadline = DateTime.UtcNow.AddSeconds(4);
    while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(10);
    Test(ready(), name);
}
async Task Reject(Func<Task> run, string name)
{
    try { await run(); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or SocketException or IOException or TimeoutException or OperationCanceledException)
    {
        checks++;
        return;
    }
    throw new InvalidOperationException("Expected rejection: " + name);
}

const string host = "127.0.0.1";
const string address = @"1\1\1";
var first = KnxGroup.Parse(address);
var expected = new (string Text, int Offset, int Original)[]
{
    ("0/0/0", 0, 1), ("1/1/1", 2305, 2306), ("1/2/3", 2563, 2564),
    ("15/7/255", 32767, 32768), ("16/0/0", 32768, -32767), ("31/7/255", 65535, 0)
};
var hsl = new KnxCode();
foreach (var (text, offset, original) in expected)
{
    var group = KnxGroup.Parse(text);
    Test(group.Offset == offset && group.Number == offset + 1 && group.OriginalNumber == original, text);
    Test(KnxGroup.Parse(group.Path) == group && group.Slashes == text, "path " + text);
    Test(hsl.Get_knx_addr(group.Path, out var ok) == group.Signed && ok, "HSL " + text);
}
foreach (var input in new[] { "1/1", "1//1", "1/1/1/2", @"1/1\1", "32/0/0", "0/8/1", "1/0/256", "-1/0/0", "1.5/0/0", "" })
    await Reject(() => Task.FromResult(KnxGroup.Parse(input)), "invalid " + input);
Test(KnxGroup.Switch("1") && !KnxGroup.Switch("0"), "switch values");
await Reject(() => Task.FromResult(KnxGroup.Switch("2")), "not a switch");

var knx = new KnxService();
var gateway = knx.Gateway;
var peer = new KnxService();
var udpPort = LoopbackPort.Select(true);
var bridge = LoopbackPort.Select(false);
var settings = new KnxOptions(2000, 2000, bridge, true);
var events = new System.Collections.Concurrent.ConcurrentQueue<KnxReading>();
knx.ValueReceived += events.Enqueue;
string[] originalCommands = [], nativeCommands = [];
string[] Commands(KnxFrame[] frames) => frames.Where(f => !f.Sent && f.Hex.StartsWith("06100420")).Select(f => f.Hex).ToArray();
try
{
    await Reject(() => knx.ReadAsync(address), "no session");
    await Reject(() => knx.ConnectAsync("0.0.0.0", udpPort, settings), "not unicast");
    await Reject(() => knx.ConnectAsync(host, 0, settings), "port");
    await Reject(() => knx.ConnectAsync(host, udpPort, settings with { BridgePort = -1 }), "bridge port");
    await Reject(() => knx.ConnectAsync(host, udpPort, settings with { ConnectTimeout = 0 }), "invalid timeout");
    using (var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
    {
        await Reject(() => knx.ConnectAsync(host, ((IPEndPoint)silent.Client.LocalEndPoint!).Port, settings with { ConnectTimeout = 120 }), "silent gateway");
        Test(!knx.IsConnected && knx.BridgePort == null, "timeout cleanup");
    }

    gateway.Start(udpPort);
    try
    {
        var original = new KnxUdp { LocalEndpoint = new IPEndPoint(IPAddress.Any, 0), RouEndpoint = new IPEndPoint(IPAddress.Loopback, udpPort) };
        var observed = new System.Collections.Concurrent.ConcurrentQueue<byte>();
        original.ConnectKnx();
        try
        {
            await WaitFor(() => original.IsConnect, "original UDP connects");
            original.KnxCode.GetData_msg += (group, length, data) => { if (group == 2305 && length == 1) observed.Enqueue(data[0]); };
            original.KeepConnection();
            original.ReadKnxData(2305);
            await WaitFor(() => observed.Count >= 1, "original read");
            original.SetKnxData(2305, 1, [1]);
            await WaitFor(() => observed.Count >= 2, "original write 1");
            original.ReadKnxData(2305);
            await WaitFor(() => observed.Count >= 3, "original read 1");
            original.SetKnxData(2305, 1, [0]);
            await WaitFor(() => observed.Count >= 4, "original write 0");
            Test(observed.SequenceEqual(new byte[] { 0, 1, 1, 0 }), "original values");
            originalCommands = Commands(gateway.Frames);
            Test(originalCommands.Length == 4, "original frames");
        }
        finally { original.DisConnectKnx(); }
        await WaitFor(() => gateway.Clients == 0, "original disconnect");
    }
    finally { await gateway.StopAsync(); }

    gateway.Start(udpPort);
    await knx.ConnectAsync(host, udpPort, settings);
    Test(knx.ChannelId == 1 && knx.LocalPort > 0 && knx.BridgePort == bridge && gateway.Clients == 1, "new connection");
    Test(await knx.ReadAsync(address) == 0, "initial value");
    await knx.WriteAsync(address, "1");
    Test(await knx.ReadAsync(address) == 1, "write/read");
    await knx.WriteAsync(address, "0");
    await WaitFor(() => events.Count == 4, "received all notifications");
    Test(events.Select(r => r.Value).SequenceEqual(new byte[] { 0, 1, 1, 0 }), "event order");
    nativeCommands = Commands(gateway.Frames);
    Test(nativeCommands.SequenceEqual(originalCommands), "four HSL group requests are byte identical");
    Test(knx.ReadBridge(address) == 0, "bridge initialized");
    long prior = knx.Sent;
    await Reject(() => knx.WriteAsync("32/0/0", "0"), "bad address");
    await Reject(() => knx.WriteAsync(address, "true"), "bad value");
    Test(knx.Sent == prior, "no bad commands");
    await Reject(() => knx.ConnectAsync(host, udpPort, settings), "duplicate connect");
    using (var client = new ModbusTcpNet(host, bridge, 1))
    {
        Test(client.ConnectServer().IsSuccess, "Modbus client");
        gateway.Set(first, true);
        await WaitFor(() => knx.ReadBridge(address) == 1, "KNX indication -> register");
        var mirrored = client.ReadUInt16("2305");
        Test(mirrored.IsSuccess && mirrored.Content == 1, "FC03 raw offset " + mirrored.Message);
        Test(client.Write("2305", (ushort)0).IsSuccess, "FC06 write");
        await WaitFor(() => !gateway.Value(first), "FC06 group");
        Test(client.Write("2305", new ushort[] { 1, 0 }).IsSuccess, "FC16 write");
        await WaitFor(() => gateway.Value(first), "FC16 first value");
        await WaitFor(() => knx.ReadBridge(address) == 1, "FC16 indication");
        Test(client.Write("2305", (ushort)256).IsSuccess, "non-bool register");
        await Task.Delay(200);
        Test(gateway.Value(first), "non-bool not forwarded");
        client.ConnectClose();
    }
    await peer.ConnectAsync(host, udpPort, settings with { BridgePort = null, ForwardWrites = false });
    Test(peer.ChannelId != knx.ChannelId && gateway.Clients == 2 && peer.BridgePort == null, "independent peer");
    await peer.WriteAsync("31/7/255", "1");
    await WaitFor(() => knx.ReadBridge("31/7/255") == 1, "high group mirrored");
    Test(await knx.ReadAsync("31/7/255") == 1 && await peer.ReadAsync("1/1/1") == 1, "cross-session values");
    await Task.WhenAll(Enumerable.Range(0, 12).Select(async n =>
    {
        var group = $"3/4/{n}";
        await knx.WriteAsync(group, (n % 2).ToString());
        if (await knx.ReadAsync(group) != n % 2) throw new Exception("mixed replies");
    }));
    Test(true, "serialized exchange");
    await peer.DisconnectAsync();
    await WaitFor(() => gateway.Clients == 1, "second peer released");
    for (int i = 0; i < 262; i++)
        if (await knx.ReadAsync(address) != 1) throw new Exception("rollover " + i);
    Test(knx.Frames.Length == 300 && gateway.Frames.Length == 300, "sequence wrap, bounded logs");
    if (args.Contains("--heartbeat"))
    {
        var seen = knx.Sent;
        await Task.Delay(TimeSpan.FromSeconds(83));
        Test(knx.Sent > seen && knx.IsConnected && await knx.ReadAsync(address) == 1, "80 second keepalive");
    }

    int local = knx.LocalPort;
    await knx.DisconnectAsync();
    await WaitFor(() => gateway.Clients == 0, "no sessions");
    using (var open = new UdpClient(new IPEndPoint(IPAddress.Loopback, local))) Test(true, "UDP client port released");
    using (var busy = new TcpListener(IPAddress.Loopback, bridge))
    {
        busy.Start();
        await Reject(() => knx.ConnectAsync(host, udpPort, settings), "busy Modbus port");
        Test(!knx.IsConnected && knx.BridgePort == null, "no partial connection");
    }
    await WaitFor(() => gateway.Clients == 0, "rollback tunnel");
    await knx.ConnectAsync(host, udpPort, settings with { ForwardWrites = false });
    using (var witness = new ModbusTcpNet(host, bridge, 1))
    {
        Test(witness.ConnectServer().IsSuccess, "read-only bridge");
        Test(await knx.ReadAsync(address) == 1 && knx.ReadBridge(address) == 1, "refresh while read-only");
        Test(!witness.Write("2305", (ushort)0).IsSuccess && gateway.Value(first), "reject Modbus writes");
        witness.ConnectClose();
    }
    var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    knx.ConnectionLost += reason => lost.TrySetResult(reason);
    await gateway.StopAsync();
    string reason = await lost.Task.WaitAsync(TimeSpan.FromSeconds(4));
    Test(reason.Contains("通道") && !knx.IsConnected, "gateway closes active channel");
    await knx.DisconnectAsync();
    Test(knx.BridgePort == null, "bridge closed after loss");
}
finally
{
    await peer.DisconnectAsync();
    await knx.DisconnectAsync();
    await gateway.StopAsync();
}
using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, udpPort))) Test(true, "UDP server rebind");
using (var port = new TcpListener(IPAddress.Loopback, bridge)) { port.Start(); Test(true, "TCP bridge rebind"); }
if (args.Contains("--baseline"))
    File.WriteAllText("docs/baseline/knx.json", JsonSerializer.Serialize(new
    {
        checks, hardware = false, reference = "HSL 13.0.4 KnxUdp on loopback, independent of the WinForms UI comparison",
        heartbeat = args.Contains("--heartbeat"), addressCases = expected.Select(k => new { k.Text, k.Offset, k.Original }),
        originalCommands, nativeCommands
    }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"KNX · {checks} checks · four group requests match, UDP and Modbus TCP loopback.");
