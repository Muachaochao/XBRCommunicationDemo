using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckInstalledJournal(bool baseline)
    {
        var original = CaptureOriginal(0, "FormLogRender");
        var events = new JournalBuffer();
        var monitor = new ActivityViewModel(events);
        var observed = new List<string>();
        var defaults = new[] { monitor.Levels[monitor.Degree], monitor.Paused.ToString() };
        using var source = events.CreateFeed(1, "fixture");
        var scenarios = DeviceUiStep.JournalCases().ToArray();
        var stream = new MemoryStream();
        var existing = Encoding.UTF8.GetBytes("existing entry\r\n");
        stream.Write(existing);
        stream.Position = 0;
        try
        {
            monitor.View = 1;
            monitor.StartFile(stream, "memory.log");
            foreach (var step in scenarios)
            {
                monitor.Degree = Array.IndexOf(monitor.Levels, step.Threshold);
                monitor.Regex = true;
                monitor.Search = step.Pattern;
                monitor.Paused = step.Pause;
                source.Message(step.Event, Enum.Parse<JournalSeverity>(step.Level));
                monitor.Refresh();
                observed.Add($"{step.Event}|{monitor.Entries.Any(e => e.Text == step.Event)}");
            }
            Execute(monitor.StopFileCommand);
            string text = Encoding.UTF8.GetString(stream.ToArray());
            Check(text.StartsWith("existing entry\r\n", StringComparison.Ordinal), "File output must append");
            string[] actual = observed.Select((v, i) => v + "|" + text.Contains(scenarios[i].Event)).ToArray();
            Check(original.Presets!.SequenceEqual(defaults), "Original journal defaults");
            Check(original.Values.SequenceEqual(actual), "Journal differences: " + string.Join(",", actual));
            monitor.Search = "";
            Check(!monitor.Entries.Any(e => e.Text == "XBR-LOG-11"), "Paused event was backfilled");
            if (baseline)
                File.WriteAllText("docs/baseline/published-journal.json", JsonSerializer.Serialize(new
                {
                    source = "HSL 13.0.4 FormLogRender linked to HSL LogNetSingle. Real filter button and render callback. An in-memory UTF-8 stream substitutes for the file picker.",
                    scope = "Compared severity, case-sensitive regular expressions, pause and append. Each result lists ID, visible in UI, written to file.",
                    original.Presets,
                    defaults,
                    rows = scenarios.Select((v, i) => new { v.Threshold, v.Level, v.Pattern, v.Pause, v.Event, original = original.Values[i], current = actual[i] })
                }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Log renderer: {actual.Length} installed decisions and append verified.");
        }
        finally { Await(monitor.DisposeAsync().AsTask()); }
    }

    private static void CheckActivity(WorkspaceViewModel shell, bool baseline)
    {
        int checks = 0;
        void Test(bool ok, string message) { Check(ok, message); checks++; }
        void Press(string name)
        {
            var control = Named(name);
            control.BringIntoView();
            Pump(100);
            Test(control.IsEffectivelyEnabled, name + " disabled");
            Click(control);
            Pump(120);
        }
        void CaptureActivity(string name)
        {
            window.MouseMove(new Avalonia.Point(475, 33));
            Pump(260);
            Capture(name);
        }
        void Fit()
        {
            Pump(300);
            var pane = window.GetVisualDescendants().OfType<Xbr.Desktop.Views.ActivityView>().Single(v => v.IsEffectivelyVisible);
            var scroll = (ScrollViewer)Named("MonitorScroll");
            Test(scroll.Extent.Width <= scroll.Viewport.Width + 1 && scroll.Extent.Height <= scroll.Viewport.Height + 1, "Monitor scroll " + scroll.Extent + " / " + scroll.Viewport);
            foreach (var button in pane.GetVisualDescendants().OfType<TKCode.Arc.Button>().Where(b => b.IsEffectivelyVisible && b.Name?.Length > 0))
            {
                var pos = button.TranslatePoint(default, pane)!.Value;
                Test(pos.X >= -1 && pos.Y >= -1 && pos.X + button.Bounds.Width <= pane.Bounds.Width + 1 &&
                    pos.Y + button.Bounds.Height <= pane.Bounds.Height + 1, $"{button.Name} clipped {pos} {button.Bounds} / {pane.Bounds}");
            }
        }
        MainViewModel Demo(string form)
        {
            var doc = window.OpenDevice(form);
            Await(doc.StartDemoAsync());
            Test(doc.IsConnected && doc.IsMonitoring && doc.TraceRecording && doc.IsServerRunning, doc.LastAction);
            return doc;
        }
        try
        {
            Shortcut(PhysicalKey.F7, RawInputModifiers.None);
            var center = window.ActivityMonitor!;
            Test(center is { Empty: true, Activity: true }, "F7 no documents");
            Fit();
            CaptureActivity("activity-empty");
            Press("MonitorEmpty");
            WaitUntil(() => shell.ActiveSession is { IsMonitoring: true, IsBusy: false }, "Demo from monitor");
            var first = shell.ActiveSession!;
            var second = Demo("FormModbus");
            var plc = Demo("FormSiemensS1200");
            var idle = window.OpenDevice("FormMelsecBinary");
            Test(first.Port != second.Port && shell.DocumentCount == 4 && shell.ConnectedCount == 3 && shell.MonitoringCount == 3, "Separate instances");
            Shortcut(PhysicalKey.Tab);
            Test(shell.ActiveSession == first, "Next device wraps around");
            Shortcut(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
            Test(shell.ActiveSession == idle, "Previous device wraps around");
            Press("ConnectionCountButton");
            WaitUntil(() => center.Documents.Length == 3, "Connected docs");
            Test(center.Mode == 1 && center.Documents.All(d => d.Session.IsConnected), "Connected filter");
            Press("ActivityFilter0");
            Test(center.Documents.Length == 4, "All docs filter");
            var one = center.Documents.Single(d => d.Session == first);
            var two = center.Documents.Single(d => d.Session == second);
            Test(one.Title != two.Title && one.Endpoint != two.Endpoint, "Same protocol different titles");
            center.Query = second.Port;
            Test(center.Documents.Length == 1 && center.Selected == two, "Port lookup");
            Press("ActiveOpenSelected");
            Test(shell.ActiveSession == second && plc.IsMonitoring && first.IsMonitoring, "Reveal device without reconnect");
            Execute(second.StopTableCommand);
            first.RecordFrames = true;
            Execute(first.StopTableCommand);
            Press("MonitoringCountButton");
            Test(center.Mode == 2 && center.Documents is [{ Session: var only }] && only == plc, "Monitoring filter");
            Press("ActiveOpenSelected");
            Test(shell.ActiveSession == plc && plc.IsMonitoring, "Open active acquisition");
            first.Address = "120"; first.DataType = "Int16"; first.InputLength = "0";
            Execute(first.ReadCommand);
            Test(first.HasError, "Expected invalid length");
            Press("DocumentCountButton");
            WaitUntil(() => center.Mode == 0 && center.Documents.Length == 4 && center.Documents.Any(d => d.Problem), "Live error filter");
            Press("ActivityFilter4");
            Test(center.Documents.Length == 1 && center.Selected == one, "Error selection");
            Press("ActivityFilter0");
            center.Selected = one;
            Fit();
            CaptureActivity("activity");
            Press("ActiveShowSource");
            Test(center.Journal && center.Source?.Id == one.Id, "Journal source");
            first.InputLength = "1";
            Execute(plc.StopTableCommand);
            Press("ActiveClear");
            var stream = new MemoryStream();
            center.StartFile(stream, "loopback.log");
            first.WriteValue = "1467";
            Execute(first.WriteCommand);
            Execute(first.ReadCommand);
            Test(first.Result == "1467" && !first.HasError, "Endpoint write and read");
            WaitUntil(() => center.Entries.Count(r => r.Origin == "客户端" && r.Direction == "RX") >= 2, "Client RX capture");
            WaitUntil(() => center.Entries.Count(r => r.Origin == "服务端" && r.Direction == "RX") >= 2, "Server RX capture");
            center.Refresh();
            var all = center.Entries;
            Test(all.All(r => r.DeviceId == one.Id), "Wrong device in filtered rows");
            var requests = all.Where(r => r.Origin == "客户端" && r.Direction == "TX").Select(r => r.Text).Order().ToArray();
            var responses = all.Where(r => r.Origin == "客户端" && r.Direction == "RX").Select(r => r.Text).Order().ToArray();
            var serverRx = all.Where(r => r.Origin == "服务端" && r.Direction == "RX").Select(r => r.Text).Order().ToArray();
            var serverTx = all.Where(r => r.Origin == "服务端" && r.Direction == "TX").Select(r => r.Text).Order().ToArray();
            Test(requests.Length >= 2 && requests.SequenceEqual(serverRx) && responses.Length >= 2 && responses.SequenceEqual(serverTx),
                "TX/RX bytes: " + string.Join("|", requests) + " / " + string.Join("|", serverRx) + " :: " + string.Join("|", responses) + " / " + string.Join("|", serverTx));
            Fit();
            CaptureActivity("journal");
            var stamps = Named("ActivityLogs").GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == center.Entries[0].Time).ToArray();
            Test(stamps.Length > 0 && stamps.All(t => t.Bounds.Height <= 26 && t.TextWrapping == Avalonia.Media.TextWrapping.NoWrap), "Multiline timestamps");
            Press("ActivityDirection1");
            Test(center.Entries.Length > 0 && center.Entries.All(r => r.Direction == "TX"), "TX filter");
            Press("ActivityDirection2");
            Test(center.Entries.Length > 0 && center.Entries.All(r => r.Direction == "RX"), "RX filter");
            Press("ActivityDirection0");
            Press("JournalPattern");
            center.Search = "(";
            Test(center.Invalid && center.NoEntries, "Invalid regex");
            center.Search = "^.*(05 BB|1467)";
            Test(!center.Invalid && center.Entries.Length > 0 && center.Entries.Length < all.Length, "Regex filter");
            center.Degree = 1;
            Test(center.Entries.Length > 0 && center.Entries.All(r => r.Level <= JournalSeverity.INFO), "Degree filter");
            center.Search = ""; center.Degree = 0;
            var pinned = center.Entries[^1];
            center.Current = pinned;
            Execute(first.ReadCommand);
            WaitUntil(() => center.Entries.Length > all.Length, "New frame");
            Test(!center.Follow && center.Current == pinned, "Preserve selection");
            center.Follow = true;
            Press("JournalPause");
            var frozen = center.Entries;
            first.InputLength = "0";
            Execute(first.ReadCommand);
            Pump(400);
            Test(first.HasError && center.Entries == frozen && center.Paused, "Pause");
            Press("JournalPause");
            Pump(300);
            Test(!center.Entries.Any(e => e.IsError), "Paused events must be skipped");
            Press("ActiveStopFile");
            WaitUntil(() => center.CanSave && !center.Writing, "Stop log");
            var stored = Encoding.UTF8.GetString(stream.ToArray());
            Test(stored.Contains("1467") && stored.Contains("客户端") && !stored.Contains("读取长度必须"), "Writer scope");
            Execute(first.ReadCommand);
            WaitUntil(() => center.Entries.Any(e => e.IsError), "Resume");
            Test(center.VisibleText().Contains("读取长度必须"), "Resumed entries");
            first.InputLength = "1";
            center.Current = center.Entries.First(r => r.DeviceId == one.Id);
            Press("ActiveOpenSource");
            Test(shell.ActiveSession == first, "Locate frame owner");
            Shortcut(PhysicalKey.L);
            Test(center.Journal && center.Source?.Id == 0, "Ctrl+L");
            Press("ActiveClearFilters");
            Press("MonitorTab0");
            center.Selected = two;
            Press("ActiveToggleCapture");
            Test(!second.TraceRecording && first.TraceRecording, "Recording controls isolated");
            Press("ActiveToggleCapture");
            Test(second.TraceRecording, "Restore trace");
            window.Width = 1000; window.Height = 700; shell.Dark = true;
            Fit(); CaptureActivity("activity-small");
            Press("ActiveShowSource");
            Press("ActiveClearFilters");
            Fit(); CaptureActivity("journal-small");
            Press("MonitorTab0");
            center.Selected = two;
            Press("ActiveDuplicate");
            var copied = shell.ActiveSession;
            Test(copied != null && copied != second && !copied.IsConnected && !copied.IsMonitoring && !copied.IsServerRunning &&
                copied.BookmarkId == null && copied.Port == second.Port && copied.Tags.Count == second.Tags.Count && copied.Tags[0] != second.Tags[0], "Copy only parameters");
            Press("DocumentCountButton");
            Test(center.Selected?.Session == copied, $"Select active copy {center.Selected?.Title}, visible {center.Documents.Length}, query {center.Query}, current {shell.ActiveSession?.DisplayName}, expected {copied?.DisplayName}");
            Press("ActiveAskClose");
            Press("ActiveCancelClose");
            Test(shell.DocumentCount == 5, "Dismiss close");
            Press("ActiveAskClose");
            Press("ActiveCloseOne");
            WaitUntil(() => shell.DocumentCount == 4, "Close active copy");
            Test(first.IsConnected && second.IsConnected, "Close isolated");
            shell.LockLayout = true;
            Shortcut(PhysicalKey.W);
            WaitUntil(() => window.ActivityMonitor == null, "Release monitor");
            Test(shell.DocumentCount == 4 && shell.LockLayout && first.IsConnected, "Closing monitor does not disconnect");
            Execute(first.ReadCommand);
            Test(first.Result == "1467", "Monitor must be passive");
            Shortcut(PhysicalKey.L);
            Test(window.ActivityMonitor != center && window.ActivityMonitor!.Journal, "Reopen log");
            var port = int.Parse(first.Port);
            Await(window.CloseDocumentsAsync());
            using var check = new TcpListener(IPAddress.Loopback, port);
            check.Start();
            Test(shell.ServerCount == 0 && shell.ConnectedCount == 0 && shell.MonitoringCount == 0 && window.ActivityMonitor == null, "Release all");
            if (baseline)
                File.WriteAllText("docs/baseline/activity.json", JsonSerializer.Serialize(new
                {
                    source = "Avalonia Headless with two independent Modbus TCP demos, one S7-1200 and an idle Mitsubishi document. Full TX/RX frame comparison in the monitor.",
                    checks,
                    requests,
                    responses,
                    serverRx,
                    serverTx,
                    files = "Memory stream, record without display filters, pause and drain verified.",
                }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Activity: {checks} checks including bounds, counters, concurrent documents, regex and file, release. {requests.Length} TX + {responses.Length} RX paired.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
