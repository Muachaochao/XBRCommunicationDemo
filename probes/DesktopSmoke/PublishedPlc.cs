using System.Globalization;
using System.Text.Json;
using Xbr.Communication;

internal static partial class Program
{
    private static UiTrace DrivePlcSide(string form, bool original)
    {
        int index = PlcDrivers.Find(form);
        Check(index >= 0, "Missing device driver");
        var plc = new IndustrialPlcService();
        int port = LoopbackPort.Select(PlcDrivers.All[index].Udp);
        try
        {
            Await(plc.StartServerAsync(index, port));
            var result = original ? CaptureOriginal(0, form, port) : CaptureAvalonia(0, form, port);
            var frames = plc.Simulator.Traffic.Frames().Reverse().ToArray();
            Check(frames.All(f => !f.Truncated), form + " had a truncated frame");
            string[] Bytes(bool incoming) => frames.Where(f => f.IsReceive == incoming)
                .Select(f => f.Hex.Replace(" ", "")).ToArray();
            return new UiTrace(result.Values, Bytes(true), Bytes(false), result.Presets);
        }
        finally { Await(plc.StopServerAsync()); }
    }

    // A new EtherNet/IP session handle is chosen independently by each HSL
    // server. Verify it is non-zero and consistent in both directions before
    // comparing other fields. The Large Forward Open also has a random originator serial.
    private static UiTrace CanonicalPlc(string key, UiTrace sample)
    {
        bool connected = key is "FormAllenBrandlyConnectedCip" or "FormOmronConnectedCip" or "FormInovanceConnectedCip";
        if (!connected && key is not ("FormAllenBrandlyMicroCip" or "FormAllenBrandlyPCCC" or "FormAllenBrandly" or "FormOmronCip" or "FormMelsecCipNet" or "FormkossiCip"))
            return sample;
        var id = sample.Requests.First().Substring(8, 8);
        Check(id != "00000000", "Unassigned CIP handle");
        string Normalize(string frame)
        {
            Check(frame.Length >= 48 && frame.Substring(8, 8) == id, "CIP session changed within trace");
            return frame[..8] + "SESSION!" + frame[16..];
        }
        var requests = sample.Requests.Select(Normalize).ToArray();
        if (connected)
        {
            var open = requests[0];
            Check(open.StartsWith("6F00") && open.Length >= 128 && open.Substring(80, 12) == "5B0220062401"
                && open.Substring(120, 8) != "00000000" && sample.Responses[0].Substring(80, 8) == "DB000000",
                "Expected a successful Large Forward Open with a nonzero originator serial");
            requests[0] = open[..120] + "ORIGIN!!" + open[128..];
        }
        return new UiTrace(sample.Values, requests, sample.Responses.Select(Normalize).ToArray());
    }

    private static object CheckFxPipe()
    {
        const string form = "FormMelsecSerial";
        const string reason = "PipeSerialPort get failed";
        try
        {
            DrivePlcSide(form, true);
            throw new InvalidOperationException("The installed FX form now accepts TCP. Recheck and move it into the full comparison.");
        }
        catch (Exception error) when (error.GetBaseException().Message.Contains(reason, StringComparison.Ordinal)) { }
        var desktop = DrivePlcSide(form, false);
        Check(desktop.Requests.Length >= 7 && desktop.Responses.Length >= 7 &&
            desktop.Values[1] == "OK" && desktop.Values[2].Trim() == "-123", "FX tunnel fallback");
        Console.WriteLine("FormMelsecSerial: EXE requires COM. XBR TCP tunnel verified separately.");
        return new { form, original = reason, comparison = "No original read/write over a TCP pipe. XBR simulation only.", desktop };
    }

