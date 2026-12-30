using System.Buffers.Binary;
using System.Globalization;
using Xbr.Communication;

namespace Xbr.Protocols.Omron;

public sealed record FinsOptions
{
    public bool Udp { get; init; }
    public byte SourceNode { get; init; } = 1;
    public byte DestinationNode { get; init; }
    public byte DestinationNetwork { get; init; }
    public byte DestinationUnit { get; init; }
    public byte SourceNetwork { get; init; }
    public byte SourceUnit { get; init; }
    public WordOrder Order { get; init; } = WordOrder.CDAB;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
}

internal static class FinsWire
{
    internal static int Length(byte[] prefix)
    {
        if (!prefix.AsSpan(0, 4).SequenceEqual("FINS"u8)) throw new FrameException("Invalid FINS header.");
        uint n = BinaryPrimitives.ReadUInt32BigEndian(prefix.AsSpan(4));
        if (n is < 8 or > 4096) throw new FrameException("Invalid FINS/TCP length.");
        return (int)n + 8;
    }

    internal static byte[] Wrap(byte command, ReadOnlySpan<byte> data)
    {
        var frame = new byte[16 + data.Length];
        "FINS"u8.CopyTo(frame);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), data.Length + 8);
        frame[11] = command;
        data.CopyTo(frame.AsSpan(16));
        return frame;
    }

    internal static byte[] Unwrap(byte command, byte[] data)
    {
        if (data.Length < 16 || Length(data) != data.Length || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)) != command)
            throw new FrameException("Unexpected FINS/TCP command.");
        uint error = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12));
        if (error != 0) throw new FrameException($"FINS TCP error 0x{error:X8}.");
        return data[16..];
    }

    internal static (byte Area, int Index) Parse(string raw, int count, bool bits)
    {
        string address = raw.ToUpperInvariant();
        int prefix = address.StartsWith("CIO", StringComparison.Ordinal) ? 3 : 1;
        byte area = address[..prefix] switch
        {
            "D" => (byte)(bits ? 0x02 : 0x82),
            "C" or "CIO" => (byte)(bits ? 0x30 : 0xb0),
            "W" => (byte)(bits ? 0x31 : 0xb1),
            "H" => (byte)(bits ? 0x32 : 0xb2),
            "A" => (byte)(bits ? 0x33 : 0xb3),
            _ => throw new FormatException("Expected D, CIO, W, H or A.")
        };
        var parts = address[prefix..].Split('.');
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > 65535)
            throw new FormatException("Invalid FINS word address.");
        int bit = 0;
        if (parts.Length > 1 && (!bits || parts.Length != 2 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out bit) || bit > 15))
            throw new FormatException("Expected a bit index from 0 to 15.");
        int offset = bits ? n * 16 + bit : n;
        if (offset > (bits ? 65536 * 16 : 65536) - count) throw new ArgumentOutOfRangeException(nameof(raw));
        return (area, offset);
    }

    internal static byte[] Command(byte area, int index, bool bits, int count, byte[]? write)
    {
        byte[] body = new byte[8 + (write?.Length ?? 0)];
        body[0] = 1;
        body[1] = write == null ? (byte)1 : (byte)2;
        body[2] = area;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(3), (ushort)(bits ? index / 16 : index));
        body[5] = bits ? (byte)(index % 16) : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(6), (ushort)count);
        write?.CopyTo(body, 8);
        return body;
    }

    internal static byte[] ParseReply(byte[] reply, byte sub, int expected, bool bits)
    {
        if (reply.Length < 4 || reply[0] != 1 || reply[1] != sub) throw new FrameException("Unexpected FINS command.");
        ushort code = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2));
        if (code != 0) throw new DeviceReplyException("FINS", code, $"FINS error 0x{code:X4}.");
        if (reply.Length != 4 + expected || bits && reply.AsSpan(4).IndexOfAnyExcept((byte)0, (byte)1) >= 0)
            throw new FrameException("Invalid FINS payload.");
        return reply[4..];
    }
}

public sealed class FinsClient : BlockPlcClient
{
    private byte sid;
    private byte local, remote;
    public FinsOptions Options { get; }
    public override string Protocol => Options.Udp ? "FINS UDP" : "FINS TCP";

    public FinsClient(string host, int port = 9600, FinsOptions? options = null)
        : this(options ?? new(), host, port) { }

    private FinsClient(FinsOptions options, string host, int port)
        : base(host, port, options.Udp, options.Order, options.Timeout)
    {
        if (options.SourceNode == 255 || options.DestinationNode == 255 || options.Udp && options.SourceNode == 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Expected unicast node addresses.");
        Options = options;
    }

    protected override async Task HandshakeAsync(CancellationToken cancellationToken)
    {
        sid = 0;
        local = Options.SourceNode; remote = Options.DestinationNode;
        if (Options.Udp) return;
        await SendAsync(FinsWire.Wrap(0, [0, 0, 0, local]), cancellationToken).ConfigureAwait(false);
        var packet = await ReceiveAsync(8, FinsWire.Length, 4104, cancellationToken).ConfigureAwait(false);
        var nodes = FinsWire.Unwrap(1, packet);
        if (nodes.Length != 8 || BinaryPrimitives.ReadUInt32BigEndian(nodes) is 0 or > 254 ||
            BinaryPrimitives.ReadUInt32BigEndian(nodes.AsSpan(4)) is 0 or > 254)
            throw new FrameException("Invalid FINS/TCP node assignment.");
        if (local != 0 && nodes[3] != local) throw new FrameException("FINS source node mismatch.");
        local = nodes[3];
        if (remote == 0) remote = nodes[7];
    }

    protected override AreaAddress Parse(string address, int count, bool bits, bool write)
    {
        var (area, index) = FinsWire.Parse(address, count, bits);
        return new(area, index);
    }

    protected override int Limit(bool bits, bool write) => bits ? 500 : 250;

    protected override async Task<byte[]> TransferAsync(AreaAddress address, int count, bool bits, byte[]? payload, CancellationToken token)
    {
        byte[] command = FinsWire.Command(address.Area, address.Index, bits, count, payload);
        byte[] request = [0x80, 0, 2, Options.DestinationNetwork, remote, Options.DestinationUnit,
            Options.SourceNetwork, local, Options.SourceUnit, unchecked(sid++), .. command];
        await SendAsync(Options.Udp ? request : FinsWire.Wrap(2, request), token).ConfigureAwait(false);
        var reply = Options.Udp
            ? await ReceiveDatagramAsync(4096, token).ConfigureAwait(false)
            : FinsWire.Unwrap(2, await ReceiveAsync(8, FinsWire.Length, 4104, token).ConfigureAwait(false));
        if (reply.Length < 14 || (reply[0] & 0xc0) != 0xc0 || reply[9] != request[9] ||
            !reply.AsSpan(3, 3).SequenceEqual(request.AsSpan(6, 3)) ||
            !reply.AsSpan(6, 3).SequenceEqual(request.AsSpan(3, 3)))
            throw new FrameException("Unexpected FINS route or service ID.");
        return FinsWire.ParseReply(reply[10..], command[1], payload == null ? bits ? count : 2 * count : 0, bits);
    }
}
