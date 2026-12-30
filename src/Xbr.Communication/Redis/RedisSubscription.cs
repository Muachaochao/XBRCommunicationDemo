using System.Net.Sockets;

namespace Xbr.Communication;

public sealed record RedisNotice(DateTimeOffset Time, string Topic, string Message)
{
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss.fff");
}

/// <summary>Explicit lifetime. A closed document must never reconnect in the background.</summary>
public sealed class RedisSubscription
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile Connection? connection;
    public bool IsConnected => connection is { Connected: true };
    public event Action<RedisNotice>? Message;
    public event Action<string>? ConnectionLost;

    public async Task OpenAsync(RedisOptions options, string password = "")
    {
        options.Validate();
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (connection != null) throw new InvalidOperationException("请先断开订阅连接。");
            var next = new Connection(this, options);
            try
            {
                await next.ConnectAsync(password).ConfigureAwait(false);
                connection = next;
                next.Listen();
            }
            catch { await next.StopAsync().ConfigureAwait(false); throw; }
        }
        finally { gate.Release(); }
    }

    public async Task ChangeAsync(string topic, bool subscribe)
    {
        if (string.IsNullOrWhiteSpace(topic)) throw new ArgumentException("请输入频道名称。");
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = connection;
            if (current?.Connected != true) throw new InvalidOperationException("请先连接订阅通道。");
            await current.ChangeAsync(topic, subscribe).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task CloseAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = connection;
            connection = null;
            if (current != null) await current.StopAsync().ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private sealed class Connection(RedisSubscription owner, RedisOptions options)
    {
        private readonly CancellationTokenSource stop = new();
        private readonly TcpClient client = new() { NoDelay = true };
        private NetworkStream stream = null!;
        private RedisWire.FrameReader reader = null!;
        private Task? inbox;
        private sealed record Pending(string Operation, string Topic, TaskCompletionSource Completion);
        private volatile Pending? pending;
        internal volatile bool Connected;

        internal async Task ConnectAsync(string password)
        {
            using var limit = new CancellationTokenSource(options.ConnectTimeout);
            try
            {
                await client.ConnectAsync(options.Host, options.Port, limit.Token).ConfigureAwait(false);
                stream = client.GetStream();
                reader = new(stream);
                if (password.Length > 0)
                {
                    await stream.WriteAsync(RedisWire.Pack(["AUTH", password]), limit.Token).ConfigureAwait(false);
                    var reply = await reader.ReadReply(limit.Token).ConfigureAwait(false);
                    if (reply.Kind != RedisKind.Status || reply.Text != "OK") throw new InvalidOperationException("Redis 订阅认证失败。");
                }
                Connected = true;
            }
            catch (OperationCanceledException) { throw new TimeoutException("Redis 订阅连接超时。"); }
        }

        internal void Listen() => inbox = ReceiveAsync();

        internal async Task ChangeAsync(string topic, bool subscribe)
        {
            string operation = subscribe ? "SUBSCRIBE" : "UNSUBSCRIBE";
            var bytes = RedisWire.Pack([operation, topic]);
            var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = new(operation, topic, wait);
            using var limit = new CancellationTokenSource(options.ReceiveTimeout);
            try
            {
                await stream.WriteAsync(bytes, limit.Token).ConfigureAwait(false);
                await wait.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                client.Dispose();
                throw new TimeoutException("未收到订阅确认，连接已关闭。");
            }
            finally { pending = null; }
        }

        private async Task ReceiveAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var reply = await reader.ReadReply(stop.Token).ConfigureAwait(false);
                    var request = pending;
                    if (reply.Kind == RedisKind.Error)
                    {
                        request?.Completion.TrySetException(new InvalidOperationException(reply.Text));
                        continue;
                    }
                    var items = reply.Items;
                    if (items.Length != 3) continue;
                    if (items[0].Text == "message")
                        owner.Message?.Invoke(new(DateTimeOffset.Now, items[1].Text, items[2].Text));
                    else if (request != null && items[0].Text.Equals(request.Operation, StringComparison.OrdinalIgnoreCase) &&
                             items[1].Text == request.Topic && items[2].Kind == RedisKind.Number)
                        request.Completion.TrySetResult();
                }
            }
            catch (Exception) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Connected = false;
                pending?.Completion.TrySetException(ex);
                owner.ConnectionLost?.Invoke("Redis 订阅已断开 · " + ex.Message);
            }
            finally { Connected = false; client.Dispose(); }
        }

        internal async Task StopAsync()
        {
            stop.Cancel();
            client.Dispose();
            if (inbox != null) await inbox.ConfigureAwait(false);
            stop.Dispose();
        }
    }
}
