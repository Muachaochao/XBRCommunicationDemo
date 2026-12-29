using System.Diagnostics;
using HslCommunication;
using HslCommunication.Core.Net;
using HslCommunication.Profinet.Keyence;

namespace Xbr.Communication;

public enum ReaderAction
{
    Custom, Scan, Reset, LightOn, LightOff, Version, CommandState, ErrorState, Record, Lock, Unlock
}

public sealed record ReaderField(string Name, string Value);
public sealed record ReaderResult(string Operation, string Display, ReaderField[] Fields, string Example, double Milliseconds);

public sealed class ReaderService
{
    public static string? Title(string form) => form switch
    {
        "FormKeyenceSR2000" => "基恩士 SR2000 读码器",
        "FormKeyenceDLEN1" => "基恩士 DL-EN1 传感器",
        _ => null
    };

    private readonly SemaphoreSlim gate = new(1, 1);
    private NetworkDoubleBase? client;
    public ClientTraffic Traffic { get; } = new();
    public ReaderSimulator Simulator { get; } = new();

    public Task ConnectAsync(bool sensor, string host, int port, int connectTimeout, int receiveTimeout) =>
        gate.LockAsync(() => Task.Run(() =>
        {
            if (client != null) throw new InvalidOperationException("请先断开当前读码设备。");
            if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 || connectTimeout is < 1 or > 120000 || receiveTimeout is < 1 or > 120000)
                throw new ArgumentException("检查设备地址、端口和超时，超时范围为 1 至 120000 ms。");
            NetworkDoubleBase next = sensor ? new KeyenceDLEN1(host, port) : new KeyenceSR2000SeriesTcp(host, port);
            next.ConnectTimeOut = connectTimeout;
            next.ReceiveTimeOut = receiveTimeout;
            try
            {
                DeviceValues.Check(next.ConnectServer());
                Traffic.Start(next);
                client = next;
            }
            catch { Traffic.Detach(); next.ConnectClose(); throw; }
        }));

    public Task DisconnectAsync() => gate.LockAsync(() => Task.Run(() =>
    {
        var previous = client;
        client = null;
        Traffic.Change(false, null);
        previous?.ConnectClose();
    }));

    private static string Quoted(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    public Task<ReaderResult> ExecuteAsync(ReaderAction action, string input = "") => gate.LockAsync(() => Task.Run(() =>
    {
        if (client == null) throw new InvalidOperationException("请先连接设备。");
        if (action == ReaderAction.Custom && (string.IsNullOrWhiteSpace(input) || input.Length > 1024 ||
            input.Any(c => c is < ' ' or > '~')))
            throw new ArgumentException("请填写一行可打印的 ASCII 命令，最多 1024 个字符，不含结束符。");

        var time = Stopwatch.StartNew();
        if (client is KeyenceDLEN1 dl)
        {
            if (action != ReaderAction.Custom) throw new InvalidOperationException("DL-EN1 使用自定义命令。");
            var tokens = input.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) throw new ArgumentException("请填写传感器命令。");
            var result = dl.ReadByCommand(tokens);
            DeviceValues.Check(result);
            string[] names = ["ID", "数据编号", "数据"];
            var rows = result.Content.Select((v, i) =>
                new ReaderField(tokens[0] == "SR" && result.Content.Length == 3 ? names[i] : $"字段 {i + 1}", v)).ToArray();
            var command = string.Join(", ", tokens.Select(Quoted));
            return new ReaderResult(string.Join(',', tokens), string.Join(Environment.NewLine, result.Content), rows,
                $"var result = keyence.ReadByCommand(new[] {{ {command} }});", time.Elapsed.TotalMilliseconds);
        }

        var sr = (KeyenceSR2000SeriesTcp)client;
        ReaderResult Read(string op, string call, OperateResult result)
        {
            DeviceValues.Check(result);
            var display = result is OperateResult<string> text ? text.Content : "成功";
            if (result is OperateResult<int[]> record)
            {
                string[] names = ["成功次数", "失败次数", "ERROR 次数", "稳定次数", "时机输入次数"];
                var fields = record.Content.Select((v, i) => new ReaderField(i < names.Length ? names[i] : $"字段 {i + 1}", v.ToString())).ToArray();
                return new(op, string.Join(", ", record.Content), fields, $"var result = keyence.{call};", time.Elapsed.TotalMilliseconds);
            }
            return new(op, display, [new ReaderField("返回值", display)], $"var result = keyence.{call};", time.Elapsed.TotalMilliseconds);
        }
        return action switch
        {
            ReaderAction.Custom => Read(input, $"ReadCustomer({Quoted(input)})", sr.ReadCustomer(input)),
            ReaderAction.Scan => Read("读条码", "ReadBarcode()", sr.ReadBarcode()),
            ReaderAction.Version => Read("版本", "ReadVersion()", sr.ReadVersion()),
            ReaderAction.CommandState => Read("命令状态", "ReadCommandState()", sr.ReadCommandState()),
            ReaderAction.ErrorState => Read("错误状态", "ReadErrorState()", sr.ReadErrorState()),
            ReaderAction.Record => Read("扫码记录", "ReadRecord()", sr.ReadRecord()),
            ReaderAction.LightOn => Read("打开指示灯", "OpenIndicator()", sr.OpenIndicator()),
            ReaderAction.LightOff => Read("关闭指示灯", "CloseIndicator()", sr.CloseIndicator()),
            ReaderAction.Reset => Read("复位", "Reset()", sr.Reset()),
            ReaderAction.Lock => Read("锁定", "Lock()", sr.Lock()),
            ReaderAction.Unlock => Read("解锁", "UnLock()", sr.UnLock()),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }));
}
