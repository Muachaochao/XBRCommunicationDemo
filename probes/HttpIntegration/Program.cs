using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using Newtonsoft.Json.Linq;
using Xbr.Communication;

int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    passed++;
}
void Invalid(Action run, string message)
{
    try { run(); throw new Exception("Unexpected acceptance: " + message); }
    catch (Exception ex) when (ex is ArgumentException or XmlException or InvalidDataException or HttpListenerException or InvalidOperationException)
    { Check(true, message); }
}
int Port()
{
    using var temp = new TcpListener(IPAddress.Loopback, 0);
    temp.Start();
    return ((IPEndPoint)temp.LocalEndpoint).Port;
}
int port = Port();
using WebDeviceServer server = new();
var target = new WebEndpoint("127.0.0.1", port, Timeout: 3500);
using WebClientSession client = new(target);
var sample = WebRequestData.Default;
string[] methods = ["GET", "POST", "PUT", "DELETE", "OPTIONS", "HEAD", "TRACE"];
Check(WebRequestData.Methods.SequenceEqual(methods), "Methods in display order");
Check(sample.Method == "GET" && sample.Path == "A" && sample.Kind == WebBody.Raw, "Original editor defaults");
var get = sample with { Path = "GetHslCommunication", Body = "{\"id\":41}" };
var post = sample with { Method = "POST", Path = "/GetTest", Body = "{\"id\":34}" };
Check(WebClientSession.RequestUri(target, get).PathAndQuery == "/GetHslCommunication?id=41", "GET raw");
Check(WebClientSession.RequestUri(target, get with { Path = "Get?id=3" }).PathAndQuery == "/Get?id=3", "Explicit URL has priority");
Check(WebClientSession.RequestUri(target, get with { Body = "{\"a\":[1,2],\"b\":\"x & y\"}" }).PathAndQuery ==
    "/GetHslCommunication?a=1;2&b=x%20%26%20y", "GET arrays and escaping");
foreach (string path in new[] { "http://127.0.0.1:1/", "http://localhost/", "//example.invalid/", "a\nb", "a#b", "a\\b" })
    Invalid(() => WebClientSession.RequestUri(target, sample with { Path = path }), path);
var safe = WebPrivacy.Clean(post with
{
    Headers = [new("Authorization", "hidden"), new("X-API-Key", "hidden"), new("Cookie", "hidden"), new("X-Sample", "ok")],
    Fields = [new("client_secret", "hidden"), new("position", "1")],
    Path = "Test?a=1&token=hidden",
    Body = "{\"list\":[{\"password\":\"hidden\", \"id\":2}]}"
});
Check(safe.Headers is [{ Key: "X-Sample" }] && safe.Fields is [{ Key: "position" }] && safe.Path == "Test?a=1"
    && !safe.Body.Contains("hidden") && safe.Body.Contains("id"), "Sensitive fields omitted");
Invalid(() => server.SetRoutes([new("missing", "GET", "text/plain", "")]), "Missing slash");
Invalid(() => server.SetRoutes([new("/A", "GET", "text/plain", ""), new("/A", "POST", "text/plain", "")]), "Duplicate path");
server.SetRoutes([new("/GetA","GET","application/json","{\"tag\":\"联调\",\"value\":125}"),
    new("/Submit", "POST", "text/plain", "accepted"), new("/Status", "GET", "application/xml", "<root><ok /></root>")]);
