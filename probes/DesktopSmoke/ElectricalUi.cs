using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static UiTrace PowerTranscript(IndustrialPlcService service, string[] fields)
    {
        var frames = service.Simulator.Traffic.Frames().Reverse().ToArray();
        string[] Bytes(bool receive) => frames.Where(f => f.IsReceive == receive).Select(f => f.Hex.Replace(" ", "")).ToArray();
        return new UiTrace(fields, Bytes(true), Bytes(false));
    }

    private static void CheckElectrical(WorkspaceViewModel shell, bool published, bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var dtsu = PlcDrivers.Find("FormDTSU6606");
        UiTrace? original = null;
        UiTrace CapturePower(bool classic)
        {
            var host = new IndustrialPlcService();
            var port = FreePort();
            try
            {
                Await(host.StartServerAsync(dtsu, port));
                Await(host.Simulator.WriteLocalAsync("768", "Int16", IndustrialPlcService.DelixiDemoWords));
                if (classic)
                {
                    var capture = CaptureOriginal(0, "FormDTSU6606", port, electrical: true);
                    return PowerTranscript(host, capture.Values);
                }

                var page = window.OpenDevice("FormDTSU6606");
                page.Host = "127.0.0.1";
                page.SerialKindIndex = 1;
                page.Port = port.ToString();
                Execute(page.ConnectCommand);
                Check(!page.UsingCom && page.IsConnected && page.FormatIndex == 0 && page.PowerInterval == "1000", page.LastAction);
                Click(Named("PowerTab"));
                Check(page.SelectedTab == 15 && !page.HasPower, "Power page initial state");
                Click(Named("ReadPower"));
                WaitUntil(() => !page.IsBusy, "DTSU6606 read pending");
                Check(!page.HasError && page.Electrical != null && page.PowerCount == 1, page.LastAction);
                Check(page.Electrical!.Phases.Length == 6 && page.Electrical.Phases[0].A == 220.6f && page.Electrical.Phases[1].B == 11.24f &&
                    page.Electrical.Frequency == 49.98f && page.Electrical.Phases[5].Total == .968f, "DTSU6606 scale");
                Check(((DataGrid)Named("PowerValues")).ItemsSource.Cast<object>().Count() == 6, "Missing phases");
                var values = page.Electrical.Phases.SelectMany(row => new float?[] { row.A, row.B, row.C, row.Total })
                    .Append(page.Electrical.Frequency).Where(n => n.HasValue).Select(n => n!.Value.ToString(CultureInfo.InvariantCulture)).ToArray();
                var trace = PowerTranscript(host, values);
                Check(trace.Requests.Length == 1 && trace.Requests[0].StartsWith("010303000017") && trace.Responses.Length == 1, "Expected RTU 768 + 23");
                Capture("delixi-power");
                window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(260);
                var scroll = (ScrollViewer)Named("BodyScroll");
                Check(scroll.Extent.Width <= scroll.Viewport.Width + 2, "Power panel overflow");
                Named("PowerValues").BringIntoView();
                Capture("delixi-small");
                Await(host.Simulator.WriteLocalAsync("790", "Int16", "5002"));
                page.PowerInterval = "115";
                Named("StartPower").BringIntoView();
                Click(Named("StartPower"));
                WaitUntil(() => page.PowerCount >= 3, "Repeated power read");
                Check(page.IsPolling && page.Electrical.Frequency == 50.02f, "Stale power value");
                Click(Named("StopPower"));
                WaitUntil(() => !page.IsPolling, "Power read did not stop");
                var count = page.PowerCount;
                Pump(340);
                Check(page.PowerCount == count && page.CanOperate, "Timer continued");
                Execute(page.DisconnectCommand);
                window.Width = 1420; window.Height = 908; shell.Dark = false;
                return trace;
            }
            finally
            {
                Await(window.CloseDocumentsAsync());
                Await(host.StopServerAsync());
            }
        }
        if (published) original = CapturePower(true);
        var current = CapturePower(false);
        if (original != null)
        {
            Check(original.Values.Length == 23 && original.Values.SequenceEqual(current.Values) &&
                original.Requests.SequenceEqual(current.Requests) && original.Responses.SequenceEqual(current.Responses),
                "DTSU comparison " + string.Join(",", original.Values) + " / " + string.Join(",", current.Values));
            if (baseline) File.WriteAllText("docs/baseline/published-delixi.json", JsonSerializer.Serialize(new
            {
                source = "DTSU6606 ReadElectricalParameters button, serial RTU over TCP loopback",
                layout = "Voltage ABC, current ABC, active/reactive/apparent power and power factor ABC+total, frequency",
                words = IndustrialPlcService.DelixiDemoWords,
                original,
                current
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("DTSU6606: original 23 values, complete RTU request and reply match.");
        }

        foreach (var key in new[] { "FormDTSU6606", "FormDcsNanJingAuto", "FormYuDianAIBus" })
        {
            var vm = window.OpenDevice(key);
            try
            {
                Await(vm.StartDemoAsync());
                Check(vm.IsConnected && vm.IsSimulating && vm.IsMonitoring && vm.Tags.Count == 2 && !vm.UsingCom && vm.Tags.All(x => x.Error.Length == 0), key + " F5 " + vm.LastAction);
                Execute(vm.StopTableCommand);
                Execute(vm.StopSimulationCommand);
                if (vm.IsDelixi)
                {
                    Execute(vm.ReadPowerCommand);
                    Check(vm.PowerCount == 1 && vm.Electrical!.Frequency == 49.98f, vm.LastAction);
                }
                if (vm.IsAiBus)
                {
                    vm.Address = "0"; vm.Length = "1"; vm.WriteValue = "258";
                    Execute(vm.WriteCommand);
                    vm.Length = "4";
                    Execute(vm.ReadCommand);
                    Check(vm.Result == "248, 258, 0, 258", vm.LastAction);
                    vm.SelectedTab = 0;
                    vm.ShowClientTraceCommand.Execute(null);
                    Capture("aibus-packets");
                }
                if (vm.IsNanjingDcs)
                {
                    vm.Address = "0"; vm.WriteValue = "-2000";
                    Execute(vm.WriteCommand);
                    Execute(vm.DisconnectCommand);
                    Execute(vm.ConnectCommand);
                    Execute(vm.ReadCommand);
                    Check(vm.Result == "-2000", "DCS word zero after reconnect " + vm.LastAction);
                }
            }
            finally { Await(window.CloseDocumentsAsync()); }
        }
        Console.WriteLine("DTSU, DCS and AIBUS demos, timed reading, AIBUS PV/SV, DCS reconnect passed.");
    }
}
