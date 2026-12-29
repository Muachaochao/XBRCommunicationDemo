using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

internal static partial class Program
{
    // Send one frame at a time so pause and sequence counters can be compared
    // with the installed WinForms control, independent of render speed.
    private sealed class MotorSource : IDisposable
    {
        private readonly TcpListener acceptor = new(IPAddress.Loopback, 0);
        private readonly UdpClient udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(45));
        private TcpClient? socket;
        private IPEndPoint? remote;
        private uint connection;
        public byte[] Request { get; private set; } = [];
        public int Port => ((IPEndPoint)acceptor.LocalEndpoint).Port;
        public MotorSource() { acceptor.Start(); }
        public async Task<byte[]> Handshake(byte[] first)
        {
            var token = lifetime.Token;
            socket = await acceptor.AcceptTcpClientAsync(token).ConfigureAwait(false);
            var stream = socket.GetStream();
            byte[] register = new byte[28];
            await stream.ReadExactlyAsync(register, token).ConfigureAwait(false);
            if (register[0] != 0x65 || register[24] != 1) throw new InvalidDataException("RegisterSession");
            register[4] = 117;
            await stream.WriteAsync(register, token).ConfigureAwait(false);
            Request = new byte[98];
            await stream.ReadExactlyAsync(Request, token).ConfigureAwait(false);
            if (Request[0] != 0x6F || Request[4] != 117 || Request[40] != 0x54) throw new InvalidDataException("Forward Open");
            connection = BitConverter.ToUInt32(Request, 52);
            var reply = new byte[110];
            Request.AsSpan(0, 24).CopyTo(reply);
            reply[2] = 86; reply[30] = 3; reply[36] = 0xb2; reply[38] = 50; reply[40] = 0xd4;
            BitConverter.GetBytes(0x12345678u).CopyTo(reply, 44);
            BitConverter.GetBytes(connection).CopyTo(reply, 48);
            using (var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                remote = (IPEndPoint)reservation.Client.LocalEndPoint!;
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(96), (ushort)remote.Port);
            await stream.WriteAsync(reply, token).ConfigureAwait(false);
            await Task.Delay(180, token).ConfigureAwait(false);
            return await Push(first).ConfigureAwait(false);
        }
        public async Task<byte[]> Push(byte[] frame)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            limit.CancelAfter(3500);
            byte[] data = frame.ToArray();
            // Neither a truncated item nor a different connection ID may count as a cycle.
            BitConverter.GetBytes(connection ^ 0x80000000u).CopyTo(data, 6);
            await udp.SendAsync(data, remote, limit.Token).ConfigureAwait(false);
            BitConverter.GetBytes(connection).CopyTo(data, 6);
            await udp.SendAsync(data.AsMemory(0, 49), remote, limit.Token).ConfigureAwait(false);
            await udp.SendAsync(data, remote, limit.Token).ConfigureAwait(false);
            var result = await udp.ReceiveAsync(limit.Token).ConfigureAwait(false);
            if (!result.RemoteEndPoint.Equals(remote)) throw new InvalidDataException("Unexpected peer");
            return result.Buffer;
        }
        public void Dispose()
        {
            lifetime.Cancel(); acceptor.Stop(); socket?.Dispose(); udp.Dispose(); lifetime.Dispose();
        }
    }
}
