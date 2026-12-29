using System.Text.Json;
using Avalonia.Controls;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckTimedWrites(WorkspaceViewModel shell, bool published, bool baseline)
    {
        var original = published ? CaptureOriginal(2, timed: true) : null;
        var fixture = new Fixture("table");
        var vm = window.OpenDevice("FormModbus");
        void Select(string name)
        {
            var control = Named(name);
            control.BringIntoView();
            Pump(110);
            Check(control.IsEffectivelyEnabled, name + " disabled");
            Click(control);
        }
        void Arm(string text, int count, int delay)
        {
            vm.WriteValue = text;
            vm.WriteLimit = count.ToString();
            vm.WriteInterval = delay.ToString();
            var before = fixture.RequestCount;
            vm.ReviewRepeatedWriteCommand.Execute(null);
            Check(vm.WriteReview && vm.WritePreviewText.Contains(text) && fixture.RequestCount == before, "Unconfirmed or invalid: " + vm.LastAction);
        }
        try
        {
            vm.Host = "127.0.0.1";
            vm.Port = fixture.Port.ToString();
            vm.ShowLog = false;
            Execute(vm.ConnectCommand);
            Check(vm.IsConnected && vm.CanRepeatWrites && vm.Interval == "1000" && vm.WriteInterval == "1000", vm.LastAction);
            if (original != null) Check(original.Presets!.SequenceEqual(new[] { vm.Interval, vm.WriteInterval }), "Original read/write timer defaults");
            vm.Address = "100";
            vm.DataType = "Int16";
            vm.WriteValue = "{1:3}";
            Select("ReviewRepeat");
            Check(vm.WriteReview && !vm.IsPolling && fixture.RequestCount == 0, "Preview must not write");
            Select("CancelRepeat");
            Check(!vm.WriteReview && fixture.RequestCount == 0, "Cancel must not write");
            Arm("{1:3}", 4, 50);
            vm.Address = "102";
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            Check(!vm.WriteReview && vm.HasError && fixture.RequestCount == 0, "Stale write plan");
            vm.Address = "100";
            vm.WriteValue = "{1:32768}";
            vm.ReviewRepeatedWriteCommand.Execute(null);
            Check(!vm.WriteReview && vm.HasError && fixture.RequestCount == 0, "Endpoint overflow happened after first write");
            Arm("{1:3}", -1, 0);
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            Check(vm.HasError && !vm.IsPolling && fixture.RequestCount == 0, "Invalid interval");
            vm.WriteInterval = "100";
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            Check(vm.HasError && !vm.IsPolling && fixture.RequestCount == 0, "Invalid count");
            vm.CancelRepeatedWriteCommand.Execute(null);
            vm.ClearLogCommand.Execute(null);
            var values = new List<string>();
            foreach (var group in DeviceUiStep.TimerCases())
            {
                Arm(group.Input, group.Writes, 90);
                long before = fixture.RequestCount;
                if (before == 0)
                {
                    Named("ConfirmRepeat").BringIntoView();
                    Capture("repeat-confirm");
                    Select("ConfirmRepeat");
                }
                else vm.ConfirmRepeatedWriteCommand.Execute(null);
                WaitUntil(() => !vm.IsPolling, "Did not stop on limit");
                Check(!vm.HasError && !vm.WritingPeriodically && fixture.RequestCount == before + group.Writes &&
                    vm.WriteSuccessCount == group.Writes && vm.WriteFailureCount == 0 && vm.CanOperate, vm.WriteProgress);
                var sequence = new RepeatedValue("Int16", group.Input);
                values.AddRange(Enumerable.Range(0, group.Writes).Select(i => sequence.At(i)));
            }
            Check(values.SequenceEqual(new[] { "1", "2", "3", "1", "2", "-1", "-2", "-3", "-1", "-2", "-7", "-7", "[1,2,3]", "[1,2,3]" }), "Sequence");
            Check(new RepeatedValue("Int32", "{-2147483648:2147483647}").At(4294967296) == "-2147483648", "Int32 span");
            if (original != null)
            {
                Check(original.Values.Length == values.Count && original.Requests.SequenceEqual(fixture.Frames) &&
                      original.Responses.SequenceEqual(fixture.Responses), "Timed write packets differ.\n" +
                      string.Join(",", original.Requests) + "\n" + string.Join(",", fixture.Frames));
                if (baseline) File.WriteAllText("docs/baseline/published-timer.json", JsonSerializer.Serialize(new
                {
                    source = "13.0.4 FormModbus first press followed by Timer_write_Tick on the STA; XBR uses its real timer.",
                    intervalDefaults = original.Presets,
                    normalization = "Exclude MBAP transaction id only. Wall-clock timing not compared.",
                    cases = values.Select((value, i) => new
                    {
                        value,
                        originalRequest = original.Requests[i],
                        request = fixture.Frames[i],
                        originalReply = original.Responses[i],
                        reply = fixture.Responses[i]
                    })
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            vm.Address = "900";
            Arm("{2:5}", 8, 65);
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            WaitUntil(() => !vm.IsPolling, "Failed write did not stop");
            Check(vm.HasError && vm.WriteFailureCount == 1 && fixture.RequestCount == values.Count + 1, "Repeated after first error");
            vm.Interval = "65";
            vm.StartPollingCommand.Execute(null);
            WaitUntil(() => !vm.IsPolling, "Failed read did not stop");
            Check(vm.HasError && vm.ReadFailureCount == 1, "Default error handling");
            vm.ContinueReadErrors = true;
            vm.StartPollingCommand.Execute(null);
            WaitUntil(() => vm.ReadFailureCount >= 3, "Read error continue did not retry");
            Execute(vm.StopPollingCommand);
            Check(!vm.IsPolling && vm.CanOperate && vm.ReadFailureCount >= 3, "Stop after read errors");
            Execute(vm.ToggleTraceCommand);
            vm.Address = "130";
            Arm("{1:20}", 0, 100);
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            WaitUntil(() => vm.WriteSuccessCount >= 2, "Continuous write did not start");
            Check(vm.WritingPeriodically && !vm.CanOperate && !vm.CanEditTable, "Concurrent operations enabled");
            vm.WriteValue = "999";
            vm.Address = "42";
            vm.SelectedTab = 5;
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(260);
            var body = (ScrollViewer)Named("BodyScroll");
            Check(body.Extent.Width <= body.Viewport.Width + 2, "Trace overflow at minimum width");
            WaitUntil(() => vm.TraceRows.Length >= 4, "Timed packet preview");
            Capture("repeat-stop-small");
            Select("StopRepeat");
            WaitUntil(() => !vm.IsPolling, "Stop button failure");
            var sent = fixture.RequestCount;
            Pump(260);
            Check(fixture.RequestCount == sent && !vm.WritingPeriodically && vm.CanOperate, "Sent more after stop");
            Check(fixture.Frames.TakeLast(vm.WriteSuccessCount).All(frame => frame.Contains("060082") && !frame.EndsWith("03E7")), "Active target changed");
            vm.SelectedTab = 0;
            Arm("{-1:1}", 0, 100);
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            WaitUntil(() => vm.WriteSuccessCount >= 2, "Disconnect scenario");
            Execute(vm.DisconnectCommand);
            sent = fixture.RequestCount;
            Pump(250);
            Check(!vm.IsPolling && !vm.WritingPeriodically && !vm.IsConnected && sent == fixture.RequestCount, "Writes after disconnect");
            Console.WriteLine($"Timed writes: {values.Count} packets, defaults, arm, descending, constant, array, error, frozen target, cross-tab stop and disconnect passed.");
        }
        finally
        {
            Await(window.CloseDocumentsAsync());
            Await(fixture.DisposeAsync().AsTask());
        }

        var plc = window.OpenDevice("FormSiemensS1200");
        try
        {
            plc.ServerPort = FreePort().ToString();
            Execute(plc.StartServerCommand);
            plc.UseSimulatorAsClientCommand.Execute(null);
            Execute(plc.ConnectCommand);
            Check(plc.IsConnected && plc.ReadActions.Single(x => x.Value == "Byte").Supported &&
                plc.WriteActions.Single(x => x.Value == "Byte").Supported, "S7 byte capability");
            plc.Address = "M130";
            plc.WriteValue = "[12,34,56]";
            Await(plc.WriteAsCommand.ExecuteAsync("Byte"));
            Check(!plc.HasError, plc.LastAction);
            plc.Address = "M131";
            plc.InputLength = "1";
            Await(plc.ReadAsCommand.ExecuteAsync("Byte"));
            Check(plc.Result == "34", "S7 byte read " + plc.LastAction);
            plc.WriteValue = "255";
            Await(plc.WriteAsCommand.ExecuteAsync("Byte"));
            plc.Address = "M130";
            plc.InputLength = "3";
            Await(plc.ReadAsCommand.ExecuteAsync("Byte"));
            Check(plc.Result == "12, 255, 56", "S7 byte neighbors changed " + plc.LastAction);
            Console.WriteLine("S7-1200 reads and single-byte writes preserve adjacent addresses.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
