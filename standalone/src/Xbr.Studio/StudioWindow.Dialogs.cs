using System.IO.Ports;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Xbr.Communication;
using Xbr.Serial;

namespace Xbr.Studio;

public sealed partial class StudioWindow
{
    private Func<Task>? submit;

    private void ShowDialogPanel(Control panel, string title, string action, Func<Task> onSubmit)
    {
        OptionsPanel.IsVisible = panel == OptionsPanel;
        WarningPanel.IsVisible = panel == WarningPanel;
        PointPanel.IsVisible = panel == PointPanel;
        DialogTitle.Text = title;
        ApplyDialog.Content = action;
        ApplyDialog.Classes.Set("danger", panel == WarningPanel);
        ApplyDialog.Classes.Set("primary", panel != WarningPanel);
        DialogError.IsVisible = false;
        submit = onSubmit;
        Overlay.IsVisible = true;
        Shell.IsEnabled = false;
        CancelDialog.Focus();
    }

    private void ShowWarning(string title, string warning, string details, string button, Func<Task> action)
    {
        WarningTitle.Text = warning;
        WarningInfo.Text = details;
        ShowDialogPanel(WarningPanel, title, button, action);
    }

    private void HideDialog()
    {
        submit = null;
        Overlay.IsVisible = false;
        Shell.IsEnabled = true;
    }

    private async Task SubmitDialogAsync()
    {
        if (submit is not { } apply) return;
        try { await apply(); }
        catch (Exception ex)
        {
            if (!Overlay.IsVisible) { SetStatus(ex.Message, true); return; }
            DialogError.Text = ex.Message;
            DialogError.IsVisible = true;
        }
    }

    private void EditSettings()
    {
        if (Busy || session != null) return;
        Transport.ItemsSource = driver.SupportsStream ? new[] { "TCP 透明网关", "本机串口" } :
            new[] { driver.Transport == DriverTransport.Udp ? "UDP" : "TCP" };
        Transport.SelectedIndex = serial == null ? 0 : 1;
        SerialEditor.IsVisible = serial != null;
        TimeoutBox.Text = S(options.TimeoutMs);
        var link = serial ?? new SerialLink("COM3");
        SerialName.Text = serial != null ? Host.Text : link.PortName;
        Baud.Text = serial != null ? Port.Text : S(link.BaudRate);
        Bits.SelectedItem = link.DataBits;
        ParityBox.SelectedItem = link.Parity;
        StopBitsBox.SelectedItem = link.StopBits;
        NodeEditor.IsVisible = driver.Addressing is DriverAddressing.RackSlot or DriverAddressing.Nodes;
        NodeCaption.Text = driver.Addressing == DriverAddressing.RackSlot ? "机架" : "源节点";
        NodeValue.Text = S(driver.Addressing == DriverAddressing.RackSlot ? options.Rack : options.SourceNode);
        ModbusEditor.IsVisible = driver.Family == "Modbus";
        OneBasedBox.IsChecked = options.OneBased;
        MultipleBox.IsChecked = options.MultipleWrite;
        SettingHint.Text = driver.Family switch
        {
            "Modbus" => "地址可写成 HR:100、IR:100、C:20 或 DI:20。字符串与 Hex 按 16 位字计数。",
            "Modbus PLC" => "示例仅开放 0 到 255 的字别名。网关参数和寄存器映射请与设备资料核实。",
            "Siemens" when driver.Id == "s7" => "字地址按字节偏移，如 M100、DB1.DBW0。位地址示例为 M10.0。",
            _ => $"字地址示例    {driver.Examples[0]}" + (driver.BitExample == null ? "   ·   此配置只支持字访问" : $"    位地址示例    {driver.BitExample}")
        };
        ShowDialogPanel(OptionsPanel, "连接参数", "应用", () =>
        {
            var cfg = options with
            {
                TimeoutMs = N(TimeoutBox.Text, 100, 120000, "超时"),
                OneBased = OneBasedBox.IsChecked == true, MultipleWrite = MultipleBox.IsChecked == true
            };
            if (serial == null)
            {
                if (!string.IsNullOrWhiteSpace(Host.Text)) cfg = cfg with { Host = Host.Text.Trim() };
                if (int.TryParse(Port.Text, out int tcpPort) && tcpPort is > 0 and <= 65535) cfg = cfg with { Port = tcpPort };
            }
            if (driver.Addressing == DriverAddressing.RackSlot) cfg = cfg with { Rack = (byte)N(NodeValue.Text, 0, 7, "机架") };
            if (driver.Addressing == DriverAddressing.Nodes) cfg = cfg with { SourceNode = (byte)N(NodeValue.Text, 0, 254, "源节点") };
            var next = Transport.SelectedIndex == 1 ?
                new SerialLink(SerialName.Text?.Trim() ?? "", N(Baud.Text, 50, 4000000, "波特率"),
                    (int)Bits.SelectedItem!, (Parity)ParityBox.SelectedItem!, (StopBits)StopBitsBox.SelectedItem!, link.Handshake) : null;
            new ConnectionPlan(driver.Id, cfg, next).Validate();
            (var station, var order) = (Station.Text, OrderBox.SelectedItem);
            options = cfg;
            serial = next;
            ShowEndpoint(cfg, next);
            Station.Text = station;
            OrderBox.SelectedItem = order;
            HideDialog();
            dirty = true;
            if (view == 2) RenderCode();
            SetStatus("已更新参数，尚未连接。");
            return Task.CompletedTask;
        });
    }

