using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static UiTrace OriginalInitials(TableDefinition settings)
    {
        var fixture = new Fixture("table");
        try
        {
            var start = ClassicStart();
            start.ArgumentList.Add("--point-write");
            start.ArgumentList.Add(fixture.Port.ToString());
            start.RedirectStandardInput = true;
            using var process = Process.Start(start) ?? throw new Exception("No classic probe");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.Save().ToString())));
            process.StandardInput.Close();
            // The loopback fixture resumes on the Avalonia synchronization context.
            var timer = Stopwatch.StartNew();
            while (!process.WaitForExit(8) && timer.Elapsed < TimeSpan.FromSeconds(30)) Pump();
            if (!process.HasExited) { process.Kill(); throw new TimeoutException("Published table write timed out"); }
            Check(process.ExitCode == 0, errors.Result);
            foreach (var line in output.Result.Split('\n').Where(l => l.StartsWith("STOP "))) Console.WriteLine(line.Trim());
            var records = output.Result.Split('\n').Where(l => l.StartsWith("WRITE ")).Select(l => l.Trim()).ToArray();
            return new UiTrace(records, fixture.Frames.ToArray(), fixture.Responses.ToArray());
        }
        finally { Await(fixture.DisposeAsync().AsTask()); }
    }

    private static object[] CompareWriteLimits(bool published)
    {
        var cases = new (string name, TagDefinition tag)[] {
            ("ulong-table",new("64 位无符号","150","ulong",DefaultValue:"10444048")),
            ("uint-over-int32",new("32 位无符号","110","uint",DefaultValue:"4000000000")),
            ("invalid-byte-size",new("字节数组","180","byte",4,DefaultValue:"01 02")),
            ("modbus-byte",new("单字节","220","byte",DefaultValue:"123")),
            ("byte-limit",new("字节溢出","180","byte",DefaultValue:"256")),
            ("bad-value",new("无效数据","170","short",DefaultValue:"AB")) };
        var results = new List<object>();
        foreach (var (name, tag) in cases)
        {
            var rows = new TableDefinition([new("已执行", "100", "short", DefaultValue: "22"), tag, new("不执行", "360", "short", DefaultValue: "3")]);
            var original = published ? OriginalInitials(rows) : null;
            var peer = new Fixture("table");
            var service = new ModbusService();
            try
            {
                Await(service.ConnectAsync(new() { Host = "127.0.0.1", Port = peer.Port }));
                Await(service.WriteTableCellAsync(rows.Tags[0], "22"));
                bool rejected = false;
                try { Await(service.WriteTableCellAsync(tag, tag.DefaultValue)); }
                catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or NotSupportedException)
                { rejected = true; }
                Check(rejected && peer.RequestCount == 1, name + " invalid table value reached device");
                if (original != null)
                    Check(original.Values.SequenceEqual(["WRITE 1 OK", "WRITE 2 ERR"]) &&
                        original.Requests.SequenceEqual(peer.Frames) && original.Responses.SequenceEqual(peer.Responses),
                        name + " did not match installed point writer");
                results.Add(new { name, requests = peer.RequestCount, rejected, original });
            }
            finally { Await(service.DisconnectAsync()); Await(peer.DisposeAsync().AsTask()); }
        }
        Console.WriteLine("Point writer limits: " + results.Count + " rejection cases passed.");
        return results.ToArray();
    }

    private static void CheckInitialWrites(WorkspaceViewModel shell, bool published, bool baseline)
    {
        var table = new TableDefinition([
            new("就绪","12","bool",DefaultValue:"1"),
            new("空值跳过","91","ushort"),
            new("入口温度","100","short",DefaultValue:"-30"),
            new("计数器","110","uint",DefaultValue:"67890"),
            new("阈值","120","float",DefaultValue:"35.5"),
            new("压力","130","double",DefaultValue:"1.125"),
            new("累积","140","long",DefaultValue:"-52060304"),
            new("正数","150","ushort",DefaultValue:"60214"),
            new("采样","160","int",DefaultValue:"-76000"),
            new("数组","170","ushort",3,DefaultValue:"[1,2,300]"),
            new("字节数组","180","byte",4,DefaultValue:"01 02 0F 10"),
            new("文本","200","string",4,"ASCII",DefaultValue:"ABCD"),
            new("字值","220","ushort",DefaultValue:"123"),
            new("测试异常","900","ushort",DefaultValue:"29"),
            new("禁止后续写","300","ushort",DefaultValue:"303")]);
        var invalidCases = CompareWriteLimits(published);
        var original = published ? OriginalInitials(table) : null;
        if (original != null) Console.WriteLine("Published: " + string.Join(",", original.Values) + $" ({original.Requests.Length} packets)");
        var fixture = new Fixture("table");
        var vm = window.OpenDevice("FormModbus");
        try
        {
            vm.Host = "127.0.0.1";
            vm.Port = fixture.Port.ToString();
            vm.SelectedTab = 2;
            vm.TablePath = "point-table.xml";
            vm.AppendPoints(table.Save().ToString(), false);
            vm.PointSheet!.Apply();
            Execute(vm.ConnectCommand);
            Check(vm.IsConnected && vm.Tags.Count == 15 && vm.Tags[11].DefaultValue == "ABCD" && !vm.IsMonitoring, "Initial setup");
            Click(Named("PreviewInitial"));
            Check(vm.InitialReview && vm.InitialPoints.Length == 14 && !vm.InitialPoints.Any(row => row.Index == 2) &&
                vm.InitialTarget.Contains(fixture.Port.ToString()) && fixture.RequestCount == 0, "Unexpected I/O before confirmation");
            Click(Named("ExitInitial"));
            Check(!vm.InitialReview && fixture.RequestCount == 0, "Cancel sent a write");
            Click(Named("PreviewInitial"));
            vm.Tags[0].DefaultValue = "0";
            Click(Named("ConfirmInitial"));
            Check(vm.InitialFinished && vm.HasError && fixture.RequestCount == 0, "Stale preview overwrote data");
            Click(Named("ExitInitial"));
            vm.Tags[0].DefaultValue = "1";
            Click(Named("PreviewInitial"));
            window.MouseMove(new Point(510, 48));
            Capture("initial-review");
            Click(Named("ConfirmInitial"));
            WaitUntil(() => vm.InitialFinished && !vm.IsBusy, "Initial writes not completed");
            var result = vm.InitialPoints.Where(r => r.State is "已写入" or "失败")
                .Select(r => $"WRITE {r.Index} {(r.State == "已写入" ? "OK" : "ERR")}").ToArray();
            var actual = new UiTrace(result, fixture.Frames.ToArray(), fixture.Responses.ToArray());
            Console.WriteLine("Avalonia: " + string.Join(",", result) + $" ({actual.Requests.Length} packets)");
            Check(vm.HasError && vm.InitialPoints[^1].State == "未执行" && vm.InitialPoints[^2].State == "失败" &&
                result.Length == 13 && result[^1] == "WRITE 14 ERR" && vm.Tags[13].Error.Length > 0, vm.InitialSummary);
            Check(!actual.Requests.Any(s => s.Length >= 16 && s.Substring(12, 4) == "012C"), "Write continued after error");
            if (original != null)
            {
                var report = new
                {
                    library = PlcDrivers.LibraryVersion,
                    rows = table.Tags.Count,
                    skipped = 2,
                    failed = 14,
                    notExecuted = 15,
                    transactionIdOmitted = true,
                    handler = "DataTableControl.WriteDataTableItem",
                    original,
                    actual,
                    invalidCases
                };
                var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n";
                File.WriteAllText("artifacts/initial-check.json", json);
                Check(original.Values.SequenceEqual(result) && original.Requests.SequenceEqual(actual.Requests) &&
                    original.Responses.SequenceEqual(actual.Responses), "Frame or status mismatch, see artifacts/initial-check.json");
                if (baseline) File.WriteAllText("docs/baseline/published-initial-write.json", json);
            }
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(250);
            ((DataGrid)Named("InitialGrid")).ScrollIntoView(vm.InitialPoints[^1], null);
            Capture("initial-failure-small");
            Click(Named("ExitInitial"));
            Execute(vm.ReadTableCommand);
            Check(vm.Tags[2].Value == "-30" && vm.Tags[9].Value == "[1, 2, 300]" && vm.Tags[11].Value.TrimEnd('\0') == "ABCD" &&
                vm.Tags[13].Value == "" && vm.Tags[14].Value == "4386", "Readback after first error");
            shell.Save(vm, "初始值");
            var bookmark = shell.Saved.Single();
            Check(bookmark.Table.Tags[0].DefaultValue == "1" && bookmark.Table.Tags[9].DefaultValue == "[1,2,300]", "Bookmark lost default");
            var copy = window.OpenDevice(bookmark.Form, bookmark);
            Check(!copy.IsConnected && !copy.InitialReview && copy.Tags[2].DefaultValue == "-30", "Restore applied or lost default");
            Console.WriteLine("Initial write: cancel and stale check, skip blank, ordered writes, stop on exception, readback and restore passed.");
        }
        finally
        {
            Await(window.CloseDocumentsAsync());
            Await(fixture.DisposeAsync().AsTask());
        }
    }
}
