using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;
using Xbr.Desktop.Views;

internal static partial class Program
{
    private static void VerifySignals(WorkspaceViewModel shell, bool published, bool baseline)
    {
        const string fft = "FourierTransform", filter = "FourierFilter", control = "FormPid";
        var evidence = new List<object>();
        var defaults = new Dictionary<string, string[]>();
        int count = 0;
        float maximum = 0;
        UiTrace? Reference(string page) => published ? CaptureOriginal(0, page, FreePort()) : null;
        static float[] ReadPoints(UiTrace trace, int position)
        {
            var bytes = Convert.FromBase64String(trace.Values[position]);
            var floats = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
            return floats;
        }
        static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
        void Presets(string key, UiTrace? trace, params string[] list)
        {
            if (trace != null) Check(trace.Presets!.SequenceEqual(list), key + " defaults " + string.Join(", ", list));
            defaults.Add(key, list);
        }
        void Compare(string label, UiTrace? trace, int index, double[] values, int length)
        {
            Check(values.Length == length && values.All(double.IsFinite), label + " missing or invalid samples");
            if (trace == null) return;
            var reference = ReadPoints(trace, index);
            Check(reference.Length == length, label + " reference length " + reference.Length);
            var delta = reference.Select((v, i) => Math.Abs(v - (float)values[i])).Max();
            Check(delta <= 1e-5, label + " max absolute error " + delta);
            evidence.Add(new { label, length, maxAbsoluteError = delta });
            count += length;
            maximum = Math.Max(maximum, delta);
        }
        void Press(string name, SignalBand? band = null)
        {
            var button = band == null ? Named("Sig" + name) : window.GetVisualDescendants().OfType<Control>().Single(
                c => c.IsEffectivelyVisible && c.Name == "Sig" + name && c.DataContext == band);
            Check(button.IsEffectivelyEnabled, name + " disabled");
            if (button is TKCode.Arc.Button action)
                Check(action.Content?.ToString()?.StartsWith("{Binding") != true, "Unresolved button content " + name);
            button.BringIntoView();
            Click(button);
        }
        void Fit(int charts)
        {
            Pump(180);
            var scroller = (ScrollViewer)Named("BodyScroll");
            Check(scroller.Extent.Width < scroller.Viewport.Width + 2, $"Horizontal overflow {scroller.Extent} vs {scroller.Viewport}");
            var plots = window.GetVisualDescendants().OfType<WavePlot>().Where(c => c.IsEffectivelyVisible).ToArray();
            foreach (var panel in plots)
            {
                var surface = panel.GetVisualDescendants().OfType<Control>().First(control => control.GetType().Name == "ChartPlot");
                var bottom = surface.TranslatePoint(new Point(0, surface.Bounds.Height), panel);
                Check(bottom.HasValue && bottom.Value.Y <= panel.Bounds.Height + 1 && surface.Bounds.Height > panel.Bounds.Height * .65,
                    $"Arc drawing surface {surface.Bounds} bottom {bottom} vs {panel.Bounds} height {((TKCode.Arc.LineChart)panel.Child!).PlotHeight}");
            }
            Check(plots.Length == charts && plots.All(p => p.Bounds.Width >= 260 && p.Bounds.Height >= 140 &&
                p.Plot?.Traces.All(t => t.Values.Length == p.Plot.Labels.Length) == true), $"Incomplete chart panels {plots.Length}");
        }
        void Code(SignalWorkspace signal)
        {
            Press("Main1");
            Check(signal.InCode && signal.Example.Contains("HslCommunication.Algorithms."), "Example");
            Press("Main0");
            Check(signal.InLab, "Return from example");
        }

        window.Width = 1510; window.Height = 1080;
        var refFft = Reference(fft);
        var session = window.OpenDevice(fft);
        session.ShowLog = false;
        var tool = session.Signals!;
        try
        {
            Fit(6);
            Check(tool.IsTransform && tool.Bands.Count == 3 && tool.Bands.All(x => x.Frame.Filtered.Length == 0), "Initial FFT");
            Presets(fft, refFft, tool.Bands.Select(t => Text(t.Factor)).ToArray());
            for (int i = 0; i < 3; i++)
            {
                var lane = tool.Bands[i];
                Compare(lane.Title + " · samples", refFft, 3 * i, lane.Frame.Samples, 256);
                Compare(lane.Title + " · FFT", refFft, 3 * i + 1, lane.Frame.Spectrum, 256);
                lane.Factor = .02m;
                Press("Apply", lane);
                Check(lane.Frame.Factor == .02 && lane.Wave?.Traces.Length == 2, "Filter button " + lane.Title + " " + session.LastAction);
                Compare(lane.Title + " · inverse", refFft, 3 * i + 2, lane.Frame.Filtered, 256);
            }
            ((ScrollViewer)Named("BodyScroll")).Offset = default;
            Capture("signal-transform");
            Press("Inspect", tool.Bands[1]);
            Check(tool.InImage && tool.Image?.PixelSize == new PixelSize(1000, 600), "FFT image");
            var first = tool.Png!;
            Press("SwitchRoot");
            Check(tool.RootView && !first.SequenceEqual(tool.Png!), "Square-root image");
            Press("Detail1");
            Check(tool.InTable && tool.Samples.Count == 256 && tool.SelectedBand!.Frame.Csv().Trim().Split('\n').Length == 257, "Sample table and CSV");
            Press("Back");
            Check(tool.Png == null && tool.Image == null && tool.InLab, "Release FFT image");
            Code(tool);
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(320);
            Fit(6);
            Capture("signal-transform-dark");
        }
        finally { Await(window.CloseDocumentsAsync()); }

        var refNoise = Reference(filter);
        session = window.OpenDevice(filter);
        session.ShowLog = false;
        tool = session.Signals!;
        try
        {
            Fit(1);
            var lane = tool.Bands.Single();
            Presets(filter, refNoise, Text(lane.Factor));
            if (refNoise != null) lane.UseNoise(ReadPoints(refNoise, 0));
            Compare("Noise · 0.002", refNoise, 1, lane.Frame.Filtered, 1024);
            lane.Factor = .03m;
            Press("Apply", lane);
            Compare("Noise · 0.03", refNoise, 2, lane.Frame.Filtered, 1024);
            Check(lane.Frame.Factor == .03 && lane.Frame.Csv().Trim().Split('\n').Length == 1025, "Recalculate and CSV");
            Capture("signal-noise");
            Press("RootSpectrum", lane);
            Check(tool.InImage && tool.RootView && tool.Samples.Count == 1024, "Noise root image");
            Press("Back");
            var last = lane.Frame.Samples;
            Press("Randomize", lane);
            Check(lane.Frame.Factor == .03 && !last.SequenceEqual(lane.Frame.Samples), "Resample");
            Code(tool);
        }
        finally { Await(window.CloseDocumentsAsync()); }

        var refPid = Reference(control);
        shell.Dark = false;
        session = window.OpenDevice(control);
        session.ShowLog = false;
        tool = session.Signals!;
        long ended;
        try
        {
            Fit(1);
            Check(tool.Pid.Ticks > 0 && tool.Running, "PID clock did not start");
            var p = tool.Pid.Active;
            Presets(control, refPid, Text(tool.Kp), Text(tool.Ki), Text(tool.Kd), Text(tool.DeadBand), Text(tool.Target),
                PidExperiment.IntervalMs.ToString(), p.Kp.ToString(), p.Ki.ToString(), p.Kd.ToString(), p.DeadBand.ToString(), tool.Pid.Goal.ToString());
            Press("ToggleRun");
            var tick = tool.Pid.Ticks;
            Pump(240);
            Check(!tool.Running && tick == tool.Pid.Ticks, "PID pause");
            Press("StepOnce");
            Check(tool.Pid.Ticks == tick + 1, "PID step");
            Press("ResetPid");
            Check(tool.Pid.Ticks == 0 && !tool.Running, "PID reset");
            Press("ApplyPid");
            Check(tool.Pid.Active == new PidParameters(.7, .4, 0, 2) && tool.Pid.Goal == 0, "Separate parameters and target");
            foreach (decimal goal in new[] { 100m, 40.5m })
            {
                tool.Target = goal;
                Press("SetTarget");
                Check(tool.Pid.Goal == (double)goal, "Apply target");
                for (int i = 0; i < 64; i++) tool.StepOnceCommand.Execute(null);
            }
            Check(tool.PidPlot!.Labels.Length == 100 && tool.Pid.Csv().Trim().Split('\n').Length == 129, "Window and PID CSV");
            Compare("PID output", refPid, 0, tool.Pid.Samples.Select(p => p.Output).ToArray(), 128);
            Press("LongWindow");
            Check(tool.PidPlot!.Labels.Length == 128 && tool.LongWindow, "Extended window");
            Capture("signal-pid");
            Code(tool);
            Press("ToggleRun");
            Pump(250);
            ended = tool.Pid.Ticks;
            Check(tool.Running && ended > 128, "Resume");
        }
        finally { Await(window.CloseDocumentsAsync()); }
        var closed = tool.Pid.Ticks;
        Pump(240);
        Check(!tool.Running && closed == tool.Pid.Ticks, "PID timer leaked after document closed");
        var live = window.OpenDevice("FormModbus");
        try
        {
            Await(live.StartDemoAsync());
            Pump(250);
            var tag = live.Tags.First();
            live.CurveWindowMinutes = "0.000001";
            live.AnalyzeCurve(tag);
            Check(live.HasError && shell.ActiveSession == live && live.LastAction.Contains("16"), "Ignore too few samples");
            live.CurveWindowMinutes = "0";
            WaitUntil(() => live.CurveCategories.Count >= 17, "Collect 17 values");
            var plotAction = window.GetVisualDescendants().OfType<Control>()
                .Single(c => c.Name == "AnalyzeTag" && c.DataContext == tag && c.IsEffectivelyVisible);
            plotAction.BringIntoView();
            Click(plotAction);
            Pump(420);
            var copy = shell.ActiveSession!.Signals!;
            var band = copy.Bands.Single();
            var duplicate = band.Frame.Samples.ToArray();
            Check(copy.HistoryLoaded && !band.RandomAvailable && !shell.ActiveSession.IsConnected && !shell.ActiveSession.IsServerRunning,
                "Snapshot should have no connection");
            Check(band.Source!.Tag.Address == tag.Address && duplicate.Length >= 16 && band.Csv().StartsWith("采样时间"), "Selected tag");
            var savedCount = live.CurveCategories.Count;
            band.Factor = .5m;
            Press("Apply", band);
            Pump(580);
            Check(band.Frame.Factor == .5 && band.Frame.Samples.SequenceEqual(duplicate) && live.CurveCategories.Count > savedCount &&
                live.IsConnected && live.IsMonitoring, "Acquisition stopped or snapshot changed");
            Fit(1);
            Capture("signal-plc");
        }
        finally { Await(window.CloseDocumentsAsync()); }
        Check(!live.IsMonitoring && !live.IsServerRunning, "Leaked Modbus simulation");
        if (published) Check(count == 4480, "Compared " + count);
        if (published && baseline)
            File.WriteAllText("docs/baseline/published-signals.json", JsonSerializer.Serialize(new
            {
                source = "Installed HSL 13.0.4.0 WinForms curves and Avalonia signal plots",
                comparison = "Float samples. Three 256-point transforms at 0.02. Same generated noisy input reused for filters 0.002 and 0.03. PID 100 and 40.5 for 64 ticks each. Reference plot sampled after each block because it retains only 100 points.",
                defaults,
                measurements = evidence,
                compared = count,
                maxAbsoluteError = maximum
            }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Signals: 6 plots, 1024-noise, inverse, image, data grid, CSV, code, 128 PID steps, pause/reset/timer disposal. Matched {count} points, max delta {maximum}.");
    }
}
