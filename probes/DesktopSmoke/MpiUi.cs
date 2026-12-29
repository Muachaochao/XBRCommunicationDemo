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
    private static void CheckMpi(WorkspaceViewModel shell)
    {
        const string key = "FormSiemensMPI";
        int checks = 0;
        void Test(bool value, string field) { Check(value, "MPI " + field); checks++; }
        void Shot(string file)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(510, 9)); Pump(240);
            Test(body.Extent.Width <= body.Viewport.Width + 1, "width " + body.Extent + " / " + body.Viewport);
            Capture(file);
        }
        MainViewModel Start()
        {
            var old = shell.ActiveSession;
            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != old && shell.ActiveSession is { IsMonitoring: true, IsBusy: false } || shell.IsError, "MPI F5");
            var station = shell.ActiveSession!;
            Test(station.IsMpi && station.IsConnected && station.IsServerRunning && !station.UsingCom &&
                station.Host == "127.0.0.1" && station.LoopbackOnly && !station.CanChangeBindAddress, station.LastAction);
            WaitUntil(() => station.CurveCategories.Count >= 2, "MPI trend");
            Test(station.Tags.Count == 2 && station.TraceRecording && station.IsSimulating, "two tags");
            Execute(station.StopTableCommand);
            Execute(station.StopSimulationCommand);
            Test(!station.IsMonitoring && !station.IsSimulating && station.IsConnected, "stop sampling");
            station.SelectedTab = 0;
            station.Address = "DB1.100"; station.SeparateWriteAddress = true; station.WriteAddress = "V100"; station.DataType = "Int16"; station.Length = "1";
            Test(station.WriteTarget == "V100" && station.Address == "DB1.100", "independent address");
            return station;
        }
        void Write(MainViewModel vm, string value)
        {
            vm.WriteValue = value; Execute(vm.WriteCommand);
            Test(!vm.HasError, vm.LastAction);
        }
        void Expect(MainViewModel vm, string value)
        {
            Execute(vm.ReadCommand);
            Test(!vm.HasError && vm.Result.Contains(value), vm.Result + " ≠ " + value + " " + vm.LastAction);
        }
        try
        {
            var vm = window.OpenDevice(key); Pump(300);
            Test(vm.IsMpi && vm.UsingCom && vm.MpiHandshake && vm.Station == "2" && vm.BaudRate == "9600" &&
                vm.ParityIndex == 2 && vm.SerialDataBits == "8" && vm.StopBitsIndex == 0 && vm.Address == "M100" && vm.BatchAddress == "M100", "defaults");
            Test(vm.AddressResults.Length == 6, "address list " + vm.AddressResults.Length);
            vm.SerialName = "COM123";
            Click(Named("MpiHandshakeSwitch")); Pump(130);
            Test(!vm.MpiHandshake, "handshake off");
            var saved = vm.Snapshot("mpi", "MPI 本机");
            var reset = new MainViewModel(vm.Page);
            reset.Restore(saved);
            Test(reset.IsMpi && !reset.MpiHandshake && reset.UsingCom && reset.SerialName == "COM123" && !reset.IsConnected && !reset.IsServerRunning, "saved COM unopened");
            Await(reset.CloseAsync());
            Shot("mpi-settings");
            var a = Start();
            Test(!vm.IsConnected && vm.UsingCom && !a.MpiHandshake && !Named("MpiHandshakeSwitch").IsEffectivelyEnabled, "F5 with handshake off");
            Write(a, "12753"); Expect(a, "12753");
            var original = window.OpenDevice(key);
            Test(original.MpiHandshake && !original.IsConnected, "new document");
            var b = Start();
            Test(b.MpiHandshake && b.ServerPort != a.ServerPort && shell.ConnectedCount == 2 && shell.ServerCount == 2, "independent F5");
            Write(b, "-789"); Expect(b, "-789"); Expect(a, "12753");
            a.ShowClientTraceCommand.Execute(null);
            b.ShowClientTraceCommand.Execute(null); Pump(220);
            a.RefreshClientDisplay(); b.RefreshClientDisplay();
            Test(a.TraceRows.Length >= 8 && a.TraceRows.All(row => row.Length != 3), "no handshake");
            Test(b.TraceRows.Count(row => row.Length == 3) == 4 && b.TraceRows.Any(row => row.IsTx && row.Length == 44) &&
                b.TraceRows.Any(row => !row.IsTx && row.Length == 34), "client records");
            b.TraceFilter = "DC ";
            Test(b.TraceRows.Length >= 4, "filter");
            b.TraceFilter = "";
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(400);
            Shot("mpi-frames");
            Await(window.CloseDocumentsAsync());
            Test(!a.IsConnected && !b.IsServerRunning && shell.ConnectedCount == 0 && shell.ServerCount == 0, "shutdown");
            foreach (var client in new[] { a, b })
            {
                using var socket = new TcpListener(IPAddress.Loopback, int.Parse(client.ServerPort));
                socket.Start();
                Test(socket.LocalEndpoint != null, "released " + client.ServerPort);
            }
            Console.WriteLine($"MPI · {checks} UI checks, two independent stations.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
