using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Controls;
using System.Net;
using System.Net.Sockets;
using Avalonia.Threading;
using Xbr.Communication;
using Xbr.Studio;

internal static partial class StudioChecks
{
    // RunJobs only drains queued work. Enter the real platform event loop so the
    // dispatcher advances application timers even when no input arrives.
    private static void RunEventLoop(int ms)
    {
        var frame = new DispatcherFrame();
        var dispatcher = Dispatcher.UIThread;
        using var alarm = new Timer(_ => dispatcher.Post(() => frame.Continue = false), null, ms, Timeout.Infinite);
        dispatcher.PushFrame(frame);
    }

    private static void RunLong(int seconds)
    {
        if (seconds is < 5 or > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        var started = DateTimeOffset.UtcNow;
        var exeHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StudioWindow).Assembly.Location)));
        var sdkHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PlcClient).Assembly.Location)));
        var time = new Stopwatch();
        var samples = new List<object>();
        var windows = new[] { window, new StudioWindow(), new StudioWindow() };
        string[] ids = ["modbus-tcp", "s7", "mc-3e"];
        string report = Path.Combine(output, "studio-soak.json");
        string? error = null;
        int transitions = 0;
        double[] scales = [1, 1.25, 1.5, 2];
        StudioSession[] sessions = new StudioSession[3];
        long[] checkedScans = new long[3];
        double[] velocity = [1110, 1110, 1110];
        string? mismatch = null;
        void VerifyScan(int i, TextBlock field)
        {
            long round = ++checkedScans[i];
            velocity[i] += (1200 - velocity[i]) * .16;
            var speed = (int)Math.Round(velocity[i] + Math.Sin(round * .27) * 25 + Math.Cos(round * .83) * 7 + Math.Sin(round * .08) * 11);
            long[] expected = [1200, speed, 38 + (long)Math.Round(4 * Math.Sin(round * .13)), (760 + round / 4) % 32000];
            var lines = windows[i].ExportSnapshot().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (field.Text != round.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) || lines.Length != 5)
                mismatch ??= $"Missing UI result on {ids[i]}, round {round}";
            for (int j = 0; j < expected.Length && j + 1 < lines.Length; j++)
            {
                var values = lines[j + 1].Split(',');
                if (values.Length != 7 || values[4].Trim('"') != expected[j].ToString() || values[5] != "\"正常\"")
                    mismatch ??= $"Mismatch on {ids[i]}, point {j}, round {round}: {lines[j + 1]}";
            }
        }
        void Snapshot()
        {
            using var process = Process.GetCurrentProcess();
            var sample = new
            {
                seconds = Math.Round(time.Elapsed.TotalSeconds, 2), transitions,
                requests = sessions.Select(x => x.Requests).ToArray(),
                checkedScans = checkedScans.ToArray(),
                privateMiB = Math.Round(process.PrivateMemorySize64 / 1048576d, 2),
                heapMiB = Math.Round(GC.GetTotalMemory(false) / 1048576d, 2),
                cpuSeconds = Math.Round(process.TotalProcessorTime.TotalSeconds, 2), handles = process.HandleCount,
                threads = process.Threads.Count
            };
            samples.Add(sample);
            File.WriteAllText(report + ".tmp", JsonSerializer.Serialize(new { started, seconds, ids, sample }, json));
            File.Move(report + ".tmp", report + ".progress", true);
        }
        try
        {
            for (int i = 0; i < windows.Length; i++)
            {
                if (i != 0) windows[i].Show();
                windows[i].Width = 1136;
                windows[i].Height = 744;
                windows[i].SetDriver(XbrDrivers.Get(ids[i]));
                int index = i;
                var field = windows[i].FindControl<TextBlock>("ActiveRounds")!;
                field.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TextBlock.TextProperty && field.Text != "0") VerifyScan(index, field);
                };
                Complete(windows[i].StartAsync(true));
                sessions[i] = windows[i].Current ?? throw new Exception("Missing lab");
            }
            time.Start();
            long[] last = [0,0,0];
            while (time.Elapsed.TotalSeconds < seconds)
            {
                RunEventLoop(200);
                if (mismatch != null) throw new IOException(mismatch);
                if (time.Elapsed.TotalSeconds < transitions * 60) continue;
                for (int i = 0; i < windows.Length; i++)
                {
                    var w = windows[i];
                    var s = sessions[i];
                    if (!w.IsPolling || !s.Connected || s.Requests <= last[i] || !w.ExportSnapshot().Contains("1200") ||
                        w.ExportSnapshot().Contains("异常")) throw new IOException(ids[i] + " polling failure");
                    last[i] = s.Requests;
                    w.SetRenderScaling(scales[(transitions + i) % scales.Length]);
                    w.SwitchView((transitions + i) % 2 == 0 ? 1 : 2);
                    Pump(95);
                    w.SwitchView(0);
                    w.SelectRow(transitions % 4);
                    Pump(45);
                }
                transitions++;
                Snapshot();
            }
            time.Stop();
            foreach (var w in windows) if (w.IsPolling) Complete(w.TogglePollingAsync());
            Snapshot();
        }
        catch (Exception ex) { error = ex.ToString(); }
        finally
        {
            foreach (var w in windows) { Complete(w.StopAsync()); if (w != window) w.Close(); }
            Pump(150);
        }
        bool closed = windows.All(w => w.Current == null && !w.IsPolling && !w.Busy) && sessions.All(s => s == null || !s.Connected);
        long totalRequests = sessions.Sum(s => s?.Requests ?? 0);
        int reboundPorts = 0;
        foreach (var s in sessions.Where(s => s != null))
        {
            using var probe = new TcpListener(IPAddress.Loopback, s.Plan.Settings.Port);
            probe.Start();
            reboundPorts++;
        }
        error ??= mismatch;
        bool passed = error == null && closed && reboundPorts == 3 && time.Elapsed.TotalSeconds >= seconds &&
            checkedScans.Select((n, i) => n * 4 == sessions[i].Requests).All(v => v) && sessions.All(s =>
            s.Requests % 4 == 0 && s.Requests >= 4 * seconds * 1.6 && s.Sent == s.Received);
        File.WriteAllText(report, JsonSerializer.Serialize(new { passed, started, ended = DateTimeOffset.UtcNow, seconds,
            exeHash, sdkHash, ids, scales, transitions, totalRequests, checkedScans, reboundPorts, closed, error, samples }, json));
        if (!passed) throw new IOException("Studio soak failed. " + error);
        Console.WriteLine($"Studio soak passed: {transitions} rounds, {totalRequests} values, closed all sessions.");
    }
}
