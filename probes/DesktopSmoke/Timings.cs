using Avalonia.Controls;
using Avalonia.Headless;
using System.Diagnostics;
using System.Text.Json;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckTimings(WorkspaceViewModel shell, bool baseline)
    {
        // Count through Skia's next rendered frame. No sleep, PNG encoding, or network I/O in a sample.
        static double MeasureFrame(Action action)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            var actionMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Pump();
            // CaptureRenderedFrame pumps up to twenty additional frames including animations.
            using var frame = window.GetLastRenderedFrame() ?? throw new Exception("No rendered frame");
            var totalMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
            if (Environment.GetEnvironmentVariable("XBR_TRACE_UI") == "1")
                Console.WriteLine($"Frame {action.Method.Name} {actionMs:F1} -> {totalMs:F1}");
            return totalMs;
        }
        static object Stats(List<double> values)
        {
            var sorted = values.Order().ToList();
            return new
            {
                count = sorted.Count,
                min = sorted[0],
                p50 = sorted[(sorted.Count - 1) / 2],
                p95 = P95(values),
                max = sorted[^1]
            };
        }
        static double P95(List<double> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count * 0.95) - 1);
        const int limitMs = 200;
        string[] forms = ["FormModbus", "FormSiemensS1200", "FormMcServer", "FormABBWebApi", "FormCncFanuc", "FormMqttServer"];
        var cold = new Dictionary<string, double>();
        var open = new List<double>();
        var close = new List<double>();
        var search = new List<double>();
        var page = new List<double>();
        var document = new List<double>();
        var collected = new List<WeakReference>();
        // Drop loop locals before testing whether the documents can be collected.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void SampleDocuments()
        {
            for (int round = 0; round < 6; round++)
            {
                foreach (var query in new[] { "S", "S7", "1200", "三菱", "Server", "modbus", "abb", "" })
                {
                    var duration = MeasureFrame(() => shell.Query = query);
                    Check(!shell.Empty, $"Query {query} returned no matches");
                    if (round > 0) search.Add(duration);
                }
                foreach (var form in forms)
                {
                    var duration = MeasureFrame(() => window.OpenDevice(form));
                    if (Environment.GetEnvironmentVariable("XBR_TRACE_UI") == "1")
                        Console.WriteLine($"Open {round} {form} {duration:F2}");
                    if (round == 0) cold.Add(form, duration); else open.Add(duration);
                    var session = shell.ActiveSession!;
                    Check(session.Page.Key == form && !session.IsConnected, $"Could not open {form}");
                    collected.Add(new WeakReference(session));
                    if (form == "FormModbus")
                    {
                        foreach (var tab in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 10, 0 })
                        {
                            var ms = MeasureFrame(() => session.SelectedTab = tab);
                            Check(((TabControl)Named("WorkspaceTabs")).SelectedIndex == tab, $"Could not activate Tab {tab}");
                            if (round > 0) page.Add(ms);
                        }
                    }
                    Task? closing = null;
                    var exit = MeasureFrame(() => closing = window.CloseDocumentsAsync());
                    Check(closing!.IsCompletedSuccessfully, "Disconnected document close is still pending");
                    Check(shell.DocumentCount == 0, "Document failed to close");
                    if (round > 0) close.Add(exit);
                }
            }
        }
        SampleDocuments();
        window.OpenDevice("FormSiemensS1200");
        Pump();
        var first = window.Dock.ActivePane!;
        window.OpenDevice("FormModbus");
        Pump();
        var second = window.Dock.ActivePane!;
        for (int i = 0; i < 22; i++)
        {
            var target = i % 2 == 0 ? first : second;
            double duration = MeasureFrame(() => window.Dock.Activate(target));
            Check(window.Dock.ActivePane == target && shell.ActiveSession!.Page.Key == (target == first ? "FormSiemensS1200" : "FormModbus"), "Cannot change documents");
            if (i >= 2) document.Add(duration);
        }
        Await(window.CloseDocumentsAsync());
        Pump(900);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int alive = collected.Count(w => w.IsAlive);
        if (alive > 0)
            Console.WriteLine("Closed references: " + string.Join(", ", collected.Select((w, index) => w.IsAlive ? forms[index % forms.Length] + "#" + (index / forms.Length) : null).OfType<string>()));
        var passed = alive == 0 && new[] { search, open, close, page, document }.All(values => P95(values) <= limitMs);
        var report = new
        {
            runtime = Environment.Version.ToString(),
            logicalProcessors = Environment.ProcessorCount,
            surface = "Avalonia Headless Skia 1420x908, next frame, warm P95 limit, no device I/O",
            unit = "ms",
            limitMs,
            firstOpen = cold,
            search = Stats(search),
            open = Stats(open),
            close = Stats(close),
            tab = Stats(page),
            document = Stats(document),
            releasedSessions = collected.Count - alive,
            trackedSessions = collected.Count,
            passed
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine("UI timings: " + JsonSerializer.Serialize(report));
        File.WriteAllText(baseline && passed ? "docs/baseline/ui-timings.json" : "artifacts/ui-timings.json", json + Environment.NewLine);
        Check(alive == 0, "Closed view models are still referenced");
        Check(passed, "At least one UI P95 exceeds the threshold");
    }
}
