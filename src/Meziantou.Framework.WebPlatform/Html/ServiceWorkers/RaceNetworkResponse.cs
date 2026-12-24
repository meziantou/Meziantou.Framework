namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The network response of a request routed to the race-network-and-fetch-handler source
/// (https://w3c.github.io/ServiceWorker/#race-response). The client of the request may use it, and the requests of the service
/// worker to the same URL get copies of it: each one reads the whole body, and the network connection is closed when none
/// of them reads it. It is created by the race, which releases it when the fetch event ends.
/// </summary>
internal sealed class RaceNetworkResponse
{
    private readonly Lock _lock = new();
    private SharedResponseBody? _sharedBody;

    // The race, and the requests of the service worker that wait for the response
    private int _useCount = 1;

    public RaceNetworkResponse(Task<FetchResponse> response)
    {
        Response = response;

        // It is the first continuation of the task: the body is shared before the client or the service worker gets the response
        _ = response.ContinueWith(
            completed =>
            {
                lock (_lock)
                {
                    if (_useCount > 0 && Fetching.GetResult(completed) is { IsNetworkError: false } networkResponse)
                    {
                        _sharedBody = networkResponse.ShareBody();
                    }
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>The network response, whose body is the one of the client of the request.</summary>
    public Task<FetchResponse> Response { get; }

    /// <summary>Keeps the response for a request of the service worker, which then calls <see cref="CloneAndReleaseAsync"/>.</summary>
    public void Acquire()
    {
        lock (_lock)
        {
            _useCount++;
        }
    }

    /// <summary>Waits for the network response, and returns a copy of it, or null when it is a network error.</summary>
    public async Task<FetchResponse?> CloneAndReleaseAsync()
    {
        try
        {
            await ((Task)Response).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return Fetching.GetResult(Response) is { IsNetworkError: false } response ? response.Clone(_sharedBody) : null;
        }
        finally
        {
            Release();
        }
    }

    public void Release()
    {
        SharedResponseBody? body;
        lock (_lock)
        {
            if (--_useCount > 0)
                return;

            body = _sharedBody;
        }

        body?.Close();
    }
}
