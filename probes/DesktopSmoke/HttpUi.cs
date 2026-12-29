using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private sealed record WebTrace(string[] Defaults, string[] Results, HttpMessage[] Messages);
    private static void VerifyHttp(WorkspaceViewModel shell, bool published, bool baseline)
    {
        const string host = "FormHttpClient", device = "FormHttpServer";
        void PressWeb(string name, MainViewModel doc)
        {
            var element = Named(name);
            Check(element.IsEffectivelyEnabled, name + " disabled");
            element.BringIntoView();
            Click(element);
            WaitUntil(() => !doc.IsBusy, name + " busy");
            Check(!doc.HasError, name + " · " + doc.LastAction);
        }

        WebTrace Interact(bool installed)
        {
            var port = FreePort();
            using var recorder = new LocalHttpRecorder(port);
            if (installed)
            {
                var original = CaptureOriginal(0, host, port);
                return new(original.Presets!, original.Values, recorder.Messages);
            }

            var doc = window.OpenDevice(host);
            try
            {
                Pump(200);
                var web = doc.Web!;
                void Hit(string name) => PressWeb(name, doc);
                string[] presets = [doc.Host, doc.Port, web.Https.ToString(), web.Latin1.ToString(), web.Path,
                    web.Method.ToString(), string.Join(",",web.Methods), web.ContentType, string.Join(",", web.MediaTypes),
                    web.Raw.ToString(), web.NoRecord.ToString(), doc.ReceiveTimeout == "100000" ? "" : doc.ReceiveTimeout];
                doc.Port = port.ToString();
                Hit("WebPrivate");
                Hit("ConnectButton");
                Check(doc.IsConnected && web.NoRecord, doc.LastAction);
                Hit("WebEditor1");
                Hit("WebAddHeader");
                web.Headers[0].Key = "X-Fixture";
                web.Headers[0].Value = "Bench-07";
                Hit("WebAddHeader");
                web.Headers[1].Key = "X-Omit";
                web.Headers[1].Value = "ignored";
                web.Headers[1].Enabled = false;
                Hit("WebEditor0");
                web.Kind = 3;
                Pump(80);
                Hit("WebAddField");
                web.Fields[0].Key = "a"; web.Fields[0].Value = "value 1";
                Hit("WebAddField");
                web.Fields[1].Key = "b"; web.Fields[1].Value = "x&y";
                List<string> values = [];
                void Request(int method, string path, string text, int kind = 2)
                {
                    web.Method = method; web.Path = path; web.Kind = kind; web.Body = text;
                    Hit("WebSend");
                    Check(web.Success, web.Status);
                    values.Add(web.Output);
                }
                Request(0, "GetHslCommunication", "{\"id\":41}");
                Request(1, "/GetTest", "{\"id\":34}");
                Request(2, "/PutHslCommunication", "{\"id\":17}");
                Request(1, "/ReadDatabaseAsync", "{\"abc\":\"106\"}");
                Request(0, "/GetA", "");
                Request(1, "/Submit", "{\"name\":\"工位 A\"}");
                Request(1, "/Submit", "", 3);
                Request(3, "/GetA", "", 0);
                Request(0, "/GetA?fixed=1", "{\"other\":2}");
                Request(0, "/Values", "{\"ids\":[1,2,3]}");
                Check(web.Recent.Items.Count == 0, "Private requests entered history");
                Hit("DisconnectButton");
                return new(presets, values.ToArray(), recorder.Messages);
            }
            finally { Await(window.CloseDocumentsAsync()); }
        }

        var reference = published ? Interact(true) : null;
        var current = Interact(false);
        static void Equal<T>(T[] a, T[] b, string name)
        {
            var differences = a.Zip(b, (x, y) => Equals(x, y) ? null : $"{x} vs {y}").Where(x => x != null);
            Check(a.SequenceEqual(b), $"{name} {a.Length}/{b.Length} " + string.Join(" / ", differences.Take(4)));
        }
        Console.WriteLine($"HTTP {current.Messages.Length} requests, {current.Results.Length} results");
        if (reference != null)
        {
            Equal(reference.Defaults, current.Defaults, "Client defaults");
            Equal(reference.Results, current.Results, "Results");
            Equal(reference.Messages, current.Messages, "Request or response");
        }
        Check(current.Messages.Length == 11 && current.Messages[0] is { Method: "HSL", Path: "/Apis" } &&
            current.Results[0] == "42" && current.Results[1] == "35" && current.Results[2] == "18", "HSL registry and data");
        var publishedDevice = published ? CaptureOriginal(0, device, FreePort()) : null;
        var standalone = window.OpenDevice(device);
        Pump(220);
        var listener = standalone.Web!;
        string[] presets = [standalone.ServerPort, listener.CrossDomain.ToString(), listener.ApiPath, listener.ApiContentType,
            listener.ShowHeaders.ToString(), listener.ShowBody.ToString()];
        if (publishedDevice != null)
        {
            Equal(publishedDevice.Presets!, presets, "Server defaults");
            Equal(publishedDevice.Values, [listener.ApiBody], "Server sample");
        }
        Check(standalone.SelectedTab == 4 && listener.ServerPage, "Server selected");
        Await(window.CloseDocumentsAsync());

        var live = window.OpenDevice(host);
        try
        {
            Await(live.StartDemoAsync());
            var vm = live.Web!;
            void Hit(string name) => PressWeb(name, live);
            Pump(350);
            Check(live.IsServerRunning && live.IsConnected && vm.Output == "42" && vm.Recent.Items.Count == 0, live.LastAction);
            Hit("WebTab2");
            vm.ApiPath = "/CellA"; vm.ApiContentType = "application/json";
            vm.ApiBody = "{\n  \"station\": \"装配线 A\",\n  \"count\": 125,\n  \"online\": true\n}";
            Hit("WebSetGet");
            Hit("WebUseRoute");
            Hit("WebSend");
            Check(vm.Output.Contains("装配线 A") && vm.Status.StartsWith("200"), vm.Output);
            vm.Format = 1; Pump(100);
            Capture("http-request");
            vm.Format = 3;
            Check(vm.Output.StartsWith("7B "), "Hex display");
            vm.Format = 4;
            Check(vm.Output.Contains("Content-Type"), "Response headers");
            vm.Format = 0;
            Hit("WebCache");
            Hit("WebTab1");
            Check(vm.History.Length == 1 && vm.Cached.Length == 1 && vm.History[0].Path == "/CellA", vm.HistoryCaption);
            vm.CurrentSaved = vm.Cached[0];
            Hit("WebLoadSaved");
            Check(vm.Path == "/CellA" && vm.RequestPage, "Load saved entry");
            Hit("WebTab1");
            vm.CurrentHistory = vm.History[0];
            Hit("WebResend");
            Check(vm.Recent.Items.Count == 2 && vm.RequestPage && vm.Success, "Resend");
            Hit("WebTab1");
            vm.CurrentHistory = vm.History[1];
            Hit("WebRemoveHistory");
            Check(vm.Recent.Items.Count == 1, "Remove history");
            vm.CurrentHistory = vm.History.Single();
            Hit("WebLoadHistory");
            Check(vm.Path == "/CellA", "History fill");

            Hit("WebTab2");
            Hit("WebServerEditor1");
            Hit("WebAddDevice");
            Check(vm.Devices is ["PLC1"], "RPC register device");
            Hit("WebTab4");
            vm.RpcFilter = "PLC1/";
            Pump(100);
            Check(vm.Registry.Length == 4, vm.RpcSummary);
            vm.Rpc = vm.Registry.Single(x => x.Topic == "PLC1/WriteInt16");
            Hit("WebUseRpc");
            Check(vm.Path == "/PLC1/WriteInt16" && vm.Method == 1, "PLC write template");
            vm.Body = "{\"address\":10,\"value\":824}";
            Hit("WebSend");
            Hit("WebTab4");
            vm.Rpc = vm.Registry.Single(x => x.Topic == "PLC1/ReadInt16");
            Hit("WebUseRpc");
            vm.Body = "{\"address\":10}";
            Hit("WebSend");
            Check(vm.Output.Contains("824") && vm.Preview.Contains("address=10"), vm.Output);
            vm.Format = 1;
            Hit("WebJsonBody");
            Capture("http-plc");
            Hit("WebTab4");
            Pump(200);
            Check(vm.Registry.Single(x => x.Topic == "PLC1/ReadInt16").Count == 1, "RPC stats");
            Capture("http-registry");
            Hit("WebRemote");
            Hit("WebRefreshRegistry");
            Check(vm.RemoteRegistry && vm.Registry.Length == 4, "HSL /Apis refreshed");
            Hit("WebTab3");
            if (!vm.ShowBody) Hit("WebShowBody");
            Hit("WebPause");
            var frozen = vm.Calls;
            using (var independent = new WebClientSession(new("127.0.0.1", int.Parse(live.ServerPort))))
                Await(independent.ExecuteAsync(WebRequestData.Default with { Path = "/GetHslCommunication?id=1" }));
            Pump(340);
            Check(vm.Pause && frozen == vm.Calls, "Journal frozen");
            Hit("WebPause");
            Check(vm.Calls.Length > frozen.Length, "Resume did not refresh");
            vm.CallFilter = "ReadInt16";
            Check(vm.Calls.Length == 1 && vm.Details.Contains("824"), "Call filter");
            vm.CallFilter = "";
            vm.CurrentCall = vm.Calls.First(x => x.Path.Contains("ReadInt16"));
            Pump(120);
            Capture("http-calls");
            Hit("WebTab0");
            Hit("WebEditor2");
            vm.AuthType = 2; vm.Secret = "sample.private";
            vm.Headers.Add(new HttpFieldEditor(new("Authorization", "sample.private")));
            vm.Fields.Add(new HttpFieldEditor(new("api-key", "sample.private")));
            vm.Body = "{\"id\":12,\"password\":\"sample.private\"}";
            vm.Path = "/CellA?token=sample.private";
            Hit("WebCache");
            var saved = live.Snapshot(Guid.NewGuid().ToString("N"), "生产:HTTP");
            Check(!JsonSerializer.Serialize(saved).Contains("sample.private"), "Private request data persisted");
            Hit("WebTab5");
            Check(!vm.Code.Contains("sample.private") && vm.Code.Contains("HttpClient"), "Sample code contains secrets");
            var reopened = new MainViewModel(live.Page);
            try
            {
                reopened.Restore(saved);
                Check(!reopened.IsServerRunning && !reopened.IsConnected && reopened.Web!.Routes.Length == 1 &&
                    reopened.Web.Secret.Length == 0, "Unexpected activation on restore");
            }
            finally { Await(reopened.CloseAsync()); }
            vm.Headers.Clear(); vm.Fields.Clear();
            vm.AuthType = 0; vm.Path = "/CellA"; vm.Body = "";
            var ring = new WebHistory();
            for (int i = 0; i < 204; i++) ring.Add(new(DateTimeOffset.UtcNow, "http://127.0.0.1:12345", WebRequestData.Default with { Path = "/Get" + i }, "200", 1));
            Check(ring.Items.Count == 200 && ring.Items[0].Path == "/Get203" && ring.Items[^1].Path == "/Get4", "Last 200 history");
            window.Width = 1000; window.Height = 700; shell.Dark = true; Pump(360);
            var scroll = (ScrollViewer)Named("BodyScroll");
            void Fit(string key)
            {
                Pump(160);
                Check(scroll.Extent.Width < scroll.Viewport.Width + 2, $"HTTP {key} {scroll.Extent} vs {scroll.Viewport}");
            }
            for (int i = 0; i < 6; i++)
            {
                vm.Tab = i; Fit("tab " + i);
                if (i == 0)
                {
                    foreach (int type in new[] { 0, 1, 2, 3, 4 }) { vm.Kind = type; vm.Editor = 0; Fit("body " + type); }
                    for (int editor = 1; editor < 4; editor++) { vm.Editor = editor; Fit("editor " + editor); }
                    vm.Kind = 2; vm.Editor = 0; vm.Format = 0;
                    Hit("WebSend"); Fit("request");
                    Capture("http-small");
                    var copy = Named("WebCopy");
                    double edge = copy.TranslatePoint(default, scroll)!.Value.Y + copy.Bounds.Height;
                    Check(edge < scroll.Viewport.Height + 1, $"HTTP text controls below fold {edge}/{scroll.Viewport.Height}");
                }
                if (i == 2)
                {
                    vm.ServerEditor = 0;
                    Fit("custom");
                    Capture("http-server");
                }
            }
            vm.Tab = 2; vm.ServerEditor = 1; Pump(130);
            vm.Registered = "PLC1";
            Hit("WebRemoveDevice");
            Check(vm.Devices.Length == 0, "Remove device");
            Hit("WebStop");
            Check(!live.IsServerRunning && !live.IsConnected, "Service did not close");
        }
        finally { Await(window.CloseDocumentsAsync()); }
        if (baseline && reference != null && publishedDevice != null)
            File.WriteAllText("docs/baseline/published-http.json", JsonSerializer.Serialize(new
            {
                source = "Installed HSL 13.0.4 FormHttpClient buttons and native Avalonia buttons with isolated loopback HTTP recorder",
                comparison = "HSL /Apis method and path, then method, path/query, Content-Type, X-Fixture, disabled X-Omit, body and response bytes, displayed result. Framework transport headers excluded.",
                original = reference,
                avalonia = current,
                originalServer = publishedDevice.Presets,
                serverDefaults = presets,
                defaultHtml = listener.ApiBody
            }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"HTTP UI: {current.Messages.Length} requests, 200 history, private and saved requests, register, write/read 824, calls and registry, 1000x700. Reference = {published}.");
    }
}
