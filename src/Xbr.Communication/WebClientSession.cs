using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json;
using Formatting = Newtonsoft.Json.Formatting;
using Newtonsoft.Json.Linq;

namespace Xbr.Communication;

public enum WebBody { None, Multipart, Raw, UrlEncoded, Binary }
public sealed record WebField(string Key, string Value, string Description = "", bool Enabled = true);
public sealed record WebEndpoint(string Host, int Port, bool Https = false, bool Latin1 = false, int Timeout = 100000)
{
    public Uri Address
    {
        get
        {
            string host = Host.Trim();
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown || Port is < 1 or > 65535 || Timeout is < 1 or > 600000)
                throw new ArgumentException("请检查主机、端口和超时（1–600000 毫秒）。");
            return new UriBuilder(Https ? "https" : "http", host, Port).Uri;
        }
    }
}

// Authentication and local file selections only exist for the current editor.
public sealed record WebIdentity(int Type, string User, string Secret, string ApiKeyName = "X-API-Key", bool Query = false)
{
    public override string ToString() => "HTTP 身份设置";
}
public sealed record WebAttachment(string FileName, byte[] Bytes);
public sealed record WebRequestData(string Method, string Path, WebBody Kind, string ContentType, string Body,
    WebField[] Headers, WebField[] Fields, string Description = "", string Signature = "")
{
    public static WebRequestData Default => new("GET", "A", WebBody.Raw, "application/json", "", [], []);
    public static string[] Methods { get; } = ["GET", "POST", "PUT", "DELETE", "OPTIONS", "HEAD", "TRACE"];
    public static string[] Types { get; } = ["无", "form-data", "raw", "x-www-form-urlencoded", "binary"];
    public static string[] MediaTypes { get; } = ["none", "text/plain", "application/javascript", "application/json", "text/html", "application/xml",
        "multipart/form-data", "application/x-www-form-urlencoded", "application/octet-stream"];

    public void Validate()
    {
        if (!Methods.Contains(Method) || !Enum.IsDefined(Kind)) throw new ArgumentException("请选择请求方法和数据类型。");
        if (Path.Length > 8192 || Path.Any(char.IsControl) || Path.Contains('#') || Path.Contains('\\'))
            throw new ArgumentException("请求路径不可包含控制字符、反斜杠或 #，最长 8192 字。");
        if (Description.Length > 4096 || Signature.Length > 4096) throw new ArgumentException("接口说明或签名过长。");
        if (Body.Length > 524288) throw new ArgumentException("文本请求体最多 524288 个字符。");
        if (ContentType.Length > 180 || ContentType.Any(char.IsControl) ||
            (ContentType != "none" && !string.IsNullOrWhiteSpace(ContentType) && !MediaTypeHeaderValue.TryParse(ContentType, out _)))
            throw new ArgumentException("请核对 Content-Type。");
        if (Fields.Length > 200 || Headers.Length > 100) throw new ArgumentException("最多 100 个请求头、200 个表单字段。");
        foreach (var f in Headers.Concat(Fields))
            if (string.IsNullOrWhiteSpace(f.Key) || f.Key.Length > 128 || f.Key.Any(char.IsControl)
                || f.Value.Length > 8192 || f.Description.Length > 256)
                throw new ArgumentException("字段名不能为空。名称最多 128 字，值 8192 字，备注 256 字。");
    }
}

public sealed record WebResponse(int Status, string Reason, string ContentType, string Headers, byte[] Bytes,
    string Text, double Milliseconds)
{
    public bool Success => Status is >= 200 and < 300;
    public string Render(int format)
    {
        if (Bytes.Length == 0) return "";
        if (format == 3)
            return BitConverter.ToString(Bytes, 0, Math.Min(Bytes.Length, 65536)).Replace('-', ' ') +
                (Bytes.Length > 65536 ? "\n… 仅预览前 65536 字节" : "");
        if (Text.Length > 262144) return Text[..262144] + "\n… 仅预览前 262144 字符";
        if (format == 1) return JToken.Parse(Text).ToString(Formatting.Indented);
        if (format == 2)
        {
            using var reader = XmlReader.Create(new StringReader(Text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 262144
            });
            return XDocument.Load(reader).ToString();
        }
        return Text;
    }
}

