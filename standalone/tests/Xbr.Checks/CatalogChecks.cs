using System.Net;
using System.Net.Sockets;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Simulation;

internal static partial class Checks
{
    private static readonly List<object> profiles = new();

    private sealed class StalledRead : MemoryStream
    {
        public TaskCompletionSource<int> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => new(Pending.Task);
        protected override void Dispose(bool disposing)
        {
            Pending.TrySetException(new ObjectDisposedException("port"));
            base.Dispose(disposing);
        }
    }

    static async Task CheckStreamsAsync()
    {
        foreach (var driver in XbrDrivers.All.Where(d => d.SupportsStream))
        {
            await using var lab = driver.StartLab();
            int opened = 0;
            async ValueTask<Stream> Open(CancellationToken token)
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, lab.Port, token);
                    opened++;
                    return new NetworkStream(socket, true);
                }
                catch { socket.Dispose(); throw; }
            }
            await using var client = driver.CreateStream(driver.Defaults, Open);
            await client.ConnectAsync();
            await client.WriteInt16Async(driver.Examples[0], 314);
            await client.DisconnectAsync();
            await client.ConnectAsync();
            Check(await client.ReadInt16Async(driver.Examples[0]) == 314 && opened == 2, driver.Id + " fresh owned streams");
            await client.DisconnectAsync();
            Check(lab.RequestCount == 2 && !client.IsConnected, driver.Id + " stream close");
        }
        var stall = new StalledRead();
        var rtu = XbrDrivers.Get("modbus-rtu");
        await using var hanging = rtu.CreateStream(rtu.Defaults with { TimeoutMs = 120 }, _ => ValueTask.FromResult<Stream>(stall));
        await hanging.ConnectAsync();
        await Throws<TimeoutException>(() => hanging.ReadInt16Async("100").WaitAsync(TimeSpan.FromSeconds(3)), "uncancellable serial read");
        Check(!hanging.IsConnected && stall.Pending.Task.IsCompleted && !stall.CanRead, "timeout closed underlying stream");
        var s7 = XbrDrivers.Get("s7");
        await Throws<NotSupportedException>(() => Task.FromResult(s7.CreateStream(s7.Defaults, OpenInvalid)), "reject invalid stream driver");
        static ValueTask<Stream> OpenInvalid(CancellationToken ct) => throw new InvalidOperationException();
    }

    private static async Task CheckCatalogAsync()
    {
        Check(XbrDrivers.All.Count > 0, "Expected registered drivers.");
        foreach (var driver in XbrDrivers.All)
        {
            var p = driver.Id + " ";
            Check(XbrDrivers.Get(driver.Id.ToUpperInvariant()) == driver, p + "lookup");
            int port;
            await using (var lab = driver.StartLab())
            {
                port = lab.Port;
                lab.SetWords(0, 41, -15, 400, 0);
                var settings = driver.Defaults with { Port = port };
                await using var client = driver.Create(settings);
                var history = new List<FrameTrace>();
                client.Frame += history.Add;
                await client.ConnectAsync();
                var points = driver.Examples.Select((address, i) => new PlcPoint("p" + i, address)).ToArray();
                var scan = await client.ReadScanAsync(points);
                Check(scan.Readings.Select(x => x.Value).SequenceEqual(new[] { "41", "-15", "400", "0" }), p + "area");
                var address = points[0].Address;
                await client.WriteInt16Async(address, -32768);
                Check(await client.ReadInt16Async(address) == -32768, p + "write");
                if (driver.BitExample is { } bit)
                {
                    await client.WriteBoolAsync(bit, true);
                    Check(await client.ReadBoolAsync(bit), p + "bit");
                }
                if (driver.Id != "keyence-kv-legacy")
                {
                    await client.WriteAsync(address, 123.25f);
                    Check(await client.ReadAsync<float>(address) == 123.25f, p + "float");
                    await client.WriteTextAsync(address, PlcDataType.Int16, "[9:6]");
                    Check(await client.ReadTextAsync(address, PlcDataType.Int16, 4) == "[9,8,7,6]", p + "array");
                }
                lab.SetReadOnly(true);
                await Throws<DeviceReplyException>(() => client.WriteInt16Async(address, 17), p + "read only");
                Check(client.IsConnected, p + "valid exception kept connection");
                lab.SetReadOnly(false);
                lab.SetWords(0, 555);
                int frames = history.Count;
                await Throws<ArgumentException>(() => client.WriteInt16Async("", 1), p + "invalid address");
                Check(history.Count == frames && await client.ReadInt16Async(address) == 555, p + "invalid address zero traffic");
                await client.DisconnectAsync();
                await client.ConnectAsync();
                Check(await client.ReadInt16Async(address) == 555, p + "reconnect");
                await client.DisconnectAsync();
                Check(!client.IsConnected, p + "closed");
                profiles.Add(new { driver.Id, driver.Name, driver.Family, transport = driver.Transport.ToString(), driver.Examples,
                    driver.BitExample, requests = lab.RequestCount, frames = history.Count, readOnlyRejected = true, reconnected = true });
            }
            if (driver.Transport == DriverTransport.Udp)
            {
                using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            }
            else
            {
                using var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
            }
            Check(true, p + "released");
        }
        var template = XbrDrivers.Get("modbus-tcp");
        var custom = new PlcDriver("custom-plc", "Custom PLC", "Project", DriverTransport.Tcp, DriverAddressing.Station,
            template.Defaults, ["100"], null, settings => new ModbusTcpClient(settings.Host, settings.Port, settings.Station));
        var registry = XbrDrivers.Default.With(custom);
        Check(registry.All.Count == XbrDrivers.All.Count + 1 && !custom.HasLab, "registry isolation");
        await Throws<ArgumentException>(() => Task.FromResult(registry.With(custom)), "duplicate ID");
        await Throws<KeyNotFoundException>(() => Task.FromResult(XbrDrivers.Get("custom-plc")), "default registry unchanged");
        await using var sim = template.StartLab();
        await using var mine = registry.Get("custom-plc").Create(custom.Defaults with { Port = sim.Port });
        await mine.ConnectAsync();
        sim.SetWords(0, -321);
        Check(await mine.ReadInt16Async("100") == -321, "project driver");
        Console.WriteLine($"XBR catalog: {profiles.Count} profiles exercised through real loopback sockets.");
    }

    static async Task CheckPollingAsync()
    {
        await using var server = ModbusSimulator.Start();
        await using var client = new ModbusTcpClient("127.0.0.1", server.Port, options: new()
        { HoldingRegisterMap = new RegisterMap("D", 4096, 256) });
        await client.ConnectAsync();
        await client.WriteInt16Async("D100", 78);
        Check(server.Image.Holding(4196) == 78, "address window");
        await Throws<ArgumentException>(() => client.WriteBoolAsync("D100", true), "not a coil");
        await Throws<ArgumentOutOfRangeException>(() => client.WriteAsync("D255", 1f), "window end");
        Check(server.RequestCount == 1, "window rejects before I/O");
        var points = new PlcPoint[] { new("mapped", "D100"), new("invalid", "bad"), new("raw", "4196") };
        int cycles = 0;
        await foreach (var scan in client.WatchAsync(points, TimeSpan.FromMilliseconds(10)))
        {
            Check(scan.Sequence == ++cycles, "sequence");
            Check(scan.Readings[0].Value == "78" && !scan.Readings[1].Success && scan.Readings[2].Value == "78", "point isolation");
            if (cycles == 4) break;
        }
        await Task.Delay(30);
        Check(server.RequestCount == 9, "stop without background requests");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Throws<OperationCanceledException>(() => client.ReadScanAsync(points, cancellationToken: stop.Token), "cancelled scan");
        Check(client.IsConnected && server.RequestCount == 9, "pre-cancelled scan left connection intact");
    }
}
