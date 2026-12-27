#pragma warning disable CA1416 // QUIC platform compatibility is validated at runtime via QuicListener.IsSupported
using System.Buffers.Binary;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.DnsServer.Listeners;

internal sealed class DnsQuicListener : BackgroundService, IAsyncDisposable
{
    /// <summary>How long shutdown waits for in-flight requests before dropping them.</summary>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>DOQ_PROTOCOL_ERROR (RFC 9250 8.4).</summary>
    private const long DoqProtocolError = 0x2;

    /// <summary>DOQ_EXCESSIVE_LOAD (RFC 9250 8.4).</summary>
    private const long DoqExcessiveLoad = 0x4;

    /// <summary>The size of the first buffer of a query, which only grows as the data arrives.</summary>
    private const int InitialReadBufferSize = 512;

    /// <summary>
    /// The largest part of a response written at once. The time limit applies to each part, so a slow client that keeps
    /// reading can take longer than the limit to read a large response.
    /// </summary>
    private const int MaxWriteSize = 16 * 1024;

    private readonly DnsServerOptions _options;
    private readonly DnsRequestProcessor _processor;
    private readonly ILogger<DnsQuicListener> _logger;
    private readonly PendingRequestTracker _pendingRequests = new();

    // Published once by StartAsync and never mutated afterwards: ExecuteAsync can still be iterating it
    // when a failed startup makes the host dispose the services underneath it.
    private (QuicListener Listener, IPEndPoint Endpoint)[] _listeners = [];

    private int _connectionCount;

