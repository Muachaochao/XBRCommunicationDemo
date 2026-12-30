using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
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
    private bool alignSection;
    public HomeView()
    {
        InitializeComponent();
        HslLanding.ModernRequested += () => SetLayout(false);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WorkspaceViewModel vm) ShowLanding(vm.HslStart);
        };
        // The tab panel animates to its new height. Realign when the viewport
        // grows, and let manual scrolling take precedence.
        HomeScroll.PropertyChanged += (_, args) =>
        {
            if (alignSection && args.Property == ScrollViewer.ExtentProperty) AlignSection();
        };
        HomeScroll.AddHandler(PointerWheelChangedEvent, (_, _) => alignSection = false, RoutingStrategies.Tunnel);
        HomeScroll.AddHandler(PointerPressedEvent, (_, _) => alignSection = false, RoutingStrategies.Tunnel);
        HomeScroll.SizeChanged += (_, args) => LandingPage.Width = Math.Max(605, args.NewSize.Width - 36);
    }
    private void ReferenceClicked(object? sender, RoutedEventArgs args) => SetLayout(true);
    public void SetLayout(bool reference)
    {
        Model.HslStart = reference;
        Navigate(0);
        Model.Notify(reference ? "HSL 布局 · 点击品牌可筛选设备" : "联调工作台");
    }

    private void ShowLanding(bool reference)
    {
        // Only keep the selected landing in the document tree. Docking the
        // page again should not restyle all controls in the other layout.
        Control selected = reference ? HslLanding : ModernLanding;
        Control hidden = reference ? ModernLanding : HslLanding;
        if (hidden.Parent == LandingPage) LandingPage.Children.Remove(hidden);
        selected.IsVisible = true;
        if (selected.Parent == null) LandingPage.Children.Add(selected);
    }

    public void Navigate(int index)
    {
        ShowLanding(index == 0 && Model.HslStart);
        if (index is 0 or 2) Model.ReleaseQuery = "";
        if (index == 3) Model.KeyQuery = "";
        alignSection = false;
        HomeTabs.SelectedIndex = index;
        PositionHelp(index);
    }
    private void HelpSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.Source) && sender is TKCode.Arc.Tabs tabs && tabs.SelectedIndex > 0)
            PositionHelp(tabs.SelectedIndex);
    }
    private void PositionHelp(int index)
    {
        alignSection = index > 0;
        Dispatcher.UIThread.Post(() =>
        {
            if (HomeTabs.SelectedIndex != index) return;
            if (index == 0) HomeScroll.ScrollToHome();
            else if (alignSection) AlignSection();
        }, DispatcherPriority.Loaded);
    }

    private void AlignSection()
    {
        if (HomeTabs.TranslatePoint(default, LandingPage) is not { } point) return;
        var top = Math.Max(0, point.Y - 1);
        HomeScroll.Offset = new Vector(0, Math.Min(top, Math.Max(0, HomeScroll.Extent.Height - HomeScroll.Viewport.Height)));
        if (HomeScroll.Offset.Y >= top - 1) alignSection = false;
    }

    private void Browse(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ReleaseItem { Query: "Server" } }) ManageServers(sender, e);
        else BrowseRequested?.Invoke((sender as Control)?.Tag as string ?? "");
    }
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
