using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private readonly HashSet<MainViewModel> localClients = [];
    private MainViewModel? pairedServer;

    internal async Task RegisterLocalClientAsync(MainViewModel client)
    {
        // The user can close a server while an asynchronous handshake is active.
        if (closing || !IsServerRunning || IsBusy || client.closing || !client.IsConnected)
        {
            if (!client.closing && client.IsConnected) await client.Disconnect();
            throw new InvalidOperationException("本机服务或客户端已关闭。");
        }
        client.pairedServer = this;
        localClients.Add(client);
    }

    private void ReleasePair()
    {
        pairedServer?.localClients.Remove(this);
        pairedServer = null;
    }

    private async Task DisconnectLocalClientsAsync()
    {
        foreach (var client in localClients.ToArray())
        {
            if (client.closing) continue;
            await client.StopSearch();
            if (client.pending != null) await client.pending.Task;
            // Disconnecting and manually reusing the client breaks its link to
            // this server. Never stop the user's subsequent connection.
            if (client.pairedServer != this || client.closing || !client.IsConnected) continue;
            await client.Disconnect();
            if (!client.IsConnected) client.Log("配套虚拟服务器已停止。");
        }
    }

    // The center can only start fresh loopback listeners. It never replays a
    // bookmark, accesses a physical serial device, or starts a saved expression.
    internal bool CenterListener { get; private set; }

    internal void PrepareCenterListener()
    {
        if (!ServerChoice.Available(Page)) throw new InvalidOperationException("此协议没有可用的本机模拟器。");
        CenterListener = true;
        LoopbackOnly = true;
        if (!Page.IsServer) DisplayName = DeviceTitle + " · 联调模拟";
        ShowListenerSettings();
    }

    internal async Task CreateLocalListenerAsync(int? port)
    {
        if (!(Page.IsServer || CenterListener) || !CanQuickStart || port is < 1 or > 65535)
            throw new InvalidOperationException("服务端启动条件不满足。");
        LoopbackOnly = true;
        ServerIpv6 = false;
        if (port is int number)
        {
            ServerPort = number.ToString();
            await Run(StartServerCore);
        }
        else await Run(StartDemoServer);
        if (!IsServerRunning) throw new InvalidOperationException(LastAction);
    }

    internal bool HasServerCounters => IsRedis || IsKnx || IsHttp || IsSecs || IsOpenProtocol || IsReceiver || IsField || IsReader || ShowRegisterTabs && !IsCjt;
    internal (string Peers, string Received, string Sent) ListenerStats()
    {
        if (!IsServerRunning || !HasServerCounters) return ("—", "—", "—");
        if (Redis != null)
        {
            var requests = Redis.Server.Commands + Redis.Replica.Commands;
            var replies = Redis.Server.Replies + Redis.Replica.Replies;
            return ((Redis.Server.Connections + Redis.Replica.Connections).ToString(), requests.ToString("N0"), replies.ToString("N0"));
        }
        if (Knx != null)
        {
            var gw = Knx.Service.Gateway;
            return (gw.Clients.ToString(), gw.Received.ToString("N0"), gw.Sent.ToString("N0"));
        }
        if (Web != null)
        {
            var count = Web.Service.Count.ToString("N0");
            return ("—", count, count);
        }
        if (Secs != null)
        {
            var counts = Secs.Service.ServerCounters;
            return (Secs.Service.Sessions.ToString(), counts.Received.ToString("N0"), counts.Sent.ToString("N0"));
        }
        if (Tightening != null)
        {
            var op = Tightening.Service.Inbox.Counts;
            return (Tightening.Service.Peers.ToString(), op.Received.ToString("N0"), op.Sent.ToString("N0"));
        }
        if (IsReceiver)
        {
            var snapshotInput = Incoming.Snapshot();
            return (snapshotInput.Sessions.Length.ToString(), snapshotInput.Packets.ToString("N0"), "—");
        }
        if (Field!=null)
        {
            var state=Field.Service.Simulator.Snapshot();
            return (state.Clients.ToString(),state.Count.ToString("N0"),state.Replies.ToString("N0"));
        }
        if (IsReader)
        {
            var state = Scanner.Simulator.Snapshot();
            return (state.Clients.ToString(), state.Count.ToString("N0"), state.Count.ToString("N0"));
        }
        var snapshot = simulationServer.Traffic.Counters;
        var peers = ServerTransportIndex == 1 ? "—" : simulationServer.Traffic.Peers().Length.ToString();
        return (peers, snapshot.Received.ToString("N0"), snapshot.Sent.ToString("N0"));
    }

    internal string ListenerEndpoint
    {
        get
        {
            if (IsServerRunning) return ServerStatus;
            string mode = IsTerminal ? (IsUdp ? "UDP" : "TCP") : ServerTransports[ServerTransportIndex];
            return $"{mode}  ·  {ServerPort}" + (HasSecondPort ? $" / {ServerSecondaryPort}" : "");
        }
    }

    internal string? LocalClientForm
    {
        get
        {
            if (!LoopbackOnly || IsHyundai) return null;
            if (IsTerminal || IsReceiver) return "FormTcpDebug";
            if (IsModbus)
            {
                if (ServerRtuOverTcp) return ServerMappingIndex == 0 ? "FormModbusRtuOverTcp" : null;
                if (CenterListener && !Page.IsServer && IsModbusUdp == (ServerTransportIndex == 1)) return Page.Key;
                return ServerTransportIndex == 1 || (HasSecondPort && IsModbusUdp) ? "FormModbusUdp" : "FormModbus";
            }
            if (Driver != null) return Driver.Form;
            if (!Page.IsServer) return Page.Key;
            return Page.Key switch
            {
                "FormMqttServer" => "FormMqttClient",
                "FormWebsocketServer" => "FormWebsocketClient",
                "FormAbbServer" => "FormABBWebApi",
                "FormFanucCncServer" => "FormCncFanuc",
                "FormHttpServer" => "FormHttpClient",
                "FormSecsHsmsServer" => "FormSecsGem",
                "FormOpenProtocolServer" => "FormOpenProtocol",
                "FormIEC104Server" => "FormIEC104",
                _ => null
            };
        }
    }

    internal MainViewModel CreateLocalClient()
    {
        if (!IsServerRunning || IsBusy || LocalClientForm is not { } key)
            throw new InvalidOperationException("请选择正在运行的本机服务。");
        var vm = new MainViewModel(DeviceCatalog.Page(key));
        if (vm.HasSeries) vm.PlcSeries = PlcSeries;
        if (vm.IsSerial) vm.SerialKindIndex = 1;
        if (vm.Terminal != null) vm.Terminal.Transport = IsUdp ? 1 : 0;
        vm.Host = ServerIpv6 ? "::1" : "127.0.0.1";
        vm.Port = vm.IsUdp && HasSecondPort ? ServerSecondaryPort : ServerPort;
        vm.Station = Field?.IsFan==true ? Field.Service.Simulator.Snapshot().Station.ToString() : ServerStation;
        vm.FormatIndex = ServerFormatIndex;
        vm.StringReverse = ServerStringReverse;
        vm.SumCheck = SumCheck;
        vm.FrameFormat = FrameFormat;
        vm.LinkWait = LinkWait;
        vm.UseKeyenceStation = UseKeyenceStation;
        vm.MpiHandshake = MpiHandshake;
        vm.FxNewVersion = FxNewVersion;
        vm.ReaderBlockSize = ReaderBlockSize;
        if (vm.IsDf1) { vm.DestinationNode = DestinationNode; vm.SourceNode = SourceNode; }
        if (Redis != null) vm.Redis?.Practice(Redis);
        vm.Knx?.Practice();
        if (vm.IsFreedom) vm.FillFreedom();
        if (vm.IsCjt) { vm.CjtType = CjtType; vm.MeterFe = MeterFe; }
        if (vm.IsModbus) vm.ServerMappingIndex = vm.AddressMappingIndex = ServerMappingIndex;
        if (vm.IsDlt) vm.MeterFe = ServerMeterFe;
        if (vm.Secs != null && Secs != null) { vm.Secs.DeviceId = Secs.ServerId; vm.Secs.EncodingIndex = Secs.ServerEncoding; }
        if (vm.IsIec) vm.IecCount = IecCount;
        if (vm.IsAbb)
        {
            // Credentials generated for this local simulator stay in memory.
            vm.RobotUser = RobotUser;
            vm.RobotPassword = RobotPassword;
        }
        if (vm.IsMessaging)
        {
            vm.MessageUser = MessageUser;
            vm.MessagePassword = MessagePassword;
            vm.MessagePath = MessagePath;
        }
        if (vm.IsIndustrial || vm.IsModbus)
        {
            vm.Address = vm.BatchAddress = vm.SearchAddress = vm.InitialAddress;
            if (vm.IsDlt) vm.MeterIdentifiers = vm.Address;
        }
        return vm;
    }

    public void ShowListenerSettings()
    {
        if (Web != null) Web.Tab = 2;
        else if (Secs != null) Secs.Tab = 3;
        else if (Tightening != null) Tightening.Tab = 4;
        else if (IsReceiver) ReceiverTab = 0;
        else if (Field!=null) Field.Tab=1;
        else if (IsReader) ReaderTab = 1;
        else if (Redis != null) Redis.Tab = RedisPanel.Local;
        else if (Knx != null) Knx.Tab = 2;
        else if (IsIec) IecTab = 1;
        else if (IsCnc) CncTab = 1;
        else if (IsRobot) RobotTab = 1;
        else if (IsMessaging) MessageTab = 1;
        else if (ShowRegisterTabs) SelectedTab = ServerTab;
    }
}
