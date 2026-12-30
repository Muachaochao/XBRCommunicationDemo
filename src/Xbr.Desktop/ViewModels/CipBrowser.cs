using TKCode.Arc.Icons.Lucide;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed partial class CipItem(CipSymbol? field, CipItem? parent, int number) : ObservableObject
{
    public CipSymbol? Field { get; } = field;
    public CipItem? Parent { get; } = parent;
    public int Number { get; } = number;
    public string Name => Field?.Name ?? "Values";
    public string Path => Field?.Path ?? "";
    public string Code => Field?.Code ?? "";
    public string TypeName => Field?.TypeName ?? "";
    public bool IsBranch => Field?.IsLeaf != true;
    public bool IsArray => Field?.IsArray == true;
    public string Location => Field == null ? "" : Parent?.Field == null ?
        "ID " + Field.Instance : "偏移 " + Field.Offset + (Field.Type == 0xC1 ? "   位 " + Field.Bit : "");
    public string Detail => Field == null ? "Values" : $"{Code}   ·   {TypeName}   ·   {Location}";
    public LucideIconKind Icon => Field == null ? LucideIconKind.Database : IsArray ? LucideIconKind.Brackets :
        IsBranch ? LucideIconKind.Braces : Field?.Type == 0xC1 ? LucideIconKind.ToggleRight : LucideIconKind.Hash;
    public string? TypeCode => Field?.ValueType switch
    {
        "Bool" => "bool", "Int16" => "short", "UInt16" => "ushort", "Int32" => "int", "UInt32" => "uint",
        "Float" => "float", "Int64" => "long", "UInt64" => "ulong", "Double" => "double", "Byte" => "byte", _ => null
    };
    public CipItem[] All { get; private set; } = [];
    [ObservableProperty] private CipItem[] children = [];
    [ObservableProperty] private bool expanded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayValue))] private string value = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayValue))] private string error = field?.Warning ?? "";
    public string DisplayValue => Error.Length == 0 ? Value : "读取异常";
    [ObservableProperty] private string stamp = "";
    public int Start { get; private set; }
    public void Populate(CipSymbol[] symbols, int start = 0)
    {
        Start = start;
        All = symbols.Select((symbol, index) => new CipItem(symbol, this, start + index + 1)).ToArray();
        foreach (var item in All)
            if (item.Field is { IsArray: false, IsStructure: true } group)
                item.Populate(group.Children);
        Children = All.Where(item => item.Field!.Visible).ToArray();
    }
    public void Page(int start)
    {
        if (Field is not { IsArray: true } array) return;
        if (start != Start || All.Length == 0) Populate(array.Elements(start), start);
    }

    public void Display(CipValue result)
    {
        Value = result.Text;
        Error = result.Error;
        Stamp = DateTime.Now.ToString("HH:mm:ss");
    }
}

