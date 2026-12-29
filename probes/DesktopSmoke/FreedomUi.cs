using Avalonia.Controls;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static string CheckFreedom(MainViewModel vm)
    {
        Check(vm.IsFreedom && vm.Result == "123" && vm.FreeResponse.EndsWith("00 7B"), vm.LastAction);
        Check(!vm.UsingCom && !vm.IsModbus && !vm.CanWriteBatch, "Freedom page mode");
        Execute(vm.WriteCommand);
        Check(!vm.HasError && vm.FreeResponse == FreedomService.WriteRegister, vm.LastAction);
        Execute(vm.ReadCommand);
        Check(!vm.HasError && vm.Result == "456" && vm.FreeResponse.EndsWith("01 C8"), vm.LastAction);
        Execute(vm.ReadTableCommand);
        Check(!vm.HasError && vm.Tags.Single().Value == "456", vm.TableStatus);
        return $"Freedom {(vm.IsSerial ? "Serial over TCP" : vm.IsUdp ? "UDP" : "TCP")} Modbus raw request, stx=9, 123 to 456, table";
    }
    private static void VerifyFreedom(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormFreedomTcpNet");
        Pump(220);
        Check(vm.Address == "" && vm.FormatIndex == 3 && vm.Port == "6000" && vm.ConnectTimeout == "3000", "FormFreedomTcpNet defaults");
        Click(Named("FillFreedom"));
        Check(vm.Address == FreedomService.ReadRegister && !vm.IsConnected, "Sample sent too early");
        Await(vm.StartDemoAsync());
        Check(!vm.HasError && !vm.IsMonitoring && vm.CanOperate && vm.FreeInfo.Contains("9 B"), vm.LastAction);
        Capture("freedom");
        Click(Named("FreeWrite"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(vm.FreeResponse == FreedomService.WriteRegister, vm.LastAction);
        Click(Named("ReadButton"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(vm.Result == "456", vm.LastAction);
        vm.SelectedTab = 1;
        Pump(180);
        vm.BatchDisplay = "UInt16";
        Execute(vm.ReadBatchCommand);
        Check(!vm.HasError && vm.BatchContent.Contains("456"), vm.LastAction);
        vm.SelectedTab = 12;
        Pump(180);
        Check(vm.FreeCode.Contains("device.ReadUInt16(") && vm.FreeCode.Contains(", 1);"), "Typed code sample");
        vm.Address = FreedomService.ReadPair; vm.Length = "2";
        Execute(vm.ReadCommand);
        Check(!vm.HasError && vm.Result == "456, 456" && vm.FreeCode.Contains(", 2);"), vm.LastAction);
        vm.DataType = "String"; vm.InputLength = "4"; vm.ReadEncoding = "Unicode-big";
        Execute(vm.ReadCommand);
        Check(!vm.HasError && vm.FreeCode.Contains("ReadString(") && vm.FreeCode.Contains(", 4, System.Text.Encoding.BigEndianUnicode)"), vm.FreeCode);
        vm.DataType = "UInt16"; vm.Length = "2";
        Execute(vm.ReadCommand);
        Capture("freedom-code");
        var copy = window.OpenDevice(vm.Page.Key, vm.Snapshot("free", "自由协议示例"));
        Check(!copy.IsConnected && copy.WriteAddress == vm.WriteAddress && copy.FormatIndex == 0 && copy.Address == vm.Address, "Restored freedom parameters");
        Await(window.CloseDocumentsAsync());
        foreach (var key in new[] { "FormFreedomSerial", "FormFreedomUdpNet" })
        {
            vm = window.OpenDevice(key);
            Pump(120);
            Await(vm.StartDemoAsync());
            CheckFreedom(vm);
            Await(window.CloseDocumentsAsync());
        }
        Console.WriteLine("Freedom protocol UI checks passed.");
    }
}
