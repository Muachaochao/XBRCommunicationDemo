using Avalonia.Controls;
using Avalonia.Threading;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class SimulatorView : UserControl
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(400) };
    public SimulatorView()
    {
        InitializeComponent();
        refresh.Tick += (_, _) => UpdateDisplay();
        Loaded += (_, _) => { UpdateDisplay(); refresh.Start(); };
        Unloaded += (_, _) => refresh.Stop();
    }
    private void UpdateDisplay() => (DataContext as MainViewModel)?.RefreshServerDisplay();
}
