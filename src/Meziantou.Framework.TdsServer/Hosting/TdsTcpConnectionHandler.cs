using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds.Hosting;

internal sealed class TdsTcpConnectionHandler : ConnectionHandler, IDisposable
{
    private readonly TdsServerOptions _options;
    private readonly TdsAuthenticationDelegateHolder _authenticationDelegateHolder;
    private readonly TdsQueryDelegateHolder _queryDelegateHolder;
    private readonly ILogger<TdsTcpConnectionHandler> _logger;
    private int _disposed;

    public TdsTcpConnectionHandler(
        TdsServerOptions options,
        TdsAuthenticationDelegateHolder authenticationDelegateHolder,
        TdsQueryDelegateHolder queryDelegateHolder,
        ILogger<TdsTcpConnectionHandler> logger)
    {
        _options = options;
        _authenticationDelegateHolder = authenticationDelegateHolder;
        _queryDelegateHolder = queryDelegateHolder;
        _logger = logger;

        options.AddTlsCertificateReference();
        TdsServer.WarnWhenEncryptionIsUnavailable(options, logger);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _options.ReleaseTlsCertificate();
        }
    }

    public override async Task OnConnectedAsync(ConnectionContext connection)
    {
        // An aborted connection can outlive the handler
        _options.AddTlsCertificateReference();
        try
        {
            await ProcessConnectionAsync(connection).ConfigureAwait(false);
        }
        finally
        {
            _options.ReleaseTlsCertificate();
        }
    }

    private async Task ProcessConnectionAsync(ConnectionContext connection)
    {
        var processor = new TdsConnectionProcessor(_options, _authenticationDelegateHolder.Handler, _queryDelegateHolder.Handler, _logger, connection.ConnectionId);

        // Disposed last, once the transport is closed: it waits for the canceled handlers, which must not keep it open. Only the
        // handler of a request whose client stopped sending keeps it open, as the client may still read the response.
        await using var processorScope = processor.ConfigureAwait(false);
        try
        {
            if (connection.Features.Get<IConnectionSocketFeature>() is { } socketFeature)
            {
                TdsTcpKeepAlive.Configure(socketFeature.Socket, _options.TcpKeepAliveTime, _logger);
            }

            var input = connection.Transport.Input.AsStream();
            var output = connection.Transport.Output.AsStream();

            // ConnectionClosed is also canceled when the client only stops sending, which it can do before it reads the response.
            // When the connection is aborted, for instance because the server does not stop in time, reading it fails.
            var stopToken = connection.Features.Get<IConnectionLifetimeNotificationFeature>()?.ConnectionClosedRequested ?? CancellationToken.None;
            await processor.ProcessAsync(input, output, connection.RemoteEndPoint ?? new IPEndPoint(IPAddress.Loopback, 0), CancellationToken.None, inputClosedToken: connection.ConnectionClosed, stopToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (connection.ConnectionClosed.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "TDS connection closed with exception");
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
