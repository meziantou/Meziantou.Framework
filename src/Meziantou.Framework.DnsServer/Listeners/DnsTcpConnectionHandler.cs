using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net.Sockets;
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
        using var state = new ConnectionState(connection, _options);
        var pending = new List<Task>();
        CancellationTokenRegistration stopRegistration = default;

        try
        {
            while (true)
            {
                // Cap how many queries one connection can have running at once. The wait only depends on the handlers:
                // a client that does not read its responses is disconnected, which completes its queries.
                await WaitForSlotAsync(input, state).ConfigureAwait(false);

                byte[]? messageBytes = null;
                try
                {
                    messageBytes = await ReadDnsMessageAsync(input, state.IdleToken).ConfigureAwait(false);
                }
                finally
                {
                    if (messageBytes is null)
                    {
                        state.Slots.Release();
                    }
                }

                if (messageBytes is null)
                    break;

                state.BeginQuery();
                pending.Add(HandleMessageAsync(messageBytes, protocol, state));

                // HandleMessageAsync never throws, so completed entries carry nothing worth observing.
                pending.RemoveAll(task => task.IsCompleted);
            }

            // The client sends no other query, but it can still read the responses (RFC 1035 4.2.2): the queries in progress
            // go on. Nothing tells when such a connection is aborted, so they stop with the server.
            if (connection.Features.Get<IConnectionLifetimeNotificationFeature>() is { } lifetimeNotification)
            {
                stopRegistration = lifetimeNotification.ConnectionClosedRequested.UnsafeRegister(static state => ((ConnectionState)state!).SetConnectionLost(), state);
            }
        }
        catch (OperationCanceledException) when (state.Stopped.IsCancellationRequested)
        {
            // The connection is lost, or the client does not read its responses: WriteResponseAsync logs it
        }
        catch (OperationCanceledException) when (state.IdleToken.IsCancellationRequested)
        {
            _logger.LogDebug("Closing an idle DNS connection from {RemoteEndPoint} after {IdleTimeout}", connection.RemoteEndPoint, _options.TcpIdleTimeout);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // The client reset the connection, or the server is stopping. Any client can do it, so it must not fill the logs.
            _logger.LogDebug(ex, "The TCP DNS connection from {RemoteEndPoint} was closed unexpectedly", connection.RemoteEndPoint);
            state.SetConnectionLost();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling TCP DNS connection from {RemoteEndPoint}", connection.RemoteEndPoint);
            state.SetConnectionLost();
        }

        // Let the in-flight queries finish writing before the transport goes away.
        await Task.WhenAll(pending).ConfigureAwait(false);
        await stopRegistration.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Waits until one more query can run.</summary>
    /// <exception cref="OperationCanceledException">Nothing more can be written to the connection.</exception>
    /// <exception cref="IOException">The connection is lost.</exception>
    private static async ValueTask WaitForSlotAsync(PipeReader input, ConnectionState state)
    {
        if (state.Slots.Wait(0, state.Stopped))
            return;

        var connectionClosed = state.Connection.ConnectionClosed;
        if (!connectionClosed.IsCancellationRequested)
        {
            using var waitSource = CancellationTokenSource.CreateLinkedTokenSource(state.Stopped, connectionClosed);
            try
            {
                await state.Slots.WaitAsync(waitSource.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (connectionClosed.IsCancellationRequested && !state.Stopped.IsCancellationRequested)
            {
                // ConnectionClosed is also canceled when the client only closes its side of the connection. When the
                // connection is lost, the read throws.
                if (input.TryRead(out var result))
                {
                    input.AdvanceTo(result.Buffer.Start);
                }

                if (state.IsSocketDisconnected)
                {
                    state.SetConnectionLost();
                }
            }
        }

        await state.Slots.WaitAsync(state.Stopped).ConfigureAwait(false);
    }

    /// <summary>Reads the next message, or returns <see langword="null"/> when the client sends no other one.</summary>
    private static async ValueTask<byte[]?> ReadDnsMessageAsync(PipeReader input, CancellationToken cancellationToken)
    {
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            var buffer = result.Buffer;
            if (TryReadDnsMessage(ref buffer, out var messageBytes))
            {
                // The rest of the buffer is not examined, so the next read returns it at once
                input.AdvanceTo(buffer.Start);
                return messageBytes;
            }

            input.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted)
                return null;
        }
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
            var responseBytes = await _processor.ProcessAsync(messageBytes, protocol, connection.RemoteEndPoint!, DnsMessageEncoder.MaxMessageSize, state.Stopped).ConfigureAwait(false);
            if (responseBytes is null)
                return;

            await WriteResponseAsync(responseBytes, state).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (state.Stopped.IsCancellationRequested)
        {
            // Expected when the connection is lost, and during shutdown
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
        await state.WriteLock.WaitAsync(state.Stopped).ConfigureAwait(false);
        try
        {
            // The previous write reached the time limit: nothing can be written after a part of a response
            if (state.Stopped.IsCancellationRequested)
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

                state.SetWriteTimeout(_options.TcpIdleTimeout);
                var result = await output.FlushAsync(state.Stopped).ConfigureAwait(false);
                state.SetWriteTimeout(Timeout.InfiniteTimeSpan);

                // The transport stopped reading the responses: the connection is lost. Over TLS, the result does not tell it.
                // The queries already received must not run: there can be thousands of them.
                if (result.IsCompleted || state.IsSocketDisconnected)
                {
                    state.SetConnectionLost();
                    break;
                }

                if (remaining.IsEmpty)
                    break;
            }
        }
        catch (OperationCanceledException) when (state.Stopped.IsCancellationRequested && !state.IsConnectionLost)
        {
            // A part of the response may have been sent, so the connection cannot be used anymore. Aborting it also
            // releases the queries that wait for the lock.
            _logger.LogDebug("Closing the DNS connection from {RemoteEndPoint}, which did not read its responses for {Timeout}", connection.RemoteEndPoint, _options.TcpIdleTimeout);
            connection.Abort(new ConnectionAbortedException("The client does not read its DNS responses."));
        }
        catch (Exception ex) when (ex is IOException or ConnectionAbortedException)
        {
            _logger.LogDebug(ex, "The TCP DNS connection from {RemoteEndPoint} was closed before the response was sent", connection.RemoteEndPoint);
            state.SetConnectionLost();

            // Over TLS, Kestrel would write the rest of the response again when it closes the connection, and log the failure as an error
            await output.CompleteAsync(ex).ConfigureAwait(false);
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
        private readonly CancellationTokenSource _stoppedSource = new();
        private readonly Socket? _socket;
        private int _activeQueries;
        private volatile bool _isConnectionLost;

        public ConnectionState(ConnectionContext connection, DnsServerOptions options)
        {
            Connection = connection;
            _idleTimeout = options.TcpIdleTimeout;
            _idleTimeoutSource = new CancellationTokenSource(_idleTimeout);
            _socket = connection.Features.Get<IConnectionSocketFeature>()?.Socket;
            WriteLock = new SemaphoreSlim(1, 1);
            Slots = new SemaphoreSlim(options.MaxConcurrentQueriesPerConnection);
        }

        public ConnectionContext Connection { get; }

        /// <summary>Canceled when the connection is idle for too long.</summary>
        public CancellationToken IdleToken => _idleTimeoutSource.Token;

        /// <summary>
        /// Canceled as soon as nothing more can be written: the connection is lost, or a write reached its time limit.
        /// <c>ConnectionContext.ConnectionClosed</c> cannot replace it. It is only canceled some time after the connection
        /// is lost, and the queries already received would run in between. It is also canceled when the client closes its side of
        /// the connection after its last query, while it still reads the responses.
        /// </summary>
        public CancellationToken Stopped => _stoppedSource.Token;

        /// <summary>Gets whether <see cref="Stopped"/> was canceled by <see cref="SetConnectionLost"/>, and not by the time limit of a write.</summary>
        public bool IsConnectionLost => _isConnectionLost;

        /// <summary>Gets whether the last operation of the socket failed. It is <see langword="false"/> when the transport has no socket.</summary>
        public bool IsSocketDisconnected => _socket is { Connected: false };

        public SemaphoreSlim WriteLock { get; }

        public SemaphoreSlim Slots { get; }

        /// <summary>Limits the time of a write. Only the owner of <see cref="WriteLock"/> changes the limit.</summary>
        public void SetWriteTimeout(TimeSpan timeout) => _stoppedSource.CancelAfter(timeout);

        public void SetConnectionLost()
        {
            _isConnectionLost = true;

            // The token is canceled when the method returns; the callbacks of the handlers run on the thread pool, and their
            // exceptions do not matter here.
            _ = _stoppedSource.CancelAsync();
        }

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
            _stoppedSource.Dispose();
            WriteLock.Dispose();
            Slots.Dispose();
        }
    }
}
