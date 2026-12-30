using System.Net.Sockets;
using Xbr.Communication;
using static Xbr.Protocols.Siemens.S7Wire;

namespace Xbr.Simulation;

public sealed class S7Simulator : ILocalSimulator
{
    private readonly LoopbackHost host;
    private readonly int maxPdu;
    private long requests;
    public int Port => host.Port;
    public int ClientCount => host.ClientCount;
    public long RequestCount => Interlocked.Read(ref requests);
    public PlcImage Image { get; } = new();

    public S7Simulator(int port = 0, int maxPdu = 480)
    {
        if (maxPdu is < 128 or > 960) throw new ArgumentOutOfRangeException(nameof(maxPdu));
        this.maxPdu = maxPdu;
        host = new(port, HandleAsync);
    }

    public void SetMarkers(int offset, params short[] values) =>
        Image.Transfer(0x83, offset, values.Length * 2, WordCodec.Encode<short>(values, WordOrder.ABCD));

    private async Task HandleAsync(NetworkStream stream, CancellationToken ct)
    {
        Task<byte[]> Read() => LoopbackHost.ReadAsync(stream, 4, Length, 1024, ct);
        var hello = await Read().ConfigureAwait(false);
        if (hello.Length < 11 || hello[4] + 5 != hello.Length || hello[5] != 0xe0) throw new FrameException("Invalid COTP hello.");
        var ack = new byte[] { 3,0,0,14,9,0xd0,hello[8],hello[9],0,1,0,0xc0,1,10 };
        await stream.WriteAsync(ack, ct).ConfigureAwait(false);
        var setup = await Read().ConfigureAwait(false);
        if (setup.Length != 25 || setup[17] != 0xf0 || Get(setup, 13) != 8 || Get(setup, 23) < 128)
            throw new FrameException("Invalid S7 setup.");
        Validate(setup, false, Get(setup, 11), 960);
        int pdu = Math.Min(maxPdu, Get(setup, 23));
        Put(setup, 23, pdu);
        await stream.WriteAsync(Message(true, Get(setup, 11), setup.AsSpan(17), []), ct).ConfigureAwait(false);
        while (!ct.IsCancellationRequested)
        {
            var req = await Read().ConfigureAwait(false);
            var reply = Process(req, pdu);
            await stream.WriteAsync(reply, ct).ConfigureAwait(false);
        }
    }

    private byte[] Process(byte[] req, int pdu)
    {
        if (req.Length < 31) throw new FrameException("Invalid S7 request size.");
        ushort id = Get(req, 11);
        Validate(req, false, id, pdu);
        Interlocked.Increment(ref requests);
        byte fn = req[17];
        bool write = fn == 5, bits = req[22] == 1;
        byte[] Error(byte code) => Message(true, id, [fn, 1], write ? [code] : [code, 0, 0, 0]);
        if (fn is not (4 or 5) || Get(req, 13) != 14 || req[18] != 1 || req[19] != 0x12 || req[20] != 10 ||
            req[21] != 0x10 || req[22] is not (1 or 2)) return Error(6);
        byte area = req[27];
        ushort db = Get(req, 25);
        if (area is < 0x81 or > 0x84 || (db != 0) != (area == 0x84)) return Error(10);
        if (write && (Image.ReadOnly || area == 0x81)) return Error(3);
        int start = (req[28] << 16) | (req[29] << 8) | req[30];
        int n = Get(req, 23);
        if (!bits && start % 8 != 0 || bits && n != 1 || n > pdu - (write ? 28 : 18) ||
            !PlcImage.Fits(bits ? start : start / 8, n, bits)) return Error(5);
        byte transport = bits ? (byte)3 : (byte)4;
        int size = bits ? 1 : n * 8;
        if (write ? req.Length != 35 + n || req[32] != transport || Get(req, 33) != size || bits && req[35] > 1 : req.Length != 31)
            return Error(7);
        var result = Image.Transfer(area | (db << 8), bits ? start : start / 8, n, write ? req[35..] : null, bits);
        return Message(true, id, [fn, 1], write ? [0xff] : [0xff, transport, (byte)(size >> 8), (byte)size, ..result]);
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();
}
