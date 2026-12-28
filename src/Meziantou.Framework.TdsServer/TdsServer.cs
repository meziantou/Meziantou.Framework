using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.Tds.Handler;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.Framework.Tds;

/// <summary>A standalone TDS server.</summary>
public sealed class TdsServer : IDisposable
{
    private readonly TdsServerOptions _options;
    private readonly TdsAuthenticationDelegate _authenticationHandler;
    private readonly TdsQueryDelegate _queryHandler;
    private readonly ILogger _logger;
    private readonly List<TcpListener> _listeners = [];
    private TdsSqlServerBrowserResponder? _browserResponder;
    private CancellationTokenSource? _cts;
    private int _connectionCount;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="TdsServer"/> class.</summary>
    public TdsServer(TdsServerOptions? options, TdsAuthenticationDelegate authenticationHandler, TdsQueryDelegate queryHandler)
        : this(options, authenticationHandler, queryHandler, logger: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TdsServer"/> class.</summary>
    /// <param name="options">The server options, or <see langword="null"/> to use the defaults.</param>
    /// <param name="authenticationHandler">The callback invoked to authenticate a login.</param>
    /// <param name="queryHandler">The callback invoked to answer a query.</param>
    /// <param name="logger">
    /// The logger used to report connection failures. When <see langword="null"/> nothing is logged, and a
    /// connection that fails to negotiate, authenticate or answer a query does so silently.
    /// </param>
    public TdsServer(TdsServerOptions? options, TdsAuthenticationDelegate authenticationHandler, TdsQueryDelegate queryHandler, ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(authenticationHandler);
        ArgumentNullException.ThrowIfNull(queryHandler);

        _options = options ?? new TdsServerOptions();
        _authenticationHandler = authenticationHandler;
        _queryHandler = queryHandler;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Gets the ports currently bound by the server.</summary>
    public IReadOnlyList<int> Ports => _listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();

    /// <summary>Gets the UDP port bound by the SQL Server Browser responder, or <see langword="null"/> when it is not running.</summary>
    /// <seealso cref="TdsServerOptions.SqlServerBrowser"/>
    public int? SqlServerBrowserPort => _browserResponder?.Port;

    /// <summary>Starts the server.</summary>
    /// <param name="cancellationToken">
    /// A token that cancels the start. It has no effect once the server is started: use <see cref="Dispose"/> to stop it.
    /// </param>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cts is not null)
        {
            return Task.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();
        _cts = new CancellationTokenSource();
        _options.AddTlsCertificateReference();
        var listenerOptions = _options.TcpListeners.Count > 0
            ? _options.TcpListeners
            : [new TdsTcpListenerOptions { BindAddress = IPAddress.Loopback, Port = 1433 }];

        try
        {
            WarnWhenEncryptionIsUnavailable(_options, _logger);
            foreach (var listenerOption in listenerOptions)
            {
                var listener = new TcpListener(listenerOption.BindAddress, listenerOption.Port);
                listener.Start();
                _listeners.Add(listener);
            }

            if (_options.SqlServerBrowser is { } browserOptions)
            {
                var tcpPort = Ports[0];
                _browserResponder = TdsSqlServerBrowserResponder.Start(browserOptions, _options.ServerVersion, () => tcpPort, _logger);
            }
        }
        catch
        {
            // The start is all-or-nothing: the caller has no reason to dispose a server whose start threw, and can start it again.
            StopListeners();
            _options.ReleaseTlsCertificate();
            _cts.Dispose();
            _cts = null;
            throw;
        }

        foreach (var listener in _listeners)
        {
            _ = AcceptLoopAsync(listener, _cts.Token);
        }

        return Task.CompletedTask;
    }

    /// <summary>Stops the server and releases resources.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts?.Cancel();
        }
        catch (AggregateException ex)
        {
            _logger.LogError(ex, "Unhandled exception in a cancellation callback of a handler while stopping the TDS server");
        }
        finally
        {
            StopListeners();
            if (_cts is not null)
            {
                _options.ReleaseTlsCertificate();
                _cts.Dispose();
            }
        }
    }

