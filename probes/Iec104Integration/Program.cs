using System.Text.Json;
using Xbr.Communication;

var checks = new List<object>();
var failures = 0;
var iec = new Iec104Service();
var port = LoopbackPort.Select();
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

static async Task Reject(Func<Task> action)
{
    try { await action(); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or OverflowException or FormatException) { return; }
    throw new Exception("Unsupported input was accepted");
}

async Task Until(Func<bool> ready)
{
    var end = DateTime.UtcNow.AddSeconds(4);
    while (!ready() && DateTime.UtcNow < end)
    {
        if (iec.Status.Error.Length != 0) throw new Exception(iec.Status.Error);
        await Task.Delay(10);
    }
    Assert(ready(), "Event timed out: " + iec.Status);
}
async Task Start(int count, byte station = 1)
{
    await iec.StartAsync(port, station, count);
    await iec.ConnectAsync("127.0.0.1", port, station);
}
async Task Close() { await iec.DisconnectAsync(); await iec.StopAsync(); }

try
{
    await Verify("Invalid start and connect, no socket opened", async () =>
    {
        await Reject(() => iec.StartAsync(0, 1, 0));
        await Reject(() => iec.ConnectAsync("", 0, 1));
        await Reject(() => iec.InterrogateAsync());
    });
    string[] inputs = ["1", "2", "100", "-355", "23.5", "4095"];
    await Verify("Seed a 100 point per type station, complete general interrogation", async () =>
    {
        await iec.StartAsync(port, 1, 100);
        for (int i = 0; i < inputs.Length; i++) await iec.SetPointAsync(i, 7, inputs[i]);
        await iec.ConnectAsync("127.0.0.1", port, 1);
        await iec.InterrogateAsync();
        await Until(() => iec.Status.Completed == 1);
        Assert(iec.Status.Points == 600 && iec.Status.Peers == 1, "Not all points reported");
        Assert(iec.Frames().First().Type == 100 && iec.Frames().Last().Type == 100, "Interrogation markers");
    });
    for (int i = 0; i < inputs.Length; i++)
    {
        await Verify("IEC 104 type " + new[] { 1, 3, 9, 11, 13, 7 }[i] + " including IOA 99", () =>
        {
            var values = iec.Points(i);
            Assert(values.Length == 100 && values[99].Address == 99, "Missing last IOA");
            Same(inputs[i], values[7].Value);
            Same(inputs[i], iec.ServerPoints(i)[7].Value);
            Same("0x00", values[7].Quality);
            return Task.CompletedTask;
        });
    }
    await Verify("Server value change triggers spontaneous ASDU", async () =>
    {
        await iec.SetPointAsync(4, 7, "34.25");
        await Until(() => iec.Points(4).Any(p => p.Address == 7 && p.Value == "34.25" && p.Cause.StartsWith("3 ")));
    });
    foreach (var (type, kind, input) in new (byte, int, string)[] { (45, 0, "0"), (46, 1, "1"), (48, 2, "-110"), (49, 3, "103"), (50, 4, "112.5"), (51, 5, "1877") })
    {
        await Verify("Send " + type + " and read back simulated state", async () =>
        {
            await iec.SendControlAsync(type, 6, 7, input);
            await Until(() => iec.ServerPoints(kind)[7].Value == input);
            await Until(() => iec.Points(kind)[7].Value == input);
        });
    }
    await Verify("Unsent invalid states, IOAs and values", async () =>
    {
        await Reject(() => iec.SetPointAsync(4, 100, "1"));
        await Reject(() => iec.SetPointAsync(0, 12, "3"));
        await Reject(() => iec.SendControlAsync(50, 6, 1, "NaN"));
        await Reject(() => iec.SendControlAsync(45, 0, 7, "0"));
        await Reject(() => iec.SendUAsync(0));
        await Reject(() => iec.SendIAsync("01 02"));
    });
    await Verify("U test frame, timed and threshold interrogations", async () =>
    {
        await iec.SendUAsync(0x43);
        foreach (var mode in new[] { 1, 2 })
        {
            var last = iec.Status.Completed;
            await iec.InterrogateAsync(mode);
            await Until(() => iec.Status.Completed > last);
        }
    });
    await Verify("Clear records without dropping points", () =>
    {
        iec.ClearFrames();
        Assert(iec.Frames().Length == 0 && iec.Status.Points == 600, "Clear damaged state");
        return Task.CompletedTask;
    });
    await Verify("Reuse port, alternate station and fresh client cache", async () =>
    {
        await Close();
        Assert(iec.Status.Peers == 0, "Stale peer after disconnect");
        await Start(4, 7);
        Assert(iec.Status.Received == 0, "Retained ASDU log for new client");
        await iec.InterrogateAsync();
        await Until(() => iec.Status.Completed == 1);
        Assert(iec.Points().Length == 24 && iec.Points().All(p => p.Station == 7), "Wrong station ID");
    });
}
finally { await Close(); }
Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/iec104.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"IEC104: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
