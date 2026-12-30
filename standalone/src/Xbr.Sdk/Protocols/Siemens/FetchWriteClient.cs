using System.Buffers.Binary;
using System.Globalization;
using Xbr.Communication;

namespace Xbr.Protocols.Siemens;

/// <summary>FETCH/WRITE S5 compatible header. M area, byte offsets.</summary>
public sealed class FetchWriteClient(string host, int port, TimeSpan? timeout = null, WordOrder order = WordOrder.ABCD)
    : BlockPlcClient(host, port, false, order, timeout ?? TimeSpan.FromSeconds(3))
{
    public override string Protocol => "Siemens Fetch/Write";
    protected override int Limit(bool bits, bool write) => 200;

    protected override AreaAddress Parse(string address, int count, bool bits, bool write)
    {
        if (bits) throw new NotSupportedException("Use whole words in the M area.");
        if (char.ToUpperInvariant(address[0]) != 'M' ||
            !int.TryParse(address.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int start))
            throw new FormatException("Use M with a byte offset, e.g. M100.");
        if (start > 65536 - count * 2) throw new ArgumentOutOfRangeException(nameof(address));
        return new(2, start, 2);
    }

    internal static byte[] Header(bool write, int index, int length)
    {
        byte[] data = [0x53, 0x35, 16, 1, 3, write ? (byte)3 : (byte)5, 3, 8, 2, 0, 0, 0, 0, 0, 255, 2];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), checked((ushort)index));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), checked((ushort)length));
        return data;
    }
    internal static byte[] Ack(bool write, byte code) =>
        [0x53, 0x35, 16, 1, 3, write ? (byte)4 : (byte)6, 15, 3, code, 255, 7, 0, 0, 0, 0, 0];

    protected override async Task<byte[]> TransferAsync(AreaAddress address, int count, bool bits, byte[]? payload, CancellationToken token)
    {
        bool w = payload != null;
        byte[] packet = [.. Header(w, address.Index, count * 2), .. payload ?? []];
        await SendAsync(packet, token).ConfigureAwait(false);
        var response = await ReceiveAsync(16, header =>
        {
            if (!header.AsSpan().SequenceEqual(Ack(w, header[8]))) throw new FrameException("Unexpected FETCH/WRITE header.");
            return 16 + (w || header[8] != 0 ? 0 : count * 2);
        }, 416, token).ConfigureAwait(false);
        if (response[8] != 0) throw new DeviceReplyException(Protocol, response[8], $"S5 status 0x{response[8]:X2}.");
        return response[16..];
    }
}
