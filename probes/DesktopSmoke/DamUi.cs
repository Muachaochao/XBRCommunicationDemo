using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;
using Xbr.Desktop.Views;

internal static partial class Program
{
    private static void CheckDam(WorkspaceViewModel shell, bool published, bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        const string form = "FormDAM3601";
        var words = Enumerable.Range(0, 128).Select(i => (short)((i - 29) * 19)).ToArray();
        words[0] = 0;
        words[1] = 2047;
        words[2] = 2048;
        words[3] = 4095;
        words[4] = unchecked((short)0xF286);
        words[119] = 288;
        words[120] = -17;
        words[127] = -321;
        float[] expected = words.Select(s => (short)(s << 4) / 256f).ToArray();
        Check(expected[2] == -128f && expected[3] == -.0625f && expected[127] == -20.0625f, "Test data");
        string fields = "[" + string.Join(",", words) + "]";
        UiTrace? original = null;
        UiTrace CapturePage(bool classic, bool zero)
        {
            var host = new IndustrialPlcService();
            var port = FreePort();
            try
            {
                Await(host.StartServerAsync(PlcDrivers.Find(form), port));
                Await(host.Simulator.WriteLocalAsync("x=4;0", "Int16", fields));
                if (classic)
                {
                    var raw = CaptureOriginal(0, form, port);
                    return PowerTranscript(host, raw.Values) with { Presets = raw.Presets };
                }
                var page = window.OpenDevice(form);
                page.ShowLog = false;
                Check(page.UsingCom && page.IsDam && page.Station == "1" && page.AddressZero && !page.StringReverse &&
                    page.BaudRate == "9600" && page.FormatIndex == 2 && page.Port == "502", "DAM defaults");
                page.Host = "127.0.0.1";
                page.SerialKindIndex = 1;
                page.Port = port.ToString();
                page.AddressZero = zero;
                page.ReceiveTimeout = "1200";
                Execute(page.ConnectCommand);
                Pump(350);
                Check(page.IsConnected && page.SelectedTab == 0 && page.TemperatureCells.Length == 128 && !page.HasTemperature, page.LastAction);
                Click(Named("ReadDam"));
                WaitUntil(() => !page.IsBusy, "Single sweep");
                Check(!page.HasError && page.TemperatureCount == 1 && page.TemperatureCells.Select(c => c.Current!.Value).SequenceEqual(expected), page.LastAction);
                Check(page.TemperatureCells[0].Address == (zero ? "x=4;0" : "x=4;1") &&
                    page.TemperatureCells[127].Address == (zero ? "x=4;127" : "x=4;128") && page.TemperatureTable.Split('\n').Length == 129, "Register offset and table");
                var sample = PowerTranscript(host, page.TemperatureCells.Select(c => c.Display).ToArray()) with
                { Presets = [page.Station, page.FormatIndex.ToString(), page.AddressZero.ToString(), page.StringReverse.ToString()] };
                if (!zero) return sample;
                Check(page.TemperatureCells[2].Current == -128 && page.TemperatureCells[119].Current == 18 && page.TemperatureCells[120].Current == -1.0625f,
                    "Sign and split boundary");
                page.ShowLog = false;
                window.MouseMove(new Point(408, 42));
                Capture("dam-channels");
                window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(330);
                var scroll = (ScrollViewer)Named("BodyScroll");
                var channels = Named("DamChannels");
                var buttons = channels.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is TemperatureCell).ToArray();
                var points = buttons.Select(b => b.TranslatePoint(default, channels)!.Value).ToArray();
                Check(buttons.Length == 128 && points.Select(p => p.Y).Distinct().Count() == 16 &&
                    points.Select(p => p.X).Distinct().Count() == 8, $"16 by 8, buttons {buttons.Length}");
                Check(scroll.Extent.Width < scroll.Viewport.Width + 2, $"Temperature layout {scroll.Extent} vs {scroll.Viewport}");
                Capture("dam-small");
                Click(Named("DamFocus"));
                Pump(320);
                var lastCell = buttons[^1].TranslatePoint(new Point(0, buttons[^1].Bounds.Height), scroll);
                window.MouseMove(new Point(408, 42));
                Capture("dam-overview");
                Check(page.ExpandCurve && scroll.Extent.Height <= scroll.Viewport.Height + 1 &&
                    lastCell.HasValue && lastCell.Value.Y <= scroll.Viewport.Height, $"Thermal overview {lastCell} {scroll.Extent} vs {scroll.Viewport}");
                Shortcut(Avalonia.Input.PhysicalKey.F11, Avalonia.Input.RawInputModifiers.None);
                Check(!page.ExpandCurve, "Close overview");
                buttons[^1].BringIntoView();
                Click(buttons[^1]);
                Check(page.ThermalTrend && page.SelectedChannel == 128 && page.TemperaturePlot?.Traces[0].Values[0] == -20.0625d, "Selected channel");
                Named("StartDam").BringIntoView();
                page.ThermalInterval = "0";
                Click(Named("StartDam"));
                Check(page.HasError && !page.IsPolling, "Reject invalid period");
                Await(host.Simulator.WriteLocalAsync("x=4;127", "Int16", "480"));
                page.ThermalInterval = "600";
                Click(Named("StartDam"));
                WaitUntil(() => page.TemperatureCount >= 3, "Automatic temperature refresh " + page.LastAction);
                Check(page.TemperatureCells[^1].Current == 30 && page.IsPolling && page.ReadingThermal && !page.CanOperate, page.LastAction);
                Click(Named("StopDam"));
                WaitUntil(() => !page.IsPolling, "Stop temperature timer");
                var count = page.TemperatureCount;
                Pump(680);
                Check(page.CanOperate && page.TemperatureCount == count && page.TemperaturePlot?.Labels.Length == count, "Stop timer and trend");
                Capture("dam-trend");
                Click(Named("SigThermal1"));
                Check(page.ThermalTable && ((DataGrid)Named("DamGrid")).ItemsSource.Cast<object>().Count() == 128, "Table");
                var previous = page.TemperatureTable;
                Await(host.StopServerAsync());
                Execute(page.ReadTemperaturesCommand);
                Check(page.HasError && page.TemperatureTable == previous && page.TemperatureCount == count &&
                    page.TemperatureTime.Contains("失败"), "Preserve last successful values");
                Execute(page.DisconnectCommand);
                window.Width = 1420; window.Height = 908; shell.Dark = false;
                return sample;
            }
            finally
            {
                Await(window.CloseDocumentsAsync());
                Await(host.StopServerAsync());
            }
        }
        if (published) original = CapturePage(true, true);
        var current = CapturePage(false, true);
        var oneBased = CapturePage(false, false);
        Check(current.Requests.Length == 2 && current.Responses.Length == 2 && current.Requests[0].StartsWith("010400000078") &&
            current.Requests[1].StartsWith("010400780008") && oneBased.Values.SequenceEqual(current.Values) &&
            oneBased.Requests.SequenceEqual(current.Requests) && oneBased.Responses.SequenceEqual(current.Responses), "DAM RTU requests or base");
        if (original != null)
        {
            Check(original.Presets!.SequenceEqual(current.Presets!) && original.Values.SequenceEqual(["128", "0", "1"]), "Unrecognized installed DAM behavior");
            Check(original.Requests.Length == 1 && original.Responses.Length == 1 && original.Requests[0] == current.Requests[0] &&
                original.Responses[0] == current.Responses[0], "Installed first block");
            if (baseline) File.WriteAllText("docs/baseline/published-dam3601.json", JsonSerializer.Serialize(new
            {
                source = "HSL 13.0.4 DAM3601 temperature button over serial RTU through isolated TCP",
                originalOutcome = "Original window creates 128 fields, fills 0 and shows 1 error dialog after the first 120 words.",
                comparison = "Identical first request/response. XBR also sends a second request for the final 8 words, verifies all 128 values at 0-based and 1-based display offsets using the low 12 bits signed, 1/16 C.",
                words,
                original,
                current,
                oneBased
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        var demo = window.OpenDevice(form);
        Await(demo.StartDemoAsync());
        WaitUntil(() => demo.TemperatureCount > 1 || demo.HasError, "DAM F5");
        Check(demo.ReadingThermal && demo.IsSimulating && !demo.UsingCom && !demo.HasError, demo.LastAction);
        Await(window.CloseDocumentsAsync());
        Check(!demo.IsConnected && !demo.IsServerRunning && !demo.IsSimulating && !demo.IsPolling, "Shutdown DAM");
        Console.WriteLine("DAM3601: original first 120 words, 8-word completion, 128 x 2 temperature checks, 16x8 view, detail, table, timer, disconnect and F5. Reference = " + published);
    }
}
