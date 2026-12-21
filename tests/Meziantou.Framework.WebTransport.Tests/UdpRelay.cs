using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.WebTransport.Tests;

// Relays the packets of one QUIC client to the listener, except between Stop and Resume: the peers then stay without an answer, as when the
// client does not acknowledge the data it receives
internal sealed class UdpRelay : IAsyncDisposable
{
    private readonly UdpClient _clientSide = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly UdpClient _serverSide = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly IPEndPoint _server;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _task;
    private volatile IPEndPoint? _client;
    private volatile bool _isStopped;

    public UdpRelay(IPEndPoint server)
    {
        _server = server;
        _task = Task.WhenAll(RelayAsync(_clientSide, fromClient: true), RelayAsync(_serverSide, fromClient: false));
    }

    public IPEndPoint EndPoint => (IPEndPoint)_clientSide.Client.LocalEndPoint!;

    public void Stop() => _isStopped = true;

    // The packets dropped since Stop are not relayed: QUIC sends their data again
    public void Resume() => _isStopped = false;

    private async Task RelayAsync(UdpClient source, bool fromClient)
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                var packet = await source.ReceiveAsync(_cancellation.Token);
                if (fromClient)
                {
                    _client = packet.RemoteEndPoint;
                }

                if (_isStopped)
                    continue;

                if (fromClient)
                {
                    await _serverSide.SendAsync(packet.Buffer, _server, _cancellation.Token);
                }
                else if (_client is { } client)
                {
                    await _clientSide.SendAsync(packet.Buffer, client, _cancellation.Token);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // The destination is closed
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cancellation.CancelAsync();
        await _task;
        _clientSide.Dispose();
        _serverSide.Dispose();
        _cancellation.Dispose();
    }
}
