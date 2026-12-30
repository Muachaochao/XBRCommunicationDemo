using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Input;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void VerifyServerCenter(WorkspaceViewModel shell)
    {
        Await(window.CloseDocumentsAsync());
        Shortcut(PhysicalKey.Home);
        var hub = shell.Servers;
        var home = (ScrollViewer)Named("HomeScroll");
        var manage = Named(shell.HslStart ? "StartManage" : "ManageServersButton");
        manage.BringIntoView();
        Click(manage);
        var originals = DeviceCatalog.Pages.Values.Count(item => item.IsNative && item.IsServer);
        Check(hub.Empty && hub.Matches.Count(item => !item.Derived) == originals && hub.Matches.Length > originals,
            "Server catalog mismatch");
        Pump(160);
        Check(((ListBox)Named("ServerKinds")).SelectedItem is ServerChoice { Page.Key: "FormModbusServer" },
            "Default simulated PLC");
        Capture("server-center-empty");
        int all = hub.Matches.Length;
        Click(Named("OriginalKinds"));
        Check(hub.Matches.Length == originals && hub.Matches.All(item => item.Page.IsServer), "Original listener filter");
        Click(Named("AdapterKinds"));
        Check(hub.Matches.Length == all - originals && hub.Matches.All(item => !item.Page.IsServer), "Simulation filter");
        Check(hub.Matches.Any(item => item.Page.Key == "FormKuka") &&
            hub.Matches.Any(item => item.Page.Key == "FormDTSU6606") &&
            hub.Matches.Any(item => item.Page.Key == "FormAllenBradleyDF1Serial"), "Missing virtual peers");
        Capture("server-adapters");
        Click(Named("AllKinds"));
        Check(hub.Matches.Length == all, "Catalog restore");
        var search = (TextBox)Named("SearchServers");
        search.SetCurrentValue(TextBox.TextProperty, "not-a-device");
        Pump(60);
        Check(hub.NoMatches && !Named("CreateListener").IsEffectivelyEnabled, "No filter results");
        search.SetCurrentValue(TextBox.TextProperty, "西门子");
        Pump(90);
        Check(hub.Matches.Any(item => item.Page.Key == "FormS7Server"), "S7 alias missing");
        search.SetCurrentValue(TextBox.TextProperty, "ModbusServer");
        Pump(110);
        Check(hub.Choice?.Page.Key == "FormModbusServer", "No matching Modbus server");
        void Press(string name)
        {
            var button = Named(name);
            Check(button.IsEffectivelyEnabled, "Disabled " + name);
            Click(button);
            WaitUntil(() => !hub.IsBusy, "Server command did not finish: " + name);
        }
        var port = (TextBox)Named("NewServerPort");
        port.SetCurrentValue(TextBox.TextProperty, "65536");
        Press("CreateListener");
        Check(hub.HasError && hub.Empty && shell.DocumentCount == 0, "Invalid port created a document");
        using (var reserved = new TcpListener(IPAddress.Loopback, 0))
        {
            reserved.Server.ExclusiveAddressUse = true;
            reserved.Start();
            port.SetCurrentValue(TextBox.TextProperty, ((IPEndPoint)reserved.LocalEndpoint).Port.ToString());
            Press("CreateListener");
            Check(hub.HasError && hub.Empty && shell.DocumentCount == 0, "Busy socket leaked a document");
        }
        port.SetCurrentValue(TextBox.TextProperty, "");
        Press("CreateListener");
        Check(!hub.HasError && hub.Selected != null, hub.Notice);
        var first = hub.Selected!;
        string port1 = first.Session.ServerPort;
        Check(shell.ServerCount == 1 && first.Session.IsServerRunning && first.Session.LoopbackOnly, "Loopback server expected");
        port.SetCurrentValue(TextBox.TextProperty, port1);
        Press("CreateListener");
        Check(hub.HasError && shell.ServerCount == 1 && shell.DocumentCount == 1 && first.Session.IsServerRunning,
            "Duplicate listener affected existing service");
        port.SetCurrentValue(TextBox.TextProperty, "");
        Press("CreateListener");
        var second = hub.Selected!;
        Check(first != second && second.Session.ServerPort != port1 && shell.ServerCount == 2, "Multiple instances not independent");
        Press("PairListener");
        var writer = shell.ActiveSession!;
        Check(!hub.HasError && writer.IsConnected && writer.Host == "127.0.0.1" && writer.Port == second.Session.ServerPort,
            "Wrong endpoint: " + hub.Notice);
        writer.Address = "100"; writer.WriteValue = "173";
        Execute(writer.WriteCommand);
        Execute(writer.ReadCommand);
        Check(writer.Result == "173", writer.LastAction);
        Shortcut(PhysicalKey.F6, RawInputModifiers.None);
        hub.Selected = first;
        Pump(60); Press("PairListener");
        var reader = shell.ActiveSession!;
        reader.Address = "100";
        Execute(reader.ReadCommand);
        Check(reader.Port == port1 && reader.Result == "0" && shell.ConnectedCount == 2, "Memory pools were shared: " + reader.LastAction);
        Click(Named("ServerCountButton"));
        hub.Selected = second;
        hub.Search = "";
        Pump(150);
        hub.Refresh();
        Check(second.Summary.Contains("RX") && second.Summary.Contains("TX"), "Missing live counters");
        Capture("server-center");
        Press("StopListener");
        Check(!second.Session.IsServerRunning && first.Session.IsServerRunning && shell.ServerCount == 1, "Stop affected another server");
        Check(!writer.IsConnected && reader.IsConnected && shell.ConnectedCount == 1, "Stale or unrelated client state after stop");
        Press("LiveListeners");
        Check(hub.Rows.Length == 1 && hub.Selected == first && hub.Filter == 1, "Running filter");
        Press("IdleListeners");
        Check(hub.Rows.Length == 1 && hub.Selected == second && hub.Filter == 2, "Stopped filter");
        Execute(reader.ReadCommand); Check(reader.Result == "0" && !reader.HasError, reader.LastAction);
        Press("RestartListener");
        Check(second.Session.IsServerRunning && shell.ServerCount == 2, hub.Notice);
        var oldWidth = window.Width; var oldHeight = window.Height;
        window.Width = 1000; window.Height = 700;
        shell.Dark = true; Pump(330);
        Capture("server-center-small");
        var area = (ScrollViewer)Named("Viewport");
        Check(area.Extent.Width <= area.Viewport.Width + 2 && area.Extent.Height <= area.Viewport.Height + 2, "Server center overflow");
        window.Width = oldWidth; window.Height = oldHeight; shell.Dark = false; Pump(200);
        Press("InspectListener");
        Check(shell.ActiveSession == second.Session && second.Session.SelectedTab == 4 && second.Session.ServerPane == 2, "Server frame shortcut");
        Shortcut(PhysicalKey.F6, RawInputModifiers.None);
        Press("ShowListener");
        Check(shell.ActiveSession == second.Session && shell.ActiveSession.SelectedTab == 4, "Did not locate the selected instance");
        Shortcut(PhysicalKey.F6, RawInputModifiers.None);
        Shortcut(PhysicalKey.W);
        Check(shell.ServerCount == 2, "Closing center stopped active listeners");
        Shortcut(PhysicalKey.F6, RawInputModifiers.None);
        Check(hub.Instances.Count == 2 && Named("RunningServers") is DataGrid, "Center did not restore instances");
        // Moving a paired client to another listener must release ownership.
        hub.Selected = second;
        Execute(hub.PairCommand);
        var moved = shell.ActiveSession!;
        Execute(moved.DisconnectCommand);
        moved.Port = port1;
        Execute(moved.ConnectCommand);
        Check(moved.IsConnected, moved.LastAction);
        Execute(hub.StopCommand);
        Execute(moved.ReadCommand);
        Check(moved.IsConnected && !moved.HasError && moved.Result == "0" && first.Session.IsServerRunning,
            "Stopping a listener closed a manually repurposed connection");
        Await(window.CloseDocumentsAsync());
        Check(hub.Empty && hub.Selected == null && shell.DocumentCount == 0 && shell.ServerCount == 0, "Unreleased center resources");
        using var after = new TcpListener(IPAddress.Loopback, int.Parse(port1));
        after.Start();
        home.ScrollToHome();
        Console.WriteLine("Server center: 2 Modbus services, distinct clients, memory isolation, invalid & occupied ports, restart and release passed.");
    }


    private static string VerifyPairExchange(MainViewModel server, MainViewModel client)
    {
        if (client.Redis is { } redis && server.Redis is { } hostDb)
        {
            client.WriteValue = "320";
            Execute(redis.SetCommand); Execute(redis.GetCommand);
            Check(client.Result == "320" && hostDb.Server.Commands >= 2, "Redis "+client.LastAction);
            if (redis.Tab == RedisPanel.Subscribe)
            {
                redis.PublishText = "test";
                Execute(redis.SubscribeTopicCommand); Execute(redis.PublishTopicCommand);
                WaitUntil(() => redis.Messages.Count == 1, "Redis subscribe");
            }
            if (redis.Tab == RedisPanel.Browser) { Execute(redis.BrowseCommand); Check(redis.Elements.Single().Value == "320", "Redis browse"); }
            if (redis.Tab == RedisPanel.Copy)
            {
                Execute(redis.CopyOnceCommand); Check(redis.HasConfirmation, "Redis confirm");
                Execute(redis.ConfirmCommand); Check(redis.SyncCount == 1 && hostDb.Replica.Commands > 0 && !client.HasError, "Redis copy");
            }
            return "Redis local " + client.Page.Label + " SET GET 320";
        }
        if (client.Knx is { } knx && server.Knx is { } gateway)
        {
            client.WriteValue = "1";
            Execute(knx.WriteGroupCommand);
            Execute(knx.ReadGroupCommand);
            Check(client.Result == "1" && knx.Service.ReadBridge(client.Address) == 1 && gateway.Service.Gateway.Clients == 1, "KNX mirror");
            gateway.LocalValue = "0";
            Execute(gateway.LocalSetCommand);
            WaitUntil(() => knx.Service.ReadBridge(client.Address) == 0, "gateway update");
            return "KNX group 1/1/1 write 1, read and UDP notification to Modbus 2305";
        }
        if (client.Terminal is { } terminal && server.Terminal is { } listener)
        {
            terminal.TxText = "41 42 43 44";
            Execute(terminal.SendCommand);
            WaitUntil(() => { listener.Refresh(true); return listener.Frames.Any(f => f.Direction == "RX" && f.Hex.Replace(" ", "") == "41424344"); },
                "Server did not receive four bytes");
            return "TCP RX 41424344";
        }
        if (server.IsReceiver && client.Terminal is { } sender)
        {
            var sample = Xbr.Communication.InputReceiver.SampleTelegram(server.IsScale, server.IsScale ? "13.89" : "A-23_X");
            sender.TxText = BitConverter.ToString(sample).Replace('-', ' ');
            Execute(sender.SendCommand);
            WaitUntil(() =>
            {
                server.RefreshInput(true);
                return server.IsScale ? Math.Abs(server.ScaleValue - 13.89) < 0.001 : server.InputDisplay == "A23X";
            }, "Missing input event " + server.InputDisplay);
            return server.IsScale ? "13.89 kg" : "A23X";
        }
        if (client.Web is { } web)
        {
            web.NoRecord = true;
            web.Path = "/GetHslCommunication?id=41";
            Await(web.SendCommand.ExecuteAsync(null));
            Check(!client.HasError && web.Success && web.Output == "42", client.LastAction);
            return "GET /GetHslCommunication?id=41 -> 42";
        }
        if (client.Secs is { } secs)
        {
            Await(secs.GemCommand.ExecuteAsync("S1F1"));
            Check(!client.HasError && secs.GemOutput.Contains("MDLN"), client.LastAction);
            return "S1F1 -> S1F2 MDLN / SOFTRev";
        }
        if (client.Tightening is { } op)
        {
            Execute(op.SendCommand);
            Check(op.Reads == 1 && op.Cells.Last().Value == "001002", client.LastAction);
            return "MID 0010 -> 0011 (001, 002)";
        }
        if(client.Field is { } field)
        {
            Await(field.TrySampleAsync());
            Check(!client.UsingCom && (field.IsFan ? field.Emergency=="1200" : field.IsLight ? field.LastLight?.Channel==1 : field.ReceivedPoints==4096),client.LastAction);
            return field.IsFan?"Read 3 fan speeds":field.IsLight?"Read illumination channel 1":"Vibration 4096 points";
        }
        if (client.IsReader)
        {
            Await(client.ExecuteReaderCommand.ExecuteAsync(client.IsDlSensor ? "Custom" : "Scan"));
            Check(!client.HasError && (client.IsDlSensor ? client.ReaderValues.Last().Value == "+0012345" : client.Result == "XBR260001"), client.LastAction);
            return client.IsDlSensor ? "SR,00,000 +0012345" : "LON XBR260001";
        }
        if (client.IsMessaging)
        {
            client.MessageText = "hello-123";
            if (client.IsSubscriber)
            {
                Execute(client.SubscribeCommand);
                Pump(130);
            }
            Execute(client.SendMessageCommand);
            WaitUntil(() => server.Packets.Any(packet => packet.Text == client.MessageText), "Missing server payload");
            WaitUntil(() => client.Packets.Any(packet => packet.Text.Contains(client.MessageText)), "Missing response");
            return client.IsMqtt ? "MQTT publish, broker, subscriber" : "WebSocket echo";
        }
        if (client.IsIec)
        {
            Execute(client.InterrogateCommand);
            WaitUntil(() => { client.RefreshIec(true); return client.IecComplete == 1 && client.IecTotal == 600; }, "IEC interrogation");
            return "IEC104 interrogation, 600 values";
        }
        if (client.IsRobot)
        {
            Execute(client.ReadRobotCommand);
            Check(!client.HasError && client.Result.Length != 0, client.LastAction);
            if (client.IsAbb) { Check(client.Result.Contains("motoron"), "ABB state"); return "ABB controller state"; }
            if (client.IsTelemetry)
            {
                Check(client.RobotPose.Length == 6 && client.RobotJoints.Length == 7, "Robot telemetry missing");
                return "Six pose values and seven joints";
            }
            if (client.IsKuka || client.IsYrcUdp)
            {
                client.WriteVariable = client.IsKuka ? "R1" : "I000";
                client.RobotValue = "123";
                Execute(client.WriteRobotCommand);
                Check(!client.HasError && client.Result == "123", client.LastAction);
                return client.WriteVariable + " write/read 123";
            }
            return "Robot read " + client.Address;
        }
        if (client.IsCnc)
        {
            client.CncIndex = 5;
            Execute(client.ReadCncCommand);
            Check(!client.HasError && client.Result == "6002", client.LastAction);
            return "CNC program 6002";
        }
        if (client.IsFreedom)
        {
            Execute(client.WriteCommand);
            Check(!client.HasError, client.LastAction);
            Execute(client.ReadCommand);
            Check(!client.HasError && client.Result == "456", client.LastAction);
            return "Raw FC06 then FC03, read 456";
        }
        if (client.IsCjt)
        {
            Execute(client.ReadCommand);
            Check(!client.HasError && client.Result == server.CjtCurrent, client.LastAction);
            return "CJ/T188 read current flow " + client.Result;
        }
        if (client.IsMotor)
        {
            client.Address = "output[0]";
            client.WriteValue = "321";
            Execute(client.WriteCommand);
            Check(!client.HasError, client.LastAction);
            server.LocalType = "Int16";
            server.LocalAddress = "output[0]";
            WaitUntil(() => { Execute(server.LocalReadCommand); return server.LocalResult == "321"; }, "controller did not receive output");
            server.LocalValue = "456";
            server.LocalAddress = client.Address = "input[48]";
            Execute(server.LocalWriteCommand);
            WaitUntil(() => { Execute(client.ReadCommand); return client.Result == "456"; }, "client did not receive input");
            return "MRC UDP bidirectional cycle: output 321 / input 456";
        }
        if (client.IsDam)
        {
            server.LocalType="Int16";
            server.LocalValue="-20";
            server.LocalAddress="x=4;127";
            Execute(server.LocalWriteCommand);
            Execute(client.ReadTemperaturesCommand);
            Check(!server.HasError && !client.HasError && client.TemperatureCells[^1].Current == -1.25f,client.LastAction);
            return "Write input 127 on server and read temperature 128 = -1.25 C";
        }
        if (client.IsDlt)
        {
            client.Address = server.SimulationRows[0].Address;
            client.Length = "1";
        }
        if (client.IsRkc) client.Address = "S1";
        client.WriteValue = "123";
        Execute(client.WriteCommand);
        Check(!client.HasError, client.Address + " write: " + client.LastAction);
        Execute(client.ReadCommand);
        Check(!client.HasError && double.TryParse(client.Result, out var value) && Math.Abs(value - 123.0) < 0.001,
            client.Address + " read: " + client.Result + " " + client.LastAction);
        if (client.IsS7Plus)
        {
            var browser = client.Browser!;
            Check(browser.Mode.Contains("S7-1200"), "S7-PLUS practice not labeled");
            Execute(browser.BrowseCommand);
            Execute(browser.OpenEntryCommand);
            Execute(browser.ReadPageCommand);
            Check(browser.Entries.Length == 7 && browser.Entries[0].Value == "123", "S7 practice Browser");
            return "S7-1200 practice only: typed write/read 123 + browse DB1";
        }
        return $"{client.Address} {client.DataType} write/read 123";
    }

    private static void CheckListenerMatrix(WorkspaceViewModel shell, bool baseline)
    {
        var hub = shell.Servers;
        var evidence = new List<string> { "Server\tClient\tTransport\tLoopback connection\tExchange\tRelease" };
        var errors = new List<string>();
        int count = 0;
        Console.WriteLine($"Checking {hub.Matches.Length} local listeners, including {hub.Matches.Count(x => x.Derived)} simulated peers.");
        foreach (var choice in hub.Matches)
        {
            string key = choice.Page.Key;
            try
            {
                hub.Choice = choice;
                Execute(hub.CreateCommand);
                Check(!hub.HasError && hub.Selected is { CanPair: true }, hub.Notice);
                var server = hub.Selected!.Session;
                Check(server.LoopbackOnly && server.IsServerRunning && server.Page == choice.Page, "Unexpected listener");
                string servicePort = server.ServerPort;
                bool udp = server.IsUdp;
                Execute(hub.PairCommand);
                var client = shell.ActiveSession!;
                Check(!hub.HasError && client is { IsConnected: true, Host: "127.0.0.1", UsingCom: false } && client.Port == servicePort,
                    hub.Notice + " " + client?.LastAction);
                string clientKey = client!.Page.Key;
                if (choice.Derived) Check(clientKey == choice.Page.Key, "Unexpected companion protocol " + clientKey);
                string operation = VerifyPairExchange(server, client);
                Check(!client.HasError && client.IsConnected, client.LastAction);
                Execute(client.DisconnectCommand);
                Execute(hub.StopCommand);
                Check(!server.IsServerRunning && !client.IsConnected && !hub.HasError, hub.Notice);
                Await(window.CloseDocumentsAsync());
                Check(hub.Empty && shell.DocumentCount == 0, "Document not released");
                var endpoint = new IPEndPoint(IPAddress.Loopback, int.Parse(servicePort));
                if (udp) { using var next = new UdpClient(endpoint); }
                else { using var next = new TcpListener(endpoint); next.Start(); }
                count++;
                evidence.Add($"{key}\t{clientKey}\t{(udp ? "UDP" : "TCP")}\tPASS\t{operation}\tPASS");
                Console.WriteLine(key + " -> " + clientKey + " OK");
            }
            catch (Exception e)
            {
                errors.Add(key + " " + e.GetBaseException().Message);
                Console.Error.WriteLine("FAIL " + errors.Last());
            }
            finally { Await(window.CloseDocumentsAsync()); }
        }
        Check(count != 0 && errors.Count == 0, string.Join(Environment.NewLine, errors));
        var folder = baseline ? "docs/baseline" : "artifacts";
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "server-center.tsv"), evidence);
        Console.WriteLine($"Server center matrix: {count} passed.");
    }
}
