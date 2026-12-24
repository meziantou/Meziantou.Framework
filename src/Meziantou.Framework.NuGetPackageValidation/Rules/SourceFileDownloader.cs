namespace Meziantou.Framework.NuGetPackageValidation.Rules;

/// <summary>Downloads the source files of a package. The assemblies of a package share most of their source files,
/// so each URL is requested once. This class is not thread-safe.</summary>
internal sealed class SourceFileDownloader(NuGetPackageValidationContext context) : IDisposable
{
    private const int MaxConcurrentDownloads = 8;

    private readonly SemaphoreSlim _semaphore = new(MaxConcurrentDownloads);
    private readonly Dictionary<string, Task<SourceFile>> _files = new(StringComparer.Ordinal);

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
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await context.SendHttpRequestAsync(request, context.CancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new SourceFile(Hashes: null, string.Create(CultureInfo.InvariantCulture, $" (HTTP status code = {(int)response.StatusCode})"));

            var content = await response.Content.ReadAsByteArrayAsync(context.CancellationToken).ConfigureAwait(false);
            return new SourceFile(new SourceFileHashes(content), Error: null);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SourceFile(Hashes: null, ": " + ex.Message);
        }
        finally
        {
            _semaphore.Release();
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
