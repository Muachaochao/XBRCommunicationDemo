using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private InstrumentClient? instrument;
    private CjtMeterService Cjt => (CjtMeterService)instrument!;
    private CjtMeterSimulator? cjtServer;
    private CancellationTokenSource? cjtScan;
    public bool IsCjt => CjtMeterService.Title(Page.Key) != null;
    public bool HasMeterId => IsDlt || IsCjt;
    public int MeterIdLength => IsCjt ? 14 : 12;
    public bool HasValueWrite => !IsCjt && !IsFreedom;
    public bool SupportsCjtMatch => Page.Key == "FormCJT188OverTcp";

    [ObservableProperty] private string cjtType = "19";
    [ObservableProperty] private bool cjtMatch;
    [ObservableProperty] private string cjtNextStation = "";
    [ObservableProperty] private string cjtCurrent = "1234.56";
    [ObservableProperty] private string cjtPrevious = "1200.00";
    [ObservableProperty] private string cjtDataInfo = "17 项数据标识，27 行结果";
    [ObservableProperty] private string cjtSampleInfo = "本机示例水表 · 仅监听 127.0.0.1";
    [ObservableProperty] private string cjtFrames = "";
    [ObservableProperty] private string cjtCode = "";
    [ObservableProperty] private bool cjtScanning;
    [ObservableProperty] private CjtEntry[] cjtRows = [];

    private void InitializeCjt()
    {
        instrument = new CjtMeterService();
        Host = "127.0.0.1";
        Port = ServerPort = "6000";
        Station = ServerStation = CjtMeterSimulator.ExampleStation;
        MeterFe = !IsSerial;
        Address = BatchAddress = MeterIdentifiers = "90-1F";
        DataType = "Double";
        Length = "1";
        CoreMessage = false;
        RawHex = "";
        if (IsSerial)
        {
            PopulateSerialPorts();
            ApplySerial(SerialSettings.Defaults(Page.Key, SerialPorts.FirstOrDefault() ?? ""));
        }
        InitializeExamples();
    }

    private CjtOptions WaterOptions()
    {
        CjtMeterService.ValidateStation(Station);
        if (CjtType.Length != 2 || !byte.TryParse(CjtType, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte type))
            throw new FormatException("表类型需要两个十六进制字符。");
        return new(Station, type, MeterFe, CjtMatch);
    }
    private void StartCjtServer(int port)
    {
        if (cjtServer != null) throw new InvalidOperationException("模拟表已启动。");
        var options = WaterOptions();
        LoopbackOnly = true;
        ValidateFlow(out var current, out var previous);
        cjtServer = new(port, ServerStation, options.Instrument);
        cjtServer.SetFlow(current, previous);
        RefreshCjtFrames();
    }
    private async Task StopCjtServerAsync()
    {
        if (cjtServer != null) await cjtServer.DisposeAsync();
        cjtServer = null;
        RefreshCjtFrames();
    }

    private void ValidateFlow(out decimal current, out decimal previous)
    {
        current = decimal.Parse(CjtCurrent, CultureInfo.InvariantCulture);
        previous = decimal.Parse(CjtPrevious, CultureInfo.InvariantCulture);
        if (new[] { current, previous }.Any(n => n < 0 || n > 999999.99m || decimal.Round(n, 2) != n))
            throw new ArgumentException("流量范围 0 至 999999.99，最多两位小数。");
    }

    [RelayCommand]
    private Task SetFlow() => Run(() =>
    {
        ValidateFlow(out var a, out var b);
        (cjtServer ?? throw new InvalidOperationException("请先启动模拟表。")).SetFlow(a, b);
        Log("已更新模拟流量，请读取确认。");
        return Task.CompletedTask;
    });

    [RelayCommand]
    private void RefreshCjtFrames()
    {
        var host = cjtServer?.Host;
        if (host == null) { CjtSampleInfo = "本机示例水表 · 仅监听 127.0.0.1"; CjtFrames = ""; return; }
        CjtSampleInfo = $"表地址 {cjtServer!.Station}   ·   {host.ClientCount} 个客户端   ·   {host.Requests} 次请求";
        CjtFrames = host.Requests > 0
            ? $"RX  {FrameCodec.Decode(host.LastRequest, "Hex")}\nTX  {FrameCodec.Decode(host.LastResponse, "Hex")}" : "";
    }

    private async Task StartCjtDemo()
    {
        try
        {
            await StartDemoServer();
            UseSimulatorAsClient();
            await ConnectCore();
            Result = await ReadDevice("90-1F", "Double", 1, null);
            var row = new TagRow { Name = "当前累计流量", Address = "90-1F", DataTypeCode = "double", IsPlotted = true, Unit = "m³" };
            TrackRow(row); Tags.Add(row); SelectedTag = row;
            await SampleTableAsync(CancellationToken.None);
            await ReadCjtCore();
            if (CjtRows.Length != 27 || CjtRows.Any(r => r.Status != "成功") || row.Value != Result)
                throw new InvalidOperationException("模拟表读取不一致。");
            SelectedTab = 13;
            Log("CJ/T 188 本机联调 · " + CjtDataInfo);
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }

    private async Task ReadCjtCore()
    {
        using var stop = new CancellationTokenSource();
        cjtScan = stop; CjtScanning = true;
        try
        {
            CjtRows = await Cjt.ReadListAsync(stop.Token);
            int failures = CjtRows.Count(row => row.Status != "成功");
            CjtDataInfo = $"{CjtRows.Length} 行   ·   {CjtRows.Length - failures} 成功   ·   {failures} 失败";
            HasError = failures != 0;
            Log(CjtDataInfo);
            RefreshCjtFrames();
        }
        catch (OperationCanceledException) { Log("已停止抄表，保留上一轮结果。"); }
        finally { cjtScan = null; CjtScanning = false; }
    }
    [RelayCommand] private Task ReadCjtList() => Run(ReadCjtCore);
    [RelayCommand] private void CancelCjtList() => cjtScan?.Cancel();

    [RelayCommand]
    private Task CjtAction(string operation) => Run(async () =>
    {
        switch (operation)
        {
            case "wake":
                await Cjt.WakeAsync();
                CjtCode = "var result = cjt.ActiveDeveice();";
                MeterResponse = "已发送唤醒字节 FE FE";
                break;
            case "station":
                MeterAddressResult = Station = await Cjt.ReadAddressAsync();
                CjtCode = "var address = cjt.ReadAddress();";
                MeterResponse = "表地址   " + MeterAddressResult;
                break;
            case "assign":
                string station = CjtNextStation;
                MeterAddressResult = Station = await Cjt.WriteAddressAsync(station);
                CjtCode = $"var reply = cjt.WriteAddress({JsonSerializer.Serialize(station)});\nvar verify = cjt.ReadAddress();";
                MeterResponse = "表地址已写入并回读   " + MeterAddressResult;
                if (cjtServer != null) ServerStation = cjtServer.Station;
                break;
            case "single":
                string id = MeterIdentifiers;
                MeterResponse = string.Join(Environment.NewLine, await Cjt.ReadItemsAsync(id));
                CjtCode = $"var values = cjt.ReadStringArray({JsonSerializer.Serialize(id)});";
                break;
            default: throw new ArgumentException("未知抄表操作。");
        }
        RefreshCjtFrames();
        Log(MeterResponse.Split('\n')[0]);
    });
}
