using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using HslCommunication;
using HslCommunication.Enthernet;
using HslCommunication.ModBus;
using HslCommunication.Reflection;
using Newtonsoft.Json.Linq;

namespace Xbr.Communication;

public sealed record WebRoute(string Path, string Method, string ContentType, string Body)
{
    public string Display => $"{Method}   {Path}";
    public void Validate()
    {
        if (!Path.StartsWith('/') || Path.Length > 256 || Path.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            Path.Contains('#') || Method is not ("GET" or "POST"))
            throw new ArgumentException("请填写以 / 开头的接口路径和 GET 或 POST 方法。");
        if (Body.Length > 262144 || !MediaTypeHeaderValue.TryParse(ContentType, out _) || ContentType.Any(char.IsControl))
            throw new ArgumentException("请检查应答类型，响应体最多 262144 字。");
    }
}

public sealed record WebRpc(string Topic, string Method, string Description, string Signature, string Example,
    long Count, double Seconds)
{
    public string Total => $"{1000 * Seconds:F2} ms";
    public string Average => Count > 0 ? $"{1000 * Seconds / Count:F2} ms" : "—";
    public string Display => $"{Method}   /{Topic}";
    public static WebRpc FromJson(JObject obj) =>
        new(obj.Value<string>("ApiTopic") ?? "", obj.Value<string>("HttpMethod") ?? "POST",
            obj.Value<string>("Description") ?? "", obj.Value<string>("MethodSignature") ?? "",
            obj.Value<string>("ExamplePayload") ?? "", obj.Value<long>("CalledCount"), obj.Value<double>("SpendTotalTime"));
}

public sealed record WebCall(long Number, string Time, string Method, string Path, string Headers, string Body,
    string Response, double Cost, string Source)
{
    public string Elapsed => $"{Cost:F2} ms";
}
public sealed record WebActivity(long Version, long Count, WebCall[] Calls, WebRpc[] Registry, string[] Devices);

public sealed class WebDeviceServer : IDisposable
{
    public static bool Supports(string form) => form is "FormHttpClient" or "FormHttpServer";
    private readonly object gate = new(), journal = new();
    private readonly Dictionary<string, RegisterBank> devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<WebCall> calls = [];
    private volatile Dictionary<string, WebRoute> routes = [];
    private volatile HttpServer? server;
    private long version, count;
    private int chars;
    public event Action? Changed;
    public long Count => Interlocked.Read(ref count);
    public bool Running => server != null;
    public int Port => server?.Port ?? 0;
    public WebRoute[] Routes => routes.Values.ToArray();

