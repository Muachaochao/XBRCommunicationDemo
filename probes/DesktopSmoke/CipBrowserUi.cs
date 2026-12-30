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
    private static void CheckCipBrowser(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        const string key = "FormAllenBrandlyBrowser";
        var plc = new IndustrialPlcService();
        int checks = 0, port = LoopbackPort.Select();
        int driver = PlcDrivers.Find(key);
        var values = new List<string>();
        void Test(bool ok, string label) { Check(ok, "CIP Browser · " + label); checks++; }
        void Shot(string name)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(570, 10)); Pump(250);
            Test(body.Extent.Width <= body.Viewport.Width + 1, name + " overflow " + body.Extent + " / " + body.Viewport);
            Capture(name);
        }
        UiTrace Snapshot(string[] labels, string[]? fields)
        {
            var frames = plc.Simulator.Traffic.Frames().Reverse().ToArray();
            Test(!frames.Any(f => f.Truncated), "intact frames");
            string[] Bytes(bool incoming) => frames.Where(f => f.IsReceive == incoming)
                .Select(f => f.Hex.Replace(" ", "")).ToArray();
            return new(labels, Bytes(true), Bytes(false), fields);
        }
        try
        {
            UiTrace? original = null;
            if (installed)
            {
                Await(plc.StartServerAsync(driver, port));
                var published = CaptureOriginal(0, key, port);
                original = Snapshot(published.Values, published.Presets);
                Await(plc.StopServerAsync());
                Console.WriteLine($"Original CIP · {original.Values.Length} rows, {original.Requests.Length} requests, {original.Responses.Length} replies.");
            }
            Await(plc.StartServerAsync(driver, port));
            var vm = window.OpenDevice(key);
            Pump(380);
            var browser = vm.CipTags!;
            Test(vm.IsCipBrowser && vm.IsCip && vm.HasCipBrowser && vm.SelectedTab == MainViewModel.CipBrowserTab, "native tab " + vm.SelectedTab);
            Test(vm.Port == "44818" && vm.Host == "127.0.0.1" && vm.Slot == "0" && vm.CipRoute.Length == 0 &&
                vm.LoopbackOnly && !vm.CanChangeBindAddress && !browser.Ready && browser.Filter.Length == 0, "defaults");
            Test(!Named("CipRefresh").IsEffectivelyEnabled && !Named("CipShow").IsEffectivelyEnabled && Named("CipRouter").IsEffectivelyVisible, "disconnected controls");
            Shot("cip-settings");
            var settings = (ScrollViewer)Named("BodyScroll");
            Test(settings.Extent.Height <= settings.Viewport.Height + 1, "disconnected form height " + settings.Extent + "/" + settings.Viewport);
            void Hit(string name, bool error = false)
            {
                Pump(60);
                var ctl = Named(name);
                Test(ctl.IsEffectivelyEnabled, name + " disabled · " + browser.Message);
                ctl.BringIntoView(); Pump(90);
                Click(ctl);
                WaitUntil(() => !vm.IsBusy, "waiting for " + name);
                Test(vm.HasError == error, name + " · " + vm.LastAction);
            }
            void Row(string name)
            {
                var row = browser.Rows.Single(r => r.Name == name);
                var grid = (DataGrid)Named("CipGrid");
                grid.ScrollIntoView(row, grid.Columns[2]); Pump(130);
                grid.SelectedItem = row;
                Pump(80);
                Test(browser.Selected == row && browser.Path == row.Path, "row " + name);
            }
            void Tree(string name)
            {
                var label = Named("CipTree").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == name && t.IsEffectivelyVisible);
                label.BringIntoView(); Pump(100); Click(label); Pump(100);
                Test(browser.Current?.Name == name, "tree " + name + " actual " + browser.Current?.Name);
            }
            void List(string path)
            {
                values.Add(path + "|" + (browser.Current?.Path ?? "") + "|" + browser.Rows.Length);
                foreach (var row in browser.Rows)
                {
                    Test(row.Error == "", "value " + row.Name + " " + row.Error);
                    values.Add(string.Join("|", row.Number, row.Name, row.Code, row.TypeName, row.Value));
                }
            }
            var presets = new[] { vm.Port, vm.Slot, vm.CipRoute.Length.ToString(), browser.Filter.Length.ToString(), "", "" };
            vm.Port = port.ToString();
            Hit("ConnectButton");
            Test(vm.IsConnected && vm.CompactConnection && browser.Rows.Length == 20 && browser.Roots.Length == 1 &&
                browser.Roots[0].Children.Length == 20 && browser.CountInfo.Contains("5 模板"), "auto browse · " + browser.CountInfo);
            var columns = ((DataGrid)Named("CipGrid")).Columns;
            presets[4] = browser.Roots[0].Name;
            presets[5] = string.Join(",", columns.Select(column => column.Header?.ToString() switch
            {
                "序号" => "Number", "名称" => "Name", "类型" => "TypeName", "当前值" => "Value", var header => header
            }));
            Test(columns.Count == 6 && columns.All(c => c.IsVisible), "six columns");
            values.Add(string.Join(",", browser.Roots[0].Children.Select(item => item.Path)));
            Hit("CipShow");
            List("Values");
            Test(browser.Rows.Count(r => r.Value.Length > 0) == 15, "root values");
            Shot("cip-browser");
            Tree("TEST");
            Hit("CipShow"); List("TEST");
            Test(browser.Rows.Single(r => r.Name == "Temperature").Value == "23.5", "float member");
            Shot("cip-members");
            Tree("TIMER1");
            Hit("CipShow"); List("TIMER1");
            Tree("COUNT");
            Hit("CipShow"); List("COUNT");
            Tree("peifangs");
            Hit("CipShow"); List("peifangs");
            Row("Stages"); Hit("CipOpen");
            Test(browser.Rows.Length == 2, "two stages");
            Row("Stages[1]"); Hit("CipOpen"); Hit("CipShow"); List("peifangs.Stages[1]");
            Test(browser.Rows.Single(i => i.Name == "PRE").Value == "1500", "preset of nested timer");
            Tree("Program:MainProgram.SCL_01");
            Hit("CipShow"); List("Program:MainProgram.SCL_01");
            browser.Filter = "^(TEST|TIMER1)$";
            Hit("CipRefresh");
            values.Add(browser.Rows.Length + "|" + string.Join(",", browser.Roots[0].Children.Select(item => item.Path)));
            Test(values.Last() == "20|TEST,TIMER1", "regex retains root grid");
            Hit("CompactDisconnect");
            Test(!vm.IsConnected && browser.Roots.Length == 0 && browser.Rows.Length == 0 && browser.Path.Length == 0, "cleanup");
            var native = Snapshot(values.ToArray(), presets);
            Test(native.Requests.Length >= 37 && native.Responses.Length >= 37, "application requests captured");
            void Compare(string part, string[] first, string[] second)
            {
                Test(first.Length == second.Length, part + " count " + first.Length + "/" + second.Length);
                for (int i = 0; i < first.Length; i++)
                    Test(first[i] == second[i], part + " " + i + " " + first[i] + " / " + second[i]);
            }
            if (original != null)
            {
                var classic = CanonicalPlc("FormAllenBrandly", original);
                var modern = CanonicalPlc("FormAllenBrandly", native);
                Compare("preset", original.Presets!, presets);
                Compare("value", original.Values, native.Values);
                Compare("request", classic.Requests, modern.Requests);
                Compare("response", classic.Responses, modern.Responses);
            }
            browser.Filter = "";
            Hit("ConnectButton");
            Test(browser.Rows.Length == 20 && browser.Rows.All(row => row.Value == ""), "reconnected without stale values");
            browser.Filter = "[";
            long received = plc.Simulator.Traffic.Counters.Received;
            Hit("CipRefresh", true);
            Test(browser.Rows.Length == 20 && received == plc.Simulator.Traffic.Counters.Received, "bad regex retains current tree");
            browser.Filter = "^T";
            Hit("CipRefresh");
            Tree("TEST"); Hit("CipShow");
            Row("Temperature");
            browser.WriteText = "26.75";
            Hit("CipWrite");
            Test(browser.Selected?.Value == "26.75" && browser.Path == "TEST.Temperature", "write readback");
            Hit("CipShow");
            Test(browser.Selected?.Value == "26.75", "whole structure sees write");
            Hit("CipUse");
            Test(vm.SelectedTab == 0 && vm.Address == "TEST.Temperature" && vm.DataType == "Float" && vm.WriteTarget == vm.Address,
                "reuse read/write page");
            void Back() { vm.SelectedTab = MainViewModel.CipBrowserTab; Pump(290); }
            Back();
            Row("Temperature"); Hit("CipAdd");
            Test(vm.SelectedTab == 2 && vm.Tags.Count == 1 && vm.SelectedTag?.Address == "TEST.Temperature" &&
                vm.SelectedTag.DataTypeCode == "float", "monitor this point");
            Back(); Row("Temperature"); Hit("CipAdd");
            Test(vm.Tags.Count == 1, "point table deduplication");
            Back(); Row("RPM"); Hit("CipOpen");
            Test(browser.Rows.Length == 3 && browser.Rows[2].Path == "TEST.RPM[2]", "expand short array");
            Hit("CipShow"); Row("RPM[2]");
            Test(browser.Selected?.Value == "940", "read array");
            browser.WriteText = "1111";
            Hit("CipWrite");
            Test(browser.Selected?.Value == "1111", "indexed write");
            Hit("CipParent"); Hit("CipShow"); Row("RPM");
            Test(browser.Selected!.Value.Contains("1111") && !Named("CipWrite").IsEffectivelyEnabled, "no array overwrite");
            Hit("CipParent");
            browser.Filter = ""; Hit("CipRefresh");
            Row("peifangs"); Hit("CipOpen");
            Row("Stages"); Hit("CipOpen");
            Row("Stages[1]"); Hit("CipOpen"); Hit("CipShow"); Row("PRE");
            Test(browser.Path == "peifangs.Stages[1].PRE" && browser.Selected?.Value == "1500", "nested field selection");
            Shot("cip-nested");
            window.Width = 1000; window.Height = 700; vm.ShowLog = false; shell.Dark = true; Pump(350);
            Shot("cip-small");
            Test(columns[2].IsVisible && columns[4].IsVisible && columns[5].IsVisible && columns[5].ActualWidth >= 96 &&
                !columns[0].IsVisible && !columns[1].IsVisible, "small columns");
            var visible = Named("BodyScroll").Bounds.Height;
            foreach (var name in new[] { "CipShow", "CipGrid", "CipUse", "CipWrite" })
            {
                var control = Named(name);
                var pos = control.TranslatePoint(default, Named("BodyScroll"));
                Test(pos is { } p && p.Y >= -1 && p.Y + control.Bounds.Height <= visible + 1,
                    name + " below fold " + pos?.Y + " + " + control.Bounds.Height + " / " + visible);
            }
            shell.Dark = false; window.Width = 1420; window.Height = 908; Pump(230);
            Hit("CompactDisconnect");
            Await(plc.StopServerAsync());
            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != vm && shell.ActiveSession is { IsBusy: false } || shell.IsError, "CIP F5");
            var practice = shell.ActiveSession!;
            Test(practice != vm && !vm.IsConnected && practice.IsConnected && practice.IsServerRunning &&
                practice.IsSimulating && practice.IsMonitoring && practice.SelectedTab == MainViewModel.CipBrowserTab,
                "F5 · " + practice.LastAction + " · " + shell.Status);
            int localPort = int.Parse(practice.Port);
            Test(practice.CipTags is { Rows.Length: 20, Mode: "本机模拟" } && practice.CipTags.Rows[0].Value == "100" &&
                practice.Tags.Count == 2 && practice.Tags.All(t => t.Error.Length == 0), "F5 sample values");
            vm = practice;
            browser = practice.CipTags!;
            Shot("cip-practice");
            Test(Named("CipTree").IsEffectivelyEnabled && Named("CipShow").IsEffectivelyEnabled, "browse while collecting");
            Tree("TEST"); Hit("CipShow"); Row("Temperature");
            Test(browser.Selected?.Value == "23.5" && !Named("CipWrite").IsEffectivelyEnabled &&
                !Named("CipAdd").IsEffectivelyEnabled && vm.IsMonitoring, "monitor and browser coexist, edits locked");
            Hit("CipStopMonitor");
            WaitUntil(() => !practice.IsMonitoring && browser.CanWrite && browser.CanAdd, "enable edits after stopping");
            Test(!vm.IsMonitoring && Named("CipWrite").IsEffectivelyEnabled && Named("CipAdd").IsEffectivelyEnabled, "edit lock released");
            vm.StartTableCommand.Execute(null);
            WaitUntil(() => practice.IsMonitoring, "resume monitoring");
            Await(window.CloseDocumentsAsync());
            Test(!practice.IsConnected && !practice.IsServerRunning && !practice.IsMonitoring && shell.DocumentCount == 0,
                "close monitoring and release server");
            using var rebind = new TcpListener(IPAddress.Loopback, localPort);
            rebind.Start();
            Test(rebind.LocalEndpoint != null, "practice port released");
            if (installed && baseline)
                File.WriteAllText("docs/baseline/published-cip-browser.json", JsonSerializer.Serialize(new
                {
                    checks, original, native, localOnly = true,
                    comparison = "Published controls vs Avalonia. Check nonzero EtherNet/IP session handle per direction before normalizing bytes 4-7. Compare all other bytes in order. Compare translated headers, values, type codes, names, selected paths and regex results."
                }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"CIP Browser · {checks} UI checks · {native.Values.Length} rows · {original?.Requests.Length ?? 0} requests, {original?.Responses.Length ?? 0} replies compared.");
        }
        finally { Await(window.CloseDocumentsAsync()); Await(plc.StopServerAsync()); }
    }
}
