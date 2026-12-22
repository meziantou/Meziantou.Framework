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
            foreach (var value in context.Items.Values)
            {
                (value as IDisposable)?.Dispose();
            }
        }
    }

    /// <summary>
    /// Runs the authentication handler, and cancels its token when the client disconnects. Returns <see langword="null"/>
    /// when the client disconnected.
    /// </summary>
    /// <remarks>
    /// Kestrel cancels the token of the connection when the client disconnects. The standalone server notices it with a
    /// zero-byte receive on the socket, which consumes no data: nothing else reads the connection while the handler runs,
    /// since the client has nothing to send before the server answers.
    /// </remarks>
    private async Task<TdsAuthenticationResult?> RunAuthenticationHandlerAsync(TdsAuthenticationContext context, CancellationToken cancellationToken)
    {
        if (_socket is null)
        {
            return await _authenticationHandler(context, cancellationToken).ConfigureAwait(false);
        }

        using var handlerCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watchCancellationTokenSource = new CancellationTokenSource();
        var watchTask = WatchForDisconnectionAsync(_socket, handlerCancellationTokenSource, watchCancellationTokenSource.Token);
        try
        {
            return await _authenticationHandler(context, handlerCancellationTokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (handlerCancellationTokenSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "The client disconnected during the authentication");
            return null;
        }
        finally
        {
            // The next read must not run concurrently with the zero-byte receive
            await watchCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            await watchTask.ConfigureAwait(false);
        }
    }

    private async Task WatchForDisconnectionAsync(Socket socket, CancellationTokenSource handlerCancellationTokenSource, CancellationToken cancellationToken)
    {
        try
        {
            // Completes when data arrives or when the client closes or resets the connection
            await socket.ReceiveAsync(Memory<byte>.Empty, SocketFlags.None, cancellationToken).ConfigureAwait(false);
            if (socket.Available > 0)
            {
                // The client sent something: the login goes on, and the next read handles it
                return;
            }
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
