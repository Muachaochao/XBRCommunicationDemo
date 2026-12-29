using System.Buffers.Binary;
using System.Net.Sockets;
using HslCommunication.Instrument.Light;
using HslCommunication.Profinet.Geniitek;
using HslCommunication.Profinet.Special;

namespace Xbr.Communication;

public enum FieldDevice { Light, Fan, Vibration }
public sealed record FieldExchange(long Number, string Command, string Request, string Response, int ReplySize, string FullResponseHash);
public sealed record FieldState(int Clients, int Port, long Count, long Replies, int Station, string Summary, FieldExchange[] Exchanges);

/// Deterministic bench devices, bound exclusively to the IPv4 loopback interface.
public sealed class FieldSimulator
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private readonly Dictionary<byte, byte[]> lights = new();
    private readonly Queue<FieldExchange> journal = new();
    private LocalDeviceHost? host;
    private int station;
    private int interval = 2;
    private long counter, replies;
    private string summary = "等待客户端连接";
    public const int BurstSize = 4096;

    public Task StartAsync(FieldDevice kind, int port, int address = 1) => gate.LockAsync(() =>
    {
        lock (sync)
        {
            if (host != null) throw new InvalidOperationException("设备模拟器已运行。");
            if (address < 0 || address > (kind == FieldDevice.Vibration ? 65535 : 255)) throw new ArgumentException("站号超出范围。");
            station = address;
            interval = 2;
            counter = replies = 0;
            journal.Clear();
            lights.Clear();
            summary = kind switch
            {
                FieldDevice.Fan => "转速 300 — 3000  ·  应急 1200",
                FieldDevice.Light => "逐通道保存亮度、模式、地址与脉宽",
                _ => "三轴状态与实时加速度  ·  每次 4096 点"
            };
            host = new LocalDeviceHost(port, (stream, token) => Receive(stream, kind, token), frame => Reply(kind, frame));
        }
        return Task.CompletedTask;
    });

    public Task StopAsync() => gate.LockAsync(async () =>
    {
        LocalDeviceHost? running;
        lock (sync) { running = host; host = null; }
        if (running != null) await running.DisposeAsync();
    });

    public FieldState Snapshot()
    {
        lock (sync) return new(host?.ClientCount ?? 0, host?.Port ?? 0, counter, replies, station, summary, journal.Reverse().ToArray());
    }

    private static async Task<byte[]> Receive(NetworkStream stream, FieldDevice kind, CancellationToken token)
    {
        var header = new byte[kind switch { FieldDevice.Light => 5, FieldDevice.Fan => 8, _ => 12 }];
        await stream.ReadExactlyAsync(header, token);
        int payload = kind switch
        {
            FieldDevice.Light when header[0] == 47 && header[1] == 42 && header[2] == 240 && header[4] >= 5 => header[4] - 1,
            FieldDevice.Fan when header[0] == 126 && header[7] == 13 => 0,
            FieldDevice.Vibration when header[0] == 170 && header[1] == 85 && header[2] == 127 => BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(10)) + 4,
            _ => throw new InvalidDataException("设备帧头无效。")
        };
        if (payload > 260) throw new InvalidDataException("设备帧过长。");
        byte[] bytes = new byte[header.Length + payload];
        header.CopyTo(bytes, 0);
        if (payload > 0) await stream.ReadExactlyAsync(bytes.AsMemory(header.Length), token);
        return bytes;
    }

    private byte[] Reply(FieldDevice kind, byte[] request)
    {
        lock (sync)
        {
            var (command, data) = kind switch
            {
                FieldDevice.Light => Light(request),
                FieldDevice.Fan => Fan(request),
                _ => Vibration(request)
            };
            if (data.Length > 0) replies++;
            if (journal.Count == 200) journal.Dequeue();
            journal.Enqueue(new(++counter, command, Convert.ToHexString(request),
                Convert.ToHexString(data.AsSpan(0, Math.Min(96, data.Length))) + (data.Length > 96 ? "…" : ""), data.Length,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))));
            return data;
        }
    }

    private (string, byte[]) Light(byte[] frame)
    {
        var body = frame[5..^3];
        if (!ShineInLightSourceController.PackCommand(frame[3], body).AsSpan().SequenceEqual(frame))
            throw new InvalidDataException("光源控制器报文校验失败。");
        if (frame[3] == 2 && body.Length == 1)
        {
            byte channel = body[0];
            if (!lights.TryGetValue(channel, out var state))
            {
                state = new ShineInLightData { Color = 1, Light = 64, LightDegree = 1, WorkMode = 0, Address = 0, PulseWidth = 1, Channel = channel }.GetSourceData();
                lights[channel] = state;
            }
            return ($"读取通道 {channel}", ShineInLightSourceController.PackCommand(2, state));
        }
        if (frame[3] == 1 && body.Length == new ShineInLightData().GetSourceData().Length)
        {
            var data = new ShineInLightData(body);
            lights[data.Channel] = body;
            summary = $"通道 {data.Channel}  ·  亮度 {data.Light}  ·  模式 {data.WorkMode}";
            return ($"写入通道 {data.Channel}", ShineInLightSourceController.PackCommand(1, [0xAA]));
        }
        throw new InvalidDataException("无效的光源控制命令。");
    }

    private (string, byte[]) Fan(byte[] data)
    {
        if (!EcFanMachine.BuildEntireCommand(data[1..5]).AsSpan().SequenceEqual(data))
            throw new InvalidDataException("风机帧校验失败。");
        byte cmd = data[1];
        if (data[2] != station) return ("站号不符", []);
        if (cmd is 0xAD or 0xAE or 0xAF)
        {
            int rpm = cmd switch { 0xAD => 1200, 0xAE => 300, _ => 3000 };
            return (cmd switch { 0xAD => "读取应急速度", 0xAE => "读取最低转速", _ => "读取最高转速" },
                EcFanMachine.BuildEntireCommand([cmd, data[2], (byte)rpm, (byte)(rpm >> 8)]));
        }
        if (cmd == 0xA2)
        {
            station = data[3];
            summary = $"模拟站号已切换到 {station}";
            return ("更改站号", data.ToArray());
        }
        if (cmd != 0x5A) throw new InvalidDataException("无效的风机命令。");
        bool run = (data[3] & 0x80) != 0;
        bool emergency = (data[3] & 0x40) != 0;
        int speed = run ? ((data[3] & 15) << 8) | data[4] : 0;
        summary = (run ? "运行" : "停止") + $"  ·  {speed} rpm" + (emergency ? "  ·  应急" : "");
        return ("模拟调速", EcFanMachine.BuildEntireCommand([cmd, (byte)(emergency ? 0x40 : 0), (byte)((run ? 0x80 : 0) | (speed >> 8)), (byte)speed]));
    }

    private (string, byte[]) Vibration(byte[] data)
    {
        var address = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(3));
        if (!VibrationSensorClient.CheckXor(data) || !data.AsSpan(data.Length - 3).SequenceEqual(new byte[] { 127, 170, 237 }))
            throw new InvalidDataException("振动传感器帧校验失败。");
        if (address != station) return ("设备地址不符", []);
        switch (data[5])
        {
            case 1 when data.Length == 16:
                {
                    var values = new byte[26];
                    short[] raw = [123, -256, 478, 510, 326, -42, 12, 24, -18, 14910, 336];
                    for (int i = 0; i < raw.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(values.AsSpan(2 * i), raw[i]);
                    BinaryPrimitives.WriteInt32LittleEndian(values.AsSpan(22), interval);
                    return ("读取状态", VibrationSensorClient.BulidLongMessage(address, 1, values));
                }
            case 2 when data.Length == 16:
                {
                    byte[] burst = new byte[BurstSize * 9];
                    for (int i = 0; i < BurstSize; i++)
                    {
                        var row = burst.AsSpan(i * 9, 9);
                        row[0] = 0xAA;
                        for (int axis = 0; axis < 3; axis++)
                        {
                            var v = (short)Math.Round(220 * Math.Sin(i * Math.PI / 32 + axis * 1.3) + axis * 25);
                            BinaryPrimitives.WriteInt16BigEndian(row[(1 + 2 * axis)..], v);
                        }
                        row[7] = (byte)(row[1] ^ row[2] ^ row[3] ^ row[4] ^ row[5] ^ row[6]);
                        row[8] = 0xED;
                    }
                    summary = "上一次实时请求返回 4096 组三轴加速度";
                    return ("实时加速度", burst);
                }
            case 16 when data.Length == 22:
                if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) != station)
                    throw new InvalidDataException("地址不一致。");
                interval = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(14));
                summary = $"状态间隔 {interval} s";
                return ("设置时间", []);
            default: throw new InvalidDataException("不支持的振动数据请求。");
        }
    }
}
