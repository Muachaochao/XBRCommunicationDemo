using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Xbr.Communication;

namespace Xbr.Protocols.Mitsubishi;

public enum McFormat { Binary3E, Ascii3E, BinaryR, Binary1E, Ascii1E }

public sealed record McOptions
{
    public McFormat Format { get; init; }
    public bool Udp { get; init; }
    public byte Network { get; init; }
    public byte Pc { get; init; } = 255;
    public ushort Module { get; init; } = 0x3ff;
    public byte Station { get; init; }
    public WordOrder Order { get; init; } = WordOrder.DCBA;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
}

internal static class McWire
{
    internal static readonly Dictionary<char, byte> Codes = new()
    {
        ['D'] = 0xa8, ['R'] = 0xaf, ['W'] = 0xb4, ['M'] = 0x90, ['L'] = 0x92,
        ['F'] = 0x93, ['X'] = 0x9c, ['Y'] = 0x9d, ['B'] = 0xa0
    };
    internal static bool Bit(char area) => area is 'M' or 'L' or 'F' or 'X' or 'Y' or 'B';
    internal static bool Hex(char area) => area is 'W' or 'X' or 'Y' or 'B';
    internal static bool Ascii(McFormat format) => format is McFormat.Ascii1E or McFormat.Ascii3E;
    internal static bool Early(McFormat format) => format is McFormat.Binary1E or McFormat.Ascii1E;
    internal static ushort Get(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadUInt16LittleEndian(data[index..]);
    internal static void Put(Span<byte> data, int index, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data[index..], checked((ushort)value));
    internal static int Number(ReadOnlySpan<byte> value, bool hex = true) =>
        int.TryParse(Encoding.ASCII.GetString(value), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out int n) && n >= 0 ? n : throw new FrameException("Invalid MC number.");
    internal static int ThreeLength(byte[] prefix, bool ascii) =>
        ascii ? 18 + Number(prefix.AsSpan(14, 4)) : 9 + Get(prefix, 7);

    internal static byte[] Payload(byte[] bytes, bool bits, bool ascii)
    {
        if (bits)
        {
            if (ascii) return Array.ConvertAll(bytes, n => (byte)('0' + n));
            byte[] packed = new byte[(bytes.Length + 1) / 2];
            for (int i = 0; i < bytes.Length; i++) packed[i / 2] |= (byte)(bytes[i] << (i % 2 == 0 ? 4 : 0));
            return packed;
        }
        if (!ascii) return bytes;
        var result = bytes.ToArray();
        WordCodec.SwapBytes(result);
        return Encoding.ASCII.GetBytes(Convert.ToHexString(result));
    }

    internal static int ByteCount(int n, bool bits, bool ascii) => bits ? ascii ? n : (n + 1) / 2 : n * (ascii ? 4 : 2);

    internal static byte[] Decode(ReadOnlySpan<byte> raw, int count, bool bits, bool ascii)
    {
        if (raw.Length != ByteCount(count, bits, ascii)) throw new FrameException("MC data size mismatch.");
        if (bits)
        {
            var result = new byte[count];
            for (int i = 0; i < count; i++)
            {
                int value = ascii ? raw[i] - '0' : (raw[i / 2] >> (i % 2 == 0 ? 4 : 0)) & 15;
                if (value is not (0 or 1)) throw new FrameException("Invalid MC bit.");
                result[i] = (byte)value;
            }
            return result;
        }
        if (!ascii) return raw.ToArray();
        try
        {
            var result = Convert.FromHexString(Encoding.ASCII.GetString(raw));
            WordCodec.SwapBytes(result);
            return result;
        }
        catch (FormatException) { throw new FrameException("Invalid MC ASCII data."); }
    }
}

/// <summary>Mitsubishi MC batch read/write client. Uses 0401 / 1401 for 3E and corresponding 1E requests.</summary>
public sealed class McClient : BlockPlcClient
{
    public McOptions Options { get; }
    public override string Protocol => "MC " + Options.Format + (Options.Udp ? " UDP" : " TCP");

    public McClient(string host, int port = 6000, McOptions? options = null)
        : this(options ?? new(), host, port) { }

    private McClient(McOptions options, string host, int port) : base(host, port, options.Udp, options.Order, options.Timeout)
    {
        if (!Enum.IsDefined(options.Format)) throw new ArgumentOutOfRangeException(nameof(options.Format));
        Options = options;
    }

    protected override int Limit(bool bits, bool write) => McWire.Early(Options.Format) ? 128 : bits ? 512 : 256;

