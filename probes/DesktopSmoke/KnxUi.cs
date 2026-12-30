using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckKnx(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        const string key = "FormKnx";
        int checks = 0;
        void Test(bool ok, string label) { Check(ok, "KNX · " + label); checks++; }
        void Shot(string name)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(500, 10)); Pump(250);
            Test(body.Extent.Width <= body.Viewport.Width + 1, name + " overflow " + body.Extent + " / " + body.Viewport);
            Capture(name);
        }
        int port = LoopbackPort.Select(true);
        int mirror = LoopbackPort.Select(false);
        var gateway = new KnxGateway();
        var group = KnxGroup.Parse("1/1/1");
        string[] Groups(bool sent) => gateway.Frames.Where(x => x.Sent == sent && x.Hex.StartsWith("06100420")).Select(x => x.Hex).ToArray();
        UiTrace? original = null;
        try
        {
            if (installed)
            {
                gateway.Start(port);
                original = CaptureOriginal(0, key, port) with { Requests = Groups(false), Responses = Groups(true) };
                Test(original.Requests.Length == 4 && original.Responses.Length == 4, "published telegrams");
                Await(gateway.StopAsync());
            }
            gateway.Start(port);
            var preset = window.OpenDevice(key);
            var vm = preset;
            var panel = vm.Knx!;
            void Hit(string name, bool success = true)
            {
                Pump(60);
                var button = Named(name);
                button.BringIntoView(); Pump(100);
                Test(button.IsEffectivelyEnabled, name + " enabled");
                Click(button);
                WaitUntil(() => !vm.IsBusy, name);
                Test(success != vm.HasError, name + " · " + vm.LastAction);
            }
            Pump(380);
            string[] defaults = [vm.Host, vm.Port, panel.BridgePort, vm.Address, panel.ConversionInput, vm.WriteValue.Length.ToString()];
            Test(defaults.SequenceEqual(["192.168.10.1", "3671", "504", @"1\1\1", "1/1/1", "0"]) && panel.Mirror && !panel.Forward,
                "defaults " + string.Join(" ", defaults));
            Test(vm.IsKnx && !vm.IsConnected && panel.Tab == 0 && !Named("KnxRead").IsEffectivelyEnabled && !panel.CanInspect, "initial state");
            if (installed) Test(defaults.SequenceEqual(original!.Presets!), "original defaults " + string.Join(" ", original!.Presets!));
            Shot("knx-settings");
            panel.Tab = 1; Pump(230);
            List<string> values = [];
            string[] addresses = ["0/0/0", "1/1/1", "1/2/3", "15/7/255", "16/0/0", "31/7/255"];
            foreach (string item in addresses)
            {
                panel.ConversionInput = item;
                Hit("KnxConvert");
                values.Add(panel.Original);
                Test(panel.CanApply && panel.Register == KnxGroup.Parse(item).Offset.ToString(), "convert " + item);
            }
            Test(values.SequenceEqual(["1", "2306", "2564", "32768", "-32767", "0"]) && panel.Hex == "0xFFFF", "numbers");
            Shot("knx-address");
            Hit("KnxApply");
            Test(panel.Tab == 0 && vm.Address == @"31\7\255", "apply high bit");
            panel.Tab = 1;
            foreach (string item in new[] { "32/0/0", "1/8/1", "0/0/256", "0/1", "-1" })
            {
                panel.ConversionInput = item;
                Hit("KnxConvert");
                Test(!panel.CanApply && !Named("KnxApply").IsEffectivelyEnabled && panel.Original == "", "invalid " + item);
            }
            panel.ConversionInput = "1/1/1";
            Hit("KnxConvert"); Hit("KnxApply");
            vm.Host = "127.0.0.1";
            vm.Port = port.ToString();
            panel.BridgePort = mirror.ToString();
            panel.Forward = true;
            var saved = vm.Snapshot(Guid.NewGuid().ToString("N"), "KNX 回环");
            Test(HslDeviceList.Export([saved]).Count == 0, "FormKnx has no classic XML fields");
            Hit("ConnectButton");
            Test(vm.IsConnected && panel.CanInspect && gateway.Clients == 1 && panel.Service.BridgePort == mirror, "connected");
            foreach (var input in new string?[] { null, "1", null, "0" })
            {
                int old = panel.Values.Count;
                if (input != null) vm.WriteValue = input;
                Hit(input == null ? "KnxRead" : "KnxWrite");
                WaitUntil(() => panel.Values.Count > old, "group event");
                var row = panel.Values[0];
                Test(row.Address == group.Path && row.Length == 1 && row.Register == 2305 &&
                    row.Value.ToString() == (input ?? vm.Result) && row.Value == panel.Service.ReadBridge(group.Path), "group readback");
                values.Add(row.Value.ToString());
            }
            var current = new UiTrace(values.ToArray(), Groups(false), Groups(true), defaults);
            Test(values.TakeLast(4).SequenceEqual(["0", "1", "1", "0"]) && current.Requests.Length == 4 && current.Responses.Length == 4, "round trip");
            if (original != null)
            {
                Test(original.Values.SequenceEqual(current.Values), "original results " + string.Join(" ", original.Values));
                Test(original.Requests.SequenceEqual(current.Requests), "outbound " + string.Join(" ", original.Requests) + " / " + string.Join(" ", current.Requests));
                Test(original.Responses.SequenceEqual(current.Responses), "inbound " + string.Join(" ", original.Responses) + " / " + string.Join(" ", current.Responses));
            }
            Hit("InspectKnx");
            Test(panel.MirrorResult == "偏移 2305   =   0", "inspect bridge");
            Shot("knx");
            Hit("PauseKnx");
            gateway.Set(group, true);
            WaitUntil(() => panel.MirrorResult == "偏移 2305   =   1", "paused notification");
            Test(panel.Paused && panel.Values.Count == 4 && panel.Service.ReadBridge(group.Path) == 1, "pause without interrupting bridge");
            Hit("PauseKnx");
            gateway.Set(group, false);
            WaitUntil(() => panel.Values.Count == 5, "resume list");
            vm.Address = "1/2/3";
            panel.Selected = panel.Values.Last();
            Hit("ApplyKnxRow"); Test(vm.Address == group.Path, "select address");
            Hit("ClearKnx"); Test(panel.Values.Count == 0, "clear");
            vm.WriteValue = "2"; Hit("KnxWrite", false);
            Test(Groups(false).Length == 4 && vm.IsConnected, "invalid switch not sent");
            Hit("KnxRead"); Test(vm.Result == "0", "recover");
            Hit(vm.CompactConnection ? "CompactDisconnect" : "DisconnectButton");
            Test(!vm.IsConnected && !panel.Forward && !panel.CanInspect && !panel.Service.IsConnected, "disconnect resets forwarding");
            using (var socket = new TcpListener(IPAddress.Loopback, mirror)) socket.Start();
            panel.Mirror = false;
            vm.Restore(saved);
            Test(panel.Mirror && panel.BridgePort == mirror.ToString() && !panel.Forward && panel.ConversionInput == "1/1/1", "restore");
            Hit("ConnectButton");
            Test(vm.IsConnected && !panel.Forward && panel.CanInspect, "read-only reconnect");
            Await(gateway.StopAsync());
            WaitUntil(() => !vm.IsConnected && !vm.IsBusy && vm.HasError, "gateway closes channel");
            Test(panel.Service.BridgePort == null && !panel.CanInspect, "lost connection releases bridge");
            using (var socket = new TcpListener(IPAddress.Loopback, mirror)) socket.Start();

            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != preset && shell.ActiveSession is { IsBusy: false } || shell.IsError, "KNX F5");
            vm = shell.ActiveSession!;
            panel = vm.Knx!;
            Pump(450);
            Test(vm != preset && !preset.IsConnected && vm.IsConnected && vm.IsServerRunning && vm.LoopbackOnly &&
                vm.Host == "127.0.0.1" && vm.Result == "1" && panel.Forward && panel.Service.BridgePort > 0,
                "F5 " + vm.LastAction + " " + shell.Status);
            panel.Tab = 2;
            Hit("KnxInspect");
            Test(panel.LocalValue == "1", "local cache");
            panel.LocalValue = "0";
            Hit("KnxPublish");
            WaitUntil(() => panel.MirrorResult == "偏移 2305   =   0", "local publish");
            Shot("knx-gateway");
            panel.Tab = 3; Pump(300);
            Test(panel.Frames.Length >= 10 && panel.Sample.StartsWith("06 10"), "client traffic");
            Hit("KnxTrafficSource");
            Test(panel.GatewayTraffic && panel.Frames.Length == panel.Service.Gateway.Frames.Length && panel.Sample.StartsWith("06 10"), "gateway traffic");
            Shot("knx-frames");
            panel.Tab = 4;
            Hit("KnxExample");
            Test(panel.Example.Contains("KnxUdp") && panel.Example.Contains("0x0901") && panel.Example.Contains(vm.Port), "example");
            panel.Tab = 0;
            vm.ShowLog = false;
            window.Width = 1000;
            window.Height = 700;
            shell.Dark = true; Pump(380);
            Shot("knx-small");
            panel.Tab = 1; Pump(150);
            Hit("KnxConvert");
            Shot("knx-address-small");
            int udp = panel.Service.Gateway.Port;
            int tcp = panel.Service.BridgePort!.Value;
            Await(window.CloseDocumentsAsync());
            Test(!vm.IsConnected && !vm.IsServerRunning && shell.ServerCount == 0, "closed");
            using var udpTest = new UdpClient(new IPEndPoint(IPAddress.Loopback, udp));
            using var tcpTest = new TcpListener(IPAddress.Loopback, tcp);
            tcpTest.Start();
            Test(tcpTest.LocalEndpoint != null, "ports released");
            if (baseline && original != null) File.WriteAllText("docs/baseline/published-knx.json", JsonSerializer.Serialize(new
            {
                checks, addresses, original, avalonia = current, hardware = false,
                transport = "Published FormKnx controls with its own KnxUdp preconnected to localhost. The original fixed TCP 504 listener is not started. Compare group requests and notifications byte for byte."
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"KNX · {checks} UI checks · {original?.Requests.Length ?? 0} published requests compared.");
        }
        finally { Await(window.CloseDocumentsAsync()); Await(gateway.StopAsync()); }
    }
}
