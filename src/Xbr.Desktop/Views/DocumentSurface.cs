using Avalonia;
using Avalonia.Controls;

namespace Xbr.Desktop.Views;

/// <summary>
/// DockPane can move between visual parents or leave the visual tree on tab changes.
/// Keep the logical owner of an open device in MainWindow so its complete logical tree
/// does not have to detach, reapply styles and resolve resources on every activation.
/// Loaded, Unloaded, hit testing and rendering still follow the visible dock group.
/// </summary>
internal sealed class DocumentSurface : Control
{
    public DocumentSurface(DeviceView view)
    {
        View = view;
        VisualChildren.Add(view);
    }

    public DeviceView View { get; }

    protected override Size MeasureOverride(Size availableSize)
    {
        View.Measure(availableSize);
        return View.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        View.Arrange(new Rect(finalSize));
        return finalSize;
    }

    public void Disconnect() => VisualChildren.Remove(View);
}
