using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Xbr.Desktop.Views;

/// <summary>
/// Instantiate an expensive form once, when the owning tab or panel is first displayed.
/// Retain the same editor (including the caret and unsaved text) for subsequent visits.
/// </summary>
public sealed class DeferredPanel : Decorator
{
    public IDataTemplate? Template { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        EnsureContent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == DataContextProperty) EnsureContent();
    }

    private void EnsureContent()
    {
        if (Child == null && IsVisible && DataContext != null && TopLevel.GetTopLevel(this) != null)
            Child = Template?.Build(DataContext);
    }
}
