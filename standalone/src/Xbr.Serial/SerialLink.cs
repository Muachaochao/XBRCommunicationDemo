using System.IO.Ports;

namespace Xbr.Serial;

/// <summary>Optional serial transport for XBR stream drivers. A successful call transfers ownership to the client.</summary>
public sealed record SerialLink(string PortName, int BaudRate = 9600, int DataBits = 8,
    Parity Parity = Parity.None, StopBits StopBits = StopBits.One, Handshake Handshake = Handshake.None)
{
    public async ValueTask<Stream> OpenAsync(CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(PortName);
        cancellationToken.ThrowIfCancellationRequested();
        var task = Task.Run<Stream>(() =>
        {
            var port = new SerialPort(PortName.Trim(), BaudRate, Parity, DataBits, StopBits);
            try
            {
                port.Handshake = Handshake;
                cancellationToken.ThrowIfCancellationRequested();
                port.Open();
                cancellationToken.ThrowIfCancellationRequested();
                return new OwnedPort(port);
            }
            catch { port.Dispose(); throw; }
        }, cancellationToken);
        try { return await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // The driver may still be finishing Open. Never leak a handle obtained after the timeout.
            _ = DisposeLateOpenAsync(task);
            throw;
        }
    }

    private static async Task DisposeLateOpenAsync(Task<Stream> task)
    {
        try { (await task.ConfigureAwait(false)).Dispose(); }
        catch (Exception) { /* The caller has already received cancellation. */ }
    }

    private sealed class OwnedPort(SerialPort port) : Stream
    {
        private readonly Stream io = port.BaseStream;
        private int disposed;
        public override bool CanRead => io.CanRead;
        public override bool CanWrite => io.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => io.Flush();
        public override int Read(byte[] buffer, int offset, int count) => io.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => io.Write(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            io.ReadAsync(buffer, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            io.WriteAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref disposed, 1) == 0) port.Dispose();
            base.Dispose(disposing);
        }
    }
}
