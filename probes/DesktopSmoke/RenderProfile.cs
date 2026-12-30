using System.Diagnostics;
using System.Text.Json;
using Avalonia.Headless;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    // Keep work on the current frame separate from the two job-draining
    // extension methods. None of these measurements includes PNG encoding.
    private static void CheckRenderProfile(WorkspaceViewModel shell, bool baseline)
    {
        var stages = new List<FrameStage>();
        var control = new List<RenderControl>();
        int[] tabs = [3, 2, 5];
        string[] keys = ["FormModbus", "FormSiemensS1200", "FormMelsecRBinary"];
        window.Width = 1200;
        window.Height = 800;
        Pump();
        static double Ms(long from) => Math.Round(Stopwatch.GetElapsedTime(from).TotalMilliseconds, 2);
        static void CheckFrame()
        {
            using var frame = window.GetLastRenderedFrame() ?? throw new Exception("No rendered frame");
            Check(frame.PixelSize.Width == Math.Round(window.ClientSize.Width * window.RenderScaling) &&
                  frame.PixelSize.Height == Math.Round(window.ClientSize.Height * window.RenderScaling),
                  $"Unexpected size {frame.PixelSize}, window {window.ClientSize}, scale {window.RenderScaling}");
        }
        void Next(string name, Action operation, bool warmup)
        {
            long start = Stopwatch.GetTimestamp();
            operation();
            var action = Ms(start);
            Pump();
            var tick = Ms(start);
            CheckFrame();
            if (!warmup) stages.Add(new(name, window.RenderScaling, action, tick, Ms(start)));
        }
        void Compare(int cycle, double scale)
        {
            double prior = window.RenderScaling;
            long start = Stopwatch.GetTimestamp();
            window.SetRenderScaling(scale);
            var change = Ms(start);
            Check(Math.Abs(window.RenderScaling - scale) < .001, "Unexpected render scaling");
            CheckFrame();
            start = Stopwatch.GetTimestamp();
            window.SetRenderScaling(scale);
            var unchanged = Ms(start);
            start = Stopwatch.GetTimestamp();
            CheckFrame();
            var copy = Ms(start);
            start = Stopwatch.GetTimestamp();
            using var shot = window.CaptureRenderedFrame() ?? throw new Exception("No full capture");
            var capture = Ms(start);
            control.Add(new(cycle, prior, scale, change, unchanged, copy, capture));
        }

        try
        {
            var sessions = keys.Select(key =>
            {
                var vm = window.OpenDevice(key);
                Await(vm.StartDemoAsync());
                Check(vm.IsMonitoring && vm.IsConnected && vm.IsServerRunning && vm.IsSimulating && !vm.HasError &&
                    vm.Tags.Count == 2, key + " " + vm.LastAction);
                return (Session: vm, Pane: window.Dock.ActivePane!);
            }).ToArray();
            WaitUntil(() => sessions.All(pair => pair.Session.Tags.All(t => t.Value.Length > 0 && t.Error.Length == 0)), "live samples");
            for (int pass = 0; pass < 2; pass++)
            {
                double scale = pass == 0 ? 1 : 2;
                if (window.RenderScaling != scale) window.SetRenderScaling(scale);
                Pump(240);
                for (int i = 0; i < 30; i++)
                {
                    var (session, pane) = sessions[i % sessions.Length];
                    Next("document", () => window.Dock.Activate(pane), i < 6);
                    Check(shell.ActiveSession == session, "active document");
                    int next = tabs[(Array.IndexOf(tabs, session.SelectedTab) + 1) % tabs.Length];
                    Next("tab", () => session.SelectedTab = next, i < 6);
                    Check(session.SelectedTab == next && session.IsMonitoring && session.IsSimulating &&
                        session.Tags.All(tag => tag.Error.Length == 0), "table errors");
                }
            }

            for (int cycle = 0; cycle < 4; cycle++)
                foreach (double scale in new[] { 1, 1.25, 1.5, 2 }) Compare(cycle, scale);
        }
        finally { Await(window.CloseDocumentsAsync()); }
        Check(shell.DocumentCount == 0 && shell.MonitoringCount == 0 && shell.ServerCount == 0, "profile shutdown");

        static object Stats(IEnumerable<double> values)
        {
            var ordered = values.Order().ToArray();
            return new { count = ordered.Length, p50 = ordered[(ordered.Length - 1) / 2],
                p95 = ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1], max = ordered[^1] };
        }
        var profile = stages.GroupBy(x => (x.Name, x.Scale)).Select(g => new
        {
            g.Key.Name, g.Key.Scale, action = Stats(g.Select(f => f.ActionMs)),
            nextTick = Stats(g.Select(f => f.TickMs)), frame = Stats(g.Select(f => f.FrameMs))
        }).ToArray();
        var overhead = new
        {
            scaleChange = Stats(control.Select(x => x.ChangedMs)),
            sameScale = Stats(control.Select(x => x.UnchangedMs)),
            copyLastFrame = Stats(control.Select(x => x.CopyMs)),
            captureRenderedFrame = Stats(control.Select(x => x.CaptureMs))
        };
        var root = baseline ? "docs/baseline" : "artifacts";
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "render-profile.json"), JsonSerializer.Serialize(new
        {
            environment = "Avalonia Headless Skia, 1200x800 DIP, local TCP, 3 active documents with 2 tags per document",
            runtime = Environment.Version.ToString(), cpu = Environment.ProcessorCount, shell.ReduceMotion, keys,
            note = "All times in ms. Action, tick and frame are cumulative. Scale and capture helpers drain additional jobs. No hardware.",
            profile, overhead, stages, control
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Live profile " + JsonSerializer.Serialize(profile));
        Console.WriteLine("Controls " + JsonSerializer.Serialize(overhead));
    }

    private sealed record FrameStage(string Name, double Scale, double ActionMs, double TickMs, double FrameMs);
    private sealed record RenderControl(int Cycle, double Before, double Scale, double ChangedMs, double UnchangedMs, double CopyMs, double CaptureMs);
}
