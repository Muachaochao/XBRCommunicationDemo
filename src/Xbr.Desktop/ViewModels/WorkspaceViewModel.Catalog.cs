using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel
{
    // The global catalog describes the upstream list. Selection, favorites and
    // expansion belong to one workspace, including when a second window is open.
    private readonly Dictionary<string, DeviceNode> catalogRows = DeviceCatalog.Pages.Values
        .ToDictionary(page => page.Key, page => new DeviceNode(page.Key, page.Label, page.IconKey, page.Group));
    private readonly HashSet<string> expandedGroups = [];
    private readonly HashSet<string> favorites = [];

    [ObservableProperty] private bool onlyFavorites;
    public bool FlatResults => !string.IsNullOrWhiteSpace(Query) || OnlyFavorites;
    public string EmptyPrompt => OnlyFavorites && FavoriteCount == 0 ? "在设备上右键加入常用" : "没有匹配的设备";
    public string FavoriteHint => $"只显示常用设备（{FavoriteCount}）";
    public int FavoriteCount => catalogRows.Values.Count(node => node.IsFavorite);
    public bool IsFavorite(string key) => favorites.Contains(key);
    public bool HasDeviceSelection => Selection is { IsGroup: false };
    public bool CanDemoSelection => Selection is { IsGroup: false, IsNative: true } page &&
        (page.Key != "FormCncFanuc" || FanucCncService.Available);
    public bool CanOpenOriginal => HasClassic && Selection is { IsGroup: false, IsNative: true, HasClassicPage: true };
    public string FavoriteAction => Selection?.IsFavorite == true ? "从常用移除" : "加入常用";
    public string OpenAction => Selection is { IsGroup: true } group ? group.IsExpanded ? "折叠分组" : "展开分组" :
        Selection?.IsClassic == true ? "打开经典窗口" : "打开设备";
    public bool CanManageSelected => SelectedServerKey != null;
    public string? SelectedServerKey => Selection is { IsGroup: false } page ? ServerKeyFor(page) : null;
    public static string? ServerKeyFor(DeviceNode page)
    {
        if (!page.IsNative || page.IsGroup) return null;
        if (page.IsServer) return page.Key;
        int index = PlcDrivers.Find(page.Key);
        string? key = index >= 0 ? PlcDrivers.All[index].ServerForm : null;
        // Only direct wire matches. Mapped Modbus, serial and UDP demos can
        // still use the per-device simulator with the appropriate transport.
        key ??= page.Key switch
        {
            "FormModbus" => "FormModbusServer",
            "FormSiemensS1500" or "FormSiemensS300" or "FormSiemensS400" or
                "FormSiemensS200" or "FormSiemensS200Smart" => "FormS7Server",
            "FormMqttClient" or "FormMqttSyncClient" => "FormMqttServer",
            "FormWebsocketClient" or "FormWebsocketQANet" => "FormWebsocketServer",
            "FormABBWebApi" => "FormAbbServer",
            "FormCncFanuc" => "FormFanucCncServer",
            "FormIEC104" => "FormIEC104Server",
            "FormTcpDebug" => "FormTcpServer",
            _ => null
        };
        return key != null && DeviceCatalog.Pages.TryGetValue(key, out var server) && server.IsServer && server.IsNative ? key : null;
    }

    partial void OnSelectionChanged(DeviceNode? value)
    {
        OnPropertyChanged(nameof(HasDeviceSelection));
        OnPropertyChanged(nameof(CanDemoSelection));
        OnPropertyChanged(nameof(CanOpenOriginal));
        OnPropertyChanged(nameof(CanManageSelected));
        OnPropertyChanged(nameof(FavoriteAction));
        OnPropertyChanged(nameof(OpenAction));
    }

    partial void OnOnlyFavoritesChanged(bool value) => Filter();
    [RelayCommand]
    private void ToggleFavorite()
    {
        if (Selection is not { IsGroup: false } page || !catalogRows.TryGetValue(page.Key, out var row)) return;
        if (!favorites.Remove(page.Key)) favorites.Add(page.Key);
        row.IsFavorite = favorites.Contains(row.Key);
        OnPropertyChanged(nameof(FavoriteAction));
        OnPropertyChanged(nameof(FavoriteCount));
        OnPropertyChanged(nameof(FavoriteHint));
        OnPropertyChanged(nameof(EmptyPrompt));
        Notify(row.IsFavorite ? $"已加入常用 · {row.Label}" : $"已从常用移除 · {row.Label}");
        if (OnlyFavorites) Filter();
        Persist();
    }
}
