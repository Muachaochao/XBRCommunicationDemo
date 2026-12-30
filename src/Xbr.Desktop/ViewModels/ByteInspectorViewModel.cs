using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

// The source is frozen. Further log entries and edits to a text representation
// of the batch result must not change any bytes inside this view.
public sealed partial class ByteInspectorViewModel : ObservableObject
{
    private readonly ByteInspection bytes;
    private readonly Action close;
    private readonly Action<int, string>? add;
    public string Title { get; }
    public string Description { get; }
    public int PayloadAt { get; }
    public bool HasPayload => PayloadAt >= 0;
    public bool CanAdd => add != null;
    public string[] Encodings { get; } = ["ASCII", "UTF8", "UTF16", "UTF16Big", "GB2312"];
    public string[] Columns { get; } = ["byte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double"];
    public int Size => bytes.Length;
    public double Maximum => Size - 1;
    public int Position => (int)Offset;
    public int Origin => Position / ByteInspection.PageSize * ByteInspection.PageSize;
    public string PageLabel => $"{Origin}–{Origin + Page.Length - 1}  /  {Size:N0} B";
    public bool HasPrevious => Origin > 0;
    public bool HasNext => Origin + Page.Length < Size;
    public string SelectedLabel => $"偏移 {Position}   ·   0x{Position:X4}   ·   剩余 {Size - Position} B";
    public string OrderHint => Order switch
    {
        0 => "大端 · 01 02 03 04",
        1 => "字内交换 · 02 01 04 03",
        2 => "交换字序 · 03 04 01 02",
        _ => "小端 · 04 03 02 01"
    };
    public bool HasStatus => Status.Length > 0;
    [ObservableProperty] private byte[] page = [];
    [ObservableProperty] private int order;
    [ObservableProperty] private string encoding = "ASCII";
    [ObservableProperty] private string search = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStatus))] private string status = "";
    [ObservableProperty] private string column = "ushort";
    [ObservableProperty] private ByteReadout sample = null!;
    private double offset;
    public double Offset
    {
        get => offset;
        set
        {
            var prior = Origin;
            if (SetProperty(ref offset, double.IsFinite(value) ? Math.Clamp(Math.Truncate(value), 0, Maximum) : 0))
            {
                Status = "";
                Reload(prior);
            }
        }
    }
    public double LocalOffset
    {
        get => Position - Origin;
        set => Offset = Origin + value;
    }

    public ByteInspectorViewModel(ByteInspection bytes, string title, string description, int payloadAt, Action close, Action<int, string>? add = null)
    {
        this.bytes = bytes; Title = title; Description = description; this.close = close; this.add = add;
        PayloadAt = payloadAt >= 0 && payloadAt < Size ? payloadAt : -1;
        Reload(-1);
    }
    private void Reload(int prior)
    {
        if (prior != Origin)
        {
            Page = bytes.Page(Origin);
            OnPropertyChanged(nameof(Origin));
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(HasPrevious));
            OnPropertyChanged(nameof(HasNext));
        }
        OnPropertyChanged(nameof(LocalOffset));
        OnPropertyChanged(nameof(Position));
        OnPropertyChanged(nameof(SelectedLabel));
        Reinterpret();
    }
    private void Reinterpret() => Sample = bytes.At(Position, Math.Clamp(Order, 0, 3), Encodings.Contains(Encoding) ? Encoding : "ASCII");
    partial void OnOrderChanged(int value) { Reinterpret(); OnPropertyChanged(nameof(OrderHint)); }
    partial void OnEncodingChanged(string value) => Reinterpret();
    partial void OnSearchChanged(string value) => Status = "";
    [RelayCommand] private void Previous() { if (HasPrevious) Offset = Origin - ByteInspection.PageSize; }
    [RelayCommand] private void Next() { if (HasNext) Offset = Origin + ByteInspection.PageSize; }
    [RelayCommand] private void DataStart() { if (HasPayload) Offset = PayloadAt; }
    [RelayCommand]
    private void Find()
    {
        try
        {
            var index = bytes.Find(Search, Position + 1);
            if (index < 0) { Status = "未找到字节序列"; return; }
            bool wrapped = index <= Position;
            Offset = index;
            Status = (wrapped ? "已从开头找到 · " : "找到 · ") + "偏移 " + index;
        }
        catch (FormatException ex) { Status = ex.Message; }
    }
    [RelayCommand] private void Back() => close();
    [RelayCommand]
    private void AddRow()
    {
        if (add == null) return;
        int width = Column switch { "byte" => 1, "short" or "ushort" => 2, "int" or "uint" or "float" => 4, _ => 8 };
        if (!Columns.Contains(Column) || Position + width > Size)
        { Status = "剩余字节不足，无法按所选类型创建解析行。"; return; }
        add(Position, Column);
    }
}

