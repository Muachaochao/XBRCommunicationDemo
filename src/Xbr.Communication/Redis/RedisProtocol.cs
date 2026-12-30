using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using HslCommunication.Enthernet.Redis;

namespace Xbr.Communication;

public enum RedisKind { Status, Error, Number, Text, Nil, Array }

/// <summary>RESP2 replies preserve nil, empty bulk strings and nested cursor results separately.</summary>
public sealed record RedisReply(RedisKind Kind, string Text, RedisReply[] Items)
{
    public bool IsNil => Kind == RedisKind.Nil;
    public long Integer => long.Parse(Text, CultureInfo.InvariantCulture);
    public string Display => Kind switch
    {
        RedisKind.Array => Items.Length == 0 ? "(empty array)" : string.Join('\n', Items.Select(x => x.Display)),
        RedisKind.Nil => "(nil)",
        _ => Text
    };

    internal static readonly RedisReply Nil = new(RedisKind.Nil, "", []);
    internal static readonly RedisReply Ok = Status("OK");
    internal static RedisReply Bulk(string? value) => value == null ? Nil : new(RedisKind.Text, value, []);
    internal static RedisReply Status(string value) => new(RedisKind.Status, value, []);
    internal static RedisReply Number(long value) => new(RedisKind.Number, value.ToString(CultureInfo.InvariantCulture), []);
    internal static RedisReply Error(string message) => new(RedisKind.Error, message.Replace('\r', ' ').Replace('\n', ' '), []);
    internal static RedisReply List(IEnumerable<string?> items) => Sequence(items.Select(Bulk).ToArray());
    internal static RedisReply Sequence(params RedisReply[] items) => new(RedisKind.Array, "", items);

    internal byte[] Encode()
    {
        var data = new ArrayBufferWriter<byte>();
        void Line(char prefix, string value) => data.Write(RedisWire.Utf8.GetBytes(prefix + value + "\r\n"));
        void Emit(RedisReply value)
        {
            switch (value.Kind)
            {
                case RedisKind.Array:
                    Line('*', value.Items.Length.ToString(CultureInfo.InvariantCulture));
                    foreach (var item in value.Items) Emit(item);
                    break;
                case RedisKind.Nil: Line('$', "-1"); break;
                case RedisKind.Text:
                    Line('$', RedisWire.Utf8.GetByteCount(value.Text).ToString(CultureInfo.InvariantCulture));
                    data.Write(RedisWire.Utf8.GetBytes(value.Text));
                    data.Write("\r\n"u8);
                    break;
                case RedisKind.Error: Line('-', value.Text); break;
                case RedisKind.Number: Line(':', value.Text); break;
                default: Line('+', value.Text); break;
            }
        }
        Emit(this);
        return data.WrittenSpan.ToArray();
    }

    internal static RedisReply Parse(byte[] data)
    {
        if (data.Length > 8 * 1024 * 1024) throw new InvalidDataException("Redis 应答超过 8 MiB，请缩小读取范围。");
        int position = 0, remaining = 65_536;
        RedisReply Read(int depth)
        {
            if (depth > 6 || position >= data.Length || --remaining < 0) throw Bad();
            byte type = data[position++];
            int end = data.AsSpan(position).IndexOf("\r\n"u8);
            if (end < 0) throw Bad();
            string line = RedisWire.Utf8.GetString(data, position, end);
            position += end + 2;
            if (type == '+') return Status(line);
            if (type == '-') return Error(line);
            if (type == ':' && long.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number))
                return Number(number);
            if ((type != '$' && type != '*') ||
                !int.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int length) || length < -1)
                throw Bad();
            if (length == -1) return Nil;
            if (type == '*')
            {
                if (length > remaining) throw Bad();
                var contents = new RedisReply[length];
                for (int i = 0; i < length; i++) contents[i] = Read(depth + 1);
                return Sequence(contents);
            }
            if (length > data.Length - position - 2 || data[position + length] != '\r' || data[position + length + 1] != '\n')
                throw Bad();
            string payload = RedisWire.Utf8.GetString(data, position, length);
            position += length + 2;
            return Bulk(payload);
        }

        var result = Read(0);
        return position == data.Length ? result : throw Bad();
        static InvalidDataException Bad() => new("无法解析 Redis RESP2 应答。");
    }
}

