using HslCommunication.Core.Device;
using HslCommunication.Core.Net;
using HslCommunication.Core.Pipe;

namespace Xbr.Communication;

public sealed record ServerPeer(string Endpoint, string Since, string LastSeen);

public sealed record ServerFrame(long Sequence, string Time, string Direction, string Endpoint, int Length, string Hex)
{
    public string Preview => Hex.Length <= 80 ? Hex : Hex[..80] + "…";
    public bool IsReceive => Direction == "RX";
    public bool Truncated => Length > ServerTraffic.MaxBytes;
}

public sealed record TrafficCounters(long Received, long Sent, long ReceivedBytes, long SentBytes,
    long Revision, int Buffered, bool Recording)
{
    public string Summary => $"RX  {Received:N0} 帧  /  {ReceivedBytes:N0} B      TX  {Sent:N0} 帧  /  {SentBytes:N0} B";
}

/// <summary>
/// Per-listener event buffer. The HSL TX callback supplies bytes only, so this never guesses
/// a remote peer or pairs an RX frame with a TX frame based on timing.
/// </summary>
public sealed class ServerTraffic
{
    // One short in-memory handoff only. The optional monitor performs filtering and file IO later.
    private event Action<ServerFrame>? frameReady;
    internal void Subscribe(Action<ServerFrame> receive, bool enable)
    {
        lock (sync)
        {
            frameReady -= receive;
            if (!enable) return;
            foreach (var row in frames) receive(row);
            frameReady += receive;
        }
    }

    private void Publish(ServerFrame frame)
    {
        frames.Enqueue(frame);
        frameReady?.Invoke(frame);
    }

    public const int MaxFrames = 200;
    public const int MaxBytes = 4096;
    private readonly object sync = new();
    private readonly Queue<ServerFrame> frames = new(MaxFrames);
    private long received, sent, rxBytes, txBytes, revision, sequence;
    private bool recording, sensitive;
    private CommunicationServer? source;

    public bool Recording
    {
        get { lock (sync) return recording; }
        set { lock (sync) recording = value && !sensitive; }
    }

    internal void Attach(DeviceServer server, bool capture, Action<string>? legacySubscriber)
    {
        sensitive = server is SiemensApiBench;
        recording = capture && !sensitive;
        source = server.GetCommunicationServer();
        if (server is MpiBenchServer mpi)
            mpi.OnChallenge = bytes => Observe(false, "MPI", bytes);
        if (server is MrcBenchServer motor)
            motor.OnDatagram = (incoming, endpoint, bytes) => Observe(incoming, "UDP · " + endpoint, bytes);
        server.OnDataReceived += (_, peer, bytes) =>
        {
            bool collected = Observe(true, Endpoint(peer), bytes);
            if (collected && legacySubscriber != null)
                legacySubscriber("RX " + Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, MaxBytes))));
        };
        server.OnDataSend += (_, bytes) => Observe(false, "服务端", bytes);
    }

    internal void Detached() { lock (sync) { source = null; revision++; } }

    private bool Observe(bool incoming, string endpoint, byte[] bytes)
    {
        if (bytes == null) return false;
        lock (sync)
        {
            if (source == null) return false;
            if (incoming) { received++; rxBytes += bytes.Length; }
            else { sent++; txBytes += bytes.Length; }
            if (!recording) return false;
            int length = Math.Min(MaxBytes, bytes.Length);
            string payload = length == 0 ? "" : BitConverter.ToString(bytes, 0, length).Replace('-', ' ');
            if (frames.Count == MaxFrames) frames.Dequeue();
            Publish(new(++sequence, DateTime.Now.ToString("HH:mm:ss.fff"), incoming ? "RX" : "TX",
                string.IsNullOrWhiteSpace(endpoint) ? "客户端" : endpoint, bytes.Length, payload));
            revision++;
            return true;
        }
    }

    private static string Endpoint(PipeSession? session)
    {
        if (session?.Communication is not PipeTcpNet connection) return "";
        try
        {
            var endpoint = connection.GetConnectIPEndPoint();
            // HSL also registers a listener pseudo-session with port 0 for UDP.
            return endpoint is { Port: > 0 } ? endpoint.ToString() : "";
        }
        catch (Exception) { return ""; } // A disconnect can overlap a callback.
    }

    public TrafficCounters Counters
    {
        get { lock (sync) return new(received, sent, rxBytes, txBytes, revision, frames.Count, recording); }
    }
    public ServerFrame[] Frames()
    {
        lock (sync) return frames.Reverse().ToArray();
    }

    public ServerPeer[] Peers()
    {
        CommunicationServer? current;
        lock (sync) current = source;
        if (current == null) return [];
        try
        {
            return current.GetPipeSessions().Where(session => session.Communication is PipeTcpNet and not PipeUdpNet)
                .Select(session => new ServerPeer(Endpoint(session),
                session.OnlineTime.ToString("yyyy-MM-dd HH:mm:ss"), session.HeartTime.ToString("HH:mm:ss")))
                .Where(peer => peer.Endpoint.Length != 0).OrderBy(peer => peer.Endpoint).ToArray();
        }
        catch (ObjectDisposedException) { return []; }
    }

    public void ClearFrames()
    {
        lock (sync) { frames.Clear(); revision++; }
    }
}
