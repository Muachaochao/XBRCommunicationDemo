using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using HslCommunication.Enthernet.Redis;
using Xbr.Communication;

const string host = "127.0.0.1";
var server = new RedisLoopback();
var target = new RedisLoopback();
var source = new RedisLink();
var other = new RedisLink();
var subscriber = new RedisSubscription();
var checks = new List<string>();
var messages = new ConcurrentQueue<RedisNotice>();
var original = new List<string>();
var actual = new List<string>();
int first = LoopbackPort.Select();
int second = 0;
void Test(bool ok, string label)
{
    if (!ok) throw new Exception("Redis " + label);
    checks.Add(label);
}
async Task Wait(Func<bool> until, string label)
{
    var elapsed = Stopwatch.StartNew();
    while (!until() && elapsed.ElapsedMilliseconds < 4000) await Task.Delay(10);
    Test(until(), label);
}
async Task Reject(Func<Task> action, string label, string text = "")
{
    try { await action(); }
    catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or HslOperationException or
                                    SocketException or TimeoutException or FormatException or InvalidDataException or OperationCanceledException)
    {
        if (!ex.Message.Contains(text, StringComparison.Ordinal)) throw new Exception("Redis " + label + " " + ex.Message);
        Test(true, label);
        return;
    }
    throw new Exception("Redis accepted " + label);
}
async Task<RedisReply> Cmd(params string[] a) => (await source.RunAsync(a)).Reply;
async Task Eq(string expected, string text)
{
    var response = await Cmd(RedisLink.Command(text));
    Test(response.Display == expected, text + (response.Display == expected ? "" : " got " + response.Display));
}

