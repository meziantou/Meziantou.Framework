using System.Net;
using System.Net.Security;
using Meziantou.Framework.MsQuic;
using Meziantou.Framework.WebTransport.Http3;

namespace Meziantou.Framework.WebTransport;

/// <summary>Listens for WebTransport sessions over HTTP/3.</summary>
/// <remarks>
/// The listener accepts the QUIC connections and their WebTransport CONNECT requests. The other requests are answered
/// with a 501 response. A connection can carry several sessions.
/// </remarks>
public sealed class WebTransportListener : IAsyncDisposable
{
    // The time the clients have to receive the pending responses when the listener is disposed
    private static readonly TimeSpan PendingResponsesTimeout = TimeSpan.FromSeconds(1);

    // The time the disposal waits for the connections to close, pending responses included
    private static readonly TimeSpan CloseConnectionsTimeout = TimeSpan.FromSeconds(5);

    private readonly MsQuicListener _listener;
    private readonly WebTransportListenerOptions _options;
    private readonly int? _maxConnections;
    private readonly TimeSpan _requestHeadersTimeout;
    private readonly TimeSpan _unusedConnectionTimeout;
    private readonly int _maxPendingRequests;

    // The requests the application did not accept yet. A request the client abandons leaves the list. The count of the
    // semaphore, plus the callers of AcceptAsync that are about to take a request, is the length of the list.
    private readonly LinkedList<WebTransportSessionRequest> _requests = [];
#pragma warning disable CA2213 // Disposable fields should be disposed: a request can end while the listener is disposed, and the semaphore holds no resource
    private readonly SemaphoreSlim _availableRequests = new(0);
#pragma warning restore CA2213
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly Lock _lock = new();
    private readonly List<Http3Connection> _connections = [];
    private int _disposed;

    private WebTransportListener(MsQuicListener listener, WebTransportListenerOptions options)
    {
        _listener = listener;
        _options = options;
        _maxConnections = options.MaxConnections;
        _requestHeadersTimeout = options.RequestHeadersTimeout;
        _unusedConnectionTimeout = options.UnusedConnectionTimeout;
        _maxPendingRequests = options.MaxPendingSessionRequests;
        _ = AcceptConnectionsAsync();
    }

    /// <summary>Gets the address the listener listens on.</summary>
    public IPEndPoint LocalEndPoint => _listener.LocalEndPoint;

