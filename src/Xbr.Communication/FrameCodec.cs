using HslCommunication.BasicFramework;
using HslCommunication.Serial;
using Newtonsoft.Json;
using System.Text.RegularExpressions;

namespace Xbr.Communication;

public record SendStep(byte[] Payload, int DelayBefore);
public record CheckPreset(string Name, string Purpose, string Encoding, string Input, int Left, int Right);

public static class FrameCodec
{
    public static readonly string[] Encodings = ["Hex", "ASCII", "Unicode", "UTF8", "GB2312", "ANSI", "UTF32", "Unicode-big"];
    public static readonly string[] Endings = ["无", @"\r", @"\n", @"\r\n", "CRC16"];

    public static byte[] Encode(string text, string format, string ending = "无")
    {
        if (text.Length == 0) throw new ArgumentException("发送内容为空。");
        var bytes = format switch
        {
            "Hex" => DataConversion.ParseHex(text),
            "ASCII" => SoftBasic.GetFromAsciiStringRender(text),
            _ => DeviceValues.StringEncoding(format).GetBytes(text)
        };
        byte[] message = ending switch
        {
            "无" => bytes,
            @"\r" => [.. bytes, 13],
            @"\n" => [.. bytes, 10],
            @"\r\n" => [.. bytes, 13, 10],
            "CRC16" => SoftCRC16.CRC16(bytes),
            _ => throw new ArgumentException("请选择结束符。")
        };
        if (message.Length is < 1 or > 65507) throw new ArgumentException("单次发送限 1 到 65,507 个字节。");
        return message;
    }

    public static string Decode(byte[] data, string format) => format switch
    {
        "Hex" => SoftBasic.ByteToHexString(data, ' '),
        "ASCII" => SoftBasic.GetAsciiStringRender(data),
        _ => DeviceValues.StringEncoding(format).GetString(data)
    };

    public static SendStep[] Plan(string input, string encoding, string ending)
    {
        var parts = Regex.Split(input, @"(?m)^[ \t]*<sleep=(\d+)>[ \t]*\r?(?:\n|$)");
        if (parts.Length > 127) throw new ArgumentException("单次发送最多分为 64 段。");
        var result = new List<SendStep>();
        int delay = 0;
        for (int i = 0; i < parts.Length; i += 2)
        {
            var text = i + 1 < parts.Length ? parts[i].TrimEnd('\r', '\n') : parts[i];
            if (i > 0)
            {
                if (!int.TryParse(parts[i - 1], out delay) || delay > 60000)
                    throw new ArgumentException("分段延时必须为 0 至 60,000 ms。");
            }
            if (text.Length == 0 && i == 0) continue;
            result.Add(new(Encode(text, encoding, ending), delay));
        }
        if (result.Count == 0) throw new ArgumentException("请输入发送内容。");
        return result.ToArray();
    }

    public static readonly CheckPreset[] Checks = [
        new("CRC16", "Modbus RTU", "Hex", "01 03 00 00 00 01", 0, 2),
        new("FCS", "Omron HostLink", "ASCII", @"@00FA00000000001018200000000017C*\0D", 0, 4),
        new("ACC", "Melsec FX Links", "ASCII", @"\0500FFWR0D0100012B", 1, 2),
        new("LRC", "Modbus ASCII", "Hex", "01 03 00 64 00 01 97", 0, 1)
    ];

    // The ranges below follow HslDebug/FormCheck. The tail count includes a received checksum.
    public static ConversionResult Check(string input, bool ascii, int mode, string polynomial, string fill, string skipHead, string skipTail, bool verify)
    {
        byte[] data = Encode(input, ascii ? "ASCII" : "Hex");
        string source = (ascii ? "SoftBasic.GetFromAsciiStringRender(" : "SoftBasic.HexStringToBytes(") + JsonConvert.SerializeObject(input) + ")";
        var name = Checks[mode].Name;
        string code = "var source = " + source + ";\n";
        byte[] checksum;
        bool? valid = null;
        if (mode == 0)
        {
            byte[] p = DataConversion.ParseHex(polynomial), f = DataConversion.ParseHex(fill);
            if (p.Length != 2 || f.Length != 2) throw new ArgumentException("多项式和填充因子需要各 2 字节。");
            int count = data.Length - (verify ? 2 : 0);
            if (count < 1) throw new ArgumentException("请在校验时包含数据和末尾 2 字节 CRC。");
            checksum = SoftCRC16.CRC16Only(data, 0, count, p[0], p[1], f[0], f[1]);
            code += $"var value = SoftCRC16.CRC16Only(source, 0, {count}, {p[0]}, {p[1]}, {f[0]}, {f[1]});";
            if (verify) valid = data.AsSpan(count).SequenceEqual(checksum);
        }
        else
        {
            int left = int.Parse(skipHead), right = int.Parse(skipTail);
            if (left < 0 || right < 0 || (long)left + right >= data.Length) throw new ArgumentException("去掉头尾后至少需要 1 字节。");
            if (verify && right < (mode == 3 ? 1 : 2)) throw new ArgumentException("尾部字节数需要包含校验字段。");
            checksum = mode switch
            {
                1 => SoftLRC.CalculateFcs(data, left, right),
                2 => [(byte)SoftLRC.CalculateAcc(data, left, right)],
                _ => [SoftLRC.LRC(data, left, right)]
            };
            string method = mode == 1 ? "CalculateFcs" : mode == 2 ? "CalculateAcc" : "LRC";
            code += $"var value = SoftLRC.{method}(source, {left}, {right});";
            if (verify)
                valid = mode == 2 ? SoftLRC.CalculateAccAndCheck(data, left, right)
                    : data.AsSpan(data.Length - right, checksum.Length).SequenceEqual(checksum);
        }
        var status = valid is null ? "计算完成" : valid.Value ? "校验通过" : "校验不通过";
        string rendered = $"Hex     {Decode(checksum, "Hex")}\nASCII   {Decode(checksum, "ASCII")}";
        if (mode == 0 && !verify) rendered += $"\n\n完整报文\n{Decode([.. data, .. checksum], "Hex")}";
        return new(rendered, $"{name}   ·   {status}", checksum, code);
    }
}
