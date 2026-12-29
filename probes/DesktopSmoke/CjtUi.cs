using Avalonia.Controls;
using TKCode.Arc;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static string CheckCjt(MainViewModel vm)
    {
        Check(vm.IsCjt && !vm.IsMonitoring && !vm.UsingCom && vm.CjtRows.Length == 27 && vm.Tags.Single().Value == "1234.56", vm.LastAction);
        Check(vm.CjtRows[0].Unit == "m³" && vm.CjtRows[14].Identifier == "D1-2B" && vm.CjtRows[26].Identifier == "81-04", "Water meter data order");
        vm.CjtCurrent = "88.76";
        Execute(vm.SetFlowCommand);
        Execute(vm.ReadCommand);
        Check(!vm.HasError && vm.Result == "88.76", vm.LastAction);
        return "CJ/T 188 " + (vm.IsSerial ? "Serial over TCP" : "TCP") + " 17 queries, 27 values, sample flow 1234.56 to 88.76";
    }

    private static void VerifyCjt(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormCJT188OverTcp");
        Pump(160);
        Check(vm.CjtType == "19" && vm.MeterFe && vm.Station == CjtMeterSimulator.ExampleStation && vm.Address == "90-1F", "CJT network defaults");
        Check(((TextBox)Named("MeterStation")).MaxLength == 14, "CJT station length");
        vm.CjtMatch = true;
        Await(vm.StartDemoAsync());
        Check(!vm.HasError && vm.SelectedTab == 13, vm.LastAction);
        Pump(160);
        Check(Named("WaterList").Bounds.Height > 300, "Meter list invisible");
        Capture("cjt188-list");
        CheckCjt(vm);
        vm.SelectedTab = 4;
        Pump(200);
        vm.CjtCurrent = "229.76";
        Click(Named("SetCjtFlow"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Capture("cjt188-simulator");
        vm.SelectedTab = 13;
        Pump(150);
        Click(Named("ReadCjtList"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(vm.CjtRows[0].Value == "229.76", vm.CjtDataInfo);
        ((SegmentedControl)Named("WaterSection")).SelectedIndex = 1;
        Pump(140);
        Click(Named("WaterQuery"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(vm.MeterResponse.Contains("229.76") && vm.CjtCode.Contains("ReadStringArray"), vm.LastAction);
        Capture("cjt188-special");
        vm.CjtNextStation = "1289";
        Await(vm.CjtActionCommand.ExecuteAsync("assign"));
        Check(!vm.HasError && vm.Station == "00000000001289" && vm.ServerStation == vm.Station, vm.LastAction);
        var saved = vm.Snapshot("water", "本机水表");
        var other = window.OpenDevice(saved.Form, saved);
        Check(!other.IsConnected && !other.IsServerRunning && other.Station == vm.Station && other.CjtMatch && other.MeterFe, "CJT saved parameters");
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormCJT188");
        Pump(180);
        Check(vm.UsingCom && !vm.MeterFe, "Original CJT serial options");
        Await(vm.StartDemoAsync());
        CheckCjt(vm);
        Await(window.CloseDocumentsAsync());
        Console.WriteLine("CJ/T 188 UI checks passed.");
    }
}
