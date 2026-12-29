using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public sealed record SignalTrace(string Name, double[] Values, string Color, bool Dashed = false);
public sealed record SignalPlot(string[] Labels, params SignalTrace[] Traces);
public sealed record SignalSample(int Index, string Value, string Result, string Amplitude);

public sealed partial class SignalBand : ObservableObject
{
    public SignalWorkspace Owner { get; }
    public SignalSnapshot? Source { get; private set; }
    public string Title => Source == null ? title : "采样波形";
    public string SourceLabel => Source == null ? "" :
        $"{Source.Tag.Name}   ·   {Source.Tag.Address}   ·   {Source.Times.Length} 点   ·   {Source.Times[0]:HH:mm:ss.fff} — {Source.Times[^1]:HH:mm:ss.fff}";
    private readonly string title;
    public bool RandomAvailable => IsNoise && Source == null;
    public bool FromHistory => Source != null;
    public string Csv() => Source?.Csv(Frame) ?? Frame.Csv();

    internal void LoadSource(SignalSnapshot snapshot)
    {
        Frame = SignalLab.Transform(snapshot.Values, (double)Factor);
        Source = snapshot;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(SourceLabel));
        OnPropertyChanged(nameof(RandomAvailable));
        OnPropertyChanged(nameof(FromHistory));
        Refresh();
    }
    public bool IsNoise { get; }
    public string ActionName => IsNoise ? "调整系数" : "逆变操作";
    public SignalFrame Frame { get; private set; }
    [ObservableProperty] private decimal factor;
    [ObservableProperty] private SignalPlot? wave;
    [ObservableProperty] private SignalPlot? spectrum;
    [ObservableProperty] private string details = "";

    internal SignalBand(SignalWorkspace owner, string title, Waveform type)
    {
        Owner = owner;
        this.title = title;
        IsNoise = type == Waveform.Noise;
        factor = IsNoise ? .002m : 0;
        Frame = IsNoise ? SignalLab.Filter(SignalLab.NoisySine(Random.Shared), (double)factor)
            : SignalLab.Transform(SignalLab.Wave(type));
        Refresh();
    }

    public void UseNoise(float[] source)
    {
        if (!RandomAvailable) throw new InvalidOperationException("请选择滤波工具。");
        Frame = SignalLab.Filter(source, (double)Factor);
        Refresh();
    }

    private void Refresh()
    {
        var labels = Enumerable.Range(0, Frame.Samples.Length).Select(i => i.ToString()).ToArray();
        SignalTrace raw = new(RandomAvailable ? "含噪信号" : "原始波形", Frame.Samples, "#E25454");
        Wave = Frame.Filtered.Length == 0 ? new(labels, raw)
            : new(labels, raw, new("滤波数据", Frame.Filtered, "#3082F6"));
        Spectrum = new(labels, new SignalTrace("频谱幅值", Frame.Spectrum, "#3082F6"));
        Details = $"峰值 k = {Frame.Peak}   ·   RMS {Frame.Rms:0.###}" +
            (Frame.Filtered.Length > 0 ? $"   ·   已应用 {Frame.Factor:0.#####}" : "");
    }

    [RelayCommand]
    private void Apply() => Owner.Perform(() =>
    {
        if (RandomAvailable) UseNoise(Array.ConvertAll(Frame.Samples, sample => (float)sample));
        else
        {
            Frame = SignalLab.Transform(Frame.Samples, (double)Factor);
            Refresh();
        }
        Owner.Session.ToolMessage($"{Title} · 已按系数 {Factor} 滤波，共 {Frame.Samples.Length} 点。");
    });

    [RelayCommand]
    private void Randomize() => Owner.Perform(() =>
    {
        UseNoise(SignalLab.NoisySine(Random.Shared));
        Owner.Session.ToolMessage($"已更新随机输入 · 已应用系数 {Factor}。");
    });
    [RelayCommand] private void Inspect() => Owner.Inspect(this, false);
    [RelayCommand] private void RootSpectrum() => Owner.Inspect(this, true);
}

