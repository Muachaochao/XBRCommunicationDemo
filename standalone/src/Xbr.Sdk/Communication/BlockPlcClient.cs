namespace Xbr.Communication;

/// <summary>Base for drivers with one contiguous word or bit area per request.</summary>
public abstract class BlockPlcClient : PlcClient
{
    protected BlockPlcClient(string host, int port, bool udp, WordOrder order, TimeSpan timeout)
        : base(host, port, udp, order, timeout, timeout) { }

    protected BlockPlcClient(Func<CancellationToken, ValueTask<Stream>> factory, WordOrder order, TimeSpan timeout)
        : base(factory, order, timeout, timeout) { }

    protected readonly record struct AreaAddress(byte Area, int Index, int Stride = 1, ushort Bank = 0);

    /// <summary>Validate the entire range, including its last address, before any I/O.</summary>
    protected abstract AreaAddress Parse(string address, int count, bool bits, bool write);
    protected abstract int Limit(bool bits, bool write);

    /// <summary>Read when payload is null, otherwise write. Bits are one byte each, 0 or 1.</summary>
    protected abstract Task<byte[]> TransferAsync(AreaAddress address, int count, bool bits, byte[]? payload, CancellationToken token);

    private Task<byte[]> Transfer(string raw, int count, bool bits, byte[]? payload, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        if (count is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(count));
        var address = Parse(raw.Trim(), count, bits, payload != null);
        if (payload != null && count > Limit(bits, true))
            throw new ArgumentOutOfRangeException(nameof(count), "Use a single write within the device block limit.");
        return ExecuteAsync(async ct =>
        {
            int block = Limit(bits, payload != null);
            if (block < 1) throw new InvalidOperationException("Invalid negotiated block size.");
            if (payload != null)
            {
                if (count > block) throw new ArgumentOutOfRangeException(nameof(count));
                return await TransferAsync(address, count, bits, payload, ct).ConfigureAwait(false);
            }
            var buffer = new byte[bits ? count : 2 * count];
            for (int n = 0; n < count; n += block)
            {
                int take = Math.Min(count - n, block);
                var start = address with { Index = checked(address.Index + n * address.Stride) };
                var data = await TransferAsync(start, take, bits, null, ct).ConfigureAwait(false);
                if (data.Length != (bits ? take : take * 2)) throw new FrameException("Unexpected block size.");
                data.CopyTo(buffer, bits ? n : n * 2);
            }
            return buffer;
        }, cancellationToken);
    }

    public sealed override Task<byte[]> ReadWordsAsync(string address, int wordCount, CancellationToken cancellationToken = default) =>
        Transfer(address, wordCount, false, null, cancellationToken);

    public sealed override Task WriteWordsAsync(string address, ReadOnlyMemory<byte> words, CancellationToken cancellationToken = default)
    {
        if (words.Length is < 2 or > 131072 || (words.Length & 1) != 0) throw new ArgumentOutOfRangeException(nameof(words));
        return Transfer(address, words.Length / 2, false, words.ToArray(), cancellationToken);
    }

    public sealed override async Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
    {
        var bytes = await Transfer(address, count, true, null, cancellationToken).ConfigureAwait(false);
        return Array.ConvertAll(bytes, b => b == 1);
    }

    public sealed override Task WriteBitsAsync(string address, ReadOnlyMemory<bool> values, CancellationToken cancellationToken = default)
    {
        if (values.Length is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(values));
        var payload = new byte[values.Length];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(values.Span[i] ? 1 : 0);
        return Transfer(address, values.Length, true, payload, cancellationToken);
    }
}
