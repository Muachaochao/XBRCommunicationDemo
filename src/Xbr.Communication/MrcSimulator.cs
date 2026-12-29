using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Device;
using HslCommunication.Core.IMessage;
using HslCommunication.Core.Net;
using HslCommunication.Profinet.AllenBradley;
using HslCommunication.Profinet.OrientalMotor;
using static Xbr.Communication.MotorWire;

namespace Xbr.Communication;

/// The local peer only listens on IPv4 loopback. Build a Forward Open for the MRC
/// assembly sizes, without starting the hardware driver's wildcard UDP listener.
internal sealed class MrcBenchClient : OrientalMotorEipNet
{
    private readonly MotorImages images = new();
    private readonly MotorCapture capture = new();
    private UdpClient? socket;
    private Task? loop;
    private long last;
    private int localPort;
    public bool IsReady => Volatile.Read(ref last) != 0;
    public MotorSnapshot Snapshot => capture.Get();
    private byte[] OpenRequest()
    {
        byte[] data = new byte[74];
        Put16(data, 6, 2); Put16(data, 12, 0xB2); Put16(data, 14, 58);
        // Connection Manager, instance 1, timeout expressed in powers of two.
        byte[] route = [0x54, 2, 0x20, 6, 0x24, 1];
        route.CopyTo(data, 16);
        data[22] = (byte)Math.Ceiling(Math.Log2(ActualTimeout * 4));
        data[23] = 250;
        TOConnectionId = (uint)Random.Shared.Next(1, int.MaxValue);
        Put32(data, 28, TOConnectionId);
        Put16(data, 32, 1);
        Put32(data, 44, RPITime * 1000);
        Put16(data, 48, 0x4800 + 178);
        Put32(data, 50, RPITime * 1000);
        Put16(data, 54, 0x4800 + 174);
        data[56] = 1; data[57] = 8;
        byte[] connectionPath = [0x34, 4, 0xbb, 0, 0x2b, 0, 0xfb, 0x13, 1, 0, 0x20, 4, 0x2c, 101, 0x2c, 100];
        connectionPath.CopyTo(data, 58);
        return AllenBradleyHelper.PackRequestHeader(0x6F, SessionHandle, data);
    }
    protected override OperateResult InitializationOnConnect()
    {
        StopLoop();
        if (IpAddress != "127.0.0.1") return new("MRC 模拟只连接 127.0.0.1。");
        var register = ReadFromCoreServer(CommunicationPipe, AllenBradleyHelper.RegisterSessionHandle(), true, false);
        if (!register.IsSuccess) return register;
        if (register.Content.Length < 28 || U16(register.Content, 0) != 0x65 || U32(register.Content, 8) != 0) return new("MRC 会话注册失败。");
        SessionHandle = U32(register.Content, 4);
        var open = ReadFromCoreServer(CommunicationPipe, OpenRequest(), true, false);
        if (!open.IsSuccess) return open;
        byte[] reply = open.Content;
        if (reply.Length < 98 || U16(reply, 0) != 0x6F || U32(reply, 4) != SessionHandle || U32(reply, 8) != 0 ||
            reply[40] != 0xD4 || reply[42] != 0 || U32(reply, 48) != TOConnectionId) return new("MRC 模拟端未接受周期连接。");
        OTConnectionId = U32(reply, 44);
        localPort = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(96));
        if (localPort < 1024) return new("MRC 模拟端的 UDP 端口无效。");
        try
        {
            socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, localPort));
            loop = ReceiveAsync(socket, TOConnectionId, OTConnectionId, localPort);
            return OperateResult.CreateSuccessResult();
        }
        catch (SocketException ex) { StopLoop(); return new("MRC UDP 端口不可用 · " + ex.Message); }
    }
    protected override Task<OperateResult> InitializationOnConnectAsync() => Task.FromResult(InitializationOnConnect());
    private async Task ReceiveAsync(UdpClient udp, uint inputId, uint outputId, int port)
    {
        ushort sequence = 0;
        try
        {
            while (true)
            {
                var datagram = await udp.ReceiveAsync().ConfigureAwait(false);
                var data = datagram.Buffer;
                if (!datagram.RemoteEndPoint.Address.Equals(IPAddress.Loopback) || !Valid(data, inputId, false)) continue;
                uint incoming = U32(data, 10);
                var input = data[20..];
                var output = images.Exchange(input);
                Volatile.Write(ref last, Stopwatch.GetTimestamp());
                capture.Update(port, input, output, incoming);
                byte[] response = Encode(outputId, incoming, sequence, RunIdleHeader, output);
                sequence = sequence == ushort.MaxValue ? (ushort)1 : (ushort)(sequence + 1);
                LogRevcMessage(data);
                LogSendMessage(response);
                await udp.SendAsync(response, datagram.RemoteEndPoint).ConfigureAwait(false);
            }
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { if (ReferenceEquals(udp, socket)) capture.Fault(ex.Message); }
    }
    private bool Stale => Volatile.Read(ref last) == 0 || ReceiveTimeOut > 0 && Stopwatch.GetElapsedTime(Volatile.Read(ref last)).TotalMilliseconds > ReceiveTimeOut;
    public override OperateResult<byte[]> Read(string address, ushort length) => Stale ?
        new("尚未收到有效输入或周期数据超时。") : images.Read(address, length);
    public override OperateResult Write(string address, byte[] value) => Stale ?
        new("周期数据已中断，未修改输出。") : images.Write(address, value, false);
    public override Task<OperateResult<byte[]>> ReadAsync(string address, ushort length) => Task.FromResult(Read(address, length));
    public override Task<OperateResult> WriteAsync(string address, byte[] value) => Task.FromResult(Write(address, value));
    private void StopLoop()
    {
        Interlocked.Exchange(ref socket, null)?.Dispose();
        loop?.GetAwaiter().GetResult(); loop = null;
        Volatile.Write(ref last, 0);
    }
    protected override OperateResult ExtraOnDisconnect() { StopLoop(); return OperateResult.CreateSuccessResult(); }
    protected override Task<OperateResult> ExtraOnDisconnectAsync() => Task.FromResult(ExtraOnDisconnect());
    protected override void Dispose(bool disposing) { if (disposing) StopLoop(); base.Dispose(disposing); }
}

