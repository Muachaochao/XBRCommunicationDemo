using System.Globalization;
using System.Xml.Linq;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public static partial class HslDeviceList
{
    // Exchange a deliberate subset, never an original XML subtree. This keeps
    // authentication, scripts and plugin configuration out of workbench.json.
    private sealed class Profile(string form)
    {
        public DeviceNode Page { get; } = DeviceCatalog.Pages.TryGetValue(form, out var page) && page.IsNative ?
            page : throw new NotSupportedException("该设备还没有原生页面。");
        public PlcDriver? Driver { get; } = PlcDrivers.Find(form) is int index and >= 0 ? PlcDrivers.All[index] : null;
        public RobotDefinition? Robot { get; } = RobotDefinition.ForPage(form);
        public string? Map { get; } = DeviceCatalog.ModbusMapping(form);
        public bool Water { get; } = CjtMeterService.Title(form) != null;
        public bool Raw { get; } = FreedomService.Title(form) != null;
        public bool Iec { get; } = form is "FormIEC104" or "FormIEC104Server";
        public bool Http { get; } = WebDeviceServer.Supports(form);
        public bool Secs { get; } = SecsService.Supports(form);
        public bool Open { get; } = OpenProtocolService.Supports(form);
        public bool Field { get; } = form is "FormShineInLight" or "FormEcFanMachine";
        public bool Reader { get; } = ReaderService.Title(form) != null;
        public bool Cnc { get; } = form == "FormCncFanuc";
        public bool Server => Page.IsServer;
        public bool Com => !Server && (Field || Driver?.IsSerial == true || Page.Key is "FormFreedomSerial" or "FormCJT188");
        public bool Udp => Driver?.Udp == true || Page.Key is "FormModbusUdp" or "FormFreedomUdpNet" or "FormYRCHighEthernet" or "FormHyundaiUdp";
        public void Validate()
        {
            if (Page.Key is "FormVibrationSensorClient" or "FormSiemensMPI" or "FormEstunTcp" or "FormHyundaiUdp" or "FormIEC104Server")
                throw new NotSupportedException("该原版窗体未实现 XML 保存。");
            if (Driver == null && Map == null && (Robot == null || Robot.Protocol == RobotProtocol.AbbWeb) && !Water && !Raw && !Iec && !Cnc && !Http && !Secs && !Open && !Field && !Reader && Page.Key != "FormToledoTcpServer")
                throw new NotSupportedException("尚未实现此设备的原版 XML 交换。");
        }

        public int Port => Field ? FieldDeviceService.Port(FieldDeviceService.KindOf(Page.Key)!.Value) : Driver?.Port ?? Robot?.Port ?? (Map != null ? 502 : Iec ? 2404 : Cnc ? 8193 : Http ? 80 : Secs ? 5000 : Open ? 4545 : Reader ? 7000 : 6000);
        public string DefaultAddress(string? map)
        {
            if (Driver is { } plc) return Server ? plc.Address : plc.ReadAddress;
            if (Robot is { } robot) return RobotService.Requests(robot.Protocol)[0].Address;
            if (Water) return "90-1F";
            if (Raw || Cnc) return "";
            return map switch { "Inovance AM" or "Inovance EVO" => "MW100", null or "No Address Mapping" => "100", _ => "D100" };
        }
        public string DefaultType => Water || Driver?.IsDlt == true || Driver?.IsRkc == true ? "Double" :
            Raw ? "Hex" : Robot != null ? "String" : Driver != null ? "Int16" : "UInt16";
    }

    private static ConnectionBookmark ReadItem(XElement row)
    {
        var f = new Fields(row);
        var form = f.Value("Type");
        var profile = new Profile(form);
        profile.Validate();
        if (f.Flag("EnableSSL") || f.Flag("IsSSL") || f.Value("SendBeforeHex").Length > 0)
            throw new NotSupportedException("不支持加密连接或前置报文。");
        var id = f.Value("Guid") is { Length: > 0 } text ? Guid.Parse(text) : Guid.NewGuid();
        if (id == Guid.Empty) throw new InvalidDataException("无效设备 ID。");
        var name = ConnectionBookmark.ValidateName(f.Value("Name", profile.Page.Label));
        bool server = profile.Server;
        string host = server ? "127.0.0.1" : f.Value("IP", "127.0.0.1");
        if (host.Length > 255 || host.Any(char.IsWhiteSpace) || host.IndexOfAny(['/', '\\', '@', '?', '#']) >= 0 || host.Any(char.IsControl))
            throw new InvalidDataException("设备地址无效。");
        var driver = profile.Driver;
        int port = server ? profile.Port : f.Port(profile.Secs ? "BaudRate" : "Port", profile.Port);
        int serverPort = server ? f.Port("Port", profile.Http ? 12345 : profile.Port) : f.Port("XbrServerPort", profile.Http ? 12345 : profile.Map != null ? 1502 : profile.Port);
        var serial = server ? null : ReadChannel(f, form, profile.Com, profile.Udp);
        var defaults = driver?.Defaults() ?? new PlcOptions
        {
            ConnectTimeout = form == "FormFreedomTcpNet" ? 3000 : 5000,
            ReceiveTimeout = 10000,
            DataFormat = profile.Raw ? 3 : 2
        };
        int connect = f.Number("ConnectTimeOut", defaults.ConnectTimeout, 1);
        int receive = profile.Http ? f.Number("Timeout", 100000, 1, 600000) : f.Number("ReceiveTimeOut", profile.Cnc ? f.Number("Timeout", defaults.ReceiveTimeout, 1) : defaults.ReceiveTimeout, 1);
        var common = defaults with { ConnectTimeout = connect, ReceiveTimeout = receive, Serial = serial };
        PlcOptions? plc = null, listener = null;
        ConnectionOptions? modbus = null;
        ModbusServerOptions? modbusServer = null;
        string? mapping = null;
        CjtOptions? cjt = null;
        IecBookmark? iec = null;
        if (profile.Map != null)
        {
            mapping = ModbusMap(f, form, profile.Map);
            if (server) modbusServer = ReadServer(f, serverPort, mapping);
            var options = new XElement("Device", row.Attributes());
            options.SetAttributeValue("AddressMapping", mapping);
            options.SetAttributeValue("Type", "FormModbus");
            options.SetAttributeValue("PipeSetting", "TcpPipe");
            options.SetAttributeValue("Port", port);
            options.SetAttributeValue("IP", host);
            modbus = ConfigurationStore.Load(options) with { CheckMessageId = f.Flag("XbrCheckMessageId", true) };
        }
        else if (driver != null)
        {
            plc = ReadPlc(f, driver, common, server);
            if (server) listener = plc;
        }
        else if (profile.Field) plc=common;
        else if (profile.Water || profile.Raw)
        {
            plc = common with { DataFormat = f.Number("DataFormat", common.DataFormat, 0, 3), StringReverse = f.Flag("StringReverse") };
            if (profile.Water)
            {
                var station = f.Value("Station", CjtMeterSimulator.ExampleStation);
                CjtMeterService.ValidateStation(station);
                cjt = new(station, byte.Parse(f.Value("InstrumentType", "19"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    f.Flag("FeHead", true), f.Flag("StationMatch"));
            }
        }
        else if (profile.Iec)
        {
            var station = f.Number("Station", 1, 0, 255).ToString(CultureInfo.InvariantCulture);
            iec = new(station, f.Number("XbrServerStation", int.Parse(station), 0, 255).ToString(),
                f.Number("XbrPointCount", 100, 1, 65535).ToString(), f.Number("XbrIecKind", 0, 0, 5));
        }

        var table = TableDefinition.Load(row);
        var styles = row.Elements("DataTableItem").Select(x =>
        {
            var item = new Fields(x);
            string color = item.Value("XbrColor", "#4EA1F7");
            if (color.Length > 32) throw new InvalidDataException("颜色无效。");
            return new SeriesStyle(item.Flag("XbrPlot"), color, item.Flag("XbrDashed"));
        }).ToArray();
        TrendSettings? trend = null;
        if (f.Value("XbrStroke").Length > 0)
        {
            double stroke = double.Parse(f.Value("XbrStroke"), CultureInfo.InvariantCulture);
            if (!double.IsFinite(stroke) || stroke is < 1 or > 8) throw new InvalidDataException("曲线宽度无效。");
            trend = new(f.Text("XbrTitle"), f.Flag("XbrSmooth", true), stroke, f.Text("XbrMinutes", "5"));
        }
        BatchSettings? batch = null;
        if (!profile.Raw && row.Attribute("XbrBatchAddress") != null)
        {
            var items = row.Elements("XbrParse").Select(tag =>
            {
                var field = new Fields(tag);
                return new BatchParseDefinition(field.Text("Name"), field.Value("Type", "ushort"), field.Text("Length"), field.Number("ByteIndex", 0));
            }).ToArray();
            if (items.Length > 500) throw new InvalidDataException("解析子表超出限制。");
            batch = new(f.Text("XbrBatchAddress"), f.Value("XbrBatchCount", "10"), f.Value("XbrDisplay", "Hex"),
                f.Text("XbrLineCount"), f.Flag("XbrReverse"), f.Flag("XbrParseEnabled"), items);
        }
        return new(id.ToString("N"), form, name, host, port, modbus, plc,
            f.Text("XbrAddress", profile.DefaultAddress(mapping)), f.Value("XbrType", profile.DefaultType),
            table, styles, serverPort.ToString(), f.Flag("XbrServerTab", server), modbusServer, listener,
            (string?)row.Attribute("XbrRobotUnit"), connect, receive,
            (string?)row.Attribute("XbrWriteAddress"), f.Value("XbrReadEncoding", "ASCII"), f.Value("XbrWriteEncoding", "ASCII"),
            f.Value("XbrLength", driver?.IsDlt698 == true ? "3" : "1"), f.Value("XbrStringLength", "10"), iec, Cjt: cjt, Trend: trend, Batch: batch,
            Open: profile.Open ? ReadOpen(row, server) : null, Secs: profile.Secs ? ReadSecs(row, server) : null,
            Http: profile.Http ? ReadHttp(row, server) : null,
            Field:profile.Field?new FieldBookmark(f.Number("Station",1,0,255),f.Number("XbrServerStation",1,0,255),f.Number("XbrReadChannel",1,0,255)):null);
    }

    internal static XElement WriteItem(ConnectionBookmark entry)
    {
        var profile = new Profile(entry.Form);
        profile.Validate();
        var e = new XElement("Device");
        var set = e.SetAttributeValue;
        set("Name", ConnectionBookmark.ValidateName(entry.Name));
        set("Type", entry.Form);
        set("Guid", Guid.Parse(entry.Id).ToString("N"));
        bool server = profile.Server;
        if (server)
        {
            set("LocalIp", "127.0.0.1"); set("IpV4V6", 0); set("TcpUdpBoth", profile.Udp ? 1 : 0);
            set("Port", int.Parse(entry.ServerPort));
        }
        else
        {
            WriteChannel(e, entry.Plc?.Serial, profile.Udp);
            set("IP", entry.Host); set("Port", entry.Port);
            set("ConnectTimeOut", entry.ConnectionTimeout ?? entry.Plc?.ConnectTimeout);
            set("ReceiveTimeOut", entry.ResponseTimeout ?? entry.Plc?.ReceiveTimeout);
            set("XbrServerPort", entry.ServerPort);
        }
        // The 13.0.4 form requires these two attributes even when blank.
        // Never import or persist Web API credentials.
        if (profile.Driver?.IsSiemensApi == true) { set("UserName", ""); set("Password", ""); }
        if (profile.Map != null) WriteModbus(e, entry, server);
        else if (profile.Driver is { } driver)
            WritePlc(e, driver, (server ? entry.PlcServer : entry.Plc) ?? throw new InvalidDataException(), server);
        else if (profile.Water && entry.Cjt is { } meter)
        {
            set("Station", meter.Station); set("InstrumentType", meter.Instrument.ToString("X2"));
            set("FeHead", meter.Fe); set("StationMatch", meter.Match);
        }
        else if (profile.Field && entry.Field is { } settings)
        {
            if(entry.Form=="FormEcFanMachine")set("Station",settings.Station);
            set("XbrServerStation",settings.ServerStation);
            set("XbrReadChannel",settings.ReadChannel);
        }
        else if (profile.Raw && entry.Plc is { } raw)
        {
            set("DataFormat", raw.DataFormat); set("StringReverse", raw.StringReverse);
        }
        else if (profile.Iec && entry.Iec is { } station)
        {
            set("Station", station.Station); set("XbrServerStation", station.ServerStation);
            set("XbrPointCount", station.PointCount); set("XbrIecKind", station.Kind);
        }
        else if (profile.Http && entry.Http is { } http) WriteHttp(e, entry, http, server);
        else if (profile.Secs && entry.Secs is { } secs) WriteSecs(e, entry, secs, server);
        else if (profile.Open && entry.Open is { } open) WriteOpen(e, open);
        else if (profile.Cnc) set("Timeout", entry.ResponseTimeout ?? 10000);

        set("XbrServerTab", entry.IsServer);
        set("XbrRobotUnit", entry.RobotUnit);
        // Raw protocol frames may include sensitive application payloads.
        if (!profile.Raw)
        {
            set("XbrAddress", entry.Address); set("XbrWriteAddress", entry.SeparateTarget);
            set("XbrType", entry.DataType); set("XbrLength", entry.Length); set("XbrStringLength", entry.StringLength);
            set("XbrReadEncoding", entry.ReadEncoding); set("XbrWriteEncoding", entry.WriteEncoding);
            if (entry.Trend is { } trend)
            {
                set("XbrTitle", trend.Title); set("XbrSmooth", trend.Smooth); set("XbrStroke", trend.Width); set("XbrMinutes", trend.Minutes);
            }
            if (entry.Batch is { } batch)
            {
                set("XbrBatchAddress", batch.Address); set("XbrBatchCount", batch.Count); set("XbrDisplay", batch.Display);
                set("XbrLineCount", batch.LineCount); set("XbrReverse", batch.Reverse); set("XbrParseEnabled", batch.Parse);
                foreach (var field in batch.Layout)
                    e.Add(new XElement("XbrParse", new XAttribute("Name", field.Name), new XAttribute("Type", field.Type),
                        new XAttribute("Length", field.Length), new XAttribute("ByteIndex", field.ByteIndex)));
            }
            e = entry.Table.Save(e);
            foreach (var (tag, style) in e.Elements("DataTableItem").Zip(entry.Series))
            {
                tag.SetAttributeValue("XbrPlot", style.Plot); tag.SetAttributeValue("XbrColor", style.Color);
                tag.SetAttributeValue("XbrDashed", style.Dashed);
            }
        }
        // Refuse to write entries this version cannot itself import.
        _ = ReadItem(e);
        return e;
    }
}
