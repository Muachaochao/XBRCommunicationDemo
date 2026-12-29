using Avalonia.Controls;
using Avalonia.Threading;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class ClientTraceView : UserControl
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(400) };
    public ClientTraceView()
    {
        InitializeComponent();
        refresh.Tick += (_, _) => UpdateDisplay();
        Loaded += (_, _) => { UpdateDisplay(); refresh.Start(); };
        Unloaded += (_, _) => refresh.Stop();
    }
    private void UpdateDisplay() { if (IsEffectivelyVisible && DataContext is MainViewModel { ShowClientFrames: true } vm) vm.RefreshClientDisplay(); }
}