server.Start(port, true);
Check(server.Running && server.Port == port, "Web listening");
using (var conflict = new WebDeviceServer()) Invalid(() => conflict.Start(port, false), "Port busy");
var registry = await client.ReadRegistryAsync();
Check(registry.Length == 11 && registry.Any(r => r.Topic == "GetHslCommunication" && r.Method == "GET"), "Read RPC registry");
Check((await client.ExecuteAsync(get)).Text == "42", "GET RPC");
Check((await client.ExecuteAsync(post)).Text == "35", "POST RPC");
Check((await client.ExecuteAsync(post with { Method = "PUT", Path = "/PutHslCommunication" })).Text == "35", "PUT RPC");
Check((await client.ExecuteAsync(post with { Path = "/ReadDatabaseAsync", Body = "{\"abc\":\"106\"}" })).Text == "106", "Async RPC");
var actual = server.Snapshot()!;
Check(actual.Registry.Single(r => r.Topic == "GetHslCommunication").Count == 1 && actual.Count == 4, "Server RPC counters");
Check(actual.Calls[0].Response == "106" && actual.Calls[0].Method == "POST" && actual.Calls[0].Elapsed.EndsWith("ms"), "Server call detail");
Check(server.Snapshot(actual.Version) == null, "Skip unchanged journal");
var reply = await client.ExecuteAsync(sample with
{
    Path = "/GetA",
    Headers = [new("X-A","one"),new("X-A","two"),
    new("X-Off","n/a", Enabled:false),new("Origin","http://127.0.0.1")]
}, new(2, "", "temporary"));
Check(reply.Success && reply.Status == 200 && reply.Text.Contains("联调") && reply.Render(1).Contains("125"), "GET JSON " + reply.Text);
Check(reply.Render(3).StartsWith("7B 22 74 61 67") && reply.Milliseconds > 0, "Hex and time");
Check(reply.Headers.Contains("Access-Control-Allow-Origin", StringComparison.OrdinalIgnoreCase), "CORS " + reply.Headers);
var logged = server.Snapshot()!.Calls[0].Headers;
Check(logged.Contains("X-A: two") && !logged.Contains("X-Off") && !logged.Contains("temporary") && !logged.Contains("Authorization"), logged);
Check((await client.ExecuteAsync(sample with { Path = "/Status" })).Render(2).Contains("<ok"), "XML");
Invalid(() => (reply with { Text = "<!DOCTYPE root><root/>" }).Render(2), "DTD");
Check((await client.ExecuteAsync(post with { Path = "/GetA" })).Text == "GET/POST Wrong", "Wrong method");
Check((await client.ExecuteAsync(sample)).Text == "Undefined Apis", "Default unknown path");
var custom = post with { Path = "/Submit", Body = "测量值", Headers = [new("Content-Type", "text/plain")] };
Check((await client.ExecuteAsync(custom)).Text == "accepted", "POST route");
Check(server.Snapshot()!.Calls[0] is { Body: "测量值" } call && call.Headers.Contains("text/plain"), "Body and Content-Type");
var encoded = custom with { Kind = WebBody.UrlEncoded, Headers = [], Fields = [new("v", "A B"), new("n", "a&b")] };
await client.ExecuteAsync(encoded);
Check(server.Snapshot()!.Calls[0].Body == "v=A+B&n=a%26b", "URL form");
var multipart = await client.ExecuteAsync(encoded with { Kind = WebBody.Multipart });
Check(multipart.Success && server.Snapshot()!.Calls[0].Headers.Contains("multipart/form-data"), "Multipart");
await client.ExecuteAsync(custom with { Kind = WebBody.None });
Check(server.Snapshot()!.Calls[0] is { Body: "" } empty && empty.Headers.Contains("text/plain"), "No body retains media type");
await client.ExecuteAsync(custom with { Kind = WebBody.Binary }, file: new("example", Encoding.ASCII.GetBytes("BYTES")));
Check(server.Snapshot()!.Calls[0].Body == "BYTES", "Binary");
foreach (var key in new[] { "Host", "Content-Length", "Bad Name", "Connection", "Transfer-Encoding" })
    Invalid(() => client.ExecuteAsync(get with { Headers = [new(key, "x")] }).GetAwaiter().GetResult(), key);
Invalid(() => client.ExecuteAsync(get with { Headers = [new("X-Tag", "a\nb")] }).GetAwaiter().GetResult(), "Header newline");
Invalid(() => client.ExecuteAsync(custom with { Kind = WebBody.Binary }).GetAwaiter().GetResult(), "Missing file");
using (WebClientSession latin = new(target with { Latin1 = true }))
{
    var bytes = await latin.ExecuteAsync(sample with { Path = "/GetA" });
    Check(bytes.Text == Encoding.Latin1.GetString(bytes.Bytes), "ISO");
}

