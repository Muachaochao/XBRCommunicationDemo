using Avalonia.Controls;
using Avalonia.Interactivity;
using TKCode.Arc;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;
using Column = TKCode.Arc.DataGridColumn;

namespace Xbr.Desktop.Views;

public partial class PointSheetView : UserControl
{
    private PointSheetViewModel? Draft => DataContext as PointSheetViewModel;

    public PointSheetView()
    {
        InitializeComponent();
        var columns = SheetGrid.Columns;
        void Add(string key, string title, int width, Func<TagRow, object?> read, Action<TagRow, object?> write,
            DataGridColumnType type = DataGridColumnType.Text, string[]? options = null)
        {
            var column = Column.Create<TagRow>(key, title, read, write, type);
            column.MinWidth = Math.Min(78, width);
            column.Width = Math.Max(102, width);
            column.IsPinned = key == nameof(TagRow.Name);
            if (options != null) column.Options = options;
            column.Rules.Add(DataGridRule.Custom(context => PointSheetViewModel.CheckCell(key, context.Value)));
            columns.Add(column);
        }
        Add(nameof(TagRow.Name), "名称", 128, r => r.Name, (r, v) => r.Name = TextOf(v));
        Add(nameof(TagRow.Address), "地址", 116, r => r.Address, (r, v) => r.Address = TextOf(v));
        Add(nameof(TagRow.DataTypeCode), "类型", 102, r => r.DataTypeCode, (r, v) => r.DataTypeCode = TextOf(v),
            DataGridColumnType.Select, Xbr.Communication.TagDefinition.DataTypes);
        Add(nameof(TagRow.Encoding), "编码", 104, r => r.Encoding, (r, v) => r.Encoding = TextOf(v),
            DataGridColumnType.Select, TagRow.SupportedEncodings);
        Add(nameof(TagRow.Length), "长度", 74, r => r.Length, (r, v) => r.Length = TextOf(v) is "-1" ? "" : TextOf(v));
        Add(nameof(TagRow.Unit), "单位", 74, r => r.Unit, (r, v) => r.Unit = TextOf(v));
        Add(nameof(TagRow.Expression), "表达式 x", 128, r => r.Expression, (r, v) => r.Expression = TextOf(v));
        Add(nameof(TagRow.Description), "描述", 154, r => r.Description, (r, v) => r.Description = TextOf(v));
        Add(nameof(TagRow.DefaultValue), "初始值", 118, r => r.DefaultValue, (r, v) => r.DefaultValue = TextOf(v));
        Add(nameof(TagRow.IsPlotted), "曲线", 76, r => r.IsPlotted, (r, v) => r.IsPlotted = v is true, DataGridColumnType.Boolean);
        Add(nameof(TagRow.CurveColor), "颜色", 115, r => r.CurveColor, (r, v) => r.CurveColor = TextOf(v));
        Add(nameof(TagRow.CurveDashed), "虚线", 76, r => r.CurveDashed, (r, v) => r.CurveDashed = v is true, DataGridColumnType.Boolean);
        SheetGrid.RowKeySelector = row => ((TagRow)row).Id;
        SheetGrid.RowFactory = () => Draft?.NewRow() ?? new TagRow();
        SheetGrid.CellsChanged += (_, _) => Draft?.Resume();
        DataContextChanged += (_, _) => SheetGrid.ItemsSource = Draft?.Rows;
    }

    private static string TextOf(object? value) => value?.ToString() ?? "";
    private void Review(object? sender, RoutedEventArgs args)
    {
        if (Draft is not { } draft || SheetGrid.IsEditing && !SheetGrid.CommitEdit()) return;
        SheetGrid.ValidateAll();
        if (draft.Review() || draft.ErrorIndex < 0) return;
        SheetGrid.ClearFilters();
        SheetGrid.SearchText = "";
        SheetGrid.ScrollIntoView(draft.Rows[draft.ErrorIndex].Id, draft.ErrorField);
        SheetGrid.NextError();
    }
    private void Resume(object? sender, RoutedEventArgs args) => Draft?.Resume();
    private void Apply(object? sender, RoutedEventArgs args) => Draft?.Apply();
    private void Cancel(object? sender, RoutedEventArgs args) => Draft?.Close();
}
