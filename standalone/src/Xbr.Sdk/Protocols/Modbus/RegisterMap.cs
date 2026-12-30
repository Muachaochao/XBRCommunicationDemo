using System.Globalization;

namespace Xbr.Protocols.Modbus;

/// <summary>Optional PLC word alias. Raw protocol addresses and HR: addresses remain available.</summary>
public sealed record RegisterMap
{
    public string Prefix { get; }
    public int Offset { get; }
    public int Length { get; }

    public RegisterMap(string prefix, int offset = 0, int? length = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        if (prefix.Length > 8 || !prefix.All(char.IsAsciiLetter)) throw new ArgumentException("Use 1–8 Latin letters.", nameof(prefix));
        if (offset is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(offset));
        if (length < 1 || length > 65536 - offset) throw new ArgumentOutOfRangeException(nameof(length));
        Prefix = prefix.ToUpperInvariant();
        Offset = offset;
        Length = length ?? (65536 - offset);
    }

    internal int? Map(string address, int count)
    {
        if (!address.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || address.Contains(':')) return null;
        if (!int.TryParse(address.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            throw new FormatException("Expected a decimal PLC word index.");
        if (count < 1 || index > Length - count) throw new ArgumentOutOfRangeException(nameof(address));
        return Offset + index;
    }
}
