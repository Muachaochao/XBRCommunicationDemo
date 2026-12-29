using System.Diagnostics;
using System.Text;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckPublishedDefaults(bool baseline)
    {
        var start = ClassicStart();
        start.ArgumentList.Add("--defaults");
        var expected = new Dictionary<string, string[]>();
        foreach (var driver in PlcDrivers.All)
        {
            var vm = new MainViewModel(DeviceCatalog.Pages[driver.Form]);
            try
            {
                var serial = driver.IsSerial;
                var flags = (driver.Udp ? "U" : serial ? "C" : "T") + (driver.HasStation ? "S" : "");
                start.ArgumentList.Add(driver.Form + ":" + flags);
                expected[driver.Form] = [driver.Form=="FormSiemensMPI"?"-":vm.Port,driver.HasStation?vm.Station:"-",serial?vm.BaudRate:"-",
                    serial?vm.SerialDataBits:"-",serial?vm.StopBitsOptions[vm.StopBitsIndex]:"-",
                    serial&&driver.Form!="FormSiemensMPI"?vm.ParityOptions[vm.ParityIndex].Split(' ').Last():"-"];
                if (driver.HasStation) Check(vm.HasStation && vm.ServerStation == vm.Station, driver.Form + " station");
            }
            finally { Await(vm.CloseAsync()); }
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException(start.FileName);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(90000))
        {
            process.Kill();
            throw new TimeoutException("Reading published device defaults");
        }
        var log = errors.GetAwaiter().GetResult();
        Check(process.ExitCode == 0, "Published defaults: " + string.Join("\n", log.Split('\n').Where(l => !l.StartsWith("libpng"))));
        var original = output.GetAwaiter().GetResult().Split('\n').Where(line => line.StartsWith("DEFAULT "))
            .Select(line => line[8..].Trim().Split('\t')).ToDictionary(p => p[0], p => p[1..]);
        Check(original.Keys.ToHashSet().SetEquals(expected.Keys), "Incomplete list of original forms");
        var lines = new List<string> { "Form\tPort\tStation/Frame/Unit\tBaud\tData bits\tStop bits\tParity\tCompared with EXE" };
        int errorsCount = 0, checks = 0;
        foreach (var (key, value) in expected)
        {
            var published = original[key];
            var same = value.SequenceEqual(published);
            checks += published.Count(v => v != "-");
            lines.Add($"{key}\t{string.Join('\t', published)}\t{(same ? "PASS" : "FAIL")}");
            if (same) continue;
            errorsCount++;
            Console.Error.WriteLine($"{key}: {string.Join(" ", published)} vs {string.Join(" ", value)}");
        }
        var root = baseline && errorsCount == 0 ? "docs/baseline" : "artifacts";
        Directory.CreateDirectory(root);
        File.WriteAllLines(Path.Combine(root, "published-defaults.tsv"), lines, new UTF8Encoding(false));
        Check(errorsCount == 0, $"Different defaults: {errorsCount}/{expected.Count}");
        Console.WriteLine($"Published defaults: {expected.Count} forms, {checks} settings match.");
    }
}
