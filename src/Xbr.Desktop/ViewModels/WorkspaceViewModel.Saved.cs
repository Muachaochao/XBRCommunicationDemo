using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed record SavedRow(string Key, string Title, string Path, int Depth, int Total,
    bool Expanded, ConnectionBookmark? Entry, bool Open)
{
    public bool Group => Entry == null;
    public string Detail => Entry?.Detail ?? "";
    public Bitmap? Icon => Entry?.Icon;
    public Thickness Indent => new(Math.Min(Depth, 5) * 13, 0, 0, 0);
    public string Description => Group ? $"{Path}  ·  {Total} 条记录" : $"{Path}  ·  {DeviceCatalog.Page(Entry!.Form).Label}  ·  {Detail}";
}

public sealed partial class WorkspaceViewModel
{
    private sealed class Branch(string path)
    {
        public string Path { get; } = path;
        public int Total;
        public Dictionary<string, Branch> Folders { get; } = new(StringComparer.Ordinal);
        public List<ConnectionBookmark> Items { get; } = [];
    }

    private readonly HashSet<string> folded = new(StringComparer.Ordinal);
    [ObservableProperty] private string savedQuery = "";
    [ObservableProperty] private SavedRow[] savedRows = [];
    [ObservableProperty] private SavedRow? selectedSavedRow;
    public bool NoSavedMatch => HasSaved && SavedRows.Length == 0;
    public bool HasSavedSelection => SelectedSavedRow != null;
    public bool HasSavedRecord => SelectedSavedRow?.Entry != null;
    public string SavedCount => $"保存列表  ·  {Saved.Count}";
    public event Action<MainViewModel>? SavedSessionRequested;
    public event Action<MainViewModel>? SavedNameChanged;

    private static string[] PathParts(string name) => name.Split(':', StringSplitOptions.TrimEntries);
    private static string LeafName(string name) => PathParts(name)[^1];
    public static string ValidateSavedName(string name) => ConnectionBookmark.ValidateName(name);

    private static bool InFolder(string name, string path) =>
        string.Join(':', PathParts(name)).StartsWith(path + ":", StringComparison.Ordinal);

    partial void OnSelectedSavedRowChanged(SavedRow? value)
    {
        SelectedBookmark = value?.Entry;
        OnPropertyChanged(nameof(HasSavedSelection));
        OnPropertyChanged(nameof(HasSavedRecord));
    }
    partial void OnSavedQueryChanged(string value) => RefreshSaved();

    // Match the original Name="line:station:device" paths, but materialize only
    // expanded rows so the sidebar can virtualize a long device list.
    private void RefreshSaved(string? preferred = null)
    {
        var keep = preferred ?? SelectedSavedRow?.Key;
        var input = SavedQuery?.Trim() ?? "";
        var root = new Branch("");
        foreach (var saved in Saved)
        {
            if (input.Length != 0)
            {
                var device = DeviceCatalog.Page(saved.Form);
                string search = $"{saved.Name} {saved.Detail} {saved.Form} {device.Label} {device.Group}";
                if (!search.Contains(input, StringComparison.OrdinalIgnoreCase) &&
                    !(DeviceCatalog.NormalizeQuery(input) is { Length: > 0 } needle &&
                     DeviceCatalog.NormalizeQuery(search).Contains(needle, StringComparison.OrdinalIgnoreCase))) continue;
            }
            var sections = PathParts(saved.Name);
            var current = root;
            for (int i = 0; i < Math.Min(15, sections.Length - 1); i++)
            {
                var folder = sections[i];
                string path = current.Path.Length == 0 ? folder : current.Path + ":" + folder;
                if (!current.Folders.TryGetValue(folder, out var child))
                    current.Folders[folder] = child = new Branch(path);
                child.Total++;
                current = child;
                if (preferred == "item:" + saved.Id) folded.Remove(path);
            }
            current.Items.Add(saved);
        }
        var open = documents.Where(d => d.BookmarkId != null).Select(d => d.BookmarkId).ToHashSet();
        var rows = new List<SavedRow>();
        void Append(Branch branch, int depth)
        {
            foreach (var (title, group) in branch.Folders)
            {
                bool expanded = input.Length > 0 || !folded.Contains(group.Path);
                rows.Add(new("folder:" + group.Path, title, group.Path, depth, group.Total, expanded, null, false));
                if (expanded) Append(group, depth + 1);
            }
            foreach (var item in branch.Items)
                rows.Add(new("item:" + item.Id, LeafName(item.Name), item.Name, depth, 1, false, item, open.Contains(item.Id)));
        }
        Append(root, 0);
        SavedRows = rows.ToArray();
        SelectedSavedRow = SavedRows.FirstOrDefault(row => row.Key == keep);
        OnPropertyChanged(nameof(HasSaved));
        OnPropertyChanged(nameof(SavedCount));
        OnPropertyChanged(nameof(NoSavedMatch));
    }

