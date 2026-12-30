using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed record KukaEntry(string Time, string Operation, string Variable, string Display, string Elapsed, string Code);
public sealed record KukaReading(string Operation, string Program, string Jog, string Tool, string Output,
    double ProgramPercent, double JogPercent, KukaField[] Axes, KukaField[] Position);

public sealed partial class KukaPanel : ObservableObject
{
    public MainViewModel Owner { get; }
    public bool IsTcp { get; }
    public string Driver => IsTcp ? "KukaTcpNet" : "KukaAvarProxyNet";
    public ObservableCollection<KukaEntry> History { get; } = [];
    private static readonly string[] Groups = ["全部", "状态", "位姿", "程序", "设备"];
    private static readonly string[] OverviewKeys = ["$MODE_OP", "$OV_PRO", "$OV_JOG", "$ACT_TOOL", "$OUT[1]", "$AXIS_ACT", "$POS_ACT"];

    [ObservableProperty] private string search = "";
    [ObservableProperty] private int group;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MatchCount))] private KukaVariable[] matches = KukaCatalog.Variables;
    public bool HasSelection => Selected != null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] private KukaVariable? selected = KukaCatalog.Variables[0];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasEntry))] private KukaEntry? current;
    public bool HasEntry => Current != null;
    [ObservableProperty] private string code = "";
    [ObservableProperty] private string preview = "";
    [ObservableProperty] private KukaField[] fields = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowValue), nameof(ShowHistory), nameof(ShowCode))]
    private int pane;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOverview))] private KukaReading? overview;
    public bool HasOverview => Overview != null;
    [ObservableProperty] private string clock = "待读取";
    [ObservableProperty] private string programName = "MAIN";
    [ObservableProperty] private string programState = "未启动";

    public bool ShowValue => Pane == 0;
    public bool ShowHistory => Pane == 1;
    public bool ShowCode => Pane == 2;
    public string MatchCount => $"{Matches.Length} / {KukaCatalog.Variables.Length}";
    public bool CanRehearse => IsTcp && Owner.IsConnected && Owner.IsServerRunning && Owner.Host == "127.0.0.1" &&
        Owner.Port == Owner.ServerPort && Owner.CanOperate;

    public KukaPanel(MainViewModel owner, bool tcp)
    {
        Owner = owner;
        IsTcp = tcp;
        Code = $"var robot = new {Driver}(host, port);\nvar connection = robot.ConnectServer();";
    }

    internal void RefreshState()
    {
        if (!Owner.IsServerRunning) ProgramState = "未启动";
        OnPropertyChanged(nameof(CanRehearse));
    }

    internal void ConnectionChanged()
    {
        Overview = null;
        Clock = "待读取";
        if (Owner.IsConnected)
        {
            Preview = "";
            History.Clear();
            Current = null;
            Fields = [];
            Pane = 0;
            Code = $"var robot = new {Driver}(host, port);\nvar connection = robot.ConnectServer();";
        }
        RefreshState();
    }

    partial void OnSearchChanged(string value) => Filter();
    partial void OnGroupChanged(int value) => Filter();
    private void Filter()
    {
        var query = Search.Trim();
        var items = KukaCatalog.Variables.Where(item => (Group <= 0 || Group >= Groups.Length || item.Category == Groups[Group]) &&
            (item.Address.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Caption.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Note.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        var selected = Selected;
        Matches = items;
        Selected = selected != null && items.Contains(selected) ? selected : items.FirstOrDefault();
    }

    [RelayCommand]
    private void ChooseVariable()
    {
        if (Selected is not { } row) return;
        Owner.RobotIndex = Array.FindIndex(Owner.RobotRequests, r => r.Address == row.Example);
        Owner.Address = row.Example;
        Owner.RobotTab = 0;
    }

    [RelayCommand]
    private void ChooseHistory()
    {
        if (Current is not { } item) return;
        Preview = item.Display;
        Fields = KukaCatalog.ParseFields(Preview);
        Code = item.Code;
        Pane = 0;
    }

    [RelayCommand]
    private void ClearHistory()
    {
        History.Clear();
        Current = null;
        Preview = "";
        Fields = [];
        Code = "";
    }

    internal void Record(string address, string result, TimeSpan elapsed, string? written = null)
    {
        string method = written == null ? "读取" : "写入";
        string key = JsonSerializer.Serialize(address);
        string snippet = written == null ? $"var read = robot.ReadString({key});"
            : $"var write = robot.Write({key}, {JsonSerializer.Serialize(written)});";
        var entry = new KukaEntry(DateTime.Now.ToString("HH:mm:ss.fff"), method, address, result,
            elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms", snippet);
        History.Insert(0, entry);
        if (History.Count > 200) History.RemoveAt(History.Count - 1);
        Current = entry;
        ChooseHistory();
    }

    internal void ShowError(string error)
    {
        Fields = [];
        Preview = error;
        Pane = 0;
    }

    internal async Task ReadOverviewAsync(RobotService service, CancellationToken token)
    {
        var values = new string[OverviewKeys.Length];
        var watch = Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < values.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                values[i] = await service.ReadAsync(OverviewKeys[i]);
            }
            token.ThrowIfCancellationRequested();
            static double Percentage(string value) => double.TryParse(value.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture,
                out var v) && double.IsFinite(v) && v is >= 0 and <= 100 ? v : throw new FormatException("控制器返回的倍率不是 0–100 的数值。");
            var axes = KukaCatalog.ParseAxes(values[5]);
            var pose = KukaCatalog.ParsePosition(values[6]);
            if (axes.Length != 6 || pose.Length != 6) throw new FormatException("轴位置或笛卡尔坐标分量不完整或不匹配。");
            Overview = new(values[0], values[1], values[2], values[3], values[4], Percentage(values[1]), Percentage(values[2]), axes, pose);
            Clock = $"{DateTime.Now:HH:mm:ss.fff}  ·  {watch.Elapsed.TotalMilliseconds:0} ms";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { Clock = "刷新失败 · " + ex.Message; throw; }
    }
}
