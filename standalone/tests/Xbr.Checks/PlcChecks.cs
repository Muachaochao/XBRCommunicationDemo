using Xbr.Communication;
using Xbr.Protocols.Modbus;
using Xbr.Protocols.Mitsubishi;
using Xbr.Protocols.Omron;
using Xbr.Protocols.Siemens;
using Xbr.Protocols.Serial;
using Xbr.Simulation;
using System.Text.Json;

internal static partial class Checks
{
    private sealed record Button(string Operation, string Address, string Value, int Length);
    private sealed record PlcCase(string Form, Button[] Actions, string[] Expected, string[] Requests, string[] Responses);
    private static readonly List<object> captures = new();

    private static async Task CheckCaptureAsync(string form, ILocalSimulator simulator, PlcClient client)
    {
        const string host = "127.0.0.1";
        await using var local = simulator;
        await using var plc = client;
        var row = JsonSerializer.Deserialize<PlcCase[]>(File.ReadAllText(Fixture("plc")), Json)!.Single(c => c.Form == form);
        var history = new List<FrameTrace>();
        if (client is TextPlcClient) plc.Frame += history.Add;
        await plc.ConnectAsync();
        if (client is not TextPlcClient) plc.Frame += history.Add;
        var values = new List<string>();
        foreach (var button in row.Actions)
        {
            var verb = button.Operation.Split(' ');
            var type = Enum.Parse<PlcDataType>(verb[1]);
            if (verb[0] == "Read")
                values.Add(await plc.ReadTextAsync(button.Address, type, button.Length));
            else
            {
                await plc.WriteTextAsync(button.Address, type, button.Value);
                values.Add("OK");
            }
        }
        await plc.DisconnectAsync();
        var tx = history.Where(x => x.Direction == FrameDirection.Sent).Select(x => x.Hex).ToArray();
        var rx = history.Where(x => x.Direction == FrameDirection.Received).Select(x => x.Hex).ToArray();
        Check(values.SequenceEqual(row.Expected), form + " values: " + string.Join(" ", values));
        Check(tx.Length == row.Requests.Length && rx.Length == row.Responses.Length, form + " frame count");
        for (int i = 0; i < tx.Length; i++)
        {
            Check(tx[i] == row.Requests[i], $"{form} TX {i}: {tx[i]} vs {row.Requests[i]}");
            Check(rx[i] == row.Responses[i], $"{form} RX {i}: {rx[i]} vs {row.Responses[i]}");
        }
        captures.Add(new { form, host, client.Protocol, values, tx, rx });
    }

    static async Task PlcChecksAsync()
    {
        const string loopback = "127.0.0.1";
        foreach (var (name, format, udp) in new (string, McFormat, bool)[]
        {
            ("FormMelsecBinary", McFormat.Binary3E, false), ("FormMelsecAscii", McFormat.Ascii3E, false),
            ("FormMelsecRBinary", McFormat.BinaryR, false), ("FormMelsecUdp", McFormat.Binary3E, true),
            ("FormMelsecAsciiUdp", McFormat.Ascii3E, true), ("FormMelsec1EBinary", McFormat.Binary1E, false),
            ("FormMelsec1EAscii", McFormat.Ascii1E, false), ("FormKeyenceBinary", McFormat.Binary3E, false),
            ("FormKeyenceAscii", McFormat.Ascii3E, false), ("FormPanasonicBinary", McFormat.Binary3E, false)
        })
        {
            var server = new McSimulator(format, udp);
            await CheckCaptureAsync(name, server, new McClient(loopback, server.Port, new() { Format = format, Udp = udp }));
        }
        foreach (var udp in new[] { false, true })
        {
            var server = new FinsSimulator(udp);
            await CheckCaptureAsync(udp ? "FormOmronUdp" : "FormOmron", server, new FinsClient(loopback, server.Port, new() { Udp = udp }));
        }
        foreach (var cpu in new[] { "S1200","S1500","S300","S400","S200","S200Smart" })
        {
            var server = new S7Simulator();
            await CheckCaptureAsync("FormSiemens" + cpu, server, new S7Client(loopback, server.Port, new() { Slot = cpu is "S300" or "S400" ? (byte)2 : (byte)1 }));
        }
        foreach (var (name, transport) in new (string, ModbusTransport)[]
        {
            ("FormModbusRtuOverTcp",ModbusTransport.Rtu), ("FormModbusAsciiOverTcp",ModbusTransport.Ascii),
            ("FormModbusRtu",ModbusTransport.Rtu), ("FormModbusAscii",ModbusTransport.Ascii)
        })
        {
            var server = ModbusSimulator.Start(transport);
            await CheckCaptureAsync(name, server, Make(transport, server.Port));
        }
        var fetch = new FetchWriteSimulator();
        await CheckCaptureAsync("FormSiemensFW", fetch, new FetchWriteClient(loopback, fetch.Port));
        foreach (var (name, prefix, offset, order) in new (string, string, int, WordOrder)[]
        {
            ("FormDTSU6606", "", 0, WordOrder.ABCD),
            ("FormInovanceSerial", "MW", 0, WordOrder.CDAB),
            ("FormInovanceSerialOverTcp", "MW", 0, WordOrder.CDAB),
            ("FormXinJEXCSerial", "D", 0, WordOrder.ABCD),
            ("FormXinJESerialOverTcp", "D", 0, WordOrder.ABCD),
            ("FormMegMeetSerial", "D", 0, WordOrder.CDAB),
            ("FormMegMeetSerialOverTcp", "D", 0, WordOrder.CDAB),
            ("FormInvtModbusRtu", "D", 0, WordOrder.CDAB),
            ("FormWeConModbusRtu", "D", 4096, WordOrder.CDAB),
            ("FormDeltaDvpSerial", "D", 4096, WordOrder.CDAB),
            ("FormDeltaDvpSerialAscii", "D", 4096, WordOrder.CDAB),
            ("FormDeltaSerialOverTcp", "D", 4096, WordOrder.CDAB),
            ("FormDeltaSerialAsciiOverTcp", "D", 4096, WordOrder.CDAB)
        })
        {
            var ascii = name.Contains("Ascii", StringComparison.Ordinal);
            var server = ModbusSimulator.Start(ascii ? ModbusTransport.Ascii : ModbusTransport.Rtu);
            var options = new ModbusOptions
            {
                Order = order, HoldingRegisterMap = prefix == "" ? null : new RegisterMap(prefix, offset, 256)
            };
            await CheckCaptureAsync(name, server, ascii
                ? new ModbusAsciiClient(loopback, server.Port, options: options)
                : new ModbusRtuClient(loopback, server.Port, options: options));
        }
        foreach (var (name, format, station) in new (string, TextProtocol, byte)[]
        {
            ("FormOmronHostLink", TextProtocol.HostLink, 0),
            ("FormOmronHostLinkCMode", TextProtocol.HostLinkC, 0),
            ("FormKeyenceNanoSerial", TextProtocol.KeyenceKv, 1),
            ("FormPanasonicMew", TextProtocol.Mewtocol, 0xee),
            ("FormFatekPrograme", TextProtocol.Fatek, 1),
            ("FormFujiSPB", TextProtocol.FujiSpb, 0),
            ("FormKeyenceKvOld", TextProtocol.KeyenceKvLegacy, 1)
        })
        {
            foreach (var id in format == TextProtocol.KeyenceKvLegacy ? new[] { name } : new[] { name, name + "OverTcp" })
            {
                var server = new TextPlcSimulator(format, station);
                await CheckCaptureAsync(id, server, new TextPlcClient(format, loopback, server.Port, new() { Station = station }));
            }
        }
        var rows = JsonSerializer.Deserialize<PlcCase[]>(File.ReadAllText(Fixture("plc")), Json)!;
        Check(captures.Count == rows.Length, "Every declared PLC capture executed");
        Console.WriteLine($"PLC captures: {captures.Count} forms, {rows.Sum(x => x.Actions.Length)} actions matched.");
    }

