using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Simulation;

internal static partial class Checks
{
    static async Task SoakAsync(int seconds, string path)
    {
        if (seconds is < 2 or > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const int links = 10, tags = 20, interval = 500;
        var started = DateTimeOffset.UtcNow;
        string sdkHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PlcClient).Assembly.Location)));
        var servers = new List<ModbusSimulator>();
        var clients = new List<ModbusTcpClient>();
        var points = Enumerable.Range(0, tags).Select(i => new PlcPoint("D" + i, (100 + i).ToString())).ToArray();
        long[] rounds = new long[links];
        long[] histogram = new long[100001]; // 0.01 ms bins up to 1000 ms
        var samples = new List<object>();
        long[] maxTicks = new long[links];
        long[] overruns = new long[links];
        var memory = new List<(double MiB, int Handles)>();
        List<string> errors = new();
        var timer = new Stopwatch();
        using var end = new CancellationTokenSource();
        long Requests() => servers.Sum(s => s.RequestCount);
        async Task Worker(int index)
        {
            try
            {
                using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(interval));
                while (!end.IsCancellationRequested && timer.Elapsed.TotalSeconds < seconds)
                {
                    var scan = await clients[index].ReadScanAsync(points);
                    for (int i = 0; i < tags; i++)
                        if (scan.Readings[i].Value != (index * 100 + i + 1).ToString())
                            throw new IOException($"Unexpected value at link {index}, tag {i}: {scan.Readings[i]}");
                    Interlocked.Increment(ref rounds[index]);
                    maxTicks[index] = Math.Max(maxTicks[index], scan.Duration.Ticks);
                    if (scan.Duration.TotalMilliseconds > interval) overruns[index]++;
                    Interlocked.Increment(ref histogram[(int)Math.Min(histogram.Length - 1, Math.Ceiling(scan.Duration.TotalMilliseconds * 100))]);
                    if (!await tick.WaitForNextTickAsync(end.Token)) break;
                }
            }
            catch (OperationCanceledException) when (end.IsCancellationRequested) { }
            catch (Exception e)
            {
                lock (errors) errors.Add(e.Message);
                await end.CancelAsync();
            }
        }
        void Snapshot()
        {
            using var process = Process.GetCurrentProcess();
            var sample = new { seconds = Math.Round(timer.Elapsed.TotalSeconds, 2), rounds = rounds.ToArray(),
                requests = Requests(), privateMiB = Math.Round(process.PrivateMemorySize64 / 1048576d, 2),
                cpuSeconds = Math.Round(process.TotalProcessorTime.TotalSeconds, 2), handles = process.HandleCount,
                threads = process.Threads.Count, heapMiB = Math.Round(GC.GetTotalMemory(false) / 1048576d, 2) };
            samples.Add(sample);
            memory.Add((sample.privateMiB, sample.handles));
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { started, seconds, links, tags, interval, sdkHash, sample }, Json));
            File.Move(temp, path + ".progress", true);
        }
        try
        {
            for (int i = 0; i < links; i++)
            {
                var server = await ModbusSimulator.StartTcpAsync();
                servers.Add(server);
                server.Image.SetHolding(100, Enumerable.Range(0, tags).Select(n => (ushort)(100 * i + n + 1)).ToArray());
                var client = new ModbusTcpClient("127.0.0.1", server.Port, options: new() { RequestTimeout = TimeSpan.FromSeconds(1) });
                clients.Add(client);
                await client.ConnectAsync();
            }
            timer.Start();
            var workers = Task.WhenAll(Enumerable.Range(0, links).Select(Worker));
            Snapshot();
            while (!workers.IsCompleted)
            {
                if (await Task.WhenAny(workers, Task.Delay(60000)) == workers) break;
                if (!workers.IsCompleted) Snapshot();
            }
            await workers;
            timer.Stop();
            Snapshot();
        }
        finally
        {
            foreach (var client in clients) await client.DisposeAsync();
            foreach (var server in servers) await server.DisposeAsync();
        }
        foreach (var server in servers)
        {
            using var probe = new TcpListener(IPAddress.Loopback, server.Port);
            probe.Start();
        }
        double Percentile(double p)
        {
            long total = (long)Math.Ceiling(rounds.Sum() * p);
            for (int i = 0; i < histogram.Length; i++) if ((total -= histogram[i]) <= 0) return i / 100d;
            return 1000;
        }
        // Compare median windows after initial JIT warm-up. Keep the raw samples for trend review.
        int window = Math.Min(30, memory.Count / 4);
        double Median(IEnumerable<double> seq) => seq.Order().ElementAt(window / 2);
        double? deltaMiB = window < 3 ? null : Math.Round(Median(memory.TakeLast(window).Select(x => x.MiB))
            - Median(memory.Skip(window).Take(window).Select(x => x.MiB)), 2);
        double? deltaHandles = window < 3 ? null : Median(memory.TakeLast(window).Select(x => (double)x.Handles))
            - Median(memory.Skip(window).Take(window).Select(x => (double)x.Handles));
        bool stable = deltaMiB is null or <= 64 && deltaHandles is null or <= 64;
        bool ok = errors.Count == 0 && stable && clients.All(c => !c.IsConnected) &&
            timer.Elapsed.TotalSeconds >= seconds && rounds.Min() >= seconds * 1.8
            && servers.Select((s, i) => s.RequestCount == rounds[i] * tags && s.ClientCount == 0).All(match => match);
        var output = new { passed = ok, started, ended = DateTimeOffset.UtcNow, sdkHash, runtime = Environment.Version.ToString(),
            logicalProcessors = Environment.ProcessorCount, seconds, links, tags, interval, rounds, totalRequests = Requests(),
            errors, closed = clients.All(c => !c.IsConnected), reboundPorts = servers.Count,
            elapsed = timer.Elapsed.TotalSeconds, resources = new { window, deltaMiB, deltaHandles, stable },
            scanMs = new { p50 = Percentile(.5), p95 = Percentile(.95), p99 = Percentile(.99),
                max = TimeSpan.FromTicks(maxTicks.Max()).TotalMilliseconds, overruns = overruns.Sum(), binWidth = 0.01, cap = 1000 }, samples };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(output, Json));
        Console.WriteLine($"Soak: {rounds.Sum()} complete scans, {Requests()} requests, errors {errors.Count}, P95 {Percentile(.95)} ms, released {servers.Count} ports.");
        Check(ok, "Soak did not meet the request, time, error or release thresholds.");
    }
}
