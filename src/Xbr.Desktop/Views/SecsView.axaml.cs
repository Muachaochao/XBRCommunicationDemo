using Avalonia.Controls;

namespace Xbr.Desktop.Views;

public partial class SecsView : UserControl
{
    public SecsView()
    {
        InitializeComponent();
        _ = new ProtocolRefresh(this);
    }
}
