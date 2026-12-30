using System.Globalization;
using Xbr.Protocols.Mitsubishi;
using Xbr.Protocols.Modbus;
using Xbr.Protocols.Omron;
using Xbr.Protocols.Serial;
using Xbr.Protocols.Siemens;
using Xbr.Simulation;

namespace Xbr.Communication;

/// <summary>Built-in XBR drivers. Each call to Create or StartLab owns a separate connection or server.</summary>
public static partial class XbrDrivers
{
    public static DriverRegistry Default { get; } = new(BuiltIns());
    public static IReadOnlyList<PlcDriver> All => Default.All;
    public static PlcDriver Get(string id) => Default.Get(id);

    private static IEnumerable<string> Examples(string prefix, int step = 1, int first = 100) =>
        Enumerable.Range(0, 4).Select(i => prefix + (first + i * step).ToString(CultureInfo.InvariantCulture));

    private static IEnumerable<PlcDriver> BuiltIns()
    {
        yield return Modbus(ModbusTransport.Tcp, "modbus-tcp", "Modbus TCP");
        yield return Modbus(ModbusTransport.Udp, "modbus-udp", "Modbus UDP");
        yield return Modbus(ModbusTransport.Rtu, "modbus-rtu", "Modbus RTU");
        yield return Modbus(ModbusTransport.Ascii, "modbus-ascii", "Modbus ASCII");
        yield return new("s7", "S7 · ISO on TCP", "Siemens", DriverTransport.Tcp, DriverAddressing.RackSlot,
            new() { Port = 102, Order = WordOrder.ABCD }, Examples("M", 2), "M20.0",
            c => new S7Client(c.Host, c.Port, new() { Rack = c.Rack, Slot = c.Slot, Timeout = c.Timeout, Order = c.Order }),
            port =>
            {
                var s = new S7Simulator(port);
                return new(s, (i, v) => s.SetMarkers(100 + 2 * i, v), flag => s.Image.ReadOnly = flag);
            });
        yield return new("s5-fw", "S5 · Fetch/Write", "Siemens", DriverTransport.Tcp, DriverAddressing.None,
            new() { Port = 2000, Order = WordOrder.ABCD }, Examples("M", 2), null,
            c => new FetchWriteClient(c.Host, c.Port, c.Timeout, c.Order),
            port =>
            {
                var s = new FetchWriteSimulator(port);
                return new(s, (i, v) => s.SetMarkers(100 + 2 * i, v), flag => s.Image.ReadOnly = flag);
            });
        yield return Mc("mc-3e", "MC 3E · Binary", McFormat.Binary3E);
        yield return Mc("mc-3e-ascii", "MC 3E · ASCII", McFormat.Ascii3E);
        yield return Mc("mc-3e-udp", "MC 3E · Binary UDP", McFormat.Binary3E, true);
        yield return Mc("mc-3e-ascii-udp", "MC 3E · ASCII UDP", McFormat.Ascii3E, true);
        yield return Mc("mc-r", "MC iQ-R · Binary", McFormat.BinaryR);
        yield return Mc("mc-1e", "MC 1E · Binary", McFormat.Binary1E);
        yield return Mc("mc-1e-ascii", "MC 1E · ASCII", McFormat.Ascii1E);
        yield return Fins(false);
        yield return Fins(true);
        yield return Serial("host-link", "Host Link · FINS", "Omron", TextProtocol.HostLink, "D", 0);
        yield return Serial("host-link-c", "Host Link · C-mode", "Omron", TextProtocol.HostLinkC, "D", 0);
        yield return Serial("keyence-kv", "KV · Computer Link", "Keyence", TextProtocol.KeyenceKv, "DM", 1);
        yield return Serial("keyence-kv-legacy", "KV · Single word", "Keyence", TextProtocol.KeyenceKvLegacy, "DM", 1);
        yield return Serial("mewtocol", "MEWTOCOL", "Panasonic", TextProtocol.Mewtocol, "DT", 1);
        yield return Serial("fatek", "FATEK · FBs", "Fatek", TextProtocol.Fatek, "D", 1);
        yield return Serial("fuji-spb", "Fuji SPB", "Fuji", TextProtocol.FujiSpb, "D", 0);
        yield return Modbus(ModbusTransport.Rtu, "inovance-rtu", "Inovance · MW", "MW");
        yield return Modbus(ModbusTransport.Rtu, "xinje-rtu", "Xinje XC · D", "D", order: WordOrder.ABCD);
        yield return Modbus(ModbusTransport.Rtu, "d-rtu", "INVT / Megmeet · D", "D");
        yield return Modbus(ModbusTransport.Rtu, "dvp-rtu", "Delta / Wecon · D", "D", 4096);
        yield return Modbus(ModbusTransport.Ascii, "dvp-ascii", "Delta DVP · ASCII", "D", 4096);
    }

