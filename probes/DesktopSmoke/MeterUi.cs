using Avalonia.Controls;
using System.Text.Json;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void VerifyMeters(WorkspaceViewModel shell)
    {
        var source = window.OpenDevice("FormDLT645OverTcp");
        source.Station = "000000123456";
        source.ServerStation = "000000234567";
        source.ServerMeterMatch = true;
        source.MeterPassword = "not-persisted-credential";
        source.MeterOperator = "not-persisted-operator";
        source.MeterFe = true;
        source.MeterIdentifierCheck = false;
        var snapshot = source.Snapshot("meter", "测试电表");
        var raw = JsonSerializer.Serialize(snapshot);
        Check(!raw.Contains("not-persisted"), "Saved a meter credential");
        var restored = window.OpenDevice(snapshot.Form, JsonSerializer.Deserialize<ConnectionBookmark>(raw));
        Check(restored.Station == source.Station && restored.ServerStation == source.ServerStation &&
              restored.ServerMeterMatch && !restored.MeterIdentifierCheck && restored.MeterFe &&
              restored.MeterPassword.Length == 0 && restored.MeterOperator.Length == 0, "DL/T bookmark mismatch");
        Await(window.CloseDocumentsAsync());

        var meter = window.OpenDevice("FormDLT698OverTcp");
        Pump(180);
        Check(meter.Length == "3" && meter.Address == "20-00-02-00" && meter.Station == "1", "DL/T 698 defaults");
        Click(Named("OptionsButton"));
        Capture("dlt698-options");
        Click(Named("OptionsButton"));
        Await(meter.StartDemoAsync());
        Check(!meter.HasError && meter.IsMonitoring && meter.Tags[0].Unit == "W" && meter.Tags[1].Unit == "Var", meter.LastAction);
        Execute(meter.StopTableCommand);
        Execute(meter.StopSimulationCommand);
        meter.SelectedTab = 0;
        meter.WriteValue = "[222,223,224]";
        Pump(180);
        Click(Named("WriteButton"));
        WaitUntil(() => !meter.IsBusy, "Voltage write did not complete");
        Check(!meter.HasError && meter.Result == "写后回读一致", meter.LastAction);
        meter.SelectedTab = 11;
        Pump(180);
        Click(Named("MeterNumber"));
        WaitUntil(() => !meter.IsBusy, "Meter address pending");
        Check(meter.MeterAddressResult == "000000000001", meter.LastAction);
        Click(Named("MeterRead"));
        WaitUntil(() => meter.MeterValues.Length == 3, "Meter values missing");
        Check(meter.MeterValues[0].Value == "222" && meter.MeterValues[2].Unit == "V" &&
              ((DataGrid)Named("MeterResults")).ItemsSource.Cast<MeterReading>().Count() == 3, "Wrong UI data for voltage");
        Capture("dlt698");
        Click(Named("MeterApduRequest"));
        WaitUntil(() => !meter.IsBusy, "APDU not complete");
        Check(meter.MeterResponse.StartsWith("85 01 01 20 10 02 00"), meter.LastAction);
        meter.MeterIdentifiers = "20-04-02-00;20-05-02-00";
        Execute(meter.ReadMeterDetailsCommand);
        Check(meter.MeterValues.Length == 2 && meter.MeterValues.All(i => i.Unit == ""), "Bulk OAD returned unexpected units");
        Await(window.CloseDocumentsAsync());

        var serial = window.OpenDevice("FormDLT645With1997");
        Check(serial.UsingCom && serial.Port == "502" && serial.ParityIndex == 0, "1997 serial defaults");
        Await(serial.StartDemoAsync());
        Execute(serial.StopTableCommand);
        Execute(serial.StopSimulationCommand);
        serial.SelectedTab = 11;
        Pump(150);
        Click(Named("MeterRead"));
        WaitUntil(() => serial.MeterValues.Length == 1, "645 identifier read");
        Check(serial.MeterValues[0].Identifier == "B6-11" && serial.MeterValues[0].Unit == "V", "645 units or address");
        Capture("dlt645-1997");
        Await(window.CloseDocumentsAsync());
        Check(shell.ServerCount == 0 && shell.DocumentCount == 0, "Meter windows remain open");
        Console.WriteLine("Meter UI checks passed.");
    }
}
