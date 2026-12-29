using System.Net;
using System.Net.Sockets;
using Xbr.Communication;
int checks = 0;
void Check(bool result, string name)
{
    if (!result) throw new Exception(name);
    checks++;
}
async Task Until(Func<bool> f, string op)
{
    var deadline = DateTime.UtcNow.AddSeconds(10);
    while (!f() && DateTime.UtcNow < deadline) await Task.Delay(15);
    Check(f(), op);
}
async Task Bad(Func<Task> request, string text)
{
    try { await request(); }
    catch (ArgumentException) { checks++; return; }
    throw new Exception(text);
}
foreach (var kind in Enum.GetValues<FieldDevice>())
{
    Console.WriteLine("Checking " + kind);
    var svc = new FieldDeviceService();
    var peer = svc.Simulator;
    await peer.StartAsync(kind, 0);
    int port = peer.Snapshot().Port;
    var config = new PlcOptions { ConnectTimeout = 1500, ReceiveTimeout = 1500 };
    using (var test = new TcpClient(AddressFamily.InterNetwork))
    {
        await test.ConnectAsync(IPAddress.Loopback, port);
        Check(((IPEndPoint)test.Client.RemoteEndPoint!).Address.Equals(IPAddress.Loopback), "local");
    }
    try
    {
        await svc.ConnectAsync(kind, "127.0.0.1", port, 1, config);
        await Until(() => peer.Snapshot().Clients == 1, "Connected");
        if (kind == FieldDevice.Light)
        {
            var baseline = new LightSetup(1, 64, 1, 0, 0, 1, 1);
            Check(await svc.ReadLightAsync(1) == baseline, "Initial light");
            for (byte mode = 0; mode < 6; mode++)
                for (byte color = 1; color <= 4; color++)
                {
                    var preset = new LightSetup(color, (byte)(200 + color), 7, mode, 3, 22, 2);
                    await svc.WriteLightAsync(preset);
                    Check(await svc.ReadLightAsync(2) == preset, "Read after light write " + mode + " " + color);
                }
            Check(await svc.ReadLightAsync(1) == baseline, "Isolated channel");
            await Bad(() => svc.WriteLightAsync(baseline with { Color = 5 }), "Invalid color");
            await Bad(() => svc.WriteLightAsync(baseline with { Mode = 6 }), "Invalid mode");
            await Until(() => svc.Traffic.Snapshot().Rx >= 1, "Light trace");
        }
        if (kind == FieldDevice.Fan)
        {
            Check(await svc.FanSpeedAsync(0) == 1200, "Emergency RPM");
            Check(await svc.FanSpeedAsync(1) == 300, "Min RPM");
            Check(await svc.FanSpeedAsync(2) == 3000, "Max RPM");
            foreach (var rpm in new[] { 0, 1, 99, 100, 2047, 2048, 4095 })
                foreach (var run in new[] { true, false })
                    foreach (var alarm in new[] { true, false })
                    {
                        var reply = await svc.ControlFanAsync(run, alarm, rpm);
                        Check(reply.Speed == (run ? rpm : 0) && reply.Emergency == alarm && reply.Running == run && !reply.Hot && !reply.Locked && !reply.SpeedLost, "Speed " + rpm);
                    }
            await Bad(() => svc.ControlFanAsync(true, false, 4096), "Invalid speed");
            await Bad(() => svc.ControlFanAsync(false, true, -1), "Negative speed");
            await svc.StationAsync(2);
            Check(peer.Snapshot().Station == 2 && await svc.FanSpeedAsync(0) == 1200, "New station");
            await Until(() => svc.Traffic.Snapshot().Rx > 0, "Fan frames");
        }
        if (kind == FieldDevice.Vibration)
        {
            await svc.StatusAsync();
            await Until(() => svc.Snapshot().Status != null, "Peak");
            var peak = svc.Snapshot().Status!;
            Check(peak.AccX == 1.23f && peak.AccY == -2.56f && peak.AccZ == 4.78f, "XYZ acceleration");
            Check(peak.SpeedX == 5.1f && peak.SpeedY == 3.26f && peak.SpeedZ == -.42f, "XYZ speed");
            Check(peak.OffsetX == 12 && peak.OffsetY == 24 && peak.OffsetZ == -18, "XYZ displacement");
            Check(Math.Abs(peak.Temperature - 25.05f) < .001f && peak.Voltage == 3.36f && peak.Seconds == 2, "Temperature, voltage and interval");
            await Bad(() => svc.IntervalAsync(0), "Non-positive interval");
            await svc.IntervalAsync(7);
            await svc.StatusAsync();
            await Until(() => svc.Snapshot().Status?.Seconds == 7, "Interval");
            for (int round = 1; round <= 2; round++)
            {
                await svc.StreamAsync();
                await Until(() => svc.Snapshot(long.MaxValue).Received >= round * 4096, "4096 actual readings");
                var snapshot = svc.Snapshot();
                Check(snapshot.Received == round * 4096 && snapshot.Recent.Length == 1024 && snapshot.Recent[0].Number == snapshot.Received - 1023, "Buffer");
                Check(snapshot.Recent[0].X == 0 && snapshot.Recent.Any(x => x.Y < 0 && x.Z > 0), "Signed data");
                Check(svc.Snapshot(snapshot.Received).Recent.Length == 0, "Idle refresh");
            }
            await Until(() => svc.Traffic.Snapshot().Rx > 0, "Sensor trace");
        }
        var state = peer.Snapshot();
        Check(state.Count >= 3 && state.Exchanges[0].Request.Length > 0 && state.Exchanges[0].Number == state.Count, "Server exchange");
        Check(state.Exchanges.All(row => row.Response.Length <= 193), "Burst preview limit");
        await svc.DisconnectAsync();
        await Until(() => peer.Snapshot().Clients == 0, "Released stream");
        await svc.ConnectAsync(kind, "127.0.0.1", port, kind == FieldDevice.Fan ? 2 : 1, config);
        Check(svc.Snapshot().Received == 0 && svc.Snapshot().Status == null, "Reset");
        if (kind == FieldDevice.Vibration)
        {
            await peer.StopAsync();
            await Until(() => svc.Snapshot().Offline, "Detect sensor went away");
        }
    }
    finally
    {
        await svc.DisconnectAsync();
        await peer.StopAsync();
    }
    using var rebound = new TcpListener(IPAddress.Loopback, port);
    rebound.Start();
    Check(peer.Snapshot().Clients == 0 && peer.Snapshot().Port == 0, "Dispose");
}

