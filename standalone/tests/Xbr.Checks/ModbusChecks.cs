using System.Net;
using System.Net.Sockets;
using System.Text;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Simulation;

internal static partial class Checks
{
    static ModbusClient Make(ModbusTransport type, int port, ModbusOptions? config = null) => type switch
    {
        ModbusTransport.Tcp => new ModbusTcpClient("127.0.0.1", port, 1, config),
        ModbusTransport.Udp => new ModbusUdpClient("127.0.0.1", port, 1, config),
        ModbusTransport.Rtu => new ModbusRtuClient("127.0.0.1", port, 1, config),
        ModbusTransport.Ascii => new ModbusAsciiClient("127.0.0.1", port, 1, config),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    static async Task TransportsAsync()
    {
        foreach (var transport in Enum.GetValues<ModbusTransport>())
        {
            int port;
            await using (var server = ModbusSimulator.Start(transport))
            {
                port = server.Port;
                var data = server.Image;
                data.SetInputs(10, 123, 65535);
                data.SetDiscrete(12, true, false, true);
                await using var plc = Make(transport, port);
                plc.Frame += _ => throw new Exception("broken observer");
                await Throws<InvalidOperationException>(() => plc.ReadInt16Async("1"), "disconnected");
                await plc.ConnectAsync(); await plc.ConnectAsync();
                Check(plc.IsConnected, "Connected");
                await plc.WriteInt16Async("100", -7);
                Check(data.Holding(100) == 65529 && await plc.ReadInt16Async("HR:100") == -7, "FC06/03");
                Check((await plc.ReadInputRegistersAsync(10, 2)).SequenceEqual(new ushort[] { 123, 65535 }), "FC04");
                Check((await plc.ReadDiscreteInputsAsync(12, 3)).SequenceEqual(new[] { true, false, true }), "FC02");
                await plc.WriteBoolAsync("C:2", true);
                Check(data.Coil(2) && await plc.ReadBoolAsync("2"), "FC05/01");
                bool[] values = Enumerable.Range(0, 1968).Select(i => i % 5 == 2).ToArray();
                await plc.WriteBitsAsync("120", values);
                Check((await plc.ReadCoilsAsync(120, 1968)).SequenceEqual(values), "FC15 boundary");
                data.SetCoils(2120, true, false, true);
                var split = await plc.ReadCoilsAsync(120, 2003);
                Check(split.Length == 2003 && split[2000] && !split[2001] && split[2002], "FC01 split");
                ushort[] input = Enumerable.Range(0, 123).Select(i => (ushort)(500 + i)).ToArray();
                await plc.WriteRegistersAsync(90, input);
                Check((await plc.ReadHoldingRegistersAsync(90, input.Length)).SequenceEqual(input), "FC16 split read");
                await plc.MaskWriteAsync("90", 0xff00, 0x0042);
                Check(data.Holding(90) == 0x0142, "FC22");
                var rw = await plc.ReadWriteAsync("90", 2, "90", new byte[] { 1, 2, 3, 4 });
                Check(Convert.ToHexString(rw) == "01020304", "FC23");
                await plc.WriteStringAsync("120", "点位", Encoding.UTF8, 5, true);
                Check(await plc.ReadStringAsync("120", 5, Encoding.UTF8, true) == "点位", "String swap");
                var error = await Throws<ModbusException>(() => plc.ReadInt16Async("s=2;0"), "wrong unit");
                Check(error.Code == 11 && error.UnitId == 2 && plc.IsConnected, "Exception details");
                data.ReadOnly = true;
                var denied = await Throws<ModbusException>(() => plc.WriteInt16Async("90", 0), "Write denied");
                Check(denied.Code == 1 && data.Holding(90) == 258, "Read only");
                Check(await plc.ReadInt16Async("s=1;x=3;0x5A") == 258, "No desync");
                await plc.DisconnectAsync();
                await plc.ConnectAsync();
                Check(await plc.ReadInt16Async("90") == 258, "Reconnect");
                await plc.DisconnectAsync();
                Check(!plc.IsConnected, "Disconnected");
            }
            await using var rebound = ModbusSimulator.Start(transport, port);
            Check(rebound.Port == port, "Port released");
        }
    }

    static async Task ConcurrentAsync()
    {
        await using var a = await ModbusSimulator.StartTcpAsync();
        await using var b = await ModbusSimulator.StartTcpAsync();
        await using var client = Make(ModbusTransport.Tcp, a.Port);
        await using var parallel = Make(ModbusTransport.Tcp, b.Port);
        await Task.WhenAll(client.ConnectAsync(), parallel.ConnectAsync());
        var tasks = Enumerable.Range(0, 80).Select(async n =>
        {
            var address = (n + 100).ToString();
            await client.WriteInt16Async(address, (short)(n + 1));
            Check(await client.ReadInt16Async(address) == n + 1, "Concurrent A");
            Check(await parallel.ReadInt16Async(address) == 0, "Isolated B");
        });
        await Task.WhenAll(tasks);
        Check(a.RequestCount == 160 && b.RequestCount == 80, "No cross-talk");
        var points = new PlcPoint[] { new("A", "100"), new("Invalid", "!!!"), new("Other", "s=9;1"), new("B", "101") };
        int iterations = 0;
        await foreach (var scan in client.WatchAsync(points, TimeSpan.FromMilliseconds(10)))
        {
            Check(scan.Readings[0].Value == "1" && !scan.Readings[1].Success &&
                scan.Readings[2].ErrorCode == 11 && scan.Readings[3].Value == "2", "Row isolation");
            if (++iterations == 5) break;
        }
        var previous = a.RequestCount;
        await Task.Delay(65);
        Check(a.RequestCount == previous, "No polling after break");
        await client.DisposeAsync();
        await Throws<ObjectDisposedException>(() => client.ConnectAsync(), "disposed");
    }

    static async Task FaultsAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var plc = Make(ModbusTransport.Tcp, port, new() { RequestTimeout = TimeSpan.FromMilliseconds(550) });
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = guard.Token;
        foreach (string test in new[]{ "tid", "unit", "pid", "len", "count", "function", "short", "echo", "timeout", "cancel", "close", "queue" })
        {
            await plc.ConnectAsync(token);
            using var peer = await listener.AcceptTcpClientAsync(token);
            var stream = peer.GetStream();
            using var abort = new CancellationTokenSource();
            int sent = 0;
            void Observe(FrameTrace f) { if (f.Direction == FrameDirection.Sent) sent++; }
            plc.Frame += Observe;
            Task pending = test == "echo" ? plc.WriteInt16Async("1", 100, abort.Token) : plc.ReadInt16Async("1", abort.Token);
            var req = await ReadMbapAsync(stream, token);
            byte[] response = [req[0], req[1], 0, 0, 0, 5, 1, 3, 2, 0, 42];
            switch (test)
            {
                case "tid": response[1]++; break;
                case "unit": response[6]++; break;
                case "pid": response[3] = 1; break;
                case "len": response[4] = 255; break;
                case "count": response[8] = 4; break;
                case "function": response[7]++; break;
                case "echo": response = req; response[^1]++; break;
                case "short": await stream.WriteAsync(response.AsMemory(0, 8), token); peer.Close(); break;
                case "timeout": await Throws<TimeoutException>(() => pending, "Timeout"); break;
                case "cancel": abort.Cancel(); await Throws<OperationCanceledException>(() => pending, "Cancelled"); break;
                case "close":
                    var queued = plc.WriteInt16Async("3", 7);
                    await plc.DisconnectAsync();
                    await Throws<OperationCanceledException>(() => pending, "Disconnected during read");
                    await Throws<InvalidOperationException>(() => queued, "Old queued write rejected");
                    break;
                case "queue":
                    using (var q = new CancellationTokenSource())
                    {
                        var queuedWrite = plc.WriteInt16Async("2", 33, q.Token);
                        q.Cancel();
                        await Throws<OperationCanceledException>(() => queuedWrite, "Cancelled in queue");
                    }
                    await stream.WriteAsync(response, token);
                    await pending;
                    Check(plc.IsConnected && sent == 1, "Queue cancellation kept existing connection");
                    await plc.DisconnectAsync();
                    break;
            }
            if (test == "short") await Throws<EndOfStreamException>(() => pending, test);
            else if (test is not ("timeout" or "cancel" or "close" or "queue"))
            {
                await stream.WriteAsync(response, token);
                await Throws<FrameException>(() => pending, test);
            }
            Check(!plc.IsConnected && sent == 1, test + " closed without retry");
            plc.Frame -= Observe;
        }
        listener.Stop();
        await Throws<SocketException>(() => plc.ConnectAsync(token), "Connection refused");
    }

