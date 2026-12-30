using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed record RedisHistory(string Clock, string Operation, string Key, string Result, string Elapsed);

public sealed partial class RedisPanel : ObservableObject
{
    public MainViewModel Owner { get; }
    public RedisLink Source { get; } = new();
    public RedisLink Destination { get; } = new();
    public RedisLoopback Server { get; } = new();
    public RedisLoopback Replica { get; } = new();
    public RedisSubscription Subscription { get; } = new();
    public ObservableCollection<RedisHistory> History { get; } = [];
    public ObservableCollection<RedisNotice> Messages { get; } = [];
    public ObservableCollection<string> Channels { get; } = [];
    public const int Client = 0, Browser = 1, Subscribe = 2, Copy = 3, Local = 4, Record = 5, Code = 6;
    private int InitialTab => Owner.Page.Key switch
    {
        "FormRedisMain" => Browser, "FormRedisSubscribe" => Subscribe, "FormRedisCopy" => Copy, _ => Client
    };
    public bool IsPair => InitialTab == Copy;
    public bool IsLocalTab => Tab == Local;
    public bool CanTarget => !Owner.IsBusy && !Destination.IsConnected && !Syncing;
    public bool TargetOpen => Destination.IsConnected;
    public bool CanCopy => Owner.CanOperate && TargetOpen && !Syncing;
    public bool CanAct => Owner.CanOperate && !Syncing;
    public bool CanSeed => CanAct && CanUseLocal();
    public string Description => $"DB{Source.Database} · {(ShortConnection ? "短连接" : "长连接")}";
    public string[] Databases { get; } = Enumerable.Range(0, 16).Select(i => $"DB {i}").ToArray();
    public string[] Types { get; } = ["string", "hash", "list", "set", "zset"];
    private RedisLoopback? training;
    private string credential = "";
    private int epoch, updatePending;
    private readonly CancellationTokenSource closing = new();

    [ObservableProperty] private int tab;
    [ObservableProperty] private string password = "";
    [ObservableProperty] private string database = "0";
    [ObservableProperty] private bool shortConnection;
    [ObservableProperty] private string writeKey = "A";
    [ObservableProperty] private string readKey = "A";
    [ObservableProperty] private string writeCount = "1";
    [ObservableProperty] private string readCount = "1";
    [ObservableProperty] private string writeElapsed = "0";
    [ObservableProperty] private string readElapsed = "0";
    [ObservableProperty] private string commandText = "GET A";
    [ObservableProperty] private string response = "";
    [ObservableProperty] private string raw = "";
    [ObservableProperty] private bool showRaw;
    [ObservableProperty] private string outcome = "等待操作";
    [ObservableProperty] private string example = "";
    [ObservableProperty] private string serverState = "仅在 127.0.0.1 监听，关闭服务后清空练习数据。";
    [ObservableProperty] private bool targetTrace;
    [ObservableProperty] private RedisTraffic[] frames = [];
    [ObservableProperty] private RedisTraffic? selectedFrame;
    [ObservableProperty] private RedisNotice? selectedMessage;
    [ObservableProperty] private string topic = "A";
    [ObservableProperty] private string publishText = "";
    [ObservableProperty] private string subscriptions = "尚未订阅";
    public string Display => ShowRaw ? Raw : Response;
    public string FrameText => SelectedFrame == null ? "" : $"RX  {SelectedFrame.Request}\nTX  {SelectedFrame.Response}";
    public string MessageDetail => SelectedMessage?.Message ?? "";

