using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void ComparePointControl(TableDefinition sample, bool baseline)
    {
        var start = ClassicStart();
        start.ArgumentList.Add("--point-table");
        start.RedirectStandardInput = true;
        using var process = Process.Start(start) ?? throw new Exception(start.FileName);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(sample.Save().ToString())));
        process.StandardInput.Close();
        if (!process.WaitForExit(30000)) { process.Kill(); throw new TimeoutException("Original point table"); }
        Check(process.ExitCode == 0, errors.Result);
        string Extract(string key)
        {
            var line = output.Result.Split('\n').Single(record => record.StartsWith(key, StringComparison.Ordinal));
            return Encoding.UTF8.GetString(Convert.FromBase64String(line[key.Length..].Trim()));
        }
        var xml = PointImport.Parse(Extract("POINTS "), false);
        var source = Extract("TABLE ");
        var csv = PointImport.Parse(source, true);
        var expected = sample.Tags.Append(new TagDefinition("尾项", "400", "short")).ToArray();
        Check(xml.Tags.Length == expected.Length && csv.Tags.Length == expected.Length &&
            xml.Interval == sample.Interval && xml.Sleep == sample.SleepTime, "WinForms append/timing mismatch");
        for (int i = 0; i < expected.Length; i++)
            Check(expected[i] == xml.Tags[i] && (expected[i] with { DefaultValue = "" }) == csv.Tags[i], $"Point {i} {expected[i]} vs XML {xml.Tags[i]} and CSV {csv.Tags[i]}");
        var generated = PointImport.ToDelimited(expected);
        Check(source == generated, $"HSL table header or field mismatch\n{source[..Math.Min(260, source.Length)]}\n{generated[..Math.Min(260, generated.Length)]}");
        if (baseline)
        {
            var summary = new
            {
                library = PlcDrivers.LibraryVersion,
                control = "DataTableControl",
                sample.Interval,
                sample.SleepTime,
                originalXml = xml.Tags,
                originalHeaders = source.Split('\r')[0].Split('\t'),
                matchedRows = expected.Length,
                trailingRowAppended = true,
                matchedHeaderAndEightColumns = true,
                systemClipboardUsed = false
            };
            File.WriteAllText("docs/baseline/published-point-table.json", System.Text.Json.JsonSerializer.Serialize(summary,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
        }
        Console.WriteLine($"Published table: {expected.Length} rows, 11 data types, timing, headers, 8 fields and append passed.");
    }

    private static void VerifyPointExchange(WorkspaceViewModel shell, WorkspaceStore store, bool classic, bool baseline)
    {
        var points = TagDefinition.DataTypes.Select((kind, i) => new TagDefinition("点位" + (i + 1), (100 + i * 10).ToString(), kind,
            kind == "string" ? 12 : i == 4 ? 3 : -1, kind == "string" ? "UTF8" : "ASCII", kind == "short" ? "x * 0.01" : "", kind == "short" ? "°C" : "",
            $"测试 {i} & 通道")).ToArray();
        var sample = new TableDefinition(points, 850, 11);
        var text = PointImport.ToDelimited(points);
        var xml = sample.Save();
        Check(PointImport.Parse(text, true).Tags.SequenceEqual(points) &&
            PointImport.Parse(xml.ToString(), false).Tags.SequenceEqual(points), "Native table round trip");
        if (classic) ComparePointControl(sample with { Tags = points.Select((tag, i) => tag with { DefaultValue = i == 2 ? "123" : i == 4 ? "[1,2,3]" : i == 10 ? "XBR" : "" }).ToArray() }, baseline);
        void Reject(Action test)
        {
            try { test(); }
            catch (Exception e) when (e is FormatException or ArgumentException or System.Xml.XmlException) { return; }
            throw new Exception("Expected invalid input");
        }
        Reject(() => PointImport.Parse("<Device/>", false));
        Reject(() => PointImport.Parse("<!DOCTYPE DataTable><DataTable/>", false));
        Reject(() => PointImport.Parse(text.Replace("\t-1\t", "\t-9\t"), true));
        Reject(() => PointImport.Parse(text.Replace("\tshort\t", "\tlonger\t"), true));
        Reject(() => PointImport.Parse(text.Replace("100\tbool", "\tbool"), true));
        Reject(() => PointImport.Parse(text.Replace("数据名", "自定义"), true));
        Reject(() => PointImport.Parse(xml.ToString().Replace("850", "foo"), false));
        Reject(() => PointImport.ToDelimited([points[0] with { Name = "=A1" }]));
        Reject(() => PointImport.ToDelimited([points[0] with { Description = "ABC\tDEF" }]));
        Check(PointImport.Parse("Name\tAddress\tType\tCoding\tLen\tUnit\tExpress\tDescription\n标签\tD1\tstring\tUTF8\t8", true)
            .Tags.Single().Length == 8, "HSL English");
        var vm = window.OpenDevice("FormModbus");
        vm.SelectedTab = 2; Pump(300);
        vm.TablePath = Path.Combine(Path.GetDirectoryName(store.PathName)!, "points-in.xml");
        var root = new XElement("DataTable", new XAttribute("Interval", "1230"), new XAttribute("SleepTime", 3),
            new XAttribute("Vendor", "kept"), new XElement(points[0].ToXml()));
        root.Element("DataTableItem")!.SetAttributeValue("Custom", "metadata");
        Directory.CreateDirectory(Path.GetDirectoryName(vm.TablePath)!);
        root.Save(vm.TablePath);
        try
        {
            vm.LoadTableCommand.Execute(null);
            Pump(150);
            Check(vm.PointSheet is { Reviewing: true } && vm.Tags.Count == 0 && vm.TableInterval != "1230", "File bypassed review");
            Click(Named("SheetApply"));
            Check(vm.Tags.Count == 1 && vm.TableInterval == "1230" && vm.TableSleep == "3", "File import");
            vm.TablePath = "point-table.xml";
            Click(Named("PointCsv"));
            Check(vm.PointClipboardFormat == 1, "CSV format not selected");
            Click(Named("CopyPoints"));
            string Copied()
            {
                var task = window.Clipboard!.TryGetTextAsync();
                Await(task);
                return task.Result ?? "";
            }
            Check(Copied() == PointImport.ToDelimited([points[0]]), "CSV did not match HSL");
            Await(window.Clipboard!.SetTextAsync(text));
            Click(Named("PastePoints"));
            WaitUntil(() => vm.SheetOpen || vm.HasError, "CSV preview");
            Check(vm.PointSheet?.Changes.Length == 11 && vm.Tags.Count == 1, "CSV changed live point table");
            Click(Named("SheetApply"));
            Check(vm.Tags.Count == 12 && vm.TableInterval == "1230" && vm.TableSleep == "3" && !vm.IsConnected, "CSV timing or connection");
            Click(Named("PointXml"));
            Click(Named("CopyPoints"));
            var copy = XElement.Parse(Copied());
            Check(copy.Elements().Count() == 12 && (string?)copy.Attribute("Vendor") == "kept" &&
                (string?)copy.Elements().First().Attribute("Custom") == "metadata", "Lost XML extensions");
            var few = new XElement("DataTable", new XAttribute("SleepTime", "8"), points[^1].ToXml());
            Await(window.Clipboard!.SetTextAsync(few.ToString()));
            Click(Named("PastePoints"));
            Click(Named("SheetResume"));
            Click(Named("SheetCancel"));
            Check(vm.Tags.Count == 12 && vm.TableSleep == "3" && !vm.SheetOpen, "Cancel lost data");
            Click(Named("PastePoints"));
            Click(Named("SheetApply"));
            Check(vm.Tags.Count == 13 && vm.TableSleep == "8" && vm.TableInterval == "1230", "Missing XML time cleared existing timing");
            Await(window.Clipboard!.SetTextAsync("<invalid>"));
            Click(Named("PastePoints"));
            Check(vm.HasError && !vm.SheetOpen && vm.Tags.Count == 13, "Partial invalid import");
            Click(Named("CopyPoints"));
            Capture("point-exchange");
            Click(Named("ClearPoints"));
            Check(vm.PointSheet is { Reviewing: true, Changes.Length: 13 } && vm.Tags.Count == 13, "No clear review");
            Click(Named("SheetApply"));
            Check(!vm.SheetOpen && vm.Tags.Count == 0 && !vm.IsMonitoring && !vm.IsConnected && !vm.IsServerRunning, "Clear or offline state");
            Await(window.CloseDocumentsAsync());
        }
        finally { File.Delete(Path.Combine(Path.GetDirectoryName(store.PathName)!, "points-in.xml")); }
        Console.WriteLine("Point exchange: HSL XML, tab-delimited CSV, append, timing, malformed input, metadata, clear and cancel passed.");
    }
}
