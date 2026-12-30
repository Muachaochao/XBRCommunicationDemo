using HslCommunication.Core;
using HslCommunication.Instrument.Delixi;
using HslCommunication.Instrument.Temperature;
using HslCommunication.Core.Device;
using HslCommunication.ModBus;
using HslCommunication.Profinet.Turck;
using HslCommunication.Profinet.Delta;
using HslCommunication.Profinet.MegMeet;
using HslCommunication.Robot.Estun;
using HslCommunication.Instrument.RKC;
using HslCommunication.Profinet.AllenBradley;
using HslCommunication.Profinet.LSIS;
using HslCommunication.Profinet.Yamatake;
using HslCommunication.Profinet.Beckhoff;
using HslCommunication.Profinet.Cimon;
using HslCommunication.Profinet.FATEK;
using HslCommunication.Profinet.Fuji;
using HslCommunication.Profinet.GE;
using HslCommunication.Profinet.Inovance;
using HslCommunication.Profinet.Keyence;
using HslCommunication.Profinet.Melsec;
using HslCommunication.Profinet.Omron;
using HslCommunication.Profinet.Panasonic;
using HslCommunication.Profinet.Siemens;
using HslCommunication.Profinet.Toyota;
using HslCommunication.Profinet.Vigor;
using HslCommunication.Profinet.XINJE;
using HslCommunication.Profinet.YASKAWA;
using HslCommunication.Profinet.Yokogawa;
using HslCommunication.Robot.FANUC;

namespace Xbr.Communication;

public sealed record PlcOptions
{
    public MrcSettings? Motor { get; init; }
    public DltOptions? Meter { get; init; }
    public int FrameFormat { get; init; } = 1;
    public byte WaitTime { get; init; }
    public bool SumCheck { get; init; } = true;
    public bool MpiHandshake { get; init; } = true;
    public bool UseStation { get; init; }
    public SerialSettings? Serial { get; init; }
    public bool StationCheck { get; init; } = true;
    public int ConnectTimeout { get; init; } = 2000;
    public int ReceiveTimeout { get; init; } = 2000;
    public byte NetworkNumber { get; init; }
    public byte NetworkStation { get; init; }
    public ushort TargetIO { get; init; } = 0x03ff;
    public bool FxNewVersion { get; init; } = true;
    public bool BitToWord { get; init; } = true;
    public byte Rack { get; init; }
    public byte Slot { get; init; }
    public byte? ConnectionType { get; init; }
    public int? LocalTsap { get; init; }
    public int? DestinationTsap { get; init; }
    public int Pdu { get; init; } = -1;
    public bool CreateTagWithWrite { get; init; } = true;
    public bool ContextAutoIncrement { get; init; }
    public int ReaderBlockSize { get; init; } = 8;
    public string CipRoute { get; init; } = "";
    public bool ContextCheck { get; init; }
    public byte Station { get; init; } = 1;
    public byte Source { get; init; } = 1;
    public byte? Destination { get; init; }
    public byte GatewayCount { get; init; } = 2;
    public byte ServiceId { get; init; }
    public string Series { get; init; } = "";
    public bool AddressStartWithZero { get; init; } = true;
    public bool CheckCrc { get; init; } = true;
    public byte Unit { get; init; }
    public int DataFormat { get; init; } = 2;
    public bool CvSeries { get; init; }
    public bool ReceiveUntilEmpty { get; init; }
    public bool StringReverse { get; init; }
    public bool CopySid { get; init; } = true;
    public bool LoopbackOnly { get; init; } = true;
    public bool RemoteWrite { get; init; } = true;
    public string Encoding { get; init; } = "UTF8";
}

