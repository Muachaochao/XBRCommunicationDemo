using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TKCode.Arc;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

public partial class MainWindow
{
    private bool exitApproved;
    private WindowPlacement? normalFrame;
    private bool wasMaximized;
    private bool isShown;

    private void InitializeWindowOptions()
    {
        // Only apply a saved normal frame that can still be located on this desktop.
        if (Model.Options is { RememberWindow: true, Placement: { } saved } &&
            double.IsFinite(saved.Width) && double.IsFinite(saved.Height) &&
            saved.Width >= MinWidth && saved.Height >= MinHeight)
        {
            var point = new PixelPoint(saved.Left, saved.Top);
            if (Screens.ScreenFromPoint(point) is { } screen)
            {
                var area = screen.WorkingArea;
                var scale = screen.Scaling;
                var rectangle = FitToScreen(saved, area, scale, MinWidth, MinHeight);
                Width = rectangle.Width;
                Height = rectangle.Height;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(rectangle.Left, rectangle.Top);
                normalFrame = rectangle;
                wasMaximized = saved.Maximized;
                if (saved.Maximized) WindowState = WindowState.Maximized;
            }
        }
        Opened += (_, _) => { isShown = true; RememberNormalBounds(); };
        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState is WindowState.Normal or WindowState.Maximized)
                wasMaximized = WindowState == WindowState.Maximized;
        };
        QuitDialog.Opened += (_, _) => Dispatcher.UIThread.Post(() => StayOpen.Focus());
    }

    // The title bar must remain within the selected display even after a DPI or taskbar change.
    public static WindowPlacement FitToScreen(WindowPlacement frame, PixelRect area, double scale, double minWidth, double minHeight)
    {
        if (scale <= 0 || !double.IsFinite(scale)) scale = 1;
        var width = Math.Clamp(frame.Width, minWidth, Math.Max(minWidth, area.Width / scale - 16));
        var height = Math.Clamp(frame.Height, minHeight, Math.Max(minHeight, area.Height / scale - 48));
        int lastX = Math.Max(area.X, area.Right - (int)Math.Ceiling((width + 16) * scale));
        int lastY = Math.Max(area.Y, area.Bottom - (int)Math.Ceiling((height + 48) * scale));
        return new(Math.Clamp(frame.Left, area.X, lastX), Math.Clamp(frame.Top, area.Y, lastY), width, height, frame.Maximized);
    }

    private void RememberNormalBounds()
    {
        if (!isShown || WindowState != WindowState.Normal || ClientSize.Width < MinWidth || ClientSize.Height < MinHeight) return;
        if (Screens.ScreenFromPoint(Position) == null) return;
        normalFrame = new(Position.X, Position.Y, ClientSize.Width, ClientSize.Height, false);
    }

    private void RememberWindow()
    {
        if (!Model.Options.RememberWindow) { Model.Options.Placement = null; return; }
        RememberNormalBounds();
        if (normalFrame is { } last) Model.Options.Placement = last with { Maximized = wasMaximized };
    }

    private void PreferencesClicked(object? sender, RoutedEventArgs e) => OpenSettings();
    private void OpenSettings()
    {
        if (closing || QuitDialog.IsOpen) return;
        OptionsDrawer.Open();
    }

    private void OnWriteAccepted(MainViewModel doc, string address)
    {
        if (closing || Model.Options.QuietWrite || Model.ActiveSession != doc) return;
        try
        {
            var host = ToastHost.GetStack(this);
            host.Margin = new Thickness(0, 0, 0, 26);
            Toast.Show(this, "写入成功", ToastKind.Success, $"{doc.DeviceTitle}  ·  {address}", null, TimeSpan.FromSeconds(2), "write-status");
        }
        catch (Exception ex) { Model.Notify($"已写入 {address}，通知显示失败 · {ex.Message}"); }
    }

    private bool AskBeforeClosing(WindowClosingEventArgs e)
    {
        if (exitApproved || !Model.Options.ConfirmExit || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return false;
        if (QuitDialog.IsOpen) return true;
        if (OptionsDrawer.IsOpen) OptionsDrawer.Close(null);
        if (QuickOpen.IsOpen) QuickOpen.Close();
        ExitSummary.Text = Model.DocumentCount == 0 ? "确认退出 XBR 通信工作台？" :
            $"已打开 {Model.DocumentCount} 个文档，{Model.ConnectedCount} 个连接，{Model.ServerCount} 个服务端，{Model.MonitoringCount} 项采集。\n退出后将停止运行并关闭文档，未保存的更改会丢失。";
        QuitDialog.Open();
        return true;
    }

    private void CancelExit(object? sender, RoutedEventArgs e) => QuitDialog.Close(null);
    private void ConfirmExit(object? sender, RoutedEventArgs e)
    {
        exitApproved = true;
        QuitDialog.Close(null);
        Dispatcher.UIThread.Post(Close);
    }
}
