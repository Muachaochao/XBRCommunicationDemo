using Avalonia.Controls;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static string CheckCarrier(MainViewModel vm)
    {
        Check(vm.IsRfid && vm.SelectedTab == 14 && vm.IsMonitoring && vm.IsSimulating && vm.Tags.Count == 2, vm.LastAction);
        Check(vm.TagUid.Length == 16 && vm.TagGeometry == "249 块 × 8 B" && vm.TagBlocks.Count == 12, vm.TagGeometry);
        Execute(vm.StopTableCommand);
        Execute(vm.StopSimulationCommand);
        vm.Address = "100"; vm.DataType = "Int16"; vm.WriteValue = "123";
        Execute(vm.WriteCommand);
        Execute(vm.ReadCommand);
        Check(vm.Result == "123", vm.LastAction);
        vm.Address = "102"; vm.DataType = "Hex"; vm.WriteValue = "41 42 43 44 45 46";
        Execute(vm.WriteCommand);
        Execute(vm.ReadTagBlocksCommand);
        Check(!vm.HasError && vm.TagBlocks[0].Text.EndsWith("AB") && vm.TagBlocks[1].Text.StartsWith("CDEF"), vm.LastAction);
        return "Turck ReaderNet RFID info, 12 blocks, 2 tags, Int16 123 and cross-block ABCDEF";
    }

    private static void VerifyPlcOptions(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormMelsecRBinary");
        Pump(140);
        Check(vm.IsMc && !vm.BitToWord && vm.Port == "6000" && vm.ConnectTimeout == "3000", "R series default settings");
        Click(Named("OptionsButton"));
        Capture("melsec-r");
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormLsisCnet");
        Pump(160);
        Check(vm.UsingCom && vm.BaudRate == "9600" && vm.BatchAddress == "MW100" && vm.Address == "M100" && vm.Station == "1", "LS Cnet defaults");
        Click(Named("OptionsButton"));
        Capture("lsis-cnet");
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormkossiCip");
        Pump(120);
        Check(vm.CanChooseSlot && vm.Slot == "0" && !vm.ContextAutoIncrement, "Kossi defaults");
        vm.ContextAutoIncrement = true;
        var saved = vm.Snapshot("cip", "CIP");
        var replay = window.OpenDevice(saved.Form, saved);
        Check(replay.ContextAutoIncrement, "Kossi context did not persist");
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormTurckReaderServer");
        Pump(200);
        Check(vm.SelectedTab == 4 && vm.ReaderBlockSize == "8" && vm.ServerPort == "5500" && ((TextBox)Named("ReaderBlockSize")).Text == "8", "RFID simulator defaults");
        vm.ReaderBlockSize = "16";
        saved = vm.Snapshot("reader", "本机载码体");
        replay = window.OpenDevice(saved.Form, saved);
        Check(replay.ReaderBlockSize == "16" && !replay.IsServerRunning, "RFID block size did not persist");
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormTurckReaderNet");
        Pump(120);
        Check(vm.Address == "100" && vm.Port == "5500", "Turck defaults");
        Await(vm.StartDemoAsync());
        Pump(240);
        CheckCarrier(vm);
        Capture("turck-rfid");
        Check(Named("RfidTable") is DataGrid { IsVisible: true, ItemsSource: not null } grid && grid.Bounds.Height > 200, "Missing block table");
        Click(Named("ReadTagInfo"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(vm.TagBlocks.Count == 0 && vm.TagUid.Length == 16, "Tag refresh did not reset stale blocks");
        vm.TagFirstBlock = "248"; vm.TagBlockCount = "2";
        Execute(vm.ReadTagBlocksCommand);
        Check(vm.HasError && vm.TagBlocks.Count == 0, "Read past last block");
        vm.TagFirstBlock = "12"; vm.TagBlockCount = "4";
        Click(Named("ReadTagBlocks"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(vm.TagBlocks.Count == 4 && vm.SelectedBlock?.Offset == 96, vm.LastAction);
        Click(Named("UseTagBlock"));
        Check(vm.SelectedTab == 0 && vm.Address == "96" && vm.DataType == "Hex" && vm.Length == "8", vm.LastAction);
        Execute(vm.ReadCommand);
        Check(vm.Result == vm.WriteValue.Replace(" ", ""), "Filled block differs from tag");
        Execute(vm.DisconnectCommand);
        Check(vm.TagBlocks.Count == 0 && vm.TagUid == "等待读取", "Tag remains on disconnect");
        Await(window.CloseDocumentsAsync());
        Console.WriteLine("PLC options and RFID UI checks passed.");
    }
}
