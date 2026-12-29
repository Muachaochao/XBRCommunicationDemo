using System.Xml.Linq;
using Xbr.Communication;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SheetOpen), nameof(CanEditTable), nameof(TableOverlay))]
    private PointSheetViewModel? pointSheet;
    public bool SheetOpen => PointSheet != null;
    private bool applyingSheet;
    private bool TableIdle => !closing && !IsBusy && !IsMonitoring && !IsSearching && !IsPolling;

    [RelayCommand]
    private void EditPointSheet() => BeginSheet();

    private void BeginSheet(PointImport? input = null, bool clear = false)
    {
        if (!CanEditTable) return;
        if (clear && Tags.Count == 0) { Log("点表为空。"); return; }
        var draft = new PointSheetViewModel(DeviceTitle, Tags, Address, input, clear);
        if (input != null || clear) draft.Review();
        draft.CloseRequested += ClosePointSheet;
        draft.ApplyRequested += ApplyPointSheet;
        PointSheet = draft;
    }

    [ObservableProperty] private int pointClipboardFormat;
    [RelayCommand] private void ClearPoints() => BeginSheet(clear: true);
    [RelayCommand]
    private void LoadTable()
    {
        if (!CanEditTable) return;
        try
        {
            if (new FileInfo(TablePath).Length > PointImport.MaxText * 4L) throw new ArgumentException("点表文件过大。");
            AppendPoints(File.ReadAllText(TablePath), false);
        }
        catch (Exception ex) { ReportSheetError(ex); }
    }

    public void AppendPoints(string text, bool csv)
    {
        if (!CanEditTable) return;
        try
        {
            HasError = false;
            BeginSheet(PointImport.Parse(text, csv));
        }
        catch (Exception ex) { ReportSheetError(ex); }
    }

    public string TableClipboardText(bool csv)
    {
        if (Tags.Count == 0) throw new InvalidOperationException("点表为空。");
        if (csv) return PointImport.ToDelimited(Tags.Select(tag => tag.Definition()));
        var table = TableSnapshot();
        if (table.Interval < 0 || table.SleepTime < 0) throw new ArgumentException("间隔不能为负数。");
        return table.Save(importedTable).ToString();
    }

    public void PointsCopied(bool csv)
    {
        HasError = false;
        Log($"已复制 {Tags.Count} 项 · {(csv ? "HSL CSV（制表符）" : "点表 XML")}");
    }
    public void ReportSheetError(Exception error)
    {
        HasError = true;
        Log("点表 · " + error.Message);
    }

    private void MergePointFile(PointImport? import)
    {
        if (import?.Interval is int interval) TableInterval = interval.ToString();
        if (import?.Sleep is int sleep) TableSleep = sleep.ToString();
        if (import?.Source is not { } xml) return;
        if (importedTable == null) importedTable = new XElement(xml);
        else
        {
            foreach (var attribute in xml.Attributes())
                if (importedTable.Attribute(attribute.Name) == null) importedTable.Add(new XAttribute(attribute));
            importedTable.Add(xml.Elements("DataTableItem").Select(item => new XElement(item)));
        }
        // Drop stale extensions from removed rows before a later import.
        importedTable = new TableDefinition(Tags.Select(t => t.Definition()).ToArray()).Save(importedTable);
    }

    private void ClosePointSheet()
    {
        if (PointSheet is not { } draft) return;
        draft.CloseRequested -= ClosePointSheet;
        draft.ApplyRequested -= ApplyPointSheet;
        PointSheet = null;
    }

    private void ApplyPointSheet()
    {
        if (PointSheet is not { } draft) return;
        if (!TableIdle)
        {
            draft.Fail("请先停止采集或等待当前操作结束。");
            return;
        }
        applyingSheet = true;
        try
        {
            if (!draft.TryApply(Tags, out var pending, out var obsolete)) return;
            var selected = SelectedTag;
            foreach (var row in Tags) UntrackRow(row);
            Tags.Clear();
            foreach (var row in pending) { TrackRow(row); Tags.Add(row); }
            SelectedTag = selected != null && Tags.Contains(selected) ? selected : Tags.FirstOrDefault();
            foreach (var id in obsolete) trends.Remove(id);
            MergePointFile(draft.Import);
            if (Tags.Count == 0) importedTable = null;
            HasError = false;
            TableStatus = $"{Tags.Count} 个点位";
            Log("点表已应用 · " + draft.Summary);
            ClosePointSheet();
        }
        finally { applyingSheet = false; }
        RefreshCurve();
    }
}
