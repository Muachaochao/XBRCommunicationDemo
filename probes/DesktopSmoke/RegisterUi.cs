using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Xbr.Communication;
using Xbr.Desktop.ViewModels;

internal static partial class Program
{
    private static void CheckRegisterUi(WorkspaceViewModel shell, bool published, bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var steps = DeviceUiStep.ForRadix().ToArray();
        var original = published ? CaptureOriginal(2, display: true) : null;
        var fixture = new Fixture("normal");
        var vm = window.OpenDevice("FormModbus");
        void Press(Control button)
        {
            button.BringIntoView();
            Pump(65);
            Check(button.IsEffectivelyEnabled, button.Name + " disabled");
            Click(button);
        }
        void Select(string name) => Press(Named(name));
        void Perform(string type, bool write = false)
        {
            var control = Named(write ? "WriteTypes" : "ReadTypes").GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .Single(b => b.DataContext is TypeAction action && action.Value == type);
            Press(control);
            WaitUntil(() => !vm.IsBusy, "Operation still busy");
            Check(!vm.HasError, vm.LastAction);
        }
        try
        {
            vm.Host = "127.0.0.1";
            vm.Port = fixture.Port.ToString();
            Execute(vm.ConnectCommand);
            Check(vm.IsConnected && vm.HasTypeButtons, "Modbus not connected");
            Select("TypeLayout");
            Check(vm.UseTypeButtons && vm.WriteActions.Length == 12 && vm.ReadActions.Length == 12, "Missing quick actions");
            Check(!vm.WriteActions.Single(action => action.Value == "Byte").Supported, "Ambiguous byte writer was enabled");
            List<object> evidence = [];
            var observed = new List<string>();
            var frames = new List<string>();
            foreach (var step in steps)
            {
                vm.Address = step.Address;
                vm.InputLength = step.Length.ToString();
                if (step.Write) vm.WriteValue = step.Value;
                if (step.Radix != vm.ReplyRadix) Select(step.Radix == 1 ? "ReplyHex" : "ReplyBit");
                var prior = fixture.RequestCount;
                Perform(step.Type, step.Write);
                Check(vm.DataType == step.Type && vm.ReplyRadix == step.Radix && fixture.RequestCount == prior + 1, step.Operation + " click");
                int i = observed.Count;
                var display = step.Write ? "OK" : ((TextBox)Named("ReplyText")).Text!;
                Check(step.Write ? vm.WriteSuccessCount == 1 : display.Length > 0 && display == vm.ReplyText, "Result display " + i);
                observed.Add(display);
                if (original != null)
                {
                    var source = original.Values[i];
                    var request = fixture.Frames.Last();
                    var response = fixture.Responses.Last();
                    static string Decimal(string text) => text.Trim('[', ']').Replace(" ", "");
                    bool equal = (step.Radix == 0 ? Decimal(source) == Decimal(display) : source == display) &&
                        original.Requests[i] == request && original.Responses[i] == response;
                    Console.WriteLine($"{step.Radix} {step.Operation} {equal} {display}");
                    evidence.Add(new { step.Operation, step.Address, step.Length, step.Radix, source, display, request, response, equal });
                    Check(equal, $"Display differs {i} {step.Operation}: {source} / {display}, {original.Requests[i]} / {request}");
                }
                frames.Add(fixture.Frames.Last());
            }
            Check(vm.ReadSuccessCount == 21 && vm.WriteSuccessCount == 1 && vm.IoStats.Contains("22 次"), "Counter mismatch");
            Check(vm.ReplyText.Length == 71 && vm.ReplyText.Contains(' '), "64-bit LSB display");
            if (original != null)
            {
                Check(original.Values.Length == 22 && original.Responses.Length == 22 && original.Requests.SequenceEqual(frames), "Missing original traffic");
                if (baseline) File.WriteAllText("docs/baseline/published-register-display.json", JsonSerializer.Serialize(new
                {
                    source = "HslCommunicationDemo 13.0.4 FormModbus, UserControlReadWriteOp",
                    normalization = "For Dec ignore outer array brackets and spaces. Compare Hex and Bit exactly. Compare both Modbus TCP packets excluding transaction id.",
                    cases = evidence
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            Select("ReplyDec");
            vm.Address = "100";
            vm.InputLength = "4";
            Perform("Int16");
            Perform("Int16");
            Perform("Int16");
            Check(vm.ReplyText == "1, -2, 256, 32767", vm.ReplyText);
            long before = fixture.RequestCount;
            Select("ReplyHex");
            Check(vm.ReplyText == "[0x1,0xFFFE,0x100,0x7FFF]", vm.ReplyText);
            Capture("read-by-type");
            Select("ReplyHistory");
            Select("FoldReplies");
            ((TextBox)Named("ReplySearch")).Text = "Int16";
            Pump(140);
            Check(vm.FoldReplies && vm.ReplyText.Contains("[3] [100]") && !vm.ReplyText.Contains("Int32"), "Fold or filter failure");
            string expectedCopy = vm.ReplyText;
            Select("CopyReply");
            var copied = window.Clipboard!.TryGetTextAsync();
            Await(copied);
            Check(copied.Result == expectedCopy, "Read history clipboard");
            Capture("read-history");
            Select("ReplyExample");
            Check(vm.ShowReplyCode && vm.ReplyCode.Contains("device.ReadInt16(\"100\", 4)") &&
                ((TKCode.Arc.CodeBlock)Named("ReplySnippet")).Code == vm.ReplyCode, "C# snippet");
            Capture("read-example");
            Check(fixture.RequestCount == before, "Changing display sent traffic");
            Select("ReplyCurrent");
            vm.SeparateWriteAddress = true;
            vm.WriteAddress = "140";
            vm.WriteValue = "[2:5]";
            Perform("UInt16", true);
            Select("ReplyExample");
            Check(vm.ReplyCode.Contains("device.Write(\"140\", new ushort[] { 2, 3, 4, 5 })"), vm.ReplyCode);
            vm.Address = "140";
            Perform("UInt16");
            Check(vm.Result == "2, 3, 4, 5", "Separate address readback");
            window.Width = 1000; window.Height = 700; shell.Dark = true;
            vm.ShowLog = false;
            Pump(270);
            var scroll = (ScrollViewer)Named("BodyScroll");
            void Fits() => Check(scroll.Extent.Width <= scroll.Viewport.Width + 2, "Read page too wide " + scroll.Extent + " / " + scroll.Viewport);
            Fits();
            Named("ReplySnippet").BringIntoView(); Pump(100);
            Capture("read-example-small");
            Select("ReplyHistory");
            Fits();
            Select("ClearReplies");
            Check(vm.ReplyText == "" && vm.IoStats.Contains("尚无") && vm.ReadSuccessCount == 0, "Clear results");
            Select("NormalLayout");
            Check(!vm.UseTypeButtons && Named("ReadButton").IsEffectivelyEnabled, "Return to standard layout");
            Fits();
            Execute(vm.DisconnectCommand);
            Check(!vm.IsConnected && !vm.CanOperate && !vm.IsPolling, "Disconnect");
            Console.WriteLine($"Register UI: {observed.Count} operations, display, clipboard, folding, code, history, quiet edits and minimum width passed.");
        }
        finally
        {
            Await(window.CloseDocumentsAsync());
            Await(fixture.DisposeAsync().AsTask());
        }
    }
}
