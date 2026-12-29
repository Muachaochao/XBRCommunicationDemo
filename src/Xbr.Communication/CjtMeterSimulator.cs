using HslCommunication.Instrument.CJT.Helper;
using System.Globalization;
using System.Net.Sockets;

namespace Xbr.Communication;

// Simulates the identifiers displayed by the upstream water/gas meter page.
// Fixture values are synthetic. No remote host is involved.
public sealed class CjtMeterSimulator : IAsyncDisposable
{
    public const string ExampleStation = "78330015040963";
    private readonly Dictionary<int, byte[]> values = [];
    private readonly object gate = new();
    private readonly byte instrument;
    public string Station { get; private set; }
    public LocalDeviceHost Host { get; }
    public int Port => Host.Port;

    public CjtMeterSimulator(int port = 0, string station = ExampleStation, byte type = 0x19)
    {
        CjtMeterService.ValidateStation(station, false);
        Station = station.PadLeft(14, '0');
        instrument = type;
        SetFlow(1234.56m, 1200.00m);
        for (int month = 0; month < 12; month++) values[0xd120 + month] = [.. Bcd(120000 - month * 654, 4), 0x2c];
        values[0x8105] = [0x08, .. Bcd(8950, 4), .. Bcd(60550, 4), .. Bcd(5780, 4), 0, 0];
        values[0x8102] = [.. Bcd(300, 3), .. Bcd(100, 3), .. Bcd(450, 3), .. Bcd(200, 3), .. Bcd(600, 3)];
        values[0x8103] = [0x20];
        values[0x8104] = [0x23];
        Host = new(port, ReadFrame, Respond);
    }

    public void SetFlow(decimal current, decimal previous)
    {
        static byte[] Format(decimal value)
        {
            decimal scaled = value * 100;
            if (scaled < 0 || scaled > 99999999 || scaled != decimal.Truncate(scaled))
                throw new ArgumentException("流量范围 0 至 999999.99，最多两位小数。");
            return Bcd((int)scaled, 4);
        }
        var stamp = Convert.FromHexString(DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
        lock (gate) values[0x901f] = [.. Format(current), 0x2c, .. Format(previous), 0x2c, .. stamp, 0, 0];
    }

    private static byte[] Bcd(int value, int size) =>
        Convert.FromHexString(value.ToString("D" + (size * 2), CultureInfo.InvariantCulture)).Reverse().ToArray();

    private static async Task<byte[]> ReadFrame(NetworkStream stream, CancellationToken token)
    {
        byte[] header = new byte[11];
        do { await stream.ReadExactlyAsync(header.AsMemory(0, 1), token); } while (header[0] == 0xfe);
        if (header[0] != 0x68) throw new InvalidDataException("CJ/T 188 起始符不正确。");
        await stream.ReadExactlyAsync(header.AsMemory(1), token);
        byte[] buffer = new byte[header[10] + 13];
        header.CopyTo(buffer, 0);
        await stream.ReadExactlyAsync(buffer.AsMemory(11), token);
        byte sum = 0;
        for (int i = 0; i < buffer.Length - 2; i++) sum += buffer[i];
        if (buffer[^1] != 0x16 || sum != buffer[^2] || header[10] < 3) throw new InvalidDataException("CJ/T 188 帧长度或校验错误。");
        return buffer;
    }

    private byte[] Respond(byte[] input)
    {
        lock (gate)
        {
            string target = Convert.ToHexString(input.AsSpan(2, 7).ToArray().Reverse().ToArray());
            if (input[1] != instrument || target.Where((c, i) => c != 'A' && c != Station[i]).Any()) return [];
            byte control = input[9];
            byte[] di = input[11..14];
            int id = di[0] * 256 + di[1];
            byte[] payload;
            string address = Station;
            byte code = (byte)(control | 0x80);
            if (control == 3) payload = di;
            else if (control == 1 && values.TryGetValue(id, out var value)) payload = [.. di, .. value];
            else if (control == 0x15 && id == 0xa018 && input[10] == 10)
            {
                string next = Convert.ToHexString(input[14..21].Reverse().ToArray());
                CjtMeterService.ValidateStation(next, false);
                Station = next;
                payload = di;
            }
            else if (control == 4 && values.TryGetValue(id, out var old) && old.Length == input[10] - 3)
            {
                values[id] = input[14..^2];
                payload = di;
            }
            else { code |= 0x40; payload = [0, 8, 0]; }
            var result = CJT188Helper.Build188EntireCommand(address, instrument, code, payload);
            DeviceValues.Check(result);
            return result.Content;
        }
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
