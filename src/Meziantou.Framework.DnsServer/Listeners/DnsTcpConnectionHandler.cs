using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.DnsServer.Listeners;

internal sealed class DnsTcpConnectionHandler : ConnectionHandler
{
    /// <summary>
    /// The largest part of a response written at once. The time limit applies to each part, so a slow client that keeps
    /// reading can take longer than the limit to read a large response.
    /// </summary>
    private const int MaxWriteSize = 16 * 1024;

    private readonly DnsRequestProcessor _processor;
    private readonly DnsServerOptions _options;
    private readonly ILogger<DnsTcpConnectionHandler> _logger;

    public DnsTcpConnectionHandler(DnsRequestProcessor processor, DnsServerOptions options, ILogger<DnsTcpConnectionHandler> logger)
    {
        _processor = processor;
        _options = options;
        _logger = logger;
    }

    public override async Task OnConnectedAsync(ConnectionContext connection)
    {
        var input = connection.Transport.Input;

        // The same handler serves the plaintext and the TLS endpoints, so the transport is identified
        // from the connection itself rather than from how the handler was registered.
        var protocol = connection.Features.Get<ITlsHandshakeFeature>() is not null
            ? DnsServerProtocol.Tls
            : DnsServerProtocol.Tcp;

        // Disposed once every in-flight query has finished using it.
#pragma warning disable CA2025 // The queries are awaited before the state is disposed
        using var state = new ConnectionState(connection, _options);
        var pending = new List<Task>();

        try
        {
            while (true)
            {
                var result = await input.ReadAsync(state.IdleToken).ConfigureAwait(false);
                var buffer = result.Buffer;

                while (TryReadDnsMessage(ref buffer, out var messageBytes))
                {
                    // Cap how many queries one connection can have running at once. The wait only depends on the handlers:
                    // a client that does not read its responses is disconnected, which completes its queries. The token is
                    // canceled as soon as a write times out: ConnectionClosed is only canceled some time after the connection
                    // is aborted, and the queries already received would run in between.
                    await state.Slots.WaitAsync(state.WriteTimeout.Token).ConfigureAwait(false);

                    state.BeginQuery();
                    pending.Add(HandleMessageAsync(messageBytes, protocol, state));
                }

                input.AdvanceTo(buffer.Start, buffer.End);

                // HandleMessageAsync never throws, so completed entries carry nothing worth observing.
                pending.RemoveAll(task => task.IsCompleted);

                if (result.IsCompleted)
                    break;
            }
        }
        catch (OperationCanceledException) when (connection.ConnectionClosed.IsCancellationRequested)
        {
            // Expected during shutdown
        }
        catch (OperationCanceledException) when (state.IdleToken.IsCancellationRequested)
        {
            _logger.LogDebug("Closing an idle DNS connection from {RemoteEndPoint} after {IdleTimeout}", connection.RemoteEndPoint, _options.TcpIdleTimeout);
        }
        catch (OperationCanceledException) when (state.WriteTimeout.IsCancellationRequested)
        {
            // The client does not read its responses: WriteResponseAsync logs it
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // The client reset the connection. Any client can do it, so it must not fill the logs.
            _logger.LogDebug(ex, "The TCP DNS connection from {RemoteEndPoint} was closed unexpectedly", connection.RemoteEndPoint);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling TCP DNS connection from {RemoteEndPoint}", connection.RemoteEndPoint);
        }

        // Let the in-flight queries finish writing before the transport goes away.
        await Task.WhenAll(pending).ConfigureAwait(false);
#pragma warning restore CA2025
    }

    private static bool TryReadDnsMessage(ref ReadOnlySequence<byte> buffer, out byte[] messageBytes)
    {
        messageBytes = [];

        // Need at least 2 bytes for the length prefix (RFC 7766)
        if (buffer.Length < 2)
            return false;

        Span<byte> lengthBytes = stackalloc byte[2];
        buffer.Slice(0, 2).CopyTo(lengthBytes);
        var messageLength = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);

        if (buffer.Length < 2 + messageLength)
            return false;

        var messageSlice = buffer.Slice(2, messageLength);
        messageBytes = new byte[messageLength];
        messageSlice.CopyTo(messageBytes);

