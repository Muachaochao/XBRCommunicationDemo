using Avalonia;
using TKCode.Arc;
using TKCode.Arc.Localization;
using System;

namespace Xbr.Desktop;

public sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .ConfigureWorkbench()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}

public static class WorkbenchBuilder
{
    public static AppBuilder ConfigureWorkbench(this AppBuilder builder) =>
        builder.UseArc(arc => arc.UseArcControls().UseArcDock().UseArcBlocksApp().UseArcDataGrid().UseArcHighlighting()
            .UseLanguages(LanguageTag.Parse("zh-CN"), [LanguageTag.Parse("zh-CN"), LanguageTag.Parse("en-US")])
            .WithTheme(t => t.Appearance(ArcAppearance.Light).Accent(ArcAccentPreset.Blue).Compact()));
}
