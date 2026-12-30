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
        LsCpuBenchClient.RequireInt16(device, type);
        S7Training.ValidateType(device, address, type);
        if (count == 0) throw new ArgumentException("长度必须大于零。");
        return type switch
        {
            "S7 STRING" when device is SiemensS7Net s7 => Format(s7.ReadString(address, Encoding.UTF8)),
            "Bool" when count == 1 && device is HslCommunication.Profinet.AllenBradley.AllenBradleySLCNet =>
                Format(device.ReadBool(address)),
            "Bool" => Format(device.ReadBool(address, count)),
            "Byte" when count == 1 => Format(ReadByte(device, address)),
            "Byte" => Format(device.Read(address, count)),
            "Int16" => Format(device.ReadInt16(address, count)),
            "UInt16" => Format(device.ReadUInt16(address, count)),
            "Int32" => Format(device.ReadInt32(address, count)),
            "UInt32" => Format(device.ReadUInt32(address, count)),
            "Int64" => Format(device.ReadInt64(address, count)),
            "UInt64" => Format(device.ReadUInt64(address, count)),
            "Float" => Format(device.ReadFloat(address, count)),
            "Double" => Format(device.ReadDouble(address, count)),
            "String" when device is SiemensWebApi or SiemensApiBench => Format(device.ReadString(address, count)),
            "String" => Format(device.ReadString(address, count, StringEncoding(encoding))),
            "Hex" => Convert.ToHexString(Value(device.Read(address, count))),
            _ => throw new NotSupportedException(type)
        };
    }

    public static void Write(IReadWriteNet device, string address, string type, string text, string? encoding = null)
    {
        LsCpuBenchClient.RequireInt16(device, type);
        S7Training.ValidateType(device, address, type);
        if (type != "Double" && DltMeter.Handles(device)) DltMeter.RequireNumeric();
        var value = ParseWriteValue(type, text);
        if (DltMeter.Handles(device))
        {
            DltMeter.Write(device, address, value is double[] values ? values : [(double)value]);
            return;
        }
        // Preserve the default ASCII overload, including HSL's per-protocol string handling.
        OperateResult result = value switch
        {
            string str when device is SiemensWebApi or SiemensApiBench => device.Write(address, str),
            string str => encoding == "ASCII" ? device.Write(address, str) : device.Write(address, str, StringEncoding(encoding)),
            byte n => WriteSingleByte(device, address, n),
            byte[] bytes => device.Write(address, bytes),
            bool n => device.Write(address, n),
            bool[] a => device.Write(address, a),
            short n => device.Write(address, n),
            short[] a => device.Write(address, a),
            ushort n => device.Write(address, n),
            ushort[] a => device.Write(address, a),
            int n => device.Write(address, n),
            int[] a => device.Write(address, a),
            uint n => device.Write(address, n),
            uint[] a => device.Write(address, a),
            long n => device.Write(address, n),
            long[] a => device.Write(address, a),
            ulong n => device.Write(address, n),
            ulong[] a => device.Write(address, a),
            float n => device.Write(address, n),
            float[] a => device.Write(address, a),
            double n => device.Write(address, n),
            double[] a => device.Write(address, a),
            _ => throw new NotSupportedException(type)
        };
        Check(result);
    }

    private static OperateResult<byte> ReadByte(IReadWriteNet device, string address)
    {
        var method = ByteReader(device) ?? throw new NotSupportedException("当前协议不支持读取单个 byte。");
        return (OperateResult<byte>)method.Invoke(device, [address])!;
    }

    private static OperateResult WriteSingleByte(IReadWriteNet device, string address, byte value)
    {
        var method = ByteWriter(device) ?? throw new NotSupportedException("当前协议不支持写入单个 byte。");
        return (OperateResult)method.Invoke(device, [address, value])!;
    }

    internal static System.Reflection.MethodInfo? ByteReader(IReadWriteNet? device)
        => device?.GetType().GetMethod("ReadByte", [typeof(string)]) is { } method
           && method.ReturnType == typeof(OperateResult<byte>) ? method : null;

    internal static System.Reflection.MethodInfo? ByteWriter(IReadWriteNet? device)
        => device?.GetType().GetMethod("Write", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.ExactBinding, null, [typeof(string), typeof(byte)], null);

    internal static object ParseWriteValue(string type, string text)
    {
        if (type is "String" or "S7 STRING") return text;
        if (type == "Hex")
        {
            var bytes = Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
            if (bytes.Length == 0) throw new FormatException("请输入十六进制字节。");
            return bytes;
        }
        var token = text.Trim();
        bool array = token.StartsWith('[') || token.Contains(',');
        if (token.StartsWith('[') != token.EndsWith(']')) throw new FormatException("数组应使用成对的方括号。");
        var parts = array ? Expand(token, type != "Bool") : [];
        T[] Numbers<T>() where T : INumberBase<T> => parts.Select(Number<T>).ToArray();
        return type switch
        {
            "Bool" => array ? parts.Select(item => BooleanValue(item, true)).ToArray() : BooleanValue(token, false),
            "Byte" => array ? Numbers<byte>() : Number<byte>(token),
            "Int16" => array ? Numbers<short>() : Number<short>(token),
            "UInt16" => array ? Numbers<ushort>() : Number<ushort>(token),
            "Int32" => array ? Numbers<int>() : Number<int>(token),
            "UInt32" => array ? Numbers<uint>() : Number<uint>(token),
            "Int64" => array ? Numbers<long>() : Number<long>(token),
            "UInt64" => array ? Numbers<ulong>() : Number<ulong>(token),
            "Float" => array ? Numbers<float>() : Number<float>(token),
            "Double" => array ? Numbers<double>() : Number<double>(token),
            _ => throw new NotSupportedException(type)
        };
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
