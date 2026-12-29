using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckLogWorkshop(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        var original = installed ? CaptureOriginal(0, "FormLogNet") : null;
        var folder = Path.GetFullPath(Path.Combine("artifacts", "log-ui-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        int checks = 0;
        var session = window.OpenDevice("FormLogNet", documentFolder: folder);
        var vm = session.LogTool!;
        string[] defaults = [vm.Level, vm.SaveLevel, vm.Offset.ToString(), vm.WithBom.ToString(), vm.CancelStorage.ToString(), vm.Keyword, vm.Message];
        var outcomes = new List<string>();
        void Test(bool ok, string why) { Check(ok, why); checks++; }
        void Press(string name)
        {
            Pump(90);
            var element = Named(name);
            element.BringIntoView(); Pump(65);
            Test(element.IsEffectivelyEnabled, name + " disabled");
            Click(element);
            WaitUntil(() => !session.IsBusy, name);
            Test(!session.HasError, name + " · " + session.LastAction);
        }
        void Fit()
        {
            Pump(220);
            var scroll = (ScrollViewer)Named("BodyScroll");
            Test(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Horizontal scroll " + scroll.Extent + " / " + scroll.Viewport);
            var view = window.GetVisualDescendants().OfType<Xbr.Desktop.Views.LogWorkshopView>().Single(v => v.IsEffectivelyVisible);
            foreach (var button in view.GetVisualDescendants().OfType<TKCode.Arc.Button>().Where(b => b.IsEffectivelyVisible && b.Name?.Length > 0))
            {
                var point = button.TranslatePoint(default, view)!.Value;
                Test(point.X >= -1 && point.X + button.Bounds.Width <= view.Bounds.Width + 1, "Clipped " + button.Name + " at " + point + " / " + view.Bounds);
            }
        }
        void Screenshot(string name)
        {
            ((ScrollViewer)Named("BodyScroll")).Offset = default;
            window.MouseMove(new Point(105, 16));
            Fit();
            Capture(name);
        }
        void Write(string name, string key, string message, string level = "INFO")
        {
            var before = File.Exists(vm.Filename) ? new FileInfo(vm.Filename).Length : 0;
            vm.Keyword = key; vm.Message = message; vm.Level = level;
            Press("Log" + name);
            outcomes.Add((new FileInfo(vm.Filename).Length > before).ToString());
        }
        bool HasBom() => File.ReadAllBytes(vm.Filename).AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string[] Normalize(LogRow[] data)
        {
            var live = data.Where(r => r.Level != "None").ToArray();
            Test(live.Length == 4 && live.All(r => r.Thread.Length > 0), "Log headings " + string.Join(",", data.Select(r => r.Level)));
            Test(Math.Abs((DateTime.Parse(live[^1].Time) - DateTime.Parse(live[0].Time)).TotalSeconds - 7200) < 60, "Hour deviation");
            Test(data.Any(r => r.Text.Contains("测试批次 01")), "Formatted description");
            return live.Select(r => r.Level + " " + r.Keyword + " " + (r.Text.Contains("System.DivideByZeroException") ? "DivideByZeroException" : r.Text)).ToArray();
        }
        try
        {
            Test(Path.GetDirectoryName(vm.Filename) == folder && !File.Exists(vm.Filename), "Isolated output");
            Test(defaults.SequenceEqual(["DEBUG", "DEBUG", "0", "True", "False", "", ""]), "Defaults");
            Write("Message", "Modbus TCP", "采集完成");
            Write("Message", "123", "被过滤");
            Press("LogSkip"); Test(vm.CancelStorage, "Cancel on");
            Write("Message", "CANCEL", "禁止保存");
            Press("LogSkip"); Test(!vm.CancelStorage, "Cancel off");
            vm.SaveLevel = "WARN";
            Write("Message", "DEBUG", "低于阈值", "DEBUG");
            Write("Message", "PLC", "等待应答", "WARN");
            Screenshot("log-workshop");
            vm.SaveLevel = "DEBUG";
            Write("Line", "", ""); Write("Description", "", "测试批次 01");
            Write("Exception", "S7", "");
            vm.Offset = 2;
            Write("Message", "clock", "时间偏移", "DEBUG");
            Test(outcomes.SequenceEqual(["True", "False", "False", "False", "True", "True", "True", "True", "True"]), "Button outcomes " + string.Join(",", outcomes));
            Press("LogLoad");
            Test(vm.Analyzing && vm.Source == "log.txt", "Load");
            var parsed = Normalize(vm.Rows);
            Test(parsed.SequenceEqual(["INFO Modbus TCP 采集完成", "WARN PLC 等待应答", "FATAL S7 DivideByZeroException", "DEBUG clock 时间偏移"]), "Records " + string.Join("|", parsed));
            outcomes.Add(string.Join(" | ", parsed)); outcomes.Add(HasBom().ToString()); outcomes.Add(vm.Dropped.ToString());
            vm.Selected = vm.Rows.Single(r => r.Keyword == "S7");
            Test(vm.Detail.Contains("DivideByZeroException"), "Selection");
            Screenshot("log-analyzer");
            vm.Query = "采集完成"; Test(vm.Rows.Length == 1, "Keyword");
            Press("LogPattern"); vm.Query = "PLC|S7";
            Test(vm.Pattern && vm.Rows.Length == 2, "Regex");
            vm.Filter = Array.IndexOf(vm.Filters, "WARN");
            Test(vm.Rows is [{ Keyword: "PLC" }], "Level");
            vm.Query = "["; Test(vm.FilterFailed && vm.Rows.Length == 0, "Invalid expression");
            Press("LogReset"); Test(vm.Rows.Length >= 5 && !vm.FilterFailed && !vm.Pattern, "Reset");
            var length = new FileInfo(vm.Filename).Length;
            Press("LogClear"); Test(vm.Confirming && vm.Clearing, "Clear confirmation");
            Press("LogDismiss");
            Test(!vm.Confirming && new FileInfo(vm.Filename).Length == length, "Dismiss clear");
            using var other = new MemoryStream(Encoding.UTF8.GetBytes("external\nsecond line"));
            Await(vm.LoadExternalAsync(other, "example.txt"));
            Test(vm.Rows.Length == 2 && vm.Source.Contains("只读") && new FileInfo(vm.Filename).Length == length, "Read-only preview");
            Press("LogClear"); Press("LogAccept");
            Test(new FileInfo(Directory.GetFiles(folder, "log.txt.*.bak").Single()).Length == length && vm.Rows.Length == 0 && other.Length == 20, "Backup and clear only local");
            outcomes.Add(new FileInfo(vm.Filename).Length.ToString());
            Press("WebLog0"); Press("LogBom");
            Test(!vm.WithBom, "BOM off");
            Write("Message", "plain", "UTF8");
            outcomes.Add(HasBom().ToString());
            Test(outcomes[^1] == "False" && vm.Code.Contains("HslMessageDegree.INFO"), "Encoding and code");
            if (original != null)
            {
                Test(original.Presets!.SequenceEqual(defaults), "Published defaults");
                var values = original.Values.ToArray();
                values[9] = string.Join(" | ", Normalize(LogWorkshop.ParseLog(values[9], "published").Rows));
                Test(values.SequenceEqual(outcomes), "Original " + string.Join(", ", values) + " VS " + string.Join(", ", outcomes));
            }
            Write("DemoFault", "sample", ""); Test(vm.Parsed.Contains("NullReferenceException"), "Contained fault");
            Press("WebLog3"); Test(vm.Coding && vm.Code.Contains("WriteException"), "Example");
            Press("WebLog2"); Test(vm.Testing && vm.Planned == 990000, "Initial stress size");
            vm.Planned = 3000;
            Press("LogBegin"); Test(vm.Requested, "Test confirmation");
            Press("LogAccept");
            Test(!vm.Running && vm.Submitted == 3000 && vm.Dropped == 0 && vm.Rows.Count(r => r.Keyword == "key") == 3000, vm.Report);
            window.Width = 1000; window.Height = 700; shell.Dark = true;
            Fit(); Press("WebLog0"); Fit();
            Press("WebLog1"); Screenshot("log-analyzer-small");
            Test(window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == vm.Rows[0].Clock && t.Bounds.Height <= 30), "Single-line time");
            Press("WebLog3"); Fit();
            if (baseline && original != null)
                File.WriteAllText("docs/baseline/published-log-net.json", JsonSerializer.Serialize(new
                {
                    original = "HslCommunicationDemo.exe / FormLogNet",
                    defaults,
                    checks,
                    result = outcomes.Take(15),
                    operations = new[]{"INFO","123","cancel","threshold","WARN","new line","description","exception","offset +2h",
                        "parsed records","BOM","dropped","length after clear","no BOM write","BOM after change"},
                    matched = true,
                    stressInUi = vm.Submitted,
                    notes = "Isolated folder. Original log writer redirected to the absolute fixture path. Compare message fields, key, severity, callback drops, time delta and exception type. Stack and IDs excluded. Original unhandled exception and stress buttons not invoked."
                }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Log workshop: {checks} UI checks, 3000 stress records, original comparison {installed}.");
        }
        finally
        {
            Await(window.CloseDocumentsAsync());
            foreach (var name in Directory.GetFiles(folder, "log.txt*")) File.Delete(name);
            Directory.Delete(folder);
        }
    }
}
