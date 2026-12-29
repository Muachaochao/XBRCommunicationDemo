using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed record ReaderHistory(string Time, string Operation, string Display, string Duration);

public partial class MainViewModel
{
    public bool IsReader => ReaderService.Title(Page.Key) != null;
    public bool IsDlSensor => Page.Key == "FormKeyenceDLEN1";
    public string ReaderTerminator => IsDlSensor ? "CR LF" : "CR";
    public string ReaderTip => IsDlSensor ? "用英文逗号或空格分隔字段，发送时自动补齐 CR LF。" : "输入一行命令，发送时自动补齐 CR。";
    public string ReaderSampleLabel => IsDlSensor ? "ID 00  ·  数据编号 000" : "下一次读取的条码";
    public string ReaderDefault => IsDlSensor ? "SR,00,000" : "KEYENCE";

    private ReaderService? scanner;
    private ReaderService Scanner => scanner ??= new();
    public ObservableCollection<ReaderHistory> ReaderHistoryRows { get; } = [];
    [ObservableProperty] private int readerTab;
    [ObservableProperty] private string readerInput = "";
    [ObservableProperty] private string readerSample = "";
    [ObservableProperty] private string readerCode = "";
    [ObservableProperty] private string readerDuration = "—";
    [ObservableProperty] private string readerOperation = "等待命令";
    public bool ReaderTiles => ReaderValues.Length is > 1 and <= 5;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReaderTiles))] private ReaderField[] readerValues = [];
    [ObservableProperty] private ClientFrame[] readerFrames = [];
    [ObservableProperty] private ReaderExchange[] readerExchanges = [];
    [ObservableProperty] private string readerStateLabel = "等待服务启动";
    [ObservableProperty] private string readerTrafficLabel = "尚无记录";
    private long readerRevision = -1;
    private long readerExchangeCount = -1;
    public string ReaderFile => IsDlSensor ? "DL-EN1.cs" : "SR2000.cs";

    private void InitializeReader()
    {
        Port = ServerPort = "7000";
        ReaderSample = IsDlSensor ? "+0012345" : "XBR260001";
        ReaderInput = ReaderDefault;
        ReaderCode = ReaderSnippet(IsDlSensor ? "var result = keyence.ReadByCommand(new[] { \"SR\", \"00\", \"000\" });" :
            "var result = keyence.ReadBarcode();");
    }

    private string ReaderSnippet(string operation)
    {
        var type = IsDlSensor ? "KeyenceDLEN1" : "KeyenceSR2000SeriesTcp";
        var address = System.Text.Json.JsonSerializer.Serialize(Host);
        var port = ushort.TryParse(Port, out var p) && p > 0 ? p : 7000;
        return "using HslCommunication.Profinet.Keyence;\n\n" +
            $"var keyence = new {type}({address}, {port});\n" +
            "var connection = keyence.ConnectServer();\nif (connection.IsSuccess)\n{\n" +
            "    try\n    {\n        " + operation + "\n    }\n" +
            "    finally { keyence.ConnectClose(); }\n}";
    }

    private async Task ConnectReader()
    {
        await Scanner.ConnectAsync(IsDlSensor, Host, int.Parse(Port), int.Parse(ConnectTimeout), int.Parse(ReceiveTimeout));
        ReaderHistoryRows.Clear();
        ReaderOperation = "等待命令";
        ReaderDuration = "—";
        ReaderValues = [];
        Result = "等待读取";
        RefreshReader();
    }

    [RelayCommand]
    private Task ExecuteReader(string name) =>
        CanOperate ? Run(() => SendReader(Enum.Parse<ReaderAction>(name))) : Task.CompletedTask;

    private async Task SendReader(ReaderAction action)
    {
        try
        {
            var reply = await Scanner.ExecuteAsync(action, ReaderInput);
            ReaderDuration = $"{reply.Milliseconds:F1} ms";
            ReaderValues = reply.Fields;
            ReaderOperation = reply.Operation;
            ReaderCode = ReaderSnippet(reply.Example);
            Result = reply.Display;
            var display = string.Join("   ", reply.Display.Split(Environment.NewLine));
            ReaderHistoryRows.Insert(0, new(DateTime.Now.ToString("HH:mm:ss.fff"), reply.Operation, display, ReaderDuration));
            if (ReaderHistoryRows.Count > 200) ReaderHistoryRows.RemoveAt(200);
            Log($"{reply.Operation}  ·  {display}  ·  {ReaderDuration}");
        }
        catch
        {
            ReaderOperation = "命令失败";
            ReaderDuration = "—";
            ReaderValues = [];
            throw;
        }
        finally { RefreshReader(); }
    }

    [RelayCommand]
    private void ClearReader()
    {
        ReaderHistoryRows.Clear();
        ReaderValues = [];
        ReaderOperation = "等待命令";
        ReaderDuration = "—";
        Result = "等待读取";
        Scanner.Traffic.Clear();
        RefreshReader();
    }

    public void RefreshReader()
    {
        if (scanner == null) return;
        if (readerRevision != Scanner.Traffic.Revision)
        {
            var data = Scanner.Traffic.Snapshot();
            readerRevision = data.Revision;
            ReaderFrames = data.Items;
            ReaderTrafficLabel = $"发送 {data.Tx}   接收 {data.Rx}   ·   显示 {data.Items.Length} 帧";
        }
        var state = Scanner.Simulator.Snapshot();
        if (readerExchangeCount != state.Count)
        {
            readerExchangeCount = state.Count;
            ReaderExchanges = state.Exchanges.Reverse().ToArray();
        }
        string info = IsDlSensor ? $"00,000 = {state.SensorValue}" :
            $"扫码 {state.Scans} 次    ·    指示灯{(state.Light ? "开" : "关")}    ·    {(state.Locked ? "已锁定" : "未锁定")}";
        ReaderStateLabel = !IsServerRunning ? "等待服务启动" : $"{state.Clients} 个连接    ·    {info}";
    }

    [RelayCommand]
    private void SetReaderSample()
    {
        try
        {
            ApplyReaderSample();
            HasError = false;
            RefreshReader();
            Log("已更新本机模拟数据。");
        }
        catch (Exception ex) { HasError = true; Log(ex.Message); }
    }

    private void ApplyReaderSample() => Scanner.Simulator.Configure(IsDlSensor ? "XBR260001" : ReaderSample,
        IsDlSensor ? ReaderSample : "+0012345");

    private async Task StartReaderServer(int port)
    {
        LoopbackOnly = true;
        ServerTransportIndex = 0;
        ReaderSimulator.Validate(IsDlSensor ? "XBR260001" : ReaderSample, IsDlSensor ? ReaderSample : "+0012345");
        await Scanner.Simulator.StartAsync(IsDlSensor, port);
        ApplyReaderSample();
        readerExchangeCount = -1;
    }

    private async Task StartReaderDemo()
    {
        await StartDemoServer();
        try
        {
            UseSimulatorAsClient();
            await ConnectCore();
            await SendReader(IsDlSensor ? ReaderAction.Custom : ReaderAction.Scan);
        }
        catch
        {
            await DisconnectCore();
            await StopSimulatorAsync();
            throw;
        }
    }
}
