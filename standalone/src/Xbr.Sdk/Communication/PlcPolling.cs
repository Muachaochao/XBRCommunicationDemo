using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Xbr.Communication;

public sealed record PlcPoint(string Name, string Address, PlcDataType Type = PlcDataType.Int16, int Count = 1);
public sealed record PointReading(PlcPoint Point, DateTimeOffset Timestamp, string? Value, string? Error, int? ErrorCode)
{
    public bool Success => Error == null;
}
public sealed record PlcScan(long Sequence, DateTimeOffset StartedAt, TimeSpan Duration, IReadOnlyList<PointReading> Readings);

public static class PlcPolling
{
    /// <summary>Reads one immutable point list sequentially. Per-point input errors and remote exceptions are isolated.</summary>
    public static async Task<PlcScan> ReadScanAsync(this PlcClient client, IReadOnlyList<PlcPoint> points,
        long sequence = 1, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(points));
        var start = DateTimeOffset.UtcNow;
        long watch = Stopwatch.GetTimestamp();
        var results = new PointReading[points.Count];
        for (int i = 0; i < results.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var point = points[i] ?? throw new ArgumentException("Point must not be null.", nameof(points));
            try
            {
                var value = await client.ReadTextAsync(point.Address, point.Type, point.Count,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                results[i] = new(point, DateTimeOffset.UtcNow, value, null, null);
            }
            catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or NotSupportedException or DeviceReplyException)
            {
                results[i] = new(point, DateTimeOffset.UtcNow, null, error.Message, (error as DeviceReplyException)?.Code);
            }
        }
        return new(sequence, start, Stopwatch.GetElapsedTime(watch), Array.AsReadOnly(results));
    }

    /// <summary>One outstanding read at a time, no backlog. Break after a scan to stop without cancelling an in-flight read.</summary>
    public static async IAsyncEnumerable<PlcScan> WatchAsync(this PlcClient client, IEnumerable<PlcPoint> points,
        TimeSpan interval, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (interval.TotalMilliseconds is < 1 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(interval));
        var snapshot = points.Take(10001).ToArray();
        using var timer = new PeriodicTimer(interval);
        long n = 0;
        do
        {
            yield return await client.ReadScanAsync(snapshot, ++n, cancellationToken).ConfigureAwait(false);
        } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }
}
