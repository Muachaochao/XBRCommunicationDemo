using System.Buffers.Binary;
using System.Net.Sockets;
using HslCommunication.Profinet.Geniitek;

namespace Xbr.Communication;

/// A single iterative reader for the 9-byte acceleration stream and long status frames.
/// HSL 13.0.4's callback chains synchronously on .NET 10 if a burst is already buffered.
internal sealed class VibrationLink(ushort address, ClientTraffic traffic) : IAsyncDisposable
{
    private readonly TcpClient client = new() { NoDelay = true };
    private readonly CancellationTokenSource stopping = new();
    private Task? receiver;
    public event Action<VibrationStatus>? Status;
    public event Action<float, float, float>? Point;
    public event Action<string>? Offline;

    public async Task ConnectAsync(string host, int port, int timeout)
    {
        using var connect = new CancellationTokenSource(timeout);
        try { await client.ConnectAsync(host, port, connect.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw new TimeoutException("振动传感器连接超时。"); }
        receiver = Task.Run(ReceiveAsync);
    }

    public async Task SendAsync(byte command, int seconds = 0)
    {
        if (receiver?.IsCompleted != false) throw new InvalidOperationException("传感器连接已关闭。");
        byte[] data = [];
        if (command == 16)
        {
            data = new byte[6];
            BinaryPrimitives.WriteUInt16LittleEndian(data, address);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), seconds);
        }
        var wire = VibrationSensorClient.BulidLongMessage(address, command, data);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        timeout.CancelAfter(5000);
        await client.GetStream().WriteAsync(wire, timeout.Token).ConfigureAwait(false);
        traffic.RecordFrame(true, wire);
    }

    private async Task ReceiveAsync()
    {
        using var read = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        try
        {
            var stream = client.GetStream();
            byte[] header = new byte[12];
            while (!stopping.IsCancellationRequested)
            {
                read.CancelAfter(60000);
                await stream.ReadExactlyAsync(header.AsMemory(0, 9), read.Token).ConfigureAwait(false);
                // HSL recovers the next AA boundary when connecting mid-stream.
                // Bound the search and keep any bytes already read for the next frame.
                int skipped = 0;
                while (header[0] != 0xAA)
                {
                    var pos = Array.IndexOf(header, (byte)0xAA, 1, 8);
                    int skip = pos < 0 ? 9 : pos;
                    if ((skipped += skip) > 256) throw new InvalidDataException("振动数据起始字节错误。");
                    Array.Copy(header, skip, header, 0, 9 - skip);
                    await stream.ReadExactlyAsync(header.AsMemory(9 - skip, skip), read.Token).ConfigureAwait(false);
                }
                if (header[1] != 0x55 || header[2] != 0x7F || header[7] != 0)
                {
                    traffic.RecordFrame(false, header.AsSpan(0, 9));
                    Point?.Invoke(BinaryPrimitives.ReadInt16BigEndian(header.AsSpan(1)) / 100f,
                        BinaryPrimitives.ReadInt16BigEndian(header.AsSpan(3)) / 100f,
                        BinaryPrimitives.ReadInt16BigEndian(header.AsSpan(5)) / 100f);
                    continue;
                }
                await stream.ReadExactlyAsync(header.AsMemory(9, 3), read.Token).ConfigureAwait(false);
                int size = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(10));
                if (size > 4096) throw new InvalidDataException("状态数据长度超过限制。");
                byte[] frame = new byte[16 + size];
                header.CopyTo(frame, 0);
                await stream.ReadExactlyAsync(frame.AsMemory(12), read.Token).ConfigureAwait(false);
                traffic.RecordFrame(false, frame);
                if (!VibrationSensorClient.CheckXor(frame) || frame[^3] != 127 || frame[^2] != 170 || frame[^1] != 237)
                    throw new InvalidDataException("传感器状态帧校验未通过。");
                if (header[5] != 1) continue;
                if (size < 26) throw new InvalidDataException("传感器状态数据不足。");
                if (BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(3)) != address)
                    throw new InvalidDataException("传感器地址与设置不一致。");
                short Read(int index) => BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(12 + index * 2));
                Status?.Invoke(new(Read(0) / 100f, Read(1) / 100f, Read(2) / 100f, Read(3) / 100f, Read(4) / 100f, Read(5) / 100f,
                    Read(6), Read(7), Read(8), Read(9) * .02f - 273.15f, Read(10) / 100f, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(34))));
            }
        }
        catch (Exception ex)
        {
            if (stopping.IsCancellationRequested) return;
            client.Close();
            Offline?.Invoke(ex switch
            {
                OperationCanceledException => "超过 60 秒未收到振动数据。",
                EndOfStreamException => "对端已关闭振动数据流。",
                _ => ex.Message
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        client.Dispose();
        if (receiver != null) await receiver.ConfigureAwait(false);
        stopping.Dispose();
    }
}
