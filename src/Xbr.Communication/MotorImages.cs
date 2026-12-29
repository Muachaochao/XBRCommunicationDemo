using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using HslCommunication;

namespace Xbr.Communication;

public sealed record MrcSettings(uint RunIdleHeader = 1, uint RPITime = 100, int ActualTimeout = 2, [property: System.Text.Json.Serialization.JsonIgnore] bool UseHardware = false)
{
    public static MrcSettings Parse(string runIdle, string rpi, string timeout, bool useHardware = false)
    {
        string token = runIdle.Trim();
        bool hex = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(hex ? token[2..] : token, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out uint run))
            throw new ArgumentException("Run/Idle 需要无符号 32 位整数，可用 0x 前缀。");
        if (!uint.TryParse(rpi, out uint ms) || !int.TryParse(timeout, out int multiplier))
            throw new ArgumentException("RPI 和超时倍数需要整数。");
        return new MrcSettings(run, ms, multiplier, useHardware).Validate();
    }
    public MrcSettings Validate()
    {
        if (RPITime is < 1 or > 60000) throw new ArgumentOutOfRangeException(nameof(RPITime), "RPI 范围为 1 至 60000 毫秒。");
        if (ActualTimeout is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(ActualTimeout), "超时倍数范围为 1 至 128。");
        return this;
    }
}

public sealed record MotorSnapshot(int Port, long Count, byte[] Input, byte[] Output, long AgeMilliseconds, uint? Sequence, string Error)
{
    public static readonly MotorSnapshot Empty = new(0, 0, [], [], -1, 0, "");
}

// A snapshot owns its arrays. Never let a UI formatter hold the UDP reader's lock.
internal sealed class MotorCapture
{
    private readonly object sync = new();
    private MotorSnapshot value = MotorSnapshot.Empty;
    private long timestamp;
    public MotorSnapshot Get()
    {
        lock (sync) return value with { Input = value.Input.ToArray(), Output = value.Output.ToArray(), AgeMilliseconds = timestamp == 0 ? -1 : (long)Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds };
    }
    public void Update(int port, byte[] data, byte[] output, uint? sequence)
    {
        lock (sync)
        {
            timestamp = Stopwatch.GetTimestamp();
            value = new(port, value.Count + 1, data.ToArray(), output.ToArray(), 0, sequence, "");
        }
    }
    public void Fault(string message) { lock (sync) value = value with { Error = message }; }
}

// Byte offsets, not 16-bit register indices. A controller owns Input and its peer owns Output.
internal sealed class MotorImages
{
    public const int Size = 172;
    private readonly byte[] input = new byte[Size];
    private readonly byte[] output = new byte[Size];
    private readonly object sync = new();

    private static (bool Input, int Index) Locate(string address, int length)
    {
        var value = address.Trim();
        int start = value.IndexOf('[');
        int index = 0;
        string area = start < 0 ? value : value[..start];
        if (start >= 0 && (!value.EndsWith(']') || !int.TryParse(value.AsSpan(start + 1, value.Length - start - 2), NumberStyles.None, CultureInfo.InvariantCulture, out index)))
            throw new ArgumentException("地址示例为 input[48] 或 output[0]。");
        bool source = area.Equals("input", StringComparison.OrdinalIgnoreCase);
        if (!source && !area.Equals("output", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("仅支持 input 和 output 两个区域。");
        if (index < 0 || length < 1 || length > Size || index > Size - length)
            throw new ArgumentException("访问越界。每个区域共 172 字节，偏移 0 至 171。");
        return (source, index);
    }
    public OperateResult<byte[]> Read(string address, ushort count)
    {
        try
        {
            var pos = Locate(address, count);
            lock (sync) return OperateResult.CreateSuccessResult((pos.Input ? input : output).AsSpan(pos.Index, count).ToArray());
        }
        catch (ArgumentException e) { return new(e.Message); }
    }
    public OperateResult Write(string address, byte[] data, bool controller)
    {
        try
        {
            var pos = Locate(address, data.Length);
            if (!controller && pos.Input) return new("输入区只读。请在模拟端修改 input 或向 output 写入。");
            lock (sync) data.CopyTo(pos.Input ? input : output, pos.Index);
            return OperateResult.CreateSuccessResult();
        }
        catch (ArgumentException e) { return new(e.Message); }
    }
    public byte[] Input() { lock (sync) return input.ToArray(); }
    public byte[] Exchange(byte[] packet) { lock (sync) { packet.CopyTo(input, 0); return output.ToArray(); } }
    public void ReceiveOutput(ReadOnlySpan<byte> data) { lock (sync) data.CopyTo(output); }
    public byte[] Save() { lock (sync) return [.. input, .. output]; }
    public void Restore(byte[] bytes)
    {
        if (bytes.Length != Size * 2) throw new InvalidDataException("输入区与输出区快照合计应为 344 字节。");
        lock (sync) { bytes.AsSpan(0, Size).CopyTo(input); bytes.AsSpan(Size).CopyTo(output); }
    }
}

// CIP connected data item 0x00B1, preceded by the sequenced address item 0x8002.
// The 32-bit Run/Idle header is present only in the originator-to-target packet.
internal static class MotorWire
{
    internal static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    internal static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    internal static void Put16(byte[] buffer, int offset, ushort number) => BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset), number);
    internal static void Put32(byte[] buffer, int offset, uint number) => BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), number);

    internal static byte[] Encode(uint id, uint sequence, ushort serial, uint? runIdle, byte[] payload)
    {
        if (payload.Length != MotorImages.Size) throw new ArgumentException(nameof(payload));
        byte[] result = new byte[runIdle.HasValue ? 196 : 192];
        Put16(result, 0, 2); Put16(result, 2, 0x8002); Put16(result, 4, 8);
        Put32(result, 6, id); Put32(result, 10, sequence);
        Put16(result, 14, 0xB1); Put16(result, 16, (ushort)(result.Length - 18)); Put16(result, 18, serial);
        if (runIdle.HasValue) Put32(result, 20, runIdle.Value);
        payload.CopyTo(result, result.Length - payload.Length);
        return result;
    }
    internal static bool Valid(byte[] p, uint id, bool output) => p.Length == (output ? 196 : 192) &&
        U16(p, 0) == 2 && U16(p, 2) == 0x8002 && U16(p, 4) == 8 && U32(p, 6) == id && U16(p, 14) == 0xB1 && U16(p, 16) == p.Length - 18;
}
