using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private sealed record UiTrace(string[] Values, string[] Requests, string[] Responses, string[]? Presets = null);

    private static ProcessStartInfo ClassicStart()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var helper = Path.GetFullPath($"probes/ClassicCatalog/bin/{configuration}/net481/ClassicCatalog.exe");
        return new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(helper)!,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
    }

    private static UiTrace CaptureOriginal(int format, string target = "FormModbus", int port = 0, bool display = false, bool timed = false, bool electrical = false, bool preferences = false)
    {
        var fixture = port == 0 && target is not ("FormLogRender" or "FormLogNet" or "FormOrientalMotorCip") ? new Fixture("normal", includeTransaction: preferences) : null;
        try
        {
            var start = ClassicStart();
            start.ArgumentList.Add(preferences ? "--preferences" : electrical ? "--electrical" : timed ? "--timer" : display ? "--radix" : target == "FormModbus" ? "--modbus" : "--plc");
            start.ArgumentList.Add((fixture?.Port ?? port).ToString());
            start.ArgumentList.Add(target == "FormModbus" ? format.ToString() : target);
            using var process = Process.Start(start) ?? throw new InvalidOperationException(start.FileName);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            var timer = Stopwatch.StartNew();
            while (!process.WaitForExit(60) && timer.Elapsed < TimeSpan.FromSeconds(target == "FormModbus" ? 90 : 45)) Pump();
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
                var detail = errors.GetAwaiter().GetResult().Trim();
                throw new TimeoutException(detail.Length == 0 ? "Original process did not reach its first button" : "Original UI timed out at " + detail);
            }
            Check(process.ExitCode == 0, "Published form: " + errors.GetAwaiter().GetResult());
            var transcript = output.GetAwaiter().GetResult().Split('\n');
            var preset = transcript.SingleOrDefault(line => line.StartsWith("PRESET "))?.TrimEnd('\r')[7..].Split('\t');
            var values = transcript.Where(line => line.StartsWith("VALUE "))
                .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line[6..].Trim()))).ToArray();
            return new(values, fixture?.Frames.ToArray() ?? [], fixture?.Responses.ToArray() ?? [], preset);
        }
        finally { if (fixture != null) Await(fixture.DisposeAsync().AsTask()); }
    }

    private static UiTrace CaptureAvalonia(int format, string target = "FormModbus", int port = 0)
    {
        var fixture = port == 0 ? new Fixture("normal") : null;
        var vm = window.OpenDevice(target);
        List<string> values = [];
        try
        {
            if (vm.IsSerial) vm.SerialKindIndex = 1;
            Check(!vm.UsingCom, "Expected network transport");
            vm.Host = "127.0.0.1";
            vm.Port = (fixture?.Port ?? port).ToString();
            if (target == "FormModbus") vm.FormatIndex = format;
            Press("ConnectButton");
            Check(vm.IsConnected, vm.LastAction);
            string[] presets = [vm.Address, vm.WriteTarget, vm.IsFanuc || vm.IsDelixi || target == "FormMelsecCipNet" ? "-" : vm.BatchAddress];
            foreach (var step in target == "FormModbus" ? DeviceUiStep.ForFormat(format) : DeviceUiStep.ForPlc(target))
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
            vm.SelectedTab = 0;
            Press(vm.CompactConnection ? "CompactDisconnect" : "DisconnectButton");
            Check(!vm.IsConnected, "Disconnect did not complete");
            return new(values.ToArray(), fixture?.Frames.ToArray() ?? [], fixture?.Responses.ToArray() ?? [], presets);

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
            if (fixture != null) Await(fixture.DisposeAsync().AsTask());
        }
    }

    private static void CheckPublished(bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        List<object> results = [];
        int failures = 0, frames = 0;
        static string Canonical(DeviceUiStep step, string value) =>
            step.Type == "String" ? value : value.Trim().Trim('[', ']').Replace(" ", "");
        foreach (var format in new[] { 2, 0, 1, 3 })
        {
            var expected = DeviceUiStep.ForFormat(format).ToArray();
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
