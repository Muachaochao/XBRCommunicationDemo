using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel
{
    public WorkspaceOptions Options { get; } = new();

    private void InitializeOptions()
    {
        Options.Changed += updated =>
        {
            foreach (var session in documents)
                session.ApplyOptions(Options, updated);
            Persist();
        };
    }
}

public sealed partial class WorkspaceOptions : ObservableObject
{
    [ObservableProperty] private bool pinWindow;
    [ObservableProperty] private bool rememberWindow;
    [ObservableProperty] private bool confirmExit;
    [ObservableProperty] private bool fixedPanel;
    [ObservableProperty] private bool showMilliseconds;
    [ObservableProperty] private bool quietWrite;
    [ObservableProperty] private bool continueTimers;
    [ObservableProperty] private bool boolAsBits;

    internal WindowPlacement? Placement { get; set; }
    internal event Action<string?>? Changed;
    private bool loading;
    public WorkspaceOptions() => PropertyChanged += (_, e) =>
    {
        if (loading) return;
        if (!RememberWindow) Placement = null;
        Changed?.Invoke(e.PropertyName);
    };

    internal WorkspacePreferences Save() => new(PinWindow, RememberWindow, ConfirmExit, FixedPanel, ShowMilliseconds,
        QuietWrite, ContinueTimers, BoolAsBits, RememberWindow ? Placement : null);

    internal void Load(WorkspacePreferences settings)
    {
        loading = true;
        PinWindow = settings.PinWindow;
        RememberWindow = settings.RememberWindow;
        ConfirmExit = settings.ConfirmExit;
        FixedPanel = settings.FixedPanel;
        ShowMilliseconds = settings.ShowMilliseconds;
        QuietWrite = settings.QuietWrite;
        ContinueTimers = settings.ContinueTimers;
        BoolAsBits = settings.BoolAsBits;
        Placement = RememberWindow ? settings.Placement : null;
        loading = false;
    }

    [RelayCommand]
    private void Reset()
    {
        Load(new());
        Changed?.Invoke(null);
    }
}

public partial class MainViewModel
{
    [ObservableProperty] private bool fixedPanel;
    private bool showMilliseconds;
    private bool boolAsBits;
    private bool continueWriteErrors;
    internal event Action<MainViewModel, string>? WriteAccepted;
    internal string ClockPattern => showMilliseconds ? "[HH:mm:ss.fff] " : "[HH:mm:ss] ";

    internal void ApplyOptions(WorkspaceOptions options, string? changed = null)
    {
        FixedPanel = options.FixedPanel;
        showMilliseconds = options.ShowMilliseconds;
        boolAsBits = options.BoolAsBits;
        if (changed is null or nameof(WorkspaceOptions.ContinueTimers))
        {
            ContinueReadErrors = options.ContinueTimers;
            continueWriteErrors = options.ContinueTimers;
            if (WriteReview) CancelRepeatedWrite();
        }
        UpdateReplies();
    }
}
