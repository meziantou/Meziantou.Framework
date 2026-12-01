using System.Net;
using System.Security.Claims;

namespace Meziantou.Framework.Tds.Handler;

/// <summary>Provides context for the notification of a closed connection.</summary>
public sealed class TdsConnectionClosedContext
{
    /// <summary>Gets the identifier of the connection, the one the other handlers received for this connection.</summary>
    public required string ConnectionId { get; init; }

    /// <summary>Gets the remote endpoint of the client.</summary>
    public required EndPoint RemoteEndPoint { get; init; }

    /// <summary>Gets the authenticated user context associated with the connection.</summary>
    public ClaimsPrincipal? UserContext { get; init; }
}
