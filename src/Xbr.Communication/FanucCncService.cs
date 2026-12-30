using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using HslCommunication;
using HslCommunication.CNC.Fanuc;
using HslCommunication.Core.Device;

namespace Xbr.Communication;

public sealed record CncOperation(string Name, string Method, Func<FanucSeries0i, OperateResult> Read);
public sealed record CncTestResult(string Method, string Node, bool Success, string Message);

// The published demo (13.0.4) adds public FanucCncServer classes not present in the 13.0.0 source.
// Access only their documented public node and server operations. Older installations retain the CNC client.
public sealed class FanucCncService
{
    static FanucCncService() => System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

    private sealed record ServerApi(Type Server, Type Node, MethodInfo Defaults, MethodInfo Import, MethodInfo Export,
        MethodInfo SetNodes, MethodInfo Compile, PropertyInfo Error, PropertyInfo Matched, PropertyInfo Description);
    private static readonly Lazy<ServerApi?> library = new(LoadLibrary);
    public static bool Available => library.Value != null;
    private static ServerApi Api => library.Value ?? throw new NotSupportedException("本机发布包没有提供 FANUC 0i 模拟服务。");
    private readonly SemaphoreSlim gate = new(1, 1);
    private DeviceServer? server;
    private FanucSeries0i? client;
    public int Port { get; private set; }
    public event Action<string>? Message;

