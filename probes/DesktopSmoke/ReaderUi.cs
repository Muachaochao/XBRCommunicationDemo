using System.Text.Json;
using Avalonia.Controls;
using Avalonia;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckReaders(WorkspaceViewModel shell, bool published, bool baseline)
    {
        var comparison = new List<object>();
        foreach (string form in new[] { "FormKeyenceSR2000", "FormKeyenceDLEN1" })
        {
            bool sensor = form == "FormKeyenceDLEN1";
            UiTrace CaptureReader(bool classic)
            {
                var host = new ReaderSimulator();
                var port = FreePort();
                try
                {
                    Await(host.StartAsync(sensor, port));
                    UiTrace Trace(string[] values, string[]? preset)
                    {
                        var all = host.Snapshot().Exchanges;
                        Check(all.Length == values.Length && all.All(frame => frame.RequestHex.EndsWith(sensor ? "0D0A" : "0D")),
                            "Reader framing: " + form + " actions " + values.Length + " frames " + all.Length);
                        return new(values, all.Select(x => x.RequestHex).ToArray(), all.Select(x => x.ResponseHex).ToArray(), preset);
                    }
                    if (classic)
                    {
                        var capture = CaptureOriginal(0, form, port);
                        return Trace(capture.Values, capture.Presets);
                    }

                    var page = window.OpenDevice(form);
                    string[] defaults = [page.Port, page.ReaderInput];
                    Check(page.IsReader && page.Port == "7000" && page.ReaderInput == (sensor ? "SR,00,000" : "KEYENCE"), "Reader defaults " + form);
                    page.Host = "127.0.0.1";
                    page.Port = port.ToString();
                    Execute(page.ConnectCommand);
                    Check(page.IsConnected && !page.HasError && page.CanOperate, page.LastAction);
                    Pump(200);
                    var values = new List<string>();
                    void RunAction(string action)
                    {
                        var count = page.ReaderHistoryRows.Count;
                        Click(Named("Reader" + action + "Button"));
                        WaitUntil(() => !page.IsBusy, action);
                        Check(!page.HasError && page.ReaderHistoryRows.Count == count + 1, action + ": " + page.LastAction);
                        Check(page.ReaderCode.Contains("keyence.") && page.ReaderCode.Contains(port.ToString()), page.ReaderCode);
                        values.Add(action is "Reset" or "LightOn" or "LightOff" or "Lock" or "Unlock" ?
                            page.ReaderCode.Split("var result = keyence.").Last().Split('(')[0] : page.Result.Replace("\r\n", "\n"));
                    }
                    if (sensor)
                    {
                        foreach (string command in new[] { page.ReaderInput, "SW,02,010,-0000123", "SR 02 010", "SR,00,000" })
                        {
                            page.ReaderInput = command;
                            RunAction("Custom");
                        }
                        Check(values[2] == "02\n010\n-0000123" && values[0] == values[3] && page.ReaderValues.Length == 3, "Sensor state " + string.Join("|", values));
                    }
                    else
                    {
                        foreach (var action in new[] { "Custom", "Scan", "Version", "CommandState", "ErrorState", "Record", "LightOn", "LightOff", "Lock", "Unlock", "Reset", "Record" })
                        {
                            RunAction(action);
                            if (action is "LightOn" or "LightOff") Check(host.Snapshot().Light == (action == "LightOn"), action);
                            if (action is "Lock" or "Unlock") Check(host.Snapshot().Locked == (action == "Lock"), action);
                            if (action == "Record" && values.Count == 6)
                            {
                                Check(page.ReaderValues.Length == 5 && page.ReaderValues[0].Value == "1", page.Result);
                                Capture("sr2000");
                            }
                        }
                        Check(values[1] == "XBR260001" && page.ReaderValues[0].Value == "0", "Reader scan or reset");
                    }
                    var trace = Trace(values.ToArray(), defaults);
                    page.ReaderTab = 2; Pump(280);
                    WaitUntil(() => { page.RefreshReader(); return page.ReaderFrames.Length >= 2 * values.Count; },
                        "Missing reader log. " + page.ReaderTrafficLabel);
                    var frames = page.ReaderFrames.Reverse().ToArray();
                    for (int i = 0; i < values.Count; i++)
                    {
                        Check(frames[2 * i].IsTx && !frames[2 * i + 1].IsTx &&
                            frames[2 * i].Content.Replace(" ", "") == trace.Requests[i] &&
                            frames[2 * i + 1].Content.Replace(" ", "") == trace.Responses[i], "Wire trace mismatch " + frames[2 * i].Content);
                    }
                    if (!sensor) Capture("sr2000-wire");
                    page.ReaderTab = 0;
                    window.Width = 1000; window.Height = 700; shell.Dark = sensor; Pump(280);
                    var scroll = (ScrollViewer)Named("BodyScroll");
                    Check(scroll.Extent.Width <= scroll.Viewport.Width + 2, "Reader overflow");
                    var result = Named("ReaderResultPanel");
                    Check(result.TranslatePoint(new Point(0, result.Bounds.Height), scroll)!.Value.Y <= scroll.Viewport.Height + 2,
                        "Small result panel falls below the viewport");
                    Capture(sensor ? "dlen1-small" : "sr2000-small");
                    window.Width = 1420; window.Height = 908; shell.Dark = false; Pump(150);
                    page.ReaderInput = "BAD";
                    Await(page.ExecuteReaderCommand.ExecuteAsync("Custom"));
                    Check(page.HasError && page.ReaderValues.Length == 0 && page.ReaderDuration == "—", page.LastAction);
                    var total = host.Snapshot().Count;
                    page.ReaderInput = "ABC\r\n";
                    Await(page.ExecuteReaderCommand.ExecuteAsync("Custom"));
                    Check(page.HasError && host.Snapshot().Count == total, "Embedded newline sent");
                    page.ReaderInput = page.ReaderDefault;
                    Await(page.ExecuteReaderCommand.ExecuteAsync("Custom"));
                    Check(!page.HasError, page.LastAction);
                    Execute(page.DisconnectCommand); Execute(page.ConnectCommand);
                    Check(!page.HasError && page.ReaderHistoryRows.Count == 0 && page.ReaderFrames.Length == 0, "Reconnect " + page.LastAction);
                    return trace;
                }
                finally
                {
                    Await(window.CloseDocumentsAsync());
                    Await(host.StopAsync());
                }
            }

            var original = published ? CaptureReader(true) : null;
            var current = CaptureReader(false);
            if (original != null)
            {
                string Normalize(string input) => input.StartsWith('[') && input.EndsWith(']') ?
                    input[1..^1].Replace(", ", ",") : input.Replace(", ", ",");
                Check(original.Presets!.SequenceEqual(current.Presets!) &&
                    original.Values.Select(Normalize).SequenceEqual(current.Values.Select(Normalize)) &&
                    original.Requests.SequenceEqual(current.Requests) && original.Responses.SequenceEqual(current.Responses),
                    "Original reader " + JsonSerializer.Serialize(original.Values) + " vs " + JsonSerializer.Serialize(current.Values));
                comparison.Add(new { form, original, current });
                Console.WriteLine($"{form} published EXE: {current.Values.Length} operations, {current.Requests.Length} requests and replies match.");
            }

            var demo = window.OpenDevice(form);
            try
            {
                Await(demo.StartDemoAsync());
                Check(!demo.HasError && demo.IsConnected && demo.IsServerRunning, demo.LastAction);
                demo.ReaderTab = 1; Pump(180);
                demo.ReaderSample = sensor ? "-122" : "XBR-DEMO-002";
                Click(Named("ApplyReaderSample"));
                Await(demo.ExecuteReaderCommand.ExecuteAsync(sensor ? "Custom" : "Scan"));
                Check(!demo.HasError && demo.ReaderValues.Last().Value == demo.ReaderSample && demo.ReaderExchanges.Length == 2,
                    "Change live sample " + demo.LastAction);
                if (sensor) Capture("dlen1-server");
                Execute(demo.StopServerCommand);
                Check(!demo.IsConnected && !demo.IsServerRunning, "Reader did not stop");
            }
            finally { Await(window.CloseDocumentsAsync()); }
        }
        if (published && baseline)
            File.WriteAllText("docs/baseline/published-readers.json", JsonSerializer.Serialize(new
            {
                source = "Original EXE controls and Avalonia headless clicks on separate local peers. Defaults, result fields, full request and response bytes.",
                comparison = "Strip matching record brackets and comma padding. For actions without a displayed result, compare the generated API call name, wire exchange and resulting simulator state.",
                results = comparison
            }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Readers: command state, sensor IDs, malformed input, live trace, F5 and reconnect passed.");
    }
}