    public RedisPanel(MainViewModel owner)
    {
        Owner = owner;
        tab = InitialTab;
        owner.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(MainViewModel.Host) or nameof(MainViewModel.Port))
                OnPropertyChanged(nameof(SourceLabel));
        };
        Server.Changed += QueueUpdate;
        Replica.Changed += QueueUpdate;
        Subscription.Message += notice =>
        {
            int version = Volatile.Read(ref epoch);
            Dispatcher.UIThread.Post(() =>
            {
                if (version != epoch || closing.IsCancellationRequested) return;
                Messages.Insert(0, notice);
                if (Messages.Count > 500) Messages.RemoveAt(Messages.Count - 1);
                SelectedMessage ??= notice;
                UpdateChannels();
            });
        };
        Subscription.ConnectionLost += error => Dispatcher.UIThread.Post(() =>
        {
            if (closing.IsCancellationRequested || Subscription.IsConnected || !Owner.IsConnected) return;
            Channels.Clear();
            Subscriptions = "订阅通道已断开，点击订阅重新连接。";
            Owner.RedisMessage(error);
        });
        UpdateExample();
    }

    internal void RefreshState()
    {
        foreach (string property in new[] { nameof(CanAct), nameof(CanCopy), nameof(CanTarget), nameof(TargetOpen), nameof(CanSeed), nameof(Description), nameof(SourceLabel) })
            OnPropertyChanged(property);
    }

    partial void OnTabChanged(int value)
    {
        CancelConfirmation();
        if (value == Browser && CanAct && Keys.Length == 0 && KeyName.Length == 0)
            Dispatcher.UIThread.Post(async () =>
            {
                if (Tab == Browser && CanAct && Keys.Length == 0 && KeyName.Length == 0 && !closing.IsCancellationRequested)
                    await Browse();
            });
        if (value == Code) UpdateExample();
        if (value == Local) RefreshServer();
        OnPropertyChanged(nameof(IsLocalTab));
    }
    partial void OnRawChanged(string value) => OnPropertyChanged(nameof(Display));
    partial void OnResponseChanged(string value) => OnPropertyChanged(nameof(Display));
    partial void OnShowRawChanged(bool value) => OnPropertyChanged(nameof(Display));
    partial void OnSelectedMessageChanged(RedisNotice? value) => OnPropertyChanged(nameof(MessageDetail));
    partial void OnSelectedFrameChanged(RedisTraffic? value) => OnPropertyChanged(nameof(FrameText));
    partial void OnTargetTraceChanged(bool value) { SelectedFrame = null; RefreshServer(); }

    private void QueueUpdate()
    {
        if (Interlocked.Exchange(ref updatePending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref updatePending, 0);
            if (Tab == Local && !closing.IsCancellationRequested) RefreshServer();
        }, DispatcherPriority.Background);
    }

    internal void RefreshServer()
    {
        var local = TargetTrace ? Replica : Server;
        ServerState = local.ErrorMessage ?? (local.Port == 0 ? "本机服务未启动。停止后清空练习数据。" :
            $"127.0.0.1:{local.Port}   ·   {local.Connections} 个连接   ·   {local.Subscriptions} 个订阅   ·   {local.Commands} 条命令");
        if (Tab != Local) return;
        var old = SelectedFrame;
        Frames = local.Frames.Reverse().ToArray();
        SelectedFrame = old != null && Frames.Contains(old) ? old : Frames.FirstOrDefault();
    }

    internal async Task StartAsync(int port)
    {
        Server.Start(port);
        try { if (IsPair) Replica.Start(LoopbackPort.Select()); }
        catch { await Server.StopAsync(); throw; }
        OnPropertyChanged(nameof(ReplicaInfo));
        RefreshServer();
    }
    public string ReplicaInfo => Replica.Port == 0 ? "目标库自动分配本机端口" : $"目标库 127.0.0.1:{Replica.Port}";
    internal async Task StopAsync()
    {
        try { await Server.StopAsync(); }
        finally { await Replica.StopAsync(); }
        OnPropertyChanged(nameof(ReplicaInfo));
        RefreshServer();
    }
    [RelayCommand] private void ClearFrames() => (TargetTrace ? Replica : Server).ClearTraffic();

    internal void Practice(RedisPanel local)
    {
        training = local.Server;
        Password = TargetPassword = "";
        Database = "0"; ShortConnection = false;
        TargetHost = "127.0.0.1";
        TargetPort = (local.Replica.Port == 0 ? local.Server.Port : local.Replica.Port).ToString();
        TargetDb = local.Replica.Port == 0 ? "1" : "0";
        Tab = InitialTab;
    }
    private static int Number(string text, string label, int min, int max)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max) return n;
        throw new ArgumentException($"{label}应为 {min}–{max}。");
    }
    private RedisOptions Options(string host, string port, string db, bool single = false) =>
        new(host.Trim(), Number(port, "端口", 1, 65535), Number(db, "数据库", 0, 65535),
            Number(Owner.ConnectTimeout, "连接超时", 1, 600000), Number(Owner.ReceiveTimeout, "接收超时", 1, 600000), single);

    internal async Task ConnectAsync()
    {
        credential = Password;
        Password = "";
        try
        {
            await Source.OpenAsync(Options(Owner.Host, Owner.Port, Database, ShortConnection), credential);
            if (Tab == Copy) await ConnectDestination();
            if (Tab == Subscribe) await EnsureSubscription();
            DbIndex = Source.Database < 16 ? Source.Database : -1;
            if (Tab == Browser)
            {
                await RefreshKeys();
                if (Keys.Length > 0) await Inspect(Keys[0]); else ResetEditor();
            }
            Owner.Negotiated = Description;
            Outcome = ShortConnection ? "已启用短连接，发送命令时连接。" : "连接就绪";
        }
        catch { await DisconnectAsync(); throw; }
    }

    internal void Cancel()
    {
        closing.Cancel();
        StopSync();
    }

    internal async Task DisconnectAsync()
    {
        Interlocked.Increment(ref epoch);
        StopSync();
        transfer?.Dispose(); transfer = null;
        CancelConfirmation();
        credential = Password = TargetPassword = "";
        Channels.Clear();
        UpdateChannels();
        Keys = [];
        SelectedKey = null;
        KeyInfo = "连接后刷新键列表";
        ResetEditor();
        await Subscription.CloseAsync();
        await Destination.CloseAsync();
        await Source.CloseAsync();
        TargetStatus = "未连接";
        Outcome = "已断开";
        RefreshState();
    }

    internal async Task ExerciseAsync()
    {
        if (!CanUseLocal()) throw new InvalidOperationException("未连接到练习服务。");
        await SeedCore();
        if (Tab == Browser)
        {
            await RefreshKeys();
            await Inspect("产线:仪表");
        }
        else if (Tab == Subscribe)
        {
            Topic = "A"; PublishText = "产线已连接";
            await SubscribeCore(true);
            await Send(["PUBLISH", Topic, PublishText]);
        }
        else if (Tab == Copy)
        {
            await TransferCore(closing.Token);
            if ((await Destination.RunAsync("GET", "A")).Reply.Text != "123") throw new InvalidOperationException("目标库回读失败。");
        }
        else
        {
            Owner.WriteValue = "123";
            await Send(["GET", "A"]);
        }
        Owner.Result = (await Source.RunAsync("GET", "A")).Reply.Text;
    }

    private bool CanUseLocal() => training is { Port: > 0 } && Source.Options is { Host: "127.0.0.1" } o && o.Port == training.Port;
    [RelayCommand] private Task Seed() => Invoke(async () =>
    {
        await SeedCore();
        await RefreshKeys();
        await Inspect("产线:仪表");
    });

    private async Task SeedCore()
    {
        if (!CanUseLocal()) throw new InvalidOperationException("仅能填充当前工作台启动的练习服务。");
        await Source.RunAsync("SET", "A", "123");
        await Source.RunAsync("SET", "产线:状态", "运行中");
        await Source.RunAsync("HSET", "产线:仪表", "温度", "23.5", "压力", "0.72", "转速", "1480");
        if ((await Source.RunAsync("EXISTS", "产线:工单")).Reply.Integer == 0)
            await Source.RunAsync("RPUSH", "产线:工单", "WO-108", "WO-109", "WO-110");
        await Source.RunAsync("SADD", "产线:在线设备", "S7-1200", "FX5U", "NX1P2");
        await Source.RunAsync("ZADD", "产线:节拍", "1.25", "装配", "0.85", "扫码", "2.10", "检测");
    }

    private Task Invoke(Func<Task> action) => Owner.InvokeRedisAsync(async () =>
    {
        try { await action(); }
        catch (Exception ex)
        {
            Outcome = ex.Message;
            Response = Raw = ex.Message;
            throw;
        }
    });

    private async Task<RedisResult> Send(string[] args, int count = 1, bool? writing = null)
    {
        string cmd = args[0];
        string key = args.Length > 1 ? args[1] : "";
        var watch = Stopwatch.StartNew();
        RedisResult result = null!;
        for (int i = 0; i < count; i++)
        {
            closing.Token.ThrowIfCancellationRequested();
            result = await Source.RunAsync(args);
        }
        string elapsed = watch.Elapsed.TotalMilliseconds.ToString("F2");
        if (writing == true) WriteElapsed = elapsed;
        if (writing == false) ReadElapsed = elapsed;
        Outcome = $"{cmd}   ·   {count} 次   ·   {elapsed} ms";
        Owner.Result = result.Reply.Display;
        Raw = Clip(result.Raw, 65536);
        Response = Clip(result.Reply.Display, 65536);
        if (cmd == "SELECT")
        {
            UpdateDb();
            await RefreshKeys();
        }
        History.Insert(0, new(DateTime.Now.ToString("HH:mm:ss.fff"), cmd, Clip(key, 120), Clip(Response.ReplaceLineEndings("  "), 160), elapsed));
        if (History.Count > 300) History.RemoveAt(History.Count - 1);
        Owner.RedisMessage(Outcome);
        LastOperation = args;
        UpdateExample();
        return result;
    }
    private static string Clip(string text, int limit) => text.Length <= limit ? text : text[..limit] + " …";

    [RelayCommand] private Task Set() => Invoke(() => Send(["SET", WriteKey, Owner.WriteValue], Number(WriteCount, "写入次数", 1, 1000), true));
    [RelayCommand] private Task Get() => Invoke(() => Send(["GET", ReadKey], Number(ReadCount, "读取次数", 1, 1000), false));
    [RelayCommand] private Task CommandLine() => Invoke(() => Send(RedisLink.Command(CommandText), Number(ReadCount, "执行次数", 1, 1000), false));
    [RelayCommand] private Task Quick(string operation) => Invoke(() => Send(operation switch
    {
        "LPUSH" => ["LPUSH", "B", Random.Shared.Next(1000).ToString()],
        "LTRIM" => ["LTRIM", "B", "0", "2"],
        "LLEN" => ["LLEN", WriteKey],
        "PUBLISH" => ["PUBLISH", WriteKey, Owner.WriteValue],
        _ => [operation, ReadKey]
    }));
    [RelayCommand] private void ClearOutput() { Response = Raw = ""; Outcome = "已清空"; }
    [RelayCommand] private void ClearHistory() => History.Clear();

    private async Task EnsureSubscription()
    {
        if (Subscription.IsConnected) return;
        await Subscription.CloseAsync();
        await Subscription.OpenAsync(Source.Options ?? throw new InvalidOperationException("请先连接 Redis。"), credential);
    }
    private void UpdateChannels() => Subscriptions = Channels.Count == 0 ? "尚未订阅" : $"已订阅 {string.Join("、", Channels)}   ·   {Messages.Count} 条消息";
    private async Task SubscribeCore(bool add)
    {
        string topic = Topic;
        await EnsureSubscription();
        if (add == Channels.Contains(topic)) throw new ArgumentException(add ? "已订阅该频道。" : "尚未订阅该频道。");
        await Subscription.ChangeAsync(topic, add);
        if (add) Channels.Add(topic); else Channels.Remove(topic);
        UpdateChannels();
        Owner.RedisMessage((add ? "订阅 " : "取消订阅 ") + topic);
    }
    [RelayCommand] private Task SubscribeTopic() => Invoke(() => SubscribeCore(true));
    [RelayCommand] private Task UnsubscribeTopic() => Invoke(() => SubscribeCore(false));
    [RelayCommand] private Task PublishTopic() => Invoke(() => Send(["PUBLISH", Topic, PublishText]));
    [RelayCommand] private void ClearMessages() { Messages.Clear(); SelectedMessage = null; UpdateChannels(); }

    private string[] LastOperation = ["GET", "A"];
    [RelayCommand] private void UpdateExample()
    {
        string[] args = LastOperation;
        static string Literal(string text) => JsonSerializer.Serialize(text);
        if (!int.TryParse(Owner.Port, out int port) || port is < 1 or > 65535) { Example = "请输入有效端口。"; return; }
        Example = $$"""
            using HslCommunication.Enthernet.Redis;
            using System.Text;

            using var redis = new RedisClient({{Literal(Owner.Host)}}, {{port}}, "");
            var connection = await redis.ConnectServerAsync();
            if (!connection.IsSuccess) throw new Exception(connection.Message);
            try
            {
                var select = await redis.SelectDBAsync({{Source.Database}});
                if (!select.IsSuccess) throw new Exception(select.Message);
                string[] command = [{{string.Join(", ", args.Select(Literal))}}];
                var result = await redis.ReadFromCoreServerAsync(RedisHelper.PackStringCommand(command));
                if (!result.IsSuccess) throw new Exception(result.Message);
                Console.WriteLine(Encoding.UTF8.GetString(result.Content));
            }
            finally { redis.ConnectClose(); }
            """;
    }
}
