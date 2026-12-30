using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Xbr.Studio;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<App>()
        .UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
}

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var window = new StudioWindow();
            desktop.MainWindow = window;
            if (args is ["--self-check", var file])
            {
                window.ShowInTaskbar = false;
                window.WindowState = Avalonia.Controls.WindowState.Minimized;
                window.Opened += async (_, _) => await window.SelfCheckAsync(file);
            }
            else if (args is ["--demo"] or ["--demo", _])
            {
                window.Opened += async (_, _) => await window.OpenDemoAsync(args.Length == 2 ? args[1] : "modbus-tcp");
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
