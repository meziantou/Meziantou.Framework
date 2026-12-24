using System.Buffers.Binary;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds.Protocol;

/// <summary>
/// Demultiplexes the Session Multiplexing Protocol ([MC-SMP]) that clients use for Multiple Active Result Sets (MARS):
/// after the login, every TDS packet travels in an SMP DATA packet that names its session, and each session is a TDS
/// connection of its own.
/// </summary>
[SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Transport streams are owned and disposed by the caller.")]
internal sealed class TdsSmpConnection : IDisposable
{
    private const byte PreLoginMarsOption = 0x04;
    private const byte PreLoginTerminator = 0xFF;
    private const byte Smid = 0x53;
    private const int HeaderLength = 16;

    /// <summary>The largest SMP payload: one TDS packet, whose length is a 16-bit value.</summary>
    private const int MaxDataLength = ushort.MaxValue;

    /// <summary>The number of DATA packets a peer may send before it has to wait for an acknowledgment. SqlClient uses the same value.</summary>
    private const uint InitialWindow = 4;

    /// <summary>
    /// The number of FIN and ACK packets that can wait to be sent when the client opens a session. A client that opens and closes
    /// sessions without reading would make the server buffer them otherwise.
    /// </summary>
    private const int MaxControlPackets = 64;

    /// <summary>The window growth after which an ACK packet is sent, so the client does not wait for the next response to send more data.</summary>
    private const uint AckThreshold = 2;

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly ILogger _logger;
    private readonly Func<Stream, CancellationToken, CancellationToken, CancellationToken, Task> _sessionHandler;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// The sessions whose FIN or ACK packet is not sent yet, in order. The code that reads the packets of the client adds to
    /// it instead of waiting for <see cref="_writeLock"/>: a session holds the lock while it sends a packet, which waits for
    /// the client to read. The owner of the lock sends them.
    /// </summary>
    private readonly Queue<(Session Session, SmpFlags Flags)> _controlPackets = [];
    private readonly Lock _controlPacketsLock = new();
    private readonly Lock _sessionsLock = new();
    private readonly Dictionary<ushort, Session> _sessions = [];

    /// <summary>The tasks of the sessions that did not complete yet, accessed under <see cref="_sessionsLock"/>.</summary>
    private readonly HashSet<Task> _sessionTasks = [];
    private readonly int _maxSessions;
    private readonly Func<CancellationToken, Task> _beforeSessionOpenedAsync;
    private readonly Action<Task> _onSessionClosedByClient;

    /// <summary>Cancels the packets being written. A session shares the connection, so it can only cancel its own waits.</summary>
    private CancellationToken _connectionCancellationToken;

    /// <summary>Initializes a new instance of the <see cref="TdsSmpConnection"/> class.</summary>
    /// <param name="input">The stream to read the packets from.</param>
    /// <param name="output">The stream to write the packets to.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="maxSessions">The number of sessions that the client can open at the same time.</param>
    /// <param name="beforeSessionOpenedAsync">Called before a session is opened. The connection does not read other packets until it completes.</param>
    /// <param name="onSessionClosedByClient">
    /// Called when the client closes a session, before the next packet is read, with the task of the session: the session
    /// notices that it is closed, and stops its request, later.
    /// </param>
    /// <param name="sessionHandler">
    /// Runs a session. The first token ends it at once, and the second one is canceled when the client closes the session. The
    /// stream of the session also ends when the client stops sending on the connection, but it can still read the responses: the
    /// third token is canceled then, even when the session did not read the whole stream.
    /// </param>
    public TdsSmpConnection(Stream input, Stream output, ILogger logger, int maxSessions, Func<CancellationToken, Task> beforeSessionOpenedAsync, Action<Task> onSessionClosedByClient, Func<Stream, CancellationToken, CancellationToken, CancellationToken, Task> sessionHandler)
    {
        _input = input;
        _output = output;
        _logger = logger;
        _maxSessions = maxSessions;
        _beforeSessionOpenedAsync = beforeSessionOpenedAsync;
        _onSessionClosedByClient = onSessionClosedByClient;
        _sessionHandler = sessionHandler;
    }

    [Flags]
    private enum SmpFlags : byte
    {
        Syn = 0x01,
        Ack = 0x02,
        Fin = 0x04,
        Data = 0x08,
    }

    public void Dispose()
    {
        _writeLock.Dispose();
    }

    /// <summary>Gets a value indicating whether the PRELOGIN request asks for MARS, which makes the client switch to SMP after the login.</summary>
    public static bool IsMarsRequested(ReadOnlySpan<byte> preLoginPayload)
    {
        var position = 0;
        while (position + 5 <= preLoginPayload.Length && preLoginPayload[position] != PreLoginTerminator)
        {
            var option = preLoginPayload[position];
            var offset = BinaryPrimitives.ReadUInt16BigEndian(preLoginPayload.Slice(position + 1, 2));
            var length = BinaryPrimitives.ReadUInt16BigEndian(preLoginPayload.Slice(position + 3, 2));
            if (option == PreLoginMarsOption)
            {
                return length >= 1 && offset < preLoginPayload.Length && preLoginPayload[offset] != 0;
            }

            position += 5;
        }

        return false;
    }

    /// <summary>Reads SMP packets until the client closes the connection, and runs the session handler for each session.</summary>
    /// <param name="cancellationToken">A token that closes the connection at once.</param>
    /// <param name="inputClosedToken">
    /// A token that is canceled when the client stops sending, possibly before the packets it sent are read. It replaces the end
    /// of the input while the connection waits before it opens a session.
    /// </param>
    /// <param name="stopToken">
    /// A token that closes the connection once its sessions complete. The session handler is expected to end the sessions that
    /// wait for a request.
    /// </param>
    public async Task RunAsync(CancellationToken cancellationToken, CancellationToken inputClosedToken = default, CancellationToken stopToken = default)
    {
        var sessionsCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _connectionCancellationToken = sessionsCancellation.Token;
        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stopTask = StopAsync(readCancellation, stopToken);
        try
        {
            try
            {
                await ReadPacketsAsync(sessionsCancellation.Token, inputClosedToken, readCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
            }

            // The client does not send anything anymore, but it may still read the responses: the sessions complete, unless the
            // connection is closed
            Session[] remainingSessions;
            lock (_sessionsLock)
            {
                remainingSessions = [.. _sessions.Values];
            }

            foreach (var session in remainingSessions)
            {
                session.OnInputCompleted();
            }

            await WaitForSessionsAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Session[] remainingSessions;
            lock (_sessionsLock)
            {
                remainingSessions = [.. _sessions.Values];
                _sessions.Clear();
            }

            // The token first: a session must see that the whole connection is closing, not only the session. It is canceled when
            // the method returns, before its callbacks complete.
            var sessionsCancellationTask = CancelAsync(sessionsCancellation);
            foreach (var session in remainingSessions)
            {
                session.OnFinReceived();
            }

            await sessionsCancellationTask.ConfigureAwait(false);
            await CancelAsync(readCancellation).ConfigureAwait(false);
            await WaitForSessionsAsync().ConfigureAwait(false);
            await stopTask.ConfigureAwait(false);

            // The stream must not be closed while it is used to send the FIN and ACK packets. None is sent anymore, as the
            // token is canceled.
            await _writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            _writeLock.Release();
            sessionsCancellation.Dispose();
        }
    }

    /// <summary>Stops reading once the server is stopping and the sessions completed.</summary>
    private async Task StopAsync(CancellationTokenSource readCancellation, CancellationToken stopToken)
    {
        if (!stopToken.CanBeCanceled)
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stopToken, readCancellation.Token);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (readCancellation.IsCancellationRequested)
        {
            return;
        }

        await WaitForSessionsAsync().ConfigureAwait(false);

        // The client must know that the sessions are closed before the connection is
        try
        {
            await SendControlPacketsAsync(readCancellation.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }

        await CancelAsync(readCancellation).ConfigureAwait(false);
    }

    private async Task CancelAsync(CancellationTokenSource cancellationTokenSource)
    {
        try
        {
            await cancellationTokenSource.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The connection must still wait for the sessions
            _logger.LogError(ex, "Unhandled exception in a cancellation callback of a MARS connection");
        }
    }

    /// <summary>Waits until no session is running. It does not throw: <see cref="TrackSessionTask"/> logs the exceptions of the sessions.</summary>
    private async Task WaitForSessionsAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_sessionsLock)
            {
                tasks = [.. _sessionTasks.Where(task => !task.IsCompleted)];
            }

            if (tasks.Length == 0)
            {
                return;
            }

            await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ReadPacketsAsync(CancellationToken sessionsCancellationToken, CancellationToken inputClosedToken, CancellationToken cancellationToken)
    {
        using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, inputClosedToken);
        var header = new byte[HeaderLength];
        while (await TryReadExactlyAsync(_input, header, cancellationToken).ConfigureAwait(false))
        {
            if (header[0] != Smid)
            {
                throw new InvalidDataException("Invalid SMP packet header.");
            }

            var flags = (SmpFlags)header[1];
            var sessionId = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2, 2));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            var sequenceNumber = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
            var window = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            if (length < HeaderLength || length - HeaderLength > MaxDataLength || (flags != SmpFlags.Data && length != HeaderLength))
            {
                throw new InvalidDataException("Invalid SMP packet length.");
            }

            switch (flags)
            {
                case SmpFlags.Syn:
                    // A session the client closes while its request runs abandons the request: wait until the
                    // connection can take more before opening another one, so closing and opening sessions does not
                    // pile them up
                    try
                    {
                        await _beforeSessionOpenedAsync(waitCancellation.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // The client is gone: the other sessions must know it, instead of waiting for the canceled requests
                        return;
                    }

                    if (HasTooManyControlPackets())
                    {
                        await SendControlPacketsAsync(cancellationToken).ConfigureAwait(false);
                    }

                    var newSession = new Session(this, sessionId, window);
                    lock (_sessionsLock)
                    {
                        // Each session buffers its requests: the limit bounds the memory of the connection
                        if (_sessions.Count >= _maxSessions)
                        {
                            throw new InvalidDataException($"The client opened more than {_maxSessions} MARS sessions.");
                        }

                        if (!_sessions.TryAdd(sessionId, newSession))
                        {
                            throw new InvalidDataException($"The SMP session {sessionId} is already open.");
                        }
                    }

                    newSession.Task = RunSessionAsync(newSession, sessionsCancellationToken);
                    TrackSessionTask(newSession.Task);
                    break;

                case SmpFlags.Data:
                    // Data for a session this side already closed was in flight when it closed: drop it
                    var dataSession = GetSession(sessionId);
                    dataSession?.OnDataSequenceNumber(sequenceNumber);

                    var data = new byte[length - HeaderLength];
                    await _input.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
                    dataSession?.OnDataReceived(data, window);
                    break;

                case SmpFlags.Ack:
                    GetSession(sessionId)?.OnWindowUpdated(window);
                    break;

                case SmpFlags.Fin:
                    if (RemoveSession(sessionId) is { } closedSession)
                    {
                        _onSessionClosedByClient(closedSession.Task);
                        closedSession.OnFinReceived();

                        // SqlClient forgets a session when it receives its FIN, which it waits for
                        QueueControlPacket(closedSession, SmpFlags.Fin);
                    }

                    break;

                default:
                    throw new InvalidDataException($"Unsupported SMP flags 0x{(byte)flags:X2}.");
            }
        }
    }

    /// <summary>Keeps the task of a session until it completes, so the connection waits for it when it closes.</summary>
    private void TrackSessionTask(Task task)
    {
        lock (_sessionsLock)
        {
            _sessionTasks.Add(task);
        }

        _ = task.ContinueWith(
            completedTask =>
            {
                if (completedTask.Exception is { } exception)
                {
                    _logger.LogDebug(exception, "MARS session closed with exception");
                }

                lock (_sessionsLock)
                {
                    _sessionTasks.Remove(completedTask);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private Session? GetSession(ushort sessionId)
    {
        lock (_sessionsLock)
        {
            return _sessions.GetValueOrDefault(sessionId);
        }
    }

    private Session? RemoveSession(ushort sessionId)
    {
        lock (_sessionsLock)
        {
            return _sessions.Remove(sessionId, out var session) ? session : null;
        }
    }

    /// <summary>Removes a session, unless the client already closed it: it may have opened another one with the same identifier.</summary>
    private void RemoveSession(Session session)
    {
        lock (_sessionsLock)
        {
            if (_sessions.TryGetValue(session.Id, out var currentSession) && currentSession == session)
            {
                _sessions.Remove(session.Id);
            }
        }
    }

    private async Task RunSessionAsync(Session session, CancellationToken cancellationToken)
    {
        // Leave the demultiplexing loop before running the handler, which completes synchronously until its first read
        await Task.Yield();
        var stream = new SessionStream(session);
        await using (stream.ConfigureAwait(false))
        {
            try
            {
                await _sessionHandler(stream, cancellationToken, session.ClosedToken, session.InputClosedToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "MARS session {SessionId} closed with exception", session.Id);
            }
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            // The handler stopped on its own, for instance on a malformed request: close the session on the client too
            RemoveSession(session);
            QueueControlPacket(session, SmpFlags.Fin);
        }
    }

    private async ValueTask SendDataAsync(Session session, byte[] data, CancellationToken cancellationToken)
    {
        await session.WaitForSendWindowAsync(cancellationToken).ConfigureAwait(false);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A FIN packet comes first: the client may already use the identifier of its session for another one
            await SendQueuedControlPacketsAsync(cancellationToken).ConfigureAwait(false);
            if (session.IsFinSent)
            {
                throw new IOException($"The MARS session {session.Id} is closed.");
            }

            // The number is taken once nothing can be sent before the packet: the ACK and FIN packets carry the number of the last
            // DATA packet sent, and SqlClient drops the connection when it did not receive it
            var packet = new byte[HeaderLength + data.Length];
            WriteHeader(packet, SmpFlags.Data, session.Id, (uint)packet.Length, session.TakeSequenceNumber(), session.GetReceiveWindow());
            data.CopyTo(packet.AsSpan(HeaderLength));

            // A packet cut in the middle would break the other sessions
            await _output.WriteAsync(packet, _connectionCancellationToken).ConfigureAwait(false);
            await _output.FlushAsync(_connectionCancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
            SendControlPacketsInBackground();
        }
    }

    /// <summary>Sends a FIN or an ACK packet as soon as no other packet is being sent, without waiting for it.</summary>
    private void QueueControlPacket(Session session, SmpFlags flags)
    {
        lock (_controlPacketsLock)
        {
            // One packet of each kind is enough: they carry the state of the session at the time they are sent
            if (!session.TryQueueControlPacket(isFin: flags is SmpFlags.Fin))
            {
                return;
            }

            _controlPackets.Enqueue((session, flags));
        }

        SendControlPacketsInBackground();
    }

    private bool HasTooManyControlPackets()
    {
        lock (_controlPacketsLock)
        {
            return _controlPackets.Count >= MaxControlPackets;
        }
    }

    /// <summary>
    /// Sends the queued packets when no packet is being sent. Otherwise, the session that is sending one calls this method
    /// once it completes, or sends them before its own packet.
    /// </summary>
    private void SendControlPacketsInBackground()
    {
        if (_connectionCancellationToken.IsCancellationRequested || !HasControlPackets() || !TryEnterWriteLock())
        {
            return;
        }

        _ = SendAsync();

        async Task SendAsync()
        {
            var succeeded = false;
            try
            {
                await SendQueuedControlPacketsAsync(_connectionCancellationToken).ConfigureAwait(false);
                succeeded = true;
            }
            catch (OperationCanceledException) when (_connectionCancellationToken.IsCancellationRequested)
            {
                // The connection is closed
            }
            catch (Exception ex)
            {
                // The connection is broken: the code that reads the packets notices it
                _logger.LogDebug(ex, "Failed to send a MARS control packet");
            }
            finally
            {
                _writeLock.Release();
            }

            if (succeeded)
            {
                // A packet may have been queued before the lock was released
                SendControlPacketsInBackground();
            }
        }
    }

    private bool TryEnterWriteLock()
    {
        try
        {
#pragma warning disable MA0042 // The call does not block
            return _writeLock.Wait(TimeSpan.Zero, CancellationToken.None);
#pragma warning restore MA0042
        }
        catch (ObjectDisposedException)
        {
            // The connection is closed
            return false;
        }
    }

    private bool HasControlPackets()
    {
        lock (_controlPacketsLock)
        {
            return _controlPackets.Count > 0;
        }
    }

    /// <summary>Waits until the queued packets are sent.</summary>
    private async Task SendControlPacketsAsync(CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendQueuedControlPacketsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
            SendControlPacketsInBackground();
        }
    }

    /// <summary>Sends the queued packets. The caller holds <see cref="_writeLock"/>.</summary>
    /// <param name="cancellationToken">A token that is checked between two packets.</param>
    private async Task SendQueuedControlPacketsAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Session session;
            SmpFlags flags;
            lock (_controlPacketsLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_controlPackets.TryDequeue(out var controlPacket))
                {
                    return;
                }

                (session, flags) = controlPacket;
                session.OnControlPacketDequeued(isFin: flags is SmpFlags.Fin);
            }

            // A packet sent after the FIN names a session the client no longer knows, and SqlClient then drops the connection
            if (session.IsFinSent)
            {
                continue;
            }

            session.IsFinSent = flags is SmpFlags.Fin;
            var packet = new byte[HeaderLength];
            WriteHeader(packet, flags, session.Id, HeaderLength, session.LastSequenceNumber, session.GetReceiveWindow());

            // A packet cut in the middle would break the other sessions
            await _output.WriteAsync(packet, _connectionCancellationToken).ConfigureAwait(false);
            await _output.FlushAsync(_connectionCancellationToken).ConfigureAwait(false);
        }
    }

    private static void WriteHeader(Span<byte> header, SmpFlags flags, ushort sessionId, uint length, uint sequenceNumber, uint window)
    {
        header[0] = Smid;
        header[1] = (byte)flags;
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], sequenceNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], window);
    }

    private static async ValueTask<bool> TryReadExactlyAsync(Stream stream, Memory<byte> destination, CancellationToken cancellationToken)
    {
        var totalRead = 0;
        while (totalRead < destination.Length)
        {
            var read = await stream.ReadAsync(destination[totalRead..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return totalRead > 0 ? throw new InvalidDataException("Unexpected end of stream.") : false;
            }

            totalRead += read;
        }

        return true;
    }

    /// <summary>The state of one SMP session: its received data and its flow control.</summary>
    [SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The token sources do not have a timer, a linked token, or a wait handle.")]
    private sealed class Session
    {
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        private readonly CancellationTokenSource _closed = new();
        private readonly CancellationTokenSource _inputClosed = new();
        private readonly Lock _lock = new();
        private uint _peerWindow;
        private uint _consumedPacketCount;
        private uint _advertisedWindow = InitialWindow;
        private uint? _lastReceivedSequenceNumber;
        private bool _isClosedByPeer;
        private bool _isInputCompleted;
        private bool _isAckQueued;
        private bool _isFinQueued;
        private TaskCompletionSource? _windowChanged;

        public Session(TdsSmpConnection connection, ushort id, uint peerWindow)
        {
            Connection = connection;
            Id = id;
            _peerWindow = peerWindow;
        }

        public TdsSmpConnection Connection { get; }

        public ushort Id { get; }

        /// <summary>Gets or sets the task that runs the session. Only the loop that reads the packets uses it.</summary>
        public Task Task { get; set; } = Task.CompletedTask;

        /// <summary>Gets a token that is canceled when the client closes the session.</summary>
        public CancellationToken ClosedToken => _closed.Token;

        /// <summary>Gets a token that is canceled when the client stops sending on the connection.</summary>
        public CancellationToken InputClosedToken => _inputClosed.Token;

        public ChannelReader<byte[]> Incoming => _incoming.Reader;

        /// <summary>
        /// Gets the sequence number of the last DATA packet sent; the first one is 1. Changed under the write lock of the
        /// connection.
        /// </summary>
        public uint LastSequenceNumber { get; private set; }

        /// <summary>Gets or sets a value indicating whether the FIN packet was sent. Accessed under the write lock of the connection.</summary>
        public bool IsFinSent { get; set; }

        /// <summary>
        /// Checks the sequence number of a DATA packet: it must follow the previous one, and must not exceed the window the
        /// server advertised. The session buffers the packets until it reads them, so a client that ignores the window
        /// would make the server buffer as much as it sends.
        /// </summary>
        public void OnDataSequenceNumber(uint sequenceNumber)
        {
            lock (_lock)
            {
                if (_lastReceivedSequenceNumber is { } last && sequenceNumber <= last)
                {
                    throw new InvalidDataException($"The SMP DATA packet {sequenceNumber} of session {Id} does not follow the packet {last}.");
                }

                if (sequenceNumber > _advertisedWindow)
                {
                    throw new InvalidDataException($"The SMP DATA packet {sequenceNumber} of session {Id} exceeds the receive window {_advertisedWindow}.");
                }

                _lastReceivedSequenceNumber = sequenceNumber;
            }
        }

        public void OnDataReceived(byte[] data, uint peerWindow)
        {
            OnWindowUpdated(peerWindow);
            _ = _incoming.Writer.TryWrite(data);
        }

        public void OnFinReceived()
        {
            _ = _incoming.Writer.TryComplete();

            // The client does not read the session anymore: its window will not change
            TaskCompletionSource? windowChanged;
            lock (_lock)
            {
                _isClosedByPeer = true;
                windowChanged = _windowChanged;
                _windowChanged = null;
            }

            windowChanged?.TrySetResult();
            _closed.Cancel();
        }

        /// <summary>Ends the received data: the client does not send anything anymore, but it may still read the responses.</summary>
        public void OnInputCompleted()
        {
            _ = _incoming.Writer.TryComplete();
            TaskCompletionSource? windowChanged;
            lock (_lock)
            {
                _isInputCompleted = true;
                windowChanged = _windowChanged;
                _windowChanged = null;
            }

            windowChanged?.TrySetResult();
            _inputClosed.Cancel();
        }

        /// <summary>Returns whether a packet must be added to the queue. Accessed under the lock of the queue.</summary>
        public bool TryQueueControlPacket(bool isFin)
        {
            ref var isQueued = ref (isFin ? ref _isFinQueued : ref _isAckQueued);
            if (isQueued)
            {
                return false;
            }

            isQueued = true;
            return true;
        }

        /// <summary>Allows another ACK packet. A session has a single FIN packet. Accessed under the lock of the queue.</summary>
        public void OnControlPacketDequeued(bool isFin)
        {
            if (!isFin)
            {
                _isAckQueued = false;
            }
        }

        public void OnWindowUpdated(uint peerWindow)
        {
            TaskCompletionSource? windowChanged;
            lock (_lock)
            {
                if (peerWindow == _peerWindow)
                    return;

                _peerWindow = peerWindow;
                windowChanged = _windowChanged;
                _windowChanged = null;
            }

            windowChanged?.TrySetResult();
        }

        /// <summary>
        /// Waits until the client accepts one more DATA packet. A session sends one packet at a time, so the window is still open
        /// when the caller takes the number of the packet.
        /// </summary>
        public async ValueTask WaitForSendWindowAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                Task windowChanged;
                lock (_lock)
                {
                    if (_isClosedByPeer)
                    {
                        throw new IOException($"The MARS session {Id} is closed.");
                    }

                    if (LastSequenceNumber < _peerWindow)
                    {
                        return;
                    }

                    if (_isInputCompleted)
                    {
                        // Only the client can extend its window
                        throw new IOException($"The client stopped sending before it accepted the whole response of the MARS session {Id}.");
                    }

                    _windowChanged ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    windowChanged = _windowChanged.Task;
                }

                await windowChanged.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Returns the number of the DATA packet that is about to be sent. The caller holds the write lock of the connection.</summary>
        public uint TakeSequenceNumber() => ++LastSequenceNumber;

        /// <summary>Returns the highest sequence number the server accepts, which every packet sent to the client carries.</summary>
        public uint GetReceiveWindow()
        {
            lock (_lock)
            {
                _advertisedWindow = InitialWindow + _consumedPacketCount;
                return _advertisedWindow;
            }
        }

        /// <summary>Counts a DATA packet as read, and returns whether the window grew enough to send an ACK.</summary>
        public bool OnPacketConsumed()
        {
            lock (_lock)
            {
                _consumedPacketCount++;
                return InitialWindow + _consumedPacketCount - _advertisedWindow >= AckThreshold;
            }
        }
    }

    /// <summary>One SMP session, exposed as the stream of a TDS connection.</summary>
    /// <remarks>
    /// Reads return the payloads of the DATA packets of the session. Writes are buffered until the stream is flushed,
    /// which <see cref="TdsPacketWriter"/> does after each TDS packet, so each DATA packet carries one TDS packet.
    /// </remarks>
    private sealed class SessionStream : Stream
    {
        private readonly Session _session;
        private readonly MemoryStream _writeBuffer = new();
        private ReadOnlyMemory<byte> _currentData;

        public SessionStream(Session session)
        {
            _session = session;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
                return 0;

            while (_currentData.IsEmpty)
            {
                if (!await _session.Incoming.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                    return 0;

                if (_session.Incoming.TryRead(out var data))
                {
                    _currentData = data;

                    // The client stops sending once it reaches the window: without an ACK, a request that spans more
                    // packets than the window would wait forever, since the server only answers whole requests.
                    if (_session.OnPacketConsumed())
                    {
                        _session.Connection.QueueControlPacket(_session, SmpFlags.Ack);
                    }
                }
            }

            var length = Math.Min(buffer.Length, _currentData.Length);
            _currentData[..length].CopyTo(buffer);
            _currentData = _currentData[length..];
            return length;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _writeBuffer.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _writeBuffer.Write(buffer, offset, count);
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            if (_writeBuffer.Length == 0)
                return;

            var data = _writeBuffer.ToArray();
            _writeBuffer.SetLength(0);
            await _session.Connection.SendDataAsync(_session, data, cancellationToken).ConfigureAwait(false);
        }

        public override void Flush()
        {
            FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _writeBuffer.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