public sealed partial class SignalWorkspace : ObservableObject, IDisposable
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(PidExperiment.IntervalMs) };
    private bool disposed;
    public MainViewModel Session { get; }
    public bool IsPid => Session.Page.Key == "FormPid";
    public bool IsNoise => Session.Page.Key == "FourierFilter";
    public bool IsTransform => Session.Page.Key == "FourierTransform";
    public IReadOnlyList<SignalBand> Bands { get; }
    public PidExperiment Pid { get; } = new();
    public byte[]? Png { get; private set; }

    [ObservableProperty] private Bitmap? image;
    [ObservableProperty] private SignalBand? selectedBand;
    [ObservableProperty] private string imageTitle = "";
    [ObservableProperty] private IReadOnlyList<SignalSample> samples = [];
    [ObservableProperty] private bool inspecting;
    [ObservableProperty] private bool rootView;
    [ObservableProperty] private int detailTab;
    [ObservableProperty] private int mainTab;

    public bool InLab => MainTab == 0 && !Inspecting;
    public bool InCode => MainTab == 1;
    public bool InDetail => MainTab == 0 && Inspecting;
    public bool InImage => InDetail && DetailTab == 0;
    public bool InTable => InDetail && DetailTab == 1;
    public string Title => IsPid ? "PID 闭环调节" : IsNoise ? "傅立叶滤波" : "FFT 快速离散傅立叶变换";
    public bool HistoryLoaded => IsNoise && Bands[0].FromHistory;
    public string Caption => HistoryLoaded ? "曲线快照 · 按样本序号分析" : IsPid ? "100 ms / 次" : IsNoise ? "1 024 个采样点" : "256 点 / 波形";
    public string Example => HistoryLoaded ?
        """
        using HslCommunication.Algorithms.Fourier;
        using System.Linq;

        // samples 包含最近连续有效的 2 的幂次个采样值，保留双精度。
        static double[] Analyze(double[] samples, double factor)
        {
            var spectrum = FFTHelper.FFT(samples.ToArray());
            return FFTFilter.FilterFFT(samples.ToArray(), factor);
        }
        """ : IsPid ?
        """
        using HslCommunication.Algorithms.PID;

        var pid = new PIDHelper { Kp = 0.7, Ki = 0.4, Kd = 0, DeadBand = 2 };
        pid.SetValue = 100;
        // 示例仅在本地计算，不向设备发送命令。
        using var timer = new System.Threading.PeriodicTimer(System.TimeSpan.FromMilliseconds(100));
        for (int i = 0; i < 100 && await timer.WaitForNextTickAsync(); i++)
            System.Console.WriteLine(pid.PidCalculate());
        """ : IsNoise ?
        """
        using HslCommunication.Algorithms.Fourier;
        using System;

        float[] samples = new float[1024];
        var noise = new Random();
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(Math.Sin(2 * Math.PI * i / 500) * 50 + 40);
            if (noise.Next(100) < 50) samples[i] += noise.Next(101) / 20f - 2f;
        }
        float[] filtered = FFTFilter.FilterFFT(samples, 0.002);
        """ :
        """
        using HslCommunication.Algorithms.Fourier;
        using System;
        using System.Linq;

        var samples = Enumerable.Range(0, 256).Select(i => i < 128 ? 5d : 0d).ToArray();
        // 保留原始采样以便重新计算。
        var spectrum = FFTHelper.FFT(samples.ToArray());
        var filtered = FFTFilter.FilterFFT(samples.ToArray(), 0.02);
        using var graph = FFTHelper.GetFFTImage(samples.ToArray(), 1000, 600, System.Drawing.Color.Blue);
        """;

    public SignalWorkspace(MainViewModel session)
    {
        Session = session;
        Bands = IsPid ? [] : IsNoise ? [new(this, "含噪正弦波", Waveform.Noise)] :
            [new(this, "方波", Waveform.Square), new(this, "正弦波", Waveform.Sine), new(this, "混合波", Waveform.Pulse)];
        if (IsPid)
        {
            timer.Tick += Tick;
            RefreshPid();
            Run(true);
        }
    }

    public void LoadHistory(SignalSnapshot snapshot)
    {
        if (!IsNoise) throw new InvalidOperationException("请选择傅立叶滤波。");
        Bands[0].LoadSource(snapshot);
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(HistoryLoaded));
        OnPropertyChanged(nameof(Example));
        Session.ToolMessage($"已载入 {snapshot.Values.Length} 个采样点，源设备仍由原文档管理。");
    }

    public void Perform(Action action)
    {
        if (disposed) return;
        try { Session.HasError = false; action(); }
        catch (Exception ex) { Session.HasError = true; Session.ToolMessage(ex.Message); }
    }

    partial void OnMainTabChanged(int value)
    {
        OnPropertyChanged(nameof(InCode));
        UpdatePages();
    }
    partial void OnInspectingChanged(bool value) => UpdatePages();
    partial void OnDetailTabChanged(int value) => UpdatePages();
    private void UpdatePages()
    {
        OnPropertyChanged(nameof(InLab));
        OnPropertyChanged(nameof(InDetail));
        OnPropertyChanged(nameof(InImage));
        OnPropertyChanged(nameof(InTable));
    }

    internal void Inspect(SignalBand band, bool root) => Perform(() =>
    {
        var frame = band.Frame;
        var png = SignalLab.SpectrumImage(frame.Samples, root);
        using var input = new MemoryStream(png);
        var next = new Bitmap(input);
        var old = Image;
        SelectedBand = band;
        RootView = root;
        Png = png;
        Image = next;
        old?.Dispose();
        Samples = frame.Samples.Select((value, i) => new SignalSample(i, value.ToString("G8"),
            frame.Filtered.Length == 0 ? "—" : frame.Filtered[i].ToString("G8"), frame.Spectrum[i].ToString("G8"))).ToArray();
        ImageTitle = band.Title + (root ? " · 二次根频谱" : " · 频谱");
        DetailTab = 0;
        Inspecting = true;
    });

    [RelayCommand]
    private void SwitchRoot()
    {
        if (SelectedBand != null) Inspect(SelectedBand, !RootView);
    }
    [RelayCommand]
    private void Back()
    {
        Inspecting = false;
        ReleasePreview();
    }

    private void ReleasePreview()
    {
        var old = Image;
        Image = null;
        old?.Dispose();
        Png = null;
        SelectedBand = null;
        Samples = [];
    }

    [ObservableProperty] private decimal kp = .7m;
    [ObservableProperty] private decimal ki = .4m;
    [ObservableProperty] private decimal kd;
    [ObservableProperty] private decimal deadBand = 2;
    [ObservableProperty] private decimal target = 1;
    [ObservableProperty] private bool running;
    [ObservableProperty] private bool longWindow;
    [ObservableProperty] private SignalPlot? pidPlot;
    [ObservableProperty] private string active = "";
    [ObservableProperty] private string output = "";
    [ObservableProperty] private string error = "";
    [ObservableProperty] private string setpoint = "";
    [ObservableProperty] private string elapsed = "";
    public string ToggleLabel => Running ? "暂停" : "继续";
    partial void OnRunningChanged(bool value) => OnPropertyChanged(nameof(ToggleLabel));
    partial void OnLongWindowChanged(bool value) => RefreshPid();
    private void Run(bool state)
    {
        Running = state && !disposed && IsPid;
        if (Running) timer.Start(); else timer.Stop();
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (Running) Advance();
    }

    private void Advance()
    {
        try { Pid.Tick(); RefreshPid(); }
        catch (Exception ex)
        {
            Run(false);
            Session.HasError = true;
            Session.ToolMessage(ex.Message);
        }
    }

    private void RefreshPid()
    {
        var data = Pid.Samples.TakeLast(LongWindow ? PidExperiment.Window : 100).ToArray();
        var p = Pid.Active;
        Active = $"生效参数    P  {p.Kp:G6}     I  {p.Ki:G6}     D  {p.Kd:G6}     死区  {p.DeadBand:G6}";
        var y = data.LastOrDefault()?.Output ?? 0;
        Setpoint = Pid.Goal.ToString("G7");
        Output = y.ToString("G7");
        Error = (Pid.Goal - y).ToString("G7");
        Elapsed = $"{Pid.Ticks * .1:0.0} s   ·   {data.Length} 点";
        PidPlot = new(data.Select(row => row.Seconds.ToString("0.0", CultureInfo.InvariantCulture)).ToArray(),
            new("设定值", data.Select(row => row.Setpoint).ToArray(), "#D79228", true),
            new("PID 输出", data.Select(row => row.Output).ToArray(), "#16A37F"));
    }

    [RelayCommand]
    private void ApplyPid() => Perform(() =>
    {
        Pid.Apply(new((double)Kp, (double)Ki, (double)Kd, (double)DeadBand));
        RefreshPid();
        Session.ToolMessage("PID 参数已生效。");
    });

    [RelayCommand]
    private void SetTarget() => Perform(() =>
    {
        Pid.SetGoal((double)Target);
        RefreshPid();
        Session.ToolMessage($"目标值已设为 {Target}。");
    });

    [RelayCommand] private void ToggleRun() => Run(!Running);
    [RelayCommand] private void StepOnce() { Run(false); Advance(); }
    [RelayCommand]
    private void ResetPid() => Perform(() =>
    {
        Run(false);
        Kp = .7m; Ki = .4m; Kd = 0; DeadBand = 2; Target = 1;
        Pid.Reset();
        RefreshPid();
        Session.ToolMessage("已复位并暂停。设置参数和目标后可单步或继续。");
    });

    public void Demo()
    {
        if (IsPid)
        {
            ResetPid();
            Target = 100;
            ApplyPid();
            SetTarget();
            for (var i = 0; i < 80; i++) Pid.Tick();
            RefreshPid();
            Run(true);
            Session.ToolMessage("本地 PID 示例已运行 · 目标 100，已预演 80 步。");
        }
        else foreach (var band in Bands)
        {
            if (!IsNoise) band.Factor = .02m;
            band.ApplyCommand.Execute(null);
        }
    }

    public void Dispose()
    {
        disposed = true;
        Run(false);
        timer.Tick -= Tick;
        ReleasePreview();
    }
}
