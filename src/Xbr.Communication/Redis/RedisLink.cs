using System.Diagnostics;
using System.Globalization;
using System.Text;
using HslCommunication.Enthernet.Redis;

namespace Xbr.Communication;

public sealed record RedisOptions(string Host, int Port, int Database = 0, int ConnectTimeout = 3000,
    int ReceiveTimeout = 3000, bool ShortConnection = false)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Uri.CheckHostName(Host) is not (UriHostNameType.IPv4 or UriHostNameType.Dns))
            throw new ArgumentException("请输入 Redis 地址。");
        if (Port is < 1 or > 65535) throw new ArgumentException("端口应为 1–65535。");
        if (Database is < 0 or > 65535) throw new ArgumentException("数据库编号应为 0–65535。");
        if (ConnectTimeout is < 1 or > 600000 || ReceiveTimeout is < 1 or > 600000)
            throw new ArgumentException("超时应为 1–600000 ms。");
    }
}

public sealed record RedisResult(RedisReply Reply, string Raw, double Milliseconds);
public sealed record RedisKeys(string[] Keys, long Total, bool More);
public sealed record RedisElement(int Position, string Name, string Value);
public sealed record RedisValue(string Key, string Type, long Ttl, long Length, RedisElement[] Items, bool More)
{
    public string TimeLabel => Ttl switch { -1 => "永久", -2 => "不存在", _ => $"{Ttl} s" };
}

