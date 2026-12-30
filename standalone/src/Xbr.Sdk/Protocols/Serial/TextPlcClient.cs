using System.Globalization;
using System.Text;
using Xbr.Communication;
using Xbr.Protocols.Omron;

namespace Xbr.Protocols.Serial;

/// <summary>Text protocols for serial streams or transparent TCP gateways.</summary>
public enum TextProtocol { HostLink, HostLinkC, KeyenceKv, KeyenceKvLegacy, Mewtocol, Fatek, FujiSpb }

public sealed record TextPlcOptions
{
    public byte Station { get; init; } = 1;
    public WordOrder? Order { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
}

internal static class TextWire
{
    internal static bool Kv(TextProtocol p) => p is TextProtocol.KeyenceKv or TextProtocol.KeyenceKvLegacy;
    internal static bool Host(TextProtocol p) => p is TextProtocol.HostLink or TextProtocol.HostLinkC;
    internal static byte End(TextProtocol p, bool response) => p switch
    {
        TextProtocol.Fatek => 3,
        TextProtocol.FujiSpb => 10,
        _ => response && Kv(p) ? (byte)10 : (byte)13
    };

    internal static int Integer(string number, bool hex = false) =>
        int.TryParse(number, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int result) && result >= 0
            ? result : throw new FrameException("Invalid number in PLC frame.");

    internal static byte[] Hex(string text)
    {
        try { return Convert.FromHexString(text); }
        catch (FormatException) { throw new FrameException("Expected hexadecimal PLC data."); }
    }

    internal static string Checksum(string value, bool add = false)
    {
        int b = 0;
        foreach (char c in value) b = add ? (b + c) & 255 : b ^ c;
        return b.ToString("X2", CultureInfo.InvariantCulture);
    }

    internal static string FujiNumber(int value)
    {
        var n = value.ToString("D4", CultureInfo.InvariantCulture);
        return n[2..] + n[..2];
    }

    internal static int FujiNumber(string d) => Integer(d[2..] + d[..2]);

    internal static byte[] Frame(TextProtocol p, byte station, string body, bool response)
    {
        string id = station.ToString("X2", CultureInfo.InvariantCulture);
        string prefix = p switch
        {
            TextProtocol.HostLink or TextProtocol.HostLinkC => "@" + id,
            TextProtocol.Mewtocol => "%" + id,
            TextProtocol.Fatek => "\u0002" + id,
            TextProtocol.FujiSpb => ":" + id + (body.Length / 2).ToString("X2", CultureInfo.InvariantCulture),
            _ => ""
        };
        string raw = prefix + body;
        string suffix = p switch
        {
            TextProtocol.HostLink or TextProtocol.HostLinkC => Checksum(raw) + "*\r",
            TextProtocol.Mewtocol => Checksum(raw) + "\r",
            TextProtocol.Fatek => Checksum(raw, true) + "\u0003",
            TextProtocol.FujiSpb => "\r\n",
            _ => response ? "\r\n" : "\r"
        };
        return Encoding.ASCII.GetBytes(raw + suffix);
    }

    internal static string Unframe(TextProtocol p, byte station, byte[] wire, bool response)
    {
        int prefix = Kv(p) ? 0 : p == TextProtocol.FujiSpb ? 5 : 3;
        int suffix = Host(p) ? 4 : Kv(p) ? response ? 2 : 1 : p == TextProtocol.FujiSpb ? 2 : 3;
        if (wire.Length <= prefix + suffix) throw new FrameException("Truncated serial frame.");
        string body = Encoding.ASCII.GetString(wire, prefix, wire.Length - prefix - suffix);
        if (!Frame(p, station, body, response).AsSpan().SequenceEqual(wire))
            throw new FrameException("Serial frame station, length, checksum or terminator mismatch.");
        return body;
    }

    internal static string KvData(byte[] data, bool padded) => string.Join(" ",
        WordCodec.Decode<ushort>(data, WordOrder.ABCD).Select(v => v.ToString(padded ? "D5" : "D", CultureInfo.InvariantCulture)));

    internal static byte[] KvData(string data, int count)
    {
        var items = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (items.Length != count) throw new FrameException("Unexpected KV word count.");
        ushort[] words = Array.ConvertAll(items, s => ushort.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var word)
            ? word : throw new FrameException("Invalid KV word."));
        return WordCodec.Encode<ushort>(words, WordOrder.ABCD);
    }
}

public sealed class TextPlcClient : BlockPlcClient
{
    public TextProtocol Format { get; }
    public TextPlcOptions Options { get; }
    public override string Protocol => Format.ToString();

    public static WordOrder DefaultOrder(TextProtocol format) =>
        format is TextProtocol.Mewtocol or TextProtocol.FujiSpb ? WordOrder.DCBA : WordOrder.CDAB;

    public TextPlcClient(TextProtocol format, string host, int port, TextPlcOptions? options = null)
        : this(format, options ?? new(), host, port) { }
    private TextPlcClient(TextProtocol format, TextPlcOptions options, string host, int port)
        : base(host, port, false, options.Order ?? DefaultOrder(format), options.Timeout)
    {
        Format = format; Options = Validate(format, options);
    }

    public TextPlcClient(TextProtocol format, Func<CancellationToken, ValueTask<Stream>> factory, TextPlcOptions? options = null)
        : base(factory, options?.Order ?? DefaultOrder(format), options?.Timeout ?? TimeSpan.FromSeconds(3))
    {
        Format = format; Options = Validate(format, options ?? new());
    }

    private static TextPlcOptions Validate(TextProtocol format, TextPlcOptions options)
    {
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        return options;
    }

