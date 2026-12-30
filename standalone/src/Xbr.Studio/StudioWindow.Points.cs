using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Xbr.Communication;

namespace Xbr.Studio;

public sealed partial class StudioWindow
{
    private readonly List<PointView> rows = new();
    private bool dirty;
    private int chartIndex = 1;

    private sealed class PointView
    {
        public readonly Button Button = new();
        private readonly TextBlock value = new(), time = new(), status = new();
        public PointReading? Reading { get; private set; }

        public PointView(PlcPoint point, int index)
        {
            var grid = new Grid
            {
                Margin = new Thickness(19, 0),
                ColumnDefinitions = new ColumnDefinitions("1.52*,1.13*,1.05*,1.15*,.95*,1.2*")
            };
            var name = new Grid { ColumnDefinitions = new ColumnDefinitions("7,*"), ColumnSpacing = 9, Margin = new Thickness(0, 0, 8, 0) };
            name.Children.Add(new Border { Height = 7, Width = 7, CornerRadius = new CornerRadius(4), Background = Ink(index switch
            { 0 => "#10A58D", 1 => "#2369EC", 2 => "#F4A83F", 3 => "#8762DA", _ => "#8696AB" }) });
            var label = new TextBlock { Text = point.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(label, 1);
            name.Children.Add(label);
            grid.Children.Add(name);

            void Add(TextBlock cell, int col, string? text, bool mono = false)
            {
                if (mono) cell.Classes.Add("mono");
                cell.Text = text;
                cell.TextTrimming = TextTrimming.CharacterEllipsis;
                cell.Margin = new Thickness(0, 0, 9, 0);
                Grid.SetColumn(cell, col);
                grid.Children.Add(cell);
            }
            Add(new TextBlock(), 1, point.Address, true);
            Add(new TextBlock { Foreground = Ink("#697B94") }, 2, point.Type + (point.Count > 1 ? $" × {point.Count}" : ""));
            Add(value, 3, null, true);
            Add(status, 4, null);
            Add(time, 5, null, true);
            value.Foreground = Ink("#1E58BA");
            value.FontWeight = FontWeight.SemiBold;
            value.FontSize = 14;
            status.FontSize = 12;
            time.Foreground = Ink("#72849A");
            time.FontSize = 12;
            Button.Classes.Add("row");
            Button.Content = grid;
            ToolTip.SetTip(Button, $"{point.Name}    {point.Address}  ·  {point.Type} × {point.Count}");
            Clear();
        }
        public void Clear()
        {
            Reading = null;
            time.Text = value.Text = "—";
            status.Text = "待采集";
            status.Foreground = Ink("#8191A9");
            ToolTip.SetTip(value, null);
            ToolTip.SetTip(status, null);
        }
        public void Show(PointReading item)
        {
            if (Reading?.Value != item.Value) ToolTip.SetTip(value, item.Value);
            if (Reading?.Error != item.Error) ToolTip.SetTip(status, item.Error);
            if (Reading == null || Reading.Success != item.Success)
            {
                status.Text = item.Success ? "●  正常" : "●  异常";
                status.Foreground = Ink(item.Success ? "#079273" : "#CC4938");
            }
            Reading = item;
            value.Text = item.Value ?? "—";
            time.Text = item.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }
    }

    private void RebuildRows()
    {
        rows.Clear();
        PointRows.Children.Clear();
        selected = Math.Clamp(selected, 0, points.Count - 1);
        for (int i = 0; i < points.Count; i++)
        {
            int index = i;
            var row = new PointView(points[i], i);
            rows.Add(row);
            PointRows.Children.Add(row.Button);
            row.Button.Classes.Set("active", index == selected);
            row.Button.Click += (_, _) => SelectRow(index);
        }
        PointTotal.Text = $"{points.Count} 个点位";
        chartIndex = Math.Min(1, points.Count - 1);
        ResizeWorkspace();
        ResetChart();
        UpdateState();
    }