internal static class RedisWire
{
    internal const int ArgumentLimit = 65_536, PacketLimit = 1_048_576, ItemLimit = 2_048;
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] Pack(string[] args)
    {
        if (args.Length is < 1 or > ItemLimit || string.IsNullOrWhiteSpace(args[0]))
            throw new ArgumentException("请输入有效 Redis 命令。");
        int budget = PacketLimit;
        foreach (string value in args)
        {
            int bytes = Utf8.GetByteCount(value);
            if (bytes > ArgumentLimit || (budget -= bytes) < 0)
                throw new ArgumentException("Redis 文本参数上限 64 KiB，每次请求的内容上限 1 MiB。");
        }
        return RedisHelper.PackStringCommand(args);
    }

    // One reader per TCP connection. Keep any bytes belonging to the next pipelined request.
    internal sealed class FrameReader(Stream stream)
    {
        private readonly byte[] buffer = new byte[8192];
        private readonly byte[] length = new byte[10];
        private int index, end;
        private readonly ArrayBufferWriter<byte> raw = new();
        internal ReadOnlySpan<byte> LastRequest => raw.WrittenSpan;

        private async ValueTask<byte> Next(CancellationToken token)
        {
            if (index == end)
            {
                end = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (end == 0) throw new EndOfStreamException();
                index = 0;
            }
            raw.GetSpan(1)[0] = buffer[index];
            raw.Advance(1);
            return buffer[index++];
        }

        private async ValueTask<int> Size(char kind, int limit, CancellationToken token)
        {
            if (await Next(token) != kind) throw Invalid();
            int count = 0;
            for (;;)
            {
                byte digit = await Next(token);
                if (digit == '\r') break;
                if (digit is < 48 or > 57 || count == length.Length) throw Invalid();
                length[count++] = digit;
            }
            if (await Next(token) != '\n' || !Utf8Parser.TryParse(length.AsSpan(0, count), out int size, out int read) ||
                read != count || size > limit) throw Invalid();
            return size;
        }

        internal async ValueTask<string[]> Read(CancellationToken token)
        {
            raw.Clear();
            int count = await Size('*', ItemLimit, token);
            if (count < 1) throw Invalid();
            string[] parts = new string[count];
            int budget = PacketLimit;
            for (int i = 0; i < count; i++)
            {
                int size = await Size('$', Math.Min(budget, ArgumentLimit), token);
                budget -= size;
                var payload = new byte[size];
                int cached = Math.Min(size, end - index);
                buffer.AsSpan(index, cached).CopyTo(payload);
                index += cached;
                if (cached < size)
                    await stream.ReadExactlyAsync(payload.AsMemory(cached), token).ConfigureAwait(false);
                raw.Write(payload);
                if (await Next(token) != '\r' || await Next(token) != '\n') throw Invalid();
                parts[i] = Utf8.GetString(payload);
            }
            return parts;
        }

        internal async ValueTask<RedisReply> ReadReply(CancellationToken token)
        {
            raw.Clear();
            await Consume(0, token).ConfigureAwait(false);
            return RedisReply.Parse(raw.WrittenSpan.ToArray());
        }

        private async ValueTask Consume(int depth, CancellationToken token)
        {
            if (depth > 2 || raw.WrittenCount > PacketLimit) throw Invalid();
            byte kind = await Next(token);
            int first = raw.WrittenCount;
            while (await Next(token) != '\r')
                if (raw.WrittenCount - first > 4096) throw Invalid();
            int size = raw.WrittenCount - first - 1;
            if (await Next(token) != '\n') throw Invalid();
            if (kind is (byte)'+' or (byte)'-' or (byte)':') return;
            if (!Utf8Parser.TryParse(raw.WrittenSpan.Slice(first, size), out int count, out var used) ||
                used != size || count < -1) throw Invalid();
            if (kind == '*')
            {
                if (count > 8) throw Invalid();
                for (int i = 0; i < count; i++) await Consume(depth + 1, token).ConfigureAwait(false);
                return;
            }
            if (kind != '$' || count > PacketLimit - raw.WrittenCount) throw Invalid();
            if (count < 0) return;
            var destination = raw.GetMemory(count)[..count];
            int cached = Math.Min(count, end - index);
            buffer.AsMemory(index, cached).CopyTo(destination);
            index += cached;
            if (cached < count) await stream.ReadExactlyAsync(destination[cached..], token).ConfigureAwait(false);
            raw.Advance(count);
            if (await Next(token) != '\r' || await Next(token) != '\n') throw Invalid();
        }

        private static InvalidDataException Invalid() => new("ERR invalid RESP2 command");
    }
}
