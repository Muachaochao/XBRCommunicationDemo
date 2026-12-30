using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed partial class S7Folder(S7Symbol? symbol, S7Folder? parent) : ObservableObject
{
    public S7Symbol? Symbol { get; } = symbol;
    public S7Folder? Parent { get; } = parent;
    public string Label => Symbol?.Caption ?? "数据块";
    public ObservableCollection<S7Folder> Children { get; } = [];
    [ObservableProperty] private bool expanded;
}

public sealed partial class S7Entry(S7Symbol field) : ObservableObject
{
    public S7Symbol Field { get; } = field;
    [ObservableProperty] private string value = "";
    [ObservableProperty] private string time = "";
    public string Info => $"{Unit}  ·  {Field.Code}  ·  {Field.Address}";
    private string Unit => Field.Kind switch
    {
        S7SymbolKind.Structure => "结构",
        S7SymbolKind.Array => "数组",
        S7SymbolKind.Block => "DB",
        _ => "变量"
    };
    public string? DataTypeCode => Field.ValueType switch
    {
        "Bool" => "bool", "Int16" => "short", "UInt16" => "ushort",
        "Int32" => "int", "UInt32" => "uint", "Float" => "float", _ => null
    };
}

// One browser per document. The driver owns all S7 objects and their connection scope.
public sealed partial class S7Browser(MainViewModel owner, IndustrialPlcService service) : ObservableObject
{
    public MainViewModel Owner { get; } = owner;
    internal Func<IReadOnlyList<S7Entry>>? VisibleRows { get; set; }
    public const int PageSize = 64;
    public ObservableCollection<S7Folder> Roots { get; } = [];
    private S7Symbol[] blocks = [];
    private S7Entry[] page = [];
    private int total, offset;
    private S7BrowserConnection? details;
    [ObservableProperty] private S7Folder? current;
    [ObservableProperty] private S7Entry? selected;
    [ObservableProperty] private S7Entry[] entries = [];
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string variableName = "";
    [ObservableProperty] private string resolved = "";
    [ObservableProperty] private string period = "1000";
    [ObservableProperty] private bool refreshing;
    [ObservableProperty] private string message = "连接后浏览数据块，或按 F5 启动本机练习。";
    public string Mode => details?.Practice switch { true => "S7-1200 本机练习", false => "S7-PLUS", null => "未连接" };
    public string Connection => details == null ? "PDU  —     会话  —     订货号  —" :
        $"PDU  {details.Pdu} B     会话  {details.SessionId}     订货号  {details.OrderNumber}";
    public string Range => total == 0 ? "0 项" : (Filter.Length > 0 ? $"命中 {Entries.Length}  ·  " : "") +
        $"{offset + 1}–{offset + page.Length} / {total}";
    public string Location => Current?.Label ?? "数据块";
    public bool Ready => details != null && Owner.CanDisconnect && !Owner.IsPolling;
    public bool CanGoUp => Ready && Current?.Parent != null;
    public bool CanNext => Ready && offset + page.Length < total;
    public bool CanPrevious => Ready && offset > 0;
    public bool CanRefresh => Ready && Entries.Any(e => !e.Field.IsBranch);
    public bool CanSelect => Ready && Selected != null;
    public bool CanApply => CanSelect && Selected!.Field is { IsBranch: false, ValueType: not null };
    public bool CanApplyPath => CanApply && Selected!.Field.Path.Length > 0 && VariableName == Selected.Field.Path;
    public bool CanAdd => CanApply && Selected!.DataTypeCode != null && Owner.CanEditTable;
    public string PrimaryLabel => Selected?.Field.IsBranch == true ? "展开" : "读取选中";
    public bool HasEntries => Entries.Length > 0;
    public string EmptyHint => details == null ? "等待连接" : page.Length > 0 ? "本页没有匹配项" :
        Current == null ? "点击“浏览 DB”加载数据块" : "该节点没有成员";

