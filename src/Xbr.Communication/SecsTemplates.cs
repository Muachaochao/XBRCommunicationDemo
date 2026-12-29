using HslCommunication.Secs.Types;

namespace Xbr.Communication;

// Initial typed examples adapted from the upstream HslCommunicationDemo/PLC/Secs
// FormSecsGem and FormSecsHsmsServer. No WinForms controls are used by this catalog.
public static class SecsTemplates
{
    private static SecsTemplate Create(byte stream, byte function, bool wait, SecsValue? value, string name,
        SecsValue? alternate = null) =>
        new(stream, function, wait, name, value?.ToXElement().ToString() ?? "", alternate?.ToXElement().ToString());

    public static SecsTemplate[] Practice(IEnumerable<SecsTemplate> templates)
    {
        // Keep the original denial and text placeholders in the default catalog.
        // The alternate local device accepts communication and returns numeric SVIDs.
        return templates.Select(item => item.Key switch
        {
            "S1F11" => item with
            {
                Xml = new SecsValue(new object[]
                { new object[] { 1u, "Temperature", "C" }, new object[] { 2u, "Pressure", "kPa" } }).ToXElement().ToString()
            },
            "S1F13" => item with
            {
                Xml = new SecsValue(new object[]
                { new byte[] { 0 }, new object[] { "gemsim", "1.0" } }).ToXElement().ToString()
            },
            "S1F15" or "S1F17" => item with { Xml = new SecsValue(new byte[] { 0 }).ToXElement().ToString() },
            _ => item
        }).ToArray();
    }

