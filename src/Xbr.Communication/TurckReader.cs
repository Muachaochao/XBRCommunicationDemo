using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Profinet.Turck;

namespace Xbr.Communication;

public sealed record RfidBlock(int Index, int Offset, string Hex, string Text);
public sealed record RfidTag(string Uid, int Blocks, int BlockSize, IReadOnlyList<RfidBlock> Rows);

public sealed partial class IndustrialPlcService
{
    public Task<RfidTag> ReadRfidAsync(int firstBlock = 0, int count = 0) => Run(() =>
    {
        if (Client is not ReaderNet reader) throw new InvalidOperationException("请连接图尔克读写器。");
        string uid = Value(reader.ReadRFIDInfo());
        int bytes = reader.BytesOfBlock;
        int blocks = reader.NumberOfBlock;
        if (bytes is < 1 or > 64 || blocks == 0) throw new InvalidDataException("标签块参数超出读写器范围。");
        if (firstBlock < 0 || count is < 0 or > 64 || firstBlock >= blocks || count > blocks - firstBlock)
            throw new ArgumentOutOfRangeException(nameof(count), $"块号范围 0 至 {blocks - 1}，一次最多 64 块。");
        List<RfidBlock> rows = [];
        if (count > 0)
        {
            int offset = firstBlock * bytes;
            var data = Value(reader.Read(offset.ToString(), checked((ushort)(count * bytes))));
            if (data.Length != bytes * count) throw new InvalidDataException("标签返回长度与请求不一致。");
            for (int i = 0; i < count; i++)
            {
                var part = data.AsSpan(i * bytes, bytes).ToArray();
                string text = new(part.Select(b => b is >= 32 and <= 126 ? (char)b : '·').ToArray());
                rows.Add(new(firstBlock + i, offset + i * bytes, FrameCodec.Decode(part, "Hex"), text));
            }
        }
        return new RfidTag(uid, blocks, bytes, rows);
    });
}

// ReaderServer does not expose its internal tag data as a local IReadWriteNet.
// A loopback reader gives the data table and expression simulator the same
// byte addressing, block boundaries and access checks as the device page.
internal sealed class TagReaderServer : ReaderServer
{
    private readonly object sync = new();
    private ReaderNet? self;

    public TagReaderServer()
    {
        ByteTransform = new RegularByteTransform();
    }

    private T Local<T>(Func<ReaderNet, T> operation) where T : OperateResult
    {
        lock (sync)
        {
            if (self == null)
            {
                var reader = new BoundedReader { IpAddress = "127.0.0.1", Port = Port, ReceiveTimeOut = 2000, ConnectTimeOut = 2000 };
                try
                {
                    DeviceValues.Check(reader.ConnectServer());
                    DeviceValues.Check(reader.ReadRFIDInfo());
                    self = reader;
                }
                catch { reader.Dispose(); throw; }
            }
            return operation(self);
        }
    }

    public override OperateResult<byte[]> Read(string address, ushort length) => Local(r => r.Read(address, length));
    public override OperateResult Write(string address, byte[] value) => Local(r => r.Write(address, value));
    public override OperateResult<bool[]> ReadBool(string address, ushort length) => Local(r => r.ReadBool(address, length));
    public override OperateResult Write(string address, bool[] value) => Local(r => r.Write(address, value));

    public override void ServerClose()
    {
        lock (sync)
        {
            self?.Dispose();
            self = null;
        }
        base.ServerClose();
    }
}

// Prevent addresses from wrapping the one-byte block number.
internal sealed class BoundedReader : ReaderNet
{
    private string? Range(string address, int count, bool bits)
    {
        if (BytesOfBlock == 0 || NumberOfBlock == 0)
        {
            var info = ReadRFIDInfo();
            if (!info.IsSuccess) return info.Message;
        }
        if (BytesOfBlock is < 1 or > 64 || NumberOfBlock == 0) return "载码体返回的块大小或数量无效。";
        int offset;
        if (bits && address.Contains('.'))
        {
            var pair = address.Split('.');
            if (pair.Length != 2 || !ushort.TryParse(pair[0], out var index) || !byte.TryParse(pair[1], out var bit) || bit > 7)
                return "位地址格式应为 字节地址.位号，位号 0 至 7。";
            offset = index * 8 + bit;
        }
        else if (!int.TryParse(address, out offset) || offset < 0) return "载码体地址必须为非负整数。";
        int capacity = NumberOfBlock * BytesOfBlock * (bits ? 8 : 1);
        if (count <= 0 || offset > capacity - count || offset > ushort.MaxValue) return $"载码体读写范围超出上限 {capacity}。";
        return null;
    }

    public override OperateResult<byte[]> Read(string address, ushort length)
        => Range(address, length, false) is string error ? new(error) : base.Read(address, length);
    public override OperateResult Write(string address, byte[] value)
        => Range(address, value.Length, false) is string error ? new(error) : base.Write(address, value);
    public override OperateResult<bool[]> ReadBool(string address, ushort length)
        => Range(address, length, true) is string error ? new(error) : base.ReadBool(address, length);
    public override OperateResult Write(string address, bool[] value)
        => Range(address, value.Length, true) is string error ? new(error) : base.Write(address, value);
}
