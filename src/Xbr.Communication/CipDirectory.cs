using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HslCommunication;
using HslCommunication.BasicFramework;
using HslCommunication.Profinet.AllenBradley;

namespace Xbr.Communication;

public sealed record CipValue(CipSymbol Symbol, string Text, string Error = "");
public sealed record CipCatalog(CipSymbol[] Roots, int TemplateCount);

/// <summary>Symbol metadata for one browsing session. Offsets returned by HSL include
/// the two-byte template handle in a structure read.</summary>
public sealed class CipSymbol
{
    internal object Session { get; }
    internal AbTagItem Tag { get; }
    public string Name { get; }
    public string Path { get; }
    public uint Instance => Tag.InstanceID;
    public ushort Type => Tag.SymbolType;
    public string Code => Type.ToString("X", CultureInfo.InvariantCulture);
    public string TypeName { get; }
    public int Offset => Tag.ByteOffset;
    public bool IsStructure => Tag.IsStruct;
    public int Rank { get; }
    public bool IsArray => Rank > 0;
    public int Length { get; }
    public bool Visible { get; internal set; } = true;
    public string Warning { get; internal set; } = "";
    public int Bit => Type == 0xC1 ? Tag.ArrayLength?.FirstOrDefault() ?? 0 : Type >> 8;
    public CipSymbol[] Children { get; internal set; } = [];
    public bool IsLeaf => !IsArray && !IsStructure;
    public string? ValueType => IsStructure ? null : Type switch
    {
        0xC1 => "Bool", 0xC3 => "Int16", 0xC4 => "Int32", 0xC5 => "Int64", 0xC6 => "Byte",
        0xC7 => "UInt16", 0xC8 => "UInt32", 0xC9 => "UInt64", 0xCA => "Float", 0xCB => "Double",
        _ => null
    };

    internal CipSymbol(object session, AbTagItem tag, string prefix, string? indexed = null)
    {
        Session = session;
        Tag = tag;
        Name = indexed ?? tag.Name;
        Path = prefix.Length > 0 ? prefix + "." + Name : Name;
        Rank = indexed == null ? tag.ArrayDimension : 0;
        TypeName = indexed == null ? tag.GetTypeText() : tag.GetTypeText().Split('[')[0];
        Length = 1;
        if (Rank <= 0) return;
        if (Rank > 3 || tag.ArrayLength == null || tag.ArrayLength.Length < Rank)
            throw new InvalidDataException(Path + " 数组维数无效。");
        for (int i = 0; i < Rank; i++)
        {
            int n = tag.ArrayLength[i];
            if (n <= 0 || n > int.MaxValue / Length) throw new InvalidDataException(Path + " 数组长度无效。");
            Length *= n;
        }
    }

    public CipSymbol[] Elements(int offset = 0, int count = 64)
    {
        if (!IsArray || offset < 0 || offset >= Length || count is < 1 or > 256)
            throw new ArgumentException("请核对数组和起始位置，每页 1–256 项。");
        string prefix = Path[..^Name.Length].TrimEnd('.');
        var result = new CipSymbol[Math.Min(count, Length - offset)];
        for (int i = 0; i < result.Length; i++)
        {
            int index = offset + i;
            int[] indices = new int[Rank];
            for (int j = Rank - 1; j >= 0; j--)
            {
                indices[j] = index % Tag.ArrayLength[j];
                index /= Tag.ArrayLength[j];
            }
            var item = new CipSymbol(Session, Tag, prefix, Name + "[" + string.Join(",", indices) + "]") { Warning = Warning };
            item.Children = Children.Select(child => child.Under(item.Path)).ToArray();
            result[i] = item;
        }
        return result;
    }

    private CipSymbol Under(string path)
    {
        var result = new CipSymbol(Session, Tag, path) { Warning = Warning };
        result.Children = Children.Select(child => child.Under(result.Path)).ToArray();
        return result;
    }
}

internal sealed class CipDirectory(AllenBradleyNet device)
{
    private readonly Dictionary<int, AbTagItem[]> templates = [];
    private readonly object session = new();