    private async Task<string> AskAsync(string body, CancellationToken token)
    {
        await SendAsync(TextWire.Frame(Format, Options.Station, body, false), token).ConfigureAwait(false);
        var response = await ReceiveLineAsync(2048, token, TextWire.End(Format, true)).ConfigureAwait(false);
        return TextWire.Unframe(Format, Options.Station, response, true);
    }

    protected override async Task HandshakeAsync(CancellationToken cancellationToken)
    {
        if (TextWire.Kv(Format) && await AskAsync("CR", cancellationToken).ConfigureAwait(false) != "CC")
            throw new FrameException("KV connection not confirmed.");
    }

    protected override async Task EndSessionAsync(CancellationToken cancellationToken)
    {
        if (TextWire.Kv(Format) && await AskAsync("CQ", cancellationToken).ConfigureAwait(false) != "CF")
            throw new FrameException("KV disconnect not confirmed.");
    }

    protected override int Limit(bool bits, bool write) => Format switch
    {
        TextProtocol.KeyenceKvLegacy => 1, TextProtocol.HostLink or TextProtocol.HostLinkC => 12, _ => 32
    };

    protected override AreaAddress Parse(string address, int count, bool bits, bool write)
    {
        if (Format == TextProtocol.HostLink)
        {
            var area = FinsWire.Parse(address, count, bits);
            return new(area.Area, area.Index);
        }
        if (bits) throw new NotSupportedException("This serial profile provides word access only.");
        var prefix = TextWire.Kv(Format) ? "DM" : Format == TextProtocol.Mewtocol ? "DT" : "D";
        if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(address.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int start))
            throw new FormatException($"Expected {prefix} followed by a decimal offset.");
        int max = Format is TextProtocol.HostLinkC or TextProtocol.FujiSpb ? 10000 : 65536;
        if (start > max - count) throw new ArgumentOutOfRangeException(nameof(address));
        return new(0, start);
    }

    protected override async Task<byte[]> TransferAsync(AreaAddress address, int count, bool bits, byte[]? payload, CancellationToken token)
    {
        int start = address.Index;
        bool w = payload != null;
        string data = payload == null ? "" : Convert.ToHexString(payload);
        string body = Format switch
        {
            TextProtocol.HostLink => "FA000000000" + Convert.ToHexString(FinsWire.Command(address.Area, start, bits, count, payload)),
            TextProtocol.HostLinkC => (w ? "WD" : "RD") + start.ToString("D4", CultureInfo.InvariantCulture) + (w ? data : $"{count:D4}"),
            TextProtocol.KeyenceKv => (w ? "WRS" : "RDS") + $" DM{start} {count}" + (w ? " " + TextWire.KvData(payload!, false) : ""),
            TextProtocol.KeyenceKvLegacy => (w ? "WR" : "RD") + $" DM{start}" + (w ? " " + TextWire.KvData(payload!, false) : ""),
            TextProtocol.Mewtocol => (w ? "#WDD" : "#RDD") + $"{start:D5}{start + count - 1:D5}" + data,
            TextProtocol.Fatek => (w ? "47" : "46") + $"{count:X2}D{start:D5}" + data,
            TextProtocol.FujiSpb => "FFFF" + (w ? "0100" : "0000") + "0C" + TextWire.FujiNumber(start) + TextWire.FujiNumber(count) + data,
            _ => throw new NotSupportedException()
        };
        string answer = await AskAsync(body, token).ConfigureAwait(false);
        if (TextWire.Kv(Format))
        {
            if (answer.StartsWith('E')) throw new DeviceReplyException(Protocol, TextWire.Integer(answer[1..]), answer);
            if (!w) return TextWire.KvData(answer, count);
            if (answer != "OK") throw new FrameException("KV write was not acknowledged.");
            return [];
        }
        if (Format == TextProtocol.HostLink)
        {
            if (!answer.StartsWith("FA0040000000", StringComparison.Ordinal)) throw new FrameException("Unexpected Host Link header.");
            return FinsWire.ParseReply(TextWire.Hex(answer[12..]), (byte)(w ? 2 : 1), w ? 0 : bits ? count : count * 2, bits);
        }
        if (Format == TextProtocol.Mewtocol && answer.StartsWith('!'))
            throw new DeviceReplyException(Protocol, TextWire.Integer(answer[1..], true), answer);
        int prefix = Format switch { TextProtocol.Mewtocol => 3, TextProtocol.FujiSpb => 4, _ => 2 };
        int errorWidth = Format switch { TextProtocol.Mewtocol => 0, TextProtocol.Fatek => 1, _ => 2 };
        string expected = Format switch
        {
            TextProtocol.Mewtocol => w ? "$WD" : "$RD", TextProtocol.FujiSpb => w ? "0100" : "0000",
            _ => body[..2]
        };
        if (!answer.StartsWith(expected, StringComparison.Ordinal) || answer.Length < prefix + errorWidth)
            throw new FrameException("Unexpected serial reply.");
        if (errorWidth > 0)
        {
            int code = TextWire.Integer(answer.Substring(prefix, errorWidth), true);
            if (code != 0) throw new DeviceReplyException(Protocol, code, $"{Protocol} status 0x{code:X}.");
        }
        string value = answer[(prefix + errorWidth)..];
        if (!w && Format == TextProtocol.FujiSpb)
        {
            if (value.Length < 4 || TextWire.FujiNumber(value[..4]) != count) throw new FrameException("Fuji count mismatch.");
            value = value[4..];
        }
        if (value.Length != (w ? 0 : count * 4)) throw new FrameException("Unexpected serial data length.");
        return TextWire.Hex(value);
    }
}
