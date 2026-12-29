using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsUtility => Models.DeviceCatalog.UtilityTitle(Page.Key) != null;
    public string DemoLabel => IsUtility ? "运行示例" : "本机联调";
    public string DemoHint => IsUtility ? "在新文档中运行本地示例  F5" : "在新文档中启动本机模拟并回读  F5";
    public string IdleLabel => IsHttp ? "未启用" : IsUtility ? "本地工具" : IsReceiver || IsTerminal && Page.IsServer ? ScaleSerialActive ? (IsServerRunning ? "网络与串口接收" : "串口接收") : IsServerRunning ? "监听中" : "未监听" : "未连接";
    public LogWorkspace? LogTool { get; private set; }
    public SignalWorkspace? Signals { get; private set; }
    public UtilityViewModel? Utility { get; private set; }

    private void InitializeUtility(string folder)
    {
        Status = "本地工具";
        if (Page.Key == "FormLogNet") { LogTool = new(this, folder); return; }
        if (SignalLab.Supports(Page.Key)) { Signals = new(this); return; }
        Utility = new(this, folder);
        if (Utility.IsChecksum) Utility.CheckExampleCommand.Execute(null);
    }
    internal Task RunTool(Func<Task> action) => Run(action);
    internal void ToolMessage(string message) => Log(message);
}

