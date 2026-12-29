using System.Globalization;
using System.Text;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

internal sealed record RegisterEntry(DateTime At, string Address, string Type, ushort Count, string? Encoding,
    string? Written, string Result, bool Failed, double Milliseconds)
{
    public bool Writing => Written != null;
    public string Example() => Writing
        ? RegisterExamples.Write(Address, Type, Written!, Encoding)
        : RegisterExamples.Read(Address, Type, Count, Encoding);

    public string Display(int radix, bool logged = false, bool bits = false)
    {
        if (Writing) return logged ? $"写 {Written} → {Result}" : Result;
        if (Failed || Type is "Hex" or "String" or "S7 STRING") return Result;
        if (Type == "Bool")
        {
            var parts = Result.Trim('[', ']').Split(',', StringSplitOptions.TrimEntries);
            if (parts.Any(p => !bool.TryParse(p, out _))) return Result;
            if (bits) return string.Concat(parts.Select(p => bool.Parse(p) ? "1" : "0"));
            return parts.Length == 1 ? parts[0] : "[" + string.Join(",", parts) + "]";
        }
        if (!logged && radix == 0) return Result;
        var array = Count > 1 && Result.Contains(',');
        if (!array) return RenderNumber(Result, radix);
        return "[" + string.Join(",", Result.Split(',', StringSplitOptions.TrimEntries)
            .Select(x => RenderNumber(x, radix))) + "]";
    }

    private string RenderNumber(string value, int radix)
    {
        if (radix == 0) return value;
        int bytes = Type switch
        {
            "Byte" => 1,
            "Int16" or "UInt16" => 2,
            "Int32" or "UInt32" => 4,
            "Int64" or "UInt64" => 8,
            _ => 0
        };
        if (bytes == 0) return value;
        if (!ulong.TryParse(value, CultureInfo.InvariantCulture, out var data))
        {
            if (!long.TryParse(value, CultureInfo.InvariantCulture, out var signed)) return value;
            data = unchecked((ulong)signed);
        }
        if (bytes < 8) data &= (1UL << (bytes * 8)) - 1;
        if (radix == 1) return "0x" + data.ToString("X", CultureInfo.InvariantCulture);
        // HSL renders from bit 0 to bit 7 of each byte, least significant byte first.
        Span<char> buffer = stackalloc char[71];
        int index = 0;
        for (int b = 0; b < bytes * 8; b++)
        {
            if (b > 0 && b % 8 == 0) buffer[index++] = ' ';
            buffer[index++] = (data & (1UL << b)) != 0 ? '1' : '0';
        }
        return new string(buffer[..index]);
    }
}

internal sealed class RegisterLog
{
    private readonly Queue<RegisterEntry> entries = new();
    private int characters;
    private double total;
    private double min;
    private double max;
    public RegisterEntry? Last { get; private set; }
    public long Count { get; private set; }
    public int Stored => entries.Count;

    public string Summary => Count == 0 ? "尚无读写记录"
        : $"最近 {Last!.Milliseconds:F1}  ·  最小 {min:F1}  ·  最大 {max:F1}  ·  平均 {total / Count:F1} ms  ·  {Count} 次";

    public void Record(RegisterEntry entry)
    {
        Last = entry;
        entries.Enqueue(entry);
        characters += Size(entry);
        while (entries.Count > 1 && (entries.Count > 500 || characters > 256 * 1024))
            characters -= Size(entries.Dequeue());
        min = Count == 0 ? entry.Milliseconds : Math.Min(min, entry.Milliseconds);
        max = Math.Max(max, entry.Milliseconds);
        total += entry.Milliseconds;
        Count++;
    }

    private static int Size(RegisterEntry entry) => entry.Address.Length + (entry.Written?.Length ?? 0) + entry.Result.Length;

    public string Render(int radix, bool fold, string filter, bool bits, string clockPattern)
    {
        var builder = new StringBuilder();
        var query = filter.Trim();
        RegisterEntry? previous = null;
        int repeats = 0, matches = 0;
        void Flush()
        {
            if (previous == null) return;
            var line = $"[{previous.Address}] {previous.Display(radix, true, bits)}  ·  {previous.Type}";
            if (!line.Contains(query, StringComparison.OrdinalIgnoreCase)) return;
            if (matches++ > 0) builder.AppendLine();
            builder.Append(previous.At.ToString(clockPattern, CultureInfo.InvariantCulture));
            if (repeats > 1) builder.Append('[').Append(repeats).Append("] ");
            if (previous.Failed) builder.Append("失败  ");
            builder.Append(line);
        }
        foreach (var entry in entries)
        {
            if (fold && previous != null && !entry.Writing && !entry.Failed && !previous.Writing && !previous.Failed &&
                previous.Address == entry.Address && previous.Type == entry.Type && previous.Result == entry.Result)
            {
                repeats++;
                continue;
            }
            Flush();
            previous = entry;
            repeats = 1;
        }
        Flush();
        return builder.ToString();
    }

    public void ResetTiming()
    {
        Count = 0;
        min = max = total = 0;
    }

    public void Clear()
    {
        entries.Clear();
        Last = null;
        characters = 0;
        ResetTiming();
    }
}
