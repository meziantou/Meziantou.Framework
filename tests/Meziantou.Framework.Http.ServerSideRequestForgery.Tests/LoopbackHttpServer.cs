using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Meziantou.Framework.Http.ServerSideRequestForgery.Tests;

internal sealed class LoopbackHttpServer : IDisposable
{
    private const string CloseResponse = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";
    private const string KeepAliveResponse = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok";

    private readonly bool _keepAlive;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private int _acceptedConnectionCount;

    public LoopbackHttpServer(bool keepAlive = false)
    {
        _keepAlive = keepAlive;
        _listener = new TcpListener(IPAddress.Loopback, port: 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(() => AcceptLoopAsync(_cancellationTokenSource.Token));
    }

    public int Port { get; }

    public int AcceptedConnectionCount => Volatile.Read(ref _acceptedConnectionCount);

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _acceptedConnectionCount);

                using var stream = client.GetStream();
                do
                {
                    if (!await ReadRequestHeadersAsync(stream, cancellationToken).ConfigureAwait(false))
                        break;

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(_keepAlive ? KeepAliveResponse : CloseResponse), cancellationToken).ConfigureAwait(false);
                }
                while (_keepAlive);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Reads the headers of a request, and returns <see langword="false"/> when the client closed the connection before sending them.</summary>
    private static async Task<bool> ReadRequestHeadersAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var count = 0;
        while (count < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(count), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return false;

            count += read;
            if (Encoding.ASCII.GetString(buffer, 0, count).Contains("\r\n\r\n", StringComparison.Ordinal))
                break;
        }

        return true;
    }

    public void Dispose()
    {
        _cancellationTokenSource.Cancel();
        _listener.Dispose();
        _cancellationTokenSource.Dispose();
    }
}
