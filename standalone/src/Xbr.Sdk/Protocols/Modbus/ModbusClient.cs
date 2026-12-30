using System.Globalization;
using Xbr.Communication;
using static Xbr.Protocols.Modbus.ModbusFrames;

namespace Xbr.Protocols.Modbus;

public sealed class ModbusTcpClient(string host, int port = 502, byte unitId = 1, ModbusOptions? options = null)
    : ModbusClient(host, port, unitId, ModbusTransport.Tcp, options ?? new());

/// <summary>Modbus with MBAP headers carried in individual UDP datagrams.</summary>
public sealed class ModbusUdpClient(string host, int port = 502, byte unitId = 1, ModbusOptions? options = null)
    : ModbusClient(host, port, unitId, ModbusTransport.Udp, options ?? new());

/// <summary>The stream factory supplies a new, cancellation-aware, duplex stream on each connect. The client owns it.</summary>
public sealed class ModbusRtuClient : ModbusClient
{
    public ModbusRtuClient(string host, int port, byte unitId = 1, ModbusOptions? options = null)
        : base(host, port, unitId, ModbusTransport.Rtu, options ?? new()) { }

    public ModbusRtuClient(Func<CancellationToken, ValueTask<Stream>> factory, byte unitId = 1, ModbusOptions? options = null)
        : base(factory, unitId, ModbusTransport.Rtu, options ?? new()) { }
}

public sealed class ModbusAsciiClient : ModbusClient
{
    public ModbusAsciiClient(string host, int port, byte unitId = 1, ModbusOptions? options = null)
        : base(host, port, unitId, ModbusTransport.Ascii, options ?? new()) { }

    public ModbusAsciiClient(Func<CancellationToken, ValueTask<Stream>> factory, byte unitId = 1, ModbusOptions? options = null)
        : base(factory, unitId, ModbusTransport.Ascii, options ?? new()) { }
}

public abstract class ModbusClient : PlcClient
{
    private ushort sequence;
    public ModbusOptions Options { get; }
    public ModbusTransport Transport { get; }
    public byte UnitId { get; }
    public override string Protocol => "Modbus " + Transport.ToString().ToUpperInvariant();

    private protected ModbusClient(string host, int port, byte unit, ModbusTransport transport, ModbusOptions options)
        : base(host, port, transport == ModbusTransport.Udp, options.Order, options.ConnectTimeout, options.RequestTimeout)
    {
        Transport = transport;
        Options = Validate(options);
        UnitId = ValidateUnit(unit);
    }

    private protected ModbusClient(Func<CancellationToken, ValueTask<Stream>> factory, byte unit, ModbusTransport transport, ModbusOptions options)
        : base(factory, options.Order, options.ConnectTimeout, options.RequestTimeout)
    {
        Transport = transport;
        Options = Validate(options);
        UnitId = ValidateUnit(unit);
    }

    private static ModbusOptions Validate(ModbusOptions options) =>
        options.ReadBlockSize is >= 1 and <= 125 ? options : throw new ArgumentOutOfRangeException(nameof(options.ReadBlockSize));

    private byte ValidateUnit(byte unit)
    {
        if (Transport is ModbusTransport.Rtu or ModbusTransport.Ascii && unit is 0 or > 247)
            throw new ArgumentOutOfRangeException(nameof(unit), "Serial unicast unit IDs are 1–247.");
        return unit;
    }

