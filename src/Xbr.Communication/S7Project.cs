using System.Globalization;
using System.Text.Json;
using HslCommunication;
using HslCommunication.Core.Device;
using HslCommunication.Profinet.Siemens;
using HslCommunication.Profinet.Siemens.S7PlusHelper;

namespace Xbr.Communication;

public sealed record S7BrowserConnection(bool Practice, int Pdu, string SessionId, string OrderNumber);
public enum S7SymbolKind { Block, Array, Structure, Variable }

// Nodes belong to exactly one connected project. Opaque origin objects stay
// in the communication layer, including when an item is selected in the UI.
public sealed class S7Symbol
{
    internal S7Symbol(object scope, string name, string address, string code, string description, string path,
        S7SymbolKind kind, string? valueType = null, int count = 0)
    {
        Scope = scope;
        Name = name;
        Address = address;
        Code = code;
        Description = description;
        Path = path;
        Kind = kind;
        ValueType = valueType;
        Count = count;
    }
    internal object Scope { get; }
    internal S7Tag? Tag { get; init; }
    internal S7Object? Block { get; init; }
    public string Name { get; }
    public string Address { get; }
    public string Code { get; }
    public string Description { get; }
    public string Path { get; }
    public string? ValueType { get; }
    public int Count { get; }
    public S7SymbolKind Kind { get; }
    public bool IsBranch => Kind != S7SymbolKind.Variable;
    public string Caption => Kind switch
    {
        S7SymbolKind.Array => $"{Name} [{Count}]",
        _ => Name
    };
}

public sealed record S7BranchPage(S7Symbol[] Entries, int Offset, int Total);

internal sealed class S7Project(DeviceCommunication device)
{
    private readonly object scope = new();
    private bool Practice => device is S7TrainingClient;
    private SiemensS7Plus Live => device as SiemensS7Plus ?? throw new InvalidOperationException("请连接 S7-PLUS。");
    private readonly Dictionary<uint, S7Object> structures = [];
    private static T Data<T>(OperateResult<T> result)
    {
        DeviceValues.Check(result);
        return result.Content;
    }
    private void Validate(S7Symbol node)
    {
        if (!ReferenceEquals(scope, node.Scope)) throw new InvalidOperationException("符号属于之前的连接，请重新浏览数据块。");
    }
    private static S7SymbolKind TypeOf(S7Tag tag) => tag.ArrayLength >= 0
        ? S7SymbolKind.Array : tag.TypeCode is 0x11 or 0x1f ? S7SymbolKind.Structure : S7SymbolKind.Variable;

    internal S7BrowserConnection Details => Practice
        ? new(true, ((S7TrainingClient)device).PDULength, "—", "本机 S7-1200")
        : new(false, Live.PDULength, $"0x{Live.SessionID:X8}", Live.OrderNumber ?? "");

    private S7Symbol FromBlock(S7Object db) => new(scope, db.Name ?? $"DB {db.RelationId:X}", $"0x{db.RelationId:X}",
        $"0x{db.RelationId2:X}", db.ClassId.ToString(CultureInfo.InvariantCulture), "", S7SymbolKind.Block) { Block = db };

    // HSL returns child identifiers relative to their parent. Never mutate a tag
    // owned by the driver, since a cached definition can occur at several paths.
    internal static S7Tag BlockMember(S7Object db, S7Tag tag)
    {
        var item = tag.Clone();
        item.LID = [db.RelationId, .. tag.LID];
        item.Tag = $"'{db.Name}'.'{tag.Name}'";
        return item;
    }

    internal static S7Tag StructureMember(S7Tag source, S7Tag member)
    {
        var item = member.Clone();
        item.LID = [.. source.LID, .. member.LID];
        item.Tag = $"{source.Tag}.'{member.Name}'";
        return item;
    }

    internal static S7Tag ArrayElement(S7Tag source, int index)
    {
        if (index < 0 || index >= source.ArrayLength) throw new ArgumentOutOfRangeException(nameof(index));
        var element = source.Clone();
        element.Name = $"{source.Name}[{index}]";
        element.ArrayLength = -1;
        element.Tag = $"{source.Tag}[{index}]";
        element.LID = [.. source.LID, (uint)index];
        if (source.TypeCode == 0x11) element.LID.Add(1);
        return element;
    }

    private S7Symbol FromTag(S7Tag tag)
    {
        var kind = TypeOf(tag);
        string lid = tag.GetLIDText();
        string path = tag.Tag ?? "";
        if (path.Length > 0)
        {
            var resolved = Live.GetLIDFromTagName(path);
            if (!resolved.IsSuccess || !string.Equals(resolved.Content, lid, StringComparison.OrdinalIgnoreCase)) path = "";
        }
        return new(scope, tag.Name, lid, $"0x{tag.TypeCode:X}", tag.GetTypeText(), path, kind,
            kind == S7SymbolKind.Variable ? S7Training.ValueType(tag.TypeCode) : null, Math.Max(0, tag.ArrayLength)) { Tag = tag };
    }

