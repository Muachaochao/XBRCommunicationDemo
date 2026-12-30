using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Xbr.Communication;
using Xbr.Serial;

namespace Xbr.Studio;

public sealed partial class StudioWindow : Window
{
    private readonly DispatcherTimer timer = new();
    private readonly List<PlcPoint> points = new();
    private readonly Dictionary<string, Button> drivers = new();
    private PlcDriver driver = XbrDrivers.Get("modbus-tcp");
    private DeviceSettings options;
    private SerialLink? serial;
    private StudioSession? session;
    private CancellationTokenSource? active;
    private bool connecting, busy, stopping, polling, frozen, readyToClose;
    private int view, selected, interval = 500;
    private (string? host, string? port, string? station, object? order) savedInputs;
    private FrameTrace[] recent = [];
    private TaskCompletionSource? idle;
    private static readonly string VersionText = typeof(PlcClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.1.0";

    internal StudioSession? Current => session;
    internal bool IsPolling => polling;
    internal bool Busy => busy || connecting || stopping;
    internal int Samples => Plot.Count;
    internal IReadOnlyList<PlcPoint> Points => points;
    internal string SelectedId => driver.Id;
    internal bool Confirming => Overlay.IsVisible;
    private static IBrush Ink(string hex) => Brush.Parse(hex);
    private static string S(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static int N(string? text, int min, int max, string label) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max
            ? n : throw new FormatException($"{label}范围为 {min} 到 {max}。");

    public StudioWindow()
    {
        InitializeComponent();
        options = driver.Defaults;
        SdkVersion.Text = VersionText.Replace("-preview.", " p");
        OrderBox.ItemsSource = Enum.GetValues<WordOrder>();
        TypeBox.ItemsSource = Enum.GetValues<PlcDataType>();
        PointType.ItemsSource = Enum.GetValues<PlcDataType>();
        Bits.ItemsSource = new[] { 5, 6, 7, 8 };
        ParityBox.ItemsSource = Enum.GetValues<System.IO.Ports.Parity>();
        StopBitsBox.ItemsSource = Enum.GetValues<System.IO.Ports.StopBits>().Where(x => x != System.IO.Ports.StopBits.None).ToArray();
        TypeBox.SelectionChanged += (_, _) => CountLabel.Text = TypeBox.SelectedItem is PlcDataType.String or PlcDataType.Hex ? "字数" : "数量";
        ConfigurePeriod(500);
        Period.SelectionChanged += (_, _) =>
        {
            if (Period.SelectedItem is not string chosen) return;
            interval = int.Parse(chosen.Split(' ')[0], CultureInfo.InvariantCulture);
            timer.Interval = TimeSpan.FromMilliseconds(interval);
        };
        timer.Tick += async (_, _) =>
        {
            if (polling && !Busy && !Overlay.IsVisible) await ScanAsync();
        };
        Search.TextChanged += (_, _) => BuildDrivers();
        Demo.Click += async (_, _) => await StartAsync(true);
        Connect.Click += async (_, _) => await StartAsync(false);
        Disconnect.Click += async (_, _) => await StopAsync();
        MonitorTab.Click += (_, _) => SwitchView(0);
        FramesTab.Click += (_, _) => SwitchView(1);
        CodeTab.Click += (_, _) => SwitchView(2);
        ClearTrend.Click += (_, _) => ResetChart();
        PollButton.Click += async (_, _) => await TogglePollingAsync();
        Read.Click += async (_, _) => await ReadOnceAsync();
        Write.Click += async (_, _) => await RequestWriteAsync();
        AddPoint.Click += (_, _) => Edit(false);
        EditPoint.Click += (_, _) => Edit(true);
        RemovePoint.Click += (_, _) => DeletePoint();
        OpenConfig.Click += async (_, _) => await FileActionAsync(OpenWorkspaceAsync);
        SaveConfig.Click += async (_, _) => await FileActionAsync(() => SaveAsync(false));
        ExportCsv.Click += async (_, _) => await FileActionAsync(() => SaveAsync(true));
        CopyCode.Click += async (_, _) => await CopyAsync(CodeText.Text);
        CopyFrames.Click += async (_, _) => await CopyAsync(FrameText.Text);
        ClearFrames.Click += (_, _) =>
        {
            session?.ClearFrames();
            recent = [];
            RenderFrames(true);
            FrameCount.Text = "0";
        };
        FrameFilter.TextChanged += (_, _) => RenderFrames(true);
        Freeze.Click += (_, _) =>
        {
            frozen = !frozen;
            Freeze.Content = frozen ? "恢复滚动" : "暂停滚动";
            if (!frozen) RenderFrames(true);
        };
        Settings.Click += (_, _) => EditSettings();
        Transport.SelectionChanged += (_, _) => SerialEditor.IsVisible = Transport.SelectedIndex == 1 && driver.SupportsStream;
        CloseOverlay.Click += (_, _) => HideDialog();
        CancelDialog.Click += (_, _) => HideDialog();
        ApplyDialog.Click += async (_, _) => await SubmitDialogAsync();
        SizeChanged += (_, _) => ResizeWorkspace();
        KeyDown += Shortcuts;
        Closing += CloseWindow;
        SetDriver(driver);
        BuildDrivers();
    }

    private void ConfigurePeriod(int ms)
    {
        interval = ms;
        var choices = new[] { 100, 250, 500, 1000, 2000, 5000, ms }.Distinct().Order().Select(v => $"{v} ms").ToArray();
        Period.ItemsSource = choices;
        Period.SelectedItem = $"{ms} ms";
        timer.Interval = TimeSpan.FromMilliseconds(ms);
    }

    private void ResizeWorkspace()
    {
        bool compact = Bounds.Width < 1160;
        Shell.ColumnDefinitions[0].Width = new GridLength(compact ? 193 : 226);
        OpenCaption.IsVisible = SaveCaption.IsVisible = SettingsCaption.IsVisible = AddCaption.IsVisible = !compact;
        SpanLabel.IsVisible = Bounds.Width >= 1110;
        TargetLabel.IsVisible = Bounds.Width > 1190;
        bool small = Bounds.Height < 806;
        RightPane.RowDefinitions[0].Height = new GridLength(small ? 57 : 68);
        ContentArea.Margin = small ? new Thickness(16, 10, 16, 8) : new Thickness(20, 16, 20, 12);
        ContentArea.RowDefinitions[1].Height = new GridLength(small ? 47 : 52);
        ReadBar.Padding = small ? new Thickness(14, 7) : new Thickness(16, 11, 16, 12);
        ConnectionBar.Padding = small ? new Thickness(14, 7) : new Thickness(17, 13, 17, 15);
        ActiveBar.Padding = small ? new Thickness(14, 8) : new Thickness(17, 12);
        MonitorView.RowSpacing = small ? 8 : 12;
        PointGrid.RowDefinitions[0].Height = new GridLength(small ? 38 : 44);
        PointGrid.RowDefinitions[1].Height = new GridLength(small ? 27 : 31);
        MonitorView.RowDefinitions[1].Height = small ? new GridLength(Math.Clamp((Bounds.Height - 305) * .5, 185, 219)) : new GridLength(1.12, GridUnitType.Star);
        foreach (var row in rows) row.Button.Height = small ? 29 : 38;
    }

    private void BuildDrivers()
    {
        var search = (Search.Text ?? "").Trim();
        DriverList.Children.Clear();
        drivers.Clear();
        static string Display(string family) => family switch
        {
            "Mitsubishi" => "三菱  MITSUBISHI", "Siemens" => "西门子  SIEMENS", "Omron" => "欧姆龙  OMRON",
            "Keyence" => "基恩士  KEYENCE", "Panasonic" => "松下  PANASONIC", "Fuji" => "富士  FUJI",
            "Fatek" => "永宏  FATEK", "Modbus PLC" => "MODBUS  地址映射", _ => family.ToUpperInvariant()
        };
        static string Aliases(string id) => id switch
        {
            "s7" => "S7-1200 S7-1500 S7-300 S7-400 S7200 S71200 S71500 S7300 S7400",
            "d-rtu" => "英威腾 麦格米特", "inovance-rtu" => "汇川", "xinje-rtu" => "信捷",
            "dvp-rtu" or "dvp-ascii" => "台达 维控", _ => ""
        };
        foreach (var group in XbrDrivers.All.Where(d => $"{d.Id} {d.Name} {Display(d.Family)} {Aliases(d.Id)} {d.Transport}"
            .Contains(search, StringComparison.OrdinalIgnoreCase)).GroupBy(d => d.Family))
        {
            DriverList.Children.Add(new TextBlock
            {
                Text = Display(group.Key), Foreground = Ink("#8EA6C7"), FontSize = 11, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(10, drivers.Count == 0 ? 5 : 14, 0, 4), LetterSpacing = .55
            });
            foreach (var entry in group)
            {
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("17,*"), ColumnSpacing = 10 };
                line.Children.Add(new Symbol { Kind = entry.Transport == DriverTransport.SerialGateway ? "plug" :
                    entry.Family == "Modbus" ? "network" : "chip", Width = 16, Height = 16 });
                var label = new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 };
                Grid.SetColumn(label, 1);
                line.Children.Add(label);
                var button = new Button { Content = line, Tag = entry.Id };
                button.Classes.Add("driver");
                button.Classes.Set("active", driver == entry);
                ToolTip.SetTip(button, $"{entry.Name}    {entry.Id}");
                button.Click += (_, _) => ChooseDriver(entry);
                drivers.Add(entry.Id, button);
                DriverList.Children.Add(button);
            }
        }
        if (drivers.Count == 0)
            DriverList.Children.Add(new TextBlock { Text = "未找到匹配的驱动", Foreground = Ink("#A9BEDC"), Margin = new Thickness(10, 12) });
        DriverCount.Text = search.Length == 0 ? S(drivers.Count) : $"{drivers.Count} / {XbrDrivers.All.Count}";
        DriverScroller.Offset = default;
    }

