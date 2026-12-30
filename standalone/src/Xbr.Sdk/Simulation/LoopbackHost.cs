using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Xbr.Simulation;

// Deliberately loopback-only. Each host owns all accepted sockets and drains them before disposal.
internal sealed class LoopbackHost : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TcpListener? tcp;
    private readonly UdpClient? udp;
    private readonly ConcurrentDictionary<long, Task> peers = new();
    private readonly Task loop;
    private readonly Lazy<Task> shutdown;
    private long nextId;

    public int Port { get; }
    public int ClientCount => peers.Count;

    public LoopbackHost(int port, Func<NetworkStream, CancellationToken, Task> session)
    {
        tcp = new TcpListener(IPAddress.Loopback, port);
        try { tcp.Start(64); }
        catch { tcp.Stop(); stop.Dispose(); throw; }
        Port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        shutdown = new(StopAsync);
        loop = AcceptAsync(session, stop.Token);
    }

    public LoopbackHost(int port, Func<byte[], byte[]?> process)
    {
        udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        Port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        shutdown = new(StopAsync);
        loop = DatagramAsync(process, stop.Token);
    }

    private async Task AcceptAsync(Func<NetworkStream, CancellationToken, Task> session, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var connection = await tcp!.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (peers.Count >= 64) { connection.Dispose(); continue; }
                long id = ++nextId;
                var worker = RunAsync(connection, session, ct);
                peers[id] = worker;
                _ = worker.ContinueWith(completed => { peers.TryRemove(id, out _); _ = completed.Exception; },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (Exception e) when (ct.IsCancellationRequested && e is SocketException or ObjectDisposedException or OperationCanceledException) { }
    }

    private static async Task RunAsync(TcpClient peer, Func<NetworkStream, CancellationToken, Task> session, CancellationToken ct)
    {
        using (peer)
        {
            try
            {
                peer.NoDelay = true;
                await session(peer.GetStream(), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private async Task DatagramAsync(Func<byte[], byte[]?> process, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var d = await udp!.ReceiveAsync(ct).ConfigureAwait(false);
                    if (!IPAddress.IsLoopback(d.RemoteEndPoint.Address)) continue;
                    if (process(d.Buffer) is { } reply) await udp.SendAsync(reply, d.RemoteEndPoint, ct).ConfigureAwait(false);
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { }
                catch (IOException) { /* A malformed datagram does not invalidate the listener. */ }
            }
        }
        catch (Exception e) when (ct.IsCancellationRequested && e is SocketException or ObjectDisposedException or OperationCanceledException) { }
    }

    internal static async Task<byte[]> ReadAsync(NetworkStream stream, int prefix, Func<byte[], int> length, int limit, CancellationToken ct)
    {
        var first = new byte[prefix];
        await stream.ReadExactlyAsync(first, ct).ConfigureAwait(false);
        int total = length(first);
        if (total < prefix || total > limit) throw new IOException("Invalid frame length.");
        var data = new byte[total];
        first.CopyTo(data, 0);
        await stream.ReadExactlyAsync(data.AsMemory(prefix), ct).ConfigureAwait(false);
        return data;
    }

    private async Task StopAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        tcp?.Stop();
        udp?.Dispose();
        try { await loop.ConfigureAwait(false); }
        finally
        {
            try { await Task.WhenAll(peers.Values).ConfigureAwait(false); }
            finally { stop.Dispose(); }
        }
    }

    public ValueTask DisposeAsync() => new(shutdown.Value);
}
