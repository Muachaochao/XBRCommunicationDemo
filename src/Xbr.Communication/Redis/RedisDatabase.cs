using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static Xbr.Communication.RedisReply;

namespace Xbr.Communication;

/// <summary>A bounded UTF-8 teaching database. Commands are serialized by RedisLoopback.</summary>
internal sealed partial class RedisDatabase
{
    private const int KeysLimit = 4096, MembersLimit = 16_384, Capacity = 2_097_152;
    private const string WrongType = "WRONGTYPE Operation against a key holding the wrong kind of value";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly Dictionary<string, Entry> keys = new(StringComparer.Ordinal);
    private long used;

    private sealed class Entry(string type)
    {
        public string Type { get; } = type;
        public long? Expires;
        public string Text = "";
        public List<string> Lines = [];
        public Dictionary<string, string> Fields = new(StringComparer.Ordinal);
        public int Count => Type == "list" ? Lines.Count : Fields.Count;
        public long Bytes => 80L + RedisWire.Utf8.GetByteCount(Text) +
            Lines.Sum(s => 16L + RedisWire.Utf8.GetByteCount(s)) +
            Fields.Sum(pair => 40L + RedisWire.Utf8.GetByteCount(pair.Key) + RedisWire.Utf8.GetByteCount(pair.Value));
        public Entry Copy() => new(Type) { Expires = Expires, Text = Text, Lines = [.. Lines], Fields = new(Fields, StringComparer.Ordinal) };
    }

    internal int Count { get { Expire(); return keys.Count; } }
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static void Require(bool ok, string error = "ERR wrong number of arguments")
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private static long Long(string value)
    {
        if (long.TryParse(value, NumberStyles.AllowLeadingSign, Invariant, out long n)) return n;
        throw new InvalidOperationException("ERR value is not an integer or out of range");
    }

    private static double Score(string value)
    {
        if (double.TryParse(value, NumberStyles.Float, Invariant, out double score) && double.IsFinite(score)) return score;
        throw new InvalidOperationException("ERR value is not a valid float");
    }

    private void Remove(string key)
    {
        if (keys.Remove(key, out var old)) used -= RedisWire.Utf8.GetByteCount(key) + old.Bytes;
    }

    private void Expire()
    {
        long now = Now;
        foreach (var old in keys.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray()) Remove(old);
    }

    private Entry? Find(string key)
    {
        if (!keys.TryGetValue(key, out var item)) return null;
        if (!(item.Expires <= Now)) return item;
        Remove(key);
        return null;
    }

    private void Save(string key, Entry value)
    {
        if (value.Type != "string" && value.Count == 0) { Remove(key); return; }
        if (keys.Count >= KeysLimit || used + value.Bytes > Capacity) Expire();
        var prior = keys.GetValueOrDefault(key);
        long size = used + value.Bytes + (prior == null ? RedisWire.Utf8.GetByteCount(key) : -prior.Bytes);
        Require(size <= Capacity && (prior != null || keys.Count < KeysLimit) && value.Count <= MembersLimit &&
            RedisWire.Utf8.GetByteCount(value.Text) <= RedisWire.ArgumentLimit, "ERR local database limit");
        keys[key] = value;
        used = size;
    }

