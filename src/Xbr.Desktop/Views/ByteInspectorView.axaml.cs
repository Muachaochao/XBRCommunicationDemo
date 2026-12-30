using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ByteInspectorView : UserControl
{
    public ByteInspectorView()
    {
        InitializeComponent();
        ByteScroll.SizeChanged += (_, e) =>
        {
            double spare = e.NewSize.Height - 410;
            ByteStack.Spacing = Math.Clamp(4 + Math.Floor(spare / 42), 4, 13);
            DecodedValues.RowSpacing = Math.Clamp(3 + Math.Floor(spare / 38), 3, 11);
            PacketGrid.SetRowHeight(Math.Clamp(18 + (int)(spare / 17), 18, 33));
        };
        Loaded += (_, _) => PacketGrid.Focus();
        AddHandler(KeyDownEvent, OnPage, RoutingStrategies.Tunnel);
    }
    private void FindKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not ByteInspectorViewModel vm) return;
        vm.FindCommand.Execute(null); e.Handled = true;
    }
    private void OnPage(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || DataContext is not ByteInspectorViewModel vm) return;
        if (e.Key == Key.PageUp) vm.PreviousCommand.Execute(null);
        else if (e.Key == Key.PageDown) vm.NextCommand.Execute(null);
        else if (e.Key == Key.Escape) vm.BackCommand.Execute(null);
        else return;
        e.Handled = true;
    }
}
