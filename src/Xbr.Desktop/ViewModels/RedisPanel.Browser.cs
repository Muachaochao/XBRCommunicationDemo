using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public sealed class RedisKeyNode(string label, string? key, bool expanded) : ObservableObject
{
    public string Label { get; } = label;
    public string? Key { get; } = key;
    public string Hint => Key ?? Label;
    public List<RedisKeyNode> Children { get; } = [];
    private bool open = expanded;
    public bool Expanded { get => open; set => SetProperty(ref open, value); }

    public static RedisKeyNode[] Build(string[] keys, string? selected)
    {
        List<RedisKeyNode> roots = [];
        Dictionary<string, RedisKeyNode> groups = new(StringComparer.Ordinal);
        foreach (string name in keys)
        {
            var container = roots;
            int start = 0;
            for (int level = 0; level < 12; level++)
            {
                int colon = name.IndexOf(':', start);
                if (colon <= start || colon == name.Length - 1) break;
                string prefix = name[..(colon + 1)];
                if (!groups.TryGetValue(prefix, out var folder))
                {
                    folder = new(name[start..colon], null, keys.Length <= 48 || selected?.StartsWith(prefix, StringComparison.Ordinal) == true);
                    container.Add(folder);
                    groups.Add(prefix, folder);
                }
                container = folder.Children;
                start = colon + 1;
            }
            container.Add(new(name.Length == 0 ? "（空键）" : name[start..], name, false));
        }
        return roots.ToArray();
    }

    internal static RedisKeyNode? Find(IEnumerable<RedisKeyNode> nodes, string? key)
    {
        if (key == null) return null;
        foreach (var node in nodes)
        {
            if (node.Key == key) return node;
            if (node.Key == null && Find(node.Children, key) is { } match)
            {
                node.Expanded = true;
                return match;
            }
        }
        return null;
    }
}

public sealed partial class RedisPanel
{
    [ObservableProperty] private int dbIndex;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string[] keys = [];
    [ObservableProperty] private string? selectedKey;
    [ObservableProperty] private RedisKeyNode[] roots = [];
    [ObservableProperty] private RedisKeyNode? treeSelection;

    partial void OnKeysChanged(string[] value) => Roots = RedisKeyNode.Build(value, SelectedKey);
    partial void OnTreeSelectionChanged(RedisKeyNode? value)
    {
        if (value?.Key is string key && key != SelectedKey) SelectedKey = key;
    }
    [ObservableProperty] private string keyInfo = "连接后刷新键列表";
    [ObservableProperty] private string keyName = "";
    [ObservableProperty] private string member = "";
    [ObservableProperty] private string valueText = "";
    [ObservableProperty] private string ttlSeconds = "60";
    [ObservableProperty] private string renameTo = "";
    [ObservableProperty] private string valueInfo = "选择一个键查看，或点击新增键。";
    [ObservableProperty] private int typeIndex;
    [ObservableProperty] private bool descending;
    [ObservableProperty] private RedisElement? selectedElement;
    [ObservableProperty] private RedisElement[] elements = [];
    public bool HasMember => TypeIndex is 1 or 2 or 4;
    public bool IsOrdered => TypeIndex == 4;
    public bool IsList => TypeIndex == 2;
    public string MemberLabel => TypeIndex switch { 1 => "字段", 2 => "索引 · 留空追加", 4 => "成员", _ => "" };
    public string ValueLabel => TypeIndex switch { 4 => "分数", 3 => "成员", _ => "值" };
    public string SaveLabel => TypeIndex switch { 1 => "HSET", 2 => Member.Length == 0 ? "RPUSH" : "LSET", 3 => "SADD", 4 => "ZADD", _ => "SET" };

