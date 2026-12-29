using System.Net;
using System.Net.Sockets;

// Test-only capture of a single connection to our own local fixture on another ephemeral port.
internal sealed class LocalFixtureCapture : IDisposable
{
    private readonly TcpListener local = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource cancel = new(TimeSpan.FromSeconds(80));
    private readonly MemoryStream requests = new(), responses = new();
    public Task Completed { get; }
    public int Port => ((IPEndPoint)local.LocalEndpoint).Port;
    public byte[] Requests => requests.ToArray();
    public byte[] Responses => responses.ToArray();

    public LocalFixtureCapture(int fixture)
    {
        local.Start(1);
        Completed = Capture(fixture);
    }

    private async Task Capture(int fixture)
    {
        using var caller = await local.AcceptTcpClientAsync(cancel.Token).ConfigureAwait(false);
        local.Stop();
        using var device = new TcpClient();
        await device.ConnectAsync(IPAddress.Loopback, fixture, cancel.Token).ConfigureAwait(false);
        device.NoDelay = caller.NoDelay = true;
        async Task Copy(TcpClient source, TcpClient destination, MemoryStream sink)
        {
            byte[] buffer = new byte[8192];
            var reader = source.GetStream();
            var writer = destination.GetStream();
            try
            {
                while (true)
                {
                    int length = await reader.ReadAsync(buffer, cancel.Token).ConfigureAwait(false);
                    if (length == 0) break;
                    if (sink.Length + length > 1024 * 1024) throw new InvalidDataException("Abnormally large fixture transcript");
                    sink.Write(buffer, 0, length);
                    await writer.WriteAsync(buffer.AsMemory(0, length), cancel.Token).ConfigureAwait(false);
                }
            }
            catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
            finally
            {
                try { destination.Client.Shutdown(SocketShutdown.Send); } catch (SocketException) { }
            }
        }
        await Task.WhenAll(Copy(caller, device, requests), Copy(device, caller, responses)).ConfigureAwait(false);
    }

    public void Dispose()
    {
        cancel.Cancel();
        local.Stop();
        try { Completed.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        cancel.Dispose();
        requests.Dispose();
        responses.Dispose();
    }
}
