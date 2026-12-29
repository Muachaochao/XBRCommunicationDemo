using System.Collections.ObjectModel;
using System.Globalization;
using System.Xml;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Xbr.Desktop.Models;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed record PointChange(string Kind, string Name, string Source, string Target, string Fields, string History);

/// <summary>Editable copies only. Neither the clipboard nor this view model holds live devices.</summary>
public sealed partial class PointSheetViewModel : ObservableObject
{
    public const int Limit = PointImport.Limit;
    private readonly Dictionary<TagRow, TagRow> originals = new();
    private readonly TagRow[] baseline;
    private readonly Settings[] originalValues;
    private Settings[]? reviewed;
    private TagRow[]? reviewedOrder;
    private readonly HashSet<string> reset = [];
    public ObservableCollection<TagRow> Rows { get; } = [];
    public string Device { get; }
    public event Action? CloseRequested;
    public event Action? ApplyRequested;
    public void Close() => CloseRequested?.Invoke();
    public void Apply() => ApplyRequested?.Invoke();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMessage))] private string message = "";
    [ObservableProperty] private bool hasError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMessage))] private bool reviewing;
    [ObservableProperty] private string summary = "";
    [ObservableProperty] private PointChange[] changes = [];
    public string CountLabel => $"{Rows.Count} / {Limit} 项";
    public PointImport? Import { get; }
    public bool ShowMessage => !Reviewing && Message.Length != 0;
    public int ErrorIndex { get; private set; } = -1;
    public string ErrorField { get; private set; } = "";

    // Only point definitions and chart options, without live readings or errors.
    private sealed record Settings(string Name, string Address, string Type, string Length, string Unit,
        string Expression, string Encoding, string Description, string DefaultValue, bool Plot, string Color, bool Dashed)
    {
        public static Settings Read(TagRow row) => new(row.Name, row.Address, row.DataTypeCode, row.Length, row.Unit,
            row.Expression, row.Encoding, row.Description, row.DefaultValue, row.IsPlotted, row.CurveColor, row.CurveDashed);
        public void CopyTo(TagRow row)
        {
            row.Name = Name;
            row.Address = Address;
            row.DataTypeCode = Type;
            row.Length = Length;
            row.Unit = Unit;
            row.Expression = Expression;
            row.Encoding = Encoding;
            row.Description = Description;
            row.DefaultValue = DefaultValue;
            row.IsPlotted = Plot;
            row.CurveColor = Color;
            row.CurveDashed = Dashed;
        }
        public string Display => $"{Address}  ·  {Type}" + (Length.Length > 0 ? $"[{Length}]" : "");
        public bool SameSignal(Settings other) => Address == other.Address && Type == other.Type &&
            Length == other.Length && Expression == other.Expression && (Type != "string" || Encoding == other.Encoding);
        public string Difference(Settings other)
        {
            var fields = new List<string>();
            if (Name != other.Name) fields.Add("名称");
            if (Address != other.Address) fields.Add("地址");
            if (Type != other.Type) fields.Add("类型");
            if (Length != other.Length) fields.Add("长度");
            if (Unit != other.Unit) fields.Add("单位");
            if (Expression != other.Expression) fields.Add("表达式");
            if (Encoding != other.Encoding) fields.Add("编码");
            if (Description != other.Description) fields.Add("描述");
            if (DefaultValue != other.DefaultValue) fields.Add("初始值");
            if (Plot != other.Plot || Color != other.Color || Dashed != other.Dashed) fields.Add("曲线");
            return string.Join("、", fields);
        }
    }

    public PointSheetViewModel(string device, IEnumerable<TagRow> rows, string address, PointImport? import = null, bool clear = false)
    {
        Device = device;
        Import = import;
        baseline = rows.ToArray();
        originalValues = baseline.Select(Settings.Read).ToArray();
        for (int i = 0; i < baseline.Length; i++)
        {
            var copy = new TagRow();
            originalValues[i].CopyTo(copy);
            originals[copy] = baseline[i];
            Rows.Add(copy);
        }
        if (clear) Rows.Clear();
        else if (import != null)
        {
            if (Rows.Count + import.Tags.Length > Limit)
                throw new ArgumentException($"已有 {Rows.Count} 项，追加 {import.Tags.Length} 项会超过 {Limit} 项。");
            foreach (var tag in import.Tags) Rows.Add(TagRow.From(tag));
        }
        else if (Rows.Count == 0) Rows.Add(new TagRow { Name = "点位1", Address = address });
        Rows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CountLabel));
        };
    }

    public TagRow NewRow() => new() { Name = $"点位{Rows.Count + 1}", Address = "" };

    public static string? CheckCell(string field, object? raw)
    {
        var value = raw?.ToString() ?? "";
        if (value.Length > 1024) return "单元格内容超过 1024 个字符";
        try { XmlConvert.VerifyXmlChars(value); }
        catch (XmlException) { return "包含 XML 无法保存的字符"; }
        return field switch
        {
            nameof(TagRow.Address) when string.IsNullOrWhiteSpace(value) => "地址不能为空",
            nameof(TagRow.Address) when value.IndexOfAny(['\r', '\n', '\t']) >= 0 => "地址不能跨行或包含制表符",
            nameof(TagRow.DataTypeCode) when !TagDefinition.DataTypes.Contains(value) => "请选择有效的数据类型",
            nameof(TagRow.Length) when value.Length > 0 && (!ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)) => "长度应为空或 0 到 65535 的整数",
            nameof(TagRow.Encoding) when !TagRow.SupportedEncodings.Contains(value) => "请选择有效的编码",
            nameof(TagRow.CurveColor) when !Color.TryParse(value, out _) => "颜色格式应为 #RRGGBB 或有效颜色名",
            _ => null
        };
    }

    public void Fail(string message)
    {
        Reviewing = false;
        HasError = true;
        Message = message;
    }

    public void Resume()
    {
        Reviewing = false;
        HasError = false;
        Message = "";
        reviewed = null;
        reviewedOrder = null;
    }

    public bool Review()
    {
        Resume();
        ErrorIndex = -1;
        ErrorField = "";
        reset.Clear();
        if (Rows.Count > Limit)
        {
            Fail($"已有 {Rows.Count} 项，点表最多允许 {Limit} 项。请先撤销粘贴或移除多余行。");
            return false;
        }
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            foreach (var (key, value) in new (string, string)[]{
                (nameof(TagRow.Name),row.Name),(nameof(TagRow.Address),row.Address),
                (nameof(TagRow.DataTypeCode),row.DataTypeCode),(nameof(TagRow.Length),row.Length),
                (nameof(TagRow.Unit),row.Unit),(nameof(TagRow.Expression),row.Expression),
                (nameof(TagRow.Encoding),row.Encoding),(nameof(TagRow.Description),row.Description),
                (nameof(TagRow.DefaultValue),row.DefaultValue),(nameof(TagRow.CurveColor),row.CurveColor) })
            {
                if (CheckCell(key, value) is not { } error) continue;
                ErrorIndex = i;
                ErrorField = key;
                Fail($"第 {i + 1} 行 · {error}");
                return false;
            }
        }
        var pending = new List<PointChange>();
        int added = 0, changed = 0, deleted = 0;
        var retained = new HashSet<TagRow>();
        foreach (var row in Rows)
        {
            var current = Settings.Read(row);
            if (!originals.TryGetValue(row, out var original))
            {
                added++;
                pending.Add(new("新增", row.DisplayName, "—", current.Display, "新增点位", "新建"));
                continue;
            }
            retained.Add(original);
            var previous = originalValues[Array.IndexOf(baseline, original)];
            if (previous == current) continue;
            changed++;
            if (!current.SameSignal(previous)) reset.Add(original.Id);
            pending.Add(new("修改", row.DisplayName, previous.Display, current.Display,
                current.Difference(previous), reset.Contains(original.Id) ? "重置" : "保留"));
        }
        foreach (var row in baseline.Where(r => !retained.Contains(r)))
        {
            reset.Add(row.Id);
            deleted++;
            pending.Add(new("移除", row.DisplayName, Settings.Read(row).Display, "—", "删除点位", "移除"));
        }
        if (pending.Count == 0)
        {
            Message = "点表没有变更。可取消并返回实时数据。";
            return false;
        }
        Changes = pending.ToArray();
        Summary = $"新增 {added} 项  ·  修改 {changed} 项  ·  移除 {deleted} 项  ·  应用后 {Rows.Count} 项";
        int repeated = Rows.GroupBy(r => (r.Address.Trim(), r.DataTypeCode)).Sum(group => group.Count() - 1);
        var note = reset.Count == 0 ? "现有点位的历史数据将保留。" : $"{reset.Count} 项的采样历史将清除。请先核对地址和类型。";
        if (repeated > 0) note += $"  有 {repeated} 项地址与类型重复。";
        if (Rows.Any(r => !string.IsNullOrWhiteSpace(r.Expression))) note += "  采集时将使用点位表达式。";
        if (Import?.Interval is int interval) note += $"  采集间隔将设为 {interval} ms。";
        if (Import?.Sleep is int sleep) note += $"  点间休眠将设为 {sleep} ms。";
        Message = note;
        reviewed = Rows.Select(Settings.Read).ToArray();
        reviewedOrder = Rows.ToArray();
        Reviewing = true;
        return true;
    }

    internal bool TryApply(IReadOnlyList<TagRow> source, out TagRow[] rows, out HashSet<string> discarded)
    {
        rows = [];
        discarded = [];
        if (!Reviewing || reviewed == null || reviewedOrder == null || !source.SequenceEqual(baseline) ||
           !source.Select(Settings.Read).SequenceEqual(originalValues) || !Rows.SequenceEqual(reviewedOrder) ||
           !Rows.Select(Settings.Read).SequenceEqual(reviewed))
        {
            Fail("点表或草稿已变化，请重新核对。原始点表变化时请取消并重新打开。");
            return false;
        }
        rows = new TagRow[Rows.Count];
        discarded = new HashSet<string>(reset);
        for (int i = 0; i < Rows.Count; i++)
        {
            rows[i] = originals.TryGetValue(Rows[i], out var row) && !reset.Contains(row.Id) ? row : new TagRow();
            reviewed[i].CopyTo(rows[i]);
        }
        return true;
    }
}
