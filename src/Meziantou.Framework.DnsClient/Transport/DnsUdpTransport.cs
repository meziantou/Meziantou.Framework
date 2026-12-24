using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.DnsClient.Transport;

internal sealed class DnsUdpTransport : IDnsTransport
{
    private readonly IPEndPoint _endpoint;

    public DnsUdpTransport(IPEndPoint endpoint)
    {
        _endpoint = endpoint;
    }

    public Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
    {
        return SendAsync(query, static _ => true, cancellationToken);
    }

    /// <summary>
    /// Sends a query, and returns the first datagram <paramref name="isResponse"/> accepts. The other ones are ignored:
    /// anyone can send a datagram with the address of the server as its source, so an unexpected one must not end the
    /// query (RFC 5452 section 9.1). The caller's timeout bounds the wait.
    /// </summary>
    public async Task<DnsTransportResponse> SendAsync(byte[] query, Func<byte[], bool> isResponse, CancellationToken cancellationToken)
    {
        using var client = new UdpClient(_endpoint.AddressFamily);

        // Connecting makes the kernel drop datagrams from any source other than the server we queried, which is the
        // first line of defence against off-path answer injection. The identifier and question are checked by the
        // caller as well, because an on-path attacker can still spoof the source address.
        client.Connect(_endpoint);

        await client.Client.SendAsync(query, SocketFlags.None, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            var result = await client.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            if (result.RemoteEndPoint.Equals(_endpoint) && isResponse(result.Buffer))
                return new DnsTransportResponse(result.Buffer);
        }
    }

    public void Dispose()
    {
    }
}
