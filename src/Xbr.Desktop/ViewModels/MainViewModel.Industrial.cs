using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private readonly IndustrialPlcService industrial = new();
    private readonly int driverIndex;
    private MonitoredDevice Monitor => instrument != null ? instrument : freedom != null ? freedom : IsIndustrial ? industrial : service;
    public DeviceNode Page { get; }
    public PlcDriver? Driver => driverIndex >= 0 ? PlcDrivers.All[driverIndex] : null;
    public bool IsIndustrial => Driver != null;
    public bool IsLsCpu => Driver?.IsLsCpu == true;
    public bool IsMpi => Page.Key == "FormSiemensMPI";
    public bool CanChangeBindAddress => !IsCipBrowser && !IsRedis && !IsKnx && !IsS7Plus && !IsLsCpu && !IsMpi && !IsMotor && !IsSiemensApi;
    [ObservableProperty] private bool mpiHandshake = true;
    public bool ShowRegisterTabs => !IsRedis && !IsKnx && !IsField && !IsHttp && !IsSecs && !IsOpenProtocol && !IsReceiver && !IsReader && !IsRobot && !IsCnc && !IsMessaging && !IsIec && !IsUtility && !IsTerminal;
    public bool IsModbus => !IsIndustrial && ShowRegisterTabs && !IsFreedom && !IsCjt;
    public bool IsModbusUdp => Page.Key == "FormModbusUdp";
    public bool IsRtu => Driver?.IsRtu == true;
    public bool IsUdp => IsKnx || IsSick && ServerTransportIndex == 1 || Page.Key == "FormFreedomUdpNet" || Terminal?.IsUdp == true || IsModbusUdp || IsYrcUdp || IsHyundai || Driver?.Udp == true;
    public bool IsOmronUdp => Driver?.Form == "FormOmronUdp";
    public bool IsKossi => Page.Key == "FormkossiCip";
    public bool IsRfid => Driver?.Form == "FormTurckReaderNet";
    public bool HasStation => Page.Key is "FormEcFanMachine" or "FormVibrationSensorClient" || IsIec || IsModbus || Driver?.HasStation == true;
    public bool HasServerStation => HasStation && !IsKeyenceSerial && Driver?.Form != "FormCimonHmiProtocol";
    public string StationCaption => Page.Key=="FormVibrationSensorClient"?"设备地址": Driver?.Form == "FormCimonHmiProtocol" ? "帧序号" :
        Driver?.Form.StartsWith("FormOmronHostLink", StringComparison.Ordinal) == true ? "单元号" : "站号";
    public bool UsesCrc => IsRtu && !Page.Key.Contains("Ascii", StringComparison.Ordinal);
    public bool IsEstun => Driver?.IsEstun == true;
    public bool HasRobotData => IsFanuc || IsEstun;
    public string[] SeriesNames => Driver?.SeriesNames ?? [];
    public bool HasSeries => SeriesNames.Length > 0;
    [ObservableProperty] private string plcSeries = "";
    partial void OnPlcSeriesChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !SeriesNames.Contains(value)) return;
        LocalAddress = SearchAddress = Address = BatchAddress = InitialAddress;
        InitializeExamples();
        OnPropertyChanged(nameof(AddressHint));
    }
    public bool IsCip => Driver?.IsCip == true;
    public bool IsRkc => Driver?.IsRkc == true;
    public bool CanChooseSlot => IsCip && !Page.Key.Contains("ConnectedCip", StringComparison.Ordinal);
    public bool IsMc => Driver?.IsMc == true;
    public bool IsS7Plus => Driver?.IsS7Plus == true;
    public bool IsS7 => Driver?.IsS7 == true;
    public bool IsS7Classic => IsS7 && !IsS7Plus && Driver!.Form is not ("FormSiemensS200" or "FormSiemensS200Smart");
    public bool IsS7Micro => Driver?.Form == "FormSiemensS200";
    public bool IsFins => Driver?.IsFins == true;
    public bool IsFx => Driver?.Form is "FormMelsecSerialOverTcp" or "FormMelsecSerial";
    public bool IsFanuc => Driver?.IsFanuc == true;
    public bool IsNanjingDcs => Page.Key == "FormDcsNanJingAuto";
    public bool IsDelixi => Page.Key == "FormDTSU6606";
    public bool IsDf1 => Page.Key == "FormAllenBradleyDF1Serial";
    public bool IsAiBus => Page.Key == "FormYuDianAIBus";
    public bool HasFormat => IsNanjingDcs || IsFreedom || IsFins || IsModbus || IsRtu;
    public bool HasStringReverse => HasFormat || IsMc;
    public string DeviceTitle => IsRedis ? Models.DeviceCatalog.RedisTitle(Page.Key)! : IsKnx ? "KNX · UDP" : IsField ? FieldDeviceService.Title(Page.Key)! : IsHttp ? "HTTP · Web API" : IsSecs ? "SECS/GEM · HSMS" : IsOpenProtocol ? "Open Protocol · 拧紧控制器" : IsReceiver ? InputReceiver.Title(Page.Key)! : IsReader ? ReaderService.Title(Page.Key)! : IsCjt ? CjtMeterService.Title(Page.Key)! : IsFreedom ? FreedomService.Title(Page.Key)! : IsTerminal ? Models.DeviceCatalog.TerminalTitle(Page.Key)! : IsUtility ? Models.DeviceCatalog.UtilityTitle(Page.Key)! : IsIec ? "IEC 60870-5-104" : IsMessaging ? Messaging!.Title : IsCnc ? "FANUC 0i 数控机床" : Robot?.Title ?? Driver?.Label ?? (Page.Key is "FormModbus" or "FormModbusServer" ? "Modbus TCP" : Page.Label);
    public string LengthUnit => IsS7 ? "批量长度按字节" : "批量长度按协议地址单位";
    public string AddressHint => Page.Key switch
    {
        "FormAllenBrandlySLC" => "A9:0  ·  N7:0  ·  B3:0/2",
        "FormAllenBradleyDF1Serial" => "N7:0  ·  s=1;dst=2;src=1;N7:0",
        "FormSiemensWebApi" => "符号地址   ·   保留数据块名称的双引号   ·   原始值按大端读取",
        "FormSiemensMPI" => "M100   ·   M100.0 位读取   ·   DB1.0   ·   V100   ·   数值按大端解析",
        "FormOrientalMotorCip" => "input[48] 输入区只读   ·   output[0] 输出区读写   ·   0 至 171 字节",
        "FormDcsNanJingAuto" => "连接时先查询状态，随后按 Modbus 寄存器地址读写",
        "FormDTSU6606" => "寄存器 768 起共 23 个字  ·  详见电参数",
        "FormYuDianAIBus" => "Int16 长度 1 读参数，4 读 PV、SV、状态和参数值",
        "FormKeyenceKvOld" => "DM100 字寄存器  ·  R1.00 继电器。旧 KV 数组逐项读写，中断时已写入的值会保留。",
        "FormLsisCpu" => "D100 和 T100 可读写一个 Int16（写 0–32767）  ·  MB100 只读  ·  其余为原版参考",
        "FormLsisCnet" or "FormLsisCnetOverTcp" => "M100  ·  MB100 字节  ·  MW100 字  ·  站号必须与模拟器一致",
        "FormMelsecRBinary" => "D100 字寄存器  ·  M100 位寄存器  ·  iQ-R 二进制扩展地址",
        "FormTurckReaderNet" or "FormTurckReaderServer" => "100 字节地址  ·  100.1 位地址  ·  在 RFID 载码体中查看数据块",
        _ => RegisterAddressHint
    };
    private string RegisterAddressHint => IsCjt ? "90-1F 当前流量   ·   D1-20 上月结算量   ·   写入仅支持 Hex" : IsFreedom ? "stx=n; 表示跳过响应前 n 字节。写入值必须包含在报文内。" : IsRkc ? "M1 测量值（只读）   ·   S1 设定值   ·   A1 报警设定" :
        IsS7Plus ? "8A0E0001.A   ·   在 Browser 选择变量或解析符号名" :
        IsS7 ? "M100   ·   M200.0   ·   DB1.0" :
        IsMc ? "D100   ·   M100   ·   X10   ·   Y10" :
        IsFins ? "D100   ·   D100.0   ·   W100   ·   H100" :
        IsCipBrowser ? "OUT   ·   TEST.Temperature   ·   TIMER1.PRE" :
        IsCip ? "A1   ·   A1[0]   ·   A5" :
        IsFanuc ? "D1   ·   D10   ·   I1   ·   Q1" :
        IsModbus ? "100   ·   s=2;100   ·   x=4;100   ·   100.0" : Driver?.ExampleAddress(PlcSeries) ?? "";
    public string[] RobotEncodings { get; } = ["UTF8", "ASCII", "GB2312", "UTF16"];
    public string[] FinsTypes { get; } = ["CS / CJ", "CV"];
    public string[] S7Types { get; } = ["默认", "PG", "OP", "S7 Basic"];
    [ObservableProperty] private string sourceNode = "1";
    [ObservableProperty] private string destinationNode = "";
    [ObservableProperty] private string gatewayCount = "2";
    [ObservableProperty] private string serviceId = "0";
    [ObservableProperty] private bool createTagWithWrite = true;
    [ObservableProperty] private bool contextCheck;
    [ObservableProperty] private bool checkCrc = true;
    [ObservableProperty] private string networkNumber = "0";
    [ObservableProperty] private string networkStation = "0";
    [ObservableProperty] private string targetIo = "03FF";
    [ObservableProperty] private bool contextAutoIncrement;
    [ObservableProperty] private string readerBlockSize = "8";
    [ObservableProperty] private bool bitToWord = true;
    [ObservableProperty] private string slot = "0";
    [ObservableProperty] private string rack = "0";
    [ObservableProperty] private string pdu = "-1";
    [ObservableProperty] private int s7Type;
    [ObservableProperty] private string localTsap = "";
    [ObservableProperty] private string destinationTsap = "";
    [ObservableProperty] private string finsUnit = "0";
    [ObservableProperty] private int finsType;
    [ObservableProperty] private bool copySid = true;
    [ObservableProperty] private bool receiveUntilEmpty;
    [ObservableProperty] private bool fxNewVersion = true;
    [ObservableProperty] private string robotEncoding = "UTF8";
    [ObservableProperty] private int selectedTab;
    [ObservableProperty] private string negotiated = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ConnectionSummary), nameof(ConnectionToggleHint), nameof(CipGridHeight))]
    private bool compactConnection;
    public bool CanFoldConnection => IsConnected && HasClientFields && (ShowRegisterTabs || IsKuka || IsKnx || IsRedis);
    public string ConnectionToggleHint => CompactConnection ? "展开连接参数" : "收起连接参数";
    public string ConnectionSummary => CompactConnection
        ? (UsingCom ? $"{SerialName} · {BaudRate}" : $"{Host}:{Port}") + (Negotiated.Length == 0 ? "" : Environment.NewLine + Negotiated)
        : Negotiated;
    partial void OnNegotiatedChanged(string value) => OnPropertyChanged(nameof(ConnectionSummary));

    [RelayCommand]
    private void ToggleConnectionDetails()
    {
        if (CanFoldConnection) CompactConnection = !CompactConnection;
    }
    [ObservableProperty] private string memoryPath = "";
    [ObservableProperty] private string fanucKey = "CurrentPose";
    [ObservableProperty] private string fanucData = "";
    public IReadOnlyList<string> FanucKeys => IndustrialPlcService.FanucKeys;
    [ObservableProperty] private string displayName = "";

    private PlcOptions IndustrialOptions(bool server = false)
    {
        static int? Hex(string text) => string.IsNullOrWhiteSpace(text) ? null : ushort.Parse(text, NumberStyles.HexNumber);
        return new()
        {
            ConnectTimeout = server ? 2000 : int.Parse(ConnectTimeout),
            ReceiveTimeout = server ? 2000 : int.Parse(ReceiveTimeout),
            NetworkNumber = byte.Parse(NetworkNumber),
            NetworkStation = byte.Parse(NetworkStation),
            TargetIO = ushort.Parse(TargetIo, NumberStyles.HexNumber),
            BitToWord = BitToWord,
            Rack = byte.Parse(Rack),
            Slot = byte.Parse(Slot),
            Pdu = int.Parse(Pdu),
            ConnectionType = S7Type == 0 ? null : (byte)S7Type,
            LocalTsap = Hex(LocalTsap),
            DestinationTsap = Hex(DestinationTsap),
            Source = byte.Parse(SourceNode),
            Destination = string.IsNullOrWhiteSpace(DestinationNode) ? null : byte.Parse(DestinationNode),
            GatewayCount = byte.Parse(GatewayCount),
            ServiceId = byte.Parse(ServiceId),
            Motor = IsMotor ? MrcSettings.Parse(MotorRunIdle, MotorRpi, MotorTimeout) : null,
            Meter = IsDlt ? MeterOptions(server) : null,
            Station = IsDlt ? (byte)1 : byte.Parse(server ? ServerStation : Station),
            CheckCrc = CheckCrc,
            Series = PlcSeries,
            AddressStartWithZero = AddressZero,
            StationCheck = StationCheck,
            Serial = !server && UsingCom ? ComSettings() : null,
            FrameFormat = int.Parse(FrameFormat),
            SumCheck = SumCheck,
            WaitTime = byte.Parse(LinkWait),
            MpiHandshake = MpiHandshake,
            UseStation = UseKeyenceStation,
            CreateTagWithWrite = CreateTagWithWrite,
            CipRoute = HasCipBrowser && !server ? CipRoute : "",
            ContextCheck = ContextCheck,
            ContextAutoIncrement = ContextAutoIncrement,
            ReaderBlockSize = IsRfid && server ? int.Parse(ReaderBlockSize) : 8,
            Unit = byte.Parse(FinsUnit),
            DataFormat = server ? ServerFormatIndex : FormatIndex,
            CvSeries = FinsType == 1,
            StringReverse = server ? ServerStringReverse : StringReverse,
            ReceiveUntilEmpty = ReceiveUntilEmpty,
            CopySid = CopySid,
            Encoding = RobotEncoding,
            FxNewVersion = FxNewVersion,
            RemoteWrite = ServerRemoteWrite,
            LoopbackOnly = LoopbackOnly
        };
    }

    [RelayCommand]
    private Task ReadFanuc() => Run(async () =>
    {
        if (IsEstun)
        {
            FanucData = await industrial.ReadEstunAsync();
            Log("读取埃斯顿控制器状态");
            return;
        }
        FanucData = await industrial.ReadFanucAsync(FanucKey);
        Log($"读取 FANUC · {FanucKey}");
    });

    [RelayCommand]
    private Task SaveMemory() => Run(async () =>
    {
        var path = Path.GetFullPath(MemoryPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak");
        await simulationServer.SaveMemoryAsync(path);
        AppendSimulationLog($"数据池已保存 · {path}");
    });
    [RelayCommand]
    private Task LoadMemory() => Run(async () =>
    {
        if (!File.Exists(MemoryPath)) throw new FileNotFoundException("请选择已有的数据池文件。");
        await simulationServer.LoadMemoryAsync(MemoryPath);
        AppendSimulationLog($"已恢复数据池 · {MemoryPath}");
    });
}
