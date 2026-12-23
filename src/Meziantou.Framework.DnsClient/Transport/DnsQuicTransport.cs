using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Runtime.Versioning;

namespace Meziantou.Framework.DnsClient.Transport;

internal sealed class DnsQuicTransport : IDnsTransport
{
    private readonly string _host;
    private readonly IPEndPoint _endpoint;
    private readonly DnsConnectionPool _connections;

    public DnsQuicTransport(string host, IPEndPoint endpoint, DnsConnectionOptions connectionOptions)
    {
        _host = host;
        _endpoint = endpoint;
        _connections = new DnsConnectionPool(connectionOptions.Reuse, CreateConnection);

        DnsSharedConnection CreateConnection()
        {
            if (!QuicConnection.IsSupported)
                throw new PlatformNotSupportedException("QUIC is not supported on this platform.");

            return new DnsSharedQuicConnection(ConnectAsync, connectionOptions.IdleTimeout);
        }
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

    public void Dispose()
    {
        _connections.Dispose();
    }

    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("windows")]
    private ValueTask<QuicConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        var connectionOptions = new QuicClientConnectionOptions
        {
            RemoteEndPoint = _endpoint,
            DefaultStreamErrorCode = DnsSharedQuicConnection.RequestCancelledErrorCode,
            DefaultCloseErrorCode = DnsSharedQuicConnection.NoErrorCode,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                TargetHost = _host,
                ApplicationProtocols = [new SslApplicationProtocol("doq")],
                RemoteCertificateValidationCallback = RemoteCertificateValidationCallback,
            },
        };

        return QuicConnection.ConnectAsync(connectionOptions, cancellationToken);
    }
}
