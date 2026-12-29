using Avalonia.Controls;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void VerifyIec(WorkspaceViewModel shell)
    {
        var view = window.OpenDevice("FormIEC104Server");
        Pump(180);
        Check(view.IecTab == 1 && view.ServerPort == "2404" && ((TabControl)Named("IecTabs")).SelectedIndex == 1, "IEC defaults");
        Await(view.StartDemoAsync());
        WaitUntil(() => view.IecRows.Length == 100 && view.IecTotal == 600, view.LastAction);
        Check(view.IecTab == 0 && view.IecKind == 4 && view.IecComplete == 1 && view.IecRows[1].Value == "23.5", "Missing short float");
        Click(Named("Interrogate"));
        WaitUntil(() => view.IecComplete == 2, "IEC general interrogation button");
        view.IecTab = 1;
        view.IecValue = "36.75";
        view.IecAddress = "1";
        Pump(180);
        Click(Named("UpdateIecPoint"));
        WaitUntil(() => view.IecRows.Any(p => p.Address == 1 && p.Value == "36.75"), "IEC simulated change");
        Capture("iec104-station");
        view.IecTab = 0;
        WaitUntil(() => view.IecRows.Any(p => p.Address == 1 && p.Value == "36.75" && p.Cause.StartsWith("3 ")), "Spontaneous IEC event");
        Capture("iec104");
        view.IecFilter = "99";
        Check(view.IecRows.Single().Address == 99, "IEC IOA filter");
        view.IecFilter = "";
        view.IecTab = 2;
        view.IecValue = "42.25";
        Pump(160);
        Click(Named("SendIecSetting"));
        WaitUntil(() => !view.IsBusy, view.LastAction);
        view.IecTab = 0;
        WaitUntil(() => view.IecRows.Any(p => p.Address == 1 && p.Value == "42.25"), "IEC client write feedback");
        view.IecTab = 3;
        WaitUntil(() => view.IecRecords.Length > 0 && view.IecHex.Length > 0, "ASDU hex data");
        Capture("iec104-asdu");
        view.IecTab = 1;
        var saved = view.Snapshot("station", "ISO");
        var restored = window.OpenDevice(saved.Form, saved);
        Check(restored.IecTab == 1 && restored.IecKind == 4 && !restored.IsConnected && !restored.IsServerRunning, "IEC restore changed state");
        Await(window.CloseDocumentsAsync());
        Check(!view.IsConnected && !view.IsServerRunning && shell.DocumentCount == 0, "IEC cleanup");
        Console.WriteLine("IEC 104 UI checks passed.");
    }
}
