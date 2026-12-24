using System.Net;
using Meziantou.Framework.Tds.Protocol;

namespace Meziantou.Framework.Tds;

internal sealed partial class TdsConnectionProcessor
{
    /// <summary>
    /// Serves a MARS connection: once logged in, the client multiplexes sessions over the connection with SMP, and each
    /// session runs its requests independently of the others.
    /// </summary>
    private async Task ProcessMarsSessionsAsync(LoggedInConnection loggedInConnection, EndPoint remoteEndPoint, CancellationToken cancellationToken, CancellationToken inputClosedToken, CancellationToken stopToken)
    {
        using var connection = new TdsSmpConnection(
            loggedInConnection.Input,
            loggedInConnection.Output,
            _logger,
            _options.MaxMarsSessions,
            sessionCancellationToken => _abandonedRequests.WaitUntilFewerThanAsync(MaxAbandonedRequests, sessionCancellationToken),
            _abandonedRequests.AddClosedSession,
            (sessionStream, sessionCancellationToken, closedToken, sessionInputClosedToken) => ProcessRequestsAsync(sessionStream, new TdsPacketWriter(sessionStream, loggedInConnection.PacketSize), remoteEndPoint, loggedInConnection, sessionCancellationToken, closedToken, sessionInputClosedToken, stopToken));

        await connection.RunAsync(cancellationToken, inputClosedToken, stopToken).ConfigureAwait(false);
    }
}
