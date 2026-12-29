using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Xbr.Desktop.Views;

/// Reuse the 172 byte cells for the lifetime of the view. Only changed cells
/// get new text at the 100 ms display cadence. No per-packet item collections.
public sealed class MotorByteGrid : Grid
{
    public static readonly StyledProperty<byte[]> BytesProperty =
        AvaloniaProperty.Register<MotorByteGrid, byte[]>(nameof(Bytes), []);
    public static readonly StyledProperty<double> OffsetProperty =
        AvaloniaProperty.Register<MotorByteGrid, double>(nameof(Offset), 48);
    public byte[] Bytes { get => GetValue(BytesProperty); set => SetValue(BytesProperty, value); }
    public double Offset { get => GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }
    private readonly TextBlock[] labels = new TextBlock[172];
    private static readonly string[] hex = Enumerable.Range(0, 256).Select(i => i.ToString("X2")).ToArray();
    private static readonly FontFamily fixedFont = new("Consolas,monospace");
    private static readonly Cursor pointer = new(StandardCursorType.Hand);
    private byte[] previous = [];
    private int selected = -1;
    private bool ready;

    public MotorByteGrid()
    {
        Focusable = true;
        ColumnDefinitions = new ColumnDefinitions("38," + string.Join(",", Enumerable.Repeat("*", 16)));
        RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("20", 12)));
        TextBlock Label(int row, int col, string value, bool heading)
        {
            var text = new TextBlock
            {
                Text = value,
                FontSize = 13,
                FontFamily = fixedFont,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                LineHeight = 20,
                Padding = default
            };
            text.Classes.Add(heading ? "byteHeader" : "byteCell");
            SetRow(text, row); SetColumn(text, col); Children.Add(text);
            return text;
        }
        Label(0, 0, "+", true);
        for (int i = 0; i < 16; i++) Label(0, i + 1, hex[i], true);
        for (int row = 0; row < 11; row++) Label(row + 1, 0, (row * 16).ToString("D3"), true);
        for (int i = 0; i < labels.Length; i++)
        {
            int address = i;
            var label = labels[i] = Label(1 + i / 16, 1 + i % 16, "··", false);
            label.Name = "MotorByte" + i;
            label.Cursor = pointer;
            label.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(label).Properties.IsLeftButtonPressed) return;
                Focus(); SetCurrentValue(OffsetProperty, (double)address); e.Handled = true;
            };
        }
        ready = true; Update();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int delta = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -16, Key.Down => 16, _ => 0 };
        if (delta == 0) return;
        SetCurrentValue(OffsetProperty, Math.Clamp(Offset + delta, 0, 171));
        e.Handled = true;
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (ready && (change.Property == BytesProperty || change.Property == OffsetProperty)) Update();
    }
    private void Update()
    {
        var next = Bytes;
        int position = Math.Clamp((int)Offset, 0, 171);
        if (selected != position)
        {
            if (selected >= 0) labels[selected].Classes.Remove("chosen");
            labels[position].Classes.Add("chosen");
            selected = position;
        }
        if (ReferenceEquals(previous, next)) return;
        for (int i = 0; i < labels.Length; i++)
        {
            bool valid = i < next.Length;
            bool changed = valid && i < previous.Length && next[i] != previous[i];
            if (valid && (i >= previous.Length || changed)) labels[i].Text = hex[next[i]];
            if (!valid && i < previous.Length) labels[i].Text = "··";
            labels[i].Classes.Set("changed", changed);
        }
        previous = next;
    }
}
