using System.Buffers.Binary;
using System.Net.Sockets;
using Xbr.Communication;
using Xbr.Protocols.Siemens;

namespace Xbr.Simulation;

public sealed class FetchWriteSimulator : ILocalSimulator
{
    private readonly LoopbackHost host;
    private long requests;
    public int Port => host.Port;
    public long RequestCount => Interlocked.Read(ref requests);
    public int ClientCount => host.ClientCount;
    public PlcImage Image { get; } = new();
    public FetchWriteSimulator(int port = 0) => host = new(port, HandleAsync);

    public void SetMarkers(int offset, params short[] values) =>
        Image.Transfer(2, offset, values.Length * 2, WordCodec.Encode<short>(values, WordOrder.ABCD));

    private async Task HandleAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[16];
        while (!ct.IsCancellationRequested)
        {
            await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
            bool w = header[5] == 3;
            int index = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(10));
            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(12));
            if (!header.AsSpan().SequenceEqual(FetchWriteClient.Header(w, index, length)) || length is < 1 or > 400 || index + length > 65536)
                throw new FrameException("Invalid FETCH/WRITE header.");
            var data = w ? new byte[length] : null;
            if (w) await stream.ReadExactlyAsync(data!, ct).ConfigureAwait(false);
            Interlocked.Increment(ref requests);
            bool denied = w && Image.ReadOnly;
            byte[] result = denied ? [] : Image.Transfer(2, index, length, data);
            byte[] frame = [.. FetchWriteClient.Ack(w, denied ? (byte)1 : (byte)0), .. result];
            await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        }
    }
    public ValueTask DisposeAsync() => host.DisposeAsync();
}
