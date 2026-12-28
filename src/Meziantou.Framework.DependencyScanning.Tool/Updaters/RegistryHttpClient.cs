namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class RegistryHttpClient(HttpClient httpClient, TimeSpan timeout, long maxResponseLength)
{
    /// <summary>Sends a request and reads its response, with a time limit for both and a limit on the length of the response.</summary>
    /// <exception cref="TimeoutException">The response is not complete at the end of the time limit.</exception>
    public async Task<T> SendAsync<T>(HttpRequestMessage request, Func<HttpResponseMessage, CancellationToken, Task<T>> readResponse, CancellationToken cancellationToken)
    {
        // HttpClient.Timeout does not cover the body when the response is available as soon as the headers are read
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        // A redirection changes the URL of the request
        var requestUri = request.RequestUri;
        try
        {
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false);
            response.Content = new LimitedHttpContent(response.Content, maxResponseLength);
            return await readResponse(response, timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"The response of '{requestUri}' was not complete after {timeout.TotalSeconds} seconds"), ex);
        }
    }
}
