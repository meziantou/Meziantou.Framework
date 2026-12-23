using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.DnsClient.Transport;

internal sealed class DnsTcpTransport : IDnsTransport, IDnsStreamTransport
{
    private readonly IPEndPoint _endpoint;
    private readonly DnsConnectionPool _connections;

    public DnsTcpTransport(IPEndPoint endpoint, DnsConnectionOptions connectionOptions)
    {
        _endpoint = endpoint;
        _connections = new DnsConnectionPool(connectionOptions.Reuse, () => new DnsSharedStreamConnection(ConnectAsync, connectionOptions.IdleTimeout));
    }

    public Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
    {
        return _connections.SendAsync(query, cancellationToken);
    }

    public async Task<DnsStreamConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        // NoDelay: with several queries on a connection, Nagle's algorithm would hold a query until the previous one is
        // acknowledged
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(_endpoint.Address, _endpoint.Port, cancellationToken).ConfigureAwait(false);
            return new DnsStreamConnection(client.GetStream(), client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _connections.Dispose();
    }
}
