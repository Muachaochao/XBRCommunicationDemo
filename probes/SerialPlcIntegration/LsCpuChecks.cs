using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HslCommunication.Profinet.LSIS.Helper;
using Xbr.Communication;

internal static class LsCpuChecks
{
    public static async Task Run(bool baseline)
    {
        int checks = 0;
        void Test(bool predicate, string label)
        {
            if (!predicate) throw new InvalidOperationException("LS CPU · " + label);
            checks++;
        }
        async Task Reject(Func<Task> run, string label, string contains = "")
        {
            try { await run(); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or HslOperationException or NotSupportedException)
            {
                Test(ex.Message.Contains(contains, StringComparison.Ordinal), label + " · " + ex.Message);
                return;
            }
            throw new InvalidOperationException("LS CPU should reject " + label);
        }

        string ReadFrame(string address, byte station = 1) =>
            Convert.ToHexString(LSCpuHelper.BuildReadCommand(station, address, 2).Content);
        string WriteFrame(string address, short value) =>
            Convert.ToHexString(LSCpuHelper.BuildWriteCommand(1, address, BitConverter.GetBytes(value)).Content);

        int index = PlcDrivers.Find("FormLsisCpu");
        var driver = PlcDrivers.All[index];
        var options = driver.Defaults() with { ConnectTimeout = 1500, ReceiveTimeout = 1500 };
        Test(driver.IsLsCpu && driver.IsSerial && driver.Port == 6000 && options.Station == 1, "driver defaults");
        Test(driver.ReadAddress == "MB100" && driver.BatchAddress == "MB100", "defaults MB100");
        Test(SerialSettings.Defaults(driver.Form) == new SerialSettings(""), "9600 8N1");
        var aliases = new[] { "MB100", "MB104", "MB108", "M100" }.Select(a => new { address = a, frame = ReadFrame(a) }).ToArray();
        Test(aliases.Select(x => x.frame).Distinct().Count() == 1, "13.0.4 address alias");
        Test(ReadFrame("D100") != ReadFrame("T100") && ReadFrame("T100") != ReadFrame("MB100"), "areas");
        Test(ReadFrame("D100") == ReadFrame("D100", 7), "station not distinguished on this request");
        string mbWrite;
        try { mbWrite = WriteFrame("MB100", 123); }
        catch (ArgumentOutOfRangeException e) { mbWrite = e.GetType().Name; }
        Test(mbWrite == nameof(ArgumentOutOfRangeException), "original MB100 write exception");
        var positive = WriteFrame("D100", 456);
        var negative = WriteFrame("D100", -123);
        Test(positive.Length == 36 && negative.Length == 48, "13.0.4 expanded negative write");

        int port = LoopbackPort.Select(false);
        var plc = new IndustrialPlcService();
        const string local = "127.0.0.1";
        const string type = "Int16";
        Directory.CreateDirectory("artifacts");
        string pool = Path.Combine("artifacts", "ls-cpu-" + Guid.NewGuid().ToString("N") + ".bin");
        async Task<string> Read(string address) => await plc.ReadAsync(address, type, 1);
        try
        {
            await Reject(() => plc.StartServerAsync(index, port, options with { LoopbackOnly = false }), "wildcard", "回环");
            await Reject(() => plc.ConnectAsync(index, local, port, options), "no local service", "回环");
            await plc.StartServerAsync(index, port, options);
            await Reject(() => plc.ConnectAsync(index, local, port, options with { Serial = new("COM123") }), "COM", "回环");
            await plc.SetTraceAsync(true);
            await plc.ConnectAsync(index, local, port, options);
            await plc.WriteAsync("MB100", type, "-1", true);
            Test(await Read("MB100") == "-1", "MB100 read from local pool");
            foreach (string address in new[] { "D100", "T100" })
            {
                foreach (int value in new[] { 0, 1, 127, 128, 255, 256, 12345, 32767 })
                {
                    await plc.WriteAsync(address, type, value.ToString());
                    Test(await Read(address) == value.ToString() && await plc.ReadAsync(address, type, 1, true) == value.ToString(),
                        address + " " + value);
                }
            }
            await plc.WriteAsync("D100", type, "521");
            Test(await Read("D100") == "521" && await Read("T100") == "32767" && await Read("MB100") == "-1", "independent areas");
            var rows = await plc.ReadTableAsync([new("unknown", "D100", "ushort"), new("valid", "D100", "short")]);
            Test(!rows[0].Success && rows[1].Success && rows[1].Value == "521", "invalid type isolated to one row");
            Test((await plc.ReadBatchAsync("D100", 2, "Int16")).Trim() == "521", "two byte batch");
            long sent = plc.Simulator.Traffic.Counters.Received;
            await Reject(() => plc.WriteTableCellAsync(new("unknown", "D100", "ushort"), "525"), "unsupported tag type", "Int16");
            await Reject(() => plc.ReadAsync("T100", "UInt16", 1), "unsigned", "Int16");
            await Reject(() => plc.WriteAsync("D100", "String", "12"), "text", "Int16");
            await Reject(() => plc.ReadBatchAsync("D100", 4, "Int16"), "multiword batch", "Int16");
            await Reject(() => plc.WriteAsync("MB100", type, "5"), "unsupported MB100 write", "MB100");
            await Reject(() => plc.WriteAsync("D100", type, "-1"), "negative word", "32767");
            await Reject(() => plc.ReadAsync("D100", type, 2), "read two words", "Int16");
            await Reject(() => plc.WriteAsync("T100", type, "[123,456]"), "write two words", "Int16");
            await Reject(() => plc.ReadAsync("T100", "Bool", 1), "bit", "Int16");
            await Reject(() => plc.WriteAsync("D100", "Bool", "true"), "bit write", "Int16");
            foreach (var item in new[] { "d100", "M100", "MB104", "D101", "T102", "s=7;D100" })
                await Reject(() => Read(item), item + " alias", "Int16");
            Test(plc.Simulator.Traffic.Counters.Received == sent, "rejected fields sent nothing");
            await plc.Simulator.SaveMemoryAsync(pool);
            await plc.WriteAsync("D100", type, "256");
            await plc.Simulator.LoadMemoryAsync(pool);
            Test(await Read("D100") == "521", "restore pool");
            File.WriteAllBytes(pool, [0, 1, 2]);
            await Reject(() => plc.Simulator.LoadMemoryAsync(pool), "malformed pool");
            Test(await Read("D100") == "521", "pool unchanged");

            using (var tcp = new TcpClient())
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
                using var stream = tcp.GetStream();
                byte[] command = Convert.FromHexString(positive);
                command[^2] ^= 1;
                await stream.WriteAsync(command.AsMemory(0, 2), cts.Token);
                await Task.Delay(20, cts.Token);
                await stream.WriteAsync(command.AsMemory(2), cts.Token);
                byte[] error = new byte[13];
                await stream.ReadExactlyAsync(error, cts.Token);
                Test(error[0] == 21 && error[^1] == 3 && await Read("D100") == "521", "bad checksum leaves pool unchanged");
                var read = Convert.FromHexString(ReadFrame("D100"));
                await stream.WriteAsync(read.Concat(read).ToArray(), cts.Token);
                byte[] reply = new byte[18];
                await stream.ReadExactlyAsync(reply, cts.Token);
                Test(reply[0] == 6 && reply.Take(9).SequenceEqual(reply.Skip(9)), "coalesced frames");
            }

            await plc.DisconnectAsync();
            await plc.StopServerAsync();
            await Reject(() => plc.ConnectAsync(index, local, port, options), "deleted registration", "回环");
            await plc.StartServerAsync(index, port, options with { RemoteWrite = false });
            await plc.ConnectAsync(index, "localhost", port, options);
            Test(await Read("D100") == "0", "new pool");
            await Reject(() => plc.WriteAsync("D100", type, "123"), "write disabled");
            Test(await Read("D100") == "0", "read-only unchanged");
        }
        finally
        {
            await plc.DisconnectAsync();
            await plc.StopServerAsync();
            if (File.Exists(pool)) File.Delete(pool);
        }
        using (var listener = new TcpListener(IPAddress.Loopback, port)) { listener.Start(); Test(true, "port released"); }
        if (baseline) File.WriteAllText("docs/baseline/ls-cpu.json", JsonSerializer.Serialize(new
        {
            checks, hardware = false, driver = "HSL 13.0.4", aliases, mbWrite,
            d100 = new { station1 = ReadFrame("D100"), station7 = ReadFrame("D100", 7), write456 = positive, writeNegative123 = negative },
            t100 = ReadFrame("T100"), scope = "One Int16. Local TCP pipe. D100 and T100 writes 0 through 32767. MB100 read only."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"LS CPU · {checks} checks passed.");
    }
}
