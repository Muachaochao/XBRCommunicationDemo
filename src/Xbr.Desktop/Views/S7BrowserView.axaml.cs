using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class S7BrowserView : UserControl
{
    private S7Browser? attached;
    public S7BrowserView()
    {
        InitializeComponent();
        SymbolGrid.SizeChanged += (_, _) => SetHeaders();
        Loaded += (_, _) => Attach(DataContext as S7Browser);
        Unloaded += (_, _) => Attach(null);
        DataContextChanged += (_, _) => { if (IsLoaded) Attach(DataContext as S7Browser); };
    }

    private void Attach(S7Browser? next)
    {
        if (attached == next) return;
        if (attached != null)
        {
            attached.VisibleRows = null;
            attached.Owner.PauseBrowser();
            attached.PropertyChanged -= BrowserChanged;
        }
        attached = next;
        if (next == null) return;
        next.VisibleRows = ReadableRows;
        next.PropertyChanged += BrowserChanged;
        SetHeaders();
    }

    private void BrowserChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(S7Browser.Entries)) SetHeaders();
    }

    private void SetHeaders()
    {
        if (attached == null) return;
        bool db = attached.Entries.FirstOrDefault()?.Field.Kind == S7SymbolKind.Block;
        // Keep the current value legible in narrow groups. Tag and type code
        // remain available under the selected row without horizontal scrolling.
        bool wide = SymbolGrid.Bounds.Width >= 758;
        SymbolGrid.Columns[2].IsVisible = db || wide;
        SymbolGrid.Columns[4].IsVisible = !db;
        SymbolGrid.Columns[5].IsVisible = !db && wide;
        SymbolGrid.Columns[1].Header = db ? "RelationId" : "LID";
        SymbolGrid.Columns[2].Header = db ? "Vid" : "TypeCode";
        SymbolGrid.Columns[3].Header = db ? "ClassId" : "类型";
    }

    private IReadOnlyList<S7Entry> ReadableRows()
    {
        if (!IsLoaded || !IsEffectivelyVisible || attached == null) return [];
        var visible = new HashSet<S7Entry>();
        foreach (var row in SymbolGrid.GetVisualDescendants().OfType<DataGridRow>())
        {
            if (!row.IsEffectivelyVisible || row.DataContext is not S7Entry { Field.IsBranch: false } entry ||
                row.TranslatePoint(default, SymbolGrid) is not { } point) continue;
            if (point.Y < SymbolGrid.Bounds.Height && point.Y + row.Bounds.Height > 0)
                visible.Add(entry);
        }
        return attached.Entries.Where(visible.Contains).ToArray();
    }

    private void SelectBranch(object? sender, SelectionChangedEventArgs args)
    {
        if (attached is { Ready: true } model && SymbolTree.SelectedItem is S7Folder folder && model.Current != folder)
            model.NavigateCommand.Execute(folder);
    }

    private void ActivateRow(object? sender, TappedEventArgs args)
    {
        if (args.Source is not Visual source || source.FindAncestorOfType<DataGridRow>(true) is not { DataContext: S7Entry item }
            || attached is not { Ready: true } model) return;
        model.Selected = item;
        model.OpenEntryCommand.Execute(null);
        args.Handled = true;
    }

    private void RowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || attached is not { CanSelect: true } model) return;
        model.OpenEntryCommand.Execute(null);
        args.Handled = true;
    }
}
