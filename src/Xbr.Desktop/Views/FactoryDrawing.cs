using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Xbr.Desktop.Views;

// Native vector artwork scales with the desktop, including fractional DPI.
public sealed class FactoryDrawing : Control
{
    public FactoryDrawing() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    private readonly Dictionary<string, IBrush> colors = [];
    private readonly Dictionary<string, Geometry> paths = [];
    private IBrush Ink(string color)
    {
        if (!colors.TryGetValue(color, out var brush)) colors[color] = brush = SolidColorBrush.Parse(color);
        return brush;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        using var scale = context.PushTransform(Matrix.CreateScale(Bounds.Width / 510, Bounds.Height / 194));
        void Path(string color, string data, string? stroke = null, double width = 1)
        {
            if (!paths.TryGetValue(data, out var geometry)) paths[data] = geometry = Geometry.Parse(data);
            context.DrawGeometry(color == "" ? null : Ink(color), stroke == null ? null : new Pen(Ink(stroke), width), geometry);
        }
        void Line(string color, double width, double x, double y, double x2, double y2) =>
            context.DrawLine(new Pen(Ink(color), width, lineCap: PenLineCap.Round), new Point(x, y), new Point(x2, y2));
        void Dot(string color, double x, double y, double r, double? h = null) =>
            context.DrawEllipse(Ink(color), null, new Point(x, y), r, h ?? r);
        void Ring(double x, double y, double r, string color, string rim)
        {
            Dot(rim, x + 3, y + 2, r);
            Dot(color, x, y, r);
            Dot("#FFE3C1", x - .4, y, r * .75);
            Dot("#DB611B", x, y + .7, r * .68);
            Dot("#F88D38", x, y, r * .5);
            Dot("#B8511B", x, y, r * .2);
        }

        var grid = dark ? "#2A4462" : "#CCDEF7";
        var guide = dark ? "#37597C" : "#ACC8EB";
        for (var x = 10; x < 510; x += 16)
            for (var y = 6; y < 192; y += 16) Dot(grid, x, y, 1);
        foreach (var x in new[] { 54, 128, 202, 276, 350, 424 })
            Line(grid, .8, x - 46, 194, x + 165, 92);
        for (var i = 0; i < 6; i++) Line(grid, .8, 30 + i * 66, 86, 245 + i * 66, 194);
        Path("", "M0,105 H37 L70,73 H117 M203,28 H276 L294,46 H332 M401,69 H436 L464,41 H510 M379,105 H466 L482,89 H510 M188,165 H242 L262,185 H307", guide, 1.3);
        foreach (var point in new[] { (37, 105), (276, 28), (436, 69), (466, 105), (307, 185) })
        {
            Dot(guide, point.Item1, point.Item2, 4);
            Dot(dark ? "#17263A" : "#F4FAFF", point.Item1, point.Item2, 2);
        }

        // The controller and DIN rail. Project each module onto the same pair of axes.
        Path("#224C77BA", "M51,144 L204,109 L257,140 L96,175 Z");
        Path("#91ABCC", "M43,108 L241,66 L256,74 L256,99 L58,141 L43,134 Z");
        Path("#C3D9F0", "M43,108 L241,66 L256,74 L58,116 Z");
        Path("#7C97BD", "M58,116 L256,74 L256,78 L58,120 Z");
        int left = 244;
        foreach (var size in new[] { 30, 30, 30, 51 })
        {
            left -= size + 2;
            var cpu = size == 51;
            using var transform = context.PushTransform(new Matrix(1, -.22, 0, 1, left, 79 - (left - 93) * .22));
            var steel = cpu ? "#164397" : "#3271C8";
            Path(cpu ? "#193366" : "#234B89", "M0,0 -34,-25 V62 L0,87 Z");
            for (var tick = 0; tick < 5; tick++)
                Line("#4B72AB", 1.2, -28 + tick * 5, -8 + tick * 3.65, -28 + tick * 5, 49 + tick * 3.65);
            Path(cpu ? "#79ABF3" : "#99BDF0", $"M0,0 -34,-25 H{size - 34} L{size},0 Z");
            for (var j = 0; j < (cpu ? 8 : 4); j++)
                Line("#4B86CC", 2, j * 5 - 18, -20, j * 5 + 1, -5);
            Path(steel, $"M0,0 H{size} V87 H0 Z");
            Path(cpu ? "#2765C4" : "#5089D7", $"M1,1 H{size - 1} V14 H1 Z");
            Line("#D8EAFF", 2.7, 5, 7, size - 8, 7);
            Line("#224B85", 1.4, 1, 65, size - 1, 65);
            if (cpu)
            {
                Path("#144182", "M4,21 H46 V55 H4 Z");
                Path("#60A5FE", "M8,25 H42 V51 H8 Z");
                Path("", "M11,39 H16 L20,30 L24,46 L29,35 L32,39 H39", "#DBFBFB", 2);
                for (var j = 0; j < 3; j++) Dot(j == 2 ? "#F9C966" : "#57E6B5", 8 + j * 7, 60, 1.8);
                foreach (var x in new[] { 8, 29 })
                {
                    context.DrawRectangle(Ink("#ABC7EB"), null, new Rect(x, 68, 14, 13), 1, 1);
                    context.DrawRectangle(Ink("#0E2D58"), null, new Rect(x + 2, 71, 10, 7));
                    for (var k = 0; k < 4; k++) Line("#FFCD66", .8, x + 4 + k * 2, 76, x + 4 + k * 2, 78);
                }
            }
            else
            {
                for (var j = 0; j < 7; j++)
                {
                    Line("#9AC7FF", 2.2, 5, 21 + j * 5.5, 12, 21 + j * 5.5);
                    Dot((left + j) % 4 == 0 ? "#FFCE64" : "#6FFFCB", 22, 21 + j * 5.5, 1.7);
                }
                Path("#C6DFFD", "M4,62 H26 V81 H4 Z");
                for (var j = 0; j < 3; j++) Line("#4078B8", 2.5, 9 + j * 6, 67, 9 + j * 6, 76);
            }
            Line("#A9CEFC", 1, .7, 0, .7, 87);
        }
        // Blue signal path to the robot base.
        Path("", "M129,144 V159 Q130,183 163,176 L253,155 Q262,153 276,161 L301,171 Q318,177 333,169 L360,153", "#2265D7", 4);
        Path("", "M130,144 V158 Q132,180 163,174 L252,153", "#70B7FF", 1.6);
        Dot("#1067EE", 273, 159, 6);
        Dot("#D2FCFF", 273, 159, 3);

        // Articulated arm, with concentric motor housings and a two-finger gripper.
        Dot("#284B6FAB", 383, 153, 72, 17);
        Path("#203F70", "M336,135 H420 V149 Q416,162 377,162 Q341,161 336,150 Z");
        Dot("#547DAA", 378, 136, 42, 12);
        Dot("#142E56", 378, 136, 32, 9);
        Path("#CE5616", "M350,139 L358,114 H397 L405,139 Q390,149 366,145 Z");
        Path("#FA862D", "M350,139 L358,114 H377 L375,145 Q358,144 350,139");
        Dot("#FFB16B", 377, 115, 19, 7);
        Path("", "M383,113 C412,107 432,49 394,38 C357,26 329,33 299,57", "#244A73", 5);
        Path("#D7601B", "M367,104 L391,40 L418,46 L398,119 Z");
        Path("#FF973D", "M354,108 L384,36 L406,49 L388,121 Z");
        Path("#FFBF76", "M355,108 L384,36 L388,45 L365,106 Z");
        Path("#EB7226", "M371,91 L388,56 L399,60 L386,99 Z");
        Ring(370, 113, 22, "#FFA653", "#B94F18");
        Path("#C45418", "M300,49 L389,19 L403,55 L307,72 Z");
        Path("#FF8A30", "M298,45 L383,19 L394,47 L304,67 Z");
        Path("#FFB768", "M298,45 L383,19 L399,19 L311,48 Z");
        Path("#E56A1D", "M325,44 L373,30 L376,41 L328,54 Z");
        Ring(392, 36, 19, "#FFA349", "#B44F17");
        Ring(304, 56, 13, "#FFAB59", "#BD531C");
        Path("#F98B2E", "M292,55 L310,61 L293,86 L276,78 Z");
        Path("#CA5719", "M286,81 L304,63 L310,61 L293,86 Z");
        Path("#294972", "M275,74 L296,84 L289,96 L268,86 Z");
        Path("", "M271,87 L259,99 L262,113 M286,94 L277,109 L268,115", "#23466B", 5);
        Dot("#BCD9FA", 282, 85, 3);
        Dot("#337EE3", 185, 23, 4);
        Dot("#60A8F8", 443, 130, 3);
    }
}
