using System.Net;
using System.Net.Sockets;

namespace Xbr.Communication;

public static class LoopbackPort
{
    // HSL requires a concrete port. TCP and UDP have different port reservations on Windows.
    public static int Select(bool udp = false)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, udp ? SocketType.Dgram : SocketType.Stream,
            udp ? ProtocolType.Udp : ProtocolType.Tcp)
        { ExclusiveAddressUse = true };
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }
}
