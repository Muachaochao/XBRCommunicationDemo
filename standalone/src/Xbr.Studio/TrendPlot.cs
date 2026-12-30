using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Xbr.Studio;

public sealed class TrendPlot : Control
{
    private sealed record Sample(DateTimeOffset Time, double? First, double? Second);
    private readonly List<Sample> samples = new(120);
    private static readonly IBrush axis = Brush.Parse("#78889F"), primary = Brush.Parse("#2369EC"),
        reference = Brush.Parse("#10A58D"), dark = Brush.Parse("#152640");
    private static readonly Pen horizontal = new(Brush.Parse("#E8EDF5"), 1);
    private static readonly Pen vertical = new(Brush.Parse("#E7ECF3"), 1, new DashStyle([3, 5], 0));
    private static readonly Pen line = new(primary, 2.25, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly Pen comparison = new(reference, 1.6, new DashStyle([5, 3], 0));
    private static readonly LinearGradientBrush shade = new()
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = new GradientStops { new(Color.Parse("#342769EB"), 0), new(Color.Parse("#032769EB"), 1) }
    };
    private double? mouseX;
    internal int Count => samples.Count;
    internal bool HasNumbers => samples.Any(x => x.First.HasValue || x.Second.HasValue);
    private static double? Value(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) && Math.Abs(n) < 1e300
            ? n : bool.TryParse(text, out var b) ? b ? 1 : 0 : null;
    internal void Append(DateTimeOffset time, string? first, string? second)
    {
        if (samples.Count == 120) samples.RemoveAt(0);
        samples.Add(new(time.ToLocalTime(), Value(first), Value(second)));
        InvalidateVisual();
    }
    internal void Reset()
    {
        samples.Clear();
        mouseX = null;
        InvalidateVisual();
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        mouseX = e.GetPosition(this).X;
        InvalidateVisual();
    }
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        mouseX = null;
        InvalidateVisual();
    }

    private static FormattedText Label(string text, IBrush color, double size = 11) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Cascadia Mono, Consolas, Microsoft YaHei UI"), size, color);

    private static string Format(double n) => Math.Abs(n) is >= 100000 or (> 0 and < .001)
        ? n.ToString("G4", CultureInfo.InvariantCulture) : n.ToString("0.###", CultureInfo.InvariantCulture);

    public override void Render(DrawingContext ctx)
    {
        double width = Bounds.Width, height = Bounds.Height;
        if (width < 150 || height < 64) return;
        ctx.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var s in samples)
        {
            if (s.First is { } a) { min = Math.Min(min, a); max = Math.Max(max, a); }
            if (s.Second is { } b) { min = Math.Min(min, b); max = Math.Max(max, b); }
        }
        bool empty = double.IsInfinity(min);
        if (empty) { min = 0; max = 100; }
        double range = max - min;
        if (range == 0) range = Math.Max(1, Math.Abs(max) * .05);
        double pad = max == min ? range : range * .16;
        min -= pad; max += pad;
        double left = 62, right = width - 34, bottom = height - 26, top = 11;
        double X(int i) => left + (right - left) * i / Math.Max(1, samples.Count - 1);
        double Y(double v) => bottom - (bottom - top) * ((v - min) / (max - min));
        int rows = Math.Clamp((int)((bottom - top) / 30), 2, 5);
        for (int i = 0; i <= rows; i++)
        {
            var v = min + (max - min) * i / rows;
            double y = Y(v);
            ctx.DrawLine(horizontal, new(left, y), new(right, y));
            var label = Label(Format(v), axis);
            if (!empty) ctx.DrawText(label, new(Math.Max(0, left - label.Width - 12), y - label.Height / 2));
        }
        int cols = Math.Clamp((int)((right - left) / 120), 3, 8);
        int last = -1;
        for (int i = 0; i <= cols; i++)
        {
            int index = (int)Math.Round(Math.Max(samples.Count - 1, 0) * i / (double)cols);
            if (!empty && index == last) continue;
            last = index;
            double x = empty ? left + (right - left) * i / cols : X(index);
            ctx.DrawLine(vertical, new(x, top), new(x, bottom));
            if (empty) continue;
            var label = Label(samples[index].Time.ToString(samples.Count > 1 && (samples[^1].Time - samples[0].Time).TotalSeconds < 8
                ? "mm:ss.ff" : "HH:mm:ss", CultureInfo.InvariantCulture), axis);
            ctx.DrawText(label, new(x - label.Width / 2, bottom + 7));
        }
        if (empty) return;
        void Series(bool first)
        {
            double? V(int i) => first ? samples[i].First : samples[i].Second;
            for (int j = 0; j < samples.Count;)
            {
                if (V(j) == null) { j++; continue; }
                int begin = j;
                while (j + 1 < samples.Count && V(j + 1) != null) j++;
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(new(X(begin), Y(V(begin)!.Value)), false);
                    for (int i = begin + 1; i <= j; i++) path.LineTo(new(X(i), Y(V(i)!.Value)));
                    path.EndFigure(false);
                }
                if (first && j > begin)
                {
                    var fill = new StreamGeometry();
                    using (var path = fill.Open())
                    {
                        path.BeginFigure(new(X(begin), bottom), true);
                        for (int i = begin; i <= j; i++) path.LineTo(new(X(i), Y(V(i)!.Value)));
                        path.LineTo(new(X(j), bottom));
                        path.EndFigure(true);
                    }
                    ctx.DrawGeometry(shade, null, fill);
                }
                ctx.DrawGeometry(null, first ? line : comparison, geometry);
                ctx.DrawEllipse(first ? primary : reference, new Pen(Brushes.White, 1.5), new Point(X(j), Y(V(j)!.Value)), 4, 4);
                j++;
            }
        }
        Series(true);
        Series(false);
        if (mouseX is not { } mx || mx < left || mx > right) return;
        int hit = Math.Clamp((int)Math.Round((mx - left) / (right - left) * (samples.Count - 1)), 0, samples.Count - 1);
        var sample = samples[hit];
        var cursor = X(hit);
        ctx.DrawLine(new Pen(axis, 1), new(cursor, top), new(cursor, bottom));
        if (sample.First is { } value) ctx.DrawEllipse(primary, new Pen(Brushes.White, 1), new Point(cursor, Y(value)), 4, 4);
        var tip = Label(sample.Time.ToString("HH:mm:ss.fff") + "    " +
            (sample.First is { } actual ? Format(actual) : "—") +
            (sample.Second is { } target ? "    /    " + Format(target) : ""), Brushes.White, 12);
        double x0 = Math.Clamp(cursor - tip.Width / 2 - 9, 0, Math.Max(0, width - tip.Width - 20));
        ctx.DrawRectangle(dark, null, new Rect(x0, 0, tip.Width + 20, 28), 5, 5);
        ctx.DrawText(tip, new(x0 + 10, 6));
    }
}
