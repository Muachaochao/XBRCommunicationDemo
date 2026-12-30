using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Simulation;
using Xbr.Studio;

internal static partial class StudioChecks
{
    private static StudioWindow window = null!;
    private static string output = "";
    private static readonly List<string> checks = new();
    private static readonly JsonSerializerOptions json = new() { WriteIndented = true };

    [STAThread]
    public static int Main(string[] args)
    {
        output = Path.GetFullPath(args.Length == 0 ? "studio-report" : args[0]);
        Directory.CreateDirectory(output);
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia().WithInterFont().SetupWithoutStarting();
        try
        {
            window = new StudioWindow();
            window.Show();
            Pump(140);
            if (args is [_, "--soak", var seconds]) { RunLong(int.Parse(seconds)); return 0; }
            if (args is [_, "--quick"]) { Quick(); return 0; }
            DesktopFlow();
            FieldFlow();
            SerialFlow();
            AllDrivers();
            ExportExamples();
            MeasureTimings();
            var report = new { passed = true, assertions = checks.Count, checks, timings, runtime = Environment.Version.ToString(),
                studioHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StudioWindow).Assembly.Location))),
                sdkHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PlcClient).Assembly.Location))),
                loaded = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name).Order().ToArray() };
            File.WriteAllText(Path.Combine(output, "studio-report.json"), JsonSerializer.Serialize(report, json));
            Console.WriteLine($"PASS XBR Studio · {checks.Count} checks");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"After {checks.Count} checks: {e}");
            if (window != null)
            {
                Console.Error.WriteLine(C<TextBlock>("Notice").Text);
                try { Capture("failure"); } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            }
            return 1;
        }
        finally
        {
            if (window != null)
            {
                Complete(window.StopAsync());
                window.Close();
                Pump(40);
            }
        }
    }

    private static void Pump(int ms = 0)
    {
        var t = Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            if (ms > 0) Thread.Sleep(4);
        } while (t.ElapsedMilliseconds < ms);
    }
    private static void Until(Func<bool> condition, string name, int timeout = 8000)
    {
        var t = Stopwatch.StartNew();
        while (!condition())
        {
            if (t.ElapsedMilliseconds > timeout) throw new TimeoutException(name);
            Pump(8);
        }
    }
    private static void Complete(Task t)
    {
        Until(() => t.IsCompleted, "UI task completion");
        t.GetAwaiter().GetResult();
        Pump();
    }
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        checks.Add(label);
    }
    private static void Capture(string name)
    {
        Pump(90);
        using var image = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame.");
        image.Save(Path.Combine(output, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Console.WriteLine($"{name}   {image.PixelSize}");
    }
    private static T C<T>(string name) where T : Control => window.FindControl<T>(name) ?? throw new InvalidOperationException(name);
    private static void Type(string name, string value) { C<TextBox>(name).Text = value; Pump(); }
    private static void Click(string name) => Click(C<Button>(name));
    private static void Click(Button b)
    {
        Pump(25);
        if (!b.IsEffectivelyEnabled || !b.IsEffectivelyVisible) throw new InvalidOperationException("Disabled: " + b.Name);
        var p = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), window)!.Value;
        window.MouseMove(p);
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(55);
    }
    private static void Quick()
    {
        Capture("idle");
        Click("Demo");
        Until(() => window.IsPolling && !window.Busy, "Start demo");
        Click("PollButton");
        for (int i = 0; i < 44; i++) Complete(window.ScanAsync());
        Click("PollButton");
        Capture("monitor");
        window.Width = 1010;
        window.Height = 680;
        Capture("compact");
        Click("FramesTab");
        Capture("frames");
        Click("CodeTab");
        Capture("code");
        Click("Disconnect");
        Click("Settings");
        Capture("settings");
    }
    private static void DesktopFlow()
    {
        Check(window.Current == null && !window.IsPolling && window.Samples == 0, "No startup traffic");
        Capture("idle");
        Type("Host", "field.invalid");
        Type("Port", "42001");
        Click("Demo");
        Until(() => window.IsPolling && !window.Busy && window.Samples >= 1, "Start demo");
        var session = window.Current!;
        var port = session.Plan.Settings.Port;
        Check(session.IsLocal && session.Plan.Settings.Host == "127.0.0.1" && session.Requests >= 4, "F5 uses only a fresh local lab");
        var firstCount = session.Requests;
        RunEventLoop(1150);
        Check(session.Requests >= firstCount + 8, "Timer advances twice without user interaction");
        Check(!C<TextBox>("Host").IsEffectivelyEnabled, "Connection target locked");
        Click("PollButton");
        Until(() => !window.IsPolling && !window.Busy, "Pause");
        long count = session.Requests;
        Pump(550);
        Check(count == session.Requests, "Pause sends no traffic");
        Check(window.WorkspaceJson().Contains("field.invalid") && window.WorkspaceJson().Contains("42001"), "Save preserves external target");
        for (int i = 0; i < 35; i++) Complete(window.ScanAsync());
        Type("WriteValue", "1260");
        Click("Write");
        Until(() => !window.Busy, "Write completion");
        Check(C<TextBlock>("Readback").Text!.Contains("1260"), "Write and read back 1260");
        for (int i = 0; i < 29; i++) Complete(window.ScanAsync());
        Click("Read");
        Check(C<TextBlock>("Readback").Text!.Contains("1260") && window.ExportSnapshot().Contains("1260"), "Manual read and CSV export");
        Type("WriteValue", "1200");
        Click("PollButton");
        Until(() => window.IsPolling && !window.Busy, "Resume");
        Capture("monitor");
        foreach (var scale in new[] { 1.25, 1.50, 2.0 })
        {
            window.SetRenderScaling(scale);
            Pump(95);
            Check(Math.Abs(window.RenderScaling - scale) < .01, $"Render scale {scale}");
            CheckInsideWindow("ActiveEndpoint", "ActiveRounds", "Disconnect", "Address", "Quantity", "Write", "AddPoint", "ExportCsv", "ClearTrend");
            Capture($"scale-{(int)(scale * 100)}");
        }
        window.SetRenderScaling(1);
        window.Width = 1000;
        window.Height = 665;
        Pump(110);
        CheckInsideWindow("ActiveEndpoint", "ActiveRounds", "Disconnect", "Address", "Quantity", "Write", "AddPoint", "ExportCsv", "ClearTrend");
        Capture("compact");
        var table = C<ScrollViewer>("PointScroller");
        Check(table.Extent.Height <= table.Viewport.Height + 1, "All four points fit at the minimum size");
        Click("PollButton");
        window.Width = 1376; window.Height = 876;
        Click("FramesTab");
        var log = C<TextBox>("FrameText").Text!;
        Check(log.Contains("TX") && log.Contains("RX") && log.Contains("04 EC"), "On-screen bidirectional frames");
        Capture("frames");
        Type("FrameFilter", "TX");
        Check(!C<TextBox>("FrameText").Text!.Contains("RX"), "Directional filter");
        Type("FrameFilter", "");
        Click("ClearFrames");
        Check(C<TextBox>("FrameText").Text == "" && window.Current!.Frames.Length == 0, "Clear ring buffer");
        Click("CodeTab");
        Check(C<TextBox>("CodeText").Text!.Contains("StartLab()"), "Runnable lab code");
        Capture("code");
        Click("MonitorTab");
        long sent = session.Sent;
        Type("WriteValue", "[1,2]");
        Click("Write");
        Type("Address", "65536");
        Click("Read");
        Check(session.Sent == sent, "Count mismatch and invalid address cause zero frames");
        Type("Address", "110");
        Click("AddPoint");
        Type("PointName", "=10+30");
        Click("ApplyDialog");
        Check(window.Points.Count == 5 && window.ExportSnapshot().Contains("'=10+30"), "Add point and escape spreadsheet formula");
        Click("EditPoint");
        Type("PointName", "测试点");
        Click("ApplyDialog");
        Check(window.Points[4].Name == "测试点", "Edit point");
        var workspace = window.WorkspaceJson();
        Click("RemovePoint");
        Click("ApplyDialog");
        Check(window.Points.Count == 4, "Delete point");
        Click("Disconnect");
        Until(() => window.Current == null && !window.Busy, "Disconnect");
        Check(C<TextBox>("Host").Text == "field.invalid" && C<TextBox>("Port").Text == "42001", "Restore typed endpoint after lab");
        using var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
        Check(!session.Connected, "Released lab port");
        window.LoadWorkspace(workspace);
        Check(window.Points.Count == 5 && window.Points[4].Name == "测试点" && window.Current == null, "Profile round trip without connection");
        try { window.LoadWorkspace(workspace.Replace("42001", "80001")); throw new InvalidOperationException("Invalid profile accepted"); }
        catch (InvalidDataException) { Check(window.WorkspaceJson() == workspace, "Failed import is non-destructive"); }
        Type("Search", "S71200");
        var list = C<StackPanel>("DriverList").Children.OfType<Button>().ToList();
        Check(list.Count == 1 && (string)list[0].Tag! == "s7", "Driver search alias");
        Click(list[0]);
        Check(window.SelectedId == "s7", "Driver menu action");
        Type("Search", "");
        window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.F5, RawInputModifiers.None);
        Until(() => window.IsPolling && !window.Busy, "F5 command");
        Check(window.Current?.IsLocal == true && window.Current.Plan.DriverId == "s7", "F5 lab for S7");
        Complete(window.StopAsync());
    }
    private static void CheckInsideWindow(params string[] names)
    {
        foreach (var name in names)
        {
            var control = C<Control>(name);
            if (!control.IsEffectivelyVisible) continue;
            var pt = control.TranslatePoint(default, window)!.Value;
            Check(pt.X >= 0 && pt.Y >= 0 && pt.X + control.Bounds.Width <= window.ClientSize.Width + 1 &&
                  pt.Y + control.Bounds.Height <= window.ClientSize.Height + 1, $"Visible {name} at {window.RenderScaling}x");
        }
    }
}
