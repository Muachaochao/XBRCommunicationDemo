using System.Globalization;
using System.Text.RegularExpressions;

namespace Xbr.Communication;

/// <summary>HSL's {first:last} changes one integer at a time. Bracketed arrays remain a single write.</summary>
public sealed class RepeatedValue
{
    private readonly string source;
    private readonly (int Start, int End)? range;

    public RepeatedValue(string type, string text)
    {
        source = text;
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("请先填写要定时写入的值。");
        if (type is not ("String" or "S7 STRING" or "Hex") &&
            Regex.Match(text.Trim(), @"^\{(-?[0-9]+):(-?[0-9]+)\}$", RegexOptions.CultureInvariant) is { Success: true } match)
        {
            int start = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int end = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            // Reject an out-of-range endpoint before the first device write.
            _ = DeviceValues.ParseWriteValue(type, start.ToString(CultureInfo.InvariantCulture));
            _ = DeviceValues.ParseWriteValue(type, end.ToString(CultureInfo.InvariantCulture));
            range = (start, end);
        }
        else _ = DeviceValues.ParseWriteValue(type, text);
    }

    public string At(long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (range is not { } pair) return source;
        var span = (long)pair.End - pair.Start;
        long current = pair.Start + Math.Sign(span) * (index % (Math.Abs(span) + 1));
        return current.ToString(CultureInfo.InvariantCulture);
    }
}
