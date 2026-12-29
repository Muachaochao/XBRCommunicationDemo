using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed partial class LogWorkspace(MainViewModel session, string directory) : ObservableObject, IDisposable
{
    private readonly LogWorkshop file = new(directory);
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? testing;
    private LogLoad current = new("尚未加载", "", 0, false, []);
    public MainViewModel Session => session;
    public string Filename => file.Filename;
    public string[] Levels => LogWorkshop.Levels;
    public string[] Filters { get; } = ["全部级别", .. LogWorkshop.Levels];
    public bool Writing => Tab == 0;
    public bool Analyzing => Tab == 1;
    public bool Testing => Tab == 2;
    public bool Coding => Tab == 3;
    public string Source => current.Name;
    public string Parsed => current.Text;
    public string Stats => $"{Rows.Length:N0} / {current.Rows.Length:N0} 条   ·   {current.Size:N0} B" + (current.Cut ? "   ·   仅显示末尾" : "");
    public string Latest => current.Rows.LastOrDefault()?.Raw ?? "写入后在这里查看最近一条日志。按 F5 可单独打开内存示例。";
    public bool Empty => Rows.Length == 0;
    public bool FilterFailed => FilterError.Length > 0;
    public string Detail => Selected?.Raw ?? "";
    public LogOptions Options => new(Level, SaveLevel, Keyword, Message, WithBom, CancelStorage, (int)Offset);
    public string ConfirmText => Clearing
        ? "只清空本页的 log.txt。清空前会在同一目录完整备份，外部文件不受影响。"
        : $"将向本页的 log.txt 追加 {Planned:N0} 条 INFO 日志，预计占用约 {Math.Max(1, (int)Math.Ceiling(Planned * 85 / 1048576d))} MiB。";
    public string ConfirmLabel => Clearing ? "备份并清空" : "开始写入";
    public bool Confirming => Clearing || Requested;
    public string CountText => $"{Submitted:N0} / {Planned:N0}";
    public string DroppedLabel => $"缓存丢弃   {Dropped:N0}";
    public string Code => "using HslCommunication.LogNet;\n\nusing var logNet = new LogNetSingle(\"log.txt\");\n" +
        "logNet.FiltrateKeyword(\"123\");\n" + Snippet;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Writing), nameof(Analyzing), nameof(Testing), nameof(Coding))]
    private int tab;
    [ObservableProperty] private string level = "DEBUG";
    [ObservableProperty] private string saveLevel = "DEBUG";
    [ObservableProperty] private string keyword = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool withBom = true;
    [ObservableProperty] private bool cancelStorage;
    [ObservableProperty] private double offset;
    [ObservableProperty] private string summary = "日志级别与保存级别独立设置。关键字 123 会被过滤。";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DroppedLabel))] private long dropped;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Code))] private string snippet = "logNet.RecordMessage(HslMessageDegree.DEBUG, \"PLC\", \"采集完成\");";
    [ObservableProperty] private int filter;
    [ObservableProperty] private string query = "";
    [ObservableProperty] private bool pattern;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterFailed))] private string filterError = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Stats), nameof(Empty))] private LogRow[] rows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Detail))] private LogRow? selected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Confirming), nameof(ConfirmText), nameof(ConfirmLabel))] private bool clearing;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Confirming), nameof(ConfirmText), nameof(ConfirmLabel))] private bool requested;
    [ObservableProperty] private bool running;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountText), nameof(ConfirmText))] private double planned = LogWorkshop.BigRun;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountText))] private int submitted;
    [ObservableProperty] private string report = "三条写入线程共享一个日志器。可随时停止并等待队列写完。";

    partial void OnTabChanged(int value) => Dismiss();
    partial void OnFilterChanged(int value) => ApplyFilter();
    partial void OnQueryChanged(string value) => ApplyFilter();
    partial void OnPatternChanged(bool value) => ApplyFilter();
    private void ApplyFilter()
    {
        try
        {
            string search = Query.Trim();
            var regex = Pattern && search.Length > 0 ?
                new Regex(search, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(60)) : null;
            var keep = Selected;
            Rows = current.Rows.Where(r => (Filter <= 0 || Filter >= Filters.Length || Filters[Filter] == r.Level) &&
                (regex?.IsMatch(r.Raw) ?? r.Raw.Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
            Selected = keep != null && Rows.Contains(keep) ? keep : Rows.FirstOrDefault();
            FilterError = "";
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException or NotSupportedException)
        {
            Rows = []; Selected = null;
            FilterError = "正则表达式无效或超出限制。请检查括号并简化表达式。";
        }
    }
    [RelayCommand] private void ResetFilter() { Query = ""; Pattern = false; Filter = 0; }
    private void SetCurrent(LogLoad value)
    {
        current = value;
        Selected = null;
        ApplyFilter();
        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(Parsed));
        OnPropertyChanged(nameof(Latest));
    }
    private void Notify(string state)
    {
        Summary = state;
        session.ToolMessage(state);
    }
    private Task Execute(Func<Task> action) => session.RunTool(async () =>
    {
        Dismiss();
        try { await action(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Summary = ex.Message; throw; }
    });
    private async Task Save(LogAction action, LogOptions config, bool demo = false)
    {
        var reply = await file.RecordAsync(action, config, demo, lifetime.Token);
        Snippet = $"logNet.HourDeviation = {config.Offset};\nlogNet.EncoderShouldEmitUTF8Identifier = {config.WithBom.ToString().ToLowerInvariant()};\n" +
            $"logNet.SetMessageDegree(HslMessageDegree.{config.SaveLevel});\n" +
            (config.Cancel ? "logNet.BeforeSaveToFile += (_, e) => e.HslMessage.Cancel = true;\n" : "") +
            (action is LogAction.DemoFault or LogAction.Exception
                ? "try\n{\n    " + (action == LogAction.DemoFault ? "throw new NullReferenceException();" : "int zero = 0;\n    _ = 100 / zero;") +
                  "\n}\ncatch (Exception ex)\n{\n    " + reply.Example + "\n}" : reply.Example);
        Dropped += reply.Dropped;
        SetCurrent(demo ? LogWorkshop.ParseLog(reply.Sample, "内存示例") : await file.ReadAsync(lifetime.Token));
        Notify(reply.State + (action == LogAction.DemoFault ? " · 已在本页捕获模拟异常" : ""));
    }
    internal Task DemoAsync()
    {
        Level = "INFO"; Keyword = "Modbus TCP"; Message = "本机联调完成，寄存器 0 读回 1467。";
        Tab = 1;
        return Save(LogAction.Message, Options, true);
    }
    [RelayCommand] private Task Write(string action) => Execute(() => Save(Enum.Parse<LogAction>(action), Options));
    [RelayCommand]
    private Task Load() => Execute(async () =>
    {
        SetCurrent(await file.ReadAsync(lifetime.Token)); Tab = 1;
        Notify(current.Size == 0 ? "本页的 log.txt 为空。" : "已载入本页的 log.txt");
    });
    public Task LoadExternalAsync(Stream input, string name) => Execute(async () =>
    {
        SetCurrent(await LogWorkshop.ReadAsync(input, name + " · 只读", lifetime.Token)); Tab = 1;
        Notify("已只读打开外部日志。所有写入仍使用本页的 log.txt。");
    });
    [RelayCommand] private void AskClear() { Dismiss(); Clearing = true; }
    [RelayCommand] private void AskStress() { Dismiss(); Requested = true; }
    [RelayCommand] private void Dismiss() { Clearing = Requested = false; }
    [RelayCommand]
    private Task Accept()
    {
        if (Clearing) return Execute(async () =>
        {
            string? backup = await file.BackupAndClearAsync(lifetime.Token);
            SetCurrent(await file.ReadAsync(lifetime.Token));
            Notify(backup == null ? "本页的日志已为空。" : "已备份并清空 · " + Path.GetFileName(backup));
        });
        if (!Requested) return Task.CompletedTask;
        var count = (int)Planned;
        return Execute(async () =>
        {
            Running = true; Submitted = 0;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            testing = stop;
            try
            {
                Report = "正在写入 INFO 日志…";
                var progress = new Progress<int>(number => { if (testing == stop) Submitted = Math.Max(Submitted, number); });
                var result = await file.StressAsync(count, Options, progress, stop.Token);
                Dropped += result.Dropped;
                Submitted = result.Submitted;
                Report = $"{(result.Cancelled ? "已停止" : "已完成")}   ·   提交 {Submitted:N0} 条   ·   回调 {result.Observed:N0} 条   ·   丢弃 {result.Dropped:N0} 条   ·   {result.WrittenBytes:N0} B   ·   {result.Milliseconds:N0} ms";
                SetCurrent(await file.ReadAsync(lifetime.Token));
                Notify(Report);
            }
            catch (Exception ex) { Report = ex.Message; throw; }
            finally { testing = null; Running = false; }
        });
    }
    [RelayCommand] private void Stop() { testing?.Cancel(); Report = "等待已提交的日志写入完成…"; }
    public void Cancel() => lifetime.Cancel();
    public void Dispose() { Cancel(); lifetime.Dispose(); }
}
