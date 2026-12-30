using System.Globalization;
using System.Text;
using System.Text.Json;
using Xbr.Communication;

namespace Xbr.Cli;

internal static class Program
{
    private const string Usage = """
        XBR · 工业通信命令行
        Xbr.Cli list
        Xbr.Cli demo  [驱动 ID | all] [--trace]
        Xbr.Cli serve [驱动 ID] [--port 0] [--seconds 0] [--readonly]
        Xbr.Cli read  <驱动 ID> <主机> <端口> <地址> [类型] [数量] [选项]
        Xbr.Cli watch <驱动 ID> <主机> <端口> <地址> [类型] [数量] [--ms 500] [--rounds 0] [选项]

        选项    --station 1   --source 1   --rack 0   --slot 1   --timeout 3000
                --order ABCD|BADC|CDAB|DCBA   --one-based   --trace   --json
        类型    Int16  UInt16  Int32  UInt32  Int64  UInt64  Float  Double  Bool  String  Hex
        示例    Xbr.Cli demo s7 --trace
                Xbr.Cli read modbus-tcp 127.0.0.1 1502 100 Int16 4
        demo 只写入临时本机服务。serve 仅监听 127.0.0.1。read 和 watch 不发送写命令。
        """;

    private sealed class Arguments
    {
        readonly List<string> positional = [];
        readonly Dictionary<string, string> flags = new(StringComparer.OrdinalIgnoreCase);

        public Arguments(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                var s = args[i];
                if (!s.StartsWith("--", StringComparison.Ordinal))
                {
                    positional.Add(s);
                    continue;
                }
                var option = s.ToLowerInvariant();
                var value = option is "--trace" or "--json" or "--readonly" or "--one-based" ? "1" :
                    ++i < args.Length ? args[i] : throw new ArgumentException($"缺少参数 {option} 的值。");
                if (!flags.TryAdd(option, value)) throw new ArgumentException($"重复的参数 {option}。");
            }
        }

