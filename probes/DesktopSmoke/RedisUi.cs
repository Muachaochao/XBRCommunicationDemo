using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckRedis(WorkspaceViewModel shell, bool installed, bool baseline)
    {
        const string host = "127.0.0.1";
        const string clientPage = "FormRedisClient", subscribePage = "FormRedisSubscribe";
        const string browsePage = "FormRedisMain", copyPage = "FormRedisCopy";
        int checks = 0;
        int port = LoopbackPort.Select(false);
        var server = new RedisLoopback();
        var snapshots = new List<object>();
        MainViewModel vm = null!;
        RedisPanel panel = null!;
        void Test(bool ok, string label) { Check(ok, "Redis · " + label); checks++; }
        void Shot(string name)
        {
            var body = (ScrollViewer)Named("BodyScroll");
            body.Offset = default;
            window.MouseMove(new Point(590, 10)); Pump(280);
            Test(body.Extent.Width <= body.Viewport.Width + 1, name + " overflow " + body.Extent + " / " + body.Viewport);
            Capture(name);
        }
        void Open(string key, int tab)
        {
            vm = window.OpenDevice(key);
            panel = vm.Redis!;
            Pump(350);
            Test(vm.IsRedis && vm.Host == host && vm.Port == "6379" && panel.Tab == tab && panel.Database == "0" &&
                !panel.ShortConnection && !panel.Syncing && !vm.IsConnected && !vm.IsServerRunning, key + " defaults");
            Test(((TextBox)Named("RdPassword")).PasswordChar == '●' && !panel.CanAct, "password field and disconnected");
        }
        void Hit(string name, bool success = true)
        {
            Pump(36);
            var item = Named(name);
            item.BringIntoView(); Pump(86);
            Test(item.IsEffectivelyEnabled, name + " enabled · " + vm.LastAction);
            Click(item);
            WaitUntil(() => !vm.IsBusy, name);
            Test(success != vm.HasError, name + " · " + vm.LastAction + " · " + vm.Result);
        }
        void Connect()
        {
            vm.Port = port.ToString();
            Hit("ConnectButton");
            Test(vm.IsConnected && panel.Source.IsConnected && panel.Password == "", "connect");
        }
        void Disconnect()
        {
            Hit(vm.CompactConnection ? "CompactDisconnect" : "DisconnectButton");
            Test(!vm.IsConnected && !panel.Source.IsConnected && !panel.Destination.IsConnected &&
                !panel.Subscription.IsConnected && !panel.Syncing, "disconnect");
            WaitUntil(() => server.Connections == 0, "release all connections");
        }
        void Restart()
        {
            Await(server.StopAsync());
            server.Start(port);
        }
        UiTrace Record(string[] values, string[]? presets = null) => new(values, server.Frames.Select(f => f.Request).ToArray(),
            server.Frames.Select(f => f.Response).ToArray(), presets);
        UiTrace? Original(string page)
        {
            if (!installed) return null;
            var trace = CaptureOriginal(0, page, port);
            WaitUntil(() => server.Connections == 0, "published release · " + page);
            return Record(trace.Values, trace.Presets);
        }
        void Same(string page, UiTrace? original, UiTrace current)
        {
            if (original == null) return;
            Test(original.Presets!.SequenceEqual(current.Presets!), page + " presets");
            Test(original.Values.SequenceEqual(current.Values), page + " values " + string.Join(" ", current.Values));
            Test(original.Requests.SequenceEqual(current.Requests), page + " outgoing " +
                string.Join(",", original.Requests.Zip(current.Requests).Select((p, i) => p.First == p.Second ? "" : $"{i} {p.First} / {p.Second}")));
            Test(original.Responses.SequenceEqual(current.Responses), page + " replies");
            snapshots.Add(new { page, comparison = "defaults, displayed values and exact bytes", original, current });
        }

        async Task Populate(string[] commands)
        {
            var src = new RedisLink();
            try
            {
                await src.OpenAsync(new(host, port));
                foreach (string command in commands) await src.RunAsync(RedisLink.Command(command));
            }
            finally { await src.CloseAsync(); }
        }

        string[] samples = ["SET A 123", "HSET X:state run 1 stop 0", "RPUSH X:line a b c",
            "SADD X:alarm TEMP HIGH", "ZADD X:order 2 b 3 a"];
        async Task<string[]> Contents(int db)
        {
            var link = new RedisLink();
            List<string> values = [];
            try
            {
                await link.OpenAsync(new(host, port, db));
                foreach (string key in (await link.KeysAsync()).Keys)
                {
                    var item = await link.ValueAsync(key);
                    values.Add(key + " " + item.Type + " " + string.Join(",", item.Items.Select(x => $"{x.Name}={x.Value}")));
                }
                return values.ToArray();
            }
            finally { await link.CloseAsync(); }
        }
        string[] Snapshot(int db)
        {
            var task = Contents(db);
            Await(task);
            return task.Result;
        }

        try
        {
            Restart();
            var published = Original(clientPage);
            Restart();
            Open(clientPage, RedisPanel.Client);
            string[] defaults = [vm.Host, vm.Port, panel.Password.Length.ToString(), panel.WriteKey, panel.ReadKey,
                vm.WriteValue.Length.ToString(), panel.WriteCount, panel.ReadCount, panel.CommandText];
            Test(defaults.SequenceEqual([host, "6379", "0", "A", "A", "0", "1", "1", "GET A"]), "client defaults");
            Shot("redis-settings");
            panel.Password = "fixture-do-not-store";
            panel.TargetPassword = "no-target-secret";
            var saved = vm.Snapshot(Guid.NewGuid().ToString("N"), "Redis");
            string xml = JsonSerializer.Serialize(saved);
            Test(!xml.Contains("fixture-do-not-store") && !xml.Contains("no-target-secret") &&
                HslDeviceList.Export([saved]).Count == 0, "no credentials or unsupported Device XML");
            vm.Restore(saved);
            Test(panel.Password.Length + panel.TargetPassword.Length == 0 && !vm.IsConnected, "restore safe");
            Connect();
            vm.WriteValue = "123";
            Hit("RdSet");
            Hit("RdGet");
            var first = panel.Response;
            Hit("RdEXISTS"); Test(panel.Response == "1", "exists");
            Hit("RdPERSIST"); Test(panel.Response == "0", "persist");
            Hit("RdINCR"); Hit("RdGet");
            var second = panel.Response;
            Hit("RdDECR"); Hit("RdSTRLEN"); Test(panel.Response == "3", "length");
            Hit("RdExecute");
            var raw = panel.Raw;
            Hit("RdShowRaw"); Test(panel.Display == "$3\r\n123\r\n", "raw");
            Shot("redis-client");
            Hit("RdPUBLISH");
            // Replay the random number the original button put into B. Its dedicated control is checked separately below.
            string random = published == null ? "7" : Encoding.UTF8.GetString(Convert.FromHexString(published.Requests[10])).Split("\r\n")[^2];
            Test(int.Parse(random) is >= 0 and < 1000, "published list range");
            panel.CommandText = "LPUSH B " + random;
            Hit("RdExecute");
            Hit("RdLTRIM"); panel.WriteKey = "B"; Hit("RdLLEN");
            var current = Record([first, second, raw], defaults);
            Test(current.Requests.Length == 13 && first == "123" && second == "124" && panel.Response == "1", "client sequence");
            Same(clientPage, published, current);
            Hit("RdLPUSH"); Hit("RdLLEN"); Test(panel.Response == "2" && server.Frames[^2].Key == "B", "dedicated list control");
            vm.WriteValue = "PLC 温度"; panel.WriteKey = panel.ReadKey = "工位 A";
            panel.WriteCount = panel.ReadCount = "2";
            Hit("RdSet"); Hit("RdGet");
            Test(panel.Response == "PLC 温度" && panel.Outcome.Contains("2 次"), "repeated values");
            panel.ReadCount = "0"; Hit("RdGet", false);
            panel.ReadCount = "1"; panel.CommandText = "INCR '工位 A'"; Hit("RdExecute", false);
            panel.CommandText = "PING"; Hit("RdExecute");
            Test(panel.Response == "PONG" && !vm.HasError, "recovery");
            panel.Tab = RedisPanel.Browser;
            WaitUntil(() => panel.Keys.Contains("工位 A") && !vm.IsBusy, "browser entered from client");
            Test(panel.Keys.Contains("A") && panel.Elements.Length > 0, "first visit loads keys and editor");
            panel.Tab = RedisPanel.Record; Pump(220);
            Test(panel.History.Count >= 16 && panel.History[0].Operation == "PING", "history");
            Shot("redis-history");
            panel.Tab = RedisPanel.Code; Pump(270);
            Test(panel.Example.Contains("PING") && !panel.Example.Contains("fixture-do-not-store"), "redacted example");
            Disconnect();
            Test(panel.Keys.Length == 0 && panel.Elements.Length == 0 && panel.KeyName == "", "no stale keys on reconnect");
            int labelChanges = 0;
            panel.PropertyChanged += (_, change) => { if (change.PropertyName == nameof(RedisPanel.SourceLabel)) labelChanges++; };
            vm.Port = "6366"; vm.Host = "localhost";
            Test(labelChanges >= 2 && panel.SourceLabel.StartsWith("localhost:6366"), "copy source label follows settings");
            vm.Host = host;
            panel.ShortConnection = true;
            panel.Tab = RedisPanel.Client;
            Connect();
            Hit("RdGet"); Test(panel.Response == "PLC 温度", "short connection");
            WaitUntil(() => server.Connections == 0, "short idle");
            Disconnect();
            Await(window.CloseDocumentsAsync());

            Restart();
            published = Original(subscribePage);
            Restart();
            Open(subscribePage, RedisPanel.Subscribe);
            defaults = [vm.Host, vm.Port, panel.Password.Length.ToString(), panel.Topic];
            Connect();
            Hit("RdSubscribe");
            panel.PublishText = "XBR-123";
            Hit("RdPublish");
            WaitUntil(() => panel.Messages.Count == 1, "publish");
            Hit("RdUnsubscribe");
            var message = panel.Messages[0];
            current = Record([message.Topic + "=" + message.Message], defaults);
            Test(current.Requests.Length == 3 && server.Subscriptions == 0, "subscribe sequence");
            Same(subscribePage, published, current);
            panel.Topic = "装配:状态"; Hit("RdSubscribe");
            panel.PublishText = "工位 5 已连接"; Hit("RdPublish");
            WaitUntil(() => panel.Messages.Count == 2, "Chinese topic");
            panel.SelectedMessage = panel.Messages[0]; Shot("redis-subscribe");
            Hit("RdUnsubscribe"); Hit("RdClearMessages");
            Test(panel.Messages.Count == 0 && panel.MessageDetail.Length == 0, "clear notifications");
            Disconnect();
            Await(window.CloseDocumentsAsync());

            Restart(); Await(Populate(samples)); server.ClearTraffic();
            published = Original(browsePage);
            Open(browsePage, RedisPanel.Browser);
            Connect();
            Test(panel.Roots.Length == 2 && panel.Roots.Single(x => x.Label == "X").Children.Count == 4, "colon folder");
            string[] list = [panel.Databases.Length.ToString(), $"db0 ({panel.Keys.Length})", .. panel.Keys];
            if (published != null)
            {
                Test(list.SequenceEqual(published.Values), "original keys and database count");
                snapshots.Add(new { page = browsePage, comparison = "database count and keys, paged SCAN instead of KEYS", original = published.Values, current = list });
            }
            void Select(string name)
            {
                var node = panel.Roots.SelectMany(root => root.Children.Prepend(root)).Single(entry => entry.Key == name);
                Test(node != null, "tree " + name);
                ((TreeView)Named("RdKeys")).SelectedItem = node;
                WaitUntil(() => panel.KeyName == name && !vm.IsBusy, "load key " + name);
            }
            Select("X:state");
            Test(panel.Elements.Length == 2 && panel.TypeIndex == 1, "two fields");
            Hit("RdNewItem");
            panel.Member = "温度"; panel.ValueText = "23.5";
            Hit("RdSaveItem");
            Test(panel.Elements.Any(x => x.Name == "温度" && x.Value == "23.5"), "hash update");
            panel.TtlSeconds = "120";
            Hit("RdSetTtl"); Test(!panel.ValueInfo.Contains("永久"), "expiry");
            Hit("RdPersist"); Test(panel.ValueInfo.Contains("永久"), "restore expiry");
            Shot("redis-browser");
            Select("X:line");
            Hit("RdNewItem"); panel.ValueText = "b"; Hit("RdSaveItem");
            Test(panel.Elements.Select(x => x.Value).SequenceEqual(["a", "b", "c", "b"]), "duplicate appended");
            panel.SelectedElement = panel.Elements[^1];
            Hit("RdRemoveItem"); Hit("RdConfirm");
            Test(panel.Elements.Select(x => x.Value).SequenceEqual(["a", "b", "c"]), "remove exact duplicate");
            Select("X:alarm"); Test(panel.TypeIndex == 3 && panel.Elements.Length == 2, "set rows");
            Select("X:order"); Test(panel.TypeIndex == 4 && panel.Elements.Length == 2, "zset rows");
            Hit("RdDescending"); Hit("RdInspect"); Test(panel.Elements[0].Value == "3", "descending score");
            panel.Filter = "X:*"; Hit("RdBrowse");
            Test(panel.Keys.Length == 4 && panel.Roots.Length == 1, "filter names");
            panel.Filter = ""; Hit("RdBrowse");
            panel.DbIndex = 3; Hit("RdSwitchDb");
            Test(panel.Keys.Length == 0 && panel.Source.Database == 3 && panel.Elements.Length == 0, "DB3 empty");
            Hit("RdNew");
            panel.KeyName = "工位:状态"; panel.ValueText = "在线";
            Hit("RdSaveItem"); Test(panel.Elements.Single().Value == "在线", "create");
            panel.RenameTo = "装配:一号线:压力反馈与温度采样:状态"; Hit("RdRename");
            Test(panel.Keys.Single().StartsWith("装配:"), "rename");
            window.Width = 1000; window.Height = 700; shell.Dark = true; vm.ShowLog = false; Pump(330);
            Shot("redis-browser-small");
            var viewer = (ScrollViewer)Named("BodyScroll");
            foreach (string control in new[] { "RdRename", "RdDelete", "RdPersist", "RdSaveItem" })
            {
                var element = Named(control);
                var end = element.TranslatePoint(new Point(0, element.Bounds.Height), viewer);
                Test(end.HasValue && end.Value.Y <= viewer.Viewport.Height + 1, $"visible {control} {end} / {viewer.Viewport}");
            }
            Hit("RdDelete");
            Test(panel.HasConfirmation && panel.Confirmation.Contains("状态"), "prompt");
            Hit("RdCancel"); Test(panel.Keys.Length == 1 && !panel.HasConfirmation, "cancel delete");
            Hit("RdDelete"); Hit("RdConfirm"); Test(panel.Keys.Length == 0, "delete DB3 key");
            panel.Tab = RedisPanel.Client;
            Shot("redis-client-small");
            Disconnect(); Await(window.CloseDocumentsAsync());
            shell.Dark = false; window.Width = 1420; window.Height = 908; Pump(180);

            foreach (var fixture in new[] { samples[..4], new string[] { "ZADD ranked 3 a" }, samples })
            {
                Restart(); Await(Populate(fixture)); server.ClearTraffic();
                // FormRedisCopy indexes zset entries by the outer key index. Compare a single-member zset
                // separately. A mixed five-type data set must complete with the new implementation.
                published = fixture.Length == 5 ? null : Original(copyPage);
                string[] reference = Snapshot(published == null ? 0 : 1);
                if (published != null) { Restart(); Await(Populate(fixture)); }
                Open(copyPage, RedisPanel.Copy);
                defaults = [vm.Host, vm.Port, panel.Database, panel.TargetHost.Length.ToString(), panel.TargetPort, panel.TargetDb, panel.Interval];
                Test(defaults.SequenceEqual([host, "6379", "0", "0", "6379", "0", "1000"]), "copy defaults");
                panel.TargetHost = host; panel.TargetPort = port.ToString(); panel.TargetDb = "1";
                Connect();
                Test(panel.TargetOpen && panel.Source.Database == 0 && panel.Destination.Database == 1, "distinct databases");
                Hit("RdCopyOnce");
                Test(panel.HasConfirmation && Snapshot(1).Length == 0, "no write before confirmation");
                Hit("RdConfirm");
                var copied = Snapshot(1);
                Test(panel.SyncCount == 1 && copied.Length == fixture.Length && copied.SequenceEqual(reference), "copy " + string.Join(" ", copied));
                if (published != null)
                {
                    Test(published.Presets!.SequenceEqual(defaults) && published.Values.Single() == "Copy Finish", "original copy defaults and result");
                    snapshots.Add(new { page = copyPage, comparison = "logical key types, fields, order and values", defaults, original = reference, current = copied });
                }
                if (fixture.Length == 5)
                {
                    snapshots.Add(new { page = copyPage, comparison = "five mixed types, native only", current = copied });
                    panel.Interval = "350";
                    Hit("RdStartSync"); Hit("RdConfirm");
                    WaitUntil(() => panel.SyncCount >= 3 && !vm.IsBusy, "timer");
                    Hit("RdStopSync");
                    int cycles = panel.SyncCount; Pump(560);
                    Test(panel.SyncCount == cycles && !panel.Syncing, "timer stopped");
                    Shot("redis-copy");
                    Hit("RdFlushTarget"); Hit("RdCancel");
                    Test(Snapshot(1).Length == 5, "flush canceled");
                    Hit("RdFlushTarget"); Hit("RdConfirm");
                    Test(Snapshot(1).Length == 0 && Snapshot(0).Length == 5, "clear target only");
                    Hit("RdCloseTarget");
                    Test(!panel.TargetOpen && !panel.CanCopy && !Named("RdCopyOnce").IsEffectivelyEnabled, "target released");
                }
                Disconnect(); Await(window.CloseDocumentsAsync());
            }
            Await(server.StopAsync());
            Open(copyPage, RedisPanel.Copy);
            var preset = vm;
            Shortcut(PhysicalKey.F5, RawInputModifiers.None);
            WaitUntil(() => shell.ActiveSession != preset && shell.ActiveSession is { IsBusy: false } || shell.IsError, "Redis F5");
            vm = shell.ActiveSession!;
            panel = vm.Redis!;
            Pump(460);
            Test(vm != preset && vm.IsConnected && vm.IsServerRunning && !preset.IsConnected &&
                panel.TargetOpen && panel.SyncCount == 1 && panel.Server.Port > 0 && panel.Replica.Port > 0 &&
                panel.Server.Port != panel.Replica.Port && panel.CanSeed && !vm.HasError, "F5 " + vm.LastAction);
            int[] ports = [panel.Server.Port, panel.Replica.Port];
            panel.Tab = RedisPanel.Local;
            Pump(200);
            Test(panel.Frames.Length > 5 && panel.FrameText.Contains("RX"), "source trace");
            Hit("RdTargetTrace"); Test(panel.TargetTrace && panel.Frames.Any(x => x.Command == "RENAME"), "replica trace");
            Shot("redis-server");
            panel.Tab = RedisPanel.Browser; Pump(100); WaitUntil(() => !vm.IsBusy, "pending browser refresh"); Hit("RdSeed");
            Test(panel.Keys.Length == 6 && panel.Elements.Length == 3, "sample data");
            Shot("redis-workshop");
            panel.Tab = RedisPanel.Copy; Pump(100); panel.Interval = "500";
            Hit("RdStartSync"); Hit("RdConfirm");
            Test(panel.Syncing, "continuous mode");
            Await(window.CloseDocumentsAsync());
            int stoppedAt = panel.SyncCount; Pump(650);
            Test(!panel.Syncing && panel.SyncCount == stoppedAt, "close stops active timer");
            Test(!vm.IsConnected && !vm.IsServerRunning && shell.ServerCount == 0 && !panel.TargetOpen, "all released");
            foreach (int local in ports)
            {
                using var check = new TcpListener(IPAddress.Loopback, local);
                check.Start();
                Test(check.LocalEndpoint != null, "port released");
            }
            if (baseline && installed)
                File.WriteAllText("docs/baseline/published-redis.json", JsonSerializer.Serialize(new
                {
                    checks, localOnly = true, snapshots,
                    note = "Random LPUSH number replayed via command input, random control verified separately. Browser compares DB and key results. Copy compares four types plus a single-key one-member zset independently."
                }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Redis · {checks} UI checks · {snapshots.Count} comparisons.");
        }
        finally { Await(window.CloseDocumentsAsync()); Await(server.StopAsync()); }
    }
}
