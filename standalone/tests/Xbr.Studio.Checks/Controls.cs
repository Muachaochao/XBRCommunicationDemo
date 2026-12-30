using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Simulation;
using Xbr.Studio;

internal static partial class StudioChecks
{
    private static readonly List<object> timings = new();

    private static void ExportExamples()
    {
        var demo = new List<string>();
        var field = new List<string>();
        foreach (var d in XbrDrivers.All)
        {
            var p = new PlcPoint("Example", d.Examples[0]);
            var cfg = new ConnectionPlan(d.Id, d.Defaults);
            demo.Add(StudioWindow.Example(cfg, p, true));
            field.Add(StudioWindow.Example(cfg, p, false));
            if (d.SupportsStream)
                field.Add(StudioWindow.Example(cfg with { Serial = new Xbr.Serial.SerialLink("COM3") }, p, false));
        }
        string[] Body(string snippet) => snippet.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !line.StartsWith("using ", StringComparison.Ordinal)).ToArray();
        var generated = new System.Text.StringBuilder();
        generated.AppendLine("using System;\nusing System.IO.Ports;\nusing Xbr.Communication;\nusing Xbr.Serial;");
        foreach (var code in demo)
        {
            generated.AppendLine("{");
            foreach (var line in Body(code)) generated.AppendLine(line);
            generated.AppendLine("}");
        }
        generated.AppendLine("internal static class FieldExamples {");
        int n = 0;
        foreach (var code in field)
        {
            generated.AppendLine($"internal static async System.Threading.Tasks.Task Read{n++}() {{");
            foreach (var line in Body(code)) generated.AppendLine(line);
            generated.AppendLine("}");
        }
        generated.AppendLine("}");
        File.WriteAllText(Path.Combine(output, "Examples.cs"), generated.ToString());
        File.WriteAllText(Path.Combine(output, "examples.json"), JsonSerializer.Serialize(new { demo = demo.Count, field = field.Count }, json));
    }

    private static void FieldFlow()
    {
        window.SetDriver(XbrDrivers.Get("modbus-tcp"));
        var server = ModbusSimulator.Start();
        try
        {
            Type("Port", server.Port.ToString());
            Click("Connect");
            Until(() => window.Current != null && !window.Busy, "Field connection");
            Check(window.Current?.IsLocal == false && server.RequestCount == 0 && !window.IsPolling, "Manual connect is passive");
            Type("WriteValue", "789");
            Click("Write");
            Check(window.Confirming && server.RequestCount == 0 && C<TextBlock>("WarningInfo").Text!.Contains(server.Port.ToString()), "Field write needs explicit confirmation");
            Capture("confirmation");
            Click("CancelDialog");
            Check(server.RequestCount == 0 && !window.Confirming, "Cancel field write, zero frames");
            var previous = window.Current!.PrepareWrite(new("old", "100"), "9");
            try { Complete(window.Current.ApplyWriteAsync(previous, false, default)); throw new Exception("Unauthorized write"); }
            catch (InvalidOperationException) { Check(server.RequestCount == 0, "Write denied at session boundary"); }
            Click("Write");
            Type("WriteValue", "999");
            Click("ApplyDialog");
            Until(() => !window.Busy, "Write back");
            Check(server.RequestCount == 2 && server.Image.Holding(100) == 789, "Frozen intent, one write and one read");
            Click("Disconnect");
            Until(() => window.Current == null, "Field disconnect");
            Click("Connect");
            Until(() => window.Current != null && !window.Busy, "Field reconnect");
            try { Complete(window.Current!.ApplyWriteAsync(previous, true, default)); throw new Exception("Stale write"); }
            catch (InvalidOperationException) { Check(server.RequestCount == 2, "Stale write denied after reconnect"); }
            server.Image.ReadOnly = true;
            Click("Write");
            Click("ApplyDialog");
            Check(server.RequestCount == 3 && server.Image.Holding(100) == 789 && window.Current!.Connected, "Field error keeps connection with no automatic retry");
            server.Image.ReadOnly = false;
            Click("CodeTab");
            Check(!C<TextBox>("CodeText").Text!.Contains("StartLab") && C<TextBox>("CodeText").Text!.Contains("ReadTextAsync"), "Field snippet only reads");
            Click("MonitorTab");
            Click("Disconnect");
            Until(() => window.Current == null && !window.Busy, "Stopped mock field device");
        }
        finally { Complete(server.DisposeAsync().AsTask()); }
        using var stalled = new TcpListener(IPAddress.Loopback, 0);
        stalled.Start();
        Type("Port", ((IPEndPoint)stalled.LocalEndpoint).Port.ToString());
        Click("Connect");
        Until(() => window.Current != null && !window.Busy, "Stalled connection");
        Click("Read");
        Check(window.Busy, "Read in flight");
        var timer = Stopwatch.StartNew();
        Click("Disconnect");
        Until(() => window.Current == null && !window.Busy, "Cancellation of read");
        Check(timer.ElapsedMilliseconds < 2500, "Disconnect interrupts pending reads");
    }

    private static void SerialFlow()
    {
        window.SetDriver(XbrDrivers.Get("modbus-rtu"));
        Click("Settings");
        C<ComboBox>("Transport").SelectedIndex = 1;
        Type("SerialName", "COM73");
        Type("Baud", "19200");
        C<ComboBox>("ParityBox").SelectedItem = System.IO.Ports.Parity.Even;
        Capture("serial");
        Click("ApplyDialog");
        var profile = window.WorkspaceJson();
        window.LoadWorkspace(profile);
        Check(C<TextBox>("Host").Text == "COM73" && C<TextBox>("Port").Text == "19200", "Serial profile without opening device");
        Click("CodeTab");
        Check(C<TextBox>("CodeText").Text!.Contains("new SerialLink") && C<TextBox>("CodeText").Text!.Contains("Parity.Even"), "Serial snippet reflects parameters");
        Click("MonitorTab");
        Click("Demo");
        Until(() => window.IsPolling && !window.Busy, "RTU lab");
        Check(window.Current!.Plan.Serial == null && window.Current.Plan.Settings.Host == "127.0.0.1", "Demo ignores real port");
        Click("Disconnect");
        Check(window.WorkspaceJson() == profile, "Demo does not change serial settings");
    }

    private static void AllDrivers()
    {
        foreach (var d in XbrDrivers.All)
        {
            window.SetDriver(d);
            Complete(window.StartAsync(true));
            Check(window.Current?.Connected == true && window.IsPolling && window.Samples > 0, d.Id + " start");
            Complete(window.TogglePollingAsync());
            var s = window.Current!;
            Check(s.Requests == 4 && window.ExportSnapshot().Contains("1200"), d.Id + " polling");
            Type("WriteValue", "1072");
            Complete(window.RequestWriteAsync());
            Check(C<TextBlock>("Readback").Text!.Contains("1072") && s.Requests == 6, d.Id + " confirmed readback");
            Complete(window.StopAsync());
            Check(!s.Connected && !window.IsPolling && !window.Busy && window.Current == null, d.Id + " stopped");
        }
    }

    private static void MeasureTimings()
    {
        window.SetDriver(XbrDrivers.Get("modbus-tcp"));
        Complete(window.StartAsync(true));
        Complete(window.TogglePollingAsync());
        void Measure(string label, Action<int> action)
        {
            double[] values = new double[16];
            for (int i = 0; i < values.Length; i++)
            {
                var watch = Stopwatch.StartNew();
                action(i);
                Pump();
                values[i] = Math.Round(watch.Elapsed.TotalMilliseconds, 3);
            }
            double p95 = values.Skip(1).Order().ElementAt((int)Math.Ceiling(.95 * (values.Length - 1)) - 1);
            timings.Add(new { label, firstMs = values[0], p95, values });
            Console.WriteLine($"UI {label}, warm P95 = {p95} ms");
        }
        Measure("search", i => C<TextBox>("Search").Text = (i & 1) == 0 ? "mc" : "");
        Measure("tab", i => window.SwitchView(i % 3));
        window.SwitchView(0);
        Measure("point-selection", i => window.SelectRow(i % 4));
        Complete(window.StopAsync());
        Measure("driver", i => window.SetDriver(XbrDrivers.Get(i % 2 == 0 ? "s7" : "modbus-tcp")));
    }
}