/// <summary>HSL handles the connection, authentication, RESP framing and socket deadlines.</summary>
public sealed partial class RedisLink
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private RedisClient? client;
    private RedisOptions? config;
    private int db;
    public bool IsConnected => client != null;
    public int Database => db;
    public RedisOptions? Options => config;

    public async Task OpenAsync(RedisOptions settings, string password = "")
    {
        settings.Validate();
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (client != null) throw new InvalidOperationException("请先断开 Redis。");
            var next = new RedisClient(settings.Host, settings.Port, password)
            {
                ConnectTimeOut = settings.ConnectTimeout, ReceiveTimeOut = settings.ReceiveTimeout
            };
            try
            {
                if (!settings.ShortConnection) await ConnectAsync(next, settings.Database).ConfigureAwait(false);
                config = settings;
                db = settings.Database;
                client = next;
            }
            catch { Close(next); throw; }
        }
        finally { gate.Release(); }
    }

    private static async Task ConnectAsync(RedisClient redis, int index)
    {
        var connection = await redis.ConnectServerAsync().ConfigureAwait(false);
        DeviceValues.Check(connection);
        if (index != 0) DeviceValues.Check(await redis.SelectDBAsync(index).ConfigureAwait(false));
    }
    private static void Close(RedisClient redis)
    {
        try { redis.ConnectClose(); }
        finally { redis.Dispose(); }
    }

    public async Task CloseAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var last = client;
            client = null; config = null;
            if (last != null) Close(last);
        }
        finally { gate.Release(); }
    }

    public async Task SelectAsync(int index)
    {
        if (index is < 0 or > 65535) throw new ArgumentException("数据库编号应为 0–65535。");
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var redis = client ?? throw new InvalidOperationException("请先连接 Redis。");
            bool single = config!.ShortConnection;
            try
            {
                if (single) await ConnectAsync(redis, 0).ConfigureAwait(false);
                DeviceValues.Check(await redis.SelectDBAsync(index).ConfigureAwait(false));
                db = index;
                config = config with { Database = db };
            }
            finally { if (single) redis.ConnectClose(); }
        }
        finally { gate.Release(); }
    }

    public static string[] Split(string input)
    {
        if (input.Length > RedisWire.PacketLimit) throw new ArgumentException("命令过长。");
        List<string> words = [];
        StringBuilder word = new();
        char quote = '\0';
        bool started = false;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (quote == 0 && char.IsWhiteSpace(c))
            {
                if (started) { words.Add(word.ToString()); word.Clear(); started = false; }
                continue;
            }
            started = true;
            if (c == quote && quote != 0) { quote = '\0'; continue; }
            if (quote == 0 && c is '"' or '\'') { quote = c; continue; }
            if (c == '\\' && i + 1 < input.Length)
            {
                char next = input[++i];
                if (next is not ('"' or '\'' or '\\' or ' ' or 'n' or 'r' or 't')) word.Append('\\');
                c = next switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => next };
            }
            word.Append(c);
        }
        if (quote != 0) throw new ArgumentException("引号没有成对出现。");
        if (started) words.Add(word.ToString());
        if (words.Count is < 1 or > RedisWire.ItemLimit) throw new ArgumentException("请检查 Redis 命令及参数个数。");
        words[0] = words[0].ToUpperInvariant();
        return words.ToArray();
    }

    private static readonly HashSet<string> Operations = new((
        "PING ECHO SELECT DBSIZE SCAN EXISTS DEL RENAME RENAMENX TYPE TTL PTTL EXPIRE PEXPIRE PERSIST " +
        "GET SET SETEX PSETEX SETNX STRLEN MGET INCR INCRBY DECR DECRBY APPEND PUBLISH " +
        "HSET HSETNX HMSET HGET HGETALL HKEYS HVALS HDEL HLEN HEXISTS HMGET HINCRBY HSCAN " +
        "LPUSH RPUSH LPUSHX RPUSHX LPOP RPOP LRANGE LINDEX LSET LTRIM LREM LINSERT LLEN " +
        "SADD SREM SMEMBERS SISMEMBER SCARD SSCAN SPOP ZADD ZREM ZRANGE ZREVRANGE ZCARD " +
        "ZSCORE ZRANK ZREVRANK ZINCRBY ZSCAN").Split(' '), StringComparer.OrdinalIgnoreCase);

    public static string[] Command(string text)
    {
        string[] parts = Split(text);
        CheckCommand(parts);
        return parts;
    }

    private static void CheckCommand(string[] parts)
    {
        if (parts.Length == 0 || !Operations.Contains(parts[0]))
            throw new ArgumentException("请选择键值、集合、查询或发布命令。认证、管理、清库和订阅不走此输入框。");
    }

    public async Task<RedisResult> RunAsync(params string[] parts)
    {
        CheckCommand(parts);
        if (parts[0].Equals("SELECT", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                throw new ArgumentException("SELECT 需要一个非负数据库编号。");
            var timer = Stopwatch.StartNew();
            await SelectAsync(index).ConfigureAwait(false);
            return new(RedisReply.Ok, "+OK\r\n", timer.Elapsed.TotalMilliseconds);
        }
        return await SendAsync(parts).ConfigureAwait(false);
    }

    // The UI requires an explicit confirmation for the selected endpoint and database.
    public Task<RedisResult> ClearConfirmedAsync(RedisOptions target) => SendAsync(["FLUSHDB"], target);

    private async Task<RedisResult> SendAsync(string[] parts, RedisOptions? confirmed = null)
    {
        byte[] request = RedisWire.Pack(parts);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var redis = client ?? throw new InvalidOperationException("请先连接 Redis。");
            if (confirmed != null && confirmed != config) throw new InvalidOperationException("目标已改变，请重新确认。");
            var timer = Stopwatch.StartNew();
            bool single = config!.ShortConnection;
            try
            {
                if (single) await ConnectAsync(redis, db).ConfigureAwait(false);
                var raw = await redis.ReadFromCoreServerAsync(request).ConfigureAwait(false);
                DeviceValues.Check(raw);
                var reply = RedisReply.Parse(raw.Content);
                if (reply.Kind == RedisKind.Error) throw new InvalidOperationException(reply.Text);
                return new(reply, RedisWire.Utf8.GetString(raw.Content), timer.Elapsed.TotalMilliseconds);
            }
            finally { if (single) redis.ConnectClose(); }
        }
        finally { gate.Release(); }
    }
}