/// A controller instance owns two independent images. Every accepted session has
/// a separate cyclic channel and stops with its TCP peer. This is not a CIP router.
internal sealed class MrcBenchServer : DeviceServer
{
    private sealed class Registration
    {
        internal uint Handle { get; } = (uint)Random.Shared.Next(1, int.MaxValue);
        internal uint OutputId { get; } = (uint)Random.Shared.Next(1, int.MaxValue);
        internal CancellationTokenSource Stop { get; } = new();
        internal Task? Worker { get; set; }
    }
    private readonly object sync = new();
    private readonly MotorImages images = new();
    private readonly Dictionary<PipeSession, Registration> registered = new();
    private bool closing;
    public Action<bool, IPEndPoint, byte[]>? OnDatagram { get; set; }
    public MrcBenchServer()
    {
        WordLength = 2;
        ByteTransform = new RegularByteTransform();
        GetCommunicationServer().OnClientOffline += (_, session) => Release(session);
    }
    public override OperateResult<byte[]> Read(string address, ushort count) => images.Read(address, count);
    public override OperateResult Write(string address, byte[] data) => images.Write(address, data, true);
    public OperateResult<byte> ReadByte(string address)
    {
        var value = Read(address, 1);
        return value.IsSuccess ? OperateResult.CreateSuccessResult(value.Content[0]) : new(value.Message);
    }
    public OperateResult Write(string address, byte value) => Write(address, [value]);
    protected override byte[] SaveToBytes() => images.Save();
    protected override void LoadFromBytes(byte[] content) => images.Restore(content);
    protected override INetMessage GetNewNetMessage() => new AllenBradleyMessage();
    protected override OperateResult<byte[]> ReadFromCoreServer(PipeSession session, byte[] request)
    {
        if (request.Length < 24 || U16(request, 2) != request.Length - 24) return new("MRC 模拟报文长度错误。");
        lock (sync)
        {
            if (closing || !IPAddress.Loopback.Equals(LocalAddress)) return new("仅支持本机 MRC 模拟。");
            if (U16(request, 0) == 0x65 && request.Length == 28 && !registered.ContainsKey(session))
            {
                var registration = new Registration();
                registered.Add(session, registration);
                byte[] reply = request.ToArray();
                Put32(reply, 4, registration.Handle);
                return OperateResult.CreateSuccessResult(reply);
            }
            if (!registered.TryGetValue(session, out var active) || U32(request, 4) != active.Handle ||
               U16(request, 0) != 0x6F || request.Length != 98 || request[40] != 0x54 || active.Worker != null)
                return new("需要有效的 MRC RegisterSession 和 Forward Open。");
            uint inputId = U32(request, 52);
            uint period = U32(request, 74) / 1000;
            if (period is < 1 or > 60000 || U16(request, 72) != 0x48B2 || U16(request, 78) != 0x48AE)
                return new("MRC 周期或 I/O 长度不正确。");
            // Negotiate a local UDP receive port. The caller does not select a target.
            int port;
            using (var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
            var response = new byte[110];
            request.AsSpan(0, 24).CopyTo(response);
            Put16(response, 2, (ushort)(response.Length - 24));
            Put16(response, 30, 3);
            Put16(response, 36, 0xB2); Put16(response, 38, 50);
            response[40] = 0xD4;
            Put32(response, 44, active.OutputId); Put32(response, 48, inputId);
            request.AsSpan(56, 8).CopyTo(response.AsSpan(52));
            Put32(response, 60, period * 1000); Put32(response, 64, period * 1000);
            Put16(response, 90, 0x8001); Put16(response, 92, 16);
            response[95] = 2;
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(96), (ushort)port);
            IPAddress.Loopback.GetAddressBytes().CopyTo(response, 98);
            active.Worker = ExchangeAsync(active, inputId, port, (int)period);
            return OperateResult.CreateSuccessResult(response);
        }
    }
    private async Task ExchangeAsync(Registration registration, uint inputId, int port, int period)
    {
        var token = registration.Stop.Token;
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var target = new IPEndPoint(IPAddress.Loopback, port);
        using var rxCancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receiver = Listen();
        async Task Listen()
        {
            while (!rxCancel.IsCancellationRequested)
            {
                var packet = await udp.ReceiveAsync(rxCancel.Token).ConfigureAwait(false);
                if (!target.Equals(packet.RemoteEndPoint) || !Valid(packet.Buffer, registration.OutputId, true)) continue;
                OnDatagram?.Invoke(true, target, packet.Buffer);
                if (EnableWrite) images.ReceiveOutput(packet.Buffer.AsSpan(24));
            }
        }
        try
        {
            uint seq = 0;
            await Task.Delay(20, token).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(period));
            do
            {
                token.ThrowIfCancellationRequested();
                seq++;
                var frame = Encode(inputId, seq, (ushort)seq, null, images.Input());
                await udp.SendAsync(frame, target, token).ConfigureAwait(false);
                OnDatagram?.Invoke(false, target, frame);
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false) && !receiver.IsCompleted);
        }
        finally { rxCancel.Cancel(); await receiver.ConfigureAwait(false); }
    }
    private void Release(PipeSession session)
    {
        Registration? item;
        lock (sync) { if (!registered.Remove(session, out item)) return; }
        item.Stop.Cancel();
        try { item.Worker?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        finally { item.Stop.Dispose(); }
    }
    public override void ServerClose()
    {
        PipeSession[] sessions;
        lock (sync) { closing = true; sessions = registered.Keys.ToArray(); }
        foreach (var session in sessions) Release(session);
        base.ServerClose();
    }
}
