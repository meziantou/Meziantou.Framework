using System.Net.Sockets;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Tds;

internal sealed partial class TdsConnectionProcessor
{
    /// <summary>The number of SSPI round trips a login may take. NTLM takes two and Kerberos one or two.</summary>
    private const int MaxSspiRounds = 16;

    /// <summary>
    /// Runs the authentication handler, and the SSPI exchange when the handler asks for one. Returns <see langword="null"/>
    /// when the client closes the connection in the middle of the exchange.
    /// </summary>
    private async Task<TdsAuthenticationResult?> AuthenticateAsync(Stream input, TdsPacketWriter writer, TdsAuthenticationContext context, CancellationToken cancellationToken)
    {
        try
        {
            for (var round = 1; ; round++)
            {
                var result = await RunAuthenticationHandlerAsync(context, cancellationToken).ConfigureAwait(false);
                if (result is null)
                {
                    return null;
                }

                if (!result.IsSspiContinuationNeeded)
                {
                    return result;
                }

                if (round >= MaxSspiRounds)
                {
                    return TdsAuthenticationResult.Fail("Login failed: the SSPI exchange did not complete.");
                }

                // MS-TDS 2.2.7.22: the server sends its token in an SSPI token, and the client answers with an SSPI message
                await writer.WriteAsync(TdsPacketType.TabularResult, TdsSspiMessage.CreateSspiToken(result.SspiToken.Span), cancellationToken).ConfigureAwait(false);

                var packet = await TdsPacketReader.ReadAsync(input, _options.MaxMessageSize, cancellationToken).ConfigureAwait(false);
                if (packet is null)
                {
                    return null;
                }

                if (packet.Type != TdsPacketType.Sspi)
                {
                    _logger.LogDebug("Unexpected TDS packet type {PacketType} during the SSPI exchange", packet.Type);
                    return TdsAuthenticationResult.Fail("Login failed: the client did not answer the SSPI challenge.");
                }

                context.SspiToken = packet.Payload;
            }
        }
        finally
        {
            // An abandoned handler may still use the items: they are disposed when it completes
            if (!_authenticationHandlerAbandoned)
            {
                DisposeItems(context);
            }
        }
    }

