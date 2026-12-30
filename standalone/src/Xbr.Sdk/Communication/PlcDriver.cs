using System.Collections.ObjectModel;
using Xbr.Simulation;

namespace Xbr.Communication;

/// <summary>Connection settings used by the driver catalog. Per-protocol constructors expose additional options.</summary>
public sealed record DeviceSettings
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; }
    public WordOrder Order { get; init; }
    public int TimeoutMs { get; init; } = 3000;
    public byte Station { get; init; } = 1;
    public byte SourceNode { get; init; } = 1;
    public byte Rack { get; init; }
    public byte Slot { get; init; } = 1;
    public bool OneBased { get; init; }
    public bool MultipleWrite { get; init; }

    internal TimeSpan Timeout => TimeSpan.FromMilliseconds(TimeoutMs);
}

public enum DriverTransport { Tcp, Udp, SerialGateway }
public enum DriverAddressing { None, Station, Nodes, RackSlot }

/// <summary>A factory for an independent PLC session. No connection or outbound request is made by Create.</summary>
public sealed class PlcDriver
{
    private readonly Func<DeviceSettings, PlcClient> create;
    private readonly Func<int, DeviceLab>? start;
    private readonly Func<DeviceSettings, Func<CancellationToken, ValueTask<Stream>>, PlcClient>? serial;
    public string Id { get; }
    public string Name { get; }
    public string Family { get; }
    public DriverTransport Transport { get; }
    public DriverAddressing Addressing { get; }
    public DeviceSettings Defaults { get; }
    public IReadOnlyList<string> Examples { get; }
    public string? BitExample { get; }
    public bool HasLab => start != null;
    public bool SupportsStream => serial != null;

    public PlcDriver(string id, string name, string family, DriverTransport transport, DriverAddressing addressing,
        DeviceSettings defaults, IEnumerable<string> examples, string? bitExample, Func<DeviceSettings, PlcClient> create,
        Func<int, DeviceLab>? start = null,
        Func<DeviceSettings, Func<CancellationToken, ValueTask<Stream>>, PlcClient>? serial = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) throw new ArgumentException("Invalid driver ID.", nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(examples);
        ArgumentNullException.ThrowIfNull(create);
        Id = id;
        Name = name;
        Family = family;
        Transport = transport;
        Addressing = addressing;
        Defaults = defaults;
        Examples = Array.AsReadOnly(examples.ToArray());
        if (Examples.Count == 0 || Examples.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Supply sample word addresses.", nameof(examples));
        BitExample = bitExample;
        this.create = create;
        this.start = start;
        this.serial = serial;
    }

    public PlcClient Create(DeviceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.TimeoutMs is < 1 or > 600000) throw new ArgumentOutOfRangeException(nameof(settings.TimeoutMs));
        return create(settings);
    }

    /// <summary>Provides a fresh owned duplex stream on every connection. Host and Port are ignored.</summary>
    public PlcClient CreateStream(DeviceSettings settings, Func<CancellationToken, ValueTask<Stream>> factory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(factory);
        if (settings.TimeoutMs is < 1 or > 600000) throw new ArgumentOutOfRangeException(nameof(settings.TimeoutMs));
        return serial == null ? throw new NotSupportedException($"No stream transport for {Name}.") : serial(settings, factory);
    }

    /// <summary>Starts a loopback-only simulator. The system picks an available port when zero is specified.</summary>
    public DeviceLab StartLab(int port = 0)
    {
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return start == null ? throw new NotSupportedException($"No simulator for {Name}.") : start(port);
    }

    public override string ToString() => Name;
}

/// <summary>Immutable registry. Extend a private copy without modifying other applications or sessions.</summary>
public sealed class DriverRegistry
{
    private readonly IReadOnlyDictionary<string, PlcDriver> byId;
    public IReadOnlyList<PlcDriver> All { get; }

    public DriverRegistry(IEnumerable<PlcDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        var items = drivers.ToArray();
        if (items.Any(d => d == null)) throw new ArgumentException("A driver cannot be null.", nameof(drivers));
        byId = new ReadOnlyDictionary<string, PlcDriver>(items.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase));
        All = Array.AsReadOnly(items);
    }

    public DriverRegistry With(params PlcDriver[] drivers) => new(All.Concat(drivers));

    public PlcDriver Get(string id) => byId.TryGetValue(id, out var driver)
        ? driver : throw new KeyNotFoundException($"Unknown XBR driver: {id}");
}
