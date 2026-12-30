using System.Buffers.Binary;
using System.Text;
using Xbr.Communication;

namespace Xbr.Protocols.Modbus;

public enum ModbusTransport { Tcp, Udp, Rtu, Ascii }

public sealed record ModbusOptions
{
    public WordOrder Order { get; init; } = WordOrder.CDAB;
    public bool OneBasedAddresses { get; init; }
    /// <summary>A zero-based word window such as D0 → HR:4096. Does not change raw numeric addressing.</summary>
    public RegisterMap? HoldingRegisterMap { get; init; }
    public bool ForceMultipleRegisterWrite { get; init; }
    public int ReadBlockSize { get; init; } = 120;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(3);
}

public sealed class ModbusException(byte unitId, byte function, byte code)
    : DeviceReplyException("Modbus", code, $"Modbus unit {unitId}, FC {function}, exception 0x{code:X2} ({Describe(code)}).")
{
    public byte UnitId { get; } = unitId;
    public byte Function { get; } = function;
    private static string Describe(byte code) => code switch
    {
        1 => "illegal function", 2 => "illegal data address", 3 => "illegal data value",
        4 => "device failure", 5 => "acknowledge", 6 => "device busy",
        10 => "gateway path unavailable", 11 => "gateway target failed to respond", _ => "device exception"
    };
}

/// <summary>Encoding and validation of complete Modbus application and serial frames.</summary>
public static class ModbusFrames
{
    public static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort sum = 0xffff;
        foreach (byte b in bytes)
        {
            sum ^= b;
            for (var bit = 0; bit < 8; bit++)
                sum = (ushort)((sum >> 1) ^ ((sum & 1) == 1 ? 0xa001 : 0));
        }
        return sum;
    }

    public static byte Lrc(ReadOnlySpan<byte> bytes)
    {
        int sum = 0;
        foreach (byte b in bytes) sum += b;
        return unchecked((byte)-sum);
    }

    public static byte[] Encode(ModbusTransport transport, ushort transaction, byte unitId, ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length is < 1 or > 253) throw new ArgumentOutOfRangeException(nameof(pdu));
        byte[] frame;
        switch (transport)
        {
            case ModbusTransport.Tcp or ModbusTransport.Udp:
                frame = new byte[7 + pdu.Length];
                Put(frame, 0, transaction);
                Put(frame, 4, pdu.Length + 1);
                frame[6] = unitId;
                pdu.CopyTo(frame.AsSpan(7));
                return frame;
            case ModbusTransport.Rtu:
                frame = new byte[3 + pdu.Length];
                frame[0] = unitId;
                pdu.CopyTo(frame.AsSpan(1));
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(frame.Length - 2), Crc16(frame.AsSpan(0, frame.Length - 2)));
                return frame;
            case ModbusTransport.Ascii:
                frame = new byte[2 + pdu.Length];
                frame[0] = unitId;
                pdu.CopyTo(frame.AsSpan(1));
                frame[^1] = Lrc(frame.AsSpan(0, frame.Length - 1));
                return Encoding.ASCII.GetBytes(":" + Convert.ToHexString(frame) + "\r\n");
            default: throw new ArgumentOutOfRangeException(nameof(transport));
        }
    }

    public static (ushort Transaction, byte UnitId, byte[] Pdu) Decode(ModbusTransport transport, ReadOnlySpan<byte> frame)
    {
        switch (transport)
        {
            case ModbusTransport.Tcp or ModbusTransport.Udp:
                if (frame.Length is < 8 or > 260 || Word(frame, 2) != 0 || Word(frame, 4) + 6 != frame.Length)
                    throw new FrameException("Invalid Modbus header or length.");
                return (Word(frame, 0), frame[6], frame[7..].ToArray());
            case ModbusTransport.Rtu:
                if (frame.Length is < 4 or > 256 || Crc16(frame[..^2]) != BinaryPrimitives.ReadUInt16LittleEndian(frame[^2..]))
                    throw new FrameException("Invalid RTU length or CRC.");
                return (0, frame[0], frame[1..^2].ToArray());
            case ModbusTransport.Ascii:
                if (frame.Length is < 9 or > 513 || frame[0] != ':' || frame[^2] != 13 || frame[^1] != 10)
                    throw new FrameException("Invalid ASCII frame boundaries.");
                byte[] data;
                try { data = Convert.FromHexString(Encoding.ASCII.GetString(frame[1..^2])); }
                catch (FormatException) { throw new FrameException("Invalid ASCII hex."); }
                if (Lrc(data) != 0) throw new FrameException("Invalid ASCII LRC.");
                return (0, data[0], data[1..^1]);
            default: throw new ArgumentOutOfRangeException(nameof(transport));
        }
    }

    internal static ushort Word(ReadOnlySpan<byte> data, int position) =>
        BinaryPrimitives.ReadUInt16BigEndian(data[position..]);

    internal static void Put(Span<byte> data, int position, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(data[position..], checked((ushort)value));

    internal static int TcpLength(byte[] prefix)
    {
        int len = Word(prefix, 4);
        if (Word(prefix, 2) != 0 || len is < 2 or > 254) throw new FrameException("Invalid MBAP header.");
        return 6 + len;
    }

    internal static int RtuResponseLength(byte[] prefix) => prefix[1] switch
    {
        >= 128 => 5,
        1 or 2 or 3 or 4 or 23 => prefix[2] + 5,
        5 or 6 or 15 or 16 => 8,
        22 => 10,
        _ => throw new FrameException("Unknown RTU function.")
    };

    internal static bool[] Bits(ReadOnlySpan<byte> data, int count)
    {
        bool[] values = new bool[count];
        for (int i = 0; i < count; i++) values[i] = (data[i / 8] & (1 << (i % 8))) != 0;
        return values;
    }

    internal static void Pack(ReadOnlySpan<bool> values, Span<byte> target)
    {
        target.Clear();
        for (int i = 0; i < values.Length; i++)
            if (values[i]) target[i / 8] |= (byte)(1 << (i % 8));
    }
}
