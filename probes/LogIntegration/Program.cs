using System.Text;
using System.Text.Json;
using Xbr.Communication;

var folder = Path.GetFullPath(Path.Combine("artifacts", "log-test-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(folder);
var log = new LogWorkshop(folder);
int total = 0;
void Assert(bool valid, string reason)
{
    if (!valid) throw new Exception(reason);
    total++;
}
var basis = new LogOptions("DEBUG", "DEBUG", "station", "unit test");
try
{
    var sample = await log.RecordAsync(LogAction.Message, basis, true);
    Assert(!File.Exists(log.Filename) && sample.Sample.Contains("unit test"), "F5 is dry");
    Assert(LogWorkshop.ParseLog(sample.Sample,"memory").Rows is [{ Level:"DEBUG",Keyword:"station" }], "Memory format "+sample.Sample);
    foreach (var level in new[] { "DEBUG", "INFO", "WARN", "ERROR", "FATAL" })
    {
        var op = basis with { Level = level, Text = "测试日志 " + level };
        var result = await log.RecordAsync(LogAction.Message, op);
        Assert(result.AddedBytes > 0 && result.Dropped == 0 && result.Example.Contains(level), "write " + level);
        var current = await log.ReadAsync();
        Assert(current.Rows[^1] is { Thread.Length: > 0, Keyword: "station" } row && row.Text == op.Text && row.Level == level,
            level + " parse " + current.Rows[^1]);
    }
    var bytes = File.ReadAllBytes(log.Filename);
    Assert(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "UTF8 BOM");
    Assert(bytes.Contains((byte)2), "STX");
    foreach (var op in new[] { basis with { Cancel = true }, basis with { SaveLevel = "WARN" }, basis with { Keyword = "123" } })
    {
        var result = await log.RecordAsync(LogAction.Message, op);
        Assert(result.AddedBytes == 0 && bytes.SequenceEqual(File.ReadAllBytes(log.Filename)), result.State);
    }
    var shifted = await log.RecordAsync(LogAction.Message, basis with { Offset = 3 });
    Assert(Math.Abs((DateTime.Parse((await log.ReadAsync()).Rows[^1].Time) - DateTime.Now).TotalMinutes - 180) < 1, "Hour offset");
    foreach (var action in new[] { LogAction.Line, LogAction.Description, LogAction.Exception, LogAction.DemoFault })
    {
        var result = await log.RecordAsync(action, basis);
        Assert(result.AddedBytes > 0 && result.Example.Contains("logNet.Write"), action.ToString());
    }
    var doc = await log.ReadAsync();
    Assert(doc.Text.Contains("DivideByZeroException") && doc.Text.Contains("NullReferenceException"), "Exceptions survived");
    var backup = await log.BackupAndClearAsync();
    Assert(File.Exists(backup!) && new FileInfo(backup!).Length == doc.Size && (await log.ReadAsync()).Rows.Length == 0, "Backup before clear");
    var noBom = await log.RecordAsync(LogAction.Message, basis with { WithBom = false });
    Assert(noBom.AddedBytes > 0 && !File.ReadAllBytes(log.Filename).AsSpan().StartsWith(Encoding.UTF8.Preamble), "No BOM");
    try { await log.RecordAsync(LogAction.Message, basis with { Offset = 45 }); throw new Exception("Offset outside limits accepted"); }
    catch (ArgumentException) { total++; }
    var cancel = new CancellationTokenSource();
    cancel.Cancel();
    try { await log.StressAsync(1000, basis, null, cancel.Token); throw new Exception("Ignored cancellation"); }
    catch (OperationCanceledException) { total++; }
    int requested = args.Contains("--large") ? LogWorkshop.BigRun : 3000;
    var tested = await log.StressAsync(requested, basis, null, default);
    Assert(tested.Submitted == requested && tested.Observed + tested.Dropped == requested && tested.Dropped == 0 && tested.WrittenBytes > 0, "Stress " + tested);
    var rows = await log.ReadAsync();
    Assert(rows.Rows.Length == Math.Min(requested + 1, LogWorkshop.RowsLimit) && rows.Rows[^1].Keyword == "key", "Tail " + rows.Rows.Length);
    int count = File.ReadLines(log.Filename).Count(line => line.Contains("key : 这是一条测试日志"));
    Assert(count == requested, "Saved " + count + " / " + requested);
    var fixture = string.Join("\n", Enumerable.Range(0, LogWorkshop.RowsLimit + 22).Select(i => "line " + i));
    var cut = LogWorkshop.ParseLog(fixture, "plain.txt");
    Assert(cut.Cut && cut.Rows.Length == LogWorkshop.RowsLimit && cut.Rows[0].Text == "line 22", "Plain limit");
    await using var external = new MemoryStream(Encoding.UTF8.GetBytes(fixture));
    var offline = await LogWorkshop.ReadAsync(external, "external.txt");
    Assert(offline.Rows.Length == LogWorkshop.RowsLimit && external.Length == Encoding.UTF8.GetByteCount(fixture), "External read only");
    Console.WriteLine($"Log workshop: {total} checks, {count} stored, {tested.Dropped} dropped, {tested.Milliseconds} ms.");
    if (args.Contains("--large"))
        File.WriteAllText("docs/baseline/log-throughput.json", JsonSerializer.Serialize(new
        {
            total,
            workers = 3,
            tested,
            actualLines = count,
            note = "HSL LogNetSingle. Three offline producers. At most about 8192 outstanding messages, so throughput is not directly comparable with the original unbounded producer loop."
        },
            new JsonSerializerOptions { WriteIndented = true }));
}
finally
{
    foreach (var path in Directory.EnumerateFiles(folder, "log.txt*")) File.Delete(path);
    Directory.Delete(folder);
}
