using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

internal sealed record HttpMessage(string Method, string Path, string Media, string CustomHeader, string BodyHex, string ResultHex);

internal sealed class LocalHttpRecorder : IDisposable
{
    private readonly HttpListener host = new();
    private readonly ConcurrentQueue<HttpMessage> trace = new();
    private readonly Task service;
    public HttpMessage[] Messages => trace.ToArray();
    public LocalHttpRecorder(int port)
    {
        host.Prefixes.Add($"http://127.0.0.1:{port}/");
        host.Start();
        service = Task.Run(Run);
    }

    private async Task Run()
    {
        while (host.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await host.GetContextAsync(); }
            catch (Exception ex) when (!host.IsListening && ex is ObjectDisposedException or HttpListenerException) { return; }
            var req = ctx.Request;
            using var response = ctx.Response;
            if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address)) throw new InvalidDataException("Fixture accepts only loopback");
            using var buffer = new MemoryStream();
            await req.InputStream.CopyToAsync(buffer);
            var body = buffer.ToArray();
            string path = req.RawUrl ?? "";
            if (req.Headers["X-Omit"] != null) throw new InvalidOperationException("Disabled header was sent");
            string answer = path switch
            {
                "/Apis" when req.HttpMethod == "HSL" => "[]",
                "/GetHslCommunication?id=41" => "42",
                "/GetTest" or "/PutHslCommunication" => (JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32() + 1).ToString(),
                "/ReadDatabaseAsync" => JsonDocument.Parse(body).RootElement.GetProperty("abc").GetString()!,
                "/GetA" when req.HttpMethod == "GET" => "{\"name\":\"工位 A\",\"status\":1}",
                "/GetA" => "GET/POST Wrong",
                "/Submit" => Encoding.UTF8.GetString(body),
                _ => path
            };
            var data = Encoding.UTF8.GetBytes(answer);
            trace.Enqueue(new(req.HttpMethod, path, req.HttpMethod == "HSL" ? "" : req.ContentType ?? "",
                req.Headers["X-Fixture"] ?? "", Convert.ToHexString(body), Convert.ToHexString(data)));
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = data.Length;
            await response.OutputStream.WriteAsync(data);
        }
    }
    public void Dispose()
    {
        host.Close();
        if (!service.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("HTTP fixture disposal");
    }
}
