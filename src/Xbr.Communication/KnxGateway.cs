using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using static Xbr.Communication.KnxWire;

namespace Xbr.Communication;

/// <summary>Local-only KNXnet/IP practice peer for switching group values.</summary>
public sealed class KnxGateway
{
    private sealed class Session(byte channel)
    {
        internal readonly byte Channel = channel;
        internal byte Next;
        internal DateTime Last = DateTime.UtcNow;
        internal byte? LastWrite;
    }

    private readonly ConcurrentDictionary<ushort, bool> values = [];
    private readonly Dictionary<IPEndPoint, Session> tunnels = [];
    private readonly object sync = new();
    private readonly Queue<KnxFrame> frames = [];
    private UdpClient? socket;
    private CancellationTokenSource? cancellation;
    private Task? loop;
    private byte channel;
    public int Port { get; private set; }
    public int Clients { get { lock (sync) return tunnels.Count; } }
    public KnxFrame[] Frames { get { lock (sync) return frames.ToArray(); } }
    public long Received { get; private set; }
    public long Sent { get; private set; }
    public event Action? Changed;
    public bool Value(KnxGroup group) => values.GetValueOrDefault(group.Offset);
    public string? Error { get; private set; }

    public void Start(int port)
    {
        if (port is < 1 or > 65535) throw new ArgumentException("请输入有效的本机 UDP 端口。");
        lock (sync)
        {
            if (socket != null || loop != null) throw new InvalidOperationException("本机 KNX 网关已启动。");
            var next = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            socket = next;
            Port = port;
            frames.Clear();
            Received = Sent = 0;
            Error = null;
            values.Clear();
            tunnels.Clear();
            channel = 0;
            cancellation = new();
            loop = RunAsync(next, cancellation.Token);
        }
    }

    public async Task StopAsync()
    {
        Task? wait;
        lock (sync)
        {
            if (socket == null) return;
            // Let linked clients release their local bridges without waiting for the next 80 s check.
            foreach (var (peer, tunnel) in tunnels)
            {
                try
                {
                    Send(socket, peer, [6, 16, 2, 9, 0, 16, tunnel.Channel, 0, 8, 1, 127, 0, 0, 1,
                        (byte)(Port >> 8), (byte)Port]);
                }
                catch (SocketException) { }
            }
            cancellation!.Cancel();
            socket.Dispose();
            socket = null;
            wait = loop;
        }
        try { if (wait != null) await wait; }
        finally
        {
            lock (sync)
            {
                cancellation?.Dispose();
                cancellation = null;
                loop = null;
                Port = 0;
                tunnels.Clear();
            }
        }
    }

    public void Set(KnxGroup group, bool value)
    {
        lock (sync)
        {
            if (socket == null) throw new InvalidOperationException("请先启动本机网关。");
            values[group.Offset] = value;
            foreach (var (peer, session) in tunnels)
                Indicate(socket, peer, session, group.Offset, value, false);
        }
        Changed?.Invoke();
    }

    private void Record(bool sent, byte[] packet)
    {
        if (sent) Sent++; else Received++;
        frames.Enqueue(Describe(sent, packet));
        if (frames.Count > 300) frames.Dequeue();
    }

    private void Send(UdpClient sender, IPEndPoint peer, byte[] data)
    {
        sender.Send(data, peer);
        Record(true, data);
    }

    private void Indicate(UdpClient sender, IPEndPoint peer, Session session, ushort group, bool value, bool response)
    {
        byte control = (byte)((response ? 0x40 : 0x80) | (value ? 1 : 0));
        Send(sender, peer, [6, 16, 4, 32, 0, 21, 4, session.Channel, session.Next++, 0, 0x29, 0, 0xbc, 0xe0, 0x11, 1,
            (byte)(group >> 8), (byte)group, 1, 0, control]);
    }

    private async Task RunAsync(UdpClient sender, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var packet = await sender.ReceiveAsync(token).ConfigureAwait(false);
                if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address) || Kind(packet.Buffer) == 0) continue;
                lock (sync)
                {
                    if (socket != sender) return;
                    Record(false, packet.Buffer);
                    Process(sender, packet.RemoteEndPoint, packet.Buffer);
                }
                Changed?.Invoke();
            }
            catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { break; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
            catch (Exception ex) { Error = ex.Message; Changed?.Invoke(); return; }
        }
    }

    private void Process(UdpClient sender, IPEndPoint peer, byte[] data)
    {
        var kind = Kind(data);
        foreach (var old in tunnels.Where(pair => DateTime.UtcNow - pair.Value.Last > TimeSpan.FromMinutes(3))
                     .Select(pair => pair.Key).ToArray()) tunnels.Remove(old);
        if (kind == Connect && data.Length == 26 && data[22] == 4 && data[23] == 4)
        {
            if (tunnels.Count >= 32 && !tunnels.ContainsKey(peer))
            {
                Send(sender, peer, [6, 16, 2, 6, 0, 8, 0, 0x24]);
                return;
            }
            do { channel = channel == byte.MaxValue ? (byte)1 : (byte)(channel + 1); }
            while (tunnels.Values.Any(item => item.Channel == channel));
            tunnels[peer] = new(channel);
            Send(sender, peer, [6, 16, 2, 6, 0, 20, channel, 0, 8, 1, 127, 0, 0, 1, (byte)(Port >> 8), (byte)Port, 4, 4, 0x11, 1]);
            return;
        }
        if (!tunnels.TryGetValue(peer, out var session)) return;
        if (kind is Keep or Disconnect && data.Length == 16 && data[6] == session.Channel)
        {
            session.Last = DateTime.UtcNow;
            Send(sender, peer, [6, 16, 2, (byte)(kind + 1), 0, 8, session.Channel, 0]);
            if (kind == Disconnect) tunnels.Remove(peer);
            return;
        }
        if (kind != Tunnel || data.Length != 21 || data[6] != 4 || data[7] != session.Channel ||
            data[10] != 0x11 || data[11] != 0 || data[18] != 1 || data[19] != 0 ||
            data[20] is not (0 or 0x80 or 0x81)) return;
        session.Last = DateTime.UtcNow;
        byte seq = data[8];
        Send(sender, peer, [6, 16, 4, 33, 0, 10, 4, session.Channel, seq, 0]);
        ushort address = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(16));
        if (data[20] == 0)
        {
            session.LastWrite = null;
            Indicate(sender, peer, session, address, values.GetValueOrDefault(address), true);
        }
        else if (session.LastWrite != seq)
        {
            session.LastWrite = seq;
            bool value = (data[20] & 1) != 0;
            values[address] = value;
            foreach (var (destination, current) in tunnels)
                Indicate(sender, destination, current, address, value, false);
        }
    }
}