public static class WebPrivacy
{
    public static bool Sensitive(string name)
    {
        string key = string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return key is "key" or "sig" or "pin" or "pwd" or "session" || key.Contains("authorization") ||
            key.Contains("cookie") || key.Contains("apikey") || key.Contains("sessionid") || key.Contains("signature") ||
            key.Contains("password") || key.Contains("secret") || key.Contains("token") || key.Contains("credential");
    }

    // Do not silently save request secrets in history, diagnostic data, samples or connection files.
    public static string PathOnly(string url)
    {
        int split = url.IndexOf('?');
        string path = split < 0 ? url : url[..split];
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            path = absolute.AbsolutePath;
        return path;
    }

    public static string SafePath(string url)
    {
        int split = url.IndexOf('?');
        var path = PathOnly(url);
        if (split < 0) return path;
        var fields = url[(split + 1)..].Split('&').Where(x => !Sensitive(Uri.UnescapeDataString(x.Split('=')[0]))).ToArray();
        return fields.Length == 0 ? path : path + "?" + string.Join("&", fields);
    }

    public static WebRequestData Clean(WebRequestData source)
    {
        string body = source.Body;
        if (body.Length > 0)
        {
            try
            {
                if (JToken.Parse(body) is JContainer json)
                {
                    var privateFields = json.Descendants().OfType<JProperty>().Where(p => Sensitive(p.Name)).ToArray();
                    foreach (var field in privateFields) field.Remove();
                    if (privateFields.Length > 0) body = json.ToString(Formatting.Indented);
                }
            }
            catch (JsonException)
            {
                if (Sensitive(body)) body = "";
            }
        }
        return source with
        {
            Path = SafePath(source.Path),
            Headers = source.Headers.Where(x => !Sensitive(x.Key)).ToArray(),
            Fields = source.Fields.Where(x => !Sensitive(x.Key)).ToArray(),
            Body = body
        };
    }
}

