using System.Diagnostics;
using Meziantou.Framework.MsQuic;

namespace Meziantou.Framework.WebTransport.Http3;

// The HTTP/3 layer of a QUIC connection, reduced to what WebTransport needs (RFC 9114, draft-ietf-webtrans-http3): the
// control streams and their SETTINGS, the QPACK streams (ignored: the dynamic table has capacity 0), the CONNECT
// requests, and the routing of the WebTransport streams and datagrams to their session.
internal sealed class Http3Connection : IAsyncDisposable
{
    public const int MaxFieldSectionSize = 64 * 1024;

    // The bytes of the frames of unknown types a request or a response can have before its HEADERS frame
    public const int MaxSkippedBytesBeforeHeaders = 64 * 1024;

    // The streams that reference a session this endpoint does not know yet (the CONNECT request is not processed yet)
    private const int MaxBufferedStreams = 32;

    private readonly TaskCompletionSource<Http3Settings> _peerSettings = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _disposeCancellation = new();

    // Usable once _disposeCancellation is disposed
    private readonly CancellationToken _disposeToken;
    private readonly Lock _lock = new();
    private readonly Dictionary<long, WebTransportSession> _sessions = [];
    private readonly Dictionary<long, List<(MsQuicStream Stream, int HeaderLength)>> _bufferedStreams = [];

    // The sessions that ended and the CONNECT requests that did not become sessions: their streams are rejected. Only
    // the most recent ones are kept, so a peer cannot grow the set: the streams of an older one are buffered (and
    // rejected once the buffer is full).
    private const int MaxClosedSessionIds = 1024;

    private readonly HashSet<long> _closedSessionIds = [];
    private readonly Queue<long> _closedSessionIdOrder = new();
    private readonly Action<Http3Connection, MsQuicStream, Http3FrameReader, List<QPackField>>? _onRequest;
    private int _bufferedStreamCount;
    private int _hasPeerControlStream;
    private MsQuicStream? _controlStream;
    private Exception? _closeException;

    // The violation of the peer that made this endpoint close the connection
    private Http3ProtocolException? _protocolException;
    private bool _isGoingAway;

    // DisposeAsync waits for the tasks that handle the inbound streams, which dispose their stream: a stream that is not
    // disposed keeps the native connection open. The count includes 1 for the connection, until DisposeAsync.
    private readonly TaskCompletionSource _inboundStreamHandlersCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _acceptStreamsTask = Task.CompletedTask;
    private int _inboundStreamHandlerCount = 1;
    private readonly int _maxSessions;
    private readonly TimeSpan _requestHeadersTimeout;
    private readonly OutboundStreamOpener _bidirectionalStreams;
    private readonly OutboundStreamOpener _unidirectionalStreams;

    // The responses that refuse a request, until the client receives them or the time to send them elapses
    private readonly HashSet<Task> _pendingResponses = [];

    // Closes the connection when it has no session for _unusedTimeout
    private Timer? _unusedTimer;
    private TimeSpan _unusedTimeout;
    private long _unusedSince;
    private bool _isClosed;
    private readonly TaskCompletionSource _disposeCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    // maxSessions is the number of sessions the peer can open on the connection (SETTINGS_WEBTRANSPORT_MAX_SESSIONS).
    // requestHeadersTimeout is the time the peer has, once it opens a stream, to send the header of the stream and, for a
    // request, its HEADERS frame (Timeout.InfiniteTimeSpan: no limit).
    public Http3Connection(MsQuicConnection connection, Action<Http3Connection, MsQuicStream, Http3FrameReader, List<QPackField>>? onRequest, int maxSessions, TimeSpan requestHeadersTimeout)
    {
        Quic = connection;
        _disposeToken = _disposeCancellation.Token;
        _onRequest = onRequest;
        _maxSessions = maxSessions;
        _requestHeadersTimeout = requestHeadersTimeout;
        _bidirectionalStreams = new OutboundStreamOpener(connection, MsQuicStreamType.Bidirectional);
        _unidirectionalStreams = new OutboundStreamOpener(connection, MsQuicStreamType.Unidirectional);
    }

