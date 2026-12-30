using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMemory), nameof(ShowSimulations), nameof(ShowFrames), nameof(ShowApiCalls), nameof(ShowServerPeers), nameof(ShowServiceLog))]
    private int serverPane;
    public bool ShowMemory => ServerPane == 0;
    public bool ShowSimulations => ServerPane == 1;
    public bool ShowFrames => ServerPane == 2 && !IsSiemensApi;
    public bool ShowApiCalls => ServerPane == 2 && IsSiemensApi;
    public bool ShowServerPeers => ServerPane == 3;
    public bool ShowServiceLog => ServerPane == 4;

    [ObservableProperty] private string trafficSummary = "RX  0 帧  /  0 B      TX  0 帧  /  0 B";
    [ObservableProperty] private string peerCount = "TCP 在线  0";
    [ObservableProperty] private string frameCount = "0 / 200";
    [ObservableProperty] private bool recordFrames;
    [ObservableProperty] private bool pauseFrames;
    [ObservableProperty] private ServerPeer[] serverPeers = [];
    [ObservableProperty] private ServerFrame[] serverFrames = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedFrameHex), nameof(SelectedFrameHint), nameof(CanInspectServer))]
    private ServerFrame? selectedFrame;
    public string SelectedFrameHex => SelectedFrame?.Hex ?? "";
    public string SelectedFrameHint => SelectedFrame == null ? "选中报文查看十六进制数据" :
        $"#{SelectedFrame.Sequence}   {SelectedFrame.Time}   {SelectedFrame.Direction}   {SelectedFrame.Length:N0} B" +
        (SelectedFrame.Truncated ? $"   仅记录前 {ServerTraffic.MaxBytes:N0} B" : IsModbus && !ServerRtuOverTcp ? "    " + ModbusFrameInfo.Describe(SelectedFrame.Hex, SelectedFrame.IsReceive) : "");
    private ServerTraffic? activeTraffic;
    private long displayedRevision = -1;

    partial void OnServerPaneChanged(int value) => RefreshServerDisplay();
    partial void OnRecordFramesChanged(bool value) => simulationServer.Traffic.Recording = value;
    partial void OnPauseFramesChanged(bool value) { if (!value) RefreshServerDisplay(); }

    [RelayCommand]
    private void ClearServerFrames()
    {
        simulationServer.Traffic.ClearFrames();
        ServerFrames = [];
        SelectedFrame = null;
        RefreshServerDisplay();
    }

    // Only the visible service tab schedules a refresh. Packets never post individual UI jobs.
    public void RefreshServerDisplay()
    {
        if (closing) return;
        var source = simulationServer.Traffic;
        if (source != activeTraffic)
        {
            activeTraffic = source;
            displayedRevision = -1;
            ServerFrames = [];
            SelectedFrame = null;
            RecordFrames = source.Recording;
            PauseFrames = false;
        }
        var counters = source.Counters;
        TrafficSummary = counters.Summary;
        FrameCount = $"{counters.Buffered} / {ServerTraffic.MaxFrames}";
        var peers = source.Peers();
        PeerCount = $"TCP 在线  {peers.Length}";
        if (!peers.SequenceEqual(ServerPeers)) ServerPeers = peers;
        if (ShowApiCalls && !PauseFrames && displayedRevision != counters.Revision)
        {
            ApiCalls = simulationServer.SiemensApiHistory;
            displayedRevision = counters.Revision;
        }
        if (!ShowFrames || PauseFrames || displayedRevision == counters.Revision) return;
        var selection = SelectedFrame;
        var rows = source.Frames();
        ServerFrames = rows;
        SelectedFrame = selection != null && rows.Contains(selection) ? selection : rows.FirstOrDefault();
        displayedRevision = counters.Revision;
    }
}
