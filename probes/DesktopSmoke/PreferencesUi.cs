using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xbr.Desktop.Models;
using Xbr.Desktop.ViewModels;
using Xbr.Desktop.Views;

internal static partial class Program
{
    private static void CheckPreferences(WorkspaceViewModel shell, WorkspaceStore store, bool published, bool baseline)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var original = published ? CaptureOriginal(2, preferences: true) : null;
        var fixture = new Fixture("table", includeTransaction: true);
        var options = shell.Options;
        var defaults = new[] {options.PinWindow,options.ConfirmExit,options.FixedPanel,options.ShowMilliseconds,
            options.QuietWrite,options.ContinueTimers,options.BoolAsBits}.Select(b => b.ToString()).ToArray();
        Check(!options.RememberWindow && defaults.All(d => d == "False"), "Factory preferences");
        if (original != null) Check(defaults.SequenceEqual(original.Presets!), "Installed defaults");
        var current = new List<string>();
        var vm = window.OpenDevice("FormModbus");
        var drawer = window.FindControl<TKCode.Arc.Drawer>("OptionsDrawer")!;
        var quit = window.FindControl<TKCode.Arc.Dialog>("QuitDialog")!;
        void Press(string name)
        {
            var control = Named(name);
            control.BringIntoView();
            Pump(140);
            Click(control);
        }
        void ShowOptions()
        {
            Shortcut(PhysicalKey.Comma);
            Pump(450);
            Check(drawer.IsOpen, "Settings shortcut");
        }
        void DismissOptions()
        {
            Shortcut(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(460);
            Check(!drawer.IsOpen, "Dismiss settings");
        }
        void ReadGroup(bool digits)
        {
            string pattern = digits ? "[HH:mm:ss.fff] " : "[HH:mm:ss] ";
            current.Add(pattern);
            foreach (int size in new[] { 1, 5, 9 })
            {
                vm.Address = "10";
                vm.DataType = "Bool";
                vm.InputLength = size.ToString();
                Press("ReadButton");
                WaitUntil(() => !vm.IsBusy, "Read still active");
                Check(!vm.HasError, vm.LastAction);
                var display = ((TextBox)Named("ReplyText")).Text!;
                Check(display == vm.ReplyText, "Current display");
                current.Add(display);
                string prefix = vm.Logs[0][..pattern.Length];
                Check(DateTime.TryParseExact(prefix, pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out _), "Log time " + prefix);
            }
            vm.ReplySection = 1;
            Pump(55);
            Check(vm.ReplyText.Contains(current[^1]) && DateTime.TryParseExact(vm.ReplyText[..pattern.Length],
                pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out _), "History " + vm.ReplyText);
            vm.ReplySection = 0;
        }
        try
        {
            vm.Host = "127.0.0.1";
            vm.Port = fixture.Port.ToString();
            vm.ShowLog = false;
            Execute(vm.ConnectCommand);
            Check(vm.IsConnected, vm.LastAction);
            ReadGroup(false);
            Check(current[^1] == "[True,False,True,False,True,False,True,False,True]", string.Join("|", current));
            ShowOptions();
            Press("OptionPinWindow");
            Press("OptionRememberWindow");
            Press("OptionFixedPanel");
            Press("OptionConfirmExit");
            Check(window.Topmost && options.RememberWindow && options.FixedPanel && options.ConfirmExit, "Window options");
            Press("OptionShowMilliseconds");
            Press("OptionBoolAsBits");
            Check(options.ShowMilliseconds && options.BoolAsBits, "Read options");
            window.MouseMove(new Avalonia.Point(180, 28));
            Capture("preferences");
            DismissOptions();
            Check(Math.Abs(Named("PageBody").Bounds.Width - 960) < 1, "Fixed width");
            Check(vm.ReplyText == "101010101" && fixture.RequestCount == 3, "Display change must not repeat read");
            ReadGroup(true);
            Check(current[^1] == "101010101", string.Join("|", current));
            var requests = fixture.Frames.ToArray();
            var responses = fixture.Responses.ToArray();
            Check(requests.Length == 6 && responses.Length == 6, "Preference requests");
            if (original != null)
            {
                Check(original.Values.SequenceEqual(current), "Installed values " + string.Join("|", original.Values) + " / " + string.Join("|", current));
                Check(original.Requests.SequenceEqual(requests) && original.Responses.SequenceEqual(responses), "Raw Bool packets");
                if (baseline)
                    File.WriteAllText("docs/baseline/published-preferences.json", JsonSerializer.Serialize(new
                    {
                        source = "Installed HSL 13.0.4 settings, time formatter and FormModbus Bool handlers. XBR uses the settings drawer and read buttons.",
                        scope = "Compared the timestamp format using real samples, excluding wall clock. Socket fixture returns 0x55. All bytes including transaction IDs compared. Repeated display changes make no request.",
                        fields = new[] { "TopMost", "ConfirmCloseWindow", "PenelSizeFixed", "ShowTimeOfMilliseconds", "WriteSuccessNotShowWindow", "TimerReadWriteFailedContinue", "BoolResultRender01" },
                        original,
                        actual = new { defaults, current, requests, responses }
                    }, new JsonSerializerOptions { WriteIndented = true }));
            }
            vm.DataType = "Int16";
            vm.Address = "100";
            vm.WriteValue = "151";
            Press("WriteButton");
            WaitUntil(() => !vm.IsBusy, "Write still active");
            Pump(250);
            Check(vm.WriteSuccessCount == 1 && !vm.HasError, "Manual write");
            Check(TKCode.Arc.ToastHost.GetService(window).Count == 1 && window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "写入成功"), "Missing write toast");
            Capture("write-feedback");
            // Run the dispatcher loop for the component's native timers.
            window.MouseMove(new Avalonia.Point(42, 26));
            using (var timer = new CancellationTokenSource(3200))
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(timer.Token);
            Pump(100);
            var toastHost = TKCode.Arc.ToastHost.GetStack(window);
            Check(toastHost.Count == 0, $"Toast should dismiss. active={window.IsActive} hovered={toastHost.IsPointerOver} count={toastHost.Count}");
            window.Width = 1000;
            window.Height = 700;
            shell.Dark = true;
            Pump(350);
            Check(Named("PageBody").Bounds.Width < 720, "Fixed panel can shrink");
            ShowOptions();
            Press("OptionQuietWrite");
            Press("OptionContinueTimers");
            Check(options.ContinueTimers && vm.ContinueReadErrors && options.QuietWrite, "Timer defaults in current page");
            var restore = new WorkspaceViewModel(store);
            Check(restore.Options.QuietWrite && restore.Options.BoolAsBits && restore.Options.ShowMilliseconds &&
                restore.Options.ContinueTimers && restore.Options.ConfirmExit && restore.Options.PinWindow && restore.Options.FixedPanel &&
                restore.Options.RememberWindow, "Saved preferences");
            Named("OptionsReset").BringIntoView();
            Pump(250);
            Capture("preferences-small");
            DismissOptions();
            Press("WriteButton");
            WaitUntil(() => !vm.IsBusy, "Quiet write");
            Pump(250);
            Check(vm.WriteSuccessCount == 2 && TKCode.Arc.ToastHost.GetService(window).Count == 0, "Quiet mode");
            vm.Address = "900";
            vm.WriteValue = "{1:5}";
            vm.WriteInterval = "75";
            vm.WriteLimit = "3";
            var count = fixture.RequestCount;
            vm.ReviewRepeatedWriteCommand.Execute(null);
            Check(vm.WriteReview && vm.WritePreviewText.Contains("失败继续") && fixture.RequestCount == count, "Timer warning");
            vm.ConfirmRepeatedWriteCommand.Execute(null);
            WaitUntil(() => !vm.IsPolling, "Three rejected writes");
            Check(vm.HasError && vm.WriteFailureCount == 3 && vm.WriteSuccessCount == 0 && fixture.RequestCount == count + 3, vm.WriteProgress);
            Check(fixture.Frames.TakeLast(3).Select(frame => frame[4..]).Distinct().Count() == 3, "Each attempted write advances the sequence");
            var second = window.OpenDevice("FormModbus");
            Check(second.ContinueReadErrors && second.FixedPanel, "New document applies settings");
            window.Close();
            Pump(430);
            Check(quit.IsOpen && vm.IsConnected && shell.DocumentCount == 2, "Exit did not prompt");
            Capture("exit-confirmation");
            Shortcut(PhysicalKey.W);
            Check(shell.DocumentCount == 2, "Hotkey leaked behind modal");
            Press("StayOpen");
            Pump(430);
            Check(!quit.IsOpen && vm.IsConnected && shell.DocumentCount == 2, "Cancel exit");
            ShowOptions();
            Press("OptionsReset");
            Check(!window.Topmost && !options.RememberWindow && !options.ContinueTimers && !second.ContinueReadErrors &&
                !vm.ContinueReadErrors && !options.ConfirmExit && !options.BoolAsBits && !options.ShowMilliseconds && !options.FixedPanel,
                "Restore all settings");
            DismissOptions();
            options.ConfirmExit = options.RememberWindow = true;
            window.Width = 1056; window.Height = 690;
            Pump(180);
            window.Close(); Pump(400);
            Press("ExitNow");
            WaitUntil(() => !window.IsVisible && !vm.IsConnected && shell.DocumentCount == 0, "Confirmed shutdown");
            var saved = store.Load().Preferences;
            Check(saved is { RememberWindow: true, Placement.Width: 1056, Placement.Height: 690 }, "Geometry " + saved.Placement);
            foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
            {
                var desktop = new Avalonia.PixelRect(-2560, 0, 2560, 1440);
                var clamped = MainWindow.FitToScreen(new(-1860, 1370, 4200, 3100, true), desktop, scale, 1000, 680);
                Check(clamped.Left < 0 && clamped.Left >= desktop.X && clamped.Top >= desktop.Y && clamped.Maximized &&
                    clamped.Top + Math.Round(clamped.Height * scale) <= desktop.Bottom &&
                    clamped.Left + Math.Round(clamped.Width * scale) <= desktop.Right, "Secondary display clamp at " + scale);
            }
            var loaded = new WorkspaceViewModel(store);
            window = new MainWindow(loaded);
            window.Show();
            Pump(320);
            Check(window.Width == 1056 && window.Height == 690 && loaded.DocumentCount == 0, "Passive size restoration");
            loaded.Options.ConfirmExit = false;
            Console.WriteLine($"Preferences: {defaults.Length} original defaults, 2 timestamp formats, 6 Bool values, 6 packet pairs, live options, write feedback, timer failures, exit and restore. Reference = {published}");
        }
        finally
        {
            shell.Options.ConfirmExit = false;
            if (window.IsVisible) { window.Model.Options.ConfirmExit = false; Await(window.CloseDocumentsAsync()); }
            Await(fixture.DisposeAsync().AsTask());
        }
    }
}
