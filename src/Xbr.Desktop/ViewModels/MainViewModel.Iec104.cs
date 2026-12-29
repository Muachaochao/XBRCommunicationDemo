using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsIec => Page.Key is "FormIEC104" or "FormIEC104Server";
    private Iec104Service? iec;
    private Iec104Service Iec => iec ?? throw new InvalidOperationException("请打开 IEC 104 页面。");
    public string[] IecCalls { get; } = ["响应总召唤", "定时总召唤", "越限总召唤", "累计量总召唤"];
    public string[] IecCommands { get; } = ["45 单点遥控", "46 双点遥控", "47 升降遥控", "48 归一化设定值", "49 标度化设定值", "50 短浮点设定值", "51 32 位比特串"];
    public string[] IecCauses { get; } = ["1 周期扫描", "2 背景扫描", "3 突发", "4 初始化", "5 请求", "6 激活", "7 激活确认", "8 停止激活", "9 停止激活确认", "10 激活终止"];
    public bool ShowIecData => IecTab is 0 or 1;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(ShowIecData))] private int iecTab;
    [ObservableProperty] private int iecKind;
    [ObservableProperty] private int iecMode;
    [ObservableProperty] private int iecWriteType;
    [ObservableProperty] private int iecCause = 5;
    [ObservableProperty] private string iecCount = "100";
    [ObservableProperty] private string iecAddress = "1";
    [ObservableProperty] private string iecValue = "1";
    [ObservableProperty] private string iecFilter = "";
    [ObservableProperty] private bool iecPaused;
    [ObservableProperty] private string iecSummary = "尚未收到数据";
    [ObservableProperty] private string iecStats = "";
    [ObservableProperty] private string iecAsdu = "64 01 06 00 01 00 00 00 00 14";
    [ObservableProperty] private IecPoint[] iecRows = [];
    [ObservableProperty] private IecPoint? selectedIecPoint;
    [ObservableProperty] private IecFrame[] iecRecords = [];
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IecHex))] private IecFrame? selectedIecRecord;
    public string IecHex => SelectedIecRecord?.Hex ?? "";
    private long iecRevision = -1;
    public int IecTotal => Iec.Status.Points;
    public int IecComplete => Iec.Status.Completed;

    private void InitializeIec()
    {
        iec = new();
        Port = ServerPort = "2404";
        Station = ServerStation = "1";
        IecTab = Page.IsServer ? 1 : 0;
    }

    partial void OnIecTabChanged(int value)
    {
        if (iec == null) return;
        SelectedTab = value == 1 ? ServerTab : 0;
        RefreshIec(true);
    }
    partial void OnIecKindChanged(int value) => RefreshIec(true);
    partial void OnIecFilterChanged(string value) => RefreshIec(true);
    partial void OnIecPausedChanged(bool value) { if (!value) RefreshIec(true); }
    partial void OnSelectedIecPointChanged(IecPoint? value)
    {
        if (value != null) IecAddress = value.Address.ToString();
    }

    public void RefreshIec(bool force = false)
    {
        if (iec == null || closing || IecKind is < 0 or > 5 || !force && IecPaused) return;
        var current = iec.Status;
        IecSummary = current.Error.Length > 0 ? current.Error :
            $"总召完成 {current.Completed} 次   ·   {current.Points:N0} 个点   ·   收到 {current.Received:N0} 帧   ·   本地在线 {current.Peers}";
        if (!force && iecRevision == current.Revision) return;
        iecRevision = current.Revision;
        if (IecTab == 3)
        {
            var selected = SelectedIecRecord;
            IecRecords = iec.Frames();
            SelectedIecRecord = selected != null && IecRecords.Contains(selected) ? selected : IecRecords.FirstOrDefault();
        }
        if (IecTab is 0 or 1)
        {
            var selection = SelectedIecPoint;
            var source = IecTab == 1 ? iec.ServerPoints(IecKind) : iec.Points(IecKind);
            var filter = IecFilter.Trim();
            IecRows = filter.Length == 0 ? source : source.Where(p => p.Address.ToString().Contains(filter)).ToArray();
            IecStats = $"{Iec104Service.Kinds[IecKind]}   {IecRows.Length:N0} / {source.Length:N0}";
            if (selection != null)
                SelectedIecPoint = IecRows.FirstOrDefault(p => p.Address == selection.Address && p.Station == selection.Station);
        }
    }

    [RelayCommand]
    private Task Interrogate() => Run(async () =>
    {
        await Iec.InterrogateAsync(IecMode);
        Log($"已发送{IecCalls[IecMode]}，等待数据上送。");
    });

    [RelayCommand]
    private Task SendIecU(string function) => Run(async () =>
    {
        await Iec.SendUAsync(Convert.ToByte(function, 16));
        Log($"已发送 U 帧 0x{function}");
    });

    [RelayCommand]
    private Task SendIecAsdu() => Run(async () =>
    {
        await Iec.SendIAsync(IecAsdu);
        Log("已发送 ASDU");
    });

    [RelayCommand]
    private Task SetIecPoint() => Run(async () =>
    {
        await Iec.SetPointAsync(IecKind, int.Parse(IecAddress), IecValue);
        RefreshIec(true);
        Log($"模拟站 {Iec104Service.Kinds[IecKind]} · {IecAddress} → {IecValue}");
    });

    [RelayCommand]
    private Task SendIecControl() => Run(async () =>
    {
        await Iec.SendControlAsync(checked((byte)(IecWriteType + 45)), checked((ushort)(IecCause + 1)),
            ushort.Parse(IecAddress), IecValue);
        Log($"已发送 {IecCommands[IecWriteType]} · IOA {IecAddress}，请核对站点反馈。");
    });

    [RelayCommand] private void ClearIecFrames() { Iec.ClearFrames(); RefreshIec(true); }

    private async Task StartIecDemo()
    {
        LoopbackOnly = true;
        try
        {
            await StartDemoServer();
            UseSimulatorAsClient();
            var sample = new[] { "1", "2", "245", "-15", "23.5", "4095" };
            for (int i = 0; i < sample.Length; i++) await Iec.SetPointAsync(i, 1, sample[i]);
            await Iec.SetPointAsync(4, 2, "19.75");
            await ConnectCore();
            await Iec.InterrogateAsync();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Iec.Status.Completed == 0 && !closing && DateTime.UtcNow < deadline) await Task.Delay(30);
            if (Iec.Status.Error.Length > 0) throw new InvalidOperationException(Iec.Status.Error);
            if (Iec.Status.Completed == 0) throw new TimeoutException("未收到总召结束帧。");
            IecKind = 4;
            IecValue = "23.5";
            IecWriteType = 5;
            RefreshIec(true);
            Log($"本机总召完成，收到 {IecTotal} 个点值。");
        }
        catch
        {
            await DisconnectCore();
            await StopSimulatorAsync();
            throw;
        }
    }
}