    private static void DisposeItems(TdsAuthenticationContext context)
    {
        foreach (var value in context.Items.Values)
        {
            (value as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Runs the authentication handler, and stops waiting for it when the client disconnects or when the login times out,
    /// so a handler that ignores its token does not keep the connection open. Returns <see langword="null"/> when the client
    /// disconnected, or sent data before the server answered.
    /// </summary>
    /// <remarks>
    /// Kestrel cancels a token of the connection when the client disconnects. The standalone server notices it with a
    /// zero-byte receive on the socket, which consumes no data: nothing else reads the connection while the handler runs,
    /// since the client has nothing to send before the server answers.
    /// </remarks>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The token source is disposed at the end of the method, or by CompleteAuthenticationHandlerAsync once the handler and its callbacks complete.")]
    private async Task<TdsAuthenticationResult?> RunAuthenticationHandlerAsync(TdsAuthenticationContext context, CancellationToken cancellationToken)
    {
        // The handler gets a token of its own: its callbacks can throw or block, so they must not run on the stack of what cancels
        // the login, which is a timer (the login timeout), Kestrel (the stop of the application) or the caller of TdsServer.Dispose
        var handlerCancellationTokenSource = new CancellationTokenSource();
        var handlerCancellation = new Lazy<Task>(handlerCancellationTokenSource.CancelAsync);

        // Ends the wait for the handler
        using var loginCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Registered before the handler starts: a handler that runs synchronously must see the cancellation too
        var handlerCancellationRegistration = loginCancellationTokenSource.Token.UnsafeRegister(static state => _ = ((Lazy<Task>)state!).Value, handlerCancellation);
        using var watchCancellationTokenSource = new CancellationTokenSource();
        var watchTask = _socket is null ? Task.CompletedTask : WatchForDisconnectionAsync(_socket, loginCancellationTokenSource, watchCancellationTokenSource.Token);
        Task<TdsAuthenticationResult>? handlerTask = null;
        try
        {
            handlerTask = _authenticationHandler(context, handlerCancellationTokenSource.Token).AsTask();
            return await handlerTask.WaitAsync(loginCancellationTokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (loginCancellationTokenSource.IsCancellationRequested)
        {
            // Unless the login timed out, or the connection is closing
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogDebug(ex, "The client disconnected, or sent data, during the authentication");
            return null;
        }
        finally
        {
            // The next read must not run concurrently with the zero-byte receive
            await watchCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            await watchTask.ConfigureAwait(false);

            // The cancellation does not start anymore once this completes
            await handlerCancellationRegistration.DisposeAsync().ConfigureAwait(false);
            if (handlerTask is { IsCompleted: false })
            {
                // Reading the task cancels the handler, if the registration did not run
                _authenticationHandlerAbandoned = true;
                _abandonedRequests.Add(request: null, CompleteAuthenticationHandlerAsync(handlerTask, handlerCancellation.Value, handlerCancellationTokenSource, context));
            }
            else
            {
                OnAuthenticationHandlerCompleted(handlerTask, context);
                if (handlerCancellation.IsValueCreated)
                {
                    // The handler completed, but its callbacks may still be running
                    _abandonedRequests.Add(request: null, CompleteAuthenticationHandlerAsync(handlerTask: null, handlerCancellation.Value, handlerCancellationTokenSource, context));
                }
                else
                {
                    handlerCancellationTokenSource.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Waits for the cancellation callbacks of an authentication handler, and for the handler itself when it is abandoned. The
    /// connection waits for it when it closes, after the socket is closed. The items of an abandoned handler are disposed once it
    /// completes.
    /// </summary>
    private async Task CompleteAuthenticationHandlerAsync(Task<TdsAuthenticationResult>? handlerTask, Task cancellation, CancellationTokenSource handlerCancellationTokenSource, TdsAuthenticationContext context)
    {
        try
        {
            await cancellation.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception in a cancellation callback of the authentication handler");
        }

        if (handlerTask is not null)
        {
            await ((Task)handlerTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            OnAuthenticationHandlerCompleted(handlerTask, context);
        }

        handlerCancellationTokenSource.Dispose();
        if (handlerTask is not null)
        {
            DisposeItems(context);
        }
    }

    /// <summary>
    /// Remembers to notify that the connection is closed when the handler accepted the login: it may hold resources for the
    /// connection, even when the connection stopped waiting for its answer.
    /// </summary>
    private void OnAuthenticationHandlerCompleted(Task<TdsAuthenticationResult>? handlerTask, TdsAuthenticationContext context)
    {
        // The exception is observed: nothing awaits the task when the login was canceled meanwhile
        _ = handlerTask?.Exception;
        if (handlerTask is { IsCompletedSuccessfully: true, Result: { IsAuthenticated: true } result })
        {
            _connectionClosedContext = new TdsConnectionClosedContext
            {
                ConnectionId = _connectionId,
                RemoteEndPoint = context.RemoteEndPoint,
                UserContext = result.UserContext,
            };
        }
    }

    private static async Task WatchForDisconnectionAsync(Socket socket, CancellationTokenSource loginCancellationTokenSource, CancellationToken cancellationToken)
    {
        try
        {
            // Completes when data arrives or when the client closes or resets the connection. The client has nothing to
            // send before the server answers, so data ends the login too: the connection is not read again until the
            // handler returns, and could not notice a disconnection after it.
            await socket.ReceiveAsync(Memory<byte>.Empty, SocketFlags.None, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }

        await loginCancellationTokenSource.CancelAsync().ConfigureAwait(false);
    }

    private byte[] CreateLoginSuccessResponse(TdsAuthenticationResult authenticationResult, int packetSize, byte jsonSupportVersion)
    {
        var loginSuccess = TdsResponseSerializer.CreateLoginSuccess(authenticationResult, _options.ProgramName, _options.ServerVersion, packetSize, jsonSupportVersion, _protocol);
        if (authenticationResult.SspiToken.IsEmpty)
        {
            return loginSuccess;
        }

        // The last token of the exchange, such as the Kerberos mutual authentication token, comes before LOGINACK
        return [.. TdsSspiMessage.CreateSspiToken(authenticationResult.SspiToken.Span), .. loginSuccess];
    }
}
