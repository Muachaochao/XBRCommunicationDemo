using System.Collections.Concurrent;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;

namespace Xbr.Communication;

public sealed record TerminalOptions(string Host, int Port, bool Server = false, bool Udp = false, bool LoopbackOnly = true,
    int BindPort = 0, int BufferSize = 2048, int Timeout = 5000, SerialSettings? Serial = null, string Flow = "None", bool UntilEmpty = true)
{
    public void Validate()
    {
        if (BufferSize is < 1 or > 65536) throw new ArgumentException("接收缓冲范围为 1 至 65,536 字节。");
        if (Timeout is < 1 or > 120000) throw new ArgumentException("超时范围为 1 到 120,000 ms。");
        if (Serial != null)
        {
            if (Server || Udp) throw new ArgumentException("串口与网络监听不能同时启用。");
            Serial.Validate();
            if (!Enum.GetNames<Handshake>().Contains(Flow)) throw new ArgumentException("请选择流控制方式。");
            return;
        }
        if (Port < (Server ? 0 : 1) || Port > 65535 || BindPort is < 0 or > 65535) throw new ArgumentException("端口超出范围。");
        if (!Server && string.IsNullOrWhiteSpace(Host)) throw new ArgumentException("请填写主机地址。");
    }
}

public sealed record TerminalChunk(long Id, string Time, string Direction, string Endpoint, byte[] Data, int Length)
{
    public bool Truncated => Length > Data.Length;
}

public sealed record TerminalSnapshot(TrafficCounters Counts, TerminalChunk[] Data, string[] Peers, string? Error, bool Running);

// This diagnostic tool displays reads, not application messages. TCP may combine or split writes.
public sealed class TerminalLink : IAsyncDisposable
{
    private const int HistoryLimit = 256;
    private const int CaptureLimit = 4096;
    private const int MaxPeers = 64;
    private readonly TerminalOptions options;
    private readonly CancellationTokenSource life = new();
    private readonly ConcurrentDictionary<string, Socket> connections = new();
    private readonly ConcurrentDictionary<string, IPEndPoint> udpPeers = new();
    private readonly SemaphoreSlim writeGate = new(1);
    private readonly object gate = new();
    private readonly Queue<TerminalChunk> chunks = new();
    private readonly List<Task> processes = [];
    private Socket? socket;
    private SerialPort? serial;
    private volatile byte[]? reply;
    private volatile bool running;
    private volatile string? error;
    private volatile bool stopped;
    private Task pump = Task.CompletedTask;
    private long sequence, rx, tx, rxBytes, txBytes, revision;
    private long lastReply;
    private TerminalLink(TerminalOptions settings) => options = settings;
    public int LocalPort => (socket?.LocalEndPoint as IPEndPoint)?.Port ?? 0;
    public string LocalAddress => serial?.PortName ?? socket?.LocalEndPoint?.ToString() ?? "";
    public bool Running => running;
    public long Received { get { lock (gate) return rx; } }
    public string? Error => error;
    public long Revision { get { lock (gate) return revision; } }
    public void SetReply(byte[]? value)
    {
        if (value?.Length is > 65507 or 0) throw new ArgumentException("请填写有效的自动返回内容。");
        reply = value?.ToArray();
    }

