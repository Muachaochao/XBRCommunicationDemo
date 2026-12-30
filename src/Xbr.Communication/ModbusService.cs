using HslCommunication;
using HslCommunication.Core;
using HslCommunication.ModBus;

namespace Xbr.Communication;

// Serializes all operations, including disconnect, on a single connection.
public sealed class ModbusService : TraceableDevice
{
    protected override IReadWriteNet? ActiveClient => client;
    private ModbusTcpNet? client;
    public async Task ConnectAsync(ConnectionOptions options, bool useUdp = false) => await Execute(() =>
    {
        options.Validate();
        ReleaseClient(); ResetBatch();
        ModbusTcpNet next = useUdp ? new ModbusUdpNet(options.Host, options.Port, options.Station)
                                   : new ModbusTcpNet(options.Host, options.Port, options.Station);
        next.ConnectTimeOut = options.ConnectTimeout;
        next.ReceiveTimeOut = options.ReceiveTimeout;
        next.AddressStartWithZero = options.AddressStartWithZero;
        next.DataFormat = (DataFormat)options.DataFormat;
        next.IsStringReverse = options.StringReverse;
        next.IsCheckMessageId = options.CheckMessageId;
        next.StationCheckMatch = options.StationCheck;
        next.DisableFunctionCode06 = options.DisableFunctionCode06;
        next.BroadcastStation = options.BroadcastStation;
        next.WordReadBatchLength = options.WordReadBatchLength;
        next.RegisteredAddressMapping(ModbusAddressMappings.Resolve(options.AddressMapping));
        try
        {
            Traffic.Attach(next);
            Check(next.ConnectServer());
        }
        catch { Traffic.Detach(); next.Dispose(); throw; }
        client = next; return true;
    });
    private void ReleaseClient()
    {
        var previous = client;
        client = null;
        try { previous?.ConnectClose(); }
        finally { Traffic.Detach(); previous?.Dispose(); }
    }
    public Task DisconnectAsync() => gate.ReleaseResourceAsync(() => client != null, () => { ReleaseClient(); Traffic.Change(false, null); });
    public Task<string> ReadAsync(string address, string type, ushort count, string? encoding = null) => Execute(() =>
        DeviceValues.Read(client ?? throw new InvalidOperationException("请先连接设备。"), address, type, count, encoding));

    public Task<string> WriteAsync(string address, string type, string text, string? encoding = null) => Execute(() =>
    {
        DeviceValues.Write(client ?? throw new InvalidOperationException("请先连接设备。"), address, type, text, encoding);
        return "写入成功";
    });
    public Task<string> RawAsync(string hex, bool core) => Execute(() =>
    {
        var c = client ?? throw new InvalidOperationException("请先连接设备。");
        return Convert.ToHexString(Value(c.ReadFromCoreServer(Convert.FromHexString(hex.Replace(" ", "")), true, core)));
    });
    public Task<string> ReadWriteAsync(string readAddress, ushort length, string writeAddress, string hex) => Execute(() =>
    {
        var c = client ?? throw new InvalidOperationException("请先连接设备。");
        return Convert.ToHexString(Value(c.ReadWrite(readAddress, length, writeAddress, Convert.FromHexString(hex.Replace(" ", "")))));
    });

    // Holds the connection lock for the scan; always restores mutable connection settings.
    public async Task SearchStationsAsync(int start, int end, int timeout, string address, ushort count,
        bool word, bool stopOnMatch, IProgress<StationSearchResult>? progress, CancellationToken cancellationToken)
    {
        if (start < 0 || end > 255 || start > end || timeout <= 0 || count == 0)
            throw new ArgumentException("站号范围须为 0–255、起始不大于结束；超时和长度须大于零。");
        await gate.WaitAsync(cancellationToken);
        try
        {
            var c = client ?? throw new InvalidOperationException("请先连接设备。");
            await Task.Run(async () =>
            {
                var oldStation = c.Station; var oldTimeout = c.ReceiveTimeOut;
                var pipe = c.CommunicationPipe as HslCommunication.Core.Pipe.PipeTcpNet;
                var oldClose = pipe?.CloseOnRecvTimeOutTick;
                try
                {
                    c.ReceiveTimeOut = timeout;
                    if (pipe != null) pipe.CloseOnRecvTimeOutTick = 10000;
                    for (int station = start; station <= end; station++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        c.Station = (byte)station;
                        bool success; string content; int code;
                        if (word) { var r = c.Read(address, count); success = r.IsSuccess; code = r.ErrorCode; content = r.IsSuccess ? Convert.ToHexString(r.Content) : r.Message; }
                        else { var r = c.ReadBool(address, count); success = r.IsSuccess; code = r.ErrorCode; content = r.IsSuccess ? string.Join(", ", r.Content) : r.Message; }
                        progress?.Report(new(station, success, content, code));
                        if (success)
                        {
                            await Task.Delay(200, cancellationToken);
                            if (stopOnMatch) break;
                        }
                    }
                }
                finally
                {
                    c.Station = oldStation; c.ReceiveTimeOut = oldTimeout;
                    if (pipe != null && oldClose.HasValue) pipe.CloseOnRecvTimeOutTick = oldClose.Value;
                }
            }, cancellationToken);
        }
        finally { gate.Release(); }
    }

}

public sealed record StationSearchResult(int Station, bool Success, string Content, int ErrorCode);
public sealed class HslOperationException(int errorCode, string message) : IOException($"Error {errorCode}: {message}")
{
    public int ErrorCode { get; } = errorCode;
    public string HslMessage { get; } = message;
}
