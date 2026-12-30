using System.Net.Sockets;
using Xbr.Communication;
using Xbr.Protocols.Modbus;
using static Xbr.Protocols.Modbus.ModbusFrames;

namespace Xbr.Simulation;

/// <summary>A local fixture using real sockets. RTU and ASCII use a transparent TCP tunnel.</summary>
public sealed class ModbusSimulator : ILocalSimulator
{
    private readonly LoopbackHost host;
    private long requests;
    public int Port => host.Port;
    public ModbusTransport Transport { get; }
    public byte UnitId { get; }
    public ModbusImage Image { get; }
    public long RequestCount => Interlocked.Read(ref requests);
    public int ClientCount => host.ClientCount;

    private ModbusSimulator(ModbusTransport transport, int port, byte unit, ModbusImage image)
    {
        if (!Enum.IsDefined(transport)) throw new ArgumentOutOfRangeException(nameof(transport));
        if (transport is ModbusTransport.Ascii or ModbusTransport.Rtu && unit is 0 or > 247)
            throw new ArgumentOutOfRangeException(nameof(unit));
        Transport = transport;
        UnitId = unit;
        Image = image;
        host = transport == ModbusTransport.Udp ? new(port, Process) : new(port, HandleAsync);
    }

    public static ModbusSimulator Start(ModbusTransport transport = ModbusTransport.Tcp, int port = 0, byte unitId = 1, ModbusImage? image = null) =>
        new(transport, port, unitId, image ?? new ModbusImage());

    public static Task<ModbusSimulator> StartTcpAsync(int port = 0, byte unitId = 1, ModbusImage? image = null) =>
        Task.FromResult(Start(ModbusTransport.Tcp, port, unitId, image));

    private byte[] Process(byte[] data)
    {
        var (transaction, unit, request) = Decode(Transport, data);
        Interlocked.Increment(ref requests);
        byte[] reply = unit == UnitId ? Image.Process(request) : [(byte)(request[0] | 0x80), 11];
        return Encode(Transport, transaction, unit, reply);
    }

    private async Task HandleAsync(NetworkStream stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var message = Transport switch
            {
                ModbusTransport.Rtu => await ReadRtuAsync(stream, ct).ConfigureAwait(false),
                ModbusTransport.Ascii => await ReadAsciiAsync(stream, ct).ConfigureAwait(false),
                _ => await LoopbackHost.ReadAsync(stream, 7, TcpLength, 260, ct).ConfigureAwait(false)
            };
            await stream.WriteAsync(Process(message), ct).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> ReadRtuAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[256];
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 2), ct).ConfigureAwait(false);
        int prefix = buffer[1] switch { 15 or 16 => 7, 23 => 11, _ => 2 };
        if (prefix > 2) await stream.ReadExactlyAsync(buffer.AsMemory(2, prefix - 2), ct).ConfigureAwait(false);
        int total = buffer[1] switch { 1 or 2 or 3 or 4 or 5 or 6 => 8, 22 => 10, 15 or 16 or 23 => prefix + buffer[prefix - 1] + 2,
            _ => throw new FrameException("Unknown RTU request length.") };
        if (total > 256) throw new FrameException("Excessive RTU length.");
        await stream.ReadExactlyAsync(buffer.AsMemory(prefix, total - prefix), ct).ConfigureAwait(false);
        return buffer[..total];
    }

    private static async Task<byte[]> ReadAsciiAsync(NetworkStream stream, CancellationToken ct)
    {
        var data = new byte[513];
        for (int i = 0; i < data.Length; i++)
        {
            await stream.ReadExactlyAsync(data.AsMemory(i, 1), ct).ConfigureAwait(false);
            if (data[i] == 10) return data[..(i + 1)];
        }
        throw new FrameException("Unterminated ASCII request.");
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();
}