    internal string WorkspaceJson()
    {
        // Never persist the temporary listener or replace the user's target with a demo port.
        var plan = session?.IsLocal == true ? GetSavedTarget() : session?.Plan ?? ReadPlan();
        return new WorkspaceFile(1, driver.Id, plan.Settings, plan.Serial, interval, points.ToArray()).ToJson();
    }

    private ConnectionPlan GetSavedTarget()
    {
        var settings = options with { Order = (WordOrder)(savedInputs.order ?? options.Order) };
        if (driver.Addressing == DriverAddressing.RackSlot)
            settings = settings with { Slot = (byte)N(savedInputs.station, 0, 31, "插槽") };
        if (driver.Addressing is DriverAddressing.Nodes or DriverAddressing.Station)
            settings = settings with { Station = (byte)N(savedInputs.station, 0, 255, "站号") };
        var host = savedInputs.host?.Trim() ?? "";
        var link = serial;
        if (link == null) settings = settings with { Host = host, Port = N(savedInputs.port, 1, 65535, "端口") };
        else link = link with { PortName = host, BaudRate = N(savedInputs.port, 50, 4000000, "波特率") };
        var p = new ConnectionPlan(driver.Id, settings, link);
        p.Validate();
        return p;
    }

    internal void LoadWorkspace(string json)
    {
        var config = WorkspaceFile.FromJson(json);
        if (session != null || Busy) throw new InvalidOperationException("请先断开连接。");
        SetDriver(XbrDrivers.Get(config.DriverId));
        options = config.Settings;
        serial = config.Serial;
        ConfigurePeriod(config.Period);
        ShowEndpoint(options, serial);
        points.Clear();
        points.AddRange(config.Points);
        RebuildRows();
        PopulateEditor(points[0]);
        dirty = false;
        SetStatus($"已打开 {points.Count} 个点位。请核对参数后手动连接。");
    }

    private static string Cell(string? text)
    {
        var value = text ?? "";
        var clean = value.TrimStart();
        if (clean.Length > 0 && clean[0] is '=' or '+' or '-' or '@' &&
            !double.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    internal string ExportSnapshot()
    {
        var csv = new StringBuilder("点位名称,地址,类型,数量,当前值,状态,更新时间\r\n");
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var current = rows[i].Reading;
            var fields = new[] { p.Name, p.Address, p.Type.ToString(), S(p.Count), current?.Value,
                current == null ? "待采集" : current.Error ?? "正常", current?.Timestamp.ToLocalTime().ToString("O") };
            csv.Append(string.Join(",", fields.Select(Cell))).Append("\r\n");
        }
        return csv.ToString();
    }

    private async Task FileActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private static readonly FilePickerFileType JsonType = new("XBR 配置") { Patterns = ["*.json"] };
    private static readonly FilePickerFileType CsvType = new("CSV 表格") { Patterns = ["*.csv"] };

    private async Task SaveAsync(bool csv)
    {
        string data = csv ? ExportSnapshot() : WorkspaceJson();
        using var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = csv ? "导出点表快照" : "保存连接与点表", DefaultExtension = csv ? "csv" : "json",
            SuggestedFileName = csv ? $"XBR-{driver.Id}-{DateTime.Now:yyyyMMdd-HHmmss}.csv" : $"{driver.Id}.xbr.json",
            FileTypeChoices = [csv ? CsvType : JsonType]
        });
        if (file == null) return;
        await using (var stream = await file.OpenWriteAsync())
        {
            if (stream.CanSeek) stream.SetLength(0);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(csv));
            await writer.WriteAsync(data);
        }
        if (!csv) dirty = false;
        SetStatus($"已保存 {file.Name}");
    }

    private async Task OpenWorkspaceAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "打开连接与点表", AllowMultiple = false, FileTypeFilter = [JsonType] });
        if (files.Count == 0) return;
        using var file = files[0];
        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buf = new char[131073];
        int size = await reader.ReadBlockAsync(buf);
        LoadWorkspace(new string(buf, 0, size));
    }

    private async Task CopyAsync(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return;
        try
        {
            if (Clipboard == null) throw new InvalidOperationException("无法访问剪贴板。");
            await Clipboard.SetTextAsync(data);
            SetStatus("已复制到剪贴板。");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }
}
