using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Profinet.Siemens;

namespace Xbr.Communication;

internal static class DeviceValues
{
    public static string Read(IReadWriteNet device, string address, string type, ushort count, string? encoding = null)
    {
        if (count == 0) throw new ArgumentException("长度必须大于零。");
        return type switch
        {
            "S7 STRING" when device is SiemensS7Net s7 => Format(s7.ReadString(address, Encoding.UTF8)),
            "Bool" => Format(device.ReadBool(address, count)),
            "Int16" => Format(device.ReadInt16(address, count)),
            "UInt16" => Format(device.ReadUInt16(address, count)),
            "Int32" => Format(device.ReadInt32(address, count)),
            "UInt32" => Format(device.ReadUInt32(address, count)),
            "Int64" => Format(device.ReadInt64(address, count)),
            "UInt64" => Format(device.ReadUInt64(address, count)),
            "Float" => Format(device.ReadFloat(address, count)),
            "Double" => Format(device.ReadDouble(address, count)),
            "String" => Format(device.ReadString(address, count, StringEncoding(encoding))),
            "Hex" => Convert.ToHexString(Value(device.Read(address, count))),
            _ => throw new NotSupportedException(type)
        };
    }

    public static void Write(IReadWriteNet device, string address, string type, string text, string? encoding = null)
    {
        if (type != "Double" && DltMeter.Handles(device)) DltMeter.RequireNumeric();
        // The WinForms string button uses the default HSL overload for ASCII writes.
        if (type is "String" or "S7 STRING")
        {
            Check(encoding == "ASCII" ? device.Write(address, text) : device.Write(address, text, StringEncoding(encoding)));
            return;
        }
        if (type == "Hex")
        {
            var bytes = Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
            if (bytes.Length == 0) throw new FormatException("请输入十六进制字节。");
            Check(device.Write(address, bytes));
            return;
        }
        var token = text.Trim();
        bool array = token.StartsWith('[') || token.Contains(',');
        if (token.StartsWith('[') != token.EndsWith(']')) throw new FormatException("数组应使用成对的方括号。");
        var parts = array ? Expand(token, type != "Bool") : [];
        T[] Numbers<T>() where T : INumberBase<T> => parts.Select(Number<T>).ToArray();
        if (DltMeter.Handles(device))
        {
            DltMeter.Write(device, address, array ? Numbers<double>() : [Number<double>(token)]);
            return;
        }
        OperateResult result = type switch
        {
            "Bool" => array ? device.Write(address, parts.Select(item => BooleanValue(item, true)).ToArray()) : device.Write(address, BooleanValue(token, false)),
            "Int16" => array ? device.Write(address, Numbers<short>()) : device.Write(address, Number<short>(token)),
            "UInt16" => array ? device.Write(address, Numbers<ushort>()) : device.Write(address, Number<ushort>(token)),
            "Int32" => array ? device.Write(address, Numbers<int>()) : device.Write(address, Number<int>(token)),
            "UInt32" => array ? device.Write(address, Numbers<uint>()) : device.Write(address, Number<uint>(token)),
            "Int64" => array ? device.Write(address, Numbers<long>()) : device.Write(address, Number<long>(token)),
            "UInt64" => array ? device.Write(address, Numbers<ulong>()) : device.Write(address, Number<ulong>(token)),
            "Float" => array ? device.Write(address, Numbers<float>()) : device.Write(address, Number<float>(token)),
            "Double" => array ? device.Write(address, Numbers<double>()) : device.Write(address, Number<double>(token)),
            _ => throw new NotSupportedException(type)
        };
        Check(result);
    }

    internal static Encoding StringEncoding(string? encoding) => encoding switch
    {
        null => Encoding.UTF8,
        "Unicode" => Encoding.Unicode,
        "Unicode-big" => Encoding.BigEndianUnicode,
        "UTF32" => Encoding.UTF32,
        _ => MonitoredDevice.GetEncoding(encoding)
    };

    private static bool BooleanValue(string value, bool inArray) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        "on" when inArray => true,
        "off" when inArray => false,
        _ => throw new FormatException("单值请用 1、0、True 或 False。On 和 Off 仅用于布尔数组。")
    };

    internal static T Number<T>(string value) where T : INumberBase<T>
    {
        if (typeof(T) == typeof(float) || typeof(T) == typeof(double))
            return T.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? T.Parse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : T.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    // The original read/write control accepts [from:to] and [value*count].
    // Check the range length before expanding so malformed input cannot exhaust memory.
    internal static string[] Expand(string token, bool numeric)
    {
        var match = numeric ? Regex.Match(token, @"^\[(-?[0-9]+)([:*])(-?[0-9]+)\]$", RegexOptions.CultureInvariant) : Match.Empty;
        if (!match.Success)
        {
            var list = token.Trim('[', ']').Split(',', StringSplitOptions.TrimEntries);
            if (list.Length > ushort.MaxValue || list.Any(string.IsNullOrEmpty))
                throw new ArgumentException("请填写 1 至 65535 个非空数组元素。");
            return list;
        }
        var start = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var end = long.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var repeat = match.Groups[2].Value == "*";
        decimal length = repeat ? end : Math.Abs((decimal)end - start) + 1;
        if (length < 1 || length > ushort.MaxValue) throw new ArgumentException("数组长度必须为 1 至 65535。");
        int delta = repeat ? 0 : start < end ? 1 : -1;
        return Enumerable.Range(0, (int)length).Select(i => (start + delta * i).ToString(CultureInfo.InvariantCulture)).ToArray();
    }

    public static void Check(OperateResult result) { if (!result.IsSuccess) throw new HslOperationException(result.ErrorCode, result.Message); }
    private static T Value<T>(OperateResult<T> result) { Check(result); return result.Content; }
    private static string Format<T>(OperateResult<T> result)
    {
        var value = Value(result);
        return value is Array array ? string.Join(", ", array.Cast<object>().Select(item => Convert.ToString(item, CultureInfo.InvariantCulture))) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }
}
