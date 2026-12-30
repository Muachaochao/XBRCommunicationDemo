using System.Buffers.Binary;
using System.Globalization;

namespace Xbr.Communication;

public readonly record struct KnxGroup(ushort Offset)
{
    public short Signed => unchecked((short)Offset);
    public int OriginalNumber => Signed + 1;
    public int Number => Offset + 1;
    public string Path => $"{Offset >> 11}\\{(Offset >> 8) & 7}\\{Offset & 255}";
    public string Slashes => Path.Replace('\\', '/');
    public static KnxGroup Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        char separator = text.Contains('\\') ? '\\' : '/';
        string[] parts = text.Split(separator, StringSplitOptions.TrimEntries);
        static bool ParsePart(string part, int max, out int value) =>
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= max;
        if (parts.Length != 3 || !ParsePart(parts[0], 31, out int high) || !ParsePart(parts[1], 7, out int middle)
            || !ParsePart(parts[2], 255, out int low))
            throw new ArgumentException(@"请输入三级组地址，如 1\1\1 或 1/1/1。范围为 0–31、0–7、0–255。");
        return new((ushort)((high << 11) | (middle << 8) | low));
    }
    public static bool Switch(string text) => text.Trim() switch
    {
        "1" => true, "0" => false, _ => throw new ArgumentException("开关量只能写入 0 或 1。")
    };
}

public sealed record KnxReading(DateTimeOffset Time, KnxGroup Group, byte Length, byte Value, string Data)
{
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Address => Group.Path;
    public ushort Register => Group.Offset;
}

public sealed record KnxFrame(DateTimeOffset Time, bool Sent, string Kind, string Hex)
{
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Direction => Sent ? "TX" : "RX";
}

internal static class KnxWire
{
    internal const ushort Connect = 0x0205, Connected = 0x0206, Keep = 0x0207, Kept = 0x0208,
        Disconnect = 0x0209, Disconnected = 0x020a, Tunnel = 0x0420, Ack = 0x0421;
    public static ushort Kind(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 8 or > 512 || data[0] != 6 || data[1] != 16 ||
            BinaryPrimitives.ReadUInt16BigEndian(data[4..]) != data.Length) return 0;
        return BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    }

    public static KnxFrame Describe(bool sent, byte[] data) => new(DateTimeOffset.Now, sent, Kind(data) switch
    {
        Connect => "连接请求", Connected => "连接响应", Keep => "连接检查", Kept => "检查响应",
        Disconnect => "断开请求", Disconnected => "断开响应", Ack => "隧道确认",
        Tunnel when data.Length >= 21 => data[10] switch
        {
            0x2e => "链路确认", 0x29 => "组值通知",
            _ => (data[20] & 0xc0) == 0 ? "读组值" : "写组值"
        },
        _ => "其他"
    }, Convert.ToHexString(data));
}