    private ModbusAddress Parse(string address, int count, byte function)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        if (Options.HoldingRegisterMap?.Map(address.Trim(), count) is int index)
        {
            if (function != 3) throw new ArgumentException("Use a holding register for this word alias.", nameof(address));
            return new(index, UnitId, 3);
        }
        var parsed = ModbusAddress.Parse(address, count, UnitId, function, Options.OneBasedAddresses);
        ValidateUnit(parsed.Unit);
        return parsed;
    }

    private static byte[] Range(byte function, int start, int value)
    {
        var request = new byte[5];
        request[0] = function;
        Put(request, 1, start);
        Put(request, 3, value);
        return request;
    }

    private async Task<byte[]> ExchangeAsync(byte unit, byte[] request, CancellationToken token)
    {
        ushort transaction = unchecked(++sequence);
        var wire = Encode(Transport, transaction, unit, request);
        await SendAsync(wire, token).ConfigureAwait(false);
        var reply = Transport switch
        {
            ModbusTransport.Rtu => await ReceiveAsync(3, RtuResponseLength, 256, token).ConfigureAwait(false),
            ModbusTransport.Ascii => await ReceiveLineAsync(513, token).ConfigureAwait(false),
            _ => await ReceiveAsync(7, TcpLength, 260, token).ConfigureAwait(false)
        };
        var decoded = Decode(Transport, reply);
        if (Transport is ModbusTransport.Tcp or ModbusTransport.Udp && decoded.Transaction != transaction)
            throw new FrameException("Transaction ID does not match the request.");
        if (decoded.UnitId != unit) throw new FrameException("Unexpected Modbus unit ID.");
        var response = decoded.Pdu;
        if (response[0] == (request[0] | 128) && response.Length == 2 && response[1] != 0)
            throw new ModbusException(unit, request[0], response[1]);
        if (response[0] != request[0]) throw new FrameException("Unexpected function or invalid exception response.");
        return response;
    }

    private static void CheckRead(byte[] reply, int bytes)
    {
        if (reply.Length != bytes + 2 || reply[1] != bytes) throw new FrameException("Unexpected read byte count.");
    }

    private async Task<byte[]> ReadBlocksAsync(ModbusAddress location, int count, bool bits, CancellationToken token)
    {
        int block = bits ? 2000 : Options.ReadBlockSize;
        var result = new byte[bits ? (count + 7) / 8 : count * 2];
        for (int done = 0; done < count; done += block)
        {
            int n = Math.Min(block, count - done);
            var response = await ExchangeAsync(location.Unit, Range(location.Function, location.Offset + done, n), token).ConfigureAwait(false);
            CheckRead(response, bits ? (n + 7) / 8 : n * 2);
            response.AsSpan(2).CopyTo(result.AsSpan(bits ? done / 8 : done * 2));
        }
        return result;
    }

    public override Task<byte[]> ReadWordsAsync(string address, int wordCount, CancellationToken cancellationToken = default)
    {
        var location = Parse(address, wordCount, 3);
        if (location.Function is not (3 or 4)) throw new ArgumentException("Expected a register area.", nameof(address));
        return ExecuteAsync(ct => ReadBlocksAsync(location, wordCount, false, ct), cancellationToken);
    }

    public override async Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
    {
        var location = Parse(address, count, 1);
        if (location.Function is not (1 or 2)) throw new ArgumentException("Expected a bit area.", nameof(address));
        var data = await ExecuteAsync(ct => ReadBlocksAsync(location, count, true, ct), cancellationToken).ConfigureAwait(false);
        return Bits(data, count);
    }

    public Task<bool[]> ReadCoilsAsync(int address, int count, CancellationToken cancellationToken = default) =>
        ReadBitsAsync(address.ToString(CultureInfo.InvariantCulture), count, cancellationToken);
    public Task<bool[]> ReadDiscreteInputsAsync(int address, int count, CancellationToken cancellationToken = default) =>
        ReadBitsAsync("DI:" + address.ToString(CultureInfo.InvariantCulture), count, cancellationToken);

    public async Task<ushort[]> ReadHoldingRegistersAsync(int address, int count, CancellationToken cancellationToken = default) =>
        WordCodec.Decode<ushort>(await ReadWordsAsync(address.ToString(CultureInfo.InvariantCulture), count, cancellationToken).ConfigureAwait(false), WordOrder.ABCD);
    public async Task<ushort[]> ReadInputRegistersAsync(int address, int count, CancellationToken cancellationToken = default) =>
        WordCodec.Decode<ushort>(await ReadWordsAsync("IR:" + address.ToString(CultureInfo.InvariantCulture), count, cancellationToken).ConfigureAwait(false), WordOrder.ABCD);

    private Task WriteCheckedAsync(byte unit, byte[] request, int echo, CancellationToken token) =>
        ExecuteAsync(async ct =>
        {
            var response = await ExchangeAsync(unit, request, ct).ConfigureAwait(false);
            if (!response.AsSpan().SequenceEqual(request.AsSpan(0, echo))) throw new FrameException("Unexpected write echo.");
            return true;
        }, token);

    public override Task WriteWordsAsync(string address, ReadOnlyMemory<byte> words, CancellationToken cancellationToken = default)
    {
        if (words.Length is < 2 or > 246 || words.Length % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(words), "Write 1–123 whole registers per transaction.");
        var location = Parse(address, words.Length / 2, 3);
        if (location.Function is not 3) throw new ArgumentException("Only holding registers are writable.", nameof(address));
        if (words.Length == 2 && !Options.ForceMultipleRegisterWrite)
            return WriteCheckedAsync(location.Unit, Range(6, location.Offset, Word(words.Span, 0)), 5, cancellationToken);
        var request = new byte[6 + words.Length];
        request[0] = 16;
        Put(request, 1, location.Offset);
        Put(request, 3, words.Length / 2);
        request[5] = (byte)words.Length;
        words.Span.CopyTo(request.AsSpan(6));
        return WriteCheckedAsync(location.Unit, request, 5, cancellationToken);
    }

    public Task WriteRegistersAsync(int address, ReadOnlyMemory<ushort> registers, CancellationToken cancellationToken = default)
    {
        if (registers.Length is < 1 or > 123) throw new ArgumentOutOfRangeException(nameof(registers));
        return WriteWordsAsync(address.ToString(CultureInfo.InvariantCulture), WordCodec.Encode(registers.Span, WordOrder.ABCD), cancellationToken);
    }

    public override Task WriteBitsAsync(string address, ReadOnlyMemory<bool> values, CancellationToken cancellationToken = default)
    {
        if (values.Length is < 1 or > 1968) throw new ArgumentOutOfRangeException(nameof(values));
        var location = Parse(address, values.Length, 1);
        if (location.Function != 1) throw new ArgumentException("Only coils are writable.", nameof(address));
        if (values.Length == 1)
            return WriteCheckedAsync(location.Unit, Range(5, location.Offset, values.Span[0] ? 0xff00 : 0), 5, cancellationToken);
        var request = new byte[6 + (values.Length + 7) / 8];
        request[0] = 15;
        Put(request, 1, location.Offset);
        Put(request, 3, values.Length);
        request[5] = (byte)(request.Length - 6);
        Pack(values.Span, request.AsSpan(6));
        return WriteCheckedAsync(location.Unit, request, 5, cancellationToken);
    }

    public Task MaskWriteAsync(string address, ushort andMask, ushort orMask, CancellationToken cancellationToken = default)
    {
        var location = Parse(address, 1, 3);
        if (location.Function != 3) throw new ArgumentException("Expected a holding register.", nameof(address));
        byte[] request = new byte[7];
        request[0] = 22;
        Put(request, 1, location.Offset);
        Put(request, 3, andMask);
        Put(request, 5, orMask);
        return WriteCheckedAsync(location.Unit, request, 7, cancellationToken);
    }

    /// <summary>FC23 performs the write first, then reads the requested range within the same transaction.</summary>
    public Task<byte[]> ReadWriteAsync(string readAddress, int readCount, string writeAddress, ReadOnlyMemory<byte> words,
        CancellationToken cancellationToken = default)
    {
        if (readCount is < 1 or > 125) throw new ArgumentOutOfRangeException(nameof(readCount));
        if (words.Length is < 2 or > 242 || words.Length % 2 != 0) throw new ArgumentOutOfRangeException(nameof(words));
        var read = Parse(readAddress, readCount, 3);
        var write = Parse(writeAddress, words.Length / 2, 3);
        if (read.Function != 3 || write.Function != 3 || read.Unit != write.Unit)
            throw new ArgumentException("Read and write must use the same unit and holding registers.");
        var request = new byte[10 + words.Length];
        request[0] = 23;
        Put(request, 1, read.Offset); Put(request, 3, readCount);
        Put(request, 5, write.Offset); Put(request, 7, words.Length / 2);
        request[9] = (byte)words.Length;
        words.Span.CopyTo(request.AsSpan(10));
        return ExecuteAsync(async ct =>
        {
            var response = await ExchangeAsync(read.Unit, request, ct).ConfigureAwait(false);
            CheckRead(response, readCount * 2);
            return response[2..];
        }, cancellationToken);
    }

    /// <summary>Exchange a PDU (function byte and payload, without MBAP, unit or checksum). Caller validates function-specific content.</summary>
    public Task<byte[]> ExchangePduAsync(ReadOnlyMemory<byte> pdu, CancellationToken cancellationToken = default)
    {
        if (pdu.Length is < 1 or > 253 || pdu.Span[0] is 0 or >= 128) throw new ArgumentOutOfRangeException(nameof(pdu));
        if (Transport == ModbusTransport.Rtu && pdu.Span[0] is not (1 or 2 or 3 or 4 or 5 or 6 or 15 or 16 or 22 or 23))
            throw new NotSupportedException("Unknown RTU response length.");
        var request = pdu.ToArray();
        return ExecuteAsync(ct => ExchangeAsync(UnitId, request, ct), cancellationToken);
    }
}
