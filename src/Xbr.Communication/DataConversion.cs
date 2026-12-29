using HslCommunication.BasicFramework;
using HslCommunication.Core;
using Newtonsoft.Json;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Xml.Linq;

namespace Xbr.Communication;

public sealed record ConversionResult(string Text, string Summary, byte[]? Bytes = null, string Code = "");

// FormByteTransfer uses HSL RegularByteTransform for both 16-bit word order and longer types.
public static class DataConversion
{
    public const int FileLimit = 1024 * 1024;
    public static readonly string[] Types = [
        "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float", "Double",
        "ASCII", "Unicode", "UTF8", "UTF32", "ANSI", "GB2312", "Unicode-big", "Base64", "时间 · 秒", "时间 · 毫秒", "XML", "JSON"
    ];

    public static bool IsText(string type) => type is "ASCII" or "Unicode" or "UTF8" or "UTF32" or "ANSI" or "GB2312" or "Unicode-big";

    public static byte[] ParseHex(string value)
    {
        var hex = value.Replace("0x", "", StringComparison.OrdinalIgnoreCase);
        var input = string.Concat(hex.Where(c => !char.IsWhiteSpace(c) && c is not '-' and not ',' and not ':'));
        if (input.Length < 2 || input.Length % 2 != 0 || !input.All(char.IsAsciiHexDigit))
            throw new FormatException("请输入成对的十六进制字节，例如 78 56 34 12。");
        return Convert.FromHexString(input);
    }

    public static ConversionResult FormatBytes(byte[] buffer, bool base64 = false)
    {
        if (buffer.Length > FileLimit) throw new ArgumentException("数据超过 1 MiB。");
        var value = base64 ? Convert.ToBase64String(buffer) : SoftBasic.ByteToHexString(buffer, ' ', 32);
        return new(value.TrimEnd(), $"{buffer.Length:N0} 字节   ·   {(base64 ? "Base64" : "Hex")}", buffer);
    }

