using HslCommunication;
using HslCommunication.Core.Pipe;
using HslCommunication.Instrument.Light;
using HslCommunication.Profinet.Special;

namespace Xbr.Communication;

public sealed record LightSetup(byte Color, byte Brightness, byte Level, byte Mode, byte Address, byte Width, byte Channel)
{
    internal ShineInLightData ToDevice()
    {
        if (Color is < 1 or > 4 || Mode > 5) throw new ArgumentException("请选择正确的颜色和工作模式。");
        return new() { Color = Color, Light = Brightness, LightDegree = Level, WorkMode = Mode, Address = Address, PulseWidth = Width, Channel = Channel };
    }
}
public sealed record FanReply(bool Running, bool Emergency, bool Locked, bool Hot, bool SpeedLost, int Speed, string Text);
public sealed record VibrationPoint(long Number, float X, float Y, float Z);
public sealed record VibrationStatus(float AccX, float AccY, float AccZ, float SpeedX, float SpeedY, float SpeedZ,
    int OffsetX, int OffsetY, int OffsetZ, float Temperature, float Voltage, int Seconds);
public sealed record SensorSnapshot(long Received, long Updates, VibrationStatus? Status, VibrationPoint[] Recent, bool Offline);

public sealed class FieldDeviceService
{
    public static FieldDevice? KindOf(string form) => form switch
    {
        "FormShineInLight" => FieldDevice.Light,
        "FormEcFanMachine" => FieldDevice.Fan,
        "FormVibrationSensorClient" => FieldDevice.Vibration,
        _ => null
    };
    public static string? Title(string form) => KindOf(form) switch
    {
        FieldDevice.Light => "光源控制器",
        FieldDevice.Fan => "EC 风机",
        FieldDevice.Vibration => "振动传感器",
        _ => null
    };
    public static int Port(FieldDevice kind) => kind switch { FieldDevice.Light => 6000, FieldDevice.Fan => 2000, _ => 3001 };
    private readonly object sync = new();
    private readonly Queue<VibrationPoint> points = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private VibrationLink? sensor;
    public string LastNetworkError { get; private set; } = "";
    private ShineInLightSourceController? light;
    private EcFanMachine? fan;
    private int generation;
    private long sequence, updates;
    private bool offline;
    private VibrationStatus? status;
    public FieldSimulator Simulator { get; } = new();
    public ClientTraffic Traffic { get; } = new();

    public Task ConnectAsync(FieldDevice kind, string host, int port, int address, PlcOptions options) =>
        gate.LockAsync(() => Task.Run(async () =>
        {
            if (sensor != null || light != null || fan != null) throw new InvalidOperationException("请先关闭当前连接。");
            if (address < 0 || address > (kind == FieldDevice.Vibration ? ushort.MaxValue : byte.MaxValue)) throw new ArgumentException("设备地址无效。");
            if (options.Serial == null && (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535))
                throw new ArgumentException("请检查主机与端口。");
            if (options.ConnectTimeout is < 1 or > 120000 || options.ReceiveTimeout is < 1 or > 120000)
                throw new ArgumentException("请检查连接和接收超时。");
            int id;
            lock (sync)
            {
                points.Clear();
                status = null;
                sequence = updates = 0;
                offline = false; LastNetworkError = "";
                id = ++generation;
            }
            Traffic.Clear();
            try
            {
                if (kind == FieldDevice.Light)
                {
                    light = new();
                    light.CommunicationPipe = options.Serial != null ? options.Serial.CreatePipe(options.ReceiveTimeout) :
                        new PipeTcpNet(host, port) { ConnectTimeOut = options.ConnectTimeout, ReceiveTimeOut = options.ReceiveTimeout, IsPersistentConnection = true };
                    light.ReceiveTimeOut = options.ReceiveTimeout;
                    Traffic.Change(true, light);
                    // SerialBase.Open always opens its cached PipeSerialPort, even when
                    // CommunicationPipe was replaced by the TCP tunnel.
                    if (options.Serial == null)
                    {
                        var tunnel = light.CommunicationPipe as PipeTcpNet ?? throw new InvalidOperationException("TCP 透传未建立。");
                        DeviceValues.Check(tunnel.OpenCommunication());
                    }
                    else DeviceValues.Check(light.Open());
                }
                else if (kind == FieldDevice.Fan)
                {
                    fan = new() { Station = (byte)address, ReceiveTimeOut = options.ReceiveTimeout };
                    Traffic.Change(true, fan);
                    SerialSettings.Open(fan, options, host, port);
                }
                else
                {
                    if (options.Serial != null) throw new ArgumentException("此传感器使用 TCP。");
                    sensor = new((ushort)address, Traffic);
                    sensor.Offline += message =>
                    {
                        lock (sync) if (generation == id) { offline = true; LastNetworkError = message; }
                    };
                    sensor.Point += (x, y, z) =>
                    {
                        lock (sync)
                        {
                            if (generation != id) return;
                            if (points.Count == 1024) points.Dequeue();
                            points.Enqueue(new(++sequence, x, y, z));
                        }
                    };
                    sensor.Status += reading =>
                    {
                        lock (sync)
                        {
                            if (generation != id) return;
                            status = reading;
                            updates++;
                        }
                    };
                    await sensor.ConnectAsync(host, port, options.ConnectTimeout).ConfigureAwait(false);
                }
            }
            catch { await CloseAsync().ConfigureAwait(false); throw; }
        }));

