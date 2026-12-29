using System.Net;
using System.Text.Json;
using Xbr.Communication;

var reports = new List<object>();
var failures = 0;
async Task Check(string name, Func<Task> action)
{
    try
    {
        await action();
        reports.Add(new { name, passed = true });
    }
    catch (Exception error)
    {
        failures++;
        reports.Add(new { name, passed = false });
        Console.WriteLine($"FAIL {name} - {error.GetBaseException().Message}");
    }
}
void Expect(string actual, string expected)
{
    if (!actual.Contains(expected, StringComparison.OrdinalIgnoreCase))
        throw new Exception($"Expected '{expected}', actual '{actual[..Math.Min(actual.Length, 160)]}'");
}

foreach (var protocol in Enum.GetValues<RobotProtocol>())
{
    var robot = new RobotService();
    var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
    robot.Simulator.Message += requests.Enqueue;
    var secret = Guid.NewGuid().ToString("N");
    try
    {
        await robot.Simulator.StartAsync(protocol, 0, "workcell", secret);
        var port = robot.Simulator.Port;
        if (protocol == RobotProtocol.AbbWeb)
        {
            await Check("ABB rejects unauthenticated GET", async () =>
            {
                using var http = new HttpClient();
                using var response = await http.GetAsync($"http://127.0.0.1:{port}/rw/panel/ctrlstate");
                if (response.StatusCode != HttpStatusCode.Unauthorized) throw new Exception("Expected 401");
            });
        }
        await Check($"{protocol} loopback", () => robot.ConnectAsync(protocol, "127.0.0.1", port, "workcell", secret, 2000, 2000));
        if (protocol == RobotProtocol.AbbWeb)
        {
            foreach (var req in RobotService.AbbRequests.Where(row => row.Address.Length > 0))
            {
                await Check("ABB " + req.Address, async () =>
                {
                    var result = await robot.ReadAsync(req.Address);
                    if (string.IsNullOrWhiteSpace(result)) throw new Exception("Empty response");
                    var expected = req.Address switch
                    {
                        "ctrlstate" => "motoron",
                        "opmode" => "MANR",
                        "speedratio" => "100",
                        "mechunits" => "ROB_1",
                        "robtarget" => "515",
                        _ => ""
                    };
                    Expect(result, expected);
                    Console.WriteLine($"ABB {req.Address} → {result.Length} characters");
                });
            }
            Console.WriteLine(string.Join(", ", requests));
        }
        else if (protocol is RobotProtocol.Efort or RobotProtocol.EfortPrevious or RobotProtocol.Hyundai)
        {
            foreach (var item in RobotService.Requests(protocol))
            {
                await Check($"{protocol} {item.Address}", async () =>
                {
                    var result = await robot.ReadAsync(item.Address);
                    var coords = robot.Coordinates ?? throw new Exception("Missing pose");
                    if (coords.Pose.Length != 6 || coords.Pose[0] != (protocol == RobotProtocol.Hyundai ? 431.5 : 452.5))
                        throw new Exception("Incorrect coordinates");
                    if (protocol != RobotProtocol.Hyundai && (coords.Joints.Length != 7 || coords.Joints[0] != 12.5))
                        throw new Exception("Incorrect joint data");
                    Expect(result, item.Address switch
                    {
                        "CART" => "452.5",
                        "AXIS" => "12.5",
                        "IO" => "55",
                        "STATE" => "45",
                        "POSE" or "PACKET" => "431.5",
                        _ => "XBR_LINE"
                    });
                });
            }
            await Check($"{protocol} query only", async () =>
            {
                try { await robot.WriteAsync("R1", "10"); }
                catch (InvalidOperationException) { return; }
                throw new Exception("Unexpected write");
            });
        }
        else if (protocol is RobotProtocol.Yrc1000 or RobotProtocol.YrcUdp or RobotProtocol.YamahaRcx)
        {
            foreach (var request in RobotService.Requests(protocol))
                await Check($"{protocol} {request.Name}", async () =>
                {
                    var response = await robot.ReadAsync(request.Address, protocol == RobotProtocol.Yrc1000 ? "0" : "1");
                    if (string.IsNullOrWhiteSpace(response)) throw new Exception("Empty response");
                    var expected = request.Address switch
                    {
                        "RALARM" => "No alarm",
                        "WHERE" => "60.5",
                        "RPOSC" => "515",
                        "RJSEQ" => "XBR_SAMPLE",
                        "RSTATS" => "true",
                        "SYSTEM" => "YRC1000",
                        "R" => "12.5",
                        "S" => "XBR",
                        _ => ""
                    };
                    Expect(response, expected);
                });
            if (protocol == RobotProtocol.YrcUdp)
            {
                foreach (var (key, value) in new[] { ("B123", "250"), ("I123", "-345"), ("D123", "123456"), ("R123", "14.25"), ("S123", "XBR-TEST") })
                    await Check("安川 UDP 写入回读 " + key, async () =>
                    {
                        await robot.WriteAsync(key, value);
                        if (await robot.ReadAsync(key) != value) throw new Exception("YRC readback mismatch");
                    });
                await Check("安川 UDP 变量隔离", async () => Expect(await robot.ReadAsync("I124"), "42"));
                await Check("安川 UDP 无效地址", async () =>
                {
                    try { await robot.WriteAsync("A-1", "10"); }
                    catch (FormatException) { return; }
                    throw new Exception("Invalid tag accepted");
                });
            }
        }
        else
        {
            foreach (var req in RobotService.KukaRequests.Where(row => row.Address.Length > 0))
                await Check($"{protocol} {req.Address}", async () => Expect(await robot.ReadAsync(req.Address), robot.Simulator.GetVariable(req.Address)));
            await Check($"{protocol} write R1", async () =>
            {
                await robot.WriteAsync("R1", "246");
                Expect(robot.Simulator.GetVariable("R1"), "246");
                Expect(await robot.ReadAsync("R1"), "246");
                robot.Simulator.SetVariable("R1", "42");
                Expect(await robot.ReadAsync("R1"), "42");
            });
        }
        await Check($"{protocol} credentials absent from logs", () =>
        {
            if (requests.Any(message => message.Contains(secret))) throw new Exception("Credential leak");
            return Task.CompletedTask;
        });
    }
    finally
    {
        await robot.DisconnectAsync();
        await robot.Simulator.StopAsync();
    }
}
Directory.CreateDirectory("docs/baseline");
await File.WriteAllTextAsync("docs/baseline/robots.json", JsonSerializer.Serialize(
    new { passed = failures == 0, total = reports.Count, failures, reports }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Robot integration: {reports.Count - failures}/{reports.Count}");
return failures == 0 ? 0 : 1;
