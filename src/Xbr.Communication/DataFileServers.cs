using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Address;
using HslCommunication.Core.Device;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using HslCommunication.Profinet.AllenBradley;

namespace Xbr.Communication;

/// <summary>Loopback PCCC file storage shared by the SLC Ethernet and DF1 adapters.</summary>
internal abstract class DataFileServer : DeviceServer
{
    protected readonly record struct FileKey(byte Kind, ushort Number);
    private readonly object sync = new();
    private Dictionary<FileKey, byte[]> files = new();
    private const int MaxFiles = 128;
    private const int MaxLength = 4 * 65536;

    protected DataFileServer()
    {
        WordLength = 2;
        ByteTransform = new RegularByteTransform();
    }

    private static int Offset(FileKey key, int element) => element * (key.Kind is 0x8A or 0x91 ? 4 : 2);

    protected byte[] Fetch(FileKey key, int element, int count)
    {
        int index = Offset(key, element);
        if (index < 0 || count < 0 || index + count > MaxLength) throw new ArgumentOutOfRangeException(nameof(element));
        var result = new byte[count];
        lock (sync)
        {
            if (files.TryGetValue(key, out var data) && index < data.Length)
                data.AsSpan(index, Math.Min(count, data.Length - index)).CopyTo(result);
        }
        return result;
    }

    protected void Store(FileKey key, int element, ReadOnlySpan<byte> value, ushort mask = ushort.MaxValue)
    {
        int index = Offset(key, element);
        if (index < 0 || value.IsEmpty || index + value.Length > MaxLength)
            throw new ArgumentOutOfRangeException(nameof(element));
        lock (sync)
        {
            if (!files.TryGetValue(key, out var data) && files.Count == MaxFiles)
                throw new InvalidDataException("模拟器的数据文件数量已达到上限。");
            int required = index + value.Length;
            if (data == null || required > data.Length) Array.Resize(ref data, required);
            if (mask == ushort.MaxValue) value.CopyTo(data.AsSpan(index));
            else
            {
                if (value.Length != 2) throw new InvalidDataException("掩码写入需要一个字。");
                var old = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(index));
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(value);
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(index), (ushort)((old & ~mask) | (bits & mask)));
            }
            files[key] = data;
        }
    }

    private (FileKey Key, int Element) Locate(string address)
    {
        var parsed = AllenBradleySLCAddress.ParseFrom(address);
        if (!parsed.IsSuccess) throw new ArgumentException(parsed.Message);
        var a = parsed.Content;
        int element = a.AddressStart;
        if (this is SlcEthernetServer && a.DataCode == 0x8E) element /= 2;
        return (new FileKey(a.DataCode, a.DbBlock), element);
    }

    public override OperateResult<byte[]> Read(string address, ushort length)
    {
        try
        {
            var (key, element) = Locate(address);
            return OperateResult.CreateSuccessResult(Fetch(key, element, length));
        }
        catch (Exception ex) { return new OperateResult<byte[]>(ex.Message); }
    }

    public override OperateResult Write(string address, byte[] value)
    {
        try
        {
            var (key, element) = Locate(address);
            Store(key, element, value);
            return OperateResult.CreateSuccessResult();
        }
        catch (Exception ex) { return new OperateResult(ex.Message); }
    }

    protected override byte[] SaveToBytes()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x31434C53);
        lock (sync)
        {
            writer.Write(files.Count);
            foreach (var (key, bytes) in files)
            {
                writer.Write(key.Kind);
                writer.Write(key.Number);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
        }
        return stream.ToArray();
    }

    protected override void LoadFromBytes(byte[] content)
    {
        using var reader = new BinaryReader(new MemoryStream(content, writable: false));
        if (reader.ReadInt32() != 0x31434C53) throw new InvalidDataException("请选择 SLC / DF1 数据池文件。");
        int blocks = reader.ReadInt32();
        if (blocks is < 0 or > MaxFiles) throw new InvalidDataException("数据文件数量无效。");
        var restored = new Dictionary<FileKey, byte[]>();
        for (int i = 0; i < blocks; i++)
        {
            var key = new FileKey(reader.ReadByte(), reader.ReadUInt16());
            var size = reader.ReadInt32();
            if (size is < 1 or > MaxLength || size > reader.BaseStream.Length - reader.BaseStream.Position ||
                !restored.TryAdd(key, reader.ReadBytes(size)))
                throw new InvalidDataException("数据池长度或编号无效。");
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("数据池包含未识别的数据。");
        lock (sync) files = restored;
    }
}

