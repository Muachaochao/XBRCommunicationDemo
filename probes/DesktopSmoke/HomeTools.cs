using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using TKCode.Arc;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;
using Xbr.Desktop.Views;

internal static partial class Program
{
    private static void CheckHomeTools(WorkspaceViewModel shell)
    {
        var view = window.GetVisualDescendants().OfType<HomeView>().Single();
        var tabs = (Tabs)Named("HomeTabs");
        var pane = (ScrollViewer)Named("HomeScroll");
        var firstWidth = window.Width;
        var firstHeight = window.Height;
        void Ready(int tab)
        {
            Pump(650);
            string target = tab switch { 3 => "FindKey", 2 => "FindNote", 1 => "MapOmron", _ => "StartSample" };
            var control = Named(target);
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), pane);
            Check(point.HasValue && point.Value.Y > 0 && point.Value.Y < pane.Viewport.Height && point.Value.X >= 0 &&
                point.Value.X < pane.Viewport.Width, $"Hidden home section {target} at {point}, viewport {pane.Viewport}");

            Check(tabs.SelectedIndex == tab && pane.Extent.Width <= pane.Viewport.Width + 2,
                $"Incorrect home tab or width {tabs.SelectedIndex} / {pane.Extent.Width} > {pane.Viewport.Width}");
        }
        Shortcut(PhysicalKey.F1, RawInputModifiers.None);
        Ready(2);
        var search = (TextBox)Named("FindNote");
        Check(shell.ReleaseItems.Length == 14, "Missing original update rows");
        foreach (var item in ReleaseItem.All)
        {
            shell.Query = item.Query;
            Check(!shell.Empty || item.Query == "FormFanucCncServer" && !DeviceCatalog.Pages.ContainsKey(item.Query),
                "No target for " + item.Area);
        }
        shell.ClearFilterCommand.Execute(null);
        search.SetCurrentValue(TextBox.TextProperty, "S7");
        Pump(120);
        Check(shell.ReleaseItems.Length == 1 && shell.ReleaseItems.Single().Query == "FormS7Server", "Update search");
        search.SetCurrentValue(TextBox.TextProperty, "qNOq");
        Pump(100);
        Check(shell.NoReleaseItems, "Empty search state");
        search.SetCurrentValue(TextBox.TextProperty, "");
        view.Navigate(2);
        Ready(2);
        window.MouseMove(new Point(510, 48));
        Capture("versions");
        view.Navigate(1);
        Ready(1);
        var targets = tabs.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Where(b => b.Classes.Contains("brandTarget")).ToList();
        Check(targets.Count == 26, "Clickable brands: " + targets.Count);
        foreach (var target in targets)
        {
            shell.Query = "";
            Click(target);
            Check(shell.Query == (string)target.Tag! && !shell.Empty && shell.DocumentCount == 0,
                $"Incorrect brand target {target.Name} -> {shell.Query}");
        }
        shell.ClearFilterCommand.Execute(null);
        Click(Named("MapSiemens"));
        Check(shell.VisibleGroups.Count == 1 && shell.VisibleGroups[0].Key == "siemensNode" && shell.DocumentCount == 0, "PLC map filter");
        window.MouseMove(new Point(620, 76));
        Capture("device-map");
        Click(Named("MapKuka"));
        Check(shell.VisibleGroups.Single().Children.Any(n => n.Key == "FormKuka"), "Robot map filter");
        shell.ClearFilterCommand.Execute(null);
        window.Width = 1000; window.Height = 700;
        shell.Dark = true;
        Shortcut(PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Shift);
        Ready(3);
        Check(shell.KeyItems.Length >= 18 && pane.Offset.Y > 0, "Keyboard guide not visible");
        var find = (TextBox)Named("FindKey");
        find.SetCurrentValue(TextBox.TextProperty, "Ctrl+S");
        Pump(100);
        Check(shell.KeyItems.Any(item => item.Keys == "Ctrl + S"), "Search keycap");
        find.SetCurrentValue(TextBox.TextProperty, "");
        view.Navigate(3); Ready(3);
        Capture("shortcuts-small");
        Shortcut(PhysicalKey.B);
        Check(Named("SearchBookmarks").IsFocused, "Ctrl+B did not activate bookmark search");
        Shortcut(PhysicalKey.Home);
        Ready(0);
        Check(pane.Offset.Y <= 1, "Ctrl+Home did not scroll to the start");
        view.Navigate(1);
        Ready(1); Capture("device-map-small");
        Click(Named("MapOmron"));
        Check(shell.VisibleGroups.Count == 1 && shell.VisibleGroups[0].Children.Any(item => item.Key == "FormOmron"), "Compact device map " + shell.Query);
        view.Navigate(0);
        window.Width = firstWidth; window.Height = firstHeight;
        shell.Dark = false; shell.ClearFilterCommand.Execute(null);
        Console.WriteLine("Home UI: 26 diagram targets, 14 update filters, shortcut guide, Ctrl+B and small layout passed.");
    }
}
