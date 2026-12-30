using Avalonia.Controls;
using Avalonia.Headless;
using System.Diagnostics;
using System.Text.Json;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckRecentWrites(WorkspaceViewModel shell, Xbr.Desktop.Models.WorkspaceStore store)
    {
        shell.Persist();
        var original = File.ReadAllText(store.PathName);
        string[] devices = ["FormModbus", "FormSiemensS1200", "FormMcServer", "FormABBWebApi", "FormCncFanuc",
            "FormMqttServer", "FormLsisCpu", "FormKuka", "FormSiemensWebApi", "FormModbus"];
        foreach (var form in devices) shell.Remember(Xbr.Desktop.Models.DeviceCatalog.Page(form));
        var expected = devices.Reverse().Distinct().Take(8).ToArray();
        Check(shell.Recent.Select(x => x.Form).SequenceEqual(expected), "Recent ordering and limit");
        Check(File.ReadAllText(store.PathName) == original, "Repeated opens rewrote settings synchronously");
        WaitUntil(() => store.Load().History.Select(x => x.Form).SequenceEqual(expected), "Recent list not saved");
        shell.Remember(Xbr.Desktop.Models.DeviceCatalog.Page("FormSiemensMPI"));
        shell.Persist();
        Check(store.Load().History[0].Form == "FormSiemensMPI", "Explicit save did not flush history");
        var writeTime = File.GetLastWriteTimeUtc(store.PathName);
        Pump(600);
        Check(File.GetLastWriteTimeUtc(store.PathName) == writeTime, "Timer rewrote an explicit save");
        Console.WriteLine("Recent devices · order, duplicate handling, coalescing, timer, explicit save and no delayed overwrite passed.");
    }

    private static void CheckTimings(WorkspaceViewModel shell, bool baseline)
    {
        // Count through Skia's next rendered frame. No sleep, PNG encoding, or network I/O in a sample.
        static double MeasureFrame(Action action)
        {
            int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            action();
            var actionMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Pump();
            // CaptureRenderedFrame pumps up to twenty additional frames including animations.
            using var frame = window.GetLastRenderedFrame() ?? throw new Exception("No rendered frame");
            var totalMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
            if (Environment.GetEnvironmentVariable("XBR_TRACE_UI") == "1")
                Console.WriteLine($"Frame {action.Method.Name} {actionMs:F1} -> {totalMs:F1} gc {GC.CollectionCount(0) - gen0}/{GC.CollectionCount(1) - gen1}/{GC.CollectionCount(2) - gen2} ui {(GC.GetAllocatedBytesForCurrentThread() - allocated) / 1024} KiB");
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
            gcServer = System.Runtime.GCSettings.IsServerGC,
            tieredPgo = AppContext.GetData("System.Runtime.TieredPGO")?.ToString() ?? "runtime default",
            conserveMemory = Environment.GetEnvironmentVariable("DOTNET_GCConserveMemory") ?? "runtime default",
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