    public Task DisconnectAsync() => gate.LockAsync(() => Task.Run(CloseAsync));

    private async Task CloseAsync()
    {
        lock (sync) { generation++; offline = false; }
        Traffic.Detach();
        var vibration = sensor;
        var source = light;
        var motor = fan;
        sensor = null; light = null; fan = null;
        if (vibration != null) await vibration.DisposeAsync().ConfigureAwait(false);
        source?.CommunicationPipe.CloseCommunication();
        source?.Dispose();
        motor?.Close();
        motor?.Dispose();
    }

    private ShineInLightSourceController Light => light ?? throw new InvalidOperationException("请先连接光源控制器。");
    private EcFanMachine Fan => fan ?? throw new InvalidOperationException("请先连接风机。");
    private VibrationLink Sensor => sensor ?? throw new InvalidOperationException("请先连接振动传感器。");
    private static T Value<T>(OperateResult<T> result)
    {
        DeviceValues.Check(result);
        return result.Content;
    }
    public Task<LightSetup> ReadLightAsync(byte channel) => gate.LockAsync(() => Task.Run(() =>
    {
        var item = Value(Light.Read(channel));
        return new LightSetup(item.Color, item.Light, item.LightDegree, item.WorkMode, item.Address, item.PulseWidth, item.Channel);
    }));
    public Task WriteLightAsync(LightSetup configuration) => gate.LockAsync(() => Task.Run(() => DeviceValues.Check(Light.Write(configuration.ToDevice()))));
    public Task<int> FanSpeedAsync(int type) => gate.LockAsync(() => Task.Run(() => Value(type switch
    {
        0 => Fan.ReadSpeedEmergency(),
        1 => Fan.ReadSpeedMin(),
        2 => Fan.ReadSpeedMax(),
        _ => throw new ArgumentException("请选择应急、最低或最高转速。")
    })));
    public Task<FanReply> ControlFanAsync(bool run, bool emergency, int speed) => gate.LockAsync(() => Task.Run(() =>
    {
        if (speed is < 0 or > 4095) throw new ArgumentOutOfRangeException(nameof(speed), "转速应在 0 到 4095 之间。");
        var data = Value(Fan.ControlSpeed(run, emergency, speed));
        return new FanReply(data.RunState, data.EmergencyState, data.LockState, data.OverHotState, data.LostSpeedState, data.Speed, data.ToString() ?? "");
    }));
    public Task StationAsync(byte station) => gate.LockAsync(() => Task.Run(() => DeviceValues.Check(Fan.SetStation(station))));
    public Task StatusAsync() => gate.LockAsync(() => Sensor.SendAsync(1));
    public Task StreamAsync() => gate.LockAsync(() => Sensor.SendAsync(2));
    public Task IntervalAsync(int seconds) => gate.LockAsync(() =>
    {
        if (seconds < 1) throw new ArgumentException("采集时间要求为正整数秒。");
        return Sensor.SendAsync(16, seconds);
    });
    public bool Offline { get { lock (sync) return offline; } }
    public SensorSnapshot Snapshot(long after = -1)
    {
        lock (sync) return new(sequence, updates, status, after == sequence ? [] : points.ToArray(), offline);
    }
}
