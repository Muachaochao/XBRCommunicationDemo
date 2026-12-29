using Avalonia.Controls;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static string CheckUtility(MainViewModel vm)
    {
        if (vm.LogTool is { } log)
        {
            Check(vm.IsUtility && !vm.IsConnected && !vm.IsServerRunning && log.Source == "内存示例" &&
                log.Rows is [{Level:"INFO", Keyword:"Modbus TCP"}] && log.Rows[0].Text.Contains("1467"), "Offline HSL log demo " + vm.LastAction);
            return "HSL LogNetSingle in-memory sample and parse";
        }
        if (vm.Signals is { } signals)
        {
            Check(vm.IsUtility && !vm.IsConnected && !vm.IsServerRunning, "Signal demo must remain offline");
            if (signals.IsPid)
            {
                Check(signals.Pid.Ticks >= 80 && signals.Pid.Goal == 100 && signals.Running, "PID demo");
                return "Local PID with 80 steps, Kp 0.7 Ki 0.4 target 100";
            }
            Check(signals.Bands.Count == (signals.IsNoise ? 1 : 3) && signals.Bands.All(b =>
                b.Frame.Filtered.Length == (signals.IsNoise ? 1024 : 256) && b.Frame.Spectrum.Length == b.Frame.Samples.Length), "FFT demo");
            return signals.IsNoise ? "Local 1024-point FFT filter" : "Three 256-point FFTs and inverse filters";
        }
        Check(vm.IsUtility && !vm.IsConnected && !vm.IsServerRunning && vm.Utility != null, "Utility started a network session");
        var tool = vm.Utility!;
        if (tool.IsBytes)
        {
            Check(tool.Output == "78 56 34 12 FF FF FF FF 00 01 00 00", "Int32 demo " + tool.Output);
            return "Local Int32 array to DCBA bytes";
        }
        if (tool.IsChecksum)
        {
            Check(tool.Output.Contains("01 03 00 00 00 01 84 0A"), "Modbus CRC " + tool.Output);
            return "Local CRC16, 6-byte Modbus request plus 84 0A";
        }
        if (tool.IsRegex)
        {
            Check(tool.Summary.Contains("3 项") && tool.Output.Contains("127.0.0.1") && tool.Code.Contains("RegexOptions.None"), "IPv4 match");
            return "Local regex, three IPv4 matches and C# sample";
        }
        Check(tool.Output.StartsWith("ABC") && tool.Output.Contains("XYZ") && tool.Output.EndsWith("0000002"), "Sequence samples");
        return "Local ABC and XYZ sequence without using persistent counters";
    }

    private static void VerifyUtilities(WorkspaceViewModel shell)
    {
        var vm = window.OpenDevice("FormByteTransfer");
        Pump(210);
        var tool = vm.Utility!;
        Check(tool.OrderIndex == 3 && tool.Format == "Int32", "Original byte defaults lost");
        Await(vm.StartDemoAsync());
        CheckUtility(vm);
        Capture("byte-transform");
        Click(Named("ResultToInput"));
        Click(Named("ByteReverse"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(!vm.HasError && tool.Output == "[305419896,-1,256]", "Int32 round trip " + tool.Output);
        tool.Format = "ASCII"; tool.Input = "ABC"; tool.Reverse = true;
        Click(Named("ByteForward"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(tool.Output == "42 41 00 43", "Odd input not padded");
        var temp = Path.GetTempFileName();
        try
        {
            Await(tool.SaveFileAsync(temp));
            Check(File.ReadAllBytes(temp).SequenceEqual(new byte[] { 66, 65, 0, 67 }), "Binary save mismatch");
            tool.Format = "Base64";
            Await(tool.OpenFileAsync(temp, false));
            Check(tool.Output == "QkEAQw==", "Binary load mismatch");
            Await(tool.OpenFileAsync(temp, true));
            Check(tool.Output == Convert.ToHexString(System.Security.Cryptography.MD5.HashData(File.ReadAllBytes(temp))), "File checksum");
        }
        finally { File.Delete(temp); }
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormRegexTest");
        tool = vm.Utility!;
        Pump(180);
        Await(vm.StartDemoAsync());
        CheckUtility(vm);
        tool.Input = "D100 = 23.5\nD104 = 24.1";
        tool.Pattern = @"D(\d+) = ([\d.]+)";
        Check(tool.Sample == null, "Selection did not reset after editing a sample");
        tool.Replacement = "$1 → $2";
        Click(Named("RegexMatch"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(tool.Summary.Contains("2 项") && tool.Output.Contains("1 = 100"), tool.Summary);
        Capture("regex-matches");
        Click(Named("RegexReplace"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(tool.Output.Replace("\r", "") == "100 → 23.5\n104 → 24.1", tool.Output);
        window.Width = 1000; window.Height = 700;
        Pump(220);
        Check(Named("ToolOutput").Bounds.Height < 150, "Compact result did not resize");
        Capture("regex-small");
        window.Width = 1420; window.Height = 908;
        Pump(180);
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormCheck");
        tool = vm.Utility!;
        Pump(180);
        Click(Named("CalculateCheck"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        CheckUtility(vm);
        tool.CheckMode = 1;
        Click(Named("VerifyCheck"));
        WaitUntil(() => !vm.IsBusy, vm.LastAction);
        Check(tool.Summary.Contains("校验通过"), tool.Summary + " " + tool.Output);
        Capture("checksum");
        tool.CheckMode = 0;
        Check(tool.Input == "01 03 00 00 00 01", "Previous CRC input was lost");
        Await(window.CloseDocumentsAsync());
        vm = window.OpenDevice("FormSeqCreate");
        Pump(200);
        Await(vm.StartDemoAsync());
        CheckUtility(vm);
        Capture("order-generator");
        Await(window.CloseDocumentsAsync());
        Console.WriteLine("Local utilities UI checks passed.");
    }
}
