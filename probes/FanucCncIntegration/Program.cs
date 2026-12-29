using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Xml.Linq;
using Xbr.Communication;

if (!FanucCncService.Available)
{
    Console.WriteLine("SKIP: local 13.0.4 HslCommunicationDemo.exe with CNC server is not installed.");
    return 2;
}

var xml = FanucCncService.Defaults();
var count = xml.Elements("Node").Count();
using var portSelector = new TcpListener(IPAddress.Loopback, 0);
portSelector.Start();
var port = ((IPEndPoint)portSelector.LocalEndpoint).Port;
portSelector.Stop();
var service = new FanucCncService();
try
{
    await service.StartAsync(port, XElement.Parse(xml.ToString()));
    var checks = await service.SelfTestAsync();
    var passed = checks.Count(row => row.Success);
    foreach (var row in checks)
        Console.WriteLine($"{(row.Success ? "PASS" : "FAIL")} {row.Method} · {row.Node} · {row.Message}");
    await service.ConnectAsync("127.0.0.1", port, 2000, 3000);
    var program = await service.ReadAsync(5);
    Console.WriteLine($"Program = {program}");
    var data = await service.ReadAsync(0);
    if (program != "6002" || data.Length < 10) throw new Exception("FANUC sample mismatch");
    var invalid = new XElement(xml);
    invalid.Element("Node")!.SetAttributeValue("condition", "invalid(");
    try { await service.ApplyAsync(invalid); throw new Exception("Invalid node table accepted"); }
    catch (FormatException) { }
    if (await service.ReadAsync(5) != program) throw new Exception("Invalid table replaced a working configuration");
    await service.ApplyAsync(xml);
    Directory.CreateDirectory("docs/baseline");
    await File.WriteAllTextAsync("docs/baseline/fanuc-cnc.json", JsonSerializer.Serialize(
        new { nodeCount = count, passed, total = checks.Count, program, checks }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"FANUC 0i service: {count} nodes · {passed}/{checks.Count} self-test checks");
    return passed == checks.Count && count == 45 ? 0 : 1;
}
finally { await service.DisconnectAsync(); await service.StopAsync(); }
