using System.Globalization;

namespace Xbr.Communication;

public sealed partial class RedisLink
{
    public async Task<RedisKeys> KeysAsync(string pattern = "*", int limit = 4096, CancellationToken token = default)
    {
        if (limit is < 1 or > 16384) throw new ArgumentOutOfRangeException(nameof(limit));
        long total = (await RunAsync("DBSIZE").ConfigureAwait(false)).Reply.Integer;
        HashSet<string> names = new(StringComparer.Ordinal);
        bool more = false;
        string cursor = "0";
        int steps = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            var reply = (await RunAsync("SCAN", cursor, "MATCH", pattern.Length == 0 ? "*" : pattern, "COUNT", "128").ConfigureAwait(false)).Reply;
            var items = Advance(reply, out cursor);
            foreach (var item in items)
            {
                if (names.Count == limit && !names.Contains(item.Text)) { more = true; break; }
                names.Add(item.Text);
            }
            more |= steps++ >= 255 && cursor != "0";
        }
        while (cursor != "0" && !more);
        return new(names.Order(StringComparer.Ordinal).ToArray(), total, more);
    }

    private static RedisReply[] Advance(RedisReply page, out string cursor)
    {
        if (page.Items.Length != 2 || page.Items[1].Kind != RedisKind.Array ||
            !ulong.TryParse(page.Items[0].Text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new InvalidDataException("无效的 Redis 游标。");
        cursor = page.Items[0].Text;
        return page.Items[1].Items;
    }

    public async Task<RedisValue> ValueAsync(string key, int limit = 512, bool descending = false,
        CancellationToken token = default)
    {
        if (limit is < 1 or > 16384) throw new ArgumentOutOfRangeException(nameof(limit));
        string type = (await RunAsync("TYPE", key).ConfigureAwait(false)).Reply.Text;
        if (type == "none") return new(key, type, -2, 0, [], false);
        long ttl = (await RunAsync("TTL", key).ConfigureAwait(false)).Reply.Integer;
        if (ttl == -2) return new(key, "none", ttl, 0, [], false);
        string countCommand = type switch
        {
            "hash" => "HLEN", "set" => "SCARD", "zset" => "ZCARD", "string" => "STRLEN", "list" => "LLEN",
            _ => throw new NotSupportedException("暂不支持此类型 · " + type)
        };
        long length = (await RunAsync(countCommand, key).ConfigureAwait(false)).Reply.Integer;
        List<RedisElement> rows = [];
        switch (type)
        {
            case "string":
                var value = (await RunAsync("GET", key).ConfigureAwait(false)).Reply;
                if (value.IsNil) return new(key, "none", -2, 0, [], false);
                rows.Add(new(0, "", value.Text));
                break;
            case "list": case "zset":
                for (int offset = 0; offset < Math.Min(limit, length); offset += 128)
                {
                    token.ThrowIfCancellationRequested();
                    string first = offset.ToString(CultureInfo.InvariantCulture);
                    string end = (Math.Min(limit, offset + 128) - 1).ToString(CultureInfo.InvariantCulture);
                    var frame = type == "list" ? await RunAsync("LRANGE", key, first, end).ConfigureAwait(false)
                        : await RunAsync(descending ? "ZREVRANGE" : "ZRANGE", key, first, end, "WITHSCORES").ConfigureAwait(false);
                    var data = frame.Reply.Items;
                    if (data.Length == 0) break;
                    if (type == "list")
                        foreach (var entry in data) rows.Add(new(rows.Count, rows.Count.ToString(), entry.Text));
                    else
                    {
                        if (data.Length % 2 != 0) throw new InvalidDataException("有序集合的成员和分数不匹配。");
                        for (int i = 0; i < data.Length; i += 2) rows.Add(new(rows.Count, data[i].Text, data[i + 1].Text));
                    }
                }
                break;
            case "hash": case "set":
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                string cursor = "0";
                int steps = 0;
                int stride = type == "hash" ? 2 : 1;
                do
                {
                    token.ThrowIfCancellationRequested();
                    var frame = await RunAsync(type == "hash" ? "HSCAN" : "SSCAN", key, cursor, "COUNT", "128").ConfigureAwait(false);
                    var data = Advance(frame.Reply, out cursor);
                    if (data.Length % stride != 0) throw new InvalidDataException("哈希字段与值不匹配。");
                    for (int i = 0; i < data.Length && fields.Count < limit; i += stride)
                        fields[data[i].Text] = type == "hash" ? data[i + 1].Text : data[i].Text;
                }
                while (cursor != "0" && fields.Count < limit && ++steps < 256);
                foreach (var pair in fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    rows.Add(new(rows.Count, pair.Key, pair.Value));
                break;
        }
        return new(key, type, ttl, length, rows.ToArray(), type != "string" && rows.Count != length);
    }
}

public sealed record RedisCopyReport(int Copied, int Expired, string[] Errors)
{
    public string Summary => $"已同步 {Copied}    已过期 {Expired}    失败 {Errors.Length}";
}

public static class RedisCopy
{
    /// <summary>Only matching source keys are copied. Other keys in the destination are left alone.</summary>
    public static async Task<RedisCopyReport> TransferAsync(RedisLink source, RedisLink destination, string pattern = "*",
        CancellationToken token = default)
    {
        var from = source.Options ?? throw new InvalidOperationException("请连接源库。");
        var to = destination.Options ?? throw new InvalidOperationException("请连接目标库。");
        if (from.Host.Equals(to.Host, StringComparison.OrdinalIgnoreCase) && from.Port == to.Port && from.Database == to.Database)
            throw new ArgumentException("源库与目标库相同。");
        var catalog = await source.KeysAsync(pattern, token: token).ConfigureAwait(false);
        if (catalog.More) throw new InvalidOperationException("匹配范围过大，请缩小匹配条件后同步。");
        int copied = 0, expired = 0;
        List<string> errors = [];
        foreach (var key in catalog.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (source.Options != from || destination.Options != to) throw new InvalidOperationException("连接已改变，同步已停止。");
            try
            {
                var value = await source.ValueAsync(key, 4096, token: token).ConfigureAwait(false);
                if (value.Type == "none") { expired++; continue; }
                if (value.More || value.Items.Length == 0) throw new InvalidOperationException("源数据不完整，保留原目标键。");
                if (await ReplaceAsync(source, destination, value, token).ConfigureAwait(false)) copied++;
                else expired++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{key} · {ex.Message}");
                if (errors.Count >= 10) throw new InvalidOperationException("同步出现 10 个错误，已停止。首条错误 " + errors[0]);
            }
        }
        return new(copied, expired, errors.ToArray());
    }

    // Build an isolated key first. A failed field, cancellation or expired source does not truncate the target.
    private static async Task<bool> ReplaceAsync(RedisLink source, RedisLink to, RedisValue value, CancellationToken token)
    {
        string temp = "__xbr_copy_" + Guid.NewGuid().ToString("N");
        bool staged = false;
        try
        {
            foreach (var group in value.Items.Chunk(6))
            {
                token.ThrowIfCancellationRequested();
                string[] parts = value.Type switch
                {
                    "string" => ["SET", temp, group[0].Value],
                    "hash" => ["HSET", temp, .. group.SelectMany(x => new[] { x.Name, x.Value })],
                    "list" => ["RPUSH", temp, .. group.Select(x => x.Value)],
                    "set" => ["SADD", temp, .. group.Select(x => x.Name)],
                    "zset" => ["ZADD", temp, .. group.SelectMany(x => new[] { x.Value, x.Name })],
                    _ => throw new NotSupportedException("不支持此 Redis 类型。")
                };
                await to.RunAsync(parts).ConfigureAwait(false);
                staged = true;
                if ((await to.RunAsync("EXPIRE", temp, "300").ConfigureAwait(false)).Reply.Integer != 1)
                    throw new InvalidOperationException("临时键已过期。");
            }
            token.ThrowIfCancellationRequested();
            long ms = (await source.RunAsync("PTTL", value.Key).ConfigureAwait(false)).Reply.Integer;
            if (ms is -2 or 0) return false;
            var expiry = ms < 0 ? await to.RunAsync("PERSIST", temp).ConfigureAwait(false)
                : await to.RunAsync("PEXPIRE", temp, ms.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            if (expiry.Reply.Integer != 1) throw new InvalidOperationException("未能设置目标有效期。");
            token.ThrowIfCancellationRequested();
            await to.RunAsync("RENAME", temp, value.Key).ConfigureAwait(false);
            staged = false;
            return true;
        }
        finally
        {
            if (staged)
            {
                try { await to.RunAsync("DEL", temp).ConfigureAwait(false); }
                catch { /* The staging key has a bounded lifetime while it is being populated. */ }
            }
        }
    }
}