// Use a real TCP peer. Split at both headers and inside the payload, then mix
// samples, status messages and ignored acknowledgements in the same write.
async Task Feed(Func<NetworkStream, Task> send, Func<FieldDeviceService, Task> inspect)
{
    using var server = new TcpListener(IPAddress.Loopback, 0);
    server.Start();
    var svc = new FieldDeviceService();
    try
    {
        await svc.ConnectAsync(FieldDevice.Vibration, "127.0.0.1", ((IPEndPoint)server.LocalEndpoint).Port, 1, new PlcOptions());
        using var pipe = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(2));
        pipe.NoDelay = true;
        await send(pipe.GetStream());
        await inspect(svc);
    }
    finally
    {
        await svc.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Check(!svc.Offline, "Shutdown is not a network failure");
    }
}

byte[] Packet(ushort station = 1, byte command = 1, int size = 26) =>
    HslCommunication.Profinet.Geniitek.VibrationSensorClient.BulidLongMessage(station, command, new byte[size]);

byte[] sample = [0xAA, 0xFF, 0x9C, 0, 2, 0, 1, 0x60, 0xED];
await Feed(async stream =>
{
    var data = Packet();
    await stream.WriteAsync(new byte[] { 11, 33, 55 });
    foreach (var (start, count) in new[] { (0, 3), (3, 6), (9, 2), (11, 1), (12, 24), (36, 6) })
    {
        await stream.WriteAsync(data.AsMemory(start, count));
        await Task.Delay(10);
    }
    await stream.WriteAsync(sample.AsMemory(0, 1));
    await Task.Delay(10);
    await stream.WriteAsync(sample.Skip(1).Concat(Packet(command: 16, size: 0)).Concat(sample).Concat(data).ToArray());
}, async svc =>
{
    await Until(() => svc.Snapshot().Updates == 2, "Two reassembled status packets");
    var rows = svc.Snapshot();
    Check(!rows.Offline && rows.Received == 2 && rows.Recent.All(p => p.X == -1f && p.Y == .02f && p.Z == .01f), "Sample framing");
});
async Task Reject(byte[] invalid, string message)
{
    await Feed(async s => await s.WriteAsync(invalid), async svc =>
    {
        await Until(() => svc.Offline, "Should reject " + message);
        Check(svc.Snapshot().Status == null && svc.Snapshot().Received == 0 && svc.LastNetworkError.Contains(message),
            $"Rejected sensor frame expected {message}, got {svc.LastNetworkError}");
    });
}
var corrupted = Packet();
corrupted[^4] ^= 1;
await Reject(corrupted, "校验");
corrupted = Packet();
corrupted[^1] = 0;
await Reject(corrupted, "校验");
await Reject(Packet(station: 2), "地址");
await Reject(Packet(size: 25), "不足");
var large = Packet()[0..12];
large[10] = 17;
await Reject(large, "长度");
await Reject(new byte[300], "起始");
await Feed(async s => { await s.WriteAsync(Packet().AsMemory(0, 22)); s.Close(); }, async svc =>
{
    await Until(() => svc.Offline, "Detect EOF in payload");
    Check(svc.Snapshot().Status == null, "No partial status");
});
await Feed(async s => await s.WriteAsync(sample.AsMemory(0, 3)), svc =>
{
    Check(!svc.Offline, "Cancel while reading header");
    return Task.CompletedTask;
});
Console.WriteLine($"Field devices: {checks} checks. 24 light settings, fan status and station, two 4096-sample vibration bursts, cleanup.");
