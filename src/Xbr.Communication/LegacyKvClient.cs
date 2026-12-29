using HslCommunication;
using HslCommunication.Profinet.Keyence;
using System.Globalization;

namespace Xbr.Communication;

// Old KV only has single-word RD / WR operations. Its raw Write consumes
// the first 16 bits, even for a longer payload. Never silently drop values.
internal sealed class LegacyKvClient : KeyenceKvOld
{
    private static string[] Addresses(string address, int count, bool bit)
    {
        if (count is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(count), "旧 KV 一次支持 1 至 1024 个单点操作。");
        if (count == 1) return [address];
        var token = address.Trim().ToUpperInvariant();
        if (!bit && token.StartsWith("DM", StringComparison.Ordinal) &&
           ushort.TryParse(token.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var start) && start + count <= 65536)
            return Enumerable.Range(start, count).Select(i => "DM" + i).ToArray();
        if (bit && token.StartsWith('R'))
        {
            string[] fields = token[1..].Split('.');
            int word, offset;
            if (fields.Length == 1 && int.TryParse(fields[0], out int packed))
            {
                word = packed / 100;
                offset = packed % 100;
            }
            else if (fields.Length != 2 || !int.TryParse(fields[0], out word) || !int.TryParse(fields[1], out offset))
                throw new FormatException("继电器格式示例 R100、R1.00。");
            if (word is >= 0 and < 65536 && offset is >= 0 and < 16 && word * 16 + offset + count <= 65536 * 16)
                return Enumerable.Range(word * 16 + offset, count).Select(i => $"R{i / 16}.{i % 16:D2}").ToArray();
        }
        throw new FormatException("旧 KV 连续读写仅支持有效的 DM 寄存器和 R 继电器。");
    }

    public override OperateResult<byte[]> Read(string address, ushort length)
    {
        var words = Addresses(address, length, false);
        byte[] all = new byte[words.Length * 2];
        for (int i = 0; i < words.Length; i++)
        {
            var part = base.Read(words[i], 1);
            if (!part.IsSuccess) return part;
            if (part.Content.Length != 2) return new("单字应答长度错误。");
            part.Content.CopyTo(all, 2 * i);
        }
        return OperateResult.CreateSuccessResult(all);
    }

    public override OperateResult Write(string address, byte[] value)
    {
        if (value.Length % 2 != 0) return new("旧 KV 仅支持完整的 16 位寄存器，写入字节数必须为偶数。");
        var words = Addresses(address, value.Length / 2, false);
        for (int i = 0; i < words.Length; i++)
        {
            var reply = base.Write(words[i], value.AsSpan(i * 2, 2).ToArray());
            if (!reply.IsSuccess) return new($"{words[i]} 写入失败，前 {i} 个字已写入。{reply.Message}");
        }
        return OperateResult.CreateSuccessResult();
    }

    public override OperateResult<bool[]> ReadBool(string address, ushort length)
    {
        var bits = Addresses(address, length, true);
        bool[] all = new bool[length];
        for (int i = 0; i < bits.Length; i++)
        {
            var part = base.ReadBool(bits[i]);
            if (!part.IsSuccess) return new(part.Message);
            all[i] = part.Content;
        }
        return OperateResult.CreateSuccessResult(all);
    }

    public override OperateResult Write(string address, bool[] value)
    {
        var bits = Addresses(address, value.Length, true);
        for (int i = 0; i < bits.Length; i++)
        {
            var reply = base.Write(bits[i], value[i]);
            if (!reply.IsSuccess) return new($"{bits[i]} 写入失败，前 {i} 位已写入。{reply.Message}");
        }
        return OperateResult.CreateSuccessResult();
    }
}
