using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Device;
using HslCommunication.Profinet.Freedom;

namespace Xbr.Communication;

public sealed record FreedomExchange(string Request, string Response, int Skip, string Result);

/// <summary>HSL freedom devices use the address itself as the outgoing frame, including for Write.</summary>
public sealed class FreedomService : MonitoredDevice
{
    public const string ReadRegister = "stx=9;00 01 00 00 00 06 01 03 00 00 00 01";
    public const string WriteRegister = "00 02 00 00 00 06 01 06 00 00 01 C8";
    public const string ReadPair = "stx=9;00 03 00 00 00 06 01 03 00 00 00 02";

    private DeviceCommunication? client;
    protected override IReadWriteNet? ActiveClient => client;
    private byte[] received = [];
    public bool IsConnected => client != null;
    public static string? Title(string key) => key switch
    {
        "FormFreedomTcpNet" => "自由协议 · TCP",
        "FormFreedomUdpNet" => "自由协议 · UDP",
        "FormFreedomSerial" => "自由协议 · 串口",
        _ => null
    };

    public static (byte[] Data, int Skip) Parse(string address)
    {
        string command = address.Trim();
        int skip = 0;
        if (command.StartsWith("stx=", StringComparison.OrdinalIgnoreCase))
        {
            int end = command.IndexOf(';');
            if (end < 5 || !int.TryParse(command.AsSpan(4, end - 4), out skip) || skip is < 0 or > 65534)
                throw new FormatException("请使用 stx=9;00 01 ... 格式，偏移范围 0 至 65,534。");
            command = command[(end + 1)..];
        }
        if (command.Contains(';')) throw new FormatException("地址内只能有一个 stx 参数。");
        var bytes = DataConversion.ParseHex(command);
        if (bytes.Length > 65507) throw new ArgumentException("单条报文最大 65,507 字节。");
        return (bytes, skip);
    }

    private OperateResult Capture(byte[] request, byte[] response)
    {
        received = response;
        return OperateResult.CreateSuccessResult();
    }

    public Task ConnectAsync(string form, string host, int port, PlcOptions options) => Execute(() =>
    {
        if (client != null) throw new InvalidOperationException("请先断开现有连接。");
        if (options.DataFormat is < 0 or > 3 || options.ConnectTimeout < 1 || options.ReceiveTimeout < 1 ||
            port is < 1 or > 65535 || string.IsNullOrWhiteSpace(host)) throw new ArgumentException("检查主机、端口、超时和字节序。");
        DeviceCommunication next = form switch
        {
            "FormFreedomSerial" => new FreedomSerial { CheckResponseStatus = Capture },
            "FormFreedomUdpNet" => new FreedomUdpNet(host, port) { CheckResponseStatus = Capture },
            "FormFreedomTcpNet" => new FreedomTcpNet(host, port) { CheckResponseStatus = Capture },
            _ => throw new ArgumentException("未知的自由协议类型。")
        };
        try
        {
            next.ByteTransform = new RegularByteTransform((DataFormat)options.DataFormat) { IsStringReverseByteWord = options.StringReverse };
            next.ReceiveTimeOut = options.ReceiveTimeout;
            if (next is DeviceSerialPort serial) SerialSettings.Open(serial, options, host, port);
            else if (next is FreedomTcpNet tcp and not FreedomUdpNet)
            {
                tcp.ConnectTimeOut = options.ConnectTimeout;
                Check(tcp.ConnectServer());
            }
            client = next;
            ResetBatch();
            return true;
        }
        catch { next.Dispose(); throw; }
    });

    protected override string PrepareRead(string address)
    {
        var (data, skip) = Parse(address);
        return $"stx={skip};" + Convert.ToHexString(data);
    }

    protected override void RequireValueWrite() => throw new InvalidOperationException("自由协议只按完整报文写入。请在读写页编辑并发送写入报文。");

    public Task<FreedomExchange> ExchangeAsync(string address, string type, ushort count = 1, string? encoding = null, bool write = false) => Execute(() =>
    {
        var endpoint = client ?? throw new InvalidOperationException("请先连接设备。");
        var (data, skip) = Parse(address);
        var literal = $"stx={skip};" + Convert.ToHexString(data);
        received = [];
        string value;
        if (write)
        {
            // In HSL 13.0.4 the byte[] argument is ignored. Do not bind or report a separate value.
            Check(endpoint.Write(literal, Array.Empty<byte>()));
            value = "已收到应答，请读取确认设备值";
        }
        else value = DeviceValues.Read(endpoint, literal, type, count, encoding);
        return new FreedomExchange(FrameCodec.Decode(data, "Hex"), FrameCodec.Decode(received, "Hex"), skip, value);
    });

    public Task<string> RawAsync(string input) => Execute(() =>
    {
        var endpoint = client ?? throw new InvalidOperationException("请先连接设备。");
        return FrameCodec.Decode(Value(endpoint.ReadFromCoreServer(FrameCodec.Encode(input, "Hex"), true, false)), "Hex");
    });

    public Task DisconnectAsync() => Execute(() =>
    {
        var old = client;
        client = null;
        received = [];
        try
        {
            if (old is DeviceSerialPort serial) serial.CommunicationPipe.CloseCommunication();
            else if (old is DeviceTcpNet tcp) tcp.ConnectClose();
        }
        finally { old?.Dispose(); }
        return true;
    });
}
