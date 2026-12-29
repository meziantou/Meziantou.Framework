using System.Diagnostics;

namespace Meziantou.Framework.DnsClient.Transport;

/// <summary>
/// A connection that several queries share. It opens when it is started, and closes when it fails, when it has had no query
/// for the idle timeout, or, once it is retired, after its last query.
/// </summary>
/// <remarks>The token of a caller only ends its own wait: opening, reading and writing the connection use its own token.</remarks>
internal abstract class DnsSharedConnection : IDisposable
{
    private readonly TimeSpan _idleTimeout;
    private readonly HashSet<DnsExchange> _activeExchanges = [];
#pragma warning disable CA2213 // Disposable fields should be disposed - RunAsync disposes it, once nothing uses its token
    private readonly CancellationTokenSource _closedSource = new();
#pragma warning restore CA2213
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _closedSourceCancellation = Task.CompletedTask;
    private Timer? _idleTimer;
    private bool _isRetired;
    private bool _isClosed;
    private int _sentQueryCount;
    private int _responseCount;

    /// <summary>Gets the number of queries that use the connection: the server did not answer them, and can still handle them. Called with the lock.</summary>
    protected virtual int WaitingQueryCount => _activeExchanges.Count;

    protected DnsSharedConnection(TimeSpan idleTimeout)
    {
        _idleTimeout = idleTimeout;
        ClosedToken = _closedSource.Token;
    }

    /// <summary>Gets or sets the callback called once, when the connection closes.</summary>
    public Action<DnsSharedConnection>? OnClosed { get; set; }

    protected Lock SyncRoot { get; } = new();

    /// <summary>Gets the token canceled when the connection closes.</summary>
    protected CancellationToken ClosedToken { get; }

