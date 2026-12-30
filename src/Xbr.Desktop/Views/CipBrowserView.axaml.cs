using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class CipBrowserView : UserControl
{
    public CipBrowserView()
    {
        InitializeComponent();
        CipTree.SizeChanged += (_, _) => RevealSelection();
        CipTree.SelectionChanged += (_, _) => RevealSelection();
        CipGrid.SizeChanged += (_, _) =>
        {
            double width = CipGrid.Bounds.Width;
            CipGrid.Columns[0].IsVisible = CipGrid.Columns[1].IsVisible = width >= 620;
            CipGrid.Columns[3].IsVisible = width >= 508;
        };
    }

    private void RevealSelection()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!IsLoaded || !IsEffectivelyVisible || CipTree.SelectedItem == null) return;
            var node = CipTree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(item => item.DataContext == CipTree.SelectedItem && item.IsEffectivelyVisible);
            node?.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void SelectBranch(object? sender, SelectionChangedEventArgs args)
    {
        if (DataContext is not CipBrowser { Ready: true } model ||
            CipTree.SelectedItem is not CipItem item || model.Current == item) return;
        model.Navigate(item);
        if (model.Selected != null) CipGrid.ScrollIntoView(model.Selected, null);
    }

    private void FilterKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || DataContext is not CipBrowser { Ready: true } model) return;
        model.RefreshCommand.Execute(null);
        args.Handled = true;
    }

    private void OpenItem(object? sender, TappedEventArgs args)
    {
        if (args.Source is not Visual source ||
            source.FindAncestorOfType<DataGridRow>(true) is not { DataContext: CipItem item } ||
            DataContext is not CipBrowser { Ready: true } model) return;
        model.Selected = item;
        model.ActivateCommand.Execute(null);
        args.Handled = true;
    }

    private void RowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || DataContext is not CipBrowser { CanOpen: true } model) return;
        model.ActivateCommand.Execute(null);
        args.Handled = true;
    }
}
