using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class TemperatureView : UserControl
{
    public TemperatureView() => InitializeComponent();

    private void InspectChannel(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TemperatureCell cell }) Select(cell);
    }
    private void SelectRow(object? sender, TappedEventArgs args)
    {
        if (DamGrid.SelectedItem is TemperatureCell cell) Select(cell);
    }
    private void Select(TemperatureCell cell)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.InspectTemperature(cell);
        DamPicker.BringIntoView();
    }
    private void PickChannel(object? sender, SelectionChangedEventArgs args)
    {
        if (DataContext is MainViewModel vm && vm.ThermalTrend && sender is ComboBox { SelectedItem: TemperatureCell cell })
            vm.InspectTemperature(cell);
    }
}
