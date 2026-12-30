using System.Buffers.Binary;
using System.Net.Sockets;
using Xbr.Communication;
using Xbr.Protocols.Omron;

namespace Xbr.Simulation;

internal static class FinsMemory
{
    internal static byte[] Process(PlcImage image, ReadOnlySpan<byte> command)
    {
        if (command.Length < 8) throw new FrameException("Truncated FINS request.");
        byte sub = command[1], area = command[2];
        bool bits = area < 128, writing = sub == 2;
        int index = BinaryPrimitives.ReadUInt16BigEndian(command[3..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(command[6..]);
        int offset = bits ? index * 16 + command[5] : index * 2;
        int size = bits ? count : count * 2;
        if (command[0] != 1 || sub is not (1 or 2)) return [1, sub, 4, 1];
        if ((area & 0x7f) is not (0x02 or 0x30 or 0x31 or 0x32 or 0x33)) return [1, sub, 0x11, 1];
        if (size > 2000 || command[5] > (bits ? 15 : 0) || !PlcImage.Fits(offset, size, bits))
            return [1, sub, 0x11, 3];
        if (command.Length != 8 + (writing ? size : 0) || bits && command[8..].IndexOfAnyExcept((byte)0, (byte)1) >= 0)
            return [1, sub, 0x10, 3];
        if (writing && image.ReadOnly) return [1, sub, 0x21, 1];
        var bytes = image.Transfer(area | 0x80, offset, size, writing ? command[8..].ToArray() : null, bits, fins: true);
        return [1, sub, 0, 0, .. bytes];
    }
}

public sealed class FinsSimulator : ILocalSimulator
{
    private readonly LoopbackHost host;
    private long requests;
    public int Port => host.Port;
    public long RequestCount => Interlocked.Read(ref requests);
    public int ClientCount => host.ClientCount;
    public PlcImage Image { get; } = new();

    public FinsSimulator(bool udp = false, int port = 0) =>
        host = udp ? new(port, Process) : new(port, HandleAsync);

    public void SetData(int address, params short[] values) =>
        Image.Transfer(0x82, checked(address * 2), values.Length * 2, WordCodec.Encode<short>(values, WordOrder.ABCD));

    private byte[] Process(byte[] request)
    {
        if (request.Length < 18 || request.Length > 4096 || request[0] != 0x80) throw new FrameException("Invalid FINS request.");
        Interlocked.Increment(ref requests);
        var answer = FinsMemory.Process(Image, request.AsSpan(10));
        return [0xc0, 0, request[2], .. request.AsSpan(6, 3), .. request.AsSpan(3, 3), request[9], .. answer];
    }

    private async Task HandleAsync(NetworkStream stream, CancellationToken token)
    {
        Task<byte[]> Read() => LoopbackHost.ReadAsync(stream, 8, FinsWire.Length, 4104, token);
        var hello = FinsWire.Unwrap(0, await Read().ConfigureAwait(false));
        if (hello.Length != 4 || BinaryPrimitives.ReadUInt32BigEndian(hello) > 254) throw new FrameException("Invalid FINS hello.");
        byte source = hello[3] == 0 ? (byte)1 : hello[3];
        await stream.WriteAsync(FinsWire.Wrap(1, [0, 0, 0, source, 0, 0, 0, 2]), token).ConfigureAwait(false);
        while (!token.IsCancellationRequested)
        {
            var packet = FinsWire.Unwrap(2, await Read().ConfigureAwait(false));
            await stream.WriteAsync(FinsWire.Wrap(2, Process(packet)), token).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();
}
