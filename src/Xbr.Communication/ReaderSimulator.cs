using System.Net.Sockets;
using System.Text;

namespace Xbr.Communication;

public sealed record ReaderExchange(long Index, string RequestHex, string ResponseHex);
public sealed record ReaderState(string Barcode, string SensorValue, bool Locked, bool Light, int Scans,
    int Clients, long Count, ReaderExchange[] Exchanges);

/// <summary>Loopback fixture for SR-2000 CR and DL-EN1 CRLF command exchanges.</summary>
public sealed class ReaderSimulator
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private readonly Queue<ReaderExchange> frames = new();
    private readonly Dictionary<string, string> parameters = new();
    private LocalDeviceHost? host;
    private long count;
    private string barcode = "XBR260001";
    private bool locked, light;
    private int scans;

    public ReaderState Snapshot()
    {
        lock (sync) return new(barcode, parameters.GetValueOrDefault("00,000", "+0012345"),
            locked, light, scans, host?.ClientCount ?? 0, count, frames.ToArray());
    }

    public static void Validate(string sample, string value)
    {
        if (string.IsNullOrWhiteSpace(sample) || sample.Length > 128 || sample.Any(c => c is < ' ' or > '~'))
            throw new ArgumentException("模拟条码需填写 1 至 128 个可打印的 ASCII 字符。");
        if (!ValidNumber(value)) throw new ArgumentException("模拟数据使用 1 至 9 位数字，可带正负号。");
    }

    public void Configure(string sample, string value)
    {
        Validate(sample, value);
        lock (sync)
        {
            barcode = sample;
            parameters["00,000"] = value;
        }
    }

    public Task StartAsync(bool sensor, int port) => gate.LockAsync(() =>
    {
        if (host != null) throw new InvalidOperationException("本机读码服务运行中。");
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        lock (sync)
        {
            host = new LocalDeviceHost(port, (stream, token) => ReadAsync(stream, sensor, token), bytes => Respond(bytes, sensor));
            frames.Clear();
            count = scans = 0;
            locked = light = false;
            parameters.Clear();
            parameters["00,000"] = "+0012345";
        }
        return Task.CompletedTask;
    });

    public Task StopAsync() => gate.LockAsync(async () =>
    {
        if (host == null) return;
        await host.DisposeAsync().ConfigureAwait(false);
        lock (sync) host = null;
    });

    private static async Task<byte[]> ReadAsync(NetworkStream stream, bool sensor, CancellationToken token)
    {
        var line = new byte[1024 + (sensor ? 2 : 1)];
        for (int i = 0; i < line.Length; i++)
        {
            await stream.ReadExactlyAsync(line.AsMemory(i, 1), token).ConfigureAwait(false);
            if (sensor ? i > 0 && line[i - 1] == 13 && line[i] == 10 : line[i] == 13)
                return line[..(i + 1)];
        }
        throw new InvalidDataException("读码器命令过长。");
    }

    private byte[] Respond(byte[] request, bool sensor)
    {
        string command = Encoding.ASCII.GetString(request, 0, request.Length - (sensor ? 2 : 1));
        lock (sync)
        {
            var response = Encoding.ASCII.GetBytes(sensor ? SensorReply(command) + "\r\n" : ReaderReply(command) + "\r");
            if (frames.Count == 200) frames.Dequeue();
            frames.Enqueue(new(++count, Convert.ToHexString(request), Convert.ToHexString(response)));
            return response;
        }
    }

    private string ReaderReply(string command)
    {
        switch (command)
        {
            case "LON": scans++; return barcode;
            case "LOFF": break;
            case "KEYENCE": return "OK,KEYENCE,SR-2000 XBR SIM";
            case "CMDSTAT": return "OK,CMDSTAT,none";
            case "ERRSTAT": return "OK,ERRSTAT,00";
            case "NUM": return $"OK,NUM,{scans},0,0,{scans},{scans}";
            case "RESET": scans = 0; light = locked = false; break;
            case "AMON": light = true; break;
            case "AMOFF": light = false; break;
            case "LOCK": locked = true; break;
            case "UNLOCK": locked = false; break;
            default: return $"ER,{command.Split(',')[0]},00";
        }
        return "OK," + command;
    }

    private static bool ValidNumber(string value)
    {
        if (value.Length > 0 && value[0] is '+' or '-') value = value[1..];
        return value.Length is > 0 and <= 9 && value.All(char.IsAsciiDigit);
    }

    private string SensorReply(string input)
    {
        string[] p = input.Split(',');
        if (p.Length is < 3 or > 4 || p[0] is not ("SR" or "SW")) return "ER,00,255";
        if (p[1].Length != 2 || !p[1].All(char.IsAsciiDigit)) return "ER,00,022";
        if (p[2].Length != 3 || !p[2].All(char.IsAsciiDigit)) return "ER,00,020";
        string key = p[1] + "," + p[2];
        if (p[0] == "SR" && p.Length == 3)
            return $"SR,{key},{parameters.GetValueOrDefault(key, "+0000000")},";
        if (p[0] != "SW" || p.Length != 4) return "ER,00,255";
        if (!ValidNumber(p[3]) || parameters.Count >= 512 && !parameters.ContainsKey(key)) return "ER,00,009";
        parameters[key] = p[3];
        return $"SW,{key},";
    }
}
