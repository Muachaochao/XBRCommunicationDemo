using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed record JournalSource(int Id, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class ActivityViewModel : ObservableObject, IAsyncDisposable
{
    public const int Capacity = 1000;
    private readonly JournalBuffer incoming;
    private readonly Queue<JournalEntry> recent = new();
    private readonly Dictionary<MainViewModel, ActivityDocument> tracked = new();
    private int characters, nextId;
    private long received;
    private bool closed, dirty;
    private JournalFilter? filter;
    private JournalWriter? writer;
    private string destination = "";
    private bool updating;
    private readonly JournalSource all = new(0, "全部文档");
    public ObservableCollection<JournalSource> Sources { get; } = [];
    public string[] Levels { get; } = ["DEBUG", "INFO", "WARN", "ERROR", "FATAL", "None"];
    public event Action<MainViewModel>? Navigate;
    public event Action<MainViewModel>? Copy;
    public event Action<MainViewModel>? Close;
    public event Action? StartDemo;
    [ObservableProperty] private ActivityDocument[] documents = [];
    [ObservableProperty] private ActivityDocument? selected;
    [ObservableProperty] private int view;
    [ObservableProperty] private int mode;
    [ObservableProperty] private string query = "";
    [ObservableProperty] private string totals = "暂无打开的文档";
    [ObservableProperty] private string logStats = "";
    [ObservableProperty] private string notice = "";
    [ObservableProperty] private bool confirmClose;
    [ObservableProperty] private bool follow = true;
    [ObservableProperty] private bool paused;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private int channel;
    [ObservableProperty] private int degree;
    [ObservableProperty] private JournalSource? source;
    [ObservableProperty] private bool regex;
    [ObservableProperty] private string filterError = "";
    [ObservableProperty] private JournalEntry[] entries = [];
    [ObservableProperty] private JournalEntry? current;
    [ObservableProperty] private bool writing;
    [ObservableProperty] private bool finalizing;
    [ObservableProperty] private string fileStatus = "";
    public bool Activity => View == 0;
    public bool Journal => View == 1;
    public bool Empty => Documents.Length == 0;
    public bool NoEntries => Entries.Length == 0;
    public bool CanSave => !Writing && !Finalizing;
    public string EmptyTitle => tracked.Count == 0 ? "还没有打开设备" : "当前条件下没有文档";
    public string EmptyTip => tracked.Count == 0 ? "可以启动一台本机 Modbus TCP 模拟器。" : "清除关键词或切换文档范围。";
    public string EmptyAction => tracked.Count == 0 ? "启动本机联调" : "显示全部";
    public string JournalHint => tracked.Count == 0 ? "打开设备后，可在这里查看读写和运行事件。" :
        "执行一次读写，或在设备页的收发报文中开启记录。";
    public string RecordDetail => Current?.Detail ?? "";
    public string RecordTitle => Current == null ? "明细" : $"#{Current.Number}   {Current.Device}   ·   {Current.Origin}   {Current.Category}   {Current.Size}";
    public bool CanJump => Current != null && tracked.Values.Any(d => d.Id == Current.DeviceId);
    public bool CanCopy => Selected is { Session.IsUtility: false };
    public bool HasSelected => Selected != null;
    public bool HasNotice => !string.IsNullOrEmpty(Notice);
    public bool Invalid => !string.IsNullOrEmpty(FilterError);
    public bool IsRecording => Selected is { Session.TraceRecording: true };
    public bool CanCapture => Selected is { Session.HasClientTrace: true, Session.IsConnected: true, Session.IsBusy: false, Session.Page.IsServer: false };
    public string ToggleLabel => IsRecording ? "停止记录" : "记录报文";
    public bool ShowLogNotice => Writing || Finalizing || FileStatus.Length > 0;
    public bool CanExport => Entries.Length > 0 && CanSave;
    public string LogPlaceholder => Invalid ? "请修正筛选条件" : Paused ? "已暂停显示" : recent.Count > 0 ? "没有匹配的日志" : "等待新的通信事件";

    public ActivityViewModel(JournalBuffer? buffer = null)
    {
        incoming = buffer ?? new();
        Sources.Add(all);
        Source = all;
    }

    public void Add(MainViewModel session, Func<string> label)
    {
        if (closed || tracked.ContainsKey(session)) return;
        var item = new ActivityDocument(session, ++nextId, label, incoming);
        tracked[session] = item;
        Sources.Add(new(item.Id, item.Title));
        UpdateDocuments();
        UpdateEmpty();
    }

    public void Remove(MainViewModel session)
    {
        if (!tracked.Remove(session, out var item)) return;
        item.Dispose();
        if (item == Selected) ConfirmClose = false;
        // Keep the historical source label until the monitor closes. No reference to the device is retained.
        UpdateDocuments();
        UpdateEmpty();
        OnPropertyChanged(nameof(CanJump));
    }

    public void Show(int tab, int filterMode, MainViewModel? selected = null)
    {
        ConfirmClose = false;
        Notice = "";
        if (tab == 0)
        {
            Query = "";
            Mode = filterMode;
        }
        else if (selected == null) Source = all;
        View = tab;
        Refresh();
        if (selected != null && tracked.TryGetValue(selected, out var match) && Documents.Contains(match)) Selected = match;
    }

    public void Refresh(bool render = true)
    {
        if (closed) return;
        if (render) UpdateDocuments();
        var batch = incoming.Take();
        if (Paused) batch = [];
        foreach (var row in batch)
        {
            while (recent.Count >= Capacity || characters + row.Text.Length > JournalBuffer.MaxCharacters)
                characters -= recent.Dequeue().Text.Length;
            recent.Enqueue(row);
            received++;
            characters += row.Text.Length;
            // As in HSL, the file follows severity. Search and regex only change the displayed rows.
            if (writer != null && !Paused && (int)row.Level <= 5 - Degree) writer.Append(row);
        }
        if (batch.Length > 0) dirty = true;
        if (render && !Paused && dirty && Journal) RenderJournal();
        if (writer != null) FileStatus = writer.Error != null ? "写入失败 · " + writer.Error :
            $"{destination}  ·  已写 {writer.Written:N0} 行  ·  丢弃 {writer.Dropped:N0} 行";
        if (render)
        {
            LogStats = $"显示 {Entries.Length:N0} / {recent.Count:N0}   ·   累计 {received:N0}" + (incoming.Dropped == 0 ? "" : $"   ·   缓冲丢弃 {incoming.Dropped:N0}");
            SelectionProperties();
        }
    }

    private void UpdateDocuments()
    {
        foreach (var item in tracked.Values)
        {
            var oldTitle = item.Title;
            item.Update();
            if (item.Title != oldTitle)
            {
                var old = Sources.FirstOrDefault(s => s.Id == item.Id);
                if (old == null) continue;
                bool chosen = Source?.Id == item.Id;
                var replacement = new JournalSource(item.Id, item.Title);
                Sources[Sources.IndexOf(old)] = replacement;
                if (chosen) Source = replacement;
            }
        }
        var query = DeviceCatalog.NormalizeQuery(Query);
        var rows = tracked.Values.Where(d => Mode switch
        {
            1 => d.Session.IsConnected,
            2 => d.Polling,
            3 => d.Session.IsServerRunning,
            4 => d.Problem,
            _ => true
        }).Where(d => query.Length == 0 || DeviceCatalog.NormalizeQuery($"{d.Title} {d.Session.Page.Label} {d.Session.Page.Group} {d.Session.Page.Key} {d.Endpoint}").Contains(query, StringComparison.OrdinalIgnoreCase))
          .OrderBy(d => d.Id).ToArray();
        if (!Documents.SequenceEqual(rows))
        {
            var keep = Selected;
            Documents = rows;
            Selected = keep != null && rows.Contains(keep) ? keep : rows.FirstOrDefault();
        }
        Totals = $"{tracked.Count} 个文档    ·    连接 {tracked.Values.Count(d => d.Session.IsConnected)}    ·    采集 {tracked.Values.Count(d => d.Polling)}    ·    异常 {tracked.Values.Count(d => d.Problem)}";
    }

    private void UpdateEmpty()
    {
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyTip));
        OnPropertyChanged(nameof(EmptyAction));
        OnPropertyChanged(nameof(JournalHint));
    }

    private void SelectionProperties()
    {
        OnPropertyChanged(nameof(HasSelected));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(CanCapture));
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(ToggleLabel));
    }
    public event Action? ViewChanged;
    partial void OnViewChanged(int value)
    {
        OnPropertyChanged(nameof(Activity)); OnPropertyChanged(nameof(Journal));
        ConfirmClose = false;
        if (Journal && !Paused) RenderJournal();
        else UpdateDocuments();
        ViewChanged?.Invoke();
    }
    partial void OnSelectedChanged(ActivityDocument? value) { ConfirmClose = false; SelectionProperties(); }
    partial void OnNoticeChanged(string value) => OnPropertyChanged(nameof(HasNotice));
    partial void OnDocumentsChanged(ActivityDocument[] value) => OnPropertyChanged(nameof(Empty));
    partial void OnModeChanged(int value) => UpdateDocuments();
    partial void OnQueryChanged(string value) => UpdateDocuments();
    partial void OnFilterErrorChanged(string value) => OnPropertyChanged(nameof(Invalid));
    partial void OnSourceChanged(JournalSource? value) => RebuildFilter();
    partial void OnDegreeChanged(int value) => RebuildFilter();
    partial void OnSearchChanged(string value) => RebuildFilter();
    partial void OnChannelChanged(int value) => RebuildFilter();
    partial void OnRegexChanged(bool value) => RebuildFilter();
    partial void OnPausedChanging(bool value) => Refresh();
    partial void OnDegreeChanging(int value) { if (writer != null) Refresh(false); }
    partial void OnPausedChanged(bool value) { if (!value) RenderJournal(); OnPropertyChanged(nameof(LogPlaceholder)); }
    partial void OnFollowChanged(bool value) { if (value) Current = Entries.FirstOrDefault(); }
    partial void OnEntriesChanged(JournalEntry[] value)
    {
        OnPropertyChanged(nameof(NoEntries)); OnPropertyChanged(nameof(CanExport));
    }
    partial void OnCurrentChanged(JournalEntry? value)
    {
        OnPropertyChanged(nameof(RecordDetail)); OnPropertyChanged(nameof(RecordTitle)); OnPropertyChanged(nameof(CanJump));
        if (!updating && value != null && Entries.FirstOrDefault() != value) Follow = false;
    }
    partial void OnWritingChanged(bool value) => FileProperties();
    partial void OnFinalizingChanged(bool value) => FileProperties();
    partial void OnFileStatusChanged(string value) => OnPropertyChanged(nameof(ShowLogNotice));
    private void FileProperties()
    {
        OnPropertyChanged(nameof(ShowLogNotice)); OnPropertyChanged(nameof(CanSave)); OnPropertyChanged(nameof(CanExport));
    }

    private void RebuildFilter()
    {
        try
        {
            filter = new(Source?.Id ?? 0, Channel, (JournalSeverity)Math.Clamp(5 - Degree, 0, 5), Search, Regex);
            FilterError = "";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            filter = null;
            FilterError = "正则表达式无效或超出限制";
        }
        RenderJournal();
    }
    private void RenderJournal()
    {
        dirty = false;
        updating = true;
        var row = Current;
        try
        {
            var matches = filter == null ? [] : recent.Reverse().Where(filter.Matches).ToArray();
            if (!Entries.SequenceEqual(matches)) Entries = matches;
            Current = Follow || row == null || !Entries.Contains(row) ? Entries.FirstOrDefault() : row;
        }
        catch (RegexMatchTimeoutException)
        {
            FilterError = "匹配超时，请缩短表达式。";
            filter = null;
            Entries = [];
            Current = null;
        }
        finally { updating = false; }
        OnPropertyChanged(nameof(LogPlaceholder));
    }
    [RelayCommand]
    private void ClearFilters()
    {
        Regex = false; Search = ""; Channel = Degree = 0; Source = all;
    }
    [RelayCommand]
    private void Clear()
    {
        incoming.Clear(); recent.Clear(); received = characters = 0;
        RenderJournal(); Refresh();
    }
    [RelayCommand]
    private void EmptyCommandAction()
    {
        if (tracked.Count == 0) StartDemo?.Invoke();
        else { Mode = 0; Query = ""; }
    }
    [RelayCommand] private void OpenSelected() { if (Selected != null) Navigate?.Invoke(Selected.Session); }
    [RelayCommand]
    private void OpenSource()
    {
        if (Current != null && tracked.Values.FirstOrDefault(d => d.Id == Current.DeviceId) is { } item)
            Navigate?.Invoke(item.Session);
    }
    [RelayCommand]
    private void ShowSource()
    {
        if (Selected == null) return;
        ClearFilters();
        Source = Sources.First(s => s.Id == Selected.Id);
        View = 1; Refresh();
    }
    [RelayCommand]
    private async Task ToggleCapture()
    {
        if (Selected is not { } row || !CanCapture) return;
        await row.Session.ToggleTraceCommand.ExecuteAsync(null);
        Refresh();
    }
    [RelayCommand] private void Duplicate() { if (CanCopy) Copy?.Invoke(Selected!.Session); }
    [RelayCommand] private void AskClose() { if (Selected != null) ConfirmClose = true; }
    [RelayCommand] private void CancelClose() => ConfirmClose = false;
    [RelayCommand]
    private void CloseOne()
    {
        if (!ConfirmClose || Selected == null) return;
        ConfirmClose = false;
        Close?.Invoke(Selected.Session);
    }
    public void StartFile(Stream destinationStream, string name)
    {
        if (!CanSave || closed) throw new InvalidOperationException("日志文件已在使用或页面已关闭。");
        Refresh(); // Exclude retained data and events from before the opt-in.
        destination = name;
        writer = new JournalWriter(destinationStream);
        FileStatus = $"{destination}  ·  已开始记录";
        Writing = true;
    }
    [RelayCommand]
    private async Task StopFile()
    {
        if (writer is not { } active) return;
        Refresh();
        writer = null;
        Finalizing = true;
        Writing = false;
        await active.DisposeAsync();
        FileStatus = active.Error == null ? $"{destination}  ·  已保存 {active.Written:N0} 行  ·  丢弃 {active.Dropped:N0} 行" : "写入失败 · " + active.Error;
        Finalizing = false;
    }
    public string VisibleText() => string.Join(Environment.NewLine, Entries.Reverse().Select(e => e.Line));
    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        foreach (var doc in tracked.Values) doc.Dispose();
        tracked.Clear();
        await StopFile();
        if (StopFileCommand.ExecutionTask != null) await StopFileCommand.ExecutionTask;
        closed = true;
        incoming.Clear(); recent.Clear();
        Entries = []; Documents = []; Current = null; Selected = null;
    }
}
