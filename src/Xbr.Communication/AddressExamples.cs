using HslCommunicationDemo.DemoControl;
using HslCommunicationDemo.Instrument;
using Plc = HslCommunicationDemo.PLC;

namespace HslCommunicationDemo.DemoControl
{
    // Constructor-compatible adapter for the upstream tables. No WinForms UI or plugin loading.
    public sealed class DeviceAddressExample(string address, string type, bool bit, bool word, string mark,
        bool header = false, bool fill = false, string unit = "", string dataType = "")
    {
        public string Address { get; } = address;
        public string Meaning { get; } = type;
        public bool Bit { get; } = bit;
        public bool Word { get; } = word;
        public string Note { get; } = mark;
        public bool IsHeader { get; } = header;
        public bool FillName { get; } = fill;
        public string Unit { get; } = unit;
        public string DataType { get; } = dataType;
        public string Access => IsHeader ? "分组" : Bit && Word ? "位 / 字" : Bit ? "位" : Word ? "字" : "—";
    }
}

namespace HslCommunicationDemo.PLC.Melsec
{
    // Helper.cs also contains an unrelated SetPlcNumber validator that would show a modal WinForms message.
    internal static class DemoUtils
    {
        public static void ShowMessage(string message) => throw new FormatException(message);
    }
}

