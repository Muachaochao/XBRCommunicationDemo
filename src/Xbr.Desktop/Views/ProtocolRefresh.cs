using Avalonia.Controls;
using Avalonia.Threading;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

internal sealed class ProtocolRefresh
{
    // Socket callbacks run on worker threads. Coalesce bursts before binding the latest snapshot.
    private int queued;
    private readonly UserControl owner;
    private IProtocolFeed? source;
    private readonly DispatcherTimer peerCheck = new() { Interval = TimeSpan.FromSeconds(1) };

    public ProtocolRefresh(UserControl owner)
    {
        this.owner = owner;
        peerCheck.Tick += (_, _) => Refresh();
        owner.AttachedToVisualTree += (_, _) => { peerCheck.Start(); Attach(); };
        owner.DataContextChanged += (_, _) => { if (peerCheck.IsEnabled) Attach(); };
        owner.DetachedFromVisualTree += (_, _) => { peerCheck.Stop(); Detach(); };
    }

    private void Attach()
    {
        Detach();
        if (owner.DataContext is not IProtocolFeed workspace) return;
        source = workspace;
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
        if (owner.IsEffectivelyVisible) source?.Refresh();
    }
}
