using CommunityToolkit.Mvvm.ComponentModel;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public const int CipBrowserTab = 19;
    public bool IsCipBrowser => Driver?.IsCipBrowser == true;
    public bool HasCipBrowser => Driver?.HasCipBrowser == true && !Page.IsServer;
    public double CipGridHeight => Math.Clamp(PlotViewport - (CompactConnection ? 328 : 392), 126, 660);
    internal bool CanBrowseCip => IsConnected && !IsBusy && !closing && !IsPolling && !IsSearching;
    public CipBrowser? CipTags { get; private set; }
    [ObservableProperty] private string cipRoute = "";

    internal void ApplyCip(CipSymbol field)
    {
        if (field.ValueType == null || !Types.Contains(field.ValueType))
            throw new ArgumentException("当前读写页不支持该类型。");
        SeparateWriteAddress = false;
        Address = BatchAddress = field.Path;
        RememberAddress(Address);
        Length = "1";
        DataType = field.ValueType;
        SelectedTab = 0;
        Log("已填入 CIP 地址 · " + field.Path);
    }

    internal void AddBrowserPoint(string name, string address, string code)
    {
        if (!CanEditTable) throw new InvalidOperationException("请先停止采集，再修改数据表。");
        var row = Tags.FirstOrDefault(r => r.Address == address && r.DataTypeCode == code);
        if (row == null)
        {
            if (Tags.Count >= 200) throw new InvalidOperationException("数据表最多 200 项。");
            row = new() { Name = name, Address = address, DataTypeCode = code };
            TrackRow(row);
            Tags.Add(row);
        }
        SelectedTag = row;
        TableStatus = $"{Tags.Count} 个点位";
        SelectedTab = 2;
        Log($"数据表已定位到 {row.Name} · {address}");
    }
}
