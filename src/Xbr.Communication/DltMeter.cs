using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Device;
using HslCommunication.Instrument.DLT;
using HslCommunication.Instrument.DLT.Helper;

namespace Xbr.Communication;

public sealed record DltOptions(string Station = "1", bool WakeUp = false, bool CheckIdentifier = true,
    bool MatchStation = false, bool SecurityRequest = true, byte ClientAddress = 0)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Station) || Station.Length > 12 || !Station.All(char.IsAsciiDigit))
            throw new ArgumentException("表地址须为 1 至 12 位十进制数字，可保留前导零。");
    }
}

internal static class DltMeter
{
    public static readonly PlcDriver[] Drivers =
    [
        new("FormDLT645", null, "DL/T 645-2007 · 串口", "00-00-00-00", 2000, () => new DLT645(), () => new DLT645Server(), serial: true),
        new("FormDLT645OverTcp", "FormDLT645Server", "DL/T 645-2007 · TCP", "00-00-00-00", 2000, () => new DLT645OverTcp(), () => new DLT645Server()),
        new("FormDLT645With1997", null, "DL/T 645-1997 · 串口", "B6-11", 502, () => new DLT645With1997(), () => new DLT645With1997Server(), serial: true),
        new("FormDLT645With1997OverTcp", "FormDLT645With1997Server", "DL/T 645-1997 · TCP", "B6-11", 2000, () => new DLT645With1997OverTcp(), () => new DLT645With1997Server()),
        new("FormDLT698", null, "DL/T 698 · 串口", "20-00-02-00", 2000, () => new DLT698(), () => new DLT698Server(), serial: true),
        new("FormDLT698OverTcp", "FormDLT698Server", "DL/T 698 · TCP 透传", "20-00-02-00", 2000, () => new DLT698OverTcp(), () => new DLT698Server()),
        new("FormDLT698TcpNet", null, "DL/T 698 · TCP", "20-00-02-00", 2000, () => new DLT698TcpNet(), () => new DLT698Server())
    ];

    public static void Configure(DeviceCommunication device, DltOptions settings)
    {
        settings.Validate();
        switch (device)
        {
            case IDlt645 meter:
                meter.Station = settings.Station;
                meter.EnableCodeFE = settings.WakeUp;
                meter.CheckDataId = settings.CheckIdentifier;
                break;
            case IDlt698 meter:
                meter.Station = settings.Station;
                meter.EnableCodeFE = settings.WakeUp;
                meter.CA = settings.ClientAddress;
                meter.UseSecurityResquest = settings.SecurityRequest;
                break;
            case DLT645Server server:
                server.Station = settings.Station;
                if (server is DLT698Server newer) newer.Station = settings.Station;
                server.StationMatch = settings.MatchStation;
                server.EnableCodeFE = settings.WakeUp;
                break;
            default: throw new ArgumentException("此驱动不是 DL/T 电表。");
        }
    }

    public static bool Handles(IReadWriteNet device) => device is IDlt645 or IDlt698 or DLT645Server;