public partial class MainViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TableOverlay), nameof(CanEditTable))]
    private ByteInspectorViewModel? inspection;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInspectBatch))]
    private string lastBatchSource = "";
    public bool CanInspectTrace => SelectedTrace is { Binary: true, Length: > 0 };
    public bool CanInspectServer => SelectedFrame is { Length: > 0 };
    public bool CanInspectBatch => LastBatchSource.Length > 0 && Monitor.BatchByteCount > 0;
    [RelayCommand]
    private void InspectClientFrame()
    {
        if (SelectedTrace is not { Binary: true } frame) return;
        InspectWire(frame.Content, frame.IsTx, IsModbus, $"客户端 · {frame.Direction}  #{frame.No}", frame.Truncated, frame.Length);
    }
    [RelayCommand]
    private void InspectServerFrame()
    {
        if (SelectedFrame is not { Length: > 0 } frame) return;
        InspectWire(frame.Hex, frame.IsReceive, IsModbus && !ServerRtuOverTcp, $"服务端 · {frame.Direction}  #{frame.Sequence}", frame.Truncated, frame.Length);
    }
    private void InspectWire(string hex, bool request, bool hasMbap, string title, bool clipped, int size)
    {
        if (TableOverlay || string.IsNullOrWhiteSpace(hex)) return;
        try
        {
            var data = new ByteInspection(Convert.FromHexString(hex.Replace(" ", "")));
            string info = hasMbap && !clipped ? ModbusFrameInfo.Describe(hex, request) : "";
            int payload = info.Length > 0 ? ModbusFrameInfo.DataOffset(hex, request) : -1;
            Inspection = new(data, title, clipped ? $"已截断 · 原帧 {size} B，仅查看前 {data.Length} B" :
                info.Length > 0 ? info : DeviceTitle + " · 固定快照，后续接收不影响当前视图", payload, () => Inspection = null);
        }
        catch (FormatException) { LastAction = "当前报文没有可解析的十六进制数据。"; }
    }
    [RelayCommand]
    private void InspectBatch()
    {
        if (TableOverlay || !CanInspectBatch) return;
        Inspection = new(Monitor.CaptureBatch(), "批量读取 · " + LastBatchSource,
            "上次成功读取的原始字节，不含显示反转或文本编辑。加入子表后按设备字节序解析。", -1, () => Inspection = null, AddColumn);
    }
    private void AddColumn(int index, string type)
    {
        if (Inspection == null) return;
        var names = BatchParseRows.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name = $"value{index}";
        for (int i = 2; names.Contains(name); i++) name = $"value{index}_{i}";
        var row = new BatchParseRow { Name = name, ByteIndex = index.ToString(), Type = type };
        BatchParseRows.Add(row);
        SelectedBatchParseRow = row;
        BatchParseEnabled = true;
        Inspection = null;
        LastAction = $"已加入解析子表 · {name} · {type} · 偏移 {index}。重新解析缓存时使用设备字节序。";
    }
}
