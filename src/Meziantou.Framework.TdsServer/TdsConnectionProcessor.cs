using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Buffers;
using System.Buffers.Binary;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds;

internal sealed partial class TdsConnectionProcessor : IAsyncDisposable
{
    /// <summary>The content type of a TLS handshake record, the first byte a TDS 8.0 client sends.</summary>
    private const byte TlsHandshakeRecordType = 0x16;

    /// <summary>
    /// The number of canceled requests of a connection that can still be running when it reads the next request. Each
    /// holds its request, up to <see cref="TdsServerOptions.MaxMessageSize"/>.
    /// </summary>
    internal const int MaxAbandonedRequests = 8;

    /// <summary>The ALPN protocol identifier of TDS 8.0.</summary>
    private static readonly SslApplicationProtocol Tds80ApplicationProtocol = new("tds/8.0");

    private readonly TdsServerOptions _options;
    private readonly TdsAuthenticationDelegate _authenticationHandler;
    private readonly TdsQueryDelegate _queryHandler;
    private readonly ILogger _logger;
    private readonly string _connectionId;
    private readonly AbandonedRequests _abandonedRequests = new();

    // The socket of the connection, when the server accepted it itself, to notice that the client disconnects during the login
    private readonly Socket? _socket;

    // Set when the authentication handler did not stop when its token was canceled, so its items are disposed when it completes
    private bool _authenticationHandlerAbandoned;

    // The stream of an encrypted connection, disposed with it even when only the login is encrypted
    private SslStream? _sslStream;

    // Set once the client is authenticated
    private TdsTransactionManager? _transactions;
    private TdsConnectionClosedContext? _connectionClosedContext;

    // The TDS version negotiated with the client, and whether it negotiated JSONSUPPORT in LOGIN7, so it can read the
    // json type. Set once LOGIN7 is read, before any response to it.
    private TdsClientProtocol _protocol = TdsClientProtocol.Latest;

    public TdsConnectionProcessor(
        TdsServerOptions options,
        TdsAuthenticationDelegate authenticationHandler,
        TdsQueryDelegate queryHandler,
        ILogger logger,
        string connectionId,
        Socket? socket = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(authenticationHandler);
        ArgumentNullException.ThrowIfNull(queryHandler);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(connectionId);

        _options = options;
        _authenticationHandler = authenticationHandler;
        _queryHandler = queryHandler;
        _logger = logger;
        _connectionId = connectionId;
        _socket = socket;
    }