public sealed class PlcDriver(string form, string? serverForm, string label, string address, int port,
    Func<DeviceCommunication> clientFactory, Func<DeviceServer> serverFactory, bool serial = false)
{
    public string Form { get; } = form;
    public string? ServerForm { get; } = serverForm;
    public string Label { get; } = label;
    public string Address { get; } = address;
    public int Port { get; } = port;
    public bool IsSerial { get; } = serial;
    public bool Udp => Form is "FormMelsecUdp" or "FormMelsecAsciiUdp" or "FormOmronUdp" or "FormYASKAWAMemobusUdpNet";
    public bool IsRtu => Form is "FormDAM3601" or "FormDTSU6606" or "FormModbusRtuOverTcp" or "FormModbusAsciiOverTcp" or "FormInovanceSerialOverTcp"
        or "FormXinJESerialOverTcp" or "FormDeltaSerialOverTcp" or "FormDeltaSerialAsciiOverTcp" or "FormMegMeetSerialOverTcp"
        or "FormModbusRtu" or "FormModbusAscii" or "FormInovanceSerial" or "FormXinJEXCSerial" or "FormWeConModbusRtu"
        or "FormMegMeetSerial" or "FormInvtModbusRtu" or "FormDeltaDvpSerial" or "FormDeltaDvpSerialAscii";
    public bool IsS7Plus => Form == "FormSiemensS7Plus";
    public bool IsLsCpu => Form == "FormLsisCpu";
    public bool IsSiemensApi => Form == "FormSiemensWebApi";
    public bool IsMotor => Form == "FormOrientalMotorCip";
    public bool IsEstun => Form == "FormEstunTcp";
    public string[] SeriesNames { get; } = form switch
    {
        "FormInovanceSerialOverTcp" or "FormInovanceSerial" => ["AM", "H3U", "H5U", "Easy", "EVO"],
        "FormXinJESerialOverTcp" or "FormXinJEXCSerial" => ["XC", "XD", "XL"],
        "FormDeltaSerialOverTcp" or "FormDeltaSerialAsciiOverTcp" or "FormDeltaDvpSerial" or "FormDeltaDvpSerialAscii" => ["Dvp", "AS"],
        _ => []
    };
    // Original forms often open on bit devices. Keep a separate word address
    // for typed local writes and the F5 two-point monitor.
    public string ReadAddress => Form switch
    {
        "FormPanasonicMewOverTcp" or "FormPanasonicMew" => "R0",
        "FormFujiSPBOverTcp" or "FormFujiSPB" or "FormInovanceSerialOverTcp" or "FormInovanceSerial" or "FormDeltaSerialOverTcp" => "M100",
        "FormAllenBrandlyPCCC" => "A9:0",
        "FormLsisCpu" => "MB100",
        _ => Address
    };
    public string BatchAddress => Form == "FormLsisCnet" ? "MW100" : ReadAddress;
    public string ExampleAddress(string series) =>
        Form is "FormInovanceSerialOverTcp" or "FormInovanceSerial"
        ? series is "AM" or "EVO" ? "MW100" : "D100"
        : Address;
    public bool HasStation => !IsDlt && (IsRtu || IsEstun || IsRkc || Form == "FormDcsNanJingAuto" ||
        (IsSerial && Form != "FormMelsecSerial") || Form is
        "FormLsisCnetOverTcp" or "FormMelsecLinksOverTcp" or "FormMelsec3COverTcp" or "FormMelsec4COverTcp" or
        "FormSiemensPPIOverTcp" or "FormOmronHostLinkOverTcp" or "FormOmronHostLinkCModeOverTcp" or
        "FormPanasonicMewOverTcp" or "FormFujiSPBOverTcp" or "FormXinJEInternalTcp" or "FormCimonHmiProtocol" or
        "FormKeyenceNanoSerialOverTcp" or "FormDigitronCPLOverTcp" or "FormFatekProgrameOverTcp" or "FormVigorSerialOverTcp");
    private string Series(PlcOptions options)
    {
        if (SeriesNames.Length == 0) return "";
        if (options.Series.Length == 0) return SeriesNames[0];
        return SeriesNames.Contains(options.Series) ? options.Series : throw new ArgumentException("请选择有效的 PLC 型号。");
    }
    internal string Mapping(PlcOptions options)
    {
        var series = Series(options);
        return Form switch
        {
            "FormInovanceSerialOverTcp" or "FormInovanceSerial" => series is "H5U" or "Easy" ? "Inovance H5U/Easy" : "Inovance " + series,
            "FormXinJESerialOverTcp" or "FormXinJEXCSerial" => series == "XC" ? "XinJE XC" : "XinJE XD/XL",
            "FormDeltaSerialOverTcp" or "FormDeltaSerialAsciiOverTcp" or "FormDeltaDvpSerial" or "FormDeltaDvpSerialAscii" => series == "AS" ? "Delta AS" : "Delta DVP",
            "FormWeConModbusRtu" => "WeCon LX5V",
            "FormInvtModbusRtu" => "INVT TS",
            "FormMegMeetSerialOverTcp" or "FormMegMeetSerial" => "MegMeet",
            _ => "No Address Mapping"
        };
    }
    public bool IsS7 => Form.StartsWith("FormSiemensS", StringComparison.Ordinal);
    public bool IsMc => Form is "FormMelsecRBinary" or "FormMelsecBinary" or "FormMelsecAscii" or "FormKeyenceBinary" or "FormKeyenceAscii" or "FormPanasonicBinary" or "FormMelsecUdp" or "FormMelsecAsciiUdp";
    public bool IsFins => Form is "FormOmron" or "FormOmronUdp";
    public bool IsCipBrowser => Form == "FormAllenBrandlyBrowser";
    public bool HasCipBrowser => IsCipBrowser || Form == "FormAllenBrandly";
    public bool IsCip => IsCipBrowser || Form is "FormAllenBrandlyMicroCip" or "FormkossiCip" or "FormAllenBrandly" or "FormOmronCip" or "FormMelsecCipNet"
        or "FormOmronConnectedCip" or "FormAllenBrandlyConnectedCip" or "FormInovanceConnectedCip";
    public bool IsDlt => Form.StartsWith("FormDLT", StringComparison.Ordinal);
    public bool IsDlt698 => Form.StartsWith("FormDLT698", StringComparison.Ordinal);
    public bool IsDlt1997 => Form.StartsWith("FormDLT645With1997", StringComparison.Ordinal);
    public bool IsRkc => Form is "FormRkcTemperatureControllerOverTcp" or "FormRkcTemperatureController";
    public bool IsFanuc => Form == "FormFanucRobot";
    public PlcOptions Defaults() => new()
    {
        ConnectTimeout = Form switch { "FormMelsecRBinary" => 3000, "FormOmronConnectedCip" or "FormInovanceConnectedCip" or "FormOrientalMotorCip" => 5000, _ => 2000 },
        BitToWord = Form != "FormMelsecRBinary",
        Meter = IsDlt ? new() : null,
        Slot = Form switch { "FormSiemensS300" => 2, "FormSiemensS400" => 3, _ => 0 },
        LocalTsap = Form == "FormSiemensS200" ? 0x4d57 : null,
        DestinationTsap = Form == "FormSiemensS200" ? 0x4d57 : null,
        Series = SeriesNames.FirstOrDefault() ?? "",
        FrameFormat = Form == "FormInovanceLinks" ? 4 : 1,
        Station = Form switch
        {
            "FormSiemensMPI" or "FormSiemensPPI" or "FormSiemensPPIOverTcp" => 2,
            "FormPanasonicMew" or "FormPanasonicMewOverTcp" => 238,
            "FormFujiSPB" or "FormFujiSPBOverTcp" or "FormVigorSerial" or "FormVigorSerialOverTcp" or
            "FormKeyenceNanoSerial" or "FormKeyenceNanoSerialOverTcp" or "FormOmronHostLink" or "FormOmronHostLinkOverTcp" or
            "FormOmronHostLinkCMode" or "FormOmronHostLinkCModeOverTcp" or "FormMelsecLinks" or "FormMelsecLinksOverTcp" or
            "FormMelsec3C" or "FormMelsec3COverTcp" or "FormMelsec4C" or "FormMelsec4COverTcp" or "FormInovanceLinks" or
            "FormXinJEInternalTcp" => 0,
            _ => 1
        },
        DataFormat = Form is "FormDcsNanJingAuto" or "FormDTSU6606" or "FormXinJESerialOverTcp" or "FormXinJEXCSerial" ? 0 : 2,
        Destination = Form == "FormAllenBradleyDF1Serial" ? (byte)2 : null,
        StringReverse = IsFins
    };

    private void ConfigureSerial(DeviceSerialPort serialClient, PlcOptions options)
    {
        var station = options.Station;
        switch (serialClient)
        {
            case LSCpu endpoint: endpoint.Station = station; break;
            case LSCnet endpoint: endpoint.Station = station; break;
            case MelsecFxLinks endpoint:
                endpoint.Station = station; endpoint.Format = options.FrameFormat;
                endpoint.SumCheck = options.SumCheck; endpoint.WaittingTime = options.WaitTime; break;
            case KeyenceNanoSerial endpoint: endpoint.Station = station; endpoint.UseStation = options.UseStation; break;
            case MelsecA3CNet endpoint:
                endpoint.Station = station; endpoint.Format = options.FrameFormat; endpoint.SumCheck = options.SumCheck; break;
            case SiemensMPI endpoint: endpoint.Station = station; break;
            case SiemensPPI endpoint: endpoint.Station = station; break;
            case PanasonicMewtocol endpoint: endpoint.Station = station; break;
            case TemperatureController endpoint: endpoint.Station = station; break;
            case DigitronCPL endpoint: endpoint.Station = station; break;
            case FatekProgram endpoint: endpoint.Station = station; break;
            case VigorSerial endpoint: endpoint.Station = station; break;
            case FujiSPB endpoint: endpoint.Station = station; break;
            case OmronHostLink endpoint: endpoint.UnitNumber = station; break;
            case OmronHostLinkCMode endpoint: endpoint.UnitNumber = station; break;
            case MelsecFxSerial fx: fx.IsNewVersion = options.FxNewVersion; break;
            case AllenBradleyDF1Serial df1:
                df1.Station = station;
                df1.DstNode = options.Destination ?? 2;
                df1.SrcNode = options.Source;
                break;
            case YuDianAIBus ai: ai.Station = station; break;
            case ModbusRtu bus:
                var series = Series(options);
                bus.Station = station;
                bus.StationCheckMatch = options.StationCheck;
                bus.Crc16CheckEnable = options.CheckCrc;
                bus.AddressStartWithZero = options.AddressStartWithZero;
                bus.DataFormat = (DataFormat)options.DataFormat;
                bus.IsStringReverse = options.StringReverse;
                if (bus is InovanceSerial inovance) inovance.Series = Enum.Parse<InovanceSeries>(series);
                if (bus is XinJESerial xinje) xinje.Series = Enum.Parse<XinJESeries>(series);
                if (bus is DeltaSerial delta) delta.Series = Enum.Parse<DeltaSeries>(series);
                if (bus is DeltaSerialAscii ascii) ascii.Series = Enum.Parse<DeltaSeries>(series);
                if (Form is "FormWeConModbusRtu" or "FormInvtModbusRtu")
                    bus.RegisteredAddressMapping(ModbusAddressMappings.Resolve(Mapping(options)));
                break;
        }
    }

    private static void ConfigureStationServer(DeviceServer server, PlcOptions options)
    {
        var station = options.Station;
        switch (server)
        {
            case MelsecFxLinksServer endpoint:
                endpoint.Station = station; endpoint.Format = options.FrameFormat; endpoint.SumCheck = options.SumCheck; break;
            case MelsecA4CServer endpoint:
                endpoint.Station = station; endpoint.Format = options.FrameFormat; endpoint.SumCheck = options.SumCheck; break;
            case MelsecA3CServer endpoint:
                endpoint.Station = station; endpoint.Format = options.FrameFormat; endpoint.SumCheck = options.SumCheck; break;
            case MpiBenchServer endpoint: endpoint.Station = station; endpoint.Handshake = options.MpiHandshake; break;
            case SiemensPPIServer endpoint: endpoint.Station = station; break;
            case PanasonicMewtocolServer endpoint: endpoint.Station = station; break;
            case TemperatureControllerServer endpoint: endpoint.Station = station; break;
            case DigitronCPLServer endpoint: endpoint.Station = station; break;
            case FatekProgramServer endpoint: endpoint.Station = station; break;
            case VigorServer endpoint: endpoint.Station = station; break;
            case FujiSPBServer endpoint: endpoint.Station = station; break;
            case OmronHostLinkServer endpoint: endpoint.UnitNumber = station; break;
            case OmronHostLinkCModeServer endpoint: endpoint.UnitNumber = station; break;
        }
    }

    internal DeviceCommunication CreateClient(PlcOptions options)
    {
        if (options.ConnectTimeout < 1 || options.ReceiveTimeout < 1) throw new ArgumentException("连接和接收超时必须为正整数。");
        if (IsDlt) options.Meter?.Validate();
        if (IsMotor)
        {
            var settings = (options.Motor ?? new()).Validate();
            HslCommunication.Profinet.OrientalMotor.OrientalMotorEipNet motor = settings.UseHardware ? new() : new MrcBenchClient();
            motor.RunIdleHeader = settings.RunIdleHeader;
            motor.RPITime = settings.RPITime;
            motor.ActualTimeout = settings.ActualTimeout;
            return motor;
        }
        MessageRouter? router = null;
        if (HasCipBrowser && !string.IsNullOrWhiteSpace(options.CipRoute))
        {
            if (options.CipRoute.Length > 256) throw new ArgumentException("MessageRouter 最大长度为 256。");
            try { router = new MessageRouter(options.CipRoute.Trim()); }
            catch (Exception ex) { throw new ArgumentException("请检查 MessageRouter · " + ex.Message, ex); }
        }
        var client = clientFactory();
        if (IsDlt)
        {
            DltMeter.Configure(client, options.Meter ?? new());
            return client;
        }
        switch (client)
        {
            case DeviceSerialPort endpoint:
                ConfigureSerial(endpoint, options);
                break;
            case MelsecFxLinksOverTcp link:
                link.Station = options.Station; link.Format = options.FrameFormat;
                link.SumCheck = options.SumCheck; link.WaittingTime = options.WaitTime; break;
            case MelsecA3CNetOverTcp mcLink:
                mcLink.Station = options.Station; mcLink.Format = options.FrameFormat; mcLink.SumCheck = options.SumCheck; break;
            case KeyenceNanoSerialOverTcp nano: nano.Station = options.Station; nano.UseStation = options.UseStation; break;
            case SiemensPPIOverTcp endpoint: endpoint.Station = options.Station; break;
            case PanasonicMewtocolOverTcp endpoint: endpoint.Station = options.Station; break;
            case TemperatureControllerOverTcp endpoint: endpoint.Station = options.Station; break;
            case DigitronCPLOverTcp endpoint: endpoint.Station = options.Station; break;
            case FatekProgramOverTcp endpoint: endpoint.Station = options.Station; break;
            case VigorSerialOverTcp endpoint: endpoint.Station = options.Station; break;
            case FujiSPBOverTcp endpoint: endpoint.Station = options.Station; break;
            case XinJEInternalNet endpoint: endpoint.Station = options.Station; break;
            case CimonHmiProtocol endpoint: endpoint.FrameNo = options.Station; break;
            case OmronHostLinkOverTcp endpoint: endpoint.UnitNumber = options.Station; break;
            case OmronHostLinkCModeOverTcp endpoint: endpoint.UnitNumber = options.Station; break;
            case LSCnetOverTcp ls: ls.Station = options.Station; break;
            case OmronCipNet cip when Form == "FormkossiCip":
                cip.Slot = options.Slot;
                cip.ContextCheck = options.ContextCheck;
                cip.ContextIdAutoIncrement = options.ContextAutoIncrement;
                break;
            case AllenBradleyNet cip:
                if (router != null) cip.MessageRouter = router;
                cip.Slot = options.Slot;
                cip.ContextCheck = options.ContextCheck;
                break;
            case MelsecFxSerialOverTcp fx:
                fx.IsNewVersion = options.FxNewVersion;
                break;
            case OmronFinsUdp udp:
                if (options.Destination is byte da1) udp.DA1 = da1;
                udp.GCT = options.GatewayCount;
                udp.SID = options.ServiceId;
                udp.SA1 = options.Source;
                udp.DA2 = options.Unit;
                udp.PlcType = options.CvSeries ? OmronPlcType.CV : OmronPlcType.CSCJ;
                udp.ByteTransform.DataFormat = (DataFormat)options.DataFormat;
                udp.ByteTransform.IsStringReverseByteWord = options.StringReverse;
                break;
            case EstunTcpNet estun:
                estun.Station = options.Station;
                break;
            case NanjingDcsClient dcs:
                dcs.Station = options.Station;
                dcs.AddressStartWithZero = options.AddressStartWithZero;
                dcs.DataFormat = (DataFormat)options.DataFormat;
                dcs.IsStringReverse = options.StringReverse;
                break;
            case ModbusRtuOverTcp rtu:
                var series = Series(options);
                if (rtu is InovanceSerialOverTcp inovance) inovance.Series = Enum.Parse<InovanceSeries>(series);
                if (rtu is XinJESerialOverTcp xinje) xinje.Series = Enum.Parse<XinJESeries>(series);
                if (rtu is DeltaSerialOverTcp delta) delta.Series = Enum.Parse<DeltaSeries>(series);
                if (rtu is DeltaSerialAsciiOverTcp ascii) ascii.Series = Enum.Parse<DeltaSeries>(series);
                rtu.AddressStartWithZero = options.AddressStartWithZero;
                rtu.Station = options.Station;
                rtu.StationCheckMatch = options.StationCheck;
                rtu.Crc16CheckEnable = options.CheckCrc;
                rtu.DataFormat = (DataFormat)options.DataFormat;
                rtu.IsStringReverse = options.StringReverse;
                break;
            case MelsecMcRNet r:
                r.NetworkNumber = options.NetworkNumber;
                r.NetworkStationNumber = options.NetworkStation;
                r.TargetIOStation = options.TargetIO;
                r.EnableWriteBitToWordRegister = options.BitToWord;
                r.ByteTransform.IsStringReverseByteWord = options.StringReverse;
                break;
            case MelsecMcNet mc:
                mc.NetworkNumber = options.NetworkNumber;
                mc.NetworkStationNumber = options.NetworkStation;
                mc.TargetIOStation = options.TargetIO;
                mc.EnableWriteBitToWordRegister = options.BitToWord;
                mc.ByteTransform.IsStringReverseByteWord = options.StringReverse;
                break;
            case SiemensS7Net s7 when Form == "FormSiemensS200":
                s7.LocalTSAP = options.LocalTsap ?? 0x4d57;
                s7.DestTSAP = options.DestinationTsap ?? 0x4d57;
                break;
            case SiemensS7Net s7 when Form != "FormSiemensS200Smart":
                if (options.Rack > 7 || options.Slot > 31) throw new ArgumentException("机架号应为 0–7，槽号应为 0–31。");
                s7.Rack = options.Rack;
                s7.Slot = options.Slot;
                if (options.ConnectionType is byte type) s7.ConnectionType = type;
                if (options.LocalTsap is int tsap) s7.LocalTSAP = tsap;
                s7.PDULength = options.Pdu;
                break;
            case OmronFinsNet fins:
                fins.DA2 = options.Unit;
                fins.PlcType = options.CvSeries ? OmronPlcType.CV : OmronPlcType.CSCJ;
                fins.ByteTransform.DataFormat = (DataFormat)options.DataFormat;
                fins.ByteTransform.IsStringReverseByteWord = options.StringReverse;
                fins.ReceiveUntilEmpty = options.ReceiveUntilEmpty;
                break;
            case FanucInterfaceNet robot:
                robot.StringEncoding = MonitoredDevice.GetEncoding(options.Encoding);
                break;
        }
        return client;
    }

    internal DeviceServer CreateServer(PlcOptions options)
    {
        if (IsDlt) options.Meter?.Validate();
        if (Form == "FormTurckReaderNet" && options.ReaderBlockSize is < 1 or > 64)
            throw new ArgumentOutOfRangeException(nameof(options.ReaderBlockSize), "每块字节数应为 1 至 64。");
        var server = HasCipBrowser && options.LoopbackOnly ? new RockwellLabServer() : serverFactory();
        if (server is Df1PipeServer df1) df1.Settings = options;
        if (server is LsCnetServer ls) ls.Station = options.Station;
        if (server is ReaderServer reader) reader.BytesOfBlock = options.ReaderBlockSize;
        if (IsDlt)
        {
            DltMeter.Configure(server, options.Meter ?? new());
            return server;
        }
        ConfigureStationServer(server, options);
        if (server is OmronFinsServer fins && IsFins)
        {
            fins.DataFormat = (DataFormat)options.DataFormat;
            fins.ByteTransform.IsStringReverseByteWord = options.StringReverse;
            fins.CopySID = options.CopySid;
        }
        if (server is ModbusTcpServer rtu)
        {
            rtu.Station = options.Station;
            rtu.UseModbusRtuOverTcp = IsRtu;
            if (IsRtu) rtu.RegisteredAddressMapping(ModbusAddressMappings.Resolve(Mapping(options)));
            rtu.DataFormat = (DataFormat)options.DataFormat;
            rtu.IsStringReverse = options.StringReverse;
        }
        if (server is AllenBradleyServer cip)
        {
            cip.CreateTagWithWrite = options.CreateTagWithWrite;
            cip.AddTagValue("A1", new short[64]);
            cip.AddTagValue("A5", new short[64]);
        }
        if (server is MelsecFxSerialServer fx) fx.IsNewVersion = options.FxNewVersion;
        if (server is MelsecMcServer mc) mc.ByteTransform.IsStringReverseByteWord = options.StringReverse;
        return server;
    }
}