    internal RedisReply Execute(string[] a)
    {
        string cmd = a[0];
        string key = a.Length > 1 ? a[1] : "";
        switch (cmd)
        {
            case "DBSIZE": Require(a.Length == 1); return Number(Count);
            case "FLUSHDB": Require(a.Length == 1); keys.Clear(); used = 0; return Ok;
            case "KEYS": case "SCAN":
                Expire();
                var names = keys.Keys.Order(StringComparer.Ordinal);
                if (cmd == "SCAN") return Page(a, 1, names);
                Require(a.Length == 2);
                return List(names.Where(Matcher(key)));
            case "EXISTS": case "DEL":
                Require(a.Length >= 2);
                int matched = 0;
                foreach (var name in a.Skip(1))
                    if (Find(name) != null) { matched++; if (cmd == "DEL") Remove(name); }
                return Number(matched);
            case "MGET":
                Require(a.Length >= 2);
                return List(a.Skip(1).Select(name => Find(name) is { Type: "string" } item ? item.Text : null));
        }

        Require(a.Length >= 2);
        var current = Find(key);
        switch (cmd)
        {
            case "TYPE": Require(a.Length == 2); return Status(current?.Type ?? "none");
            case "RENAME": case "RENAMENX":
                Require(a.Length == 3);
                if (current == null) return Error("ERR no such key");
                if (cmd == "RENAMENX" && Find(a[2]) != null) return Number(0);
                if (key != a[2])
                {
                    Remove(key);
                    try { Save(a[2], current); }
                    catch { Save(key, current); throw; }
                }
                return cmd == "RENAME" ? Ok : Number(1);
            case "PERSIST":
                Require(a.Length == 2);
                if (current?.Expires == null) return Number(0);
                current.Expires = null; return Number(1);
            case "EXPIRE": case "PEXPIRE":
                Require(a.Length == 3);
                long time = checked(Long(a[2]) * (cmd == "EXPIRE" ? 1000 : 1));
                if (current == null) return Number(0);
                if (time <= 0) Remove(key); else current.Expires = checked(Now + time);
                return Number(1);
            case "TTL": case "PTTL":
                Require(a.Length == 2);
                if (current == null) return Number(-2);
                if (current.Expires == null) return Number(-1);
                long remaining = Math.Max(0, current.Expires.Value - Now);
                return Number(cmd == "TTL" ? (remaining + 500) / 1000 : remaining);
            case "SET": case "SETEX": case "PSETEX": case "SETNX":
                Require(a.Length >= 3);
                if (cmd is "SETEX" or "PSETEX")
                {
                    Require(a.Length == 4);
                    a = ["SET", key, a[3], cmd == "SETEX" ? "EX" : "PX", a[2]];
                }
                bool nx = cmd == "SETNX", xx = false, keep = false;
                long? expiry = null;
                for (int i = 3; i < a.Length; i++)
                {
                    string option = a[i].ToUpperInvariant();
                    if (option == "NX") nx = true;
                    else if (option == "XX") xx = true;
                    else if (option == "KEEPTTL") keep = true;
                    else if (option is "EX" or "PX" && i + 1 < a.Length)
                    {
                        long duration = Long(a[++i]);
                        Require(duration > 0, "ERR invalid expire time");
                        expiry = checked(Now + duration * (option == "EX" ? 1000 : 1));
                    }
                    else return Error("ERR syntax error");
                }
                Require(!(nx && xx || keep && expiry.HasValue), "ERR syntax error");
                if (nx && current != null || xx && current == null) return cmd == "SETNX" ? Number(0) : Nil;
                Save(key, new("string") { Text = a[2], Expires = keep ? current?.Expires : expiry });
                return cmd == "SETNX" ? Number(1) : Ok;
            case "GET": case "STRLEN":
                Require(a.Length == 2);
                Require(current is null or { Type: "string" }, WrongType);
                return cmd == "GET" ? Bulk(current?.Text) : Number(RedisWire.Utf8.GetByteCount(current?.Text ?? ""));
            case "INCR": case "INCRBY": case "DECR": case "DECRBY": case "APPEND":
                Require(a.Length == (cmd is "INCR" or "DECR" ? 2 : 3));
                Require(current is null or { Type: "string" }, WrongType);
                var updated = current?.Copy() ?? new("string");
                if (cmd == "APPEND")
                {
                    updated.Text += a[2];
                    Save(key, updated);
                    return Number(RedisWire.Utf8.GetByteCount(updated.Text));
                }
                long initial = current == null ? 0 : Long(current.Text);
                long step = a.Length == 2 ? 1 : Long(a[2]);
                long number = checked(cmd[0] == 'D' ? initial - step : initial + step);
                updated.Text = number.ToString(Invariant);
                Save(key, updated);
                return Number(number);
            default:
                return Collection(a, current);
        }
    }

    private static RedisReply Page(string[] a, int first, IEnumerable<string> source, Func<string, string>? second = null)
    {
        Require(a.Length > first && (a.Length - first) % 2 == 1);
        long cursor = Long(a[first]);
        Require(cursor >= 0, "ERR invalid cursor");
        long count = 10;
        Func<string, bool> matches = _ => true;
        for (int i = first + 1; i < a.Length; i += 2)
        {
            if (a[i].Equals("COUNT", StringComparison.OrdinalIgnoreCase)) count = Long(a[i + 1]);
            else if (a[i].Equals("MATCH", StringComparison.OrdinalIgnoreCase)) matches = Matcher(a[i + 1]);
            else return Error("ERR syntax error");
        }
        Require(count > 0, "ERR invalid count");
        var ordered = source.ToArray();
        int start = (int)Math.Min(cursor, ordered.Length);
        int size = (int)Math.Min(count, ordered.Length - start);
        var page = ordered.Skip(start).Take(size).Where(matches);
        if (second != null) page = page.SelectMany(item => new[] { item, second(item) });
        return Sequence(Bulk(start + size < ordered.Length ? (start + size).ToString(Invariant) : "0"), List(page));
    }

    private static Func<string, bool> Matcher(string pattern)
    {
        if (pattern == "*") return _ => true;
        Require(pattern.Length <= 192, "ERR MATCH pattern too long");
        var regex = new StringBuilder(@"\A");
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '*') regex.Append(".*");
            else if (c == '?') regex.Append('.');
            else if (c == '[' && pattern.IndexOf(']', i + 1) is int close && close > i + 1)
            {
                regex.Append('[');
                for (++i; i < close; i++)
                {
                    char ch = pattern[i];
                    if (ch is '\\' or '[') regex.Append('\\');
                    regex.Append(ch);
                }
                regex.Append(']');
            }
            else
            {
                if (c == '\\' && i + 1 < pattern.Length) c = pattern[++i];
                regex.Append(Regex.Escape(c.ToString()));
            }
        }
        try
        {
            var re = new Regex(regex.Append(@"\z").ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking,
                TimeSpan.FromMilliseconds(100));
            return s => re.IsMatch(s);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        { throw new InvalidOperationException("ERR invalid MATCH pattern"); }
    }
}
