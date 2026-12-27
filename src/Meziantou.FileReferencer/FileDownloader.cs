using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Meziantou.NET.Sdk;

namespace Meziantou.FileReferencer;

internal sealed class FileDownloader
{
    private static readonly Lazy<Task<string?>> GitHubToken = new(GetGitHubTokenAsync);

    // Each file is loaded once, so all the references to a file insert the same content
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _remoteTexts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _remoteFiles = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<LocalFile>>> _localFiles = new(StringComparer.Ordinal);

    public static bool TryGetRemoteUri(string url, [NotNullWhen(true)] out Uri? uri)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static string GetLocalPath(string filePath, string url)
    {
        var parent = Path.GetDirectoryName(filePath) ?? Environment.CurrentDirectory;
        return Path.GetFullPath(Path.Combine(parent, url));
    }

    /// <exception cref="ReferenceException">The file cannot be downloaded</exception>
    public Task<string> DownloadTextAsync(Uri uri, CancellationToken cancellationToken)
    {
        return DownloadAsync(_remoteTexts, uri, DownloadFile, cancellationToken);
    }

    /// <exception cref="ReferenceException">The file cannot be downloaded</exception>
    public Task<byte[]> DownloadBytesAsync(Uri uri, CancellationToken cancellationToken)
    {
        return DownloadAsync(_remoteFiles, uri, DownloadFileRaw, cancellationToken);
    }

    /// <exception cref="ReferenceException">The file cannot be read</exception>
    public async Task<LocalFile> ReadLocalFileAsync(string fullPath, CancellationToken cancellationToken)
    {
        try
        {
            return await _localFiles.GetOrAdd(fullPath, _ => new(async () => new LocalFile(await File.ReadAllBytesAsync(fullPath, cancellationToken)))).Value;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ReferenceException($"The file '{fullPath}' does not exist.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ReferenceException($"Cannot read the file '{fullPath}': {ex.Message}", ex);
        }
    }

    internal static async Task<T> DownloadAsync<T>(ConcurrentDictionary<string, Lazy<Task<T>>> cache, Uri uri, Func<Uri, CancellationToken, Task<T>> download, CancellationToken cancellationToken)
    {
        try
        {
            return await cache.GetOrAdd(uri.AbsoluteUri, _ => new(() => download(uri, cancellationToken))).Value;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ReferenceException($"Cannot download '{uri}': the server did not answer in time.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            // InvalidOperationException: the charset of the response is unknown
            throw new ReferenceException($"Cannot download '{uri}': {ex.Message}", ex);
        }
    }

    private static async Task<string> DownloadFile(Uri url, CancellationToken cancellationToken)
    {
        using var request = await CreateRequest(url, cancellationToken);

        using var response = await SharedHttpClient.InstanceWithAutoRedirect.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static async Task<byte[]> DownloadFileRaw(Uri url, CancellationToken cancellationToken)
    {
        using var request = await CreateRequest(url, cancellationToken);

        using var response = await SharedHttpClient.InstanceWithAutoRedirect.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>Indicates whether the GitHub token can be sent to the URL: only to GitHub, and only over an encrypted connection.</summary>
    internal static bool CanSendGitHubToken(Uri url)
    {
        return url.Scheme == Uri.UriSchemeHttps
            && (string.Equals(url.Host, "github.com", StringComparison.OrdinalIgnoreCase) || string.Equals(url.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<HttpRequestMessage> CreateRequest(Uri url, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        // Try authenticate request
        if (CanSendGitHubToken(url))
        {
            var token = Environment.GetEnvironmentVariable("GH_TOKEN");
            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }
            else
            {
                var gitHubToken = await GitHubToken.Value.WaitAsync(cancellationToken);
                if (!string.IsNullOrEmpty(gitHubToken))
                {
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", gitHubToken);
                }
            }
        }

        return request;
    }

    private static async Task<string?> GetGitHubTokenAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Git.FindExecutable("gh"),
                Arguments = "auth token",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            if (process is null)
                return null;

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var token = await output;
            await error;
            return process.ExitCode == 0 ? token.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Public GitHub files can be downloaded without gh being installed.
            return null;
        }
    }
}
