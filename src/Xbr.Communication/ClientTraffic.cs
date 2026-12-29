using HslCommunication.Core.Net;
using HslCommunication.LogNet;

namespace Xbr.Communication;

public sealed record ClientFrame(long No, string Time, string Direction, string Content, bool Binary, int Length, bool Truncated)
{
    public string Preview => Content.Length <= 90 ? Content : Content[..90] + "…";
    public string Size => Binary ? $"{Length} B" : $"{Length} 字符";
    public bool IsTx => Direction == "TX";
    public bool CanFill => Binary && !Truncated && Direction == "TX";
}

public sealed record FrameSnapshot(long Total, long Tx, long Rx, long Dropped, long Revision, ClientFrame[] Items);

// HSL reports binary and plain text protocols differently. Preserve the library's
// text representation for ASCII drivers, never turn it into a replayable frame.
public sealed class ClientTraffic
{
    // One short in-memory handoff only. The optional monitor performs filtering and file IO later.
    private event Action<ClientFrame>? frameReady;
    internal void Subscribe(Action<ClientFrame> receive, bool enable)
    {
        lock (sync)
        {
            frameReady -= receive;
            if (!enable) return;
            foreach (var row in buffer) receive(row);
            frameReady += receive;
        }
    }

    private void Publish(ClientFrame frame)
    {
        buffer.Enqueue(frame);
        frameReady?.Invoke(frame);
    }

    public const int MaxRecords = 200;
    public const int MaxLength = 4096;
    private readonly object sync = new();
    private readonly Queue<ClientFrame> buffer = new(MaxRecords);
    private LogNetSingle? sink;
    private BinaryCommunication? source;
    private NetworkBase? legacySource;
    private long sequence, received, sent, revision, dropped;
    public bool Recording { get; private set; }

    internal void Change(bool enabled, BinaryCommunication? active)
    {
        if (enabled == Recording && ReferenceEquals(source, active)) return;
        Detach();
        Recording = enabled;
        if (enabled && active != null) Attach(active, false);
    }

    internal void Attach(BinaryCommunication device, bool reset = true)
    {
        Detach();
        if (reset) Clear();
        if (!Recording) return;
        var logger = CreateLogger();
        lock (sync) { source = device; sink = logger; }
        device.LogNet = logger;
    }

    internal void Start(NetworkBase device)
    {
        Detach();
        Clear();
        Recording = true;
        var logger = CreateLogger();
        lock (sync) { legacySource = device; sink = logger; }
        device.LogNet = logger;
    }

    private LogNetSingle CreateLogger()
    {
        var logger = new LogNetSingle("") { MaxCacheCount = 512, ConsoleOutput = false };
        logger.BeforeSaveToFile += (_, args) => OnMessage(logger, args);
        return logger;
    }

    internal void Detach()
    {
        LogNetSingle? logger;
        lock (sync)
        {
            logger = sink;
            if (logger == null) return;
            if (source?.LogNet == logger) source.LogNet = null;
            if (legacySource?.LogNet == logger) legacySource.LogNet = null;
            legacySource = null;
            dropped += logger.GetDropLogCount();
            sink = null;
            source = null;
            revision++;
        }
        logger.Dispose();
    }

    private void OnMessage(LogNetSingle sender, HslEventArgs args)
    {
        var message = args.HslMessage;
        message.Cancel = true;
        string line = message.Text ?? "";
        int split = line.IndexOfAny([':', '：']);
        if (split <= 0 || split > 20) return;
        string direction = line[..split].Trim().ToUpperInvariant() switch
        {
            "发送" or "SEND" or "SENT" or "TX" => "TX",
            "接收" or "RECEIVE" or "RECEIVED" or "RECV" or "RX" => "RX",
            _ => ""
        };
        if (direction.Length == 0) return;
        var payload = line.AsSpan(split + 1).Trim();
        if (payload.Length == 0) return;
        bool binary = (payload.Length + 1) % 3 == 0;
        for (int i = 0; binary && i < payload.Length; i++)
            binary = i % 3 == 2 ? payload[i] == ' ' : char.IsAsciiHexDigit(payload[i]);
        int length = binary ? (payload.Length + 1) / 3 : payload.Length;
        bool truncated = length > MaxLength;
        string content = payload[..Math.Min(binary ? MaxLength * 3 - 1 : MaxLength, payload.Length)].ToString();
        lock (sync)
        {
            if (sink == null || !ReferenceEquals(sender, sink)) return;
            if (direction == "TX") sent++; else received++;
            if (buffer.Count == MaxRecords) buffer.Dequeue();
            Publish(new(++sequence, message.Time.ToString("HH:mm:ss.fff"), direction, content, binary, length, truncated));
            revision++;
        }
    }

    internal void RecordFrame(bool transmit, ReadOnlySpan<byte> data)
    {
        int length = Math.Min(MaxLength, data.Length);
        string text = string.Create(Math.Max(0, length * 3 - 1), data[..length].ToArray(), static (destination, bytes) =>
        {
            const string hex = "0123456789ABCDEF";
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i != 0) destination[3 * i - 1] = ' ';
                destination[3 * i] = hex[bytes[i] >> 4];
                destination[3 * i + 1] = hex[bytes[i] & 15];
            }
        });
        lock (sync)
        {
            if (transmit) sent++; else received++;
            if (buffer.Count == MaxRecords) buffer.Dequeue();
            Publish(new(++sequence, DateTime.Now.ToString("HH:mm:ss.fff"), transmit ? "TX" : "RX", text, true, data.Length, length < data.Length));
            revision++;
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            buffer.Clear();
            received = sent = 0;
            dropped = -(sink?.GetDropLogCount() ?? 0);
            revision++;
        }
    }
    public long Revision { get { lock (sync) return revision; } }
    public FrameSnapshot Snapshot()
    {
        lock (sync) return new(received + sent, sent, received, Math.Max(0, dropped + (sink?.GetDropLogCount() ?? 0)), revision, buffer.Reverse().ToArray());
    }
}

public abstract class TraceableDevice : MonitoredDevice
{
    public ClientTraffic Traffic { get; } = new();

    // Change the logger under the same lock as reads, writes and disconnects.
    public Task SetTraceAsync(bool enabled) => Execute(() =>
    {
        if (enabled && ActiveClient is { } client && DltMeter.Handles(client))
            throw new InvalidOperationException("电表指令可能包含口令，已关闭报文记录。");
        Traffic.Change(enabled, ActiveClient as BinaryCommunication);
        return true;
    });
}
