using System.Net.Sockets;

namespace Xbr.Communication;

public enum FrameDirection { Sent, Received }

/// <summary>An immutable snapshot. Capture is opt-in. Hex contains the entire application frame.</summary>
public sealed record FrameTrace(DateTimeOffset Timestamp, FrameDirection Direction, string Hex);

/// <summary>The remote endpoint returned a well-formed negative response. The session remains usable.</summary>
public class DeviceReplyException(string protocol, int code, string message) : IOException(message)
{
    public string Protocol { get; } = protocol;
    public int Code { get; } = code;
}

/// <summary>The peer's reply cannot be associated with the current request.</summary>
public sealed class FrameException(string message) : IOException(message);

public abstract class DeviceSession : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TimeSpan connectTimeout;
    private readonly TimeSpan operationTimeout;
    private readonly Func<CancellationToken, ValueTask<Stream>>? streamFactory;
    private readonly string host;
    private readonly int port;
    private readonly bool datagram;
    private Stream? stream;
    private TcpClient? tcp;
    private UdpClient? udp;
    private volatile CancellationTokenSource? lifetime;
    private volatile bool ready;
    private volatile bool disposed;

    protected DeviceSession(string host, int port, bool datagram, TimeSpan connectTimeout, TimeSpan operationTimeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        this.host = host.Trim();
        this.port = port;
        this.datagram = datagram;
        this.connectTimeout = Validate(connectTimeout, nameof(connectTimeout));
        this.operationTimeout = Validate(operationTimeout, nameof(operationTimeout));
    }

    protected DeviceSession(Func<CancellationToken, ValueTask<Stream>> factory, TimeSpan connectTimeout, TimeSpan operationTimeout)
        : this("stream", 1, false, connectTimeout, operationTimeout)
        => streamFactory = factory ?? throw new ArgumentNullException(nameof(factory));

    private static TimeSpan Validate(TimeSpan value, string parameter) =>
        value.TotalMilliseconds is >= 1 and <= int.MaxValue ? value : throw new ArgumentOutOfRangeException(parameter);

    public abstract string Protocol { get; }
    public bool IsConnected => !disposed && ready && lifetime is { IsCancellationRequested: false };

    /// <summary>Delivered synchronously in wire order. Do not block or reenter the same client in a handler.</summary>
    public event Action<FrameTrace>? Frame;

    private void Trace(FrameDirection direction, ReadOnlySpan<byte> bytes)
    {
        if (Frame is not { } consumers) return;
        var record = new FrameTrace(DateTimeOffset.UtcNow, direction, Convert.ToHexString(bytes));
        foreach (Action<FrameTrace> handler in consumers.GetInvocationList())
        {
            try { handler(record); }
            catch (Exception) { /* Observers cannot alter the outcome of an industrial write. */ }
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsConnected) return;
            CloseCore();
            var session = lifetime = new CancellationTokenSource();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token, cancellationToken);
            timeout.CancelAfter(connectTimeout);
            var ct = timeout.Token;
            try
            {
                if (streamFactory != null)
                {
                    stream = await streamFactory(ct).ConfigureAwait(false);
                    if (stream is not { CanWrite: true, CanRead: true })
                        throw new IOException("A readable and writable stream is required.");
                }
                else if (datagram)
                {
                    var addresses = await System.Net.Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                    if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
                    udp = new UdpClient(addresses[0].AddressFamily);
                    udp.Connect(addresses[0], port);
                }
                else
                {
                    tcp = new TcpClient { NoDelay = true };
                    await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
                    stream = tcp.GetStream();
                }
                using var abort = AbortStreamOnCancellation(ct);
                await HandshakeAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                ready = true;
            }
            catch (Exception error)
            {
                var stopped = session.IsCancellationRequested;
                CloseCore();
                cancellationToken.ThrowIfCancellationRequested();
                if (stopped) throw new OperationCanceledException("Connection closed.", error);
                if (ct.IsCancellationRequested) throw new TimeoutException($"{Protocol} connection timed out.", error);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    protected virtual Task HandshakeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    protected virtual Task EndSessionAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Some serial stream implementations ignore cancellation in a pending read. Close only the
    // stream owned by this operation, never a subsequent connection established by the same client.
    private CancellationTokenRegistration AbortStreamOnCancellation(CancellationToken token) =>
        streamFactory == null || stream == null ? default : token.UnsafeRegister(static state =>
        {
            try { ((Stream)state!).Dispose(); }
            catch (Exception) { /* Preserve the original timeout or cancellation. */ }
        }, stream);

    /// <summary>Serializes complete operations. Failed transport transactions are never replayed.</summary>
    protected async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        var expected = lifetime;
        if (expected == null || !IsConnected) throw new InvalidOperationException("Connect the device first.");
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // A request queued on the old socket must never reach a replacement device.
            if (!ReferenceEquals(expected, lifetime) || !IsConnected)
                throw new InvalidOperationException("The original session is no longer active.");
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(expected.Token, token);
            timeout.CancelAfter(operationTimeout);
            var ct = timeout.Token;
            try
            {
                using var abort = AbortStreamOnCancellation(ct);
                return await operation(ct).ConfigureAwait(false);
            }
            catch (DeviceReplyException) { throw; }
            catch (Exception error)
            {
                var stopped = expected.IsCancellationRequested;
                CloseCore();
                token.ThrowIfCancellationRequested();
                if (stopped) throw new OperationCanceledException("Session closed.", error);
                if (ct.IsCancellationRequested) throw new TimeoutException($"{Protocol} request timed out. Reconnect before continuing.", error);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    protected async Task SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        if (udp != null) await udp.SendAsync(bytes, token).ConfigureAwait(false);
        else await stream!.WriteAsync(bytes, token).ConfigureAwait(false);
        Trace(FrameDirection.Sent, bytes.Span);
    }

    /// <summary>Reads one complete length-prefixed frame with a bounded allocation. The selector returns total bytes.</summary>
    protected async Task<byte[]> ReceiveAsync(int prefixLength, Func<byte[], int> length, int limit, CancellationToken token)
    {
        byte[] bytes;
        if (udp != null)
        {
            bytes = (await udp.ReceiveAsync(token).ConfigureAwait(false)).Buffer;
            if (bytes.Length < prefixLength || bytes.Length > limit || length(bytes) != bytes.Length)
                throw new FrameException("Invalid datagram size.");
        }
        else
        {
            var header = new byte[prefixLength];
            await stream!.ReadExactlyAsync(header, token).ConfigureAwait(false);
            var total = length(header);
            if (total < prefixLength || total > limit) throw new FrameException($"Invalid frame size {total}.");
            bytes = new byte[total];
            header.CopyTo(bytes, 0);
            await stream.ReadExactlyAsync(bytes.AsMemory(prefixLength), token).ConfigureAwait(false);
        }
        Trace(FrameDirection.Received, bytes);
        return bytes;
    }

    protected async Task<byte[]> ReceiveDatagramAsync(int limit, CancellationToken token)
    {
        var data = (await udp!.ReceiveAsync(token).ConfigureAwait(false)).Buffer;
        if (data.Length > limit) throw new FrameException("Oversized datagram.");
        Trace(FrameDirection.Received, data);
        return data;
    }

    protected async Task<byte[]> ReceiveLineAsync(int limit, CancellationToken token, byte terminator = 10)
    {
        var bytes = new byte[limit];
        for (var i = 0; i < bytes.Length; i++)
        {
            await stream!.ReadExactlyAsync(bytes.AsMemory(i, 1), token).ConfigureAwait(false);
            if (bytes[i] != terminator) continue;
            var frame = bytes[..(i + 1)];
            Trace(FrameDirection.Received, frame);
            return frame;
        }
        throw new FrameException("Unterminated frame.");
    }

    private void CloseCore()
    {
        ready = false;
        var old = lifetime;
        lifetime = null;
        try { stream?.Dispose(); }
        finally
        {
            stream = null;
            tcp?.Dispose();
            tcp = null;
            udp?.Dispose();
            udp = null;
            old?.Dispose();
        }
    }

    public async Task DisconnectAsync()
    {
        var current = lifetime;
        try { current?.Cancel(); }
        catch (ObjectDisposedException) { /* Receive already closed it. */ }
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (current != null && !ReferenceEquals(lifetime, current)) return;
            try
            {
                if (ready)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Min(1000, operationTimeout.TotalMilliseconds)));
                    using var abort = AbortStreamOnCancellation(timeout.Token);
                    await EndSessionAsync(timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // A best-effort protocol goodbye must not strand the transport.
            }
            finally { CloseCore(); }
        }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        Frame = null;
        GC.SuppressFinalize(this);
    }
}