    public static async Task<TerminalLink> OpenAsync(TerminalOptions settings, CancellationToken token = default)
    {
        settings.Validate();
        var link = new TerminalLink(settings);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(settings.Timeout);
            await link.OpenCore(timeout.Token).ConfigureAwait(false);
            return link;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await link.DisposeAsync();
            throw new TimeoutException("连接超时。");
        }
        catch
        {
            await link.DisposeAsync();
            throw;
        }
    }

    private async Task OpenCore(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (options.Serial is { } cfg)
        {
            serial = new SerialPort(cfg.Name, cfg.BaudRate, Enum.Parse<Parity>(cfg.Parity), cfg.DataBits, Enum.Parse<StopBits>(cfg.StopBits))
            {
                ReadTimeout = 150,
                WriteTimeout = options.Timeout,
                DtrEnable = cfg.Dtr,
                RtsEnable = cfg.Rts,
                Handshake = Enum.Parse<Handshake>(options.Flow)
            };
            await Task.Run(serial.Open, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            running = true;
            pump = Task.Run(ReadSerial);
            return;
        }

        IPAddress target = options.Server
            ? options.LoopbackOnly ? IPAddress.Loopback : IPAddress.Any
            : (await Dns.GetHostAddressesAsync(options.Host, token).ConfigureAwait(false)).OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).First();
        var endpoint = new IPEndPoint(target, options.Port);
        socket = new Socket(target.AddressFamily, options.Udp ? SocketType.Dgram : SocketType.Stream,
            options.Udp ? ProtocolType.Udp : ProtocolType.Tcp)
        { ExclusiveAddressUse = true };
        if (!options.Udp) socket.NoDelay = true;
        if (options.Server)
        {
            socket.Bind(endpoint);
            if (!options.Udp) socket.Listen(MaxPeers);
        }
        else
        {
            var local = target.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
            socket.Bind(new IPEndPoint(local, options.BindPort));
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            if (options.Udp) udpPeers[endpoint.ToString()] = endpoint;
            else connections[endpoint.ToString()] = socket;
        }
        running = true;
        pump = options.Udp ? Task.Run(ReadUdp) : options.Server ? Task.Run(Accept)
            : Task.Run(() => ReadTcp(socket, endpoint.ToString()));
    }

    private void Track(Task task)
    {
        lock (gate)
        {
            processes.RemoveAll(t => t.IsCompleted);
            processes.Add(task);
            revision++;
        }
    }

    private async Task Accept()
    {
        try
        {
            while (!life.IsCancellationRequested)
            {
                var client = await socket!.AcceptAsync(life.Token).ConfigureAwait(false);
                string name = client.RemoteEndPoint!.ToString()!;
                if (connections.Count >= MaxPeers || !connections.TryAdd(name, client)) { client.Dispose(); continue; }
                client.NoDelay = true;
                Track(ReadTcp(client, name));
            }
        }
        catch (Exception ex) { Fault(ex); }
        finally { running = false; }
    }

    private async Task ReadTcp(Socket client, string name)
    {
        try
        {
            var buffer = new byte[options.BufferSize];
            while (!life.IsCancellationRequested)
            {
                int size = await client.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, life.Token).ConfigureAwait(false);
                if (size == 0) break;
                await OnData(name, buffer, size).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { Fault(ex); }
        finally
        {
            connections.TryRemove(name, out _);
            if (!options.Server) running = false;
            client.Dispose();
            lock (gate) revision++;
        }
    }

    private async Task ReadUdp()
    {
        var buffer = new byte[65536];
        try
        {
            var socketCore = socket!;
            while (!life.IsCancellationRequested)
            {
                string name;
                int size;
                if (options.Server)
                {
                    var incoming = await socketCore.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None,
                        new IPEndPoint(IPAddress.Any, 0), life.Token).ConfigureAwait(false);
                    name = incoming.RemoteEndPoint.ToString()!;
                    if (!udpPeers.ContainsKey(name))
                    {
                        if (udpPeers.Count >= MaxPeers) continue;
                        udpPeers[name] = (IPEndPoint)incoming.RemoteEndPoint;
                    }
                    size = incoming.ReceivedBytes;
                }
                else
                {
                    size = await socketCore.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, life.Token).ConfigureAwait(false);
                    name = socketCore.RemoteEndPoint!.ToString()!;
                }
                if (size > 0) await OnData(name, buffer, size).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { Fault(ex); }
        finally { running = false; }
    }

    private async Task ReadSerial()
    {
        var buffer = new byte[options.BufferSize];
        try
        {
            while (!life.IsCancellationRequested)
            {
                int size;
                try { size = serial!.Read(buffer, 0, buffer.Length); }
                catch (TimeoutException) { continue; }
                if (options.UntilEmpty)
                {
                    do
                    {
                        await Task.Delay(3, life.Token).ConfigureAwait(false);
                        if (size == buffer.Length || serial.BytesToRead == 0) break;
                        size += serial.Read(buffer, size, Math.Min(buffer.Length - size, serial.BytesToRead));
                    } while (size < buffer.Length);
                }
                if (size > 0) await OnData(serial.PortName, buffer, size).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { Fault(ex); }
        finally { running = false; }
    }

    private void Fault(Exception ex)
    {
        if (!life.IsCancellationRequested) error = ex.GetBaseException().Message;
    }

    private async Task OnData(string peer, byte[] buffer, int count)
    {
        Record("RX", peer, buffer, count);
        var response = reply;
        if (response == null) return;
        // Two test endpoints may both have automatic replies enabled. Avoid echo loops.
        long now = Environment.TickCount64;
        long previous = Interlocked.Read(ref lastReply);
        if (now - previous < 50 || Interlocked.CompareExchange(ref lastReply, now, previous) != previous) return;
        try { await SendAsync(response, peer, false, life.Token).ConfigureAwait(false); }
        catch (Exception ex) { Fault(ex); }
    }

    private void Record(string direction, string peer, byte[] data, int count)
    {
        lock (gate)
        {
            if (direction == "RX") { rx++; rxBytes += count; }
            else { tx++; txBytes += count; }
            chunks.Enqueue(new(++sequence, DateTime.Now.ToString("HH:mm:ss.fff"), direction, peer,
                data.AsSpan(0, Math.Min(count, options.Udp && direction == "RX" ? Math.Min(options.BufferSize, CaptureLimit) : CaptureLimit)).ToArray(), count));
            while (chunks.Count > HistoryLimit) chunks.Dequeue();
            revision++;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            chunks.Clear();
            rx = tx = rxBytes = txBytes = 0;
            revision++;
        }
    }

    private string[] GetPeers() => serial != null && running ? [serial.PortName]
        : (options.Udp ? udpPeers.Keys : connections.Keys).Order().ToArray();

    public TerminalSnapshot Snapshot()
    {
        lock (gate)
        {
            return new(new(rx, tx, rxBytes, txBytes, revision, chunks.Count, true), chunks.Reverse().ToArray(),
                GetPeers(), error, running);
        }
    }

    public async Task SendAsync(byte[] data, string? peer = null, bool all = false, CancellationToken token = default)
    {
        if (!running || stopped) throw new InvalidOperationException("请先打开串口、建立连接或启动服务。");
        if (data.Length is < 1 or > 65507) throw new ArgumentException("每次发送限 1 至 65,507 字节。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, life.Token);
        timeout.CancelAfter(options.Timeout);
        var cancellation = timeout.Token;
        await writeGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var peers = GetPeers();
            if (peers.Length == 0) throw new InvalidOperationException("暂无会话。UDP 服务端需要先收到对方的数据。");
            if (!all && peer == null && peers.Length != 1) throw new InvalidOperationException("请先选择一个接收会话。");
            string[] targets = all ? peers : [peer ?? peers[0]];
            foreach (var name in targets)
            {
                if (serial != null && name == serial.PortName)
                {
                    await Task.Run(() => serial.Write(data, 0, data.Length), cancellation).ConfigureAwait(false);
                }
                else if (options.Udp && udpPeers.TryGetValue(name, out var address))
                {
                    int written = options.Server
                        ? await socket!.SendToAsync(data.AsMemory(), SocketFlags.None, address, cancellation).ConfigureAwait(false)
                        : await socket!.SendAsync(data.AsMemory(), SocketFlags.None, cancellation).ConfigureAwait(false);
                    if (written != data.Length) throw new IOException("UDP 数据未完整发送。");
                }
                else if (!options.Udp && connections.TryGetValue(name, out var destination))
                {
                    int pos = 0;
                    while (pos < data.Length)
                    {
                        int count = await destination.SendAsync(data.AsMemory(pos), SocketFlags.None, cancellation).ConfigureAwait(false);
                        if (count == 0) throw new IOException("对端已关闭。");
                        pos += count;
                    }
                }
                else throw new InvalidOperationException("所选会话已离线。");
                Record("TX", name, data, data.Length);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !life.IsCancellationRequested)
        { throw new TimeoutException("发送超时。"); }
        finally { writeGate.Release(); }
    }

    public async Task HandshakeAsync(IEnumerable<byte[]> packets, int timeoutMs, CancellationToken token = default)
    {
        if (timeoutMs is < 1 or > 120000) throw new ArgumentException("握手超时范围为 1 至 120,000 ms。");
        foreach (var packet in packets)
        {
            long before = Received;
            await SendAsync(packet, token: token).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, life.Token);
            limit.CancelAfter(timeoutMs);
            try
            {
                while (Received == before && running) await Task.Delay(10, limit.Token).ConfigureAwait(false);
                if (Received == before) throw new IOException("握手应答前连接已关闭。");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && !life.IsCancellationRequested)
            { throw new TimeoutException("等待握手应答超时。"); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (stopped) return;
        stopped = true;
        running = false;
        reply = null;
        await life.CancelAsync().ConfigureAwait(false);
        socket?.Dispose();
        await pump.ConfigureAwait(false);
        foreach (var remote in connections.Values) remote.Dispose();
        Task[] pending;
        lock (gate) pending = processes.ToArray();
        await Task.WhenAll(pending).ConfigureAwait(false);
        await writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            serial?.Dispose();
            udpPeers.Clear();
            connections.Clear();
        }
        finally
        {
            writeGate.Release();
            life.Dispose();
        }
    }
}