    protected override AreaAddress Parse(string address, int count, bool bits, bool write)
    {
        var area = char.ToUpperInvariant(address[0]);
        bool hex = McWire.Hex(area);
        if (!McWire.Codes.ContainsKey(area) || McWire.Bit(area) != bits ||
            !int.TryParse(address.AsSpan(1), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            throw new FormatException(bits ? "Expected M, B, X, Y, L or F." : "Expected D, R or W.");
        if (write && area == 'X') throw new ArgumentException("Input relays are read-only.", nameof(address));
        if (number < 0 || number > 65536 - count) throw new ArgumentOutOfRangeException(nameof(address));
        return new((byte)area, number);
    }

    protected override async Task<byte[]> TransferAsync(AreaAddress address, int count, bool bits, byte[]? payload, CancellationToken token)
    {
        bool ascii = McWire.Ascii(Options.Format);
        bool early = McWire.Early(Options.Format);
        bool writing = payload != null;
        var data = payload == null ? Array.Empty<byte>() : McWire.Payload(payload, bits, ascii);
        byte[] request = early ? One(address, count, bits, writing, data) : Three(address, count, bits, writing, data);
        await SendAsync(request, token).ConfigureAwait(false);
        int bytes = writing ? 0 : McWire.ByteCount(count, bits, ascii);
        var response = early
            ? await ReceiveAsync(ascii ? 4 : 2, prefix => (ascii ? 4 : 2) +
                ((ascii ? McWire.Number(prefix.AsSpan(2, 2)) : prefix[1]) == 0 ? bytes : 0), 4096, token).ConfigureAwait(false)
            : await ReceiveAsync(ascii ? 18 : 9, prefix => McWire.ThreeLength(prefix, ascii), 4096, token).ConfigureAwait(false);
        int header = early ? 0 : ascii ? 18 : 9;
        if (early)
        {
            int req = ascii ? McWire.Number(request.AsSpan(0, 2)) : request[0];
            int res = ascii ? McWire.Number(response.AsSpan(0, 2)) : response[0];
            if (res != req + 128) throw new FrameException("Unexpected 1E command.");
            int code = ascii ? McWire.Number(response.AsSpan(2, 2)) : response[1];
            if (code == 0x5b) throw new FrameException("MC 1E extended device error.");
            if (code != 0) throw new DeviceReplyException(Protocol, code, $"MC 1E error 0x{code:X2}.");
        }
        else
        {
            int p = ascii ? 4 : 2;
            if (response.Length < header + p ||
                !(ascii ? response.AsSpan(0, 4).SequenceEqual("D000"u8) : response[0] == 0xd0 && response[1] == 0) ||
                !response.AsSpan(p, header - p * 2).SequenceEqual(request.AsSpan(p, header - p * 2)))
                throw new FrameException("Unexpected response route or 3E header.");
            int code = ascii ? McWire.Number(response.AsSpan(header, 4)) : McWire.Get(response, header);
            if (code != 0) throw new DeviceReplyException(Protocol, code, $"MC 3E error 0x{code:X4}.");
        }
        int offset = header + (ascii ? 4 : 2);
        if (response.Length != offset + bytes) throw new FrameException("Unexpected MC response length.");
        return writing ? [] : McWire.Decode(response.AsSpan(offset), count, bits, ascii);
    }

    private byte[] One(AreaAddress area, int count, bool bits, bool writing, byte[] data)
    {
        byte command = (byte)((bits ? 0 : 1) + (writing ? 2 : 0));
        if (Options.Format == McFormat.Ascii1E)
        {
            string start = $"{command:X2}{Options.Pc:X2}000A{area.Area:X2}20{area.Index:X8}{count:X2}00";
            return [.. Encoding.ASCII.GetBytes(start), .. data];
        }
        var request = new byte[12 + data.Length];
        request[0] = command; request[1] = Options.Pc; request[2] = 10;
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4), area.Index);
        request[8] = 0x20; request[9] = area.Area; request[10] = (byte)count;
        data.CopyTo(request, 12);
        return request;
    }

    private byte[] Three(AreaAddress area, int count, bool bits, bool writing, byte[] data)
    {
        int op = writing ? 0x1401 : 0x0401;
        char symbol = (char)area.Area;
        if (Options.Format == McFormat.Ascii3E)
        {
            var addr = area.Index.ToString(McWire.Hex(symbol) ? "X6" : "D6", CultureInfo.InvariantCulture);
            string start = $"5000{Options.Network:X2}{Options.Pc:X2}{Options.Module:X4}{Options.Station:X2}{24 + data.Length:X4}"
                + $"0010{op:X4}{(bits ? 1 : 0):X4}{symbol}*{addr}{count:X4}";
            return [.. Encoding.ASCII.GetBytes(start), .. data];
        }
        bool r = Options.Format == McFormat.BinaryR;
        int size = r ? 23 : 21;
        var request = new byte[size + data.Length];
        request[0] = 0x50; request[2] = Options.Network; request[3] = Options.Pc;
        McWire.Put(request, 4, Options.Module); request[6] = Options.Station;
        McWire.Put(request, 7, request.Length - 9);
        McWire.Put(request, 9, 10); McWire.Put(request, 11, op);
        McWire.Put(request, 13, (r ? 2 : 0) + (bits ? 1 : 0));
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(15), area.Index);
        request[r ? 19 : 18] = McWire.Codes[symbol];
        McWire.Put(request, size - 2, count);
        data.CopyTo(request, size);
        return request;
    }
}
