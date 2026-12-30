using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    private TraceableDevice TraceDevice => IsIndustrial ? industrial : service;
    public bool HasClientTrace => IsModbus || IsIndustrial && !IsDlt && !IsSiemensApi;
    public string[] TraceDirections { get; } = ["全部", "TX 发送", "RX 接收"];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRawEditor), nameof(ShowClientFrames))]
    private int wireSection;
    public bool ShowRawEditor => !HasClientTrace || WireSection == 1;
    public bool ShowClientFrames => HasClientTrace && WireSection == 0;
    public string TraceEmpty => traceSnapshot?.Total > 0 ? "没有匹配的报文" : TraceRecording ? "等待下一次读写…" : "在本页开启记录，或按 F5 进行本机联调。";
    [ObservableProperty] private bool traceRecording;
    [ObservableProperty] private bool tracePaused;
    [ObservableProperty] private string traceFilter = "";
    [ObservableProperty] private int traceDirection;
    [ObservableProperty] private string traceSummary = "TX  0     RX  0";
    [ObservableProperty] private string traceCount = "0 / 200";
    [ObservableProperty] private ClientFrame[] traceRows = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TraceContent), nameof(TraceTitle), nameof(CanFillTrace), nameof(CanInspectTrace))]
    private ClientFrame? selectedTrace;

    public string TraceContent => SelectedTrace?.Content ?? "";
    public bool CanFillTrace => SelectedTrace?.CanFill == true;
    public string TraceTitle
    {
        get
        {
            if (SelectedTrace == null) return "本页保留最近 200 条，报文日志可同步查看。请勿记录含口令的指令。";
            if (SelectedTrace.Truncated) return $"已截断 · 原长度 {SelectedTrace.Size}，不能填入发送框。";
            if (!SelectedTrace.Binary) return "原库的文本记录包含控制字符标记，仅供查看。";
            if (IsModbus)
            {
                string decoded = ModbusFrameInfo.Describe(TraceContent, SelectedTrace.Direction == "TX");
                if (decoded.Length > 0) return decoded;
            }
            return $"#{SelectedTrace.No}    {SelectedTrace.Time}    {SelectedTrace.Direction}    {SelectedTrace.Size}";
        }
    }

    private long lastTraceRevision = -1;
    private FrameSnapshot? traceSnapshot;

    partial void OnWireSectionChanged(int value) { if (value == 0) RefreshClientDisplay(); }
    partial void OnTraceRecordingChanged(bool value) => OnPropertyChanged(nameof(TraceEmpty));
    partial void OnTracePausedChanged(bool value)
    {
        if (!value)
        {
            lastTraceRevision = -1;
            RefreshClientDisplay();
        }
    }
    partial void OnTraceFilterChanged(string value) => ApplyTraceFilter();
    partial void OnTraceDirectionChanged(int value) => ApplyTraceFilter();

    [RelayCommand]
    private void ShowClientTrace()
    {
        WireSection = 0;
        SelectedTab = 5;
        RefreshClientDisplay();
    }
    [RelayCommand]
    private Task ToggleTrace() => Run(async () =>
    {
        if (!HasClientTrace) return;
        await SetTrace(!TraceRecording);
        Log(TraceRecording ? "客户端报文记录已开启，按 Ctrl+L 查看报文日志。" : "客户端报文记录已停止。");
    });
    private async Task SetTrace(bool record)
    {
        await TraceDevice.SetTraceAsync(record);
        TraceRecording = TraceDevice.Traffic.Recording;
        RefreshClientDisplay();
    }

    [RelayCommand]
    private void ClearTrace()
    {
        TraceDevice.Traffic.Clear();
        TracePaused = false;
        lastTraceRevision = -1;
        RefreshClientDisplay();
    }
    [RelayCommand]
    private void FillTrace()
    {
        if (SelectedTrace is not { CanFill: true } frame) return;
        RawHex = frame.Content;
        CoreMessage = false;
        WireSection = 1;
        Log($"已填入 #{frame.No} 的完整发送帧。发送前请核对目标、地址及数据。");
    }

    public void RefreshClientDisplay()
    {
        if (!HasClientTrace || closing || TracePaused) return;
        var trace = TraceDevice.Traffic;
        if (trace.Revision == lastTraceRevision) return;
        traceSnapshot = trace.Snapshot();
        lastTraceRevision = traceSnapshot.Revision;
        TraceSummary = $"TX  {traceSnapshot.Tx:N0}     RX  {traceSnapshot.Rx:N0}" +
            (traceSnapshot.Dropped > 0 ? $"    丢弃 {traceSnapshot.Dropped:N0}" : "");
        ApplyTraceFilter();
    }

    private void ApplyTraceFilter()
    {
        if (traceSnapshot == null) return;
        string q = TraceFilter.Trim();
        string dir = TraceDirection switch { 1 => "TX", 2 => "RX", _ => "" };
        var selected = SelectedTrace;
        bool follow = selected == null || selected == TraceRows.FirstOrDefault();
        var entries = traceSnapshot.Items.Where(f =>
            (dir.Length == 0 || f.Direction == dir) &&
            (q.Length == 0 || f.Content.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             f.Time.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             IsModbus && f.Binary && ModbusFrameInfo.Describe(f.Content, f.Direction == "TX").Contains(q, StringComparison.OrdinalIgnoreCase))).ToArray();
        TraceRows = entries;
        OnPropertyChanged(nameof(TraceEmpty));
        TraceCount = $"{entries.Length} / {ClientTraffic.MaxRecords}";
        SelectedTrace = !follow && selected != null && entries.Contains(selected) ? selected : entries.FirstOrDefault();
    }

    private void ResetTraceAfterConnect()
    {
        TracePaused = false;
        TraceFilter = "";
        TraceDirection = 0;
        lastTraceRevision = -1;
        RefreshClientDisplay();
    }
}