    public static SecsTemplate[] Host() =>
    [
        Create(1, 1, true, null, "Are You Online"),
        Create(1, 3, true, new SecsValue( new object[] { (uint)1, (uint)2 } ), "Selected Equipment Status"),
        Create(1, 5, true, new SecsValue( new byte[] { 0x01 } ), "Formatted Status"),
        Create(1, 7, false, new SecsValue( new byte[] { 0x01 } ), "Fixed Form Request"),
        Create(1, 9, true, null, "Material Transfer Status"),
        Create(1, 11, true, new SecsValue( new object[] { (uint)1, (uint)2 } ), "Status Variable Namelist"),
        Create(1, 13, true, new SecsValue( new object[] { new byte[] { 0x01 }, new object[0] } ), "Establish Communications"),
        Create(1, 15, true, null, "Request OFF-LINE"),
        Create(1, 17, true, null, "Request ON-LINE"),
        Create(1, 19, true, new SecsValue( new object[] { "object class name", new object[] { "Job0001", "Job0002" }, new object[] { "attribute1", "attribute2" } } ), "Get Attribute"),
        Create(1, 21, true, new SecsValue( new object[] { "Variable ID1", "Variable ID2" } ), "Data Variable Namelist"),
        Create(1, 23, true, new SecsValue( new object[] { (uint)1, (uint)2 } ), "Collection Event Namelist"),
        Create(2, 1, false, new SecsValue( new byte[] { 0x01, 0x02, 0x03 } ), "Service Program Load Grant"),
        Create(2, 3, false, new SecsValue( new byte[] { 0x01, 0x02, 0x03 } ), "Service Program Send"),
        Create(2, 5, false, new SecsValue( "bin00" ), "Service Program Load"),
        Create(2, 7, false, new SecsValue( "bin00" ), "Service Program Run Send"),
        Create(2, 9, false, new SecsValue( "bin00" ), "Service Program Results"),
        Create(2, 11, false, null, "Service Program Directory"),
        Create(2, 13, true, new SecsValue( new object[] { (uint)1, (uint)2 } ), "Equipment Constant"),
        Create(2, 15, true, new SecsValue( new object[] { new object[] { (uint)1, "1" }, new object[] { (uint)2, "2" } } ), "New Equipment Constant Send"),
        Create(2, 17, true, null, "Date and Time"),
        Create(2, 19, true, new SecsValue( (byte)1 ), "Reset/Initialize Send"),
        Create(2, 21, true, new SecsValue( "pause" ), "Remote Command Send"),
        Create(2, 23, true, new SecsValue( new object[] { "TRID", "000500", (uint)4, (uint)5, new object[] { (uint)1, (uint)2 } } ), "Trace Initialize Send"),
        Create(2, 25, true, new SecsValue( Convert.FromHexString("000103030a0d1b5d18181a04137f80feff") ), "Loopback Diagnostic"),
        Create(2, 27, true, new SecsValue( new object[] { new byte[] { 0x01 }, "banana", new object[] { "ee052793.1" } } ), "Initiate Processing Request"),
        Create(2, 29, true, new SecsValue( new object[] { (uint)220 } ), "Equipment Constant Namelist"),
        Create(2, 31, true, new SecsValue( DateTime.Now.ToString( "yyyyMMddHHmmss" ) ), "Date and Time Set"),
        Create(2, 33, true, new SecsValue( new object[] { (uint)1, new object[] { new object[] { (uint)4, new object[] { "810" } } } } ), "Define Report"),
        Create(2, 35, true, new SecsValue( new object[] { (uint)1, new object[] { new object[] { (uint)4050, new object[] { (uint)1 } } } } ), "Link Event Report"),
        // HSL 13.0.4 uses a Boolean and a list of unsigned event IDs, unlike the 13.0.0 demo.
        Create(2, 37, true, new SecsValue(new object[] { true, new object[] { (ushort)4050 } }), "Enable/Disable Event Report"),
        Create(2, 39, true, new SecsValue( new object[] { (uint)1, (uint)649 } ), "Multi-block Inquire"),
        Create(2, 41, true, new SecsValue( new object[] { "pause", new object[] { new object[] { "ppexecname", "cmos168-zl0EC" } } } ), "Host Command Send"),
        Create(3, 1, true, null, "Material Status"),
        Create(3, 3, true, null, "Time to Completion Data"),
        Create(3, 5, true, new SecsValue( new object[] { new byte[] { 0x01 }, new byte[] { 0x18 } } ), "Material Found Send"),
        Create(3, 7, true, new SecsValue( new object[] { new byte[] { 0x01 }, new byte[] { 0x18 }, "ee052793.1" } ), "Material Lost Send"),
        Create(3, 9, true, new SecsValue( new object[] { "ee052793.1", "1" } ), "Matl ID Equate Send"),
        Create(3, 11, true, new SecsValue( (byte)1 ), "Matl ID Request"),
        Create(3, 13, true, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Matl ID Send"),
        Create(3, 17, true, new SecsValue( new object[] { (uint)1, "ProceedWithCarrier", "CSX 52078", (byte)1, new object[] { new object[] { "Usage", "product" } } } ), "Carrier Action Request"),
        Create(3, 19, true, null, "Cancel All Carrier Out Req"),
        Create(3, 21, true, new SecsValue( new object[] { "buffer1", (byte)1, new object[] { (byte)1 } } ), "Port Group Defn"),
        Create(3, 23, true, new SecsValue( new object[] { "CancelReservationAtPort", "buffer1", new object[] { "ServiceStatus", (byte)1 } } ), "Port Group Action Req"),
        Create(3, 25, true, new SecsValue( new object[] { " ChangeServiceStatus", (byte)1, new object[] { new object[] { "ServiceStatus", (byte)1 } } } ), "Port Action Req"),
        Create(3, 27, true, new SecsValue( new object[] { (byte)0, new object[] { (byte)1 } } ), "Change Access"),
        Create(3, 29, true, new SecsValue( new object[] { "logical ID", "Carrier:CSX 52078", "S01", (uint)649 } ), "Carrier Tag Read Req"),
        Create(3, 31, true, new SecsValue( new object[] { "logical ID", "Carrier:CSX 52078", "S01", (uint)649, "unformatted data" } ), "Carrier Tag Write Data"),
        Create(3, 33, true, null, "Cancel All Pod Out Req"),
        Create(4, 1, true, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Ready to Send Materials"),
        Create(4, 3, false, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Send Material"),
        Create(4, 5, false, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Handshake Complete"),
        Create(4, 9, false, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Stuck in Sender"),
        Create(4, 11, false, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Stuck in Receiver"),
        Create(4, 13, false, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Send Incomplete Timeout"),
        Create(4, 15, false, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Material Received"),
        Create(4, 17, true, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Request to Receive"),
        Create(4, 19, true, new SecsValue( new object[] { (uint)1, new object[] { "TJH_U_M_E1086", new object[] { (uint)3, (uint)1, "c000678", (uint)7, (byte)1, "standard exchange", "AGV0001", (uint)1, (byte)1,(byte)1, (uint)1, "TF:1 0" } } } ), "Transfer Job Create"),
        Create(4, 21, true, new SecsValue( new object[] { new byte[] { 0x60 }, "PAUSE", new object[] { new object[] { "ppexecname", "cmos168-zl0EC3" } } } ), "Transfer Job Command"),
        Create(5, 3, true, new SecsValue( new object[] { new byte[] { 0x00 }, (uint)1000 } ), "Enable/Disable Alarm Send"),
        Create(5, 5, true, new SecsValue( (uint)0 ), "List Alarms Request"),
        Create(5, 7, true, null, "List Enabled Alarm Request"),
        Create(5, 9, true, new SecsValue( new object[] { "YYMMDDHHMMSS", "out of ink", "ALARM", "ink not sensed at nozzle inlet", new object[] { "manually insert new ink cartridge" } } ), "Exception Post Notify"),
        Create(5, 11, true, new SecsValue( new object[] { "YYMMDDHHMMSS", "out of ink", "ALARM", "ink not sensed at nozzle inlet" } ), "Exception Clear Notify"),
        Create(5, 13, true, new SecsValue( new object[] { "out of ink", "manually insert new ink cartridge" } ), "Exception Recover Request"),
        Create(5, 17, true, new SecsValue( "out of ink" ), "Exception Recovery Abort Request"),
        Create(6, 1, true, new SecsValue( new object[] { "1", (uint)10, "YYMMDDHHMMSS", new object[] { (byte)65 } } ), "Trace Data Send"),
        Create(6, 3, true, new SecsValue( new object[] { (uint)1, (uint)4050, new object[] { new object[] { "12", new object[] { new object[] { (uint)10, "54" } } } } } ), "Discrete Variable Data Send"),
        Create(6, 5, true, new SecsValue( new object[] { (uint)1, (uint)649 } ), "Multi-block Data Send Inquire"),
        Create(6, 7, true, new SecsValue( (uint)1 ), "Data Transfer Request"),
        Create(6, 9, true, new SecsValue( new object[] { new byte[] { 0x02 }, (uint)1, (uint)4050, new object[] { new object[] { "12", new object[] { "54" } } } } ), "Formatted Variable Send"),
    ];

    // Upstream constructs these two examples but never attaches its S7 node to the TreeView.
    public static SecsTemplate[] ProgramExamples() =>
    [
        Create(7, 1, true, new SecsValue( new object[] { "banana", (uint)322 } ), "Process Program Load Inquire"),
        Create(7, 3, true, new SecsValue( new object[] { "banana", new byte[] { 0x00 } } ), "Process Program Send\t"),
    ];

    public static SecsTemplate[] Equipment() =>
    [
        Create(1, 1,  true,  new SecsValue( new object[] { "MDLN", "SOFTRev" } ), "Are You Online"),
        Create(1, 3,  true,  new SecsValue( new object[] { (uint)1, (uint)2 } ), "Selected Equipment Status"),
        Create(1, 5,  true,  new SecsValue( new object[] { (uint)1, (uint)2 } ), "Formatted Status"),
        Create(1, 7,  false, new SecsValue( new object[] { new object[] { "AlarmsEnabled", "0" } } ), "Fixed Form Request"),
        Create(1, 9,  true,  new SecsValue( new object[] { new byte[] { 0x01 }, new byte[] { 0x01 } } ), "Material Transfer Status"),
        Create(1, 11, true,  new SecsValue( new object[] { new object[] { "SVID", "SVNAME", "UNITS" } } ), "Status Variable Namelist"),
        Create(1, 13, true, new SecsValue( new object[] { new byte[] { 0x01 }, new object[] { "gemsim", "1.0" } } ), "Establish Communications", new SecsValue( new object[] { "gemsim", "1.0" } )),
        Create(1, 15, true,  new SecsValue( new byte[] { 0x01 } ), "Request OFF-LINE"),
        Create(1, 17, true,  new SecsValue( new byte[] { 0x01 } ), "Request ON-LINE"),
        Create(1, 19, true, new SecsValue( new object[] { new object[] { new object[] { "ATTRDATA1", "ATTRDATA2" } }, new object[] { new object[] { (uint)4, "ERRTEXT" } } } ), "Get Attribute", new SecsValue( new object[] { "A Carrier", new object[] { "Job0001" }, new object[] { "SourceURL" } } )),
        Create(1, 21, true,  new SecsValue( new object[] { new object[]{ "VID", "DVVALNAME", "Units" } } ), "Data Variable Namelist"),
        Create(1, 23, true,  new SecsValue( new object[] { new object[] { (uint)123, "ProcessStateUpdate", new object[] { "810" } } } ), "Collection Event Namelist Request"),
        Create(2, 1,  false, new SecsValue( new byte[] { 0x01, 0x02 } ), "Service Program Load Inquire", new SecsValue( new object[] { "bin007", (uint)322 } )),
        Create(2, 3,  false, new SecsValue( (uint)199 ), "Service Program Send", new SecsValue( new byte[] { 0x01, 0x02, 0x03 } )),
        Create(2, 5,  false, new SecsValue( new byte[] { 0x01, 0x02 } ), "Service Program Load Request", new SecsValue( new byte[] { 0x01, 0x02, 0x03 } )),
        Create(2, 7,  false, new SecsValue( (uint)0 ), "Service Program Run Send", new SecsValue( "bin007" )),
        Create(2, 9,  false, new SecsValue( "shutdown -i5 -g0 -y" ), "Service Program Results Request", new SecsValue( "bin007" )),
        Create(2, 11, false, new SecsValue( "bin007" ), "Service Program Directory Request"),
        Create(2, 13, true,  new SecsValue( new object[] { "1", "2" } ), "Equipment Constant Request"),
        Create(2, 15, true,  new SecsValue( new byte[] { 0x00 } ), "New Equipment Constant Send"),
        Create(2, 17, true,  new SecsValue( "2022121708371902" ), "Date and Time Request"),
        Create(2, 19, true,  new SecsValue( (ushort)0 ), "Reset/Initialize Send"),
        Create(2, 21, true,  new SecsValue( new byte[] { 0x00 } ), "Remote Command Send"),
        Create(2, 23, true,  new SecsValue( new byte[] { 0x00 } ), "Trace Initialize Send"),
        Create(2, 25, true, new SecsValue( new byte[] { 0x00, 0x01, 0x03, 0x03, 0x0a, 0x0d, 0x1b, 0x5d, 0x18, 0x18, 0x18, 0x1a, 0x04, 0x13, 0x7f, 0x80, 0xfe, 0xff } ), "Trace Initialize Send", new SecsValue( new byte[] { 0x00, 0x01, 0x03, 0x03, 0x0a, 0x0d, 0x1b, 0x5d, 0x18, 0x18, 0x18, 0x1a, 0x04, 0x13, 0x7f, 0x80, 0xfe, 0xff } )),
        Create(2, 27, true, new SecsValue( new byte[] { 0x00 } ), "Initiate Processing Request"),
        Create(3, 1, true, new SecsValue( new object[] { new byte[] { 0x00 }, new object[] { new object[] { new byte[] { 0x00 }, new byte[] { 0x18 }, "ee052793.1" } } } ), "Material Status Request"),
        Create(3, 3, true, new SecsValue( new object[] { new byte[] { 0x00 }, new object[] { new object[] { (uint)286, new byte[] { 0x18 }, "ee052793.1" } } } ), "Time to Completion Data"),
        Create(3, 5, true, SecsValue.EmptySecsValue( ), "Time to Completion Data", new SecsValue( new object[] { new byte[] { 0x01 }, new byte[] { 0x018 } } )),
        Create(3,7, true, SecsValue.EmptySecsValue( ), "Material Lost Send", new SecsValue( new object[] { new byte[] { 0x01 }, new byte[] { 0x018 }, "ee052793.1" } )),
        Create(3, 9, true, SecsValue.EmptySecsValue( ), "Matl ID Equate Send", new SecsValue( new object[] { "ee052793.1", "1" } )),
        Create(3, 11, true, SecsValue.EmptySecsValue( ), "Matl ID Request", new SecsValue( (byte)1 )),
        Create(3, 13, true, new SecsValue( new object[] { (byte)1, "ee052793.1" } ), "Matl ID Send"),
        Create(4, 1, true, new SecsValue( new byte[] { 0x00 } ), "Ready to Send Materials", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 3, false, SecsValue.EmptySecsValue( ), "Send Material", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 5, false, SecsValue.EmptySecsValue( ), "Handshake Complete", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 7, false, SecsValue.EmptySecsValue( ), "Not Ready to Send", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 9, false, SecsValue.EmptySecsValue( ), "Stuck in Sender", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 11, false, SecsValue.EmptySecsValue( ), "Stuck in Receiver", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 13, false, SecsValue.EmptySecsValue( ), "Send Incomplete Timeout", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 15, false, SecsValue.EmptySecsValue( ), "Material Received", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(4, 17, true, new SecsValue( new byte[] { 0x00 } ), "Ready to Send Materials", new SecsValue( new object[] { (byte)1, "ee052793.1" } )),
        Create(5, 1, true, SecsValue.EmptySecsValue( ), "Alarm Report Send", new SecsValue( new object[] { new byte[] { 0x00 }, (uint)1000, "sensor timeout at load elevator" } )),
        Create(5, 3, true, new SecsValue( new object[] { (byte)0 } ), "Enable/Disable Alarm Send"),
        Create(5, 5, true, new SecsValue( new object[] { new object[] { (byte)0, (uint)1000, "sensor timeout at load elevator" } } ), "List Alarms Request"),
        Create(5, 7, true, new SecsValue( new object[] { new object[] { (byte)0, (uint)1000, "sensor timeout at load elevator" } } ), "List Enabled Alarm Request"),
        Create(5, 9, true, SecsValue.EmptySecsValue( ), "Exception Post Notify", new SecsValue( new object[] { DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss").Replace("-",""), "out of ink", "ALARM", "ink not sensed at nozzle inlet", new object[] { "manually insert new ink cartridge" } } )),
        Create(5, 11, true, SecsValue.EmptySecsValue( ), "Exception Clear Notify", new SecsValue( new object[] { DateTime.Now.ToString( "yyyy-MM-dd-HH-mm-ss" ).Replace( "-", "" ), "out of ink", "ALARM", "ink not sensed at nozzle inlet" } )),
        Create(6, 1, true, SecsValue.EmptySecsValue( ), "Trace Data Send", new SecsValue( new object[] { "1", (uint)10, DateTime.Now.ToString( "yyyy-MM-dd-HH-mm-ss" ).Replace( "-", "" ), new object[] { (byte)65 } } )),
        Create(6, 3, true, SecsValue.EmptySecsValue( ), "Discrete Variable Data Send", new SecsValue( new object[] { (uint)1, (uint)4050, new object[] { new object[] { "12", new object[] { new object[] { (uint)10, "54" } } } } } )),
        Create(6, 5, true, SecsValue.EmptySecsValue( ), "Multi-block Data Send Inquire", new SecsValue( new object[] { (uint)1, (uint)649 } )),
        Create(6, 7, true, new SecsValue( new object[] { (uint)1, (uint)4050, new object[] { "12", new object[] { new object[] { (uint)10, "54" } } } } ), "Data Transfer Request"),
        Create(6, 9, true, SecsValue.EmptySecsValue( ), "Formatted Variable Send", new SecsValue( new object[] { new byte[] { 0x02 }, (uint)1, (uint)4050, new object[] { new object[] { "12", new object[] { "54" } } } } )),
        Create(6, 11, true, SecsValue.EmptySecsValue( ), "Event Report Send", new SecsValue( new object[] { (uint)1, (uint)4050, new object[] { new object[] { (uint)1, new object[] { "0" } } } } )),
        Create(6, 13, true, SecsValue.EmptySecsValue( ), "Annotated Event Report Send", new SecsValue( new object[] { (uint)1, (uint)4050, new object[] { new object[] { (uint)1, new object[] { new object[] { "810", "0" } } } } } )),
        Create(6, 15, true, new SecsValue( new object[] { (uint)1, (uint)4050, new object[] { new object[] { (uint)1, new object[] { "0" } } } } ), "Event Report Request"),
    ];
}