    partial void OnMemberChanged(string value) => OnPropertyChanged(nameof(SaveLabel));
    partial void OnTypeIndexChanged(int value)
    {
        foreach (string property in new[] { nameof(MemberLabel), nameof(HasMember), nameof(ValueLabel), nameof(SaveLabel),
            nameof(IsOrdered), nameof(IsList) }) OnPropertyChanged(property);
    }
    partial void OnSelectedKeyChanged(string? value)
    {
        if (TreeSelection?.Key != value || value == null) TreeSelection = RedisKeyNode.Find(Roots, value);
        if (value == null || !CanAct || Tab != Browser) return;
        Dispatcher.UIThread.Post(async () =>
        {
            if (SelectedKey == value && CanAct && Tab == Browser) await Invoke(() => Inspect(value));
        });
    }
    partial void OnSelectedElementChanged(RedisElement? value)
    {
        if (value == null) return;
        Member = HasMember ? value.Name : "";
        ValueText = value.Value;
    }

    [RelayCommand] private Task Browse() => Invoke(async () =>
    {
        await RefreshKeys();
        if (Keys.Length > 0) await Inspect(SelectedKey ?? Keys[0]);
        else ResetEditor();
    });

    private void UpdateDb()
    {
        Database = Source.Database.ToString();
        DbIndex = Source.Database < 16 ? Source.Database : -1;
        Owner.Negotiated = Description;
        Keys = []; SelectedKey = null; ResetEditor();
    }

    [RelayCommand] private Task SwitchDb() => Invoke(async () =>
    {
        CancelConfirmation();
        if (DbIndex < 0) throw new ArgumentException("请先选择数据库。");
        await Source.SelectAsync(DbIndex);
        UpdateDb();
        await RefreshKeys();
        if (Keys.Length > 0) await Inspect(Keys[0]);
    });

