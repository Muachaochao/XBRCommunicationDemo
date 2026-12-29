using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Xbr.Desktop.Views;

public partial class DeviceAtlas : UserControl
{
    public event EventHandler<RoutedEventArgs>? FilterRequested;

    public DeviceAtlas() => InitializeComponent();

    private void Browse(object? sender, RoutedEventArgs e) => FilterRequested?.Invoke(sender, e);
}
