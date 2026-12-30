using System.Buffers.Binary;
using System.Globalization;
using Xbr.Communication;

namespace Xbr.Protocols.Siemens;

public sealed record S7Options
{
    public byte Rack { get; init; }
    public byte Slot { get; init; } = 1;
    public byte ConnectionType { get; init; } = 1;
    public ushort LocalTsap { get; init; } = 0x0100;
    public ushort? RemoteTsap { get; init; }
    public ushort PduSize { get; init; } = 480;
    public WordOrder Order { get; init; } = WordOrder.ABCD;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(4);
}

internal static class S7Wire
{
    internal static ushort Get(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadUInt16BigEndian(data[index..]);
    internal static void Put(Span<byte> data, int index, int value) => BinaryPrimitives.WriteUInt16BigEndian(data[index..], checked((ushort)value));
    internal static int Length(byte[] bytes)
    {
        if (bytes[0] != 3 || bytes[1] != 0) throw new FrameException("Invalid TPKT header.");
        int n = Get(bytes, 2);
        if (n < 7) throw new FrameException("Invalid TPKT length.");
        return n;
    }

    internal static byte[] Message(bool response, ushort id, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> payload)
    {
        int offset = response ? 19 : 17;
        byte[] frame = new byte[offset + parameters.Length + payload.Length];
        frame[0] = 3;
        Put(frame, 2, frame.Length);
        frame[4] = 2; frame[5] = 0xf0; frame[6] = 0x80;
        frame[7] = 0x32; frame[8] = response ? (byte)3 : (byte)1;
        Put(frame, 11, id); Put(frame, 13, parameters.Length); Put(frame, 15, payload.Length);
        parameters.CopyTo(frame.AsSpan(offset));
        payload.CopyTo(frame.AsSpan(offset + parameters.Length));
        return frame;
    }

    internal static void Validate(byte[] frame, bool response, ushort id, int limit)
    {
        int offset = response ? 19 : 17;
        if (frame.Length < offset || frame.Length - 7 > limit || Length(frame) != frame.Length ||
            !frame.AsSpan(4, 4).SequenceEqual(new byte[] { 2, 0xf0, 0x80, 0x32 }) ||
            frame[8] != (response ? 3 : 1) || Get(frame, 11) != id ||
            Get(frame, 13) + Get(frame, 15) + offset != frame.Length) throw new FrameException("Invalid S7 message or PDU reference.");
        if (response && Get(frame, 17) is ushort error && error != 0)
            throw new DeviceReplyException("S7", error, $"S7 device error 0x{error:X4}.");
    }
}

/// <summary>Classic S7 absolute access over ISO-on-TCP. Rack/slot or explicit TSAPs can be configured per session.</summary>
public sealed class S7Client : BlockPlcClient
{
    private ushort reference;
    public S7Options Options { get; }
    public int NegotiatedPdu { get; private set; }
    public override string Protocol => "S7 ISO-on-TCP";

    public S7Client(string host, int port = 102, S7Options? options = null) : this(options ?? new(), host, port) { }
    private S7Client(S7Options options, string host, int port) : base(host, port, false, options.Order, options.Timeout)
    {
        if (options.Rack > 7 || options.Slot > 31 || options.PduSize is < 128 or > 960)
            throw new ArgumentOutOfRangeException(nameof(options));
        Options = options;
        NegotiatedPdu = options.PduSize;
    }

    protected override async Task HandshakeAsync(CancellationToken cancellationToken)
    {
        reference = 0;
        NegotiatedPdu = Options.PduSize;
        byte[] hello = [3,0,0,22,17,0xe0,0,0,0,1,0, 0xc1,2,0,0, 0xc2,2,0,0, 0xc0,1,10];
        S7Wire.Put(hello, 13, Options.LocalTsap);
        S7Wire.Put(hello, 17, Options.RemoteTsap ?? ((Options.ConnectionType << 8) | (Options.Rack << 5) | Options.Slot));
        await SendAsync(hello, cancellationToken).ConfigureAwait(false);
        byte[] cc = await ReceiveAsync(4, S7Wire.Length, 260, cancellationToken).ConfigureAwait(false);
        if (cc.Length < 11 || cc[4] + 5 != cc.Length || cc[5] != 0xd0 || S7Wire.Get(cc, 6) != 1)
            throw new FrameException("COTP connection was not confirmed.");
        byte[] setup = [0xf0,0,0,1,0,1,0,0];
        S7Wire.Put(setup, 6, Options.PduSize);
        await SendAsync(S7Wire.Message(false, 0, setup, []), cancellationToken).ConfigureAwait(false);
        var response = await ReceiveAsync(4, S7Wire.Length, 1024, cancellationToken).ConfigureAwait(false);
        S7Wire.Validate(response, true, 0, Options.PduSize);
        if (response.Length != 27 || S7Wire.Get(response, 13) != 8 || response[19] != 0xf0 || S7Wire.Get(response, 25) < 128)
            throw new FrameException("Invalid S7 setup negotiation.");
        NegotiatedPdu = Math.Min(Options.PduSize, S7Wire.Get(response, 25));
    }