    public DnsQuicListener(DnsServerOptions options, DnsRequestProcessor processor, ILogger<DnsQuicListener> logger)
    {
        _options = options;
        _processor = processor;
        _logger = logger;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!QuicListener.IsSupported)
        {
            _logger.LogWarning("QUIC is not supported on this platform. DNS over QUIC listeners will not start.");
        }
        else
        {
            // Bind up front, like the UDP listener, so that the server accepts connections as soon as the host
            // reports it started, and a port conflict surfaces as a startup failure rather than faulting the
            // background task later.
            var listeners = new List<(QuicListener Listener, IPEndPoint Endpoint)>(_options.QuicListeners.Count);
            try
            {
                foreach (var listenerOptions in _options.QuicListeners)
                {
                    var endpoint = new IPEndPoint(listenerOptions.BindAddress, listenerOptions.Port);
                    try
                    {
                        var listener = await QuicListener.ListenAsync(CreateListenerOptions(listenerOptions, endpoint), cancellationToken).ConfigureAwait(false);
                        listeners.Add((listener, endpoint));
                    }
                    catch (QuicException exception)
                    {
                        throw new QuicException(exception.QuicError, exception.ApplicationErrorCode, $"Failed to bind the DNS over QUIC listener to {endpoint}: {exception.Message}");
                    }
                }
            }
            catch
            {
                foreach (var (listener, _) in listeners)
                {
                    await listener.DisposeAsync().ConfigureAwait(false);
                }

                throw;
            }

            _listeners = [.. listeners];
        }

        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tasks = new List<Task>(_listeners.Length);
        foreach (var (listener, endpoint) in _listeners)
        {
            tasks.Add(RunListenerAsync(listener, endpoint, stoppingToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        if (!await _pendingRequests.DrainAsync(DrainTimeout).ConfigureAwait(false))
        {
            _logger.LogWarning("Some QUIC DNS requests were still running after {Timeout} and were abandoned", DrainTimeout);
        }

        await DisposeListenersAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        base.Dispose();
        await DisposeListenersAsync().ConfigureAwait(false);
    }

    public override void Dispose()
    {
        // QuicListener is only asynchronously disposable. BackgroundService.Dispose cancels the accept loops first,
        // so this only waits for the native listeners to stop.
        base.Dispose();
        DisposeListenersAsync().AsTask().GetAwaiter().GetResult();
    }

    private async ValueTask DisposeListenersAsync()
    {
        // QuicListener.DisposeAsync is idempotent, so StopAsync and Dispose can both run this.
        foreach (var (listener, _) in _listeners)
        {
            await listener.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal System.Net.Quic.QuicListenerOptions CreateListenerOptions(Hosting.QuicListenerOptions listenerOptions, IPEndPoint endpoint)
    {
        var authenticationOptions = new SslServerAuthenticationOptions
        {
            ApplicationProtocols = [new SslApplicationProtocol("doq")],
        };

        // Building the chain can be slow, so it is done once rather than for each connection.
        if (listenerOptions.AdditionalCertificates is { Count: > 0 } additionalCertificates)
        {
            authenticationOptions.ServerCertificateContext = SslStreamCertificateContext.Create(listenerOptions.Certificate, additionalCertificates);
        }
        else
        {
            authenticationOptions.ServerCertificate = listenerOptions.Certificate;
        }

        return new System.Net.Quic.QuicListenerOptions
        {
            ListenEndPoint = endpoint,

            // The default value (512) also counts the unfinished handshakes, which last until their timeout when the client stops answering
            ListenBacklog = _options.MaxPendingQuicConnections,
            ApplicationProtocols = [new SslApplicationProtocol("doq")],
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(new QuicServerConnectionOptions
            {
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                IdleTimeout = _options.QuicIdleTimeout,
                MaxInboundBidirectionalStreams = Math.Min(_options.MaxConcurrentQueriesPerConnection, ushort.MaxValue),
                MaxInboundUnidirectionalStreams = 0,
                ServerAuthenticationOptions = authenticationOptions,
            }),
        };
    }

    private async Task RunListenerAsync(QuicListener listener, IPEndPoint endpoint, CancellationToken stoppingToken)
    {
        _logger.LogInformation("DNS QUIC listener started on {Endpoint}", endpoint);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                QuicConnection connection;
                try
                {
                    connection = await listener.AcceptConnectionAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    // The host disposed the service while the accept was pending
                    break;
                }
                catch (Exception exception)
                {
                    // AcceptConnectionAsync reports the handshake failures of the incoming connections
                    // (AuthenticationException, QuicException, handshake timeout, ...). They concern one
                    // client only, so log and keep serving instead of taking the host down.
                    _logger.LogWarning(exception, "Error accepting a QUIC DNS connection on {Endpoint}", endpoint);
                    continue;
                }

                if (Interlocked.Increment(ref _connectionCount) > _options.MaxConcurrentQuicConnections)
                {
                    Interlocked.Decrement(ref _connectionCount);
                    _ = RejectConnectionAsync(connection);
                    continue;
                }

                _ = HandleConnectionAsync(connection, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected during shutdown
        }

        _logger.LogInformation("DNS QUIC listener stopped on {Endpoint}", endpoint);
    }

    private async Task RejectConnectionAsync(QuicConnection connection)
    {
        // Any client can open connections, so this must not fill the logs
        _logger.LogDebug("Closing the QUIC DNS connection from {RemoteEndPoint}: the server already has {MaxConcurrentQuicConnections} connections", connection.RemoteEndPoint, _options.MaxConcurrentQuicConnections);
        try
        {
            await using (connection)
            {
                await connection.CloseAsync(DoqExcessiveLoad).ConfigureAwait(false);
            }
        }
        catch (QuicException)
        {
            // The peer already closed the connection
        }
    }

    private async Task HandleConnectionAsync(QuicConnection connection, CancellationToken stoppingToken)
    {
        var streams = new List<Task>();
        try
        {
            await using (connection)
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    QuicStream stream;
                    try
                    {
                        stream = await connection.AcceptInboundStreamAsync(stoppingToken).ConfigureAwait(false);
                    }
                    catch (QuicException)
                    {
                        break;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }

                    _pendingRequests.Begin();

#pragma warning disable CA2025 // The stream is disposed inside HandleStreamAsync
                    streams.Add(HandleStreamAsync(stream, connection.RemoteEndPoint, stoppingToken));
#pragma warning restore CA2025

                    // HandleStreamAsync never throws, so completed entries carry nothing worth observing.
                    streams.RemoveAll(task => task.IsCompleted);
                }

                // Finish answering the queries already in flight before the connection is disposed.
                await Task.WhenAll(streams).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling QUIC DNS connection from {RemoteEndPoint}", connection.RemoteEndPoint);
        }
        finally
        {
            Interlocked.Decrement(ref _connectionCount);
        }
    }

    private async Task HandleStreamAsync(QuicStream stream, EndPoint remoteEndPoint, CancellationToken stoppingToken)
    {
        try
        {
            await using (stream)
            {
                ReadOnlyMemory<byte> messageBytes;
                try
                {
                    messageBytes = await ReadMessageAsync(stream, stoppingToken).ConfigureAwait(false);
                }
                catch (EndOfStreamException exception)
                {
                    _logger.LogDebug(exception, "Discarding an incomplete DNS over QUIC query from {RemoteEndPoint}", remoteEndPoint);
                    stream.Abort(QuicAbortDirection.Both, DoqProtocolError);
                    return;
                }

                var responseBytes = await _processor.ProcessAsync(messageBytes, DnsServerProtocol.Quic, remoteEndPoint, DnsMessageEncoder.MaxMessageSize, stoppingToken).ConfigureAwait(false);
                if (responseBytes is null)
                    return;

                await WriteMessageAsync(stream, responseBytes, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected during shutdown
        }
        catch (QuicException)
        {
            // The peer reset the stream or closed the connection
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling QUIC DNS stream from {RemoteEndPoint}", remoteEndPoint);
        }
        finally
        {
            _pendingRequests.End();
        }
    }

    /// <summary>Reads a query and its 2-byte length prefix (RFC 9250 4.2).</summary>
    private async Task<ReadOnlyMemory<byte>> ReadMessageAsync(QuicStream stream, CancellationToken cancellationToken)
    {
        // The idle timeout of the connection does not cover an incomplete query: a client can send keep-alive packets.
        using var timeout = new CancellationTokenSource(_options.QuicIdleTimeout);
        await using var registration = AbortStreamOnTimeout(stream, timeout.Token).ConfigureAwait(false);

        var buffer = new byte[InitialReadBufferSize];
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 2), cancellationToken).ConfigureAwait(false);
        int messageLength = BinaryPrimitives.ReadUInt16BigEndian(buffer);

        // Only trust the announced length as the data arrives: 2 bytes must not make the server allocate 64 KB
        var read = 0;
        while (true)
        {
            var count = Math.Min(buffer.Length, messageLength) - read;
            await stream.ReadExactlyAsync(buffer.AsMemory(read, count), cancellationToken).ConfigureAwait(false);
            read += count;
            if (read == messageLength)
                return buffer.AsMemory(0, messageLength);

            Array.Resize(ref buffer, Math.Min(buffer.Length * 4, messageLength));
        }
    }

    /// <summary>Writes a response and its 2-byte length prefix (RFC 9250 4.2).</summary>
    private async Task WriteMessageAsync(QuicStream stream, byte[] message, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource();
        await using var registration = AbortStreamOnTimeout(stream, timeout.Token).ConfigureAwait(false);

        var remaining = new byte[2 + message.Length].AsMemory();
        BinaryPrimitives.WriteUInt16BigEndian(remaining.Span, (ushort)message.Length);
        message.CopyTo(remaining[2..]);

        while (!remaining.IsEmpty)
        {
            var part = remaining[..Math.Min(remaining.Length, MaxWriteSize)];
            remaining = remaining[part.Length..];

            timeout.CancelAfter(_options.QuicIdleTimeout);
            await stream.WriteAsync(part, completeWrites: remaining.IsEmpty, cancellationToken).ConfigureAwait(false);
        }
    }

    private static CancellationTokenRegistration AbortStreamOnTimeout(QuicStream stream, CancellationToken timeoutToken)
    {
        // The pending operation then throws a QuicException. Canceling it instead would not send the error code.
        return timeoutToken.UnsafeRegister(static state => ((QuicStream)state!).Abort(QuicAbortDirection.Both, DoqExcessiveLoad), stream);
    }
}
