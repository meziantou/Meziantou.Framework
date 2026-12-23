using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace Meziantou.Framework.DnsClient.Transport;

internal sealed class DnsTlsTransport : IDnsTransport, IDnsStreamTransport
{
    private readonly string _host;
    private readonly IPEndPoint _endpoint;
    private readonly DnsConnectionPool _connections;

    public DnsTlsTransport(string host, IPEndPoint endpoint, DnsConnectionOptions connectionOptions)
    {
        _host = host;
        _endpoint = endpoint;
        _connections = new DnsConnectionPool(connectionOptions.Reuse, () => new DnsSharedStreamConnection(ConnectAsync, connectionOptions.IdleTimeout));
    }

    /// <summary>
    /// Gets the callback that validates the certificate of the server, or <see langword="null"/> for the default
    /// validation. The tests use it to trust the self-signed certificate of a server on the loopback interface.
    /// </summary>
    public RemoteCertificateValidationCallback? RemoteCertificateValidationCallback { get; init; }

    public Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
    {
        return _connections.SendAsync(query, cancellationToken);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The connection owns the stream and the client")]
    public async Task<DnsStreamConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(_endpoint.Address, _endpoint.Port, cancellationToken).ConfigureAwait(false);

            // The same 2-byte length framing as TCP (RFC 7858)
            var sslStream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            try
            {
                var sslOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = _host,
                    RemoteCertificateValidationCallback = RemoteCertificateValidationCallback,
                };
                await sslStream.AuthenticateAsClientAsync(sslOptions, cancellationToken).ConfigureAwait(false);
                return new DnsStreamConnection(sslStream, client);
            }
            catch
            {
                await sslStream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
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
