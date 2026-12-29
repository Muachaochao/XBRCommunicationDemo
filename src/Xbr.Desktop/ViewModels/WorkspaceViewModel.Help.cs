using CommunityToolkit.Mvvm.ComponentModel;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel
{
    [ObservableProperty] private string releaseQuery = "";
    [ObservableProperty] private string keyQuery = "";
    public ReleaseItem[] ReleaseItems => ReleaseItem.All.Where(row =>
        GuideMatches($"{row.Number} {row.Area} {row.Description} {row.Query}", ReleaseQuery)).ToArray();

    public KeyGuide[] KeyItems => KeyGuide.All.Where(row =>
        GuideMatches($"{row.Scope} {row.Keys} {row.Description}", KeyQuery)).ToArray();

    public bool NoReleaseItems => ReleaseItems.Length == 0;
    public bool NoKeyItems => KeyItems.Length == 0;
    private static bool GuideMatches(string text, string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (text.Contains(input.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var query = DeviceCatalog.NormalizeQuery(input);
        return query.Length != 0 && DeviceCatalog.NormalizeQuery(text).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    partial void OnReleaseQueryChanged(string value)
    {
        OnPropertyChanged(nameof(ReleaseItems));
        OnPropertyChanged(nameof(NoReleaseItems));
    }
    partial void OnKeyQueryChanged(string value)
    {
        OnPropertyChanged(nameof(KeyItems));
        OnPropertyChanged(nameof(NoKeyItems));
    }
}