/// <summary>Small SLC Ethernet peer for the read, word write and masked bit commands used by the HSL page.</summary>
internal sealed class SlcEthernetServer : DataFileServer
{
    public override OperateResult<bool[]> ReadBool(string address, ushort length)
    {
        try
        {
            var source = AllenBradleySLCNet.AnalysisBitIndex(address, out int bit);
            if (bit is < 0 or > 15 || length == 0) return new OperateResult<bool[]>("位号应为 0 至 15。");
            var data = Read(source, (ushort)((bit + length + 7) / 8));
            if (!data.IsSuccess) return new OperateResult<bool[]>(data.Message);
            var bits = new bool[length];
            for (int i = 0; i < length; i++) bits[i] = (data.Content[(bit + i) / 8] & (1 << ((bit + i) % 8))) != 0;
            return OperateResult.CreateSuccessResult(bits);
        }
        catch (Exception ex) { return new OperateResult<bool[]>(ex.Message); }
    }

    public override OperateResult Write(string address, bool value)
    {
        try
        {
            var source = AllenBradleySLCNet.AnalysisBitIndex(address, out int bit);
            if (bit is < 0 or > 15) return new OperateResult("位号应为 0 至 15。");
            var parsed = AllenBradleySLCAddress.ParseFrom(source);
            if (!parsed.IsSuccess) return new OperateResult(parsed.Message);
            var file = parsed.Content;
            var mask = (ushort)(1 << bit);
            Store(new(file.DataCode, file.DbBlock), file.DataCode == 0x8E ? file.AddressStart / 2 : file.AddressStart,
                BitConverter.GetBytes(value ? mask : (ushort)0), mask);
            return OperateResult.CreateSuccessResult();
        }
        catch (Exception ex) { return new OperateResult(ex.Message); }
    }

    private sealed record Handle(int Number);
    private readonly ConditionalWeakTable<PipeSession, Handle> handles = new();
    private int handleNumber;
    protected override INetMessage GetNewNetMessage() => new AllenBradleySLCMessage();

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        try
        {
            if (request.Length < 28 || request[0] != 1 || BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(2)) != request.Length - 28)
                return new OperateResult<byte[]>("SLC 报文头或长度不正确。");
            if (request[1] == 1)
            {
                var handle = handles.GetValue(session, _ => new(Interlocked.Increment(ref handleNumber)));
                var accepted = request[..28];
                accepted[0] = 2;
                BinaryPrimitives.WriteInt32LittleEndian(accepted.AsSpan(4), handle.Number);
                return OperateResult.CreateSuccessResult(accepted);
            }
            if (request[1] != 7 || !handles.TryGetValue(session, out var registered) ||
                BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(4)) != registered.Number)
                return new OperateResult<byte[]>("SLC 会话无效。");
            ReadOnlySpan<byte> body = request.AsSpan(28);
            if (body.Length < 14 || body[4] != 0x0F)
                return new OperateResult<byte[]>("SLC 文件请求无效。");
            byte[] payload;
            switch (body[8])
            {
                case 0xA2 when body.Length == 14:
                    payload = Fetch(new(body[11], body[10]), BinaryPrimitives.ReadUInt16LittleEndian(body[12..]), body[9]);
                    break;
                case 0xAB when EnableWrite && body.Length >= 20 && body[9] == 0xFF &&
                    BinaryPrimitives.ReadUInt16LittleEndian(body[10..]) == body.Length - 18:
                    Store(new(body[13], body[12]), BinaryPrimitives.ReadUInt16LittleEndian(body[14..]), body[18..],
                        BinaryPrimitives.ReadUInt16LittleEndian(body[16..]));
                    payload = [];
                    break;
                default:
                    return new OperateResult<byte[]>("SLC 功能不可用或写入已关闭。");
            }
            var reply = new byte[36 + payload.Length];
            Array.Copy(request, reply, 36);
            reply[0] = 2;
            reply[32] = 0x4F;
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), checked((ushort)(reply.Length - 28)));
            payload.CopyTo(reply, 36);
            return OperateResult.CreateSuccessResult(reply);
        }
        catch (Exception ex) { return new OperateResult<byte[]>(ex.Message); }
    }
}

