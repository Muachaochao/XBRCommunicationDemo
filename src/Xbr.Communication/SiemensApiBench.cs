using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Device;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Xbr.Communication;

public sealed record SiemensApiEvent(int Batch, string Method, string Variable, string Mode, string Value, string Result);

// A loopback-only JSON-RPC peer for the client shipped in HSL 13.0.4.
// It never represents a physical CPU and accepts no real credentials.
internal sealed class SiemensApiBench : DeviceServer
{
    private const int MaxPayload = 256 * 1024, MaxSize = 8192, MaxTags = 256;
    private static readonly ConcurrentDictionary<int, SiemensApiBench> listeners = new();
    internal void Register(int port) => listeners[port] = this;
    internal void Unregister(int port) => listeners.TryRemove(new(port, this));
    internal static bool IsLocal(string host, int port) =>
        (host == "127.0.0.1" || "localhost".Equals(host, StringComparison.OrdinalIgnoreCase)) && listeners.ContainsKey(port);

    private sealed record Tag(string Kind, byte[] Data)
    {
        public JToken Render() => Kind switch
        {
            "string" => Encoding.UTF8.GetString(Data),
            "bit" when Data.Length == 1 => (Data[0] & 1) != 0,
            "float" when Data.Length == 4 && float.IsFinite(BinaryPrimitives.ReadSingleBigEndian(Data)) => BinaryPrimitives.ReadSingleBigEndian(Data),
            _ when Data.Length == 1 => (int)Data[0],
            _ when Data.Length == 2 => (int)BinaryPrimitives.ReadInt16BigEndian(Data),
            _ when Data.Length == 4 => BinaryPrimitives.ReadInt32BigEndian(Data),
            _ => ByteArray(Data)
        };
    }

    private static JArray ByteArray(byte[] data) => new(data.Select(b => (int)b));
    private readonly object sync = new();
    private readonly Queue<SiemensApiEvent> calls = new();
    private int batch;
    internal SiemensApiEvent[] History { get { lock (sync) return calls.ToArray(); } }
    private Dictionary<string, Tag> tags = new(StringComparer.Ordinal)
    {
        [SiemensApi.Sample] = new("raw", [0, 123]),
        [SiemensApi.Second] = new("raw", [1, 200]),
        [SiemensApi.Temperature] = new("float", [0x41, 0xcc, 0, 0]),
        [SiemensApi.Clock] = new("raw", [0x26, 0x01, 0x02, 0x10, 0x20, 0x30, 0, 6]),
        [SiemensApi.Label] = new("string", Encoding.UTF8.GetBytes("装配线 A")),
        [SiemensApi.Flag] = new("bit", [1])
    };

    public SiemensApiBench()
    {
        WordLength = 2;
        ByteTransform = new ReverseBytesTransform();
    }

    private Tag Get(string address)
    {
        lock (sync) return tags.TryGetValue(address, out var tag) ? tag : throw new ArgumentException("模拟数据池中没有该变量。");
    }

