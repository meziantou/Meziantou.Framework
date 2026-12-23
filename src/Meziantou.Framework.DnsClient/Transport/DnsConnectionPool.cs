using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>Sends the queries of a transport over a connection they share, and opens a new one when it is closed.</summary>
internal sealed class DnsConnectionPool : IDisposable
{
    /// <summary>The number of times a query is sent over the shared connection, before it gets its own.</summary>
    private const int MaxSharedAttempts = 2;

    private readonly Lock _lock = new();
    private readonly bool _reuseConnections;
    private readonly Func<DnsSharedConnection> _createConnection;

    /// <summary>Every open connection: the current one, and the ones that complete their last queries.</summary>
    private readonly HashSet<DnsSharedConnection> _connections = [];
#pragma warning disable CA2213 // Disposable fields should be disposed - _connections contains it, and Dispose disposes all of them
    private DnsSharedConnection? _current;
#pragma warning restore CA2213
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
                if (AddToCurrentConnection(exchange) is not { } connection)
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
            _current = null;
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

    /// <summary>Adds a query to the shared connection. Returns <see langword="null"/> when another query of the connection has the same identifier.</summary>
    private DnsSharedConnection? AddToCurrentConnection(DnsExchange exchange)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(DnsClient));
            if (_current is not null)
            {
                if (_current.TryAdd(exchange, out var isUsable))
                    return _current;

                if (isUsable)
                    return null;
            }

            _current = CreateConnection(exchange);
            return _current;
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
        connection.TryAdd(exchange, out _);
        _connections.Add(connection);
        connection.Start();
        return connection;
    }

    private void Remove(DnsSharedConnection connection)
    {
        lock (_lock)
        {
            _connections.Remove(connection);
            if (_current == connection)
            {
                _current = null;
            }
        }
    }
}
