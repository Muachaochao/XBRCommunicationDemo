using System.Text.Json;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public sealed record HttpBookmark(bool Https, bool Latin1, bool CrossDomain, bool NoRecord,
    WebRequestData Request, WebRequestData[] Saved, WebRoute[] Routes, int Tab, int Format);

public sealed record HttpHistoryItem(DateTimeOffset Time, string Address, WebRequestData Request, string Status, double Duration)
{
    public string DisplayTime => Time.LocalDateTime.ToString("MM-dd HH:mm:ss");
    public string Method => Request.Method;
    public string Path => Request.Path;
    public string Elapsed => $"{Duration:N1} ms";
}

// Shell-scoped. Unlike response buffers, request history can survive a restart. Never store
// an identity, attachment, absolute file path, protected headers, or the response body.
public sealed class WebHistory(string? path = null)
{
    private List<HttpHistoryItem>? cached;
    public long Version { get; private set; }

    public IReadOnlyList<HttpHistoryItem> Items
    {
        get
        {
            if (cached != null) return cached;
            if (path == null || !File.Exists(path)) return cached = [];
            if (new FileInfo(path).Length > 24 * 1024 * 1024) throw new InvalidDataException("HTTP 历史文件超过 24 MiB，已保留原文件。");
            var data = JsonSerializer.Deserialize<HttpHistoryItem[]>(File.ReadAllText(path)) ?? [];
            return cached = data.Take(200).Select(Validated).ToList();
        }
    }

    private static HttpHistoryItem Validated(HttpHistoryItem item)
    {
        item.Request.Validate();
        if (!Uri.TryCreate(item.Address, UriKind.Absolute, out var origin) ||
            origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0)
            throw new InvalidDataException("历史记录的地址无效。");
        return item with
        {
            Address = origin.GetLeftPart(UriPartial.Authority),
            Request = WebPrivacy.Clean(item.Request)
        };
    }

    public void Add(HttpHistoryItem item)
    {
        item = Validated(item);
        if (JsonSerializer.SerializeToUtf8Bytes(item).Length > 98304)
            throw new InvalidDataException("单次请求超过 96 KiB，本次未记入历史。");
        Save(Items.Prepend(item).Take(200).ToList());
    }

    public void Remove(HttpHistoryItem item) => Save(Items.Where(x => !ReferenceEquals(x, item)).ToList());

    private void Save(List<HttpHistoryItem> data)
    {
        if (path != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(data));
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        cached = data;
        Version++;
    }
}
