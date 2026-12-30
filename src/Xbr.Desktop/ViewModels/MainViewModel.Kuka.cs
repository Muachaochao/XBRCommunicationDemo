using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public KukaPanel? Kuka { get; private set; }
    public bool IsKukaTcp => Kuka?.IsTcp == true;

    private void InitializeKuka()
    {
        Kuka = new(this, Robot!.Protocol == Xbr.Communication.RobotProtocol.KukaTcp);
        Host = "192.168.0.100";
        WriteVariable = IsKukaTcp ? "R1" : "$OV_PRO";
        RobotValue = "10";
        Interval = "1000";
    }

    [RelayCommand] private Task WriteKukaOnly() => Run(async () =>
    {
        if (Kuka == null) return;
        var key = WriteVariable.Trim();
        await WriteRobotVariable(key, RobotValue);
        Result = "写入成功";
        Log($"写入 {key} · 未回读");
    });

    private async Task WriteRobotVariable(string key, string value)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            await Controller.WriteAsync(key, value);
            Kuka?.Record(key, value, timer.Elapsed, value);
        }
        catch (Exception ex)
        {
            Kuka?.ShowError(ex.Message);
            throw;
        }
    }

    private async Task<string> ReadRobotVariable(string key)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var text = await Controller.ReadAsync(key, RobotUnit.Trim());
            Kuka?.Record(key, text, timer.Elapsed);
            return text;
        }
        catch (Exception ex)
        {
            Kuka?.ShowError(ex.Message);
            throw;
        }
    }

    [RelayCommand] private Task RefreshKukaStatus() => Run(async () =>
    {
        if (Kuka == null) return;
        await Kuka.ReadOverviewAsync(Controller, CancellationToken.None);
        Log("KUKA 概览已刷新 · 7 个变量");
    });

    // Program rehearsal is a local state change inside this document's test
    // variable pool. It has no client transport and cannot move a controller.
    [RelayCommand]
    private void RehearseKuka(string action)
    {
        if (Kuka is not { CanRehearse: true } panel) return;
        var name = panel.ProgramName.Trim();
        if (action == "Start" && (name.Length is < 1 or > 32 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
        {
            HasError = true;
            Log("请填写 1–32 个字母、数字或下划线作为演练名称。");
            return;
        }
        if (action is not ("Start" or "Stop" or "Reset")) return;
        if (action == "Start") Controller.Simulator.SetVariable("$PRO_IP.NAME[32]", name);
        if (action == "Reset") Controller.Simulator.SetVariable("$PRO_IP.SNR_C", "0");
        Controller.Simulator.SetVariable("$PRO_START", action == "Start" ? "TRUE" : "FALSE");
        panel.ProgramState = action switch { "Start" => $"演练中 · {name}", "Stop" => "已停止", _ => "已复位" };
        HasError = false;
        Log("仅本机变量演练 · " + panel.ProgramState);
    }
}