    public void SetRoutes(IEnumerable<WebRoute> items)
    {
        var next = new Dictionary<string, WebRoute>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            item.Validate();
            if (next.Count >= 200 || !next.TryAdd(item.Path, item))
                throw new ArgumentException("接口最多 200 条，路径不能重复。");
        }
        routes = next;
    }

    public void Start(int port, bool cors)
    {
        if (port is < 1 or > 65535) throw new ArgumentException("请选择 1–65535 之间的端口。");
        lock (gate)
        {
            if (server != null) throw new InvalidOperationException("HTTP 服务已启动。");
            var host = new HttpServer { IsCrossDomain = cors };
            host.RegisterHttpRpcApi("", new Samples());
            host.ApiCalledAction = info => Record(host, info.HttpMethod, info.Url, "", info.Body, info.Result, info.CostTime, "RPC");
            host.HandleRequestFunc = (request, response, body) =>
            {
                var watch = Stopwatch.StartNew();
                string path = request.RawUrl ?? "/";
                string answer;
                if (routes.TryGetValue(path, out var entry))
                {
                    if (entry.Method == request.HttpMethod)
                    {
                        response.ContentType = entry.ContentType + "; charset=utf-8";
                        answer = entry.Body;
                    }
                    else answer = "GET/POST Wrong";
                }
                else answer = "Undefined Apis";
                Record(host, request.HttpMethod, path, SafeHeaders(request), body, answer, watch.Elapsed.TotalMilliseconds, "接口");
                return answer;
            };
            host.HandleFileUpload = (request, _, file) =>
            {
                var text = $"{file.Content?.Length ?? 0} 字节 · 仅统计大小，不落盘";
                Record(host, request.HttpMethod, request.RawUrl ?? "/", SafeHeaders(request), text, "GET/POST File", 0, "文件");
                return "GET/POST File";
            };
            try
            {
                lock (journal) { calls.Clear(); chars = 0; count = 0; version++; }
                server = host;
                // Start(port) uses a wildcard prefix. Keep the demo on the local machine.
                host.Start($"http://127.0.0.1:{port}/");
            }
            catch { server = null; host.Close(); throw; }
        }
        Changed?.Invoke();
    }

    private static string SafeHeaders(HttpListenerRequest req) =>
        string.Join(Environment.NewLine, req.Headers.AllKeys.Where(k => k != null && !WebPrivacy.Sensitive(k))
            .Select(k => k + ": " + req.Headers[k]));

    private void Record(HttpServer source, string method, string path, string headers, string? body, string? result, double cost, string kind)
    {
        static string Clip(string? text) => text is not { Length: > 0 } ? "" : text.Length > 16384 ? text[..16384] + "…" : text;
        static int Size(WebCall c) => c.Headers.Length + c.Body.Length + c.Response.Length + c.Path.Length;
        lock (journal)
        {
            if (source != server) return;
            var entry = new WebCall(Interlocked.Increment(ref count), DateTime.Now.ToString("HH:mm:ss.fff"),
                method, Clip(WebPrivacy.SafePath(path)), Clip(headers), Clip(body), Clip(result), cost, kind);
            var size = Size(entry);
            while (calls.Count > 0 && (calls.Count >= 500 || chars + size > 1500000)) chars -= Size(calls.Dequeue());
            calls.Enqueue(entry);
            chars += size;
            version++;
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (journal) { calls.Clear(); chars = 0; version++; }
        Changed?.Invoke();
    }

    public WebActivity? Snapshot(long since = -1)
    {
        lock (gate)
        {
            WebCall[] items;
            long revision, total;
            lock (journal)
            {
                if (version == since) return null;
                revision = version;
                total = count;
                items = calls.Reverse().ToArray();
            }
            WebRpc[] rpc = server?.GetAllRpcApiInfo().Select(x => new WebRpc(x.ApiTopic, x.HttpMethod ?? "POST",
                x.Description ?? "", x.MethodSignature ?? "", x.ExamplePayload ?? "", x.CalledCount, x.SpendTotalTime)).ToArray() ?? [];
            return new(revision, total, items, rpc, devices.Keys.ToArray());
        }
    }

    public void AddDevice(string name)
    {
        if (name.Length is < 1 or > 32 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
            name.Equals("Apis", StringComparison.OrdinalIgnoreCase) || name.Equals("Logs", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("名称为 1–32 个英文字母、数字、下划线，Apis 和 Logs 为保留名称。");
        lock (gate)
        {
            var host = server ?? throw new InvalidOperationException("请先启动 HTTP 服务。");
            if (devices.Count >= 16 || devices.ContainsKey(name)) throw new ArgumentException("请使用不同的设备名称，最多 16 个虚拟设备。");
            var device = new RegisterBank();
            try { host.RegisterHttpRpcApi(name, device); }
            catch { device.Dispose(); throw; }
            devices.Add(name, device);
            lock (journal) version++;
        }
        Changed?.Invoke();
    }

    public void RemoveDevice(string name)
    {
        lock (gate)
        {
            if (server == null || !devices.TryGetValue(name, out var device)) return;
            server.UnRegisterHttpRpcApi(name, device);
            devices.Remove(name);
            device.Dispose();
            lock (journal) version++;
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (gate)
        {
            var old = server;
            server = null;
            try { old?.Close(); }
            finally
            {
                foreach (var bank in devices.Values) bank.Dispose();
                devices.Clear();
                lock (journal) version++;
            }
        }
        Changed?.Invoke();
    }

    // Each registration has its own unstarted HSL Modbus image. RPC methods cannot forward
    // calls to another connection or an external controller.
    public sealed class RegisterBank : IDisposable
    {
        private readonly ModbusTcpServer plc = new();
        [HslMqttApi("读取本机虚拟 PLC 的保持寄存器", HttpMethod = "GET")]
        public OperateResult<short> ReadInt16(ushort address) => plc.ReadInt16(address.ToString());
        [HslMqttApi("写入本机虚拟 PLC 的保持寄存器", HttpMethod = "POST")]
        public OperateResult WriteInt16(ushort address, short value) => plc.Write(address.ToString(), value);
        [HslMqttApi("读取本机虚拟 PLC 的线圈", HttpMethod = "GET")]
        public OperateResult<bool> ReadBool(ushort address) => plc.ReadBool(address.ToString());
        [HslMqttApi("写入本机虚拟 PLC 的线圈", HttpMethod = "POST")]
        public OperateResult WriteBool(ushort address, bool value) => plc.Write(address.ToString(), value);
        public void Dispose() => plc.Dispose();
    }

    // Stateless examples exposed by the reference FormHttpServer.
    public sealed class Samples
    {
        [HslMqttApi(HttpMethod = "GET")]
        public int GetHslCommunication(int id) => id + 1;
        [HslMqttApi(HttpMethod = "PUT")]
        public int PutHslCommunication(int id) => id + 1;
        [HslMqttApi(HttpMethod = "POST")]
        public int GetTest(int id) => id + 1;
        [HslMqttApi(HttpMethod = "PUT")]
        public int PutTest(int id) => Random.Shared.Next(1000);
        [HslMqttApi(HttpMethod = "POST")]
        public string GetJObjectTest(JObject json) => json.ToString();
        [HslMqttApi(HttpMethod = "POST")]
        public string RequestHeaderTest(HttpListenerRequest request, int a) => $"{request.RawUrl}:{request.LocalEndPoint} -> {a}";
        [HslMqttApi("异步的读取方法，需要传入字符串的值")]
        public Task<short> ReadDatabaseAsync(string abc = "123") => Task.FromResult(short.Parse(abc));
        [HslMqttApi("异步的读取方法，需要传入字符串的值")]
        public Task WriteDatabaseAsync(string abc = "123") => Task.Delay(500);
        [HslMqttApi("读取设备的 Int32 信息")]
        public string ReadInt32(string address) => address + ":" + Random.Shared.Next(10000);
        [HslMqttApi("读取设备的浮点数据")]
        public short ReadFloat(string address, short length = 12345) => -100;
        [HslMqttApi("读取设备的信息")]
        public OperateResult<int, string> ReadABC(string address) =>
            OperateResult.CreateSuccessResult(Random.Shared.Next(1000), "成功:" + address);
    }
}
