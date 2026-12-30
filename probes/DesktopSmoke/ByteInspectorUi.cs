using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void VerifyByteInspector(WorkspaceViewModel shell)
    {
        int checks = 0;
        void Test(bool ok, string field) { Check(ok, "Byte inspector · " + field); checks++; }
        void Press(string key)
        {
            Pump(60);
            var control = Named(key); control.BringIntoView(); Pump(90);
            Test(control.IsEffectivelyEnabled, key + " disabled");
            Click(control);
        }
        void Shot(string key)
        {
            window.MouseMove(new Point(300, 8)); Pump(280);
            var scroll = (ScrollViewer)Named("ByteScroll");
            Test(scroll.Extent.Height <= scroll.Viewport.Height + 2, $"height {scroll.Extent}/{scroll.Viewport}");
            Test(scroll.Extent.Width <= scroll.Viewport.Width + 2, $"overflow {scroll.Extent}/{scroll.Viewport}");
            var view = scroll.GetVisualAncestors().OfType<Xbr.Desktop.Views.ByteInspectorView>().First();
            foreach (var item in view.GetVisualDescendants().OfType<TKCode.Arc.Button>().Where(c => c.IsEffectivelyVisible))
            {
                var pos = item.TranslatePoint(default, view)!.Value;
                Test(pos.X >= 0 && pos.X + item.Bounds.Width <= view.Bounds.Width + 1, "cropped " + item.Name);
            }
            Capture(key);
        }
        var vm = window.OpenDevice("FormModbus");
        ByteInspectorViewModel Snapshot() => vm.Inspection ?? throw new Exception("Byte inspector did not open · " + vm.LastAction);
        try
        {
            vm.ServerPort = FreePort().ToString();
            Execute(vm.StartServerCommand); vm.UseSimulatorAsClientCommand.Execute(null);
            if (!vm.TraceRecording) Execute(vm.ToggleTraceCommand);
            vm.RecordFrames = true;
            Execute(vm.ConnectCommand);
            Test(vm.IsConnected && vm.IsServerRunning && !vm.HasError, vm.LastAction);
            vm.SelectedTab = 1; vm.BatchAddress = "100"; vm.BatchCount = "100"; vm.BatchDisplay = "Hex";
            Test(!vm.CanInspectBatch, "stale batch");
            var raw = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();
            "XBR-TCP"u8.CopyTo(raw.AsSpan(16));
            byte[] prefix = [0x41, 0xCC, 0, 0];
            prefix.CopyTo(raw, 0);
            vm.BatchContent = Convert.ToHexString(raw);
            Execute(vm.WriteBatchCommand);
            Test(!vm.HasError, "write " + vm.LastAction);
            Execute(vm.ReadBatchCommand);
            Test(!vm.HasError && vm.CanInspectBatch && vm.BatchInfo.Contains("200"), vm.BatchInfo + " " + vm.LastAction);
            vm.BatchReverse = true; Execute(vm.RenderBatchCommand);
            vm.BatchContent = "edit 9988";
            vm.BatchAddress = "101";
            Press("InspectBatchBytes");
            var view = Snapshot();
            Test(view.Title.Contains("100") && view.Size == 200 && view.Sample.Single == "25.5", "original read cache " + view.Title + " " + view.Size + " " + view.Sample.Single);
            Test(vm.TableOverlay && view.CanAdd && !view.HasPayload, "overlay commands");
            Press("PacketByte4");
            Test(view.Position == 4 && view.Sample.Unsigned16 == "1029", "unaligned click");
            Shortcut(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Test(view.Position == 5, "key right");
            Shortcut(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Test(view.Position == 21 && view.Sample.Text.StartsWith("CP"), "key down " + view.Position);
            Press("PacketByte4");
            foreach (var (order, word) in new[] { (1, "1284"), (2, "1029"), (3, "1284"), (0, "1029") })
            {
                Press("Order" + order);
                Test(view.Order == order && view.Sample.Unsigned16 == word, "order " + order);
            }
            view.Offset = 0;
            Shot("bytes-batch");
            Press("BytePageNext");
            Test(view.Position == 128 && view.Page.Length == 72 && !view.HasNext && view.Page[0] == 128, "page two");
            Press("PacketByte71");
            Test(view.Position == 199 && view.Sample.Unsigned8 == "199" && view.Sample.Unsigned16 == "—", "last byte");
            Press("AddOffset");
            Test(vm.Inspection == view && view.Status.Contains("不足") && vm.BatchParseRows.Count == 0, "reject incomplete");
            Press("BytePagePrev");
            Test(view.Position == 0, "previous page");
            view.Search = "7F 80";
            Press("LocateHex");
            Test(view.Position == 127 && view.Sample.Unsigned16 == "32640", "match across pages");
            view.Search = "FF FF";
            Press("LocateHex");
            Test(view.Status.Contains("未找到") && view.Position == 127, "not found");
            view.Search = "1g";
            Press("LocateHex");
            Test(view.Status.Contains("十六进制") && view.Position == 127, "invalid finder");
            view.Search = "58 42 52";
            Press("LocateHex");
            Test(view.Position == 16 && view.Sample.Text.StartsWith("XBR-TCP"), "text " + view.Sample.Text);
            view.Offset = 4;
            Press("AddOffset");
            Test(!vm.TableOverlay && vm.Inspection == null && vm.BatchParseEnabled && vm.BatchParseRows.Count == 1 &&
                vm.BatchParseRows[0] is { Type: "ushort", ByteIndex: "4" } && vm.BatchContent == "edit 9988", "append parse row");
            vm.BatchAddress = "100"; vm.BatchReverse = false;
            Execute(vm.RenderBatchCommand);
            Test(vm.BatchParseRows[0].Value == "1029" && vm.BatchCode.Contains("TransUInt16"), "parse cache " + vm.BatchParseRows[0].Value);
            vm.ShowClientTraceCommand.Execute(null);
            WaitUntil(() => { vm.RefreshClientDisplay(); return vm.TraceRows.Any(f => !f.IsTx && f.Length == 209); }, "response missing " + vm.TraceSummary);
            vm.SelectedTrace = vm.TraceRows.First(f => !f.IsTx && f.Length == 209);
            var frozen = vm.SelectedTrace.Content;
            Press("InspectClientBytes");
            view = Snapshot();
            Test(view.HasPayload && view.PayloadAt == 9 && !view.CanAdd && view.Description.Contains("FC03"), "FC03 " + view.Description);
            Press("PayloadOffset");
            Test(view.Sample.Single == "25.5" && view.Position == 9, "read data");
            var oldCount = vm.TraceRows.Length;
            vm.Address = "101"; vm.DataType = "Int16"; vm.Length = "1";
            Execute(vm.ReadCommand);
            WaitUntil(() => { vm.RefreshClientDisplay(); return vm.TraceRows.Length > oldCount; }, "no new rows");
            Test(vm.Inspection == view && view.Position == 9 && view.Size == 209 && view.Sample.Single == "25.5", "snapshot changed by incoming frame");
            window.Width = 1000; window.Height = 700; shell.Dark = true;
            Pump(300); Shot("bytes-response-small");
            Shortcut(PhysicalKey.Escape, RawInputModifiers.None);
            Test(!vm.TableOverlay && vm.SelectedTab == 5, "escape");
            vm.SelectedTab = 4; vm.ServerPane = 2;
            WaitUntil(() => { vm.RefreshServerDisplay(); return vm.ServerFrames.Any(f => !f.IsReceive && f.Length == 209); }, "server response missing");
            vm.SelectedFrame = vm.ServerFrames.First(f => !f.IsReceive && f.Length == 209);
            Test(vm.SelectedFrame.Hex == frozen, "server/client raw mismatch");
            Press("InspectServerBytes"); Press("PayloadOffset");
            Test(Snapshot().Position == 9 && Snapshot().Sample.Single == "25.5", "response parity");
            Press("CloseBytes");
            vm.SelectedFrame = vm.ServerFrames.First(f => f.IsReceive && f.Length == 213);
            Press("InspectServerBytes"); Press("PayloadOffset");
            Test(Snapshot().Position == 13 && Snapshot().Sample.Single == "25.5" && Snapshot().Description.Contains("FC16"), "FC16 request");
            window.Height=680;Pump(300);
            Shot("bytes-server-small");
            Press("CloseBytes");
            Test(vm.IsConnected && vm.IsServerRunning && vm.Inspection == null && vm.SelectedTab == 4, "back");
            Execute(vm.DisconnectCommand);
            Execute(vm.ConnectCommand);
            Test(!vm.CanInspectBatch && vm.IsConnected, "batch on reconnect");
            Console.WriteLine($"Bytes · {checks} UI checks · 200 bytes, FC03 response and FC16 request, search, freeze, reuse.");
        }
        finally { Await(window.CloseDocumentsAsync()); }
    }
}