    private void ChooseDriver(PlcDriver next)
    {
        if (driver == next || stopping || connecting || Overlay.IsVisible) return;
        if (session == null && !dirty) { SetDriver(next); return; }
        ShowWarning("切换设备驱动", "切换后将断开当前连接，并恢复新驱动的默认点表。",
            $"当前驱动    {driver.Name}\n目标驱动    {next.Name}\n\n未保存的连接参数和点表不会带到新驱动。", "切换", async () =>
            {
                HideDialog();
                await StopAsync();
                SetDriver(next);
            });
    }

    internal void SetDriver(PlcDriver next)
    {
        if (session != null || Busy) throw new InvalidOperationException("请先断开当前连接。");
        driver = next;
        DriverTitle.Text = next.Name;
        options = next.Defaults;
        serial = null;
        ShowEndpoint(options, serial);
        points.Clear();
        var names = new[] { "目标转速", "实际转速", "驱动温度", "生产计数" };
        for (int i = 0; i < next.Examples.Count; i++)
            points.Add(new(i < names.Length ? names[i] : $"点位 {i + 1}", next.Examples[i]));
        selected = 0;
        RebuildRows();
        PopulateEditor(points[0]);
        WriteValue.Text = "";
        foreach (var (id, button) in drivers) button.Classes.Set("active", id == next.Id);
        ClearHistory();
        SwitchView(0);
        dirty = false;
        SetStatus($"已选择 {driver.Name}。按 F5 可在本机试用。");
        UpdateState();
    }