    private static ServerApi? LoadLibrary()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Classic", "HslCommunicationDemo.exe");
        if (!File.Exists(file)) return null;
        try
        {
            var assembly = Assembly.LoadFrom(file);
            var host = assembly.GetType("HslCommunicationDemo.FanucCncServer");
            var node = assembly.GetType("HslCommunicationDemo.FanucCncNode");
            var defaults = assembly.GetType("HslCommunicationDemo.FanucCncDefaultNodes");
            if (host == null || !typeof(DeviceServer).IsAssignableFrom(host) || node == null || defaults == null) return null;
            if (defaults.GetMethod("Create") is not { } create || node.GetMethod("FromXml") is not { } import ||
                node.GetMethod("ToXml") is not { } export || host.GetMethod("SetNodes") is not { } set ||
                node.GetMethod("Compile") is not { } compile || node.GetProperty("CompileError") is not { } error ||
                host.GetProperty("LastMatchedNode") is not { } last || host.GetProperty("LastRequestDescription") is not { } description) return null;
            return new(host, node, create, import, export, set, compile, error, last, description);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException or TypeLoadException)
        {
            return null;
        }
    }

    public static IReadOnlyList<CncOperation> Reads { get; } =
    [
        new("系统信息", "ReadSysInfo", c => c.ReadSysInfo()),
        new("系统报警", "ReadSystemAlarm", c => c.ReadSystemAlarm()),
        new("系统状态", "ReadSysStatusInfo", c => c.ReadSysStatusInfo()),
        new("全部坐标", "ReadSysAllCoors", c => c.ReadSysAllCoors()),
        new("当前程序", "ReadSystemProgramCurrent", c => c.ReadSystemProgramCurrent()),
        new("程序号", "ReadProgramNumber", c => c.ReadProgramNumber()),
        new("系统语言", "ReadLanguage", c => c.ReadLanguage()),
        new("主轴转速与进给", "ReadSpindleSpeedAndFeedRate", c => c.ReadSpindleSpeedAndFeedRate()),
        new("各轴负载", "ReadFanucAxisLoad", c => c.ReadFanucAxisLoad()),
        new("主轴负载", "ReadSpindleLoad", c => c.ReadSpindleLoad()),
        new("操作员消息", "ReadOperatorMessage", c => c.ReadOperatorMessage()),
        new("刀具补偿", "ReadCutterInfos", c => c.ReadCutterInfos()),
        new("运行时间", "ReadTimeData(1)", c => c.ReadTimeData(1)),
        new("当前工作目录", "ReadCurrentForegroundDir", c => c.ReadCurrentForegroundDir()),
        new("当前刀具组", "ReadUseToolGroupId", c => c.ReadUseToolGroupId()),
        new("程序清单", "ReadProgramList", c => c.ReadProgramList()),
        new("参数 6711", "ReadParameterData(6711)", c => c.ReadParameterData(6711)),
        new("参数 6712", "ReadParameterData(6712)", c => c.ReadParameterData(6712)),
        new("参数 6713", "ReadParameterData(6713)", c => c.ReadParameterData(6713)),
        new("参数 3281", "ReadParameterData(3281)", c => c.ReadParameterData(3281))
    ];

    public static XElement Defaults()
    {
        var nodes = (IEnumerable)Api.Defaults.Invoke(null, null)!;
        return new XElement("FanucNodes", nodes.Cast<object>().Select(ExportNode));
    }
    private static XElement ExportNode(object node) => (XElement)Api.Export.Invoke(node, null)!;

    private static Array ImportNodes(XElement xml)
    {
        var root = xml.DescendantsAndSelf("FanucNodes").FirstOrDefault() ?? throw new FormatException("缺少 FanucNodes。");
        var rows = root.Elements("Node").ToArray();
        if (rows.Length is < 1 or > 1000) throw new ArgumentException("节点数量应为 1–1000 个。");
        var list = Array.CreateInstance(Api.Node, rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var name = (string?)row.Attribute("name") ?? "";
            if (string.IsNullOrWhiteSpace(name)) throw new FormatException($"第 {i + 1} 行缺少节点名称。");
            if ((int?)row.Attribute("delay") is < 0 or > 60000) throw new FormatException($"{name} 的帧间隔应为 0–60000 ms。");
            var item = Api.Import.Invoke(null, [row])!;
            if (((bool?)row.Attribute("enabled") ?? true) && !(bool)Api.Compile.Invoke(item, null)!)
                throw new FormatException($"{name} · {Api.Error.GetValue(item)}");
            list.SetValue(item, i);
        }
        return list;
    }

    public static void Validate(XElement table) => ImportNodes(table);
    public Task ApplyAsync(XElement table) => gate.LockAsync(() => Task.Run(() =>
    {
        var rows = ImportNodes(table);
        var active = server ?? throw new InvalidOperationException("请先启动模拟服务。");
        Api.SetNodes.Invoke(active, [rows]);
        Message?.Invoke($"已应用 {rows.Length} 个节点");
    }));

    public Task StartAsync(int port, XElement table) => gate.LockAsync(() => Task.Run(() =>
    {
        if (server != null) throw new InvalidOperationException("模拟服务已启动。");
        if (port is < 1 or > 65535) throw new ArgumentException("端口应在 1–65535 范围内。");
        var rows = ImportNodes(table);
        var next = (DeviceServer)Activator.CreateInstance(Api.Server)!;
        try
        {
            next.LocalAddress = IPAddress.Loopback;
            Api.SetNodes.Invoke(next, [rows]);
            next.OnDataReceived += (_, _, _) =>
            {
                var description = Api.Description.GetValue(next) as string;
                Message?.Invoke($"{Matched(next)} · {description}");
            };
            next.ServerStart(port, true);
            server = next;
            Port = port;
            Message?.Invoke($"FANUC 0i · 已启动本机服务 · 127.0.0.1:{Port} · {rows.Length} 个节点");
        }
        catch { next.Dispose(); throw; }
    }));

    private static string Matched(DeviceServer host) => Api.Matched.GetValue(host) is { } last
        ? (string?)ExportNode(last).Attribute("name") ?? "" : "未匹配";

    public Task StopAsync() => gate.ReleaseResourceAsync(() => server != null, () =>
    {
        var prior = server;
        server = null;
        Port = 0;
        try { prior?.ServerClose(); }
        finally { prior?.Dispose(); }
    });

    private static FanucSeries0i Open(string host, int port, int connectTimeout, int receiveTimeout)
    {
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 || connectTimeout <= 0 || receiveTimeout <= 0)
            throw new ArgumentException("主机、端口或超时参数无效。");
        var next = new FanucSeries0i(host, port) { ConnectTimeOut = connectTimeout, ReceiveTimeOut = receiveTimeout };
        try { DeviceValues.Check(next.ConnectServer()); return next; }
        catch { next.ConnectClose(); throw; }
    }
    public Task ConnectAsync(string host, int port, int connectTimeout, int receiveTimeout) => gate.LockAsync(() => Task.Run(() =>
    {
        client?.ConnectClose();
        client = null;
        client = Open(host, port, connectTimeout, receiveTimeout);
    }));
    public Task DisconnectAsync() => gate.ReleaseResourceAsync(() => client != null, () => { client?.ConnectClose(); client = null; });
    public Task<string> ReadAsync(int index) => gate.LockAsync(() => Task.Run(() =>
    {
        var result = Reads[index].Read(client ?? throw new InvalidOperationException("请先连接设备。"));
        DeviceValues.Check(result);
        var values = result.GetType().GetProperties().Where(p => p.Name.StartsWith("Content", StringComparison.Ordinal))
            .Select(p => p.GetValue(result)).ToArray();
        var value = values.Length == 1 ? values[0] : values;
        if (value is string text) return text;
        return JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true });
    }));

    public Task<IReadOnlyList<CncTestResult>> SelfTestAsync(CancellationToken token = default) =>
        gate.LockAsync(() => Task.Run<IReadOnlyList<CncTestResult>>(() =>
        {
            var host = server ?? throw new InvalidOperationException("请先启动本机服务。");
            var self = Open("127.0.0.1", Port, 3000, 3000);
            var rows = new List<CncTestResult>();
            try
            {
                foreach (var operation in Reads)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var response = operation.Read(self);
                        rows.Add(new(operation.Method, Matched(host), response.IsSuccess, response.Message ?? ""));
                    }
                    catch (Exception error) { rows.Add(new(operation.Method, Matched(host), false, error.Message)); }
                }
                return rows;
            }
            finally { self.ConnectClose(); }
        }, token));
}
