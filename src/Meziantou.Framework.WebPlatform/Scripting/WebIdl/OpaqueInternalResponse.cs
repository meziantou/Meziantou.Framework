using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// The internal response of an opaque response of Fetch.js (https://fetch.spec.whatwg.org/#concept-filtered-response-opaque):
/// its status, headers and body are hidden from the scripts, so the host keeps them and Fetch.js only holds a handle to
/// it (see <c>ToHostValue</c>). It is given back to a client when a service worker answers its request with the response,
/// and stored by the Cache API. A body that arrives over time is read in the background: <see cref="WhenComplete"/> calls
/// its callback once the body is read or failed.
/// </summary>
internal sealed class OpaqueInternalResponse
{
    private List<Action>? _waiters = [];

    public OpaqueInternalResponse(int status, string statusText, IReadOnlyList<KeyValuePair<string, string>> headers, IReadOnlyList<string> urlList, bool rangeRequested)
    {
        Status = status;
        StatusText = statusText;
        Headers = headers;
        UrlList = urlList;
        RangeRequested = rangeRequested;
    }

    public int Status { get; }

    public string StatusText { get; }

    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    public IReadOnlyList<string> UrlList { get; }

    public bool RangeRequested { get; }

    /// <summary>The body, once it is read; null when the response has no body.</summary>
    public byte[]? Body { get; private set; }

    /// <summary>Whether the body failed (e.g. the fetch was aborted).</summary>
    public bool Failed { get; private set; }

    /// <summary>Whether the body failed because the fetch was aborted.</summary>
    public bool Aborted { get; private set; }

    public static OpaqueInternalResponse FromFetchResponse(FetchResponse response) => new(
        response.Status,
        response.StatusMessage,
        [.. response.HeaderList],
        [.. response.UrlList.Select(url => url.Serialize())],
        response.RangeRequested);

    /// <summary>Sets the body, and calls the callbacks that wait for it.</summary>
    public void Complete(byte[]? body)
    {
        Body = body;
        RunWaiters();
    }

    /// <summary>Marks the body as failed, and calls the callbacks that wait for it.</summary>
    public void Fail(bool aborted)
    {
        Failed = true;
        Aborted = aborted;
        RunWaiters();
    }

    /// <summary>Calls the callback now when the body is read or failed, else once it is.</summary>
    public void WhenComplete(Action callback)
    {
        if (_waiters is { } waiters)
        {
            waiters.Add(callback);
            return;
        }

        callback();
    }

    /// <summary>A new response of the fetch algorithm with the status, the headers and the body of the internal response.</summary>
    public FetchResponse ToFetchResponse()
    {
        var response = FetchResponse.Create(Status, StatusText, [.. Headers], Body);
        foreach (var url in UrlList)
        {
            if (UrlParser.Parse(url, baseUrl: null) is { } parsedUrl)
            {
                response.UrlList.Add(parsedUrl);
            }
        }

        response.RangeRequested = RangeRequested;
        return response;
    }

    private void RunWaiters()
    {
        if (_waiters is not { } waiters)
            return;

        _waiters = null;
        foreach (var waiter in waiters)
        {
            waiter();
        }
    }
}
