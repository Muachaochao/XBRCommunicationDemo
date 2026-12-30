using System.Collections.Generic;

internal sealed class DeviceUiStep
{
    public static IEnumerable<(string Threshold, string Level, string Pattern, bool Pause, string Event)> JournalCases()
    {
        yield return ("DEBUG", "DEBUG", "", false, "XBR-LOG-01");
        yield return ("DEBUG", "INFO", "", false, "XBR-LOG-02");
        yield return ("WARN", "INFO", "", false, "XBR-LOG-03");
        yield return ("WARN", "WARN", "", false, "XBR-LOG-04");
        yield return ("WARN", "ERROR", "", false, "XBR-LOG-05");
        yield return ("ERROR", "FATAL", "", false, "XBR-LOG-06");
        yield return ("DEBUG", "DEBUG", @"LOG-0[78]", false, "XBR-LOG-07");
        yield return ("DEBUG", "INFO", @"LOG-0[78]", false, "XBR-LOG-08");
        yield return ("DEBUG", "ERROR", @"LOG-0[78]", false, "XBR-LOG-09");
        yield return ("DEBUG", "INFO", "log-10", false, "XBR-LOG-10");
        yield return ("DEBUG", "WARN", "", true, "XBR-LOG-11");
        yield return ("INFO", "FATAL", "", false, "XBR-LOG-12");
    }

    public string Type { get; }
    public string Button { get; }
    public string Address { get; }
    public int Length { get; }
    public string Value { get; }
    public int Radix { get; }
    public int EncodingIndex { get; }
    public bool Write => Value.Length != 0;
    public string Operation => Type == "FC23" ? Type : (Write ? "Write " : "Read ") + Type;
    public bool Reject => Type == "Bool" && (Value == "On" || Value == "Off");
    public int Requests => Reject ? 0 : Type == "Int16" && !Write ? (Length + 119) / 120 : 1;

    private DeviceUiStep(string type, string button, string address, int length = 1, string value = "", int encodingIndex = 0, int radix = 0)
    {
        Type = type;
        Button = button;
        Address = address;
        Length = length;
        Value = value;
        EncodingIndex = encodingIndex;
        Radix = radix;
    }

    public static IEnumerable<(string Input, int Writes)> TimerCases()
    {
        yield return ("{1:3}", 5);
        yield return ("{-1:-3}", 5);
        yield return ("{-7:-7}", 2);
        yield return ("[1,2,3]", 2);
    }

    public static IEnumerable<DeviceUiStep> ForRadix()
    {
        yield return new DeviceUiStep("Int16", "short", "100", value: "[1,-2,256,32767]");
        foreach (int radix in new[] { 0, 1, 2 })
        {
            yield return new DeviceUiStep("Int16", "short", "101", radix: radix);
            yield return new DeviceUiStep("UInt16", "ushort", "100", 4, radix: radix);
            yield return new DeviceUiStep("Int16", "short", "100", 4, radix: radix);
            yield return new DeviceUiStep("Int32", "int", "100", radix: radix);
            yield return new DeviceUiStep("UInt32", "uint", "100", 2, radix: radix);
            yield return new DeviceUiStep("Int64", "long", "100", radix: radix);
            yield return new DeviceUiStep("UInt64", "ulong", "100", radix: radix);
        }
    }

