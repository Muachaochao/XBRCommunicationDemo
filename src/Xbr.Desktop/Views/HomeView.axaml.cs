using Avalonia.Controls;
using Avalonia.Interactivity;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class HomeView : UserControl
{
    private WorkspaceViewModel Model => (WorkspaceViewModel)DataContext!;
    public event Action<string>? BrowseRequested;
    public event Action? ServerCenterRequested;
    private void ManageServers(object? sender, RoutedEventArgs e) => ServerCenterRequested?.Invoke();
    public HomeView()
    {
        InitializeComponent();
        HomeScroll.SizeChanged += (_, args) => LandingPage.Width = Math.Max(605, args.NewSize.Width - 36);
    }
    public void Navigate(int index) => HomeTabs.SelectedIndex = index;
    private void Browse(object? sender, RoutedEventArgs e) =>
        BrowseRequested?.Invoke((sender as Control)?.Tag as string ?? "");
    private void BrowseNative(object? sender, RoutedEventArgs e)
    {
        BrowseRequested?.Invoke("");
        Model.OnlyNative = true;
    }
    private void BrowseServers(object? sender, RoutedEventArgs e)
    {
        BrowseRequested?.Invoke("");
        Model.OnlyNative = Model.OnlyServers = true;
    }
    private void RunSample(object? sender, RoutedEventArgs e)
    {
        if (DemoProtocols.SelectedIndex is var index && index >= 0 && index < Model.DemoForms.Length)
            Model.SimulateCommand.Execute(Model.DemoForms[index]);
    }
    private void Reopen(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RecentDevice recent }) Model.OpenCommand.Execute(recent.Form);
    }
}
