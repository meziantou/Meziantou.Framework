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
    /// Kestrel cancels the token of the connection when the client disconnects. The standalone server notices it with a
    /// zero-byte receive on the socket, which consumes no data: nothing else reads the connection while the handler runs,
    /// since the client has nothing to send before the server answers.
    /// </remarks>
    private async Task<TdsAuthenticationResult?> RunAuthenticationHandlerAsync(TdsAuthenticationContext context, CancellationToken cancellationToken)
    {
        // Disposed once the handler completes, as it may still hold the token after the connection stops waiting for it
        CancellationTokenSource? handlerCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watchCancellationTokenSource = new CancellationTokenSource();
        var watchTask = _socket is null ? Task.CompletedTask : WatchForDisconnectionAsync(_socket, handlerCancellationTokenSource, watchCancellationTokenSource.Token);
        Task<TdsAuthenticationResult> handlerTask;
        try
        {
            handlerTask = _authenticationHandler(context, handlerCancellationTokenSource.Token).AsTask();
        }
        catch
        {
            await StopWatchingAsync().ConfigureAwait(false);
            handlerCancellationTokenSource.Dispose();
            throw;
        }

        try
        {
            return await handlerTask.WaitAsync(handlerCancellationTokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (handlerCancellationTokenSource.IsCancellationRequested)
        {
            if (!handlerTask.IsCompleted)
            {
                AbandonAuthenticationHandler(handlerTask, handlerCancellationTokenSource, context);
                handlerCancellationTokenSource = null;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                // The login timed out, or the connection is closing
                throw;
            }

            _logger.LogDebug(ex, "The client disconnected, or sent data, during the authentication");
            return null;
        }
        finally
        {
            await StopWatchingAsync().ConfigureAwait(false);
            handlerCancellationTokenSource?.Dispose();
        }

        async Task StopWatchingAsync()
        {
            // The next read must not run concurrently with the zero-byte receive
            await watchCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            await watchTask.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops waiting for an authentication handler that did not stop when its token was canceled. The connection waits for
    /// it when it closes, after the socket is closed, and its items are disposed once it completes.
    /// </summary>
    private void AbandonAuthenticationHandler(Task handlerTask, CancellationTokenSource handlerCancellationTokenSource, TdsAuthenticationContext context)
    {
        _authenticationHandlerAbandoned = true;
        _abandonedRequests.Add(handlerTask);
        _ = handlerTask.ContinueWith(
            completedTask =>
            {
                _ = completedTask.Exception;
                DisposeItems(context);
                _abandonedRequests.Remove(completedTask);
                handlerCancellationTokenSource.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task WatchForDisconnectionAsync(Socket socket, CancellationTokenSource handlerCancellationTokenSource, CancellationToken cancellationToken)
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

        try
        {
            await handlerCancellationTokenSource.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException ex)
        {
            _logger.LogError(ex, "Unhandled exception in a cancellation callback of the authentication handler");
        }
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