    [RelayCommand]
    private void CollapseSaved()
    {
        SavedQuery = "";
        bool expand = SavedRows.Any(row => row.Group) && !SavedRows.Any(row => row.Group && row.Expanded);
        folded.Clear();
        if (!expand)
            foreach (var row in SavedRows.Where(row => row.Group)) folded.Add(row.Path);
        RefreshSaved();
    }

    public void ToggleSaved(SavedRow row)
    {
        if (!row.Group) return;
        if (!string.IsNullOrWhiteSpace(SavedQuery)) { Notify("清空搜索后可以折叠分组。"); return; }
        if (!folded.Remove(row.Path)) folded.Add(row.Path);
        RefreshSaved(row.Key);
    }

    public void OpenBookmark(ConnectionBookmark bookmark, bool newWindow = false)
    {
        var open = ActiveSession?.BookmarkId == bookmark.Id ? ActiveSession :
            documents.LastOrDefault(session => session.BookmarkId == bookmark.Id);
        if (!newWindow && open != null && SavedSessionRequested != null)
        {
            SavedSessionRequested.Invoke(open);
            Notify("已定位 · " + bookmark.Name);
            return;
        }
        OpenRequested?.Invoke(DeviceCatalog.Page(bookmark.Form), bookmark, false);
    }

    public void RenameSaved(SavedRow row, string name)
    {
        string path = ValidateSavedName(name);
        var changes = new List<(int Index, ConnectionBookmark Item)>();
        for (int i = 0; i < Saved.Count; i++)
        {
            var item = Saved[i];
            var current = string.Join(':', PathParts(item.Name));
            if (row.Group ? !InFolder(current, row.Path) : item.Id != row.Entry!.Id) continue;
            string next = ValidateSavedName(row.Group ? path + current[row.Path.Length..] : path);
            changes.Add((i, item with { Name = next }));
        }
        foreach (var (index, item) in changes)
        {
            Saved[index] = item;
            foreach (var document in documents.Where(d => d.BookmarkId == item.Id))
            {
                document.DisplayName = item.Name;
                SavedNameChanged?.Invoke(document);
            }
        }
        SavedQuery = "";
        folded.Remove(row.Path);
        RefreshSaved(row.Group ? "folder:" + path : row.Key);
        Notify($"已重命名 · {path}");
        Persist();
    }

    public int CountInFolder(SavedRow row) => Saved.Count(entry => InFolder(entry.Name, row.Path));

    public void RemoveSaved(SavedRow row)
    {
        if (row.Entry != null) { Delete(row.Entry); return; }
        var removal = Saved.Where(item => InFolder(item.Name, row.Path)).ToArray();
        var ids = removal.Select(item => item.Id).ToHashSet();
        foreach (var entry in removal) Saved.Remove(entry);
        foreach (var document in documents.Where(item => item.BookmarkId != null && ids.Contains(item.BookmarkId!)))
            document.BookmarkId = null;
        folded.Remove(row.Path);
        RefreshSaved();
        Notify($"已移除分组 · {row.Path} 及其中的 {removal.Length} 条记录");
        Persist();
    }

    private ConnectionBookmark[] NewDevices(DeviceListImport plan)
    {
        var existing = Saved.Concat(unavailable).Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return plan.Items.Where(item => existing.Add(item.Id)).ToArray();
    }

    public string DescribeImport(DeviceListImport plan)
    {
        int count = NewDevices(plan).Length;
        return plan.Describe() + $"\n将新增 {count} 条，已有的 {plan.Items.Count - count} 条按 GUID 跳过。\n" +
            "仅导入常用参数和点表。专用高级设置可能缺失，登录信息不会导入。请先核对参数与点表表达式。设备不会自动连接或启动。";
    }

    public int ImportSaved(DeviceListImport plan)
    {
        var fresh = NewDevices(plan);
        foreach (var item in fresh) Saved.Add(item);
        if (fresh.Length > 0)
        {
            SavedQuery = "";
            RefreshSaved("item:" + fresh[0].Id);
            Notify($"已导入 {fresh.Length} 条设备，未启动连接。");
            Persist();
        }
        else Notify("设备已存在，未更改保存列表。");
        return fresh.Length;
    }
}
