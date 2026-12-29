using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    internal JournalFeed? Journal { get; set; }
    internal ClientTraffic? ClientChannel => Field?.Service.Traffic ?? scanner?.Traffic ?? (HasClientTrace ? TraceDevice.Traffic : null);
    internal ServerTraffic? ServerChannel => IsServerRunning && ShowRegisterTabs && !IsCjt && !IsDlt ? simulationServer.Traffic : null;
    internal string MonitorEndpoint
    {
        get
        {
            if (IsUtility) return "本机工具";
            if (IsServerRunning && !IsConnected) return ListenerEndpoint;
            if (UsingCom) return $"{SerialName} · {BaudRate}";
            if (IsTerminal) return IsConnected ? Status : "调试工具";
            if (Page.IsServer || CenterListener) return ListenerEndpoint;
            string name = Host;
            if (Uri.TryCreate(name, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)) name = uri.Host;
            if (name.Contains('@')) name = name[(name.LastIndexOf('@') + 1)..];
            if (name.IndexOfAny(['/', '?', '#']) >= 0) name = name.Split('/', '?', '#')[0];
            return $"{name}:{Port}" + (HasStation && !string.IsNullOrWhiteSpace(Station) ? "  ·  站 " + Station : "");
        }
    }
}

public sealed partial class ActivityDocument : ObservableObject, IDisposable
{
    private readonly Func<string> label;
    private readonly JournalFeed feed;
    public MainViewModel Session { get; }
    public int Id { get; }
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string endpoint = "";
    [ObservableProperty] private string state = "";
    [ObservableProperty] private string capture = "";
    [ObservableProperty] private bool problem;
    [ObservableProperty] private bool running;
    [ObservableProperty] private bool polling;
    [ObservableProperty] private string last = "";
    [ObservableProperty] private string role = "";
    public ActivityDocument(MainViewModel document, int id, Func<string> caption, JournalBuffer queue)
    {
        Session = document;
        Id = id;
        label = caption;
        feed = queue.CreateFeed(id, caption());
        document.Journal = feed;
        // Include the last page event so a failure that led the user here is visible.
        if (document.Logs.FirstOrDefault() is { } text)
        {
            var end = text.IndexOf(']');
            var time = end > 0 ? text[1..end] : null;
            feed.Message(text[(end + 1)..].TrimStart(), document.HasError ? JournalSeverity.ERROR :
                JournalSeverity.INFO, "运行", time);
        }
        Update();
        document.PropertyChanged += DocumentChanged;
    }
    private void DocumentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.IsConnected) or nameof(MainViewModel.IsServerRunning))
            feed.Bind(Session.ClientChannel, Session.ServerChannel);
    }
    public void Update()
    {
        var vm = Session;
        Title = label();
        feed.Rename(Title);
        feed.Bind(vm.ClientChannel, vm.ServerChannel);
        Problem = vm.HasError;
        Polling = vm.IsMonitoring || vm.IsPolling;
        Running = vm.IsServerRunning || vm.IsConnected || Polling;
        State = vm.HasError ? "异常" : vm.IsBusy ? "处理中" : vm.WritingPeriodically ? "定时写入" :
            Polling ? "采集中" : vm.IsConnected ? "已连接" : vm.IsServerRunning ? "运行中" :
            vm.IsUtility ? "就绪" : vm.Page.IsServer || vm.CenterListener ? "已停止" : "未连接";
        Endpoint = vm.MonitorEndpoint;
        Role = vm.IsUtility ? "本地工具" : vm.IsServerRunning && vm.IsConnected ? "本机联调" :
            vm.Page.IsServer || vm.CenterListener || vm.IsServerRunning ? "服务端" : "客户端";
        var client = vm.ClientChannel;
        var server = vm.ServerChannel;
        Capture = (
            client?.Recording == true && vm.IsConnected, server?.Recording == true
        ) switch
        { (true, true) => "双向记录", (true, false) => "客户端帧", (false, true) => "服务端帧", _ => "运行事件" };
        Last = vm.LastAction.ReplaceLineEndings(" ");
    }
    public void Dispose()
    {
        Session.PropertyChanged -= DocumentChanged;
        if (Session.Journal == feed) Session.Journal = null;
        feed.Dispose();
    }
}