    /// <summary>Starts listening.</summary>
    /// <exception cref="PlatformNotSupportedException">MsQuic is not available.</exception>
    public static async ValueTask<WebTransportListener> ListenAsync(WebTransportListenerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.ServerCertificate is null)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.ServerCertificate)} is required.", nameof(options));

        if (options.MaxPendingSessionRequests < 1)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.MaxPendingSessionRequests)} must be at least 1.", nameof(options));

        if (options.MaxConnections < 1)
            throw new ArgumentException($"{nameof(WebTransportListenerOptions.MaxConnections)} must be at least 1.", nameof(options));

        OptionValidation.ValidateTimeout(options.RequestHeadersTimeout, nameof(WebTransportListenerOptions.RequestHeadersTimeout), nameof(options));
        OptionValidation.ValidateTimeout(options.UnusedConnectionTimeout, nameof(WebTransportListenerOptions.UnusedConnectionTimeout), nameof(options));
        OptionValidation.ValidateMaxIncomingStreams(options.MaxIncomingStreams, nameof(options));
        OptionValidation.ValidateMaxStreamReceiveBufferSize(options.MaxStreamReceiveBufferSize, nameof(options));
        OptionValidation.ValidateMaxConnectionReceiveBufferSize(options.MaxConnectionReceiveBufferSize, nameof(options));
        OptionValidation.ValidateIdleTimeout(options.IdleTimeout, nameof(options));

        var connectionOptions = CreateConnectionOptions(options);
        var listenerOptions = new MsQuicListenerOptions
        {
            ListenEndPoint = options.ListenEndPoint,
            ConnectionOptionsCallback = (_, _) => ValueTask.FromResult(connectionOptions),
        };
        listenerOptions.ApplicationProtocols.Add(SslApplicationProtocol.Http3);
        var listener = await MsQuicListener.ListenAsync(listenerOptions, cancellationToken).ConfigureAwait(false);
        return new WebTransportListener(listener, options);
    }

    internal static MsQuicServerConnectionOptions CreateConnectionOptions(WebTransportListenerOptions options) => new()
    {
        EnableDatagrams = true,
        MaxInboundBidirectionalStreams = options.MaxIncomingStreams,
        MaxInboundUnidirectionalStreams = Math.Min(ushort.MaxValue, options.MaxIncomingStreams + 3),
        MaxStreamReceiveBufferSize = options.MaxStreamReceiveBufferSize,
        MaxConnectionReceiveBufferSize = options.MaxConnectionReceiveBufferSize,
        IdleTimeout = options.IdleTimeout,
        CongestionControlAlgorithm = options.CongestionControlAlgorithm,
        ReceivedDatagramQueueCapacity = Math.Max(options.ReceivedDatagramQueueCapacity, 1),
        DefaultCloseErrorCode = Http3ErrorCode.NoError,
        DefaultStreamErrorCode = Http3ErrorCode.DefaultStreamError,
        ServerAuthenticationOptions = new SslServerAuthenticationOptions
        {
            ServerCertificate = options.ServerCertificate,
            ApplicationProtocols = [SslApplicationProtocol.Http3],
        },
    };

    /// <summary>Waits for the next WebTransport CONNECT request. The requests their client abandoned are skipped.</summary>
    /// <exception cref="ObjectDisposedException">The listener is disposed.</exception>
    public async ValueTask<WebTransportSessionRequest> AcceptAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCancellation.Token);
        while (true)
        {
            try
            {
                await _availableRequests.WaitAsync(cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(GetType().FullName, ex);
            }

            if (TryDequeueRequest() is { } request)
                return request;
        }
    }

    // Returns null when the request that was available ended
    private WebTransportSessionRequest? TryDequeueRequest()
    {
        lock (_lock)
        {
            if (_requests.First is not { } node)
                return null;

            _requests.Remove(node);
            return node.Value.IsEnded ? null : node.Value;
        }
    }

    // Returns false when the queue is full
    private bool TryEnqueueRequest(WebTransportSessionRequest request, Http3FrameReader reader)
    {
        lock (_lock)
        {
            if (_disposed != 0 || _requests.Count >= _maxPendingRequests)
                return false;

            // Before the application can accept the request, which reads the stream
            var endOfStream = reader.ReadAheadAsync();
            var node = _requests.AddLast(request);
            _availableRequests.Release();
            _ = RemoveAbandonedRequestAsync(node, endOfStream);
        }

        return true;
    }

    private async Task RemoveAbandonedRequestAsync(LinkedListNode<WebTransportSessionRequest> node, Task<bool> endOfStream)
    {
        await Task.Yield();
        if (!await node.Value.WaitForAbandonmentAsync(endOfStream).ConfigureAwait(false))
            return;

        lock (_lock)
        {
            if (node.List is null)
                return;

            _requests.Remove(node);

            // When the count is 0, a caller of AcceptAsync is about to find that the request is not there anymore
            _availableRequests.Wait(0, CancellationToken.None);
        }
    }

    private async Task AcceptConnectionsAsync()
    {
        try
        {
            while (true)
            {
                var quic = await _listener.AcceptConnectionAsync(_disposeCancellation.Token).ConfigureAwait(false);
                _ = StartConnectionAsync(quic);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task StartConnectionAsync(MsQuicConnection quic)
    {
        // Each session is a request stream: the limit of the bidirectional streams bounds the sessions of a connection
        var connection = new Http3Connection(quic, OnRequest, _options.MaxIncomingStreams, _requestHeadersTimeout);
        bool accepted;
        lock (_lock)
        {
            accepted = _disposed == 0 && (_maxConnections is not { } maxConnections || _connections.Count < maxConnections);
            if (accepted)
            {
                _connections.Add(connection);
            }
        }

        if (!accepted)
        {
            // The listener is disposed, or it has as many connections as it keeps open
            await connection.CloseAsync(_disposed != 0 ? Http3ErrorCode.NoError : Http3ErrorCode.ExcessiveLoad).ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            connection.CloseWhenUnused(_unusedConnectionTimeout);
            await connection.StartAsync(_disposeCancellation.Token).ConfigureAwait(false);
            await quic.Closed.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MsQuicException or OperationCanceledException or ObjectDisposedException)
        {
        }

        lock (_lock)
        {
            _connections.Remove(connection);
        }

        await connection.DisposeAsync().ConfigureAwait(false);
    }

    private void OnRequest(Http3Connection connection, MsQuicStream stream, Http3FrameReader reader, List<QPackField> fields)
    {
        _ = HandleRequestAsync(connection, stream, reader, fields);
    }

    private async Task HandleRequestAsync(Http3Connection connection, MsQuicStream stream, Http3FrameReader reader, List<QPackField> fields)
    {
        string? method = null;
        string? protocol = null;
        string? scheme = null;
        string? authority = null;
        string? path = null;
        var headers = new List<KeyValuePair<string, string>>();
        var valid = true;
        var pseudoHeadersEnded = false;
        foreach (var field in fields)
        {
            // The names and values are valid (Http3Connection.ReadHeadersAsync checks them), and the pseudo-headers come first
            // (RFC 9114, section 4.3)
            if (field.Name is [':', ..])
            {
                if (pseudoHeadersEnded)
                {
                    valid = false;
                    break;
                }

                switch (field.Name)
                {
                    case ":method" when method is null:
                        method = field.Value;
                        break;
                    case ":protocol" when protocol is null:
                        protocol = field.Value;
                        break;
                    case ":scheme" when scheme is null:
                        scheme = field.Value;
                        break;
                    case ":authority" when authority is null:
                        authority = field.Value;
                        break;
                    case ":path" when path is null:
                        path = field.Value;
                        break;
                    default:
                        valid = false;
                        break;
                }
            }
            else
            {
                pseudoHeadersEnded = true;
                headers.Add(KeyValuePair.Create(field.Name, field.Value));
            }
        }

        try
        {
            // A request that does not open a session (malformed, or not WebTransport): the streams that reference it are rejected
            if (!valid || method is null)
            {
                connection.CloseSessionId(stream.Id);
                stream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.MessageError);
                await stream.DisposeAsync().ConfigureAwait(false);
                return;
            }

            if (method != "CONNECT" || protocol != "webtransport" || scheme != "https" || string.IsNullOrEmpty(authority) || string.IsNullOrEmpty(path))
            {
                // The listener only serves WebTransport
                connection.CloseSessionId(stream.Id);
                var status = method == "CONNECT" && protocol is not null && protocol != "webtransport" ? "501" : method == "CONNECT" && protocol == "webtransport" ? "400" : "501";
                connection.SendFinalResponse(stream, [new(":status", status)]);
                return;
            }
        }
        catch (Exception ex) when (ex is MsQuicException or OperationCanceledException or ObjectDisposedException)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            return;
        }

        var protocolsHeader = headers.FirstOrDefault(header => header.Key == "wt-available-protocols").Value;
        var protocols = protocolsHeader is null ? [] : StructuredFieldStrings.ParseList(protocolsHeader) ?? [];
        var session = new WebTransportSession(connection, stream, reader, _options.ReceivedDatagramQueueCapacity, ownsConnection: false);
        connection.RegisterSession(session);
        var request = new WebTransportSessionRequest(session, stream, headers, authority, path, protocols, connection.Quic.RemoteEndPoint);
        if (!TryEnqueueRequest(request, reader))
        {
            await request.RejectAsync(503).ConfigureAwait(false);
        }
    }

    /// <summary>Stops listening and closes the connections.</summary>
    /// <remarks>
    /// The sessions end immediately, and the requests the application did not accept are rejected. The method waits at most one
    /// second for the clients to receive the responses, and at most 5 seconds in total for the connections to close, whatever
    /// their number: past this time, they finish closing in the background.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // No connection and no request is added once _disposed is set
        Http3Connection[] connections;
        WebTransportSessionRequest[] requests;
        lock (_lock)
        {
            connections = [.. _connections];
            _connections.Clear();
            requests = [.. _requests];
            _requests.Clear();
        }

        foreach (var request in requests)
        {
            await request.RejectAsync(503).ConfigureAwait(false);
        }

        foreach (var connection in connections)
        {
            connection.TerminateSessions(new ObjectDisposedException(GetType().FullName));
        }

        await _disposeCancellation.CancelAsync().ConfigureAwait(false);

        // A client that does not answer delays the end of its connection, so the connections close at the same time
        var closeTasks = connections.Select(CloseConnectionAsync).Append(_listener.DisposeAsync().AsTask());
        try
        {
            await Task.WhenAll(closeTasks).WaitAsync(CloseConnectionsTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        _disposeCancellation.Dispose();
    }

    private static async Task CloseConnectionAsync(Http3Connection connection)
    {
        // Closing a connection drops the responses that are not sent yet
        try
        {
            await connection.WaitForPendingResponsesAsync().WaitAsync(PendingResponsesTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        await connection.CloseAsync(Http3ErrorCode.NoError).ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
    }
}
