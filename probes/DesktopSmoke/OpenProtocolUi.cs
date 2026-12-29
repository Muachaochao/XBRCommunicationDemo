using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckOpenProtocol(WorkspaceViewModel shell, bool published, bool baseline)
    {
        const string client = "FormOpenProtocol", server = "FormOpenProtocolServer";
        string Params(OpenWorkspace vm)
        {
            string data = vm.Fields.ReplaceLineEndings("\n");
            if (vm.Mid == "82" && DateTime.TryParseExact(data, "yyyy-MM-dd:HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) data = "{clock}";
            return string.Join(":", vm.Mid, vm.Revision, vm.Station, vm.Spindle, data);
        }
        string[] Templates(OpenWorkspace op)
        {
            var result = new List<string>();
            var list = (ListBox)Named("OpPresetList");
            foreach (var option in op.Presets.ToArray())
            {
                list.SelectedItem = null;
                list.SelectedItem = option;
                Check(op.Selected == option, option.Display);
                result.Add(Params(op));
            }
            return result.ToArray();
        }
        void PressOp(string name, MainViewModel doc)
        {
            var element = Named(name);
            Check(element.IsEffectivelyEnabled, name + " disabled");
            element.BringIntoView();
            Click(element);
            WaitUntil(() => !doc.IsBusy, name + " busy");
            Check(!doc.HasError, doc.LastAction);
        }

        // The reference controller pushes dated 0061/0071 frames on its own timer.
        // Compare all stable, full request/response bytes, including leading spaces and final NUL.
        string[] Packets(byte[] stream, bool outbound)
        {
            List<string> result = [];
            int start = 0;
            while (start < stream.Length)
            {
                Check(stream.Length - start >= 20, "Short MID");
                var length = int.Parse(Encoding.ASCII.GetString(stream, start, 4));
                Check(length >= 20 && length + start < stream.Length && stream[start + length] == 0, "MID framing");
                var number = int.Parse(Encoding.ASCII.GetString(stream, start + 4, 4));
                if (!(outbound ? number is 62 or 72 or 9999 : number is 61 or 71 or 9999))
                    result.Add(Convert.ToHexString(stream.AsSpan(start, length + 1)));
                start += length + 1;
            }
            Console.WriteLine((outbound ? "Client " : "Device ") +
                string.Join(" ", result.Select(row => Encoding.ASCII.GetString(Convert.FromHexString(row), 4, 4))));
            return result.ToArray();
        }

        UiTrace RunExchange(bool original)
        {
            var listener = new OpenProtocolService();
            int port = FreePort();
            Await(listener.StartAsync(port));
            try
            {
                using var capture = new LocalFixtureCapture(port);
                string[] values, defaults;
                if (original)
                {
                    var reference = CaptureOriginal(0, client, capture.Port);
                    values = reference.Values;
                    defaults = reference.Presets!;
                }
                else
                {
                    var doc = window.OpenDevice(client);
                    Pump(250);
                    var op = doc.Tightening!;
                    defaults = [doc.Port, Params(op), op.ConnectRevision, op.AutomaticAck.ToString(), op.KeepAlive.ToString()];
                    var rows = Templates(op).ToList();
                    doc.Port = capture.Port.ToString();
                    PressOp("ConnectButton", doc);
                    Check(doc.IsConnected, doc.LastAction);
                    foreach (int mid in new[] { 10, 30 })
                    {
                        op.Selected = op.Presets.Single(x => x.Mid == mid);
                        Pump(50);
                        PressOp("OpSend", doc);
                        rows.Add(op.Cells.Last().Value);
                    }
                    PressOp("OpAlarmTab", doc);
                    PressOp("OpSubscribe", doc);
                    Check(op.AlarmSubscribed, doc.LastAction);
                    PressOp("OpUnsubscribe", doc);
                    Check(!op.AlarmSubscribed, doc.LastAction);
                    PressOp("DisconnectButton", doc);
                    values = rows.ToArray();
                    Await(window.CloseDocumentsAsync());
                }
                Await(capture.Completed);
                return new(values, Packets(capture.Requests, true), Packets(capture.Responses, false), defaults);
            }
            finally { Await(listener.StopAsync()); }
        }

        void Equal(string[] expected, string[] actual, string label)
        {
            Check(expected.SequenceEqual(actual), label + " mismatch " + string.Join(", ",
                expected.Zip(actual, (a, b) => a == b ? null : a + " vs " + b).Where(s => s != null).Take(3)) +
                $" ({expected.Length} vs {actual.Length})");
        }
        var original = published ? RunExchange(true) : null;
        var desktop = RunExchange(false);
        Check(desktop.Values.Length == 39 && desktop.Requests.Length >= 6 && desktop.Responses.Length >= 6, "Open Protocol trace");
        if (original != null)
        {
            Equal(original.Presets!, desktop.Presets!, "Controller defaults");
            Equal(original.Values, desktop.Values, "Client MID templates and read values");
            Equal(original.Requests, desktop.Requests, "Client messages");
            Equal(original.Responses, desktop.Responses, "Server messages");
        }

        var originalServer = published ? CaptureOriginal(0, server, FreePort()) : null;
        var instance = window.OpenDevice(server);
        Pump(250);
        var workspace = instance.Tightening!;
        Check(workspace.Tab == 4 && instance.SelectedTab == 4, "Wrong server tab");
        string[] serverDefaults = [instance.ServerPort, Params(workspace)];
        var templates = Templates(workspace);
        Check(templates.Length == 31, "Publisher templates");
        if (originalServer != null)
        {
            Equal(originalServer.Presets!, serverDefaults, "Publisher defaults");
            Equal(originalServer.Values, templates, "Publisher templates");
        }
        Await(window.CloseDocumentsAsync());

        var live = window.OpenDevice(client);
        var tool = live.Tightening!;
        try
        {
            Await(live.StartDemoAsync());
            void Hit(string name) => PressOp(name, live);
            Check(live.IsConnected && live.IsServerRunning && tool.Cells.Last().Value == "001002", live.LastAction);
            Pump(380);
            Capture("open-protocol");
            Hit("OpHex");
            Check(tool.Display == 2 && tool.Raw.StartsWith("30 30 32 39"), tool.Raw);
            Hit("OpParsed");
            Hit("OpAlarmTab");
            Hit("OpSubscribe");
            Check(tool.AlarmSubscribed && tool.Tab == 2, live.LastAction);
            WaitUntil(() => tool.Service.Snapshot().Alarms.Any(row => row.Code == "E404"), "No 0071 from fixture");
            WaitUntil(() => tool.Alarms.Length > 0, "UI did not receive MID 0071");
            Console.WriteLine($"0071 fixture {tool.Service.Snapshot().Alarms.Length} / page {tool.Alarms.Length}");
            Check(tool.Alarms.Any(row => row.Code == "E404"), "No 0071 on screen");
            Hit("OpServerTab");
            tool.Selected = tool.Presets.Single(x => x.Mid == 76);
            Pump(220);
            Hit("OpPublish");
            WaitUntil(() => tool.Alarms.Any(row => row.Number == "0076"), "No 0076");
            Check(tool.Traffic.Any(t => t.Direction == "RX") && tool.Traffic.Any(t => t.Direction == "TX"), tool.Listener);
            Capture("open-server");
            Hit("OpAlarmTab");
            Check(tool.Alarms.Any(a => a is { Number: "0076", Status: "1", Code: "E404" }), "0076 decoder");
            Hit("OpUnsubscribe");
            Hit("OpAck");
            Check(tool.Asking, "No explicit confirmation for MID 78");
            Hit("OpAckCancel");
            Check(!tool.Asking && !tool.Traffic.Any(x => x.Number == "0078"), "Cancel sent a command");
            Hit("OpAck");
            Hit("OpAckConfirm");
            Check(tool.Current?.ConfirmedAt != null && !Named("OpAck").IsEffectivelyEnabled &&
                tool.Traffic.Count(x => x.Number == "0078" && x.Direction == "RX") == 1, "Remote confirm state");
            Capture("open-alarms");
            Hit("OpSubTab");
            tool.Filter = "0061";
            WaitUntil(() => tool.Subscriptions.Length == 1 && tool.Cells.Length == 23, "0061 fields");
            Capture("open-subscriptions");
            Hit("OpPause");
            var before = tool.Subscription!.Count;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 2300) Pump(60);
            Check(tool.Pause && tool.Subscription!.Count == before, "Freeze did not retain value");
            Hit("OpPause");
            Check(!tool.Pause && tool.Subscription!.Count > before, "Resume did not show latest value");
            Hit("OpParseTab");
            Hit("OpRuleExample");
            Check(tool.Editors.Count == 2 && tool.Reads == 1, "Alarm commands replaced last read");
            tool.Editors[1].Name = "已登记参数集";
            Hit("OpRuleSave");
            Check(tool.Rules.Count == 1, "No Open Protocol rule");
            Capture("open-rule-editor");
            Hit("OpReadTab");
            Check(tool.Cells.Last().Name == "已登记参数集", "Custom layout not applied");
            var snapshot = live.Snapshot(Guid.NewGuid().ToString("N"), "联调:拧紧工具");
            var restored = new MainViewModel(live.Page);
            restored.Restore(snapshot);
            Check(!restored.IsConnected && restored.Tightening!.Rules.Single().Fields.Last().Name == "已登记参数集",
                "Custom layout restore");
            Await(restored.CloseAsync());
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(420);
            var body = (ScrollViewer)Named("BodyScroll");
            void Fits() => Check(body.Extent.Width < body.Viewport.Width + 2, $"Open tab {tool.Tab}: {body.Extent} vs {body.Viewport}");
            Fits();
            var resultGrid = (DataGrid)Named("OpDataRows");
            double y = resultGrid.TranslatePoint(default, body)!.Value.Y;
            Check(y + 105 < body.Viewport.Height + 1, $"Two answer rows are not visible: {y}/{body.Viewport.Height}");
            Capture("open-small");
            for (int i = 1; i < 6; i++) { tool.Tab = i; Pump(160); Fits(); }
            tool.Tab = 4;
            Pump(160);
            Hit("OpStop");
            Check(!live.IsServerRunning && !live.IsConnected, "Listener release");
        }
        finally { Await(window.CloseDocumentsAsync()); }

        if (baseline && original != null && originalServer != null)
            File.WriteAllText("docs/baseline/published-open-protocol.json", JsonSerializer.Serialize(new
            {
                source = "Installed HSL 13.0.4 WinForms client and native Avalonia client, loopback HSL server",
                comparison = "Exact NUL-terminated frames except independent timed pushes 0061/0071, ACK 0062/0072 and keepalive 9999. Template 0082 checked as local clock format.",
                classic = original,
                avalonia = desktop,
                originalServerDefaults = originalServer.Presets,
                serverDefaults,
                originalServerTemplates = originalServer.Values,
                templates
            }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Open Protocol UI: {desktop.Requests.Length}/{desktop.Responses.Length} frames, 37/31 templates, 0061, 0071/0076, pause, parser, 1000x700. Reference = {published}.");
    }
}
