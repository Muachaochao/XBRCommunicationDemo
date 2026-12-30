using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using HslCommunication.ModBus;
using HslCommunication.Profinet.Knx;
using static Xbr.Communication.KnxWire;

namespace Xbr.Communication;

public sealed record KnxOptions(int ConnectTimeout = 3000, int ReceiveTimeout = 3000, int? BridgePort = 504,
    bool ForwardWrites = false);

/// <summary>HSL encodes and decodes KNX messages. Each document owns the UDP socket, deadlines and optional local bridge.</summary>
public sealed class KnxService
{
    public KnxGateway Gateway { get; } = new();
    private readonly SemaphoreSlim lifetime = new(1, 1);
    private volatile TunnelSession? active;
    private readonly Queue<KnxFrame> frames = [];
    public bool IsConnected => active?.Connected == true;
    public int ChannelId => active?.ChannelId ?? 0;
    public int LocalPort => active?.LocalPort ?? 0;
    public int? BridgePort => active?.BridgePort;
    public long Sent { get; private set; }
    public long Received { get; private set; }
    public KnxFrame[] Frames { get { lock (frames) return frames.ToArray(); } }
    public event Action? Changed;
    public event Action<KnxReading>? ValueReceived;
    public event Action<string>? Notice;
    public event Action<string>? ConnectionLost;

    private void Record(bool sent, byte[] data)
    {
        lock (frames)
        {
            if (sent) Sent++; else Received++;
            frames.Enqueue(Describe(sent, data));
            if (frames.Count > 300) frames.Dequeue();
        }
        Changed?.Invoke();
    }

