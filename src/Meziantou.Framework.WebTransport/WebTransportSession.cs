using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Meziantou.Framework.MsQuic;
using Meziantou.Framework.WebTransport.Http3;

namespace Meziantou.Framework.WebTransport;

/// <summary>A WebTransport session over HTTP/3 (draft-ietf-webtrans-http3): bidirectional and unidirectional streams, and datagrams.</summary>
/// <remarks>
/// Connect to a server with <see cref="ConnectAsync"/>, or accept a session with
/// <see cref="WebTransportSessionRequest.AcceptAsync"/>. A client session has its own QUIC connection, closed with the
/// session. Dispose the session to close it.
/// </remarks>
public sealed class WebTransportSession : IAsyncDisposable
{
    private const int MaxCapsuleSize = 64 * 1024;

    // The time to send the end of the session, and for the peer to acknowledge it: a peer that does not read the CONNECT
    // stream does not hold the session longer
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);
    private static readonly SslApplicationProtocol Http3Protocol = SslApplicationProtocol.Http3;

    private readonly Http3Connection _connection;
    private readonly MsQuicStream _connectStream;
    private readonly Http3FrameReader _connectReader;
    private readonly bool _ownsConnection;
    private readonly Channel<WebTransportStream> _incomingStreams = Channel.CreateUnbounded<WebTransportStream>();
    private readonly DatagramQueue _datagrams;
    private readonly TaskCompletionSource<WebTransportCloseInfo> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _draining = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _lock = new();
    private readonly HashSet<WebTransportStream> _streams = [];

    // These two are not disposed: a pending operation can use them after the session is disposed, and they hold no resource
    // (no wait handle, no timer)
#pragma warning disable CA2213 // Disposable fields should be disposed
    private readonly SemaphoreSlim _connectStreamWriteLock = new(1, 1);
    private readonly CancellationTokenSource _endedCancellation = new();
