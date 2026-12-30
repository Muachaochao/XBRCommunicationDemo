using Avalonia.Interactivity;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class MainWindow
{
    private DockPane? activityPane;
    public ActivityViewModel? ActivityMonitor { get; private set; }

    private void MonitorClicked(object? sender, RoutedEventArgs e) => OpenActivity();
    private void OnlineClicked(object? sender, RoutedEventArgs e) => OpenActivity(0, 1);
    private void SamplingClicked(object? sender, RoutedEventArgs e) => OpenActivity(0, 2);
    private void JournalClicked(object? sender, RoutedEventArgs e) => OpenActivity(1);

    public void OpenActivity(int tab = 0, int filter = 0)
    {
        if (closing) return;
        var selected = Model.ActiveSession;
        if (activityPane == null)
        {
            var view = new ActivityView();
            var monitor = ActivityMonitor = new ActivityViewModel();
            foreach (var (pane, vm) in documents) monitor.Add(vm, () => FullTitle(pane));
            monitor.Navigate += ActivateSession;
            monitor.Copy += DuplicateSession;
            monitor.Close += CloseSession;
            monitor.ViewChanged += () => ShowMonitorStatus(monitor);
            monitor.StartDemo += () => OpenPage(Models.DeviceCatalog.Page("FormModbus"), null, true);
            view.Start(monitor);
            activityPane = new DockPane("activity", "通信监视", view)
            {
                Icon = Lucide.Geometry(LucideIconKind.Activity),
                CanAutoHide = false,
                CanMove = true,
                CanFloat = true,
                CanClose = true
            };
            var group = activeDocument?.Group is { IsDocumentGroup: true } current ? current : home.Group;
            Workbench.Open(activityPane, group != null ? DockTarget.Into(group) : DockTarget.DocumentArea(DockPosition.Center));
        }
        Workbench.Activate(activityPane);
        ActivateDocument(activityPane);
        ActivityMonitor!.Show(tab, filter, tab == 0 ? selected : null);
        if (activityPane.Content is ActivityView surface && tab == 0) surface.Reveal(ActivityMonitor.Selected);
        ShowMonitorStatus(ActivityMonitor);
    }

    private void ShowMonitorStatus(ActivityViewModel monitor)
    {
        Model.Notify(monitor.Activity ? "活动文档 · 双击定位" : "报文日志 · 仅汇总已开启的设备记录与运行事件");
    }

    private async Task ReleaseActivityAsync(DockPane pane)
    {
        var view = pane.Content as ActivityView;
        activityPane = null;
        ActivityMonitor = null;
        pane.Content = null;
        ActivateDocument(Workbench.ActivePane);
        if (view == null) return;
        var task = view.DisposeAsync().AsTask();
        pendingClosures.Add(task);
        try { await task; }
        catch (Exception ex) { Model.Notify("关闭通信监视失败 · " + ex.Message, true); }
        finally { pendingClosures.Remove(task); }
    }

    private void CloseSession(MainViewModel session)
    {
        var pane = documents.FirstOrDefault(p => p.Value == session).Key;
        if (pane != null) CloseDocument(pane);
    }

    private async void DuplicateSession(MainViewModel session)
    {
        if (session.IsUtility || closing) return;
        MainViewModel? copy = null;
        try
        {
            var name = session.DisplayName + " · 副本";
            var settings = session.Snapshot(Guid.NewGuid().ToString("N"), name);
            copy = new MainViewModel(session.Page);
            copy.Restore(settings);
            copy.BookmarkId = null;
            AttachDocument(copy, true);
            Model.Notify("已复制连接参数 · 未启动连接、监听或采集");
        }
        catch (Exception ex)
        {
            if (copy != null && !documents.ContainsValue(copy))
            {
                try { await copy.CloseAsync(); } catch (Exception cleanup) { System.Diagnostics.Debug.WriteLine(cleanup.Message); }
            }
            if (ActivityMonitor != null) ActivityMonitor.Notice = "无法复制配置 · " + ex.Message;
            Model.Notify(ex.Message, true);
        }
    }
    private void CycleDocument(int direction)
    {
        // A dictionary reuses removed entries. Follow the dock's actual tab
        // order after a close, reopen or drag, including any detached panes.
        var panes = Workbench.Workspace.AllPanes().Where(documents.ContainsKey)
            .Concat(documents.Keys).Distinct().ToArray();
        if (panes.Length == 0) return;
        var current = Array.IndexOf(panes, activeDocument);
        var next = current < 0 ? (direction > 0 ? 0 : panes.Length - 1) : (current + direction + panes.Length) % panes.Length;
        Workbench.Activate(panes[next]);
        ActivateDocument(panes[next]);
    }
}