    internal void RefreshState()
    {
        OnPropertyChanged(nameof(Ready));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanApplyPath));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(PrimaryLabel));
    }

    partial void OnVariableNameChanged(string value)
    {
        Resolved = "";
        OnPropertyChanged(nameof(CanApplyPath));
    }
    partial void OnSelectedChanged(S7Entry? value)
    {
        if (value is { Field.IsBranch: false }) VariableName = value.Field.Path;
        else VariableName = "";
        Resolved = "";
        RefreshState();
    }
    partial void OnFilterChanged(string value) => FilterRows();
    private void FilterRows()
    {
        string token = Filter.Trim();
        bool Match(string text) => text.Contains(token, StringComparison.OrdinalIgnoreCase);
        Entries = token.Length == 0 ? page : page.Where(row => Match(row.Field.Name) ||
            Match(row.Field.Path) || Match(row.Field.Address) || Match(row.Field.Description)).ToArray();
        if (Selected == null || !Entries.Contains(Selected)) Selected = Entries.FirstOrDefault();
        OnPropertyChanged(nameof(Range));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(Location));
        RefreshState();
    }

    internal void ConnectionChanged()
    {
        details = service.S7Connection;
        Current = null;
        Roots.Clear();
        page = [];
        blocks = [];
        total = offset = 0;
        Filter = VariableName = Resolved = "";
        FilterRows();
        Message = details switch
        {
            null => "连接后浏览数据块，或按 F5 启动本机练习。",
            { Practice: true } => S7Training.Notice + "，示例变量与数据池同步。",
            _ => "已连接，点击“浏览 DB”读取数据块。"
        };
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(Connection));
    }

    private Task ExecuteAsync(Func<Task> action)
    {
        if (!Ready) return Task.CompletedTask;
        return Owner.ExecuteBrowserAsync(async () =>
        {
            try { await action(); Owner.WriteBrowserLog("Browser · " + Message); }
            catch (Exception ex) { Message = ex.Message; throw; }
        });
    }

    private async Task LoadBlocksAsync()
    {
        blocks = await service.BrowseS7BlocksAsync();
        var top = new S7Folder(null, null);
        Roots.Clear();
        Roots.Add(top);
        await OpenAsync(top, 0);
    }

    internal async Task LoadPracticeAsync()
    {
        await LoadBlocksAsync();
        if (Current?.Children.FirstOrDefault() is { } first)
        {
            await OpenAsync(first, 0);
            await ReadRowsAsync(Entries, CancellationToken.None);
        }
    }

    private async Task OpenAsync(S7Folder node, int at)
    {
        var content = node.Symbol is null
            ? new S7BranchPage(blocks.Skip(at).Take(PageSize).ToArray(), at, blocks.Length)
            : await service.BrowseS7SymbolsAsync(node.Symbol, at, PageSize);
        Current = node;
        offset = content.Offset;
        total = content.Total;
        page = content.Entries.Select(symbol => new S7Entry(symbol)).ToArray();
        node.Children.Clear();
        foreach (var item in content.Entries.Where(x => x.IsBranch))
            node.Children.Add(new(item, node));
        node.Expanded = true;
        Filter = "";
        FilterRows();
        Message = $"{node.Label}  ·  {total} 项，双击变量读取，双击分支展开。";
    }

    [RelayCommand] private Task Browse() => ExecuteAsync(LoadBlocksAsync);
    [RelayCommand] private Task Navigate(S7Folder? folder) =>
        folder != null && folder != Current ? ExecuteAsync(() => OpenAsync(folder, 0)) : Task.CompletedTask;
    [RelayCommand] private Task ParentFolder() => Navigate(Current?.Parent);
    [RelayCommand] private Task PreviousPage() => CanPrevious
        ? ExecuteAsync(() => OpenAsync(Current!, Math.Max(0, offset - PageSize))) : Task.CompletedTask;
    [RelayCommand] private Task NextPage() => CanNext
        ? ExecuteAsync(() => OpenAsync(Current!, offset + PageSize)) : Task.CompletedTask;

    [RelayCommand] private Task OpenEntry() => ExecuteAsync(async () =>
    {
        if (Selected is not { } entry) return;
        if (entry.Field.IsBranch)
        {
            var folder = Current!.Children.First(f => f.Symbol == entry.Field);
            await OpenAsync(folder, 0);
        }
        else await ReadRowsAsync([entry], CancellationToken.None);
    });
    [RelayCommand] private Task ResolveName() => ExecuteAsync(async () =>
    {
        Resolved = "";
        Resolved = await service.ResolveS7NameAsync(VariableName);
        Message = "符号地址 · " + Resolved;
    });
    [RelayCommand] private void UseAddress()
    {
        if (CanApply) Owner.ApplyS7Variable(Selected!.Field, false);
    }
    [RelayCommand] private void UsePath()
    {
        if (CanApplyPath) Owner.ApplyS7Variable(Selected!.Field, true);
    }
    [RelayCommand] private void AddToTable()
    {
        if (!CanAdd) return;
        try { Owner.AddS7Variable(Selected!.Field, Selected.DataTypeCode!); }
        catch (InvalidOperationException ex) { Message = ex.Message; }
    }

    private async Task ReadRowsAsync(IEnumerable<S7Entry> source, CancellationToken token)
    {
        var rows = source.Where(r => !r.Field.IsBranch).ToArray();
        if (rows.Length == 0) { Message = "没有可读变量，请展开分支或调整筛选。"; return; }
        var timer = Stopwatch.StartNew();
        var values = await service.ReadS7SymbolsAsync(rows.Select(r => r.Field).ToArray());
        token.ThrowIfCancellationRequested();
        var time = DateTime.Now.ToString("HH:mm:ss.fff");
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i].Value = values[i];
            rows[i].Time = time;
        }
        Message = $"{time}  ·  已读 {rows.Length} 项  ·  {timer.Elapsed.TotalMilliseconds:F1} ms";
    }

    [RelayCommand] private Task ReadPage() => ExecuteAsync(() => ReadRowsAsync(Entries, CancellationToken.None));
    internal async Task RefreshVisibleAsync(CancellationToken token)
    {
        var rows = VisibleRows?.Invoke();
        if (rows is { Count: > 0 }) await ReadRowsAsync(rows, token);
    }

    [RelayCommand] private void StartRefresh()
    {
        if (!CanRefresh || VisibleRows == null) return;
        if (!int.TryParse(Period, out var delay) || delay is < 50 or > 3600000)
        {
            Message = "刷新间隔须为 50 至 3600000 ms 的整数。";
            return;
        }
        Owner.StartBrowserLoop(delay);
    }
}
