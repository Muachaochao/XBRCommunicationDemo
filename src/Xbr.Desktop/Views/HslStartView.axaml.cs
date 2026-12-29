using Avalonia.Controls;
using Avalonia.Interactivity;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class HslStartView : UserControl
{
    public event EventHandler<RoutedEventArgs>? BrowseRequested;
    public event EventHandler<RoutedEventArgs>? ServersRequested;
    public event Action? ModernRequested;

    public HslStartView() => InitializeComponent();

    private void Browse(object? sender, RoutedEventArgs e) => BrowseRequested?.Invoke(sender, e);
    private void Manage(object? sender, RoutedEventArgs e) => ServersRequested?.Invoke(sender, e);
    private void Modern(object? sender, RoutedEventArgs e) => ModernRequested?.Invoke();

    private void Sample(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WorkspaceViewModel shell && CatalogProtocols.SelectedIndex is var index && index >= 0 &&
            index < shell.DemoForms.Length) shell.SimulateCommand.Execute(shell.DemoForms[index]);
    }
}
