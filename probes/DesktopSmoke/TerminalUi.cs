using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static string CheckTerminal(MainViewModel vm)
    {
        var model = vm.Terminal!;
        WaitUntil(() => { model.Refresh(); return model.Frames.Length >= 2; }, vm.LastAction);
        string request = "01 03 00 00 00 01 84 0A";
        Check(model.Peers.Length == 1 && model.Online, "Missing terminal session");
        Check(model.Frames.Any(r => r.Hex == request && r.Direction == (model.Server ? "RX" : "TX")), "Terminal request mismatch");
        Check(model.Frames.Any(r => r.Hex.StartsWith("01 03 02 00 7B") && r.Direction == (model.Server ? "TX" : "RX")), "Missing response");
        if (vm.IsSerial) Check(!vm.UsingCom, "Serial demo opened hardware");
        return "Local " + (vm.IsSerial ? "serial debug over TCP" : model.IsUdp ? "UDP" : "TCP") + " request and reply with CRC16";
    }

    private static void VerifyTerminal(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormTcpDebug");
        var t = vm.Terminal!;
        Pump(190);
        Check(vm.Port == "502" && t.BufferSize == "2048" && !t.IsUdp && t.Ending == "无" && t.Interval == "1000" && t.SendEncoding == "Hex", "Default terminal fields");
        Await(vm.StartDemoAsync());
        Check(!vm.HasError && t.CanSend, vm.LastAction);
        CheckTerminal(vm);
        Click(Named("PauseFrames"));
        Check(t.Paused, "Pause click");
        Click(Named("SendTerminal"));
        WaitUntil(() => t.Counts.Contains("16 B"), "Pause affected counters " + t.Counts);
        Check(t.Frames.Length == 2, "Rows changed while paused");
        Click(Named("PauseFrames"));
        WaitUntil(() => t.Frames.Length == 4, "Resume missed records");
        t.Direction = 1;
        Check(t.Frames.Length == 2, "RX filter");
        t.Direction = 0;
        t.Filter = "00 7B";
        Check(t.Frames.Length == 2, "Content filter");
        t.Filter = "";
        Capture("terminal-tcp");
        t.Tab = 2;
        t.PacketName = "读取保持寄存器";
        Pump(130);
        Click(Named("AddPacket"));
        Check(t.Packets.Count == 1, vm.LastAction);
        var file = Path.GetTempFileName();
        try
        {
            Await(t.SavePacketsAsync(file));
            Check(File.ReadAllText(file).Contains("PacketMessageItem"), "Original packet schema");
            t.Packets.Clear();
            Await(t.LoadPacketsAsync(file));
            Check(!vm.HasError && t.Packets.Single().Message == "01 03 00 00 00 01", vm.LastAction);
            Capture("terminal-packets");
        }
        finally { File.Delete(file); }
        t.LoadPacketCommand.Execute(null);
        t.UseList = true;
        t.TxText = "01 03 00 08 00 01";
        Execute(t.SendCommand);
        WaitUntil(() => t.Frames.Any(r => r.Direction == "TX" && r.Hex.StartsWith("01 03 00 08 00 01")), "Manual send ignored message editor");
        t.AddPacketCommand.Execute(null);
        t.Cycle = true; t.UseList = true; t.Interval = "80";
        Click(Named("SendTerminal"));
        WaitUntil(() => t.Frames.Length >= 10 && t.IsSending, vm.LastAction);
        Click(Named("StopSending"));
        WaitUntil(() => !t.IsSending, vm.LastAction);
        var sent = t.Frames.Where(r => r.Direction == "TX").Select(r => r.Hex).ToArray();
        Check(sent.Length >= 5 && sent.Take(3).Distinct().Count() > 1, "No alternating packets");
        t.TxText = "private-send-buffer"; t.Handshake = "private-handshake-buffer";
        string json = JsonSerializer.Serialize(vm.Snapshot("debug", "终端"));
        Check(!json.Contains("private-") && !json.Contains("保持寄存器"), "Debug payload saved");
        var copy = window.OpenDevice(vm.Page.Key, JsonSerializer.Deserialize<ConnectionBookmark>(json));
        Check(!copy.Terminal!.Cycle && !copy.IsConnected && copy.Terminal.Ending == "CRC16" && copy.Terminal.Interval == "80", "Incorrect terminal restore");
        Await(window.CloseDocumentsAsync());
        Check(!t.Online && !t.IsSending && !vm.IsConnected && !vm.IsServerRunning, "Still active");
        var server = window.OpenDevice("FormTcpServer");
        server.Terminal!.Transport = 1;
        Pump(180);
        Shortcut(PhysicalKey.F5, RawInputModifiers.None);
        WaitUntil(() => shell.ActiveSession?.Terminal?.Online == true, shell.Status);
        vm = shell.ActiveSession!;
        Check(vm != server && vm.Terminal!.IsUdp && vm.IsServerRunning, vm.LastAction);
        CheckTerminal(vm);
        Capture("terminal-udp");
        int port = int.Parse(vm.ServerPort);
        Click(Named("StopTerminal"));
        WaitUntil(() => !vm.IsServerRunning && !vm.IsConnected, "UDP stop button");
        using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, port))) { }
        Click(Named("ListenTerminal"));
        WaitUntil(() => vm.IsServerRunning, "UDP manual start " + vm.LastAction);
        Check(!vm.IsConnected, "Listening socket was counted as outgoing connection");
        Await(window.CloseDocumentsAsync());
        using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, port))) { }
        vm = window.OpenDevice("FormSerialDebug");
        t = vm.Terminal!;
        Pump(170);
        Check(vm.UsingCom && t.UntilEmpty && vm.BaudRate == "9600", "COM 9600 defaults");
        Capture("terminal-com");
        Await(vm.StartDemoAsync());
        CheckTerminal(vm);
        window.Width = 1000; window.Height = 700;
        Pump(200);
        Capture("terminal-small");
        t.Cycle = true;
        t.Interval = "100";
        t.SendCommand.Execute(null);
        WaitUntil(() => t.IsSending, vm.LastAction);
        Await(window.CloseDocumentsAsync());
        window.Width = 1420; window.Height = 908;
        Pump(180);
        Check(!vm.IsServerRunning && !t.IsSending && !t.Online, "Cycle outlived owner");
        Console.WriteLine("TCP/UDP and serial terminal UI checks passed.");
    }
}
