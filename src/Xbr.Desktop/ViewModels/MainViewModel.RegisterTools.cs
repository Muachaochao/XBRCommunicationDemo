using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed record TypeAction(string Value, string Label, string Hint, bool Supported, ICommand Command);

public partial class MainViewModel
{
    private readonly RegisterLog registerLog = new();

    [ObservableProperty] private int registerLayout;
    [ObservableProperty] private int replySection;
    [ObservableProperty] private int replyRadix;
    [ObservableProperty] private string replyFilter = "";
    [ObservableProperty] private bool foldReplies;

    public bool HasTypeButtons => ShowRegisterTabs && !IsLsCpu && !IsFreedom && !IsDlt && !IsCjt && !IsRkc;
    public bool HasRegisterCode => HasTypeButtons || IsLsCpu;
    public bool UseTypeButtons => HasTypeButtons && RegisterLayout == 1;
    public bool ShowReplyHistory => ReplySection == 1;
    public bool ShowReplyCode => ReplySection == 2 && HasRegisterCode;
    public string IoStats => registerLog.Summary;
    public string HistoryCount => $"保留 {registerLog.Stored} 条";
    private string? cachedReply;
    public bool CanCopyReply => ReplyText.Length != 0;
    public string ReplyText => cachedReply ??= ShowReplyHistory ? registerLog.Render(ReplyRadix, FoldReplies, ReplyFilter, boolAsBits, ClockPattern) :
        HasRegisterCode && registerLog.Last is { } last && last.Result == Result ? last.Display(ReplyRadix, bits: boolAsBits) : Result;

    public string ReplyCode
    {
        get
        {
            if (!ShowReplyCode || registerLog.Last is not { } entry) return "// 读取或写入后显示对应的 HSL 调用。";
            if (entry.Failed) return "// 上次操作未成功，请先检查输入及连接。";
            try { return entry.Example(); }
            catch (Exception) { return "// 本次操作暂时无法生成代码。"; }
        }
    }

    public TypeAction[] ReadActions => TypeActions(false);
    public TypeAction[] WriteActions => TypeActions(true);

    private TypeAction[] TypeActions(bool writing)
    {
        if (!HasTypeButtons) return [];
        var actions = new List<TypeAction>();
        foreach (var value in Types)
        {
            if (value == "S7 STRING" && writing) continue;
            var label = value switch
            {
                "Bool" => "bool",
                "Byte" => "byte",
                "Int16" => "short",
                "UInt16" => "ushort",
                "Int32" => "int",
                "UInt32" => "uint",
                "Int64" => "long",
                "UInt64" => "ulong",
                "Float" => "float",
                "Double" => "double",
                "String" => "字符串",
                _ => value
            };
            bool enabled = value != "Byte" || (writing ? Monitor.SupportsByteWrite : Monitor.SupportsByteRead);
            var hint = enabled ? (writing ? "直接写入 " : "直接读取 ") + value :
                IsConnected ? "此驱动没有对应的单字节接口" : "连接后检查单字节接口";
            actions.Add(new(value, label, hint, enabled, writing ? WriteAsCommand : ReadAsCommand));
        }
        return [.. actions];
    }

    [RelayCommand]
    private async Task ReadAs(string? type)
    {
        if (!CanOperate || type == null || !ReadActions.Any(x => x.Value == type && x.Supported)) return;
        DataType = type;
        await Read();
    }

    [RelayCommand]
    private async Task WriteAs(string? type)
    {
        if (!CanOperate || type == null || !WriteActions.Any(x => x.Value == type && x.Supported)) return;
        DataType = type;
        await Write();
    }

    [RelayCommand]
    private void ClearReplies()
    {
        if (!WritingPeriodically) WriteProgress = "";
        registerLog.Clear();
        ResetCounters();
        ReplyFilter = "";
        Result = "";
        UpdateReplies();
    }

    private void RecordIo(string address, string type, ushort count, string? encoding, string? written,
        string result, bool failed, double elapsed)
    {
        registerLog.Record(new(DateTime.Now, address, type, count, encoding, written, result, failed, elapsed));
        OnPropertyChanged(nameof(IoStats));
        OnPropertyChanged(nameof(HistoryCount));
        UpdateReplies();
    }

    private void UpdateReplies()
    {
        cachedReply = null;
        OnPropertyChanged(nameof(ReplyText));
        OnPropertyChanged(nameof(CanCopyReply));
        OnPropertyChanged(nameof(ReplyCode));
    }

    partial void OnResultChanged(string value) => UpdateReplies();
    partial void OnReplyFilterChanged(string value) => UpdateReplies();
    partial void OnFoldRepliesChanged(bool value) => UpdateReplies();
    partial void OnReplyRadixChanged(int value) => UpdateReplies();
    partial void OnRegisterLayoutChanged(int value) => OnPropertyChanged(nameof(UseTypeButtons));
    partial void OnReplySectionChanged(int value)
    {
        OnPropertyChanged(nameof(ShowReplyHistory));
        OnPropertyChanged(nameof(ShowReplyCode));
        UpdateReplies();
    }
}
