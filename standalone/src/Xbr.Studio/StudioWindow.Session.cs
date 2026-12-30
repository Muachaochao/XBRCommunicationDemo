using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Xbr.Communication;
using Xbr.Serial;

namespace Xbr.Studio;

public sealed partial class StudioWindow
{
    private bool closing;
    private Task? shutdown;
    private bool backgroundScan;

    private void ShowEndpoint(DeviceSettings settings, SerialLink? link)
    {
        HostCaption.Text = link != null ? "串口" : driver.SupportsStream ? "网关地址 · TCP 透传" : "主机地址";
        PortCaption.Text = link != null ? "波特率" : "端口";
        Host.Text = link?.PortName ?? settings.Host;
        Port.Text = S(link?.BaudRate ?? settings.Port);
        StationCaption.Text = driver.Addressing switch
        {
            DriverAddressing.Nodes => "目标节点", DriverAddressing.RackSlot => "插槽", _ => "站号"
        };
        Station.IsEnabled = driver.Addressing != DriverAddressing.None;
        Station.Text = !Station.IsEnabled ? "—" : S(driver.Addressing == DriverAddressing.RackSlot ? settings.Slot : settings.Station);
        OrderBox.SelectedItem = settings.Order;
    }

    private ConnectionPlan ReadPlan()
    {
        var host = Host.Text?.Trim() ?? "";
        int port = serial != null ? N(Port.Text, 50, 4000000, "波特率") : N(Port.Text, 1, 65535, "端口");
        var cfg = options with
        {
            Host = serial == null ? host : options.Host,
            Port = serial == null ? port : options.Port,
            Order = (WordOrder)(OrderBox.SelectedItem ?? options.Order)
        };
        if (driver.Addressing == DriverAddressing.RackSlot) cfg = cfg with { Slot = (byte)N(Station.Text, 0, 31, "插槽") };
        if (driver.Addressing is DriverAddressing.Station or DriverAddressing.Nodes)
            cfg = cfg with { Station = (byte)N(Station.Text, 0, 255, StationCaption.Text ?? "站号") };
        var link = serial == null ? null : serial with { PortName = host, BaudRate = port };
        var plan = new ConnectionPlan(driver.Id, cfg, link);
        plan.Validate();
        return plan;
    }

    private void UpdateState()
    {
        bool online = session?.Connected == true;
        bool local = session?.IsLocal == true;
        bool editing = session == null && !connecting && !stopping;
        UpdateBadge();
        ConnectionBar.IsVisible = !online;
        ActiveBar.IsVisible = online;
        if (online && session is { } live)
        {
            var p = live.Plan;
            var cfg = p.Settings;
            ActiveEndpoint.Text = p.Target;
            ToolTip.SetTip(ActiveEndpoint, p.Target);
            ActiveTransport.Text = p.Serial != null ? "串口" : driver.Transport switch
            {
                DriverTransport.Udp => "UDP", DriverTransport.Tcp => "TCP", _ => "TCP 透传"
            };
            (ActiveRouteLabel.Text, ActiveRoute.Text) = driver.Addressing switch
            {
                DriverAddressing.RackSlot => ("机架 / 插槽", $"{cfg.Rack} / {cfg.Slot}"),
                DriverAddressing.Nodes => ("源 / 目标节点", $"{cfg.SourceNode} / {(cfg.Station == 0 ? "自动" : S(cfg.Station))}"),
                DriverAddressing.Station => ("设备站号", S(cfg.Station)),
                _ => ("超时", $"{cfg.TimeoutMs} ms")
            };
            ActiveOrder.Text = cfg.Order.ToString();
        }
        TargetLabel.Text = online ? $"超时  {session!.Plan.Settings.TimeoutMs} ms" : "";
        TargetLabel.IsVisible = Bounds.Width > 1190;
        ToolTip.SetTip(TargetLabel, TargetLabel.Text);
        Demo.IsVisible = editing;
        Disconnect.IsVisible = !editing;
        Disconnect.IsEnabled = !stopping;
        Settings.IsEnabled = EndpointEditor.IsEnabled = OpenConfig.IsEnabled = editing;
        Connect.IsEnabled = editing;
        ConnectCaption.Text = editing ? "连接设备" : connecting ? "连接中" : local ? "本机服务" : "已连接";
        SaveConfig.IsEnabled = !connecting && !stopping;
        Read.IsEnabled = Write.IsEnabled = PollButton.IsEnabled = online && (!busy || backgroundScan) && !stopping;
        AddPoint.IsEnabled = EditPoint.IsEnabled = !stopping && !connecting && (!busy || backgroundScan) && !polling;
        RemovePoint.IsEnabled = points.Count > 1 && EditPoint.IsEnabled;
        PollLabel.Text = polling ? "暂停采集" : "开始采集";
        PollIcon.Kind = polling ? "pause" : "play";
        PollIcon.InvalidateVisual();
        RefreshOptions();
        void UpdateBadge()
        {
            StateBadge.Background = Ink(online ? "#E1F7F0" : "#EFF3F8");
            StateDot.Fill = Ink(online ? "#0AA87E" : "#8193AA");
            StateLabel.Foreground = Ink(online ? "#067F62" : "#60728B");
            StateLabel.Text = stopping ? "正在断开" : connecting ? "正在连接" : !online ? "未连接" :
                local ? "本机联调中" : "设备已连接";
        }
        void RefreshOptions()
        {
            Period.IsEnabled = !connecting && !stopping;
            if (view == 2) RenderCode();
        }
    }