    internal void SelectRow(int index)
    {
        selected = index;
        for (int i = 0; i < rows.Count; i++) rows[i].Button.Classes.Set("active", i == index);
        PopulateEditor(points[index]);
        if (chartIndex != index)
        {
            chartIndex = index;
            ResetChart();
        }
        SetStatus($"已选择 {points[index].Name}    {points[index].Address}    {points[index].Type}");
    }

    private void PopulateEditor(PlcPoint p)
    {
        Address.Text = p.Address;
        TypeBox.SelectedItem = p.Type;
        Quantity.Text = S(p.Count);
    }

    private static PlcPoint ValidatePoint(string? name, string? address, object? type, string? count)
    {
        var label = name?.Trim();
        var location = address?.Trim();
        if (string.IsNullOrWhiteSpace(location) || location.Any(char.IsControl) || location.Length > 96)
            throw new FormatException("请输入设备地址。");
        if (string.IsNullOrWhiteSpace(label) || label.Any(char.IsControl) || label.Length > 48)
            throw new FormatException("点位名称应为 1 至 48 个字符。");
        if (type is not PlcDataType t) throw new FormatException("请选择数据类型。");
        return new(label, location, t, N(count, 1, 512, "数量"));
    }

    private PlcPoint EditorPoint() => ValidatePoint("手动操作", Address.Text, TypeBox.SelectedItem, Quantity.Text);

    private void ResetChart()
    {
        Plot.Reset();
        if (points.Count == 0) return;
        LegendOne.Text = points[chartIndex].Name;
        bool compare = chartIndex == 1 && points.Count > 1 && points[0].Type == points[1].Type &&
            points[0].Count == 1 && points[1].Count == 1;
        LegendTwo.IsVisible = SecondSwatch.IsVisible = compare;
        LegendTwo.Text = compare ? points[0].Name : "";
        ChartHint.Text = session == null ? "按 F5 启动本机联调，或连接设备后开始采集" : "等待点表采样";
        ChartEmpty.IsVisible = true;
    }

    private void AppendChart(PlcScan scan)
    {
        var reading = scan.Readings[chartIndex];
        Plot.Append(reading.Timestamp, reading.Value, LegendTwo.IsVisible ? scan.Readings[0].Value : null);
        ChartEmpty.IsVisible = !Plot.HasNumbers;
        if (ChartEmpty.IsVisible) ChartHint.Text = "请选择单个数值或布尔量查看趋势。";
    }

    private void Edit(bool existing)
    {
        if (polling || Busy) return;
        if (!existing && points.Count >= 128) { SetStatus("当前点表最多支持 128 个点位。", true); return; }
        var p = existing ? points[selected] : new PlcPoint($"点位 {points.Count + 1}", Address.Text ?? "",
            (PlcDataType)(TypeBox.SelectedItem ?? PlcDataType.Int16));
        PointName.Text = p.Name;
        PointAddress.Text = p.Address;
        PointType.SelectedItem = p.Type;
        PointCount.Text = existing ? S(p.Count) : Quantity.Text;
        ShowDialogPanel(PointPanel, existing ? "编辑点位" : "加入点表", existing ? "保存" : "添加", () =>
        {
            var item = ValidatePoint(PointName.Text, PointAddress.Text, PointType.SelectedItem, PointCount.Text);
            if (points.Where((_, index) => !existing || index != selected).Any(x => x.Name == item.Name))
                throw new InvalidDataException("点位名称已存在。");
            if (existing) points[selected] = item;
            else { points.Add(item); selected = points.Count - 1; }
            dirty = true;
            HideDialog();
            RebuildRows();
            SelectRow(selected);
            rows[selected].Button.BringIntoView();
            return Task.CompletedTask;
        });
        PointName.Focus();
        PointName.SelectAll();
    }

    private void DeletePoint()
    {
        if (polling || Busy || points.Count <= 1) return;
        ShowWarning("移除点位", "此操作只修改本地点表，不会更改设备。", $"{points[selected].Name}    {points[selected].Address}",
            "确认移除", () =>
            {
                points.RemoveAt(selected);
                dirty = true;
                HideDialog();
                RebuildRows();
                SelectRow(selected);
                return Task.CompletedTask;
            });
    }
}