    public S7Symbol[] Roots() => Practice
        ? [new(scope, "过程数据", "0x8A0E0001", "—", "示例 DB1", "", S7SymbolKind.Block),
           new(scope, "能耗", "0x8A0E03E8", "—", "示例 DB2", "", S7SymbolKind.Block)]
        : Data(Live.BrowseDB()).Select(FromBlock).ToArray();

    private S7Symbol[] Samples(S7Symbol parent)
    {
        string block = parent.Kind == S7SymbolKind.Block ? parent.Name : "过程数据";
        string? member = parent.Kind == S7SymbolKind.Block ? null : parent.Name;
        var rows = S7Training.Fields.Where(f => f.Block == block && f.Parent == member).Select(field =>
            new S7Symbol(scope, field.Name, field.Address, $"0x{field.Type:X}", new S7Tag { TypeCode = field.Type, ArrayLength = -1 }.GetTypeText(),
                field.Path, S7SymbolKind.Variable, S7Training.ValueType(field.Type))).ToList();
        if (member == null && block == "过程数据")
        {
            rows.Add(new(scope, "采样", "8A0E0001.18", "0x5", "Int(short)[4]", "'过程数据'.'采样'", S7SymbolKind.Array, count: 4));
            rows.Add(new(scope, "工位", "8A0E0001.20", "0x11", "Struct", "'过程数据'.'工位'", S7SymbolKind.Structure));
        }
        return rows.ToArray();
    }

    // Materialize a page, not the entire contents of a large PLC array.
    public S7BranchPage Expand(S7Symbol node, int offset, int limit)
    {
        Validate(node);
        if (!node.IsBranch) throw new InvalidOperationException("请选择数据块、结构或数组。");
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (limit is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(limit));
        S7BranchPage Page<T>(IReadOnlyList<T> list, Func<T, S7Symbol> make) =>
            new(list.Skip(offset).Take(limit).Select(make).ToArray(), offset, list.Count);
        if (Practice) return Page(Samples(node), x => x);
        if (node.Block is { } db)
        {
            if (db.SubObjects is { Count: > 0 }) return Page(db.SubObjects, FromBlock);
            var blocks = Data(Live.BrowseTags(db));
            if (blocks.Count != 1) return Page(blocks, FromBlock);
            return Page(blocks[0].S7Tags ?? [], tag => FromTag(BlockMember(db, tag)));
        }
        var source = node.Tag!;
        if (node.Kind == S7SymbolKind.Array)
        {
            int count = Math.Clamp(source.ArrayLength - offset, 0, limit);
            var items = new S7Symbol[count];
            for (int i = 0; i < count; i++)
            {
                items[i] = FromTag(ArrayElement(source, offset + i));
            }
            return new(items, offset, source.ArrayLength);
        }

        if (!structures.TryGetValue(source.StructID, out var definition))
        {
            var objects = Data(Live.BrowseTags(source.StructID));
            if (objects.Count != 1) throw new InvalidOperationException($"未能定位结构 0x{source.StructID:X}。");
            structures[source.StructID] = definition = objects[0];
        }
        return Page(definition.S7Tags ?? [], member => FromTag(StructureMember(source, member)));
    }

    public string Resolve(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入符号名称。");
        if (!Practice) return Data(Live.GetLIDFromTagName(name.Trim()));
        return S7Training.Find(name)?.Address ?? throw new ArgumentException("该符号不在本机示例工程中。");
    }

    public string[] Read(S7Symbol[] nodes)
    {
        if (nodes.Length is < 1 or > 64) throw new ArgumentException("一次请选择 1 至 64 个变量。");
        foreach (var node in nodes)
        {
            Validate(node);
            if (node.IsBranch) throw new ArgumentException("请展开数据块、结构或数组，选择其中的变量。");
        }
        if (Practice) return nodes.Select(node => DeviceValues.Read(device, node.Address, node.ValueType!, 1)).ToArray();
        var values = Data(Live.ReadTags(nodes.Select(node => node.Tag!).ToArray()));
        if (values.Count != nodes.Length) throw new InvalidDataException("返回变量个数与请求不一致。");
        return values.Select(value => value.Value switch
        {
            null or byte[] => string.Join(' ', (value.Buffer ?? []).Select(b => b.ToString("X2"))),
            string text => text,
            _ => JsonSerializer.Serialize(value.Value)
        }).ToArray();
    }
}

public sealed partial class IndustrialPlcService
{
    private S7Project? symbols;
    private S7Project CurrentProject => symbols ?? throw new InvalidOperationException("请先连接 S7-PLUS。");
    public S7BrowserConnection? S7Connection => symbols?.Details;
    public Task<S7Symbol[]> BrowseS7BlocksAsync() => Run(() => CurrentProject.Roots());
    public Task<S7BranchPage> BrowseS7SymbolsAsync(S7Symbol node, int offset = 0, int limit = 64) =>
        Run(() => CurrentProject.Expand(node, offset, limit));
    public Task<string> ResolveS7NameAsync(string name) => Run(() => CurrentProject.Resolve(name));
    public Task<string[]> ReadS7SymbolsAsync(params S7Symbol[] nodes) => Run(() => CurrentProject.Read(nodes));
}
