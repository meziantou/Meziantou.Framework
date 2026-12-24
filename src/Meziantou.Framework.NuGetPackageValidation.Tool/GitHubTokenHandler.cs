using System.Net;

namespace Meziantou.Framework.NuGetPackageValidation.Tool;

/// <summary>Adds the token to the requests to GitHub. GitHub answers 404 when the token is expired or cannot access the repository, even
/// when the file is public, so the request is then sent again without the token.</summary>
internal sealed class GitHubTokenHandler(string token, HttpClient httpClient) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri && Program.CanSendGitHubToken(uri))
        {
            var response = await SendAsync(request, "Bearer " + token, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound))
                return response;

            response.Dispose();
        }

        return await SendAsync(request, authorization: null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string? authorization, CancellationToken cancellationToken)
    {
        // HttpClient does not send the same request twice. The requests of the validation have no content.
        using var copy = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var (name, values) in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(name, values);
        }

        if (authorization is not null)
        {
            // A token that is not a valid header value is not added
            copy.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        return await httpClient.SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }
}
