using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckLsCpu(WorkspaceViewModel shell)
    {
        int checks = 0;
        void Test(bool condition, string field) { Check(condition, "LS CPU · " + field); checks++; }
        void Shot(string file)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(510, 9)); Pump(250);
            Test(body.Extent.Width <= body.Viewport.Width + 1, "width " + body.Extent + " / " + body.Viewport);
            Capture(file);
        }
        try
        {
            var preset = window.OpenDevice("FormLsisCpu"); Pump(300);
            Test(preset.IsLsCpu && preset.UsingCom && preset.Station == "1" && preset.BaudRate == "9600" &&
                preset.ParityIndex == 0 && preset.SerialDataBits == "8" && preset.StopBitsIndex == 0 && preset.Port == "6000", "serial defaults");
            Test(preset.Address == "MB100" && preset.BatchAddress == "MB100" && preset.Types.SequenceEqual(["Int16"]) &&
                !preset.LengthEditable && !preset.HasTypeButtons && preset.AddressResults.Length > 0, "read defaults");
            Test(!preset.IsConnected && !preset.IsServerRunning, "no automatic open");
            Shot("ls-cpu-settings");

            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != preset && shell.ActiveSession is { IsMonitoring: true, IsBusy: false } || shell.IsError, "LS CPU F5");
            var vm = shell.ActiveSession!;
            Test(vm.IsLsCpu && vm.IsConnected && vm.IsServerRunning && vm.IsSimulating && !vm.UsingCom && !preset.IsConnected &&
                vm.Host == "127.0.0.1" && vm.LoopbackOnly && !vm.CanChangeBindAddress, vm.LastAction);
            Test(vm.Tags.Select(t => t.Address).SequenceEqual(["D100", "T100"]), "two distinct addresses");
            WaitUntil(() => vm.CurveCategories.Count >= 2, "LS CPU curve");
            Test(vm.Tags.All(t => t.Error.Length == 0), "sample errors");
            WaitUntil(() => shell.Status.Contains("采集周期 250 ms"), "live status " + shell.Status);
            Execute(vm.StopTableCommand);
            Test(shell.Status.Contains("采集已停") && shell.Status.Contains("模拟运行中") && !shell.Status.Contains("250 ms"), "stopped sampling " + shell.Status);
            Execute(vm.StopSimulationCommand);
            Test(shell.Status.Contains("模拟已暂停") && shell.Status.Contains("采集已停"), "stopped simulation " + shell.Status);
            vm.SelectedTab = 0;
            Pump(250);
            void Hit(string name)
            {
                var control = Named(name);
                Test(control.IsEffectivelyEnabled, name + " disabled");
                Click(control); Pump(100);
                WaitUntil(() => !vm.IsBusy, name);
            }
            Hit("LsSampleM");
            Test(vm.Address == "MB100" && !Named("WriteButton").IsEffectivelyEnabled, "MB read only");
            Hit("ReadButton");
            Test(vm.Result == "0" && !vm.HasError, "MB100 initial value " + vm.LastAction);
            foreach (var (button, address, value) in new[] { ("LsSampleD", "D100", "456"), ("LsSampleT", "T100", "789") })
            {
                Hit(button);
                Test(vm.Address == address && vm.Length == "1", "sample " + vm.Address);
                vm.WriteValue = value;
                Hit("WriteButton");
                Test(!vm.HasError, vm.LastAction);
                Hit("ReadButton");
                Test(!vm.HasError && vm.Result == value, vm.LastAction);
            }
            Hit("LsSampleD");
            Hit("ReadButton");
            Test(vm.Result == "456", "independent D100");
            vm.Address = "D104"; Pump(60);
            Test(!Named("WriteButton").IsEffectivelyEnabled, "unknown area");
            Hit("ReadButton");
            Test(vm.HasError && vm.LastAction.Contains("D100"), "unknown address message · " + vm.LastAction);
            vm.SeparateWriteAddress = true;
            vm.WriteAddress = "MB100"; Pump(50);
            Test(!Named("WriteButton").IsEffectivelyEnabled, "independent target disabled");
            vm.WriteAddress = "T100"; Pump(50);
            Test(Named("WriteButton").IsEffectivelyEnabled, "independent target enabled");
            vm.SeparateWriteAddress = false;
            Hit("LsSampleD"); Hit("ReadButton");
            Test(!vm.HasError && vm.Result == "456", "recovery");
            vm.WriteValue = "456";
            Test(vm.CompactConnection, "collapsed settings after connect");
            Hit("FoldConnection");
            Test(!vm.CompactConnection, "show settings");
            Hit("FoldConnection");
            Test(vm.CompactConnection, "collapse settings");
            vm.ReplySection = 2; Pump(150);
            Test(vm.ShowReplyCode && vm.ReplyCode.Contains("ReadInt16") && vm.ReplyCode.Contains("D100"), "code " + vm.ReplyCode);
            vm.ReplySection = 0;
            vm.ReplyRadix = 1;
            Test(vm.ReplyText == "0x1C8", "hex " + vm.ReplyText);
            vm.ReplyRadix = 0;
            Test(vm.ReplyText == "456", "decimal " + vm.ReplyText);
            Shot("ls-cpu-read");
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(300);
            Shot("ls-cpu-small");
            var scroll = (ScrollViewer)Named("BodyScroll");
            var reply = Named("ReplyText");
            Test(reply.TranslatePoint(default, scroll)!.Value.Y + 35 <= scroll.Bounds.Height, "result in viewport");
            Test(vm.BatchAddress == "D100" && vm.BatchCount == "2", "one word batch");
            vm.BatchDisplay = "Int16";
            Execute(vm.ReadBatchCommand);
            Test(!vm.HasError && vm.BatchContent.Trim() == "456", "batch " + vm.BatchContent + " " + vm.LastAction);
            int port = int.Parse(vm.ServerPort);
            Await(window.CloseDocumentsAsync());
            Test(!vm.IsConnected && !vm.IsServerRunning && shell.ConnectedCount == 0 && shell.ServerCount == 0, "shutdown");
            Test(!shell.Status.Contains("采集已停"), "closed session released status");
            using var socket = new TcpListener(IPAddress.Loopback, port);
            socket.Start();
            Test(socket.LocalEndpoint != null, "released port");
            Console.WriteLine($"LS CPU · {checks} UI checks passed.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
