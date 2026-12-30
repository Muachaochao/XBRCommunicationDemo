using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed partial class KnxPanel : ObservableObject
{
    public MainViewModel Owner { get; }
    public KnxService Service { get; } = new();
    public ObservableCollection<KnxReading> Values { get; } = [];
    private int refreshPending;
    private int epoch;
    [ObservableProperty] private int tab;
    [ObservableProperty] private string bridgePort = "504";
    [ObservableProperty] private bool mirror = true;
    [ObservableProperty] private bool forward;
    [ObservableProperty] private string conversionInput = "1/1/1";
    [ObservableProperty] private string original = "";
    [ObservableProperty] private string register = "";
    [ObservableProperty] private string hex = "";
    [ObservableProperty] private string conversionStatus = "如 1/1/1。各段范围为 0–31、0–7、0–255。";
    [ObservableProperty] private string latest = "等待读取";
    [ObservableProperty] private string mirrorResult = "—";
    [ObservableProperty] private string statistics = "TX 0   RX 0";
    [ObservableProperty] private bool paused;
    [ObservableProperty] private string channel = "未连接";
    [ObservableProperty] private string localGroup = @"1\1\1";
    [ObservableProperty] private string localValue = "0";
    [ObservableProperty] private string localInfo = "本机 UDP 网关未启动";
    [ObservableProperty] private bool gatewayTraffic;
    [ObservableProperty] private KnxFrame[] frames = [];
    [ObservableProperty] private KnxFrame? currentFrame;
    [ObservableProperty] private KnxReading? selected;
    [ObservableProperty] private string instruction = "组地址支持反斜杠和斜杠。开关量写入仅接受 0 或 1。";
    [ObservableProperty] private string example = "";
    public string Sample => CurrentFrame == null ? "" : string.Join(" ", Convert.FromHexString(CurrentFrame.Hex).Select(b => b.ToString("X2")));
    public string PauseLabel => Paused ? "继续列表显示" : "停止列表显示";
    public bool CanMirror => Owner.CanEditConnection && Mirror;
    public bool CanInspect => Owner.CanOperate && Service.BridgePort.HasValue;
    public bool CanApply => Register.Length > 0;
    public bool HasValue => Selected != null;

    public KnxPanel(MainViewModel owner)
    {
        Owner = owner;
        Service.Changed += ScheduleUpdate;
        Service.Gateway.Changed += ScheduleUpdate;
        Service.ValueReceived += ReadValue;
        Service.Notice += text => Dispatcher.UIThread.Post(() => Owner.KnxMessage(text));
        Service.ConnectionLost += text => Dispatcher.UIThread.Post(async () => await Owner.ReportKnxLossAsync(text));
        UpdateExample();
    }
    internal void RefreshState()
    {
        OnPropertyChanged(nameof(CanMirror));
        OnPropertyChanged(nameof(CanInspect));
    }

    partial void OnMirrorChanged(bool value)
    {
        if (!value) Forward = false;
        RefreshState();
    }
    partial void OnPausedChanged(bool value) => OnPropertyChanged(nameof(PauseLabel));
    partial void OnSelectedChanged(KnxReading? value) => OnPropertyChanged(nameof(HasValue));
    partial void OnCurrentFrameChanged(KnxFrame? value) => OnPropertyChanged(nameof(Sample));
    partial void OnRegisterChanged(string value) => OnPropertyChanged(nameof(CanApply));
    partial void OnConversionInputChanged(string value)
    {
        Original = Register = Hex = "";
        ConversionStatus = "各段范围为 0–31、0–7、0–255。";
    }
    partial void OnGatewayTrafficChanged(bool value) { CurrentFrame = null; Refresh(); }
    partial void OnTabChanged(int value)
    {
        if (value == 4) UpdateExample();
        Refresh();
    }

    private void ScheduleUpdate()
    {
        if (Interlocked.Exchange(ref refreshPending, 1) == 1) return;
        Dispatcher.UIThread.Post(() => { Interlocked.Exchange(ref refreshPending, 0); Refresh(); }, DispatcherPriority.Background);
    }
    internal void Refresh()
    {
        Statistics = $"TX {Service.Sent:N0}    RX {Service.Received:N0}";
        var gateway = Service.Gateway;
        LocalInfo = gateway.Port == 0 ? "本机 UDP 网关未启动" : gateway.Error ??
            $"{gateway.Clients} 条通道    RX {gateway.Received:N0}    TX {gateway.Sent:N0}";
        if (Tab != 3) return;
        var old = CurrentFrame;
        Frames = (GatewayTraffic ? gateway.Frames : Service.Frames).Reverse().ToArray();
        CurrentFrame = old != null && Frames.Contains(old) ? old : Frames.FirstOrDefault();
    }

    private void ReadValue(KnxReading item)
    {
        int version = Volatile.Read(ref epoch);
        Dispatcher.UIThread.Post(() =>
        {
            if (version != epoch) return;
            Latest = $"{item.Address}   =   {item.Value}";
            if (Mirror) MirrorResult = $"偏移 {item.Register}   =   {item.Value}";
            if (Paused) return;
            Values.Insert(0, item);
            if (Values.Count > 500) Values.RemoveAt(Values.Count - 1);
        });
    }

    internal void Practice()
    {
        Mirror = Forward = true;
        BridgePort = LoopbackPort.Select(false).ToString();
        Tab = 0;
    }

    internal async Task ConnectAsync()
    {
        int? mirror = null;
        if (Mirror)
        {
            if (!int.TryParse(BridgePort, out int port) || port is < 1 or > 65535)
                throw new ArgumentException("本机 Modbus 端口应为 1–65535。");
            mirror = port;
        }
        Interlocked.Increment(ref epoch);
        await Service.ConnectAsync(Owner.Host, int.Parse(Owner.Port), new(int.Parse(Owner.ConnectTimeout),
            int.Parse(Owner.ReceiveTimeout), mirror, Mirror && Forward));
        Channel = $"UDP · 通道 {Service.ChannelId} · 本地端口 {Service.LocalPort}";
        Owner.Negotiated = Channel;
        Instruction = "已连接，写入结果表示隧道确认。请读取组值核对状态。";
        Values.Clear();
        Paused = false;
        Latest = "等待读取";
        MirrorResult = "—";
        Refresh();
    }
    internal async Task DisconnectAsync()
    {
        Interlocked.Increment(ref epoch);
        await Service.DisconnectAsync();
        Channel = "未连接";
        Forward = false;
        Refresh();
    }

    [RelayCommand] private void ConvertAddress()
    {
        try
        {
            var group = KnxGroup.Parse(ConversionInput);
            Register = group.Offset.ToString();
            Hex = $"0x{group.Offset:X4}";
            Original = group.OriginalNumber.ToString();
            ConversionStatus = group.OriginalNumber == group.Number ? "原版编号从 1 开始，协议寄存器偏移从 0 开始。" :
                $"原版以 Int16 显示。无符号编号为 {group.Number}，实际映射使用偏移 {group.Offset}。";
        }
        catch (ArgumentException ex) { Original = Register = Hex = ""; ConversionStatus = ex.Message; }
    }
    [RelayCommand] private void ApplyAddress()
    {
        if (CanApply) { Owner.Address = KnxGroup.Parse(ConversionInput).Path; Tab = 0; }
    }
    [RelayCommand] private void UseSelected()
    {
        if (Selected is { } item) Owner.Address = item.Address;
    }
    [RelayCommand] private void PauseList() => Paused = !Paused;
    [RelayCommand] private void ClearList() => Values.Clear();

    [RelayCommand] private Task ReadGroup() => Owner.InvokeKnxAsync(FetchAsync);
    [RelayCommand] private Task WriteGroup() => Owner.InvokeKnxAsync(SendSwitchAsync);
    internal async Task FetchAsync()
    {
        var group = KnxGroup.Parse(Owner.Address);
        byte result = await Service.ReadAsync(group.Path);
        Owner.Result = result.ToString();
        Instruction = $"上次读取   {group.Path}  =  {result}";
        Owner.KnxMessage(Instruction);
    }
    internal async Task SendSwitchAsync()
    {
        var group = KnxGroup.Parse(Owner.Address);
        var value = Owner.WriteValue;
        await Service.WriteAsync(group.Path, value);
        Instruction = $"上次写入已确认 · {group.Path} = {value}";
        Owner.Result = Instruction;
        Owner.KnxMessage(Instruction);
    }
    [RelayCommand] private Task InspectMirror() => Owner.InvokeKnxAsync(() =>
    {
        var target = KnxGroup.Parse(Owner.Address);
        MirrorResult = $"偏移 {target.Offset}   =   {Service.ReadBridge(target.Path)}";
        return Task.CompletedTask;
    });
    [RelayCommand] private Task LocalSet() => Owner.InvokeKnxAsync(() =>
    {
        var group = KnxGroup.Parse(LocalGroup);
        Service.Gateway.Set(group, KnxGroup.Switch(LocalValue));
        Owner.KnxMessage("网关已发送组值 · " + group.Path + " = " + LocalValue);
        return Task.CompletedTask;
    });
    [RelayCommand] private Task LocalGet() => Owner.InvokeKnxAsync(() =>
    {
        LocalValue = Service.Gateway.Value(KnxGroup.Parse(LocalGroup)) ? "1" : "0";
        return Task.CompletedTask;
    });

    public KnxBookmark Snapshot() => new(BridgePort, Mirror, ConversionInput, LocalGroup);
    public void Restore(KnxBookmark? values, bool listener)
    {
        Tab = listener ? 2 : 0;
        if (values == null) return;
        BridgePort = values.BridgePort;
        Mirror = values.Mirror;
        ConversionInput = values.ConversionInput;
        LocalGroup = values.LocalGroup;
        Forward = false;
    }

    [RelayCommand] private void UpdateExample()
    {
        if (!System.Net.IPAddress.TryParse(Owner.Host, out var host) || host.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !int.TryParse(Owner.Port, out var port) || port is < 1 or > 65535)
        { Example = "请先输入有效 IPv4 地址和端口。"; return; }
        try
        {
            var target = KnxGroup.Parse(Owner.Address);
            Example = $$"""
                using System.Net;
                using HslCommunication.Profinet.Knx;

                var device = new KnxUdp
                {
                    LocalEndpoint = new IPEndPoint(IPAddress.Any, 0),
                    RouEndpoint = new IPEndPoint(IPAddress.Parse("{{host}}"), {{port}})
                };
                device.ConnectKnx();
                try
                {
                    await Task.Delay(1000);
                    if (!device.IsConnect) return;
                    device.KnxCode.GetData_msg += (addr, count, data) =>
                    {
                        if (count > 0) Console.WriteLine($"{(ushort)addr} = {data[0]}");
                    };
                    // {{target.Path}} · register {{target.Offset}}
                    device.ReadKnxData(unchecked((short)0x{{target.Offset:X4}}));
                    await Task.Delay(1000);
                }
                finally { device.DisConnectKnx(); }
                """;
        }
        catch (ArgumentException ex) { Example = ex.Message; }
    }
}