    // Never infer a 698 A-XDR type from the .NET numeric type alone.
    private static byte[] Encode698(string key, double[] values)
    {
        if (key == "20000200" && values.Length == 3)
        {
            byte[] data = [1, 3, 18, 0, 0, 18, 0, 0, 18, 0, 0];
            for (int i = 0; i < 3; i++)
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(3 + 3 * i), checked((ushort)Scaled(values[i], 10)));
            return data;
        }
        if (key is "20040200" or "20050200" && values.Length == 1)
        {
            byte[] data = [5, 0, 0, 0, 0];
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(1), Scaled(values[0], 10));
            return data;
        }
        throw new ArgumentException("DL/T 698 数值写入支持 20-00-02-00 的三相电压和 20-04-02-00、20-05-02-00 的单个功率值。");
    }

    private static int Scaled(double value, int scale)
    {
        var raw = value * scale;
        if (!double.IsFinite(raw) || Math.Abs(raw - Math.Round(raw)) > 1e-6)
            throw new ArgumentException("输入精度超出当前数据标识的范围。");
        return checked((int)Math.Round(raw));
    }

    public static void Write(IReadWriteNet device, string address, double[] values)
    {
        if (values.Length == 0 || values.Any(v => !double.IsFinite(v))) throw new ArgumentException("请输入有效的电表数值。");
        var key = address.Replace("-", "").Trim().ToUpperInvariant();
        bool legacy = device is DLT645With1997Server or DLT645With1997 or DLT645With1997OverTcp;
        bool phaseVoltage = legacy && key is "B611" or "B612" or "B613";
        if (phaseVoltage && (values.Length != 1 || Scaled(values[0], 1) is < 0 or > 9999))
            throw new ArgumentException("1997 版电压须为 0 到 9999 的整数。");
        if (device is not (IDlt698 or DLT698Server) && values.Length != 1)
            throw new ArgumentException("当前 DL/T 645 数值写入只接受单值。");

        OperateResult written;
        if (device is IDlt698) written = device.Write(address, Encode698(key, values));
        else if (device is DLT698Server server)
            written = values.Length == 1 ? server.Write(address, values[0]) : server.Write(address, values);
        // The 13.0.4 legacy simulator's numeric setter applies 2007 voltage scaling even to B6-11.
        else if (phaseVoltage && device is DLT645With1997Server old)
            written = old.Write(address, values[0].ToString("0000", CultureInfo.InvariantCulture), Encoding.ASCII);
        else written = device.Write(address, values[0]);
        DeviceValues.Check(written);

        var confirmed = device.ReadDouble(address, checked((ushort)values.Length));
        if (!confirmed.IsSuccess) throw new InvalidOperationException($"已收到写应答，但回读失败。{confirmed.Message}");
        if (confirmed.Content.Length != values.Length ||
            confirmed.Content.Where((n, i) => !double.IsFinite(n) || Math.Abs(n - values[i]) > 1e-6).Any())
            throw new InvalidOperationException($"已收到写应答，回读值不一致。实际为 {string.Join(", ", confirmed.Content)}");
    }

    public static void RequireNumeric() =>
        throw new InvalidOperationException("电表写入请使用读写页的 Double 类型，以便按数据标识编码并校验回读值。");
}

public sealed partial class IndustrialPlcService
{
    public Task<string> ReadMeterAddressAsync() => Run(() => Client switch
    {
        DLT645With1997 or DLT645With1997OverTcp => throw new NotSupportedException("当前 1997 版不支持读表地址。"),
        IDlt645 d => Value(d.ReadAddress()),
        IDlt698 d => Value(d.ReadAddress()),
        _ => throw new InvalidOperationException("请选择 DL/T 电表。")
    });

    public Task<string[]> ReadMeterValuesAsync(string identifiers) => Run(() =>
    {
        var addresses = identifiers.Split([';', '；', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (addresses.Length is < 1 or > 32) throw new ArgumentException("请输入 1 至 32 个数据标识。");
        return Client switch
        {
            IDlt645 d when addresses.Length == 1 => Value(d.ReadStringArray(addresses[0])),
            IDlt645 => throw new ArgumentException("DL/T 645 一次只能查询一个数据标识。"),
            IDlt698 d when addresses.Length == 1 => Value(d.ReadStringArray(addresses[0])),
            IDlt698 d => Value(d.ReadStringArray(addresses)),
            _ => throw new InvalidOperationException("请选择 DL/T 电表。")
        };
    });

    public Task<string> ReadMeterApduAsync(string hex) => Run(() =>
    {
        var data = Convert.FromHexString(string.Concat(hex.Where(c => !char.IsWhiteSpace(c))));
        if (data.Length < 2 || data[0] != 0x05) throw new ArgumentException("请输入以 05 开头的读取请求 APDU。");
        var reply = Client switch
        {
            DLT698 d => d.ReadByApdu(data),
            DLT698OverTcp d => d.ReadByApdu(data),
            _ => throw new InvalidOperationException("APDU 读取需要 DL/T 698。")
        };
        return BitConverter.ToString(Value(reply)).Replace('-', ' ');
    });
}
