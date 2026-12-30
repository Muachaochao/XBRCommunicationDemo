using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckS7Plus(WorkspaceViewModel shell)
    {
        const string key = "FormSiemensS7Plus";
        int checks = 0;
        void Test(bool ok, string field) { Check(ok, "S7-PLUS · " + field); checks++; }
        void Shot(string name)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(500, 10)); Pump(280);
            Test(body.Extent.Width <= body.Viewport.Width + 1, "overflow " + body.Extent + " / " + body.Viewport);
            Capture(name);
        }
        try
        {
            var preset = window.OpenDevice(key);
            Pump(320);
            Test(preset.IsS7Plus && !preset.IsS7Classic && preset.Port == "102" && preset.Rack == "0" &&
                preset.Slot == "0" && preset.LocalTsap == "", "default pipe and XML fields");
            Test(!preset.IsConnected && preset.Address == S7Training.First && preset.BatchAddress == S7Training.First &&
                preset.AddressResults.Length == 3 && !preset.Types.Contains("S7 STRING"), "manual addresses");
            Test(preset.SelectedTab == 0 && preset.Browser is { Ready: false }, "initial tab");
            Shot("s7-plus-settings");
            preset.SelectedTab = MainViewModel.S7BrowserTab; Pump(420);
            Test(!Named("BrowseBlocks").IsEffectivelyEnabled && !Named("ResolveSymbol").IsEffectivelyEnabled, "disconnected");
            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != preset && shell.ActiveSession is { IsBusy: false } || shell.IsError, "F5");
            var vm = shell.ActiveSession!;
            var browser = vm.Browser!;
            Pump(410);
            Test(vm != preset && vm.IsConnected && vm.IsServerRunning && vm.IsMonitoring && vm.IsSimulating &&
                vm.Host == "127.0.0.1" && vm.LoopbackOnly && !vm.CanChangeBindAddress && !preset.IsConnected,
                "F5 " + vm.LastAction + " " + shell.Status);
            Test(vm.CompactConnection && vm.SelectedTab == MainViewModel.S7BrowserTab && browser.Mode.Contains("S7-1200")
                && vm.Negotiated == S7Training.Notice && browser.Connection.Contains("PDU"), "must label standard S7 training");
            Test(vm.Tags.Select(t => t.Address).SequenceEqual([S7Training.First, S7Training.Second]) &&
                vm.Tags.All(t => t.Error == ""), "two points");
            Test(browser.Roots.Count == 1 && browser.Roots[0].Children.Count == 2 &&
                browser.Current?.Label == "过程数据" && browser.Entries.Length == 7, "automatic catalog");
            Test(browser.Entries.Count(e => e.Value.Length > 0) == 5 &&
                browser.Entries[3].Value == "12.5" && browser.Entries[4].Value == "123456", "scalar rows");
            Test(!Named("AddSymbol").IsEffectivelyEnabled && Named("ReadSymbolPage").IsEffectivelyEnabled,
                "lock point edits while monitoring");
            var columns = ((DataGrid)Named("SymbolGrid")).Columns;
            Test(columns.Count == 6 && columns.All(c => c.IsVisible && c.ActualWidth >= 90), "full columns");
            Shot("s7-plus-browser");

            void Hit(string name, bool error = false)
            {
                Pump(60);
                var control = Named(name);
                Test(control.IsEffectivelyEnabled, name + " disabled · " + browser.Message);
                control.BringIntoView(); Pump(100);
                Click(control);
                WaitUntil(() => !vm.IsBusy, "waiting " + name);
                Test(error == vm.HasError, name + " · " + vm.LastAction);
            }
            void Select(string name)
            {
                var entry = browser.Entries.Single(e => e.Field.Name == name);
                var grid = (DataGrid)Named("SymbolGrid");
                grid.ScrollIntoView(entry, grid.Columns[0]); Pump(140);
                grid.SelectedItem = entry;
                Pump(100);
                Test(browser.Selected == entry, "selection " + name);
            }
            void Back()
            {
                vm.SelectedTab = MainViewModel.S7BrowserTab; Pump(280);
                Test(Named("SymbolGrid").IsEffectivelyVisible, "return to browser");
            }

            Hit("StopSymbolTable");
            WaitUntil(() => !vm.IsMonitoring, "stop monitor");
            Execute(vm.StopSimulationCommand);
            Test(!vm.IsSimulating && vm.IsConnected, "stop simulation");
            Hit("BrowseBlocks");
            Test(browser.Entries.Length == 2 && browser.Entries[0].Field.Kind == S7SymbolKind.Block &&
                (string)((DataGrid)Named("SymbolGrid")).Columns[1].Header! == "RelationId", "block headers");
            Select("过程数据");
            Hit("OpenSymbol");
            Test(browser.Entries.Length == 7 && !browser.CanNext && !browser.CanPrevious, "open DB");
            Select("采样");
            Hit("OpenSymbol");
            Test(browser.Entries.Length == 4 && browser.Entries[3].Field.Path == "'过程数据'.'采样'[3]", "array expansion");
            Hit("ReadSymbolPage");
            Test(browser.Entries.Select(e => e.Value).SequenceEqual(["200", "201", "202", "203"]), "array values");
            Select("采样[2]");
            Hit("ResolveSymbol");
            Test(browser.Resolved == "8A0E0001.18.2", "resolve index");
            Shot("s7-plus-array");
            Hit("UseSymbol");
            Test(vm.SelectedTab == 0 && vm.Address == "8A0E0001.18.2" && vm.DataType == "Int16", "fill numeric LID");
            vm.WriteValue = "914";
            Hit("WriteButton");
            Hit("ReadButton");
            Test(vm.Result == "914", "typed write and read " + vm.LastAction);
            Back();
            Select("采样[2]");
            Hit("OpenSymbol");
            Test(browser.Selected!.Value == "914", "read back through tag");
            Hit("UseSymbolName");
            Test(vm.Address == "'过程数据'.'采样'[2]" && vm.SelectedTab == 0, "fill symbolic name");
            Hit("ReadButton");
            Test(vm.Result == "914", "symbolic read " + vm.LastAction);
            Back();
            Hit("ParentBranch");
            Select("工位");
            Hit("OpenSymbol");
            Test(browser.Entries.Length == 2 && browser.Entries[0].Field.ValueType == "UInt16", "structure");
            ((TextBox)Named("SymbolFilter")).Text = "工装";
            Pump(120);
            Test(browser.Entries.Length == 1 && browser.Selected?.Field.Name == "工装号", "filter by name");
            Hit("ReadSymbolPage");
            Test(browser.Entries[0].Value == "50001", "unsigned member");
            Hit("AddSymbol");
            Test(vm.SelectedTab == 2 && vm.Tags.Count == 3 && vm.SelectedTag?.DataTypeCode == "ushort", "add to table");
            Back();
            Hit("AddSymbol");
            Test(vm.Tags.Count == 3, "no duplicate");
            Back();
            Hit("ParentBranch");
            Select("流量");
            var text = Named("SymbolGrid").GetVisualDescendants().OfType<TextBlock>().First(c => c.IsEffectivelyVisible && c.Text == "流量");
            Click(text, 2);
            WaitUntil(() => !vm.IsBusy && browser.Selected?.Value == "12.5", "double tap scalar");
            Test(browser.Selected?.Field.Name == "流量", "double tapped row");
            Hit("ResolveSymbol");
            Test(browser.Resolved == "8A0E0001.12", "typed resolution");
            ((TextBox)Named("SymbolName")).Text = "'未知'.'错误'";
            Pump(140);
            Test(!Named("UseSymbolName").IsEffectivelyEnabled, "modified path must not fill a different selected symbol");
            Hit("ResolveSymbol", true);
            Test(browser.Resolved == "" && browser.Message.Contains("示例工程"), "clear stale result");
            Hit("ReadSymbolPage");
            Test(vm.IsConnected && !vm.HasError, "recover after invalid path");
            Select("入口温度");
            Select("流量");
            Hit("ResolveSymbol");
            window.Width = 1000;
            window.Height = 700;
            shell.Dark = true;
            vm.ShowLog = false;
            Pump(360);
            Test(!columns[2].IsVisible && !columns[5].IsVisible && columns[4].IsVisible &&
                columns[4].ActualWidth >= 90 && columns[3].ActualWidth >= 103, "narrow values " + string.Join(", ", columns.Select(c => c.ActualWidth)));
            Test(((SelectableTextBlock)Named("SelectedSymbolInfo")).Text!.Contains("0x8") &&
                browser.VariableName == "'过程数据'.'流量'", "selected code and tag remain available");
            Shot("s7-plus-small");
            ((TextBox)Named("SymbolPeriod")).Text = "0";
            Hit("StartSymbolRefresh");
            Test(!vm.IsPolling && browser.Message.Contains("间隔"), "refuse invalid delay");
            ((TextBox)Named("SymbolPeriod")).Text = "100";
            browser.Filter = "温度";
            Pump(150);
            Test(browser.Entries.Length == 2, "filter visible rows");
            var before = browser.Entries[0].Time;
            Hit("StartSymbolRefresh");
            WaitUntil(() => browser.Refreshing && vm.IsPolling && browser.Entries[0].Time != before, "visible row refresh " + browser.Message);
            Test(!Named("BrowseBlocks").IsEffectivelyEnabled && !Named("UseSymbol").IsEffectivelyEnabled, "freeze while polling");
            Hit("StopSymbolRefresh");
            WaitUntil(() => !browser.Refreshing && !vm.IsPolling, "stop refresh");
            var stopped = browser.Entries[0].Time;
            Pump(320);
            Test(stopped == browser.Entries[0].Time, "stopped values stable");
            Hit("StartSymbolRefresh");
            vm.SelectedTab = 0;
            WaitUntil(() => !browser.Refreshing && !vm.IsPolling, "tab change stops refresh");
            Back();
            Hit("StartSymbolRefresh");
            var pane = window.Dock.ActivePane!;
            window.OpenDevice("FormModbus");
            WaitUntil(() => !vm.IsPolling && !browser.Refreshing, "hidden document stops browser timer");
            window.Dock.Activate(pane); Pump(250);
            Hit("StartSymbolRefresh");
            Hit("CompactDisconnect");
            Test(!vm.IsConnected && !vm.IsPolling && vm.IsServerRunning && browser.Roots.Count == 0 &&
                browser.Current == null && browser.Entries.Length == 0 && browser.Selected == null && browser.Resolved == "", "session cleanup");
            Execute(vm.ConnectCommand);
            Test(vm.IsConnected && browser.Ready && browser.Entries.Length == 0, "reconnect without stale selection");
            Back();
            Hit("BrowseBlocks");
            Test(browser.Entries.Length == 2, "fresh DB tree");
            var target = Named("SymbolTree").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "能耗" && t.IsEffectivelyVisible);
            Click(target);
            WaitUntil(() => !vm.IsBusy && browser.Current?.Label == "能耗", "tree click");
            Hit("ReadSymbolPage");
            Test(browser.Entries.Length == 2 && browser.Entries[0].Value == "8.25", "second DB");
            Hit("StartSymbolRefresh");
            Await(window.CloseDocumentsAsync());
            Test(!vm.IsConnected && !vm.IsServerRunning && !vm.IsPolling && !browser.Refreshing &&
                shell.ServerCount == 0 && shell.DocumentCount == 0, "close during auto refresh");
            Console.WriteLine($"S7-PLUS · {checks} UI checks passed · S7-1200 practice project.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