/// <summary>DF1 full-duplex HSL serial frames over an isolated TCP pipe.</summary>
internal sealed class Df1PipeServer : DataFileServer
{
    public PlcOptions Settings { private get; set; } = new();
    private sealed class Request : NetMessageBase, INetMessage
    {
        public int ProtocolHeadBytesLength => -1;
        public int GetContentLengthByHeadBytes() => 0;
        public override bool CheckReceiveDataComplete(byte[] send, MemoryStream stream)
        {
            if (stream.Length < 15) return false;
            var bytes = stream.ToArray();
            if (bytes[^3] != 3) return false;
            int markers = 0;
            for (int i = bytes.Length - 4; i >= 0 && bytes[i] == 0x10; i--) markers++;
            return (markers & 1) != 0;
        }
    }

    protected override INetMessage GetNewNetMessage() => new Request();

    private static ushort Field(ReadOnlySpan<byte> core, ref int pos)
    {
        if (pos >= core.Length) throw new InvalidDataException("DF1 地址不完整。");
        int compact = core[pos++];
        if (compact != 255) return (ushort)compact;
        if (core.Length - pos < 2) throw new InvalidDataException("DF1 扩展地址不完整。");
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(core[pos..]);
        pos += 2;
        return value;
    }

    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        try
        {
            if (request.Length < 15 || request[0] != 0x10 || request[1] != 1 || request[2] != Settings.Station)
                return new OperateResult<byte[]>("DF1 站号或帧头不匹配。");
            int start = Settings.Station == 16 ? 6 : 5;
            var content = new List<byte>();
            for (int i = start; i < request.Length - 4; i++)
            {
                content.Add(request[i]);
                if (request[i] == 16) i++;
            }
            var core = content.ToArray();
            using var codec = new AllenBradleyDF1Serial();
            // Reuse the library's serial framing including DLE doubling and its configured check field.
            if (core.Length < 12 || core[2] != 0x0F || !request.SequenceEqual(codec.PackCommand(Settings.Station, core)))
                return new OperateResult<byte[]>("DF1 报文不完整或校验错误。");
            if (core[0] != (Settings.Destination ?? 2) || core[1] != Settings.Source)
                return new OperateResult<byte[]>("DF1 源或目标节点与模拟器不匹配。");
            int cursor = 8;
            var file = Field(core, ref cursor);
            if (cursor >= core.Length) return new OperateResult<byte[]>("DF1 缺少文件类型。");
            var key = new FileKey(core[cursor++], file);
            ushort element = Field(core, ref cursor);
            ushort subElement = Field(core, ref cursor);
            byte[] payload = [];
            byte status = 0;
            if (subElement != 0 || core[7] == 0) status = 0x10;
            else if (core[6] == 0xA2 && cursor == core.Length)
                payload = Fetch(key, element, core[7]);
            else if (core[6] == 0xAA && core.Length - cursor == core[7] && EnableWrite)
                Store(key, element, core.AsSpan(cursor));
            else status = 0x10;
            byte[] reply = [core[1], core[0], 0x4F, status, core[4], core[5], .. payload];
            return OperateResult.CreateSuccessResult(codec.PackCommand(Settings.Station, reply));
        }
        catch (Exception ex) { return new OperateResult<byte[]>(ex.Message); }
    }
}
