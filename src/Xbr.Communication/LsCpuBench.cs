using System.Collections.Concurrent;
using System.Text;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Device;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using HslCommunication.Profinet.LSIS;
using HslCommunication.Profinet.LSIS.Helper;

namespace Xbr.Communication;

// HSL 13.0.4 maps several different input addresses to identical read
// requests. Only expose one canonical sample per distinct wire request.
internal sealed class LsCpuBenchClient : LSCpu
{
    internal const string Limit = "LS CPU 本机演示限 D100、T100 单个 Int16，MB100 只读。";
    internal const string ReadOnly = "HSL 13.0.4 无法生成 MB100 单字写入帧，请在本机使用 D100 或 T100。";

    internal static void RequireInt16(IReadWriteNet device, string type)
    {
        if (device is LsCpuBenchClient or LsCpuBench && type is not ("Int16" or "short"))
            throw new NotSupportedException(Limit);
    }

    private static string? Validate(string address, int size, bool writing)
    {
        if (size != 2 || address is not ("D100" or "T100" or "MB100")) return Limit;
        if (writing && address == "MB100") return ReadOnly;
        return null;
    }
    private static string? CheckWrite(string address, byte[] value)
    {
        if (Validate(address, value.Length, true) is { } reason) return reason;
        if ((value[1] & 128) != 0) return "当前驱动写负数会产生扩展帧，仅支持 0–32767。";
        return null;
    }
    public override OperateResult<byte[]> Read(string address, ushort length) =>
        Validate(address, length, false) is { } reason ? new(reason) : base.Read(address, length);
    public override Task<OperateResult<byte[]>> ReadAsync(string address, ushort length) =>
        Validate(address, length, false) is { } reason ? Task.FromResult(new OperateResult<byte[]>(reason)) : base.ReadAsync(address, length);
    public override OperateResult Write(string address, byte[] data) =>
        CheckWrite(address, data) is { } reason ? new(reason) : base.Write(address, data);
    public override Task<OperateResult> WriteAsync(string address, byte[] data) =>
        CheckWrite(address, data) is { } reason ? Task.FromResult(new OperateResult(reason)) : base.WriteAsync(address, data);
    public override OperateResult<bool[]> ReadBool(string address, ushort length) => new(Limit);
    public override Task<OperateResult<bool[]>> ReadBoolAsync(string address, ushort length) =>
        Task.FromResult(new OperateResult<bool[]>(Limit));
    public override OperateResult Write(string address, bool value) => new(Limit);
    public override Task<OperateResult> WriteAsync(string address, bool value) => Task.FromResult(new OperateResult(Limit));
}

internal sealed class LsCpuBench : DeviceServer
{
    private static readonly ConcurrentDictionary<int, LsCpuBench> Listeners = new();
    internal void Register(int port) => Listeners[port] = this;
    internal void Unregister(int port) => Listeners.TryRemove(new(port, this));
    internal static bool IsLocal(string host, int port) =>
        (host == "127.0.0.1" || "localhost".Equals(host, StringComparison.OrdinalIgnoreCase)) && Listeners.ContainsKey(port);

    private static readonly string[] Names = ["D100", "T100", "MB100"];
    private static readonly byte[][] Requests = Names.Select(name => LSCpuHelper.BuildReadCommand(1, name, 2).Content).ToArray();
    private readonly byte[] memory = new byte[6];

    public LsCpuBench()
    {
        WordLength = 2;
        ByteTransform = new RegularByteTransform();
        if (Requests.Select(x => Convert.ToHexString(x)).Distinct().Count() != Names.Length)
            throw new InvalidOperationException("当前驱动未能为三个示例区生成独立请求。");
    }

    public override OperateResult<byte[]> Read(string address, ushort length)
    {
        int index = Array.IndexOf(Names, address);
        if (index < 0 || length != 2) return new(LsCpuBenchClient.Limit);
        lock (memory) return OperateResult.CreateSuccessResult(memory.AsSpan(2 * index, 2).ToArray());
    }

    public override OperateResult Write(string address, byte[] data)
    {
        int index = Array.IndexOf(Names, address);
        if (index < 0 || data.Length != 2) return new(LsCpuBenchClient.Limit);
        lock (memory) data.CopyTo(memory, 2 * index);
        return OperateResult.CreateSuccessResult();
    }

    protected override byte[] SaveToBytes() { lock (memory) return [.. memory]; }
    protected override void LoadFromBytes(byte[] data)
    {
        if (data.Length != memory.Length) throw new InvalidDataException("LS CPU 演示池需 6 字节。");
        lock (memory) data.CopyTo(memory, 0);
    }

    // Fixed frame widths of this limited 16-bit profile. HSL reads both
    // parts to their exact lengths even if the TCP stream fragments.
    private sealed class Message : NetMessageBase, INetMessage
    {
        public int ProtocolHeadBytesLength => 3;
        public int GetContentLengthByHeadBytes() => HeadBytes[1] switch
        {
            (byte)'r' => 11,
            (byte)'w' => 15,
            _ => 0
        };
    }
    protected override INetMessage GetNewNetMessage() => new Message();

    private static OperateResult<byte[]> Reply(string content, byte marker = 6)
    {
        byte[] body = Encoding.ASCII.GetBytes(content);
        int sum = 0;
        foreach (byte b in body) sum += b;
        return OperateResult.CreateSuccessResult<byte[]>([marker, .. body, .. Encoding.ASCII.GetBytes($"{sum & 255:X2}"), 3]);
    }

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        for (int i = 0; i < Names.Length; i++)
        {
            if (request.AsSpan().SequenceEqual(Requests[i]))
                return Reply("r" + Convert.ToHexString(Read(Names[i], 2).Content));
        }
        if (request.Length == 18 && request[1] == 'w' && EnableWrite)
        {
            // Re-encode to require the full frame (including the check
            // characters) to match the installed driver before changing RAM.
            string hex = Encoding.ASCII.GetString(request, 11, 4);
            if (hex.All(char.IsAsciiHexDigit))
            {
                byte[] bytes = Convert.FromHexString(hex);
                foreach (string name in Names.Take(2))
                {
                    var expected = LSCpuHelper.BuildWriteCommand(1, name, bytes);
                    if (expected.IsSuccess && request.AsSpan().SequenceEqual(expected.Content))
                    {
                        Write(name, bytes);
                        return Reply("w");
                    }
                }
            }
        }
        return Reply("000000003", 0x15);
    }
}
