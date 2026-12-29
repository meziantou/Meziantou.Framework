using System.Net;
using System.Security.Claims;

namespace Meziantou.Framework.Tds.Handler;

/// <summary>Provides query execution context for a TDS request.</summary>
public sealed class TdsQueryContext
{
    /// <summary>Gets the identifier of the connection, unique among the connections of the process.</summary>
    /// <remarks>It is the same for all the requests of a connection. See <see cref="TdsConnectionClosedContext.ConnectionId"/>.</remarks>
    public string ConnectionId { get; init; } = "";

    /// <summary>Gets the remote endpoint of the client.</summary>
    public required EndPoint RemoteEndPoint { get; init; }

    /// <summary>Gets the type of query request.</summary>
    public required TdsQueryRequestType RequestType { get; init; }

    /// <summary>Gets the SQL text for SQL batch requests, when available.</summary>
    public string? CommandText { get; init; }

    /// <summary>Gets the RPC procedure name for RPC requests, when available.</summary>
    public string? ProcedureName { get; init; }

    /// <summary>Gets the decoded RPC parameters.</summary>
    public IReadOnlyList<TdsQueryParameter> Parameters { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether every parameter sent by the client was decoded.
    /// This is <see langword="false"/> when <see cref="Parameters"/> is truncated because the client sent a
    /// parameter whose type the server cannot decode, or because the payload was malformed. Requests with
    /// incomplete parameters should be rejected rather than acted on, because the missing values are silent.
    /// </summary>
    public bool HasCompleteParameters { get; init; } = true;

    /// <summary>Gets a value indicating whether the request has more parameters than the server accepts. The query handler does not receive such a request.</summary>
    internal bool HasTooManyParameters { get; init; }

    /// <summary>Gets the authenticated user context associated with this query request.</summary>
    public ClaimsPrincipal? UserContext { get; init; }

    /// <summary>
    /// Gets the identifier of the transaction the request runs in, or <see langword="null"/> when the connection has
    /// no active transaction. See <see cref="TdsTransactionContext.TransactionId"/>.
    /// </summary>
    public long? TransactionId { get; init; }
}