    /// <summary>Serves the connection until the client closes it.</summary>
    /// <param name="input">The stream to read the packets from.</param>
    /// <param name="output">The stream to write the packets to.</param>
    /// <param name="remoteEndPoint">The address of the client.</param>
    /// <param name="cancellationToken">A token that closes the connection at once, even when it is sending a response.</param>
    /// <param name="inputClosedToken">
    /// A token that is canceled when the client stops sending. It ends the login, and it cancels the running request when the
    /// connection does not read <paramref name="input"/>, whose end tells the same. It does not close the connection: a client
    /// can stop sending after its request, and still read the response.
    /// </param>
    /// <param name="stopToken">
    /// A token that closes the connection as soon as it is idle: it does not run a request, did not receive a part of the next
    /// one, and does not wait for the rows of a bulk load.
    /// </param>
    public async Task ProcessAsync(Stream input, Stream output, EndPoint remoteEndPoint, CancellationToken cancellationToken, CancellationToken inputClosedToken = default, CancellationToken stopToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(remoteEndPoint);

        // The client has a limited time to log in, so a client that connects and stalls does not hold the connection
        var loginTimeoutCancellationTokenSource = new CancellationTokenSource(_options.LoginTimeout, _options.TimeProvider);
        var loginCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource([cancellationToken, inputClosedToken, stopToken, loginTimeoutCancellationTokenSource.Token]);
        var loginCancellationToken = loginCancellationTokenSource.Token;
        var loginCompleted = false;
        try
        {
            // The first byte tells the two modes apart: a TDS 8.0 client (Encrypt=Strict) starts with a TLS
            // handshake record, any other client starts with a PRELOGIN packet. The byte is put back in front of
            // the stream so the TLS handshake or the packet reader sees the whole message.
            var firstByte = new byte[1];
            if (await input.ReadAsync(firstByte, loginCancellationToken).ConfigureAwait(false) == 0)
            {
                return;
            }

            using var transportInput = TdsTlsPacketStream.CreateRaw(input, output, firstByte);
            var connection = await LogInAsync(transportInput, output, strictEncryption: firstByte[0] == TlsHandshakeRecordType, remoteEndPoint, loginCancellationToken).ConfigureAwait(false);
            if (connection is null)
            {
                return;
            }

            loginCompleted = true;
            loginCancellationTokenSource.Dispose();
            loginTimeoutCancellationTokenSource.Dispose();

            if (connection.UsesMars)
            {
                await ProcessMarsSessionsAsync(connection, remoteEndPoint, cancellationToken, inputClosedToken, stopToken).ConfigureAwait(false);
                return;
            }

            await ProcessRequestsAsync(connection.Input, new TdsPacketWriter(connection.Output, connection.PacketSize), remoteEndPoint, connection, cancellationToken, closedToken: CancellationToken.None, inputClosedToken, stopToken).ConfigureAwait(false);
        }
        catch (AuthenticationException ex)
        {
            _logger.LogDebug(ex, "TLS authentication failed");
        }
        catch (OperationCanceledException ex) when (!loginCompleted && loginCancellationToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            if (inputClosedToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "The client disconnected during the login");
            }
            else if (stopToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "The server stopped during the login");
            }
            else
            {
                _logger.LogDebug(ex, "The client did not log in within {LoginTimeout}", _options.LoginTimeout);
            }
        }
        finally
        {
            loginCancellationTokenSource.Dispose();
            loginTimeoutCancellationTokenSource.Dispose();
            if (_sslStream is { } sslStream)
            {
                _sslStream = null;
                await sslStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Logs the client in. Returns <see langword="null"/> when the connection must be closed.</summary>
    /// <remarks>
    /// It is a method of its own, so that the connection does not hold the PRELOGIN and LOGIN7 messages, which can be as
    /// large as <see cref="TdsServerOptions.MaxMessageSize"/>, once the client is logged in.
    /// </remarks>
    private async Task<LoggedInConnection?> LogInAsync(Stream transportInput, Stream transportOutput, bool strictEncryption, EndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        var input = transportInput;
        var output = transportOutput;
        var packetSize = TdsPacketSize.GetSizeBeforeLogin(_options.PacketSize);
        var writer = new TdsPacketWriter(output, packetSize);
        var usingTls = false;
        var serverCertificate = _options.GetTlsCertificate();
        if (strictEncryption)
        {
            if (serverCertificate is null)
            {
                _logger.LogDebug("The client started a TLS handshake (TDS 8.0 strict encryption), but no TLS certificate is configured");
                return null;
            }

            _sslStream = await AuthenticateStrictAsync(transportInput, serverCertificate, cancellationToken).ConfigureAwait(false);
            usingTls = true;
            input = _sslStream;
            output = _sslStream;
            writer = new TdsPacketWriter(output, packetSize);
        }

        if (await NegotiatePreLoginAsync(input, writer, strictEncryption, serverCertificate is not null, cancellationToken).ConfigureAwait(false) is not { } preLogin)
        {
            return null;
        }

        if (preLogin.Encryption.UpgradeToTls)
        {
            _sslStream = await UpgradeToTlsAsync(transportInput, transportOutput, serverCertificate!, packetSize, _options.MaxMessageSize, isLoginOnly: preLogin.Encryption.DowngradeAfterLogin, cancellationToken).ConfigureAwait(false);
            usingTls = true;
            input = _sslStream;
            output = _sslStream;
            writer = new TdsPacketWriter(output, packetSize);
        }

        // Without encryption after the login, the client only encrypts the first packet of the LOGIN7 message ([MS-TDS] 3.2.5.3)
        var isLoginOnlyEncryption = preLogin.Encryption.DowngradeAfterLogin && usingTls;
        var loginPacket = await TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, cancellationToken, nextPacketsStream: isLoginOnlyEncryption ? transportInput : null).ConfigureAwait(false);
        if (isLoginOnlyEncryption)
        {
            // Everything that follows the LOGIN7 message, including a login error and the SSPI exchange, goes back to the raw
            // transport. The SslStream is disposed with the connection.
            usingTls = false;
            input = transportInput;
            output = transportOutput;
            writer = new TdsPacketWriter(output, packetSize);
        }

        if (loginPacket is null || loginPacket.Type != TdsPacketType.Login7)
        {
            await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Missing LOGIN7 packet", _protocol), cancellationToken).ConfigureAwait(false);
            return null;
        }

        TdsLoginRequest login;
        try
        {
            login = TdsLoginParser.Parse(loginPacket.Payload);

            // FEATUREEXT, which carries JSONSUPPORT, came with TDS 7.4: an older client cannot read the json type
            var tdsVersion = TdsClientProtocol.Negotiate(login.TdsVersion);
            _protocol = new TdsClientProtocol(tdsVersion, IsJsonSupported: login.JsonSupportVersion > 0 && tdsVersion >= TdsClientProtocol.Tds74);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to parse LOGIN7 payload");
            await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Invalid login packet", _protocol), cancellationToken).ConfigureAwait(false);
            return null;
        }

        var authenticationContext = new TdsAuthenticationContext
        {
            ConnectionId = _connectionId,
            RemoteEndPoint = remoteEndPoint,
            UserName = login.UserName,
            Password = login.Password,
            AuthenticationToken = login.AuthenticationToken,
            Database = login.Database,
            ApplicationName = login.ApplicationName,
            IsIntegratedSecurity = login.IsIntegratedSecurity,
            SspiToken = login.Sspi,
        };

        var authenticationResult = await AuthenticateAsync(input, writer, authenticationContext, cancellationToken).ConfigureAwait(false);
        if (authenticationResult is null)
        {
            return null;
        }

        if (!authenticationResult.IsAuthenticated)
        {
            await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateLoginError(authenticationResult, _protocol), cancellationToken).ConfigureAwait(false);
            return null;
        }

        // A transaction belongs to the connection, so its MARS sessions share it
        _transactions = new TdsTransactionManager(_options.TransactionHandler, _connectionId, remoteEndPoint, authenticationResult.UserContext, _protocol, _logger, _abandonedRequests.WaitForTransactionAsync);

        // The packet size that the login response announces applies to the messages that follow it
        var negotiatedPacketSize = TdsPacketSize.Negotiate(_options.PacketSize, login.PacketSize, usingTls, preLogin.UsesMars);
        await writer.WriteAsync(TdsPacketType.TabularResult, CreateLoginSuccessResponse(authenticationResult, negotiatedPacketSize, _protocol.IsJsonSupported ? login.JsonSupportVersion : (byte)0), cancellationToken).ConfigureAwait(false);
        return new LoggedInConnection(input, output, negotiatedPacketSize, preLogin.UsesMars, authenticationResult.UserContext, _transactions);
    }

    /// <summary>Reads the PRELOGIN message and answers it. Returns <see langword="null"/> when the connection must be closed.</summary>
    private async Task<(TdsPreLoginNegotiationResult Encryption, bool UsesMars)?> NegotiatePreLoginAsync(Stream input, TdsPacketWriter writer, bool strictEncryption, bool serverSupportsEncryption, CancellationToken cancellationToken)
    {
        var preLoginPacket = await TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, cancellationToken).ConfigureAwait(false);
        if (preLoginPacket is null)
        {
            return null;
        }

        if (preLoginPacket.Type != TdsPacketType.PreLogin)
        {
            _logger.LogDebug("Unexpected first TDS packet type {PacketType}", preLoginPacket.Type);
            await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Invalid pre-login sequence", _protocol), cancellationToken).ConfigureAwait(false);
            return null;
        }

        // The session of a TDS 8.0 client is already encrypted, so the ENCRYPTION option no longer negotiates anything and
        // clients ignore the value of the response. NOT_SUP states that no TLS upgrade follows.
        var clientEncryptionMode = TdsPreLoginEncryptionMode.NotSupported;
        var negotiationResult = new TdsPreLoginNegotiationResult(TdsPreLoginEncryptionMode.NotSupported, UpgradeToTls: false, DowngradeAfterLogin: false, RejectConnection: false);
        byte[] preLoginResponse;
        try
        {
            if (!strictEncryption)
            {
                clientEncryptionMode = TdsPreLoginMessage.ParseEncryptionMode(preLoginPacket.Payload);
                negotiationResult = TdsPreLoginEncryptionNegotiator.Negotiate(clientEncryptionMode, serverSupportsEncryption, serverRequiresEncryption: _options.RequireEncryption);
            }

            preLoginResponse = TdsPreLoginMessage.CreateResponse(preLoginPacket.Payload, negotiationResult.ResponseEncryptionMode);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to parse PRELOGIN payload");
            await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Invalid pre-login packet", _protocol), cancellationToken).ConfigureAwait(false);
            return null;
        }

        // The server answers PRELOGIN with a tabular result message ([MS-TDS] 2.2.6.5). The packets of the TLS handshake
        // that may follow are PRELOGIN packets.
        var usesMars = TdsSmpConnection.IsMarsRequested(preLoginPacket.Payload);
        await writer.WriteAsync(TdsPacketType.TabularResult, preLoginResponse, cancellationToken).ConfigureAwait(false);
        if (negotiationResult.RejectConnection)
        {
            _logger.LogDebug("PRELOGIN encryption negotiation failed. ClientMode={ClientMode}, ServerResponse={ServerResponse}", clientEncryptionMode, negotiationResult.ResponseEncryptionMode);
            return null;
        }

        return (negotiationResult, usesMars);
    }

    /// <summary>
    /// Ends the connection, once <see cref="ProcessAsync"/> completed and the transport is closed: waits for the canceled
    /// requests, rolls back the active transaction, then notifies that the connection is closed. It does not throw.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _abandonedRequests.WaitAsync().ConfigureAwait(false);

        if (_transactions is not null)
        {
            try
            {
                await _transactions.AbortAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception in transaction handler while rolling back the transaction of a closed connection");
            }

            _transactions.Dispose();
            _transactions = null;
        }

        if (_connectionClosedContext is { } context)
        {
            _connectionClosedContext = null;
            if (_options.ConnectionClosedHandler is { } handler)
            {
                try
                {
                    await handler(context, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unhandled exception in connection closed handler");
                }
            }
        }
    }

    /// <summary>Serves the requests of one session: the connection, or one MARS session of the connection.</summary>
    /// <param name="input">The stream to read the requests from.</param>
    /// <param name="writer">The writer of the responses.</param>
    /// <param name="remoteEndPoint">The address of the client.</param>
    /// <param name="connection">The connection of the session.</param>
    /// <param name="cancellationToken">A token that ends the session at once, even when it is sending a response.</param>
    /// <param name="closedToken">
    /// A token that is canceled when the client closes the session. The end of <paramref name="input"/> only says that the
    /// client does not send anything anymore: it may still read the response.
    /// </param>
    /// <param name="inputClosedToken">
    /// A token that is canceled when the client stops sending, possibly before <paramref name="input"/> is read to its end. It
    /// replaces the end of <paramref name="input"/> while the session does not read it.
    /// </param>
    /// <param name="stopToken">
    /// A token that ends the session as soon as it is idle: it does not run a request, did not receive a part of the next one,
    /// and does not wait for the rows of a bulk load.
    /// </param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "EndRequest disposes the requests, and AbandonRequest the canceled ones once they complete.")]
    private async Task ProcessRequestsAsync(Stream input, TdsPacketWriter writer, EndPoint remoteEndPoint, LoggedInConnection connection, CancellationToken cancellationToken, CancellationToken closedToken, CancellationToken inputClosedToken, CancellationToken stopToken)
    {
        Task<TdsPacket?>? pendingRead = null;
        TdsResponseWriter? response = null;
        RunningRequest? request = null;
        using var writeCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var readCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var closedSignal = new CancellationSignal(cancellationToken, closedToken);
        using var inputClosedSignal = new CancellationSignal(inputClosedToken);
        using var stopSignal = new CancellationSignal(stopToken);
        var readProgress = new TdsPacketReader.ReadProgress();
        try
        {
            var queuedPackets = new Queue<TdsPacket>();
            var queuedSize = 0L;
            TdsPendingBulkLoad? pendingBulkLoad = null;
            while (!cancellationToken.IsCancellationRequested)
            {
                if (queuedPackets.TryDequeue(out var packet))
                {
                    queuedSize -= GetQueuedSize(packet);
                }
                else
                {
                    pendingRead ??= ReadPacketAsync();
                    if (stopToken.CanBeCanceled && !pendingRead.IsCompleted)
                    {
                        // The client is already sending the next request, or it is about to send the rows of the bulk load that
                        // the server just accepted: they are served, unless they do not come in time
                        _ = await Task.WhenAny(pendingRead, stopSignal.Task).ConfigureAwait(false);
                        if (!pendingRead.IsCompleted && !readProgress.HasStarted && pendingBulkLoad is null)
                        {
                            return;
                        }
                    }

                    packet = await pendingRead.ConfigureAwait(false);
                    pendingRead = null;
                }

                if (packet is null)
                {
                    return;
                }

                // The rows of a bulk load directly follow its 'insert bulk' statement: any other message cancels it
                var requestBulkLoad = pendingBulkLoad;
                pendingBulkLoad = null;

                if (packet.Type == TdsPacketType.Attention)
                {
                    await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateAttentionResponse(_protocol), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (packet.Type is not (TdsPacketType.SqlBatch or TdsPacketType.Rpc or TdsPacketType.BulkLoad or TdsPacketType.TransactionManager))
                {
                    await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(50001, $"Unsupported packet type: {packet.Type}", _protocol), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // The request runs and sends its response while the connection keeps reading, so an ATTENTION packet sent by
                // the client in the middle of a long query is seen instead of waiting behind it. The request leaves this loop
                // even when its handler never awaits anything.
                var currentResponse = response = new TdsResponseWriter(writer, _protocol, writeCancellationTokenSource.Token);
                var currentRequest = request = new RunningRequest(requestBulkLoad, cancellationToken)
                {
                    TransactionOutcome = packet.Type == TdsPacketType.TransactionManager && TdsTransactionManager.EndsTransaction(packet.Payload) ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null,
                };
                currentRequest.Task = Task.Run(() => ProcessRequestAsync(packet, remoteEndPoint, connection, currentRequest, currentResponse), CancellationToken.None);

                var attentionReceived = false;
                var canRead = true;
                var isInputClosed = false;
                while (!request.Task.IsCompleted && !attentionReceived)
                {
                    // Tells that the client sent something, or that it does not send anything anymore
                    Task? inputTask = null;
                    if (canRead)
                    {
                        inputTask = pendingRead ??= ReadPacketAsync();
                    }
                    else if (!isInputClosed)
                    {
                        inputTask = inputClosedSignal.Task;
                    }

                    _ = await Task.WhenAny(request.Task, closedSignal.Task, inputTask ?? closedSignal.Task).ConfigureAwait(false);
                    if (request.Task.IsCompleted)
                    {
                        break;
                    }

                    if (closedSignal.Task.IsCompleted)
                    {
                        if (response.IsBuffered)
                        {
                            // The rest only depends on the client: sending it fails
                            break;
                        }

                        // Nobody is left to send the response to
                        return;
                    }

                    if (inputTask is not { IsCompleted: true })
                    {
                        continue;
                    }

                    if (canRead && pendingRead is not null)
                    {
                        if (!pendingRead.IsCompletedSuccessfully && response.IsBuffered)
                        {
                            // The response may still reach the client. The next iteration handles the end of the connection.
                            break;
                        }

                        var incomingPacket = await pendingRead.ConfigureAwait(false);
                        if (incomingPacket is not null)
                        {
                            if (incomingPacket.Type == TdsPacketType.Attention)
                            {
                                attentionReceived = true;
                                pendingRead = null;
                            }
                            else if (queuedPackets.Count == 0 || queuedSize + GetQueuedSize(incomingPacket) <= _options.MaxMessageSize)
                            {
                                // A client is not supposed to send another request before the current one completes, but keep
                                // the packet so it is served after the response instead of being dropped, and keep reading:
                                // the attention or the end of the connection may follow it
                                queuedPackets.Enqueue(incomingPacket);
                                queuedSize += GetQueuedSize(incomingPacket);
                                pendingRead = null;
                            }
                            else
                            {
                                // Do not buffer more requests. The task holds this one until the queued ones are served.
                                canRead = false;
                            }

                            continue;
                        }
                    }

                    // The client does not send anything anymore: it is gone, or it only reads the response. The request is
                    // canceled, but its response is sent when it completes anyway. The next iteration handles the end of the
                    // connection.
                    canRead = false;
                    isInputClosed = true;
                    if (!response.IsBuffered)
                    {
                        AbandonRequest(request, isDiscarded: false);
                        if (response.IsStreaming)
                        {
                            // The rows stop, so the response cannot be complete, and nothing tells whether the client still
                            // reads the packet being sent
                            return;
                        }
                    }
                }

                if (attentionReceived)
                {
                    // MS-TDS requires the attention to be acknowledged with a DONE token carrying DONE_ATTN. The handler is
                    // signalled and then abandoned: a handler that ignores its cancellation token must not keep the
                    // connection from acknowledging the attention and from serving the next request. The acknowledgment ends
                    // the response when it is being sent. The client does not expect any other response after it, so the
                    // requests it sent before the attention, if any, are canceled too.
                    queuedPackets.Clear();
                    queuedSize = 0;
                    AbandonRequest(request, isDiscarded: true);
                    if (request.TransactionOutcome is { } transactionOutcome)
                    {
                        // The handler can commit or roll back in spite of the cancellation. The client must know it before the
                        // acknowledgment: it would otherwise send its next requests in a transaction that ended.
                        _ = await Task.WhenAny(request.Task, transactionOutcome.Task, closedSignal.Task).ConfigureAwait(false);
                        if (closedSignal.Task.IsCompleted)
                        {
                            return;
                        }
                    }

                    await response.EndWithAttentionAsync().ConfigureAwait(false);

                    // Their buffers can be large, and the next request may come much later
                    request = null;
                    response = null;

                    // A client that cancels request after request while the handlers are slow to stop would make
                    // them pile up: stop reading until enough of them complete. A client that is gone cannot send more of
                    // them, and a closed session is counted until it ends, so it must not wait for the other ones.
                    using var waitCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closedToken, inputClosedToken);
                    try
                    {
                        await _abandonedRequests.WaitUntilFewerThanAsync(MaxAbandonedRequests, waitCancellationTokenSource.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    continue;
                }

                try
                {
                    await request.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (request.IsAbandoned || cancellationToken.IsCancellationRequested)
                {
                    // The client stopped sending while the request was running, or the connection is closing, and the handler stopped
                    return;
                }

                pendingBulkLoad = request.PendingBulkLoad;
                EndRequest(request);

                // Their buffers can be large, and the next request may come much later
                request = null;
                response = null;
            }
        }
        finally
        {
            // A closed MARS session does not close the connection
            if (!connection.UsesMars || cancellationToken.IsCancellationRequested)
            {
                connection.Transactions.OnConnectionClosing();
            }

            // An abandoned request may be sending its response: it must not use the streams once they are closed
            if (request is { Task.IsCompleted: false })
            {
                AbandonRequest(request, isDiscarded: true);
            }

            if (request is not null)
            {
                EndRequest(request);
            }

            await writeCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            if (response is not null)
            {
                await response.AbortAsync().ConfigureAwait(false);
            }

            await readCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            ObserveExceptions(pendingRead);
        }

        Task<TdsPacket?> ReadPacketAsync()
        {
            readProgress.HasStarted = false;
            return TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, readCancellationTokenSource.Token, progress: readProgress).AsTask();
        }

        // An empty message takes memory too
        static long GetQueuedSize(TdsPacket packet) => packet.Payload.Length + 128;
    }

    /// <summary>Runs a request and sends its response.</summary>
    private async Task ProcessRequestAsync(TdsPacket packet, EndPoint remoteEndPoint, LoggedInConnection connection, RunningRequest request, TdsResponseWriter response)
    {
        var cancellationToken = request.CancellationToken;
        if (packet.Type == TdsPacketType.TransactionManager)
        {
            await ProcessTransactionRequestAsync(connection.Transactions, request, packet, response, cancellationToken).ConfigureAwait(false);
            return;
        }

        // The previous request may be a canceled transaction request that is still running: it settles the transaction first
        await connection.Transactions.EnlistAsync(request, cancellationToken).ConfigureAwait(false);

        var rowEnds = new List<int>();
        var (payload, streamedResult, requestParameters) = await ExecuteRequestAsync(packet, remoteEndPoint, connection.UserContext, request, response.PayloadSizePerPacket, rowEnds, cancellationToken).ConfigureAwait(false);
        if (streamedResult is not null)
        {
            response.IsStreaming = true;
            await TdsStreamedResponse.WriteAsync(response, streamedResult, isRpc: packet.Type == TdsPacketType.Rpc, _logger, cancellationToken, requestParameters).ConfigureAwait(false);
        }
        else
        {
            await response.SendBufferedAsync(payload, rowEnds).ConfigureAwait(false);
        }
    }

    private async Task ProcessTransactionRequestAsync(TdsTransactionManager transactions, RunningRequest request, TdsPacket packet, TdsResponseWriter response, CancellationToken cancellationToken)
    {
        try
        {
            await transactions.ProcessAsync(request, packet.Payload, response.AppendTransactionResponseAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Unhandled exception in transaction handler");
            await response.AppendTransactionResponseAsync(TdsResponseSerializer.CreateTransactionResponse(endedTransactionId: null, committed: false, begunTransactionId: null, _protocol, TdsTransactionManager.CreateUnhandledExceptionError())).ConfigureAwait(false);
        }

        request.TransactionOutcome?.TrySetResult();
        await response.CompleteAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a request and returns its response: either the whole response, or a result whose rows are streamed, and the
    /// parameters of the request, which give the ordinals of the output parameters.
    /// </summary>
    private async Task<(byte[] Response, TdsQueryResult? StreamedResult, IReadOnlyList<TdsQueryParameter>? RequestParameters)> ExecuteRequestAsync(TdsPacket packet, EndPoint remoteEndPoint, ClaimsPrincipal? userContext, RunningRequest request, int payloadSizePerPacket, List<int> rowEnds, CancellationToken cancellationToken)
    {
        var isRpc = packet.Type == TdsPacketType.Rpc;
        try
        {
            if (packet.Type == TdsPacketType.BulkLoad)
            {
                return (await ExecuteBulkLoadAsync(packet, remoteEndPoint, userContext, request.PreviousBulkLoad, payloadSizePerPacket, cancellationToken).ConfigureAwait(false), null, null);
            }

            var queryContext = TdsQueryRequestParser.Parse(packet, _connectionId, remoteEndPoint, userContext, request.TransactionId);
            if (queryContext.HasTooManyParameters)
            {
                // The error of SQL Server
                return (CreateErrorResponse(8003, $"The incoming request has too many parameters. The server supports a maximum of {TdsQueryRequestParser.MaxParameterCount} parameters. Reduce the number of parameters and resend the request.", payloadSizePerPacket), null, null);
            }

            if (await TryExecuteBulkCopyCommandAsync(queryContext, request, payloadSizePerPacket, cancellationToken).ConfigureAwait(false) is { } bulkCopyResponse)
            {
                return (bulkCopyResponse, null, null);
            }

            TdsQueryResult queryResult;
            try
            {
                queryResult = TryGetTransactionLevelQueryResult(queryContext)
                    ?? await _queryHandler(queryContext, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception in query handler");
                queryResult = TdsQueryResult.FromError(new TdsQueryError
                {
                    Number = 50002,
                    State = 1,
                    Class = 16,
                    Message = "Unhandled query handler exception",
                });
            }

            if (queryResult.Error?.Exception is { } queryException)
            {
                // The client can cause it, for instance with an invalid CAST, and does not get the details
                _logger.LogDebug(queryException, "The evaluation of a query failed: {ErrorMessage}", queryResult.Error.Message);
            }

            return TdsStreamedResponse.IsStreamed(queryResult)
                ? ([], queryResult, queryContext.Parameters)
                : (TdsResponseSerializer.CreateQueryResponse(queryResult, payloadSizePerPacket, _protocol, isRpc, rowEnds, queryContext.Parameters), null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Request parsing and response serialization run on caller-supplied data, so a bad request
            // or a value that does not match its declared column type must not drop the connection.
            _logger.LogError(ex, "Failed to build the TDS response");
            rowEnds.Clear();
            return (CreateErrorResponse(50005, "Failed to build the query response", payloadSizePerPacket), null, null);
        }
    }

    /// <summary>
    /// SqlClient reads <c>@@TRANCOUNT</c> with <c>set @out = @@trancount</c> before it creates a savepoint or rolls
    /// back, and treats the transaction as gone when the value is not positive. The server answers it, since it is
    /// the one tracking the transaction.
    /// </summary>
    private static TdsQueryResult? TryGetTransactionLevelQueryResult(TdsQueryContext context)
    {
        if (context.RequestType is not TdsQueryRequestType.Rpc
            || !string.Equals(context.ProcedureName, "sp_executesql", StringComparison.OrdinalIgnoreCase)
            || context.Parameters is not [var statement, _, { IsOutput: true } output]
            || !string.Equals(statement.AsString()?.Trim(), $"set {output.Name} = @@trancount", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var result = new TdsQueryResult();
        result.OutputParameters.Add(new TdsOutputParameter(output.Name, TdsColumnType.Int32, context.TransactionId is null ? 0 : 1));
        return result;
    }

    /// <summary>
    /// Cancels the running request. The connection waits for it when it closes, and before its transaction ends. Nothing
    /// waits for the cancellation callbacks of the handler, which can block.
    /// </summary>
    /// <param name="request">The request, which may already be abandoned.</param>
    /// <param name="isDiscarded">Whether the response of the request is not sent, so the request must not start if it did not yet.</param>
    private void AbandonRequest(RunningRequest request, bool isDiscarded)
    {
        var cancellation = request.IsAbandoned ? null : request.Abandon();
        if (isDiscarded)
        {
            request.Discard();
        }

        if (cancellation is not null)
        {
            _abandonedRequests.Add(request, AbandonAsync(request, cancellation));
        }

        async Task AbandonAsync(RunningRequest request, Task cancellation)
        {
            try
            {
                await cancellation.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception in a cancellation callback of a handler");
            }

            // A handler may use the token until it completes, and its callbacks may still be running after it completed
            await request.Task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            request.Dispose();
        }
    }

    /// <summary>Releases a request that completed, or that is abandoned.</summary>
    private void EndRequest(RunningRequest request)
    {
        // The token of the connection may have canceled the request, whose callbacks may then still be running
        if (!request.IsAbandoned && !request.TryDispose())
        {
            AbandonRequest(request, isDiscarded: false);
        }
    }

    private static void ObserveExceptions(Task? task)
    {
        if (task is null)
            return;

        _ = task.ContinueWith(static completedTask => _ = completedTask.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Performs the TLS handshake that opens a TDS 8.0 connection, before any TDS packet.</summary>
    /// <remarks>The protocol versions are left to the operating system, so TLS 1.3 is used when it supports it.</remarks>
    private static async Task<SslStream> AuthenticateStrictAsync(Stream transport, X509Certificate2 certificate, CancellationToken cancellationToken)
    {
        var sslStream = new SslStream(transport, leaveInnerStreamOpen: true);
        try
        {
            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ClientCertificateRequired = false,
                ApplicationProtocols = [Tds80ApplicationProtocol],
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await sslStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return sslStream;
    }

    [SuppressMessage("Security", "CA5398:Do not hardcode SslProtocols", Justification = "SqlClient interoperability with TDS-over-TLS requires TLS 1.2 during PRELOGIN encryption upgrade.")]
    private static async Task<SslStream> UpgradeToTlsAsync(Stream input, Stream output, X509Certificate2 certificate, int packetSize, int maxMessageSize, bool isLoginOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(certificate);

        var baseStream = new TdsTlsPacketStream(input, output, packetSize, maxMessageSize);
        var sslStream = new SslStream(baseStream, leaveInnerStreamOpen: true);
        try
        {
            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await sslStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        baseStream.SwitchToRawMode(stopsAtTlsRecords: isLoginOnly);
        return sslStream;
    }

    /// <summary>A connection whose client is logged in.</summary>
    private sealed record LoggedInConnection(Stream Input, Stream Output, int PacketSize, bool UsesMars, ClaimsPrincipal? UserContext, TdsTransactionManager Transactions);

    /// <summary>A task that completes when one of the tokens is canceled.</summary>
    private sealed class CancellationSignal : IDisposable
    {
        private readonly TaskCompletionSource _taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _registration1;
        private readonly CancellationTokenRegistration _registration2;

        public CancellationSignal(CancellationToken token1, CancellationToken token2 = default)
        {
            _registration1 = token1.UnsafeRegister(static state => ((TaskCompletionSource)state!).TrySetResult(), _taskCompletionSource);
            _registration2 = token2.UnsafeRegister(static state => ((TaskCompletionSource)state!).TrySetResult(), _taskCompletionSource);
        }

        public Task Task => _taskCompletionSource.Task;

        public void Dispose()
        {
            _registration1.Dispose();
            _registration2.Dispose();
        }
    }

    /// <summary>A request being processed.</summary>
    private sealed class RunningRequest : ITdsTransactionRequest, IDisposable
    {
        // Not linked to the token of the connection: the callbacks of the handler must not delay, or fail, its cancellation
        private readonly CancellationTokenSource _cancellationTokenSource = new();
        private readonly CancellationTokenRegistration _connectionRegistration;
        private readonly Lock _cancellationLock = new();
        private Task? _cancellation;
        private long _transactionId;
        private volatile bool _isDiscarded;

        /// <summary>Initializes a new instance of the <see cref="RunningRequest"/> class.</summary>
        /// <param name="previousBulkLoad">The <c>insert bulk</c> statement that directly precedes the request.</param>
        /// <param name="connectionToken">The token of the connection. The token of the request is canceled when its cancellation returns.</param>
        public RunningRequest(TdsPendingBulkLoad? previousBulkLoad, CancellationToken connectionToken)
        {
            PreviousBulkLoad = previousBulkLoad;
            _connectionRegistration = connectionToken.UnsafeRegister(static state => _ = ((RunningRequest)state!).CancelAsync(), this);
        }

        public Task Task { get; set; } = Task.CompletedTask;

        public CancellationToken CancellationToken => _cancellationTokenSource.Token;

        /// <summary>Gets a value indicating whether <see cref="Abandon"/> was called. Only the loop that reads the requests uses it.</summary>
        public bool IsAbandoned { get; private set; }

        /// <summary>Gets the <c>insert bulk</c> statement that directly precedes the request.</summary>
        public TdsPendingBulkLoad? PreviousBulkLoad { get; }

        /// <summary>Gets or sets the <c>insert bulk</c> statement that the request is, whose rows the client sends next.</summary>
        public TdsPendingBulkLoad? PendingBulkLoad { get; set; }

        /// <summary>
        /// Gets the completion of the transaction, when the request ends it: it completes once the response that tells the outcome
        /// is written, before the client reads it. It never completes when the request fails or is canceled: its task does.
        /// </summary>
        public TaskCompletionSource? TransactionOutcome { get; init; }

        /// <inheritdoc/>
        public long? TransactionId
        {
            get => Interlocked.Read(ref _transactionId) is var id and not 0 ? id : null;
            set => Interlocked.Exchange(ref _transactionId, value ?? 0);
        }

        /// <inheritdoc/>
        public bool IsDiscarded => _isDiscarded;

        /// <summary>Cancels the request, and returns the task that runs the cancellation callbacks.</summary>
        public Task Abandon()
        {
            IsAbandoned = true;
            return CancelAsync();
        }

        /// <summary>Cancels the token at once, and runs the callbacks on the thread pool. All the calls return the task of the callbacks.</summary>
        private Task CancelAsync()
        {
            lock (_cancellationLock)
            {
                return _cancellation ??= _cancellationTokenSource.CancelAsync();
            }
        }

        /// <summary>Prevents the request from starting, once it is canceled.</summary>
        public void Discard() => _isDiscarded = true;

        /// <summary>Disposes the request, unless it was canceled: its callbacks may still be running.</summary>
        public bool TryDispose()
        {
            _connectionRegistration.Dispose();
            if (_cancellationTokenSource.IsCancellationRequested)
            {
                return false;
            }

            _cancellationTokenSource.Dispose();
            return true;
        }

        public void Dispose()
        {
            _connectionRegistration.Dispose();
            _cancellationTokenSource.Dispose();
        }
    }

    /// <summary>The canceled requests of the connection, and its closed MARS sessions, that did not complete yet. The MARS sessions share it.</summary>
    private sealed class AbandonedRequests
    {
        private readonly Lock _lock = new();

        // Several requests can have the same task: the runtime shares the completed ones
        private readonly HashSet<AbandonedTask> _tasks = [];
        private TaskCompletionSource? _removed;

        public void Add(RunningRequest? request, Task task)
        {
            var abandonedTask = new AbandonedTask(request, task);
            lock (_lock)
            {
                _tasks.Add(abandonedTask);
            }

            _ = task.ContinueWith((_, state) => Remove((AbandonedTask)state!), abandonedTask, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        /// <summary>
        /// Counts a session that the client closed as an abandoned request until it completes. The session abandons its request
        /// a little after it is closed, so the client could otherwise open the next session, or end the transaction, before the
        /// request is counted.
        /// </summary>
        public void AddClosedSession(Task sessionTask) => Add(request: null, sessionTask);

        /// <summary>Waits until fewer than <paramref name="count"/> requests are running.</summary>
        public async Task WaitUntilFewerThanAsync(int count, CancellationToken cancellationToken)
        {
            while (true)
            {
                Task removed;
                lock (_lock)
                {
                    if (_tasks.Count < count)
                    {
                        return;
                    }

                    _removed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    removed = _removed.Task;
                }

                await removed.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Waits for the canceled requests that run in a transaction.</summary>
        public async Task WaitForTransactionAsync(long transactionId, CancellationToken cancellationToken)
        {
            while (true)
            {
                Task[] tasks;
                lock (_lock)
                {
                    // A closed session may be about to abandon its request
                    tasks = [.. _tasks.Where(item => !item.Task.IsCompleted && (item.Request is null || item.Request.TransactionId == transactionId)).Select(item => item.Task)];
                }

                if (tasks.Length == 0)
                {
                    return;
                }

                await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        /// <summary>Waits for the requests. No request is added anymore: the connection is closed.</summary>
        public async Task WaitAsync()
        {
            Task[] tasks;
            lock (_lock)
            {
                tasks = [.. _tasks.Select(item => item.Task)];
            }

            await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        private void Remove(AbandonedTask task)
        {
            _ = task.Task.Exception;
            TaskCompletionSource? removed;
            lock (_lock)
            {
                _tasks.Remove(task);
                removed = _removed;
                _removed = null;
            }

            removed?.TrySetResult();
        }

        /// <summary>A task, with its request. A closed session does not have one.</summary>
        private sealed class AbandonedTask(RunningRequest? request, Task task)
        {
            public RunningRequest? Request => request;

            public Task Task => task;
        }
    }

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Transport streams are owned and disposed by the caller.")]
    private sealed class TdsTlsPacketStream : Stream
    {
        private const int TlsRecordHeaderLength = 5;

        private readonly Stream _readStream;
        private readonly Stream _writeStream;
        private readonly TdsPacketWriter _packetWriter;
        private readonly int _maxMessageSize;
        private ReadOnlyMemory<byte> _pendingReadPayload;
        private bool _useTdsPacketMode = true;
        private bool _stopsAtTlsRecords;
        private readonly byte[] _tlsRecordHeader = new byte[TlsRecordHeaderLength];
        private int _tlsRecordHeaderReceived;
        private int _tlsRecordRemaining;

        /// <summary>Creates a stream that reads <paramref name="bufferedData"/> and then the transport as-is, without TDS packet framing.</summary>
        public static TdsTlsPacketStream CreateRaw(Stream readStream, Stream writeStream, ReadOnlyMemory<byte> bufferedData)
        {
            return new TdsTlsPacketStream(readStream, writeStream, TdsServerOptions.MinimumPacketSize, TdsServerOptions.MaximumPacketSize)
            {
                _useTdsPacketMode = false,
                _pendingReadPayload = bufferedData,
            };
        }

        public TdsTlsPacketStream(Stream readStream, Stream writeStream, int packetSize, int maxMessageSize)
        {
            ArgumentNullException.ThrowIfNull(readStream);
            ArgumentNullException.ThrowIfNull(writeStream);

            _readStream = readStream;
            _writeStream = writeStream;
            _packetWriter = new TdsPacketWriter(writeStream, packetSize);
            _maxMessageSize = maxMessageSize;
        }

        public override bool CanRead => _readStream.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => _writeStream.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int ReadTimeout
        {
            get => _readStream.ReadTimeout;
            set => _readStream.ReadTimeout = value;
        }

        public override int WriteTimeout
        {
            get => _writeStream.WriteTimeout;
            set => _writeStream.WriteTimeout = value;
        }

        public override void Flush()
        {
            _writeStream.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return _writeStream.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            var rentedBuffer = ArrayPool<byte>.Shared.Rent(buffer.Length);
            try
            {
                var readLength = ReadCoreAsync(rentedBuffer.AsMemory(0, buffer.Length), cancellationToken: default).AsTask().GetAwaiter().GetResult();
                rentedBuffer.AsSpan(0, readLength).CopyTo(buffer);
                return readLength;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rentedBuffer);
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return ReadCoreAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            WriteAsync(buffer.ToArray(), cancellationToken: default).AsTask().GetAwaiter().GetResult();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_useTdsPacketMode)
            {
                return _packetWriter.WriteAsync(TdsPacketType.PreLogin, buffer, cancellationToken);
            }

            return _writeStream.WriteAsync(buffer, cancellationToken);
        }

        private async ValueTask<int> ReadCoreAsync(Memory<byte> destination, CancellationToken cancellationToken)
        {
            if (destination.IsEmpty)
            {
                return 0;
            }

            if (!_useTdsPacketMode)
            {
                if (_stopsAtTlsRecords)
                {
                    var remaining = _tlsRecordRemaining > 0 ? _tlsRecordRemaining : TlsRecordHeaderLength - _tlsRecordHeaderReceived;
                    destination = destination[..Math.Min(destination.Length, remaining)];
                }

                int readLength;
                if (_pendingReadPayload.IsEmpty)
                {
                    readLength = await _readStream.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    readLength = Math.Min(destination.Length, _pendingReadPayload.Length);
                    _pendingReadPayload[..readLength].CopyTo(destination);
                    _pendingReadPayload = _pendingReadPayload[readLength..];
                }

                if (_stopsAtTlsRecords)
                {
                    OnTlsBytesRead(destination.Span[..readLength]);
                }

                return readLength;
            }

            if (_pendingReadPayload.IsEmpty)
            {
                while (true)
                {
                    var packet = await TdsPacketReader.ReadAsync(_readStream, _maxMessageSize, cancellationToken).ConfigureAwait(false);
                    if (packet is null)
                    {
                        return 0;
                    }

                    _pendingReadPayload = packet.Payload;
                    if (!_pendingReadPayload.IsEmpty)
                    {
                        break;
                    }
                }
            }

            var bytesToCopy = Math.Min(destination.Length, _pendingReadPayload.Length);
            _pendingReadPayload[..bytesToCopy].CopyTo(destination);
            _pendingReadPayload = _pendingReadPayload[bytesToCopy..];
            return bytesToCopy;
        }

        /// <summary>Follows the TLS records: a header, whose last two bytes are the length of the data that comes next.</summary>
        private void OnTlsBytesRead(ReadOnlySpan<byte> data)
        {
            if (_tlsRecordRemaining > 0)
            {
                _tlsRecordRemaining -= data.Length;
                return;
            }

            data.CopyTo(_tlsRecordHeader.AsSpan(_tlsRecordHeaderReceived));
            _tlsRecordHeaderReceived += data.Length;
            if (_tlsRecordHeaderReceived == TlsRecordHeaderLength)
            {
                _tlsRecordHeaderReceived = 0;
                _tlsRecordRemaining = BinaryPrimitives.ReadUInt16BigEndian(_tlsRecordHeader.AsSpan(3));
            }
        }

        /// <summary>Reads and writes the transport without TDS packets, once the TLS handshake is complete.</summary>
        /// <param name="stopsAtTlsRecords">
        /// Whether a read returns at most the end of the current TLS record. <see cref="SslStream"/> reads as much as it can, and
        /// would otherwise take the bytes that the client sends in clear text after its last record.
        /// </param>
        public void SwitchToRawMode(bool stopsAtTlsRecords)
        {
            _useTdsPacketMode = false;
            _stopsAtTlsRecords = stopsAtTlsRecords;
        }
    }
}