namespace Xbr.Communication
{
    public static class AddressExamples
    {
        public static Dictionary<string, DeviceAddressExample[]> For(string form)
        {
            var index = PlcDrivers.Find(form);
            var driver = index >= 0 ? PlcDrivers.All[index] : null;
            var key = driver?.Form ?? form;
            if (key is "FormInovanceTcpNet" or "FormInovanceSerialOverTcp" or "FormInovanceSerial") return Plc.Inovance.Helper.GetInovanceAddress();
            if (key is "FormDeltaDvpTcpNet" or "FormDeltaSerialOverTcp" or "FormDeltaSerialAsciiOverTcp" or "FormDeltaDvpSerial" or "FormDeltaDvpSerialAscii") return Plc.Delta.Helper.GetDeviceAddressExamples();
            if (key is "FormXinJETcpNet" or "FormXinJESerialOverTcp" or "FormXinJEXCSerial") return Plc.XINJE.Helper.GetXinJEAddress();
            DeviceAddressExample[] rows = key switch
            {
                _ when CjtMeterService.Title(key) != null => CJT188Helper.GetCJT188Address(),
                _ when FreedomService.Title(key) != null => [
                    new(FreedomService.ReadRegister, "读取保持寄存器 0", false,true,"Modbus 示例，跳过前 9 字节，ABCD 按 UInt16 解码。", dataType: "ushort"),
                    new(FreedomService.ReadPair,"读取保持寄存器 0、1",false,true,"长度填 2，读取两个 UInt16。",dataType: "ushort"),
                    new("00 01 00 00 00 06 01 03 00 00 00 01","完整应答",false,true,"Hex，保留事务号和功能码。",dataType: "Hex"),
                    new("stx=6;00 00 00 00 00 06 01 03 00 00 00 01","跳过 MBAP 前六个字节",false,true,"Hex，保留站号、功能码、字节数和内容。",dataType: "Hex")
                ],
                _ when driver?.IsDlt698 == true => DLTHelper.GetDlt698Address(),
                _ when driver?.IsDlt1997 == true => DLTHelper.GetDlt6451997Address(),
                _ when driver?.IsDlt == true => DLTHelper.GetDlt645Address(),
                "FormEstunTcp" or "FormModbus" or "FormModbusServer" or "FormModbusUdp" or "FormModbusRtuOverTcp" or "FormModbusAsciiOverTcp" or "FormModbusRtu" or "FormModbusAscii" => HslCommunicationDemo.Modbus.Helper.GetModbusAddressExamples(),
                "FormMegMeetTcpNet" or "FormMegMeetSerialOverTcp" or "FormMegMeetSerial" => Plc.MegMeet.Helper.GetMegMeetAddress(),
                "FormWeConModbus" or "FormWeConModbusRtu" => Plc.WeCon.Helper.GetWeConLx5vAddress(),
                "FormInvtModbus" or "FormInvtModbusRtu" => Plc.Invt.Helper.GetInvtAddress(),
                "FormSiemensPPIOverTcp" or "FormSiemensPPI" => Plc.Siemens.Helper.GetSiemensPPIAddress(),
                "FormSiemensFW" => Plc.Siemens.Helper.GetSiemensFWAddress(),
                "FormSiemensS7Plus" => Plc.Siemens.Helper.GetSiemensS7PlusAddress(),
                _ when driver?.IsS7 == true => Plc.Siemens.Helper.GetSiemensS7Address(),
                "FormMelsecSerialOverTcp" or "FormMelsecSerial" => Plc.Melsec.Helper.GetFxSerialAddress(),
                "FormMelsecLinksOverTcp" or "FormMelsecLinks" or "FormInovanceLinks" => Plc.Melsec.Helper.GetFxLinksAddress(),
                "FormMelsec1EAscii" or "FormMelsec1EBinary" => Plc.Melsec.Helper.GetMc1EAddress(),
                "FormMelsec3COverTcp" or "FormMelsec4COverTcp" or "FormMelsec3C" or "FormMelsec4C" => Plc.Melsec.Helper.GetMcAddress(),
                "FormMelsecBinary" when form == "FormMcServer" => Plc.Melsec.Helper.GetMcServerAddress(),
                "FormMelsecBinary" or "FormMelsecAscii" or "FormMelsecUdp" or "FormMelsecAsciiUdp" => Plc.Melsec.Helper.GetMcAddress(true),
                "FormOmron" or "FormOmronUdp" or "FormOmronHostLinkOverTcp" or "FormOmronHostLink" => Plc.Omron.Helper.GetOmronAddressExamples(),
                "FormOmronHostLinkCModeOverTcp" or "FormOmronHostLinkCMode" => Plc.Omron.Helper.GetFinsCModeAddressExamples(),
                "FormAllenBrandlyPCCC" => Plc.AllenBrandly.Helper.GetPCCCAddressExamples(),
                _ when driver?.IsCip == true => Plc.AllenBrandly.Helper.GetCIPAddressExamples(),
                "FormGeSRTP" => Plc.Ge.Helper.GetDeviceAddressExamples(),
                "FormCimonHmiProtocol" => Plc.Cimon.Helper.GetCimonAddress(),
                "FormKeyenceBinary" or "FormKeyenceAscii" => Plc.Keyence.Helper.GetKeyenceMcAddress(),
                "FormKeyenceNanoSerialOverTcp" or "FormKeyenceNanoSerial" => Plc.Keyence.Helper.GetKeyenceKvAddress(),
                "FormPanasonicBinary" => Plc.Panasonic.Helper.GetMCAddressExamples(),
                "FormPanasonicMewOverTcp" or "FormPanasonicMew" => Plc.Panasonic.Helper.GetMewtocolAddressExamples(),
                "FormFatekProgrameOverTcp" or "FormFatekPrograme" => Plc.Fatek.Helper.GetDeviceAddressExamples(),
                "FormVigorSerialOverTcp" or "FormVigorSerial" => Plc.Vigor.Helper.GetVigorAddress(),
                "FormFujiSPHNet" => Plc.Fuji.Helper.GetSPHAddressExamples(),
                "FormFujiCSTNet" => Plc.Fuji.Helper.GetCSTNAddressExamples(),
                "FormFujiSPBOverTcp" or "FormFujiSPB" => Plc.Fuji.Helper.GetSPBAddressExamples(),
                "FormYokogawaLinkTcp" => Plc.Yokogawa.Helper.GetYokogawaAddress(),
                "FormToyoPuc" => Plc.Toyota.Helper.GetToyotaAddress(),
                "FormYASKAWAMemobusTcpNet" or "FormYASKAWAMemobusUdpNet" => Plc.YASKAWA.Helper.GetMemobusAddress(),
                "FormInovanceEasyNet" => Plc.Inovance.Helper.GetInovanceEasyNetAddress(),
                "FormXinJEInternalTcp" when form == "FormXinJEInternalServer" => Plc.XINJE.Helper.GetXinJEInternalServerAddress(),
                "FormXinJEInternalTcp" => Plc.XINJE.Helper.GetXinJEInternalAddress(),
                "FormBeckhoffAdsNet" => Plc.Beckhoff.Helper.GetDeviceAddressExamples(),
                "FormLsisCnet" or "FormLsisCnetOverTcp" => Plc.Lsis.Helper.GetLsisCnetAddress(),
                "FormMelsecRBinary" => Plc.Melsec.Helper.GetMcAddress(),
                "FormKeyenceKvOld" => Plc.Keyence.Helper.GetKeyenceKvOld(),
                "FormTurckReaderNet" => [
                    new("100","字节地址",false,true,"从载码体第 100 字节开始读写。"),
                    new("100.1","位地址",true,false,"读取第 100 字节的第 1 位。",dataType:"Bool")
                ],
                "FormLsisFEnet" => Plc.Lsis.Helper.GetLsisCnetAddress(false),
                "FormDigitronCPLOverTcp" or "FormDigitronCPL" => CPLHelper.GetCPLAddress(),
                "FormRkcTemperatureControllerOverTcp" or "FormRkcTemperatureController" => RkcHelper.GetRkcAddress(),
                _ => []
            };
            return rows.Length == 0 ? [] : new() { ["常用地址"] = rows };
        }
    }
}