server.AddDevice("PLC1");
server.AddDevice("PLC2");
Invalid(() => server.AddDevice("PLC1"), "Duplicate tag bank");
Invalid(() => server.AddDevice("A/B"), "Invalid device name");
var list = await client.ReadRegistryAsync();
Check(list.Length == registry.Length + 8, "Two virtual PLCs " + string.Join(",", list.Select(x => x.Topic)));
async Task WriteValue(string name, int value)
{
    var request = post with { Path = $"/{name}/WriteInt16", Body = $"{{\"address\":10,\"value\":{value}}}" };
    var data = await client.ExecuteAsync(request);
    Check(JObject.Parse(data.Text).Value<bool>("IsSuccess"), name + " write " + data.Text);
}
async Task<int> ReadValue(string name)
{
    var reply = await client.ExecuteAsync(sample with { Path = $"/{name}/ReadInt16?address=10" });
    Check(JObject.Parse(reply.Text).Value<bool>("IsSuccess"), name + " read " + reply.Text);
    return JObject.Parse(reply.Text).Value<int>("Content");
}
await WriteValue("PLC1", 704);
await WriteValue("PLC2", -66);
Check(await ReadValue("PLC1") == 704 && await ReadValue("PLC2") == -66, "Isolated PLC memory");
var flag = post with { Path = "/PLC2/WriteBool", Body = "{\"address\":3,\"value\":true}" };
Check(JObject.Parse((await client.ExecuteAsync(flag)).Text).Value<bool>("IsSuccess"), "Coil write");
Check(JObject.Parse((await client.ExecuteAsync(sample with { Path = "/PLC2/ReadBool?address=3" })).Text).Value<bool>("Content"), "Coil read");
server.RemoveDevice("PLC1");
Check((await client.ReadRegistryAsync()).All(v => !v.Topic.StartsWith("PLC1/")) && await ReadValue("PLC2") == -66, "Remove one device");
var tasks = Enumerable.Range(0, 16).Select(i => client.ExecuteAsync(get with { Path = $"/GetHslCommunication?id={i}" }));
var values = await Task.WhenAll(tasks);
Check(values.Select(x => int.Parse(x.Text)).SequenceEqual(Enumerable.Range(1, 16)), "Concurrent requests");
Check(server.Snapshot()!.Registry.Single(r => r.Topic == "GetHslCommunication").Count == 17, "Live counts");
using (var timeout = new WebClientSession(target with { Timeout = 80 }))
{
    try { await timeout.ExecuteAsync(post with { Path = "/WriteDatabaseAsync", Body = "{}" }); throw new Exception("No timeout"); }
    catch (TimeoutException) { Check(true, "Timeout"); }
}
using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(130)))
{
    try { await client.ExecuteAsync(post with { Path = "/WriteDatabaseAsync", Body = "{}" }, token: cancel.Token); throw new Exception("Did not cancel"); }
    catch (OperationCanceledException) { Check(true, "Cancellation"); }
}
Check((await client.ExecuteAsync(get)).Text == "42", "Session remained usable after cancellation");
var prior = server.Count;
server.Clear();
Check(server.Snapshot()!.Calls.Length == 0 && prior == server.Count, "Clear does not reset counters");
server.Dispose();
server.Start(port, false);
Check(server.Snapshot()!.Devices.Length == 0 && server.Count == 0, "Restart");
await Task.Delay(600);
Check(server.Count == 0, "Late callback after shutdown");
var noCors = await client.ExecuteAsync(sample with { Path = "/GetA", Headers = [new("Origin", "http://127.0.0.1")] });
Check(noCors.Status == 200 && !noCors.Headers.Contains("Access-Control-Allow-Origin"), "CORS off");
server.Dispose();
using var check = new TcpListener(IPAddress.Loopback, port);
check.Start();
check.Stop();
Console.WriteLine($"HTTP integration: {passed} checks, {registry.Length} RPC examples, 2 virtual PLCs, custom routes, CORS, headers, cancellation, released.");
