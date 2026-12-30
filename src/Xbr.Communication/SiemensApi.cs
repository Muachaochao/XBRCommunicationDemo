using System.Globalization;
using HslCommunication.Profinet.Siemens;
using Newtonsoft.Json;

namespace Xbr.Communication;

public static class SiemensApi
{
    public const string Sample = "\"全局DB\".Static_14";
    public const string Second = "\"全局DB\".Static_18";
    public const string Temperature = "\"全局DB\".温度";
    public const string Clock = "\"全局DB\".时钟";
    public const string Label = "\"全局DB\".产品名";
    public const string Flag = "\"全局DB\".标志";
    public const string DateFormat = "yyyy-MM-dd HH:mm:ss.fff";

    public static string[] ParseNames(string names)
    {
        string[] result = names.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (result.Length is 0 or > 64 || result.Any(x => x.Length > 256 || x.Any(char.IsControl)))
            throw new ArgumentException("请用英文分号分隔 1–64 个变量名，每项最多 256 个字符。");
        return result;
    }
}

public sealed record SiemensApiValue(string Variable, string Type, string Display);

public sealed partial class IndustrialPlcService
{
    private SiemensWebApi WebDevice => Client as SiemensWebApi ?? throw new InvalidOperationException("请先连接西门子 Web API。");

    public Task<SiemensApiValue[]> ReadApiVariablesAsync(string names) => Run(() =>
    {
        var list = SiemensApi.ParseNames(names);
        var data = Value(WebDevice.Read(list));
        if (data.Length != list.Length) throw new InvalidDataException("Web API 返回的变量数量与请求不一致。");
        return data.Select((token, i) => new SiemensApiValue(list[i], token.Type.ToString(),
            token.Type == Newtonsoft.Json.Linq.JTokenType.String ? token.ToString() : token.ToString(Formatting.None))).ToArray();
    });

    public Task<byte[]> ReadApiRawAsync(string address) => Run(() => Value(WebDevice.Read(address, 0)));
    public Task<string> ReadApiVersionAsync() => Run(() => Value(WebDevice.ReadVersion()).ToString("0.0###", CultureInfo.InvariantCulture));
    public Task<string> ReadApiModeAsync() => Run(() => Value(WebDevice.ReadOperatingMode()));
    public Task PingApiAsync() => Run(() => Check(WebDevice.ReadPing()));
    public Task<DateTime> ReadApiClockAsync(string address) => Run(() => Value(WebDevice.ReadDateTime(address)));
    public Task WriteApiClockAsync(string address, DateTime time) => Run(() =>
    {
        if (time.Year is < 1990 or > 2089) throw new ArgumentOutOfRangeException(nameof(time), "S7 DATE_AND_TIME 支持 1990–2089 年。");
        Check(WebDevice.Write(address, time));
    });
}