    private static void Validate(string address, Tag tag)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 256 || address.Any(char.IsControl) ||
            tag.Data is not { Length: <= MaxSize } || tag.Kind is not ("raw" or "string" or "bit" or "float"))
            throw new ArgumentException("变量名应为 1–256 个字符，数据上限为 8192 B。");
    }

    private OperateResult Put(string address, byte[] data, string? kind = null)
    {
        lock (sync)
        {
            if (!tags.TryGetValue(address, out var before) && tags.Count >= MaxTags)
                return new("模拟数据池最多包含 256 个变量。");
            var tag = new Tag(kind ?? (before?.Kind is "float" or "bit" ? before.Kind : "raw"), data);
            try { Validate(address, tag); }
            catch (ArgumentException ex) { return new(ex.Message); }
            tags[address] = tag with { Data = [.. data] };
            return OperateResult.CreateSuccessResult();
        }
    }

    public override OperateResult<byte[]> Read(string address, ushort length)
    {
        try { return OperateResult.CreateSuccessResult<byte[]>([.. Get(address).Data]); }
        catch (ArgumentException ex) { return new(ex.Message); }
    }
    public OperateResult<byte> ReadByte(string address)
    {
        var data = Read(address, 1);
        return !data.IsSuccess || data.Content.Length == 0 ? new("无可用字节。") : OperateResult.CreateSuccessResult(data.Content[0]);
    }
    public OperateResult Write(string address, byte value) => Put(address, [value]);
    public override OperateResult Write(string address, byte[] data) => Put(address, data);
    public override OperateResult<bool[]> ReadBool(string address, ushort length)
    {
        var data = Read(address, 0);
        if (!data.IsSuccess) return new(data.Message);
        if (length > data.Content.Length * 8) return new("位数超出变量长度。");
        return OperateResult.CreateSuccessResult(Enumerable.Range(0, length).Select(i => (data.Content[i / 8] & 1 << (i % 8)) != 0).ToArray());
    }
    public override OperateResult Write(string address, bool[] value)
    {
        var bytes = new byte[(value.Length + 7) / 8];
        for (int i = 0; i < value.Length; i++) if (value[i]) bytes[i / 8] |= (byte)(1 << (i % 8));
        return Put(address, bytes, "bit");
    }
    public override OperateResult<string> ReadString(string address, ushort length)
    {
        try { return OperateResult.CreateSuccessResult(Get(address).Render().ToString()); }
        catch (ArgumentException ex) { return new(ex.Message); }
    }
    public override OperateResult Write(string address, string value) => Put(address, Encoding.UTF8.GetBytes(value), "string");

    protected override byte[] SaveToBytes()
    {
        lock (sync) return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(tags);
    }
    protected override void LoadFromBytes(byte[] data)
    {
        if (data.Length > 4 * 1024 * 1024) throw new InvalidDataException("数据池过大。");
        var pool = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Tag>>(data);
        if (pool is not { Count: > 0 and <= MaxTags }) throw new InvalidDataException("数据池变量数不合法。");
        foreach (var item in pool) Validate(item.Key, item.Value ?? throw new InvalidDataException("无效变量。"));
        lock (sync) tags = pool;
    }

    protected override INetMessage GetNewNetMessage() => new RequestMessage();
    private sealed class RequestMessage : NetMessageBase, INetMessage
    {
        public int ProtocolHeadBytesLength => -1;
        public int GetContentLengthByHeadBytes() => 0;
        public override bool CheckReceiveDataComplete(byte[] send, MemoryStream stream)
        {
            var frame = stream.TryGetBuffer(out var buffer) ? buffer.AsSpan() : stream.ToArray().AsSpan();
            return TryFrame(frame, out _, out _);
        }
    }

    // The HSL driver posts a UTF-8 JSON array with Content-Length. Do not
    // retain request headers or the login parameters in traffic buffers.
    private static bool TryFrame(ReadOnlySpan<byte> frame, out int offset, out int length)
    {
        offset = length = -1;
        var end = frame.IndexOf("\r\n\r\n"u8);
        if (end < 0) return frame.Length > 16384;
        if (end > 16384 || !frame.StartsWith("POST /api/jsonrpc HTTP/1."u8)) return true;
        foreach (var line in Encoding.ASCII.GetString(frame[..end]).Split("\r\n"))
        {
            if (line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase)) return true;
            if (!line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) continue;
            if (length != -1 || !int.TryParse(line.AsSpan(15).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length)
                || length is < 1 or > MaxPayload) return true;
        }
        if (length < 0) return true;
        offset = end + 4;
        return frame.Length >= offset + length;
    }

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] receive)
    {
        if (!TryFrame(receive, out int offset, out int length) || offset < 0 || receive.Length != offset + length)
            return new("模拟 Web API 仅接受带长度的 JSON-RPC 请求。");
        try
        {
            using var reader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(receive, offset, length)))
                { DateParseHandling = DateParseHandling.None, MaxDepth = 12 };
            var request = JArray.Load(reader);
            if (request.Count is < 1 or > 64 || reader.Read()) return new("无效的 Web API 请求。");
            var reply = new JArray();
            lock (sync)
            {
                batch++;
                foreach (var entry in request)
                {
                    if (entry is not JObject item) return new("无效的 JSON-RPC 对象。");
                    reply.Add(Handle(item));
                }
            }
            var body = Encoding.UTF8.GetBytes(reply.ToString(Formatting.None));
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: keep-alive\r\n\r\n");
            return OperateResult.CreateSuccessResult<byte[]>([.. header, .. body]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException)
        {
            return new("无法解析 JSON-RPC 请求。");
        }
    }

    private JObject Handle(JObject request)
    {
        var method = (string?)request["method"] ?? "";
        var args = request["params"] as JObject;
        bool variable = method is "PlcProgram.Read" or "PlcProgram.Write";
        var address = variable ? (string?)args?["var"] ?? "" : "";
        bool raw = variable && (string?)args?["mode"] == "raw";
        var value = method == "PlcProgram.Write" ? args?["value"] : null;
        var response = new JObject { ["id"] = request["id"], ["jsonrpc"] = "2.0" };
        try
        {
            JToken Result() => method switch
            {
                "Api.Login" => new JObject { ["token"] = Guid.NewGuid().ToString("N") },
                "Api.Version" => 2.0,
                "Api.Ping" or "Api.Logout" => true,
                "Plc.ReadOperatingMode" => "RUN",
                "PlcProgram.Read" => raw ? ByteArray(Get(address).Data) : Get(address).Render(),
                "PlcProgram.Write" => WriteVariable(address, raw, value),
                _ => throw new ArgumentException("模拟器未实现该方法。")
            };
            response["result"] = Result();
        }
        catch (ArgumentException ex)
        {
            response["error"] = new JObject { ["code"] = -32602, ["message"] = ex.Message };
        }
        static string Preview(JToken? token)
        {
            var json = token?.ToString(Formatting.None) ?? "";
            return json.Length > 512 ? json[..512] + "…" : json;
        }
        if (calls.Count >= 200) calls.Dequeue();
        calls.Enqueue(new(batch, variable || method is "Api.Login" or "Api.Version" or "Api.Ping" or "Api.Logout" or "Plc.ReadOperatingMode" ? method : "?",
            address.Length > 256 ? "" : address, raw ? "raw" : "", Preview(value),
            method == "Api.Login" ? "" : Preview(response["result"] ?? response["error"])));
        return response;
    }

    private bool WriteVariable(string address, bool raw, JToken? value)
    {
        if (!EnableWrite) throw new ArgumentException("模拟设备已禁用远程写入。");
        OperateResult result;
        if (raw && value is JArray bytes && bytes.Count is > 0 and <= MaxSize &&
            bytes.All(b => b.Type == JTokenType.Integer && byte.TryParse(b.ToString(), out _)))
            result = Write(address, bytes.Values<byte>().ToArray());
        else if (!raw && value?.Type == JTokenType.String) result = Write(address, value.Value<string>()!);
        else throw new ArgumentException("写入值应为字节数组或字符串。");
        if (!result.IsSuccess) throw new ArgumentException(result.Message);
        return true;
    }
}
