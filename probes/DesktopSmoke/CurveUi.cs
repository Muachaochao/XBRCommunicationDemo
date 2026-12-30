using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.VisualTree;
using TKCode.Arc;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckCurveVisibility(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormModbus");
        var pane = window.Dock.ActivePane!;
        string? failure = null;
        int scans = 0, drawings = 0;
        try
        {
            Await(vm.StartDemoAsync());
            WaitUntil(() => vm.IsMonitoring && vm.CurveCategories.Count >= 3, "No initial graph");
            vm.Tags[0].PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(Xbr.Desktop.Models.TagRow.LastUpdated)) return;
                scans++;
                if (vm.Tags[0].Error != "") failure = vm.Tags[0].Error;
            };
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.CurveCategories)) drawings++; };
            WaitUntil(() => drawings >= 3, "Visible chart did not refresh");
            var series = vm.CurveSeries[0];
            var start = vm.CurveCategories.Count;
            vm.SelectedTab = 2;
            Pump(350);
            int atTable = drawings, first = scans;
            WaitUntil(() => scans - first >= 7, "Table is not sampling");
            Check(drawings == atTable, "Chart rebuilt on the table page");
            var lazy = vm.CurveCategories;
            Check(lazy.Count >= start + 7 && drawings == atTable + 1, "On-demand projection missing samples");
            Check(ReferenceEquals(lazy, vm.CurveCategories) && vm.CurveSeries[0] == series, "Reading a clean projection caused a refresh");
            vm.SelectedTab = 3; Pump(420);
            var other = window.OpenDevice("FormSiemensS1200");
            Await(other.StartDemoAsync());
            WaitUntil(() => shell.ActiveSession == other && other.CurveCategories.Count >= 3, "Second live session");
            int hidden = drawings, background = scans;
            WaitUntil(() => scans >= background + 8, "Background polling stopped");
            Check(drawings == hidden, $"Background graph redrew {drawings - hidden} times");
            window.Dock.Activate(pane);
            WaitUntil(() => shell.ActiveSession == vm && drawings > hidden, "Reactivation did not catch up");
            var chart = (LineChart)Named("CurveChart");
            Check(vm.CurveCategories.Count >= lazy.Count + 8 && chart.Series[0] == series, "Lost background samples or graph identity");
            vm.SelectedTab = 5;
            Pump(820);
            Execute(vm.StopTableCommand);
            var last = vm.CurveCategories[^1];
            Check(last.ToString("HH:mm:ss.fff") == vm.Tags[0].LastUpdated, "Final round differs from displayed timestamp");
            Check(vm.CurveCategories.Count == vm.CurveCategories.Distinct().Count() && failure == null, "Duplicate or invalid background samples");
            Check(other.IsMonitoring && other.IsConnected, "Second session was interrupted");
            Console.WriteLine($"Visibility · {scans} scans, {drawings} graph refreshes, no background refresh and no missing samples");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }

    private static void CheckCurveTools(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormModbus");
        Await(vm.StartDemoAsync());
        WaitUntil(() => vm.IsMonitoring && vm.CurveCategories.Count > 3, "No samples");
        var chart = (LineChart)Named("CurveChart");
        var tag = vm.Tags[0];
        var next = vm.Tags[1];
        Check(chart.Series.Count == 2 && tag.DisplaySample.Contains(tag.Value) && tag.Value.Length > 0, "Live values");
        var original = Color.Parse(tag.CurveColor);
        var before = vm.CurveCategories.Count;
        var choices = Named("PlotChoices");
        void Edit(Xbr.Desktop.Models.TagRow row) => Click(choices.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
            .Single(b => b.DataContext == row && b.Classes.Contains("surface")));
        Edit(tag);
        Pump(250);
        Check(vm.EditingCurve == tag && Color.Parse(tag.CurveColor) == original, $"Editor changed value on open {tag.CurveColor}");
        var picker = (ColorPicker)Named("LineColor");
        var rose = Color.Parse("#DC375C");
        Check(picker.Color == original, $"Unbound color {picker.HexValue} for {tag.CurveColor}");
        picker.SetCurrentValue(ColorPicker.ColorProperty, rose);
        Pump(150);
        Check(Color.TryParse(tag.CurveColor, out var changed) && changed == rose && chart.Series[0].Color == rose,
            $"Style did not update {picker.HexValue} -> {tag.CurveColor} -> {chart.Series[0].Color}");
        bool prior = tag.CurveDashed;
        Click(Named("LineDashed"));
        Check(tag.CurveDashed != prior && chart.Series[0].IsDashed == tag.CurveDashed, "Dash mismatch");
        Click(Named("CurveSmooth"));
        Check(!vm.CurveSmooth && chart.Curve == ChartCurve.Linear, "Smooth toggle mismatch");
        var field = (NumberField)Named("StrokeEditor");
        field.SetCurrentValue(NumberField.ValueProperty, 3.5m);
        Pump(180);
        Check(vm.CurveStrokeWidth == 3.5, "Stroke width " + vm.CurveStrokeWidth);
        var minutes = (TextBox)Named("CurveMinutes");
        minutes.SetCurrentValue(TextBox.TextProperty, "0.01");
        Pump(180);
        Check(!vm.HasInvalidCurveWindow && vm.CurveCategories.Count <= 4, "Window should retain recent samples only");
        minutes.SetCurrentValue(TextBox.TextProperty, "-3");
        Pump(120);
        Check(vm.HasInvalidCurveWindow && vm.CurveCategories.Count > before, "Negative window");
        Click(Named("FullTrendWindow"));
        Check(vm.CurveWindowMinutes == "0" && !vm.HasInvalidCurveWindow, "Reset time");
        minutes.SetCurrentValue(TextBox.TextProperty, "0.0");
        Pump(200);
        Check(vm.CurveCategories.Count > before && vm.Tags.All(t => string.IsNullOrEmpty(t.Error)), "Acquisition stopped");
        vm.CurveCaption = "双通道采集";
        vm.HistoryPath = "trend.csv";
        vm.TablePath = "point-table.xml";
        window.MouseMove(new Point(512, 44));
        Capture("curve-styles");
        Edit(next);
        Pump(180);
        Check(vm.EditingCurve == next && ((ColorPicker)Named("LineColor")).Color == Color.Parse(next.CurveColor) &&
            Color.Parse(tag.CurveColor) == rose && Color.Parse(next.CurveColor) != rose, "Color bled to next channel");
        Click(Named("CloseCurveStyle"));
        Check(!vm.IsEditingCurve, "Editor not dismissed");
        window.Width = 1000; window.Height = 700;
        shell.Dark = true;
        Pump(450);
        Edit(tag);
        Check(vm.EditingCurve == tag && vm.IsMonitoring, "Compact style selection");
        var pane = chart.GetVisualAncestors().OfType<ScrollViewer>().First();
        Check(pane.Extent.Width <= pane.Viewport.Width + 2, $"Compact curve overflow {pane.Extent.Width}>{pane.Viewport.Width}");
        Capture("curve-styles-small");
        Click(Named("CloseCurveStyle"));
        Check(!vm.IsEditingCurve, "Compact close");
        Click(Named("PlotFocus"));
        Pump(200);
        var bottom = chart.TranslatePoint(new Point(0, chart.Bounds.Height), pane);
        Check(vm.ExpandCurve && bottom.HasValue && bottom.Value.Y < pane.Viewport.Height && chart.Bounds.Height >= 230 &&
            pane.Extent.Height <= pane.Viewport.Height + 1, $"Plot focus failed {bottom} {chart.Bounds} {pane.Extent}/{pane.Viewport}");
        window.MouseMove(new Point(500, 46));
        Capture("curve-focus-small");
        Shortcut(PhysicalKey.F11, RawInputModifiers.None);
        Check(!vm.ExpandCurve && chart.Bounds.Height == 300, "Restore curve");
        Shortcut(PhysicalKey.F11, RawInputModifiers.None);
        Check(vm.ExpandCurve, "F11 did not open focus");
        vm.SelectedTab = 2;
        Pump(150);
        Check(!vm.ExpandCurve, "Leaving the chart hid page header");
        vm.SelectedTab = 3;
        shell.Save(vm, "曲线回归");
        var saved = shell.Saved.Single();
        var restored = window.OpenDevice(saved.Form, saved);
        Check(!restored.IsMonitoring && restored.CurveStrokeWidth == 3.5 && !restored.CurveSmooth &&
            Color.Parse(restored.Tags[0].CurveColor) == rose && restored.Tags[0].CurveDashed == tag.CurveDashed &&
            restored.CurveCaption == vm.CurveCaption, "Curve settings not restored");
        restored.Tags[0].DataTypeCode = "byte";
        restored.Tags[0].Length = "";
        Check(restored.CurveSeries.Count == 2, "Missing byte");
        restored.Tags[0].Length = "2";
        Check(restored.CurveSeries.Count == 1, "Array as scalar");
        Await(window.CloseDocumentsAsync());
        Check(!vm.IsMonitoring && !vm.IsConnected && !vm.IsServerRunning, "Cleanup");
        Console.WriteLine("Curve UI: active acquisition, colors, dashes, smoothing, 3.5 px stroke, minutes, compact layout and restore passed.");
    }
}
