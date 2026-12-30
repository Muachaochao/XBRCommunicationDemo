using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Simulation;

internal static partial class Checks
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    static int passed;
    static readonly List<object> groups = new();
    static readonly List<object> modbus = new();

    static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Interlocked.Increment(ref passed);
    }

    static async Task<T> Throws<T>(Func<Task> operation, string label) where T : Exception
    {
        try { await operation(); }
        catch (T e) { Check(true, label); return e; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {label}");
    }

    static async Task Run(string label, Func<Task> test)
    {
        int before = passed;
        await test().WaitAsync(TimeSpan.FromMinutes(2));
        groups.Add(new { name = label, assertions = passed - before });
        Console.WriteLine($"PASS {label} ({passed - before})");
    }

    static async Task Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args is ["--soak", var seconds, var target])
        {
            await SoakAsync(int.Parse(seconds), Path.GetFullPath(target));
            return;
        }
        await Run("58 captured Modbus transactions", ReplayAsync);
        await Run("TCP / UDP / RTU / ASCII", TransportsAsync);
        await Run("Independent sessions and disconnect", ConcurrentAsync);
        await Run("Timeout, cancellation and faulty peers", FaultsAsync);
        await Run("Bounds, validation and byte order", BoundsAsync);
        await Run("PLC published frame comparison", PlcChecksAsync);
        await Run("PLC bits, multi-block addressing and device errors", PlcEdgeChecksAsync);
        await Run("Catalog round trips, reconnects, read-only areas and extensions", CheckCatalogAsync);
        await Run("Mapped words and polling cancellation", CheckPollingAsync);
        await Run("Owned streams, reconnect and unresponsive serial read", CheckStreamsAsync);
        var report = new { passed = true, assertions = passed, runtime = Environment.Version.ToString(), groups, profiles, modbus, captures };
        Console.WriteLine($"XBR SDK: {passed} assertions passed");
        if (args is ["--report", var file]) await File.WriteAllTextAsync(file, JsonSerializer.Serialize(report, Json));
    }

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json");

    static async Task<byte[]> ReadMbapAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[6];
        await stream.ReadExactlyAsync(header, token);
        int count = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (count is < 2 or > 254) throw new InvalidDataException("Invalid frame length.");
        var data = new byte[count];
        await stream.ReadExactlyAsync(data, token);
        return [.. header, .. data];
    }

    private sealed record Golden(int Order, string Action, string Address, int Count, int? Encoding, string Input,
        string Expected, string[] Requests, string[] Responses);

    static async Task ReplayAsync()
    {
        var cases = JsonSerializer.Deserialize<Golden[]>(File.ReadAllText(Fixture("modbus")), Json)!;
        Check(cases.Length == 58, "Reference case count");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        int actions = 0, requests = 0;
        foreach (var set in cases.GroupBy(x => x.Order))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            await using var plc = new ModbusTcpClient("127.0.0.1", port, 1, new() { Order = (WordOrder)set.Key });
            var frames = new List<FrameTrace>();
            plc.Frame += frames.Add;
            await plc.ConnectAsync(token);
            using var peer = await listener.AcceptTcpClientAsync(token);
            peer.NoDelay = true;
            var stream = peer.GetStream();
            foreach (var row in set)
            {
                actions++;
                string context = $"case {actions}, {row.Action} {row.Address}";
                frames.Clear();
                async Task Respond()
                {
                    for (int i = 0; i < row.Requests.Length; i++)
                    {
                        var packet = await ReadMbapAsync(stream, stop.Token);
                        var actual = Convert.ToHexString(packet.AsSpan(2));
                        Check(actual == row.Requests[i], $"{context} TX {actual} vs {row.Requests[i]}");
                        byte[] response = [packet[0], packet[1], .. Convert.FromHexString(row.Responses[i])];
                        // Fragment every response before the application header is complete.
                        await stream.WriteAsync(response.AsMemory(0, 4), stop.Token);
                        await stream.WriteAsync(response.AsMemory(4), stop.Token);
                        requests++;
                    }
                }
                var reply = Respond();
                var encoding = row.Encoding switch
                {
                    0 => Encoding.ASCII, 1 => Encoding.Unicode, 2 => Encoding.BigEndianUnicode,
                    3 => Encoding.UTF8, 4 => Encoding.UTF32, 5 => Encoding.Default, 6 => Encoding.GetEncoding(936), _ => null
                };
                string actual;
                try
                {
                    if (row.Action == "FC23")
                    {
                        var read = await plc.ReadWriteAsync(row.Address, row.Count, row.Address, PlcValues.ParseHex(row.Input), token);
                        actual = BitConverter.ToString(read).Replace('-', ' ');
                    }
                    else
                    {
                        var operation = row.Action.Split(' ');
                        var type = Enum.Parse<PlcDataType>(operation[1]);
                        if (operation[0] == "Read") actual = await plc.ReadTextAsync(row.Address, type, row.Count, encoding, cancellationToken: token);
                        else
                        {
                            await plc.WriteTextAsync(row.Address, type, row.Input, row.Count, encoding, cancellationToken: token);
                            actual = "OK";
                        }
                    }
                }
                catch (FormatException) when (row.Expected == "Rejected") { actual = "Rejected"; }
                catch { if (reply.IsFaulted) await reply; throw; }
                await reply;
                Check(actual == row.Expected, $"{context} expected '{row.Expected}', got '{actual}'");
                Check(frames.Where(f => f.Direction == FrameDirection.Sent).Select(f => f.Hex[4..]).SequenceEqual(row.Requests), context + " TX log");
                Check(frames.Where(f => f.Direction == FrameDirection.Received).Select(f => f.Hex[4..]).SequenceEqual(row.Responses), context + " RX log");
                if (row.Expected == "Rejected") Check(peer.Available == 0 && frames.Count == 0, "No I/O after rejection");
                modbus.Add(new { row.Action, row.Address, order = ((WordOrder)row.Order).ToString(), actual,
                    tx = frames.Where(f => f.Direction == FrameDirection.Sent).Select(f => f.Hex).ToArray(),
                    rx = frames.Where(f => f.Direction == FrameDirection.Received).Select(f => f.Hex).ToArray() });
            }
            await plc.DisconnectAsync();
        }
        Check(requests == 58 && actions == 58, "Golden counts");
        Console.WriteLine($"Golden vectors: {actions} operations, {requests} requests, {requests} responses.");
    }
}
