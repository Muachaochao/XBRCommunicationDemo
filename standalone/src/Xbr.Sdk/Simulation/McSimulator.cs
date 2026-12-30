using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Xbr.Communication;
using Xbr.Protocols.Mitsubishi;
using static Xbr.Protocols.Mitsubishi.McWire;

namespace Xbr.Simulation;

public sealed class McSimulator : ILocalSimulator
{
    private readonly LoopbackHost host;
    private readonly bool ascii, early;
    private readonly McFormat format;
    private long received;
    public int Port => host.Port;
    public long RequestCount => Interlocked.Read(ref received);
    public int ClientCount => host.ClientCount;
    public PlcImage Image { get; } = new();

    public McSimulator(McFormat format = McFormat.Binary3E, bool udp = false, int port = 0)
    {
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        this.format = format;
        early = Early(format);
        ascii = Ascii(format);
        host = udp ? new(port, Process) : new(port, HandleAsync);
    }

    public void SetData(int address, params short[] values) =>
        Image.Transfer('D', checked(address * 2), values.Length * 2, WordCodec.Encode<short>(values, WordOrder.DCBA));

    private int Length(byte[] prefix)
    {
        if (!early) return ThreeLength(prefix, ascii);
        int command = ascii ? Number(prefix.AsSpan(0, 2)) : prefix[0];
        int n = ascii ? Number(prefix.AsSpan(20, 2)) : prefix[10];
        return (ascii ? 24 : 12) + (command is 2 or 3 ? ByteCount(n == 0 ? 256 : n, command == 2, ascii) : 0);
    }

    private async Task HandleAsync(NetworkStream stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var raw = await LoopbackHost.ReadAsync(stream, early ? ascii ? 24 : 12 : ascii ? 18 : 9, Length, 8192, ct).ConfigureAwait(false);
            await stream.WriteAsync(Process(raw), ct).ConfigureAwait(false);
        }
    }

    private byte[] Process(byte[] p)
    {
        if (p.Length < (early ? ascii ? 24 : 12 : ascii ? 18 : 9) || p.Length > 8192 || Length(p) != p.Length)
            throw new FrameException("Invalid request size.");
        Interlocked.Increment(ref received);
        int cmd, index, count, head;
        bool bits, write;
        char area;
        if (early)
        {
            head = ascii ? 24 : 12;
            cmd = ascii ? Number(p.AsSpan(0, 2)) : p[0];
            if (cmd > 3) throw new FrameException("Invalid 1E operation.");
            bits = (cmd & 1) == 0; write = cmd >= 2;
            index = ascii ? Number(p.AsSpan(12, 8)) : BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(4));
            area = (char)(ascii ? Number(p.AsSpan(8, 2)) : p[9]);
            count = ascii ? Number(p.AsSpan(20, 2)) : p[10];
            if (count == 0) count = 256;
        }
        else
        {
            bool r = format == McFormat.BinaryR;
            head = ascii ? 42 : r ? 23 : 21;
            if (p.Length < head || !(ascii ? p.AsSpan(0, 4).SequenceEqual("5000"u8) : p[0] == 0x50 && p[1] == 0))
                throw new FrameException("Invalid MC header.");
            cmd = ascii ? Number(p.AsSpan(22, 4)) : Get(p, 11);
            int sub = ascii ? Number(p.AsSpan(26, 4)) : Get(p, 13);
            if (cmd is not (0x0401 or 0x1401) || (sub & ~1) != (r ? 2 : 0)) return Reply(p, 0xc059, []);
            bits = (sub & 1) == 1; write = cmd == 0x1401;
            byte code = ascii ? (byte)0 : p[r ? 19 : 18];
            area = ascii ? (char)p[30] : Codes.FirstOrDefault(item => item.Value == code).Key;
            index = ascii ? Number(p.AsSpan(32, 6), Hex(area)) : r ? BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(15))
                : p[15] | p[16] << 8 | p[17] << 16;
            count = ascii ? Number(p.AsSpan(38, 4)) : Get(p, head - 2);
        }
        if (!Codes.ContainsKey(area) || Bit(area) != bits || index < 0 || count < 1 || index > 65536 - count)
            return Reply(p, 0xc051, []);
        if (write && (Image.ReadOnly || area == 'X')) return Reply(p, 0xc061, []);
        if (count > (bits ? 3584 : 960) || p.Length != head + (write ? ByteCount(count, bits, ascii) : 0))
            return Reply(p, 0xc054, []);
        byte[]? values = write ? Decode(p.AsSpan(head), count, bits, ascii) : null;
        byte[] answer = Image.Transfer(area, bits ? index : index * 2, bits ? count : count * 2, values, bits);
        return Reply(p, 0, Payload(answer, bits, ascii));
    }

    private byte[] Reply(byte[] request, int code, byte[] data)
    {
        if (early)
        {
            byte cmd = (byte)((ascii ? Number(request.AsSpan(0, 2)) : request[0]) + 128);
            byte status = (byte)(code == 0 ? 0 : 0x56);
            if (ascii) return [.. Encoding.ASCII.GetBytes($"{cmd:X2}{status:X2}"), .. data];
            return [cmd, status, .. data];
        }
        if (ascii)
            return [.. "D000"u8, .. request.AsSpan(4, 10), .. Encoding.ASCII.GetBytes($"{data.Length + 4:X4}{code:X4}"), .. data];
        var result = new byte[11 + data.Length];
        result[0] = 0xd0;
        request.AsSpan(2, 5).CopyTo(result.AsSpan(2));
        Put(result, 7, data.Length + 2); Put(result, 9, code);
        data.CopyTo(result, 11);
        return result;
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();
}
