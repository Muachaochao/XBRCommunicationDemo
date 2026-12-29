using System.Collections.ObjectModel;
using System.Xml.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsCnc => Page.Key is "FormCncFanuc" or "FormFanucCncServer";
    public bool HasCncSimulator => IsCnc && FanucCncService.Available;
    public CncOperation[] CncOperations { get; } = [.. FanucCncService.Reads];
    public ObservableCollection<CncNodeRow> CncNodes { get; } = [];
    public ObservableCollection<CncTestResult> CncChecks { get; } = [];
    private FanucCncService? cncService;
    private FanucCncService Cnc => cncService ?? throw new InvalidOperationException("请先打开 CNC 设备。");
    private CancellationTokenSource? cncTesting;

    [ObservableProperty] private int cncIndex;
    [ObservableProperty] private int cncTab;
    [ObservableProperty] private bool cncLogPaused;
    [ObservableProperty] private bool isTestingCnc;
    [ObservableProperty] private string cncSummary = "启动服务后可在本机运行 20 项自检。";
    [ObservableProperty] private string cncPath = "fanuc-nodes.xml";
    [ObservableProperty] private CncNodeRow? selectedCncNode;
    partial void OnCncIndexChanged(int value)
    {
        if (IsCnc && value >= 0 && value < CncOperations.Length) Address = CncOperations[value].Method;
    }
    partial void OnCncTabChanged(int value)
    {
        if (IsCnc) SelectedTab = value == 0 ? 0 : ServerTab;
    }

    private void InitializeCnc(string directory)
    {
        cncService = new();
        cncService.Message += message => Dispatcher.UIThread.Post(() =>
        {
            if (!closing && !CncLogPaused) AppendSimulationLog(message);
        });
        Port = ServerPort = "8193";
        Address = CncOperations[0].Method;
        CncPath = Path.Combine(directory, "fanuc-nodes.xml");
        if (HasCncSimulator) SetCncNodes(FanucCncService.Defaults());
        CncTab = Page.IsServer ? 1 : 0;
    }

    [RelayCommand] private Task ReadCnc() => Run(ReadCncCore);
    private async Task ReadCncCore()
    {
        if (CncIndex < 0 || CncIndex >= CncOperations.Length) throw new ArgumentException("请选择查询项目。");
        var request = CncIndex;
        Result = await Cnc.ReadAsync(request);
        Log($"读取 {CncOperations[request].Name} · {Result.Length} 个字符");
    }

    [RelayCommand]
    private Task TestCnc() => Run(async () =>
    {
        CncChecks.Clear();
        IsTestingCnc = true;
        CncSummary = "正在连接本机并读取 20 项数据…";
        using var token = cncTesting = new();
        try
        {
            var rows = await Cnc.SelfTestAsync(token.Token);
            foreach (var row in rows) CncChecks.Add(row);
            int passed = rows.Count(row => row.Success);
            CncSummary = $"自检通过 {passed} / {rows.Count}  ·  127.0.0.1:{Cnc.Port}";
            HasError = passed != rows.Count;
            Log(CncSummary);
        }
        catch (OperationCanceledException) { CncSummary = "已取消自检"; }
        catch { CncSummary = "自检失败，请检查服务日志。"; throw; }
        finally { IsTestingCnc = false; cncTesting = null; }
    });
    [RelayCommand] private void CancelCncTest() => cncTesting?.Cancel();
    [RelayCommand] private void ClearCncLog() => SimulationLog = "";

    private XElement CncSnapshot() => new("FanucNodes", CncNodes.Select(node => node.ToXml()));
    private void SetCncNodes(XElement root)
    {
        var list = root.DescendantsAndSelf("FanucNodes").First().Elements("Node").Select(CncNodeRow.FromXml).ToArray();
        CncNodes.Clear();
        foreach (var row in list) CncNodes.Add(row);
        SelectedCncNode = CncNodes.FirstOrDefault();
    }

    [RelayCommand]
    private void AddCncNode()
    {
        var row = new CncNodeRow();
        CncNodes.Add(row);
        SelectedCncNode = row;
    }
    [RelayCommand]
    private void DuplicateCncNode()
    {
        if (SelectedCncNode is not { } selected) return;
        var row = CncNodeRow.FromXml(selected.ToXml());
        row.Name += " · 副本";
        row.Enabled = false;
        CncNodes.Insert(CncNodes.IndexOf(selected) + 1, row);
        SelectedCncNode = row;
    }
    [RelayCommand]
    private void DeleteCncNode()
    {
        if (SelectedCncNode is not { } selected) return;
        var index = CncNodes.IndexOf(selected);
        CncNodes.Remove(selected);
        SelectedCncNode = CncNodes.Count == 0 ? null : CncNodes[Math.Min(index, CncNodes.Count - 1)];
    }
    [RelayCommand]
    private void MoveCncNode(string delta)
    {
        if (SelectedCncNode is not { } selected) return;
        var index = CncNodes.IndexOf(selected);
        var next = index + int.Parse(delta);
        if (next < 0 || next >= CncNodes.Count) return;
        CncNodes.Move(index, next);
        SelectedCncNode = selected;
    }
    [RelayCommand] private void ResetCncNodes() => SetCncNodes(FanucCncService.Defaults());

    [RelayCommand]
    private Task ApplyCncNodes() => Run(async () =>
    {
        var xml = CncSnapshot();
        if (IsServerRunning) await Cnc.ApplyAsync(xml);
        else await Task.Run(() => FanucCncService.Validate(xml));
        Log($"{CncNodes.Count} 个节点 · " + (IsServerRunning ? "已应用到本机服务" : "条件校验通过"));
    });

    [RelayCommand]
    private Task SaveCncNodes() => Run(async () =>
    {
        var path = Path.GetFullPath(CncPath);
        var xml = CncSnapshot();
        await Task.Run(() =>
        {
            FanucCncService.Validate(xml);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path)) File.Copy(path, path + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak");
            xml.Save(path);
        });
        Log($"已保存 {CncNodes.Count} 个 CNC 节点");
    });

    [RelayCommand]
    private Task LoadCncNodes() => Run(async () =>
    {
        var path = CncPath;
        var xml = await Task.Run(() =>
        {
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new FormatException("节点文件不能超过 8 MB。");
            var table = XElement.Load(path);
            FanucCncService.Validate(table);
            return table;
        });
        SetCncNodes(xml);
        Log($"已加载 {CncNodes.Count} 个节点，点击应用或启动服务后生效。");
    });
}