// A tool participates in the document lifetime without creating a fake connection.
public sealed partial class UtilityViewModel(MainViewModel session, string folder) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource shutdown = new();
    private byte[]? content;
    public MainViewModel Session { get; } = session;
    public bool IsBytes => Session.Page.Key == "FormByteTransfer";
    public bool IsRegex => Session.Page.Key == "FormRegexTest";
    public bool IsChecksum => Session.Page.Key == "FormCheck";
    public bool ShowToolCode => IsRegex || IsChecksum;
    public bool IsCrc => CheckMode == 0;
    public string CheckPurpose => FrameCodec.Checks[CheckMode].Purpose;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CheckPurpose), nameof(IsCrc))]
    private int checkMode;
    [ObservableProperty] private int checkEncoding;
    [ObservableProperty] private string polynomial = "A001";
    [ObservableProperty] private string fillValue = "FFFF";
    [ObservableProperty] private string skipHead = "0";
    [ObservableProperty] private string skipTail = "2";

    private readonly Dictionary<int, (string Input, int Encoding, string Head, string Tail)> checkInputs = [];
    partial void OnCheckModeChanging(int oldValue, int newValue) => checkInputs[oldValue] = (Input, CheckEncoding, SkipHead, SkipTail);
    partial void OnCheckModeChanged(int value)
    {
        Output = Code = Summary = "";
        if (checkInputs.TryGetValue(value, out var entry)) (Input, CheckEncoding, SkipHead, SkipTail) = entry;
        else CheckExample();
    }
    [RelayCommand]
    private void CheckExample()
    {
        var example = FrameCodec.Checks[CheckMode];
        Input = example.Input;
        CheckEncoding = example.Encoding == "Hex" ? 0 : 1;
        SkipHead = example.Left.ToString();
        SkipTail = example.Right.ToString();
        if (IsCrc) { Polynomial = "A001"; FillValue = "FFFF"; }
    }
    public bool IsOrder => Session.Page.Key == "FormSeqCreate";
    public string[] Formats => DataConversion.Types;
    public string[] Options => RegexTool.Options;
    public string[] Samples { get; } = RegexTool.Samples.Keys.ToArray();
    public bool UsesText => DataConversion.IsText(Format);
    public bool IsTime => Format.StartsWith("时间");
    public bool Numeric => !UsesText && !IsTime && Format is not ("Base64" or "XML" or "JSON");
    public string ForwardLabel => IsTime ? "转为日期" : Format is "XML" or "JSON" ? "转义" : "转换为 Hex";
    public string ReverseLabel => IsTime ? "转为时间戳" : Format is "XML" or "JSON" ? "还原" : "反向转换";
    public bool CanSave => content != null;
    public string Hint => IsRegex ? "输入待处理文本" : IsTime ? "输入秒数、毫秒数或日期时间" :
        Numeric ? "输入单值、数组 [1,2,3] 或十六进制字节" :
        Format == "Base64" ? "输入 Base64 文本或十六进制字节" : "输入文本或字节";
    public string TextPreview => Output.Length > 32768 ? Output[..32768] + "\n… 仅预览前 32,768 个字符，可复制完整结果" : Output;
    public string InputStats => $"{Input.Length:N0} 个字符";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(InputStats))] private string input = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TextPreview))] private string output = "";
    [ObservableProperty] private string summary = "";
    [ObservableProperty] private string code = "";
    [ObservableProperty] private int orderIndex = 3;
    [ObservableProperty] private bool reverse;
    [ObservableProperty] private string epoch = "1970-1-1 08:00:00";
    [ObservableProperty] private string pattern = "";
    [ObservableProperty] private string replacement = "x";
    [ObservableProperty] private string option = "None";
    [ObservableProperty] private string? sample;
    [ObservableProperty] private string prefix = "XYZ";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTime), nameof(UsesText), nameof(Numeric), nameof(Hint), nameof(ForwardLabel), nameof(ReverseLabel))]
    private string format = "Int32";
    partial void OnSampleChanged(string? value)
    {
        if (value != null && RegexTool.Samples.TryGetValue(value, out var p)) Pattern = p;
    }

    partial void OnPatternChanged(string value)
    {
        if (Sample != null && RegexTool.Samples.GetValueOrDefault(Sample) != value) Sample = null;
    }

    private void Show(ConversionResult result, bool prepend = false)
    {
        content = result.Bytes;
        OnPropertyChanged(nameof(CanSave));
        Summary = result.Summary;
        Output = prepend && Output.Length > 0
            ? result.Text + Environment.NewLine + Output[..Math.Min(Output.Length, 14000)]
            : result.Text;
        Code = result.Code;
        Session.ToolMessage(Summary);
    }

    [RelayCommand]
    private Task Process(string action) => Session.RunTool(async () =>
    {
        try { await PerformAsync(action); }
        catch
        {
            if (!IsOrder)
            {
                Output = Code = "";
                Summary = "未完成";
                content = null;
                OnPropertyChanged(nameof(CanSave));
            }
            throw;
        }
    });
    private async Task PerformAsync(string action)
    {
        var (ascii, mode, polynomial, fill, left, right) = (CheckEncoding == 1, CheckMode, Polynomial, FillValue, SkipHead, SkipTail);
        string text = Input, type = Format, epoch = Epoch, pattern = Pattern, option = Option, replacement = Replacement, prefix = Prefix;
        bool reverse = Reverse;
        int order = OrderIndex;
        var token = shutdown.Token;
        var result = await Task.Run(() => action switch
        {
            "calculate" or "verify" => FrameCodec.Check(text, ascii, mode, polynomial, fill, left, right, action == "verify"),
            "match" or "replace" => RegexTool.Process(text, pattern, option, action == "replace", replacement),
            "abc" or "custom" => OrderTool.Next(Path.Combine(folder, "numericalOrder.txt"), action == "abc" ? "ABC" : prefix),
            "million" => OrderTool.Measure(token),
            "serialDemo" => OrderTool.Demo(),
            _ => DataConversion.ConvertValue(action, text, type, new[] { "ABCD", "BADC", "CDAB", "DCBA" }[order], reverse, epoch)
        }, token);
        if (!token.IsCancellationRequested) Show(result, action is "abc" or "custom");
    }

    public Task DemoAsync()
    {
        if (IsChecksum) return PerformAsync("calculate");
        if (IsOrder) return PerformAsync("serialDemo");
        if (IsRegex)
        {
            Input = "S7-1200     192.168.0.2\nModbus TCP  127.0.0.1\nMC 3E       192.168.0.8";
            Sample = "IPv4";
            return PerformAsync("match");
        }
        Input = "[305419896,-1,256]";
        OrderIndex = 3;
        Format = "Int32";
        return PerformAsync("forward");
    }

    [RelayCommand]
    private void Reuse()
    {
        if (Output.Length > 131072) { Session.ToolMessage("结果过长，请复制或另存为文件。"); return; }
        Input = Output;
    }

    [RelayCommand]
    private void Clear()
    {
        Input = Output = Code = Summary = "";
        content = null;
        OnPropertyChanged(nameof(CanSave));
        Session.HasError = false;
        Session.ToolMessage("已清空本页输入和结果");
    }

    public Task OpenFileAsync(string file, bool digest) => Session.RunTool(async () =>
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (digest)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var md5 = await System.Security.Cryptography.MD5.HashDataAsync(stream, shutdown.Token);
            Show(new(Convert.ToHexString(md5), $"MD5 文件校验   ·   {stream.Length:N0} 字节   ·   {watch.Elapsed.TotalMilliseconds:N1} ms"));
            return;
        }
        if (stream.Length > DataConversion.FileLimit) throw new ArgumentException("文件转换上限为 1 MiB。");
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, shutdown.Token);
        Show(DataConversion.FormatBytes(bytes, Format == "Base64"));
    });

    public Task SaveFileAsync(string path) => Session.RunTool(async () =>
    {
        if (content == null) throw new InvalidOperationException("请先生成要保存的字节。");
        await File.WriteAllBytesAsync(path, content);
        Session.ToolMessage($"已保存 {content.Length:N0} 字节");
    });

    public Task ReadImageAsync(Func<Task<byte[]>> read) => Session.RunTool(async () =>
    {
        Show(DataConversion.FormatBytes(await read(), true));
    });

    internal void Cancel() => shutdown.Cancel();
    public void Dispose() => shutdown.Dispose();
}
