using static Xbr.Communication.RedisReply;

namespace Xbr.Communication;

internal sealed partial class RedisDatabase
{
    private RedisReply Collection(string[] a, Entry? current)
    {
        string cmd = a[0], key = a[1];
        string type = cmd switch
        {
            "HSET" or "HMSET" or "HSETNX" or "HGET" or "HGETALL" or "HKEYS" or "HVALS" or "HDEL" or "HLEN" or
                "HEXISTS" or "HMGET" or "HINCRBY" or "HSCAN" => "hash",
            "LPUSH" or "RPUSH" or "LPUSHX" or "RPUSHX" or "LPOP" or "RPOP" or "LRANGE" or "LINDEX" or "LSET" or
                "LTRIM" or "LREM" or "LINSERT" or "LLEN" => "list",
            "SADD" or "SREM" or "SMEMBERS" or "SISMEMBER" or "SCARD" or "SSCAN" or "SPOP" => "set",
            "ZADD" or "ZREM" or "ZRANGE" or "ZREVRANGE" or "ZCARD" or "ZSCORE" or "ZRANK" or
                "ZREVRANK" or "ZINCRBY" or "ZSCAN" => "zset",
            _ => ""
        };
        if (type.Length == 0) return Error("ERR unsupported local command");
        Require(current == null || current.Type == type, WrongType);
        bool update = cmd is "HSET" or "HMSET" or "HSETNX" or "HDEL" or "HINCRBY" or "LPUSH" or "LPUSHX" or
            "RPUSH" or "RPUSHX" or "LPOP" or "RPOP" or "LSET" or "LREM" or "LINSERT" or "LTRIM" or
            "SADD" or "SREM" or "SPOP" or "ZADD" or "ZREM" or "ZINCRBY";
        var entry = current == null ? new Entry(type) : update ? current.Copy() : current;
        var map = entry.Fields;
        var lines = entry.Lines;
        int count = entry.Count;
        int Index(long n) => (int)Math.Clamp(n < 0 ? n + count : n, -1, count);
        RedisReply Finish(RedisReply result)
        {
            Save(key, entry);
            return result;
        }
        switch (cmd)
        {
            case "HSCAN": case "ZSCAN": case "SSCAN":
                return Page(a, 2, map.Keys.Order(StringComparer.Ordinal), type == "set" ? null : name => map[name]);
            case "HGET": case "ZSCORE":
                Require(a.Length == 3);
                return Bulk(map.GetValueOrDefault(a[2]));
            case "HMGET":
                Require(a.Length >= 3);
                return List(a.Skip(2).Select(name => map.GetValueOrDefault(name)));
            case "HGETALL":
                Require(a.Length == 2);
                return List(map.SelectMany(pair => new[] { pair.Key, pair.Value }));
            case "HKEYS": case "SMEMBERS": case "HVALS":
                Require(a.Length == 2);
                return cmd == "HVALS" ? List(map.Values) : List(map.Keys);
            case "HEXISTS": case "SISMEMBER":
                Require(a.Length == 3);
                return Number(map.ContainsKey(a[2]) ? 1 : 0);
            case "HSETNX": case "HSET": case "HMSET":
                Require(a.Length >= 4 && (a.Length % 2) == 0);
                if (cmd == "HSETNX")
                {
                    Require(a.Length == 4);
                    if (map.ContainsKey(a[2])) return Number(0);
                }
                for (int i = 2; i < a.Length; i += 2) map[a[i]] = a[i + 1];
                return Finish(cmd == "HMSET" ? Ok : Number(map.Count - count));
            case "HINCRBY":
                Require(a.Length == 4);
                long next = checked(Long(map.GetValueOrDefault(a[2], "0")) + Long(a[3]));
                map[a[2]] = next.ToString(Invariant);
                return Finish(Number(next));
            case "HDEL": case "SREM": case "ZREM":
                Require(a.Length >= 3);
                for (int i = 2; i < a.Length; i++) map.Remove(a[i]);
                return Finish(Number(count - map.Count));
            case "LLEN": case "SCARD": case "ZCARD": case "HLEN":
                Require(a.Length == 2);
                return Number(count);
            case "LPUSH": case "RPUSH": case "LPUSHX": case "RPUSHX":
                Require(a.Length >= 3);
                if (cmd.EndsWith('X') && current == null) return Number(0);
                if (cmd[0] == 'L') lines.InsertRange(0, a.Skip(2).Reverse());
                else lines.AddRange(a.Skip(2));
                return Finish(Number(lines.Count));
            case "LPOP": case "RPOP":
                Require(a.Length == 2);
                if (count == 0) return Nil;
                int side = cmd == "LPOP" ? 0 : count - 1;
                var pop = Bulk(lines[side]);
                lines.RemoveAt(side);
                return Finish(pop);
            case "LSET": case "LINDEX":
                Require(a.Length == (cmd == "LSET" ? 4 : 3));
                int index = Index(Long(a[2]));
                if (index < 0 || index >= count) return cmd == "LSET" ? Error("ERR index out of range") : Nil;
                if (cmd == "LINDEX") return Bulk(lines[index]);
                lines[index] = a[3];
                return Finish(Ok);
            case "LINSERT":
                Require(a.Length == 5);
                if (current == null) return Number(0);
                int pivot = lines.IndexOf(a[3]);
                if (pivot == -1) return Number(-1);
                string position = a[2].ToUpperInvariant();
                Require(position is "BEFORE" or "AFTER", "ERR syntax error");
                lines.Insert(pivot + (position == "AFTER" ? 1 : 0), a[4]);
                return Finish(Number(lines.Count));
            case "LREM":
                Require(a.Length == 4);
                long n = Long(a[2]);
                if (n < 0) lines.Reverse();
                long left = n == 0 || n == long.MinValue ? long.MaxValue : Math.Abs(n);
                lines.RemoveAll(item => item == a[3] && left-- > 0);
                if (n < 0) lines.Reverse();
                return Finish(Number(count - lines.Count));
            case "LRANGE": case "LTRIM": case "ZRANGE": case "ZREVRANGE":
                bool scores = cmd[0] == 'Z' && a.Length == 5 && a[4].Equals("WITHSCORES", StringComparison.OrdinalIgnoreCase);
                Require(a.Length == 4 || scores);
                int start = Math.Max(0, Index(Long(a[2]))), last = Index(Long(a[3]));
                int length = Math.Max(0, last - start + 1);
                if (cmd == "LTRIM")
                {
                    entry.Lines = [.. lines.Skip(start).Take(length)];
                    return Finish(Ok);
                }
                if (cmd == "LRANGE") return List(lines.Skip(start).Take(length));
                var rows = Sorted(map, cmd == "ZREVRANGE").Skip(start).Take(length);
                return scores ? List(rows.SelectMany(name => new[] { name, map[name] })) : List(rows);
            case "SADD":
                Require(a.Length >= 3);
                for (int i = 2; i < a.Length; i++) map[a[i]] = "";
                return Finish(Number(map.Count - count));
            case "SPOP":
                Require(a.Length == 2);
                if (map.Count == 0) return Nil;
                string member = map.Keys.ElementAt(Random.Shared.Next(map.Count));
                map.Remove(member);
                return Finish(Bulk(member));
            case "ZADD":
                Require(a.Length >= 4 && a.Length % 2 == 0);
                for (int i = 2; i < a.Length; i += 2) map[a[i + 1]] = Score(a[i]).ToString("R", Invariant);
                return Finish(Number(map.Count - count));
            case "ZINCRBY":
                Require(a.Length == 4);
                double sum = Score(a[2]) + Score(map.GetValueOrDefault(a[3], "0"));
                Require(double.IsFinite(sum), "ERR value is not a valid float");
                map[a[3]] = sum.ToString("R", Invariant);
                return Finish(Bulk(map[a[3]]));
            case "ZRANK": case "ZREVRANK":
                Require(a.Length == 3);
                int rank = Sorted(map, cmd == "ZREVRANK").ToList().IndexOf(a[2]);
                return rank == -1 ? Nil : Number(rank);
            default: return Error("ERR unsupported local command");
        }
    }

    private static IEnumerable<string> Sorted(Dictionary<string, string> map, bool reverse)
    {
        var names = map.Keys.OrderBy(name => Score(map[name])).ThenBy(name => name, StringComparer.Ordinal);
        return reverse ? names.Reverse() : names;
    }
}
