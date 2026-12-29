using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsHttp => WebDeviceServer.Supports(Page.Key);
    public HttpWorkspace? Web { get; private set; }

    private void InitializeHttp()
    {
        Port = "80";
        ServerPort = "12345";
        ReceiveTimeout = "100000";
        Web = new(this, Run, Log);
    }

    private async Task StartHttpDemo()
    {
        LoopbackOnly = true;
        ServerTransportIndex = 0;
        ServerIpv6 = false;
        await StartDemoServer();
        try
        {
            UseSimulatorAsClient();
            await ConnectCore();
            await Web!.TrySample();
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }
}

public sealed partial class HttpFieldEditor : ViewModelBase
{
    [ObservableProperty] private string key = "";
    [ObservableProperty] private string value = "";
    [ObservableProperty] private string description = "";
    [ObservableProperty] private bool enabled = true;
    public HttpFieldEditor() { }
    public HttpFieldEditor(WebField input) => (Key, Value, Description, Enabled) =
        (input.Key, input.Value, input.Description, input.Enabled);
    public WebField Field() => new(Key.Trim(), Value, Description, Enabled);
}

public sealed partial class HttpWorkspace : ViewModelBase, IProtocolFeed
{
    private readonly Func<Func<Task>, Task> run;
    private readonly Action<string> log;
    private WebClientSession? client;
    private WebResponse? response;
    private WebAttachment? file;
    private CancellationTokenSource? ongoing;
    private string? pending;
    private long pendingSince;
    private WebRequestData[] saved = [];
    private string topic = "", description = "", signature = "";
    private string contentRaw = "application/json", contentFile = "application/octet-stream";
    private long historyVersion = -1;
    private long version = -1;
    private WebActivity? state;
    private WebRpc[] remote = [];
    public MainViewModel Owner { get; }
    public WebDeviceServer Service { get; } = new();
    public WebHistory Recent { get; set; } = new();
    public event Action? Changed
    {
        add => Service.Changed += value;
        remove => Service.Changed -= value;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(RequestPage), nameof(SavedPage), nameof(ServerPage),
        nameof(JournalPage), nameof(RpcPage), nameof(CodePage))]
    private int tab;
    public bool RequestPage => Tab == 0;
    public bool SavedPage => Tab == 1;
    public bool ServerPage => Tab == 2;
    public bool JournalPage => Tab == 3;
    public bool RpcPage => Tab == 4;
    public bool CodePage => Tab == 5;
    public string[] Methods => WebRequestData.Methods;
    public string[] BodyModes => WebRequestData.Types;
    public string[] MediaTypes => WebRequestData.MediaTypes;
    public string[] Formats { get; } = ["Text", "JSON", "XML", "Hex", "Headers"];
    public string[] AuthTypes { get; } = ["无", "Basic", "Bearer Token", "API Key"];
    public string[] KeyPlaces { get; } = ["Header", "Query"];

    [ObservableProperty] private bool https;
    [ObservableProperty] private bool latin1;
    [ObservableProperty] private bool noRecord;
    [ObservableProperty] private int method;
    [ObservableProperty] private string path = "A";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BodyEditor), nameof(HeaderEditor), nameof(AuthEditor), nameof(OptionsEditor))]
    private int editor;
    public bool BodyEditor => Editor == 0;
    public bool HeaderEditor => Editor == 1;
    public bool AuthEditor => Editor == 2;
    public bool OptionsEditor => Editor == 3;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Raw), nameof(Binary), nameof(NoBody), nameof(FormBody), nameof(RememberContent))]
    private int kind = 2;
    public bool NoBody => Kind == 0;
    public bool Raw => Kind == 2;
    public bool Binary => Kind == 4;
    public bool FormBody => Kind is 1 or 3;
    public bool RememberContent => Raw || Binary;
    [ObservableProperty] private string contentType = "application/json";
    [ObservableProperty] private string body = "";
    [ObservableProperty] private string selection = "未选择文件";
    [ObservableProperty] private bool hasFile;
    public ObservableCollection<HttpFieldEditor> Headers { get; } = [];
    public ObservableCollection<HttpFieldEditor> Fields { get; } = [];
    [ObservableProperty] private HttpFieldEditor? selectedField;
    [ObservableProperty] private HttpFieldEditor? selectedHeader;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAuth), nameof(Basic), nameof(ApiKey), nameof(SecretName))]
    private int authType;
    public bool HasAuth => AuthType > 0;
    public bool Basic => AuthType == 1;
    public bool ApiKey => AuthType == 3;
    public string SecretName => Basic ? "密码" : ApiKey ? "API Key 的值" : "Token";
    [ObservableProperty] private string user = "";
    [ObservableProperty] private string secret = "";
    [ObservableProperty] private string apiKeyName = "X-API-Key";
    [ObservableProperty] private int keyPlace;
    [ObservableProperty] private string preview = "";
    [ObservableProperty] private bool sending;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Failed))] private string status = "等待请求";
    [ObservableProperty] private string meta = "";
    [ObservableProperty] private string output = "";
    [ObservableProperty] private int format;
    [ObservableProperty] private string code = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Failed))] private bool hasResponse;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Failed))] private bool success;
    public bool Failed => (HasResponse && !Success) || Status is "超时" or "请求失败";

    public HttpWorkspace(MainViewModel owner, Func<Func<Task>, Task> run, Action<string> log)
    {
        Owner = owner;
        this.run = run;
        this.log = log;
        owner.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Owner.Host) or nameof(Owner.Port) or nameof(Owner.ReceiveTimeout)) UpdatePreview();
        };
        if (owner.Page.IsServer) Tab = 2;
        UpdatePreview();
    }

    partial void OnTabChanged(int value)
    {
        Owner.SelectedTab = ServerPage ? MainViewModel.ServerTab : 0;
        pending = null;
        if (CodePage) BuildCode();
        if (SavedPage || JournalPage || RpcPage) Refresh(true);
        if (RpcPage) { RemoteRegistry = !Service.Running; FilterRegistry(); }
    }
    partial void OnKindChanged(int oldValue, int newValue)
    {
        if (oldValue == 2) contentRaw = ContentType;
        if (oldValue == 4) contentFile = ContentType;
        ContentType = newValue switch
        {
            1 => "multipart/form-data",
            2 => contentRaw,
            3 => "application/x-www-form-urlencoded",
            4 => contentFile,
            _ => ContentType
        };
        UpdatePreview();
    }
    partial void OnFormatChanged(int value) => Render();
    partial void OnAuthTypeChanged(int value) { Secret = ""; pending = null; }
    partial void OnBodyChanged(string value) { if (Method == 0) UpdatePreview(); else pending = null; }
    partial void OnUserChanged(string value) => pending = null;
    partial void OnSecretChanged(string value) => pending = null;
    partial void OnKeyPlaceChanged(int value) => pending = null;
    partial void OnApiKeyNameChanged(string value) => pending = null;
    partial void OnPathChanged(string value) => UpdatePreview();
    partial void OnHttpsChanged(bool value) => UpdatePreview();
    partial void OnMethodChanged(int value) => UpdatePreview();
    public void UpdatePreview()
    {
        pending = null;
        if (Owner == null) return;
        try
        {
            var target = client?.Target ?? Endpoint();
            var origin = target.Address.GetLeftPart(UriPartial.Authority);
            var data = WebRequestData.Default with { Method = Methods[Math.Max(0, Method)], Kind = (WebBody)Kind, Path = Path, Body = Body };
            var path = WebClientSession.RequestUri(target, data).PathAndQuery;
            Preview = origin + WebPrivacy.SafePath(path);
        }
        catch (Exception ex) { Preview = ex.Message; }
    }

    private WebEndpoint Endpoint() => new(Owner.Host, int.Parse(Owner.Port), Https, Latin1, int.Parse(Owner.ReceiveTimeout));
    private WebIdentity? Identity => !HasAuth ? null : new(AuthType, User, Secret, ApiKeyName, KeyPlace == 1);
    private WebClientSession Client => client ?? throw new InvalidOperationException("请先启用 HTTP 客户端。");
    private WebRequestData Draft()
    {
        static WebField[] Rows(IEnumerable<HttpFieldEditor> items) => items.Where(x => !string.IsNullOrWhiteSpace(x.Key)).Select(x => x.Field()).ToArray();
        var draft = new WebRequestData(Methods[Math.Max(0, Method)], Path, (WebBody)Kind, ContentType, Raw ? Body : "", Rows(Headers), Rows(Fields),
            Path == topic ? description : "", Path == topic ? signature : "");
        draft.Validate();
        return draft;
    }

    private void Load(WebRequestData data)
    {
        data.Validate();
        Method = Array.IndexOf(Methods, data.Method);
        Path = topic = data.Path;
        description = data.Description;
        signature = data.Signature;
        Kind = (int)data.Kind;
        ContentType = data.ContentType;
        Body = data.Body;
        Headers.Clear(); Fields.Clear();
        foreach (var header in data.Headers) Headers.Add(new(header));
        foreach (var field in data.Fields) Fields.Add(new(field));
        AuthType = 0; User = ""; Secret = "";
        ClearFile();
        Tab = 0; Editor = 0;
        UpdatePreview();
    }

    [RelayCommand]
    private void AddRow(string target)
    {
        var row = new HttpFieldEditor();
        if (target == "header") { Headers.Add(row); SelectedHeader = row; }
        else { Fields.Add(row); SelectedField = row; }
    }
    [RelayCommand]
    private void RemoveRow(string target)
    {
        if (target == "header" && SelectedHeader != null) Headers.Remove(SelectedHeader);
        if (target == "form" && SelectedField != null) Fields.Remove(SelectedField);
    }
    [RelayCommand] private void ClearHeaders() => Headers.Clear();
    [RelayCommand] private void ClearFile() { file = null; HasFile = false; Selection = "未选择文件"; pending = null; }
    public void SetFile(WebAttachment data)
    {
        if (data.Bytes.Length > WebClientSession.FileLimit) throw new ArgumentException("文件不能超过 8 MiB。");
        file = data;
        Selection = $"{data.FileName}  ·  {data.Bytes.Length:N0} 字节";
        HasFile = true;
        pending = null;
    }

    [RelayCommand]
    private void JsonBody() => Edit(() =>
    {
        using var json = JsonDocument.Parse(Body);
        Body = JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { WriteIndented = true });
    });
    private void Edit(Action change)
    {
        try { change(); Owner.HasError = false; }
        catch (Exception ex) { Owner.HasError = true; log(ex.Message); }
    }

    public async Task ConnectAsync()
    {
        client?.Dispose();
        client = new WebClientSession(Endpoint());
        pending = null;
        remote = [];
        UpdatePreview();
        // The installed client attempts HSL /Apis when it is enabled. A plain HTTP
        // endpoint can still serve regular requests without a registry.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            remote = await client.ReadRegistryAsync(token: timeout.Token);
            log($"已载入 {remote.Length} 个 RPC 接口");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or InvalidOperationException or
            OperationCanceledException or TimeoutException or FormatException or System.Text.Json.JsonException)
        {
            log("未读取到 HSL 注册表，可直接发送普通 HTTP 请求。");
        }
        FilterRegistry();
    }

    public void Disconnect()
    {
        ongoing?.Cancel();
        client?.Dispose();
        client = null;
        pending = null;
        remote = [];
        User = Secret = "";
        ClearFile();
        UpdatePreview();
        FilterRegistry();
    }

    internal async Task TrySample()
    {
        if (remote.Length == 0) remote = await Client.ReadRegistryAsync();
        Load(WebRequestData.Default with { Path = "/GetHslCommunication", Body = "{\"id\":41}" });
        await Execute(true);
        if (Output != "42") throw new InvalidOperationException("HTTP 模拟器未返回 42。");
    }

    [RelayCommand] private Task Send() => run(() => Execute(false));
    [RelayCommand] private void Cancel() => ongoing?.Cancel();
    private async Task Execute(bool demo)
    {
        var data = Draft();
        var link = Client;
        var target = link.Target.Address.GetLeftPart(UriPartial.Authority);
        var address = WebClientSession.RequestUri(link.Target, data);
        Preview = target + WebPrivacy.SafePath(address.PathAndQuery);
        if (!address.IsLoopback && data.Method is not ("GET" or "HEAD" or "OPTIONS"))
        {
            var signature = JsonSerializer.Serialize(data) + target + AuthType + Selection;
            if (pending != signature || Stopwatch.GetElapsedTime(pendingSince).TotalSeconds >= 8)
            {
                pending = signature;
                pendingSince = Stopwatch.GetTimestamp();
                log($"{data.Method} 可能修改远端状态，请核对 {target}，8 秒内再次请求以确认。");
                return;
            }
        }
        pending = null;
        bool record = !demo && !NoRecord;
        var start = DateTimeOffset.Now;
        var watch = Stopwatch.StartNew();
        response = null;
        Sending = true;
        HasResponse = Success = false;
        Status = "请求中";
        Output = Meta = "";
        ongoing = new();
        try
        {
            response = await link.ExecuteAsync(data, Identity, file, ongoing.Token);
            HasResponse = true;
            Success = response.Success;
            Status = $"{response.Status} {response.Reason}";
            Meta = $"{response.Bytes.Length:N0} B   ·   {response.Milliseconds:F1} ms";
            Render();
            Owner.Result = Output;
            Owner.HasError = !Success;
            log($"{data.Method}   {Status}   ·   {Meta}");
        }
        catch (OperationCanceledException) when (ongoing.IsCancellationRequested)
        {
            Status = "已取消";
            log("已取消 HTTP 请求。");
        }
        catch (Exception ex)
        {
            Status = ex is TimeoutException ? "超时" : "请求失败";
            Output = ex.Message;
            throw;
        }
        finally
        {
            ongoing.Dispose();
            ongoing = null;
            Sending = false;
            if (record)
            {
                try { Recent.Add(new(start, target, data, Status, watch.Elapsed.TotalMilliseconds)); }
                catch (Exception ex) { log("未写入 HTTP 历史 · " + ex.Message); }
            }
            Refresh(true);
        }
    }

    private void Render()
    {
        if (response == null) return;
        try { Output = Format == 4 ? response.Headers : response.Render(Format); }
        catch (Exception ex) { Output = response.Render(0); log("无法按所选格式解析，已显示文本 · " + ex.Message); }
    }

    [RelayCommand]
    private void ClearResponse()
    {
        response = null;
        HasResponse = Success = false;
        Output = Meta = "";
        Status = "等待请求";
    }
    public byte[]? Bytes => response?.Bytes;

    [ObservableProperty] private string search = "";
    [ObservableProperty] private HttpHistoryItem[] history = [];
    [ObservableProperty] private HttpHistoryItem? currentHistory;
    [ObservableProperty] private WebRequestData[] cached = [];
    [ObservableProperty] private WebRequestData? currentSaved;
    [ObservableProperty] private string historyCaption = "";
    partial void OnSearchChanged(string value) => FilterHistory();

    private void FilterHistory()
    {
        string term = Search.Trim();
        bool Match(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
        Cached = saved.Where(row => Match(row.Method + " " + row.Path)).ToArray();
        try
        {
            var items = Recent.Items;
            History = items.Where(x => Match($"{x.Method} {x.Address} {x.Path} {x.Status}")).ToArray();
            HistoryCaption = $"历史 {History.Length} / {items.Count}     ·     缓存 {Cached.Length}";
            historyVersion = Recent.Version;
        }
        catch (Exception ex) { HistoryCaption = ex.Message; }
    }

    [RelayCommand]
    private void Cache() => Edit(() =>
    {
        var data = WebPrivacy.Clean(Draft());
        if (string.IsNullOrWhiteSpace(data.Path)) throw new InvalidDataException("请先输入接口路径。");
        var list = saved.Where(a => a.Method != data.Method || a.Path != data.Path).Prepend(data).ToArray();
        if (list.Length > 100) throw new InvalidOperationException("每个连接最多缓存 100 个接口。");
        saved = list;
        FilterHistory();
        CurrentSaved = data;
        log("已缓存接口，可按 Ctrl+S 与连接一起保存。");
    });
    [RelayCommand]
    private void LoadSaved()
    {
        if (CurrentSaved != null) Edit(() => Load(CurrentSaved));
    }
    [RelayCommand]
    private void RemoveSaved()
    {
        if (CurrentSaved == null) return;
        saved = saved.Where(x => x != CurrentSaved).ToArray();
        CurrentSaved = null; FilterHistory();
    }
    [RelayCommand]
    private void LoadHistory()
    {
        if (CurrentHistory is not { } item) return;
        Edit(() =>
        {
            var address = new Uri(item.Address);
            if (client != null && !SameTarget(address))
                throw new InvalidOperationException("此记录属于另一个主机，请先关闭当前客户端。");
            if (client == null)
            {
                Owner.Host = address.Host; Owner.Port = address.Port.ToString(); Https = address.Scheme == "https";
            }
            Load(item.Request);
        });
    }

    private bool SameTarget(Uri address) => Client.Target.Address.GetLeftPart(UriPartial.Authority)
        .Equals(address.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private Task Resend() => run(async () =>
    {
        if (CurrentHistory is not { } item) return;
        if (client == null || !SameTarget(new Uri(item.Address)))
            throw new InvalidOperationException("请先启用与历史记录相同的目标。");
        Load(item.Request);
        await Execute(false);
    });

    [RelayCommand]
    private void RemoveHistory() => Edit(() =>
    {
        if (CurrentHistory == null) return;
        Recent.Remove(CurrentHistory);
        CurrentHistory = null;
        FilterHistory();
    });

    [ObservableProperty] private bool crossDomain = true;
    [ObservableProperty] private string apiPath = "/GetA";
    [ObservableProperty] private string apiContentType = "text/html";
    [ObservableProperty] private string apiBody = "<html><head><title>HslWebServer</title></head><body><p style=\"color:red\">这是一个测试的消息内容</p></body></html>";
    [ObservableProperty] private WebRoute[] routes = [];
    [ObservableProperty] private WebRoute? route;
    [ObservableProperty] private string deviceName = "PLC1";
    [ObservableProperty] private string[] devices = [];
    [ObservableProperty] private string? registered;
    [ObservableProperty] private string counters = "0 次调用";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RouteEditor), nameof(DeviceEditor))]
    private int serverEditor;
    public bool RouteEditor => ServerEditor == 0;
    public bool DeviceEditor => ServerEditor == 1;

    internal async Task StartServerAsync(int port)
    {
        Service.SetRoutes(Routes);
        await Task.Run(() => Service.Start(port, CrossDomain));
        Refresh(true);
    }
    internal async Task StopServerAsync()
    {
        await Task.Run(Service.Dispose);
        Refresh(true);
    }

    partial void OnRouteChanged(WebRoute? value)
    {
        if (value == null) return;
        ApiPath = value.Path; ApiContentType = value.ContentType; ApiBody = value.Body;
    }

    [RelayCommand]
    private void SetRoute(string method) => Edit(() =>
    {
        var item = new WebRoute(ApiPath.Trim(), method, ApiContentType.Trim(), ApiBody);
        Service.SetRoutes(Routes.Where(x => x.Path != item.Path).Append(item));
        Routes = Service.Routes;
        Route = item;
        log("已设置 " + item.Display);
    });
    [RelayCommand]
    private void RemoveRoute() => Edit(() =>
    {
        if (Route == null) return;
        Service.SetRoutes(Routes.Where(x => x != Route));
        Routes = Service.Routes;
        Route = null;
    });

    [RelayCommand]
    private void UseRoute() => Edit(() =>
    {
        if (Route == null) return;
        if (Owner.IsServerRunning && client == null) Owner.UseSimulatorAsClientCommand.Execute(null);
        Load(WebRequestData.Default with { Method = Route.Method, Path = Route.Path });
        log("接口已填入请求区，请核对主机和端口。");
    });

    [RelayCommand]
    private void AddDevice() => Edit(() =>
    {
        Service.AddDevice(DeviceName.Trim());
        Refresh(true);
        Registered = DeviceName.Trim();
        RemoteRegistry = false;
        log("已注册独立虚拟 PLC · " + Registered);
    });
    [RelayCommand]
    private void RemoveDevice() => Edit(() =>
    {
        if (Registered == null) return;
        Service.RemoveDevice(Registered);
        Registered = null;
        Refresh(true);
    });

    [ObservableProperty] private bool pause;
    [ObservableProperty] private string callFilter = "";
    [ObservableProperty] private bool showHeaders;
    [ObservableProperty] private bool showBody;
    [ObservableProperty] private WebCall[] calls = [];
    [ObservableProperty] private WebCall? currentCall;
    [ObservableProperty] private string details = "";

    partial void OnPauseChanged(bool value) { if (!value) Refresh(true); }
    partial void OnCallFilterChanged(string value) => FilterCalls();
    partial void OnShowBodyChanged(bool value) => ShowCall();
    partial void OnShowHeadersChanged(bool value) => ShowCall();
    partial void OnCurrentCallChanged(WebCall? value) => ShowCall();
    private void FilterCalls()
    {
        if (Pause) return;
        var previous = CurrentCall;
        bool follow = previous == Calls.FirstOrDefault();
        Calls = (state?.Calls ?? []).Where(x =>
            $"{x.Method} {x.Source} {x.Path}".Contains(CallFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        CurrentCall = !follow && previous != null && Calls.Contains(previous) ? previous : Calls.FirstOrDefault();
    }
    private void ShowCall()
    {
        if (CurrentCall is not { } entry) { Details = ""; return; }
        var text = new StringBuilder().AppendLine($"{entry.Method}  {entry.Path}     {entry.Elapsed}");
        if (ShowHeaders && entry.Headers.Length > 0) text.AppendLine(entry.Headers);
        if (ShowBody && entry.Body.Length > 0) text.AppendLine().AppendLine(entry.Body);
        if (ShowBody && entry.Response.Length > 0) text.AppendLine().AppendLine("响应").Append(entry.Response);
        Details = text.ToString();
    }
    [RelayCommand] private void ClearLog() { Service.Clear(); Pause = false; Refresh(true); }

    [ObservableProperty] private string rpcFilter = "";
    [ObservableProperty] private bool remoteRegistry;
    [ObservableProperty] private WebRpc[] registry = [];
    [ObservableProperty] private WebRpc? rpc;
    [ObservableProperty] private string rpcSummary = "";
    [ObservableProperty] private string rpcInfo = "";
    partial void OnRemoteRegistryChanged(bool value) => FilterRegistry();
    partial void OnRpcFilterChanged(string value) => FilterRegistry();
    partial void OnRpcChanged(WebRpc? value) => RpcInfo = value == null ? "" :
        $"{value.Method} /{value.Topic}\n{value.Signature}\n{value.Description}\n调用 {value.Count} 次    总计 {value.Total}    平均 {value.Average}\n\n{value.Example}";

    private void FilterRegistry()
    {
        string? selected = Rpc?.Topic;
        var source = RemoteRegistry ? remote : state?.Registry ?? [];
        Registry = source.Where(x => $"{x.Method} {x.Topic} {x.Signature} {x.Description}"
            .Contains(RpcFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Rpc = Registry.FirstOrDefault(x => x.Topic == selected) ?? Registry.FirstOrDefault();
        RpcSummary = $"{Registry.Length} / {source.Length}   ·   {source.Sum(x => x.Count):N0} 次调用";
    }
    [RelayCommand]
    private Task RefreshRegistry() => run(async () =>
    {
        if (RemoteRegistry) remote = await Client.ReadRegistryAsync(Identity);
        Refresh(true);
        FilterRegistry();
        log("已刷新 RPC 注册表 · " + RpcSummary);
    });

    [RelayCommand]
    private void UseRpc() => Edit(() =>
    {
        if (Rpc is not { } item) return;
        if (!RemoteRegistry && Owner.IsServerRunning && client == null) Owner.UseSimulatorAsClientCommand.Execute(null);
        var method = item.Method.ToUpperInvariant();
        Load(WebRequestData.Default with { Method = Methods.Contains(method) ? method : "POST", Path = "/" + item.Topic, Body = item.Example, Description = item.Description, Signature = item.Signature });
        log("已填入示例参数，请核对目标和参数后发送。");
    });

    public void Refresh(bool force = false)
    {
        if (SavedPage && (force || historyVersion != Recent.Version)) FilterHistory();
        if (Service.Snapshot(force ? -1 : version) is not { } result) return;
        state = result; version = state.Version;
        Counters = $"{result.Count:N0} 次调用   ·   {result.Devices.Length} 台设备";
        if (!Devices.SequenceEqual(result.Devices)) Devices = result.Devices;
        FilterCalls();
        if (!RemoteRegistry || force) FilterRegistry();
    }

    public HttpBookmark Snapshot()
    {
        var request = WebPrivacy.Clean(Draft());
        _ = WebClientSession.RequestUri(Endpoint(), request);
        return new(Https, Latin1, CrossDomain, NoRecord, request, saved, Routes, Tab, Format);
    }

    public void Restore(HttpBookmark prefs)
    {
        Https = prefs.Https; Latin1 = prefs.Latin1; CrossDomain = prefs.CrossDomain; NoRecord = prefs.NoRecord;
        if (prefs.Saved.Length > 100) throw new InvalidDataException("缓存接口过多。");
        foreach (var item in prefs.Saved) item.Validate();
        saved = prefs.Saved.Select(WebPrivacy.Clean).ToArray();
        Service.SetRoutes(prefs.Routes);
        Routes = Service.Routes;
        Route = Routes.FirstOrDefault();
        Load(WebPrivacy.Clean(prefs.Request));
        Tab = Math.Clamp(prefs.Tab, 0, 5);
        Format = Math.Clamp(prefs.Format, 0, 4);
    }

    private void BuildCode()
    {
        try
        {
            var source = WebPrivacy.Clean(Draft());
            var url = WebClientSession.RequestUri(Endpoint(), source).AbsoluteUri;
            static string Q(string value) => JsonSerializer.Serialize(value);
            StringBuilder buffer = new();
            buffer.AppendLine("using System;").AppendLine("using System.IO;").AppendLine("using System.Net.Http;")
                .AppendLine("using System.Text;").AppendLine("using System.Collections.Generic;").AppendLine();
            buffer.AppendLine("using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });");
            buffer.AppendLine($"client.Timeout = TimeSpan.FromMilliseconds({Endpoint().Timeout});");
            buffer.AppendLine($"using var request = new HttpRequestMessage(HttpMethod.{source.Method[0]}{source.Method[1..].ToLowerInvariant()}, {Q(url)});");
            if (source.Method != "GET")
            {
                if (source.Kind is WebBody.Raw or WebBody.None) buffer.AppendLine($"request.Content = new StringContent({Q(source.Body)}, Encoding.UTF8);");
                if (source.Kind == WebBody.Binary)
                    buffer.AppendLine("request.Content = new ByteArrayContent(await File.ReadAllBytesAsync(\"sample.bin\"));");
                if (source.Kind is WebBody.Raw or WebBody.Binary or WebBody.None && source.ContentType.Length > 0 && source.ContentType != "none")
                    buffer.AppendLine($"request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse({Q(source.ContentType)});");
                if (source.Kind == WebBody.Multipart)
                {
                    buffer.AppendLine("var form = new MultipartFormDataContent();");
                    foreach (var row in source.Fields.Where(x => x.Enabled))
                        buffer.AppendLine($"form.Add(new StringContent({Q(row.Value)}, Encoding.UTF8), {Q(row.Key)});");
                    buffer.AppendLine("request.Content = form;");
                }
                if (source.Kind == WebBody.UrlEncoded)
                {
                    buffer.AppendLine("request.Content = new FormUrlEncodedContent(new Dictionary<string,string>\n{");
                    foreach (var row in source.Fields.Where(x => x.Enabled))
                        buffer.AppendLine($"    [{Q(row.Key)}] = {Q(row.Value)},");
                    buffer.AppendLine("});");
                }
            }
            foreach (var row in source.Headers.Where(x => x.Enabled).GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => x.Last()))
            {
                var target = row.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) ? "request.Content?.Headers" : "request.Headers";
                buffer.AppendLine($"{target}.Remove({Q(row.Key)});");
                buffer.AppendLine($"{target}.Add({Q(row.Key)}, {Q(row.Value)});");
            }
            buffer.AppendLine("using var response = await client.SendAsync(request);");
            buffer.AppendLine(Latin1 ? "Console.WriteLine(Encoding.Latin1.GetString(await response.Content.ReadAsByteArrayAsync()));" :
                "Console.WriteLine(await response.Content.ReadAsStringAsync());");
            Code = buffer.ToString();
        }
        catch (Exception ex) { Code = "// " + ex.Message.ReplaceLineEndings(" "); }
    }
}
