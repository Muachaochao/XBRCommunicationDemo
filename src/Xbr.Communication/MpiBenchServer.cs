using System.Buffers.Binary;
using System.Net;
using System.Runtime.CompilerServices;
using HslCommunication;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using HslCommunication.Core.Pipe;
using HslCommunication.Profinet.Siemens;

namespace Xbr.Communication;

// The MPI encoder in HSL sends a three-byte DC handshake, 15-byte confirmations,
// and SD2 records. Delimit these explicitly on TCP. Stream reads are not packets.
internal sealed class MpiRecord : NetMessageBase, INetMessage
{
    // HSL 13.0.4 uses a different byte order for BOTH length and DB number on writes.
    internal static int Field(ReadOnlySpan<byte> bytes, bool write) => write ?
        BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
    internal static bool Fits(int count, bool write, bool bits) =>
        count > 0 && !(write && bits) && count <= (bits ? 1760 : write ? 219 : 220);
    internal static byte Sum(ReadOnlySpan<byte> data)
    {
        int sum = 0;
        foreach (byte b in data[4..^3]) sum += b;
        return (byte)sum;
    }
    internal static bool Valid(ReadOnlySpan<byte> frame) =>
        frame.Length >= 15 && frame[0] == 0x68 && frame[3] == 0x68 && frame[1] == frame[2] &&
        frame[1] == (frame.Length == 15 ? 8 : frame.Length - 6) && frame[^2] == 0x16 && frame[^1] == 0xe5 && frame[^3] == Sum(frame);
    public int ProtocolHeadBytesLength => 3;
    public int GetContentLengthByHeadBytes() => HeadBytes[0] switch
    {
        0xDC => 0,
        0x68 when HeadBytes[1] == HeadBytes[2] => HeadBytes[1] == 8 ? 12 : HeadBytes[1] + 3,
        _ => 0
    };
}

internal sealed class MpiPipe(string host, int port, SiemensMPI device, bool handshake) : PipeTcpNet(host, port)
{
    private int challenge = handshake ? 0 : 2;
    private bool waitingForAck;
    private bool writing;
    private bool readingBits;
    private int expected;

    private void Record(string direction, byte[] data, int index, int count) =>
        device.LogNet?.WriteDebug("MPI", direction + ": " + BitConverter.ToString(data, index, count).Replace('-', ' '));
    public override OperateResult Send(byte[] data, int offset, int count)
    {
        var record = data.AsSpan(offset, count);
        if (count >= 38 && record[0] == 0x68 && record[21] is 4 or 5)
        {
            writing = record[21] == 5;
            readingBits = record[26] == 1;
            int units = MpiRecord.Field(record[27..], writing);
            if (!MpiRecord.Fits(units, writing, readingBits) || count != (writing ? 42 + units : 38))
                return new("MPI 单帧最多读 220 字节或 1760 位，最多写 219 字节。");
            expected = writing ? 0 : readingBits ? (units + 7) / 8 : units;
            waitingForAck = true;
        }
        var result = base.Send(data, offset, count);
        if (result.IsSuccess) Record("TX", data, offset, count);
        return result;
    }
    public override OperateResult<byte[]> ReceiveMessage(INetMessage message, byte[] request, bool progress,
        Action<long, long> report, Action<byte[]> raw)
    {
        var result = base.ReceiveMessage(message ?? new MpiRecord(), request, progress, report, raw);
        if (!result.IsSuccess) return result;
        var bytes = result.Content;
        Record("RX", bytes, 0, bytes.Length);
        if (challenge < 2)
        {
            if (bytes.Length != 3 || bytes[0] != 0xdc || bytes[1] != (challenge == 0 ? 2 : 0) || bytes[2] != 2)
                return new("MPI 握手顺序或内容错误。");
            challenge++;
            return result;
        }
        if (!MpiRecord.Valid(bytes) || bytes[4] != 0x80 || bytes[5] != (byte)(0x80 + device.Station))
            return new("MPI 站号、长度、结束符或帧校验错误。");
        if (waitingForAck)
        {
            if (bytes.Length != 15 || bytes[9] != 0xb0) return new("缺少 MPI 确认帧。");
            waitingForAck = false;
            return result;
        }
        if (bytes.Length < 31 || bytes[19] != 0)
            return new("MPI 请求失败，请检查地址范围及写入权限。");
        if (readingBits)
        {
            if (bytes.Length != 31 + expected || bytes[21] != 0xff || bytes[22] != 3)
                return new("MPI 位响应的类型或长度错误。");
        }
        else if (bytes.Length != 32 + expected || bytes[25] != 0xff || bytes[21] != (writing ? 5 : 4) ||
            (!writing && (bytes[26] != 4 || BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(27)) != expected * 8)))
            return new("MPI 字节响应的类型或长度错误。");
        return result;
    }
}

