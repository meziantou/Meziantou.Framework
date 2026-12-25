using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// The opening of a session of the host (a device, a remote peer) for a page. The host opens the session on any thread, and
/// the page can go away at any time: the task that gives the session to the page may never run. The session has one owner at
/// a time: the opening once the host returns it, then the page once <see cref="Start"/> completes. An opening that is
/// abandoned releases its session at once, or as soon as the host returns it.
/// </summary>
/// <typeparam name="TSession">The type of the session.</typeparam>
internal sealed class HostSessionOpening<TSession>
    where TSession : class
{
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _cancellation;
    private readonly Action<TSession> _release;
    private TSession? _session;
    private bool _isAbandoned;

    private HostSessionOpening(CancellationTokenSource cancellation, Action<TSession> release)
    {
        _cancellation = cancellation;
        _release = release;
    }

    /// <summary>Whether the page does not wait for the session anymore.</summary>
    public bool IsAbandoned
    {
        get
        {
            lock (_lock)
            {
                return _isAbandoned;
            }
        }
    }

    /// <summary>Opens a session.</summary>
    /// <param name="open">Asks the host to open the session. Its exceptions are the ones of a failed opening.</param>
    /// <param name="cancellation">The source of the token of the host, canceled when the opening is abandoned.</param>
    /// <param name="release">Releases a session that the page does not get. It is called by the thread of the host, or by the one that abandons the opening.</param>
    /// <param name="queueTask">Queues a task of the page.</param>
    /// <param name="completed">Runs in a task of the page: it gets the session, which it then owns, or null with the error of the host (null for an opening that was abandoned).</param>
    public static HostSessionOpening<TSession> Start(Func<CancellationToken, Task<TSession>> open, CancellationTokenSource cancellation, Action<TSession> release, Action<Action> queueTask, Action<HostSessionOpening<TSession>, TSession?, Exception?> completed)
    {
        var opening = new HostSessionOpening<TSession>(cancellation, release);
        Task<TSession> task;
        try
        {
            task = open(cancellation.Token);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            task = Task.FromException<TSession>(exception);
        }

        _ = task.ContinueWith(
            result =>
            {
                Exception? error = null;
                if (result.IsCompletedSuccessfully)
                {
                    opening.SetSession(result.Result);
                }
                else
                {
                    error = result.Exception?.InnerException ?? new OperationCanceledException();
                }

                queueTask(() => completed(opening, opening.TakeSession(), error));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return opening;
    }

    /// <summary>The page does not wait for the session anymore: it is released, and the token of the host is canceled. Does nothing once the page has the session.</summary>
    public void Abandon()
    {
        TSession? session;
        lock (_lock)
        {
            if (_isAbandoned)
                return;

            _isAbandoned = true;
            session = _session;
            _session = null;
        }

        try
        {
            _cancellation.Cancel();
        }
        catch (AggregateException)
        {
            // The errors of the callbacks of the host
        }

        if (session is not null)
        {
            Release(session);
        }
    }

    private void SetSession(TSession? session)
    {
        lock (_lock)
        {
            if (!_isAbandoned)
            {
                _session = session;
                return;
            }
        }

        if (session is not null)
        {
            Release(session);
        }
    }

    private TSession? TakeSession()
    {
        lock (_lock)
        {
            var session = _session;
            _session = null;
            return session;
        }
    }

    private void Release(TSession session)
    {
        try
        {
            _release(session);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The errors of the host are ignored: the page does not use the session
        }
    }
}
