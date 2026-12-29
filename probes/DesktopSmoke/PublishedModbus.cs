using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private sealed record UiTrace(string[] Values, string[] Requests, string[] Responses);

    private static UiTrace CaptureOriginal(int format)
    {
        var fixture = new Fixture("normal");
        try
        {
            var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
            var helper = Path.GetFullPath($"probes/ClassicCatalog/bin/{configuration}/net481/ClassicCatalog.exe");
            var start = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(helper)!,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                ArgumentList = { "--modbus", fixture.Port.ToString(), format.ToString() }
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException(helper);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            var timer = Stopwatch.StartNew();
            while (!process.HasExited && timer.Elapsed < TimeSpan.FromSeconds(60)) Pump(10);
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
                throw new TimeoutException("Original form timed out at " + errors.GetAwaiter().GetResult());
            }
            Check(process.ExitCode == 0, "Published form: " + errors.GetAwaiter().GetResult());
            var values = output.GetAwaiter().GetResult().Split('\n').Where(line => line.StartsWith("VALUE "))
                .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line[6..].Trim()))).ToArray();
            return new(values, fixture.Frames.ToArray(), fixture.Responses.ToArray());
        }
        finally { Await(fixture.DisposeAsync().AsTask()); }
    }

    private static UiTrace CaptureAvalonia(int format)
    {
        var fixture = new Fixture("normal");
        var vm = window.OpenDevice("FormModbus");
        List<string> values = [];
        try
        {
            vm.Host = "127.0.0.1";
            vm.Port = fixture.Port.ToString();
            vm.FormatIndex = format;
            Press("ConnectButton");
            Check(vm.IsConnected, vm.LastAction);
            foreach (var step in ModbusUiStep.ForFormat(format))
            {
                if (step.Type == "FC23")
                {
                    vm.SelectedTab = 6;
                    vm.SpecialReadAddress = vm.SpecialWriteAddress = step.Address;
                    vm.SpecialReadLength = step.Length.ToString();
                    vm.SpecialWriteHex = step.Value;
                    Press("SpecialButton");
                    values.Add(vm.Result);
                }
                else
                {
                    vm.DataType = step.Type;
                    vm.SeparateWriteAddress = step.Write;
                    if (step.Write) vm.WriteAddress = step.Address;
                    else vm.Address = step.Address;
                    vm.InputLength = step.Length.ToString();
                    vm.ReadEncoding = vm.WriteEncoding = vm.TextEncodings[step.EncodingIndex];
                    vm.WriteValue = step.Value;
                    Press(step.Write ? "WriteButton" : "ReadButton", step.Reject);
                    if (step.Reject)
                    {
                        values.Add("Rejected");
                        continue;
                    }
                    Check(!step.Write || vm.Result == "写入成功", vm.LastAction);
                    values.Add(step.Write ? "OK" : vm.Result);
                }
            }
            Press("DisconnectButton");
            Check(!vm.IsConnected, "Disconnect did not complete");
            return new(values.ToArray(), fixture.Frames.ToArray(), fixture.Responses.ToArray());

            void Press(string name, bool reject = false)
            {
                Pump(32);
                var button = Named(name);
                Check(button.IsEffectivelyEnabled, name + " disabled");
                button.BringIntoView();
                Click(button);
                WaitUntil(() => !vm.IsBusy, name + " busy");
                Check(vm.HasError == reject, vm.LastAction);
            }
        }
        finally
        {
            Await(window.CloseDocumentsAsync());
            Await(fixture.DisposeAsync().AsTask());
        }
    }

    private static void CheckPublished(bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        List<object> results = [];
        int failures = 0, frames = 0;
        static string Canonical(ModbusUiStep step, string value) =>
            step.Type == "String" ? value : value.Trim().Trim('[', ']').Replace(" ", "");
        foreach (var format in new[] { 2, 0, 1, 3 })
        {
            var expected = ModbusUiStep.ForFormat(format).ToArray();
            var original = CaptureOriginal(format);
            Console.WriteLine($"HslCommunicationDemo.exe · {format} · {original.Values.Length} clicks · {original.Requests.Length} requests");
            var current = CaptureAvalonia(format);
            var length = expected.Sum(step => step.Requests);
            Check(new[] { original, current }.All(side => side.Values.Length == expected.Length &&
                side.Requests.Length == length && side.Responses.Length == length),
                $"Count mismatch for format {format}, expected {length} wire frames, got {original.Requests.Length}/{current.Requests.Length}");
            int offset = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                var step = expected[i];
                var range = offset..(offset + step.Requests);
                object Evidence(UiTrace side) => new
                {
                    value = side.Values[i],
                    requests = side.Requests[range],
                    responses = side.Responses[range]
                };
                var same = Canonical(step, original.Values[i]) == Canonical(step, current.Values[i])
                    && original.Requests[range].SequenceEqual(current.Requests[range])
                    && original.Responses[range].SequenceEqual(current.Responses[range]);
                results.Add(new
                {
                    format,
                    step.Operation,
                    step.Address,
                    step.Length,
                    step.Value,
                    encoding = step.Type == "String" ? (int?)step.EncodingIndex : null,
                    published = Evidence(original),
                    avalonia = Evidence(current),
                    passed = same
                });
                if (!same)
                {
                    Console.Error.WriteLine($"Mismatch: {format} {step.Operation} {step.Address} {original.Values[i]} vs {current.Values[i]}");
                    failures++;
                }
                offset += step.Requests;
            }
            frames += offset;
        }
        var destination = baseline && failures == 0 ? "docs/baseline" : "artifacts";
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "published-modbus.json"), JsonSerializer.Serialize(new
        {
            passed = failures == 0,
            cases = results.Count,
            requestCount = frames,
            library = Xbr.Communication.PlcDrivers.LibraryVersion,
            source = "Published HslCommunicationDemo.exe FormModbus.PerformClick (net481) and Avalonia pointer clicks (net10). Isolated loopback fixtures.",
            normalization = "Omit MBAP transaction ID only. Compare displayed read values after removing time/address prefixes, array brackets and spaces. For writes check both success indicators.",
            results
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Published Modbus UI: {results.Count - failures}/{results.Count}, {frames} pairs of requests and responses.");
        Check(failures == 0, "Differences recorded in published-modbus.json");
    }
}