    private void RefreshCounters()
    {
        if (session == null) return;
        TxCount.Text = $"TX  {session.Sent:N0}";
        RxCount.Text = $"RX  {session.Received:N0}";
        FrameCount.Text = S(session.FrameCount);
        if (view == 1) RenderFrames();
    }

    private void ClearHistory()
    {
        FrameCount.Text = "0";
        ActiveRounds.Text = "0";
        TxCount.Text = "TX  0"; RxCount.Text = "RX  0"; Elapsed.Text = "扫描  —";
        Readback.Text = "";
        recent = [];
        FrameText.Text = "";
        frozen = false;
        Freeze.Content = "暂停滚动";
        foreach (var r in rows) r.Clear();
        ResetChart();
    }

    internal async Task StartAsync(bool local)
    {
        if (session != null || Busy || closing || Overlay.IsVisible) return;
        ConnectionPlan plan;
        try { plan = local ? new(driver.Id, driver.Defaults) : ReadPlan(); }
        catch (Exception ex) { SetStatus(ex.Message, true); return; }
        savedInputs = (Host.Text, Port.Text, Station.Text, OrderBox.SelectedItem);
        connecting = true;
        idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        active = new CancellationTokenSource();
        var token = active.Token;
        UpdateState();
        SetStatus(local ? "正在启动本机模拟器…" : $"正在连接 {plan.Target}…");
        try
        {
            session = await StudioSession.StartAsync(plan, local, token);
            if (stopping || token.IsCancellationRequested) return;
            ShowEndpoint(session.Plan.Settings, session.Plan.Serial);
            ClearHistory();
            RefreshCounters();
            SetStatus(local ? "已连接本机模拟器。目标转速可写，其他示例点会自动更新。" :
                $"已连接 {session.Plan.Target}。点击读取或开始采集后发送读请求。");
        }
        catch (Exception ex)
        {
            if (!stopping) SetStatus($"连接失败  {ex.Message}", true);
            active.Dispose(); active = null;
        }
        finally
        {
            connecting = false;
            idle.TrySetResult();
            UpdateState();
        }
        if (session != null && local && !stopping) await TogglePollingAsync();
    }

    internal Task StopAsync() => stopping ? shutdown ?? Task.CompletedTask : shutdown = CloseSessionAsync();

    private async Task CloseSessionAsync()
    {
        stopping = true;
        polling = false;
        timer.Stop();
        UpdateState();
        try
        {
            active?.Cancel();
            if (idle != null) await idle.Task;
            if (session != null)
            {
                var old = session;
                try { await old.DisposeAsync(); }
                finally
                {
                    recent = old.Frames;
                    RefreshCounters();
                    session = null;
                    ShowEndpoint(options, serial);
                    Host.Text = savedInputs.host;
                    Port.Text = savedInputs.port;
                    Station.Text = savedInputs.station;
                    OrderBox.SelectedItem = savedInputs.order;
                }
            }
            SetStatus("连接已断开，采集和本机服务已停止。");
        }
        catch (Exception ex) { SetStatus($"关闭连接时出现错误  {ex.Message}", true); }
        finally
        {
            active?.Dispose();
            active = null;
            stopping = false;
            UpdateState();
        }
    }