public sealed class WebClientSession : IDisposable
{
    public const int FileLimit = 8 * 1024 * 1024;
    private readonly HttpClient client;
    public WebEndpoint Target { get; }
    public WebClientSession(WebEndpoint settings)
    {
        Target = settings;
        var address = Target.Address;
        // A separate .NET handler keeps normal certificate verification and timeouts local to this tab.
        client = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false,
            UseProxy = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromMilliseconds(settings.Timeout),
            MaxResponseContentBufferSize = FileLimit
        };
    }

    public static Uri RequestUri(WebEndpoint endpoint, WebRequestData draft)
    {
        draft.Validate();
        var root = endpoint.Address;
        var raw = draft.Path.Trim();
        if (draft.Method == "GET" && draft.Kind == WebBody.Raw && !raw.Contains('?') && draft.Body.Length > 0)
        {
            try
            {
                var data = JObject.Parse(draft.Body);
                static string Value(JToken value) => value is JArray list ? string.Join(";", list.Select(x => x.ToString())) : value.ToString();
                if (data.HasValues) raw += "?" + string.Join("&", data.Properties().Select(p =>
                    Uri.EscapeDataString(p.Name) + "=" + Uri.EscapeDataString(Value(p.Value)).Replace("%3B", ";", StringComparison.OrdinalIgnoreCase)));
            }
            catch (JsonException) { /* WinForms leaves the URL alone if raw is not an object. */ }
        }
        if (raw.Length > 32768 || !Uri.TryCreate(root, raw, out var url) || url.Scheme != root.Scheme ||
            url.Host != root.Host || url.Port != root.Port || url.UserInfo.Length != 0 || url.Fragment.Length != 0)
            throw new ArgumentException("请输入当前连接下的接口路径。更换目标请先断开连接。");
        return url;
    }

    private static HttpContent? Content(WebRequestData draft, WebAttachment? file)
    {
        // HSL uses an empty StringContent for none on non-GET verbs, retaining the current media type.
        if (draft.Method == "GET") return null;
        var fields = draft.Fields.Where(f => f.Enabled).ToArray();
        if (draft.Kind == WebBody.UrlEncoded)
            return new FormUrlEncodedContent(fields.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Last().Value));
        if (draft.Kind == WebBody.Multipart)
        {
            var form = new MultipartFormDataContent();
            try
            {
                foreach (var field in fields)
                    form.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);
                return form;
            }
            catch { form.Dispose(); throw; }
        }
        HttpContent content = draft.Kind switch
        {
            WebBody.None => new StringContent("", Encoding.UTF8),
            WebBody.Binary when file == null => throw new ArgumentException("请选择要发送的文件。重新打开连接后需要重新选择。"),
            WebBody.Binary when file.Bytes.Length > FileLimit => throw new ArgumentException("二进制文件上限为 8 MiB。"),
            WebBody.Binary => new ByteArrayContent(file.Bytes),
            _ => new StringContent(draft.Body, Encoding.UTF8)
        };
        if (draft.ContentType != "none" && !string.IsNullOrWhiteSpace(draft.ContentType))
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(draft.ContentType);
        return content;
    }

    private static void Apply(HttpRequestMessage request, WebRequestData draft, WebIdentity? auth)
    {
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        foreach (var row in draft.Headers.Where(s => s.Enabled)) headers[row.Key.Trim()] = row.Value;
        if (auth is { Type: > 0 })
        {
            if (auth.Secret.Length == 0 || auth.Secret.Any(char.IsControl)) throw new ArgumentException("请填写当前请求的认证信息。");
            if (auth.Type == 1)
                headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(auth.User + ":" + auth.Secret));
            else if (auth.Type == 2) headers["Authorization"] = "Bearer " + auth.Secret;
            else if (auth.Type == 3 && !string.IsNullOrWhiteSpace(auth.ApiKeyName))
            {
                if (!auth.Query) headers[auth.ApiKeyName] = auth.Secret;
                else
                {
                    var original = request.RequestUri!;
                    request.RequestUri = new Uri(original.AbsoluteUri + (original.Query.Length == 0 ? "?" : "&") +
                        Uri.EscapeDataString(auth.ApiKeyName) + "=" + Uri.EscapeDataString(auth.Secret));
                }
            }
            else throw new ArgumentException("请检查认证类型和 API Key 名称。");
        }
        foreach (var (name, value) in headers)
        {
            if (!name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)) ||
                name.Length == 0 || name.Length > 128 || value.Any(char.IsControl) ||
                name.ToLowerInvariant() is "host" or "content-length" or "transfer-encoding" or "connection" or "upgrade" or "proxy-authorization")
                throw new ArgumentException("请核对请求头名称和值。Host、报文长度和连接控制由客户端管理。");
            if (name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Content == null) continue;
                request.Content.Headers.Remove(name);
                request.Content.Headers.Add(name, value);
            }
            else request.Headers.Add(name, value);
        }
    }

    public Task<WebResponse> ExecuteAsync(WebRequestData draft, WebIdentity? auth = null, WebAttachment? file = null, CancellationToken token = default) =>
        SendAsync(draft, auth, file, false, token);

    public async Task<WebRpc[]> ReadRegistryAsync(WebIdentity? auth = null, CancellationToken token = default)
    {
        var result = await SendAsync(WebRequestData.Default with { Path = "/Apis", Kind = WebBody.None }, auth, null, true, token).ConfigureAwait(false);
        if (!result.Success) throw new InvalidOperationException($"无法读取 RPC 注册表，HTTP {result.Status}。");
        try { return JArray.Parse(result.Text).OfType<JObject>().Take(5000).Select(WebRpc.FromJson).ToArray(); }
        catch (Exception error) when (error is JsonException or FormatException or OverflowException or ArgumentException)
        { throw new FormatException("响应不是有效的 HSL RPC 注册表。", error); }
    }

    private async Task<WebResponse> SendAsync(WebRequestData draft, WebIdentity? auth, WebAttachment? file, bool registry, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        using var request = new HttpRequestMessage(registry ? new HttpMethod("HSL") : new HttpMethod(draft.Method), RequestUri(Target, draft));
        if (registry)
        {
            request.Headers.ConnectionClose = true;
            request.Headers.Accept.ParseAdd("application/json, text/javascript, */*; q=0.01");
        }
        request.Content = Content(draft, file);
        Apply(request, draft, auth);
        try
        {
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            var headers = string.Join(Environment.NewLine, response.Headers.Concat(response.Content.Headers)
                .Where(x => !WebPrivacy.Sensitive(x.Key)).Select(x => $"{x.Key}: {string.Join(", ", x.Value)}"));
            string display = Target.Latin1 ? Encoding.Latin1.GetString(bytes) : await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return new((int)response.StatusCode, response.ReasonPhrase ?? "", response.Content.Headers.ContentType?.ToString() ?? "",
                headers, bytes, display, timer.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException($"HTTP 请求超过 {Target.Timeout} 毫秒。"); }
    }

    public void Dispose() => client.Dispose();
}
