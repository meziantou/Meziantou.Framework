using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Meziantou.NET.Sdk;

namespace Meziantou.FileReferencer;

internal static class FileDownloader
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> DownloadTasks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> DownloadRawTasks = new(StringComparer.Ordinal);
    private static readonly Lazy<Task<string?>> GitHubToken = new(GetGitHubTokenAsync);

    public static bool TryGetRemoteUri(string url, [NotNullWhen(true)] out Uri? uri)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static string GetLocalPath(string filePath, string url)
    {
        var parent = Path.GetDirectoryName(filePath) ?? Environment.CurrentDirectory;
        return Path.GetFullPath(Path.Combine(parent, url));
    }

    /// <exception cref="ReferenceException">The file does not exist or cannot be downloaded</exception>
    public static Task<string> DownloadFileAsync(string filePath, string url, CancellationToken cancellationToken = default)
    {
        return GetContentAsync(DownloadTasks, filePath, url, uri => DownloadFile(uri, cancellationToken), path => File.ReadAllTextAsync(path, cancellationToken));
    }

    /// <exception cref="ReferenceException">The file does not exist or cannot be downloaded</exception>
    public static Task<byte[]> DownloadFileRawAsync(string filePath, string url, CancellationToken cancellationToken = default)
    {
        return GetContentAsync(DownloadRawTasks, filePath, url, uri => DownloadFileRaw(uri, cancellationToken), path => File.ReadAllBytesAsync(path, cancellationToken));
    }

    private static async Task<T> GetContentAsync<T>(ConcurrentDictionary<string, Lazy<Task<T>>> cache, string filePath, string url, Func<Uri, Task<T>> download, Func<string, Task<T>> read)
    {
        if (TryGetRemoteUri(url, out var uri))
        {
            try
            {
                return await cache.GetOrAdd(uri.AbsoluteUri, _ => new(() => download(uri))).Value;
            }
            catch (HttpRequestException ex)
            {
                throw new ReferenceException($"Cannot download '{uri}': {ex.Message}", ex);
            }
        }

        var fullPath = GetLocalPath(filePath, url);
        try
        {
            return await cache.GetOrAdd(fullPath, _ => new(() => read(fullPath))).Value;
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
        var psi = new ProcessStartInfo
        {
            FileName = "gh",
            Arguments = "auth token",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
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