    internal async Task OpenDemoAsync(string id)
    {
        try { SetDriver(XbrDrivers.Get(id)); await StartAsync(true); }
        catch (Exception e) { SetStatus(e.Message, true); }
    }

    private async void Shortcuts(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (Overlay.IsVisible)
        {
            if (e.Key == Key.Escape) { e.Handled = true; HideDialog(); }
            return;
        }
        if (e.Key == Key.F5) { e.Handled = true; await StartAsync(true); }
        else if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.K: Search.Focus(); Search.SelectAll(); break;
                case Key.S when !connecting: await FileActionAsync(() => SaveAsync(false)); break;
                case Key.O when session == null && !Busy: await FileActionAsync(OpenWorkspaceAsync); break;
                case Key.Enter: await ReadOnceAsync(); break;
                default: return;
            }
            e.Handled = true;
        }
    }

    private async void CloseWindow(object? sender, WindowClosingEventArgs e)
    {
        if (readyToClose) return;
        if (!Busy && session == null) { timer.Stop(); return; }
        e.Cancel = true;
        if (closing) return;
        closing = true;
        await StopAsync();
        readyToClose = true;
        Dispatcher.UIThread.Post(Close);
    }

    private void SetStatus(string message, bool error = false)
    {
        Notice.Text = message.ReplaceLineEndings(" ");
        ToolTip.SetTip(Notice, message);
        Notice.Foreground = Ink(error ? "#BF362D" : "#566A83");
        NoticeSymbol.Foreground = Ink(error ? "#DD5345" : "#276CE6");
    }
}
