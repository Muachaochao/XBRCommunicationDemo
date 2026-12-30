using System.Globalization;

namespace Xbr.Communication;

public sealed record ByteReadout(string Hex, string Bits, string Signed8, string Unsigned8, string Signed16, string Unsigned16,
    string Signed32, string Unsigned32, string Signed64, string Unsigned64, string Single, string Double, string Text);

// Read-only reinterpretation of an immutable copy. Wire order is never changed.
// The letters express the byte positions that produce a big-endian integer.
public sealed class ByteInspection
{
    public const int PageSize = 128;
    public const string Missing = "—";
    private readonly byte[] buffer;
    public int Length => buffer.Length;
    public ByteInspection(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) throw new ArgumentException("当前没有可查看的字节。");
        buffer = data.ToArray();
    }
    public byte[] Page(int start)
    {
        if (start < 0 || start >= Length) throw new ArgumentOutOfRangeException(nameof(start));
        return buffer.AsSpan(start, Math.Min(PageSize, Length - start)).ToArray();
    }
    public int Find(string hex, int from)
    {
        var plain = string.Concat(hex.Where(c => !char.IsWhiteSpace(c)));
        if (plain.Length == 0 || plain.Length % 2 != 0 || !plain.All(char.IsAsciiHexDigit) || plain.Length > 256)
            throw new FormatException("以两个十六进制字符表示一个字节，最多查找 128 字节。");
        var match = Convert.FromHexString(plain);
        int start = Math.Clamp(from, 0, Length);
        int index = buffer.AsSpan(start).IndexOf(match);
        return index < 0 ? buffer.AsSpan().IndexOf(match) : start + index;
    }
    private static ulong Number(ReadOnlySpan<byte> raw, int order)
    {
        ulong result = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            // ABCD / BADC / CDAB / DCBA. For eight bytes CDAB reverses the word order.
            var index = order switch
            {
                0 => i,
                1 => i ^ 1,
                2 => (raw.Length - 2 - (i & ~1)) + (i & 1),
                3 => raw.Length - 1 - i,
                _ => throw new ArgumentOutOfRangeException(nameof(order))
            };
            result = (result << 8) | raw[index];
        }
        return result;
    }
    public string RangeHex(int start, int size)
    {
        if (start < 0 || start >= Length || size < 1) throw new ArgumentOutOfRangeException(nameof(start));
        return BitConverter.ToString(buffer, start, Math.Min(size, Length - start)).Replace('-', ' ');
    }
    public ByteReadout At(int offset, int order, string encoding = "ASCII")
    {
        if (offset < 0 || offset >= Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (order is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(order));
        int remaining = Length - offset;
        ulong Unsigned(int size) => Number(buffer.AsSpan(offset, size), order);
        string Show<T>(int size, Func<ulong, T> convert, string? format = null) where T : IFormattable =>
            remaining < size ? Missing : convert(Unsigned(size)).ToString(format, CultureInfo.InvariantCulture);
        var preview = MonitoredDevice.GetEncoding(encoding).GetString(buffer, offset, Math.Min(32, remaining));
        var visible = new string(preview.Select(c => char.IsControl(c) ? '·' : c).ToArray());
        return new(RangeHex(offset, 8), Convert.ToString(buffer[offset], 2).PadLeft(8, '0'),
            unchecked((sbyte)buffer[offset]).ToString(CultureInfo.InvariantCulture), buffer[offset].ToString(CultureInfo.InvariantCulture),
            Show(2, x => unchecked((short)x)), Show(2, x => (ushort)x),
            Show(4, x => unchecked((int)x)), Show(4, x => (uint)x),
            Show(8, x => unchecked((long)x)), Show(8, x => x),
            Show(4, x => BitConverter.Int32BitsToSingle(unchecked((int)x)), "R"),
            Show(8, x => BitConverter.Int64BitsToDouble(unchecked((long)x)), "R"), visible);
    }
}
