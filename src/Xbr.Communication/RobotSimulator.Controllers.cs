using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Xbr.Communication;

public sealed partial class RobotSimulator
{
    private UdpClient? datagrams;
    private readonly ConcurrentDictionary<(ushort Kind, ushort Number), byte[]> yrcVariables = new();

    private async Task ControllerRequestAsync(NetworkStream stream, RobotProtocol protocol, CancellationToken token)
    {
        // Both controller clients use ASCII command lines. Limit input before decoding.
        var data = new byte[512];
        var length = 0;
        while (length < data.Length)
        {
            await stream.ReadExactlyAsync(data.AsMemory(length, 1), token);
            if (data[length++] == 10) break;
        }
        if (length == data.Length) throw new InvalidDataException("控制器请求过长。");
        var line = Encoding.ASCII.GetString(data, 0, length).Trim();
        if (protocol == RobotProtocol.YamahaRcx)
        {
            var response = line switch
            {
                "@?MOTOR" => "1",
                "@?MODE" => "2",
                "@?EMG" => "0",
                "@?WHERE" => "0.0 -30.0 60.5 0.0 45.0 90.0",
                _ when line.StartsWith("@?DI") => "5",
                _ when line.StartsWith("@?DO") => "2",
                _ => throw new InvalidDataException("未定义的 RCX 状态查询。")
            };
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response + "\r\nOK\r\n"), token);
            Message?.Invoke($"RCX · {line}");
            return;
        }

        if (line.StartsWith("CONNECT Robot_access", StringComparison.Ordinal))
        {
            await stream.WriteAsync("OK: DX Information Server(Ver.2.0). Keep-Alive:-1.\r\n"u8.ToArray(), token);
            return;
        }
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || parts[0] != "HOSTCTRL_REQUEST" || !int.TryParse(parts[2], out var size) || size is < 0 or > 512)
            throw new InvalidDataException("YRC 请求头无效。");
        var command = parts[1];
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"OK: {command}\r\n"), token);
        if (size > 0) await stream.ReadExactlyAsync(data.AsMemory(0, size), token);
        var argument = Encoding.ASCII.GetString(data, 0, size).Trim();
        var body = command switch
        {
            "RALARM" => "0000,0,0,No alarm",
            "RPOSJ" => "120,-3010,4520,0,450,900",
            "RPOSC" => "515.0,2.5,712.0,90.0,0.0,180.0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0",
            "RSTATS" => "16,64",
            "RJSEQ" => "XBR_SAMPLE,12,8,0",
            "SAVEV" => argument.Split(',')[0] switch
            {
                "0" => "8",
                "1" => "-321",
                "2" => "123456",
                "3" => "12.5",
                "7" => "XBR",
                _ => "0"
            },
            _ => throw new InvalidDataException("未定义的 YRC 状态查询。")
        };
        // The HSL client consumes the acknowledgement and the value in two reads.
        if (size == 0) await Task.Delay(30, token);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(body + "\r"), token);
        Message?.Invoke($"YRC1000 · {command} {argument}");
    }

    private void StartYrcUdp(int port)
    {
        datagrams = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        Port = ((IPEndPoint)datagrams.Client.LocalEndPoint!).Port;
        lifetime = new();
        accept = ReceiveYrcAsync(datagrams, lifetime.Token);
        Message?.Invoke($"安川 UDP 模拟服务 · 127.0.0.1:{Port}");
    }

    private async Task ReceiveYrcAsync(UdpClient socket, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var packet = await socket.ReceiveAsync(token);
                var request = packet.Buffer;
                if (request.Length < 32 || !request.AsSpan(0, 4).SequenceEqual("YERC"u8) ||
                    request[10] != 0 || request.Length != 32 + BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(6))) continue;
                var command = BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(24));
                var index = BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(26));
                var data = YrcData(command, index, request);
                var response = new byte[32 + (data?.Length ?? 0)];
                Array.Copy(request, response, 24);
                BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(6), (ushort)(response.Length - 32));
                response[10] = 1;
                response[24] = (byte)(request[29] | 0x80);
                response[26] = 2;
                if (data == null) response[25] = 8;
                else data.CopyTo(response, 32);
                await socket.SendAsync(response, packet.RemoteEndPoint, token);
                Message?.Invoke($"YRC UDP · 0x{command:X2} · {index} · {(request[29] == 0x10 ? "写" : "读")}");
            }
            catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) { Message?.Invoke("UDP · " + ex.Message); }
        }
    }

    // Minimal YERC status and variable bank for local testing. No motion commands.
    private byte[]? YrcData(ushort command, ushort index, byte[] request)
    {
        if (command is >= 0x7A and <= 0x7E)
        {
            int length = command switch { 0x7A => 1, 0x7B => 2, 0x7E => 16, _ => 4 };
            if (request[29] == 0x10)
            {
                if (request.Length != length + 32 || (yrcVariables.Count >= 2048 && !yrcVariables.ContainsKey((command, index)))) return null;
                yrcVariables[(command, index)] = request[32..];
                return [];
            }
            if (request[29] != 0x0E) return null;
            if (yrcVariables.TryGetValue((command, index), out var value)) return value;
            var initial = new byte[length];
            if (command == 0x7E) "XBR"u8.CopyTo(initial);
            else if (command == 0x7D) BinaryPrimitives.WriteSingleLittleEndian(initial, 12.5f);
            else initial[0] = 42;
            return initial;
        }
        if (request[29] != 1) return null;
        var data = new byte[48];
        switch (command)
        {
            case 0x72: return [16, 0, 0, 0, 64, 0, 0, 0];
            case 0x73: "XBR_SAMPLE"u8.CopyTo(data); data[32] = 12; data[36] = 8; break;
            case 0x75:
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), 515000);
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(28), 712000);
                break;
            case 0x77: data[0] = 12; data[4] = 5; data[8] = 7; break;
            case 0x7F: data[0] = 17; data[4] = 5; break;
            case 0x89: "YRC1000"u8.CopyTo(data); "XBR"u8.CopyTo(data.AsSpan(24)); break;
            default: return null;
        }
        return data;
    }
}