    private async Task RefreshKeys()
    {
        string pattern = Filter.Trim();
        if (pattern.IndexOfAny(['*', '?', '[']) < 0) pattern = "*" + pattern + "*";
        string? preferred = SelectedKey;
        var catalog = await Source.KeysAsync(pattern, token: closing.Token);
        Keys = catalog.Keys;
        SelectedKey = preferred != null && Keys.Contains(preferred) ? preferred : Keys.FirstOrDefault();
        TreeSelection = RedisKeyNode.Find(Roots, SelectedKey);
        KeyInfo = $"DB{Source.Database}    {Keys.Length} / {catalog.Total} 个键" + (catalog.More ? "    部分结果，请缩小匹配范围" : "");
    }
    [RelayCommand] private Task InspectKey() => Invoke(() => Inspect(Name()));
    private async Task Inspect(string key)
    {
        CancelConfirmation();
        var value = await Source.ValueAsync(key, descending: Descending, token: closing.Token);
        KeyName = key;
        SelectedKey = Keys.Contains(key) ? key : null;
        int index = Array.IndexOf(Types, value.Type);
        if (index >= 0) TypeIndex = index;
        SelectedElement = null;
        ValueText = Member = "";
        Elements = value.Items;
        SelectedElement = Elements.FirstOrDefault();
        ValueInfo = value.Type == "none" ? "键不存在，可新建。" :
            $"{value.Type}   ·   {value.Length} {(value.Type == "string" ? "字节" : "项")}   ·   TTL {value.TimeLabel}" +
            (value.More ? "   ·   仅显示部分数据" : "");
        Owner.Result = ValueInfo;
    }
    [RelayCommand] private void NewKey()
    {
        CancelConfirmation();
        SelectedKey = null;
        ResetEditor();
        ValueInfo = "新建键   ·   输入名称，选择类型并填写值。";
    }
    private void ResetEditor()
    {
        KeyName = RenameTo = "";
        SelectedElement = null;
        Elements = [];
        Member = ValueText = "";
        TypeIndex = 0;
        ValueInfo = "选择一个键查看，或点击新增键。";
    }
    [RelayCommand] private void NewMember()
    {
        SelectedElement = null;
        Member = ValueText = "";
    }
    private string Name() => KeyName.Length == 0 ? throw new ArgumentException("请输入键名。") : KeyName;
    private async Task Reload(string key)
    {
        await RefreshKeys();
        await Inspect(key);
    }
    [RelayCommand] private Task SaveElement() => Invoke(async () =>
    {
        string key = Name();
        string member = Member, text = ValueText;
        int index = TypeIndex;
        string existing = (await Source.RunAsync("TYPE", key)).Reply.Text;
        if (index < 0 || existing != "none" && existing != Types[index])
            throw new InvalidOperationException("当前键的类型与选择的类型不同，请使用新键名。");
        string[] command = index switch
        {
            1 => ["HSET", key, member, text],
            2 when member.Length == 0 => ["RPUSH", key, text],
            2 => ["LSET", key, member, text],
            3 => ["SADD", key, text],
            4 when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double score) && double.IsFinite(score)
                => ["ZADD", key, text, member],
            4 => throw new ArgumentException("有序集合分数应为数值。"),
            _ => existing == "none" ? ["SET", key, text] : ["SET", key, text, "KEEPTTL"]
        };
        await Send(command);
        await Reload(key);
    });
    [RelayCommand] private Task PushFirst() => Invoke(async () =>
    {
        string key = Name();
        await Send(["LPUSH", key, ValueText]);
        await Reload(key);
    });
    [RelayCommand] private Task SetTtl() => Invoke(async () =>
    {
        string key = Name();
        int seconds = Number(TtlSeconds, "有效期秒数", 1, int.MaxValue);
        if ((await Send(["EXPIRE", key, seconds.ToString()])).Reply.Integer == 0)
            throw new ArgumentException("键不存在。");
        await Inspect(key);
    });
    [RelayCommand] private Task Persist() => Invoke(async () =>
    {
        string key = Name();
        await Send(["PERSIST", key]); await Inspect(key);
    });
    [RelayCommand] private Task Rename() => Invoke(async () =>
    {
        string next = RenameTo;
        if (next.Length == 0) throw new ArgumentException("请输入新名称。");
        if ((await Send(["RENAMENX", Name(), next])).Reply.Integer == 0) throw new ArgumentException("目标名称已经存在。");
        RenameTo = "";
        await Reload(next);
    });

    [RelayCommand] private Task DeleteElement() => Invoke(() =>
    {
        string key = Name();
        var row = SelectedElement ?? throw new InvalidOperationException("请先选择待移除的行。");
        int type = TypeIndex;
        if (SelectedKey != key) throw new InvalidOperationException("先读取当前键再删除。");
        if (type == 0) return AskDeleteKey(key);
        return Ask($"从 DB{Source.Database} 的 {key} 移除第 {row.Position + 1} 行？", async () =>
        {
            var current = await Source.ValueAsync(key, descending: Descending);
            if (Array.IndexOf(Types, current.Type) != type || current.Items.ElementAtOrDefault(row.Position) != row)
                throw new InvalidOperationException("数据已经变化，请刷新后重试。");
            if (type == 2)
            {
                // Remove exactly one position, including when duplicate list values are present.
                string marker = "__xbr_remove_" + Guid.NewGuid().ToString("N");
                await Source.RunAsync("LSET", key, row.Name, marker);
                try { await Send(["LREM", key, "1", marker]); }
                catch
                {
                    if ((await Source.RunAsync("LINDEX", key, row.Name)).Reply.Text == marker)
                        await Source.RunAsync("LSET", key, row.Name, row.Value);
                    throw;
                }
            }
            else await Send([type switch { 1 => "HDEL", 3 => "SREM", _ => "ZREM" }, key, row.Name]);
            await Reload(key);
        });
    });
    private Task AskDeleteKey(string key) => Ask($"删除 DB{Source.Database} 的整个键 {key}？", async () =>
    {
        await Send(["DEL", key]);
        await RefreshKeys();
        ResetEditor();
    });
    [RelayCommand] private Task DeleteKey() => Invoke(() => AskDeleteKey(Name()));

    internal RedisConnectionInfo Snapshot() => new(Database, ShortConnection, WriteKey, ReadKey,
        Topic, Pattern, TargetHost, TargetPort, TargetDb, Interval);
    internal void Restore(RedisConnectionInfo? data, bool listener)
    {
        Tab = listener ? Local : InitialTab;
        Password = TargetPassword = "";
        if (data == null) return;
        Database = data.Database; ShortConnection = data.ShortConnection;
        WriteKey = data.WriteKey; ReadKey = data.ReadKey;
        Topic = data.Topic; Pattern = data.Pattern;
        TargetHost = data.TargetHost; TargetPort = data.TargetPort;
        TargetDb = data.TargetDb; Interval = data.Interval;
    }
}
