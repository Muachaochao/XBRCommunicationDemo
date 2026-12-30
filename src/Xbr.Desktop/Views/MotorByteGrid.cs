using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Xbr.Desktop.Views;

public sealed class MotorByteGrid() : ByteMatrix(172, "MotorByte", true) { }
public sealed class PacketByteGrid() : ByteMatrix(Xbr.Communication.ByteInspection.PageSize, "PacketByte", false) { }

// Reuse the cells. The live MRC image changes every 100 ms. A frozen
// packet paints one page and shifts the row labels to its absolute offset.
public abstract class ByteMatrix : Grid
{
    public static readonly StyledProperty<byte[]> BytesProperty =
        AvaloniaProperty.Register<ByteMatrix, byte[]>(nameof(Bytes), []);
    public static readonly StyledProperty<double> OffsetProperty =
        AvaloniaProperty.Register<ByteMatrix, double>(nameof(Offset), 0);
    public byte[] Bytes { get => GetValue(BytesProperty); set => SetValue(BytesProperty, value); }
    public double Offset { get => GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }
    public static readonly StyledProperty<int> StartProperty =
        AvaloniaProperty.Register<ByteMatrix, int>(nameof(Start));
    public int Start { get => GetValue(StartProperty); set => SetValue(StartProperty, value); }
    private readonly TextBlock[] labels;
    private readonly TextBlock[] rows;
    private readonly bool live;
    private static readonly string[] hex = Enumerable.Range(0, 256).Select(i => i.ToString("X2")).ToArray();
    private static readonly FontFamily fixedFont = new("Consolas,monospace");
    private static readonly Cursor pointer = new(StandardCursorType.Hand);
    private byte[] previous = [];
    private int selected = -1;
    private bool ready;

    protected ByteMatrix(int count, string prefix, bool changes)
    {
        labels = new TextBlock[count];
        rows = new TextBlock[(count + 15) / 16];
        live = changes;
        Focusable = true;
        ColumnDefinitions = new ColumnDefinitions((live ? "38," : "70,") + string.Join(",", Enumerable.Repeat("*", 16)));
        RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat(live ? "20" : "22", rows.Length + 1)));
        TextBlock Label(int row, int col, string value, bool heading)
        {
            var text = new TextBlock
            {
                Text = value,
                FontSize = 13,
                FontFamily = fixedFont,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                LineHeight = live ? 20 : 22,
                Padding = default
            };
            text.Classes.Add(heading ? "byteHeader" : "byteCell");
            SetRow(text, row); SetColumn(text, col); Children.Add(text);
            return text;
        }
        Label(0, 0, live ? "+" : "DEC + HEX", true);
        for (int i = 0; i < 16; i++) Label(0, i + 1, hex[i], true);
        for (int row = 0; row < rows.Length; row++) rows[row] = Label(row + 1, 0, (row * 16).ToString("D3"), true);
        for (int i = 0; i < labels.Length; i++)
        {
            int address = i;
            var label = labels[i] = Label(1 + i / 16, 1 + i % 16, "··", false);
            label.Name = prefix + i;
            label.Cursor = pointer;
            label.PointerPressed += (_, e) =>
            {
                if (address >= Bytes.Length || !e.GetCurrentPoint(label).Properties.IsLeftButtonPressed) return;
                Focus(); SetCurrentValue(OffsetProperty, (double)address); e.Handled = true;
            };
        }
        ready = true; Update();
    }
    internal void SetRowHeight(int height)
    {
        if (live || RowDefinitions[0].Height.Value == height) return;
        foreach (var row in RowDefinitions) row.Height = new GridLength(height);
        foreach (var label in Children.OfType<TextBlock>()) label.LineHeight = height;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int delta = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -16, Key.Down => 16, _ => 0 };
        if (Bytes.Length == 0 || (delta == 0 && e.Key is not (Key.Home or Key.End))) return;
        SetCurrentValue(OffsetProperty, Math.Clamp(e.Key == Key.Home ? 0 : e.Key == Key.End ? Bytes.Length - 1 : Offset + delta, 0, Math.Min(Bytes.Length, labels.Length) - 1));
        e.Handled = true;
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (ready && change.Property == StartProperty)
            for (int row = 0; row < rows.Length; row++) rows[row].Text = (Start + 16 * row).ToString("D3");
        if (ready && (change.Property == BytesProperty || change.Property == OffsetProperty)) Update();
    }
    private void Update()
    {
        var next = Bytes;
        int position = next.Length == 0 ? -1 : Math.Clamp((int)Offset, 0, Math.Min(labels.Length, next.Length) - 1);
        if (selected != position)
        {
            if (selected >= 0) labels[selected].Classes.Remove("chosen");
            if (position >= 0) labels[position].Classes.Add("chosen");
            selected = position;
        }
        if (ReferenceEquals(previous, next)) return;
        for (int i = 0; i < labels.Length; i++)
        {
            bool valid = i < next.Length;
            bool changed = valid && i < previous.Length && next[i] != previous[i];
            if (valid && (i >= previous.Length || changed)) labels[i].Text = hex[next[i]];
            if (!valid && i < previous.Length) labels[i].Text = "··";
            labels[i].Classes.Set("changed", live && changed);
        }
        previous = next;
    }
}
