using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static IEnumerable<ConnectionBookmark> DeviceFixtures()
    {
        foreach (var page in DeviceCatalog.Pages.Values.Where(p => p.IsNative))
        {
            if (DeviceCatalog.RedisTitle(page.Key) != null || DeviceCatalog.UtilityTitle(page.Key) != null || DeviceCatalog.TerminalTitle(page.Key) != null ||
                MessagingDefinition.ForPage(page.Key) != null || page.Key is "FormVibrationSensorClient" or "FormSickBarCode" or "FormABBWebApi" or "FormAbbServer" or "FormFanucCncServer"
                    or "FormSiemensMPI" or "FormEstunTcp" or "FormHyundaiUdp" or "FormIEC104Server" or "FormKnx")
                continue;
            var vm = new MainViewModel(page);
            try
            {
                vm.Host = "127.0.0.1";
                vm.ServerPort = "12401";
                vm.Port = "12402";
                vm.ConnectTimeout = "3500"; vm.ReceiveTimeout = "4500";
                if (vm.Tightening is { } op && !page.IsServer)
                {
                    op.ConnectRevision = "2";
                    op.AutomaticAck = true;
                    op.KeepAlive = false;
                    op.Extra = "900-901";
                    op.Mid = "19"; op.Fields = "002\n03"; op.Station = "1"; op.Spindle = "8"; op.Tab = 3;
                    op.Rules.Add(new OpenRule(11, 1, false, [new("数量", "21-23", "参数集"), new("标识", "24-N")]));
                }
                if (vm.Web is { } web)
                {
                    web.Https = true; web.Latin1 = true; web.CrossDomain = false;
                    web.Method = 1; web.Path = "/Submit"; web.Body = "{\"id\":5}";
                    web.Headers.Add(new HttpFieldEditor(new WebField("X-Cell", "A", "工位")));
                    web.Headers.Add(new HttpFieldEditor(new WebField("X-Extra", "test", Enabled: false)));
                    web.Fields.Add(new HttpFieldEditor(new WebField("value", "306", "试验")));
                    web.CacheCommand.Execute(null);
                    web.ApiPath = "/Demo"; web.ApiBody = "已接收"; web.SetRouteCommand.Execute("GET");
                }
                if (vm.Secs is { } secs)
                {
                    if (!page.IsServer) secs.AddProgramsCommand.Execute(null);
                    secs.DeviceId = "7"; secs.ServerId = "13"; secs.AutoBack = false; secs.InitializeSelect = true;
                    secs.EncodingIndex = 2; secs.ServerEncoding = 4; secs.MaxSessions = "12";
                }
                if (vm.IsMotor) { vm.MotorRunIdle="0x1A"; vm.MotorRpi="50"; vm.MotorTimeout="4"; vm.MotorHardware=true; }
                if (vm.IsField) vm.Station="7";
            if (vm.IsSerial) { vm.SerialKindIndex = 0; vm.SerialName = "COM27"; vm.BaudRate = "19200"; }
                if (vm.IsModbus || vm.IsRtu || vm.IsNanjingDcs) { vm.Station = "9"; vm.ServerStation = "9"; vm.FormatIndex = 1; vm.AddressZero = false; vm.StringReverse = true; }
                if (vm.IsModbus) { vm.BatchLength = "64"; vm.Broadcast = "249"; vm.Disable06 = true; vm.StationCheck = false; }
                if (vm.HasLinkFormat) vm.FrameFormat = vm.FrameFormats[^1];
                if (vm.IsCipBrowser) { vm.Slot = "5"; vm.CipRoute = "1.0.1.5"; }
                if (vm.IsS7Classic) { vm.Rack = "1"; vm.Slot = "4"; vm.S7Type = 2; vm.LocalTsap = "0102"; }
                if (vm.IsMc) { vm.NetworkNumber = "1"; vm.NetworkStation = "3"; vm.TargetIo = "04FE"; }
                if (vm.IsDf1) { vm.SourceNode = "16"; vm.DestinationNode = "19"; }
                if (vm.IsFins) { vm.SourceNode = "13"; vm.DestinationNode = "19"; vm.GatewayCount = "2"; vm.ServiceId = "4"; vm.FinsUnit = "2"; }
                var item = vm.Snapshot(Guid.NewGuid().ToString("N"), "XBR:Fixture");
                if (!page.IsServer && (vm.IsModbus || vm.IsIndustrial) && !vm.IsDlt)
                    item = item with
                    {
                        Table = new([new("sample", item.Address, "short", Unit: "V", Description: "demo", DefaultValue: "123")], 750, 5),
                        Series = [new(true, "#3388EE", false)]
                    };
                yield return item;
            }
            finally { Await(vm.CloseAsync()); }
        }
    }

    private static Dictionary<string, XElement> ClassicDeviceXml(IEnumerable<XElement> samples)
    {
        var received = new Dictionary<string, XElement>();
        foreach (var batch in samples.Chunk(24))
        {
            var start = ClassicStart();
            start.ArgumentList.Add("--device-xml");
            start.RedirectStandardInput = true;
            using var process = Process.Start(start) ?? throw new Exception(start.FileName);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            IOException? pipeError = null;
            try
            {
                foreach (var item in batch)
                    process.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(item.ToString(SaveOptions.DisableFormatting))));
                process.StandardInput.Close();
            }
            catch (IOException ex) { pipeError = ex; }
            if (!process.WaitForExit(75000)) { process.Kill(); throw new TimeoutException("Published XML " + batch[0].Attribute("Type")?.Value); }
            var log = string.Join("\n", errors.Result.Split('\n').Where(l => !l.StartsWith("libpng")));
            Check(process.ExitCode == 0 && pipeError == null, log + pipeError?.Message);
            if (!string.IsNullOrWhiteSpace(log)) Console.Error.WriteLine(log);
            foreach (var line in output.Result.Split('\n').Where(l => l.StartsWith("XML ")))
            {
                var element = XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(line[4..].Trim())));
                received.Add(element.Attribute("Type")!.Value, element);
            }
            Console.WriteLine("XML forms returned: " + received.Count);
        }
        return received;
    }

    private static void CheckDeviceXml(bool baseline, bool published)
    {
        var fixtures = DeviceFixtures().ToArray();
        var encoded = XElement.Parse(ToDeviceXml(fixtures));
        var exported = encoded.Elements("Device").ToDictionary(item => item.Attribute("Type")!.Value);
        var legacyMotor = new XElement(exported["FormOrientalMotorCip"]);
        legacyMotor.Attribute("RunIdleHeader")!.Remove();
        var restored = FromDeviceXml(new XElement("DeviceList", legacyMotor).ToString()).Items.Single();
        Check(restored.Plc?.Motor is { RunIdleHeader: 0, RPITime: 50, ActualTimeout: 4, UseHardware: false }, "Missing RunIdleHeader on old XML");
        var data = FromDeviceXml(encoded.ToString());
        Check(data.Items.Count == fixtures.Length, "Skipped XML " + string.Join(", ", fixtures.Select(i => i.Form).Except(exported.Keys)));
        foreach (var row in data.Items)
        {
            var vm = new MainViewModel(DeviceCatalog.Page(row.Form));
            try
            {
                vm.Restore(row);
                if (vm.IsCipBrowser)
                    Check(vm.CipRoute == "1.0.1.5" && vm.Slot == "5" && vm.SelectedTab == MainViewModel.CipBrowserTab, "CIP Browser XML");
                if (vm.IsMotor) Check(vm.MotorRunIdle == "26" && vm.MotorRpi == "50" && vm.MotorTimeout == "4" && !vm.MotorHardware, "MRC XML");
                var copy = vm.Snapshot(row.Id, row.Name);
                Check(vm.CanQuickStart && !vm.IsConnected && !vm.IsMonitoring && !vm.IsServerRunning, "XML had side effects " + row.Form);
                var second = FromDeviceXml(ToDeviceXml([copy])).Items.Single();
                Check(row.Form == second.Form && row.Port == second.Port && row.ServerPort == second.ServerPort &&
                    row.Plc?.CipRoute == second.Plc?.CipRoute && row.Plc?.Motor == second.Plc?.Motor && row.Plc?.FrameFormat == second.Plc?.FrameFormat && row.Plc?.Serial == second.Plc?.Serial && row.Modbus?.DataFormat == second.Modbus?.DataFormat &&
                    row.Table.Tags.Count == second.Table.Tags.Count && row.Address == second.Address, "XML restore: " + row.Form);
            }
            finally { Await(vm.CloseAsync()); }
        }
        Console.WriteLine("XBR XML round-trip: " + fixtures.Length);
        if (!published) return;
        var received = ClassicDeviceXml(exported.Values);
        var result = new List<string> { "Form\tHSL Load/Save\tXBR reimport\tPoint table\tShared fields checked\tFields" };
        int failed = 0, tables = 0, checks = 0;
        foreach (var (form, expected) in exported)
        {
            if (!received.TryGetValue(form, out var actual))
            { result.Add(form + "\tFAIL\t-\t-\t0\t-"); failed++; continue; }
            var parsed = FromDeviceXml(new XElement("DeviceList", actual).ToString());
            var row = parsed.Items.SingleOrDefault();
            var errors = new List<string>();
            if (row == null || row.Name != "XBR:Fixture") errors.Add("reimport");
            var keys = actual.Attributes()
                .Where(attr => attr.Name.LocalName != "EnableWriteBitToWordRegister" || bool.TryParse(attr.Value, out _)).Select(a => a.Name.LocalName).Where(key => key is not ("Name" or "Type" or "Guid" or "Interval" or "SleepTime")).ToArray();
            foreach (var key in keys)
            {
                string a = actual.Attribute(key)!.Value, b = expected.Attribute(key)!.Value;
                if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) continue;
                errors.Add(key + "=" + a + " vs " + b);
            }
            if (form == "FormAllenBrandlyBrowser" && (row?.Plc?.Slot != 5 || row.Port != 12402 || row.Host != "127.0.0.1"))
                errors.Add("CIP browser slot or endpoint");
            if (form == "FormHttpClient" && (row?.Http is not { Https: true, Latin1: true } http ||
                http.Request.Headers is not [{ Key: "X-Cell", Description: "工位" }, { Enabled: false }] ||
                http.Request.Fields is not [{ Key: "value", Value: "306" }] || http.Saved is not [{ Path: "/Submit", Method: "POST", Body: "{\"id\":5}", Headers.Length: 2, Fields.Length: 1 }]))
                errors.Add("HTTP headers, fields or saved API");
            if (form == "FormHttpServer" && row?.Http is not { CrossDomain: false, Routes: [{ Method: "GET", Path: "/Demo", Body: "已接收" }] })
                errors.Add("HTTP route");
            if (SecsService.Supports(form))
            {
                var templates = expected.Elements().SelectMany(g => g.Elements("SecsTreeItem")).Select(SecsTemplate.FromXml).ToArray();
                var host = form == "FormSecsGem";
                var items = host ? row?.Secs?.Hosts : row?.Secs?.Equipment;
                if (items == null || items.Length != (host ? 73 : 56) || !items.SequenceEqual(templates))
                    errors.Add("SECS S/F, W, descriptions, data or alternate data");
                if (host ? row is not { Port: 12402, Secs: { DeviceId: 7, Encoding: 2, AutoBack: false, InitializeSelect: true } } :
                    row is not { ServerPort: "12401", Secs: { ServerId: 13, ServerEncoding: 4, MaxSessions: 12 } })
                    errors.Add("SECS endpoint or options");
            }
            if (form == "FormOpenProtocol" && (row?.Open is not { Tab: 3, Read.Fields: "002\n03" } op ||
                op.Rules is not [{ Fields: [{ Name: "数量", Range: "21-23", Description: "参数集" }, { Range: "24-N" }] }]))
                errors.Add("Open Protocol custom rules");
            bool points = actual.Elements("DataTableItem").Any();
            if (form is "FormModbus" or "FormMelsecBinary" or "FormSiemensS1200" or "FormOmron" && !points) errors.Add("expected point table");
            if (points)
            {
                tables++;
                if (row?.Table.Tags.SingleOrDefault() is not { Name: "sample", DataTypeCode: "short", Unit: "V", Description: "demo", DefaultValue: "123" }
                    || row.Table.Interval != 750 || row.Table.SleepTime != 5 || row.Table.Tags[0].Address != expected.Element("DataTableItem")?.Attribute("Address")?.Value)
                    errors.Add("point table");
            }
            if (keys.Length == 0) errors.Add("no common fields");
            if (errors.Count > 0) { failed++; Console.Error.WriteLine("DIFF " + form + " " + string.Join(", ", errors)); }
            checks += keys.Length;
            result.Add($"{form}\t{(errors.Count == 0 ? "PASS" : "DIFF")}\t{(row == null ? "FAIL" : "PASS")}\t{(points ? "PASS" : "-")}\t{keys.Length}\t{string.Join(",", keys)}");
        }
        string root = baseline && failed == 0 ? "docs/baseline" : "artifacts";
        File.WriteAllLines(Path.Combine(root, "published-devices.tsv"), result, new UTF8Encoding(false));
        Console.WriteLine($"Published device XML: {received.Count}/{fixtures.Length} forms, {checks} fields, {tables} point tables, {failed} failures.");
        Check(failed == 0, "Device XML comparison failed");
    }
}
