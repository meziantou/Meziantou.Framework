using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>
/// Sends the queries of a transport over a connection they share. It opens another one when the connection is closed, or when
/// many of its queries wait for their response: a server can limit the number of queries it handles at once for a connection,
/// so a few queries that take long to answer would delay all the next ones.
/// </summary>
internal sealed class DnsConnectionPool : IDisposable
{
    /// <summary>The number of times a query is sent over the shared connection, before it gets its own.</summary>
    private const int MaxSharedAttempts = 2;

    /// <summary>
    /// The number of queries without a response from which a connection gets no other query while another connection can be
    /// used. The servers commonly accept 16 queries or more at once.
    /// </summary>
    internal const int MaxWaitingQueriesPerConnection = 12;

    /// <summary>
    /// The number of canceled queries without a response from which a connection gets no other query: the server can still handle
    /// them, so the next queries go to a new connection.
    /// </summary>
    internal const int MaxCanceledQueriesPerConnection = MaxWaitingQueriesPerConnection / 2;

    /// <summary>The maximum number of connections that accept queries. When all of them are busy, the one with the fewest queries is used.</summary>
    internal const int MaxSharedConnections = 8;

    private readonly Lock _lock = new();
    private readonly bool _reuseConnections;
    private readonly Func<DnsSharedConnection> _createConnection;

    /// <summary>Every open connection: the shared ones, and the ones that complete their last queries.</summary>
    private readonly HashSet<DnsSharedConnection> _connections = [];

    /// <summary>
    /// The connections that accept queries. The first one that is not busy is used, so the other ones become idle and close
    /// when there are fewer queries.
    /// </summary>
    private readonly List<DnsSharedConnection> _sharedConnections = [];
    private bool _disposed;

    public DnsConnectionPool(bool reuseConnections, Func<DnsSharedConnection> createConnection)
    {
        _reuseConnections = reuseConnections;
        _createConnection = createConnection;
    }

    public async Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_reuseConnections)
        {
            for (var attempt = 0; attempt < MaxSharedAttempts; attempt++)
            {
                var exchange = new DnsExchange(query, cancellationToken);
                if (AddToSharedConnection(exchange) is not { } connection)
                    break;

                var result = await connection.SendAsync(exchange).ConfigureAwait(false);
                if (!result.CanRetry)
                    return GetResponse(result);
            }
        }

        // The connections are not shared, the identifier of the query is used by another one, or the server closes the
        // connections without answering all the queries
        var dedicatedExchange = new DnsExchange(query, cancellationToken);
        var dedicatedConnection = AddToNewConnection(dedicatedExchange);
        return GetResponse(await dedicatedConnection.SendAsync(dedicatedExchange).ConfigureAwait(false));
    }

    public void Dispose()
    {
        DnsSharedConnection[] connections;
        lock (_lock)
        {
            _disposed = true;
            _sharedConnections.Clear();
            connections = [.. _connections];
        }

        foreach (var connection in connections)
        {
            connection.Dispose();
        }
    }

    private static DnsTransportResponse GetResponse(DnsExchangeResult result)
    {
        if (result.Response is null)
        {
            ExceptionDispatchInfo.Throw(result.Error!);
        }

        return new DnsTransportResponse(result.Response);
    }

    /// <summary>Adds a query to a shared connection. Returns <see langword="null"/> when another query has the same identifier.</summary>
    private DnsSharedConnection? AddToSharedConnection(DnsExchange exchange)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(DnsClient));

            DnsSharedConnection? leastBusyConnection = null;
            var leastWaitingQueryCount = int.MaxValue;
            var isIdentifierUsed = false;
            for (var i = 0; i < _sharedConnections.Count; i++)
            {
                var connection = _sharedConnections[i];
                switch (connection.TryAdd(exchange, MaxWaitingQueriesPerConnection, out var waitingQueryCount))
                {
                    case DnsSharedConnectionAddResult.Added:
                        return connection;

                    case DnsSharedConnectionAddResult.Closed:
                        _sharedConnections.RemoveAt(i);
                        i--;
                        break;

                    case DnsSharedConnectionAddResult.Busy when waitingQueryCount < leastWaitingQueryCount:
                        leastBusyConnection = connection;
                        leastWaitingQueryCount = waitingQueryCount;
                        break;

                    case DnsSharedConnectionAddResult.IdentifierUsed:
                        isIdentifierUsed = true;
                        break;
                }
            }

            if (isIdentifierUsed)
                return null;

            if (_sharedConnections.Count >= MaxSharedConnections && leastBusyConnection is not null)
                return leastBusyConnection.TryAdd(exchange, int.MaxValue, out _) is DnsSharedConnectionAddResult.Added ? leastBusyConnection : null;

            var newConnection = CreateConnection(exchange);
            _sharedConnections.Add(newConnection);
            return newConnection;
        }
    }

    private DnsSharedConnection AddToNewConnection(DnsExchange exchange)
    {
        DnsSharedConnection connection;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(DnsClient));
            connection = CreateConnection(exchange);
        }

        connection.Retire();
        return connection;
    }

    private DnsSharedConnection CreateConnection(DnsExchange exchange)
    {
        var connection = _createConnection();
        connection.OnClosed = Remove;
        connection.TryAdd(exchange, int.MaxValue, out _);
        _connections.Add(connection);
        connection.Start();
        return connection;
    }

    private void Remove(DnsSharedConnection connection)
    {
        lock (_lock)
        {
            _connections.Remove(connection);
            _sharedConnections.Remove(connection);
        }
    }
}
