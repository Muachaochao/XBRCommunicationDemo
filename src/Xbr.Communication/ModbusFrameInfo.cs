using System.Buffers.Binary;
using System.Text;

namespace Xbr.Communication;

// Interpret each Modbus application frame independently. TCP and UDP use
// the same MBAP layout. Do not infer a matching request from arrival order.
public static class ModbusFrameInfo
{
    public static string Describe(string hex, bool request)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length > 3 * 4096) return "";
        var buffer = new StringBuilder(hex.Length);
        foreach (var c in hex)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (!char.IsAsciiHexDigit(c)) return "";
            buffer.Append(c);
        }
        if (buffer.Length < 16 || buffer.Length % 2 != 0) return "";
        return Decode(Convert.FromHexString(buffer.ToString()), request);
    }

    // Offer a payload shortcut only when the complete, supported ADU is present.
    // A quantity or an address echoed by a write response is not register data.
    public static int DataOffset(string hex, bool request)
    {
        if (Describe(hex, request).Length == 0) return -1;
        var data = Convert.FromHexString(string.Concat(hex.Where(c => !char.IsWhiteSpace(c))));
        return data[7] switch
        {
            1 or 2 when !request && data[8] > 0 => 9,
            3 or 4 or 23 when !request && data[8] > 0 && data[8] % 2 == 0 => 9,
            5 or 6 when data.Length == 12 => 10,
            15 when request && data.Length > 13 && data[12] == (data[10] * 256 + data[11] + 7) / 8 => 13,
            16 when request && data.Length > 13 && data[12] == (data[10] * 256 + data[11]) * 2 => 13,
            23 when request && data.Length > 17 && data[16] == (data[14] * 256 + data[15]) * 2 => 17,
            _ => -1
        };
    }

    private static string Decode(byte[] frame, bool request)
    {
        int Word(int offset) => BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(offset));
        if (Word(2) != 0 || Word(4) < 2 || frame.Length != Word(4) + 6) return "";
        int function = frame[7] & 0x7f;
        string action = function switch
        {
            1 => "读线圈",
            2 => "读离散输入",
            3 => "读保持寄存器",
            4 => "读输入寄存器",
            5 => "写单线圈",
            6 => "写单寄存器",
            15 => "写多线圈",
            16 => "写多寄存器",
            22 => "掩码写寄存器",
            23 => "读写多个寄存器",
            _ => ""
        };
        if (action.Length == 0) return "";
        string title = $"事务 {Word(0)}    站号 {frame[6]}    FC{function:D2} {action}";
        if ((frame[7] & 0x80) != 0)
        {
            if (request || frame.Length != 9) return "";
            string cause = frame[8] switch { 1 => "非法功能", 2 => "非法数据地址", 3 => "非法数据值", 4 => "设备故障", 5 => "确认", 6 => "设备忙", 8 => "存储奇偶校验错误", 10 => "网关路径不可用", 11 => "目标设备未响应", _ => "设备返回异常" };
            return $"{title}    异常 0x{frame[8]:X2} {cause}";
        }
        if (!request && function is 1 or 2 or 3 or 4 or 23)
        {
            if (frame.Length < 9 || frame.Length != 9 + frame[8]) return "";
            return title + $"    返回 {frame[8]} B";
        }
        if (frame.Length < 12) return "";
        string address = title + $"    地址 {Word(8)}";
        if (function == 5 && frame.Length == 12) return address + (Word(10) switch { 0 => "    关", 0xff00 => "    开", _ => $"    0x{Word(10):X4}" });
        if (function == 6 && frame.Length == 12) return address + $"    值 {Word(10)} / 0x{Word(10):X4}";
        if (function == 22 && frame.Length == 14) return address + $"    AND {Word(10):X4}    OR {Word(12):X4}";
        if (function == 23 && frame.Length >= 17 && frame.Length == 17 + frame[16]) return title + $"    读 {Word(8)} × {Word(10)}    写 {Word(12)} × {Word(14)}";
        if (function is 1 or 2 or 3 or 4 && frame.Length == 12 ||
           function is 15 or 16 && (request ? frame.Length >= 13 && frame.Length == 13 + frame[12] : frame.Length == 12))
            return address + $"    数量 {Word(10)}";
        return "";
    }
}
