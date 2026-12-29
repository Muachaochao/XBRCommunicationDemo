using HslCommunication;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using HslCommunication.Core.Pipe;
using HslCommunication.Profinet.Melsec;
using HslCommunication.Profinet.LSIS;
using HslCommunication.Profinet.AllenBradley;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Xbr.Communication;

// MC R uses 32-bit addresses and 16-bit device codes. Map the types that fit
// the stock 3E simulator without truncating addresses or device identifiers.
internal sealed class McRServer : MelsecMcServer
{
    public McRServer() : base(true) { }

    protected override byte[] ReadFromMcCore(byte[] command)
    {
        if (command.Length < 12 || command[0] != 1 || command[1] is not (4 or 20) ||
            command[2] is not (2 or 3) || command[3] != 0 || command[7] != 0 || command[9] != 0)
            return PackCommand(0xc059, []);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(command.AsSpan(10));
        int bytes = command[1] == 4 ? 0 : command[2] == 2 ? count * 2 : (count + 1) / 2;
        if (BinaryPrimitives.ReadUInt32LittleEndian(command.AsSpan(4)) >= 65536)
            return PackCommand(0xc051, []);
        if (command.Length != 12 + bytes || count == 0) return PackCommand(0xc061, []);
        byte subcommand = (byte)(command[2] - 2);
        return base.ReadFromMcCore([1, command[1], subcommand, 0, .. command.AsSpan(4, 3), command[8], .. command.AsSpan(10)]);
    }
}

// The LSIS simulator speaks FEnet on its default TCP listener. Keep its own
// memory and Cnet command handler, delimiting the serial frames on a TCP pipe.
internal sealed class LsCnetServer : LSisServer
{
    public byte Station { get; set; } = 1;
    protected override INetMessage GetNewNetMessage() => new CnetMessage();
    private sealed class CnetMessage : NetMessageBase, INetMessage
    {
        public int ProtocolHeadBytesLength => -1;
        public int GetContentLengthByHeadBytes() => 0;
        public override bool CheckReceiveDataComplete(byte[] send, MemoryStream stream)
        {
            return stream.Length >= 9 && stream.ToArray()[^3] == 4;
        }
    }

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] receive)
    {
        if (receive.Length < 9 || receive[0] != 5 || receive[^3] != 4 ||
           !byte.TryParse(Encoding.ASCII.GetString(receive, 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte station) ||
           Station != station || !receive.AsSpan(^2).SequenceEqual(Check(receive)))
            return new("Cnet 站号或校验码不符。");
        if (!EnableWrite && receive[3] is (byte)'w' or (byte)'W') return new("模拟设备已禁用远程写入。");
        using var pipe = new PipeSerialPort();
        var reply = base.ReadFromCoreServer(new PipeSession { Communication = pipe }, receive);
        if (reply.IsSuccess && reply.Content is { Length: >= 8 } frame)
        {
            receive.AsSpan(1, 2).CopyTo(frame.AsSpan(1));
            Check(frame).CopyTo(frame.AsSpan(^2));
        }
        return reply;
    }

    private static byte[] Check(byte[] frame)
    {
        int sum = 0;
        foreach (byte value in frame.AsSpan(0, frame.Length - 2)) sum += value;
        return Encoding.ASCII.GetBytes((sum & 0xff).ToString("X2"));
    }
}

// Micro uses direct CIP services in the unconnected data item.
internal sealed class MicroCipServer : AllenBradleyServer
{
    protected override byte[] ReadFromCipCore(PipeSession session, byte[] message)
    {
        if (message.Length < 42 || message[0] != 0x6f || message[36] != 0xb2 ||
            BinaryPrimitives.ReadUInt16LittleEndian(message.AsSpan(38)) != message.Length - 40 || message[40] is not (0x4c or 0x4d or 0x52 or 0x4e))
            return base.ReadFromCipCore(session, message);
        var service = message[40..];
        var data = service[0] switch
        {
            0x4d => WriteByMessage(service),
            0x4e => ReadWriteByMessage(service),
            _ => ReadByCommand(session, service)
        };
        var item = AllenBradleyHelper.PackCommandSingleService(data, 0xb2, false, 0);
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(4));
        return AllenBradleyHelper.PackRequestHeader(0x6f, id, AllenBradleyHelper.PackCommandSpecificData(new byte[4], item));
    }
}