    public CipCatalog Browse(string pattern, CancellationToken token)
    {
        if (pattern.Length > 512) throw new ArgumentException("正则表达式不能超过 512 个字符。");
        Regex? filter = pattern.Length == 0 ? null :
            new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        token.ThrowIfCancellationRequested();
        var result = device.TagEnumerator();
        DeviceValues.Check(result);
        var items = result.Content;
        if (items.Length > 32768) throw new InvalidDataException("本页最多列出 32768 个根标签。");
        var roots = new List<CipSymbol>(items.Length);
        int budget = 65536;
        var active = new HashSet<int>();
        var failures = new Dictionary<int, string>();
        foreach (var tag in items)
        {
            token.ThrowIfCancellationRequested();
            var node = new CipSymbol(session, tag, "") { Visible = filter?.IsMatch(tag.Name) != false };
            roots.Add(node);
            if (node.Visible && node.IsStructure) Load(node);
        }
        return new(roots.ToArray(), templates.Count);

        void Load(CipSymbol node)
        {
            token.ThrowIfCancellationRequested();
            int key = node.Type & 0xFFF;
            if (active.Count >= 12 || !active.Add(key))
            {
                node.Warning = "模板循环引用或嵌套超过 12 层。";
                return;
            }
            try
            {
                if (failures.TryGetValue(key, out var error)) { node.Warning = error; return; }
                if (!templates.TryGetValue(key, out var fields))
                {
                    var read = device.StructTagEnumerator(node.Tag);
                    if (!read.IsSuccess) { failures[key] = node.Warning = read.Message; return; }
                    templates.Add(key, fields = read.Content);
                }
                if (fields.Length > budget) { node.Warning = "成员总数超过 65536，请使用正则筛选。"; return; }
                budget -= fields.Length;
                node.Children = fields.Select(field => new CipSymbol(session, field, node.Path)).ToArray();
                foreach (var child in node.Children.Where(x => x.IsStructure)) Load(child);
            }
            finally { active.Remove(key); }
        }
    }

    private void Validate(CipSymbol symbol)
    {
        if (!ReferenceEquals(symbol.Session, session))
            throw new InvalidOperationException("标签来自另一连接，请刷新目录后重新选择。");
    }

    public CipValue[] Read(CipSymbol[] selection, CipSymbol? block, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        foreach (var symbol in selection) Validate(symbol);
        byte[]? payload = null;
        if (block != null)
        {
            Validate(block);
            if (!block.IsStructure || block.IsArray || selection.Any(node => !block.Children.Contains(node)))
                throw new ArgumentException("请选择同一结构内的成员。");
            var response = device.Read(block.Path, 1);
            DeviceValues.Check(response);
            payload = response.Content;
        }
        var output = new List<CipValue>(selection.Length);
        int failures = 0;
        foreach (var node in selection)
        {
            token.ThrowIfCancellationRequested();
            if (node.IsStructure) { output.Add(new(node, "", node.Warning)); continue; }
            try
            {
                if (node.Rank > 1 || node.Length > 512)
                {
                    output.Add(new(node, "", "请展开数组，分项读取。"));
                    continue;
                }
                if (payload != null)
                {
                    output.Add(new(node, Decode(node, payload, node.Offset, true)));
                    continue;
                }
                if (failures >= 3)
                {
                    output.Add(new(node, "", "连续读取失败，已暂停本轮。"));
                    continue;
                }
                if (node.Type == 0xC1 && node.IsLeaf)
                {
                    var bit = device.ReadBool(node.Path);
                    DeviceValues.Check(bit);
                    output.Add(new(node, bit.Content.ToString()));
                }
                else
                {
                    var raw = device.Read(node.Path, (ushort)node.Length);
                    DeviceValues.Check(raw);
                    output.Add(new(node, Decode(node, raw.Content, 0, false)));
                }
                failures = 0;
            }
            catch (Exception ex) when (ex is HslOperationException or ArgumentException or InvalidDataException or NotSupportedException)
            {
                output.Add(new(node, "", ex.Message));
                if (ex is HslOperationException) failures++;
            }
        }
        return output.ToArray();
    }