    private static PlcDriver Modbus(ModbusTransport format, string id, string name, string prefix = "",
        int offset = 0, WordOrder order = WordOrder.CDAB)
    {
        var transport = format switch
        {
            ModbusTransport.Tcp => DriverTransport.Tcp, ModbusTransport.Udp => DriverTransport.Udp,
            _ => DriverTransport.SerialGateway
        };
        ModbusOptions Options(DeviceSettings c) => new()
        {
            ConnectTimeout = c.Timeout, RequestTimeout = c.Timeout, Order = c.Order, OneBasedAddresses = c.OneBased,
            ForceMultipleRegisterWrite = c.MultipleWrite,
            HoldingRegisterMap = prefix == "" ? null : new RegisterMap(prefix, offset, 256)
        };
        return new(id, name, prefix == "" ? "Modbus" : "Modbus PLC", transport, DriverAddressing.Station,
            new() { Port = transport == DriverTransport.SerialGateway ? 5020 : 502, Order = order },
            Examples(prefix), prefix == "" ? "C:20" : null, c =>
            {
                var options = Options(c);
                return format switch
                {
                    ModbusTransport.Tcp => new ModbusTcpClient(c.Host, c.Port, c.Station, options),
                    ModbusTransport.Udp => new ModbusUdpClient(c.Host, c.Port, c.Station, options),
                    ModbusTransport.Rtu => new ModbusRtuClient(c.Host, c.Port, c.Station, options),
                    _ => new ModbusAsciiClient(c.Host, c.Port, c.Station, options)
                };
            },
            port =>
            {
                var s = ModbusSimulator.Start(format, port);
                return new(s, (i, v) => s.Image.SetHolding(100 + offset + i, Array.ConvertAll(v, x => unchecked((ushort)x))),
                    flag => s.Image.ReadOnly = flag);
            }, transport != DriverTransport.SerialGateway ? null : (c, factory) => format == ModbusTransport.Rtu
                ? new ModbusRtuClient(factory, c.Station, Options(c))
                : new ModbusAsciiClient(factory, c.Station, Options(c)));
    }

    private static PlcDriver Mc(string id, string name, McFormat format, bool udp = false) =>
        new(id, name, "Mitsubishi", udp ? DriverTransport.Udp : DriverTransport.Tcp,
            McWire.Early(format) ? DriverAddressing.None : DriverAddressing.Station,
            new() { Port = 6000, Station = 0, Order = WordOrder.DCBA }, Examples("D"), "M20",
            c => new McClient(c.Host, c.Port, new() { Format = format, Udp = udp, Station = c.Station, Timeout = c.Timeout, Order = c.Order }),
            port =>
            {
                var s = new McSimulator(format, udp, port);
                return new(s, (i, v) => s.SetData(100 + i, v), flag => s.Image.ReadOnly = flag);
            });

    private static PlcDriver Fins(bool udp) =>
        new(udp ? "fins-udp" : "fins-tcp", udp ? "FINS UDP" : "FINS TCP", "Omron",
            udp ? DriverTransport.Udp : DriverTransport.Tcp, DriverAddressing.Nodes,
            new() { Port = 9600, Order = WordOrder.CDAB, Station = udp ? (byte)2 : (byte)0 }, Examples("D"), "D20.0",
            c => new FinsClient(c.Host, c.Port, new()
            { Udp = udp, DestinationNode = c.Station, SourceNode = c.SourceNode, Timeout = c.Timeout, Order = c.Order }),
            port =>
            {
                var s = new FinsSimulator(udp, port);
                return new(s, (i, v) => s.SetData(100 + i, v), flag => s.Image.ReadOnly = flag);
            });

    private static PlcDriver Serial(string id, string name, string family, TextProtocol format, string prefix, byte station) =>
        new(id, name, family, DriverTransport.SerialGateway, TextWire.Kv(format) ? DriverAddressing.None : DriverAddressing.Station,
            new() { Port = 5020, Station = station, Order = TextPlcClient.DefaultOrder(format) },
            Examples(prefix), format == TextProtocol.HostLink ? "D20.0" : null,
            c => new TextPlcClient(format, c.Host, c.Port, new() { Station = c.Station, Timeout = c.Timeout, Order = c.Order }),
            port =>
            {
                var s = new TextPlcSimulator(format, station, port);
                return new(s, (i, v) => s.SetData(100 + i, v), flag => s.Image.ReadOnly = flag);
            }, (c, factory) => new TextPlcClient(format, factory,
                new() { Station = c.Station, Timeout = c.Timeout, Order = c.Order }));
}
