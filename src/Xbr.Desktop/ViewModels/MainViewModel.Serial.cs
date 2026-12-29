using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsSerial => Driver?.IsSerial == true || Page.Key is "FormShineInLight" or "FormEcFanMachine" or "FormSerialDebug" or "FormFreedomSerial" or "FormCJT188";
    public bool UsingCom => IsSerial && SerialKindIndex == 0;
    public bool IsFxLinks => Driver?.Form is "FormMelsecLinks" or "FormMelsecLinksOverTcp" or "FormInovanceLinks";
    public bool HasLinkFormat => IsFxLinks || Driver?.Form is "FormMelsec3C" or "FormMelsec4C" or "FormMelsec3COverTcp" or "FormMelsec4COverTcp";
    public bool IsKeyenceSerial => Driver?.Form is "FormKeyenceNanoSerial" or "FormKeyenceNanoSerialOverTcp";
    public string[] FrameFormats => IsFxLinks ? ["1", "4"] : Driver?.Form is "FormMelsec4C" or "FormMelsec4COverTcp" ? ["1", "2", "3", "4", "5"] : ["1", "2", "3", "4"];
    public string[] SerialKinds { get; } = ["串口 COM", "TCP 透传"];
    public string[] DataBitsOptions { get; } = ["5", "6", "7", "8"];
    public string[] StopBitsOptions { get; } = ["1", "1.5", "2"];
    public string[] ParityOptions { get; } = ["无 None", "奇 Odd", "偶 Even", "标记 Mark", "空格 Space"];
    private static readonly string[] ParityKeys = ["None", "Odd", "Even", "Mark", "Space"];
    private static readonly string[] StopBitsKeys = ["One", "OnePointFive", "Two"];
    [ObservableProperty] private string[] serialPorts = [];
    [ObservableProperty] private int serialKindIndex;
    [ObservableProperty] private string serialName = "";
    [ObservableProperty] private string baudRate = "9600";
    [ObservableProperty] private string serialDataBits = "8";
    [ObservableProperty] private int stopBitsIndex;
    [ObservableProperty] private int parityIndex;
    [ObservableProperty] private bool rtsEnable;
    [ObservableProperty] private bool dtrEnable;
    [ObservableProperty] private bool clearBeforeRead;
    [ObservableProperty] private string serialDelay = "0";
    [ObservableProperty] private string frameFormat = "1";
    [ObservableProperty] private string linkWait = "0";
    [ObservableProperty] private bool sumCheck = true;
    [ObservableProperty] private bool useKeyenceStation;

    partial void OnSerialKindIndexChanged(int value) => OnPropertyChanged(nameof(UsingCom));

    private void PopulateSerialPorts()
    {
        try { SerialPorts = SerialSettings.PortNames(); }
        catch (Exception error) { Log(error.Message); }
    }
    [RelayCommand]
    private void RefreshSerialPorts()
    {
        PopulateSerialPorts();
        if (string.IsNullOrEmpty(SerialName)) SerialName = SerialPorts.FirstOrDefault() ?? "";
        Log(SerialPorts.Length > 0 ? $"检测到 {SerialPorts.Length} 个串口" : "未检测到串口。可按 F5 进行本机联调。");
    }

    private void ApplySerial(SerialSettings settings)
    {
        SerialName = settings.Name;
        BaudRate = settings.BaudRate.ToString();
        SerialDataBits = settings.DataBits.ToString();
        StopBitsIndex = Array.IndexOf(StopBitsKeys, settings.StopBits);
        ParityIndex = Array.IndexOf(ParityKeys, settings.Parity);
        RtsEnable = settings.Rts;
        DtrEnable = settings.Dtr;
        ClearBeforeRead = settings.ClearBeforeRead;
        SerialDelay = settings.Delay.ToString();
    }

    private SerialSettings ComSettings()
    {
        if (ParityIndex < 0 || StopBitsIndex < 0) throw new ArgumentException("请选择校验位和停止位。");
        return new(SerialName.Trim(), int.Parse(BaudRate), int.Parse(SerialDataBits),
            StopBitsKeys[StopBitsIndex], ParityKeys[ParityIndex], RtsEnable, DtrEnable, int.Parse(SerialDelay));
    }
}