    private static void CheckPlcButtons(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var requested = args.Where(name => name.StartsWith("Form", StringComparison.Ordinal)).ToArray();
        var forms = requested.Length == 0 ? DeviceUiStep.Devices.Keys.ToArray() : requested;
        var targets = forms.Where(key => key != "FormMelsecSerial").ToArray();
        var fxPipe = forms.Contains("FormMelsecSerial") ? CheckFxPipe() : null;
        var results = new List<object>();
        int failures = 0, clicks = 0, rx = 0, tx = 0;
        Directory.CreateDirectory("artifacts");
        var partialLog = requested.Length == 0 ? "artifacts/published-plc-progress.jsonl" :
            $"artifacts/published-plc-subset-{Environment.ProcessId}.jsonl";
        using var journal = new StreamWriter(partialLog, false) { AutoFlush = true };
        foreach (string key in targets)
        {
            Check(DeviceUiStep.Devices.ContainsKey(key), "Unknown test form " + key);
            try
            {
                var plan = DeviceUiStep.ForPlc(key).ToArray();
                var published = DrivePlcSide(key, true);
                var desktop = DrivePlcSide(key, false);
                static string[] Values(UiTrace side) => side.Values.Select(s => s.Trim().Trim('[', ']').Replace(" ", "")).ToArray();
                var canonical = Values(published);
                var sameValues = canonical.SequenceEqual(Values(desktop)) && canonical.Length == plan.Length &&
                    canonical[1] == "OK" && canonical[2] == plan[1].Value;
                bool samePresets = published.Presets is { Length: 3 } && published.Presets.SequenceEqual(desktop.Presets!);
                var left = CanonicalPlc(key, published); var right = CanonicalPlc(key, desktop);
                bool sameRequests = published.Requests.Length >= plan.Length && left.Requests.SequenceEqual(right.Requests);
                bool sameResponses = published.Responses.Length >= plan.Length && left.Responses.SequenceEqual(right.Responses);
                bool pass = samePresets && sameValues && sameRequests && sameResponses;
                if (!pass) failures++;
                clicks += plan.Length; rx += published.Requests.Length; tx += published.Responses.Length;
                results.Add(new
                {
                    form = key,
                    pass,
                    samePresets,
                    sameValues,
                    sameRequests,
                    sameResponses,
                    actions = plan.Select(s => new { s.Operation, s.Address, s.Value, s.Length }),
                    published,
                    desktop
                });
                Console.WriteLine($"{key} {(pass ? "OK" : "DIFF")} {plan.Length} clicks, {published.Requests.Length}/{desktop.Requests.Length} requests, {published.Responses.Length}/{desktop.Responses.Length} responses · {samePresets}/{sameValues}/{sameRequests}/{sameResponses}");
            }
            catch (Exception ex)
            {
                failures++;
                results.Add(new { form = key, pass = false, error = ex.GetBaseException().Message });
                Console.WriteLine(key + " FAIL " + ex.GetBaseException().Message.Replace("\r", "").Replace("\n", " / "));
            }
            // Preserve evidence after every comparison even when a long run
            // is interrupted. Only a successful full pass updates the baseline.
            journal.WriteLine(JsonSerializer.Serialize(results[^1]));
            if (results.Count % 6 == 0)
            {
                Pump(30);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        var root = args.Contains("--baseline") && requested.Length == 0 && failures == 0 ? "docs/baseline" : "artifacts";
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "published-plc.json"), JsonSerializer.Serialize(new
        {
            passed = failures == 0,
            forms = targets.Length,
            failures,
            clicks,
            rx,
            tx,
            fxPipe,
            library = PlcDrivers.LibraryVersion,
            source = "HslCommunicationDemo.exe WinForms PerformClick (net481) and Avalonia control clicks (net10). Two fresh loopback servers per comparison. Serial protocols use TCP pipes, no COM ports. For MPI the original controls use a pre-attached loopback record pipe in place of the COM-only Open button.",
            comparison = "Remove read labels, spaces and array brackets. Compare write indicators and all application requests/responses captured by HSL server callbacks in order. Check the read/write/batch presets. Validate and normalize bytes 4-7 of the EtherNet/IP encapsulation header (session handle) and bytes 60-63 of the initial successful Connected CIP Large Forward Open request (originator serial). Raw captures are retained.",
            results
        }, new JsonSerializerOptions { WriteIndented = true }));
        Check(failures == 0, $"PLC differences: {failures}/{targets.Length}. See {root}/published-plc.json");
        Console.WriteLine($"Published PLC: {targets.Length} forms, {clicks} actions, {rx} requests, {tx} replies");
    }
}