    public static ConversionResult ConvertValue(string operation, string text, string type, string order, bool reverse, string epoch)
    {
        if (text.Length == 0) throw new ArgumentException("请输入要转换的内容。");
        if (text.Length > FileLimit * 4) throw new ArgumentException("输入内容过长。");
        var encoding = IsText(type) ? DeviceValues.StringEncoding(type) : Encoding.UTF8;
        var transform = new RegularByteTransform(Enum.Parse<DataFormat>(order));
        if (operation == "url") return new(SoftBasic.UrlEncode(text, encoding), "URL 编码   ·   " + encoding.WebName);
        if (operation == "unurl") return new(SoftBasic.UrlDecode(text, encoding), "URL 解码   ·   " + encoding.WebName);
        if (operation == "deflate")
        {
            using var output = new MemoryStream();
            using (var writer = new DeflateStream(output, CompressionLevel.Optimal, true))
                writer.Write(Encoding.UTF8.GetBytes(text));
            return FormatBytes(output.ToArray());
        }
        if (operation == "inflate")
        {
            using var input = new MemoryStream(ParseHex(text));
            using var reader = new DeflateStream(input, CompressionMode.Decompress);
            var buffer = new byte[FileLimit + 1];
            int count = reader.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (count > FileLimit) throw new ArgumentException("解压后内容超过 1 MiB。");
            return new(Encoding.UTF8.GetString(buffer, 0, count), $"解压得到 {count:N0} 字节", buffer[..count]);
        }
        if (operation is not ("forward" or "reverse")) throw new ArgumentException("请选择转换方向。");
        bool forward = operation == "forward";
        if (type.StartsWith("时间"))
        {
            var start = DateTime.Parse(epoch, CultureInfo.InvariantCulture);
            bool ms = type.EndsWith("毫秒");
            if (forward)
            {
                var duration = double.Parse(text, CultureInfo.InvariantCulture);
                var stamp = ms ? start.AddMilliseconds(duration) : start.AddSeconds(duration);
                return new(stamp.ToString(ms ? "yyyy-MM-dd HH:mm:ss.fff" : "yyyy-MM-dd HH:mm:ss"), type);
            }
            var span = DateTime.Parse(text, CultureInfo.InvariantCulture) - start;
            return new((ms ? span.TotalMilliseconds : span.TotalSeconds).ToString(CultureInfo.InvariantCulture), type);
        }
        if (type == "JSON")
        {
            return forward
                ? new(JsonConvert.SerializeObject(text), "JSON 字符串转义")
                : new(JsonConvert.DeserializeObject<string>(text) ?? "", "JSON 字符串还原");
        }
        if (type == "XML")
        {
            if (forward)
            {
                string attribute = new XAttribute("B", text).ToString();
                return new(attribute[3..^1], "XML 属性转义");
            }
            if (text.Contains('"') || text.Contains('<')) throw new FormatException("请输入已转义的 XML 属性值。");
            return new(XElement.Parse($"<A B=\"{text}\"/>").Attribute("B")!.Value, "XML 属性还原");
        }

        if (forward)
        {
            T[] Numbers<T>() where T : INumberBase<T>
            {
                var token = text.Trim();
                if (token.StartsWith('[') != token.EndsWith(']')) throw new FormatException("数组应使用成对的方括号。");
                return DeviceValues.Expand(token, true).Select(DeviceValues.Number<T>).ToArray();
            }
            var data = type switch
            {
                "Byte" => Numbers<byte>(),
                "Int16" => transform.TransByte(Numbers<short>()),
                "UInt16" => transform.TransByte(Numbers<ushort>()),
                "Int32" => transform.TransByte(Numbers<int>()),
                "UInt32" => transform.TransByte(Numbers<uint>()),
                "Int64" => transform.TransByte(Numbers<long>()),
                "UInt64" => transform.TransByte(Numbers<ulong>()),
                "Float" => transform.TransByte(Numbers<float>()),
                "Double" => transform.TransByte(Numbers<double>()),
                "Base64" => Convert.FromBase64String(text),
                _ when IsText(type) => encoding.GetBytes(text),
                _ => throw new NotSupportedException(type)
            };
            if (reverse && IsText(type)) data = SoftBasic.BytesReverseByWord(data);
            return FormatBytes(data);
        }

        var bytes = ParseHex(text);
        if (bytes.Length > FileLimit) throw new ArgumentException("数据超过 1 MiB。");
        if (type == "Base64") return FormatBytes(bytes, true);
        if (IsText(type))
        {
            var raw = reverse ? SoftBasic.BytesReverseByWord(bytes) : bytes;
            return new(encoding.GetString(raw), $"{bytes.Length:N0} 字节   ·   {type}", bytes);
        }
        int width = type switch { "Byte" => 1, "Int16" or "UInt16" => 2, "Int32" or "UInt32" or "Float" => 4, _ => 8 };
        int length = bytes.Length / width;
        if (bytes.Length % width != 0) throw new ArgumentException($"{type} 需要 {width} 字节的整数倍，当前有 {bytes.Length} 字节。");
        static string Render<T>(T[] values) => values.Length == 1 ? Convert.ToString(values[0], CultureInfo.InvariantCulture)!
            : "[" + string.Join(",", values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))) + "]";
        string answer = type switch
        {
            "Byte" => Render(bytes),
            "Int16" => Render(transform.TransInt16(bytes, 0, length)),
            "UInt16" => Render(transform.TransUInt16(bytes, 0, length)),
            "Int32" => Render(transform.TransInt32(bytes, 0, length)),
            "UInt32" => Render(transform.TransUInt32(bytes, 0, length)),
            "Int64" => Render(transform.TransInt64(bytes, 0, length)),
            "UInt64" => Render(transform.TransUInt64(bytes, 0, length)),
            "Float" => Render(transform.TransSingle(bytes, 0, length)),
            "Double" => Render(transform.TransDouble(bytes, 0, length)),
            _ => throw new NotSupportedException(type)
        };
        return new(answer, $"{bytes.Length:N0} 字节   ·   {length:N0} 个 {type}   ·   {order}", bytes);
    }
}