    public async Task ConnectAsync(string host, int port, KnxOptions settings)
    {
        if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            ip.Equals(IPAddress.Any) || ip.GetAddressBytes()[0] >= 224)
            throw new ArgumentException("请输入设备的单播 IPv4 地址。");
        if (port is < 1 or > 65535 || settings.BridgePort is < 1 or > 65535)
            throw new ArgumentException("端口应为 1–65535。");
        if (settings.ConnectTimeout is < 1 or > 600000 || settings.ReceiveTimeout is < 1 or > 600000)
            throw new ArgumentException("超时应为 1 至 600000 ms。");
        await lifetime.WaitAsync().ConfigureAwait(false);
        try
        {
            if (active != null) throw new InvalidOperationException("请先断开 KNX。");
            lock (frames) { frames.Clear(); Sent = Received = 0; }
            var next = new TunnelSession(this, new IPEndPoint(ip, port), settings);
            try
            {
                await next.OpenAsync().ConfigureAwait(false);
                active = next;
            }
            catch { await next.CloseAsync().ConfigureAwait(false); throw; }
        }
        finally { lifetime.Release(); }
    }

    public async Task DisconnectAsync()
    {
        await lifetime.WaitAsync().ConfigureAwait(false);
        try
        {
            var prior = active;
            active = null;
            if (prior != null) await prior.CloseAsync().ConfigureAwait(false);
        }
        finally { lifetime.Release(); }
    }

    private TunnelSession Session => active is { Connected: true } connected ? connected :
        throw new InvalidOperationException("请先连接 KNX 网关。");
    public Task<byte> ReadAsync(string group) => Session.ExchangeAsync(KnxGroup.Parse(group), null);
    public Task WriteAsync(string group, string text) => Session.ExchangeAsync(KnxGroup.Parse(group), KnxGroup.Switch(text));
    public ushort ReadBridge(string group) => Session.ReadBridge(KnxGroup.Parse(group));

    private sealed class Bridge(Action<KnxGroup, bool> forward) : ModbusTcpServer
    {
        protected override byte[] ReadFromModbusCore(byte[] request)
        {
            var reply = base.ReadFromModbusCore(request);
            // A failed write must never trigger the second protocol. Forward
            // the first register only, using its raw zero-based address.
            if (request.Length >= 6 && reply is { Length: >= 6 } && reply[1] == request[1])
            {
                int start = request[1] switch
                {
                    6 when request.Length == 6 => 4,
                    16 when request.Length >= 9 && request[6] >= 2 => 7,
                    _ => -1
                };
                if (start >= 0 && BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(start)) is 0 or 1)
                    forward(new(BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(2))), request[start + 1] != 0);
            }
            return reply;
        }
    }

    private sealed class TunnelSession(KnxService owner, IPEndPoint peer, KnxOptions options)
    {
        private readonly KnxCode code = new();
        private readonly object sync = new();
        private readonly SemaphoreSlim exchange = new(1, 1);
        private readonly UdpClient udp = new(AddressFamily.InterNetwork);
        // The original window supplies the wildcard listen address and port 0
        // to HSL. The gateway replies to the actual UDP source endpoint.
        private readonly IPEndPoint endpoint = new(IPAddress.Any, 0);
        private readonly CancellationTokenSource stopped = new();
        private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<(KnxGroup Group, bool Value)> writes =
            Channel.CreateBounded<(KnxGroup, bool)>(new BoundedChannelOptions(128) { SingleReader = true });
        private Task? reader, pump, heartbeat;
        private Bridge? bridge;
        private volatile bool connected;
        private TaskCompletionSource<byte>? response;
        private KnxGroup target;
        private bool? desired;
        private byte sequence;
        private bool awaitingKeep;
        public bool Connected => connected;
        public int ChannelId => code.Channel;
        public int LocalPort { get; private set; }
        public int? BridgePort => bridge == null ? null : options.BridgePort;

        public async Task OpenAsync()
        {
            udp.Client.Bind(endpoint);
            udp.Connect(peer);
            LocalPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            code.Return_data_msg += Send;
            code.Set_knx_data += Send;
            code.GetData_msg += Value;
            reader = ReadFramesAsync(stopped.Token);
            Send(code.Handshake(endpoint));
            try { await opened.Task.WaitAsync(TimeSpan.FromMilliseconds(options.ConnectTimeout)).ConfigureAwait(false); }
            catch (TimeoutException) { throw new TimeoutException("KNX 连接超时，请检查网关和 UDP 端口。"); }
            lock (sync)
            {
                connected = true;
                awaitingKeep = true;
                code.knx_server_is_real(endpoint);
                if (options.BridgePort is int port)
                {
                    bridge = new Bridge(QueueWrite)
                    {
                        LocalAddress = IPAddress.Loopback, EnableWrite = options.ForwardWrites,
                        Station = 1
                    };
                    bridge.ServerStart(port);
                    pump = ForwardAsync(stopped.Token);
                }
            }
            heartbeat = HeartbeatAsync(stopped.Token);
        }

        private void QueueWrite(KnxGroup group, bool value)
        {
            if (!options.ForwardWrites || !connected) return;
            if (!writes.Writer.TryWrite((group, value))) owner.Notice?.Invoke("本机转发队列已满，写入未送达。");
        }

        private async Task ForwardAsync(CancellationToken token)
        {
            try
            {
                await foreach (var command in writes.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        await ExchangeAsync(command.Group, command.Value).ConfigureAwait(false);
                        owner.Notice?.Invoke($"Modbus → KNX  ·  {command.Group.Path}  =  {(command.Value ? 1 : 0)}");
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested) { owner.Notice?.Invoke("转发失败 · " + ex.Message); }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
        }

        private void Send(byte[] packet)
        {
            if (Kind(packet) == Tunnel) sequence = packet[8];
            udp.Send(packet, packet.Length);
            owner.Record(true, packet);
        }

        public async Task<byte> ExchangeAsync(KnxGroup group, bool? write)
        {
            var token = stopped.Token;
            await exchange.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var completion = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (sync)
                {
                    if (!connected) throw new InvalidOperationException("KNX 已断开。");
                    target = group;
                    desired = write;
                    response = completion;
                    if (write is bool bit) code.Knx_Write(group.Signed, 1, [(byte)(bit ? 1 : 0)]);
                    else
                    {
                        code.knx_server_is_real(endpoint);
                        code.Knx_Resd_step1(group.Signed);
                    }
                }
                try
                {
                    return await completion.Task.WaitAsync(TimeSpan.FromMilliseconds(options.ReceiveTimeout), token).ConfigureAwait(false);
                }
                catch (TimeoutException) { throw new TimeoutException($"KNX {group.Path} {(write.HasValue ? "写入确认" : "读取")}超时。"); }
            }
            finally
            {
                lock (sync) response = null;
                exchange.Release();
            }
        }

        private void Value(short raw, byte length, byte[] data)
        {
            if (length == 0 || data.Length == 0) return;
            var group = new KnxGroup(unchecked((ushort)raw));
            if (bridge != null)
            {
                var result = bridge.Write(group.Offset.ToString(), (ushort)data[0]);
                if (!result.IsSuccess) owner.Notice?.Invoke("寄存器同步失败 · " + result.Message);
            }
            if (target == group && desired == null) response?.TrySetResult(data[0]);
            owner.ValueReceived?.Invoke(new(DateTimeOffset.Now, group, length, data[0],
                Convert.ToHexString(data.AsSpan(0, Math.Min(length, data.Length)))));
        }

        public ushort ReadBridge(KnxGroup group)
        {
            lock (sync)
            {
                if (bridge == null) throw new InvalidOperationException("未启用本机 Modbus 映射。");
                var result = bridge.ReadUInt16(group.Offset.ToString());
                DeviceValues.Check(result);
                return result.Content;
            }
        }

        private void Process(byte[] packet)
        {
            switch (Kind(packet))
            {
                case KnxWire.Connected when !connected:
                    if (packet[7] != 0) opened.TrySetException(new IOException($"网关拒绝连接 · 0x{packet[7]:X2}"));
                    else if (packet.Length >= 20)
                    {
                        code.KNX_check(packet);
                        if (code.IsConnect) opened.TrySetResult();
                    }
                    break;
                case Kept when packet[6] == code.Channel:
                    if (packet[7] != 0) throw new IOException($"网关拒绝保活 · 0x{packet[7]:X2}");
                    awaitingKeep = false;
                    break;
                case KnxWire.Disconnect when packet[6] == code.Channel:
                    Send([6, 16, 2, 10, 0, 8, code.Channel, 0]);
                    throw new IOException("网关已关闭 KNX 通道。");
                case Ack when packet.Length == 10 && packet[7] == code.Channel && packet[8] == sequence:
                    if (packet[9] != 0) response?.TrySetException(new IOException($"隧道请求被拒绝 · 0x{packet[9]:X2}"));
                    else if (desired is bool bit) response?.TrySetResult((byte)(bit ? 1 : 0));
                    break;
                case Tunnel when packet.Length >= 21 && packet[6] == 4 && packet[7] == code.Channel &&
                                 packet[10] is 0x29 or 0x2e && packet[11] == 0 && packet[18] is >= 1 and <= 5 &&
                                 packet.Length == 20 + packet[18]:
                    code.KNX_check(packet);
                    break;
            }
        }

        private void Fail(Exception ex)
        {
            lock (sync)
            {
                if (stopped.IsCancellationRequested) return;
                opened.TrySetException(ex);
                response?.TrySetException(ex);
                if (!connected) return;
                connected = false;
                owner.ConnectionLost?.Invoke(ex.Message);
            }
        }

        private async Task ReadFramesAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var packet = await udp.ReceiveAsync(token).ConfigureAwait(false);
                    if (Kind(packet.Buffer) == 0) continue;
                    lock (sync)
                    {
                        if (token.IsCancellationRequested) break;
                        owner.Record(false, packet.Buffer);
                        Process(packet.Buffer);
                    }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Fail(ex); }
        }

        private async Task HeartbeatAsync(CancellationToken token)
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(80));
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    lock (sync)
                    {
                        if (!connected) return;
                        if (awaitingKeep) throw new TimeoutException("未收到 KNX 网关保活响应。");
                        awaitingKeep = true;
                        code.knx_server_is_real(endpoint);
                    }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Fail(ex); }
        }

        public async Task CloseAsync()
        {
            lock (sync)
            {
                if (connected)
                {
                    try { Send(code.Disconnect_knx(code.Channel, endpoint)); }
                    catch (SocketException) { }
                }
                connected = false;
                writes.Writer.TryComplete();
                stopped.Cancel();
                response?.TrySetCanceled();
                udp.Dispose();
            }
            try { await Task.WhenAll(new[] { reader, pump, heartbeat }.OfType<Task>()).ConfigureAwait(false); }
            finally
            {
                code.Return_data_msg -= Send;
                code.Set_knx_data -= Send;
                code.GetData_msg -= Value;
                if (bridge != null)
                {
                    try { bridge.ServerClose(); }
                    finally { bridge.Dispose(); bridge = null; }
                }
                stopped.Dispose();
            }
        }
    }
}
