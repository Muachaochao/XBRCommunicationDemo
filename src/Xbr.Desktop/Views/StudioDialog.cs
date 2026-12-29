using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ArcButton = TKCode.Arc.Button;
using TKCode.Arc;

namespace Xbr.Desktop.Views;

internal static class StudioDialog
{
    public static async Task<bool> Confirm(Window owner, string title, string text, string primary) =>
        await Prompt(owner, title, text, primary, null) != null;

    public static Task<string?> Prompt(Window owner, string title, string text, string primary, string? initial)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 436,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = owner.Icon
        };
        var field = new TextBox { Text = initial ?? "", MaxLength = 160, IsVisible = initial != null, PlaceholderText = "连接名称" };
        var ok = new ArcButton { Content = primary, Variant = ButtonVariant.Primary, IsDefault = true, MinWidth = 78 };
        var cancel = new ArcButton { Content = "取消", Variant = ButtonVariant.Secondary, IsCancel = true, MinWidth = 78 };
        var invalid = new TextBlock { Foreground = Brushes.IndianRed, IsVisible = false, Text = "请填写连接名称。" };
        ok.Click += (_, _) =>
        {
            invalid.IsVisible = initial != null && string.IsNullOrWhiteSpace(field.Text);
            if (!invalid.IsVisible) dialog.Close(field.Text ?? "");
            else field.Focus();
        };
        cancel.Click += (_, _) => dialog.Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        dialog.Content = new StackPanel
        {
            Spacing = 15,
            Margin = new Thickness(22),
            Children =
            {
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 22 }, field, invalid, buttons
            }
        };
        dialog.Opened += (_, _) =>
        {
            if (initial != null) { field.Focus(); field.SelectAll(); }
            else cancel.Focus();
        };
        return dialog.ShowDialog<string?>(owner);
    }
}
