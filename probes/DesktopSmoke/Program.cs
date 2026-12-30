using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using TKCode.Arc;
using DataGrid = Avalonia.Controls.DataGrid;
using Xbr.Communication;
using Xbr.Desktop;
using Xbr.Desktop.Models;
using Xbr.Desktop.Views;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    static MainWindow window = null!;
    static string output = "";
    static void Pump(int milliseconds = 0)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            if (milliseconds > 0) Thread.Sleep(6);
        } while (DateTime.UtcNow < end);
    }

    static void Capture(string name)
    {
        Pump(170);
        using var bitmap = window.CaptureRenderedFrame() ?? throw new Exception("No rendered frame");
        bitmap.Save(Path.Combine(output, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Console.WriteLine($"Rendered {name} · {bitmap.PixelSize}");
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Await(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump(10);
        Check(task.IsCompleted, "ViewModel command timed out");
        task.GetAwaiter().GetResult();
        Pump();
    }

    static void Execute(IAsyncRelayCommand command) => Await(command.ExecuteAsync(null));
    static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static Control Named(string name) => window.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(control => control.Name == name && control.IsEffectivelyVisible)
        ?? throw new InvalidOperationException($"Expected visible control {name} in the active document.");

    private static void Click(Control control, int clicks = 1)
    {
        Pump(100);
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("Missing hit target: " + control.Name);
        for (int i = 0; i < clicks; i++)
        {
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        Pump(150);
    }

    private static void Shortcut(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.Control)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Pump(130);
    }

    private static void WaitUntil(Func<bool> ready, string message)
    {
        var end = DateTime.UtcNow.AddSeconds(14);
        while (!ready() && DateTime.UtcNow < end) Pump(20);
        Check(ready(), message);
    }

    private static void CheckCatalog(WorkspaceViewModel shell)
    {
        Check(shell.FamilyCount == 47 && shell.PageCount == (FanucCncService.Available ? 238 : 237), "Unexpected original device count");
        foreach (var item in DeviceCatalog.Groups.Concat(DeviceCatalog.Pages.Values))
            Check(item.Icon.PixelSize.Width > 0, $"Missing device icon: {item.Key}");
        foreach (var entry in DeviceCatalog.Pages.Values.Where(page => page.IsNative))
        {
            var vm = new MainViewModel(entry);
            if (vm.ShowRegisterTabs && !vm.IsFanuc) Check(vm.HasExamples && vm.AddressResults.Length > 0, "Address examples missing for " + entry.Key);
            Check(vm.CanEditConnection && !vm.CanOperate, $"Disconnected state: {entry.Key}");
            int initial = entry.IsServer ? MainViewModel.ServerTab :
                entry.Key == "FormSiemensWebApi" ? MainViewModel.SiemensApiTab : 0;
            Check(vm.SelectedTab == initial, $"Wrong initial tab: {entry.Key}");
            Await(vm.CloseAsync());
        }
        Console.WriteLine($"Catalog: {shell.FamilyCount} groups, {shell.PageCount} pages, {shell.NativeCount} native sessions, all icons decoded.");
        shell.Query = "s71200";
        Check(shell.VisibleRows.Any(x => x.Key == "FormSiemensS1200"), "Shorthand device search");
        shell.Query = "西门子";
        Check(shell.VisibleGroups.Single().Key == "siemensNode", "Chinese search");
        shell.UseRegex = true;
        shell.Query = "s7-s(12|15)00";
        Check(shell.VisibleGroups.Single().Children.Count == 2, "Regex matching");
        shell.Query = "[";
        Check(shell.SearchError.Length > 0, "Invalid regex handling");
        shell.ClearFilterCommand.Execute(null);
        shell.OnlyNative = true;
        shell.OnlyServers = true;
        Check(shell.VisibleGroups.Count > 0 && shell.VisibleGroups.SelectMany(root => root.Children).All(p => p.IsServer && p.IsNative), "Service filter");
        shell.ClearFilterCommand.Execute(null);
        shell.ChangeSortCommand.Execute(null);
        Check(shell.SortOrder == 1, "Alphabetic sort");
        shell.SortOrder = 0;
        Pump(180);
        Shortcut(PhysicalKey.F1, RawInputModifiers.None);
        Capture("versions");
        Check(shell.Coverage.Contains($"{shell.PageCount} 个入口"), "Dynamic release information");
        Shortcut(PhysicalKey.Home);
    }

    private static void CheckPalette(WorkspaceViewModel shell)
    {
        var palette = window.FindControl<CommandPaletteDialog>("QuickOpen")!;
        Shortcut(PhysicalKey.P);
        WaitUntil(() => palette.IsOpen && palette.Palette is not null, "Ctrl+P did not open the command palette");
        Pump(250);
        window.KeyTextInput("西门子");
        Pump(100);
        Check(palette.Query == "西门子" && palette.Palette!.VisibleItems.Any(i => i.Id == "FormSiemensS1200"), "Chinese command search");
        Capture("quick-open");
        palette.Query = "s71200";
        Pump(120);
        Check(palette.Palette!.VisibleItems.First().Id == "FormSiemensS1200", "S7 shorthand search");
        Shortcut(PhysicalKey.Enter, RawInputModifiers.None);
        WaitUntil(() => !palette.IsOpen && shell.ActiveSession?.Page.Key == "FormSiemensS1200", "Enter did not route to S7-1200");
        Check(shell.DocumentCount == 1 && !shell.ActiveSession!.IsConnected, "Search selection unexpectedly opened a connection or another page");
        Shortcut(PhysicalKey.W);
        WaitUntil(() => shell.DocumentCount == 0, "Palette session still open");
        Click(Named("OpenPalette"));
        Pump(200);
        Check(palette.IsOpen && palette.Query == "", "Palette not reopened cleanly");
        Shortcut(PhysicalKey.Escape, RawInputModifiers.None);
        Check(!palette.IsOpen, "Escape did not close the command palette");
        shell.ClearRecentCommand.Execute(null);
    }

    private static void ExerciseWorkbench(WorkspaceViewModel shell, WorkspaceStore store)
    {
        CheckCatalog(shell);
        var family = shell.VisibleGroups.Single(g => g.Key == "siemensNode");
        var label = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == family.Label);
        Click(label);
        Check(family.IsExpanded && shell.VisibleRows.Contains(family.Children[0]), "Single click did not expand the vendor");
        var target = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "S7-S1200");
        Click(target, 2);
        Check(shell.DocumentCount == 1 && shell.ActiveSession?.Page.Key == "FormSiemensS1200", "Double click did not open exactly one document");
        var plc = shell.ActiveSession!;
        Click(Named("OptionsButton"));
        Capture("s7-options");
        Click(Named("OptionsButton"));
        plc.ServerPort = FreePort().ToString();
        Execute(plc.StartServerCommand);
        plc.UseSimulatorAsClientCommand.Execute(null);
        Click(Named("ConnectButton"));
        WaitUntil(() => !plc.IsBusy, "S7 connection pending");
        Check(plc.IsConnected && plc.IsServerRunning && !plc.CanEditConnection, plc.LastAction);
        plc.WriteValue = "123";
        Execute(plc.WriteCommand);
        Click(Named("ReadButton"));
        WaitUntil(() => !plc.IsBusy, "S7 read pending");
        Check(plc.Result == "123", "S7 button roundtrip failed: " + plc.LastAction);
        plc.IsSearching = true;
        Check(!plc.CanOperate, "Search should suspend reads");
        plc.IsSearching = false;
        Capture("s7");
        plc.BatchAddress = "M300";
        plc.BatchDisplay = "Int16";
        plc.BatchContent = "123, 456";
        Execute(plc.WriteBatchCommand);
        Check(!plc.HasError && plc.BatchCode.Contains("device.Write") && plc.BatchCode.Contains("007B01C8"), "S7 batch code: " + plc.BatchCode);
        plc.BatchCount = "4";
        Execute(plc.ReadBatchCommand);
        Check(plc.BatchContent.Contains("456"), "S7 batch read mismatch");
        var lastResult = plc.Result;
        Click(Named("BrowseExamplesButton"));
        Check(plc.SelectedTab == 10 && plc.AddressResults.Any(row => row.Address == "DB1.0"), "S7 addresses missing");
        Capture("address-guide");
        plc.AddressQuery = "内部寄存器";
        Pump(120);
        Check(plc.AddressResults.Any(row => row.Address == "M0"), "Address search by meaning");
        var example = Named("ExamplesGrid").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "M0");
        Click(example, 2);
        Check(plc.SelectedTab == 0 && plc.Address == "M0" && plc.Result == lastResult, "Double click filled an invalid address or issued an unexpected request");
        plc.BrowseExamplesCommand.Execute(null);
        plc.AddressQuery = "DB1.0";
        plc.SelectedExample = plc.AddressResults.First(row => row.Address == "DB1.0");
        plc.AddExampleCommand.Execute(null);
        Check(plc.SelectedTab == 2 && plc.Tags.Single().Address == "DB1.0", "Failed to add example to table");
        plc.SelectedTab = 0;
        Shortcut(PhysicalKey.K);
        Check(Named("SearchBox").IsFocused, "Ctrl+K did not focus the catalog");
        window.KeyTextInput("modbus tcp");
        Pump(160);
        Check(shell.Query.Contains("modbus", StringComparison.OrdinalIgnoreCase), "Keyboard search failed");
        Shortcut(PhysicalKey.Enter, RawInputModifiers.None);
        Check(shell.ActiveSession?.Page.Key == "FormModbus", "Enter key did not open Modbus TCP");
        var mb = shell.ActiveSession!;
        Check(mb != plc && shell.DocumentCount == 2 && plc.Result == lastResult && mb.Address == "100", "Independent state failed");
        shell.ClearFilterCommand.Execute(null);
        mb.TablePath = "point-table.xml";
        mb.MemoryPath = "memory.bin";
        mb.SimulationPath = "simulation-table.xml";
        mb.HistoryPath = "trend.csv";
        mb.ConfigPath = "modbus.xml";
        Capture("arc-modbus");
        mb.ServerPort = FreePort().ToString();
        Execute(mb.StartServerCommand);
        mb.UseSimulatorAsClientCommand.Execute(null);
        Execute(mb.ConnectCommand);
        Execute(mb.StartSimulationCommand);
        Pump(340);
        mb.DataType = "Int64";
        Execute(mb.ReadCommand);
        Check(long.TryParse(mb.Result, out var counter) && counter > 0, "Modbus simulation VM read failed: " + mb.Result);
        Execute(mb.StopSimulationCommand);
        mb.SelectedTab = 4;
        Capture("arc-plc-simulator");
        Check(mb.ServerPeers.Length == 1 && mb.PeerCount.EndsWith("1"), "Simulator peer list");
        Click(Named("ShowSimulation"));
        Check(mb.ShowSimulations && Named("SimulationGrid").IsEffectivelyVisible, "Service table did not open");
        Capture("server-expressions");
        Click(Named("ShowTraffic"));
        WaitUntil(() => mb.ShowFrames && mb.ServerFrames.Length >= 2, "No server traffic");
        Check(mb.ServerFrames.Any(f => f.IsReceive) && mb.ServerFrames.Any(f => !f.IsReceive) &&
              mb.SelectedFrameHex.Length > 0 && Named("ServerFrameList").IsEffectivelyVisible, "Server frame details");
        Capture("server-frames");
        var frameSequence = mb.ServerFrames[0].Sequence;
        mb.PauseFrames = true;
        Execute(mb.ReadCommand);
        Pump(500);
        Check(mb.ServerFrames[0].Sequence == frameSequence, "Pause refresh changed the list");
        mb.PauseFrames = false;
        WaitUntil(() => mb.ServerFrames[0].Sequence > frameSequence, "Resume refresh did not catch up");
        mb.ClearServerFramesCommand.Execute(null);
        Check(mb.ServerFrames.Length == 0 && mb.SelectedFrame == null, "Clear left an old frame");
        Click(Named("ShowPeers"));
        Check(mb.ShowServerPeers && ((DataGrid)Named("ServerPeerGrid")).ItemsSource.Cast<ServerPeer>().Count() == 1, "Online TCP sessions");
        Click(Named("ShowServiceLog"));
        Check(mb.ShowServiceLog && ((TextBox)Named("ServerEventLog")).Text!.Contains("服务端运行中"), "Server log missing");
        Click(Named("ShowMemory"));
        Check(mb.ShowMemory && !mb.ShowFrames && !mb.ShowServiceLog, "Data pool not restored");
        mb.SelectedTab = 1;
        mb.BatchParseEnabled = true;
        mb.BatchParseRows.Add(new() { Name = "counter", Type = "long", ByteIndex = "0" });
        mb.BatchParseRows.Add(new() { Name = "random", Type = "int", ByteIndex = "8" });
        Execute(mb.ReadBatchCommand);
        Check(!mb.HasError && mb.BatchCode.Contains("modbus.ByteTransform") && !mb.BatchCode.Contains("[变量名]"), "Batch example mismatch: " + mb.BatchCode);
        mb.BatchSearch = "00";
        mb.FindBatchTextCommand.Execute(null);
        Check(mb.BatchSelectionStart >= 0 && mb.BatchSearchInfo.Contains("字节偏移"), "Batch find");
        mb.BatchSearchRegex = true;
        mb.BatchSearch = "[0-9A-F]{2}";
        mb.FindBatchTextCommand.Execute(null);
        Check(mb.BatchSelectionEnd > mb.BatchSelectionStart, "Batch Regex");
        Capture("arc-batch-read");
        mb.SelectedTab = 6;
        mb.SpecialReadAddress = mb.SpecialWriteAddress = "120";
        mb.SpecialReadLength = "2";
        mb.SpecialWriteHex = "00 11 00 22";
        Execute(mb.ReadWriteCommand);
        Capture("arc-special");
        mb.SelectedTab = 7;
        mb.SearchStart = mb.SearchEnd = "1";
        Execute(mb.SearchStationsCommand);
        Pump(100);
        Check(mb.SearchMatches.Contains("站号 1"), "Station search failed " + mb.LastAction);
        Capture("arc-station-search");
        var source = SimulationRow.FromXml(XElement.Parse("<SimulateWrite Name='counter' Address='100' Time='100' Express='x * 10' Encoding='' Mark='test' Future='preserved'/>"));
        Check((string?)source.ToXml().Attribute("Future") == "preserved" && source.Definition().Expression == "x * 10", "Simulation XML roundtrip");
        Check(shell.ConnectedCount == 2 && shell.ServerCount == 2, "Session counters mismatch");
        var other = window.OpenDevice("FormModbus");
        Check(!other.IsConnected && other.Port == "502", "Reopened protocol is not independent");
        Shortcut(PhysicalKey.W);
        WaitUntil(() => shell.DocumentCount == 2, "Ctrl+W did not close the active document");
        Await(window.CloseDocumentsAsync());
        Check(!plc.IsServerRunning && !plc.IsConnected && !mb.IsConnected && !mb.IsServerRunning && !mb.IsSimulating, "Document cleanup failed");
        Check(shell.ConnectedCount + shell.ServerCount == 0, "Status counters did not reset");
        using (var released = new TcpListener(IPAddress.Loopback, int.Parse(plc.ServerPort))) released.Start();
        Shortcut(PhysicalKey.Home);
        Click(Named("StartSample"));
        WaitUntil(() => shell.ActiveSession is { IsBusy: false, IsMonitoring: true } || shell.IsError, "Sample did not start");
        var demo = shell.ActiveSession!;
        Check(demo.IsConnected && demo.IsSimulating && demo.SelectedTab == 3 && demo.Tags.Count == 2, shell.Status);
        demo.TablePath = "point-table.xml";
        demo.HistoryPath = "trend.csv";
        demo.Tags[1].CurveDashed = true;
        demo.CurveStrokeWidth = 3;
        Pump(3500);
        Check(((LineChart)Named("CurveChart")).Series.Count == 2 && demo.CurveCategories.Count > 4, "Missing live chart series");
        Capture("arc-live-curve");
        demo.SelectedTab = 2;
        Capture("arc-data-table");
        shell.Dark = true;
        Capture("table-dark");
        shell.Save(demo, "本机温度模拟");
        var copy = new WorkspaceViewModel(store);
        var saved = copy.Saved.Single();
        Check(copy.Dark && copy.HasRecent, "Theme / recent work lost");
        var optionalStore = new WorkspaceStore(Path.Combine(Path.GetDirectoryName(store.PathName)!, "optional.json"));
        optionalStore.Save(new WorkspaceSettings { Saved = [saved, saved with { Form = "FutureModule", Id = "other" }] });
        var optional = new WorkspaceViewModel(optionalStore);
        Check(optional.Saved.Count == 1, "Unsupported page should not be offered");
        optional.Persist();
        Check(optionalStore.Load().Saved.Count == 2, "Saved profile lost while a module is unavailable");
        File.Delete(optionalStore.PathName);
        var restored = window.OpenDevice(saved.Form, saved);
        Check(!restored.IsConnected && !restored.IsServerRunning && restored.Tags.Count == 2 && restored.Tags[1].CurveDashed, "Restored device is invalid");
        window.Dock.Activate(window.Dock.Workspace.FindPane("saved")!);
        Capture("saved");
        shell.Dark = false;
        shell.LockLayout = true;
        Pump(100);
        Check(window.Dock.IsLocked, "Layout lock did not apply");
        Shortcut(PhysicalKey.W);
        WaitUntil(() => shell.DocumentCount == 1, "Ctrl+W blocked with locked layout");
        Check(shell.LockLayout && window.Dock.IsLocked, "Closing a pane changed the layout preference");
        Await(window.CloseDocumentsAsync());
        Check(shell.DocumentCount == 0 && window.Dock.IsLocked, "Close all did not release locked documents");
        shell.LockLayout = false;
        Pump(100);
        Check(!window.Dock.IsLocked, "Closing a locked document detached the binding");
        Check(!demo.IsMonitoring && !demo.IsSimulating, "Sampling not stopped on close");
        shell.Delete(shell.Saved.Single());
        Check(!new WorkspaceViewModel(store).HasSaved, "Bookmark removal failed");
        window.Dock.Activate(window.Dock.Workspace.FindPane("devices")!);
        var robot = window.OpenDevice("FormABBWebApi");
        Await(robot.StartDemoAsync());
        Check(robot.IsConnected && robot.Result.Contains("motoron"), "ABB failed: " + robot.LastAction);
        robot.RobotIndex = 5;
        Execute(robot.ReadRobotCommand);
        Check(robot.Result.Contains("515"), "ABB pose failed");
        shell.Save(robot, "ABB 测试");
        Check(!File.ReadAllText(store.PathName).Contains(robot.RobotPassword), "Robot password persisted");
        Capture("abb");
        var kuka = window.OpenDevice("FormKuka");
        Await(kuka.StartDemoAsync());
        Check(kuka.Result == "60" && kuka.Address == "$OV_PRO", "KUKA variable read failed: " + kuka.LastAction);
        kuka.WriteVariable = "R1";
        kuka.RobotValue = "456";
        Execute(kuka.WriteRobotCommand);
        Check(kuka.Result == "456", "KUKA variable write failed");
        Capture("kuka");
        var yrc = window.OpenDevice("FormYRC1000");
        Await(yrc.StartDemoAsync());
        yrc.RobotIndex = 2;
        Execute(yrc.ReadRobotCommand);
        Check(yrc.Result.Contains("515"), yrc.LastAction);
        Capture("yaskawa");
        var fanuc = window.OpenDevice("FormFanucRobot");
        Await(fanuc.StartDemoAsync());
        Check(fanuc.IsConnected, "FANUC connection failed: " + fanuc.LastAction);
        Execute(fanuc.StopTableCommand);
        fanuc.SelectedTab = 9;
        Execute(fanuc.ReadFanucCommand);
        Check(!fanuc.HasError && fanuc.FanucData.Length > 0, "FANUC pose failed: " + fanuc.LastAction);
        Capture("fanuc");
        Await(window.CloseDocumentsAsync());
        Check(!robot.IsConnected && !kuka.IsConnected && !fanuc.IsConnected, "Robot cleanup failed");
        var efort = window.OpenDevice("FormEfort");
        Await(efort.StartDemoAsync());
        Check(efort.RobotPose.Length == 6 && efort.RobotJoints.Length == 7 && efort.PoseSummary.Contains("XBR_LINE"), efort.LastAction);
        efort.Interval = "100";
        efort.StartRobotRefreshCommand.Execute(null);
        WaitUntil(() => efort.Logs.Count(l => l.Contains("读取 STATE")) >= 3, efort.LastAction);
        Capture("efort");
        Execute(efort.StopPollingCommand);
        var hyundai = window.OpenDevice("FormHyundaiUdp");
        Await(hyundai.StartDemoAsync());
        Check(hyundai.IsUdp && hyundai.IsHyundai && hyundai.RobotPose.Length == 6 && hyundai.RobotJoints.Length == 0, hyundai.LastAction);
        Execute(hyundai.ReadRobotCommand);
        Check(hyundai.PoseSummary.Contains("序号 2"), hyundai.LastAction);
        Capture("hyundai");
        var udpPort = int.Parse(hyundai.ServerPort);
        Await(window.CloseDocumentsAsync());
        using (new UdpClient(new IPEndPoint(IPAddress.Loopback, udpPort))) { }
        Check(!efort.IsPolling && !hyundai.IsConnected, "Telemetry cleanup failed");
        if (FanucCncService.Available)
        {
            var cnc = window.OpenDevice("FormFanucCncServer");
            Pump(180);
            Check(cnc.CncNodes.Count == 45 && cnc.CncTab == 1 && ((TabControl)Named("CncTabs")).SelectedIndex == 1, "CNC server UI");
            cnc.ServerPort = FreePort().ToString();
            Execute(cnc.StartServerCommand);
            Check(cnc.IsServerRunning, "CNC server start failed: " + cnc.LastAction);
            Click(Named("TestCncButton"));
            WaitUntil(() => !cnc.IsBusy && cnc.CncChecks.Count == 20, "CNC button failed: " + cnc.LastAction);
            Check(cnc.CncChecks.All(row => row.Success), "CNC self-test failure");
            Capture("cnc-server");
            cnc.CncTab = 2;
            Pump(120);
            cnc.CncPath = "fanuc-nodes.xml";
            Capture("cnc-editor");
            var first = cnc.CncNodes[0];
            cnc.SelectedCncNode = first;
            cnc.DuplicateCncNodeCommand.Execute(null);
            Check(cnc.CncNodes.Count == 46 && !cnc.CncNodes[1].Enabled, "Copy must not intercept requests");
            cnc.MoveCncNodeCommand.Execute("1");
            Check(cnc.SelectedCncNode == cnc.CncNodes[2], "Move CNC node");
            cnc.DeleteCncNodeCommand.Execute(null);
            Check(cnc.CncNodes.Count == 45 && cnc.CncNodes[0] == first, "Delete CNC node");
            Execute(cnc.ApplyCncNodesCommand);
            Check(!cnc.HasError, cnc.LastAction);
            cnc.CncPath = Path.Combine(Path.GetDirectoryName(store.PathName)!, "nodes.xml");
            Execute(cnc.SaveCncNodesCommand);
            Check(File.Exists(cnc.CncPath), "Missing CNC nodes");
            cnc.CncNodes.Clear();
            Execute(cnc.LoadCncNodesCommand);
            Check(cnc.CncNodes.Count == 45, "CNC load");
            File.Delete(cnc.CncPath);
            cnc.UseSimulatorAsClientCommand.Execute(null);
            Execute(cnc.ConnectCommand);
            cnc.CncIndex = 5;
            Execute(cnc.ReadCncCommand);
            Check(cnc.Result == "6002", "Program number: " + cnc.LastAction);
            cnc.CncIndex = 0;
            Execute(cnc.ReadCncCommand);
            Check(!cnc.HasError && cnc.Result.Length > 8, cnc.LastAction);
            Capture("cnc-client");
            Await(window.CloseDocumentsAsync());
            Check(!cnc.IsConnected && !cnc.IsServerRunning, "CNC cleanup");
        }
        var serial = window.OpenDevice("FormMelsecLinks");
        Pump(180);
        Check(serial.IsSerial && serial.UsingCom && serial.BaudRate == "9600" && serial.SerialDataBits == "7" &&
            serial.ParityIndex == 2 && serial.StopBitsIndex == 2 && serial.Station == "0", "FX Links serial defaults");
        serial.SerialName = "";
        Execute(serial.ConnectCommand);
        Check(serial.HasError && !serial.IsConnected, "Missing COM port accepted");
        serial.SerialName = "COM123";
        serial.RtsEnable = serial.DtrEnable = true;
        var savedSerial = serial.Snapshot("test", "FX Links");
        var copySerial = new MainViewModel(serial.Page);
        copySerial.Restore(savedSerial);
        Check(copySerial.UsingCom && copySerial.RtsEnable && copySerial.DtrEnable && copySerial.SerialName == "COM123", "COM settings lost");
        Await(copySerial.CloseAsync());
        serial.ClearLogCommand.Execute(null);
        Click(Named("OptionsButton"));
        Capture("serial-settings");
        Click(Named("LocalDemo"));
        WaitUntil(() => shell.ActiveSession is { IsMonitoring: true }, "Serial protocol demo failed");
        Check(shell.ActiveSession is { IsSerial: true, UsingCom: false } && !serial.IsConnected && serial.UsingCom, "Serial demo selected a real port");
        Await(window.CloseDocumentsAsync());
        var original = window.OpenDevice("FormInovanceSerialOverTcp");
        original.PlcSeries = "AM";
        original.Host = "192.0.2.1";
        Pump(180);
        Click(Named("LocalDemo"));
        WaitUntil(() => shell.ActiveSession is { IsMonitoring: true }, "Local demo did not start: " + shell.Status);
        var simulated = shell.ActiveSession!;
        Check(simulated != original && simulated.Host == "127.0.0.1" && simulated.Address == "MW100" &&
            simulated.PlcSeries == "AM" && original.Host == "192.0.2.1" && !original.IsConnected, "Demo isolation");
        Await(window.CloseDocumentsAsync());
        var estun = window.OpenDevice("FormEstunTcp");
        Await(estun.StartDemoAsync());
        Execute(estun.StopTableCommand);
        Execute(estun.ReadFanucCommand);
        Check(!estun.HasError && estun.FanucData.Contains("ManualMode"), "Estun state failed");
        Await(window.CloseDocumentsAsync());
        var mqtt = window.OpenDevice("FormMqttServer");
        Pump(150);
        Check(mqtt.MessageTab == 1, "Opening MQTT server");
        Shortcut(PhysicalKey.F5, RawInputModifiers.None);
        WaitUntil(() => shell.ActiveSession != mqtt && shell.ActiveSession?.Packets.Any(m => m.Direction == "订阅收到") == true,
            "F5 did not start MQTT");
        var local = shell.ActiveSession!;
        Check(local.IsSubscriber, "Launched wrong messaging client");
        local.MessageText = "压力 10.4 kPa";
        Click(Named("SendPacket"));
        WaitUntil(() => local.Packets.Any(m => m.Direction == "订阅收到" && m.Text.Contains("10.4")), "MQTT Send button failed");
        Capture("mqtt-client");
        local.MessageTab = 1;
        Execute(local.RefreshPeersCommand);
        Check(local.Peers.Count == 1, "MQTT session list");
        Capture("mqtt-server");
        local.ReceiveHex = true;
        Check(local.SelectedPacket != null && local.ReceivedBody == local.SelectedPacket.Hex, "Packet hex display");
        local.ClearPacketsCommand.Execute(null);
        Check(local.Packets.Count == 0 && local.ReceivedBody == "", "Packet clear failed");
        Await(window.CloseDocumentsAsync());
        var ws = window.OpenDevice("FormWebsocketQANet");
        Await(ws.StartDemoAsync());
        WaitUntil(() => ws.Packets.Any(m => m.Direction == "问答返回"), "WebSocket QA sample");
        Capture("websocket-qa");
        Await(window.CloseDocumentsAsync());
        VerifyMeters(shell);
        VerifyIec(shell);
        VerifyUtilities(shell);
        VerifyClientTraffic(shell);
        VerifyPlcOptions(shell);
        VerifyServerCenter(shell);
        VerifyCjt(shell);
        VerifyFreedom(shell);
        VerifyTerminal(shell);
        var server = window.OpenDevice("FormS7Server");
        Pump(180);
        Check(server.SelectedTab == 4 && ((TabControl)Named("WorkspaceTabs")).SelectedIndex == 4, "Opening service page did not select the server tab");
        Await(window.CloseDocumentsAsync());
        Shortcut(PhysicalKey.Home);
        Pump(120);
        shell.Query = "Robot";
        Capture("arc-protocol-catalog");
        shell.ClearFilterCommand.Execute(null);
        window.Width = 1000;
        window.Height = 700;
        Capture("arc-minimum-1000x700");
        var homeScroll = (ScrollViewer)Named("HomeScroll");
        Check(homeScroll.Extent.Width <= homeScroll.Viewport.Width + 2, "Home page overflow at minimum width");
        var small = window.OpenDevice("FormModbus");
        small.SelectedTab = 2;
        Capture("small-table");
        Check(!small.ShowLog, "Narrow table log should be collapsed");
        Click(Named("LogToggle"));
        Check(small.ShowLog && Named("LogList").IsEffectivelyVisible, "Log did not expand at minimum width");
        Click(Named("LogToggle"));
        Check(!small.ShowLog, "Log did not collapse");
        small.TablePath = "point-table.xml";
        var field = window.GetVisualDescendants().OfType<FileLocation>().First(x => x.IsEffectivelyVisible && x.Purpose == "点表");
        Check(field.Text == "point-table.xml" && field.InnerRightContent is StackPanel { Children.Count: 2 }, "Table path picker");
        field.SetCurrentValue(TextBox.TextProperty, "another-table.xml");
        Pump(50);
        Check(small.TablePath == "another-table.xml", "Path selection lost two-way binding");
        Check(((ScrollViewer)Named("BodyScroll")).Extent.Width <= ((ScrollViewer)Named("BodyScroll")).Viewport.Width + 2, "Table overflow at minimum width");
        Await(window.CloseDocumentsAsync());
        window.Width = 1600;
        window.Height = 1000;
        Capture("arc-expanded-1600x1000");
        shell.Dark = true;
        Capture("workbench-dark");
        shell.Dark = false;
        Shortcut(PhysicalKey.Home);
        window.Width = 1180;
        window.Height = 780;
        foreach (double scale in new[] { 1.25, 1.5, 2.0 })
        {
            window.SetRenderScaling(scale);
            Pump(220);
            Check(Math.Abs(window.RenderScaling - scale) < 0.01, "Render scaling");
            Capture("scale-" + (int)(scale * 100));
            var scroller = (ScrollViewer)Named("HomeScroll");
            Check(scroller.Extent.Width <= scroller.Viewport.Width + 2, "Home page overflow at " + scale);
        }
        window.SetRenderScaling(1.0);
        Check(!shell.IsError, shell.Status);
    }
    private static void VerifyLocalSessions(WorkspaceViewModel shell, bool baseline)
    {
        var failures = new List<string>();
        var evidence = new List<string> { "Group\tForm\tLabel\tSurface\tLocal check" };
        var count = 0;
        foreach (var page in DeviceCatalog.Pages.Values)
        {
            var row = $"{page.Group}\t{page.Key}\t{page.Label}\t";
            if (!page.IsNative)
            {
                evidence.Add(row + "Classic\tSee ClassicCatalog");
                continue;
            }
            var vm = new MainViewModel(page);
            try
            {
                if (vm.IsCnc && !vm.HasCncSimulator)
                {
                    evidence.Add(row + "Avalonia\tSkip: no local CNC fixture");
                    continue;
                }
                vm.ConnectTimeout = "3000";
                vm.ReceiveTimeout = "3000";
                Await(vm.StartDemoAsync());
                Check(!vm.HasError && (vm.IsUtility || vm.IsServerRunning && vm.IsConnected && vm.Host == "127.0.0.1"), vm.LastAction);
                string operation;
                if (vm.IsUtility) operation = CheckUtility(vm);
                else if (vm.IsTerminal) operation = CheckTerminal(vm);
                else if (vm.IsFreedom) operation = CheckFreedom(vm);
                else if (vm.IsCjt) operation = CheckCjt(vm);
                else if (vm.Web is { } web)
                {
                    Check(web.Success && web.Output == "42", vm.LastAction);
                    operation = "GET /GetHslCommunication?id=41 -> 42";
                }
                else if (vm.Secs is { } secs)
                {
                    Check(secs.Output.Contains("MDLN") && secs.Output.Contains("SOFTRev"), vm.LastAction);
                    operation = "S1F1 -> S1F2 MDLN / SOFTRev";
                }
                else if (vm.Tightening is { } open)
                {
                    Check(open.Reads == 1 && open.Cells.Last().Value == "001002", vm.LastAction);
                    operation = "MID 0001, 0060, 0010 -> 0011 IDs 001,002";
                }
                else if (vm.IsReceiver)
                {
                    Check(vm.IsScale ? Math.Abs(vm.ScaleValue - 12.34) < 0.001 && vm.ScaleTimes.Length == 8 :
                        vm.InputDisplay == "XBR260042", vm.InputDisplay);
                    operation = vm.IsScale ? "8 standard frames, 12.34 kg" : "SICK XBR260042";
                }
                else if (vm.Field is { } field)
                {
                    Check(!vm.UsingCom && (field.IsFan? field.Maximum=="3000" : field.IsLight ? field.LastLight?.Brightness==64 : field.ReceivedPoints==4096),vm.LastAction);
                    operation=field.IsFan?"Read emergency, minimum and maximum rpm":field.IsLight?"Read light channel 1":"Vibration state and 4096 acceleration points";
                }
                else if (vm.IsReader)
                {
                    Check(vm.IsDlSensor ? vm.ReaderValues.Last().Value == "+0012345" : vm.Result == "XBR260001", vm.LastAction);
                    operation = vm.IsDlSensor ? "SR,00,000, DL-EN1 values" : "ReadBarcode CR, XBR260001";
                }
                else if (vm.IsMotor)
                {
                    Check(vm.Tags.Count == 2 && vm.IsMonitoring && vm.IsSimulating && vm.SelectedTab == MainViewModel.MotorTab, vm.LastAction);
                    Execute(vm.StopTableCommand);
                    vm.Address = "output[0]";
                    vm.WriteValue = "123";
                    Execute(vm.WriteCommand);
                    Check(!vm.HasError, vm.LastAction);
                    Execute(vm.ReadCommand);
                    Check(!vm.HasError && vm.Result == "123", vm.LastAction);
                    Check(vm.MotorInputs.Length == 172 && vm.MotorPort != "—", "Motor cyclic input");
                    operation = "MRC01/MRCU loopback TCP plus UDP I/O, two tags and output readback";
                }
                else if (vm.IsRfid) operation = CheckCarrier(vm);
                else if (vm.Redis is { } redis)
                {
                    Check(vm.Result == "123" && redis.Source.IsConnected && redis.Server.Port > 0, vm.LastAction);
                    if (redis.Tab == RedisPanel.Subscribe) WaitUntil(() => redis.Messages.Count == 1, "Redis notification");
                    if (redis.Tab == RedisPanel.Browser) Check(redis.Keys.Length == 6 && redis.Elements.Length == 3, "Redis browse");
                    if (redis.Tab == RedisPanel.Copy) Check(redis.SyncCount == 1 && redis.Destination.IsConnected, "Redis copy");
                    operation = "Redis RESP2 local " + vm.Page.Label + ", sample keys and GET A";
                }
                else if (vm.Knx != null)
                {
                    Check(vm.Result == "1" && vm.Knx.Service.IsConnected && vm.Knx.Service.ReadBridge(vm.Address) == 1, vm.LastAction);
                    operation = "KNX UDP switch 1, group read and local Modbus TCP mirror";
                }
                else if (vm.IsIec)
                {
                    Check(vm.IecTotal == 600 && vm.IecComplete == 1 && vm.IecRows[1].Value == "23.5", vm.LastAction);
                    operation = "100 IOAs x 6 types, general interrogation completed";
                }
                else if (vm.IsMessaging)
                {
                    WaitUntil(() => vm.Packets.Any(packet => packet.Direction != "服务端收到"), "Missing message response: " + vm.LastAction);
                    operation = vm.Messaging!.Title + " publish/receive";
                }
                else if (vm.IsCnc)
                {
                    vm.CncIndex = 5;
                    Execute(vm.ReadCncCommand);
                    Check(vm.Result == "6002", vm.LastAction);
                    operation = "CNC program 6002";
                }
                else if (vm.IsRobot)
                {
                    if (vm.IsAbb)
                    {
                        Check(vm.Result.Contains("motoron"), vm.LastAction);
                        operation = "ABB controller motoron";
                    }
                    else if (vm.IsTelemetry)
                    {
                        Check(vm.RobotPose.Length == 6 && (vm.IsHyundai || vm.RobotJoints.Length == 7), vm.LastAction);
                        operation = vm.Robot!.Title + " six pose values";
                    }
                    else if (!vm.IsKuka)
                    {
                        if (vm.IsYrcUdp)
                        {
                            vm.WriteVariable = "I000";
                            vm.RobotValue = "-123";
                            Execute(vm.WriteRobotCommand);
                            Check(vm.Result == "-123", vm.LastAction);
                        }
                        Check(vm.Result.Length != 0, vm.LastAction);
                        operation = vm.IsYrcUdp ? "YRC I000 write/read -123" : vm.Robot!.Protocol + " " + vm.Address;
                    }
                    else
                    {
                        vm.WriteVariable = "R1";
                        vm.RobotValue = "123";
                        Execute(vm.WriteRobotCommand);
                        Check(vm.Result == "123", vm.LastAction);
                        operation = "KUKA R1 write/read 123";
                    }
                }
                else if (vm.IsDam)
                {
                    Check(vm.TemperatureCount>=1 && vm.ReadingThermal && vm.IsSimulating && vm.TemperatureCells.All(c=>c.Current.HasValue),vm.LastAction);
                    Execute(vm.StopPollingCommand);
                    Execute(vm.StopSimulationCommand);
                    operation = "DAM3601, 128 channels in 2 RTU blocks and scheduled read";
                }
                else
                {
                    Check(vm.Tags.Count == 2 && vm.IsMonitoring && vm.IsSimulating, vm.LastAction);
                    Execute(vm.StopTableCommand);
                    Execute(vm.StopSimulationCommand);
                    if (vm.IsDlt)
                    {
                        Check(vm.MeterIdentifiers == vm.Address, "Meter default differs");
                        Execute(vm.ReadMeterDetailsCommand);
                        Check(vm.MeterValues.Length > 0, vm.LastAction);
                        vm.Address = vm.Tags[0].Address;
                        vm.Length = "1";
                    }
                    if (vm.IsRkc) vm.Address = "S1";
                    vm.WriteValue = "123";
                    Execute(vm.WriteCommand);
                    Check(!vm.HasError, vm.LastAction);
                    Execute(vm.ReadCommand);
                    Check(!vm.HasError && double.TryParse(vm.Result, out var value) && Math.Abs(value - 123d) < 0.001, vm.LastAction);
                    if (vm.IsSerial) Check(!vm.UsingCom, "Unexpected physical serial port");
                    operation = $"{(vm.IsS7Plus ? "S7-1200 training project on loopback TCP" : vm.IsSerial ? "Serial protocol over loopback TCP" : vm.IsUdp ? "UDP" : "TCP")} {vm.Address} {vm.DataType} write/read 123 and 2 tags";
                }
                Check(!vm.HasError, vm.LastAction);
                Await(vm.CloseAsync());
                Check(!vm.IsConnected && !vm.IsServerRunning && !vm.IsMonitoring && !vm.IsSimulating, "Cleanup failed");
                evidence.Add(row + "Avalonia\tPASS " + operation);
                count++;
                if (count % 10 == 0) Console.WriteLine($"Validated {count}/{shell.NativeCount} native pages");
            }
            catch (Exception error)
            {
                var detail = page.Key + " " + error.GetBaseException().Message;
                Console.Error.WriteLine("FAIL " + detail);
                failures.Add(detail);
                evidence.Add(row + "Avalonia\tFAIL");
            }
            finally { Await(vm.CloseAsync()); }
        }
        var folder = baseline ? "docs/baseline" : "artifacts";
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "device-matrix.tsv"), evidence, new System.Text.UTF8Encoding(true));
        Console.WriteLine($"Local session matrix: {count} passed. {failures.Count} failed. {shell.NativeCount - count - failures.Count} skipped.");
        Check(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [STAThread]
    static int Main(string[] args)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "xbr-smoke-" + Guid.NewGuid().ToString("N"));
        output = args.Contains("--baseline") ? "docs/baseline/screenshots" : "artifacts/preview";
        Directory.CreateDirectory(output);
        var store = new WorkspaceStore(Path.Combine(scratch, "workspace.json"));
        try
        {
            AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .UseSkia().ConfigureWorkbench().WithInterFont().SetupWithoutStarting();
            var shell = new WorkspaceViewModel(store);
            if (args.Contains("--udp"))
            {
                var pages = DeviceCatalog.Pages.Values.Where(item => item.IsNative &&
                    (item.Key == "FormModbusUdp" || PlcDrivers.All.Any(d => d.Form == item.Key && d.Udp))).ToList();
                for (int round = 0; round < 6; round++)
                    foreach (var page in pages)
                    {
                        var vm = new MainViewModel(page);
                        try
                        {
                            Await(vm.StartDemoAsync());
                            Check(vm.IsConnected && vm.IsServerRunning && vm.IsMonitoring, page.Key + " " + vm.LastAction);
                        }
                        finally { Await(vm.CloseAsync()); }
                        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, int.Parse(vm.ServerPort)));
                    }
                Console.WriteLine($"UDP start, read, release: {pages.Count * 6} passed.");
                return 0;
            }
            if (args.Contains("--matrix"))
            {
                VerifyLocalSessions(shell, args.Contains("--baseline"));
                return 0;
            }
            window = new MainWindow(shell);
            window.Show();
            Pump(300);
            if (args.Length == 3 && args[0] == "--desktop-soak") { ExerciseLongSession(shell, int.Parse(args[1]), args[2]); return 0; }
            if (args.Contains("--input-devices")) { CheckInputDevices(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--signals")) { VerifySignals(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--http")) { VerifyHttp(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--secs")) { CheckSecs(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--open-protocol")) { CheckOpenProtocol(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--readers")) { CheckReaders(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--field")) { VerifyFieldDevices(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--dam")) { CheckDam(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--power")) { CheckElectrical(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
        if (args.Contains("--repeat")) { CheckTimedWrites(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--bytes")) { VerifyByteInspector(shell); return 0; }
            if (args.Contains("--documents")) { CheckDocumentLayout(shell); return 0; }
            if (args.Contains("--recent")) { CheckRecentWrites(shell, store); return 0; }
            if (args.Contains("--render-profile")) { CheckRenderProfile(shell, args.Contains("--baseline")); return 0; }
            if (args.Contains("--s7-plus")) { CheckS7Plus(shell); return 0; }
            if (args.Contains("--ls-cpu")) { CheckLsCpu(shell); return 0; }
            if (args.Contains("--mpi")) { CheckMpi(shell); return 0; }
            if (args.Contains("--siemens-api")) { CheckSiemensApi(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--kuka")) { CheckKuka(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--motor")) { CheckMotor(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--cip-browser")) { CheckCipBrowser(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
        if (args.Contains("--redis")) { CheckRedis(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--knx")) { CheckKnx(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--log-net")) { CheckLogWorkshop(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--activity")) { if (args.Contains("--classic-io")) CheckInstalledJournal(args.Contains("--baseline")); CheckActivity(shell, args.Contains("--baseline")); return 0; }
        if (args.Contains("--preferences")) { CheckPreferences(shell, store, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
        if (args.Contains("--register")) { CheckRegisterUi(shell, args.Contains("--classic-io"), args.Contains("--baseline")); return 0; }
        if (args.Contains("--initial")) { CheckInitialWrites(shell, args.Contains("--classic-points"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--point-io")) { VerifyPointExchange(shell, store, args.Contains("--classic-points"), args.Contains("--baseline")); return 0; }
            if (args.Contains("--sheet")) { VerifyPointSheet(shell); return 0; }
            if (args.Contains("--explorer")) { VerifyExplorer(shell, store); return 0; }
            if (args.Contains("--curve-ui")) { CheckCurveTools(shell); return 0; }
            if (args.Contains("--curve-visibility")) { CheckCurveVisibility(shell); return 0; }
            if (args.Contains("--hsl-home")) { CheckReferenceHome(shell, store); return 0; }
            if (args.Contains("--help-ui")) { CheckHomeTools(shell); return 0; }
            if (args.Contains("--terminal")) { VerifyTerminal(shell); return 0; }
            if (args.Contains("--freedom")) { VerifyFreedom(shell); return 0; }
            if (args.Contains("--cjt")) { VerifyCjt(shell); return 0; }
            if (args.Contains("--device-xml") || args.Contains("--classic-xml")) { CheckDeviceXml(args.Contains("--baseline"), args.Contains("--classic-xml")); return 0; }
            if (args.Contains("--bookmarks")) { CheckBookmarks(shell, store); return 0; }
            if (args.Contains("--servers")) { VerifyServerCenter(shell); return 0; }
            if (args.Contains("--server-matrix")) { CheckListenerMatrix(shell, args.Contains("--baseline")); return 0; }
            if (args.Contains("--plc-options")) { VerifyPlcOptions(shell); return 0; }
            if (args.Contains("--trace")) { VerifyClientTraffic(shell); return 0; }
            if (args.Contains("--utilities")) { VerifyUtilities(shell); return 0; }
            if (args.Contains("--iec")) { VerifyIec(shell); return 0; }
            if (args.Contains("--meters")) { VerifyMeters(shell); return 0; }
            if (args.Contains("--timings"))
            {
                CheckTimings(shell, args.Contains("--baseline"));
                return 0;
            }
            if (args.Contains("--defaults")) { CheckPublishedDefaults(args.Contains("--baseline")); return 0; }
            if (args.Contains("--plc")) { CheckPlcButtons(args); return 0; }
            if (args.Contains("--published"))
            {
                CheckPublished(args.Contains("--baseline"));
                return 0;
            }
            if (shell.HslStart)
            {
                Capture("hsl-start");
                Click(Named("ModernHome"));
            }
            Capture("workbench");
            if (!args.Contains("--home")) CheckPalette(shell);
            if (!args.Contains("--home") && !args.Contains("--palette")) ExerciseWorkbench(shell, store);
            Console.WriteLine("Desktop UI verification passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try
            {
                if (window != null)
                {
                    output = "artifacts/preview";
                    Directory.CreateDirectory(output);
                    Capture("failure");
                }
            }
            catch { }
            return 1;
        }
        finally
        {
            if (window != null) { window.Close(); Pump(240); }
            if (File.Exists(store.PathName)) File.Delete(store.PathName);
            var requests = Path.ChangeExtension(store.PathName, "http-history.json");
            if (File.Exists(requests)) File.Delete(requests);
            if (Directory.Exists(scratch)) Directory.Delete(scratch);
        }
    }
}
