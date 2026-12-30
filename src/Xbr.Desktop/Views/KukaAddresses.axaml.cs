using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Xbr.Desktop.Views;

public partial class KukaAddresses : UserControl
{
    public KukaAddresses() => InitializeComponent();

    private void TakeVariable(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (DataContext is not Xbr.Desktop.ViewModels.KukaPanel panel || e.Source is not Avalonia.Visual hit) return;
        var row = hit.FindAncestorOfType<DataGridRow>();
        if (row?.DataContext is not Xbr.Communication.KukaVariable value) return;
        panel.Selected = value;
        panel.ChooseVariableCommand.Execute(null);
        e.Handled = true;
    }
}
