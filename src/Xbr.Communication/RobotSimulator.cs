using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Xbr.Communication;

// A local test double for the original example's variable reads, variable writes and RWS state queries.
// It never binds to a LAN interface, moves machinery, or records authorization headers.
public sealed partial class RobotSimulator
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, Task> peers = new();
    private TcpListener? listener;
    private CancellationTokenSource? lifetime;
    private Task? accept;
    private int nextId;
    private string basicHeader = "";
    public int Port { get; private set; }
    public int ActiveClients => peers.Count;
    public event Action<string>? Message;
    private static readonly Lazy<Dictionary<string, string>> samples = new(() =>
    {
        using var input = typeof(RobotSimulator).Assembly.GetManifestResourceStream("Xbr.AbbSamples")
            ?? throw new InvalidDataException("缺少 ABB 示例数据。");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(input)!;
    });

    public RobotSimulator() => Reset();
    public void Reset()
    {
        variables.Clear();
        yrcVariables.Clear();
        variables["$MODE_OP"] = "#T1";
        variables["$OV_PRO"] = "60";
        variables["$OV_JOG"] = "25";
        variables["$AXIS_ACT"] = "{A1 0.0,A2 -90.0,A3 90.0,A4 0.0,A5 45.0,A6 0.0}";
        variables["$POS_ACT"] = "{X 515.0,Y 0.0,Z 712.0,A 90.0,B 0.0,C 0.0}";
        variables["$ACT_TOOL"] = "1";
        variables["$OUT[1]"] = "FALSE";
        variables["R1"] = "10";
    }
    public string GetVariable(string name) => variables.TryGetValue(name, out var value) ? value : "";
    public void SetVariable(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || value.Length > 4000 || variables.Count >= 2048 && !variables.ContainsKey(name))
            throw new ArgumentException("请检查变量名、长度和数量。");
        variables[name] = value;
    }

    public Task StartAsync(RobotProtocol protocol, int port, string user = "", string password = "") =>
        gate.LockAsync(() =>
        {
            if (listener != null || datagrams != null || Hyundai != null) throw new InvalidOperationException("本机模拟服务已启动。");
            if (port is < 0 or > 65535) throw new ArgumentException("服务端口无效。");
            if (protocol == RobotProtocol.AbbWeb && (user.Length == 0 || password.Length == 0))
                throw new ArgumentException("ABB 示例需要本机测试账号和口令。");
            if (protocol == RobotProtocol.Hyundai)
            {
                StartHyundai(port);
                return Task.CompletedTask;
            }
            if (protocol == RobotProtocol.YrcUdp)
            {
                StartYrcUdp(port);
                return Task.CompletedTask;
            }
            var endpoint = new TcpListener(IPAddress.Loopback, port);
            try { endpoint.Start(16); }
            catch { endpoint.Dispose(); throw; }
            basicHeader = protocol == RobotProtocol.AbbWeb ?
                "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password)) : "";
            listener = endpoint;
            Port = ((IPEndPoint)endpoint.LocalEndpoint).Port;
            lifetime = new();
            accept = AcceptAsync(endpoint, protocol, lifetime.Token);
            Message?.Invoke($"本机服务已启动 · 127.0.0.1:{Port}");
            return Task.CompletedTask;
        });

    public Task StopAsync() => gate.LockAsync(async () =>
    {
        if (Hyundai != null)
        {
            sampleSource?.Dispose();
            sampleSource = null;
            Hyundai.Dispose();
            Hyundai = null;
            Port = 0;
            Message?.Invoke("现代机器人 UDP 接收已停止");
            return;
        }
        if (listener == null && datagrams == null) return;
        lifetime!.Cancel();
        listener?.Stop();
        datagrams?.Dispose();
        try
        {
            if (accept != null) await accept;
            await Task.WhenAll(peers.Values.ToArray());
        }
        finally
        {
            lifetime.Dispose();
            lifetime = null;
            accept = null;
            listener = null;
            datagrams = null;
            Port = 0;
            basicHeader = "";
            Message?.Invoke("本机服务已停止");
        }
    });

    private async Task AcceptAsync(TcpListener endpoint, RobotProtocol protocol, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await endpoint.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (peers.Count >= 16) { client.Dispose(); continue; }
                var id = Interlocked.Increment(ref nextId);
                var task = HandleAsync(client, protocol, token);
                peers[id] = task;
                _ = task.ContinueWith(completed => peers.TryRemove(id, out var removed), TaskScheduler.Default);
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task HandleAsync(TcpClient client, RobotProtocol protocol, CancellationToken token)
    {
        using (client)
            try
            {
                using var stream = client.GetStream();
                client.NoDelay = true;
                if (protocol == RobotProtocol.AbbWeb)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await HttpRequestAsync(stream, timeout.Token).ConfigureAwait(false);
                    return;
                }
                while (!token.IsCancellationRequested)
                {
                    if (protocol is RobotProtocol.Efort or RobotProtocol.EfortPrevious)
                        await EfortRequestAsync(stream, protocol == RobotProtocol.EfortPrevious, token).ConfigureAwait(false);
                    else if (protocol is RobotProtocol.Yrc1000 or RobotProtocol.YamahaRcx)
                        await ControllerRequestAsync(stream, protocol, token).ConfigureAwait(false);
                    else if (protocol == RobotProtocol.KukaProxy) await ProxyRequestAsync(stream, token).ConfigureAwait(false);
                    else if (!await TextRequestAsync(stream, token).ConfigureAwait(false)) break;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or EndOfStreamException or IOException or SocketException or ObjectDisposedException) { }
            catch (Exception ex) { Message?.Invoke("本机请求失败 · " + ex.Message); }
    }

    private async Task ProxyRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        if (length is < 3 or > 8192) throw new InvalidDataException("变量请求长度无效。");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        int keyLength = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(1));
        if (keyLength + 3 > length || body[0] > 1) throw new InvalidDataException("变量请求格式无效。");
        var key = Encoding.ASCII.GetString(body, 3, keyLength);
        var writing = body[0] == 1;
        if (writing)
        {
            if (keyLength + 5 > length) throw new InvalidDataException("缺少变量值。");
            int count = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(3 + keyLength));
            if (count + keyLength + 5 != length) throw new InvalidDataException("变量值长度无效。");
            SetVariable(key, Encoding.ASCII.GetString(body, 5 + keyLength, count));
        }
        var success = variables.TryGetValue(key, out var value);
        byte[] bytes = Encoding.ASCII.GetBytes(value ?? "");
        var reply = new byte[10 + bytes.Length];
        header.AsSpan(0, 2).CopyTo(reply);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), (ushort)(reply.Length - 4));
        reply[4] = body[0];
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(5), (ushort)bytes.Length);
        bytes.CopyTo(reply, 7);
        reply[^2] = (byte)(success ? 1 : 0);
        reply[^1] = reply[^2];
        await stream.WriteAsync(reply, token);
        Message?.Invoke($"{(writing ? "写" : "读")} · {key}");
    }

    private async Task<bool> TextRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var data = new byte[8192];
        var length = await stream.ReadAsync(data, token);
        if (length == 0) return false;
        // The demo's KUKA TCP client uses a quiet interval instead of a line terminator.
        while (length < data.Length)
        {
            await Task.Delay(15, token);
            if (!stream.DataAvailable) break;
            var count = await stream.ReadAsync(data.AsMemory(length), token);
            if (count == 0) break;
            length += count;
        }
        var request = Encoding.ASCII.GetString(data, 0, length).TrimEnd('\r', '\n');
        if (request.Length < 3) return false;
        var key = request[2..];
        var write = request.StartsWith("01", StringComparison.Ordinal);
        if (write)
        {
            var split = key.IndexOf('=');
            if (split < 1) return false;
            SetVariable(key[..split], key[(split + 1)..]);
            key = key[..split];
        }
        else if (!request.StartsWith("00", StringComparison.Ordinal)) return false;
        var value = variables.TryGetValue(key, out var item) ? item : "UNKNOWN";
        await stream.WriteAsync(Encoding.ASCII.GetBytes((write ? "OK" : value) + "\r\n"), token);
        Message?.Invoke($"{(write ? "写" : "读")} · {key}");
        return true;
    }

    private async Task HttpRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var data = new byte[16384];
        int length = 0;
        while (length < data.Length)
        {
            var count = await stream.ReadAsync(data.AsMemory(length), token);
            if (count <= 0) return;
            length += count;
            if (data.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var lines = Encoding.ASCII.GetString(data, 0, length).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || first[0] != "GET") return;
        var authorization = lines.FirstOrDefault(line => line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
        if (authorization == null || authorization[14..].Trim() != basicHeader)
        {
            await stream.WriteAsync("HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"XBR simulation\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
            return;
        }
        var path = first[1].Split('?')[0].TrimEnd('/');
        Message?.Invoke("GET " + path);
        if (path == "/rw/iosystem/devices/BK5250") path = "/rw/iosystem/devices/D652_10";
        if (path.StartsWith("/rw/elog/", StringComparison.Ordinal)) path = "/rw/elog/0";
        var found = samples.Value.TryGetValue(path, out var xml);
        var body = Encoding.UTF8.GetBytes(xml ?? "");
        var status = found ? "200 OK" : "404 Not Found";
        var header = $"HTTP/1.1 {status}\r\nContent-Type: application/xhtml+xml; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
        await stream.WriteAsync(body, token);
    }
}
