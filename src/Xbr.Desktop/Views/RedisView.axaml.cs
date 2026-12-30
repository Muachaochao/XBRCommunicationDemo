using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class RedisView : UserControl
{
    private RedisPanel? observed;
    public RedisView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Attach(DataContext as RedisPanel);
        DetachedFromVisualTree += (_, _) => Attach(null);
        DataContextChanged += (_, _) => { if (this.IsAttachedToVisualTree()) Attach(DataContext as RedisPanel); };
        RdCommand.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || observed is not { CanAct: true } vm) return;
            e.Handled = true;
            vm.CommandLineCommand.Execute(null);
        };
        RdFilter.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || observed is not { CanAct: true } vm) return;
            e.Handled = true;
            vm.BrowseCommand.Execute(null);
        };
    }

    private void Attach(RedisPanel? value)
    {
        if (observed != null) observed.PropertyChanged -= StateChanged;
        observed = value;
        if (observed != null) observed.PropertyChanged += StateChanged;
    }

    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RedisPanel.HasConfirmation) && observed?.HasConfirmation == true)
            Dispatcher.UIThread.Post(() =>
            {
                if (observed?.HasConfirmation == true)
                {
                    RdCancel.BringIntoView();
                    RdCancel.Focus();
                }
            }, DispatcherPriority.Loaded);
    }
}
