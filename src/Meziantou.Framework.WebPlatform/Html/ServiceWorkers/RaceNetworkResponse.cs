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
        Response = ShareBodyAsync(response);
    }

    /// <summary>Shares the body of the response before the client, or a request of the service worker, gets the response.</summary>
    private async Task<FetchResponse> ShareBodyAsync(Task<FetchResponse> response)
    {
        var result = await response.ConfigureAwait(false);
        lock (_lock)
        {
            if (_useCount > 0 && !result.IsNetworkError)
            {
                _sharedBody = result.ShareBody();
            }
        }

        return result;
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
            if (Fetching.GetResult(Response) is not { IsNetworkError: false } response)
                return null;

            lock (_lock)
            {
                return response.Clone(_sharedBody);
            }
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
