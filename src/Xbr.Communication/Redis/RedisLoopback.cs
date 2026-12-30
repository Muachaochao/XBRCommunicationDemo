using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using static Xbr.Communication.RedisReply;

namespace Xbr.Communication;

public sealed record RedisTraffic(DateTimeOffset Time, int Peer, int Db, string Command, string Key, string Request, string Response)
{
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Session => $"#{Peer} · DB{Db}";
    internal static string Hex(ReadOnlySpan<byte> bytes) => bytes.Length <= 1024 ?
        Convert.ToHexString(bytes) : Convert.ToHexString(bytes[..1024]) + $"… ({bytes.Length} B)";
}

/// <summary>Local-only, in-memory RESP2 peer for the four Redis documents.</summary>
public sealed class RedisLoopback
{
    public const int DatabaseCount = 16;
    private sealed class Session(int id, TcpClient socket)
    {
        internal readonly int Id = id;
        internal int Database;
        internal readonly TcpClient Socket = socket;
        internal readonly HashSet<string> Topics = new(StringComparer.Ordinal);
        internal readonly Channel<byte[]> Output = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32)
        {
            SingleReader = true, SingleWriter = false
        });
        internal Task Work = Task.CompletedTask;
        internal bool Send(byte[] payload)
        {
            if (Output.Writer.TryWrite(payload)) return true;
            Socket.Dispose();
            return false;
        }
    }

    private readonly object sync = new();
    private readonly HashSet<Session> sessions = [];
    private readonly Queue<RedisTraffic> history = [];
    private RedisDatabase[] stores = [];
    private CancellationTokenSource? stopped;
    private Task? accept;
    private TcpListener? listener;
    private int nextId;
    public int Port { get; private set; }
    public int Connections { get { lock (sync) return sessions.Count; } }
    public int Subscriptions { get { lock (sync) return sessions.Sum(x => x.Topics.Count); } }
    public long Commands { get; private set; }
    public long Replies { get; private set; }
    public RedisTraffic[] Frames { get { lock (sync) return history.ToArray(); } }
    public event Action? Changed;
    public string? ErrorMessage { get; private set; }

    public void Start(int port)
    {
        if (port is < 1 or > 65535) throw new ArgumentException("请输入有效 Redis 本机端口。");
        lock (sync)
        {
            if (stopped != null) throw new InvalidOperationException("本机 Redis 已启动。");
            var server = new TcpListener(IPAddress.Loopback, port);
            try { server.Start(32); }
            catch { server.Dispose(); throw; }
            listener = server;
            stores = Enumerable.Range(0, DatabaseCount).Select(_ => new RedisDatabase()).ToArray();
            history.Clear();
            nextId = 0;
            Commands = Replies = 0;
            ErrorMessage = null;
            Port = port;
            stopped = new();
            accept = AcceptAsync(server, stopped.Token);
        }
        Changed?.Invoke();
    }

    public void ClearTraffic()
    {
        lock (sync) history.Clear();
        Changed?.Invoke();
    }

    public async Task StopAsync()
    {
        Task[] pending;
        lock (sync)
        {
            if (listener == null) return;
            stopped!.Cancel();
            listener.Stop();
            listener = null;
            pending = sessions.Select(x => x.Work).Append(accept!).ToArray();
            foreach (var session in sessions) session.Socket.Dispose();
        }
        try { await Task.WhenAll(pending).ConfigureAwait(false); }
        finally
        {
            lock (sync)
            {
                stopped?.Dispose(); stopped = null;
                accept = null; sessions.Clear(); stores = [];
                Port = 0;
            }
            Changed?.Invoke();
        }
    }

    private async Task AcceptAsync(TcpListener server, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var socket = await server.AcceptTcpClientAsync(token).ConfigureAwait(false);
                lock (sync)
                {
                    if (token.IsCancellationRequested || sessions.Count >= 32) { socket.Dispose(); continue; }
                    socket.NoDelay = true;
                    var session = new Session(++nextId, socket);
                    sessions.Add(session);
                    session.Work = Task.Run(() => RunAsync(session, token));
                }
                Changed?.Invoke();
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ErrorMessage = ex.Message; Changed?.Invoke(); }
    }

    private async Task RunAsync(Session user, CancellationToken token)
    {
        try
        {
            using var life = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var stream = user.Socket.GetStream();
            var send = SendAsync(stream, user.Output.Reader, life);
            var input = new RedisWire.FrameReader(stream);
            try
            {
                while (!life.IsCancellationRequested)
                {
                    var args = await input.Read(life.Token).ConfigureAwait(false);
                    bool done;
                    lock (sync)
                    {
                        if (token.IsCancellationRequested) break;
                        done = Process(user, args, input.LastRequest);
                    }
                    Changed?.Invoke();
                    if (done) break;
                }
            }
            finally
            {
                user.Output.Writer.TryComplete();
                await send.ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or
                                    ObjectDisposedException or InvalidDataException or System.Text.DecoderFallbackException) { }
        catch (Exception ex) { ErrorMessage = ex.Message; }
        finally
        {
            user.Socket.Dispose();
            lock (sync) sessions.Remove(user);
            Changed?.Invoke();
        }
    }

    private static async Task SendAsync(NetworkStream stream, ChannelReader<byte[]> queue, CancellationTokenSource life)
    {
        try
        {
            await foreach (var reply in queue.ReadAllAsync(life.Token).ConfigureAwait(false))
                await stream.WriteAsync(reply, life.Token).ConfigureAwait(false);
        }
        finally { life.Cancel(); }
    }

    private bool Process(Session user, string[] args, ReadOnlySpan<byte> raw)
    {
        string command = args[0] = args[0].Length > 32 ? "?" : args[0].ToUpperInvariant();
        int db = user.Database;
        Commands++;
        List<byte[]> replies = [];
        void Answer(RedisReply value)
        {
            byte[] frame = value.Encode();
            replies.Add(frame);
            if (user.Send(frame)) Replies++;
        }
        try
        {
            if (user.Topics.Count > 0 && command is not ("UNSUBSCRIBE" or "SUBSCRIBE" or "PING" or "QUIT"))
                Answer(Error("ERR subscriber connection"));
            else switch (command)
            {
                case "PING":
                    Answer(args.Length == 1 ? Status("PONG") : args.Length == 2 ? Bulk(args[1]) : Error("ERR invalid arguments"));
                    break;
                case "ECHO" when args.Length == 2: Answer(Bulk(args[1])); break;
                case "AUTH":
                    Answer(Error("ERR local simulation does not use authentication"));
                    break;
                case "QUIT": Answer(Ok); break;
                case "SELECT":
                    if (args.Length != 2 || !int.TryParse(args[1], out int index) || index < 0 || index >= DatabaseCount)
                        Answer(Error("ERR DB index is out of range"));
                    else { user.Database = index; Answer(Ok); }
                    break;
                case "SUBSCRIBE":
                    if (args.Length < 2 || user.Topics.Count + args.Length - 1 > 128) Answer(Error("ERR invalid subscription count"));
                    else foreach (var topic in args.Skip(1))
                    {
                        user.Topics.Add(topic);
                        Answer(Sequence(Bulk("subscribe"), Bulk(topic), Number(user.Topics.Count)));
                    }
                    break;
                case "UNSUBSCRIBE":
                    var topics = args.Length == 1 ? user.Topics.ToArray() : args[1..];
                    if (topics.Length == 0) Answer(Sequence(Bulk("unsubscribe"), Nil, Number(0)));
                    foreach (var topic in topics)
                    {
                        user.Topics.Remove(topic);
                        Answer(Sequence(Bulk("unsubscribe"), Bulk(topic), Number(user.Topics.Count)));
                    }
                    break;
                case "PUBLISH" when args.Length == 3:
                    var message = Sequence(Bulk("message"), Bulk(args[1]), Bulk(args[2])).Encode();
                    int count = 0;
                    foreach (var subscriber in sessions)
                        if (subscriber.Topics.Contains(args[1]) && subscriber.Send(message)) { count++; Replies++; }
                    Answer(Number(count));
                    break;
                default: Answer(stores[db].Execute(args)); break;
            }
        }
        catch (InvalidOperationException ex) { Answer(Error(ex.Message)); }
        catch (OverflowException) { Answer(Error("ERR value is out of range")); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { Answer(Error("ERR MATCH timeout")); }
        bool hide = command is "AUTH" or "HELLO" or "ACL" or "CONFIG";
        string key = hide || args.Length < 2 ? "" : args[1];
        history.Enqueue(new(DateTimeOffset.Now, user.Id, db, command, key.Length > 100 ? key[..100] + "…" : key,
            hide ? "" : RedisTraffic.Hex(raw), hide ? "" : RedisTraffic.Hex(replies[0])));
        if (history.Count > 256) history.Dequeue();
        return command == "QUIT";
    }
}
