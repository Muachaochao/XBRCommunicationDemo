using Xbr.Communication;

namespace Xbr.Simulation;

/// <summary>A real listening simulator with direct access to the sample word area. No external endpoint is used.</summary>
public sealed class DeviceLab : IAsyncDisposable
{
    private readonly Action<int, short[]> update;
    private readonly Action<bool> protect;
    public ILocalSimulator Simulator { get; }
    public int Port => Simulator.Port;
    public long RequestCount => Simulator.RequestCount;

    public DeviceLab(ILocalSimulator simulator, Action<int, short[]> update, Action<bool> protect)
    {
        Simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
        this.update = update ?? throw new ArgumentNullException(nameof(update));
        this.protect = protect ?? throw new ArgumentNullException(nameof(protect));
    }

    /// <summary>Zero-based word index relative to the driver's first example address.</summary>
    public void SetWords(int relativeIndex, params short[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (relativeIndex < 0 || values.Length < 1 || relativeIndex > 65536 - values.Length)
            throw new ArgumentOutOfRangeException(nameof(relativeIndex));
        update(relativeIndex, values);
    }

    public void SetReadOnly(bool enabled) => protect(enabled);
    public ValueTask DisposeAsync() => Simulator.DisposeAsync();
}
