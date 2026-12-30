using System.Globalization;
using System.Xml.Linq;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public static partial class HslDeviceList
{
    // Preserve the original spellings, including StationCheckMacth on RTU.
    // Missing settings use the same defaults as a new device page.
    private sealed class Fields(XElement e)
    {
        public string Text(string key, string fallback = "") =>
            (string?)e.Attribute(key) ?? fallback;
        public string Value(string key, string fallback = "") =>
            string.IsNullOrWhiteSpace(Text(key)) ? fallback : Text(key).Trim();
        public bool Flag(string key, bool fallback = false) =>
            Value(key) is { Length: > 0 } text ? bool.Parse(text) : fallback;
        public int Number(string key, int fallback, int min = 0, int max = int.MaxValue)
        {
            var value = Value(key);
            int number = value.Length == 0 ? fallback :
                value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ?
                int.Parse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) :
                int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            return number >= min && number <= max ? number : throw new InvalidDataException("数值超出范围。");
        }
        public byte Byte(string key, byte fallback = 0) => (byte)Number(key, fallback, 0, 255);
        public int? Word(string key, int? fallback) => Value(key).Length > 0 ? Number(key, 0, 0, 65535) : fallback;
        public int Port(string key, int fallback) => Number(key, fallback, 1, 65535);
    }

    private static readonly string[] Formats = ["ABCD", "BADC", "CDAB", "DCBA"];
    private static readonly string[] Parities = ["None", "Odd", "Even"];
    private static readonly string[] Transports = ["TCP", "UDP", "TCP+UDP"];

    private static SerialSettings? ReadChannel(Fields f, string form, bool serial, bool udp)
    {
        var pipe = f.Value("PipeSetting", serial ? "SerialPipe" : udp ? "UdpPipe" : "TcpPipe");
        if (pipe == (udp ? "UdpPipe" : "TcpPipe")) return null;
        if (!serial || pipe != "SerialPipe") throw new NotSupportedException("不支持该连接通道。");
        var defaults = SerialSettings.Defaults(form, f.Value("ComPort"));
        var value = defaults with
        {
            BaudRate = f.Number("BaudRate", defaults.BaudRate, 1),
            DataBits = f.Number("DataBit", defaults.DataBits, 5, 8),
            Parity = Parities[f.Number("Parity", Array.IndexOf(Parities, defaults.Parity), 0, 2)],
            StopBits = f.Value("StopBit") switch
            {
                "" => defaults.StopBits,
                "1" => "One",
                "1.5" => "OnePointFive",
                "2" => "Two",
                _ => throw new InvalidDataException("不支持的停止位。")
            },
            Rts = f.Flag("RtsEnable"),
            Dtr = f.Flag("DtrEnable"),
            Delay = f.Number("PipeSleepTime", 0),
            ClearBeforeRead = f.Flag("IsClearCacheBeforeRead")
        };
        value.Validate();
        return value;
    }

    private static void WriteChannel(XElement element, SerialSettings? port, bool udp)
    {
        var set = element.SetAttributeValue;
        set("PipeSetting", port != null ? "SerialPipe" : udp ? "UdpPipe" : "TcpPipe");
        if (port == null) return;
        port.Validate();
        int parity = Array.IndexOf(Parities, port.Parity);
        if (parity < 0) throw new NotSupportedException("原版串口模板不支持该校验方式。");
        set("ComPort", port.Name);
        set("BaudRate", port.BaudRate);
        set("DataBit", port.DataBits);
        set("StopBit", port.StopBits switch { "One" => "1", "OnePointFive" => "1.5", _ => "2" });
        set("Parity", parity);
        set("PipeSleepTime", port.Delay);
        set("RtsEnable", port.Rts);
        set("DtrEnable", port.Dtr);
        set("IsClearCacheBeforeRead", port.ClearBeforeRead);
    }

    private static string ModbusMap(Fields f, string form, string initial)
    {
        var names = ModbusAddressMappings.Names;
        if (form == "FormModbusServer")
            return names[f.Number("AddressMapping", 0, 0, names.Length - 1)];
        var mapped = form switch
        {
            "FormInovanceTcpNet" => f.Value("InovanceSeries") switch
            {
                "H5U" or "Easy" => "Inovance H5U/Easy",
                "AM" => "Inovance AM",
                "EVO" => "Inovance EVO",
                _ => initial
            },
            "FormDeltaDvpTcpNet" => f.Number("PlcType", 0, 0, 1) == 1 ? "Delta AS" : "Delta DVP",
            "FormXinJETcpNet" when f.Value("XinJESeries") is "XD" or "XL" => "XinJE XD/XL",
            _ => initial
        };
        string value = f.Value("AddressMapping", mapped);
        if (!names.Contains(value)) throw new InvalidDataException("无法识别的地址映射。");
        return value;
    }

    private static ModbusServerOptions ReadServer(Fields f, int port, string mapping)
    {
        int secondary = f.Port("XbrSecondaryPort", port == 65535 ? 65534 : port + 1);
        var server = new ModbusServerOptions(port, secondary, f.Byte("Station", 1), f.Number("DataFormat", 2, 0, 3),
            Transports[f.Number("TcpUdpBoth", 0, 0, 2)], mapping, f.Flag("RemoteWrite", true), f.Flag("StringReverse"),
            f.Flag("RtuOverTcp"), f.Flag("StationIsolation"), f.Flag("MaskCode", true), f.Number("IpV4V6", 0, 0, 1) == 1);
        server.Validate();
        return server;
    }

    private static void WriteModbus(XElement e, ConnectionBookmark record, bool server)
    {
        var set = e.SetAttributeValue;
        if (server)
        {
            var s = record.Server ?? throw new InvalidDataException();
            s.Validate();
            set("Station", s.Station); set("DataFormat", s.DataFormat); set("StringReverse", s.StringReverse);
            set("RtuOverTcp", s.RtuOverTcp); set("RemoteWrite", s.RemoteWrite); set("StationIsolation", s.StationIsolation);
            set("MaskCode", s.WriteMaskCode); set("AddressMapping", Array.IndexOf(ModbusAddressMappings.Names, s.AddressMapping));
            set("TcpUdpBoth", Array.IndexOf(Transports, s.Transport)); set("IpV4V6", s.Ipv6 ? 1 : 0);
            set("LocalIp", s.Ipv6 ? "::1" : "127.0.0.1"); set("XbrSecondaryPort", s.SecondaryPort);
            return;
        }
        var o = record.Modbus ?? throw new InvalidDataException();
        o.Validate();
        foreach (var a in ConfigurationStore.Save(o).Attributes())
            if (a.Name.LocalName is not ("Type" or "PipeSetting")) set(a.Name, a.Value);
        set("XbrCheckMessageId", o.CheckMessageId);
        if (record.Form == "FormInovanceTcpNet")
            set("InovanceSeries", o.AddressMapping switch { "Inovance AM" => "AM", "Inovance EVO" => "EVO", "Inovance H5U/Easy" => "H5U", _ => "H3U" });
        if (record.Form == "FormDeltaDvpTcpNet") set("PlcType", o.AddressMapping == "Delta AS" ? 1 : 0);
        if (record.Form == "FormXinJETcpNet") set("XinJESeries", o.AddressMapping == "XinJE XD/XL" ? "XD" : "XC");
    }

    private static PlcOptions ReadPlc(Fields f, PlcDriver driver, PlcOptions defaults, bool server)
    {
        var key = driver.Form;
        var series = key switch
        {
            "FormInovanceSerial" or "FormInovanceSerialOverTcp" => f.Value("InovanceSeries", defaults.Series),
            "FormXinJEXCSerial" or "FormXinJESerialOverTcp" => f.Value("XinJESeries", defaults.Series),
            _ when driver.SeriesNames.Length > 0 => driver.SeriesNames[f.Number("PlcType", 0, 0, driver.SeriesNames.Length - 1)],
            _ => ""
        };
        if (series.Length > 0 && !driver.SeriesNames.Contains(series)) throw new NotSupportedException("不支持的 PLC 系列。");
        var meter = driver.IsDlt ? new DltOptions(f.Value("Station", "1"),
            f.Flag("FeHead", f.Flag("EnableCodeFE", f.Flag("EnableFE"))), f.Flag("XbrCheckIdentifier", true),
            f.Flag("StationMatch"), f.Flag("UseSecurityResquest", true), f.Byte("CA")) : null;
        meter?.Validate();
        bool fxServer = server && driver.ServerForm == "FormFxLinksServer";
        var formatKey = fxServer ? "DataFormat" : server ? "Format" : key == "FormInovanceLinks" ? "OmronFormat" : "MelsecFormat";
        bool link = key is "FormInovanceLinks" or "FormMelsecLinks" or "FormMelsecLinksOverTcp" || fxServer;
        int frame = link ? f.Number(formatKey, defaults.FrameFormat == 4 ? 1 : 0, 0, 1) == 1 ? 4 : 1 :
            f.Number(formatKey, defaults.FrameFormat - 1, 0, key is "FormMelsec4C" or "FormMelsec4COverTcp" ? 4 : 3) + 1;
        var type = (byte)f.Number("ConnectType", 0, 0, 3);
        if (driver.IsS7) { f.Number("Rack", 0, 0, 7); f.Number("Slot", defaults.Slot, 0, 31); }
        var station = key switch
        {
            "FormCimonHmiProtocol" => "FrameNo",
            "FormYokogawaLinkTcp" => "UnitNumber",
            _ => "Station"
        };
        // Some versions saved a checkbox caption in EnableWriteBitToWordRegister.
        bool bitToWord = bool.TryParse(f.Value("EnableWriteBitToWordRegister"), out bool enabled) ? enabled : defaults.BitToWord;
        return defaults with
        {
            Series = series,
            // FormOrientalMotorCip uses 0 when an old XML row has no RunIdleHeader, but 1 on a new form.
            Motor = driver.IsMotor ? MrcSettings.Parse(f.Value("RunIdleHeader", "0"), f.Value("RPITime", "100"), f.Value("ActualTimeout", "2")) : null,
            Meter = meter,
            Station = driver.IsDlt ? defaults.Station : f.Byte(station, defaults.Station),
            DataFormat = fxServer ? defaults.DataFormat : Array.IndexOf(Formats, f.Value("DataFormat").ToUpperInvariant()) is int format and >= 0 ?
                format : f.Number("DataFormat", defaults.DataFormat, 0, 3),
            StringReverse = f.Flag("IsStringReverseByteWord", f.Flag("StringReverse", defaults.StringReverse)),
            AddressStartWithZero = f.Flag("AddressStartWithZero", true),
            CheckCrc = f.Flag("CRC16", true),
            StationCheck = f.Flag("StationCheckMatch", f.Flag("StationCheckMacth", true)),
            FrameFormat = frame,
            WaitTime = key.Contains("Links", StringComparison.Ordinal) ? f.Byte("Timeout") : defaults.WaitTime,
            SumCheck = f.Flag(fxServer ? "Binary" : "SumCheck", f.Flag("Sumcheck", true)),
            UseStation = f.Flag("UseStation"),
            FxNewVersion = f.Flag("NewVersion", f.Flag("IsNewVersion", defaults.FxNewVersion)),
            NetworkNumber = f.Byte("NetworkNumber"),
            NetworkStation = f.Byte("NetworkStationNumber"),
            TargetIO = (ushort)f.Number("TargetIOStation", defaults.TargetIO, 0, 65535),
            BitToWord = bitToWord,
            Rack = f.Byte("Rack"),
            Slot = f.Byte("Slot", defaults.Slot),
            ConnectionType = type == 0 ? null : type,
            LocalTsap = driver.IsS7Plus && f.Value("LocalTSAP") is { Length: > 0 } local
                ? ushort.Parse(local.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? local[2..] : local, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : f.Word("LocalTSAP", defaults.LocalTsap),
            DestinationTsap = f.Word("XbrDestinationTSAP", defaults.DestinationTsap),
            Pdu = f.Number("Pdu", -1, -1, 65535),
            Unit = f.Byte("UnitNumber"),
            Source = f.Byte(key == "FormAllenBradleyDF1Serial" ? "Sender" : "NetNumber", defaults.Source),
            Destination = key == "FormAllenBradleyDF1Serial" ? f.Byte("Target", 2) : f.Value("DA1").Length == 0 ? null : f.Byte("DA1"),
            GatewayCount = f.Byte("GCT", defaults.GatewayCount),
            ServiceId = f.Byte("SID"),
            CvSeries = f.Number("OmronType", 0, 0, 1) == 1,
            ReceiveUntilEmpty = f.Flag("ReceiveUntilEmpty"),
            CopySid = f.Flag("CopySID", true),
            CreateTagWithWrite = f.Flag("CreateTagWithWrite", true),
            CipRoute = driver.HasCipBrowser ? f.Value("XbrCipRoute") : "",
            ContextCheck = f.Flag("Context"),
            ContextAutoIncrement = f.Flag("XbrContextAutoIncrement"),
            RemoteWrite = f.Flag("RemoteWrite", true),
            ReaderBlockSize = f.Number("BytesOfBlock", defaults.ReaderBlockSize, 1, 65535),
            LoopbackOnly = true
        };
    }

    private static void WritePlc(XElement e, PlcDriver driver, PlcOptions p, bool server)
    {
        var set = e.SetAttributeValue;
        var key = server ? driver.ServerForm : driver.Form;
        set("DataFormat", p.DataFormat);
        set("StringReverse", p.StringReverse);
        set("Station", p.Station);
        if (p.Meter is { } meter)
        {
            meter.Validate();
            set("Station", meter.Station);
            set(server ? "EnableFE" : driver.IsDlt698 ? driver.IsSerial ? "EnableFE" : "EnableCodeFE" : "FeHead", meter.WakeUp);
            set("StationMatch", meter.MatchStation); set("XbrCheckIdentifier", meter.CheckIdentifier);
            if (driver.IsDlt698) { set("CA", meter.ClientAddress); set("UseSecurityResquest", meter.SecurityRequest); }
            return;
        }
        if (key is "FormLSisServer" or "FormLsisFEnet")
        {
            set("CpuType", "XGK"); set("CompanyID", "LSIS-XGT"); set("Slot", p.Slot); set("BaseNo", 0);
        }
        if (key is "FormCimonHmiProtocol" or "FormCimonServer") set("FrameNo", p.Station);
        if (key is "FormMcA3CServer" or "FormMcA4CServer") { set("Format", p.FrameFormat - 1); set("SumCheck", p.SumCheck); }
        if (server)
        {
            set("RemoteWrite", p.RemoteWrite);
            if (driver.IsCip) set("CreateTagWithWrite", p.CreateTagWithWrite);
            if (driver.IsFins) set("CopySID", p.CopySid);
            if (key == "FormFxLinksServer") { set("Binary", p.SumCheck); set("DataFormat", p.FrameFormat == 4 ? 1 : 0); }
            if (key is "FormMcServer" or "FormMcA1EServer") set("Binary", true);
            if (key is "FormOmronServer" or "FormXinJEInternalServer") set("DataFormat", Formats[p.DataFormat]);
            if (key == "FormFxSerialServer") set("IsNewVersion", p.FxNewVersion);
            if (key == "FormTurckReaderServer") set("BytesOfBlock", p.ReaderBlockSize);
            return;
        }
        if (driver.IsMotor && p.Motor is { } motor)
        {
            set("RunIdleHeader", motor.RunIdleHeader);
            set("RPITime", motor.RPITime);
            set("ActualTimeout", motor.ActualTimeout);
        }
        if (driver.Form == "FormAllenBradleyDF1Serial") { set("Target", p.Destination ?? 2); set("Sender", p.Source); }
        if (driver.Form == "FormDcsNanJingAuto") set("AddressStartWithZero", p.AddressStartWithZero);
        if (driver.IsRtu)
        {
            set("AddressStartWithZero", p.AddressStartWithZero); set("CRC16", p.CheckCrc);
            set(key is "FormModbusRtu" or "FormWeConModbusRtu" or "FormInvtModbusRtu" ? "StationCheckMacth" : "StationCheckMatch", p.StationCheck);
            if (p.Series.Length > 0)
            {
                if (driver.Form.StartsWith("FormInovance", StringComparison.Ordinal)) set("InovanceSeries", p.Series);
                else if (driver.Form.StartsWith("FormXinJE", StringComparison.Ordinal)) set("XinJESeries", p.Series);
                else set("PlcType", Array.IndexOf(driver.SeriesNames, p.Series));
            }
        }
        if (driver.IsS7Plus)
        {
            set("Rack", p.Rack); set("Slot", p.Slot); set("LocalTSAP", p.LocalTsap?.ToString("X4") ?? "");
        }
        else if (driver.IsS7)
        {
            set("Rack", p.Rack); set("Slot", p.Slot); set("ConnectType", p.ConnectionType?.ToString() ?? "");
            set("LocalTSAP", p.LocalTsap?.ToString() ?? ""); set("XbrDestinationTSAP", p.DestinationTsap); set("Pdu", p.Pdu);
        }
        if (driver.IsMc)
        {
            set("IsStringReverseByteWord", p.StringReverse); set("EnableWriteBitToWordRegister", p.BitToWord);
            set("NetworkNumber", p.NetworkNumber); set("NetworkStationNumber", p.NetworkStation); set("TargetIOStation", $"0x{p.TargetIO:X4}");
        }
        if (driver.IsFins)
        {
            set("UnitNumber", p.Unit); set("IsStringReverseByteWord", p.StringReverse); set("OmronType", p.CvSeries ? 1 : 0);
            set("ReceiveUntilEmpty", p.ReceiveUntilEmpty); set("NetNumber", p.Source); set("DA1", p.Destination?.ToString() ?? "");
            set("GCT", p.GatewayCount); set("SID", p.ServiceId);
        }
        if (driver.HasCipBrowser && p.CipRoute.Length > 0) set("XbrCipRoute", p.CipRoute);
        if (driver.IsCip) { set("Slot", p.Slot); set("Context", p.ContextCheck); set("XbrContextAutoIncrement", p.ContextAutoIncrement); }
        if (key is "FormOmronHostLink" or "FormOmronHostLinkOverTcp")
        { set("UnitNumber", p.Unit); set("PCUnitNumber", 0); set("DeviceId", p.ServiceId); }
        if (key == "FormYokogawaLinkTcp") set("UnitNumber", p.Station);
        if (key == "FormBeckhoffAdsNet") { set("Target", ""); set("Sender", ""); set("TagCache", false); }
        if (key is "FormYASKAWAMemobusTcpNet" or "FormYASKAWAMemobusUdpNet") { set("cpu_from", 1); set("cpu_to", 2); }
        if (key is "FormKeyenceNanoSerial" or "FormKeyenceNanoSerialOverTcp") set("UseStation", p.UseStation);
        if (key is "FormMelsecSerial" or "FormMelsecSerialOverTcp") set("NewVersion", p.FxNewVersion);
        if (key is "FormMelsecLinks" or "FormMelsecLinksOverTcp" or "FormInovanceLinks")
        {
            set("Timeout", p.WaitTime); set("SumCheck", p.SumCheck);
            set(key == "FormInovanceLinks" ? "OmronFormat" : "MelsecFormat", p.FrameFormat == 4 ? 1 : 0);
        }
        if (key is "FormMelsec3C" or "FormMelsec4C" or "FormMelsec3COverTcp" or "FormMelsec4COverTcp")
        {
            set("MelsecFormat", p.FrameFormat - 1); set("Sumcheck", p.SumCheck);
            set("EnableWriteBitToWordRegister", p.BitToWord);
        }
    }
}
