using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using TKCode.Arc;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class MainWindow
{
    // Never use a shortened visual caption as a document key. Full titles
    // continue to drive F7, search, duplicate numbering and the window title.
    private sealed record DocumentTitle(string Full, string Compact, string Suffix, Geometry? Icon);
    private readonly Dictionary<DockPane, DocumentTitle> titles = [];
    private readonly List<ClosedPage> recentClosed = [];
    private sealed record ClosedPage(string Key, ConnectionBookmark? Settings);
    private bool fitPending;
    private string FullTitle(DockPane pane) => titles.TryGetValue(pane, out var name) ? name.Full : pane.Title ?? "";

    private void AssignTitle(DockPane pane, MainViewModel vm, string label)
    {
        var full = UniqueTitle(label, pane);
        var suffix = full[label.Length..].Trim();
        var compact = vm.DisplayName == vm.DeviceTitle && vm.BookmarkId == null
            ? vm.Page.Label : vm.DisplayName.Split(':').Last().Trim();
        // A center listener's port must survive abbreviation.
        int dot = label.LastIndexOf(" · ", StringComparison.Ordinal);
        if (label != vm.DisplayName && dot >= 0)
            suffix = label[dot..].Trim() + suffix;
        var icon = titles.TryGetValue(pane, out var old) ? old.Icon : pane.Icon;
        titles[pane] = new(full, compact, suffix, icon);
        pane.Title = full;
        SetWindowTitle();
        QueueTitleLayout();
    }

    private void SetWindowTitle()
    {
        Title = activeDocument != null && titles.TryGetValue(activeDocument, out var current)
            ? current.Full + "  ·  XBR 通信工作台" : "XBR Communication Studio  ·  工业通信工作台";
    }
    private void TrackDocumentSizes()
    {
        Workbench.LayoutChanged += (_, _) => QueueTitleLayout();
        Workbench.SizeChanged += (_, _) => QueueTitleLayout();
        Closed += (_, _) => recentClosed.Clear();
    }
    private void QueueTitleLayout()
    {
        if (fitPending || closing || titles.Count == 0) return;
        fitPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            fitPending = false;
            if (closing) return;
            foreach (var group in titles.Keys.Select(p => p.Group).OfType<DockGroup>().Distinct().ToArray())
                FitTitles(group);
        }, DispatcherPriority.Loaded);
    }

    private void FitTitles(DockGroup group)
    {
        if (group.ActivePane?.Content is not Control visible || visible.Bounds.Width <= 0) return;
        var tabs = group.Panes.Where(titles.ContainsKey).ToArray();
        if (tabs.Length == 0) return;
        double TextWidth(string text) => new FormattedText(text, CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily), 13, Brushes.Black).WidthIncludingTrailingWhitespace;
        // Reserve the group menu and the native close button. Arc keeps its
        // scrolling tab list for very large sets and narrow split panes.
        var reserved = group.Panes.Where(p => !titles.ContainsKey(p)).Sum(p => TextWidth(FullTitle(p)) + 63);
        var available = visible.Bounds.Width - 50 - reserved;
        var compact = tabs.Sum(p => TextWidth(titles[p].Full) + 67) > available;
        var budget = available / tabs.Length;
        bool showIcon = !compact || budget >= 112;
        double textRoom = Math.Max(44, budget - (showIcon ? 67 : 47));
        var used = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var pane in tabs)
        {
            var t = titles[pane];
            var label = t.Full;
            if (compact)
            {
                string Short(string suffix)
                {
                    string tail = suffix.Length == 0 ? "" : " " + suffix;
                    string head = TextWidth(t.Full) <= textRoom ? t.Full : t.Compact;
                    if (head == t.Full && TextWidth(t.Full) <= textRoom && suffix == t.Suffix) return t.Full;
                    if (TextWidth(head + tail) <= textRoom) return head + tail;
                    var cuts = StringInfo.ParseCombiningCharacters(head);
                    if (cuts.Length < 2) return head + tail;
                    int first = 1, last = cuts.Length - 1;
                    while (first < last)
                    {
                        int mid = (first + last + 1) / 2;
                        if (TextWidth(head[..cuts[mid]] + "…" + tail) <= textRoom) first = mid;
                        else last = mid - 1;
                    }
                    return head[..cuts[first]] + "…" + tail;
                }
                label = Short(t.Suffix);
                for (int n = 2; used.Contains(label); n++) label = Short("· " + n);
            }
            used.Add(label);
            if (pane.Title != label) pane.Title = label;
            Geometry? icon = showIcon ? t.Icon : null;
            if (pane.Icon != icon) pane.Icon = icon;
        }
    }

    private void RememberClosed(MainViewModel vm)
    {
        if (closing) return;
        ConnectionBookmark? settings = null;
        if (!vm.IsUtility)
        {
            try { settings = vm.Snapshot(vm.BookmarkId ?? Guid.NewGuid().ToString("N"), vm.DisplayName); }
            catch (Exception ex)
            {
                // An unfinished field must never prevent closing the device.
                System.Diagnostics.Debug.WriteLine("Closed page uses defaults: " + ex.Message);
            }
        }
        recentClosed.Add(new(vm.Page.Key, settings));
        if (recentClosed.Count > 8) recentClosed.RemoveAt(0);
        RestoreTab.IsEnabled = true;
    }
    private void ReopenClosed(object? sender, RoutedEventArgs e)
    {
        if (closing || recentClosed.Count == 0) { Model.Notify("本次会话暂无已关闭的设备页。"); return; }
        var record = recentClosed[^1];
        try
        {
            OpenDevice(record.Key, record.Settings, restoreClosed: true);
            recentClosed.RemoveAt(recentClosed.Count - 1);
            RestoreTab.IsEnabled = recentClosed.Count > 0;
            Model.Notify((record.Settings == null ? "已按默认参数重新打开" : "已恢复设备参数") + " · 未连接或启动服务");
        }
        catch (Exception error) { Model.Notify("无法恢复文档 · " + error.Message, true); }
    }

    private void CopyActive(object? sender, RoutedEventArgs e)
    {
        if (Model.ActiveSession is not { IsUtility: false } vm) { Model.Notify("请先选中一个设备文档。"); return; }
        DuplicateSession(vm);
    }
    private void NextTab(object? sender, RoutedEventArgs e) => CycleDocument(1);
    private void PreviousTab(object? sender, RoutedEventArgs e) => CycleDocument(-1);

    private void ToggleGroup(object? sender, RoutedEventArgs e)
    {
        if (Model.LockLayout) { Model.Notify("布局已锁定。请在视图菜单中取消锁定。"); return; }
        if (Workbench.ActivePane?.Group is { IsDocumentGroup: true } group) Workbench.ToggleMaximize(group);
        else Model.Notify("请先选中一个文档。");
    }

    private void SplitRight(object? sender, RoutedEventArgs e) => ArrangeActive(DockPosition.Right);
    private void SplitBelow(object? sender, RoutedEventArgs e) => ArrangeActive(DockPosition.Bottom);
    private void MoveHome(object? sender, RoutedEventArgs e) => ArrangeActive(DockPosition.Center);
    public void ArrangeActive(DockPosition position)
    {
        if (Model.LockLayout) { Model.Notify("布局已锁定。请在视图菜单中取消锁定。"); return; }
        if (activeDocument is not { Group: { IsDocumentGroup: true } group } pane || home.Group is not { } mainGroup)
        { Model.Notify("请先选中一个设备文档。"); return; }
        if (position == DockPosition.Center && group == mainGroup) { Model.Notify("当前文档已在主标签组。"); return; }
        if (position != DockPosition.Center && group.Panes.Count <= 1) { Model.Notify("当前标签组只有一个文档。"); return; }
        var target = position == DockPosition.Center ? DockTarget.Into(mainGroup) : DockTarget.Split(group, position);
        if (!Workbench.Move(pane, target)) { Model.Notify("无法移动当前文档。", true); return; }
        Workbench.Activate(pane);
        ActivateDocument(pane);
        QueueTitleLayout();
        Model.Notify(FullTitle(pane) + (position == DockPosition.Center ? " · 返回主标签组" : " · 分组显示"));
    }
}
