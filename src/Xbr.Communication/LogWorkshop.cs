using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using HslCommunication.LogNet;

namespace Xbr.Communication;

public enum LogAction { Message, Line, Description, Exception, DemoFault }
public sealed record LogOptions(string Level, string SaveLevel, string Keyword, string Text, bool WithBom = true, bool Cancel = false, int Offset = 0);
public sealed record LogReply(string State, string Example, string Sample, long Dropped, long AddedBytes);
public sealed record LogLoad(string Name, string Text, long Size, bool Cut, LogRow[] Rows);
public sealed record LogRow(int Number, string Level, string Time, string Thread, string Keyword, string Text, string Raw)
{
    public string DisplayLevel => Level == "None" ? "附注" : Level;
    public string Clock => Time.Length > 11 ? Time[11..] : Time;
    public string Preview => (Text.Length > 100 ? Text[..100] + "…" : Text).ReplaceLineEndings(" ");
    public bool IsError => Level is "FATAL" or "ERROR";
    public bool IsWarning => Level == "WARN";
}
public sealed record LoadSummary(int Submitted, long Observed, long Dropped, long WrittenBytes, long Milliseconds, bool Cancelled);

/// The original uses log.txt relative to the process directory. Keep the native tool's
/// file inside its own app-data folder, separate from external files opened for analysis.
public sealed class LogWorkshop(string directory)
{
    public static readonly string[] Levels = Enum.GetNames<HslMessageDegree>();
    public const int BigRun = 3 * 330000;
    public const int LoadLimit = 2 * 1024 * 1024;
    public const int RowsLimit = 5000;
    private static readonly SemaphoreSlim serial = new(1, 1);
    public string Filename { get; } = Path.GetFullPath(Path.Combine(directory, "log.txt"));
    private long Size => File.Exists(Filename) ? new FileInfo(Filename).Length : 0;
    private static HslMessageDegree Parse(string value) => Enum.TryParse<HslMessageDegree>(value, out var parsed) && Enum.IsDefined(parsed)
        ? parsed : throw new ArgumentException("日志级别无效。");
    private static string Safe(string text) => System.Text.Json.JsonSerializer.Serialize(text, new System.Text.Json.JsonSerializerOptions
    { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static LogNetSingle Create(string path, LogOptions config)
    {
        if (config.Offset is < -24 or > 24) throw new ArgumentException("时间偏移须在 -24 到 24 小时之间。");
        if (config.Keyword.Length > 256 || config.Text.Length > 65536) throw new ArgumentException("关键字限 256 字符，正文限 65536 字符。");
        var threshold = Parse(config.SaveLevel);
        var service = new LogNetSingle(path)
        {
            ConsoleOutput = false,
            EncoderShouldEmitUTF8Identifier = config.WithBom,
            HourDeviation = config.Offset,
            MaxCacheCount = 32768
        };
        service.FiltrateKeyword("123");
        service.SetMessageDegree(threshold);
        return service;
    }

    private static TaskCompletionSource AttachBarrier(LogNetSingle writer, Action<HslMessageItem> before, out string marker)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = marker = Guid.NewGuid().ToString("N");
        writer.BeforeSaveToFile += (_, e) =>
        {
            if (e.HslMessage.Text == token) { e.HslMessage.Cancel = true; done.TrySetResult(); }
            else before(e.HslMessage);
        };
        return done;
    }

    public async Task<LogReply> RecordAsync(LogAction action, LogOptions config, bool sample = false, CancellationToken token = default)
    {
        var degree = Parse(config.Level);
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async () =>
            {
                if (!sample) Directory.CreateDirectory(Path.GetDirectoryName(Filename)!);
                long prior = sample ? 0 : Size;
                var captured = new List<string>();
                string code, keyword = Safe(config.Keyword);
                long lost;
                using (var log = Create(sample ? "" : Filename, config))
                {
                    var flushed = AttachBarrier(log, m =>
                    {
                        if (config.Cancel) m.Cancel = true;
                        if (!m.Cancel && m.KeyWord != "123") captured.Add(m.ToString());
                    }, out var marker);
                    switch (action)
                    {
                        case LogAction.Message:
                            log.RecordMessage(degree, config.Keyword, config.Text);
                            code = $"logNet.RecordMessage(HslMessageDegree.{degree}, {keyword}, {Safe(config.Text)});";
                            break;
                        case LogAction.Line:
                            log.WriteNewLine(); code = "logNet.WriteNewLine();"; break;
                        case LogAction.Description:
                            log.WriteDescrition(config.Text); code = $"logNet.WriteDescrition({Safe(config.Text)});"; break;
                        case LogAction.Exception:
                        case LogAction.DemoFault:
                            try
                            {
                                if (action == LogAction.DemoFault) throw new NullReferenceException("示例对象未初始化，已在当前页捕获。");
                                int zero = 0;
                                _ = 100 / zero;
                            }
                            catch (Exception ex)
                            {
                                log.WriteException(config.Keyword, ex);
                            }
                            code = $"logNet.WriteException({keyword}, ex);";
                            break;
                        default: throw new ArgumentException("未知写入方式。");
                    }
                    // A cancelled in-band marker runs after the preceding message on HSL's single writer.
                    log.WriteAnyString(marker);
                    await flushed.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    lost = log.GetDropLogCount();
                }
                long delta = sample ? 0 : Math.Max(0, Size - prior);
                var state = config.Cancel ? "已取消存储" : captured.Count == 0 ? "已按级别或关键字过滤" :
                    sample ? "已生成内存示例" : delta > 0 ? $"已写入 {delta:N0} B" : throw new IOException("HSL 未能写入日志文件，请检查目录和文件占用。");
                return new LogReply(state, code, string.Join(Environment.NewLine, captured), lost, delta);
            }, token).ConfigureAwait(false);
        }
        finally { serial.Release(); }
    }

    public async Task<LoadSummary> StressAsync(int count, LogOptions options, IProgress<int>? progress, CancellationToken token)
    {
        if (count < 1 || count > BigRun) throw new ArgumentOutOfRangeException(nameof(count));
        if (options.Cancel || Parse(options.SaveLevel) < HslMessageDegree.INFO)
            throw new ArgumentException("并发测试写入 INFO，请先取消“取消存储”并允许 INFO。");
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Filename)!);
            long prior = Size, observed = 0;
            int submitted = 0;
            var clock = Stopwatch.StartNew();
            long dropped;
            using (var log = Create(Filename, options))
            {
                var flushed = AttachBarrier(log, _ => Interlocked.Increment(ref observed), out var marker);
                var tasks = Enumerable.Range(0, 3).Select(index => Task.Factory.StartNew(() =>
                {
                    for (int i = index; i < count; i += 3)
                    {
                        if (token.IsCancellationRequested) break;
                        // Cap outstanding messages on low-memory stations. Report HSL's own drop counter separately.
                        var wait = Stopwatch.GetTimestamp();
                        while (Volatile.Read(ref submitted) - Interlocked.Read(ref observed) - log.GetDropLogCount() > 8192)
                        {
                            if (token.IsCancellationRequested) return;
                            if (Stopwatch.GetElapsedTime(wait).TotalMilliseconds > 15000) throw new TimeoutException("HSL 日志队列长时间未排空。");
                            Thread.Sleep(2);
                        }
                        log.WriteInfo("key", "这是一条测试日志");
                        int n = Interlocked.Increment(ref submitted);
                        if (n % 2000 == 0) progress?.Report(n);
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
                await Task.WhenAll(tasks).ConfigureAwait(false);
                log.WriteAnyString(marker);
                await flushed.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                dropped = log.GetDropLogCount();
            }
            progress?.Report(submitted);
            var delta = Size - prior;
            if (submitted > 0 && delta <= 0) throw new IOException("日志未写入，请检查文件占用。");
            return new(submitted, observed, dropped, delta, clock.ElapsedMilliseconds, token.IsCancellationRequested);
        }
        finally { serial.Release(); }
    }

    public async Task<string?> BackupAndClearAsync(CancellationToken token = default)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Size == 0) return null;
            var backup = Filename + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak";
            await using var source = new FileStream(Filename, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 65536, true);
            await using (var copy = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await source.CopyToAsync(copy, token).ConfigureAwait(false);
                await copy.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            source.SetLength(0);
            return backup;
        }
        finally { serial.Release(); }
    }

    public async Task<LogLoad> ReadAsync(CancellationToken token = default)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!File.Exists(Filename)) return new("log.txt", "", 0, false, []);
            await using var input = new FileStream(Filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, true);
            return await ReadAsync(input, "log.txt", token).ConfigureAwait(false);
        }
        finally { serial.Release(); }
    }

    public static async Task<LogLoad> ReadAsync(Stream input, string name, CancellationToken token = default)
    {
        if (!input.CanRead || !input.CanSeek) throw new IOException("请选择可读取的本地日志。");
        var size = input.Length;
        int take = (int)Math.Min(size, LoadLimit);
        var bytes = new byte[take];
        input.Seek(size - take, SeekOrigin.Begin);
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            if (size > take)
            {
                int boundary = text.IndexOf('\u0002');
                if (boundary < 0) boundary = text.IndexOf('\n');
                if (boundary >= 0) text = text[boundary..];
            }
            return ParseLog(text, name, size, size > take);
        }, token).ConfigureAwait(false);
    }

    private static readonly Regex Header = new(@"^\[(?<level>[^\]]{1,12})\]\s+(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3})\s*(?:Thread:?\s*\[(?<thread>\d+)\]\s*)?",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static LogLoad ParseLog(string raw, string name, long bytes = 0, bool clipped = false)
    {
        var list = new List<LogRow>();
        char separator = raw.Contains('\u0002') ? '\u0002' : '\n';
        var remaining = raw.AsSpan();
        int end = remaining.Length;
        while (end > 0)
        {
            int start = remaining[..end].LastIndexOf(separator);
            var segment = remaining[(start + 1)..end].Trim("\r\n");
            end = start;
            if (segment.Length == 0) continue;
            if (list.Count == RowsLimit) { clipped = true; break; }
            string record = segment.ToString();
            var m = Header.Match(record);
            string level = m.Groups["level"].Value.Trim().ToUpperInvariant() switch
            {
                "致命" or "致死" or "FATAL" => "FATAL",
                "错误" or "ERROR" => "ERROR",
                "警告" or "警示" or "WARN" => "WARN",
                "信息" or "INFO" => "INFO",
                "调试" or "DEBUG" => "DEBUG",
                _ => "None"
            };
            string text = record[m.Length..], key = "";
            int split = text.IndexOf(" : ", StringComparison.Ordinal);
            if (m.Success && split is >= 0 and <= 256) { key = text[..split]; text = text[(split + 3)..]; }
            list.Add(new(0, level, m.Groups["time"].Value, m.Groups["thread"].Value, key, text, record));
        }
        list.Reverse();
        for (int i = 0; i < list.Count; i++) list[i] = list[i] with { Number = i + 1 };
        return new(name, raw.Replace("\u0002", ""), bytes, clipped, list.ToArray());
    }
}
