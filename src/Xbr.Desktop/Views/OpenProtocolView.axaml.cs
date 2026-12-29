using Avalonia.Controls;
using Avalonia.Threading;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class OpenProtocolView : UserControl
{
    // Socket callbacks run on worker threads. Coalesce bursts before binding the latest snapshot.
    private int queued;
    private OpenInbox? source;
    private readonly DispatcherTimer peerCheck = new() { Interval = TimeSpan.FromSeconds(1) };

    public OpenProtocolView()
    {
        InitializeComponent();
        peerCheck.Tick += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) => { peerCheck.Start(); Attach(); };
        DataContextChanged += (_, _) => { if (peerCheck.IsEnabled) Attach(); };
        DetachedFromVisualTree += (_, _) => { peerCheck.Stop(); Detach(); };
    }

    private void Attach()
    {
        Detach();
        if (DataContext is not OpenWorkspace workspace) return;
        source = workspace.Service.Inbox;
        source.Changed += Schedule;
        workspace.Refresh(true);
    }

    private void Detach()
    {
        if (source != null) source.Changed -= Schedule;
        source = null;
    }

    private void Schedule()
    {
        if (Interlocked.Exchange(ref queued, 1) == 0) _ = DispatchAsync();
    }

    private async Task DispatchAsync()
    {
        await Task.Delay(125).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref queued, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        if (source != null && IsEffectivelyVisible && DataContext is OpenWorkspace workspace) workspace.Refresh();
    }
}
