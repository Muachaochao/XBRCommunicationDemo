using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using HslCommunication;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using HslCommunication.Core.Pipe;
using HslCommunication.ModBus;
using HslCommunication.DCS;

namespace Xbr.Communication;

// In HSL 13.0.4 the DCS synchronous transport takes and returns complete frames.
// Bridge register calls to the same framing as the asynchronous WinForms control.
internal sealed class NanjingDcsClient : DcsNanJingAuto
{
    public override OperateResult<byte[]> ReadFromCoreServer(CommunicationPipe pipe, byte[] send,
        bool hasResponseData = true, bool usePackHeader = true)
    {
        var frame = usePackHeader ? PackCommandWithHeader(send) : send;
        var response = base.ReadFromCoreServer(pipe, frame, hasResponseData, false);
        if (!response.IsSuccess || !hasResponseData || !usePackHeader) return response;
        return UnpackResponseContent(frame, response.Content);
    }
}

/// <summary>The first read of word zero on a new socket is the DCS status exchange.</summary>
internal sealed class DcsStatusServer : ModbusTcpServer
{
    private readonly ConditionalWeakTable<CommunicationPipe, object> connected = new();

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        if (request.Length == 12 && request[0] == 0 && request[1] == 0 && request[6] == Station &&
            request.AsSpan(7).SequenceEqual(new byte[] { 3, 0, 0, 0, 1 }) && connected.TryAdd(session.Communication, new()))
            return OperateResult.CreateSuccessResult(new byte[6]);
        return base.ReadFromCoreServer(session, request);
    }
}

/// <summary>Local AIBUS fixture. The Modbus memory pool is used solely for typed local IO and snapshots.</summary>
internal sealed class AiBusServer : ModbusTcpServer
{
    private sealed class Request : NetMessageBase, INetMessage
    {
        public int ProtocolHeadBytesLength => 8;
        public int GetContentLengthByHeadBytes() => 0;
    }

    protected override INetMessage GetNewNetMessage() => new Request();

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        if (request.Length != 8 || request[0] != (Station | 0x80) || request[1] != request[0])
            return new OperateResult<byte[]>("AIBUS 站号或长度无效。");
        if (Sum(request.AsSpan(2, 4)) != BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(6)))
            return new OperateResult<byte[]>("AIBUS 校验和不匹配。");
        var address = request[3].ToString();
        if (request[2] == 0x43)
        {
            if (!EnableWrite) return new OperateResult<byte[]>("模拟器禁止远程写入。");
            var result = Write(address, BinaryPrimitives.ReadInt16LittleEndian(request.AsSpan(4)));
            if (!result.IsSuccess) return new OperateResult<byte[]>(result.Message);
        }
        else if (request[2] != 0x52) return new OperateResult<byte[]>("仅支持 AIBUS 参数读写。");

        // PV, SV, status and the requested parameter. PV and status are local simulation addresses.
        byte[] reply = new byte[10];
        string[] fields = ["1000", "0", "1001", address];
        for (int i = 0; i < fields.Length; i++)
        {
            var value = ReadInt16(fields[i]);
            if (!value.IsSuccess) return new OperateResult<byte[]>(value.Message);
            BinaryPrimitives.WriteInt16LittleEndian(reply.AsSpan(i * 2), value.Content);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(8), Sum(reply.AsSpan(0, 8)));
        return OperateResult.CreateSuccessResult(reply);
    }

    private ushort Sum(ReadOnlySpan<byte> bytes)
    {
        int value = Station;
        for (int i = 0; i < bytes.Length; i += 2) value += BinaryPrimitives.ReadUInt16LittleEndian(bytes[i..]);
        return unchecked((ushort)value);
    }
}