    /// <summary>Opens the connection in the background.</summary>
    public void Start()
    {
        // The connection outlives the query that opens it, so it must not capture its context (activity, async locals)
        if (ExecutionContext.IsFlowSuppressed())
        {
            StartCore();
            return;
        }

        using (ExecutionContext.SuppressFlow())
        {
            StartCore();
        }

        void StartCore()
        {
            _idleTimer = new Timer(static state => ((DnsSharedConnection)state!).CloseIfIdle(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _ = Task.Run(RunAsync);
        }
    }

    /// <summary>Adds a query to the connection.</summary>
    /// <param name="exchange">The query.</param>
    /// <param name="maxWaitingQueryCount">The number of queries without a response from which the connection does not accept the query.</param>
    /// <param name="waitingQueryCount">The number of queries of the connection without a response, before this one.</param>
    public DnsSharedConnectionAddResult TryAdd(DnsExchange exchange, int maxWaitingQueryCount, out int waitingQueryCount)
    {
        lock (SyncRoot)
        {
            waitingQueryCount = WaitingQueryCount;
            if (_isClosed || _isRetired)
                return DnsSharedConnectionAddResult.Closed;

            if (waitingQueryCount >= maxWaitingQueryCount)
                return DnsSharedConnectionAddResult.Busy;

            if (!TryRegister(exchange))
                return DnsSharedConnectionAddResult.IdentifierUsed;

            exchange.InitialResponseCount = _responseCount;
            _activeExchanges.Add(exchange);
            _idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return DnsSharedConnectionAddResult.Added;
        }
    }

    /// <summary>Sends a query added with <see cref="TryAdd"/>, and waits for its response.</summary>
    public async Task<DnsExchangeResult> SendAsync(DnsExchange exchange)
    {
        _ = SendAndCloseOnErrorAsync(exchange);
        try
        {
            return await exchange.Completion.Task.WaitAsync(exchange.CancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Abandon(exchange);
            throw;
        }
    }

    /// <summary>Refuses the next queries, and closes the connection when the current ones are completed.</summary>
    public void Retire()
    {
        lock (SyncRoot)
        {
            _isRetired = true;
            if (_activeExchanges.Count > 0)
                return;
        }

        Close(error: null, canRetry: false);
    }

    public void Dispose()
    {
        Close(new ObjectDisposedException(typeof(DnsClient).FullName), canRetry: false);
    }

    /// <summary>Opens the connection.</summary>
    protected abstract Task ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Runs until the open connection fails, which it reports with an exception.</summary>
    protected abstract Task ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Sends a query over the open connection. An exception closes the connection.</summary>
    protected abstract Task SendCoreAsync(DnsExchange exchange);

    /// <summary>Releases the connection. It is called once, even when the connection could not be opened.</summary>
    protected abstract ValueTask DisposeConnectionAsync();

    /// <summary>Reserves what a query needs on the connection. Called with the lock.</summary>
    protected virtual bool TryRegister(DnsExchange exchange) => true;

    /// <summary>Marks a query as sent, just before its first byte is written. Returns <see langword="false"/> when it is no longer needed.</summary>
    protected bool TryMarkAsSent(DnsExchange exchange)
    {
        lock (SyncRoot)
        {
            if (exchange.IsCompleted)
                return false;

            exchange.IsSent = true;
            _sentQueryCount++;
            return true;
        }
    }

    /// <summary>Gives its response to a query, or drops it when the caller no longer waits for it.</summary>
    protected void SetResponse(DnsExchange exchange, byte[] response)
    {
        Complete(exchange, new DnsExchangeResult(response, Error: null, CanRetry: false));
    }

    /// <summary>Fails one query, without closing the connection.</summary>
    protected void SetError(DnsExchange exchange, Exception error)
    {
        Complete(exchange, new DnsExchangeResult(Response: null, error, CanRetry: false));
    }

    private void Complete(DnsExchange exchange, DnsExchangeResult result)
    {
        bool mustClose;
        lock (SyncRoot)
        {
            // Even for a query that timed out: it shows that the server still uses the connection
            _responseCount++;
            if (exchange.IsCompleted)
                return;

            mustClose = RemoveActiveExchange(exchange);
        }

        exchange.Completion.TrySetResult(result);
        if (mustClose)
        {
            Close(error: null, canRetry: false);
        }
    }

    private void Abandon(DnsExchange exchange)
    {
        bool mustClose;
        lock (SyncRoot)
        {
            if (exchange.IsCompleted)
                return;

            // The server may have vanished without closing the connection: do not send it more queries when it has been
            // silent since this one
            if (exchange.InitialResponseCount == _responseCount)
            {
                _isRetired = true;
            }

            mustClose = RemoveActiveExchange(exchange);

            // The queries that nobody waits for keep the connection busy until the server answers them
            if (!_isRetired && WaitingQueryCount - _activeExchanges.Count >= DnsConnectionPool.MaxCanceledQueriesPerConnection)
            {
                _isRetired = true;
                mustClose = _activeExchanges.Count is 0 && !_isClosed;
            }
        }

        if (mustClose)
        {
            Close(error: null, canRetry: false);
        }
    }

    /// <summary>Removes a query from the active ones. Returns whether the connection must close. Called with the lock.</summary>
    private bool RemoveActiveExchange(DnsExchange exchange)
    {
        Debug.Assert(SyncRoot.IsHeldByCurrentThread);

        exchange.IsCompleted = true;
        _activeExchanges.Remove(exchange);
        if (_activeExchanges.Count > 0 || _isClosed)
            return false;

        if (_isRetired)
            return true;

        _idleTimer?.Change(_idleTimeout, Timeout.InfiniteTimeSpan);
        return false;
    }

    private void CloseIfIdle()
    {
        lock (SyncRoot)
        {
            // The timer can fire while a query is being added
            if (_activeExchanges.Count > 0)
                return;

            _isRetired = true;
        }

        Close(error: null, canRetry: false);
    }

    private async Task RunAsync()
    {
        try
        {
            await ConnectAsync(ClosedToken).ConfigureAwait(false);
            _connected.SetResult();
            await ReceiveAsync(ClosedToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Does nothing when the connection is closed already, which is what canceled the operation
            Close(ex, canRetry: true);
        }

        try
        {
            await DisposeConnectionAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The connection is closed: there is no one to report the error to
        }

        await _closedSourceCancellation.ConfigureAwait(false);
        _closedSource.Dispose();
    }

    private async Task SendAndCloseOnErrorAsync(DnsExchange exchange)
    {
        try
        {
            await _connected.Task.WaitAsync(ClosedToken).ConfigureAwait(false);
            await SendCoreAsync(exchange).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Close(ex, canRetry: true);
        }
    }

    /// <summary>Closes the connection, and fails its queries.</summary>
    private void Close(Exception? error, bool canRetry)
    {
        List<(DnsExchange Exchange, bool CanRetry)> failedExchanges;
        lock (SyncRoot)
        {
            if (_isClosed)
                return;

            _isClosed = true;
            failedExchanges = new(_activeExchanges.Count);
            foreach (var exchange in _activeExchanges)
            {
                exchange.IsCompleted = true;

                // A server that cannot be reached, or that closes a connection after its only query without answering, is a
                // failure. In the other cases, the server may have closed the connection because it was idle, or because it
                // answers one query per connection: closing with unread queries even discards the response it sent.
                var isShared = !exchange.IsSent || _sentQueryCount > 1 || _responseCount > 0;
                failedExchanges.Add((exchange, canRetry && _connected.Task.IsCompleted && isShared));
            }

            _activeExchanges.Clear();
            _idleTimer?.Dispose();

            // Not Cancel: the callbacks must not run with the lock. RunAsync disposes the source, only after this call.
            _closedSourceCancellation = _closedSource.CancelAsync();
        }

        OnClosed?.Invoke(this);
        foreach (var (exchange, canRetryExchange) in failedExchanges)
        {
            exchange.Completion.TrySetResult(new DnsExchangeResult(Response: null, error ?? new IOException("The connection to the DNS server is closed."), canRetryExchange));
        }
    }
}
