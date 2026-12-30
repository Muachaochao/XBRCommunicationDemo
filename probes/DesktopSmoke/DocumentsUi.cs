using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using TKCode.Arc;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckDocumentLayout(WorkspaceViewModel shell)
    {
        int checks = 0;
        void Test(bool ok, string description) { Check(ok, "Documents · " + description); checks++; }
        void CtrlShift(PhysicalKey key) => Shortcut(key, RawInputModifiers.Control | RawInputModifiers.Shift);
        MainViewModel Active() => shell.ActiveSession ?? throw new Exception("Expected a device, " + shell.Status);
        DockGroup Group() => window.Dock.ActivePane?.Group ?? throw new Exception("No active dock group");
        void CheckStrip()
        {
            Pump(350);
            var bar = window.Dock.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "DockTabStrip" && c.IsEffectivelyVisible)
                .OrderByDescending(c => c.Bounds.Width).First();
            var tabs = bar.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "DockTab" && c.IsEffectivelyVisible).ToArray();
            var panes = Group().Panes;
            Test(tabs.Length == panes.Count, "visible tabs " + tabs.Length + " / " + panes.Count);
            Test(panes.Select(p => p.Title).Distinct().Count() == panes.Count, "identical captions");
            for (int i = 0; i < tabs.Length; i++)
            {
                var p = tabs[i].TranslatePoint(default, bar)!.Value;
                Test(p.X >= -1 && p.X + tabs[i].Bounds.Width <= bar.Bounds.Width + 1,
                    $"cropped {panes[i].Title} {p.X} + {tabs[i].Bounds.Width} / {bar.Bounds.Width}");
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Dictionary<string, WeakReference> EditAndRelease()
        {
            var edit = window.OpenDevice("FormModbus");
            var source = window.Dock.ActivePane!;
            Pump(280);
            var address = (AutoCompleteBox)Named("ReadAddress");
            var input = address.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
            Click(input);
            Shortcut(PhysicalKey.A);
            window.KeyTextInput("1654");
            Pump(130);
            Test(edit.Address == "1654" && input.IsKeyboardFocusWithin, "keyboard address before switch " + edit.Address);
            var alternate = window.OpenDevice("FormSiemensS1200");
            Pump(200);
            Test(!input.IsAttachedToVisualTree() && !input.IsKeyboardFocusWithin, "inactive document detached from input");
            shell.Dark = true;
            window.Dock.Activate(source);
            Pump(280);
            Test(Named("ReadAddress") == address && address.Text == edit.Address && input.Text == "1654", "retained editor");
            Test(input.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark, "inactive document received new theme");
            Click(input);
            Shortcut(PhysicalKey.A);
            window.KeyTextInput("307");
            Pump(130);
            Test(edit.Address == "307" && alternate.Address == "M100", "editing after reactivation");
            var view = input.GetVisualAncestors().OfType<Xbr.Desktop.Views.DeviceView>().Single();
            var choices = view.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemsSource == edit.Types);
            choices.IsDropDownOpen = true;
            Pump(140);
            Test(choices.IsDropDownOpen, "type popup opens");
            choices.IsDropDownOpen = false;
            window.Dock.Float(source);
            Pump(300);
            Test(source.State.ToString() == "Floating" && input.IsAttachedToVisualTree(), "float editor " + source.State);
            shell.Dark = false;
            window.Dock.Dock(source);
            window.Dock.Activate(source);
            Pump(260);
            Test(source.State == DockPaneState.Docked && input.Text == "307" && input.IsAttachedToVisualTree()
                && input.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light, "redock and restore light editor");
            Await(window.CloseDocumentsAsync());
            Test(edit != shell.ActiveSession && view.DataContext == null && !input.IsAttachedToVisualTree()
                && !input.IsKeyboardFocusWithin, $"editor detached on close (active {edit == shell.ActiveSession}, dc {view.DataContext?.GetType().Name}, focused {input.IsKeyboardFocusWithin})");
            return new() { ["pane"] = new(source), ["view"] = new(view), ["input"] = new(input), ["session"] = new(edit) };
        }
        try
        {
            window.Width = 1700; window.Height = 970;
            var weak = EditAndRelease();
            Pump(1000);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Test(weak.All(k => !k.Value.IsAlive), "still live after float and close · " +
                string.Join(", ", weak.Where(k => k.Value.IsAlive).Select(k => k.Key)));
            var sessions = Enumerable.Range(0, 4).Select(_ => window.OpenDevice("FormSiemensMPI")).ToArray();
            Pump(360);
            CheckStrip();
            var full = Group().Panes.Select(p => p.Title).ToArray();
            Test(full[1]!.Contains("西门子") && full[^1]!.EndsWith("4"), "large title " + string.Join("|", full));
            window.Width = 1000; window.Height = 700; Pump(380);
            Capture("documents-small");
            CheckStrip();
            var compact = Group().Panes.Select(p => p.Title).ToArray();
            Test(compact[^1]!.Contains("MPI") && compact[^1]!.EndsWith("4") && window.Title!.Contains(full[^1]!), "abbreviate " + string.Join("|", compact));
            for (int i = 0; i < sessions.Length; i++)
            {
                Shortcut(PhysicalKey.Tab);
                Test(Active() == sessions[i] && window.Title!.Contains(full[i + 1]!), $"cycle {i}, got {Array.IndexOf(sessions, Active())} · {window.Title}");
            }
            CtrlShift(PhysicalKey.Tab);
            Test(Active() == sessions[^2], "previous tab after recycled slots");
            Shortcut(PhysicalKey.Tab);
            Test(Active() == sessions[^1], "next tab after recycled slots");
            window.Width = 1700; window.Height = 970; Pump(300);
            CheckStrip();
            Test(Group().Panes.Select(p => p.Title).SequenceEqual(full), "restored");
            Await(window.CloseDocumentsAsync());
            var a = window.OpenDevice("FormModbus");
            Await(a.StartDemoAsync());
            var b = window.OpenDevice("FormModbus");
            Await(b.StartDemoAsync());
            Test(a.IsMonitoring && b.IsMonitoring && a.Port != b.Port && a.IsConnected && b.IsConnected, "two live ports");
            a.HistoryPath = "first.csv"; b.HistoryPath = "second.csv";
            var original = Group();
            window.ArrangeActive(DockPosition.Right);
            Pump(500);
            Test(Group() != original && Active() == b && a.IsMonitoring && b.IsMonitoring, "split right " + shell.Status);
            var visible = window.GetVisualDescendants().OfType<Xbr.Desktop.Views.DeviceView>().Count(v => v.IsEffectivelyVisible);
            Test(visible == 2, "two visible pages " + visible);
            var tiles = window.GetVisualDescendants().OfType<Xbr.Desktop.Views.TrendTile>().Where(t => t.IsEffectivelyVisible).ToArray();
            Test(tiles.Length == 2, "two compact charts " + tiles.Length);
            foreach (var tile in tiles)
            {
                var owner = (MainViewModel)tile.DataContext!;
                var chart = tile.GetVisualDescendants().OfType<LineChart>().Single();
                Test(chart.Series.Count == 2 && chart.Series[0] == owner.CurveSeries[0], "shared series");
                Test(tile.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TileRemote").Text!.Contains(owner.Port), "tile endpoint");
            }
            Capture("documents-tiled");
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(500);
            Capture("documents-pair-small");
            var tileB = tiles.Single(t => t.DataContext == b);
            Click(tileB.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "TileStop"));
            WaitUntil(() => !b.IsMonitoring, "stop tile");
            Test(a.IsMonitoring && a.IsConnected && b.IsConnected, "independent stop");
            Click(tileB.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "TileStart"));
            WaitUntil(() => b.IsMonitoring, "restart tile");
            Click(tileB.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "TileZoom"));
            Pump(300);
            Capture("documents-detail");
            var fullPage = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(v => v.Name == "WorkspaceTabs" && v.IsEffectivelyVisible && v.DataContext == b);
            Test(Active() == b && !tileB.IsAttachedToVisualTree() && fullPage != null && fullPage.Bounds.Width > 600,
                $"tile full page {Active().Port} vs {b.Port} detached {!tileB.IsAttachedToVisualTree()} tabs {fullPage?.Bounds.Width}");
            Click(Named("ReturnToPair")); Pump(350);
            Test(window.GetVisualDescendants().OfType<Xbr.Desktop.Views.TrendTile>().Count(t => t.IsEffectivelyVisible) == 2 && a.IsMonitoring && b.IsMonitoring, "return to pair");
            window.Width = 1700; window.Height = 970; shell.Dark = false; Pump(270);
            window.ArrangeActive(DockPosition.Center); Pump(280);
            Test(Group() == original && Active() == b, "move to main");
            shell.LockLayout = true;
            window.ArrangeActive(DockPosition.Bottom);
            Test(Group() == original && shell.Status.Contains("锁定"), "honor lock");
            shell.LockLayout = false;
            window.ArrangeActive(DockPosition.Bottom); Pump(300);
            Test(Group() != original && Active() == b, "split down");
            window.ArrangeActive(DockPosition.Center); Pump(300);
            var width = ((Control)window.Dock.ActivePane!.Content!).Bounds.Width;
            Shortcut(PhysicalKey.M); Pump(310);
            var wide = ((Control)window.Dock.ActivePane!.Content!).Bounds.Width;
            Test(wide > width + 100, "maximize " + wide + "/" + width);
            Shortcut(PhysicalKey.M); Pump(250);
            Test(Math.Abs(width - ((Control)window.Dock.ActivePane!.Content!).Bounds.Width) < 4, "restore");
            CtrlShift(PhysicalKey.D);
            WaitUntil(() => shell.DocumentCount == 3, "copy");
            var passive = Active();
            Test(passive != b && !passive.IsConnected && !passive.IsServerRunning && !passive.IsMonitoring && passive.Port == b.Port, "copy inactive");
            Test(passive.Tags.Count == 2 && passive.Tags[0] != b.Tags[0] && passive.BookmarkId == null, "copy isolation");
            passive.Address = "1578"; passive.SeparateWriteAddress = true; passive.WriteAddress = "200";
            Shortcut(PhysicalKey.W);
            WaitUntil(() => shell.DocumentCount == 2, "close copy");
            CtrlShift(PhysicalKey.T);
            var restored = Active();
            Test(restored != passive && restored.Address == "1578" && restored.WriteTarget == "200" && restored.Tags.Count == 2, "restore parameters");
            Test(restored.BookmarkId == null && !restored.IsConnected && !restored.IsMonitoring && !restored.IsServerRunning, "restore inactive");
            Test(a.IsConnected && b.IsConnected && shell.ConnectedCount == 2 && shell.ServerCount == 2, "other tabs undisturbed");
            restored.Port = "invalid";
            Shortcut(PhysicalKey.W);
            CtrlShift(PhysicalKey.T);
            Test(Active().Port == "502" && !Active().IsConnected, "invalid unfinished edit uses defaults");
            var saved = Active();
            shell.Save(saved, "组一:复位测试");
            Shortcut(PhysicalKey.W);
            CtrlShift(PhysicalKey.T);
            Test(Active().BookmarkId == shell.Saved[0].Id && Active().DisplayName == "组一:复位测试", "saved profile");
            Shortcut(PhysicalKey.W);
            shell.Delete(shell.Saved[0]);
            CtrlShift(PhysicalKey.T);
            Test(Active().BookmarkId == null && shell.Saved.Count == 0, "removed saved profile stays removed");
            Test(a.IsMonitoring && b.IsMonitoring && a.CurveCategories.Count > 4 && b.CurveCategories.Count > 4, "continuous acquisition");
            Await(window.CloseDocumentsAsync());
            Test(shell.DocumentCount + shell.ServerCount + shell.ConnectedCount == 0, "released");
            Console.WriteLine($"Documents · {checks} checks passed.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
