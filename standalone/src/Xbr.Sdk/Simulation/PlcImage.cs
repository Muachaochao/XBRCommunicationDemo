namespace Xbr.Simulation;

public interface ILocalSimulator : IAsyncDisposable
{
    int Port { get; }
    int ClientCount { get; }
    long RequestCount { get; }
}

/// <summary>Bounded local memory pool for PLC fixtures. Unwritten words read as zero.</summary>
public sealed class PlcImage
{
    private readonly Dictionary<int, byte[]> areas = new();
    private const int Size = 131072;
    private volatile bool readOnly;
    public bool ReadOnly { get => readOnly; set => readOnly = value; }

    internal static bool Fits(int start, int count, bool bits) =>
        start >= 0 && count > 0 && count <= Size && start <= (bits ? Size * 8 : Size) - count;

    // Byte offset for words. Absolute bit offset for bits. FINS bit 0 is in the low byte of a big-endian word.
    internal byte[] Transfer(int area, int start, int length, byte[]? write = null, bool bits = false, bool fins = false)
    {
        if (!Fits(start, length, bits) || write != null && write.Length != length) throw new IOException("Out of range.");
        lock (areas)
        {
            if (!areas.TryGetValue(area, out var data))
            {
                if (write == null) return new byte[length];
                if (areas.Count >= 64) throw new IOException("Simulation memory area limit reached.");
                areas.Add(area, data = new byte[Size]);
            }
            if (!bits)
            {
                if (write == null) return data.AsSpan(start, length).ToArray();
                write.CopyTo(data, start);
                return [];
            }
            var reply = write == null ? new byte[length] : [];
            for (int i = 0; i < length; i++)
            {
                int index = (start + i) / 8 ^ (fins ? 1 : 0);
                int mask = 1 << ((start + i) % 8);
                if (write == null) reply[i] = (byte)((data[index] & mask) != 0 ? 1 : 0);
                else data[index] = (byte)(write[i] == 1 ? data[index] | mask : data[index] & ~mask);
            }
            return reply;
        }
    }
}
