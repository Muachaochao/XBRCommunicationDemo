using System.Globalization;
using System.Numerics;
using System.Text;

namespace Xbr.Communication;

public enum PlcDataType { Int16, UInt16, Int32, UInt32, Int64, UInt64, Float, Double, Bool, String, Hex }

/// <summary>Culture-invariant formatting used by the CLI and the workbench. String and Hex lengths are in words.</summary>
public static class PlcValues
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static async Task<string> ReadTextAsync(this PlcClient client, string address, PlcDataType type,
        int count = 1, Encoding? encoding = null, bool swapText = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return type switch
        {
            PlcDataType.Bool => Format(await client.ReadBitsAsync(address, count, cancellationToken).ConfigureAwait(false)),
            PlcDataType.Int16 => await Read<short>().ConfigureAwait(false),
            PlcDataType.UInt16 => await Read<ushort>().ConfigureAwait(false),
            PlcDataType.Int32 => await Read<int>().ConfigureAwait(false),
            PlcDataType.UInt32 => await Read<uint>().ConfigureAwait(false),
            PlcDataType.Int64 => await Read<long>().ConfigureAwait(false),
            PlcDataType.UInt64 => await Read<ulong>().ConfigureAwait(false),
            PlcDataType.Float => await Read<float>().ConfigureAwait(false),
            PlcDataType.Double => await Read<double>().ConfigureAwait(false),
            PlcDataType.String => await client.ReadStringAsync(address, count, encoding ?? Encoding.UTF8, swapText, cancellationToken).ConfigureAwait(false),
            PlcDataType.Hex => Convert.ToHexString(await client.ReadWordsAsync(address, count, cancellationToken).ConfigureAwait(false)),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        async Task<string> Read<T>() where T : unmanaged =>
            Format(await client.ReadArrayAsync<T>(address, count, cancellationToken).ConfigureAwait(false));
    }

    private static string Format<T>(T[] values) => values.Length == 1
        ? Convert.ToString(values[0], Culture)!
        : "[" + string.Join(",", values.Select(n => Convert.ToString(n, Culture))) + "]";

    /// <summary>For strings, wordCount fixes the padded byte length. Other types derive their count from the values.</summary>
    public static Task WriteTextAsync(this PlcClient client, string address, PlcDataType type, string text,
        int? wordCount = null, Encoding? encoding = null, bool swapText = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 131072) throw new ArgumentOutOfRangeException(nameof(text));
        return type switch
        {
            PlcDataType.Bool => client.WriteBitsAsync(address, ParseBools(text), cancellationToken),
            PlcDataType.Int16 => Write<short>(), PlcDataType.UInt16 => Write<ushort>(),
            PlcDataType.Int32 => Write<int>(), PlcDataType.UInt32 => Write<uint>(),
            PlcDataType.Int64 => Write<long>(), PlcDataType.UInt64 => Write<ulong>(),
            PlcDataType.Float => Write<float>(), PlcDataType.Double => Write<double>(),
            PlcDataType.String => client.WriteStringAsync(address, text, encoding ?? Encoding.UTF8, wordCount, swapText, cancellationToken),
            PlcDataType.Hex => client.WriteWordsAsync(address, ParseHex(text), cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        Task Write<T>() where T : unmanaged, INumber<T> =>
            client.WriteArrayAsync<T>(address, Values(text).Select(Parse<T>).ToArray(), cancellationToken);
    }

    public static byte[] ParseHex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
    }

    private static T Parse<T>(string text) where T : unmanaged, INumber<T>
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && typeof(T) != typeof(float) && typeof(T) != typeof(double))
        {
            ulong number = ulong.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, Culture);
            int bits = WordCodec.WordsPerValue<T>() * 16;
            if (bits < 64 && number >= (1UL << bits)) throw new OverflowException("Hex value is out of range.");
            return T.CreateTruncating(number);
        }
        var value = T.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, Culture);
        if (!T.IsFinite(value)) throw new FormatException("Expected a finite value.");
        return value;
    }

    public static bool[] ParseBools(string text)
    {
        bool list = text.TrimStart().StartsWith('[');
        return Values(text).Select(s => s.ToUpperInvariant() switch
        {
            "TRUE" or "1" => true, "FALSE" or "0" => false,
            "ON" when list => true, "OFF" when list => false,
            _ => throw new FormatException("Expected true, false, 1 or 0.")
        }).ToArray();
    }

    private static string[] Values(string text)
    {
        string input = text.Trim();
        if (input.Length == 0) throw new FormatException("Value cannot be empty.");
        if (input[0] != '[') return [input];
        if (input[^1] != ']') throw new FormatException("Missing closing bracket.");
        var raw = input[1..^1];
        const int limit = 65536;
        if (raw.Contains(':'))
        {
            var ends = raw.Split(':', StringSplitOptions.TrimEntries);
            if (ends.Length != 2) throw new FormatException("Expected [start:end].");
            int first = int.Parse(ends[0], Culture), last = int.Parse(ends[1], Culture);
            long n = Math.Abs((long)last - first) + 1;
            if (n > limit) throw new ArgumentOutOfRangeException(nameof(text));
            return Enumerable.Range(0, (int)n).Select(i => (first + (first <= last ? i : -i)).ToString(Culture)).ToArray();
        }
        if (raw.Contains('*'))
        {
            var repeat = raw.Split('*', StringSplitOptions.TrimEntries);
            if (repeat.Length != 2) throw new FormatException("Expected [value*count].");
            int count = int.Parse(repeat[1], Culture);
            if (count is < 1 or > limit) throw new ArgumentOutOfRangeException(nameof(text));
            return Enumerable.Repeat(repeat[0], count).ToArray();
        }
        var items = raw.Split(',', StringSplitOptions.TrimEntries);
        if (items.Length > limit || items.Any(string.IsNullOrEmpty)) throw new FormatException("Invalid array length or empty element.");
        return items;
    }
}
