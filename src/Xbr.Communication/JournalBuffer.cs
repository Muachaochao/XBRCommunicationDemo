using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Xbr.Communication;

public enum JournalSeverity { None, FATAL, ERROR, WARN, INFO, DEBUG }

public sealed record JournalEntry(long Number, int DeviceId, string Device, string Time, JournalSeverity Level,
    string Origin, string Direction, string Text, string Size = "", bool Truncated = false)
{
    public string Preview => (Text.Length > 110 ? Text[..110] + "…" : Text).ReplaceLineEndings(" ");
    public string Detail => Truncated ? Text + Environment.NewLine + "只保留报文前段，原长度 " + Size : Text;
    public string Line => $"[{Time}] [{Level}] [{Single(Device)}] [{Origin} {Direction}] {Single(Text)}" + (Truncated ? $" (截断，原长度 {Size})" : "");
    private static string Single(string value) => value.Replace("\r", "\\r").Replace("\n", "\\n");
    public string Category => Direction is "RX" or "TX" ? Direction : Level.ToString();
    public bool IsError => Level is JournalSeverity.ERROR or JournalSeverity.FATAL;
}

/// Collectors do not touch Avalonia or perform IO on the device callback thread.
public sealed class JournalBuffer
{
    public const int MaxPending = 8192;
    public const int MaxCharacters = 2 * 1024 * 1024;
    public const int MaxLength = 12288;
    private readonly Queue<JournalEntry> pending = new();
    private readonly object sync = new();
    private int characters;
    private long number, dropped;

    public long Dropped { get { lock (sync) return dropped; } }
    public JournalFeed CreateFeed(int id, string title) => new(this, id, title);
    public JournalEntry[] Take()
    {
        lock (sync)
        {
            if (pending.Count == 0) return [];
            var batch = pending.ToArray();
            pending.Clear();
            characters = 0;
            return batch;
        }
    }
    public void Clear()
    {
        lock (sync)
        {
            pending.Clear();
            characters = 0;
            dropped = 0;
        }
    }
    internal void Add(int id, string title, string time, JournalSeverity level, string source,
        string direction, string value, string size = "", bool cut = false)
    {
        if (value.Length > MaxLength)
        {
            cut = true;
            size = value.Length + " 字符";
            value = value[..MaxLength];
        }
        lock (sync)
        {
            while (pending.Count >= MaxPending || characters + value.Length > MaxCharacters)
            {
                characters -= pending.Dequeue().Text.Length;
                dropped++;
            }
            characters += value.Length;
            pending.Enqueue(new(++number, id, title, time, level, source, direction, value, size, cut));
        }
    }
}

public sealed class JournalFeed : IDisposable
{
    private readonly JournalBuffer queue;
    private readonly int id;
    private string name;
    private ClientTraffic? client;
    private ServerTraffic? server;
    private volatile bool disposed;
    internal JournalFeed(JournalBuffer target, int deviceId, string title)
    {
        queue = target;
        id = deviceId;
        name = title;
    }
    public void Rename(string title) => Volatile.Write(ref name, title);
    public void Message(string text, JournalSeverity level = JournalSeverity.INFO, string source = "运行", string? time = null)
    {
        if (!disposed) queue.Add(id, Volatile.Read(ref name), time ?? DateTime.Now.ToString("HH:mm:ss.fff"), level, source, "事件", text);
    }
    public void Bind(ClientTraffic? outbound, ServerTraffic? listener)
    {
        if (disposed) throw new ObjectDisposedException(nameof(JournalFeed));
        if (client != outbound)
        {
            client?.Subscribe(ClientFrameReceived, false);
            client = outbound;
            client?.Subscribe(ClientFrameReceived, true);
        }
        if (server != listener)
        {
            server?.Subscribe(ServerFrameReceived, false);
            server = listener;
            server?.Subscribe(ServerFrameReceived, true);
        }
    }
    private void ClientFrameReceived(ClientFrame frame)
    {
        if (!disposed) queue.Add(id, Volatile.Read(ref name), frame.Time, JournalSeverity.DEBUG, "客户端", frame.Direction, frame.Content, frame.Size, frame.Truncated);
    }
    private void ServerFrameReceived(ServerFrame frame)
    {
        if (!disposed) queue.Add(id, Volatile.Read(ref name), frame.Time, JournalSeverity.DEBUG, "服务端", frame.Direction, frame.Hex, frame.Length + " B", frame.Truncated);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        client?.Subscribe(ClientFrameReceived, false);
        server?.Subscribe(ServerFrameReceived, false);
        client = null;
        server = null;
    }
}

public sealed class JournalFilter
{
    private readonly Regex? regex;
    private readonly string text;
    private readonly int source, kind;
    private readonly JournalSeverity threshold;
    public JournalFilter(int deviceId, int category, JournalSeverity level, string query, bool pattern)
    {
        source = deviceId;
        kind = category;
        threshold = level;
        text = query.Trim();
        if (pattern && text.Length > 0)
        {
            if (text.Length > 256) throw new ArgumentException("正则表达式限 256 个字符。");
            regex = new Regex(text, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(35));
        }
    }
    public bool Matches(JournalEntry row)
    {
        if (source != 0 && row.DeviceId != source || row.Level > threshold) return false;
        if (kind == 1 && row.Direction != "TX" || kind == 2 && row.Direction != "RX" || kind == 3 && row.Direction != "事件") return false;
        if (text.Length == 0) return true;
        return regex != null ? regex.IsMatch(row.Line) : row.Line.Contains(text, StringComparison.OrdinalIgnoreCase);
    }
}

/// File output is opt-in and bounded. Never block a network callback or grow an unlimited writer backlog.
public sealed class JournalWriter : IAsyncDisposable
{
    private readonly Channel<string> lines = Channel.CreateBounded<string>(new BoundedChannelOptions(2048)
    { SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task running;
    private int queuedCharacters;
    private long dropped, written;
    private volatile string? error;
    public long Dropped => Interlocked.Read(ref dropped);
    public long Written => Interlocked.Read(ref written);
    public string? Error => error;
    public JournalWriter(Stream destination)
    {
        if (!destination.CanWrite) throw new ArgumentException("日志文件不可写。");
        if (destination.CanSeek) destination.Seek(0, SeekOrigin.End);
        running = Task.Run(() => Consume(destination));
    }

    public void Append(JournalEntry entry)
    {
        var line = entry.Line;
        if (Interlocked.Add(ref queuedCharacters, line.Length) <= JournalBuffer.MaxCharacters && lines.Writer.TryWrite(line)) return;
        Interlocked.Add(ref queuedCharacters, -line.Length);
        Interlocked.Increment(ref dropped);
    }

    private async Task Consume(Stream destination)
    {
        try
        {
            await using var stream = destination;
            await using var output = new StreamWriter(stream, new UTF8Encoding(false), 32768, leaveOpen: true);
            while (await lines.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (lines.Reader.TryRead(out var line))
                {
                    Interlocked.Add(ref queuedCharacters, -line.Length);
                    await output.WriteLineAsync(line).ConfigureAwait(false);
                    Interlocked.Increment(ref written);
                }
                await output.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            lines.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lines.Writer.TryComplete();
        await running.ConfigureAwait(false);
    }
}
