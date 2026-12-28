using System.Collections.Concurrent;
using System.Net;

namespace Meziantou.Framework.NuGetPackageValidation.Rules;

/// <summary>Downloads the source files of a package. The assemblies of a package share most of their source files,
/// so each URL is requested once. This class is not thread-safe.</summary>
internal sealed class SourceFileDownloader(NuGetPackageValidationContext context) : IDisposable
{
    private const int MaxConcurrentDownloads = 8;

    private readonly SemaphoreSlim _semaphore = new(MaxConcurrentDownloads);
    private readonly Dictionary<string, Task<SourceFile>> _files = new(StringComparer.Ordinal);

    /// <summary>The servers that were still unavailable after all the retries. The other files of these servers are not retried, so an outage does not add the delays to each file.</summary>
    private readonly ConcurrentDictionary<string, bool> _unavailableServers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts to download a file, or returns the download already started for this URL. The task only fails when the validation is canceled.</summary>
    public Task<SourceFile> DownloadAsync(Uri uri)
    {
        if (!_files.TryGetValue(uri.AbsoluteUri, out var file))
        {
            file = DownloadCoreAsync(uri);
            _files.Add(uri.AbsoluteUri, file);
        }

        return file;
    }

    private async Task<SourceFile> DownloadCoreAsync(Uri uri)
    {
        await _semaphore.WaitAsync(context.CancellationToken).ConfigureAwait(false);
        try
        {
            // The shared HttpClient already retries, but only for a few seconds. A server can refuse some requests for longer.
            // The semaphore is not released during the delays, to send fewer requests to a server that is overloaded.
            foreach (var delay in context.SourceFileRetryDelays)
            {
                var (file, isTransientError) = await SendAsync(uri).ConfigureAwait(false);
                if (!isTransientError || _unavailableServers.ContainsKey(uri.Authority))
                    return file;

                await Task.Delay(delay, context.CancellationToken).ConfigureAwait(false);
            }

            var (lastFile, isUnavailable) = await SendAsync(uri).ConfigureAwait(false);
            if (isUnavailable)
            {
                _unavailableServers.TryAdd(uri.Authority, true);
            }

            return lastFile;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task<(SourceFile File, bool IsTransientError)> SendAsync(Uri uri)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await context.SendHttpRequestAsync(request, context.CancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var isTransientError = response.StatusCode is >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;
                return (new SourceFile(Hashes: null, string.Create(CultureInfo.InvariantCulture, $" (HTTP status code = {(int)response.StatusCode})")), isTransientError);
            }

            var content = await response.Content.ReadAsStreamAsync(context.CancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                var hashes = await SourceFileHashes.ComputeAsync(content, context.MaxFileSize, context.CancellationToken).ConfigureAwait(false);
                return (new SourceFile(hashes, Error: null), IsTransientError: false);
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new SourceFile(Hashes: null, ": " + ex.Message), ex is HttpRequestException or IOException);
        }
    }

    public void Dispose() => _semaphore.Dispose();

    /// <summary>The result of a download.</summary>
    /// <param name="Hashes">The hashes of the file, or <see langword="null"/> when it cannot be downloaded.</param>
    /// <param name="Error">The end of the error message, when the file cannot be downloaded.</param>
    internal sealed record SourceFile(SourceFileHashes? Hashes, string? Error)
    {
        [MemberNotNullWhen(true, nameof(Hashes))]
        public bool IsAccessible => Hashes is not null;
    }
}