// Only the memory map is shared with S7. MPI has a different handshake and a
// two-stage data exchange. This simulator never acts as a physical bus master.
internal sealed class MpiBenchServer : SiemensS7Server
{
    internal Action<byte[]>? OnChallenge { get; set; }
    internal byte Station { get; set; } = 2;
    internal bool Handshake { get; set; } = true;
    private sealed class State { public int Phase; public byte Pending; }
    private readonly ConditionalWeakTable<PipeSession, State> sessions = new();
    protected override INetMessage GetNewNetMessage() => new MpiRecord();
    protected override OperateResult ThreadPoolLoginAfterClientCheck(PipeSession session, IPEndPoint remote)
    {
        if (!IPAddress.IsLoopback(remote.Address)) return new("仅支持回环连接。");
        var state = sessions.GetOrCreateValue(session);
        state.Phase = Handshake ? 0 : 2;
        if (!Handshake) return OperateResult.CreateSuccessResult();
        byte[] challenge = [0xdc, 2, 2];
        var result = session.Communication.Send(challenge);
        if (result.IsSuccess) OnChallenge?.Invoke(challenge);
        return result;
    }

    private byte[] Envelope(int length, byte control)
    {
        var data = new byte[length];
        data[0] = data[3] = 0x68;
        data[1] = data[2] = length == 15 ? (byte)8 : (byte)(length - 6);
        data[4] = 0x80; data[5] = (byte)(0x80 + Station); data[6] = control; data[7] = 0x16;
        data[8] = 1; data[9] = 0xf1; data[11] = 0x32;
        data[^2] = 0x16; data[^1] = 0xe5;
        return data;
    }
    private byte[] Reply(bool write, bool bits, byte[] payload, bool ok)
    {
        int offset = bits ? 28 : 29;
        var response = Envelope(offset + payload.Length + 3, write ? (byte)0x7c : (byte)0x5c);
        response[12] = 3;
        response[19] = (byte)(ok ? 0 : 1);
        if (bits) { response[21] = (byte)(ok ? 255 : 0); response[22] = 3; }
        else
        {
            response[21] = (byte)(write ? 5 : 4);
            response[22] = 1;
            response[25] = (byte)(ok ? 255 : 0);
            response[26] = 4;
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(27), (ushort)(payload.Length * 8));
        }
        payload.CopyTo(response, offset);
        response[^3] = MpiRecord.Sum(response);
        return response;
    }
    private byte[] ProcessRecord(byte[] request, bool write, bool bits)
    {
        int count = MpiRecord.Field(request.AsSpan(27), write);
        int db = MpiRecord.Field(request.AsSpan(29), write);
        int bit = (request[32] << 16) | (request[33] << 8) | request[34];
        string prefix = request[31] switch { 0x81 => "I", 0x82 => "Q", 0x83 => "M", 0x84 => $"DB{db}.", _ => "" };
        string address = prefix + (bit / 8);
        if (prefix.Length == 0 || !MpiRecord.Fits(count, write, bits) || (!bits && bit % 8 != 0))
            return Reply(write, bits, [], false);
        if (write)
        {
            bool valid = EnableWrite && !bits && request.Length == 42 + count &&
                BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(37)) == count * 8;
            return Reply(true, false, [], valid && Write(address, request[39..^3]).IsSuccess);
        }
        if (bits)
        {
            var values = ReadBool(address + "." + (bit % 8), (ushort)count);
            if (!values.IsSuccess) return Reply(false, true, [], false);
            var packed = new byte[(count + 7) / 8];
            for (int i = 0; i < count; i++) if (values.Content[i]) packed[i / 8] |= (byte)(1 << (i % 8));
            return Reply(false, true, packed, true);
        }
        var data = Read(address, (ushort)count);
        return Reply(false, false, data.IsSuccess ? data.Content : [], data.IsSuccess);
    }
    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        var state = sessions.GetOrCreateValue(session);
        static OperateResult<byte[]> Success(byte[] data) => OperateResult.CreateSuccessResult(data);
        if (state.Phase == 0 && request.AsSpan().SequenceEqual(new byte[] { 0xdc, 0, 0 }))
        {
            state.Phase = 1;
            return Success([0xdc, 0, 2]);
        }
        if (state.Phase == 1 && request.AsSpan().SequenceEqual(new byte[] { 0xdc, 2, 0 }))
        {
            state.Phase = 2;
            return Success([]);
        }
        if (state.Phase != 2 || !MpiRecord.Valid(request) || request[4] != (byte)(0x80 + Station))
            return new("MPI 站号、握手或帧校验错误。");
        if (request.Length == 15)
        {
            if (state.Pending == 0 || state.Pending != request[6] || request[9] != 0xb0) return new("MPI 确认帧类型不正确。");
            state.Pending = 0;
            return Success([]);
        }
        if (state.Pending != 0 || request.Length < 38 || request[21] == 4 && request.Length != 38 || request[21] is not (4 or 5) || request[26] is not (1 or 2))
            return new("MPI 联调仅支持字节读写和位读取。");
        bool write = request[21] == 5;
        byte[] response = ProcessRecord(request, write, request[26] == 1);
        var ack = Envelope(15, 0x5c); ack[9] = 0xb0; ack[10] = 7; ack[11] = 0; ack[^3] = MpiRecord.Sum(ack);
        // HSL does not confirm an unsuccessful operation.
        state.Pending = response[19] != 0 ? (byte)0 : write ? (byte)0x7c : (byte)0x5c;
        // Coalesce the two replies deliberately. The client must read both by length.
        return Success([.. ack, .. response]);
    }
}
