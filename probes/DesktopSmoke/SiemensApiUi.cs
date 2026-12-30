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
    private static void CheckSiemensApi(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        const string key = "FormSiemensWebApi";
        int checks = 0;
        void Test(bool value, string label) { Check(value, "Siemens Web API · " + label); checks++; }
        void Shot(string file)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(510, 9)); Pump(220);
            Test(body.Extent.Width <= body.Viewport.Width + 1, "width " + body.Extent + " / " + body.Viewport);
            Capture(file);
        }
        var server = new IndustrialPlcService();
        int port = LoopbackPort.Select(false);
        var driver = PlcDrivers.Find(key);
        void Start() => Await(server.StartServerAsync(driver, port, PlcDrivers.All[driver].Defaults()));
        SiemensApiEvent[] original = [];
        UiTrace? published = null;
        List<string> results = [];
        try
        {
            if (installed)
            {
                Start();
                published = CaptureOriginal(0, key, port);
                original = server.Simulator.SiemensApiHistory;
                Test(original.Length == 13, "original operations " + string.Join(",", original.Select(x => x.Method)));
                Await(server.StopServerAsync());
            }
            Start();
            var vm = window.OpenDevice(key); Pump(360);
            void Hit(string name, bool success = true)
            {
                Pump(50);
                var button = Named(name);
                button.BringIntoView(); Pump(100);
                Test(button.IsEffectivelyEnabled, name + " enabled");
                Click(button);
                WaitUntil(() => !vm.IsBusy, name);
                Test(success != vm.HasError, name + " · " + vm.LastAction);
            }
            Test(vm.IsSiemensApi && vm.SelectedTab == MainViewModel.SiemensApiTab && vm.Address == SiemensApi.Sample &&
                vm.ApiClockName == vm.ApiVariables && vm.Port == "443" && !vm.HasClientTrace && !vm.SupportsBatchPage && vm.AddressResults.Length == 6,
                $"defaults {vm.SelectedTab}/{vm.Address}/{vm.Port}/{vm.AddressResults.Length}");
            if (published != null) Test(published.Presets!.SequenceEqual([vm.Port, vm.ApiVariables, vm.ApiClockName]), "original defaults");
            Test(!Named("ApiReadMany").IsEffectivelyEnabled && ((TextBox)Named("SiemensPassword")).PasswordChar == '●', "initial state");
            vm.Port = port.ToString(); vm.Host = "127.0.0.1";
            vm.ApiUser = "do-not-save"; vm.ApiPassword = "do-not-save";
            var saved = vm.Snapshot(Guid.NewGuid().ToString("N"), "西门子 Web API");
            Test(!JsonSerializer.Serialize(saved).Contains("do-not-save"), "no credentials in saved device");
            Hit("ConnectButton");
            Test(vm.IsConnected && vm.ApiPassword == "" && vm.Negotiated == "本机模拟 · HTTP", "login");
            Hit("ApiReadRaw");
            Test(vm.ApiResult == "00 7B" && vm.ApiPane == 1, "raw data " + vm.ApiResult);
            results.Add(vm.ApiResult.Replace(" ", ""));
            Hit("ApiFill");
            Hit("ApiReadMany");
            Test(vm.ApiRows.Length == 5 && vm.ApiRows.Select(x => x.Display).SequenceEqual(["123", "456", "25.5", "true", "装配线 A"]), "ordered results " + vm.ApiResult);
            results.Add(JsonSerializer.Serialize(JsonSerializer.Deserialize<object[]>(vm.ApiResult)));
            Shot("siemens-api");
            vm.ApiPane = 2; Pump(180);
            Test(vm.ApiCode.Contains("\\\"全局DB\\\".产品名") && !vm.ApiCode.Contains("do-not-save"), "escaped C# sample");
            Shot("siemens-api-code");
            Hit("WebVersion");
            Test(vm.ApiResult == "2.0", "version");
            Hit("WebPing");
            Test(vm.ApiResult == "成功", "ping");
            Hit("ApiTimeRead");
            Test(vm.ApiTime == "2026-01-02 10:20:30.000", "seed date");
            results.Add(vm.ApiTime[..19]);
            vm.ApiTime = "2024-02-29 23:59:58.678";
            Hit("ApiTimeWrite");
            vm.ApiTime = "";
            Hit("ApiTimeRead");
            Test(vm.ApiTime == "2024-02-29 23:59:58.678", "round trip date");
            results.Add(vm.ApiTime[..19]);
            Test(vm.CompactConnection && vm.ConnectionSummary.Contains(port.ToString()), "folded endpoint");
            Hit("FoldConnection");
            Test(!vm.CompactConnection && Named("DisconnectButton").IsEffectivelyVisible, "expand parameters");
            Hit("FoldConnection");
            Hit("CompactDisconnect");
            Test(!vm.IsConnected && vm.ApiPassword == "" && vm.ApiRows.Length == 0, "logout");
            var events = server.Simulator.SiemensApiHistory;
            Test(events.Length == 13 && events[^1].Method == "Api.Logout", "web operations " + events.Length);
            if (published != null)
            {
                var expected = published.Values;
                Test(expected.Length == 4, "published outputs");
                expected[0] = expected[0].Split('：').Last().Replace(" ", "");
                expected[1] = JsonSerializer.Serialize(JsonSerializer.Deserialize<object[]>(expected[1]));
                Test(results.SequenceEqual(expected), "outputs " + string.Join(" | ", expected) + " vs " + string.Join(" | ", results));
                for (int i = 0; i < original.Length; i++) Test(original[i] == events[i], $"method {i} · {original[i]} vs {events[i]}");
            }
            Await(server.StopServerAsync());
            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != vm && shell.ActiveSession is { IsMonitoring: true, IsBusy: false } || shell.IsError, "Web API F5");
            vm = shell.ActiveSession!;
            Test(vm.IsSiemensApi && vm.IsServerRunning && vm.IsConnected && !vm.CanChangeBindAddress && vm.LoopbackOnly &&
                vm.ApiUser == "" && vm.ApiPassword == "" && vm.ApiClockName == SiemensApi.Clock && !vm.RecordFrames && !vm.TraceRecording, "F5 " + vm.LastAction);
            WaitUntil(() => vm.CurveCategories.Count >= 2, "Web API trend");
            Test(vm.Tags.Count == 2 && vm.Tags.All(x => x.Error == "") && vm.IsSimulating, "two loopback tags");
            Hit("ApiReadMany");
            Test(vm.ApiRows.Length == 5 && vm.IsMonitoring, "special read during monitoring");
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(350);
            Shot("siemens-api-small");
            var endpoint = (TextBlock)Named("ConnectionInfo");
            var required = new TextBlock { Text = vm.Host + ":" + vm.Port + "…", FontFamily = endpoint.FontFamily, FontSize = endpoint.FontSize };
            required.Measure(Size.Infinity);
            Test(endpoint.Bounds.Width >= required.DesiredSize.Width, "endpoint available width " + endpoint.Bounds.Width);
            var grid = Named("ApiGrid");
            var actual = grid.TranslatePoint(new Point(0, grid.Bounds.Height), Named("BodyScroll"));
            Test(actual.HasValue && actual.Value.Y <= Named("BodyScroll").Bounds.Height + 1, "all 5 rows visible " + actual);
            Hit("WebCPU");
            Test(vm.ApiResult == "RUN", "operating mode");
            Hit("ApiReadRaw", false);
            Test(vm.ApiResult.Contains("一个变量") && !vm.ApiRows.Any(), "invalid raw input");
            vm.ApiTime = "2023-02-29";
            Hit("ApiTimeWrite", false);
            Test(vm.ApiResult.Contains("有效日期"), "invalid date");
            vm.ApiVariables = "unknown";
            Hit("ApiReadMany", false);
            Test(vm.ApiResult.Contains("没有该变量"), "missing variable");
            Execute(vm.StopTableCommand);
            Execute(vm.StopSimulationCommand);
            vm.SelectedTab = 0;
            vm.Address = SiemensApi.Sample; vm.DataType = "Int16"; vm.Length = "1"; vm.WriteValue = "-482";
            Execute(vm.WriteCommand); Execute(vm.ReadCommand);
            Test(!vm.HasError && vm.Result.Contains("-482"), "typed write/read · " + vm.Result);
            vm.SelectedTab = MainViewModel.ServerTab; vm.ServerPane = 2;
            vm.RefreshServerDisplay(); Pump(270);
            Test(vm.ShowApiCalls && !vm.ShowFrames && vm.ServerFrames.Length == 0 &&
                vm.ApiCalls.Any(x => x.Method == "PlcProgram.Write" && x.Value == "[254,30]") &&
                !JsonSerializer.Serialize(vm.ApiCalls).Contains("do-not-save"), "sanitized journal");
            Shot("siemens-api-server");
            Await(window.CloseDocumentsAsync());
            Test(!vm.IsConnected && !vm.IsServerRunning && shell.ServerCount == 0, "all closed");
            foreach (var testPort in new[] { port, int.Parse(vm.ServerPort) })
            {
                using var socket = new TcpListener(IPAddress.Loopback, testPort);
                socket.Start(); Test(socket.LocalEndpoint != null, "port released");
            }
            if (baseline && installed) File.WriteAllText("docs/baseline/published-siemens-api.json", JsonSerializer.Serialize(new
            {
                checks, originalDefaults = published!.Presets, results, original, avalonia = events,
                transport = "HTTP loopback with empty credentials, normalized JSON-RPC methods and values", hardware = false
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Siemens Web API · {checks} UI checks · {original.Length} original calls compared.");
        }
        finally { Await(window.CloseDocumentsAsync()); Await(server.StopServerAsync()); }
    }
}
