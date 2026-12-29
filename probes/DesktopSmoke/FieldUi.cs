using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private sealed record BenchResult(string[] Defaults, string[] Values, FieldExchange[] Frames);

    private static void VerifyFieldDevices(WorkspaceViewModel shell, bool published, bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var evidence = new List<object>();
        foreach (var key in new[] { "FormShineInLight", "FormEcFanMachine", "FormVibrationSensorClient" })
        {
            var kind = FieldDeviceService.KindOf(key)!.Value;
            var pageName = kind.ToString().ToLowerInvariant();
            string Format(float value) => value.ToString("G7", CultureInfo.InvariantCulture);
            BenchResult RunPage(bool classic)
            {
                var peer = new FieldSimulator();
                Await(peer.StartAsync(kind, FreePort()));
                var port = peer.Snapshot().Port;
                try
                {
                    if (classic)
                    {
                        var output = CaptureOriginal(0, key, port);
                        return new(output.Presets!, output.Values, peer.Snapshot().Exchanges.Reverse().ToArray());
                    }
                    window.Width = 1420; window.Height = 908; shell.Dark = false;
                    var doc = window.OpenDevice(key);
                    Pump(280);
                    doc.ShowLog = false;
                    var vm = doc.Field!;
                    void Press(string name)
                    {
                        var button = Named("Bench" + name);
                        Check(button.IsEffectivelyEnabled, "Disabled " + name);
                        button.BringIntoView();
                        Click(button);
                        WaitUntil(() => !doc.IsBusy, name);
                        Check(!doc.HasError, key + " " + name + " " + doc.LastAction);
                    }
                    void Fit()
                    {
                        Pump(210);
                        var scroll = (ScrollViewer)Named("BodyScroll");
                        Check(scroll.Extent.Width < scroll.Viewport.Width + 2, key + " overflow " + scroll.Extent + " / " + scroll.Viewport);
                    }
                    void Send(string name)
                    {
                        var n = peer.Snapshot().Count;
                        Press(name);
                        Check(vm.Confirming && !string.IsNullOrWhiteSpace(vm.Confirmation) && peer.Snapshot().Count == n, "Transmitted before confirmation " + name);
                        Press("Confirm");
                        WaitUntil(() => peer.Snapshot().Count == n + 1, "Send " + name);
                        Check(!vm.Confirming && string.IsNullOrEmpty(vm.Confirmation), "Pending after " + name);
                    }
                    var settings = new List<string> { doc.Port };
                    if (doc.IsSerial)
                    {
                        Check(doc.UsingCom, "Serial default");
                        settings.AddRange([doc.BaudRate, doc.SerialDataBits, doc.StopBitsOptions[doc.StopBitsIndex], doc.ParityOptions[doc.ParityIndex].Split(' ').Last()]);
                        doc.SerialKindIndex = 1;
                    }
                    if (vm.IsLight) settings.AddRange([vm.ReadChannel.ToString(),vm.Brightness.ToString(),vm.Level.ToString(),vm.Address.ToString(),
                        vm.Width.ToString(),vm.WriteChannel.ToString(),(vm.ColorIndex==0).ToString(),(vm.ModeIndex==0).ToString()]);
                    else if (vm.IsFan) settings.AddRange([doc.Station, vm.Speed.ToString(), vm.NewStation.ToString(), vm.RunFan.ToString(), vm.EmergencyMode.ToString()]);
                    else settings.AddRange([doc.Station, vm.Interval.ToString()]);
                    doc.Host = "127.0.0.1"; doc.Port = port.ToString();
                    Click(Named("ConnectButton"));
                    WaitUntil(() => !doc.IsBusy, "Connect");
                    Check(doc.IsConnected && !doc.UsingCom, doc.LastAction);
                    var results = new List<string>();
                    if (vm.IsLight)
                    {
                        void ReadLight()
                        {
                            Press("LightRead");
                            var light = vm.LastLight!;
                            results.AddRange(new[] { light.Color, light.Brightness, light.Level, light.Mode, light.Address, light.Width, light.Channel }.Select(b => b.ToString()));
                        }
                        ReadLight();
                        Press("CopyLight");
                        Check(vm.Brightness == 64 && vm.WriteChannel == 1, "Copy previous setup");
                        Press("Color2");
                        vm.ModeIndex = 4; vm.Brightness = 187; vm.Level = 3; vm.Address = 5; vm.Width = 12;
                        Press("LightWrite");
                        Press("Cancel");
                        Check(peer.Snapshot().Count == 1 && vm.ColorIndex == 2 && !vm.Confirming, "Cancel write");
                        Send("LightWrite");
                        ReadLight();
                        Check(vm.LastLight == new LightSetup(3, 187, 3, 4, 5, 12, 1), "Light data");
                    }
                    else if (vm.IsFan)
                    {
                        Press("ReadEmergency"); Press("ReadMinimum"); Press("ReadMaximum");
                        results.AddRange([vm.Emergency, vm.Minimum, vm.Maximum]);
                        vm.Speed = 930;
                        Send("Control");
                        results.Add(vm.FanText);
                        Check(vm.FanResult is { Running: true, Speed: 930, Emergency: false }, "Speed and state");
                        Send("Station");
                        Check(peer.Snapshot().Station == 2 && doc.Station == "2", "New station");
                        Press("ReadEmergency");
                    }
                    else
                    {
                        Press("Status");
                        WaitUntil(() => vm.StatusValues.Length == 3, "Vibration status");
                        results.AddRange(vm.StatusValues.SelectMany(x => new[] { x.X, x.Y, x.Z }));
                        var status = vm.Service.Snapshot().Status!;
                        results.AddRange([Format(status.Temperature), Format(status.Voltage)]);
                        vm.Interval = 7;
                        Send("IntervalSet");
                        Press("Pause");
                        Press("Actual");
                        WaitUntil(() => vm.Service.Snapshot().Received == 4096, "Sensor points");
                        Check(vm.ReceivedPoints == 0, "Pause should hold display");
                        Press("Pause");
                        WaitUntil(() => vm.ReceivedPoints == 4096, "Resume sensor");
                        var p = vm.Service.Snapshot().Recent[^1];
                        results.AddRange([Format(p.X), Format(p.Y), Format(p.Z), vm.ReceivedPoints.ToString()]);
                        Check(vm.VibrationPlot?.Labels.Length == 1024 && vm.VibrationPlot.Traces.Length == 3, "Vibration plot");
                    }
                    var result = new BenchResult(settings.ToArray(), results.ToArray(), peer.Snapshot().Exchanges.Reverse().ToArray());
                    Check(result.Frames.Length == (vm.IsFan ? 6 : 3), "Request count");
                    var scroll = (ScrollViewer)Named("BodyScroll");
                    scroll.Offset = default;
                    window.MouseMove(new Point(500, 40)); Pump(180);
                    Capture("field-" + pageName);
                    Press("Tab2"); Fit();
                    WaitUntil(() => vm.Frames.Length > 0, "Trace");
                    Check(vm.Frames.Length <= 200, "Trace overflow");
                    Press("Tab3");
                    Check(vm.SampleCode && vm.Code.Length > 10, "Example");
                    Press("Tab0");
                    window.Width = 1000; window.Height = 700; shell.Dark = true;
                    Fit();
                    window.MouseMove(new Point(500, 40));
                    if (vm.IsVibration) Named("BenchPlot").BringIntoView();
                    Capture("field-" + pageName + "-small");
                    if (vm.IsFan)
                    {
                        Press("Control");
                        Press("Tab1");
                        Check(!vm.Confirming && peer.Snapshot().Count == 6, "Page switch cancelled pending command");
                        Press("Tab0");
                    }
                    var saved = doc.Snapshot("bench", "模拟器参数");
                    if (vm.IsVibration)
                    {
                        Await(peer.StopAsync());
                        WaitUntil(() => vm.Waiting, "Expected delayed retry");
                        Check(!doc.IsConnected && doc.HasError, "Network failure");
                        Await(peer.StartAsync(kind, port));
                        WaitUntil(() => doc.IsConnected && !vm.Waiting && !doc.IsBusy && peer.Snapshot().Clients == 1, "Retry connection");
                        Check(!doc.HasError && vm.ReceivedPoints == 0 && vm.StatusValues.Length == 0, "Reset on reconnect");
                        Press("Status");
                        WaitUntil(() => vm.StatusValues.Length == 3, "Read after automatic reconnect");
                        Check(peer.Snapshot().Count == 1, "Reconnect must not replay writes");
                        Await(peer.StopAsync());
                        WaitUntil(() => vm.Waiting, "Second disconnect");
                        PressRetryCancel();
                        void PressRetryCancel()
                        {
                            Click(Named("BenchCancelRetry"));
                            Check(!vm.Waiting, "Cancel retry");
                        }
                    }
                    else Execute(doc.DisconnectCommand);
                    var restored = window.OpenDevice(key, saved);
                    Check(!restored.IsConnected && !restored.IsServerRunning && restored.Station == doc.Station && !restored.UsingCom && restored.Field!.Interval == vm.Interval,
                        "Passive restore");
                    return result;
                }
                finally
                {
                    Await(window.CloseDocumentsAsync());
                    Await(peer.StopAsync());
                }
            }
            var reference = published ? RunPage(true) : null;
            var current = RunPage(false);
            if (reference != null)
            {
                Check(reference.Defaults.SequenceEqual(current.Defaults), key + " defaults " + string.Join("|", current.Defaults) + " / " + string.Join("|", reference.Defaults));
                Check(reference.Values.SequenceEqual(current.Values), key + " values " + string.Join("|", current.Values) + " / " + string.Join("|", reference.Values));
                Check(reference.Frames.SequenceEqual(current.Frames), key + " wire mismatch");
            }
            var demo = window.OpenDevice(key);
            Await(demo.StartDemoAsync());
            Check(!demo.HasError && demo.IsConnected && demo.IsServerRunning && !demo.UsingCom, "F5 " + demo.LastAction);
            var field = demo.Field!;
            field.Tab = 1; Pump(360);
            Check(field.Server && field.Exchanges.Length > 0 && !string.IsNullOrEmpty(field.ServerSummary), "Server detail");
            Await(window.CloseDocumentsAsync());
            Check(!demo.IsServerRunning && !demo.IsConnected && !field.Waiting, "Released " + key);
            evidence.Add(new { key, reference, current });
            Console.WriteLine($"{key} · {current.Defaults.Length} defaults, {current.Values.Length} values, {current.Frames.Length} commands. Reference = {published}");
        }
        if (published && baseline) File.WriteAllText("docs/baseline/published-field.json", JsonSerializer.Serialize(new
        {
            source = "Installed HSL 13.0.4 controls and Avalonia buttons with isolated loopback peers.",
            scope = "Light reads and writes use the original WinForms handlers after injecting a loopback TCP pipe. SerialBase.Open is COM-only. Fan and vibration use original connect buttons. Replies over 96 bytes include bounded preview, length and full SHA-256. Sensor floats use Framework G7 display precision.",
            evidence
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
