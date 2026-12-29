using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Text.Json;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private FreedomService? freedom;
    public bool IsFreedom => FreedomService.Title(Page.Key) != null;
    public bool CanWriteBatch => HasValueWrite && !IsDlt;
    public string TableInstructions => IsCjt ? "点表仅读取。双击当前值可将数据标识填回读写页。" : IsFreedom
        ? "点表地址为完整读取报文。双击当前值可填回读取框，写入请在读写页单独编辑报文。"
        : "双击当前值可写入并回读。长度留空读标量，正数读数组。字符串长度按协议单位填写。";
    public string ReadAddressTitle => IsFreedom ? "读取报文 · Hex" : "读取地址";
    public string FreeTxPreview
    {
        get
        {
            if (!IsFreedom || string.IsNullOrWhiteSpace(WriteAddress)) return "输入完整的写入请求。";
            try { var request = FreedomService.Parse(WriteAddress); return $"发送 {request.Data.Length} B    {FrameCodec.Decode(request.Data, "Hex")}"; }
            catch (Exception ex) { return ex.Message; }
        }
    }

    [ObservableProperty] private string freeResponse = "";
    [ObservableProperty] private string freeCode = "";
    [ObservableProperty] private string freeInfo = "";

    private void InitializeFreedom()
    {
        freedom = new();
        Port = ServerPort = "6000";
        if (Page.Key == "FormFreedomTcpNet") ConnectTimeout = "3000";
        FormatIndex = 3;
        StringReverse = false;
        CoreMessage = false;
        ServerFormatIndex = 0;
        Address = WriteAddress = BatchAddress = RawHex = "";
        SeparateWriteAddress = true;
        DataType = "Hex";
        LocalAddress = "0";
        if (IsUdp) ServerTransportIndex = 1;
        if (IsSerial)
        {
            PopulateSerialPorts();
            ApplySerial(SerialSettings.Defaults(Page.Key, SerialPorts.FirstOrDefault() ?? ""));
        }
        InitializeExamples();
        SimulationRows.Add(new() { Name = "寄存器 0", Address = "0", TimeMilliseconds = "500", Expression = "(short)(x % 1000)", Mark = "Int16" });
    }

    private PlcOptions DeviceChannelOptions() => new()
    {
        DataFormat = FormatIndex,
        StringReverse = StringReverse,
        Serial = UsingCom ? ComSettings() : null,
        ConnectTimeout = int.Parse(ConnectTimeout),
        ReceiveTimeout = int.Parse(ReceiveTimeout)
    };

    [RelayCommand]
    private void FillFreedom()
    {
        if (!IsConnected) FormatIndex = 0;
        Address = BatchAddress = FreedomService.ReadRegister;
        WriteAddress = FreedomService.WriteRegister;
        RawHex = Address.Split(';')[1];
        DataType = "UInt16";
        Length = "1";
        Log(FormatIndex == 0 ? "已填入 Modbus 读写示例，尚未发送。字节序 ABCD。" : "示例使用 ABCD，请断开连接后更改字节序。");
    }

    private void CaptureFreedom(FreedomExchange exchange, bool write, string address, string type = "Hex", ushort count = 1, string? encoding = null)
    {
        FreeResponse = exchange.Response;
        FreeInfo = $"{exchange.Response.Split(' ').Length} B  ·  跳过 {exchange.Skip} B  ·  {Formats[FormatIndex]}";
        var literal = JsonSerializer.Serialize(address);
        string method = type == "Hex" ? "Read" : "Read" + type;
        string extra = type == "String" ? ", " + (encoding switch
        {
            "Unicode-big" => "System.Text.Encoding.BigEndianUnicode",
            "GB2312" or "ANSI" => $"System.Text.Encoding.GetEncoding({MonitoredDevice.GetEncoding(encoding).CodePage})",
            _ => "System.Text.Encoding." + (encoding ?? "UTF8")
        }) : "";
        string prefix = type == "String" && encoding is "GB2312" or "ANSI"
            ? "System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);\n" : "";
        FreeCode = prefix + "// device 为已连接的 " + Page.Key[4..] + "\n" +
            $"device.ByteTransform = new HslCommunication.Core.RegularByteTransform(HslCommunication.Core.DataFormat.{Formats[FormatIndex]});\n" +
            $"device.ByteTransform.IsStringReverseByteWord = {(StringReverse ? "true" : "false")};\n" +
            (write ? $"var reply = device.Write({literal}, System.Array.Empty<byte>());" :
            $"var reply = device.{method}({literal}, {count}{extra});");
    }

    private async Task StartFreedomDemo()
    {
        LoopbackOnly = true;
        ServerTransportIndex = IsUdp ? 1 : 0;
        try
        {
            await StartDemoServer();
            UseSimulatorAsClient();
            FillFreedom();
            FormatIndex = 0;
            await simulationServer.WriteLocalAsync("0", "UInt16", "123");
            await simulationServer.WriteLocalAsync("1", "UInt16", "456");
            await ConnectCore();
            Result = await ReadDevice(Address, DataType, 1, null);
            if (Result != "123") throw new InvalidOperationException("自由协议读取结果不符。");
            RememberAddress(Address);
            var tag = new TagRow { Name = "保持寄存器 0", Address = Address, DataTypeCode = "ushort", IsPlotted = true };
            TrackRow(tag); Tags.Add(tag); SelectedTag = tag;
            await SampleTableAsync(CancellationToken.None);
            if (tag.Value != "123") throw new InvalidOperationException("自由协议点表回读不一致。");
            Log("本机 Modbus 示例 · 寄存器 0 读回 123，发送写入报文可设为 456。");
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }
}
