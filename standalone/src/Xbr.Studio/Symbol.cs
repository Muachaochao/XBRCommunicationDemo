using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Xbr.Studio;

public sealed class Symbol : TemplatedControl
{
    private static readonly Dictionary<string, Geometry> Shapes = new()
    {
        ["network"] = Geometry.Parse("M4,4 H20 V10 H4 Z M4,14 H20 V20 H4 Z M7,7 H9 M7,17 H9 M15,7 H17 M15,17 H17"),
        ["plug"] = Geometry.Parse("M8,3 V8 M16,3 V8 M5,8 H19 V11 A7,7 0 0 1 5,11 Z M12,18 V22"),
        ["link"] = Geometry.Parse("M9,15 L15,9 M11,6 L13,4 A5,5 0 0 1 20,11 L17,14 M13,18 L11,20 A5,5 0 0 1 4,13 L7,10"),
        ["chart"] = Geometry.Parse("M3,4 V20 H21 M6,15 L10,10 L14,13 L20,6"),
        ["wave"] = Geometry.Parse("M2,12 H7 L10,4 L14,20 L17,12 H22"),
        ["table"] = Geometry.Parse("M3,4 H21 V20 H3 Z M3,9 H21 M3,14 H21 M10,9 V20"),
        ["play"] = Geometry.Parse("M6,3 L20,12 L6,21 Z"),
        ["stop"] = Geometry.Parse("M5,5 H19 V19 H5 Z"),
        ["pause"] = Geometry.Parse("M7,5 V19 M16,5 V19"),
        ["trace"] = Geometry.Parse("M3,7 H21 L17,3 M21,17 H3 L7,21"),
        ["code"] = Geometry.Parse("M7,6 L2,12 L7,18 M17,6 L22,12 L17,18 M14,3 L10,21"),
        ["save"] = Geometry.Parse("M4,3 H17 L21,7 V21 H4 Z M8,3 V9 H16 V3 M8,21 V14 H17 V21"),
        ["folder"] = Geometry.Parse("M3,6 L3,4 H10 L13,7 H21 V10 M3,5 V20 H19 L22,10 H6 L3,20"),
        ["export"] = Geometry.Parse("M12,3 V15 M7,10 L12,15 L17,10 M4,15 V20 H20 V15"),
        ["copy"] = Geometry.Parse("M9,8 H21 V21 H9 Z M15,5 V3 H3 V16 H6"),
        ["settings"] = Geometry.Parse("M3,6 H9 M13,6 H21 M3,12 H14 M18,12 H21 M3,18 H6 M10,18 H21 M9,4 V8 H13 V4 Z M14,10 V14 H18 V10 Z M6,16 V20 H10 V16 Z"),
        ["plus"] = Geometry.Parse("M5,12 H19 M12,5 V19"),
        ["minus"] = Geometry.Parse("M5,12 H19"),
        ["remove"] = Geometry.Parse("M3,6 H21 M9,6 V3 H15 V6 M6,6 L7,21 H17 L18,6 M10,10 V17 M14,10 V17"),
        ["close"] = Geometry.Parse("M5,5 L19,19 M19,5 L5,19"),
        ["search"] = Geometry.Parse("M17,10 A7,7 0 1 0 3,10 A7,7 0 1 0 17,10 M15,15 L21,21"),
        ["arrow"] = Geometry.Parse("M9,5 L16,12 L9,19"),
        ["reset"] = Geometry.Parse("M4,10 A8,8 0 1 1 5,16 M4,4 V10 H10"),
        ["clock"] = Geometry.Parse("M21,12 A9,9 0 1 0 3,12 A9,9 0 1 0 21,12 M12,6 V12 L16,14"),
        ["chip"] = Geometry.Parse("M6,6 H18 V18 H6 Z M10,10 H14 V14 H10 Z M9,3 V6 M15,3 V6 M9,18 V21 M15,18 V21 M3,9 H6 M3,15 H6 M18,9 H21 M18,15 H21")
    };

    public Symbol()
    {
        Width = Height = 16;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        IsHitTestVisible = false;
    }

    public string Kind { get; set; } = "network";

    public override void Render(DrawingContext context)
    {
        if (!Shapes.TryGetValue(Kind, out var shape)) return;
        var pen = new Pen(Foreground, 1.85, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using var scale = context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24));
        context.DrawGeometry(null, pen, shape);
    }
}