    static async Task PlcEdgeChecksAsync()
    {
        const string local = "127.0.0.1";
        foreach (var format in Enum.GetValues<McFormat>())
        {
            await using var mc = new McSimulator(format);
            await using var plc = new McClient(local, mc.Port, new() { Format = format });
            await plc.ConnectAsync();
            await plc.WriteBitsAsync("M123", new[] { true, true, false, true, false });
            Check((await plc.ReadBitsAsync("M123", 5)).SequenceEqual(new[]{true,true,false,true,false}), "MC packed odd bits");
            await plc.WriteInt16Async("WFF", 8);
            Check(await plc.ReadInt16Async("WFF") == 8, "MC word hex");
            mc.SetData(101, 456);
            Check((await plc.ReadArrayAsync<short>("D100", 520))[1] == 456, "MC block splitting");
            mc.Image.ReadOnly = true;
            await Throws<DeviceReplyException>(() => plc.WriteInt16Async("D100", 3), "MC error");
            Check(plc.IsConnected && await plc.ReadInt16Async("D100") == 0, "MC error does not change data");
            await Throws<ArgumentException>(() => plc.WriteBoolAsync("X1", true), "MC input");
        }
        foreach (var udp in new[] { false, true })
        {
            await using var server = new FinsSimulator(udp);
            await using var client = new FinsClient(local, server.Port, new() { Udp = udp, SourceNode = udp ? (byte)1 : (byte)0 });
            await client.ConnectAsync();
            await client.WriteBitsAsync("D100.15", new[]{true,true,true});
            Check(await client.ReadAsync<ushort>("D100") == 0x8000 && await client.ReadInt16Async("D101") == 3, "FINS bit rollover");
            await client.WriteAsync("CIO0", (ushort)4);
            Check(await client.ReadBoolAsync("C0.2"), "FINS little bit in big word");
            await Throws<FormatException>(() => client.ReadBoolAsync("W1.16"), "FINS invalid bit");
            Check((await client.ReadArrayAsync<short>("D100", 501))[1] == 3, "FINS split");
            server.Image.ReadOnly = true;
            await Throws<DeviceReplyException>(() => client.WriteInt16Async("D100", 1), "FINS write denied");
            Check(client.IsConnected, "FINS still connected");
        }
        await using var s7 = new S7Simulator(maxPdu: 240);
        await using var c = new S7Client(local, s7.Port);
        await c.ConnectAsync();
        Check(c.NegotiatedPdu == 240, "PDU negotiation");
        await c.WriteInt16Async("DB1.DBW0", 1);
        await c.WriteBoolAsync("DB1.DBX0.4", true);
        Check(await c.ReadInt16Async("DB1.0") == 0x1001, "S7 bit and word");
        Check(await c.ReadInt16Async("DB2.0") == 0 && await c.ReadInt16Async("M0") == 0, "S7 bank isolation");
        var count = s7.RequestCount;
        Check((await c.ReadArrayAsync<short>("V0", 250))[0] == 0x1001 && s7.RequestCount == count + 3, "S7 split reads");
        await Throws<ArgumentException>(() => c.WriteBoolAsync("I1.0", true), "S7 inputs");
        await Throws<FormatException>(() => c.ReadBoolAsync("M1.8"), "S7 invalid bit");
        s7.Image.ReadOnly = true;
        await Throws<DeviceReplyException>(() => c.WriteInt16Async("M100", 3), "S7 denied");
        Check(c.IsConnected && await c.ReadInt16Async("M100") == 0, "S7 still connected");
    }
}
