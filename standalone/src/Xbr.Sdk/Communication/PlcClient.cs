using System.Text;

namespace Xbr.Communication;

/// <summary>Common word and bit operations shared by XBR PLC drivers.</summary>
public abstract class PlcClient : DeviceSession
{
    protected PlcClient(string host, int port, bool udp, WordOrder order, TimeSpan connectTimeout, TimeSpan timeout)
        : base(host, port, udp, connectTimeout, timeout)
        => Order = Enum.IsDefined(order) ? order : throw new ArgumentOutOfRangeException(nameof(order));

    protected PlcClient(Func<CancellationToken, ValueTask<Stream>> factory, WordOrder order, TimeSpan connectTimeout, TimeSpan timeout)
        : base(factory, connectTimeout, timeout)
        => Order = Enum.IsDefined(order) ? order : throw new ArgumentOutOfRangeException(nameof(order));

    public WordOrder Order { get; }

    public abstract Task<byte[]> ReadWordsAsync(string address, int wordCount, CancellationToken cancellationToken = default);
    public abstract Task WriteWordsAsync(string address, ReadOnlyMemory<byte> words, CancellationToken cancellationToken = default);
    public abstract Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default);
    public abstract Task WriteBitsAsync(string address, ReadOnlyMemory<bool> values, CancellationToken cancellationToken = default);

    public async Task<T[]> ReadArrayAsync<T>(string address, int count, CancellationToken cancellationToken = default) where T : unmanaged
    {
        if (count is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(count));
        int words = count * WordCodec.WordsPerValue<T>();
        var data = await ReadWordsAsync(address, words, cancellationToken).ConfigureAwait(false);
        if (data.Length != words * 2) throw new FrameException("Unexpected word count.");
        return WordCodec.Decode<T>(data, Order);
    }

    public async Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default) where T : unmanaged =>
        (await ReadArrayAsync<T>(address, 1, cancellationToken).ConfigureAwait(false))[0];

    public Task WriteArrayAsync<T>(string address, ReadOnlyMemory<T> values, CancellationToken cancellationToken = default) where T : unmanaged
    {
        if (values.Length is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(values));
        return WriteWordsAsync(address, WordCodec.Encode(values.Span, Order), cancellationToken);
    }

    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default) where T : unmanaged =>
        WriteArrayAsync<T>(address, new[] { value }, cancellationToken);

    public Task<short> ReadInt16Async(string address, CancellationToken cancellationToken = default) => ReadAsync<short>(address, cancellationToken);
    public Task WriteInt16Async(string address, short value, CancellationToken cancellationToken = default) => WriteAsync(address, value, cancellationToken);
    public async Task<bool> ReadBoolAsync(string address, CancellationToken cancellationToken = default) =>
        (await ReadBitsAsync(address, 1, cancellationToken).ConfigureAwait(false))[0];
    public Task WriteBoolAsync(string address, bool value, CancellationToken cancellationToken = default) =>
        WriteBitsAsync(address, new[] { value }, cancellationToken);

    public async Task<string> ReadStringAsync(string address, int words, Encoding encoding, bool swap = false, CancellationToken cancellationToken = default)
    {
        var data = await ReadWordsAsync(address, words, cancellationToken).ConfigureAwait(false);
        return WordCodec.DecodeString(data, encoding, swap);
    }

    public Task WriteStringAsync(string address, string value, Encoding encoding, int? words = null, bool swap = false, CancellationToken cancellationToken = default) =>
        WriteWordsAsync(address, WordCodec.EncodeString(value, encoding, words, swap), cancellationToken);
}
