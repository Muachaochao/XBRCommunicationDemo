using HslCommunication.Core;
using HslCommunication.Core.IMessage;
using HslCommunication.Instrument.CJT;
using HslCommunication.Instrument.CJT.Helper;

namespace Xbr.Communication;

public sealed record CjtOptions(string Station = CjtMeterSimulator.ExampleStation, byte Instrument = 0x19, bool Fe = true, bool Match = false);
public sealed record CjtEntry(string Name, string Identifier, string Value, string Unit, string Status);

public sealed class CjtMeterService : InstrumentClient
{
    // HSL 13.0.4 compares seven bytes starting at index 2, although the optional
    // wake-up preamble precedes the 68 header on TX and is usually absent on RX.
    // Keep HSL's own station and wildcard checks, on both normalized headers.
    private sealed class MeterMessage(bool match) : CJT188Message(match)
    {
        private static byte[] Header(byte[] data) => data is [0xfe, 0xfe, 0x68, ..] ? data[2..] : data;
        public override int CheckMessageMatch(byte[] send, byte[] receive) => base.CheckMessageMatch(Header(send), Header(receive));
    }
    private sealed class TcpMeter(string station) : CJT188OverTcp(station)
    {
        protected override INetMessage GetNewNetMessage() => new MeterMessage(StationMatch);
    }
    private sealed class SerialMeter(string station) : CJT188(station)
    {
        protected override INetMessage GetNewNetMessage() => new MeterMessage(StationMatch);
    }
    public static string? Title(string form) => form switch
    {
        "FormCJT188" => "CJ/T 188 · 串口",
        "FormCJT188OverTcp" => "CJ/T 188 · TCP",
        _ => null
    };
    private ICjt188 Meter => (ICjt188)Device;

    public static void ValidateStation(string text, bool wildcard = true)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 14 || text.Any(c => !char.IsAsciiDigit(c) && !(wildcard && c == 'A')))
            throw new ArgumentException(wildcard ? "表地址为 1 至 14 位数字或 A 通配符。" : "新表地址为 1 至 14 位数字。");
    }

    public Task ConnectAsync(bool serial, string host, int port, PlcOptions options, CjtOptions meter) => OpenAsync(() =>
    {
        ValidateStation(meter.Station);
        return serial
            ? new SerialMeter(meter.Station) { InstrumentType = meter.Instrument, EnableCodeFE = meter.Fe, StationMatch = meter.Match }
            : new TcpMeter(meter.Station) { InstrumentType = meter.Instrument, EnableCodeFE = meter.Fe, StationMatch = meter.Match };
    }, host, port, options);

    protected override string PrepareRead(string address)
    {
        string[] fields = address.Trim().Split(';');
        if (fields.Length > 2 || fields.Length == 2 && !fields[0].StartsWith("s=", StringComparison.Ordinal))
            throw new FormatException("数据标识示例 90-1F 或 s=2;90-1F。");
        if (fields.Length == 2) ValidateStation(fields[0][2..]);
        var di = DataConversion.ParseHex(fields[^1]);
        if (di.Length is < 2 or > 3) throw new FormatException("数据标识为 2 字节，可附带 1 字节序号。");
        return (fields.Length == 2 ? fields[0] + ";" : "") + Convert.ToHexString(di);
    }
    protected override void RequireValueWrite() => throw new InvalidOperationException("CJ/T 188 写入请使用读写页的 Hex，或在专用页修改表地址。");

    public Task<string> ReadAddressAsync() => Execute(() => Value(Meter.ReadAddress()));
    public Task<string[]> ReadItemsAsync(string id) => Execute(() => Value(Meter.ReadStringArray(PrepareRead(id))));
    public Task WakeAsync() => Execute(() => { Check(Meter.ActiveDeveice()); return true; });
    public Task<string> WriteAddressAsync(string station) => Execute(() =>
    {
        ValidateStation(station, false);
        Check(Meter.WriteAddress(station));
        Meter.Station = station.PadLeft(14, '0');
        string verify = Value(Meter.ReadAddress());
        if (verify != station.PadLeft(14, '0')) throw new InvalidOperationException("读回表地址不一致，实际为 " + verify);
        return verify;
    });

    public Task WriteAsync(string id, string hex) => Execute(() =>
    {
        var data = DataConversion.ParseHex(hex);
        if (data.Length > 252) throw new ArgumentException("数据区超过 252 字节。");
        Check(Device.Write(PrepareRead(id), data)); return true;
    });

    // CJT188DataControl uses 17 requests to fill 27 rows. Preserve row order and attribute partial failures.
    public Task<CjtEntry[]> ReadListAsync(CancellationToken token = default) => Execute(() =>
    {
        var rows = new List<CjtEntry>();
        void Query(string id, bool units, params string[] names)
        {
            token.ThrowIfCancellationRequested();
            var reply = Meter.ReadStringArray(id);
            var fields = reply.IsSuccess ? reply.Content : [];
            for (int i = 0; i < names.Length; i++)
            {
                int index = units ? 2 * i : i;
                string unit = units && index + 1 < fields.Length ? fields[index + 1] : "";
                rows.Add(new(names[i], id, fields.ElementAtOrDefault(index) ?? "", unit,
                    !reply.IsSuccess ? reply.Message : index < fields.Length ? "成功" : "字段缺失"));
            }
        }
        Query("90-1F", true, "当前累计流量", "结算日累计流量", "表内时间");
        for (int i = 0; i < 12; i++) Query($"D1-{32 + i:X2}", true, $"前 {i + 1} 月结算日累计流量");
        Query("81-05", false, "本次购入序号", "本次购入金额", "累计购入金额", "剩余金额", "表状态");
        Query("81-02", false, "价格一", "用量一", "价格二", "用量二", "价格三");
        Query("81-03", false, "结算日");
        Query("81-04", false, "抄表日");
        return rows.ToArray();
    });
}