    // Each format gets a fresh, identically seeded loopback fixture on each side.
    public static IEnumerable<DeviceUiStep> ForFormat(int format)
    {
        yield return new DeviceUiStep("Int32", "int", "100");
        yield return new DeviceUiStep("Int32", "int", "134", value: "305419896");
        yield return new DeviceUiStep("Int32", "int", "134");
        if (format != 2) yield break;
        yield return new DeviceUiStep("Int16", "short", "100");
        yield return new DeviceUiStep("Int16", "short", "100", value: "-123");
        yield return new DeviceUiStep("Int16", "short", "100");
        yield return new DeviceUiStep("Int16", "short", "101", value: "[1,-2,32767]");
        yield return new DeviceUiStep("Int16", "short", "101", 3);
        yield return new DeviceUiStep("UInt16", "ushort", "108", value: "65535");
        yield return new DeviceUiStep("UInt16", "ushort", "108");
        yield return new DeviceUiStep("Bool", "bool", "10", 9);
        yield return new DeviceUiStep("Bool", "bool", "10", value: "True");
        yield return new DeviceUiStep("Bool", "bool", "12", value: "[True,False,True,False,True]");
        yield return new DeviceUiStep("Float", "float", "110", value: "-12.5");
        yield return new DeviceUiStep("Float", "float", "110");
        yield return new DeviceUiStep("Double", "double", "112", value: "0.125");
        yield return new DeviceUiStep("Double", "double", "112");
        yield return new DeviceUiStep("Int16", "short", "150", value: "[1:5]");
        yield return new DeviceUiStep("Int16", "short", "150", 5);
        yield return new DeviceUiStep("Int16", "short", "160", value: "[3:-2]");
        yield return new DeviceUiStep("Int16", "short", "160", 6);
        yield return new DeviceUiStep("Int16", "short", "170", value: "[-7*4]");
        yield return new DeviceUiStep("Int16", "short", "170", 4);
        yield return new DeviceUiStep("Int16", "short", "176", value: "0xFFFE");
        yield return new DeviceUiStep("Int16", "short", "176");
        yield return new DeviceUiStep("Bool", "bool", "21", value: "On");
        yield return new DeviceUiStep("Bool", "bool", "21", value: "Off");
        yield return new DeviceUiStep("Bool", "bool", "21", value: "[On,Off,1,0]");
        yield return new DeviceUiStep("Bool", "bool", "21", value: "1");
        yield return new DeviceUiStep("Bool", "bool", "21", value: "0");
        string[] samples = { "XBR!", "点位", "电压", "联调", "功率", "ABCD", "温度" };
        int[] words = { 2, 2, 2, 3, 4, 2, 2 };
        for (int index = 0; index < samples.Length; index++)
        {
            var address = (500 + 10 * index).ToString();
            yield return new DeviceUiStep("String", "string", address, words[index], samples[index], index);
            yield return new DeviceUiStep("String", "string", address, words[index], encodingIndex: index);
        }
        foreach (int length in new[] { 119, 120, 121, 240 })
            yield return new DeviceUiStep("Int16", "short", "200", length);
        yield return new DeviceUiStep("FC23", "Readwrite", "120", 2, "00 11 00 22");
    }

    // The harness can only open known clients. Every endpoint is a fresh loopback simulator.
    public static readonly IReadOnlyDictionary<string, string> Devices = new Dictionary<string, string>
    {
        ["FormMelsecBinary"] = "D100",
        ["FormSiemensS1200"] = "M100",
        ["FormOmron"] = "D100",
        ["FormDTSU6606"] = "100",
        ["FormYuDianAIBus"] = "10",
        ["FormDcsNanJingAuto"] = "100",
        ["FormMelsecRBinary"] = "D100",
        ["FormKeyenceKvOld"] = "DM100",
        ["FormLsisCnetOverTcp"] = "MB100",
        ["FormTurckReaderNet"] = "100",
        ["FormAllenBrandlyMicroCip"] = "A1",
        ["FormMelsecAscii"] = "D100",
        ["FormMelsec1EBinary"] = "D100",
        ["FormMelsec1EAscii"] = "D100",
        ["FormSiemensS1500"] = "M100",
        ["FormSiemensS300"] = "M100",
        ["FormSiemensS400"] = "M100",
        ["FormSiemensS200"] = "M100",
        ["FormSiemensS200Smart"] = "M100",
        ["FormOmronHostLinkOverTcp"] = "D100",
        ["FormOmronHostLinkCModeOverTcp"] = "D100",
        ["FormGeSRTP"] = "R1",
        ["FormKeyenceNanoSerialOverTcp"] = "DM100",
        ["FormPanasonicMewOverTcp"] = "DT100",
        ["FormFatekProgrameOverTcp"] = "D100",
        ["FormVigorSerialOverTcp"] = "D100",
        ["FormFujiSPHNet"] = "M1.1000",
        ["FormYokogawaLinkTcp"] = "D100",
        ["FormToyoPuc"] = "D100",
        ["FormInovanceEasyNet"] = "W100",
        ["FormXinJEInternalTcp"] = "D100",
        ["FormMelsecSerialOverTcp"] = "D100",
        ["FormMelsecLinksOverTcp"] = "D100",
        ["FormKeyenceBinary"] = "D100",
        ["FormKeyenceAscii"] = "D100",
        ["FormPanasonicBinary"] = "D100",
        ["FormMelsec3COverTcp"] = "D100",
        ["FormMelsec4COverTcp"] = "D100",
        ["FormSiemensPPIOverTcp"] = "V100",
        ["FormLsisFEnet"] = "MB100",
        ["FormFujiSPBOverTcp"] = "D100",
        ["FormFujiCSTNet"] = "BD100",
        ["FormAllenBrandlySLC"] = "A9:0",
        ["FormAllenBradleyDF1Serial"] = "N7:0",
        ["FormAllenBrandlyPCCC"] = "N7:0",
        ["FormAllenBrandly"] = "A1",
        ["FormOmronCip"] = "A1",
        ["FormMelsecCipNet"] = "A1",
        ["FormkossiCip"] = "A1",
        ["FormCimonHmiProtocol"] = "D100",
        ["FormInovanceSerialOverTcp"] = "MW100",
        ["FormXinJESerialOverTcp"] = "D100",
        ["FormDeltaSerialOverTcp"] = "D100",
        ["FormDeltaSerialAsciiOverTcp"] = "D100",
        ["FormMegMeetSerialOverTcp"] = "D100",
        ["FormModbusRtuOverTcp"] = "100",
        ["FormModbusAsciiOverTcp"] = "100",
        ["FormModbusRtu"] = "100",
        ["FormModbusAscii"] = "100",
        ["FormMelsecSerial"] = "D100",
        ["FormMelsecLinks"] = "D100",
        ["FormMelsec3C"] = "D100",
        ["FormMelsec4C"] = "D100",
        ["FormSiemensPPI"] = "V100",
        ["FormSiemensMPI"] = "M100",
        ["FormInovanceSerial"] = "MW100",
        ["FormInovanceLinks"] = "D100",
        ["FormOmronHostLink"] = "D100",
        ["FormOmronHostLinkCMode"] = "D100",
        ["FormKeyenceNanoSerial"] = "DM100",
        ["FormPanasonicMew"] = "DT100",
        ["FormDigitronCPL"] = "100",
        ["FormRkcTemperatureController"] = "M1",
        ["FormFatekPrograme"] = "D100",
        ["FormVigorSerial"] = "D100",
        ["FormFujiSPB"] = "D100",
        ["FormXinJEXCSerial"] = "D100",
        ["FormWeConModbusRtu"] = "D100",
        ["FormMegMeetSerial"] = "D100",
        ["FormInvtModbusRtu"] = "D100",
        ["FormDeltaDvpSerial"] = "D100",
        ["FormDeltaDvpSerialAscii"] = "D100",
        ["FormLsisCnet"] = "M100",
        ["FormLsisCpu"] = "D100",
        ["FormSiemensFW"] = "M100",
        ["FormFanucRobot"] = "D1",
        ["FormYASKAWAMemobusTcpNet"] = "100",
        ["FormBeckhoffAdsNet"] = "M100",
        ["FormDigitronCPLOverTcp"] = "100",
        ["FormRkcTemperatureControllerOverTcp"] = "M1",
        ["FormOmronConnectedCip"] = "A1",
        ["FormAllenBrandlyConnectedCip"] = "A1",
        ["FormInovanceConnectedCip"] = "A1",
        ["FormMelsecUdp"] = "D100",
        ["FormMelsecAsciiUdp"] = "D100",
        ["FormOmronUdp"] = "D100",
        ["FormYASKAWAMemobusUdpNet"] = "100",
    };

