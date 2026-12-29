using System.Text;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Controls;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static DeviceListImport FromDeviceXml(string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var read = HslDeviceList.ReadAsync(stream);
        Await(read);
        return read.Result;
    }

    private static string ToDeviceXml(IEnumerable<ConnectionBookmark> entries)
    {
        using var stream = new MemoryStream();
        Await(HslDeviceList.Export(entries).WriteAsync(stream));
        return Encoding.UTF8.GetString(stream.ToArray()).TrimStart('\ufeff');
    }

    private static void CheckBookmarks(WorkspaceViewModel shell, WorkspaceStore store)
    {
        string source = """
            <DeviceList>
              <Device Type="FormSiemensS1200" Guid="11111111-1111-1111-1111-111111111111" Name="装配车间:一号线:主站 S7-1200"
                PipeSetting="TcpPipe" IP="127.0.0.1" Port="1102" Rack="0" Slot="1" LocalTSAP="256" ConnectType="2" Pdu="480"
                Interval="250" SleepTime="5" XbrAddress="DB1.10" XbrWriteAddress="DB1.20" Password="private-key"
                XbrTitle="产线温度" XbrSmooth="false" XbrStroke="3.5" XbrMinutes="30"
                XbrBatchAddress="DB1.0" XbrBatchCount="16" XbrParseEnabled="true" XbrDisplay="Int16">
                <DataTableItem Name="料仓温度" Address="DB1.10" DataTypeCode="short" Unit="°C" Expression="x / 10.0"
                  XbrPlot="true" XbrColor="#E84D68" XbrDashed="true"/>
                <XbrParse Name="温度" Type="short" ByteIndex="10" Length="1"/>
                <Extra Secret="not-exported"/>
              </Device>
              <Device Type="FormModbus" Name="装配车间:一号线:扭矩监控" IP="127.0.0.1" Port="1502" Station="8"
                AddressStartWithZero="false" StringReverse="true" DataFormat="1" DisableFunctionCode06="true"
                BroadcastStation="254" WordReadBatchLength="96" StationCheckMatch="false"/>
              <Device Type="FormMelsecBinary" Name="装配车间:二号线:三菱 Q" NetworkStationNumber="2" NetworkNumber="1"
                TargetIOStation="0x04FD" EnableWriteBitToWordRegister="Enable Write" Port="6010"/>
              <Device Type="FormOmronUdp" Name="装配车间:二号线:欧姆龙 CJ" PipeSetting="UdpPipe" Port="9601" NetNumber="3" DA1="" GCT="2" SID="44"/>
              <Device Type="FormModbusServer" Name="本机测试:Modbus 从站" Port="2502" Station="7" DataFormat="1"
                LocalIp="0.0.0.0" AddressMapping="2" TcpUdpBoth="2" RemoteWrite="false" MaskCode="true" StationIsolation="true"/>
              <Device Type="FormModbusRtu" Name="本机测试:仪表 RTU" PipeSetting="SerialPipe" ComPort="COM27" BaudRate="19200"
                DataBit="7" Parity="2" StopBit="2" Station="19" StationCheckMacth="false" DtrEnable="true"/>
              <Device Type="FormKuka" Name="本机测试:KUKA 变量" IP="127.0.0.1" Port="7001"/>
              <Device Type="FormModbus" Name="重复" Guid="11111111111111111111111111111111"/>
              <Device Type="FormModbus" EncryptXml="hidden"/>
              <Device Type="FormModbus" EncryptKeyXml="hidden"/>
              <Device Type="FormModbus" Port="65536"/>
              <Device Type="FormModbus" Name="错误::名称"/>
              <Device Type="FormModbus" Station="261"/>
              <Device Type="FormModbus" PipeSetting="SslPipe"/>
              <Device Type="FormPluginsNet" PluginFileName="unknown.dll"/>
              <Device Type="FormModbus"><DataTableItem DataTypeCode="what"/></Device>
              <History/>
            </DeviceList>
            """;
        var plan = FromDeviceXml(source);
        Check(plan.Items.Count == 7 && plan.Unsupported == 2 && plan.Encrypted == 2 && plan.Duplicate == 1 &&
            plan.Invalid == 4 && plan.OtherElements == 1, plan.Describe());
        Check(!shell.HasSaved && shell.DocumentCount == 0, "Preview changed workspace");
        void Reject(string xml)
        {
            try { FromDeviceXml(xml); }
            catch (Exception ex) when (ex is InvalidDataException or XmlException) { return; }
            throw new Exception("Invalid device list accepted");
        }
        Reject("<Other/>");
        Reject("<DeviceList><Device>");
        Reject("<!DOCTYPE DeviceList [<!ENTITY value 'sample'>]><DeviceList>&value;</DeviceList>");
        Reject("<DeviceList>" + string.Concat(Enumerable.Repeat("<Device/>", 2001)) + "</DeviceList>");
        Check(FromDeviceXml("<DeviceList><Device Type='FormModbus'>" +
            string.Concat(Enumerable.Repeat("<DataTableItem DataTypeCode='short' Address='100'/>", 201)) +
            "</Device></DeviceList>").Invalid == 1, "Excessive points");
        Check(shell.ImportSaved(plan) == 7 && shell.ImportSaved(plan) == 0 && shell.Saved.Count == 7 &&
            shell.DocumentCount == 0 && shell.ServerCount == 0, "Merge started a connection or lost a record");
        var persisted = File.ReadAllText(store.PathName);
        Check(!persisted.Contains("private-key") && !persisted.Contains("unknown.dll"), "Workspace retained unknown attributes");
        var xml = ToDeviceXml(shell.Saved);
        Check(!xml.Contains("Password") && !xml.Contains("private-key") && !xml.Contains("not-exported") &&
            !xml.Contains("0.0.0.0"), "Unsafe XML carried forward");
        var roundTrip = FromDeviceXml(xml);
        Check(roundTrip.Items.Count == 7 && shell.ImportSaved(roundTrip) == 0, "Reimport is not idempotent");
        Check(roundTrip.Items[1].Modbus is
        {
            Station: 8, AddressStartWithZero: false, StringReverse: true,
            DisableFunctionCode06: true, BroadcastStation: 254, StationCheck: false, WordReadBatchLength: 96
        }, "Modbus fields");
        Check(roundTrip.Items[2].Plc is { NetworkStation: 2, NetworkNumber: 1, TargetIO: 0x04FD, BitToWord: true }, "Q routing");
        Check(roundTrip.Items[3].Plc is { Source: 3, Destination: null, GatewayCount: 2, ServiceId: 44 }, "FINS/UDP fields");
        Check(roundTrip.Items[4].Server is
        {
            Station: 7, Port: 2502, RemoteWrite: false, StationIsolation: true, WriteMaskCode: true,
            AddressMapping: "Inovance H3U", Transport: "TCP+UDP", LoopbackOnly: true
        }, "Server fields");
        Check(roundTrip.Items[5].Plc is
        {
            Station: 19, StationCheck: false, Serial:
            {
                Name: "COM27", BaudRate: 19200, DataBits: 7,
                StopBits: "Two", Parity: "Even", Dtr: true
            }
        }, "COM fields");
        var file = Path.Combine(Path.GetDirectoryName(store.PathName)!, "devices.xml");
        try
        {
            File.WriteAllText(file, "keep-me");
            Await(HslDeviceList.Export(shell.Saved).SaveAsync(file));
            Check(File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(file)!, "devices.xml.*.bak").Single()) == "keep-me"
                && FromDeviceXml(File.ReadAllText(file)).Items.Count == 7, "XML backup");
        }
        finally
        {
            foreach (var own in Directory.GetFiles(Path.GetDirectoryName(file)!, "devices.xml*")) File.Delete(own);
        }

        window.Dock.Activate(window.Dock.Workspace.FindPane("saved")!);
        Pump(160);
        var list = (ListBox)Named("SavedTree");
        var search = (TextBox)Named("SearchBookmarks");
        Control Container(string title)
        {
            var row = shell.SavedRows.Single(item => item.Title == title);
            list.ScrollIntoView(row); Pump(80);
            return list.ContainerFromItem(row) ?? throw new Exception("Missing device row: " + title);
        }
        Check(shell.SavedRows.Length == 11 && shell.SavedRows[0].Total == 4, "Nested groups");
        Click(Container("装配车间"));
        Check(shell.SavedRows.Length == 5 && shell.SavedRows[0].Expanded == false, "Fold folder");
        search.SetCurrentValue(TextBox.TextProperty, "s71200");
        Pump(120);
        Check(shell.SavedRows.Length == 3 && shell.CountInFolder(shell.SavedRows[0]) == 4, "Filtered count or collapsed search");
        Shortcut(PhysicalKey.B);
        Shortcut(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Check(shell.SelectedSavedRow?.Entry?.Form == "FormSiemensS1200" && shell.DocumentCount == 0, "Search shortcut opened device");
        Shortcut(PhysicalKey.B);
        search.SetCurrentValue(TextBox.TextProperty, "9601");
        Pump(100);
        Check(shell.SavedRows.Last().Entry?.Form == "FormOmronUdp", "Endpoint search");
        Shortcut(PhysicalKey.Escape, RawInputModifiers.None);
        Check(shell.SavedRows.Length == 5, "Filter changed original folds");
        Click(Container("装配车间"));
        Click(Container("主站 S7-1200"), 2);
        WaitUntil(() => shell.DocumentCount == 1, "Double click did not open saved document");
        var device = shell.ActiveSession!;
        void CheckProfile(MainViewModel vm)
        {
            Check(!vm.IsConnected && !vm.IsServerRunning && !vm.IsMonitoring && vm.Address == "DB1.10" &&
                vm.SeparateWriteAddress && vm.WriteAddress == "DB1.20" && vm.DataType == "Int16" &&
                vm.Slot == "1" && vm.LocalTsap == "0100" && vm.S7Type == 2 && vm.Pdu == "480" &&
                vm.Tags.Count == 1 && vm.Tags[0].IsPlotted && vm.Tags[0].CurveDashed && vm.Tags[0].CurveColor == "#E84D68" &&
                vm.CurveTitle == "产线温度" && !vm.CurveSmooth && vm.CurveWindowMinutes == "30" && vm.CurveStrokeWidth == 3.5 &&
                vm.BatchAddress == "DB1.0" && vm.BatchParseEnabled && vm.BatchParseRows.Single().ByteIndex == "10" &&
                vm.BatchCount == "16" && vm.BatchDisplay == "Int16" && vm.TableInterval == "250", $"Restored parameters {vm.Address} {vm.WriteAddress} {vm.Slot} {vm.LocalTsap} {vm.DataType} {vm.CurveTitle} {vm.CurveStrokeWidth} {vm.BatchAddress} {vm.BatchCount} {vm.Tags.Count}");
        }
        CheckProfile(device);
        Shortcut(PhysicalKey.B);
        search.SetCurrentValue(TextBox.TextProperty, "s71200");
        Pump(90);
        Shortcut(PhysicalKey.Enter, RawInputModifiers.None);
        Check(shell.ActiveSession == device && shell.DocumentCount == 1, "Enter duplicated the saved connection");
        shell.SavedQuery = "";
        Pump(100);
        Check(shell.SavedRows.Single(r => r.Title == "主站 S7-1200").Open, "Missing active marker");
        window.MouseMove(new Point(700, 46));
        Capture("saved-groups");
        Click(Container("主站 S7-1200"), 2);
        Check(shell.DocumentCount == 1 && shell.ActiveSession == device, "Duplicate documents");
        Click(Container("主站 S7-1200"));
        Check(Named("NewSaved").IsEffectivelyEnabled, "Cannot make a saved copy");
        Click(Named("NewSaved"));
        Check(shell.DocumentCount == 2 && shell.ActiveSession != device, "Open copy");
        CheckProfile(shell.ActiveSession!);
        var second = shell.ActiveSession!;
        shell.RenameSaved(shell.SavedRows[0], "总装");
        Pump(100);
        Check(device.DisplayName == "总装:一号线:主站 S7-1200" && second.DisplayName == device.DisplayName, "Rename not propagated");
        shell.RenameSaved(shell.SavedRows.Single(r => r.Title == "主站 S7-1200"), "总装:一号线:设备 A");
        Check(second.DisplayName == device.DisplayName && device.DisplayName.EndsWith("设备 A"), "Rename record");
        shell.Save(second, second.DisplayName);
        var copy = new WorkspaceViewModel(store);
        var snapshot = copy.Saved.Single(row => row.Id == second.BookmarkId);
        var restored = window.OpenDevice(snapshot.Form, FromDeviceXml(ToDeviceXml([snapshot])).Items.Single());
        CheckProfile(restored);
        shell.Dark = true;
        window.Width = 1000; window.Height = 700;
        search.SetCurrentValue(TextBox.TextProperty, "设备 A"); Pump(110);
        Capture("saved-search-small");
        Check(shell.SavedRows.Length == 3 && shell.CountInFolder(shell.SavedRows[0]) == 4, "Delete preview while searching");
        shell.RemoveSaved(shell.SavedRows[0]);
        Check(shell.Saved.Count == 3 && shell.NoSavedMatch && shell.DocumentCount == 3 && second.BookmarkId == null &&
            restored.BookmarkId == null && device.BookmarkId == null, "Group removal affected open devices");
        Await(window.CloseDocumentsAsync());
        shell.SavedQuery = "";
        Check(new WorkspaceViewModel(store).Saved.Count == 3 && shell.SavedRows.All(r => !r.Open), "Persist group removal");
        Console.WriteLine("Saved list passed: grouped navigation, search, reuse, clone, rename, delete, XML merge, backup, point table, curve and batch settings.");
    }
}