try
{
    server.Start(first);
    second = LoopbackPort.Select();
    target.Start(second);
    var options = new RedisOptions(host, first);
    await Reject(() => source.OpenAsync(options with { Port = -1 }), "bad port");
    await Reject(() => source.OpenAsync(options with { Database = -1 }), "bad DB");
    await Reject(() => source.OpenAsync(options with { ReceiveTimeout = 0 }), "bad timeout");
    await Reject(() => source.RunAsync("PING"), "closed");
    using (var busy = new TcpListener(IPAddress.Loopback, 0))
    {
        busy.Start();
        var peer = new RedisLoopback();
        await Reject(() => Task.Run(() => peer.Start(((IPEndPoint)busy.LocalEndpoint).Port)), "port in use");
        Test(peer.Port == 0, "failed listener rolled back");
    }

    using (var old = new RedisClient(host, first, ""))
    {
        Test(old.ConnectServer().IsSuccess, "HSL link");
        Test(old.WriteKey("A", "123").IsSuccess && old.ReadKey("A").Content == "123", "HSL SET GET");
        Test(old.ExistsKey("A").Content == 1 && old.ReadKeyLength("A").Content == 3, "HSL EXISTS STRLEN");
        Test(old.IncrementKey("A").Content == 124 && old.DecrementKey("A").Content == 123, "HSL INCR DECR");
        Test(old.PersistKey("A").Content == 0, "HSL persist");
        Test(old.ListLeftPush("B", "1").IsSuccess && old.ListTrim("B", 0, 2).IsSuccess &&
            old.GetListLength("B").Content == 1, "HSL list");
        Test(old.Publish("A", "123").IsSuccess, "HSL publish");
        Test(old.ReadCustomer("GET A").Content == "$3\r\n123\r\n", "HSL raw command");
        old.ConnectClose();
        original.AddRange(server.Frames.Select(x => x.Request));
    }
    Test(original.Count == 12, "12 original frames");
    await Wait(() => server.Connections == 0, "HSL close");
    await server.StopAsync();
    server.Start(first);
    await source.OpenAsync(options);
    await Reject(() => source.OpenAsync(options), "double open");
    await Eq("OK", "SET A 123");
    await Eq("123", "GET A");
    await Eq("1", "EXISTS A");
    await Eq("3", "STRLEN A");
    await Eq("124", "INCR A");
    await Eq("123", "DECR A");
    await Eq("0", "PERSIST A");
    await Eq("1", "LPUSH B 1");
    await Eq("OK", "LTRIM B 0 2");
    await Eq("1", "LLEN B");
    await Eq("0", "PUBLISH A 123");
    Test((await source.RunAsync("GET", "A")).Raw == "$3\r\n123\r\n", "raw response");
    actual.AddRange(server.Frames.Select(x => x.Request));
    Test(original.SequenceEqual(actual), "byte comparison");
    Test((await Cmd("GET", "unknown")).IsNil, "nil");
    await Eq("OK", "SET blank \"\"");
    var empty = await Cmd("GET", "blank");
    Test(!empty.IsNil && empty.Text == "", "blank bulk string");
    await Eq("OK", "SET '工位 2' '温度 23'");
    await Eq("温度 23", "GET \"工位 2\"");
    await Eq("9", "STRLEN '工位 2'");
    await Eq("OK", "SET escaped \"a\\\"b\\n二\"");
    await Eq("a\"b\n二", "GET escaped");
    await Reject(() => Cmd("HGET", "A", "f"), "wrong type", "WRONGTYPE");
    await Reject(() => Cmd("INCR", "escaped"), "not an integer");
    await Reject(() => Cmd(RedisLink.Command("GET 'missing")), "unclosed quote");
    await Reject(() => Cmd("AUTH", "not-saved"), "credentials not allowed as a command");
    await Reject(() => Cmd("FLUSHDB"), "no console clear");
    await Reject(() => Cmd("SET", "A", new string('X', 65537)), "argument limit");
    await Eq("PONG", "PING");
    await Eq("OK", "SET max 9223372036854775807");
    await Reject(() => Cmd("INCR", "max"), "overflow");
    await Eq("9223372036854775807", "GET max");
    await Eq("0", "EXPIRE missing 1");
    await Eq("-2", "TTL missing");
    await Eq("1", "EXPIRE A 60");
    Test((await Cmd("TTL", "A")).Integer is > 55 and <= 60, "positive ttl");
    await Eq("1", "PERSIST A");
    await Eq("-1", "TTL A");
    await Eq("OK", "SET old value PX 100");
    await Task.Delay(200);
    await Eq("-2", "TTL old");
    await Eq("OK", "RENAME max numeric");
    await Eq("0", "EXISTS max");
    await Eq("0", "RENAMENX numeric A");
    await Eq("1", "DEL numeric");

    await Eq("OK", "SELECT 2");
    await Eq("0", "DBSIZE");
    await Eq("OK", "SET A two");
    await Reject(() => source.SelectAsync(20), "outside DB training range");
    Test(source.Database == 2, "selection kept after invalid DB");
    await Eq("two", "GET A");
    await source.SelectAsync(0);
    await Eq("123", "GET A");
    await other.OpenAsync(options with { Database = 2, ShortConnection = true });
    Test((await other.RunAsync("GET", "A")).Reply.Text == "two", "short connection DB");
    Test((await other.RunAsync("GET", "A")).Reply.Text == "two", "short connection DB twice");
    await other.CloseAsync();
    await Wait(() => server.Connections == 1, "short release");

    await Eq("OK", "SET line:name '装配线 1'");
    await Eq("2", "HSET line:plc state run count 3");
    await Eq("4", "HINCRBY line:plc count 1");
    await Eq("run", "HGET line:plc state");
    await Eq("0", "HSETNX line:plc count 22");
    await Eq("2", "HSET line:plc extra a more b");
    await Eq("2", "HDEL line:plc extra more");
    await Eq("2", "HLEN line:plc");
    await Eq("3", "RPUSH line:list a b a");
    await Eq("4", "LINSERT line:list AFTER a c");
    await Eq("OK", "LSET line:list 2 d");
    await Eq("1", "LREM line:list -1 a");
    await Eq("a\nc\nd", "LRANGE line:list 0 -1");
    await Eq("d", "LINDEX line:list -1");
    await Eq("a", "LPOP line:list");
    await Eq("d", "RPOP line:list");
    await Eq("3", "LPUSH line:list b a");
    await Reject(() => Cmd("LSET", "line:list", "5", "bad"), "index out of range");
    await Eq("a\nb\nc", "LRANGE line:list 0 -1");
    await Eq("3", "SADD line:alarms A B A C");
    await Eq("1", "SREM line:alarms B");
    await Eq("0", "SISMEMBER line:alarms B");
    await Eq("2", "SCARD line:alarms");
    await Eq("3", "ZADD line:cost 21.5 A 8 B -3.5 C");
    await Eq("1", "ZREM line:cost C");
    await Eq("21.5", "ZSCORE line:cost A");
    await Eq("B\n8\nA\n21.5", "ZRANGE line:cost 0 -1 WITHSCORES");
    await Eq("1", "ZRANK line:cost A");
    await Eq("0", "ZREVRANK line:cost A");
    await Reject(() => Cmd("ZADD", "line:cost", "12", "C", "bad", "D"), "atomic malformed ZADD");
    await Eq("2", "ZCARD line:cost");

    var list = await source.KeysAsync("line:*");
    Test(list.Keys.Length == 5 && !list.More, "five key types");
    Test((await source.KeysAsync("line:[pn]*")).Keys.Length == 2, "MATCH pattern");
    Test((await source.KeysAsync("line:*", 2)).More, "limited catalog");
    Test((await source.ValueAsync("line:name")).Length == 11, "UTF-8 length");
    Test((await source.ValueAsync("line:plc")).Items.Any(i => i.Name == "count" && i.Value == "4"), "hash rows");
    Test((await source.ValueAsync("line:list", 2)).More, "truncated list");
    Test((await source.ValueAsync("line:alarms")).Items.Select(x => x.Name).SequenceEqual(["A", "C"]), "set");
    Test((await source.ValueAsync("line:cost", descending: true)).Items[0].Name == "A", "sorted descending");
    Test((await source.ValueAsync("missing")).Type == "none", "deleted key");
    for (int i = 0; i < 140; i++) await Cmd("SET", $"page:{i:000}", "v");
    Test((await source.KeysAsync("page:*")).Keys.Length == 140, "multiple SCAN pages");
    Test((await source.KeysAsync("page:139")).Keys.Single() == "page:139", "empty page with nonzero cursor");
    string[] many = Enumerable.Range(0, 140).Select(i => i.ToString()).ToArray();
    await Cmd(["RPUSH", "pageList", .. many]);
    Test((await source.ValueAsync("pageList")).Items.Select(x => x.Value).SequenceEqual(many), "paged list order");
    await Cmd(["SADD", "pageSet", .. many]);
    Test((await source.ValueAsync("pageSet")).Items.Length == 140, "paged set");
    Test(server.Frames.Length == 256, "bounded trace");

    await other.OpenAsync(options with { Port = second, Database = 1 });
    await other.RunAsync("SET", "line:list", "conflicting type");
    await other.RunAsync("SET", "keep", "untouched");
    await Eq("1", "EXPIRE line:plc 120");
    var copied = await RedisCopy.TransferAsync(source, other, "line:*");
    Test(copied.Copied == 5 && copied.Errors.Length == 0, "five types copied");
    foreach (var key in list.Keys)
    {
        var a = await source.ValueAsync(key);
        var b = await other.ValueAsync(key);
        Test(a.Type == b.Type && a.Items.SequenceEqual(b.Items), "copy " + key);
    }
    Test((await other.RunAsync("TTL", "line:plc")).Reply.Integer is > 100 and <= 120, "expiry copied");
    Test((await other.RunAsync("GET", "keep")).Reply.Text == "untouched", "unmatched still present");
    await Eq("1", "HDEL line:plc state");
    Test((await RedisCopy.TransferAsync(source, other, "line:plc")).Copied == 1 &&
        (await other.RunAsync("HLEN", "line:plc")).Reply.Integer == 1, "replacement drops old fields");
    await Reject(() => RedisCopy.TransferAsync(source, source), "same target");
    await Reject(() => RedisCopy.TransferAsync(source, other, "*", new CancellationToken(true)), "cancel copy");
    Test(!(await other.KeysAsync("__xbr_copy_*")).Keys.Any(), "no staging keys");
    await Reject(() => other.ClearConfirmedAsync(options), "stale clear confirmation");
    await other.ClearConfirmedAsync(other.Options!);
    Test((await other.RunAsync("DBSIZE")).Reply.Integer == 0 && (await Cmd("DBSIZE")).Integer > 0, "only confirmed target cleared");
    await other.CloseAsync();

    subscriber.Message += messages.Enqueue;
    await subscriber.OpenAsync(options);
    await subscriber.ChangeAsync("A", true);
    await subscriber.ChangeAsync("产线 2", true);
    Test(server.Subscriptions == 2, "two channels");
    await Eq("1", "PUBLISH A '已启动'");
    await Eq("1", "PUBLISH '产线 2' '停机 状态'");
    await Wait(() => messages.Count == 2, "messages arrived");
    Test(messages.Last().Topic == "产线 2" && messages.Last().Message == "停机 状态", "Chinese pub/sub");
    await subscriber.ChangeAsync("A", false);
    await Eq("0", "PUBLISH A 0");
    await subscriber.CloseAsync();
    await Wait(() => server.Connections == 1 && server.Subscriptions == 0, "subscriber left");
    if (args.Contains("--lifetime"))
    {
        await Task.Delay(12000);
        Test(server.Connections == 1 && server.Subscriptions == 0, "no reconnect after 12 seconds");
    }
    await source.SelectAsync(3);
    await Reject(() => source.SelectAsync(20), "invalid switch before reconnect");
    Test(source.Database == 3 && source.Options?.Database == 3, "failed selection keeps active DB");
    var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    subscriber.ConnectionLost += reason => lost.TrySetResult(reason);
    await subscriber.OpenAsync(options);
    await subscriber.ChangeAsync("A", true);
    await server.StopAsync();
    Test((await lost.Task.WaitAsync(TimeSpan.FromSeconds(3))).Length > 0 && !subscriber.IsConnected, "publisher peer gone");
    await subscriber.CloseAsync();
    server.Start(first);
    // A socket closed by the peer can fail once before HSL reconnects. Retry only in
    // this fixture, with an idempotent write, and check every write actually received.
    try { await source.RunAsync("SET", "reconnect", "3"); }
    catch (HslOperationException) { }
    await Eq("OK", "SET reconnect 3");
    var writes = server.Frames.Where(x => x.Command == "SET").ToArray();
    Test(writes.Length > 0 && writes.All(x => x.Db == 3), "no write in default DB after peer restart");
    await Eq("3", "GET reconnect");
    await source.CloseAsync();
    await source.OpenAsync(options);
    await Eq("0", "DBSIZE");
    await source.CloseAsync();
    await Reject(() => other.OpenAsync(options, "private-fixture"), "local AUTH unavailable");
    Test(!other.IsConnected && server.Frames.Where(x => x.Command == "AUTH").All(x =>
        x.Key.Length + x.Request.Length + x.Response.Length == 0), "redacted AUTH");
    using var manual = new TcpClient();
    await manual.ConnectAsync(host, first);
    var pipe = manual.GetStream();
    var input = Encoding.UTF8.GetBytes("*1\r\n$4\r\nPING\r\n*2\r\n$4\r\nECHO\r\n$3\r\n值\r\n");
    foreach (byte b in input.Take(7)) await pipe.WriteAsync(new byte[] { b });
    await pipe.WriteAsync(input.AsMemory(7));
    var output = Encoding.UTF8.GetBytes("+PONG\r\n$3\r\n值\r\n");
    var wire = new byte[output.Length];
    using var timeout = new CancellationTokenSource(2500);
    await pipe.ReadExactlyAsync(wire, timeout.Token);
    Test(wire.SequenceEqual(output), "fragmented and pipelined requests");
}
finally
{
    await subscriber.CloseAsync();
    await other.CloseAsync();
    await source.CloseAsync();
    await target.StopAsync();
    await server.StopAsync();
}
foreach (int port in new[] { first, second })
{
    using var check = new TcpListener(IPAddress.Loopback, port);
    check.Start();
    Test(check.LocalEndpoint != null, "TCP rebind");
}
if (args.Contains("--baseline"))
    File.WriteAllText("docs/baseline/redis.json", JsonSerializer.Serialize(new
    {
        passed = true, localOnly = true, lifetime = args.Contains("--lifetime"), total = checks.Count, checks,
        original, actual
    }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Redis · {checks.Count} passed · {original.Count} HSL frames · 5 types · DB and pub/sub isolation.");
