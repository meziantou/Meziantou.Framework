using System.Net.Http.Headers;

namespace Meziantou.Framework;

internal static class GitHubApi
{
    /// <summary>Gets a resource of the GitHub API, with the token of the <c>GITHUB_TOKEN</c> environment variable when it is set.</summary>
    /// <remarks>Anonymous calls share the rate limit of the IP address, which other jobs often exhaust on the GitHub-hosted runners.</remarks>
    public static async Task<string> GetStringAsync(string path, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/" + path);
        var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await SharedHttpClient.InstanceWithAutoRedirect.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }
}
