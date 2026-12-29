using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Xbr.Communication;

var results = new List<object>();
var errors = 0;
async Task Check(string name, Func<Task> action)
{
    try
    {
        await action();
        results.Add(new { name, passed = true });
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        Console.WriteLine("FAIL " + name + " · " + ex.GetBaseException().Message);
        errors++;
        results.Add(new { name, passed = false });
    }
}
async Task Until(Func<bool> ready)
{
    var end = Environment.TickCount64 + 3000;
    while (Environment.TickCount64 < end && !ready()) await Task.Delay(20);
    if (!ready()) throw new TimeoutException("Message or connection did not arrive");
}

foreach (var form in new[] { "FormMqttClient", "FormMqttSyncClient", "FormWebsocketClient", "FormWebsocketQANet" })
{
    var def = MessagingDefinition.ForPage(form)!;
    var messaging = new MessagingService(def);
    var packets = new ConcurrentQueue<PacketRecord>();
    messaging.Packet += packets.Enqueue;
    var port = LoopbackPort.Select();
    var options = new MessagingOptions("127.0.0.1", port, "XBR-test", 2500, 3000, "/monitor");
    try
    {
        await Check(def.Title + " 启动服务并连接", async () =>
        {
            await messaging.StartAsync(port);
            await messaging.ConnectAsync(options);
            await Until(() => messaging.Count > 0);
            if ((await messaging.SessionsAsync()).Length == 0) throw new Exception("Session list empty");
        });
        if (def.Protocol == MessagingProtocol.Mqtt)
        {
            await Check("订阅与发布", async () =>
            {
                await messaging.SubscribeAsync("factory/value");
                await Task.Delay(100);
                await messaging.SendAsync("factory/value", Encoding.UTF8.GetBytes("温度 42"));
                await Until(() => packets.Any(packet => packet.Direction == "订阅收到" && packet.Text == "温度 42"));
            });
            await Check("订阅列表", async () =>
            {
                if (!(await messaging.SessionsAsync()).Any(p => p.Topics.Contains("factory/value"))) throw new Exception("Subscription missing");
            });
            await Check("保留消息", async () =>
            {
                await messaging.BroadcastAsync("factory/info", "retained"u8.ToArray(), true, false);
                await messaging.SubscribeAsync("factory/info");
                await Until(() => packets.Any(p => p.Text == "retained"));
            });
            await Check("取消订阅", async () =>
            {
                await messaging.SubscribeAsync("factory/value", true);
                await Task.Delay(150);
                if ((await messaging.SessionsAsync()).Any(p => p.Topics.Contains("factory/value"))) throw new Exception("Subscription still active");
            });
            await Check("拒绝通配符发布", async () =>
            {
                try { await messaging.SendAsync("factory/#", [1]); }
                catch (ArgumentException) { return; }
                throw new Exception("Invalid publish topic");
            });
        }
        else if (def.Protocol == MessagingProtocol.MqttSync)
            await Check("同步主题 A 返回 B", async () =>
            {
                await messaging.SendAsync("A", "ok"u8.ToArray());
                await Until(() => packets.Any(p => p.Topic == "B" && p.Text.Contains("测试数据")));
            });
        else
        {
            await Check(def.Title + " 文本收发", async () =>
            {
                await messaging.SendAsync("/", Encoding.UTF8.GetBytes("本机测试 0123"));
                await Until(() => packets.Any(p => p.Direction != "服务端收到" && p.Text == "本机测试 0123"));
            });
            if (def.Protocol == MessagingProtocol.WebSocket)
            {
                await Check("WebSocket 二进制帧", async () =>
                {
                    await messaging.SendAsync("/", [0, 1, 127, 128, 255], binary: true);
                    await Until(() => packets.Any(p => p.Direction == "客户端收到" && p.Hex == "00017F80FF"));
                });
                await Check("WebSocket 广播", async () =>
                {
                    await messaging.BroadcastAsync("/", [1, 2, 3], false, true);
                    await Until(() => packets.Any(p => p.Direction == "客户端收到" && p.Hex == "010203"));
                });
            }
        }
    }
    finally
    {
        await messaging.DisconnectAsync();
        await messaging.StopAsync();
    }
}
await File.WriteAllTextAsync("docs/baseline/messaging.json", JsonSerializer.Serialize(
    new { total = results.Count, failures = errors, checks = results }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Messaging: {results.Count - errors}/{results.Count}");
return errors == 0 ? 0 : 1;
