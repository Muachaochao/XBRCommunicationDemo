using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty] private string tagUid = "等待读取";
    [ObservableProperty] private string tagCapacity = "—";
    [ObservableProperty] private string tagGeometry = "—";
    [ObservableProperty] private string tagFirstBlock = "0";
    [ObservableProperty] private string tagBlockCount = "12";
    [ObservableProperty] private string tagReadHint = "先读取载码体，或直接输入起始块和数量。";
    [ObservableProperty] private string tagExample = "var info = reader.ReadRFIDInfo();";
    [ObservableProperty] private IReadOnlyList<RfidBlock> tagBlocks = [];
    [ObservableProperty] private RfidBlock? selectedBlock;

    private void ClearRfid()
    {
        TagUid = "等待读取";
        TagGeometry = TagCapacity = "—";
        TagBlocks = [];
        SelectedBlock = null;
        TagReadHint = "先读取载码体，或直接输入起始块和数量。";
        TagExample = "var info = reader.ReadRFIDInfo();";
    }

    [RelayCommand]
    private Task ReadTagInfo() => Run(() => ReadCarrier(false));

    [RelayCommand]
    private Task ReadTagBlocks() => Run(() => ReadCarrier(true));

    private async Task ReadCarrier(bool withData)
    {
        int block = 0, count = 0;
        if (withData && (!int.TryParse(TagFirstBlock, out block) || !int.TryParse(TagBlockCount, out count) || block < 0 || count is < 1 or > 64))
            throw new ArgumentException("起始块必须为非负整数，一次可读取 1 至 64 块。");
        var tag = await industrial.ReadRfidAsync(block, count);
        TagUid = tag.Uid;
        TagGeometry = $"{tag.Blocks} 块 × {tag.BlockSize} B";
        TagCapacity = $"{tag.BlockSize * tag.Blocks:N0} B";
        TagReadHint = withData ? $"第 {block} 至 {block + count - 1} 块    ·    {tag.BlockSize * count} 字节" : $"可读取块号 0 至 {tag.Blocks - 1}";
        TagBlocks = tag.Rows;
        SelectedBlock = TagBlocks.FirstOrDefault();
        TagExample = "var info = reader.ReadRFIDInfo();" + (withData ? $"\nvar data = reader.Read(\"{block * tag.BlockSize}\", {count * tag.BlockSize});" : "");
        Log($"载码体读取完成 · {TagGeometry} · {TagReadHint}");
    }

    [RelayCommand]
    private void UseTagBlock()
    {
        if (SelectedBlock == null) return;
        Address = SelectedBlock.Offset.ToString();
        DataType = "Hex";
        Length = (SelectedBlock.Hex.Count(char.IsAsciiHexDigit) / 2).ToString();
        SeparateWriteAddress = false;
        WriteValue = SelectedBlock.Hex;
        SelectedTab = 0;
        Log($"已将第 {SelectedBlock.Index} 块填入读写页，未写入设备。");
    }
}
