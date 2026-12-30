using System.Net.Sockets;
using Xbr.Communication;
using Xbr.Protocols.Serial;

namespace Xbr.Simulation;

/// <summary>A loopback TCP gateway for exercising serial frames without a physical port.</summary>
public sealed class TextPlcSimulator : ILocalSimulator
{
    private readonly LoopbackHost host;
    private long requests;
    public TextProtocol Format { get; }
    public byte Station { get; }
    public PlcImage Image { get; } = new();
    public int Port => host.Port;
    public int ClientCount => host.ClientCount;
    public long RequestCount => Interlocked.Read(ref requests);

    public TextPlcSimulator(TextProtocol format, byte station = 1, int port = 0)
    {
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        Station = station;
        Format = format;
        host = new(port, HandleAsync);
    }

    public void SetData(int address, params short[] values) =>
        Image.Transfer(0x82, checked(address * 2), values.Length * 2, WordCodec.Encode<short>(values, TextPlcClient.DefaultOrder(Format)));

    private async Task HandleAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[2048];
        bool connected = !TextWire.Kv(Format);
        while (!ct.IsCancellationRequested)
        {
            int n = 0;
            do
            {
                if (n == buffer.Length) throw new FrameException("Serial request too long.");
                await stream.ReadExactlyAsync(buffer.AsMemory(n++, 1), ct).ConfigureAwait(false);
            } while (buffer[n-1] != TextWire.End(Format, false));
            var command = TextWire.Unframe(Format, Station, buffer[..n], false);
            string response;
            if (!connected)
            {
                if (command != "CR") throw new FrameException("Expected KV connect.");
                connected = true;
                response = "CC";
            }
            else if (TextWire.Kv(Format) && command == "CQ") response = "CF";
            else
            {
                Interlocked.Increment(ref requests);
                response = Process(command);
            }
            await stream.WriteAsync(TextWire.Frame(Format, Station, response, true), ct).ConfigureAwait(false);
            if (response == "CF") return;
        }
    }

    private static FrameException Invalid() => new("Invalid serial command.");

    private string Process(string body)
    {
        if (Format == TextProtocol.HostLink)
        {
            if (!body.StartsWith("FA000000000", StringComparison.Ordinal)) throw Invalid();
            return "FA0040000000" + Convert.ToHexString(FinsMemory.Process(Image, TextWire.Hex(body[11..])));
        }
        bool w;
        int start, count;
        string value, prefix, error;
        switch (Format)
        {
            case TextProtocol.HostLinkC:
                if (body.Length < 10 || body[..2] is not ("WD" or "RD")) throw Invalid();
                w = body[0] == 'W';
                start = TextWire.Integer(body[2..6]);
                count = w ? (body.Length - 6) / 4 : TextWire.Integer(body[6..10]);
                value = body[(w ? 6 : 10)..];
                prefix = body[..2] + "00";
                error = body[..2] + "13";
                break;
            case TextProtocol.KeyenceKv:
            case TextProtocol.KeyenceKvLegacy:
                var parts = body.Split(' ');
                bool legacy = Format == TextProtocol.KeyenceKvLegacy;
                if (parts.Length < (legacy ? 2 : 3) || !parts[1].StartsWith("DM", StringComparison.Ordinal)) throw Invalid();
                w = parts[0] == (legacy ? "WR" : "WRS");
                if (!w && parts[0] != (legacy ? "RD" : "RDS")) throw Invalid();
                start = TextWire.Integer(parts[1][2..]);
                count = legacy ? 1 : TextWire.Integer(parts[2]);
                value = string.Join(' ', parts.Skip(legacy ? 2 : 3));
                prefix = w ? "OK" : "";
                error = "E4";
                break;
            case TextProtocol.Mewtocol:
                if (body.Length < 14 || body[..4] is not ("#RDD" or "#WDD")) throw Invalid();
                w = body[1] == 'W';
                start = TextWire.Integer(body[4..9]);
                count = TextWire.Integer(body[9..14]) - start + 1;
                value = body[14..];
                prefix = w ? "$WD" : "$RD";
                error = "!63";
                break;
            case TextProtocol.Fatek:
                if (body.Length < 10 || body[..2] is not ("46" or "47") || body[4] != 'D') throw Invalid();
                w = body[1] == '7';
                start = TextWire.Integer(body[5..10]);
                count = TextWire.Integer(body[2..4], true);
                value = body[10..];
                prefix = body[..2] + "0";
                error = body[..2] + "4";
                break;
            case TextProtocol.FujiSpb:
                if (body.Length < 18 || body[..10] is not ("FFFF00000C" or "FFFF01000C")) throw Invalid();
                w = body[5] == '1';
                start = TextWire.FujiNumber(body[10..14]);
                count = TextWire.FujiNumber(body[14..18]);
                value = body[18..];
                prefix = w ? "010000" : "000000" + body[14..18];
                error = body[4..8] + "10";
                break;
            default: throw Invalid();
        }

        int max = Format is TextProtocol.HostLinkC or TextProtocol.FujiSpb ? 10000 : 65536;
        if (count is < 1 or > 32 || start > max - count || (!w && value != "")) throw Invalid();
        if (w && Image.ReadOnly) return error;
        bool kv = TextWire.Kv(Format);
        var data = w ? kv ? TextWire.KvData(value, count) : TextWire.Hex(value) : null;
        byte[] result = Image.Transfer(0x82, 2 * start, 2 * count, data);
        return prefix + (w ? "" : kv ? TextWire.KvData(result, true) : Convert.ToHexString(result));
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();
}
