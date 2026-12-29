using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;

namespace Xbr.Communication;

// A request reader owns framing. Each accepted stream has its own receive buffer.
// This fixture binds exclusively to IPv4 loopback, even if a saved device points elsewhere.
public sealed class LocalDeviceHost : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly Task pump;
    private readonly ConcurrentDictionary<int, TcpClient> clients = new();
    private readonly List<Task> workers = [];
    private readonly Func<NetworkStream, CancellationToken, Task<byte[]>> read;
    private readonly Func<byte[], byte[]> respond;
    private readonly object gate = new();
    private volatile string? lastError;
    private int session;
    private long requests;
    private Task? shutdown;
    public int Port { get; }
    public int ClientCount => clients.Count;
    public long Requests => Interlocked.Read(ref requests);
    public string? Error => lastError;
    public byte[] LastRequest { get; private set; } = [];
    public byte[] LastResponse { get; private set; } = [];

    public LocalDeviceHost(int port, Func<NetworkStream, CancellationToken, Task<byte[]>> read, Func<byte[], byte[]> respond)
    {
        if (port is < 0 or > 65535) throw new ArgumentException("监听端口无效。");
        this.read = read;
        this.respond = respond;
        listener = new(IPAddress.Loopback, port);
        listener.Start(16);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        pump = Task.Run(Accept);
    }

    private async Task Accept()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                if (clients.Count >= 16) { client.Dispose(); continue; }
                var key = ++session;
                clients[key] = client;
                workers.RemoveAll(w => w.IsCompleted);
                workers.Add(Serve(key, client));
            }
        }
        catch (Exception ex) { if (!stop.IsCancellationRequested) lastError = ex.Message; }
    }

    private async Task Serve(int key, TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            using var stream = client.GetStream();
            while (!stop.IsCancellationRequested)
            {
                byte[] input = await read(stream, stop.Token).ConfigureAwait(false);
                if (input.Length == 0) break;
                byte[] output;
                lock (gate)
                {
                    output = respond(input);
                    LastRequest = input;
                    LastResponse = output;
                    Interlocked.Increment(ref requests);
                }
                if (output.Length != 0) await stream.WriteAsync(output.AsMemory(), stop.Token).ConfigureAwait(false);
            }
        }
        catch (EndOfStreamException) { }
        catch (Exception ex) { if (!stop.IsCancellationRequested) lastError = ex.GetBaseException().Message; }
        finally { clients.TryRemove(key, out _); client.Dispose(); }
    }

    public ValueTask DisposeAsync() { lock (gate) return new ValueTask(shutdown ??= Close()); }
    private async Task Close()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        listener.Stop();
        await pump.ConfigureAwait(false);
        foreach (var client in clients.Values) client.Dispose();
        await Task.WhenAll(workers).ConfigureAwait(false);
        stop.Dispose();
    }
}