public static class PlcDrivers
{
    // Form names are stable keys from DemoControl/FormPanelLeft, not display labels.
    public static readonly PlcDriver[] All =
    [
        new("FormMelsecBinary", "FormMcServer", "三菱 MC 3E Binary", "D100", 6000, () => new MelsecMcNet(), () => new MelsecMcServer(true)),
        new("FormSiemensS1200", "FormS7Server", "西门子 S7-1200", "M100", 102, () => new SiemensS7Net(SiemensPLCS.S1200), () => new SiemensS7Server()),
        new("FormOmron", "FormOmronServer", "欧姆龙 FINS TCP", "D100", 9600, () => new OmronFinsNet(), () => new OmronFinsServer()),
        new("FormSiemensS7Plus", null, "西门子 S7-PLUS", S7Training.First, 102, () => new SiemensS7Plus(), () => new S7TrainingServer()),
        new("FormSiemensS1500", null, "西门子 S7-1500", "M100", 102, () => new SiemensS7Net(SiemensPLCS.S1500), () => new SiemensS7Server()),
        new("FormSiemensS300", null, "西门子 S7-300", "M100", 102, () => new SiemensS7Net(SiemensPLCS.S300), () => new SiemensS7Server()),
        new("FormSiemensS400", null, "西门子 S7-400", "M100", 102, () => new SiemensS7Net(SiemensPLCS.S400), () => new SiemensS7Server()),
        new("FormSiemensS200", null, "西门子 S7-200", "M100", 102, () => new SiemensS7Net(SiemensPLCS.S200), () => new SiemensS7Server()),
        new("FormSiemensS200Smart", null, "西门子 S7-200 SMART", "M100", 102, () => new SiemensS7Net(SiemensPLCS.S200Smart), () => new SiemensS7Server()),
        new("FormMelsecAscii", null, "三菱 MC 3E ASCII", "D100", 6000, () => new MelsecMcAsciiNet(), () => new MelsecMcServer(false)),
        new("FormMelsec1EBinary", "FormMcA1EServer", "三菱 MC 1E Binary", "D100", 6000, () => new MelsecA1ENet(), () => new MelsecA1EServer(true)),
        new("FormMelsec1EAscii", null, "三菱 MC 1E ASCII", "D100", 6000, () => new MelsecA1EAsciiNet(), () => new MelsecA1EServer(false)),
        new("FormSiemensFW", "FormFetchWriteServer", "西门子 Fetch/Write", "M100", 102, () => new SiemensFetchWriteNet(), () => new SiemensFetchWriteServer()),
        new("FormOmronHostLinkOverTcp", "FormOmronHostLinkServer", "欧姆龙 HostLink", "D100", 2000, () => new OmronHostLinkOverTcp(), () => new OmronHostLinkServer()),
        new("FormOmronHostLinkCModeOverTcp", "FormOmronHostLinkCModeServer", "欧姆龙 HostLink C-Mode", "D100", 2000, () => new OmronHostLinkCModeOverTcp(), () => new OmronHostLinkCModeServer()),
        new("FormFanucRobot", "FormFanucRobotServer", "FANUC 机器人", "D1", 60008, () => new FanucInterfaceNet(), () => new FanucRobotServer()),
        new("FormGeSRTP", "FormGeSRTPServer", "GE SRTP", "R1", 18245, () => new GeSRTPNet(), () => new GeSRTPServer()),
        new("FormCimonHmiProtocol", "FormCimonServer", "CIMON HMI", "D100", 10260, () => new CimonHmiProtocol(), () => new CimonServer()),
        new("FormKeyenceNanoSerialOverTcp", "FormKeyenceNanoServer", "基恩士 Nano", "DM100", 8501, () => new KeyenceNanoSerialOverTcp(), () => new KeyenceNanoServer()),
        new("FormPanasonicMewOverTcp", "FormPanasonicMewtocolServer", "松下 Mewtocol", "DT100", 2000, () => new PanasonicMewtocolOverTcp(238), () => new PanasonicMewtocolServer()),
        new("FormFatekProgrameOverTcp", "FormFatekProgrameServer", "永宏 FATEK", "D100", 2000, () => new FatekProgramOverTcp(), () => new FatekProgramServer()),
        new("FormVigorSerialOverTcp", "FormVigorServer", "丰炜 Vigor", "D100", 5000, () => new VigorSerialOverTcp(), () => new VigorServer()),
        new("FormFujiSPHNet", "FormFujiSPHServer", "富士 SPH", "M1.1000", 507, () => new FujiSPHNet(), () => new FujiSPHServer()),
        new("FormYokogawaLinkTcp", "FormYokogawaLinkServer", "横河 Link TCP", "D100", 12289, () => new YokogawaLinkTcp(), () => new YokogawaLinkServer()),
        new("FormToyoPuc", "FormToyoPucServer", "丰田 ToyoPuc", "D100", 6000, () => new ToyoPuc(), () => new ToyoPucServer()),
        new("FormYASKAWAMemobusTcpNet", "FormMemobusTcpServer", "安川 Memobus TCP", "100", 9999, () => new MemobusTcpNet(), () => new MemobusTcpServer()),
        new("FormInovanceEasyNet", "FormInovanceEasyNetServer", "汇川 EasyNet", "W100", 12939, () => new InovanceEasyNet(), () => new InovanceEasyNetServer()),
        new("FormXinJEInternalTcp", "FormXinJEInternalServer", "信捷内部协议", "D100", 502, () => new XinJEInternalNet(), () => new XinJEServer()),
        new("FormBeckhoffAdsNet", "FormBeckhoffAdsServer", "倍福 ADS", "M100", 48898, () => new BeckhoffAdsNet(), () => new BeckhoffAdsServer()),
        new("FormMelsecSerialOverTcp", "FormFxSerialServer", "三菱 FX 编程口", "D100", 5014, () => new MelsecFxSerialOverTcp(), () => new MelsecFxSerialServer()),
        new("FormMelsecLinksOverTcp", "FormFxLinksServer", "三菱 FX Links", "D100", 2000, () => new MelsecFxLinksOverTcp(), () => new MelsecFxLinksServer()),
        new("FormKeyenceBinary", null, "基恩士 MC 3E Binary", "D100", 6000, () => new KeyenceMcNet(), () => new MelsecMcServer(true)),
        new("FormKeyenceAscii", null, "基恩士 MC 3E ASCII", "D100", 6000, () => new KeyenceMcAsciiNet(), () => new MelsecMcServer(false)),
        new("FormPanasonicBinary", null, "松下 MC 3E Binary", "D100", 5000, () => new PanasonicMcNet(), () => new MelsecMcServer(true)),
        new("FormMelsec3COverTcp", "FormMcA3CServer", "三菱 MC 3C", "D100", 6000, () => new MelsecA3CNetOverTcp(), () => new MelsecA3CServer()),
        new("FormMelsec4COverTcp", "FormMcA4CServer", "三菱 MC 4C", "D100", 6000, () => new MelsecA4CNetOverTcp(), () => new MelsecA4CServer()),
        new("FormSiemensPPIOverTcp", "FormSiemensPPIServer", "西门子 S7 PPI", "V100", 2000, () => new SiemensPPIOverTcp(), () => new SiemensPPIServer()),
        new("FormLsisFEnet", "FormLSisServer", "LSIS FEnet", "MB100", 2004, () => new LSFastEnet(), () => new LSisServer()),
        new("FormFujiSPBOverTcp", "FormFujiSPBServer", "富士 SPB", "D100", 9600, () => new FujiSPBOverTcp(), () => new FujiSPBServer()),
        new("FormFujiCSTNet", "FormFujiCSTServer", "富士 CST", "BD100", 7000, () => new FujiCommandSettingType(), () => new FujiCommandSettingTypeServer()),
        new("FormDigitronCPLOverTcp", "FormDigitronCPLServer", "山武 Digitron CPL", "100", 2000, () => new DigitronCPLOverTcp(), () => new DigitronCPLServer()),
        new("FormRkcTemperatureControllerOverTcp", "FormRkcTemperatureControllerServer", "理化 RKC", "M1", 2000, () => new TemperatureControllerOverTcp(), () => new TemperatureControllerServer()),
        new("FormAllenBrandlyPCCC", "FormPcccServer", "罗克韦尔 PCCC", "N7:0", 44818, () => new AllenBradleyPcccNet(), () => new AllenBradleyPcccServer()),
        new("FormAllenBrandly", "FormCipServer", "罗克韦尔 EtherNet/IP", "A1", 44818, () => new AllenBradleyNet(), () => new AllenBradleyServer()),
        new("FormOmronCip", "FormOmronCipServer", "欧姆龙 CIP", "A1", 44818, () => new OmronCipNet(), () => new OmronCipServer()),
        new("FormMelsecCipNet", null, "三菱 CIP", "A1", 44818, () => new MelsecCipNet(), () => new AllenBradleyServer()),
        new("FormOmronConnectedCip", null, "欧姆龙 Connected CIP", "A1", 44818, () => new OmronConnectedCipNet(), () => new OmronCipServer()),
        new("FormAllenBrandlyConnectedCip", null, "罗克韦尔 Connected CIP", "A1", 44818, () => new AllenBradleyConnectedCipNet(), () => new AllenBradleyServer()),
        new("FormInovanceConnectedCip", null, "汇川 Connected CIP", "A1", 44818, () => new InovanceConnectedCipNet(), () => new OmronCipServer()),
        new("FormMelsecUdp", null, "三菱 MC 3E UDP", "D100", 6000, () => new MelsecMcUdp(), () => new MelsecMcServer(true)),
        new("FormMelsecAsciiUdp", null, "三菱 MC ASCII UDP", "D100", 6000, () => new MelsecMcAsciiUdp(), () => new MelsecMcServer(false)),
        new("FormOmronUdp", "FormOmronUdpServer", "欧姆龙 FINS UDP", "D100", 9600, () => new OmronFinsUdp(), () => new OmronFinsUdpServer()),
        new("FormYASKAWAMemobusUdpNet", null, "安川 Memobus UDP", "100", 9999, () => new MemobusUdpNet(), () => new MemobusTcpServer()),
        new("FormInovanceSerialOverTcp", null, "汇川 Modbus RTU 透传", "MW100", 502, () => new InovanceSerialOverTcp(), () => new ModbusTcpServer()),
        new("FormXinJESerialOverTcp", null, "信捷 Modbus RTU 透传", "D100", 502, () => new XinJESerialOverTcp(), () => new ModbusTcpServer()),
        new("FormDeltaSerialOverTcp", null, "台达 Modbus RTU 透传", "D100", 502, () => new DeltaSerialOverTcp(), () => new ModbusTcpServer()),
        new("FormDeltaSerialAsciiOverTcp", null, "台达 Modbus ASCII 透传", "D100", 502, () => new DeltaSerialAsciiOverTcp(), () => new ModbusTcpServer()),
        new("FormMegMeetSerialOverTcp", null, "麦格米特 Modbus RTU 透传", "D100", 502, () => new MegMeetSerialOverTcp(), () => new ModbusTcpServer()),
        new("FormEstunTcp", null, "埃斯顿 Estun 机器人", "100", 502, () => new EstunTcpNet(), () => new ModbusTcpServer()),
        new("FormModbusRtuOverTcp", null, "Modbus RTU over TCP", "100", 502, () => new ModbusRtuOverTcp(), () => new ModbusTcpServer()),
        new("FormModbusAsciiOverTcp", null, "Modbus ASCII over TCP", "100", 502, () => new ModbusAsciiOverTcp(), () => new ModbusTcpServer()),
        new("FormModbusRtu", null, "Modbus RTU · 串口", "100", 502, () => new ModbusRtu(), () => new ModbusTcpServer(), serial: true),
        new("FormModbusAscii", null, "Modbus ASCII · 串口", "100", 502, () => new ModbusAscii(), () => new ModbusTcpServer(), serial: true),
        new("FormMelsecSerial", null, "三菱 FX 编程口 · 串口", "D100", 6000, () => new MelsecFxSerial(), () => new MelsecFxSerialServer(), serial: true),
        new("FormMelsecLinks", null, "三菱 FX Links · 串口", "D100", 2000, () => new MelsecFxLinks(), () => new MelsecFxLinksServer(), serial: true),
        new("FormMelsec3C", null, "三菱 MC 3C · 串口", "D100", 2000, () => new MelsecA3CNet(), () => new MelsecA3CServer(), serial: true),
        new("FormMelsec4C", null, "三菱 MC 4C · 串口", "D100", 2000, () => new MelsecA4CNet(), () => new MelsecA4CServer(), serial: true),
        new("FormSiemensPPI", null, "西门子 PPI · 串口", "V100", 2000, () => new SiemensPPI(), () => new SiemensPPIServer(), serial: true),
        new("FormInovanceSerial", null, "汇川 Modbus RTU · 串口", "MW100", 502, () => new InovanceSerial(), () => new ModbusTcpServer(), serial: true),
        new("FormInovanceLinks", null, "汇川 Computer Link · 串口", "D100", 2000, () => new InovanceComputerLink(), () => new MelsecFxLinksServer(), serial: true),
        new("FormOmronHostLink", null, "欧姆龙 HostLink · 串口", "D100", 2000, () => new OmronHostLink(), () => new OmronHostLinkServer(), serial: true),
        new("FormOmronHostLinkCMode", null, "欧姆龙 HostLink C-Mode · 串口", "D100", 2000, () => new OmronHostLinkCMode(), () => new OmronHostLinkCModeServer(), serial: true),
        new("FormKeyenceNanoSerial", null, "基恩士 Nano · 串口", "DM100", 8051, () => new KeyenceNanoSerial(), () => new KeyenceNanoServer(), serial: true),
        new("FormPanasonicMew", null, "松下 Mewtocol · 串口", "DT100", 2000, () => new PanasonicMewtocol(238), () => new PanasonicMewtocolServer(), serial: true),
        new("FormDigitronCPL", null, "山武 Digitron CPL · 串口", "100", 2000, () => new DigitronCPL(), () => new DigitronCPLServer(), serial: true),
        new("FormRkcTemperatureController", null, "理化 RKC · 串口", "M1", 2000, () => new TemperatureController(), () => new TemperatureControllerServer(), serial: true),
        new("FormFatekPrograme", null, "永宏 FATEK · 串口", "D100", 2000, () => new FatekProgram(), () => new FatekProgramServer(), serial: true),
        new("FormVigorSerial", null, "丰炜 Vigor · 串口", "D100", 5000, () => new VigorSerial(), () => new VigorServer(), serial: true),
        new("FormFujiSPB", null, "富士 SPB · 串口", "D100", 9600, () => new FujiSPB(), () => new FujiSPBServer(), serial: true),
        new("FormXinJEXCSerial", null, "信捷 Modbus RTU · 串口", "D100", 502, () => new XinJESerial(), () => new ModbusTcpServer(), serial: true),
        new("FormWeConModbusRtu", null, "维控 Modbus RTU · 串口", "D100", 502, () => new ModbusRtu(), () => new ModbusTcpServer(), serial: true),
        new("FormMegMeetSerial", null, "麦格米特 Modbus RTU · 串口", "D100", 502, () => new MegMeetSerial(), () => new ModbusTcpServer(), serial: true),
        new("FormInvtModbusRtu", null, "英威腾 Modbus RTU · 串口", "D100", 502, () => new ModbusRtu(), () => new ModbusTcpServer(), serial: true),
        new("FormDeltaDvpSerial", null, "台达 Modbus RTU · 串口", "D100", 502, () => new DeltaSerial(), () => new ModbusTcpServer(), serial: true),
        new("FormDeltaDvpSerialAscii", null, "台达 Modbus ASCII · 串口", "D100", 502, () => new DeltaSerialAscii(), () => new ModbusTcpServer(), serial: true),
        new("FormMelsecRBinary", null, "三菱 iQ-R · MC Binary", "D100", 6000, () => new MelsecMcRNet(), () => new McRServer()),
        new("FormLsisCnetOverTcp", null, "LSIS Cnet · TCP", "MB100", 2000, () => new LSCnetOverTcp(), () => new LsCnetServer()),
        new("FormLsisCpu", null, "LSIS CPU · 本机透传", "D100", 6000, () => new LsCpuBenchClient(), () => new LsCpuBench(), serial: true),
        new("FormLsisCnet", null, "LSIS Cnet · 串口", "M100", 2000, () => new LSCnet(), () => new LsCnetServer(), serial: true),
        new("FormKeyenceKvOld", null, "基恩士 KV · 旧型号", "DM100", 8501, () => new LegacyKvClient(), () => new KeyenceNanoServer()),
        new("FormAllenBrandlyMicroCip", null, "罗克韦尔 Micro CIP", "A1", 44818, () => new AllenBradleyMicroCip(), () => new MicroCipServer()),
        new("FormkossiCip", null, "科伺 CIP", "A1", 44818, () => new OmronCipNet(), () => new OmronCipServer()),
        new("FormTurckReaderNet","FormTurckReaderServer","图尔克 RFID 读写器","100",5500,()=>new BoundedReader(),()=>new TagReaderServer()),
        new("FormDcsNanJingAuto", null, "南京自动化 DCS", "100", 502, () => new NanjingDcsClient(), () => new DcsStatusServer()),
        new("FormDAM3601", null, "DAM3601 温度模块", "0", 502, () => new DamTemperatureClient(), () => new ModbusTcpServer(), serial: true),
        new("FormDTSU6606", null, "德力西 DTSU6606", "100", 502, () => new DTSU6606Serial(), () => new ModbusTcpServer(), serial: true),
        new("FormYuDianAIBus", null, "宇电 AIBUS", "10", 502, () => new YuDianAIBus(), () => new AiBusServer(), serial: true),
        new("FormAllenBrandlySLC", null, "罗克韦尔 SLC", "A9:0", 44818, () => new AllenBradleySLCNet("127.0.0.1"), () => new SlcEthernetServer()),
        new("FormAllenBradleyDF1Serial", null, "罗克韦尔 DF1 · 串口", "N7:0", 44818, () => new AllenBradleyDF1Serial(), () => new Df1PipeServer(), serial: true),
        new("FormOrientalMotorCip", null, "东方马达 MRC01 / MRCU", "input[48]", 44818, () => new MrcBenchClient(), () => new MrcBenchServer()),
        new("FormSiemensMPI", null, "西门子 MPI · 串口", "M100", 2000, () => new SiemensMPI(), () => new MpiBenchServer(), serial: true),
        new("FormSiemensWebApi", null, "西门子 Web API", SiemensApi.Sample, 443, () => new SiemensWebApi(), () => new SiemensApiBench()),
        .. DltMeter.Drivers,
        new("FormAllenBrandlyBrowser", null, "罗克韦尔 CIP Browser", "A1", 44818, () => new AllenBradleyNet(), () => new RockwellLabServer())
    ];

    public static int Find(string form) => Array.FindIndex(All, d => d.Form == form || d.ServerForm == form);
    public static string LibraryVersion => typeof(DeviceTcpNet).Assembly.GetName().Version?.ToString(3) ?? "未知";
}
