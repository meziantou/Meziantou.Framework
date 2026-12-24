using System.Net;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>A server implemented by a callback, which receives the number of the request (from 1).</summary>
internal sealed class CallbackHandler(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
{
    private int _requestCount;

    public CallbackHandler(Func<HttpRequestMessage, int, HttpResponseMessage> callback)
        : this((request, count, _) => Task.FromResult(callback(request, count)))
    {
    }

    public int RequestCount => _requestCount;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return callback(request, Interlocked.Increment(ref _requestCount), cancellationToken);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to the caller")]
    public static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, string? content, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(statusCode);
        if (content is not null)
        {
            response.Content = new StringContent(content);
        }

        foreach (var (name, value) in headers)
        {
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.Remove(name);
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }
}
