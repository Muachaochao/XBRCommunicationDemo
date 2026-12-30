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
    private static void CheckKuka(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        var evidence = new List<object>();
        int checks = 0;
        void Test(bool condition, string label) { Check(condition, "KUKA · " + label); checks++; }
        void Shot(string name)
        {
            var area = (ScrollViewer)Named("BodyScroll");
            area.Offset = default;
            window.MouseMove(new Point(700, 12)); Pump(240);
            Test(area.Extent.Width <= area.Viewport.Width + 1, "overflow · " + name);
            Capture(name);
        }
        foreach (string key in new[] { "FormKuka", "FormKukaTcp" })
        {
            bool proxy = key == "FormKuka";
            string label = proxy ? "kuka-proxy" : "kuka-tcp";
            var peer = new RobotSimulator();
            var config = RobotDefinition.ForPage(key)!;
            Await(peer.StartAsync(config.Protocol, 0));
            try
            {
                var expected = installed ? CaptureOriginal(0, key, peer.Port) : null;
                var frames = peer.KukaFrames;
                peer.Reset();
                window.Width = 1420; window.Height = 908; shell.Dark = false;
                var vm = window.OpenDevice(key); Pump(300);
                var panel = vm.Kuka!;
                void Hit(string name)
                {
                    Pump(90);
                    var control = Named(name);
                    control.BringIntoView(); Pump(90);
                    Test(control.IsEffectivelyEnabled, name + " disabled");
                    Click(control);
                    WaitUntil(() => !vm.IsBusy, name);
                    Test(!vm.HasError, name + " " + vm.LastAction);
                }
                var defaults = new[] { vm.Port, vm.Address, vm.WriteVariable, vm.RobotValue, proxy ? "-" : panel.ProgramName };
                Test(vm.Host == "192.168.0.100" && defaults.SequenceEqual(proxy ? ["7000", "$OV_PRO", "$OV_PRO", "10", "-"]
                    : new[] { "9999", "$MODE_OP", "R1", "10", "MAIN" }), "defaults · " + string.Join(",", defaults));
                Test(!panel.CanRehearse && panel.Matches.Length == 25 && !vm.IsConnected, "startup");
                if (expected != null) Test(defaults.SequenceEqual(expected.Presets!), "original defaults");
                var list = proxy ? panel.Matches.Select(x => x.Address).ToArray() : ["$MODE_OP", "$OV_PRO", "$AXIS_ACT", "$POS_ACT", "tool_data[1]", "R1"];
                if (expected != null)
                    Test(expected.Values[0] == string.Join(";", list), "original address order " + expected.Values[0]);
                vm.Host = "127.0.0.1"; vm.Port = peer.Port.ToString();
                Hit("ConnectButton");
                Test(!panel.CanRehearse && vm.CompactConnection && vm.IsConnected, "variable connection");
                var readings = new List<string>();
                foreach (var item in list)
                {
                    vm.Address = item.Replace("[n]", "[1]");
                    Hit("RobotRead");
                    readings.Add(vm.Result);
                    Test(vm.Result == peer.GetVariable(vm.Address) && panel.Preview == vm.Result && panel.Code.Contains("ReadString("), item + " = " + vm.Result);
                }
                vm.WriteVariable = "R1"; vm.RobotValue = "456";
                Execute(vm.WriteKukaOnlyCommand);
                Test(!vm.HasError && peer.GetVariable("R1") == "456" && panel.Current?.Operation == "写入", "original single write");
                vm.Address = "R1"; Hit("RobotRead");
                readings.Add(vm.Result);
                var actual = peer.KukaFrames;
                Test(vm.Result == "456" && actual.Length == list.Length + 2, "single write and independent read");
                Test(panel.History.Count == actual.Length && actual[^2].Direction == "写入", "history entries");
                if (expected != null)
                {
                    Test(readings.SequenceEqual(expected.Values.Skip(1)), "displayed results differ");
                    Test(frames.Length == actual.Length, "frame count " + frames.Length);
                    for (int i = 0; i < frames.Length; i++)
                        Test(frames[i] == actual[i], $"{key} pair {i}: {frames[i]} vs {actual[i]}");
                    evidence.Add(new { key, defaults, list, readings, original = frames, avalonia = actual });
                }
                Hit("CompactDisconnect");
                Test(!vm.IsConnected, "disconnect");
                Await(peer.StopAsync());
                Shortcut(PhysicalKey.F5, RawInputModifiers.None);
                WaitUntil(() => shell.ActiveSession != vm && shell.ActiveSession is { IsConnected: true, IsBusy: false } || shell.IsError, "KUKA F5");
                vm = shell.ActiveSession!; panel = vm.Kuka!;
                Test(vm.IsConnected && vm.IsServerRunning && vm.Host == "127.0.0.1" && panel.CanRehearse == !proxy, "local session");
                vm.RobotTab = 2; Pump(180);
                panel.Group = 2;
                Test(panel.Matches.Length == 9, "position category " + panel.Matches.Length);
                panel.Group = 0; panel.Search = "时间"; Pump(80);
                Test(panel.Matches.Length == 1 && panel.Selected?.Address == "$TIME_POS[n]", "search by note");
                int before = panel.History.Count;
                Hit("KukaUseVariable");
                Test(vm.Address == "$TIME_POS[1]" && panel.History.Count == before, "set without reading");
                Hit("RobotRead"); Test(vm.Result == "350", "concrete index");
                vm.RobotTab = 2; panel.Search = ""; Pump(140);
                panel.Selected = panel.Matches.Single(x => x.Address == "$AXIS_ACT");
                if (proxy) Shot("kuka-addresses");
                Hit("KukaUseVariable"); Hit("RobotRead");
                Test(panel.Fields.Length == 6 && panel.Fields[1] == new KukaField("A2", "-90", "°"), "axis units");
                if (proxy) Shot("kuka-axes");
                vm.WriteVariable = "R1"; vm.RobotValue = "456";
                before = panel.History.Count;
                Hit("KukaWriteOnce");
                Test(panel.History.Count == before + 1 && panel.Code.Contains("Write("), "write only");
                vm.RobotValue = "789"; Hit("RobotWriteVerify");
                Test(vm.Result == "789" && panel.History.Count == before + 3, "write and read back");
                panel.Pane = 1; Pump(100);
                panel.Current = panel.History.First(x => x.Variable == "$AXIS_ACT");
                Hit("KukaHistoryDetail");
                Test(panel.Fields.Length == 6 && panel.Pane == 0, "history inspection");
                vm.RobotTab = 3;
                Hit("KukaSnapshot");
                Test(panel.Overview is { ProgramPercent: 60, JogPercent: 25, Operation: "#T1", Axes.Length: 6, Position.Length: 6 },
                    "status and coordinates " + panel.Clock);
                var last = panel.Overview;
                vm.Interval = "250";
                Hit("KukaPlay");
                WaitUntil(() => panel.Overview != last && vm.IsPolling, "live overview");
                Hit("KukaStop");
                Test(!vm.IsPolling, "stop overview");
                if (proxy) Shot("kuka-overview");
                window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(340);
                if (proxy)
                {
                    Shot("kuka-overview-small");
                    var area = (ScrollViewer)Named("BodyScroll");
                    double Top(string control) => Named(control).TranslatePoint(default, area)!.Value.Y;
                    double Bottom(string control) => Top(control) + Named(control).Bounds.Height;
                    Test(!window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "KukaWaiting" && c.IsEffectivelyVisible), "placeholder removed");
                    Test(Top("KukaAxesHeading") >= Bottom("KukaProgramRatio"), "gauge label area");
                    Test(Bottom("KukaPositions") <= area.Bounds.Height, "show complete position " + Bottom("KukaPositions") + " / " + area.Bounds.Height);
                }
                else
                {
                    vm.RobotTab = 1;
                    Hit("LabStart");
                    Test(panel.ProgramState == "演练中 · MAIN", "start offline demonstration");
                    vm.LocalVariable = "$PRO_START";
                    Execute(vm.ReadLocalVariableCommand);
                    Test(vm.VariableValue == "TRUE", "demo state");
                    Shot("kuka-lab");
                    Hit("LabStop"); Execute(vm.ReadLocalVariableCommand);
                    Test(panel.ProgramState == "已停止" && vm.VariableValue == "FALSE", "demo stopped");
                    Hit("LabReset"); vm.LocalVariable = "$PRO_IP.SNR_C"; Execute(vm.ReadLocalVariableCommand);
                    Test(vm.VariableValue == "0" && panel.ProgramState == "已复位", "demo reset");
                }
                int port = int.Parse(vm.ServerPort);
                Await(window.CloseDocumentsAsync());
                Test(!vm.IsConnected && !vm.IsServerRunning && !panel.CanRehearse, "cleanup");
                using var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
            }
            finally { Await(window.CloseDocumentsAsync()); Await(peer.StopAsync()); }
        }
        if (installed && baseline) File.WriteAllText("docs/baseline/published-kuka.json",
            JsonSerializer.Serialize(new { checks, hardware = false, evidence }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"KUKA · {checks} checks · {evidence.Count} original forms compared.");
    }
}
