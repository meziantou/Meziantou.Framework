using System.Net;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Sends requests to servers that are not trusted: the response is read up to a maximum size, the timeout of the client
/// applies until its last byte, and every failure of the server is an <see cref="HttpRequestException"/>.
/// </summary>
/// <remarks>This file must only depend on the types of .NET, so that another project can compile it too.</remarks>
internal static class BoundedHttpClient
{
    private const int BufferSize = 64 * 1024;

    /// <summary>Creates a request with the HTTP version of the client, as its other methods do.</summary>
    public static HttpRequestMessage CreateRequest(HttpClient client, HttpMethod method, Uri uri, HttpContent? content = null) => new(method, uri)
    {
        Version = client.DefaultRequestVersion,
        VersionPolicy = client.DefaultVersionPolicy,
        Content = content,
    };

    /// <summary>Sends a request and reads its response.</summary>
    /// <param name="client">The client.</param>
    /// <param name="request">The request.</param>
    /// <param name="maxSize">The maximum size of the content, in bytes; the limit of the client applies too when it is smaller.</param>
    /// <param name="requireSuccess"><see langword="true"/> to fail for an error status, without reading the content.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The status and the content of the response.</returns>
    /// <exception cref="HttpRequestException">
    /// The server cannot be reached, does not answer before the timeout of the client, closes the connection before the
    /// end of the content, or answers with an error status. When the content is too large, <see cref="HttpRequestException.HttpRequestError"/>
    /// is <see cref="HttpRequestError.ConfigurationLimitExceeded"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">The caller canceled the request.</exception>
    public static async Task<(HttpStatusCode StatusCode, byte[] Content)> SendAsync(HttpClient client, HttpRequestMessage request, long maxSize, bool requireSuccess, CancellationToken cancellationToken)
    {
        // The timeout of the client ends with the headers when the content is read from the stream of the response
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (client.Timeout != Timeout.InfiniteTimeSpan)
        {
            timeout.CancelAfter(client.Timeout);
        }

        HttpStatusCode? statusCode = null;
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            statusCode = response.StatusCode;
            if (requireSuccess)
            {
                response.EnsureSuccessStatusCode();
            }

            maxSize = Math.Min(maxSize, client.MaxResponseContentBufferSize);
            var content = await ReadContentAsync(response, request.RequestUri, maxSize, timeout.Token).ConfigureAwait(false);
            return (response.StatusCode, content);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException($"The server did not answer '{request.RequestUri}' before the timeout", new TimeoutException(ex.Message, ex), statusCode);
        }
        catch (IOException ex)
        {
            throw new HttpRequestException(HttpRequestError.ResponseEnded, $"The response of '{request.RequestUri}' could not be read: {ex.Message}", ex, statusCode);
        }
    }

    private static async Task<byte[]> ReadContentAsync(HttpResponseMessage response, Uri? uri, long maxSize, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > maxSize)
            throw CreateTooLargeException(response, uri, maxSize);

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var content = new MemoryStream();
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (content.Length + read > maxSize)
                    throw CreateTooLargeException(response, uri, maxSize);

                content.Write(buffer, 0, read);
            }

            return content.ToArray();
        }
    }

    private static HttpRequestException CreateTooLargeException(HttpResponseMessage response, Uri? uri, long maxSize)
        => new(HttpRequestError.ConfigurationLimitExceeded, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The response of '{uri}' is larger than {maxSize} bytes"), inner: null, response.StatusCode);
}
