using Meziantou.Framework;

namespace Meziantou.FileReferencer;

/// <summary>Loads the content of the referenced files.</summary>
/// <param name="getUpdatedFile">Gets the new content of a file that is modified during this run. It returns <see langword="null"/> when the file must be read from the disk</param>
internal sealed class ContentLoader(FileDownloader downloader, Func<FullPath, LocalFile?> getUpdatedFile)
{
    /// <exception cref="ReferenceException">The file cannot be loaded</exception>
    public async Task<string> LoadTextAsync(string filePath, string reference, RootFolder root, CancellationToken cancellationToken)
    {
        if (FileDownloader.TryGetRemoteUri(reference, out var uri))
            return await downloader.DownloadTextAsync(uri, cancellationToken);

        return (await LoadLocalFileAsync(filePath, reference, root, cancellationToken)).Text;
    }

    /// <exception cref="ReferenceException">The file cannot be loaded</exception>
    public async Task<byte[]> LoadBytesAsync(string filePath, string reference, RootFolder root, CancellationToken cancellationToken)
    {
        if (FileDownloader.TryGetRemoteUri(reference, out var uri))
            return await downloader.DownloadBytesAsync(uri, cancellationToken);

        return (await LoadLocalFileAsync(filePath, reference, root, cancellationToken)).Content;
    }

    /// <summary>Gets the actual path of a referenced file.</summary>
    /// <exception cref="ReferenceException">The path is not valid, or the file must not be read</exception>
    public static FullPath GetLocalPath(string filePath, string reference, RootFolder root)
    {
        string path;
        try
        {
            path = FileDownloader.GetLocalPath(filePath, reference);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            throw new ReferenceException($"The path '{reference}' is not valid: {ex.Message}", ex);
        }

        return root.GetReadablePath(path);
    }

    private async Task<LocalFile> LoadLocalFileAsync(string filePath, string reference, RootFolder root, CancellationToken cancellationToken)
    {
        var path = GetLocalPath(filePath, reference, root);
        return getUpdatedFile(path) ?? await downloader.ReadLocalFileAsync(path, cancellationToken);
    }
}
