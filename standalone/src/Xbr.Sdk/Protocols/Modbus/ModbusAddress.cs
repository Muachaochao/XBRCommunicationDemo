using System.Globalization;

namespace Xbr.Protocols.Modbus;

internal readonly record struct ModbusAddress(int Offset, byte Unit, byte Function)
{
    public static ModbusAddress Parse(string text, int count, byte unit, byte function, bool oneBased)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var tokens = text.Split(';', StringSplitOptions.TrimEntries);
        bool unitSet = false, functionSet = false;
        for (int i = 0; i < tokens.Length - 1; i++)
        {
            string token = tokens[i];
            if (!unitSet && token.StartsWith("s=", StringComparison.OrdinalIgnoreCase))
            {
                unit = checked((byte)Number(token[2..]));
                unitSet = true;
            }
            else if (!functionSet && token.StartsWith("x=", StringComparison.OrdinalIgnoreCase))
            {
                function = checked((byte)Number(token[2..]));
                functionSet = true;
            }
            else throw new FormatException("Expected a unit (s=) or function (x=) prefix.");
        }
        string raw = tokens[^1];
        int colon = raw.IndexOf(':');
        if (colon >= 0)
        {
            if (functionSet) throw new FormatException("Use either an area or a function code.");
            function = raw[..colon].ToUpperInvariant() switch
            {
                "C" or "CO" => 1, "DI" => 2, "HR" => 3, "IR" => 4,
                _ => throw new FormatException("Expected C, DI, HR or IR.")
            };
            raw = raw[(colon + 1)..];
        }
        int offset = Number(raw) - (oneBased ? 1 : 0);
        if (count is < 1 or > 65536 || offset < 0 || offset > 65536 - count)
            throw new ArgumentOutOfRangeException(nameof(text), "The complete range must fit in the 16-bit address space.");
        return new(offset, unit, function);
    }

    private static int Number(string raw)
    {
        bool hex = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(hex ? raw.AsSpan(2) : raw.AsSpan(), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out int number) || number is < 0 or > 65536)
            throw new FormatException("Expected a decimal or 0x-prefixed address.");
        return number;
    }
}
