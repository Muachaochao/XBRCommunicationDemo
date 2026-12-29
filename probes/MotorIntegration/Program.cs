using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xbr.Communication;

var index = PlcDrivers.Find("FormOrientalMotorCip");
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
    catch (SocketException ex) when (label == "port conflict" && ex.SocketErrorCode == SocketError.AddressAlreadyInUse) { total++; return; }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or HslOperationException or FormatException)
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
static int Available()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}
var defaults = driver.Defaults();
Test(driver.IsMotor && driver.Port == 44818 && driver.Address == "input[48]" && defaults.ConnectTimeout == 5000, "Defaults");
var options = defaults with { Motor = MrcSettings.Parse("0x00000001", "40", "2"), ReceiveTimeout = 1200 };
Test(!JsonSerializer.Serialize(options with { Motor = options.Motor! with { UseHardware = true } }).Contains("UseHardware"), "Never persist an external connection opt-in");
var plc = new IndustrialPlcService();
var other = new IndustrialPlcService();
int port = Available(), channel = 0;
try
{
    await plc.StartServerAsync(index, port, options);
    await plc.WriteAsync("input[48]", "Int32", "12345678", true);
    await plc.ConnectAsync(index, "127.0.0.1", port, options);
    channel = plc.MotorData.Port;
    Test(channel > 0 && plc.MotorData.Input.Length == 172, "Connected " + plc.Negotiated);
    Test(await plc.ReadAsync("input[48]", "Int32", 1) == "12345678", "Initial value");
    await plc.WriteAsync("output[8]", "Int16", "-712");
    Test(await plc.ReadAsync("output[8]", "Int16", 1) == "-712", "Read cached output");
    await Wait(async () => await plc.ReadAsync("output[8]", "Int16", 1, true) == "-712", "UDP output");
    Test(plc.MotorData.Count > 1 && plc.MotorData.Output.Length == 172, "Cyclic output");
    var wire = plc.Simulator.Traffic.Frames();
    Test(wire.Any(frame => frame.IsReceive && frame.Length == 196) && wire.Any(frame => !frame.IsReceive && frame.Length == 192), "UDP visible on server");
    Console.WriteLine("TCP and UDP running " + plc.Negotiated);
    Test((await plc.ReadAsync("input[48]", "Hex", 4)) == "4E61BC00", "Little endian int32");
    await Reject(() => plc.WriteAsync("input[48]", "Int16", "100"), "read-only input");
    await Reject(() => plc.ReadAsync("input[171]", "Int16", 1), "last word");
    foreach (string address in new[] { "bad", "input[-1]", "output[171]x", "output[2147483647]", "input[172]", "input[" })
    {
        await Reject(() => plc.ReadAsync(address, "Byte", 1), address);
    }
    await Reject(() => plc.WriteAsync("output[171]", "Int16", "99"), "past output");
    await plc.WriteAsync("Output[171]", "Byte", "254");
    Test(await plc.ReadAsync("OUTPUT[171]", "Byte", 1) == "254", "Last byte");
    await Wait(async () => await plc.ReadAsync("output[171]", "Byte", 1, true) == "254", "Last byte on controller");
    await plc.WriteAsync("INPUT[171]", "Byte", "45", true);
    await Wait(async () => await plc.ReadAsync("input[171]", "Byte", 1) == "45", "Last input");
    await plc.WriteAsync("input[12]", "Int16", "314", true);
    await Wait(async () => await plc.ReadAsync("input[12]", "Int16", 1) == "314", "Point table ready");
    var row = (await plc.ReadTableAsync([new("input", "input[12]", "short")])).Single();
    Test(row.Error.Length == 0 && row.Value == "314", "Point table");
    await plc.WriteTagAsync(new("out", "output[10]", "short"), "741");
    await Wait(async () => await plc.ReadAsync("output[10]", "Int16", 1, true) == "741", "Write tag");
    Test((await plc.ReadBatchAsync("output[8]", 4, "Int16")).Contains("741"), "Batch");
    Test((await plc.ReadAsync("input[0]", "Hex", 172)).Length == 344, "Whole input");
    await plc.WriteAsync("output[0]", "Hex", "12 34 56 78");
    Test(await plc.ReadAsync("output", "Hex", 4) == "12345678", "Output image");
    await plc.WriteAsync("output[4]", "Int16", "[10, -20]");
    Test(await plc.ReadAsync("output[6]", "Int16", 1) == "-20", "Write array");
    var stale = plc.MotorData;
    stale.Input[171] = 0;
    Test(plc.MotorData.Input[171] == 45, "Snapshot isolation");
    await Reject(() => other.StartServerAsync(index, Available(), options with { LoopbackOnly = false }), "loopback only");
    await Reject(() => other.StartServerAsync(index, port, options), "port conflict");
    int second = Available();
    await other.StartServerAsync(index, second, options);
    await other.WriteAsync("input[12]", "Int16", "-113", true);
    await other.ConnectAsync(index, "localhost", second, options);
    Test(other.MotorData.Port != channel && await other.ReadAsync("input[12]", "Int16", 1) == "-113", "Second instance");
    Test(await plc.ReadAsync("input[12]", "Int16", 1) == "314", "Independent");
    var before = plc.MotorData.Count;
    await Task.Delay(400);
    Test(plc.MotorData.Count >= before + 4 && plc.MotorData.Error == "", "Received cycles");
    await other.StopServerAsync();
    await Task.Delay(options.ReceiveTimeout + 180);
    await Reject(() => other.ReadAsync("input[12]", "Int16", 1), "stale read");
    await Reject(() => other.WriteAsync("output[12]", "Int16", "1"), "stale write");
    Test(await plc.ReadAsync("input[12]", "Int16", 1) == "314", "Other peer stopped");
    await other.DisconnectAsync();
    await other.ConnectAsync(index, "127.0.0.1", port, options with { Motor = options.Motor! with { UseHardware = true } });
    Test(other.MotorData.Port != channel && other.MotorData.Input[171] == 45, "Two peers, loopback always simulated");
    await other.DisconnectAsync();
    for (int i = 0; i < 4; i++)
    {
        await other.ConnectAsync(index, "127.0.0.1", port, options);
        var local = other.MotorData.Port;
        await other.DisconnectAsync();
        using var rebound = new UdpClient(new IPEndPoint(IPAddress.Loopback, local));
        Test(other.MotorData.Count == 0 && other.MotorData.Port == 0, "Close " + i);
    }
    foreach (var invalid in new[] { new MrcSettings(RPITime: 0), new MrcSettings(RPITime: 60001), new MrcSettings(ActualTimeout: 0), new MrcSettings(ActualTimeout: 129) })
        await Reject(() => other.ConnectAsync(index, "127.0.0.1", port, options with { Motor = invalid }), "Invalid connection settings");
    await plc.DisconnectAsync();
    await plc.StopServerAsync();
    await plc.StartServerAsync(index, port, options with { RemoteWrite = false });
    await plc.WriteAsync("output[2]", "Int16", "333", true);
    await plc.ConnectAsync(index, "127.0.0.1", port, options);
    await plc.WriteAsync("output[2]", "Int16", "444");
    await Task.Delay(150);
    Test(await plc.ReadAsync("output[2]", "Int16", 1, true) == "333", "Read-only server");
    Test(await plc.ReadAsync("output[2]", "Int16", 1) == "444", "Cached only");

}
finally
{
    await other.DisconnectAsync(); await other.StopServerAsync();
    await plc.DisconnectAsync(); await plc.StopServerAsync();
}
using (var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, channel))) Test(channel > 0, "UDP release");
using (var tcp = new TcpListener(IPAddress.Loopback, port)) { tcp.Start(); Test(true, "TCP release"); }
if (args.Contains("--baseline")) File.WriteAllText("docs/baseline/motor.json", JsonSerializer.Serialize(new { total, protocol = "MRC01/MRCU loopback TCP plus cyclic UDP", sizes = new { input = 172, output = 172, request = 192, response = 196 }, testedRpi = 40, hardware = false }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"MRC01/MRCU · {total} checks passed.");