        buffer = buffer.Slice(2 + messageLength);
        return true;
    }

    private async Task HandleMessageAsync(byte[] messageBytes, DnsServerProtocol protocol, ConnectionState state)
    {
        var connection = state.Connection;
        try
        {
            var responseBytes = await _processor.ProcessAsync(messageBytes, protocol, connection.RemoteEndPoint!, DnsMessageEncoder.MaxMessageSize, connection.ConnectionClosed).ConfigureAwait(false);
            if (responseBytes is null)
                return;

            await WriteResponseAsync(responseBytes, state).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (connection.ConnectionClosed.IsCancellationRequested)
        {
            // Expected during shutdown
        }
        catch (ObjectDisposedException)
        {
            // The connection was torn down while the response was being written
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling TCP DNS message from {RemoteEndPoint}", connection.RemoteEndPoint);
        }
        finally
        {
            state.EndQuery();
            state.Slots.Release();
        }
    }

    private async Task WriteResponseAsync(byte[] responseBytes, ConnectionState state)
    {
        var connection = state.Connection;
        var output = connection.Transport.Output;

        // Responses may complete out of order (RFC 7766 6.2.1.1), so one writer at a time.
        await state.WriteLock.WaitAsync(connection.ConnectionClosed).ConfigureAwait(false);
        try
        {
            // The previous write reached the time limit: nothing can be written after a part of a response
            if (state.WriteTimeout.IsCancellationRequested)
            {
                connection.Abort();
                return;
            }

            // Write 2-byte length prefix + response (RFC 7766)
            BinaryPrimitives.WriteUInt16BigEndian(output.GetSpan(2), (ushort)responseBytes.Length);
            output.Advance(2);

            var remaining = responseBytes.AsMemory();
            while (true)
            {
                var part = remaining[..Math.Min(remaining.Length, MaxWriteSize)];
                remaining = remaining[part.Length..];
                output.Write(part.Span);

                state.WriteTimeout.CancelAfter(_options.TcpIdleTimeout);
                var result = await output.FlushAsync(state.WriteTimeout.Token).ConfigureAwait(false);
                state.WriteTimeout.CancelAfter(Timeout.InfiniteTimeSpan);

                // The transport stopped reading the responses: the connection is closed
                if (remaining.IsEmpty || result.IsCompleted)
                    break;
            }
        }
        catch (OperationCanceledException) when (!connection.ConnectionClosed.IsCancellationRequested && state.WriteTimeout.IsCancellationRequested)
        {
            // A part of the response may have been sent, so the connection cannot be used anymore. Aborting it also
            // releases the queries that wait for the lock.
            _logger.LogDebug("Closing the DNS connection from {RemoteEndPoint}, which did not read its responses for {Timeout}", connection.RemoteEndPoint, _options.TcpIdleTimeout);
            connection.Abort(new ConnectionAbortedException("The client does not read its DNS responses."));
        }
        catch (Exception ex) when (ex is IOException or ConnectionAbortedException)
        {
            _logger.LogDebug(ex, "The TCP DNS connection from {RemoteEndPoint} was closed before the response was sent", connection.RemoteEndPoint);
        }
        finally
        {
            state.WriteLock.Release();
        }
    }

    /// <summary>What the queries of a connection share.</summary>
    private sealed class ConnectionState : IDisposable
    {
        private readonly Lock _lock = new();
        private readonly CancellationTokenSource _idleTimeoutSource;
        private readonly TimeSpan _idleTimeout;
        private int _activeQueries;

        public ConnectionState(ConnectionContext connection, DnsServerOptions options)
        {
            Connection = connection;
            _idleTimeout = options.TcpIdleTimeout;
            _idleTimeoutSource = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
            _idleTimeoutSource.CancelAfter(_idleTimeout);
            WriteTimeout = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
            WriteLock = new SemaphoreSlim(1, 1);
            Slots = new SemaphoreSlim(options.MaxConcurrentQueriesPerConnection);
        }

        public ConnectionContext Connection { get; }

        /// <summary>Canceled when the connection is closed, or when it is idle for too long.</summary>
        public CancellationToken IdleToken => _idleTimeoutSource.Token;

        /// <summary>
        /// Limits the time of a write. Only the owner of <see cref="WriteLock"/> changes the limit. Once it is canceled, nothing
        /// more can be written.
        /// </summary>
        public CancellationTokenSource WriteTimeout { get; }

        public SemaphoreSlim WriteLock { get; }

        public SemaphoreSlim Slots { get; }

        /// <summary>Stops the idle clock: a connection is not idle while the client waits for a response (RFC 7766 3).</summary>
        public void BeginQuery()
        {
            lock (_lock)
            {
                if (++_activeQueries is 1)
                {
                    _idleTimeoutSource.CancelAfter(Timeout.InfiniteTimeSpan);
                }
            }
        }

        /// <summary>
        /// Restarts the idle clock after the last response. The bytes of an incomplete query do not restart it, so a client
        /// that dribbles out bytes to hold the connection open still runs out of time.
        /// </summary>
        public void EndQuery()
        {
            lock (_lock)
            {
                if (--_activeQueries is 0)
                {
                    _idleTimeoutSource.CancelAfter(_idleTimeout);
                }
            }
        }

        public void Dispose()
        {
            _idleTimeoutSource.Dispose();
            WriteTimeout.Dispose();
            WriteLock.Dispose();
            Slots.Dispose();
        }
    }
}