    public CipValue Write(CipSymbol node, string text)
    {
        Validate(node);
        if (!node.IsLeaf || node.ValueType == null)
            throw new ArgumentException("请选择一个可写的标量，数组请先展开。");
        var value = DeviceValues.ParseWriteValue(node.ValueType, text);
        if (value is Array { Length: not 1 })
            throw new ArgumentException("单标签写入每次只接受一个值。");
        DeviceValues.Write(device, node.Path, node.ValueType, text);
        var result = Read([node], null, default)[0];
        if (result.Error.Length > 0) throw new InvalidOperationException("写入成功，回读失败 · " + result.Error);
        return result;
    }

    private static string Decode(CipSymbol node, byte[] data, int offset, bool member)
    {
        if (offset < 0 || offset >= data.Length) throw new InvalidDataException("偏移超过返回数据长度。");
        int n = node.Length;
        int kind = node.Type;
        if ((kind & 0xFF) == 0xC1)
        {
            int bit = node.Bit;
            if (bit < 0 || bit >= (data.Length - offset) * 8) throw new InvalidDataException("布尔位超出范围。");
            return ((data[offset + (bit >> 3)] & (1 << (bit & 7))) != 0).ToString();
        }
        int size = kind switch
        {
            0xC2 or 0xC6 => 1, 0xC3 or 0xC7 => 2,
            0xC4 or 0xC8 or 0xCA or 0xD3 => 4, 0xC5 or 0xC9 or 0xCB => 8,
            _ => throw new NotSupportedException("未支持的数据类型 0x" + node.Code)
        };
        if (n > (data.Length - offset) / size) throw new InvalidDataException("应答短于标签定义的长度。");
        if (kind == 0xC2 && node.IsArray && member) return Encoding.UTF8.GetString(data, offset, n);
        if (kind == 0xD3) return SoftBasic.BoolArrayToString(data.AsSpan(offset, n * 4).ToArray().ToBoolArray());
        var values = new string[n];
        for (int i = 0; i < n; i++)
        {
            var b = data.AsSpan(offset + i * size, size);
            var culture = CultureInfo.InvariantCulture;
            values[i] = kind switch
            {
                0xC2 => unchecked((sbyte)b[0]).ToString(culture),
                0xC3 => BinaryPrimitives.ReadInt16LittleEndian(b).ToString(culture),
                0xC4 => BinaryPrimitives.ReadInt32LittleEndian(b).ToString(culture),
                0xC5 => BinaryPrimitives.ReadInt64LittleEndian(b).ToString(culture),
                0xC6 => b[0].ToString(culture),
                0xC7 => BinaryPrimitives.ReadUInt16LittleEndian(b).ToString(culture),
                0xC8 => BinaryPrimitives.ReadUInt32LittleEndian(b).ToString(culture),
                0xC9 => BinaryPrimitives.ReadUInt64LittleEndian(b).ToString(culture),
                0xCA => BinaryPrimitives.ReadSingleLittleEndian(b).ToString(culture),
                0xCB => BinaryPrimitives.ReadDoubleLittleEndian(b).ToString(culture),
                _ => throw new NotSupportedException(node.Code)
            };
        }
        return node.IsArray ? values.ToArrayString() : values[0];
    }
}

public sealed partial class IndustrialPlcService
{
    private CipDirectory? cipDirectory;
    private CipDirectory Cip => cipDirectory ?? throw new InvalidOperationException("请先连接罗克韦尔 CIP。");

    public Task<CipCatalog> BrowseCipAsync(string pattern = "", CancellationToken token = default) =>
        Run(() => Cip.Browse(pattern, token));
    public Task<CipValue[]> ReadCipAsync(IEnumerable<CipSymbol> symbols, CipSymbol? block = null, CancellationToken token = default)
    {
        var list = symbols.ToArray();
        return Run(() => Cip.Read(list, block, token));
    }
    public Task<CipValue> WriteCipAsync(CipSymbol symbol, string text) => Run(() => Cip.Write(symbol, text));
}
