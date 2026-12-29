using HslCommunication.Core;
using HslCommunication.Core.Device;

namespace Xbr.Communication;

public abstract class InstrumentClient : MonitoredDevice
{
    private DeviceCommunication? client;
    protected override IReadWriteNet? ActiveClient => client;
    protected DeviceCommunication Device => client ?? throw new InvalidOperationException("请先连接设备。");
    public bool IsConnected => client != null;

    protected Task OpenAsync(Func<DeviceCommunication> factory, string host, int port, PlcOptions settings) => Execute(() =>
    {
        if (client != null) throw new InvalidOperationException("当前设备已连接。");
        if (port is < 1 or > 65535 || string.IsNullOrWhiteSpace(host) || settings.ReceiveTimeout < 1 || settings.ConnectTimeout < 1)
            throw new ArgumentException("请检查连接参数和超时。");
        var next = factory();
        try
        {
            next.ReceiveTimeOut = settings.ReceiveTimeout;
            if (next is DeviceSerialPort serial) SerialSettings.Open(serial, settings, host, port);
            else if (next is DeviceTcpNet tcp)
            {
                tcp.IpAddress = host; tcp.Port = port; tcp.ConnectTimeOut = settings.ConnectTimeout;
                Check(tcp.ConnectServer());
            }
            else if (next is DeviceUdpNet udp) { udp.IpAddress = host; udp.Port = port; }
            else throw new NotSupportedException(next.GetType().Name);
            client = next; ResetBatch();
            return true;
        }
        catch { next.Dispose(); throw; }
    });

    public Task<string> ReadAsync(string address, string type, ushort count = 1, string? encoding = null) =>
        Execute(() => DeviceValues.Read(Device, PrepareRead(address), type, count, encoding));

    public Task<string> RawAsync(string hex, bool pack = false) =>
        Execute(() => FrameCodec.Decode(Value(Device.ReadFromCoreServer(FrameCodec.Encode(hex, "Hex"), true, pack)), "Hex"));

    public Task DisconnectAsync() => Execute(() =>
    {
        var old = client;
        client = null;
        try
        {
            if (old is DeviceSerialPort serial) serial.CommunicationPipe.CloseCommunication();
            else if (old is DeviceTcpNet tcp) tcp.ConnectClose();
        }
        finally { old?.Dispose(); }
        return true;
    });
}
