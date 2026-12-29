using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Xbr.Communication;

var durationSeconds = args.Length > 0 && int.TryParse(args[0], out var seconds) ? seconds : 10;
var connectionCount = args.Length > 1 && int.TryParse(args[1], out var connections) ? connections : 10;
var tagCount = args.Length > 2 && int.TryParse(args[2], out var tags) ? tags : 20;
var interval = args.Length > 3 && int.TryParse(args[3], out var delay) ? delay : 500;
if (durationSeconds <= 0 || connectionCount <= 0 || tagCount <= 0 || interval < 50)
    throw new ArgumentException("Usage: MonitoringSoak [seconds] [connections] [tags] [interval>=50] [json path]");

var path = Path.GetFullPath(args.Length > 4 ? args[4] : "docs/baseline/monitoring-soak.json");
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
using var process = Process.GetCurrentProcess();
var startedAt = DateTimeOffset.Now;
var timer = Stopwatch.StartNew();
var fixtures = Enumerable.Range(0, connectionCount).Select(_ => new Fixture("table", capture: false)).ToArray();
// Preallocate bounded samples. Keep numbers only, never retain millions of diagnostic frames in a soak.
var latency = new long[100001];
var samples = new List<object>();
var failures = new ConcurrentQueue<string>();
long errors = 0;
double min = double.MaxValue, max = 0;
var sync = new object();
var rounds = new int[connectionCount];
var tagsPerConnection = Enumerable.Range(0, tagCount)
    .Select(index => new TagDefinition($"tag{index}", (100 + index % 100).ToString(), "ushort")).ToArray();
var hardware = new
{
    processor = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null)?.ToString()?.Trim() ?? Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
    logicalProcessors = Environment.ProcessorCount,
    os = Environment.OSVersion.VersionString,
    runtime = Environment.Version.ToString(),
    library = PlcDrivers.LibraryVersion,
    log = "counters only"
};
object Snapshot()
{
    process.Refresh();
    return new
    {
        seconds = Math.Round(timer.Elapsed.TotalSeconds, 2),
        totalRequests = fixtures.Sum(f => f.RequestCount),
        failures = Interlocked.Read(ref errors),
        privateMemoryMb = Math.Round(process.PrivateMemorySize64 / 1048576d, 2),
        workingSetMb = Math.Round(process.WorkingSet64 / 1048576d, 2),
        lastGcHeapMb = Math.Round(GC.GetGCMemoryInfo().HeapSizeBytes / 1048576d, 2),
        handles = process.HandleCount,
        threads = process.Threads.Count,
        cpuMs = Math.Round(process.TotalProcessorTime.TotalMilliseconds)
    };
}
void Fail(string error)
{
    if (Interlocked.Increment(ref errors) <= 50) failures.Enqueue(error);
}

samples.Add(Snapshot());
try
{
    var workers = Task.WhenAll(fixtures.Select((fixture, index) => RunConnection(fixture, index)));
    while (await Task.WhenAny(workers, Task.Delay(TimeSpan.FromMinutes(1))) != workers)
    {
        var point = Snapshot();
        samples.Add(point);
        await File.WriteAllTextAsync(path + ".progress", JsonSerializer.Serialize(new { startedAt, hardware, point }));
        if ((samples.Count - 1) % 30 == 0) Console.WriteLine(JsonSerializer.Serialize(point));
    }
    await workers;
}
finally
{
    foreach (var fixture in fixtures) await fixture.DisposeAsync();
}

var totalRounds = rounds.Sum();
var totalRequests = fixtures.Sum(f => f.RequestCount);
samples.Add(Snapshot());
var result = new
{
    passed = errors == 0 && rounds.All(value => value > 0) && totalRequests == (long)totalRounds * tagCount,
    startedAt,
    endedAt = DateTimeOffset.Now,
    durationSeconds,
    connectionCount,
    tagCount,
    intervalMs = interval,
    rounds,
    totalRounds,
    totalRequests,
    failureCount = errors,
    failures = failures.ToArray(),
    latencyMs = new { min, p50 = Percentile(0.50), p95 = Percentile(0.95), max, precision = 0.01 },
    hardware,
    process = Snapshot(),
    samples
};
await File.WriteAllTextAsync(path, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
if (File.Exists(path + ".progress")) File.Delete(path + ".progress");
Console.WriteLine($"Monitoring soak: {connectionCount} connections x {tagCount} tags, {totalRounds} rounds, {totalRequests} requests, failures={errors}, passed={result.passed}");
return result.passed ? 0 : 1;

async Task RunConnection(Fixture fixture, int index)
{
    var service = new ModbusService();
    var stopwatch = new Stopwatch();
    try
    {
        await service.ConnectAsync(new() { Port = fixture.Port, ReceiveTimeout = 1000 });
        var deadline = timer.Elapsed + TimeSpan.FromSeconds(durationSeconds);
        while (timer.Elapsed < deadline)
        {
            stopwatch.Restart();
            var rows = await service.ReadTableAsync(tagsPerConnection);
            stopwatch.Stop();
            var ms = stopwatch.Elapsed.TotalMilliseconds;
            lock (sync)
            {
                min = Math.Min(min, ms);
                max = Math.Max(max, ms);
                latency[Math.Min((int)Math.Round(ms * 100), latency.Length - 1)]++;
            }
            rounds[index]++;
            if (rows.Count != tagCount) Fail($"connection {index}: row count {rows.Count}");
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (!row.Success || row.Value != (i % 2 == 0 ? "4386" : "13124"))
                    Fail($"connection {index} {row.Tag.Name}: {row.Value} {row.Error}");
            }
            var remaining = interval - (int)stopwatch.ElapsedMilliseconds;
            if (remaining > 0) await Task.Delay(remaining);
        }
    }
    catch (Exception ex) { Fail($"connection {index}: {ex.Message}"); }
    finally { await service.DisconnectAsync(); }
}

double Percentile(double percentile)
{
    long seen = 0;
    var target = (long)Math.Ceiling(percentile * totalRounds);
    for (var i = 0; i < latency.Length; i++)
        if ((seen += latency[i]) >= target) return i / 100d;
    return max;
}
