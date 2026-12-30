using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public const int SiemensApiTab = 17;
    public bool IsSiemensApi => Driver?.IsSiemensApi == true;
    [ObservableProperty] private string apiUser = "";
    [ObservableProperty] private string apiPassword = "";
    [ObservableProperty] private string apiVariables = SiemensApi.Sample;
    [ObservableProperty] private string apiClockName = SiemensApi.Sample;
    [ObservableProperty] private string apiTime = "";
    [ObservableProperty] private string apiResult = "";
    [ObservableProperty] private string apiHint = "等待连接 · F5 开始本机联调";
    [ObservableProperty] private SiemensApiValue[] apiRows = [];
    [ObservableProperty] private SiemensApiEvent[] apiCalls = [];
    [ObservableProperty] private string apiCode = "var read = device.Read(new[] { \"\\\"全局DB\\\".Static_14\" });";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ApiTableVisible), nameof(ApiOutputVisible), nameof(ApiCodeVisible))]
    private int apiPane;
    public bool ApiTableVisible => ApiPane == 0;
    public bool ApiOutputVisible => ApiPane == 1;
    public bool ApiCodeVisible => ApiPane == 2;
    // The communication service serializes each call with table sampling.
    public bool CanUseApi => CanDisconnect && !IsPolling;
    public string ApiServerTitle => IsSiemensApi ? "API 调用" : "收发报文";
    public bool ShowApiLogin => IsSiemensApi && !IsConnected;

    private void ApiSessionChanged(bool connected)
    {
        ApiPassword = "";
        ApiRows = [];
        ApiResult = "";
        ApiHint = connected ? "连接成功，可按顺序读取多个变量。" : "已断开，重新连接后可继续读取。";
        OnPropertyChanged(nameof(ShowApiLogin));
    }

    [RelayCommand]
    private void UseApiExamples()
    {
        ApiVariables = string.Join(';', SiemensApi.Sample, SiemensApi.Second, SiemensApi.Temperature, SiemensApi.Flag, SiemensApi.Label);
        ApiClockName = SiemensApi.Clock;
        ApiTime = "";
        ApiHint = "已填入 5 个模拟变量和独立的时钟变量，可直接读取。";
    }

    private static string ApiLiteral(string value) => JsonSerializer.Serialize(value,
        new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private Task ApiOperation(string label, Func<Task> work) => Run(async () =>
    {
        ApiHint = label + "中…";
        ApiRows = [];
        ApiResult = "";
        try
        {
            await work();
            Result = ApiHint;
            Log(ApiHint);
        }
        catch (Exception ex)
        {
            ApiHint = label + "失败";
            ApiResult = ex.Message;
            ApiPane = 1;
            throw;
        }
    });

    [RelayCommand]
    private Task ReadApiVariables() => ApiOperation("批量读取", async () =>
    {
        var names = SiemensApi.ParseNames(ApiVariables);
        ApiCode = "var names = new[]\n{\n    " + string.Join(",\n    ", names.Select(ApiLiteral)) + "\n};\nvar read = device.Read(names);";
        var rows = await industrial.ReadApiVariablesAsync(ApiVariables);
        ApiRows = rows;
        ApiResult = "[\n  " + string.Join(",\n  ", rows.Select(x => x.Type == "String" ? ApiLiteral(x.Display) : x.Display)) + "\n]";
        ApiHint = $"已按顺序读取 {rows.Length} 个变量";
        ApiPane = 0;
    });

    [RelayCommand]
    private Task ReadApiRaw() => ApiOperation("原始读取", async () =>
    {
        var names = SiemensApi.ParseNames(ApiVariables);
        if (names.Length != 1) throw new ArgumentException("原始读取只接受一个变量名。");
        var name = names[0];
        ApiCode = $"var read = device.Read({ApiLiteral(name)}, 0);";
        var raw = await industrial.ReadApiRawAsync(name);
        ApiResult = string.Join(' ', raw.Select(b => b.ToString("X2")));
        ApiRows = [new(name, "Hex", ApiResult)];
        ApiHint = $"原始读取 · {raw.Length:N0} B";
        ApiPane = 1;
    });

    [RelayCommand]
    private Task CheckApi(string method) => ApiOperation(method, async () =>
    {
        string state;
        switch (method)
        {
            case "Version": ApiCode = "var version = device.ReadVersion();"; state = await industrial.ReadApiVersionAsync(); break;
            case "Ping": ApiCode = "var ping = device.ReadPing();"; await industrial.PingApiAsync(); state = "成功"; break;
            case "CPU": ApiCode = "var mode = device.ReadOperatingMode();"; state = await industrial.ReadApiModeAsync(); break;
            default: throw new ArgumentException("未知查询。");
        }
        ApiHint = method + " · " + state;
        ApiResult = state;
        ApiRows = [new(method, "状态", state)];
        ApiPane = 0;
    });

    [RelayCommand]
    private Task ReadApiTime() => ApiOperation("时间读取", async () =>
    {
        string name = ClockAddress();
        ApiCode = $"var read = device.ReadDateTime({ApiLiteral(name)});";
        var time = await industrial.ReadApiClockAsync(name);
        ApiResult = ApiTime = time.ToString(SiemensApi.DateFormat, CultureInfo.InvariantCulture);
        ApiRows = [new(name, "DateTime", ApiResult)];
        ApiHint = "时间读取成功";
        ApiPane = 0;
    });

    [RelayCommand]
    private Task WriteApiTime() => ApiOperation("时间写入", async () =>
    {
        var name = ClockAddress();
        if (!DateTime.TryParse(ApiTime, CultureInfo.CurrentCulture, DateTimeStyles.None, out var time))
            throw new ArgumentException("请输入有效日期和时间，例如 2026-01-02 10:20:30.000。");
        string stamp = time.ToString(SiemensApi.DateFormat, CultureInfo.InvariantCulture);
        ApiCode = $"var time = DateTime.ParseExact(\"{stamp}\",\n    \"{SiemensApi.DateFormat}\", System.Globalization.CultureInfo.InvariantCulture);\nvar write = device.Write({ApiLiteral(name)}, time);";
        await industrial.WriteApiClockAsync(name, time);
        ApiResult = stamp;
        ApiRows = [new(name, "DateTime", stamp)];
        ApiHint = "时间写入成功";
        ApiPane = 0;
    });

    private string ClockAddress()
    {
        var names = SiemensApi.ParseNames(ApiClockName);
        return names.Length == 1 ? names[0] : throw new ArgumentException("时间读写只接受一个变量名。");
    }
}
