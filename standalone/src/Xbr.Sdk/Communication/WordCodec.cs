using System.Runtime.InteropServices;
using System.Text;

namespace Xbr.Communication;

/// <summary>Order of words and of bytes within each word, starting from big endian.</summary>
public enum WordOrder { ABCD, BADC, CDAB, DCBA }

public static class WordCodec
{
    public static int WordsPerValue<T>() where T : unmanaged =>
        typeof(T) == typeof(short) || typeof(T) == typeof(ushort) ? 1 :
        typeof(T) == typeof(int) || typeof(T) == typeof(uint) || typeof(T) == typeof(float) ? 2 :
        typeof(T) == typeof(long) || typeof(T) == typeof(ulong) || typeof(T) == typeof(double) ? 4 :
        throw new NotSupportedException($"Unsupported word type {typeof(T).Name}.");

    public static byte[] Encode<T>(ReadOnlySpan<T> values, WordOrder order) where T : unmanaged
    {
        var size = WordsPerValue<T>() * 2;
        var bytes = MemoryMarshal.AsBytes(values).ToArray();
        Transform(bytes, size, order);
        return bytes;
    }

    public static T[] Decode<T>(ReadOnlySpan<byte> bytes, WordOrder order) where T : unmanaged
    {
        int size = WordsPerValue<T>() * 2;
        if (bytes.Length % size != 0) throw new ArgumentException("Incomplete word value.", nameof(bytes));
        var result = new T[bytes.Length / size];
        var output = MemoryMarshal.AsBytes(result.AsSpan());
        bytes.CopyTo(output);
        Transform(output, size, order);
        return result;
    }

    private static void Transform(Span<byte> bytes, int size, WordOrder order)
    {
        if (!Enum.IsDefined(order)) throw new ArgumentOutOfRangeException(nameof(order));
        // The two permutations commute and are their own inverses.
        bool reverse = BitConverter.IsLittleEndian ^ (order is WordOrder.CDAB or WordOrder.DCBA);
        bool swap = order is WordOrder.BADC or WordOrder.CDAB;
        for (int i = 0; i < bytes.Length; i += size)
        {
            var value = bytes.Slice(i, size);
            if (reverse) value.Reverse();
            if (swap) SwapBytes(value);
        }
    }

    public static void SwapBytes(Span<byte> words)
    {
        if (words.Length % 2 != 0) throw new ArgumentException("Expected pairs of bytes.", nameof(words));
        for (int j = 0; j < words.Length; j += 2)
            (words[j], words[j + 1]) = (words[j + 1], words[j]);
    }

    public static byte[] EncodeString(string value, Encoding encoding, int? wordCount = null, bool swap = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(encoding);
        int length = encoding.GetByteCount(value);
        int count = wordCount ?? (length + 1) / 2;
        if (count is < 1 or > 65536 || length > count * 2)
            throw new ArgumentException("String does not fit the specified word count.", nameof(wordCount));
        var bytes = new byte[count * 2];
        encoding.GetBytes(value, bytes);
        if (swap) SwapBytes(bytes);
        return bytes;
    }

    public static string DecodeString(ReadOnlySpan<byte> bytes, Encoding encoding, bool swap = false)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (!swap) return encoding.GetString(bytes).TrimEnd('\0');
        var copy = bytes.ToArray();
        SwapBytes(copy);
        return encoding.GetString(copy).TrimEnd('\0');
    }
}