    public static IEnumerable<DeviceUiStep> ForPlc(string form)
    {
        var address = Devices[form];
        if (form == "FormLsisCpu")
        {
            foreach (var sample in new[] { "D100", "T100" })
            {
                yield return new DeviceUiStep("Int16", "short", sample);
                yield return new DeviceUiStep("Int16", "short", sample, value: sample == "D100" ? "456" : "789");
                yield return new DeviceUiStep("Int16", "short", sample);
            }
            yield return new DeviceUiStep("Int16", "short", "MB100");
            yield break;
        }
        if (form == "FormRkcTemperatureControllerOverTcp" || form == "FormRkcTemperatureController")
        {
            yield return new DeviceUiStep("Double", "double", address);
            yield return new DeviceUiStep("Double", "double", address, value: "24.5");
            yield return new DeviceUiStep("Double", "double", address);
            yield break;
        }
        yield return new DeviceUiStep("Int16", "short", address);
        yield return new DeviceUiStep("Int16", "short", address, value: "-123");
        yield return new DeviceUiStep("Int16", "short", address);
        if (form == "FormAllenBrandlySLC")
        {
            yield return new DeviceUiStep("Bool", "bool", "B3:0/1", value: "True");
            yield return new DeviceUiStep("Bool", "bool", "B3:0/1");
            yield return new DeviceUiStep("UInt16", "ushort", "B3:0");
        }
        if (form == "FormYuDianAIBus")
        {
            yield return new DeviceUiStep("Int16", "short", address, 4);
            yield break;
        }
        if (form == "FormKeyenceKvOld") yield break; // single word on the original
        yield return new DeviceUiStep("Int16", "short", address, value: "[17,-25,307]");
        yield return new DeviceUiStep("Int16", "short", address, 3);
        if (address == "A1") yield break; // typed short tag
        yield return new DeviceUiStep("Int32", "int", address, value: "305419896");
        yield return new DeviceUiStep("Int32", "int", address);
    }
}
