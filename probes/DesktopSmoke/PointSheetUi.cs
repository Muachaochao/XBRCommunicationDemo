using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;
using Xbr.Desktop.Models;
using Sheet = TKCode.Arc.DataGrid;
using Range = TKCode.Arc.DataGridCellRange;

internal static partial class Program
{
    private static void VerifyPointSheet(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormModbus");
        Await(vm.StartDemoAsync());
        WaitUntil(() => vm.CurveCategories.Count >= 4, "No readings for sheet");
        vm.SelectedTab = 2;
        Pump(300);
        Check(!Named("PointSheetButton").IsEffectivelyEnabled, "Live point definitions can change");
        Check(!Named("TagGrid").GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyEnabled), "Type editor remains live");
        Execute(vm.StopTableCommand);
        Pump(100);
        var a = vm.Tags[0];
        var b = vm.Tags[1];
        var oldA = a.Name;
        var oldB = b.Address;
        var originalTime = a.LastUpdated;
        vm.RefreshServerDisplay();
        var traffic = vm.TrafficSummary;
        PointSheetViewModel OpenEditor()
        {
            Click(Named("PointSheetButton"));
            Pump(200);
            Check(vm.SheetOpen && vm.PointSheet!.Rows.Count == vm.Tags.Count && !vm.CanEditTable, "No point editor");
            return vm.PointSheet!;
        }
        var draft = OpenEditor();
        var sheet = (Sheet)Named("SheetGrid");
        Check(sheet.Columns.Count == 12 && sheet.VisibleRowCount == 2 && sheet.Columns.All(c => c.IsEditable),
            $"Sheet columns {sheet.Columns.Count}, rows {sheet.VisibleRowCount}");
        Check(!sheet.Columns.Any(col => col.Key is "Value" or "Error" or "LastUpdated"), "Current values on clipboard");
        void Paste(string content, int row, int column)
        {
            var first = sheet.TranslatePoint(new Point(95, 86), window)!.Value;
            window.MouseMove(first);
            window.MouseDown(first, MouseButton.Left);
            window.MouseUp(first, MouseButton.Left);
            Pump(120);
            if (sheet.IsEditing) sheet.CancelEdit();
            sheet.SelectRange(new Range(row, column, row, column));
            Await(window.Clipboard!.SetTextAsync(content));
            Shortcut(PhysicalKey.V);
            Pump(220);
        }
        Capture("sheet-open");
        Paste("原料温度\t100\tshort\tASCII\t\t°C\r\n回水温度\t110\tshort\tASCII\t\t°C\r\n储罐压力\t150\tushort\tASCII\t\tkPa", 0, 0);
        Check(draft.Rows.Count == 3 && draft.Rows[0].Name == "原料温度" && draft.Rows[1].Address == "110" &&
              draft.Rows[2].DataTypeCode == "ushort" && draft.Rows[2].Unit == "kPa" && !draft.Rows[2].IsPlotted &&
              a.Name == oldA && b.Address == oldB && vm.Tags.Count == 2,
              $"Paste did not remain in draft: {string.Join('|', draft.Rows.Select(r => $"{r.Name} {r.Address} {r.DataTypeCode} {r.Unit}"))}");
        Check(sheet.CanUndo, "No native undo");
        Shortcut(PhysicalKey.Z);
        Check(draft.Rows[0].Name == oldA && draft.Rows[1].Address == oldB, $"Paste undo did not restore existing values {draft.Rows[0].Name}");
        // Arc records the appended rows and the pasted cell values as separate edits.
        bool undoRows = draft.Rows.Count > 2;
        if (undoRows) Shortcut(PhysicalKey.Z);
        Check(draft.Rows.Count == 2, "Paste undo did not remove appended row");
        sheet.Redo(); Pump(100);
        if (undoRows) { sheet.Redo(); Pump(100); }
        Check(draft.Rows.Count == 3 && draft.Rows[2].Name == "储罐压力", "Paste redo");
        Paste("-8", 2, 4);
        Click(Named("SheetReview"));
        Check(!draft.Reviewing && draft.HasError && draft.ErrorIndex == 2 && sheet.HasErrors && vm.Tags.Count == 2,
            $"Invalid length accepted {draft.Message}");
        Capture("point-sheet-error");
        Paste("2", 2, 4);
        sheet.SelectRange(new Range(0, 0, 2, 5));
        Pump(130);
        Capture("point-sheet");
        Click(Named("SheetReview"));
        Check(draft.Reviewing && draft.Changes.Length == 3 && draft.Changes.Count(c => c.History == "重置") == 1 &&
            draft.Changes.Count(c => c.History == "保留") == 1 && vm.Tags.Count == 2, "Bad change summary: " + draft.Message);
        Capture("point-sheet-review");
        Click(Named("SheetResume"));
        Check(!draft.Reviewing && draft.Rows.Count == 3, "Resume kept no data");
        Click(Named("SheetReview"));
        Click(Named("SheetApply"));
        Check(!vm.SheetOpen && vm.Tags.Count == 3 && vm.Tags[0] == a && a.Name == "原料温度" && a.LastUpdated == originalTime &&
            vm.Tags[1] != b && vm.Tags[1].Address == "110" && vm.Tags[1].Value == "" && vm.Tags[2].Length == "2",
            "Point apply changed wrong readings");
        vm.RefreshServerDisplay();
        Check(traffic == vm.TrafficSummary && !vm.IsMonitoring, $"Apply performed I/O {traffic} vs {vm.TrafficSummary}");
        vm.Tags[1].IsPlotted = false;
        Check(vm.CurveCategories.Count >= 4, "Erased history for unchanged point");
        vm.Tags[0].IsPlotted = false;
        vm.Tags[1].IsPlotted = true;
        Check(vm.CurveCategories.Count == 0, "New address inherited readings");
        Execute(vm.ReadTableCommand);
        Check(vm.Tags.All(row => row.Error == "" && row.Value != ""), "Read after explicit request: " + vm.TableStatus);
        shell.Dark = true; window.Width = 1000; window.Height = 700;
        Pump(250);
        draft = OpenEditor();
        sheet = (Sheet)Named("SheetGrid");
        sheet.AddRow(); Pump(200);
        Check(draft.Rows.Count == 4, "No row inserted");
        Paste("采样电流\t184\tushort", 3, 0);
        Capture("point-sheet-small");
        var right = Named("SheetReview").TranslatePoint(default, window);
        Check(right.HasValue && right.Value.X + Named("SheetReview").Bounds.Width <= window.Width && sheet.Bounds.Height > 185, "Compact editor unusable");
        Click(Named("SheetCancel"));
        Check(vm.Tags.Count == 3 && !vm.SheetOpen, "Cancel did not discard");
        var limit = new PointSheetViewModel("test", vm.Tags, "100");
        while (limit.Rows.Count <= PointSheetViewModel.Limit) limit.Rows.Add(new TagRow());
        Check(!limit.Review() && limit.HasError && limit.Message.Contains("200"), "Missing point limit");
        var stale = OpenEditor();
        stale.Rows[0].Address = "115";
        stale.Rows.RemoveAt(1);
        Check(stale.Review() && stale.Changes.Any(c => c.Kind == "移除"), "Delete preview");
        stale.Rows[0].Address = "117";
        stale.Apply();
        Check(stale.HasError && vm.Tags.Count == 3 && vm.Tags[0].Address == "100", "Changed draft was applied");
        stale.Close();
        Await(window.CloseDocumentsAsync());
        Console.WriteLine("Point sheet: paste, append, undo/redo, validations, review, history, isolation, explicit read, cancel, limit and stale draft passed.");
    }
}
