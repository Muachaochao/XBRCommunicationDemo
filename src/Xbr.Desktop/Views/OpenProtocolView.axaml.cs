using Avalonia.Controls;

namespace Xbr.Desktop.Views;

public partial class OpenProtocolView : UserControl
{
    public OpenProtocolView()
    {
        InitializeComponent();
        _ = new ProtocolRefresh(this);
    }
}
