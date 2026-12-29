using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void VerifyExplorer(WorkspaceViewModel shell, WorkspaceStore store)
    {
        var list = (ListBox)Named("DeviceTree");
        var search = (TextBox)Named("SearchBox");
        var menu = list.ContextMenu ?? throw new Exception("No device menu");
        Control Row(string key)
        {
            var row = shell.VisibleRows.Single(r => r.Key == key);
            list.ScrollIntoView(row);
            Pump(95);
            return list.ContainerFromItem(row) ?? throw new Exception("No row " + key);
        }
        void Select(string key)
        {
            Click(Row(key));
            Check(shell.Selection?.Key == key, "Wrong selected protocol " + shell.Selection?.Key);
        }
        void SearchFor(string value)
        {
            Shortcut(PhysicalKey.K);
            search.SetCurrentValue(TextBox.TextProperty, value);
            Pump(120);
        }
        void Right(string key)
        {
            var row = Row(key);
            var center = row.TranslatePoint(new Point(75, row.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Right);
            window.MouseUp(center, MouseButton.Right);
            Pump(220);
            Check(menu.IsOpen && shell.Selection?.Key == key, "Right-click selection " + shell.Selection?.Key);
        }
        MenuItem Item(string header) => menu.Items.OfType<MenuItem>().Single(i => i.Header as string == header);
        void Choose(string header)
        {
            var item = Item(header);
            Check(item.IsEffectivelyEnabled, "Disabled menu item " + header);
            menu.Close();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(140);
        }
        var root = shell.VisibleGroups.Single(g => g.Key == "siemensNode");
        Click(Row(root.Key));
        Check(root.IsExpanded, "Expand vendor");
        double SearchPosition() => search.TranslatePoint(default, list)!.Value.Y;
        var compact = Row(root.Key).Bounds.Height;
        Check(shell.ClassicTree && compact <= 24 && SearchPosition() >= list.Bounds.Height, $"Classic tree {compact} {SearchPosition()}");
        bool BranchLine() => Row("FormSiemensS1200").GetVisualDescendants()
            .OfType<Avalonia.Controls.Shapes.Path>().Single(path => path.Classes.Contains("indent")).IsEffectivelyVisible;
        Check(BranchLine(), "Missing classic tree lines");
        Capture("explorer-classic");
        shell.ClassicTree = false;
        Pump(240);
        Check(!store.Load().ClassicTree && Row(root.Key).Bounds.Height >= compact + 4 && SearchPosition() < 0 &&
            root.IsExpanded && shell.HslStart, "Modern tree changed the home layout or expansion");
        Check(!BranchLine(), "Classic tree line visible in modern layout");
        Capture("explorer-modern");
        shell.ClassicTree = true;
        Pump(240);
        Check(store.Load().ClassicTree && Row(root.Key).Bounds.Height <= 24 && SearchPosition() >= list.Bounds.Height &&
            root.IsExpanded, "Classic tree restoration");
        var first = root.Children.Select(c => c.Key).ToArray();
        Click(Named("SortCatalog"));
        var sorted = shell.VisibleGroups.Single(g => g.Key == "siemensNode");
        Check(sorted.IsExpanded && sorted.Children.Select(c => c.Key).SequenceEqual(first), "Vendor sort changed child order or expansion");
        shell.SortOrder = 0;
        SearchFor("s7-s(12|15)00");
        shell.UseRegex = true; Pump(160);
        Check(shell.VisibleRows.Count == 2 && shell.VisibleRows.All(r => !r.IsGroup) &&
            !Named("SortCatalog").IsEffectivelyEnabled, "Original flat regex results");
        Select("FormSiemensS1500");
        Right("FormSiemensS1200");
        Check(Item("定位配套虚拟服务器").IsEffectivelyEnabled && Item("加入常用").IsEffectivelyEnabled && shell.DocumentCount == 0,
            "Wrong protocol menu");
        Choose("加入常用");
        Check(shell.IsFavorite("FormSiemensS1200") && !shell.IsFavorite("FormSiemensS1500"), "Favorite applied to previous selection");
        SearchFor("");
        Shortcut(PhysicalKey.Escape, RawInputModifiers.None);
        Check(shell.VisibleRows.Any(r => r.Key == "FormSiemensS1200") && !shell.UseRegex, "Search lost expanded vendor");
        Select("FormSiemensS1200");
        shell.Servers.CatalogFilter = 2;
        shell.Servers.Search = "MQTT";
        Click(Named("LocateServer"));
        Check(shell.Servers.Choice?.Page.Key == "FormS7Server" && shell.ServerCount == 0 && shell.Servers.Empty,
            "Pair lookup should preselect S7 and stay stopped");
        SearchFor("FormModbus");
        Select("FormModbusServer");
        Click(Named("FavoriteDevice"));
        Select("FormModbus");
        Click(Named("FavoriteDevice"));
        Check(shell.FavoriteCount == 3, "Star action");
        Click(Named("OpenFromCatalog"));
        Check(shell.ActiveSession is { IsConnected: false, IsServerRunning: false, Page.Key: "FormModbus" }, "Open connected automatically");
        shell.Save(shell.ActiveSession!, "演示:Modbus");
        Select("FormModbus");
        Right("FormModbus");
        Choose("查找已保存连接");
        Check(shell.SavedQuery == "FormModbus" && shell.SavedRows.Last().Entry?.Form == "FormModbus", "Saved protocol lookup");
        SearchFor("FormKuka");
        Select("FormKuka");
        Shortcut(PhysicalKey.D);
        Check(shell.IsFavorite("FormKuka") && shell.FavoriteCount == 4, "Ctrl+D");
        var restored = new WorkspaceViewModel(store);
        Check(restored.FavoriteCount == 4 && restored.Saved.Count == 1 && !restored.OnlyFavorites, "Favorite persistence");
        Check(DeviceCatalog.Pages.Values.All(p => !p.IsFavorite && !p.IsSearchResult), "Leaked to shared catalog");
        shell.ClearFilterCommand.Execute(null);
        Pump(120);
        Click(Named("OnlyFavorites"));
        Check(shell.VisibleRows.Count == 4 && shell.VisibleRows.All(row => row.IsFavorite), "Favorite filter");
        shell.OnlyServers = true;
        Check(shell.VisibleRows.Single().Key == "FormModbusServer", "Combine server and favorite filters");
        shell.OnlyServers = false;
        Select("FormKuka");
        shell.Servers.CatalogFilter = 1;
        shell.Servers.Search = "MQTT";
        Right("FormKuka");
        Choose("定位配套虚拟服务器");
        Check(shell.Servers.Choice is { Page.Key: "FormKuka", Derived: true } && shell.Servers.Empty &&
            shell.DocumentCount == 1 && shell.ServerCount == 0, "KUKA locate changed the running instances");
        foreach (var kind in shell.Servers.Matches)
        {
            Check(WorkspaceViewModel.ServerKeyFor(kind.Page) == kind.Page.Key, "Misdirected center entry " + kind.Page.Key);
        }
        Check(shell.Servers.Matches.Length == DeviceCatalog.Pages.Values.Count(ServerChoice.Available), "Category was not reset");
        window.Width = 1000; window.Height = 700;
        Pump(350);
        Capture("catalog-favorites");
        Click(Named("ExplorerDemo"));
        WaitUntil(() => shell.ActiveSession is { Page.Key: "FormKuka", IsBusy: false }, "No KUKA simulation");
        Check(shell.DocumentCount == 2 && shell.ActiveSession!.IsConnected && shell.ActiveSession.IsServerRunning, "KUKA local demo failed");
        Select("FormKuka");
        Click(Named("FavoriteDevice"));
        Check(shell.Selection == null && shell.VisibleRows.Count == 3 && restored.IsFavorite("FormKuka"), "Unfavorite stale row or settings alias");
        shell.ClearFilterCommand.Execute(null);
        SearchFor("Siemens");
        shell.Dark = true;
        Select("FormSiemensS1200");
        Capture("catalog-search-small");
        Await(window.CloseDocumentsAsync());
        Check(shell.ServerCount == 0, "Explorer leaked listener");
        Console.WriteLine("Device list: vendor order, regex, expansion, right-click, favorites, protocol filters, server pairing, KUKA and bookmarks passed.");
    }
}