#pragma warning restore CA2213
    private WebTransportException? _closeException;
    private bool _isEstablished;
    private bool _isTerminated;
    private bool _isRejectedByGoAway;
    private Task? _closeTask;
    private Task? _readTask;
    private int _disposed;

    internal WebTransportSession(Http3Connection connection, MsQuicStream connectStream, Http3FrameReader connectReader, int datagramQueueCapacity, bool ownsConnection)
    {
        _connection = connection;
        _connectStream = connectStream;
        _connectReader = connectReader;
        _ownsConnection = ownsConnection;
        _datagrams = new DatagramQueue(datagramQueueCapacity);
    }

    /// <summary>Gets the identifier of the session: the identifier of its CONNECT stream.</summary>
    public long SessionId => _connectStream.Id;

    /// <summary>Gets the application protocol the server picked from the protocols the client offered (<c>wt-protocol</c>), if any.</summary>
    public string? Protocol { get; private set; }

    /// <summary>Gets the headers of the response to the CONNECT request, without the pseudo-headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ResponseHeaders { get; private set; } = [];

    /// <summary>Gets the address of the peer.</summary>
    public IPEndPoint? RemoteEndPoint => _connection.Quic.RemoteEndPoint;

    /// <summary>Gets the certificate of the server, for a client session.</summary>
    public X509Certificate2? RemoteCertificate => _connection.Quic.RemoteCertificate;

    /// <summary>
    /// Gets a task that completes when the session is closed cleanly, with the error code and the reason of the
    /// CLOSE_WEBTRANSPORT_SESSION capsule (0 and an empty reason when the CONNECT stream ends without one). It faults
    /// with a <see cref="WebTransportException"/> when the session ends abruptly.
    /// </summary>
    public Task<WebTransportCloseInfo> Closed => _closed.Task;

    /// <summary>Gets a task that completes when the peer asks to end the session gracefully (DRAIN_WEBTRANSPORT_SESSION capsule, or GOAWAY).</summary>
    public Task Draining => _draining.Task;

    /// <summary>Gets the maximum size of a datagram payload. It can grow during the session, and is 0 when datagrams cannot be sent.</summary>
    public int MaxDatagramSize
    {
        get
        {
            var max = _connection.Quic.MaxDatagramSendSize - VariableLengthInteger.GetEncodedLength(SessionId / 4);
            return Math.Max(0, max);
        }
    }

    internal WebTransportException? CloseException => _closeException;

    internal Http3Connection Connection => _connection;

    /// <summary>Opens a WebTransport session to a server.</summary>
    /// <param name="uri">The <c>https</c> URL of the session.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    /// <exception cref="WebTransportException">The connection failed, the session was not established within <see cref="WebTransportClientOptions.ConnectTimeout"/>, the server does not support WebTransport, or it rejected the session.</exception>
    /// <exception cref="ArgumentException">The URL is not an absolute https URL, or an option is not valid, such as a header of <see cref="WebTransportClientOptions.Headers"/> with an invalid name or value.</exception>
    /// <exception cref="PlatformNotSupportedException">MsQuic is not available.</exception>
    public static async ValueTask<WebTransportSession> ConnectAsync(Uri uri, WebTransportClientOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The URL must be an absolute https URL.", nameof(uri));

        if (!string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("The URL must not have a fragment.", nameof(uri));

        options ??= new WebTransportClientOptions();
        OptionValidation.ValidateTimeout(options.ConnectTimeout, nameof(WebTransportClientOptions.ConnectTimeout), nameof(options));
        OptionValidation.ValidateMaxIncomingStreams(options.MaxIncomingStreams, nameof(options));
        OptionValidation.ValidateMaxStreamReceiveBufferSize(options.MaxStreamReceiveBufferSize, nameof(options));
        OptionValidation.ValidateMaxConnectionReceiveBufferSize(options.MaxConnectionReceiveBufferSize, nameof(options));
        OptionValidation.ValidateIdleTimeout(options.IdleTimeout, nameof(options));
        var protocolsHeader = options.Protocols.Count > 0 ? StructuredFieldStrings.SerializeList(options.Protocols) : null;
        var certificateHashes = options.ServerCertificateHashes.ToArray();

        // The headers are checked before connecting
        var headers = new List<QPackField>();
        HttpFieldValidation.AddHeaders(headers, options.Headers, nameof(options));

        // The host of the URL is already in ASCII (punycode) when the URL comes from a URL parser; IPv6 hosts lose their brackets
        var host = uri.Host.Trim('[', ']');

        var quicOptions = new MsQuicClientConnectionOptions
        {
            RemoteEndPoint = new DnsEndPoint(host, uri.Port),
            EnableDatagrams = true,
            MaxInboundBidirectionalStreams = options.MaxIncomingStreams,

            // The control stream and the QPACK streams of the server
            MaxInboundUnidirectionalStreams = Math.Min(ushort.MaxValue, options.MaxIncomingStreams + 3),
            MaxStreamReceiveBufferSize = options.MaxStreamReceiveBufferSize,
            MaxConnectionReceiveBufferSize = options.MaxConnectionReceiveBufferSize,
            IdleTimeout = options.IdleTimeout,
            CongestionControlAlgorithm = options.CongestionControlAlgorithm,
            ReceivedDatagramQueueCapacity = Math.Max(options.ReceivedDatagramQueueCapacity, 1),
            DefaultCloseErrorCode = Http3ErrorCode.NoError,
            DefaultStreamErrorCode = Http3ErrorCode.DefaultStreamError,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [Http3Protocol],
                TargetHost = host,
                RemoteCertificateValidationCallback = certificateHashes.Length > 0
                    ? (_, certificate, _, _) => IsCertificateHashAllowed(certificate, certificateHashes)
                    : options.RemoteCertificateValidationCallback,
            },
        };

        // The idle timeout does not limit the wait: a server that does not answer can keep the connection active
        var connectTimeout = options.ConnectTimeout;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cancellation.CancelAfter(connectTimeout);
        try
        {
            return await ConnectCoreAsync(uri, quicOptions, protocolsHeader, headers, options.ReceivedDatagramQueueCapacity, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellation.IsCancellationRequested)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(ex.Message, ex, cancellationToken);

            throw new WebTransportException(WebTransportError.ConnectionFailed, $"The session was not established within {connectTimeout}.", ex);
        }
    }

    private static async Task<WebTransportSession> ConnectCoreAsync(Uri uri, MsQuicClientConnectionOptions quicOptions, string? protocolsHeader, List<QPackField> headers, int datagramQueueCapacity, CancellationToken cancellationToken)
    {
        MsQuicConnection quic;
        try
        {
            quic = await MsQuicConnection.ConnectAsync(quicOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (MsQuicException ex)
        {
            throw new WebTransportException(WebTransportError.ConnectionFailed, "The QUIC connection failed: " + ex.Message, ex);
        }

        // The server does not open sessions: the value only says that the client supports WebTransport
        var connection = new Http3Connection(quic, onRequest: null, maxSessions: 1, Timeout.InfiniteTimeSpan);
        WebTransportSession? session = null;
        try
        {
            await connection.StartAsync(cancellationToken).ConfigureAwait(false);

            // The client waits for the SETTINGS of the server before sending a WebTransport request
            var settings = await connection.PeerSettings.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!settings.SupportsWebTransport)
                throw new WebTransportException(WebTransportError.NotSupported, "The server does not support WebTransport over HTTP/3.");

            var stream = await quic.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional, cancellationToken).ConfigureAwait(false);
            var reader = new Http3FrameReader(stream);
            session = new WebTransportSession(connection, stream, reader, datagramQueueCapacity, ownsConnection: true);
            connection.RegisterSession(session);

            var authority = uri.Authority;

            var fields = new List<QPackField>
            {
                new(":method", "CONNECT"),
                new(":protocol", "webtransport"),
                new(":scheme", "https"),
                new(":authority", authority),
                new(":path", string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery),
            };

            if (protocolsHeader is not null)
            {
                fields.Add(new("wt-available-protocols", protocolsHeader));
            }

            fields.AddRange(headers);

            // The session is registered: OnGoAway handles a GOAWAY that arrives later
            if (connection.IsGoingAway)
                throw CreateGoAwayException(innerException: null);

            await Http3Connection.WriteHeadersAsync(stream, fields, completeWrites: false, cancellationToken).ConfigureAwait(false);

            List<QPackField> response;
            int status;
            while (true)
            {
                response = await Http3Connection.ReadHeadersAsync(reader, firstFrameType: null, firstFrameTypeLength: 0, cancellationToken).ConfigureAwait(false);
                var statusValue = response.FirstOrDefault(field => field.Name == ":status").Value;
                if (!int.TryParse(statusValue, NumberStyles.None, CultureInfo.InvariantCulture, out status) || status is < 100 or > 999)
                    throw new WebTransportException(WebTransportError.ProtocolError, "The response has no valid :status.");

                // Interim responses are skipped
                if (status is >= 200 or 101)
                    break;
            }

            if (status is < 200 or > 299)
                throw new WebTransportException(WebTransportError.SessionRejected, $"The server rejected the session with the status code {status}.") { StatusCode = status };

            var responseHeaders = response.Where(field => field.Name is not [':', ..]).Select(field => KeyValuePair.Create(field.Name, field.Value)).ToArray();
            var protocolValue = responseHeaders.FirstOrDefault(header => header.Key == "wt-protocol").Value;
            session.Protocol = protocolValue is null ? null : StructuredFieldStrings.ParseItem(protocolValue);
            session.ResponseHeaders = responseHeaders;
            session.Start();
            return session;
        }
        catch (Exception ex)
        {
            if (session is not null)
            {
                session.Terminate(closeInfo: null, new WebTransportException(WebTransportError.SessionClosed, "The session could not be established."));
            }

            await connection.CloseAsync(Http3ErrorCode.NoError).ConfigureAwait(false);
            if (session is not null)
            {
                // The CONNECT stream keeps the native connection open until it is disposed
                await session.DisposeAsync().ConfigureAwait(false);
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            throw ex switch
            {
                WebTransportException or OperationCanceledException => ex,
                MsQuicException or InvalidOperationException when session is { _isRejectedByGoAway: true } => CreateGoAwayException(ex),
                Http3ProtocolException protocolException => new WebTransportException(WebTransportError.ProtocolError, protocolException.Message, protocolException),
                MsQuicException when connection.ProtocolException is { } violation => new WebTransportException(WebTransportError.ProtocolError, violation.Message, violation),
                MsQuicException quicException => new WebTransportException(WebTransportError.ConnectionFailed, quicException.Message, quicException),
                _ => ex,
            };
        }
    }

    private static WebTransportException CreateGoAwayException(Exception? innerException)
        => new(WebTransportError.ConnectionFailed, "The server is shutting down: it does not accept new sessions (GOAWAY).", innerException);

    // The serverCertificateHashes rules of the WebTransport specification: the SHA-256 hash of the certificate is in the
    // list, the certificate is valid now, its validity period is at most 14 days, and its key is not an RSA key.
    internal static bool IsCertificateHashAllowed(X509Certificate? certificate, byte[][] hashes)
    {
        if (certificate is not X509Certificate2 certificate2)
            return false;

        var now = DateTime.UtcNow;
        var notBefore = certificate2.NotBefore.ToUniversalTime();
        var notAfter = certificate2.NotAfter.ToUniversalTime();
        if (now < notBefore || now > notAfter || notAfter - notBefore > TimeSpan.FromDays(14))
            return false;

        // The key types of PKCS #1: rsaEncryption, id-RSASSA-PSS...
        if (certificate2.PublicKey.Oid.Value?.StartsWith("1.2.840.113549.1.1.", StringComparison.Ordinal) is true)
            return false;

        var hash = SHA256.HashData(certificate2.RawDataMemory.Span);
        return hashes.Any(expected => expected.AsSpan().SequenceEqual(hash));
    }

    // Sends the response that accepts the session, and starts it. The caller does not wait for the client, which can withhold
    // the credit the response needs: the writes that follow on the CONNECT stream wait for the response.
    internal void Accept(IEnumerable<QPackField> fields)
    {
        // The session is not started: no other write can hold the lock
        _connectStreamWriteLock.Wait(CancellationToken.None);
        var writeTask = Http3Connection.WriteHeadersAsync(_connectStream, fields, completeWrites: false, CancellationToken.None);
        _ = CompleteAcceptAsync(writeTask);
        if (writeTask.IsFaulted)
        {
            // The client reset the stream, or the connection is closed
            writeTask.GetAwaiter().GetResult();
        }

        Start();
    }

    private async Task CompleteAcceptAsync(Task writeTask)
    {
        try
        {
            await writeTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MsQuicException or InvalidOperationException)
        {
            Terminate(closeInfo: null, new WebTransportException(WebTransportError.SessionReset, "The client abandoned the request.", ex));
        }
        finally
        {
            _connectStreamWriteLock.Release();
        }
    }

    // Ends a session that is not established: the request is abandoned, by the client or by the application. The caller does
    // not wait for the client.
    internal void Abandon(WebTransportException exception, long errorCode)
    {
        Terminate(closeInfo: null, exception);
        _connectStream.Abort(MsQuicAbortDirection.Both, errorCode);
        _ = DisposeAsync().AsTask();
    }

    // Starts reading the capsules of the CONNECT stream, once the session is established
    internal void Start()
    {
        lock (_lock)
        {
            _isEstablished = true;
            _readTask = Task.Run(ReadConnectStreamAsync, CancellationToken.None);
        }
    }

    /// <summary>Sends a datagram. Datagrams are not retransmitted: the peer may not receive it.</summary>
    /// <param name="datagram">The payload, at most <see cref="MaxDatagramSize"/> bytes.</param>
    /// <param name="cancellationToken">The token to stop waiting.</param>
    /// <returns>A task that completes when the datagram is sent on the network.</returns>
    public async Task SendDatagramAsync(ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        var quarterStreamId = SessionId / 4;
        var buffer = new byte[VariableLengthInteger.GetEncodedLength(quarterStreamId) + datagram.Length];
        var position = VariableLengthInteger.Write(buffer, quarterStreamId);
        datagram.Span.CopyTo(buffer.AsSpan(position));
        try
        {
            await _connection.Quic.SendDatagramAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (MsQuicException ex) when (ex.Error is MsQuicError.DatagramTooLarge or MsQuicError.DatagramsNotEnabled)
        {
            throw new WebTransportException(WebTransportError.DatagramNotSent, ex.Message, ex);
        }
        catch (MsQuicException ex)
        {
            throw _closeException ?? new WebTransportException(WebTransportError.ConnectionFailed, ex.Message, ex);
        }
    }

    /// <summary>Waits for the next datagram of the session. When the queue is full, the oldest datagrams are dropped.</summary>
    /// <exception cref="WebTransportException">The session is closed.</exception>
    public async ValueTask<ReadOnlyMemory<byte>> ReceiveDatagramAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _datagrams.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            throw GetClosedException();
        }
    }

    /// <summary>Opens a bidirectional stream.</summary>
    /// <param name="waitUntilAvailable"><see langword="true"/> to wait until the peer allows one more stream or the session ends; <see langword="false"/> to fail when it does not allow one now.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    /// <exception cref="WebTransportException">The session is closed, maybe while waiting, or the peer does not allow one more stream now.</exception>
    public ValueTask<WebTransportStream> OpenBidirectionalStreamAsync(bool waitUntilAvailable = true, CancellationToken cancellationToken = default)
        => OpenStreamAsync(MsQuicStreamType.Bidirectional, waitUntilAvailable, cancellationToken);

    /// <summary>Opens a unidirectional stream.</summary>
    /// <param name="waitUntilAvailable"><see langword="true"/> to wait until the peer allows one more stream or the session ends; <see langword="false"/> to fail when it does not allow one now.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    /// <exception cref="WebTransportException">The session is closed, maybe while waiting, or the peer does not allow one more stream now.</exception>
    public ValueTask<WebTransportStream> OpenUnidirectionalStreamAsync(bool waitUntilAvailable = true, CancellationToken cancellationToken = default)
        => OpenStreamAsync(MsQuicStreamType.Unidirectional, waitUntilAvailable, cancellationToken);

    private async ValueTask<WebTransportStream> OpenStreamAsync(MsQuicStreamType type, bool waitUntilAvailable, CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        MsQuicStream stream;
        try
        {
            // The peer may never allow the stream: the wait stops when the session ends
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _endedCancellation.Token);
            stream = await _connection.OpenStreamAsync(type, waitUntilAvailable, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw GetClosedException();
        }
        catch (ObjectDisposedException)
        {
            // The connection is disposed, by the listener
            throw GetClosedException();
        }
        catch (MsQuicException ex) when (ex.Error is MsQuicError.StreamLimitReached)
        {
            throw new WebTransportException(WebTransportError.OperationAborted, "The peer does not allow more streams now.", ex);
        }
        catch (MsQuicException ex)
        {
            throw _closeException ?? new WebTransportException(WebTransportError.ConnectionFailed, ex.Message, ex);
        }

        // The header that associates the stream with the session: the signal of a WebTransport bidirectional stream or
        // the type of a WebTransport unidirectional stream, then the session identifier
        var signal = type is MsQuicStreamType.Bidirectional ? Http3FrameType.WebTransportStream : Http3StreamType.WebTransport;
        var header = new byte[VariableLengthInteger.GetEncodedLength(signal) + VariableLengthInteger.GetEncodedLength(SessionId)];
        var position = VariableLengthInteger.Write(header, signal);
        VariableLengthInteger.Write(header.AsSpan(position), SessionId);

        var webTransportStream = new WebTransportStream(this, stream, header.Length, isOutbound: true);
        if (!TryAddStream(webTransportStream))
        {
            // The session ended at the same moment
            Discard(webTransportStream);
            throw GetClosedException();
        }

        try
        {
            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        }
        catch (MsQuicException ex)
        {
            Discard(webTransportStream);
            throw webTransportStream.MapException(ex);
        }
        catch (ObjectDisposedException)
        {
            throw GetClosedException();
        }
        catch (OperationCanceledException)
        {
            Discard(webTransportStream);
            throw;
        }

        return webTransportStream;
    }

    // Releases a stream the application does not get, without waiting for the peer
    private void Discard(WebTransportStream stream)
    {
        stream.AbortWithHttp3ErrorCode(IsTerminated ? Http3ErrorCode.WebTransportSessionGone : Http3ErrorCode.DefaultStreamError);
        _ = stream.DisposeAsync().AsTask();
    }

    /// <summary>Waits for the next stream the peer opens.</summary>
    /// <exception cref="WebTransportException">The session is closed.</exception>
    public async ValueTask<WebTransportStream> AcceptStreamAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var stream = await _incomingStreams.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (!IsTerminated)
                return stream;

            // The session ended before Terminate could release the stream
            Discard(stream);
        }
        catch (ChannelClosedException)
        {
        }

        throw GetClosedException();
    }

    /// <summary>Asks the peer to end the session gracefully (DRAIN_WEBTRANSPORT_SESSION capsule). The session stays open.</summary>
    /// <param name="cancellationToken">The token to stop waiting. The capsule may still be sent.</param>
    /// <exception cref="WebTransportException">The session is closed, the peer stopped reading its CONNECT stream, or the capsule could not be sent within 5 seconds.</exception>
    public async ValueTask DrainAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        var frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.Encode(Capsule.DrainWebTransportSession, []));
        using var timeout = new CancellationTokenSource(DrainTimeout);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _endedCancellation.Token, timeout.Token);
        try
        {
            await _connectStreamWriteLock.WaitAsync(cancellation.Token).ConfigureAwait(false);

            // Canceling the write would abort the CONNECT stream, so the session: only the wait is canceled
            var writeTask = WriteAndReleaseLockAsync(frame);
            ObserveException(writeTask);
            await writeTask.WaitAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw _closeException ?? new WebTransportException(WebTransportError.OperationAborted, "The capsule was not sent in time: the peer does not read the data of the connection.");
        }
        catch (MsQuicException ex) when (_closeException is null && ex.Error is MsQuicError.StreamAborted)
        {
            var errorCode = ex.ApplicationErrorCode is { } code ? Http3ErrorCode.ToWebTransportErrorCode(code) : null;
            throw new WebTransportException(WebTransportError.StreamAborted, "The peer stopped reading the CONNECT stream of the session.", ex) { StreamErrorCode = errorCode };
        }
        catch (MsQuicException ex)
        {
            throw _closeException ?? new WebTransportException(ex.Error is MsQuicError.OperationAborted ? WebTransportError.OperationAborted : WebTransportError.ConnectionFailed, ex.Message, ex);
        }
        catch (InvalidOperationException)
        {
            // The writes of the CONNECT stream are completed, or it is disposed: the session ended at the same moment
            throw GetClosedException();
        }
    }

    // The task can fail once nobody waits for it anymore
    private static void ObserveException(Task task)
    {
        _ = task.ContinueWith(static completed => _ = completed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task WriteAndReleaseLockAsync(byte[] frame)
    {
        try
        {
            await _connectStream.WriteAsync(frame, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _connectStreamWriteLock.Release();
        }
    }

    /// <summary>Closes the session with an application error code and a reason (CLOSE_WEBTRANSPORT_SESSION capsule). Its streams are aborted.</summary>
    /// <param name="errorCode">The application error code.</param>
    /// <param name="reason">The reason, at most 1024 bytes in UTF-8.</param>
    /// <param name="cancellationToken">The token to stop waiting for the peer to receive the capsule. The session still closes.</param>
    /// <remarks>
    /// The peer has 5 seconds to receive the capsule. Past this time, the CONNECT stream is aborted: the peer sees that the
    /// session ended abruptly.
    /// </remarks>
    public async ValueTask CloseAsync(uint errorCode = 0, string reason = "", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var capsule = Capsule.EncodeClose(errorCode, reason);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Terminate(new WebTransportCloseInfo(errorCode, reason), exception: null, closed.Task))
            return;

        // The token only cancels the wait, so the resources are released
        _ = CompleteCloseAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule), closed);
        await closed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task CompleteCloseAsync(byte[] frame, TaskCompletionSource closed)
    {
        try
        {
            await CompleteConnectStreamAsync(frame).ConfigureAwait(false);
            await CloseOwnedConnectionAsync().ConfigureAwait(false);
        }
        finally
        {
            closed.TrySetResult();
        }
    }

    /// <summary>Gets the statistics of the QUIC connection of the session.</summary>
    public MsQuicConnectionStatistics GetConnectionStatistics() => _connection.Quic.GetStatistics();

    /// <summary>Closes the session if it is open, with error code 0, and releases its resources.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        bool isOpen;
        lock (_lock)
        {
            isOpen = _isEstablished && !_isTerminated;
        }

        if (isOpen)
        {
            await CloseAsync().ConfigureAwait(false);
        }
        else
        {
            Terminate(closeInfo: null, new WebTransportException(WebTransportError.SessionClosed, "The session is disposed."));
        }

        // Another call of CloseAsync can still send its capsule, even when it closed the session after the check above
        if (_closeTask is { } closeTask)
        {
            await closeTask.ConfigureAwait(false);
        }

        // The session does not need the end of the CONNECT stream of the peer
        _connectStream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.WebTransportSessionGone);
        await _connectStream.DisposeAsync().ConfigureAwait(false);
        if (_ownsConnection)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task CloseOwnedConnectionAsync()
    {
        if (_ownsConnection)
        {
            await _connection.CloseAsync(Http3ErrorCode.NoError).ConfigureAwait(false);
        }
    }

    // Reads the capsules of the CONNECT stream until the session ends
    private async Task ReadConnectStreamAsync()
    {
        try
        {
            var (closeInfo, hasMoreData) = await ReadCapsulesAsync(_connectReader, OnDrain, OnDatagram).ConfigureAwait(false);

            // The capsule closes the session, before the end of the CONNECT stream. The end of the stream closes it too;
            // without a capsule, the error code is 0.
            var isClosedByPeer = Terminate(closeInfo ?? new WebTransportCloseInfo(0, ""), exception: null);
            if (closeInfo is not null)
            {
                if (hasMoreData || !await WaitForEndOfConnectStreamAsync().ConfigureAwait(false))
                    throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The CONNECT stream has data after the CLOSE_WEBTRANSPORT_SESSION capsule.");
            }

            if (isClosedByPeer)
            {
                // The endpoint that receives the capsule closes its side of the CONNECT stream
                await CompleteConnectStreamAsync(frame: null).ConfigureAwait(false);
                await CloseOwnedConnectionAsync().ConfigureAwait(false);
            }
        }
        catch (Http3ProtocolException ex)
        {
            _connectStream.Abort(MsQuicAbortDirection.Both, ex.ErrorCode);
            Terminate(closeInfo: null, new WebTransportException(WebTransportError.ProtocolError, ex.Message, ex));
            await CloseOwnedConnectionAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MsQuicException or ObjectDisposedException or InvalidOperationException)
        {
            // This endpoint closes the connection when the peer violates the protocol on another stream
            var exception = _connection.ProtocolException is { } violation
                ? new WebTransportException(WebTransportError.ProtocolError, violation.Message, violation)
                : new WebTransportException(WebTransportError.SessionReset, "The session ended abruptly.", ex);
            if (Terminate(closeInfo: null, exception))
            {
                await CloseOwnedConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    // Reads the capsules up to the one that closes the session, or to the end of the CONNECT stream (CloseInfo is then null).
    // HasMoreData is true when the DATA frame has more data after the capsule.
    internal static async Task<(WebTransportCloseInfo? CloseInfo, bool HasMoreData)> ReadCapsulesAsync(Http3FrameReader reader, Action onDrain, Action<ReadOnlyMemory<byte>> onDatagram)
    {
        var capsuleBuffer = new List<byte>();
        var capsules = new List<Capsule>();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var header = await reader.ReadFrameHeaderAsync(CancellationToken.None).ConfigureAwait(false);
            if (header is null)
            {
                // RFC 9297, section 3.3
                if (capsuleBuffer.Count > 0)
                    throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The CONNECT stream ends inside a capsule.");

                return (null, false);
            }

            var (type, length) = header.Value;
            if (type == Http3FrameType.Data)
            {
                // The capsules are parsed after each chunk: a capsule larger than MaxCapsuleSize is rejected once its
                // header is read, so the buffer stays bounded whatever the length of the DATA frame
                var remaining = length;
                while (remaining > 0)
                {
                    var read = await reader.ReadPayloadChunkAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, remaining)), CancellationToken.None).ConfigureAwait(false);
                    remaining -= read;
                    capsuleBuffer.AddRange(chunk.AsSpan(0, read));

                    // The capsules before an invalid one still apply, whatever the packets that carry them
                    Http3ProtocolException? invalidCapsuleException = null;
                    try
                    {
                        var consumed = Capsule.ReadCapsules(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(capsuleBuffer), capsules, MaxCapsuleSize);
                        capsuleBuffer.RemoveRange(0, consumed);
                    }
                    catch (Http3ProtocolException ex)
                    {
                        invalidCapsuleException = ex;
                    }

                    for (var i = 0; i < capsules.Count; i++)
                    {
                        var capsule = capsules[i];
                        switch (capsule.Type)
                        {
                            case Capsule.CloseWebTransportSession:
                                var (errorCode, reason) = Capsule.DecodeClose(capsule.Value.Span);
                                return (new WebTransportCloseInfo(errorCode, reason), HasMoreData: i < capsules.Count - 1 || capsuleBuffer.Count > 0 || remaining > 0);

                            case Capsule.DrainWebTransportSession:
                                onDrain();
                                break;

                            case Capsule.Datagram:
                                onDatagram(capsule.Value);
                                break;
                        }
                    }

                    if (invalidCapsuleException is not null)
                        throw invalidCapsuleException;

                    capsules.Clear();
                }
            }
            else if (type == Http3FrameType.Headers)
            {
                // Trailers
                await reader.SkipAsync(length, CancellationToken.None).ConfigureAwait(false);
            }
            else if (type is Http3FrameType.Settings or Http3FrameType.GoAway or Http3FrameType.MaxPushId or Http3FrameType.CancelPush or Http3FrameType.PushPromise || Http3FrameType.IsReservedHttp2Type(type))
            {
                throw new Http3ProtocolException(Http3ErrorCode.FrameUnexpected, $"Unexpected frame 0x{type:X} on the CONNECT stream.");
            }
            else
            {
                await reader.SkipAsync(length, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    // The peer ends the CONNECT stream after the capsule that closes the session: the wait is limited, as the session is
    // already closed. Returns false when the peer sends more data instead.
    private async Task<bool> WaitForEndOfConnectStreamAsync()
    {
        var readTask = _connectReader.ReadFrameHeaderAsync(CancellationToken.None).AsTask();
        ObserveException(readTask);
        try
        {
            return await readTask.WaitAsync(CloseTimeout).ConfigureAwait(false) is null;
        }
        catch (TimeoutException)
        {
            _connectStream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.WebTransportSessionGone);
        }
        catch (Exception ex) when (ex is MsQuicException or ObjectDisposedException or InvalidOperationException)
        {
            // The peer reset the stream or closed the connection, or the session is disposed
        }

        return true;
    }

    // Ends the writes of the CONNECT stream, after a last frame if any, and waits for the peer to acknowledge them. One
    // deadline covers the previous write, this one and the acknowledgment: past it, the CONNECT stream is aborted.
    private async Task CompleteConnectStreamAsync(byte[]? frame)
    {
        using var timeout = new CancellationTokenSource(CloseTimeout);
        try
        {
            await _connectStreamWriteLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (frame is null)
                {
                    _connectStream.CompleteWrites();
                }
                else
                {
                    // Canceling the write would reset the stream with the error code of the application streams
                    var writeTask = _connectStream.WriteAsync(frame, completeWrites: true, CancellationToken.None).AsTask();
                    ObserveException(writeTask);
                    await writeTask.WaitAsync(timeout.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                _connectStreamWriteLock.Release();
            }

            await _connectStream.WritesClosed.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _connectStream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.WebTransportSessionGone);
        }
        catch (Exception ex) when (ex is MsQuicException or InvalidOperationException)
        {
        }
    }

    internal void OnConnectionClosed(Exception exception)
    {
        Task? readTask;
        lock (_lock)
        {
            readTask = _readTask;
        }

        if (readTask is null || readTask.IsCompleted)
        {
            TerminateWithConnection(exception);
        }
        else
        {
            _ = TerminateOnceReadAsync(readTask, exception);
        }
    }

    // The bytes received before the end of the connection can contain the capsule that closes the session: the task that reads
    // them ends the session, and stops at the end of the CONNECT stream, which ends with the connection.
    private async Task TerminateOnceReadAsync(Task readTask, Exception exception)
    {
        try
        {
            await Task.WhenAny(readTask, _closed.Task).WaitAsync(CloseTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        TerminateWithConnection(exception);
    }

    internal void TerminateWithConnection(Exception exception)
    {
        Terminate(closeInfo: null, exception is Http3ProtocolException
            ? new WebTransportException(WebTransportError.ProtocolError, exception.Message, exception)
            : new WebTransportException(WebTransportError.SessionReset, "The connection of the session was closed.", exception));
    }

    internal void OnDrain() => _draining.TrySetResult();

    // The server does not process the requests from firstRejectedId: their response never comes (RFC 9114, section 5.2)
    internal void OnGoAway(long firstRejectedId)
    {
        OnDrain();
        lock (_lock)
        {
            if (_connection.IsServer || _isEstablished || SessionId < firstRejectedId)
                return;

            _isRejectedByGoAway = true;
        }

        // Ends the wait for the response in ConnectAsync
        _connectStream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.RequestCancelled);
    }

    internal void OnDatagram(ReadOnlyMemory<byte> payload)
    {
        _datagrams.Add(payload);
    }

    internal void OnIncomingStream(MsQuicStream stream, int headerLength)
    {
#pragma warning disable CA2000 // Dispose objects before losing scope: AcceptStreamAsync returns it, or it is disposed below
        var webTransportStream = new WebTransportStream(this, stream, headerLength, isOutbound: false);
#pragma warning restore CA2000
        if (!TryAddStream(webTransportStream) || !_incomingStreams.Writer.TryWrite(webTransportStream))
        {
            Discard(webTransportStream);
        }
    }

    private bool TryAddStream(WebTransportStream stream)
    {
        lock (_lock)
        {
            if (_isTerminated)
                return false;

            _streams.Add(stream);
            return true;
        }
    }

    internal void RemoveStream(WebTransportStream stream)
    {
        lock (_lock)
        {
            _streams.Remove(stream);
        }
    }

    // Ends the session once: its streams are reset, its queues are completed. Returns false when it already ended.
    // closeTask completes when CloseAsync sent the capsule: the end of the session can make the application dispose it at
    // the same moment, and DisposeAsync waits for the capsule.
    internal bool Terminate(WebTransportCloseInfo? closeInfo, WebTransportException? exception, Task? closeTask = null)
    {
        WebTransportStream[] streams;
        lock (_lock)
        {
            if (_isTerminated)
                return false;

            _isTerminated = true;
            _closeException = exception ?? new WebTransportException(WebTransportError.SessionClosed, "The session is closed.");
            _closeTask = closeTask;
            streams = [.. _streams];
            _streams.Clear();
        }

        // Its callbacks do not run on this thread
        _ = _endedCancellation.CancelAsync();
        foreach (var stream in streams)
        {
            if (!stream.IsCompleted)
            {
                stream.AbortSessionGone();
            }
        }

        // The peer gets the streams back in its limit once they are disposed
        _incomingStreams.Writer.TryComplete();
        while (_incomingStreams.Reader.TryRead(out var incomingStream))
        {
            Discard(incomingStream);
        }

        _datagrams.Complete();
        _connection.UnregisterSession(this);
        if (closeInfo is not null)
        {
            _closed.TrySetResult(closeInfo);
        }
        else
        {
            _closed.TrySetException(_closeException);

            // The application may not await Closed, and it does not get a session that is not established
            _ = _closed.Task.Exception;
        }

        return true;
    }

    private bool IsTerminated
    {
        get
        {
            lock (_lock)
            {
                return _isTerminated;
            }
        }
    }

    private void ThrowIfClosed()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_closeException is { } exception)
            throw exception;
    }

    private WebTransportException GetClosedException() => _closeException ?? new WebTransportException(WebTransportError.SessionClosed, "The session is closed.");
}