    static async Task BoundsAsync()
    {
        byte[] checksum = Convert.FromHexString("01030000000A");
        Check(ModbusFrames.Crc16(checksum) == 0xcdc5, "CRC-16 known vector");
        Check(ModbusFrames.Lrc(checksum) == 0xf2, "ASCII LRC known vector");
        foreach (var (format, expected) in new[] { (WordOrder.ABCD, "12345678"), (WordOrder.BADC, "34127856"), (WordOrder.CDAB, "56781234"), (WordOrder.DCBA, "78563412") })
        {
            Check(Convert.ToHexString(WordCodec.Encode<int>([0x12345678], format)) == expected, format.ToString());
            var input = new[] { long.MinValue, -2L, 0L, long.MaxValue };
            Check(WordCodec.Decode<long>(WordCodec.Encode<long>(input, format), format).SequenceEqual(input), "Int64 order");
        }
        await using var server = ModbusSimulator.Start();
        await using var plc = Make(ModbusTransport.Tcp, server.Port, new() { OneBasedAddresses = true, ForceMultipleRegisterWrite = true });
        await plc.ConnectAsync();
        var frames = new List<FrameTrace>();
        plc.Frame += frames.Add;
        await plc.WriteInt16Async("65536", -123);
        Check(frames[0].Hex[12..] == "0110FFFF000102FF85", "One-based FC16 last register");
        Check(await plc.ReadInt16Async("65536") == -123, "Last address");
        await plc.WriteAsync("1", ulong.MaxValue);
        Check(await plc.ReadAsync<ulong>("1") == ulong.MaxValue, "UInt64");
        var n = server.RequestCount;
        await Throws<ArgumentOutOfRangeException>(() => plc.ReadInt16Async("0"), "zero");
        await Throws<ArgumentOutOfRangeException>(() => plc.ReadWordsAsync("65536", 2), "end");
        await Throws<ArgumentOutOfRangeException>(() => plc.WriteWordsAsync("1", new byte[248]), "write overflow");
        await Throws<ArgumentOutOfRangeException>(() => plc.WriteBitsAsync("1", new bool[1969]), "bit overflow");
        await Throws<ArgumentException>(() => plc.WriteBoolAsync("DI:1", true), "read-only address");
        await Throws<ArgumentException>(() => plc.WriteStringAsync("5", "长", Encoding.UTF8, 1), "string too long");
        await Throws<OverflowException>(() => plc.WriteTextAsync("1", PlcDataType.UInt16, "65536"), "numeric overflow");
        await Throws<FormatException>(() => plc.WriteTextAsync("1", PlcDataType.Bool, "yes"), "invalid boolean");
        await Throws<ArgumentOutOfRangeException>(() => plc.ReadWriteAsync("1", 1, "1", new byte[244]), "FC23 overflow");
        Check(server.RequestCount == n && plc.IsConnected, "Bad input produced no traffic");
        Check(Convert.ToHexString(server.Image.Process([0x10,0xff,0xff,0,2,4,1,2,3,4])) == "9002", "Server bounds");
        Check(Convert.ToHexString(server.Image.Process([0x17,0xff,0xff,0,2,0,0,0,1,2,0,1])) == "9702", "FC23 rejects atomically");
        Check(server.Image.Holding(0) == 65535, "No invalid writes applied");
    }
}