    public MsQuicConnection Quic { get; }

    public bool IsServer => _onRequest is not null;

    public Task<Http3Settings> PeerSettings => _peerSettings.Task;

    public Http3ProtocolException? ProtocolException
    {
        get
        {
            lock (_lock)
            {
                return _protocolException;
            }
        }
    }

    // The peer sent GOAWAY: it does not accept new requests (RFC 9114, section 5.2)
    public bool IsGoingAway
    {
        get
        {
            lock (_lock)
            {
                return _isGoingAway;
            }
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var controlStream = await Quic.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional, cancellationToken).ConfigureAwait(false);
        bool isDisposed;
        lock (_lock)
        {
            // Otherwise, DisposeAsync does not see the stream
            isDisposed = _disposed != 0;
            if (!isDisposed)
            {
                _controlStream = controlStream;
            }
        }

        if (isDisposed)
        {
            await controlStream.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(GetType().FullName);
        }

        var settings = Http3Settings.EncodeLocalSettings(MaxFieldSectionSize, _maxSessions);
        var buffer = new byte[1 + settings.Length];
        buffer[0] = (byte)Http3StreamType.Control;
        settings.CopyTo(buffer, 1);

        // The control stream stays open for the lifetime of the connection: closing it is a connection error
        await controlStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);

