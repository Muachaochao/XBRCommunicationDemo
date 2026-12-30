using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xbr.Communication;

namespace Xbr.Studio;

public sealed partial class StudioWindow
{
    internal void SwitchView(int index)
    {
        view = index;
        PollTools.IsVisible = MonitorView.IsVisible = index == 0;
        FrameView.IsVisible = index == 1;
        CodeView.IsVisible = index == 2;
        MonitorTab.Classes.Set("active", index == 0);
        FramesTab.Classes.Set("active", index == 1);
        CodeTab.Classes.Set("active", index == 2);
        if (view == 1) RenderFrames(true);
        if (view == 2) RenderCode();
    }

    private void RenderFrames(bool force = false)
    {
        if (view != 1 || frozen && !force) return;
        if (!frozen && session != null) recent = session.Frames;
        var query = FrameFilter.Text?.Trim().Replace(" ", "") ?? "";
        var data = new StringBuilder();
        int shown = 0;
        foreach (var record in recent)
        {
            string direction = record.Direction == FrameDirection.Sent ? "TX" : "RX";
            if (!record.Hex.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !direction.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            shown++;
            data.Append($"{record.Timestamp.ToLocalTime():HH:mm:ss.fff}    {direction}    {record.Hex.Length / 2,4} B    ");
            for (int i = 0; i < record.Hex.Length; i += 2)
            {
                if (i > 0) data.Append(' ');
                data.Append(record.Hex, i, 2);
            }
            data.AppendLine();
        }
        FrameText.Text = data.ToString();
        FrameText.CaretIndex = data.Length;
        FrameHint.Text = $"显示 {shown} / {recent.Length} 帧，最多保留 500 帧。TX 为发送，RX 为接收。" +
            (frozen ? "已暂停显示，后台仍在记录。" : "");
    }

    internal static string Example(ConnectionPlan plan, PlcPoint point, bool local)
    {
        static string Quote(string value) => JsonSerializer.Serialize(value);
        var code = new StringBuilder("using System;\nusing Xbr.Communication;\n");
        if (!local && plan.Serial != null) code.AppendLine("using Xbr.Serial;\nusing System.IO.Ports;");
        code.AppendLine().AppendLine($"var driver = XbrDrivers.Get({Quote(plan.DriverId)});");
        if (local)
        {
            code.AppendLine("// 启动独立的本机模拟器，系统自动分配端口。");
            code.AppendLine("await using var lab = driver.StartLab();");
            code.AppendLine("lab.SetWords(0, 1200, 1110, 38, 760);");
            code.AppendLine("var settings = driver.Defaults with { Port = lab.Port };");
            code.AppendLine("await using var client = driver.Create(settings);");
        }
        else
        {
            var cfg = plan.Settings;
            code.AppendLine("// 运行前请核对现场连接信息。本示例只执行读取。");
            code.AppendLine("var settings = driver.Defaults with");
            code.AppendLine("{");
            if (plan.Serial == null) code.AppendLine($"    Host = {Quote(cfg.Host)}, Port = {cfg.Port},");
            code.AppendLine($"    Order = WordOrder.{cfg.Order}, TimeoutMs = {cfg.TimeoutMs},");
            if (plan.Driver.Addressing == DriverAddressing.RackSlot)
                code.AppendLine($"    Rack = {cfg.Rack}, Slot = {cfg.Slot},");
            if (plan.Driver.Addressing is DriverAddressing.Station or DriverAddressing.Nodes)
                code.AppendLine($"    Station = {cfg.Station},");
            if (plan.Driver.Addressing == DriverAddressing.Nodes)
                code.AppendLine($"    SourceNode = {cfg.SourceNode},");
            if (cfg.OneBased) code.AppendLine("    OneBased = true,");
            if (cfg.MultipleWrite) code.AppendLine("    MultipleWrite = true,");
            code.AppendLine("};");
            if (plan.Serial is { } port)
            {
                code.AppendLine($"var link = new SerialLink({Quote(port.PortName)}, {port.BaudRate}, {port.DataBits},");
                code.AppendLine($"    Parity.{port.Parity}, StopBits.{port.StopBits}, Handshake.{port.Handshake});");
                code.AppendLine("await using var client = driver.CreateStream(settings, link.OpenAsync);");
            }
            else code.AppendLine("await using var client = driver.Create(settings);");
        }
        code.AppendLine("await client.ConnectAsync();");
        code.AppendLine($"var value = await client.ReadTextAsync({Quote(point.Address)}, PlcDataType.{point.Type}, {point.Count});");
        code.AppendLine("Console.WriteLine(value);");
        code.AppendLine("await client.DisconnectAsync();");
        return code.ToString();
    }

    private void RenderCode()
    {
        try
        {
            var plan = session?.Plan ?? ReadPlan();
            var local = session?.IsLocal == true;
            CodeCaption.Text = local ? "C#   ·   本机模拟器与客户端" : "C#   ·   设备只读示例";
            CodeText.Text = Example(plan, EditorPoint(), local);
            CodeHelp.Text = $"项目目标 .NET 8 或更高版本    ·    安装 Xbr.Sdk {VersionText}" +
                (plan.Serial != null ? $" 和 Xbr.Serial {VersionText}" : "");
            CopyCode.IsEnabled = true;
        }
        catch (Exception ex)
        {
            CodeText.Text = ex.Message;
            CopyCode.IsEnabled = false;
            CodeHelp.Text = "请返回数据监控核对连接和地址参数。";
        }
    }

    internal async Task SelfCheckAsync(string output)
    {
        var watch = Stopwatch.StartNew();
        var file = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            await StartAsync(true);
            if (session is not { IsLocal: true, Connected: true } local || Samples == 0)
                throw new InvalidOperationException("Local session failed. " + Notice.Text);
            await TogglePollingAsync();
            if (polling) throw new InvalidOperationException("Polling did not pause.");
            WriteValue.Text = "-123";
            await RequestWriteAsync();
            await ReadOnceAsync();
            bool value = rows[0].Reading?.Value == "-123";
            int port = local.Plan.Settings.Port;
            SwitchView(1);
            bool frames = FrameText.Text?.Contains("TX") == true && FrameText.Text.Contains("RX");
            SwitchView(2);
            bool example = CodeText.Text?.Contains("XbrDrivers.Get") == true;
            await StopAsync();
            using var probe = new TcpListener(IPAddress.Loopback, port);
            probe.Start();
            bool passed = value && frames && example && !local.Connected && !polling &&
                local.Requests >= 7 && local.Sent == local.Received;
            var loaded = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name).Order().ToArray();
            var sdkHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PlcClient).Assembly.Location)));
            var result = new
            {
                passed, sdkHash, loaded, runtime = Environment.Version.ToString(), os = Environment.OSVersion.VersionString,
                value, frames, example, requests = local.Requests, local.Sent, local.Received,
                disconnected = !local.Connected, reboundPort = port, elapsedMs = watch.Elapsed.TotalMilliseconds
            };
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            Environment.ExitCode = passed ? 0 : 1;
        }
        catch (Exception error)
        {
            Environment.ExitCode = 1;
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { passed = false, error = error.ToString() }));
        }
        finally { await StopAsync(); Close(); }
    }
}
