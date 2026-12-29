using Avalonia.Controls;

namespace Xbr.Desktop.Views;

public partial class FieldView : UserControl
{
    public FieldView()
    {
        InitializeComponent();
        BenchPending.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && BenchPending.IsVisible)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => BenchPending.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
        };
    }
}
