using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed partial class InitialPoint(int index, TagRow source, TagDefinition settings) : ObservableObject
{
    public int Index { get; } = index;
    internal TagRow Source { get; } = source;
    internal TagDefinition Settings { get; } = settings;
    public string Name => string.IsNullOrWhiteSpace(Settings.Name) ? Settings.Address : Settings.Name;
    public string Address => Settings.Address;
    public string DataType => Settings.DataTypeCode + (Settings.Length >= 0 ? $"[{Settings.Length}]" : "");
    public string Initial => Settings.DefaultValue;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Tone))] private string state = "待确认";
    public TKCode.Arc.BadgeTone Tone => State switch
    {
        "已写入" => TKCode.Arc.BadgeTone.Success,
        "失败" => TKCode.Arc.BadgeTone.Danger,
        "写入中" => TKCode.Arc.BadgeTone.Info,
        _ => TKCode.Arc.BadgeTone.Neutral
    };
}

public partial class MainViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TableOverlay), nameof(CanEditTable))]
    private bool initialReview;
    [ObservableProperty] private bool initialFinished;
    [ObservableProperty] private string initialTarget = "";
    [ObservableProperty] private string initialSummary = "";
    [ObservableProperty] private string initialTitle = "";
    [ObservableProperty] private InitialPoint[] initialPoints = [];
    private int connectionGeneration;
    private int confirmedGeneration;
    public bool TableOverlay => SheetOpen || InitialReview || Inspection != null;

    [RelayCommand]
    private void PreviewInitial()
    {
        if (!CanOperate || TableOverlay || !HasValueWrite) return;
        try
        {
            var rows = Tags.Select((tag, i) => (tag, i)).Where(p => !string.IsNullOrWhiteSpace(p.tag.Address) &&
                !string.IsNullOrEmpty(p.tag.DefaultValue)).Select(p => new InitialPoint(p.i + 1, p.tag, p.tag.Definition())).ToArray();
            if (rows.Length == 0) { Log("请先填写地址和初始值。"); return; }
            if (rows.Length > PointImport.Limit) throw new ArgumentException("点位超过 200 项。");
            initialStop = false;
            InitialPoints = rows;
            InitialTitle = $"写入 {rows.Length} 项初始值";
            InitialTarget = $"{DeviceTitle}  ·  {Status}" + (HasStation ? $"  ·  站号 {Station}" : "");
            confirmedGeneration = connectionGeneration;
            InitialFinished = false;
            InitialSummary = $"将按表格顺序覆盖设备数据，跳过 {Tags.Count - rows.Length} 行。首个错误后停止，已完成的写入不会自动撤销。";
            InitialReview = true;
            HasError = false;
        }
        catch (Exception ex) { ReportSheetError(ex); }
    }
    private bool initialStop;

    [RelayCommand]
    private void CancelInitial()
    {
        if (!InitialReview) return;
        if (IsBusy)
        {
            initialStop = true;
            InitialSummary = "正在等待当前请求结束，后续点位将跳过。";
            return;
        }
        InitialReview = false;
        InitialPoints = [];
    }

    [RelayCommand]
    private async Task WriteInitial()
    {
        if (!CanOperate || !HasValueWrite || !InitialReview || InitialFinished || InitialPoints.Length == 0) return;
        await Run(async () =>
        {
            int done = 0;
            InitialPoint? active = null;
            try
            {
                if (confirmedGeneration != connectionGeneration || InitialPoints.Any(p =>
                    Tags.ElementAtOrDefault(p.Index - 1) != p.Source || p.Source.Definition() != p.Settings))
                    throw new InvalidOperationException("连接或点位已变化，请返回核对后重新确认。");
                foreach (var item in InitialPoints)
                {
                    if (initialStop || closing || !IsConnected || confirmedGeneration != connectionGeneration)
                        throw new InvalidOperationException("已停止后续写入。");
                    active = item;
                    item.State = "写入中";
                    InitialSummary = $"已完成 {done} / {InitialPoints.Length} 项，正在写入 {item.Address}";
                    await Monitor.WriteTableCellAsync(item.Settings, item.Initial);
                    item.State = "已写入";
                    // A write acknowledgement is not a fresh sample.
                    item.Source.Value = "";
                    item.Source.LastUpdated = "";
                    item.Source.Error = "";
                    done++;
                    active = null;
                }
                InitialSummary = $"已写入 {done} 项。返回点表后点击“读取一轮”核对当前值。";
                TableStatus = $"已写入 {done} 项初始值";
            }
            catch (Exception ex)
            {
                HasError = true;
                if (active != null)
                {
                    active.State = "失败";
                    active.Source.Error = ex.Message;
                }
                var detail = active == null ? "" : $"第 {active.Index} 行 {active.Name}（{active.Address}）";
                InitialSummary = $"已写入 {done} / {InitialPoints.Length} 项。{detail} {ex.Message}";
            }
            finally
            {
                foreach (var item in InitialPoints.Where(item => item.State == "待确认")) item.State = "未执行";
                InitialFinished = true;
                Log(InitialSummary);
            }
        });
    }
}