    private void StopListeners()
    {
        foreach (var listener in _listeners)
        {
            listener.Stop();
        }

        _listeners.Clear();
        _browserResponder?.Dispose();
        _browserResponder = null;
    }

    internal static void WarnWhenEncryptionIsUnavailable(TdsServerOptions options, ILogger logger)
    {
        if (options.GetTlsCertificate() is not null)
        {
            return;
        }

        logger.LogWarning(
            "No TLS certificate is configured, so the server answers PRELOGIN with NOT_SUPPORTED. Clients that " +
            "allow unencrypted connections will send credentials protected only by the TDS password obfuscation, " +
            "which is trivially reversible. Configure TlsPfxPath, or TlsPemCertificatePath and TlsPemPrivateKeyPath.");
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        var consecutiveFailures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            {
                // A client reset its connection while it was waiting in the backlog. Only this connection is lost.
                _logger.LogDebug(ex, "A TDS client closed its connection before it was accepted");
                continue;
            }
            catch (Exception ex)
            {
                // A failure such as running out of file descriptors goes away once connections close: keep accepting,
                // after a delay so that a persistent failure does not spin
                consecutiveFailures++;
                _logger.LogError(ex, "Failed to accept a TDS connection");
                try
                {
                    await Task.Delay(GetRetryDelay(consecutiveFailures), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            if (Interlocked.Increment(ref _connectionCount) > _options.MaxConcurrentConnections)
            {
                Interlocked.Decrement(ref _connectionCount);
                _logger.LogDebug("Closed a TDS connection: the server already serves {MaxConcurrentConnections} connections", _options.MaxConcurrentConnections);
                CloseRejectedClient(client);
                continue;
            }

            _ = ProcessClientAsync(client, cancellationToken);
        }
    }

    internal static TimeSpan GetRetryDelay(int consecutiveFailures)
    {
        // 10 ms, 20 ms, 40 ms... up to 1 second
        return TimeSpan.FromMilliseconds(Math.Min(1000, 10 << Math.Min(consecutiveFailures - 1, 7)));
    }

    private static void CloseRejectedClient(TcpClient client)
    {
        try
        {
            // Reset the connection, so the server does not keep it in TIME_WAIT
            client.Client.LingerState = new LingerOption(enable: true, seconds: 0);
        }
        catch (SocketException)
        {
        }

        client.Dispose();
    }

    private async Task ProcessClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        // The connection can outlive the server
        _options.AddTlsCertificateReference();
        try
        {
            // Leave the accept loop before reading, which may complete synchronously
            await Task.Yield();

            // Disposed last, once the socket is closed: it waits for the canceled handlers, which must not keep the socket open. Only
            // the handler of a request whose client stopped sending keeps it open, as the client may still read the response.
            var processor = new TdsConnectionProcessor(_options, _authenticationHandler, _queryHandler, _logger, Guid.NewGuid().ToString("N"), client.Client);
            await using var processorScope = processor.ConfigureAwait(false);
            using var clientScope = client;
            try
            {
                var endpoint = client.Client.RemoteEndPoint ?? new IPEndPoint(IPAddress.Loopback, 0);
                TdsTcpKeepAlive.Configure(client.Client, _options.TcpKeepAliveTime, _logger);

                // Streamed rows are sent as they come, as Kestrel does, instead of waiting for the client to acknowledge the previous ones
                client.NoDelay = true;
                using var stream = client.GetStream();
                await processor.ProcessAsync(stream, stream, endpoint, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                // This runs on a fire-and-forget task, so an escaping exception would otherwise be unobserved.
                _logger.LogDebug(ex, "TDS connection closed with exception");
            }
        }
        finally
        {
            _options.ReleaseTlsCertificate();
            Interlocked.Decrement(ref _connectionCount);
        }
    }
}