        public int Count => positional.Count;
        public string At(int i, string fallback = "") => i < positional.Count ? positional[i] : fallback;
        public bool Has(string key) => flags.ContainsKey("--" + key);
        public string Get(string key, string fallback) => flags.GetValueOrDefault("--" + key, fallback);
        public int Number(string key, int fallback, int min = 0, int max = 255)
            => Integer(Get(key, fallback.ToString(CultureInfo.InvariantCulture)), min, max);
        public void Validate(int min, int max, params string[] allowed)
        {
            if (Count < min || Count > max) throw new ArgumentException("参数数量有误。请运行 Xbr.Cli help 查看用法。");
            foreach (string key in flags.Keys)
                if (key != "--json" && !allowed.Contains(key[2..])) throw new ArgumentException($"命令不支持 {key}。");
        }
    }

    private static int Integer(string s, int min, int max) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
        ? n : throw new ArgumentException($"数值 {s} 超出有效范围 {min}–{max}。");

    private static T Choice<T>(string value) where T : struct, Enum =>
        Enum.TryParse(value, true, out T result) && Enum.IsDefined(result) && value.Equals(result.ToString(), StringComparison.OrdinalIgnoreCase)
            ? result : throw new ArgumentException($"无效选项 {value}。");

    private static void Trace(Arguments a, PlcClient client)
    {
        if (a.Has("trace"))
            client.Frame += frame => Console.Error.WriteLine($"{frame.Timestamp:HH:mm:ss.fff} {(frame.Direction == FrameDirection.Sent ? "TX" : "RX")} {frame.Hex}");
    }

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Console.WriteLine(Usage); return 0; }
            var a = new Arguments(args);
            var token = stop.Token;
            void Print(string text, object data) => Console.WriteLine(a.Has("json") ? JsonSerializer.Serialize(data) : text);
            var id = a.At(1, "modbus-tcp");
            switch (a.At(0).ToLowerInvariant())
            {
                case "list":
                    a.Validate(1, 1);
                    foreach (var d in XbrDrivers.All)
                        Print($"{d.Id,-21} {d.Name,-23} {d.Transport,-14} {d.Defaults.Port,5}   {d.Examples[0]}",
                            new { d.Id, d.Name, d.Family, transport = d.Transport.ToString(), d.Defaults.Port, d.Examples });
                    return 0;
                case "demo":
                    a.Validate(1, 2, "trace");
                    foreach (var d in id == "all" ? XbrDrivers.All : new[] { XbrDrivers.Get(id) })
                    {
                        await using var lab = d.StartLab();
                        lab.SetWords(0, 1200, 240, 85, 42);
                        await using var client = d.Create(d.Defaults with { Port = lab.Port });
                        Trace(a, client);
                        await client.ConnectAsync(token);
                        var address = d.Examples[0];
                        var before = await client.ReadInt16Async(address, token);
                        await client.WriteInt16Async(address, -123, token);
                        var after = await client.ReadInt16Async(address, token);
                        await client.DisconnectAsync();
                        if (before != 1200 || after != -123 || client.IsConnected || lab.RequestCount != 3) throw new IOException($"{d.Id} 本机回读失败。");
                        Print($"OK   {d.Id,-21} 127.0.0.1:{lab.Port}   {address}   {before} → {after}   3 次请求   已断开",
                            new { d.Id, address, before, after, lab.RequestCount, connected = client.IsConnected });
                    }
                    return 0;
                case "serve":
                {
                    a.Validate(1, 2, "port", "seconds", "readonly");
                    var d = XbrDrivers.Get(id);
                    var seconds = a.Number("seconds", 0, 0, 86400);
                    await using var lab = d.StartLab(a.Number("port", 0, 0, 65535));
                    lab.SetWords(0, 1200, 240, 85, 42);
                    lab.SetReadOnly(a.Has("readonly"));
                    Print($"{d.Name}   127.0.0.1:{lab.Port}   {d.Examples[0]} = 1200   Ctrl+C 停止",
                        new { d.Id, host = "127.0.0.1", lab.Port, address = d.Examples[0], readOnly = a.Has("readonly") });
                    await Task.Delay(seconds == 0 ? Timeout.Infinite : seconds * 1000, token);
                    return 0;
                }
                case "read":
                case "watch":
                {
                    a.Validate(5, 7, "trace", "ms", "rounds", "order", "station", "source", "rack", "slot", "one-based", "timeout");
                    bool watch = a.At(0).Equals("watch", StringComparison.OrdinalIgnoreCase);
                    if (!watch && (a.Has("ms") || a.Has("rounds"))) throw new ArgumentException("只有 watch 支持 --ms 和 --rounds。");
                    var d = XbrDrivers.Get(id);
                    var cfg = d.Defaults;
                    if (a.Has("station") && d.Addressing is not (DriverAddressing.Station or DriverAddressing.Nodes) ||
                        a.Has("source") && d.Addressing != DriverAddressing.Nodes ||
                        (a.Has("slot") || a.Has("rack")) && d.Addressing != DriverAddressing.RackSlot ||
                        a.Has("one-based") && d.Family != "Modbus") throw new ArgumentException("该驱动不支持选定的地址参数。");
                    var settings = cfg with
                    {
                        Host = a.At(2), Port = Integer(a.At(3), 1, 65535),
                        Station = (byte)a.Number("station", cfg.Station), SourceNode = (byte)a.Number("source", cfg.SourceNode),
                        Rack = (byte)a.Number("rack", cfg.Rack), Slot = (byte)a.Number("slot", cfg.Slot),
                        Order = Choice<WordOrder>(a.Get("order", cfg.Order.ToString())), OneBased = a.Has("one-based"),
                        TimeoutMs = a.Number("timeout", cfg.TimeoutMs, 10, 600000)
                    };
                    var type = Choice<PlcDataType>(a.At(5, "Int16"));
                    var address = a.At(4);
                    int count = Integer(a.At(6, "1"), 1, 65536);
                    int rounds = watch ? a.Number("rounds", 0, 0, int.MaxValue) : 1;
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(a.Number("ms", 500, 20, 600000)));
                    await using var client = d.Create(settings);
                    Trace(a, client);
                    await client.ConnectAsync(token);
                    for (long i = 1; !token.IsCancellationRequested; i++)
                    {
                        var value = await client.ReadTextAsync(address, type, count, cancellationToken: token);
                        var time = DateTimeOffset.UtcNow;
                        Print($"{time:O}   {address}   {value}", new { time, id, address, type = type.ToString(), count, value });
                        if (i == rounds || !await timer.WaitForNextTickAsync(token)) break;
                    }
                    return 0;
                }
                default: throw new ArgumentException("未知命令。请运行 Xbr.Cli help 查看用法。");
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        catch (Exception e) { Console.Error.WriteLine($"XBR   {e.Message}"); return 1; }
        finally { Console.CancelKeyPress -= onCancel; }
    }
}
