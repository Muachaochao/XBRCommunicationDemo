using System.Collections.Concurrent;
using System.Globalization;
using HslCommunication;
using HslCommunication.Profinet.Siemens;

namespace Xbr.Communication;

// The training project below runs on the ordinary HSL S7-1200 client and
// server. There is deliberately no S7-PLUS protocol emulator here.
public static class S7Training
{
    public const string First = "8A0E0001.A";
    public const string Second = "8A0E0001.E";
    public const string FirstName = "'过程数据'.'入口温度'";
    public const string Notice = "本机符号练习 · S7-1200 报文";
    internal const string Bounds = "本机练习只支持浏览器中的单个示例变量，请核对地址、类型和长度。";

    internal sealed record Field(string Block, string Name, string Address, string Path, string Location,
        byte Type, int Size, string Initial, string? Parent = null);
    internal static readonly Field[] Fields =
    [
        new("过程数据", "入口温度", First, FirstName, "DB1.0", 5, 2, "52"),
        new("过程数据", "出口温度", Second, "'过程数据'.'出口温度'", "DB1.2", 5, 2, "35"),
        new("过程数据", "就绪", "8A0E0001.10", "'过程数据'.'就绪'", "DB1.4.0", 1, 1, "True"),
        new("过程数据", "流量", "8A0E0001.12", "'过程数据'.'流量'", "DB1.8", 8, 4, "12.5"),
        new("过程数据", "累计件数", "8A0E0001.14", "'过程数据'.'累计件数'", "DB1.12", 7, 4, "123456"),
        .. Enumerable.Range(0, 4).Select(i => new Field("过程数据", $"采样[{i}]", $"8A0E0001.18.{i:X}",
            $"'过程数据'.'采样'[{i}]", $"DB1.{16 + 2 * i}", 5, 2, (200 + i).ToString(CultureInfo.InvariantCulture), "采样")),
        new("过程数据", "工装号", "8A0E0001.20.1", "'过程数据'.'工位'.'工装号'", "DB1.24", 4, 2, "50001", "工位"),
        new("过程数据", "合格数", "8A0E0001.20.2", "'过程数据'.'工位'.'合格数'", "DB1.26", 7, 4, "9728", "工位"),
        new("能耗", "功率", "8A0E03E8.12", "'能耗'.'功率'", "DB2.0", 8, 4, "8.25"),
        new("能耗", "累计电量", "8A0E03E8.16", "'能耗'.'累计电量'", "DB2.4", 7, 4, "12800")
    ];

    public static string SampleAddress(int index) => Fields.Where(f => f.Type == 5)
        .ElementAtOrDefault(index)?.Address ?? First;

    internal static string? ValueType(byte code) => code switch
    {
        1 => "Bool", 2 => "Byte", 4 => "UInt16", 5 => "Int16",
        6 => "UInt32", 7 => "Int32", 8 => "Float", 0x13 => "String", _ => null
    };

    internal static Field? Find(string address)
    {
        string token = address.Trim().Replace('"', '\'');
        return Fields.FirstOrDefault(f => string.Equals(token, f.Address, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, f.Path, StringComparison.Ordinal));
    }

    internal static void ValidateType(object device, string address, string type)
    {
        if (device is not (S7TrainingClient or S7TrainingServer)) return;
        string expected = type switch
        {
            "bool" => "Bool", "short" => "Int16", "ushort" => "UInt16",
            "int" => "Int32", "float" => "Float", _ => type
        };
        if (Find(address) is not { } field || expected != ValueType(field.Type))
            throw new ArgumentException(Bounds);
    }

    internal static string Map(string address, int size, bool bit = false)
    {
        var field = Find(address);
        if (field == null || field.Size != size || bit != (field.Type == 1))
            throw new ArgumentException(Bounds);
        return field.Location;
    }
}

internal sealed class S7TrainingServer : SiemensS7Server
{
    private static readonly ConcurrentDictionary<int, S7TrainingServer> Listeners = new();
    internal void Register(int port) => Listeners[port] = this;
    internal void Unregister(int port) => Listeners.TryRemove(new(port, this));
    internal static bool IsLocal(string host, int port) =>
        (host == "127.0.0.1" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) && Listeners.ContainsKey(port);

    public S7TrainingServer()
    {
        foreach (var field in S7Training.Fields)
            DeviceValues.Write(this, field.Address, S7Training.ValueType(field.Type)!, field.Initial);
    }

    // HSL handles native addresses for its own server receive path and the
    // local data pool. Resolve the training aliases before handing off to HSL.
    private static string ServerAddress(string address, int length, bool bit = false) =>
        S7Training.Find(address) == null ? address : S7Training.Map(address, length, bit);
    public override OperateResult<byte[]> Read(string address, ushort length) =>
        base.Read(ServerAddress(address, length), length);
    public override OperateResult Write(string address, byte[] value) =>
        base.Write(ServerAddress(address, value.Length), value);
    public override OperateResult<bool[]> ReadBool(string address, ushort length) =>
        base.ReadBool(ServerAddress(address, length, true), length);
    public override OperateResult Write(string address, bool[] value) =>
        base.Write(ServerAddress(address, value.Length, true), value);
}

internal sealed class S7TrainingClient : SiemensS7Net
{
    public S7TrainingClient() : base(SiemensPLCS.S1200) { }

    public override OperateResult<byte[]> Read(string address, ushort length) =>
        base.Read(S7Training.Map(address, length), length);
    public override OperateResult Write(string address, byte[] value) =>
        base.Write(S7Training.Map(address, value.Length), value);
    public override OperateResult<bool> ReadBool(string address) =>
        base.ReadBool(S7Training.Map(address, 1, true));
    public override OperateResult<bool[]> ReadBool(string address, ushort length) =>
        base.ReadBool(S7Training.Map(address, length, true), length);
    public override OperateResult Write(string address, bool value) =>
        base.Write(S7Training.Map(address, 1, true), value);
    public override OperateResult Write(string address, bool[] value) =>
        base.Write(S7Training.Map(address, value.Length, true), value);
}
