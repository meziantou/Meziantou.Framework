using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds.Hosting;

internal sealed class TdsTcpConnectionHandler : ConnectionHandler
{
    private readonly TdsServerOptions _options;
    private readonly TdsAuthenticationDelegateHolder _authenticationDelegateHolder;
    private readonly TdsQueryDelegateHolder _queryDelegateHolder;
    private readonly ILogger<TdsTcpConnectionHandler> _logger;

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

        TdsServer.WarnWhenEncryptionIsUnavailable(options, logger);
    }

    public override async Task OnConnectedAsync(ConnectionContext connection)
    {
        var processor = new TdsConnectionProcessor(_options, _authenticationDelegateHolder.Handler, _queryDelegateHolder.Handler, _logger, connection.ConnectionId);

        // Disposed last, once the transport is closed: it waits for the handlers, which must not keep the socket open
        await using var processorScope = processor.ConfigureAwait(false);
        try
        {
            if (connection.Features.Get<IConnectionSocketFeature>() is { } socketFeature)
            {
                TdsTcpKeepAlive.Configure(socketFeature.Socket, _options.TcpKeepAliveTime, _logger);
            }

            var input = connection.Transport.Input.AsStream();
            var output = connection.Transport.Output.AsStream();
            await processor.ProcessAsync(input, output, connection.RemoteEndPoint ?? new IPEndPoint(IPAddress.Loopback, 0), connection.ConnectionClosed).ConfigureAwait(false);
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