public sealed partial class CipBrowser(MainViewModel owner, IndustrialPlcService service) : ObservableObject
{
    public MainViewModel Owner => owner;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string countInfo = "未加载";
    [ObservableProperty] private string message = "连接后浏览控制器标签，或按 F5 启动本机练习。";
    [ObservableProperty] private string writeText = "";
    [ObservableProperty] private CipItem[] roots = [];
    [ObservableProperty] private CipItem[] rows = [];
    [ObservableProperty] private CipItem? current;
    [ObservableProperty] private CipItem? selected;
    [ObservableProperty] private bool reading;
    private CancellationTokenSource? job;
    private CipItem? folder;
    public bool Ready => Owner.CanBrowseCip;
    public bool CanWrite => CanApply && Owner.CanOperate;
    public bool HasRows => Rows.Length > 0;
    public bool CanShow => Ready && HasRows;
    public bool CanGoUp => Ready && folder?.Parent != null;
    public bool CanOpen => Ready && Selected != null;
    public bool CanApply => CanOpen && Selected!.Field is { IsLeaf: true, ValueType: not null };
    public bool CanAdd => CanApply && Selected!.TypeCode != null && Owner.CanEditTable;
    public bool ShowPaging => folder?.Field is { IsArray: true, Length: > 64 };
    public bool CanPrev => Ready && folder?.Start > 0;
    public bool CanNext => Ready && folder?.Field is { IsArray: true } f && folder.Start + Rows.Length < f.Length;
    public string Range => ShowPaging ? $"{folder!.Start + 1}–{folder.Start + Rows.Length} / {folder.Field!.Length}" : "";
    public string PrimaryLabel => Selected?.IsBranch == true ? "展开" : "读取选中";
    public string Path => Selected?.Path ?? Current?.Path ?? "";
    public string Location => folder?.Path is { Length: > 0 } name ? name : "Values";
    public string Detail => Selected?.Detail ?? "";
    public string Info => Selected?.Error is { Length: > 0 } issue ? issue :
        Owner.IsMonitoring && CanApply ? "点表采集中，可继续读取。停采后可写入和添加点位。" : Message;
    public string Empty => Owner.IsConnected ? "点击刷新目录，或选择其他节点。" : "等待连接";
    public string Mode => Owner.IsServerRunning && Owner.Host == "127.0.0.1" && Owner.Port == Owner.ServerPort
        ? "本机模拟" : "CIP";
    internal void Update()
    {
        foreach (string key in new[] { nameof(Ready), nameof(HasRows), nameof(CanShow), nameof(CanGoUp), nameof(CanOpen),
            nameof(CanApply), nameof(CanWrite), nameof(CanAdd), nameof(ShowPaging), nameof(CanPrev), nameof(CanNext), nameof(Range),
            nameof(PrimaryLabel), nameof(Path), nameof(Location), nameof(Detail), nameof(Info), nameof(Empty), nameof(Mode) })
            OnPropertyChanged(key);
    }
    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(Info));
    partial void OnSelectedChanged(CipItem? value)
    {
        WriteText = value?.Field is { IsLeaf: true } ? value.Value : "";
        Update();
    }

    internal void Reset()
    {
        Cancel();
        Current = Selected = folder = null;
        Roots = Rows = [];
        CountInfo = "未加载";
        WriteText = "";
        Message = "连接后浏览控制器标签，或按 F5 启动本机练习。";
        Update();
    }
    [RelayCommand] internal void Cancel() => job?.Cancel();
    private async Task RunJob(Func<CancellationToken, Task> action)
    {
        using var token = new CancellationTokenSource();
        job = token;
        Reading = true;
        try { await action(token.Token); }
        catch (OperationCanceledException) { Message = "操作已取消。"; }
        catch (Exception ex) { Message = ex.Message; throw; }
        finally { job = null; Reading = false; Update(); }
    }

    internal Task RefreshCore() => RunJob(async token =>
    {
        var result = await service.BrowseCipAsync(Filter, token);
        var top = new CipItem(null, null, 0) { Expanded = true };
        top.Populate(result.Roots);
        Roots = [top];
        Navigate(top);
        CountInfo = $"{top.Children.Length} / {top.All.Length} 标签   ·   {result.TemplateCount} 模板";
        int warnings = top.All.Count(item => item.Error.Length != 0);
        Message = warnings > 0 ? $"{warnings} 个结构未返回模板，选择标签可查看原因。" :
            Filter.Length == 0 ? "双击结构或数组展开，双击标量读取。" : "正则只筛选左树，Values 表仍显示全部标签。";
        Owner.WriteBrowserLog("CIP 目录 · " + CountInfo);
    });

    [RelayCommand] private Task Refresh() => Owner.ExecuteBrowserAsync(RefreshCore);

    internal void Navigate(CipItem item)
    {
        Current = item;
        folder = item.IsBranch ? item : item.Parent;
        if (folder == null) return;
        if (folder.IsArray && folder.All.Length == 0) folder.Page(0);
        for (var branch = folder; branch != null; branch = branch.Parent) branch.Expanded = true;
        Rows = folder.All;
        Selected = item.IsBranch ? null : item;
        if (item.Error.Length != 0) Message = item.Error;
        Update();
    }
    [RelayCommand] private void ParentFolder()
    {
        if (folder?.Parent is { } parent) Navigate(parent);
    }
    private void ChangePage(int difference)
    {
        if (folder?.Field is not { IsArray: true } array) return;
        int start = folder.Start + difference;
        if (start < 0 || start >= array.Length) return;
        folder.Page(start);
        Navigate(folder);
    }
    [RelayCommand] private void Previous() => ChangePage(-64);
    [RelayCommand] private void Next() => ChangePage(64);

    internal Task ShowValuesCore() => RunJob(async token =>
    {
        var snapshot = Rows;
        if (snapshot.Length == 0) return;
        var group = folder?.Field is { IsStructure: true, IsArray: false } block ? block : null;
        var results = await service.ReadCipAsync(snapshot.Select(item => item.Field!), group, token);
        int done = 0, errors = 0;
        for (int i = 0; i < results.Length; i++)
        {
            var value = results[i];
            snapshot[i].Display(value);
            if (value.Error.Length > 0) errors++;
            else if (value.Text.Length > 0) done++;
        }
        if (Selected?.Field is { IsLeaf: true }) WriteText = Selected.Value;
        Message = $"已读取 {done} 项   ·   {errors} 项异常   ·   {DateTime.Now:HH:mm:ss}";
        Owner.WriteBrowserLog("CIP · " + Location + " · " + Message);
        if (done == 0 && errors != 0)
            throw new InvalidOperationException(results.First(x => x.Error.Length > 0).Error);
    });
    [RelayCommand] private Task ShowValues() => Owner.ExecuteBrowserAsync(ShowValuesCore);

    [RelayCommand] private Task Activate()
    {
        if (!CanOpen || Selected is not { } item) return Task.CompletedTask;
        if (item.IsBranch) { Navigate(item); return Task.CompletedTask; }
        return Owner.ExecuteBrowserAsync(() => RunJob(async token =>
        {
            var value = (await service.ReadCipAsync([item.Field!], token: token))[0];
            item.Display(value);
            if (item.Error.Length > 0) throw new InvalidOperationException(item.Error);
            WriteText = item.Value;
            Message = $"{item.Path} = {item.Value}   ·   {item.Stamp}";
            Owner.WriteBrowserLog("CIP · " + Message);
        }));
    }

    [RelayCommand] private Task Write()
    {
        if (!CanWrite || Selected is not { Field: { } symbol } item) return Task.CompletedTask;
        string text = WriteText;
        return Owner.ExecuteBrowserAsync(async () =>
        {
            try
            {
                var result = await service.WriteCipAsync(symbol, text);
                item.Display(result);
                WriteText = result.Text;
                Message = $"写后回读   {item.Path} = {item.Value}   ·   {item.Stamp}";
                Owner.WriteBrowserLog(Message);
            }
            catch (Exception ex) { Message = ex.Message; throw; }
            finally { Update(); }
        });
    }

    [RelayCommand] private void Apply()
    {
        if (!CanApply || Selected?.Field == null) return;
        try { Owner.ApplyCip(Selected.Field); }
        catch (ArgumentException ex) { Message = ex.Message; Owner.WriteBrowserLog(Message); }
    }
    [RelayCommand] private void AddPoint()
    {
        if (!CanAdd || Selected is not { Field: { } field, TypeCode: { } code }) return;
        try { Owner.AddBrowserPoint(field.Name, field.Path, code); }
        catch (InvalidOperationException ex) { Message = ex.Message; Owner.WriteBrowserLog(Message); }
    }
}
