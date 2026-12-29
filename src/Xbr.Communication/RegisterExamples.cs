using System.Globalization;
using System.Text.Json;

namespace Xbr.Communication;

/// <summary>Short C# calls using a caller-supplied, already connected HSL client named device.</summary>
public static class RegisterExamples
{
    public static string Read(string address, string type, ushort length, string? encoding)
    {
        var target = Quote(address);
        var call = type switch
        {
            "S7 STRING" => $"ReadString({target}, System.Text.Encoding.UTF8)",
            "String" => $"ReadString({target}, {length}, {EncodingName(encoding)})",
            "Hex" => $"Read({target}, {length})",
            "Byte" when length == 1 => $"ReadByte({target})",
            "Byte" => $"Read({target}, {length})",
            "Bool" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64" or "Float" or "Double"
                => $"Read{type}({target}, {length})",
            _ => throw new NotSupportedException(type)
        };
        return Preamble(encoding) + $"var read = device.{call};\nif (!read.IsSuccess) throw new System.IO.IOException(read.Message);\nvar data = read.Content;";
    }

    public static string Write(string address, string type, string text, string? encoding)
    {
        var argument = DeviceValues.ParseWriteValue(type, text);
        if (argument is Array { Length: > 512 } || argument is string { Length: > 4096 })
            return "// 写入数据较长，此处不展开示例。";
        var suffix = argument is string && encoding != "ASCII" ? ", " + EncodingName(encoding) : "";
        return Preamble(encoding) + $"var write = device.Write({Quote(address)}, {Argument(argument)}{suffix});\nif (!write.IsSuccess) throw new System.IO.IOException(write.Message);";
    }

    private static string Preamble(string? encoding) => encoding is "ANSI" or "GB2312"
        ? "System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);\n" : "";

    private static string EncodingName(string? value) => value switch
    {
        "Unicode-big" => "System.Text.Encoding.BigEndianUnicode",
        "ANSI" or "GB2312" => $"System.Text.Encoding.GetEncoding({DeviceValues.StringEncoding(value).CodePage})",
        "Unicode" or "ASCII" or "UTF32" => "System.Text.Encoding." + value,
        null or "UTF8" => "System.Text.Encoding.UTF8",
        _ => throw new NotSupportedException(value)
    };

    private static string Quote(string value) => JsonSerializer.Serialize(value, Quoted);

    private static readonly JsonSerializerOptions Quoted = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Argument(object value)
    {
        if (value is string str) return Quote(str);
        if (value is Array items)
            return $"new {Alias(items.GetType().GetElementType()!)}[] {{ {string.Join(", ", items.Cast<object>().Select(x => Number(x, false)))} }}";
        return Number(value, true);
    }

    private static string Alias(Type type) => Type.GetTypeCode(type) switch
    {
        TypeCode.Boolean => "bool",
        TypeCode.Byte => "byte",
        TypeCode.Int16 => "short",
        TypeCode.UInt16 => "ushort",
        TypeCode.Int32 => "int",
        TypeCode.UInt32 => "uint",
        TypeCode.Int64 => "long",
        TypeCode.UInt64 => "ulong",
        TypeCode.Single => "float",
        TypeCode.Double => "double",
        _ => throw new NotSupportedException(type.Name)
    };

    private static string Number(object value, bool cast)
    {
        if (value is bool flag) return flag ? "true" : "false";
        var number = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        if (number is "Infinity" or "-Infinity" or "NaN")
            return Alias(value.GetType()) + "." + (number == "Infinity" ? "PositiveInfinity" : number == "-Infinity" ? "NegativeInfinity" : "NaN");
        return value switch
        {
            byte or short or ushort when cast => $"({Alias(value.GetType())}){number}",
            uint => number + "U",
            long => number + "L",
            ulong => number + "UL",
            float => number + "F",
            double => number + "D",
            _ => number
        };
    }
}
