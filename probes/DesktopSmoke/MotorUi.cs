using System.Net;
using System.Net.Sockets;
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
    private static void CheckMotor(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        const string key = "FormOrientalMotorCip";
        var published = installed ? CaptureOriginal(0, key) : null;
        int checks = 0, pairs = 0;
        void Test(bool condition, string error) { Check(condition, error); checks++; }
        void ClickByName(string name)
        {
            Pump(90);
            var control = Named(name); control.BringIntoView(); Pump(70);
            Test(control.IsEffectivelyEnabled, name + " is disabled");
            Click(control);
        }
        void Snapshot(string name)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(512, 10)); Pump(300);
            Test(body.Extent.Width <= body.Viewport.Width + 1, "Motor horizontal scroll " + body.Extent + " / " + body.Viewport);
            var view = window.GetVisualDescendants().OfType<Xbr.Desktop.Views.MotorView>().Single(v => v.IsEffectivelyVisible);
            foreach (var item in view.GetVisualDescendants().OfType<TKCode.Arc.Button>().Where(b => b.IsEffectivelyVisible && b.Name?.Length > 0))
            {
                var pos = item.TranslatePoint(default, view)!.Value;
                Test(pos.X >= -1 && pos.X + item.Bounds.Width <= view.Bounds.Width + 1, "Cropped " + item.Name + " " + pos + " " + item.Bounds + " / " + view.Bounds);
            }
            Capture(name);
        }
        var vm = window.OpenDevice(key);
        string[] preset = [vm.Port, vm.MotorRunIdle, vm.MotorRpi, vm.MotorTimeout, MainViewModel.MotorRefreshMilliseconds.ToString(), vm.MotorPaused.ToString()];
        string[] areas = ["Input", "Output"];
        var address = AddressExamples.For(key);
        Test(vm.IsMotor && vm.Address == "input[48]" && vm.BatchAddress == "input[48]" &&
            vm.WriteTarget == "output[0]" && vm.ConnectTimeout == "5000" && !vm.MotorHardware, "MRC defaults");
        Test(preset.SequenceEqual(["44818", "1", "100", "2", "100", "False"]), "MRC controls");
        if (published != null) Test(preset.SequenceEqual(published.Presets!), "Published defaults");
        for (int i = 0; i < areas.Length; i++)
        {
            string group = areas[i];
            vm.AddressFamily = group;
            Test(vm.AddressResults.Length == (i == 0 ? 33 : 44), "MRC address count " + group);
            if (published == null) continue;
            var expected = published.Values[i].Split('|');
            for (int j = 0; j < expected.Length; j++)
            {
                var row = address[group][j];
                Test(expected[j] == string.Join("\t", row.Address, row.Meaning, row.Bit.ToString(), row.Word.ToString(), row.Note), group + " " + j);
            }
        }
        vm.AddressFamily = "Input"; vm.AddressQuery = "input[48]";
        vm.BrowseExamplesCommand.Execute(null);
        ClickByName("UseExampleButton");
        Test(vm.Address == "input[48]" && vm.Length == "4" && vm.DataType == "Byte", "Range start / width");
        vm.AddressFamily = "Output"; vm.AddressQuery = "output[16]";
        vm.UseExampleCommand.Execute(null);
        Test(vm.Address == "output[16]" && vm.WriteTarget == vm.Address && vm.DataType == "Int32", "Output address");
        vm.AddressQuery = "";
        vm.SelectedTab = MainViewModel.MotorTab;
        static byte[] Bytes(string text) => Convert.FromHexString(text.Replace(" ", ""));
        try
        {
            if (published != null)
            {
                using var source = new MotorSource();
                vm.Port = source.Port.ToString();
                vm.ReceiveTimeout = "12000";
                if (!vm.TraceRecording) Execute(vm.ToggleTraceCommand);
                var initial = Task.Run(() => source.Handshake(Bytes(published.Values[3])));
                Execute(vm.ConnectCommand);
                Test(vm.IsConnected && !vm.HasError && !vm.MotorHardware, "Simulated originator: " + vm.LastAction);
                Await(initial);
                var expected = Bytes(published.Values[2]);
                var actual = source.Request[24..];
                Array.Clear(actual, 28, 4); Array.Clear(expected, 28, 4);
                Test(actual.SequenceEqual(expected), "Forward Open " + string.Join(",", actual.Select((v, i) => v == expected[i] ? "" : i.ToString()).Where(t => t.Length != 0)));
                string Read(string target, string type)
                {
                    vm.Address = target; vm.Length = "1"; vm.DataType = type;
                    Execute(vm.ReadCommand);
                    Test(!vm.HasError, vm.LastAction);
                    return vm.Result;
                }
                for (int frame = 0; frame < 3; frame++)
                {
                    int p = 3 + frame * 8;
                    if (frame == 1)
                    {
                        ClickByName("MotorPause");
                        Test(vm.MotorPaused, "Pause");
                        vm.WriteAddress = "output[8]"; vm.DataType = "Int16"; vm.WriteValue = "-712";
                        Execute(vm.WriteCommand);
                        Test(!vm.HasError, vm.LastAction);
                    }
                    if (frame == 2) ClickByName("MotorPause");
                    var send = frame == 0 ? initial : source.Push(Bytes(published.Values[p]));
                    Await(send); Pump(240);
                    var reply = send.Result;
                    Test(reply.Length == 196 && reply.SequenceEqual(Bytes(published.Values[p + 1])), "UDP reply " + frame);
                    pairs++;
                    Test(vm.MotorCount.ToString() == published.Values[p + 2] && vm.MotorLength == published.Values[p + 3] + " B" &&
                        vm.MotorHex == published.Values[p + 4], "Rendered input " + frame + " · " + vm.MotorCount + " / " + vm.MotorLength);
                    Test(Read("input[48]", "Int16") == published.Values[p + 5], "Read Int16");
                    Test(Read("input[171]", "Byte") == published.Values[p + 6], "Read byte");
                    Test(Read("output[8]", "Int16") == published.Values[p + 7], "Read output");
                }
                Test(published.Values[27] == "Speed: 3 times/s" && vm.MotorCount == 3 && vm.MotorRate != "—", "Rate after 3 cycles");
                vm.DataType = "Int16"; vm.Address = "input[171]"; Execute(vm.ReadCommand);
                Test((!vm.HasError).ToString() == published.Values[28], "Last word reject");
                vm.WriteAddress = "input[0]"; Execute(vm.WriteCommand);
                Test((!vm.HasError).ToString() == published.Values[29], "Read-only input");
                vm.WriteAddress = "output[171]"; Execute(vm.WriteCommand);
                Test((!vm.HasError).ToString() == published.Values[30], "Short output reject");
                vm.RefreshClientDisplay();
                Test(vm.TraceRows.Count(r => r.Length == 192 && !r.IsTx) == 3 && vm.TraceRows.Count(r => r.Length == 196 && r.IsTx) == 3, vm.TraceSummary);
                Execute(vm.DisconnectCommand);
                Test(!vm.MotorPaused && vm.MotorInputs.Length == 0 && vm.MotorPort == "—", "Reset");
            }
            Await(window.CloseDocumentsAsync());
            vm = window.OpenDevice(key);
            Await(vm.StartDemoAsync());
            WaitUntil(() => vm.MotorCount >= 3 && vm.MotorRate != "—", "F5 " + vm.LastAction);
            Test(vm.Tags.Count == 2 && vm.IsMonitoring && vm.IsServerRunning && vm.MotorImage.Length == 172, "Local sample");
            Snapshot("motor-input");
            ClickByName("MotorPause");
            long count = vm.MotorCount; var frozen = vm.MotorHex;
            Pump(420); Test(vm.MotorCount == count && vm.MotorHex == frozen, "Keep display");
            ClickByName("MotorPause"); WaitUntil(() => vm.MotorCount >= count + 3, "Resume at current");
            ClickByName("WebMotor1");
            Test(vm.MotorDisplay == 1 && vm.MotorHex.Length == 515, "Output length");
            ClickByName("MotorStopTable");
            WaitUntil(() => !vm.IsMonitoring, "Stop collection");
            ClickByName("MotorOut");
            Test(vm.SelectedTab == 0 && vm.WriteTarget == "output[0]" && vm.WriteSuccessCount == 0, "Fill only");
            vm.WriteValue = "-147";
            Execute(vm.WriteCommand);
            vm.SelectedTab = MainViewModel.MotorTab;
            WaitUntil(() => vm.MotorOutputs.Length == 172 && BitConverter.ToInt16(vm.MotorOutputs) == -147, "Output cache");
            vm.LocalType = "Int16"; vm.LocalAddress = "output[0]"; Execute(vm.LocalReadCommand);
            Test(vm.LocalResult == "-147", "Controller output after user write");
            ClickByName("WebMotor2"); Test(vm.MotorExample && vm.MotorCode.Contains("OnReceiveData"), "C#");
            ClickByName("WebMotor0");
            window.Width = 1000; window.Height = 700; shell.Dark = true;
            Snapshot("motor-small");
            Shortcut(PhysicalKey.F11, Avalonia.Input.RawInputModifiers.None);
            WaitUntil(() => vm.ExpandCurve, "Motor focus");
            ClickByName("MotorByte171");
            Test(vm.MotorOffset == 171 && vm.MotorValue.Signed16 == "—" && vm.MotorValue.Signed32 == "—" && vm.MotorValue.Real == "—", "End of image");
            var keyPoint = Named("MotorByte171").TranslatePoint(new Point(0, 20), window);
            Test(keyPoint.HasValue && keyPoint.Value.Y < window.Height - 20, "Last byte below viewport " + keyPoint);
            ClickByName("MotorByte48");
            Test(vm.MotorOffset == 48 && vm.MotorValue.Signed16 == BitConverter.ToInt16(vm.MotorInputs, 48).ToString() && vm.MotorValue.Bits.Length == 9, "Byte inspection");
            Snapshot("motor-focus");
            ClickByName("MotorFocus"); Test(!vm.ExpandCurve, "Return from focus");
            ClickByName("MotorIn");
            Test(vm.SelectedTab == 0 && vm.Address == "input[48]" && vm.DataType == "Byte" && vm.Length == "4", "Fill input");
            Test(vm.IsConnected && vm.IsSimulating && !vm.MotorStale, "Still running");
            if (installed && baseline)
                File.WriteAllText("docs/baseline/published-motor.json", JsonSerializer.Serialize(new
                {
                    form = key,
                    checks,
                    preset,
                    input = 33,
                    output = 44,
                    uiFieldsPerAddress = 5,
                    forwardOpenBodyBytes = 74,
                    pairs,
                    requestBytes = 192,
                    responseBytes = 196,
                    displayCounts = new[] { 1, 1, 3 },
                    rejectedRanges = 3,
                    hardware = false,
                    scope = "The original HSL receiver used a pre-bound loopback socket. Used the real form timer tick, typed HSL reads, output write and Forward Open builder. Replaced the generated T->O connection ID. Original Connect and real controller were not used."
                }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"MRC01/MRCU · {checks} UI checks, {pairs} UDP pairs, 77 addresses.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
