using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Gauge = TKCode.Arc.Gauge;
using LineChart = TKCode.Arc.LineChart;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckInputDevices(WorkspaceViewModel shell, bool published, bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        byte[] standard = [2, 36, 49, 32, 48, 48, 49, 50, 51, 52, 48, 48, 48, 48, 55, 53, 13, 38];
        Check(InputReceiver.SampleTelegram(true, "12.34").SequenceEqual(standard), "Scale frame encoding");
        object? weighing = null, barcode = null;
        foreach (string form in new[] { "FormToledoTcpServer", "FormSickBarCode" })
        {
            bool scale = form == "FormToledoTcpServer";
            UiTrace? original = published ? CaptureOriginal(0, form, FreePort()) : null;
            var vm = window.OpenDevice(form);
            try
            {
                string[] defaults = scale ? [vm.ServerPort, vm.ScalePort, vm.ScaleMaximum] :
                    [vm.ServerPort, vm.InputRemote, vm.InputRemotePort];
                if (original != null) Check(original.Presets!.SequenceEqual(defaults), $"{form} defaults");
                Check(!vm.ScaleSerialActive && vm.LoopbackOnly && !vm.IsServerRunning, "Unexpected startup");
                Await(vm.StartDemoAsync());
                Pump(320);
                Check(!vm.HasError && vm.IsConnected && vm.IsServerRunning && !vm.ScaleSerialActive, vm.LastAction);
                WaitUntil(() => { vm.RefreshInput(); return vm.InputFrames.Length == (scale ? 8 : 1); }, form + " wire");
                Check(vm.InputFrame == vm.InputFrames.First(), "Not on latest wire row");
                if (scale)
                {
                    Check(vm.InputDisplay == "12.34 kg" && vm.ScaleTare == "0.75 kg" && vm.ScaleUnit == "kg" &&
                        vm.ScaleTimes.Length == 8 && vm.InputRows[0].State == "稳定", vm.InputDisplay + " / " + vm.ScaleTare);
                    var reading = vm.InputRows[0].Reading!;
                    var fields = new[] { vm.FrameHex, vm.FrameAscii, reading.Weight.ToString(), reading.Tare.ToString(), reading.Unit };
                    if (original != null)
                    {
                        var source = original.Values;
                        Check(source.Take(5).SequenceEqual(fields), "Scale display " + JsonSerializer.Serialize(source) + " vs " + JsonSerializer.Serialize(fields));
                        using var json = JsonDocument.Parse(source[5]);
                        var compared = new Dictionary<string, string>();
                        foreach (var prop in typeof(ScaleReading).GetProperties())
                        {
                            if (!json.RootElement.TryGetProperty(prop.Name, out var item)) throw new Exception("Missing " + prop.Name + ": " + source[5]);
                            var value = prop.GetValue(reading)!.ToString()!;
                            Check(item.ToString() == value, prop.Name + " " + item + " != " + value);
                            compared.Add(prop.Name, value);
                        }
                        weighing = new { defaults, bytes = Convert.ToHexString(standard), original = source.Take(5), current = fields, compared };
                        Console.WriteLine($"Toledo: startup and stop buttons, HEX/ASCII, weight/tare/unit and {compared.Count} JSON fields match the published EXE.");
                    }
                    vm.ScaleMaximum = "20"; Click(Named("SetRange"));
                    Check(vm.ScaleLimit == 20 && ((Gauge)Named("WeightGauge")).Maximum == 20 &&
                        ((LineChart)Named("WeightChart")).YMaximum == 20, "Gauge/chart range");
                    Check(((LineChart)Named("WeightChart")).Series[0].Values!.Cast<object>().Count() == 8, "Scale points");
                    Check(Named("WeightGauge").Bounds.Height >= 200 && Named("WeightChart").Bounds.Height >= 230, "Clipped scale graph");
                    Capture("toledo-weight");
                    vm.ScaleMaximum = "NaN";
                    vm.ApplyScaleLimitCommand.Execute(null);
                    Check(vm.ScaleLimit == 20 && vm.HasError, "Invalid limit took effect");
                    vm.ScaleMaximum = "20"; vm.ApplyScaleLimitCommand.Execute(null);
                    vm.ReceiverTab = 1; Pump(220);
                    Check(vm.ScaleJson.StartsWith(vm.InputTimestamp) && vm.FrameHex == BitConverter.ToString(standard).Replace('-', ' '), "JSON timestamp or packet changed");
                    vm.IncludeScaleTime = false;
                    using var parsed = JsonDocument.Parse(vm.ScaleJson);
                    Check(parsed.RootElement.GetProperty("Unit").GetString() == "kg", "Scale JSON toggle");
                    Capture("toledo-wire");
                    vm.ReceiverTab = 0; Pump(150);
                    vm.InputSample = "-7.13";
                    Execute(vm.SampleInputCommand);
                    WaitUntil(() => { vm.RefreshInput(); return vm.ScaleTimes.Length == 9; }, "Scale update");
                    Check(vm.InputRows[0].Reading is { Symbol: true, Weight: 7.13f, Tare: 0.75f }, "Negative sign");
                    vm.InputSample = "12345";
                    Execute(vm.SampleInputCommand);
                    Check(vm.HasError && vm.ScaleTimes.Length == 9, "Out-of-range sample accepted");

                    using var extra = new TcpClient("127.0.0.1", int.Parse(vm.ServerPort));
                    byte[] bits = (byte[])standard.Clone();
                    bits[2] = 0x3D;
                    bits[3] = 0x21;
                    bits[^1] = (byte)(-bits[..^1].Sum(x => (int)x) & 127);
                    extra.GetStream().Write(bits);
                    WaitUntil(() => { vm.RefreshInput(); return vm.ScaleUnit == "g"; }, "Changed unit");
                    Check(vm.InputRows[0].Reading is { DynamicState: true, BeyondScope: true } && vm.ScaleTimes.Length == 1,
                        "Mixed units on chart or missing status bits");
                    extra.GetStream().Write(new byte[] { 2, 3, 4 });
                    WaitUntil(() => { vm.RefreshInput(); return vm.InputFrames.Length == 11; }, "Malformed packet not recorded");
                    Check(vm.InputRows.Length == 10, "Malformed packet overwrote value");
                    vm.InputSample = "13.25";
                    Execute(vm.SampleInputCommand);
                    Check(!vm.HasError && vm.InputDisplay == "13.25 kg" && vm.ScaleTimes.Length == 1, "Sample recovery");
                }
                else
                {
                    var tcp = vm.InputDisplay;
                    Check(tcp == "XBR260042" && vm.FrameHex == "02 58 42 52 2D 32 36 5F 30 30 34 32 03", "SICK filtered " + tcp + " " + vm.FrameHex);
                    foreach (string sample in new[] { "PACK-0001", "PACK-0002", "XBR-26_0043" })
                    {
                        vm.InputSample = sample;
                        Click(Named("SendSample"));
                        WaitUntil(() => !vm.IsBusy, "Waiting for SICK");
                        Check(!vm.HasError, vm.LastAction);
                    }
                    Check(vm.InputRows.Length == 4 && vm.InputDisplay == "XBR260043", "SICK history");
                    vm.InputSearch = "pack"; Check(vm.InputRows.Length == 2, "Barcode search"); vm.InputSearch = "";
                    Capture("sick-codes");
                    var currentPort = int.Parse(vm.ServerPort);
                    vm.InputRemote = "192.0.2.5";
                    Execute(vm.AddInputRemoteCommand);
                    Check(vm.HasError && vm.LastAction.Contains("本机"), "Local-only receiver accepted remote endpoint");
                    using (var extra = new TcpListener(IPAddress.Loopback, 0))
                    {
                        extra.Start();
                        vm.InputRemote = "127.0.0.1";
                        vm.InputRemotePort = ((IPEndPoint)extra.LocalEndpoint).Port.ToString();
                        Execute(vm.AddInputRemoteCommand);
                        Check(!vm.HasError, vm.LastAction);
                        WaitUntil(extra.Pending, "Active scanner connection");
                        using var device = extra.AcceptTcpClient();
                        device.GetStream().Write(Encoding.ASCII.GetBytes("ABC123\r\n"));
                        WaitUntil(() => { vm.RefreshInput(); return vm.InputDisplay == "ABC123"; }, "Active scanner");
                        Execute(vm.StopServerCommand);
                    }
                    Check(!vm.IsServerRunning && !vm.IsConnected, vm.LastAction);
                    using (var tcpCheck = new TcpListener(IPAddress.Loopback, currentPort)) tcpCheck.Start();
                    vm.ClearInputCommand.Execute(null);
                    Click(Named("InputUdp"));
                    Check(vm.IsUdp, "Switch to UDP");
                    vm.InputSample = "XBR-26_0042"; vm.ServerPort = LoopbackPort.Select(udp: true).ToString();
                    Click(Named("StartReceiver"));
                    WaitUntil(() => !vm.IsBusy, "Start UDP");
                    Check(vm.IsServerRunning && vm.CanSampleInput, vm.LastAction);
                    Execute(vm.SampleInputCommand);
                    Check(!vm.HasError && vm.InputDisplay == tcp, vm.LastAction);
                    string[] current = [tcp, vm.InputDisplay];
                    if (original != null)
                    {
                        Check(current.SequenceEqual(original.Values), "SICK TCP/UDP differs");
                        barcode = new { defaults, bytes = vm.FrameHex, original = original.Values, current };
                        Console.WriteLine("SICK original EXE receive handler: TCP and UDP values match.");
                    }
                }

                window.Width = 1000; window.Height = 700; shell.Dark = scale;
                Pump(350);
                var scroll = (ScrollViewer)Named("BodyScroll");
                Check(scroll.Extent.Width <= scroll.Viewport.Width + 2, "Input page overflow " + scroll.Extent + " " + scroll.Viewport);
                var expected = Named(scale ? "WeightDisplay" : "LatestBarcode");
                Check(expected.Bounds.Height >= 31, "Clipped receiver value");
                Check(expected.TranslatePoint(new Point(0, expected.Bounds.Height), scroll)!.Value.Y <= scroll.Viewport.Height + 2, "Result below fold");
                Capture(scale ? "toledo-small" : "sick-udp-small");
                var saved = vm.Snapshot(Guid.NewGuid().ToString("N"), "接收演示");
                string text = JsonSerializer.Serialize(saved);
                Check(!text.Contains(vm.InputSample) && !text.Contains("InputRows"), "Saved received data");
                var restored = new MainViewModel(vm.Page);
                try
                {
                    restored.Restore(JsonSerializer.Deserialize<Xbr.Desktop.Models.ConnectionBookmark>(text)!);
                    Check(restored.IsUdp == vm.IsUdp && restored.ScaleLimit == vm.ScaleLimit && restored.ScalePort == vm.ScalePort &&
                        restored.IncludeScaleTime == vm.IncludeScaleTime && restored.InputRemote == vm.InputRemote && restored.InputRemotePort == vm.InputRemotePort &&
                        !restored.IsConnected && !restored.IsServerRunning && restored.LoopbackOnly && !restored.ScaleSerialActive &&
                        restored.InputRows.Length == 0, "Receiver bookmark state or side effects");
                }
                finally { Await(restored.CloseAsync()); }
                int port = int.Parse(vm.ServerPort);
                Click(Named("StopReceiver"));
                WaitUntil(() => !vm.IsBusy, "Input stop");
                Check(!vm.IsConnected && !vm.IsServerRunning && !vm.ScaleSerialActive, vm.LastAction);
                if (scale) { using var tcp = new TcpListener(IPAddress.Loopback, port); tcp.Start(); }
                else { using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)); }
            }
            finally
            {
                Await(window.CloseDocumentsAsync());
                window.Width = 1420; window.Height = 908; shell.Dark = false;
                Pump(190);
            }
        }
        if (published && baseline)
            File.WriteAllText("docs/baseline/published-receivers.json", JsonSerializer.Serialize(new
            {
                source = "Toledo EXE startup and stop buttons with injected loopback bind address. SICK EXE handler attached to TCP/UDP HSL listeners bound only to loopback. Fixed application payloads.",
                weighing,
                barcode
            }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Scale and barcode receivers: XML-independent defaults, local UDP/TCP, samples, refresh, invalid frames, remote connection and port release passed.");
    }
}
