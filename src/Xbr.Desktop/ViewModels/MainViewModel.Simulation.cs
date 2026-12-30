using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;
using System.Xml.Linq;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private readonly ModbusServerService simulationServer;
    public const int ServerTab = 4;
    [ObservableProperty] private bool loopbackOnly = true;
    [ObservableProperty] private string localAddress = "100";
    [ObservableProperty] private string localValue = "123";
    [ObservableProperty] private string localType = "Int16";
    [ObservableProperty] private string localCount = "1";
    [ObservableProperty] private string localResult = "";
    public bool HasLocalDemo => !IsCnc || HasCncSimulator;
    public bool CanQuickStart => !ScaleSerialActive && !IsConnected && !IsServerRunning && !IsBusy && !closing;
    public bool HasSecondPort => ServerTransportIndex == 2;
    partial void OnIsServerRunningChanged(bool value) => Refresh();
    partial void OnServerTransportIndexChanged(int value) { OnPropertyChanged(nameof(HasSecondPort)); ReceiverChanged(); }
    public ObservableCollection<SimulationRow> SimulationRows { get; } = new();
    public string[] ServerTransports { get; } = ["TCP", "UDP", "TCP+UDP"];
    public string[] ServerMappings { get; } = ModbusAddressMappings.Names;
    [ObservableProperty] private string serverPort = "1502";
    [ObservableProperty] private string serverSecondaryPort = "1503";
    [ObservableProperty] private string serverStation = "1";
    [ObservableProperty] private int serverFormatIndex = 2;
    [ObservableProperty] private int serverTransportIndex;
    [ObservableProperty] private int serverMappingIndex;
    [ObservableProperty] private bool serverRemoteWrite = true;
    [ObservableProperty] private bool serverStringReverse;
    [ObservableProperty] private bool serverRtuOverTcp;
    [ObservableProperty] private bool serverStationIsolation;
    [ObservableProperty] private bool serverWriteMaskCode;
    [ObservableProperty] private bool serverIpv6;
    [ObservableProperty] private bool isServerRunning;
    [ObservableProperty] private bool isSimulating;
    [ObservableProperty] private string serverStatus = "未启动";
    [ObservableProperty] private SimulationRow? selectedSimulationRow;
    [ObservableProperty] private string simulationLog = "";
    [ObservableProperty] private string simulationPath = "simulation-table.xml";

    public MainViewModel() : this(DeviceCatalog.Page("FormModbus")) { }
    public MainViewModel(DeviceNode page, string? documentFolder = null)
    {
        if (!page.IsNative) throw new ArgumentException("此设备使用经典窗口。");
        Page = page;
        Robot = RobotDefinition.ForPage(page.Key);
        Messaging = MessagingDefinition.ForPage(page.Key);
        driverIndex = PlcDrivers.Find(page.Key);
        DisplayName = DeviceTitle + (page.IsServer ? " · 服务端" : "");
        simulationServer = IsIndustrial ? industrial.Simulator : new();
        simulationServer.SimulationStateChanged += _ => Dispatcher.UIThread.Post(() => IsSimulating = simulationServer.IsSimulating);
        var directory = documentFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XbrCommunicationDemo", Page.Key);
        MemoryPath = Path.Combine(directory, "memory.bin");
        SimulationPath = Path.Combine(directory, "simulation-table.xml");
        TablePath = Path.Combine(directory, "point-table.xml");
        HistoryPath = Path.Combine(directory, "trend.csv");
        if (IsCjt) { Types = ["Double", "Float", "String", "Hex"]; InitializeCjt(); return; }
        if (IsFreedom) { InitializeFreedom(); return; }
        if (IsTerminal) { InitializeTerminal(); return; }
        if (IsUtility) { InitializeUtility(directory); return; }
        if (IsHttp) { InitializeHttp(); return; }
        if (IsSecs) { InitializeSecs(); return; }
        if (IsOpenProtocol) { InitializeTightening(); return; }
        if (IsReceiver) { InitializeReceiver(); return; }
        if (IsField) { InitializeField(); return; }
        if (IsReader) { InitializeReader(); return; }
        if (IsRedis) { InitializeRedis(); return; }
        if (IsKnx) { InitializeKnx(); return; }
        if (IsIec) { InitializeIec(); return; }
        if (IsMessaging) { InitializeMessaging(); return; }
        if (IsCnc) { InitializeCnc(directory); return; }
        if (IsRobot) { InitializeRobot(); return; }
        if (Driver is { } driver)
        {
            var defaults = driver.Defaults();
            Port = ServerPort = driver.Port.ToString();
            ConnectTimeout = defaults.ConnectTimeout.ToString();
            ReceiveTimeout = defaults.ReceiveTimeout.ToString();
            Station = ServerStation = defaults.Station.ToString();
            FrameFormat = defaults.FrameFormat.ToString();
            if (IsDf1) { DestinationNode = defaults.Destination!.Value.ToString(); SourceNode = defaults.Source.ToString(); }
            if (Page.Key == "FormAllenBrandlySLC") StringLength = "1";
            if (IsSerial)
            {
                PopulateSerialPorts();
                ApplySerial(SerialSettings.Defaults(page.Key, SerialPorts.FirstOrDefault() ?? ""));
            }
            PlcSeries = defaults.Series;
            FormatIndex = ServerFormatIndex = defaults.DataFormat;
            Slot = defaults.Slot.ToString();
            BitToWord = defaults.BitToWord;
            LocalTsap = defaults.LocalTsap?.ToString("X4") ?? "";
            DestinationTsap = defaults.DestinationTsap?.ToString("X4") ?? "";
            StringReverse = ServerStringReverse = defaults.StringReverse;
            DataType = "Int16";
            if (IsLsCpu) { Types = ["Int16"]; LocalType = "Int16"; BatchCount = "2"; }
            if (IsRkc) { Types = ["Double"]; LocalType = DataType = "Double"; }
            if (IsS7 && !IsS7Plus) Types = [.. Types, "S7 STRING"];
            RawHex = "";
        }
        else
        {
            var mapping = DeviceCatalog.ModbusMapping(page.Key)!;
            AddressMappingIndex = ServerMappingIndex = Array.IndexOf(AddressMappings, mapping);
        }
        Interval = "1000";
        if (HasTypeButtons) Types = [Types[0], "Byte", .. Types.Skip(1)];
        InitializeExamples();
        if (IsUdp) ServerTransportIndex = 1;
        Address = SearchAddress = BatchAddress = LocalAddress = InitialAddress;
        if (Driver is { } preset && !Page.IsServer)
        {
            if (IsMotor) { SeparateWriteAddress = true; WriteAddress = "output[0]"; }
            Address = preset.ReadAddress;
            BatchAddress = preset.BatchAddress;
        }
        if (IsDlt)
        {
            Types = ["Double", "String", "Hex"];
            LocalType = DataType = "Double";
            MeterIdentifiers = Address;
            if (IsDlt698) Length = LocalCount = "3";
            if (IsDlt2007) LocalAddress = "02-01-01-00";
            if (IsDlt698) WriteValue = LocalValue = "[222,223,224]";
            foreach (var sample in MeterSamples()) SimulationRows.Add(sample);
            if (page.IsServer) SelectedTab = ServerTab;
            return;
        }
        if (IsS7Plus)
        {
            Browser = new(this, industrial);
            BatchCount = "2";
            LocalType = "Int16";
            SetS7Samples();
            return;
        }
        if (IsLsCpu)
        {
            SetLsSamples();
            return;
        }
        SimulationRows.Add(new() { Name = "计数器", Address = InitialAddress, TimeMilliseconds = "100", Expression = "x * 10", Mark = "Int64" });
        SimulationRows.Add(new()
        {
            Name = "随机数",
            Address = NextAddress(InitialAddress, SimulationStride),
            TimeMilliseconds = "300",
            Expression = "r.Next(0, 1000)",
            Mark = "Int32"
        });
        if (IsRkc || IsCip)
        {
            if (IsRkc)
            {
                SimulationRows[0].Name = "测量值";
                SimulationRows[1].Name = "设定值";
                SimulationRows[1].Address = "S1";
            }
            SimulationRows[0].Expression = IsRkc ? "22.0 + Math.Sin(x / 8.0)" : "(short)(x % 1000)";
            SimulationRows[1].Expression = IsRkc ? "36.5 + Math.Cos(x / 5.0)" : "(short)r.Next(0, 1000)";
            foreach (var row in SimulationRows) row.Mark = IsRkc ? "Double" : "Int16";
        }
        if (HasCipBrowser) CipTags = new(this, industrial);
        if (page.IsServer) SelectedTab = ServerTab;
        else if (IsCipBrowser) { Host = "127.0.0.1"; LoopbackOnly = true; SelectedTab = CipBrowserTab; }
        else if (IsSiemensApi) SelectedTab = SiemensApiTab;
    }

    private void SetLsSamples()
    {
        SimulationRows.Clear();
        SimulationRows.Add(new() { Name = "数据区", Address = "D100", TimeMilliseconds = "200", Expression = "(short)(52 + 9 * Math.Sin(x / 9.0))", Mark = "Int16" });
        SimulationRows.Add(new() { Name = "计时区", Address = "T100", TimeMilliseconds = "200", Expression = "(short)(35 + 6 * Math.Cos(x / 7.0))", Mark = "Int16" });
    }

    private string InitialAddress => Driver?.ExampleAddress(PlcSeries) ?? ServerMappings[ServerMappingIndex] switch
    {
        "No Address Mapping" => "100",
        "Inovance AM" or "Inovance EVO" => "MW100",
        _ => "D100"
    };
    private int SimulationStride => IsS7 || IsRfid || Page.Key.StartsWith("FormLsis", StringComparison.Ordinal) ? 8 : 4;
    private static string NextAddress(string address, int offset)
    {
        if (address.EndsWith(']') && address.LastIndexOf('[') is int index && index > 0 &&
            int.TryParse(address.AsSpan(index + 1, address.Length - index - 2), out var position))
            return address[..(index + 1)] + (position + offset) + "]";
        var start = address.Length;
        while (start > 0 && char.IsAsciiDigit(address[start - 1])) start--;
        return address[..start] + (int.Parse(address[start..]) + offset);
    }
    [RelayCommand] private Task StartServer() => Run(StartServerCore);
    private async Task StartServerCore()
    {
        try
        {
            if (Terminal != null) { await Terminal.StartAsync(); return; }
            var port = int.Parse(ServerPort);
            if (Web != null) { LoopbackOnly = true; await Web.StartServerAsync(port); }
            else if (Secs != null) { LoopbackOnly = true; await Secs.StartServerAsync(); }
            else if (Tightening != null) { LoopbackOnly = true; await Tightening.Service.StartAsync(port); }
            else if (IsReceiver) await Incoming.StartAsync(port, IsUdp, LoopbackOnly);
            else if (Field!=null) await Field.StartServerAsync(port);
            else if (IsReader) await StartReaderServer(port);
            else if (IsCjt) StartCjtServer(port);
            else if (Redis != null) { LoopbackOnly = true; await Redis.StartAsync(port); }
            else if (Knx != null) { LoopbackOnly = true; Knx.Service.Gateway.Start(port); Knx.Refresh(); }
            else if (IsIec) await Iec.StartAsync(port, byte.Parse(ServerStation), int.Parse(IecCount), LoopbackOnly);
            else if (IsMessaging) await StartMessageServer(port);
            else if (IsCnc) await Cnc.StartAsync(port, CncSnapshot());
            else if (IsRobot) { await StartRobotServer(port); port = Controller.Simulator.Port; }
            else if (IsIndustrial) await industrial.StartServerAsync(driverIndex, port, IndustrialOptions(true));
            else await simulationServer.StartAsync(ServerOptions());
            IsServerRunning = true;
            var bind = LoopbackOnly ? (ServerIpv6 ? "[::1]" : "127.0.0.1") : "所有网卡";
            ServerStatus = IsMotor ? $"TCP · {bind}:{port} / UDP 周期" : $"{ServerTransports[ServerTransportIndex]} · {bind}:{port}" +
                (HasSecondPort ? $"  /  UDP {ServerSecondaryPort}" : "");
            if (ShowRegisterTabs && !IsCjt) { RefreshServerDisplay(); AppendSimulationLog("服务端运行中 · " + ServerStatus); }
            Log("服务端运行中 · " + ServerStatus);
        }
        catch (Exception ex) { ServerStatus = ex.Message; throw; }
    }
    [RelayCommand]
    private Task StopServer() => Run(async () =>
    {
        if (IsConnected && !UsingCom && Host is "127.0.0.1" or "::1" && (Port == ServerPort || (IsUdp && HasSecondPort && Port == ServerSecondaryPort))) await DisconnectCore();
        await StopSimulatorAsync();
        Log("本机服务端已停止");
    });
    [RelayCommand]
    private void UseSimulatorAsClient()
    {
        if (IsModbus && (ServerRtuOverTcp || (IsUdp ? ServerTransportIndex == 0 : ServerTransportIndex == 1)))
        {
            AppendSimulationLog($"当前客户端使用 {(IsUdp ? "UDP" : "TCP")}，请选择相同的传输方式并关闭 RTU over TCP。");
            return;
        }
        if (IsConnected) { AppendSimulationLog("请先断开当前客户端。"); return; }
        if (IsSerial) SerialKindIndex = 1;
        Host = ServerIpv6 ? "::1" : "127.0.0.1";
        if (HasCipBrowser) CipRoute = "";
        Port = IsUdp && HasSecondPort ? ServerSecondaryPort : ServerPort;
        if (IsCjt)
        {
            Station = ServerStation; SelectedTab = 0;
            Log($"已填入本机模拟表 {Host}:{Port}。");
            return;
        }
        if (IsFreedom)
        {
            FormatIndex = 0;
            SelectedTab = 0;
            Log($"已填入本机 Modbus {Host}:{Port}，按 ABCD 解码。");
            return;
        }
        if (Web != null) { Web.Https = false; Web.Tab = 0; return; }
        if (Secs != null) { Secs.DeviceId = Secs.ServerId; Secs.EncodingIndex = Secs.ServerEncoding; Secs.Tab = 0; return; }
        if (Tightening != null) { Tightening.Tab = 0; return; }
        if (Field!=null) { Station=ServerStation; Field.Tab=0; return; }
        if (IsReader) { ReaderTab = 0; return; }
        if (Redis != null) { Redis.Practice(Redis); Log($"已填入本机 Redis {Host}:{Port}"); return; }
        if (Knx != null) { Knx.Practice(); Log($"已填入本机 KNX 网关 {Host}:{Port}"); return; }
        if (IsIec || IsCnc || IsRobot || IsMessaging)
        {
            if (IsIec) { Station = ServerStation; IecTab = 0; }
            else if (IsMessaging) MessageTab = 0;
            else if (IsCnc) CncTab = 0;
            else RobotTab = 0;
            Log($"已填入本机模拟器 {Host}:{Port}");
            return;
        }
        Station = ServerStation;
        FormatIndex = ServerFormatIndex;
        StringReverse = ServerStringReverse;
        AddressMappingIndex = ServerMappingIndex;
        Address = BatchAddress = SearchAddress = InitialAddress;
        if (!IsDlt) LocalAddress = InitialAddress;
        else { MeterIdentifiers = Address; MeterFe = ServerMeterFe; }
        Status = "未连接";
        Log($"已填入本机模拟器 {Host}:{Port}");
        SelectedTab = IsCipBrowser ? CipBrowserTab : 0;
    }
    [RelayCommand]
    private Task LocalRead() => Run(async () =>
    {
        LocalResult = await simulationServer.ReadLocalAsync(LocalAddress, LocalType, ushort.Parse(LocalCount));
        AppendSimulationLog($"本地读 {LocalAddress} → {LocalResult}");
    });
    [RelayCommand]
    private Task LocalWrite() => Run(async () =>
    {
        await simulationServer.WriteLocalAsync(LocalAddress, LocalType, LocalValue);
        LocalResult = IsDlt ? "写后回读一致" : "写入成功";
        AppendSimulationLog($"本地写 {LocalAddress} · {LocalValue}");
    });

    private async Task StartDemoServer()
    {
        // A different process can claim a port between the probe and HSL binding its socket.
        for (var attempt = 0; ; attempt++)
        {
            ServerPort = LoopbackPort.Select(IsUdp).ToString();
            try { await StartServerCore(); return; }
            catch (System.Net.Sockets.SocketException ex) when (attempt < 2 &&
                ex.SocketErrorCode is System.Net.Sockets.SocketError.AddressAlreadyInUse or System.Net.Sockets.SocketError.AccessDenied)
            {
                AppendSimulationLog("端口不可用，正在选择其他本机端口。");
            }
        }
    }

    // Only called by the launchpad with a new, empty document. Never run imported expressions automatically.
    public async Task StartDemoAsync()
    {
        if (!CanQuickStart || Tags.Count > 0) return;
        await Run(async () =>
        {
            if (IsCjt) { await StartCjtDemo(); return; }
            if (IsFreedom) { await StartFreedomDemo(); return; }
            if (Terminal != null) { await Terminal.StartAsync(true); return; }
            if (LogTool != null) { await LogTool.DemoAsync(); return; }
            if (Signals != null) { Signals.Demo(); return; }
            if (Utility != null) { await Utility.DemoAsync(); return; }
            if (IsRobot) { await StartRobotDemo(); return; }
            if (IsHttp) { await StartHttpDemo(); return; }
            if (IsSecs) { await StartSecsDemo(); return; }
            if (IsOpenProtocol) { await StartTighteningDemo(); return; }
            if (IsReceiver) { await StartReceiverDemo(); return; }
            if (IsField) { await DemoField(); return; }
            if (IsReader) { await StartReaderDemo(); return; }
            if (IsRedis) { await StartRedisExerciseAsync(); return; }
            if (IsKnx) { await StartKnxExerciseAsync(); return; }
            if (IsIec) { await StartIecDemo(); return; }
            if (IsMessaging) { await StartMessagingDemo(); return; }
            LoopbackOnly = true;
            ServerIpv6 = ServerRtuOverTcp = false;
            ServerTransportIndex = IsUdp ? 1 : 0;
            if (IsCnc)
            {
                try
                {
                    await StartDemoServer();
                    UseSimulatorAsClient();
                    await ConnectCore();
                    await ReadCncCore();
                }
                catch
                {
                    await DisconnectCore();
                    await StopSimulatorAsync();
                    throw;
                }
                return;
            }
            if (IsDam)
            {
                SimulationRows.Clear();
                SimulationRows.Add(new() { Name = "温度 01", Address = "x=4;0", TimeMilliseconds = "500", Expression = "(short)(302 + 22 * Math.Sin(x / 5.0))", Mark = "°C" });
                SimulationRows.Add(new() { Name = "温度 128", Address = "x=4;127", TimeMilliseconds = "500", Expression = "(short)(480 + 42 * Math.Cos(x / 6.0))", Mark = "°C" });
            }
            else if (IsDelixi)
            {
                SimulationRows.Clear();
                SimulationRows.Add(new() { Name = "A 相电压", Address = "768", TimeMilliseconds = "500", Expression = "(short)(2206 + 8 * Math.Sin(x / 6.0))", Mark = "V" });
                SimulationRows.Add(new() { Name = "B 相电压", Address = "769", TimeMilliseconds = "500", Expression = "(short)(2198 + 7 * Math.Cos(x / 6.0))", Mark = "V" });
            }
            else if (IsAiBus)
            {
                SimulationRows.Clear();
                SimulationRows.Add(new() { Name = "给定值", Address = "0", TimeMilliseconds = "300", Expression = "(short)(252 + 6 * Math.Sin(x / 8.0))", Mark = "℃" });
                SimulationRows.Add(new() { Name = "上限报警", Address = "1", TimeMilliseconds = "300", Expression = "(short)350", Mark = "℃" });
            }
            else if (IsDlt)
            {
                SimulationRows.Clear();
                foreach (var sample in MeterSamples()) SimulationRows.Add(sample);
            }
            else if (IsS7Plus) SetS7Samples();
            else if (IsLsCpu) SetLsSamples();
            else if (IsMotor)
            {
                MotorHardware = false;
                SimulationRows.Clear();
                SimulationRows.Add(new() { Name = "任意监视 3", Address = "input[48]", TimeMilliseconds = "200", Expression = "(short)(1300 + 150 * Math.Sin(x / 12.0))", Mark = "Int16" });
                SimulationRows.Add(new() { Name = "任意监视 2", Address = "input[44]", TimeMilliseconds = "200", Expression = "(short)(900 + 90 * Math.Cos(x / 10.0))", Mark = "Int16" });
            }
            else
            {
                var first = InitialAddress;
                var second = IsRkc ? "S1" : NextAddress(first, 4);
                SimulationRows.Clear();
                SimulationRows.Add(new()
                {
                    Name = "入口温度",
                    Address = first,
                    TimeMilliseconds = "200",
                    Expression = "(short)(52 + 9 * Math.Sin(x / 9.0))",
                    Mark = "°C"
                });
                SimulationRows.Add(new()
                {
                    Name = "出口温度",
                    Address = second,
                    TimeMilliseconds = "200",
                    Expression = "(short)(35 + 6 * Math.Cos(x / 7.0))",
                    Mark = "°C"
                });
                if (IsRkc)
                {
                    SimulationRows[0].Name = "测量值";
                    SimulationRows[1].Name = "设定值";
                    foreach (var row in SimulationRows) row.Expression = row.Expression.Replace("(short)", "");
                }
            }
            try
            {
                await StartDemoServer();
                UseSimulatorAsClient();
                DataType = IsRkc || IsDlt ? "Double" : "Int16";
                if (HasClientTrace) await SetTrace(true);
                await ConnectCore();
                if (IsDam)
                    await simulationServer.WriteLocalAsync("x=4;0", "Int16", IndustrialPlcService.DamDemoWords);
                if (IsDelixi)
                    await simulationServer.WriteLocalAsync("768", "Int16", IndustrialPlcService.DelixiDemoWords);
                if (IsAiBus)
                    await simulationServer.WriteLocalAsync("1000", "Int16", "248");
                var expressions = SimulationRows.Select(row => row.Definition()).ToArray();
                await simulationServer.RunSimulationOnceAsync(expressions, snapshot =>
                {
                    if (snapshot.Error.Length != 0) throw new InvalidOperationException(snapshot.Error);
                    UpdateSimulationRow(snapshot);
                });
                await simulationServer.StartSimulationAsync(expressions, UpdateSimulationRow);
                IsSimulating = true;
                if (IsDam)
                {
                    await RefreshTemperatures();
                    SelectedTab=0;
                    return;
                }
                TableInterval = "250";
                foreach (var source in SimulationRows)
                {
                    var row = new TagRow
                    {
                        Name = source.Name,
                        Address = source.Address,
                        Expression = IsDelixi || IsAiBus ? "x / 10.0" : "",
                        Unit = IsDlt || IsDelixi || IsAiBus || IsLsCpu ? source.Mark : IsRkc || IsMotor ? "" : "°C",
                        DataTypeCode = IsRkc || IsDlt ? "double" : "short",
                        IsPlotted = true,
                        CurveColor = Tags.Count == 0 ? "#2875ED" : "#00A37A"
                    };
                    TrackRow(row);
                    Tags.Add(row);
                }
                SelectedTag = Tags[0];
                await SampleTableAsync(CancellationToken.None);
                if (Tags.Any(row => row.Error.Length > 0)) throw new InvalidOperationException("本机点表回读失败。");
                if (IsRfid)
                {
                    TagFirstBlock = (100 / int.Parse(ReaderBlockSize)).ToString();
                    await ReadCarrier(true);
                    SelectedTab = 14;
                }
                else if (IsCipBrowser)
                {
                    if (CipTags == null || CipTags.Rows.Length != 20) throw new InvalidOperationException("CIP 模拟器未返回 20 个标签。");
                    await CipTags.ShowValuesCore();
                    SelectedTab = CipBrowserTab;
                }
                else if (Browser != null)
                {
                    await Browser.LoadPracticeAsync();
                    SelectedTab = S7BrowserTab;
                }
                else if (IsSiemensApi)
                {
                    UseApiExamples();
                    SelectedTab = SiemensApiTab;
                }
                else if (IsMotor) SelectedTab = MotorTab;
                else SelectedTab = 3;
                Log($"本机联调已启动 · {ServerPort} · 两个点位，每 250 ms 采集");
            }
            catch
            {
                await DisconnectCore();
                await StopSimulatorAsync();
                throw;
            }
        });
        if (CanOperate && IsDam) StartTemperatures();
        else if (CanOperate && ShowRegisterTabs && !IsFreedom && !IsCjt) StartTable();
    }
    [RelayCommand]
    private void AddSimulationRow()
    {
        if (IsSimulating) return;
        var row = new SimulationRow { Name = $"点位{SimulationRows.Count + 1}", Address = IsS7Plus ? S7Training.SampleAddress(SimulationRows.Count) : IsDlt ? LocalAddress : IsRkc ? "S1" : NextAddress(InitialAddress, SimulationRows.Count * SimulationStride) };
        SimulationRows.Add(row); SelectedSimulationRow = row;
    }
    [RelayCommand] private void RemoveSimulationRow() { if (!IsSimulating && SelectedSimulationRow is not null) SimulationRows.Remove(SelectedSimulationRow); }
    [RelayCommand] private void ClearSimulationRows() { if (!IsSimulating) SimulationRows.Clear(); }
    [RelayCommand]
    private void SaveSimulationTable()
    {
        try
        {
            var path = Path.GetFullPath(SimulationPath); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path)) File.Copy(path, path + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak");
            new XElement("SimulationTable", SimulationRows.Select(row => row.ToXml())).Save(path);
            AppendSimulationLog("模拟表已保存（官方 SimulateWrite 属性结构）");
        }
        catch (Exception ex) { AppendSimulationLog(ex.Message); }
    }
    [RelayCommand]
    private void LoadSimulationTable()
    {
        if (IsSimulating) return;
        try
        {
            var root = XElement.Load(SimulationPath);
            var rows = root.DescendantsAndSelf("SimulateWrite").Select(SimulationRow.FromXml).ToArray();
            foreach (var row in rows) row.Definition();
            SimulationRows.Clear(); foreach (var row in rows) SimulationRows.Add(row);
            AppendSimulationLog($"已加载 {rows.Length} 项模拟表达式");
        }
        catch (Exception ex) { AppendSimulationLog(ex.Message); }
    }
    [RelayCommand]
    private async Task StartSimulation()
    {
        try
        {
            var definitions = SimulationRows.Select(row => row.Definition()).ToArray();
            await simulationServer.StartSimulationAsync(definitions, UpdateSimulationRow);
            IsSimulating = true;
        }
        catch (Exception ex) { AppendSimulationLog("模拟启动失败：" + ex.Message); }
    }
    [RelayCommand]
    private async Task StopSimulation()
    {
        await simulationServer.StopSimulationAsync(); IsSimulating = false;
    }
    [RelayCommand]
    private async Task RunSimulationOnce()
    {
        try
        {
            var definitions = SimulationRows.Select(row => row.Definition()).ToArray();
            await simulationServer.RunSimulationOnceAsync(definitions, UpdateSimulationRow);
        }
        catch (Exception ex) { AppendSimulationLog("单次模拟失败：" + ex.Message); }
    }
    private void UpdateSimulationRow(ModbusSimulationSnapshot snapshot)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (snapshot.Index < 0 || snapshot.Index >= SimulationRows.Count) return;
            var row = SimulationRows[snapshot.Index]; row.CurrentValue = snapshot.CurrentValue;
            row.Error = snapshot.Error; if (!string.IsNullOrEmpty(snapshot.Error)) AppendSimulationLog($"{row.Address}: {snapshot.Error}");
        });
    }
    private void AppendSimulationLog(string message)
    {
        Journal?.Message(message, HasError ? JournalSeverity.ERROR : JournalSeverity.INFO,"服务端");
        SimulationLog = $"{DateTime.Now:HH:mm:ss.fff}  {message}{Environment.NewLine}{SimulationLog}";
        if (SimulationLog.Length > 12000) SimulationLog = SimulationLog[..12000];
    }
    private async Task StopSimulatorAsync()
    {
        await DisconnectLocalClientsAsync();
        if (Terminal != null) { await Terminal.StopAsync(); return; }
        if (IsUtility) return;
        if (Web != null) await Web.StopServerAsync();
        else if (Secs != null) { await Secs.Service.StopAsync(); Secs.Refresh(true); }
        else if (Tightening != null) { await Tightening.Service.StopAsync(); Tightening.Refresh(true); }
        else if (IsReceiver) { if (incoming != null) await incoming.StopAsync(); RefreshInput(true); }
        else if (Field!=null) await Field.StopServerAsync();
        else if (IsReader) { if (scanner != null) await scanner.Simulator.StopAsync(); }
        else if (IsCjt) await StopCjtServerAsync();
        else if (Redis != null) await Redis.StopAsync();
        else if (Knx != null) { await Knx.Service.Gateway.StopAsync(); Knx.Refresh(); }
        else if (IsIec) { await Iec.StopAsync(); RefreshIec(true); }
        else if (IsMessaging) { await Messenger.StopAsync(); Peers.Clear(); }
        else if (IsCnc) await Cnc.StopAsync();
        else if (IsRobot) await Controller.Simulator.StopAsync();
        else await simulationServer.StopAsync();
        if (IsServerRunning && ShowRegisterTabs && !IsCjt) { RefreshServerDisplay(); AppendSimulationLog("服务端已停止"); }
        IsSimulating = false; IsServerRunning = false; ServerStatus = "已停止";
    }
}