    protected override int Limit(bool bits, bool write) => bits ? 1 : (NegotiatedPdu - (write ? 28 : 18)) / 2;

    private static int Number(string value, int max) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= max ?
        n : throw new FormatException("Invalid S7 address component.");

    protected override AreaAddress Parse(string address, int count, bool bits, bool write)
    {
        var text = address.ToUpperInvariant();
        ushort db = 0;
        byte area;
        if (text.StartsWith("DB", StringComparison.Ordinal))
        {
            int dot = text.IndexOf('.');
            if (dot < 3) throw new FormatException("Expected DB1.0 or DB1.DBX0.1.");
            db = (ushort)Number(text[2..dot], 65535);
            if (db == 0) throw new FormatException("A data block number must be positive.");
            area = 0x84;
            text = text[(dot + 1)..];
            if (text.StartsWith("DB", StringComparison.Ordinal)) text = text[2..];
        }
        else
        {
            area = text[0] switch
            {
                'I' or 'E' => 0x81, 'Q' or 'A' => 0x82, 'M' => 0x83, 'V' => 0x84,
                _ => throw new FormatException("Expected M, I, Q, V or DB.")
            };
            if (area == 0x84) db = 1;
            text = text[1..];
        }
        if (area == 0x81 && write) throw new ArgumentException("Input area is read-only.", nameof(address));
        if (text.Length > 0 && text[0] is 'W' or 'D' or 'X' or 'B')
        {
            if ((text[0] == 'X') != bits) throw new FormatException("S7 type and address disagree.");
            text = text[1..];
        }
        var parts = text.Split('.');
        if (parts.Length > (bits ? 2 : 1)) throw new FormatException("Unexpected bit suffix.");
        int start = Number(parts[0], 0x1fffff) * 8 + (parts.Length == 2 ? Number(parts[1], 7) : 0);
        int stride = bits ? 1 : 16;
        if (start > 0x1000000 - count * stride) throw new ArgumentOutOfRangeException(nameof(address));
        return new(area, start, stride, db);
    }

    protected override async Task<byte[]> TransferAsync(AreaAddress address, int count, bool bits, byte[]? payload, CancellationToken token)
    {
        byte fn = payload == null ? (byte)4 : (byte)5;
        byte[] parameter = [fn,1,0x12,10,0x10, bits ? (byte)1 : (byte)2, 0,0,0,0,address.Area,0,0,0];
        int size = bits ? 1 : count * 2;
        S7Wire.Put(parameter, 6, size);
        S7Wire.Put(parameter, 8, address.Bank);
        parameter[11] = (byte)(address.Index >> 16); parameter[12] = (byte)(address.Index >> 8); parameter[13] = (byte)address.Index;
        int bitCount = bits ? 1 : size * 8;
        byte transport = bits ? (byte)3 : (byte)4;
        byte[] data = payload == null ? [] : [0, transport, (byte)(bitCount >> 8), (byte)bitCount, ..payload];
        ushort id = unchecked(++reference);
        await SendAsync(S7Wire.Message(false, id, parameter, data), token).ConfigureAwait(false);
        var reply = await ReceiveAsync(4, S7Wire.Length, NegotiatedPdu + 7, token).ConfigureAwait(false);
        S7Wire.Validate(reply, true, id, NegotiatedPdu);
        if (reply.Length < 22 || S7Wire.Get(reply, 13) != 2 || reply[19] != fn || reply[20] != 1)
            throw new FrameException("Unexpected S7 response.");
        if (reply[21] != 0xff) throw new DeviceReplyException("S7", reply[21], $"S7 access error 0x{reply[21]:X2}.");
        if (payload != null)
        {
            if (reply.Length != 22) throw new FrameException("Invalid S7 write confirmation.");
            return [];
        }
        if (reply.Length != 25 + size || reply[22] != transport || S7Wire.Get(reply, 23) != bitCount ||
            bits && reply[25] > 1) throw new FrameException("Invalid S7 read data.");
        return reply[25..];
    }
}
