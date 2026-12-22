using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Buffers;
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

    public async Task ProcessAsync(Stream input, Stream output, EndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(remoteEndPoint);

        var loginPacketSize = TdsPacketSize.GetSizeBeforeLogin(_options.PacketSize);
        var writer = new TdsPacketWriter(output, loginPacketSize);
        SslStream? sslStream = null;
        var usingTls = false;
        TdsPreLoginNegotiationResult? negotiationResult;

        // The client has a limited time to log in, so a client that connects and stalls does not hold the connection
        var loginCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_options.LoginTimeout != Timeout.InfiniteTimeSpan)
        {
            loginCancellationTokenSource.CancelAfter(_options.LoginTimeout);
        }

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
            var transportOutput = output;
            input = transportInput;
            var serverCertificate = _options.GetTlsCertificate();
            var strictEncryption = firstByte[0] == TlsHandshakeRecordType;
            if (strictEncryption)
            {
                if (serverCertificate is null)
                {
                    _logger.LogDebug("The client started a TLS handshake (TDS 8.0 strict encryption), but no TLS certificate is configured");
                    return;
                }

                sslStream = await AuthenticateStrictAsync(transportInput, serverCertificate, loginCancellationToken).ConfigureAwait(false);
                usingTls = true;
                input = sslStream;
                output = sslStream;
                writer = new TdsPacketWriter(output, loginPacketSize);
            }

            var preLoginPacket = await TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, loginCancellationToken).ConfigureAwait(false);
            if (preLoginPacket is null)
            {
                return;
            }

            if (preLoginPacket.Type != TdsPacketType.PreLogin)
            {
                _logger.LogDebug("Unexpected first TDS packet type {PacketType}", preLoginPacket.Type);
                await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Invalid pre-login sequence", _protocol), loginCancellationToken).ConfigureAwait(false);
                return;
            }

            TdsPreLoginEncryptionMode clientEncryptionMode;
            byte[] preLoginResponse;
            try
            {
                if (strictEncryption)
                {
                    // The session is already encrypted, so the ENCRYPTION option no longer negotiates anything and
                    // clients ignore the value of the response. NOT_SUP states that no TLS upgrade follows.
                    clientEncryptionMode = TdsPreLoginEncryptionMode.NotSupported;
                    negotiationResult = new(TdsPreLoginEncryptionMode.NotSupported, UpgradeToTls: false, DowngradeAfterLogin: false, RejectConnection: false);
                }
                else
                {
                    clientEncryptionMode = TdsPreLoginMessage.ParseEncryptionMode(preLoginPacket.Payload);
                    negotiationResult = TdsPreLoginEncryptionNegotiator.Negotiate(
                        clientEncryptionMode,
                        serverSupportsEncryption: serverCertificate is not null,
                        serverRequiresEncryption: _options.RequireEncryption);
                }

                preLoginResponse = TdsPreLoginMessage.CreateResponse(preLoginPacket.Payload, negotiationResult.Value.ResponseEncryptionMode);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to parse PRELOGIN payload");
                await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Invalid pre-login packet", _protocol), loginCancellationToken).ConfigureAwait(false);
                return;
            }

            // The server answers PRELOGIN with a tabular result message ([MS-TDS] 2.2.6.5). The packets of the TLS handshake
            // that may follow are PRELOGIN packets.
            await writer.WriteAsync(TdsPacketType.TabularResult, preLoginResponse, loginCancellationToken).ConfigureAwait(false);
            if (negotiationResult.Value.RejectConnection)
            {
                _logger.LogDebug("PRELOGIN encryption negotiation failed. ClientMode={ClientMode}, ServerResponse={ServerResponse}", clientEncryptionMode, negotiationResult.Value.ResponseEncryptionMode);
                return;
            }

            if (negotiationResult.Value.UpgradeToTls)
            {
                sslStream = await UpgradeToTlsAsync(transportInput, transportOutput, serverCertificate!, loginPacketSize, _options.MaxMessageSize, loginCancellationToken).ConfigureAwait(false);
                usingTls = true;
                input = sslStream;
                output = sslStream;
                writer = new TdsPacketWriter(output, loginPacketSize);
            }

            var loginPacket = await TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, loginCancellationToken).ConfigureAwait(false);
            if (loginPacket is null || loginPacket.Type != TdsPacketType.Login7)
            {
                await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Missing LOGIN7 packet", _protocol), loginCancellationToken).ConfigureAwait(false);
                return;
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
                await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(18456, "Invalid login packet", _protocol), loginCancellationToken).ConfigureAwait(false);
                return;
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

            var authenticationResult = await AuthenticateAsync(input, writer, authenticationContext, loginCancellationToken).ConfigureAwait(false);
            if (authenticationResult is null)
            {
                return;
            }

            if (!authenticationResult.IsAuthenticated)
            {
                await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateLoginError(authenticationResult, _protocol), loginCancellationToken).ConfigureAwait(false);
                return;
            }

            // The handler accepted the login, so it may already hold resources for the connection, even when the
            // response cannot be sent. A transaction belongs to the connection, so its MARS sessions share it.
            _connectionClosedContext = new TdsConnectionClosedContext
            {
                ConnectionId = _connectionId,
                RemoteEndPoint = remoteEndPoint,
                UserContext = authenticationResult.UserContext,
            };
            _transactions = new TdsTransactionManager(_options.TransactionHandler, _connectionId, remoteEndPoint, authenticationResult.UserContext, _protocol);

            if (negotiationResult.Value.DowngradeAfterLogin && usingTls)
            {
                // The client asked for encryption of the login packet only, so the rest of the session goes back
                // to the raw transport. Keep the SslStream reference so the finally block still disposes it.
                usingTls = false;
                input = transportInput;
                output = transportOutput;
                writer = new TdsPacketWriter(output, loginPacketSize);
            }

            // The packet size that the login response announces applies to the messages that follow it
            var usesMars = TdsSmpConnection.IsMarsRequested(preLoginPacket.Payload);
            var packetSize = TdsPacketSize.Negotiate(_options.PacketSize, login.PacketSize, usingTls, usesMars);
            await writer.WriteAsync(TdsPacketType.TabularResult, CreateLoginSuccessResponse(authenticationResult, packetSize, _protocol.IsJsonSupported ? login.JsonSupportVersion : (byte)0), loginCancellationToken).ConfigureAwait(false);
            loginCompleted = true;
            loginCancellationTokenSource.Dispose();

            if (usesMars)
            {
                await ProcessMarsSessionsAsync(input, output, packetSize, remoteEndPoint, authenticationResult, _transactions, cancellationToken).ConfigureAwait(false);
                return;
            }

            writer = new TdsPacketWriter(output, packetSize);
            await ProcessRequestsAsync(input, writer, remoteEndPoint, authenticationResult, _transactions, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationException ex)
        {
            _logger.LogDebug(ex, "TLS authentication failed");
        }
        catch (OperationCanceledException ex) when (!loginCompleted && loginCancellationToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "The client did not log in within {LoginTimeout}", _options.LoginTimeout);
        }
        finally
        {
            loginCancellationTokenSource.Dispose();
            if (sslStream is not null)
            {
                await sslStream.DisposeAsync().ConfigureAwait(false);
            }
        }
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
    private async Task ProcessRequestsAsync(Stream input, TdsPacketWriter writer, EndPoint remoteEndPoint, TdsAuthenticationResult authenticationResult, TdsTransactionManager transactions, CancellationToken cancellationToken)
    {
        Task<TdsPacket?>? pendingRead = null;
        TdsResponseWriter? response = null;
        using var writeCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var session = new TdsSessionState();
        try
        {
            TdsPacket? bufferedPacket = null;
            while (!cancellationToken.IsCancellationRequested)
            {
                TdsPacket? packet;
                if (bufferedPacket is not null)
                {
                    packet = bufferedPacket;
                    bufferedPacket = null;
                }
                else if (pendingRead is not null)
                {
                    var completedRead = pendingRead;
                    pendingRead = null;
                    packet = await completedRead.ConfigureAwait(false);
                }
                else
                {
                    packet = await TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, cancellationToken).ConfigureAwait(false);
                }

                if (packet is null)
                {
                    return;
                }

                if (packet.Type == TdsPacketType.Attention)
                {
                    await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateAttentionResponse(_protocol), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (packet.Type == TdsPacketType.TransactionManager)
                {
                    await writer.WriteAsync(TdsPacketType.TabularResult, await ProcessTransactionRequestAsync(transactions, packet, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (packet.Type != TdsPacketType.SqlBatch && packet.Type != TdsPacketType.Rpc && packet.Type != TdsPacketType.BulkLoad)
                {
                    await writer.WriteAsync(TdsPacketType.TabularResult, TdsResponseSerializer.CreateProtocolError(50001, $"Unsupported packet type: {packet.Type}", _protocol), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // The request runs and sends its response while the connection keeps reading, so an ATTENTION packet
                // sent by the client in the middle of a long query is seen instead of waiting behind it. AbandonRequest
                // takes over the ownership of the cancellation token source, hence the null assignments.
                response = new TdsResponseWriter(writer, _protocol, writeCancellationTokenSource.Token);
                var requestCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                try
                {
                    var executionTask = ProcessRequestAsync(packet, remoteEndPoint, authenticationResult.UserContext, session, transactions.TransactionId, response, requestCancellationTokenSource.Token);
                    var attentionReceived = false;
                    while (!executionTask.IsCompleted && !attentionReceived && bufferedPacket is null)
                    {
                        pendingRead ??= TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, cancellationToken).AsTask();
                        if (await Task.WhenAny(executionTask, pendingRead).ConfigureAwait(false) != pendingRead)
                        {
                            break;
                        }

                        if (response.IsBuffered && (!pendingRead.IsCompletedSuccessfully || await pendingRead.ConfigureAwait(false) is null))
                        {
                            // The client does not send anything anymore, but it may still read the response. The next
                            // iteration handles the end of the connection.
                            break;
                        }

                        var concurrentRead = pendingRead;
                        pendingRead = null;

                        TdsPacket? incomingPacket;
                        try
                        {
                            incomingPacket = await concurrentRead.ConfigureAwait(false);
                        }
                        catch
                        {
                            AbandonRequest(requestCancellationTokenSource, executionTask);
                            requestCancellationTokenSource = null;
                            throw;
                        }

                        if (incomingPacket is null)
                        {
                            // The client is gone, so there is nobody left to send the response to.
                            AbandonRequest(requestCancellationTokenSource, executionTask);
                            requestCancellationTokenSource = null;
                            return;
                        }

                        if (incomingPacket.Type == TdsPacketType.Attention)
                        {
                            attentionReceived = true;
                        }
                        else
                        {
                            // A client is not supposed to send another request before the current one completes,
                            // but keep the packet so it is served after the response instead of being dropped.
                            bufferedPacket = incomingPacket;
                        }
                    }

                    if (attentionReceived)
                    {
                        // MS-TDS requires the attention to be acknowledged with a DONE token carrying DONE_ATTN.
                        // The handler is signalled and then abandoned: a handler that ignores its cancellation
                        // token must not keep the connection from acknowledging the attention and from serving
                        // the next request. The acknowledgment ends the response when it is being sent.
                        AbandonRequest(requestCancellationTokenSource, executionTask);
                        requestCancellationTokenSource = null;
                        await response.EndWithAttentionAsync().ConfigureAwait(false);

                        // A client that cancels request after request while the handlers are slow to stop would make
                        // them pile up: stop reading until enough of them complete
                        await _abandonedRequests.WaitUntilFewerThanAsync(MaxAbandonedRequests, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    await executionTask.ConfigureAwait(false);
                }
                finally
                {
                    requestCancellationTokenSource?.Dispose();
                }
            }
        }
        finally
        {
            // An abandoned request may be sending its response: it must not use the streams once they are closed
            await writeCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            if (response is not null)
            {
                await response.AbortAsync().ConfigureAwait(false);
            }

            ObserveExceptions(pendingRead);
        }
    }

    private async Task<byte[]> ProcessTransactionRequestAsync(TdsTransactionManager transactions, TdsPacket packet, CancellationToken cancellationToken)
    {
        try
        {
            return await transactions.ProcessAsync(packet.Payload, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Unhandled exception in transaction handler");
            return TdsResponseSerializer.CreateTransactionResponse(endedTransactionId: null, committed: false, begunTransactionId: null, _protocol, new TdsQueryError
            {
                Number = 50002,
                Message = "Unhandled transaction handler exception",
            });
        }
    }

    /// <summary>Runs a request and sends its response.</summary>
    private async Task ProcessRequestAsync(TdsPacket packet, EndPoint remoteEndPoint, ClaimsPrincipal? userContext, TdsSessionState session, long? transactionId, TdsResponseWriter response, CancellationToken cancellationToken)
    {
        var rowEnds = new List<int>();
        var (payload, streamedResult, requestParameters) = await ExecuteRequestAsync(packet, remoteEndPoint, userContext, session, transactionId, response.PayloadSizePerPacket, rowEnds, cancellationToken).ConfigureAwait(false);
        if (streamedResult is not null)
        {
            // Rows that complete synchronously, sent to a client that reads them fast enough, would keep the connection
            // from reading the packets of the client
            await Task.Yield();
            await TdsStreamedResponse.WriteAsync(response, streamedResult, isRpc: packet.Type == TdsPacketType.Rpc, _logger, cancellationToken, requestParameters).ConfigureAwait(false);
        }
        else
        {
            await response.SendBufferedAsync(payload, rowEnds).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs a request and returns its response: either the whole response, or a result whose rows are streamed, and the
    /// parameters of the request, which give the ordinals of the output parameters.
    /// </summary>
    private async Task<(byte[] Response, TdsQueryResult? StreamedResult, IReadOnlyList<TdsQueryParameter>? RequestParameters)> ExecuteRequestAsync(TdsPacket packet, EndPoint remoteEndPoint, ClaimsPrincipal? userContext, TdsSessionState session, long? transactionId, int payloadSizePerPacket, List<int> rowEnds, CancellationToken cancellationToken)
    {
        var isRpc = packet.Type == TdsPacketType.Rpc;
        try
        {
            if (packet.Type == TdsPacketType.BulkLoad)
            {
                return (await ExecuteBulkLoadAsync(packet, remoteEndPoint, userContext, session, payloadSizePerPacket, cancellationToken).ConfigureAwait(false), null, null);
            }

            var queryContext = TdsQueryRequestParser.Parse(packet, _connectionId, remoteEndPoint, userContext, transactionId);
            if (await TryExecuteBulkCopyCommandAsync(queryContext, session, payloadSizePerPacket, cancellationToken).ConfigureAwait(false) is { } bulkCopyResponse)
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
    /// Signals the running request and stops waiting for it, until the connection closes. The cancellation token source
    /// is disposed once the request actually completes so a handler still holding the token cannot observe a disposed source.
    /// </summary>
    private void AbandonRequest(CancellationTokenSource requestCancellationTokenSource, Task task)
    {
        _abandonedRequests.Add(task);
        try
        {
            requestCancellationTokenSource.Cancel();
        }
        catch (AggregateException ex)
        {
            _logger.LogError(ex, "Unhandled exception in a cancellation callback of a handler");
        }

        _ = task.ContinueWith(
            completedTask =>
            {
                _ = completedTask.Exception;
                _abandonedRequests.Remove(completedTask);
                requestCancellationTokenSource.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Counts a session that the client closed as an abandoned request until it completes. The session abandons its request
    /// a little after it is closed, or waits for it when the client already sent another one, so the client could
    /// otherwise open the next session before the request is counted.
    /// </summary>
    private void TrackClosedSession(Task sessionTask)
    {
        _abandonedRequests.Add(sessionTask);
        _ = sessionTask.ContinueWith(_abandonedRequests.Remove, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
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
    private static async Task<SslStream> UpgradeToTlsAsync(Stream input, Stream output, X509Certificate2 certificate, int packetSize, int maxMessageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(certificate);

        var baseStream = new TdsTlsPacketStream(input, output, packetSize, maxMessageSize);
        var sslStream = new SslStream(baseStream, leaveInnerStreamOpen: true);

        await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        }, cancellationToken).ConfigureAwait(false);

        baseStream.SwitchToRawMode();
        return sslStream;
    }

    /// <summary>The canceled requests of the connection, and its closed MARS sessions, that did not complete yet. The MARS sessions share it.</summary>
    private sealed class AbandonedRequests
    {
        private readonly Lock _lock = new();
        private readonly HashSet<Task> _tasks = [];
        private TaskCompletionSource? _removed;

        public void Add(Task task)
        {
            lock (_lock)
            {
                _tasks.Add(task);
            }
        }

        public void Remove(Task task)
        {
            TaskCompletionSource? removed;
            lock (_lock)
            {
                _tasks.Remove(task);
                removed = _removed;
                _removed = null;
            }

            removed?.TrySetResult();
        }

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

        /// <summary>Waits for the requests. No request is added anymore: the connection is closed.</summary>
        public async Task WaitAsync()
        {
            Task[] tasks;
            lock (_lock)
            {
                tasks = [.. _tasks];
            }

            await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Transport streams are owned and disposed by the caller.")]
    private sealed class TdsTlsPacketStream : Stream
    {
        private readonly Stream _readStream;
        private readonly Stream _writeStream;
        private readonly TdsPacketWriter _packetWriter;
        private readonly int _maxMessageSize;
        private ReadOnlyMemory<byte> _pendingReadPayload;
        private bool _useTdsPacketMode = true;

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
                if (!_pendingReadPayload.IsEmpty)
                {
                    var bufferedBytesToCopy = Math.Min(destination.Length, _pendingReadPayload.Length);
                    _pendingReadPayload[..bufferedBytesToCopy].CopyTo(destination);
                    _pendingReadPayload = _pendingReadPayload[bufferedBytesToCopy..];
                    return bufferedBytesToCopy;
                }

                return await _readStream.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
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

        public void SwitchToRawMode()
        {
            _useTdsPacketMode = false;
        }
    }
}
