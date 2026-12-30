using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using TKCode.Arc;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    // Render the actual shell on the headless Skia backend, with real clients
    // and listeners on isolated loopback ports. No user workspace is loaded.
    private static void ExerciseLongSession(WorkspaceViewModel shell, int seconds, string path)
    {
        if (seconds < 24 || seconds > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        string[] devices = ["FormModbus", "FormSiemensS1200", "FormMelsecRBinary"];
        double[] scales = [1, 1.25, 1.5, 2];
        int[] tabs = [3, 2, 5];
        var startedAt = DateTimeOffset.Now;
        var elapsed = Stopwatch.StartNew();
        var errors = new List<string>();
        int switches = 0, rendered = 0;
        var switchTimes = new List<double>();
        var changes = new List<object>();
        var setupTimes = new List<double>();
        var firstTickTimes = new List<double>();
        var captureTimes = new List<double>();
        static double P95(List<double> entries) => entries.Count == 0 ? 0 :
            Math.Round(entries.Order().ElementAt((int)Math.Ceiling(entries.Count * .95) - 1), 2);
        var samples = new List<object>();
        var runs = new long[devices.Length];
        var chartUpdates = new long[devices.Length];
        var hiddenUpdates = new long[devices.Length];
        var latest = new double[devices.Length];
        var maximumGap = new double[devices.Length];
        var sampled = new long[devices.Length];
        var active = devices.Select(name =>
        {
            var vm = window.OpenDevice(name);
            Pump(100);
            Await(vm.StartDemoAsync());
            Check(vm.IsMonitoring && vm.IsConnected && vm.IsServerRunning && vm.IsSimulating && !vm.HasError && vm.Tags.Count == 2, name + " " + vm.LastAction);
            return (Session: vm, Pane: window.Dock.ActivePane!);
        }).ToArray();
        using var process = Process.GetCurrentProcess();
        var system = new
        {
            runtime = Environment.Version.ToString(),
            logicalCpus = Environment.ProcessorCount,
            library = PlcDrivers.LibraryVersion,
            rendering = "Avalonia Headless with Skia",
            transport = "HSL over loopback TCP",
            screens = "curve, tag table, client trace",
            scales,
            devices,
            seconds
        };
        object Snapshot()
        {
            process.Refresh();
            static double Mb(long bytes) => Math.Round(bytes / 1048576d, 2);
            return new
            {
                elapsedSeconds = Math.Round(elapsed.Elapsed.TotalSeconds, 2),
                switches,
                rendered,
                applyChangesP95Ms = P95(setupTimes),
                nextTickP95Ms = P95(firstTickTimes),
                captureOnlyP95Ms = P95(captureTimes),
                renderAndSwitchP95Ms = P95(switchTimes),
                rounds = runs.ToArray(),
                values = sampled.ToArray(),
                chartUpdates = chartUpdates.ToArray(),
                hiddenUpdates = hiddenUpdates.ToArray(),
                errors = errors.Count,
                maxIntervalMs = maximumGap.Select(n => Math.Round(n, 2)).ToArray(),
                privateMb = Mb(process.PrivateMemorySize64),
                workingSetMb = Mb(process.WorkingSet64),
                gcHeapMb = Mb(GC.GetGCMemoryInfo().HeapSizeBytes),
                allocatedMb = Mb(GC.GetTotalAllocatedBytes()),
                cpuSeconds = Math.Round(process.TotalProcessorTime.TotalSeconds, 2),
                handles = process.HandleCount,
                threads = process.Threads.Count
            };
        }

        static void Save(string file, object payload)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, file, true);
        }

        void Attach(int index)
        {
            var session = active[index].Session;
            session.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(MainViewModel.CurveCategories)) return;
                chartUpdates[index]++;
                if (session != shell.ActiveSession || session.SelectedTab != 3) hiddenUpdates[index]++;
            };
            latest[index] = elapsed.Elapsed.TotalMilliseconds;
            foreach (var tag in session.Tags)
            {
                int ordinal = session.Tags.IndexOf(tag);
                tag.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(tag.LastUpdated)) return;
                    double now = elapsed.Elapsed.TotalMilliseconds;
                    if (ordinal == 0)
                    {
                        runs[index]++;
                        maximumGap[index] = Math.Max(maximumGap[index], now - latest[index]);
                        latest[index] = now;
                    }
                    sampled[index]++;
                    if (tag.Error != "" || !int.TryParse(tag.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                        || (ordinal == 0 ? value is < 43 or > 61 : value is < 29 or > 41))
                        errors.Add($"{devices[index]} {tag.Address} {tag.Value} {tag.Error}");
                };
            }
        }

        void RenderNext()
        {
            var step = Stopwatch.StartNew();
            int doc = switches % active.Length, tab = tabs[(switches / active.Length) % tabs.Length];
            double scale = scales[switches % scales.Length];
            var (vm, pane) = active[doc];
            bool themeChange = shell.Dark != ((switches / 8) % 2 == 1);
            window.Dock.Activate(pane);
            double activated = step.Elapsed.TotalMilliseconds;
            window.SetRenderScaling(scale);
            double scaled = step.Elapsed.TotalMilliseconds;
            window.Width = (switches / 4) % 2 == 0 ? 1200 : 1000;
            window.Height = (switches / 4) % 2 == 0 ? 800 : 700;
            double resized = step.Elapsed.TotalMilliseconds;
            shell.Dark = (switches / 8) % 2 == 1;
            double themed = step.Elapsed.TotalMilliseconds;
            vm.SelectedTab = tab;
            double setup = step.Elapsed.TotalMilliseconds;
            Pump();
            double nextTick = step.Elapsed.TotalMilliseconds;
            // CaptureRenderedFrame can pump additional frames. Keep the historic
            // end-to-end measurement and report its distinct stages separately.
            using var bitmap = window.CaptureRenderedFrame() ?? throw new Exception("No rendered frame");
            double total = step.Elapsed.TotalMilliseconds;
            static double Ms(double interval) => Math.Round(interval, 2);
            changes.Add(new
            {
                index = switches, doc, tab, scale, themeChange,
                activateMs = Ms(activated), scalingMs = Ms(scaled - activated), resizeMs = Ms(resized - scaled),
                themeMs = Ms(themed - resized), tabMs = Ms(setup - themed), pumpMs = Ms(nextTick - setup),
                nextTickMs = Ms(nextTick), captureMs = Ms(total - nextTick), overallMs = Ms(total)
            });
            setupTimes.Add(setup);
            firstTickTimes.Add(nextTick);
            captureTimes.Add(total - nextTick);
            switchTimes.Add(total);
            Check(shell.ActiveSession == vm && Math.Abs(window.RenderScaling - scale) < .01, "Dock or scaling changed unexpectedly");
            Check(bitmap.PixelSize.Width > 0 && bitmap.PixelSize.Height > 0, "Empty frame");
            var scroll = (ScrollViewer)Named("BodyScroll");
            Check(scroll.Extent.Width <= scroll.Viewport.Width + 2, $"{vm.Page.Key} overflowed at {scale}");
            if (tab == 3) Check(((LineChart)Named("CurveChart")).Series.Count == 2, "Missing series");
            if (tab == 2) Check(Named("TagGrid").IsEffectivelyVisible, "Table missing");
            if (tab == 5) Check(Named("ClientFrameList").IsEffectivelyVisible && vm.TraceRows.Length is > 0 and <= 200, "Trace buffer empty or unbounded");
            switches++;
        }

        elapsed.Restart();
        for (int i = 0; i < active.Length; i++) Attach(i);
        double switchEvery = Math.Clamp(seconds / 16d, 1.5, 60), reportEvery = Math.Clamp(seconds / 6d, 6, 60);
        double nextSwitch = 0, nextReport = 0, nextRender = 0;
        try
        {
            while (elapsed.Elapsed.TotalSeconds < seconds)
            {
                Dispatcher.UIThread.RunJobs();
                double time = elapsed.Elapsed.TotalSeconds;
                if (time >= nextSwitch) { RenderNext(); nextSwitch += switchEvery; }
                if (time >= nextRender)
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    rendered++;
                    nextRender = time + .20;
                }
                Check(errors.Count == 0, errors.FirstOrDefault() ?? "Invalid sample");
                Check(shell.MonitoringCount == active.Length && shell.ServerCount == active.Length && shell.ConnectedCount == active.Length, "A local session stopped");
                for (int i = 0; i < active.Length; i++)
                    Check(active[i].Session.IsSimulating && elapsed.Elapsed.TotalMilliseconds - latest[i] < 20000, devices[i] + " stalled");
                if (time >= nextReport)
                {
                    var point = Snapshot();
                    samples.Add(point);
                    Save(path + ".progress", new { startedAt, system, point });
                    if (samples.Count % 30 == 1) Console.WriteLine(JsonSerializer.Serialize(point));
                    nextReport += reportEvery;
                }
                Thread.Sleep(25);
            }
            Check(runs.All(count => count >= seconds), "Less than one scan per second");
            Check(sampled.Zip(runs, (count, rounds) => count == rounds * 2).All(ok => ok), "Incomplete scans");
            samples.Add(Snapshot());
        }
        catch (Exception ex)
        {
            if (errors.Count == 0) errors.Add(ex.Message);
            throw;
        }
        finally
        {
            Await(window.CloseDocumentsAsync());
            bool closed = shell.DocumentCount == 0 && shell.ServerCount == 0 && shell.MonitoringCount == 0 &&
                active.All(pair => !pair.Session.IsConnected && !pair.Session.IsServerRunning && !pair.Session.IsMonitoring && !pair.Session.IsSimulating);
            var result = new
            {
                startedAt,
                system,
                passed = closed && errors.Count == 0 && elapsed.Elapsed.TotalSeconds >= seconds,
                closed,
                errors,
                changes,
                samples,
                afterClose = Snapshot(),
                applyChangesP95Ms = P95(setupTimes),
                nextTickP95Ms = P95(firstTickTimes),
                captureOnlyP95Ms = P95(captureTimes),
                renderAndSwitchP95Ms = P95(switchTimes)
            };
            Save(path, result);
            if (File.Exists(path + ".progress")) File.Delete(path + ".progress");
            Console.WriteLine($"UI soak: {switches} switches, {sampled.Sum()} values, {errors.Count} errors, closed={closed}");
            Check(closed, "Open documents after test");
        }
    }
}