            // The streams that are already there are not handled while the lock is held
            _acceptStreamsTask = Task.Run(AcceptStreamsAsync, CancellationToken.None);
        }

        _ = ReceiveDatagramsAsync();
    }

    // Closes the connection when it has no session for this time, from now. A session is registered as soon as its request
    // is received, so a request that waits for the application counts. The time runs during StartAsync too, which waits for
    // the peer to allow the control stream.
    public void CloseWhenUnused(TimeSpan timeout)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
            return;

        lock (_lock)
        {
            _unusedTimeout = timeout;
            _unusedTimer = new Timer(static state => ((Http3Connection)state!).OnUnusedTimer(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            RestartUnusedTimer();
        }
    }

    // _lock must be held
    private void RestartUnusedTimer()
    {
        if (_unusedTimer is null || _isClosed || _sessions.Count > 0)
            return;

        _unusedSince = Stopwatch.GetTimestamp();
        _unusedTimer.Change(_unusedTimeout, Timeout.InfiniteTimeSpan);
    }

    private void OnUnusedTimer()
    {
        lock (_lock)
        {
            if (_unusedTimer is null || _isClosed || _sessions.Count > 0)
                return;

            // The time started again after the timer elapsed: a session started and ended
            var remaining = _unusedTimeout - Stopwatch.GetElapsedTime(_unusedSince);
            if (remaining > TimeSpan.Zero)
            {
                _unusedTimer.Change((long)Math.Ceiling(remaining.TotalMilliseconds), Timeout.Infinite);
                return;
            }
        }

        _ = CloseAsync(Http3ErrorCode.NoError).AsTask();
    }

    public ValueTask<MsQuicStream> OpenStreamAsync(MsQuicStreamType type, bool waitUntilAvailable, CancellationToken cancellationToken)
        => (type is MsQuicStreamType.Bidirectional ? _bidirectionalStreams : _unidirectionalStreams).OpenAsync(waitUntilAvailable, cancellationToken);

    public void RegisterSession(WebTransportSession session)
    {
        List<(MsQuicStream Stream, int HeaderLength)>? buffered;
        bool isClosed;
        bool isGoingAway;
        lock (_lock)
        {
            isClosed = _isClosed;
            isGoingAway = _isGoingAway;
            if (!isClosed)
            {
                _sessions[session.SessionId] = session;
            }

            if (_bufferedStreams.Remove(session.SessionId, out buffered))
            {
                _bufferedStreamCount -= buffered.Count;
            }
        }

        if (isClosed)
        {
            // OnConnectionClosed did not see the session
            session.OnConnectionClosed(_closeException!);
        }

        if (isGoingAway)
        {
            // Neither did ReadControlStreamAsync
            session.OnDrain();
        }

        if (buffered is not null)
        {
            foreach (var (stream, headerLength) in buffered)
            {
                session.OnIncomingStream(stream, headerLength);
            }
        }
    }

    public void UnregisterSession(WebTransportSession session)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(session.SessionId, out var registered) && ReferenceEquals(registered, session))
            {
                _sessions.Remove(session.SessionId);
                RestartUnusedTimer();
            }
        }

        CloseSessionId(session.SessionId);
    }

    public bool HasSessions
    {
        get
        {
            lock (_lock)
            {
                return _sessions.Count > 0;
            }
        }
    }

    public static async Task WriteHeadersAsync(MsQuicStream stream, IEnumerable<QPackField> fields, bool completeWrites, CancellationToken cancellationToken)
    {
        var frame = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, QPackEncoder.Encode(fields));
        await stream.WriteAsync(frame, completeWrites, cancellationToken).ConfigureAwait(false);
    }

    // Sends the response that refuses a request, and disposes its stream. The caller does not wait for the client, which can
    // withhold the credit the response needs: disposing the stream waits for it, at most its dispose timeout.
    public void SendFinalResponse(MsQuicStream stream, IEnumerable<QPackField> fields)
    {
        // The response is handed to MsQuic before the first wait
        var task = SendFinalResponseAsync(stream, fields);
        lock (_lock)
        {
            if (task.IsCompleted)
                return;

            _pendingResponses.Add(task);
        }

        _ = task.ContinueWith(
            static (completed, state) =>
            {
                var connection = (Http3Connection)state!;
                lock (connection._lock)
                {
                    connection._pendingResponses.Remove(completed);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task SendFinalResponseAsync(MsQuicStream stream, IEnumerable<QPackField> fields)
    {
        var writeTask = WriteHeadersAsync(stream, fields, completeWrites: true, CancellationToken.None);

        // The rest of the request is not needed (RFC 9114, section 4.1)
        stream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.NoError);

        // When the client does not read the response in time, the stream is aborted, which ends the write
        await stream.DisposeAsync().ConfigureAwait(false);
        try
        {
            await writeTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MsQuicException or InvalidOperationException)
        {
            // The client reset the stream or closed the connection
        }
    }

    public Task WaitForPendingResponsesAsync()
    {
        lock (_lock)
        {
            return Task.WhenAll(_pendingResponses);
        }
    }

    // Reads the frames of a request or response up to its HEADERS frame (RFC 9114, section 4.1). A malformed field
    // section is an H3_MESSAGE_ERROR, and too many frames of unknown types before it an H3_EXCESSIVE_LOAD.
    // firstFrameTypeLength is the number of bytes of firstFrameType, which the caller read from the stream.
    public static async Task<List<QPackField>> ReadHeadersAsync(Http3FrameReader reader, long? firstFrameType, int firstFrameTypeLength, CancellationToken cancellationToken)
    {
        // The bytes are counted as the peer encoded them: a variable-length integer can be longer than its shortest encoding
        var start = reader.Consumed - firstFrameTypeLength;
        while (true)
        {
            long type;
            long length;
            if (firstFrameType is { } knownType)
            {
                type = knownType;
                length = await reader.ReadVariableLengthIntegerAsync(cancellationToken).ConfigureAwait(false);
                firstFrameType = null;
            }
            else
            {
                var header = await reader.ReadFrameHeaderAsync(cancellationToken).ConfigureAwait(false);
                if (header is null)
                    throw new Http3ProtocolException(Http3ErrorCode.RequestIncomplete, "The stream ended before the HEADERS frame.");

                (type, length) = header.Value;
            }

            switch (type)
            {
                case Http3FrameType.Headers:
                    var payload = await reader.ReadPayloadAsync(length, MaxFieldSectionSize, cancellationToken).ConfigureAwait(false);
                    var fields = QPackDecoder.Decode(payload, MaxFieldSectionSize);
                    HttpFieldValidation.ValidateReceivedFields(fields);
                    return fields;

                case Http3FrameType.Data:
                case Http3FrameType.Settings:
                case Http3FrameType.GoAway:
                case Http3FrameType.MaxPushId:
                case Http3FrameType.CancelPush:
                case Http3FrameType.PushPromise:
                    throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, $"Unexpected frame 0x{type:X} before the HEADERS frame.");

                default:
                    if (Http3FrameType.IsReservedHttp2Type(type))
                        throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, $"Unexpected frame 0x{type:X}.");

                    // Unknown frame types are ignored (RFC 9114, section 9), up to a limit: the frame headers count, so
                    // that empty frames do too
                    if (reader.Consumed - start + length > MaxSkippedBytesBeforeHeaders)
                        throw new Http3ProtocolException(Http3ErrorCode.ExcessiveLoad, "Too many unknown frames before the HEADERS frame.");

                    await reader.SkipAsync(length, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    public async ValueTask CloseAsync(long errorCode)
    {
        try
        {
            await Quic.CloseAsync(errorCode).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void CloseOnProtocolError(Http3ProtocolException exception)
    {
        lock (_lock)
        {
            // Once the connection is closed, its reason is known
            if (!_isClosed)
            {
                _protocolException ??= exception;
            }
        }

        _ = CloseAsync(exception.ErrorCode).AsTask();
    }

    private async Task AcceptStreamsAsync()
    {
        try
        {
            while (true)
            {
                var stream = await Quic.AcceptInboundStreamAsync(_disposeToken).ConfigureAwait(false);
                Interlocked.Increment(ref _inboundStreamHandlerCount);
                _ = HandleInboundStreamAsync(stream);
            }
        }
        catch (Exception ex) when (ex is MsQuicException or OperationCanceledException or ObjectDisposedException)
        {
            OnConnectionClosed(ex);
        }
    }

    private void ReleaseInboundStreamHandler()
    {
        if (Interlocked.Decrement(ref _inboundStreamHandlerCount) == 0)
        {
            _inboundStreamHandlersCompleted.TrySetResult();
        }
    }

    // Ends the sessions before the connection closes
    public void TerminateSessions(Exception exception)
    {
        WebTransportSession[] sessions;
        lock (_lock)
        {
            sessions = [.. _sessions.Values];
        }

        foreach (var session in sessions)
        {
            session.TerminateWithConnection(exception);
        }
    }

    private void OnConnectionClosed(Exception exception)
    {
        WebTransportSession[] sessions;
        List<MsQuicStream> buffered = [];
        lock (_lock)
        {
            // When the peer violated the protocol, the connection reports that it was closed locally
            _closeException ??= _protocolException ?? exception;
            exception = _closeException;
            _isClosed = true;
            sessions = [.. _sessions.Values];
            foreach (var list in _bufferedStreams.Values)
            {
                buffered.AddRange(list.Select(item => item.Stream));
            }

            _bufferedStreams.Clear();
            _bufferedStreamCount = 0;
        }

        _peerSettings.TrySetException(exception is Http3ProtocolException
            ? new WebTransportException(WebTransportError.ProtocolError, exception.Message, exception)
            : new WebTransportException(WebTransportError.ConnectionFailed, "The connection was closed before the server sent its SETTINGS.", exception));
        _ = _peerSettings.Task.Exception;

        foreach (var session in sessions)
        {
            session.OnConnectionClosed(exception);
        }

        foreach (var stream in buffered)
        {
            _ = stream.DisposeAsync().AsTask();
        }
    }

    private async Task HandleInboundStreamAsync(MsQuicStream stream)
    {
        var cancellationToken = _disposeToken;
        var keepStream = false;

        // A request that did not reach _onRequest
        var isUnansweredRequest = IsServer && stream.Type is MsQuicStreamType.Bidirectional;

        // The control stream and the QPACK streams last as long as the connection (RFC 9114, section 6.2.1; RFC 9204, section 4.2)
        var isCriticalStream = false;

        // On the server, the client has a limited time to send the header of the stream and, for a request, its HEADERS
        // frame: a stream that does not identify itself does not hold its resources longer
        using var headerCancellation = IsServer && _requestHeadersTimeout != Timeout.InfiniteTimeSpan ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        headerCancellation?.CancelAfter(_requestHeadersTimeout);
        var headerCancellationToken = headerCancellation?.Token ?? cancellationToken;
        try
        {
            var first = await VariableLengthInteger.ReadAsync(stream, headerCancellationToken).ConfigureAwait(false);
            if (first is not { } type)
                return;

            // The bytes read so far are the type, which can be longer than its shortest encoding
            var typeLength = (int)stream.BytesRead;
            if (stream.Type is MsQuicStreamType.Unidirectional)
            {
                switch (type)
                {
                    case Http3StreamType.Control:
                        if (Interlocked.Exchange(ref _hasPeerControlStream, 1) == 1)
                            throw new Http3ProtocolException(Http3ErrorCode.StreamCreationError, "The peer opened a second control stream.");

                        isCriticalStream = true;

                        // The stream is identified: the header timeout no longer applies
                        headerCancellation?.Dispose();
                        await ReadControlStreamAsync(stream, cancellationToken).ConfigureAwait(false);
                        return;

                    case Http3StreamType.QPackEncoder:
                    case Http3StreamType.QPackDecoder:
                        // The dynamic table has capacity 0: the instructions of these streams are ignored, but the
                        // streams are critical, so they are read until the connection ends
                        isCriticalStream = true;
                        headerCancellation?.Dispose();
                        await stream.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
                        throw new Http3ProtocolException(Http3ErrorCode.ClosedCriticalStream, "The peer closed a QPACK stream.");

                    case Http3StreamType.WebTransport:
                        {
                            var sessionId = await ReadSessionIdAsync(stream, headerCancellationToken).ConfigureAwait(false);
                            keepStream = RouteStream(sessionId, stream, (int)stream.BytesRead);
                            return;
                        }

                    case Http3StreamType.Push:
                        // This endpoint never sends MAX_PUSH_ID, so the server cannot push (RFC 9114, section 4.6)
                        throw new Http3ProtocolException(IsServer ? Http3ErrorCode.StreamCreationError : Http3ErrorCode.IdError, "Unexpected push stream.");

                    default:
                        // Unknown stream types are ignored (RFC 9114, section 6.2)
                        stream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.StreamCreationError);
                        return;
                }
            }

            if (type == Http3FrameType.WebTransportStream)
            {
                isUnansweredRequest = false;
                var sessionId = await ReadSessionIdAsync(stream, headerCancellationToken).ConfigureAwait(false);
                keepStream = RouteStream(sessionId, stream, (int)stream.BytesRead);
                return;
            }

            if (!IsServer)
                throw new Http3ProtocolException(Http3ErrorCode.StreamCreationError, "The server opened a bidirectional stream that is not a WebTransport stream.");

            // A request stream: the first integer is the type of its first frame
            var reader = new Http3FrameReader(stream);
            List<QPackField> fields;
            try
            {
                fields = await ReadHeadersAsync(reader, type, typeLength, headerCancellationToken).ConfigureAwait(false);
            }
            catch (Http3ProtocolException ex) when (ex.ErrorCode is Http3ErrorCode.RequestIncomplete or Http3ErrorCode.MessageError or Http3ErrorCode.ExcessiveLoad)
            {
                stream.Abort(MsQuicAbortDirection.Both, ex.ErrorCode);
                return;
            }

            isUnansweredRequest = false;
            keepStream = true;
            _onRequest!(this, stream, reader, fields);
        }
        catch (Http3ProtocolException ex)
        {
            CloseOnProtocolError(ex);
        }
        catch (MsQuicException ex) when (isCriticalStream && ex.Error is MsQuicError.StreamAborted)
        {
            // The peer reset the stream. The end of the connection has other errors.
            CloseOnProtocolError(new Http3ProtocolException(Http3ErrorCode.ClosedCriticalStream, "The peer reset its control stream or a QPACK stream."));
        }
        catch (OperationCanceledException) when (headerCancellation is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            // The header of the stream did not arrive in time: the request is rejected without being processed
            if (stream.Type is MsQuicStreamType.Bidirectional)
            {
                stream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.RequestRejected);
            }
            else
            {
                stream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.RequestRejected);
            }
        }
        catch (Exception ex) when (ex is MsQuicException or OperationCanceledException or ObjectDisposedException or EndOfStreamException)
        {
            // The stream or the connection was closed
        }
        finally
        {
            if (isUnansweredRequest)
            {
                // The request ended before its headers, for any reason: it will never have a session
                CloseSessionId(stream.Id);
            }

            try
            {
                if (!keepStream)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                ReleaseInboundStreamHandler();
            }
        }
    }

    private static async Task<long> ReadSessionIdAsync(MsQuicStream stream, CancellationToken cancellationToken)
    {
        var sessionId = await VariableLengthInteger.ReadAsync(stream, cancellationToken).ConfigureAwait(false)
            ?? throw new Http3ProtocolException(Http3ErrorCode.FrameError, "The WebTransport stream ends before its session identifier.");

        // The session identifier is the identifier of a client-initiated bidirectional stream (the CONNECT stream)
        if ((sessionId & 0x3) != 0)
            throw new Http3ProtocolException(Http3ErrorCode.IdError, "Invalid WebTransport session identifier.");

        return sessionId;
    }

    // Returns false when the stream was rejected (it is then disposed by the caller)
    private bool RouteStream(long sessionId, MsQuicStream stream, int headerLength)
    {
        WebTransportSession? session;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out session))
            {
                if (_isClosed || _closedSessionIds.Contains(sessionId))
                {
                    stream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.WebTransportSessionGone);
                    return false;
                }

                if (_bufferedStreamCount >= MaxBufferedStreams)
                {
                    stream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.WebTransportBufferedStreamRejected);
                    return false;
                }

                if (!_bufferedStreams.TryGetValue(sessionId, out var list))
                {
                    list = [];
                    _bufferedStreams.Add(sessionId, list);
                }

                list.Add((stream, headerLength));
                _bufferedStreamCount++;
                return true;
            }
        }

        session.OnIncomingStream(stream, headerLength);
        return true;
    }

    // The session identifier has no session anymore (the session ended), or will never have one (its CONNECT request was
    // rejected or malformed): the streams buffered for it, and the ones that arrive later, are reset with WT_SESSION_GONE
    public void CloseSessionId(long sessionId)
    {
        List<(MsQuicStream Stream, int HeaderLength)>? buffered;
        lock (_lock)
        {
            if (_closedSessionIds.Add(sessionId))
            {
                _closedSessionIdOrder.Enqueue(sessionId);
                if (_closedSessionIdOrder.Count > MaxClosedSessionIds)
                {
                    _closedSessionIds.Remove(_closedSessionIdOrder.Dequeue());
                }
            }

            if (_bufferedStreams.Remove(sessionId, out buffered))
            {
                _bufferedStreamCount -= buffered.Count;
            }
        }

        if (buffered is not null)
        {
            foreach (var (stream, _) in buffered)
            {
                stream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.WebTransportSessionGone);
                _ = stream.DisposeAsync().AsTask();
            }
        }
    }

    // The identifier of the first request the server does not process, or of the first push the client does not accept
    // (RFC 9114, section 7.2.6)
    internal static long DecodeGoAway(ReadOnlySpan<byte> payload, bool isServer)
    {
        if (!VariableLengthInteger.TryRead(payload, out var id, out var idLength) || idLength != payload.Length)
            throw new Http3ProtocolException(Http3ErrorCode.FrameError, "Invalid GOAWAY frame.");

        // The requests are client-initiated bidirectional streams
        if (!isServer && (id & 0x3) != 0)
            throw new Http3ProtocolException(Http3ErrorCode.IdError, "The identifier of the GOAWAY frame is not a request.");

        return id;
    }

    private async Task ReadControlStreamAsync(MsQuicStream stream, CancellationToken cancellationToken)
    {
        var reader = new Http3FrameReader(stream);
        var first = true;
        while (true)
        {
            var header = await reader.ReadFrameHeaderAsync(cancellationToken).ConfigureAwait(false);
            if (header is null)
                throw new Http3ProtocolException(Http3ErrorCode.ClosedCriticalStream, "The peer closed its control stream.");

            var (type, length) = header.Value;
            if (first)
            {
                if (type != Http3FrameType.Settings)
                    throw new Http3ProtocolException(Http3ErrorCode.MissingSettings, "The first frame of the control stream is not SETTINGS.");

                var payload = await reader.ReadPayloadAsync(length, MaxFieldSectionSize, cancellationToken).ConfigureAwait(false);
                _peerSettings.TrySetResult(Http3Settings.Parse(payload));
                first = false;
                continue;
            }

            switch (type)
            {
                case Http3FrameType.GoAway:
                    {
                        var payload = await reader.ReadPayloadAsync(length, 8, cancellationToken).ConfigureAwait(false);
                        var firstRejectedId = DecodeGoAway(payload, IsServer);
                        WebTransportSession[] sessions;
                        lock (_lock)
                        {
                            _isGoingAway = true;
                            sessions = [.. _sessions.Values];
                        }

                        foreach (var session in sessions)
                        {
                            session.OnGoAway(firstRejectedId);
                        }

                        break;
                    }

                case Http3FrameType.Data:
                case Http3FrameType.Headers:
                case Http3FrameType.PushPromise:
                case Http3FrameType.Settings:
                case Http3FrameType.WebTransportStream:
                    throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, $"Unexpected frame 0x{type:X} on the control stream.");

                default:
                    if (Http3FrameType.IsReservedHttp2Type(type))
                        throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, $"Unexpected frame 0x{type:X} on the control stream.");

                    await reader.SkipAsync(length, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    private async Task ReceiveDatagramsAsync()
    {
        try
        {
            while (true)
            {
                var datagram = await Quic.ReceiveDatagramAsync(_disposeToken).ConfigureAwait(false);

                // An HTTP datagram starts with the quarter stream identifier of its request (RFC 9297, section 2.1)
                if (!VariableLengthInteger.TryRead(datagram, out var quarterStreamId, out var length) || quarterStreamId > VariableLengthInteger.MaxValue / 4)
                {
                    CloseOnProtocolError(new Http3ProtocolException(Http3ErrorCode.DatagramError, "Invalid HTTP datagram."));
                    return;
                }

                WebTransportSession? session;
                lock (_lock)
                {
                    _sessions.TryGetValue(quarterStreamId * 4, out session);
                }

                // A datagram of an unknown session is dropped
                session?.OnDatagram(datagram.AsMemory(length));
            }
        }
        catch (Exception ex) when (ex is MsQuicException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            await _disposeCompleted.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            // StartAsync does not set these fields anymore
            MsQuicStream? controlStream;
            Task acceptStreamsTask;
            lock (_lock)
            {
                _unusedTimer?.Dispose();
                _unusedTimer = null;
                controlStream = _controlStream;
                acceptStreamsTask = _acceptStreamsTask;
            }

            await _disposeCancellation.CancelAsync().ConfigureAwait(false);
            await Quic.DisposeAsync().ConfigureAwait(false);
            await acceptStreamsTask.ConfigureAwait(false);
            ReleaseInboundStreamHandler();
            await _inboundStreamHandlersCompleted.Task.ConfigureAwait(false);
            await _bidirectionalStreams.ReleaseAsync().ConfigureAwait(false);
            await _unidirectionalStreams.ReleaseAsync().ConfigureAwait(false);
            if (controlStream is not null)
            {
                await controlStream.DisposeAsync().ConfigureAwait(false);
            }

            OnConnectionClosed(new ObjectDisposedException(nameof(Http3Connection)));
            _disposeCancellation.Dispose();
        }
        finally
        {
            _disposeCompleted.TrySetResult();
        }
    }
}