    private async Task ExecuteAsync(Func<StudioSession, CancellationToken, Task> operation, bool automatic = false, bool write = false)
    {
        if (!automatic && backgroundScan && idle != null) await idle.Task;
        if (Busy || session is not { Connected: true } current || active == null || Overlay.IsVisible) return;
        idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        busy = true;
        backgroundScan = automatic;
        var token = active.Token;
        if (!automatic) UpdateState();
        string? error = null;
        try { await operation(current, token); }
        catch (OperationCanceledException) when (stopping || token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            error = write && !current.IsLocal && !current.Connected
                ? $"写入状态不确定，请核实设备，勿直接重发。{ex.Message}" : ex.Message;
        }
        finally
        {
            busy = false;
            backgroundScan = false;
            idle.TrySetResult();
            RefreshCounters();
            if (!automatic) UpdateState();
        }
        if (stopping) return;
        if (!current.Connected && ReferenceEquals(current, session)) await StopAsync();
        if (error != null) SetStatus(error, true);
    }

    internal async Task TogglePollingAsync()
    {
        if (session?.Connected != true || stopping || Overlay.IsVisible) return;
        polling = !polling;
        if (polling)
        {
            SetStatus(session.IsLocal ? "正在采集本机点表，点选行可查看趋势。暂停采集后可编辑点位。" : "正在按点表读取设备。");
            timer.Start();
            UpdateState();
            await ScanAsync();
        }
        else
        {
            timer.Stop();
            if (backgroundScan && idle != null) await idle.Task;
            SetStatus("已暂停采集。仍可手动读写和编辑点表。");
            UpdateState();
        }
    }

    internal Task ScanAsync() => ExecuteAsync(async (current, token) =>
    {
        var snapshot = points.ToArray();
        var scan = await current.ScanAsync(snapshot, token);
        if (stopping || !ReferenceEquals(current, session) || !points.SequenceEqual(snapshot)) return;
        for (int i = 0; i < rows.Count; i++) rows[i].Show(scan.Readings[i]);
        Elapsed.Text = $"扫描  {scan.Duration.TotalMilliseconds:F2} ms";
        ActiveRounds.Text = scan.Sequence.ToString("N0", CultureInfo.InvariantCulture);
        if (scan.Readings.FirstOrDefault(r => !r.Success) is { } failed)
            SetStatus($"{failed.Point.Address}   {failed.Error}", true);
        AppendChart(scan);
    }, true);

    internal Task ReadOnceAsync() => ExecuteAsync(async (current, token) =>
    {
        var point = EditorPoint();
        var watch = Stopwatch.StartNew();
        var result = await current.ReadAsync(point, token);
        ShowValue(point, result, false);
        SetStatus($"读取成功    {point.Address}    {watch.Elapsed.TotalMilliseconds:F2} ms");
    });

    internal async Task RequestWriteAsync()
    {
        if (backgroundScan && idle != null) await idle.Task;
        if (Busy || session == null || Overlay.IsVisible) return;
        try
        {
            var current = session;
            var intent = current.PrepareWrite(EditorPoint(), WriteValue.Text ?? "");
            if (current.IsLocal) { await ApplyWriteAsync(intent, false); return; }
            var p = intent.Point;
            var plan = current.Plan;
            string route = driver.Addressing switch
            {
                DriverAddressing.RackSlot => $"机架 {plan.Settings.Rack}   插槽 {plan.Settings.Slot}",
                DriverAddressing.Nodes => $"源节点 {plan.Settings.SourceNode}   目标节点 {plan.Settings.Station}",
                DriverAddressing.Station => $"站号 {plan.Settings.Station}",
                _ => ""
            };
            ShowWarning("确认写入设备", "写入可能改变现场设备状态。确认目标正确，设备处于允许写入的状态。",
                $"{driver.Name}    {plan.Target}\n{route}    {plan.Settings.Order}\n地址    {p.Address}\n类型    {p.Type}  ×  {p.Count}\n写入值    {intent.Text}",
                "确认写入", async () => { HideDialog(); await ApplyWriteAsync(intent, true); });
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private Task ApplyWriteAsync(WriteIntent intent, bool authorized) => ExecuteAsync(async (current, token) =>
    {
        var result = await current.ApplyWriteAsync(intent, authorized, token);
        ShowValue(intent.Point, result, true);
        SetStatus($"设备已应答。{intent.Point.Address} 回读值为 {result}。");
    }, write: true);

    private void ShowValue(PlcPoint point, string result, bool written)
    {
        Readback.Text = $"{point.Address}    {(written ? "写后回读" : "读取")}    {result}";
        ToolTip.SetTip(Readback, Readback.Text);
        for (int i = 0; i < points.Count; i++)
            if (points[i].Address == point.Address && points[i].Type == point.Type && points[i].Count == point.Count)
                rows[i].Show(new(points[i], DateTimeOffset.UtcNow, result, null, null));
    }
}
