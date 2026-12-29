using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using HslCommunication;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Pipe;
using HslCommunication.Profinet.Siemens;

internal static partial class PublishedFormRunner
{
    // The installed form has a COM-only Open. Transfer complete records over
    // a loopback pipe, then use its real HSL handle and read/write controls.
    private sealed class MpiRecordBoundary : NetMessageBase, INetMessage
    {
        public int ProtocolHeadBytesLength => 3;
        public int GetContentLengthByHeadBytes()
        {
            if (HeadBytes[0] == 0xdc) return 0;
            if (HeadBytes[0] != 0x68 || HeadBytes[1] != HeadBytes[2]) throw new InvalidDataException("MPI fixture header");
            return HeadBytes[1] == 8 ? 12 : HeadBytes[1] + 3;
        }
    }
    private sealed class MpiFixturePipe(int port) : PipeTcpNet("127.0.0.1", port)
    {
        public override OperateResult<byte[]> ReceiveMessage(INetMessage message, byte[] send, bool progress, Action<long, long> report, Action<byte[]> raw)
            => base.ReceiveMessage(message ?? new MpiRecordBoundary(), send, progress, report, raw);
    }
    private static void SetupMpi(Form form, int port)
    {
        var plc = (SiemensMPI)form.GetType().GetField("siemensMPI", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
        var channel = new MpiFixturePipe(port) { ConnectTimeOut = 3200, ReceiveTimeOut = 3500, IsPersistentConnection = true };
        plc.CommunicationPipe = channel;
        plc.Station = byte.Parse(Child<TextBox>(form, "textBox15").Text);
        if (Child<ComboBox>(form, "comboBox1").SelectedIndex != 2 || !Child<CheckBox>(form, "checkBox1").Checked)
            throw new InvalidDataException("Expected even parity and enabled MPI handshake");
        var result = plc.Open();
        if (!result.IsSuccess) throw new IOException(result.Message);
        result = plc.Handle();
        if (!result.IsSuccess) throw new IOException(result.Message);
        var readWrite = Child<Control>(form, "userControlReadWriteDevice1");
        var type = readWrite.GetType();
        type.GetMethod("SetEnable").Invoke(readWrite, new object[] { true });
        type.GetMethod("SetReadWriteNet").Invoke(readWrite, new object[] { plc, "M100", false, 10 });
        var batch = type.GetProperty("BatchRead").GetValue(readWrite);
        batch.GetType().GetMethod("SetReadWriteNet").Invoke(batch, new object[] { plc, "M100", "" });
        Child<Button>(form, "button1").Enabled = false;
        Child<Button>(form, "button2").Enabled = true;
    }
}
