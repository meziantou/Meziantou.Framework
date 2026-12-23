using System.IO.Compression;
using Meziantou.Framework.FileConversionTool.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.FileConversionTool.Epub;

/// <summary>
/// Serves the files of a book to the browsing context that renders it, from the URLs of <see cref="BaseUrl"/>. Every other
/// URL is a network error: a book does not load anything from the network.
/// </summary>
internal sealed class EpubDocumentLoader(ZipArchive archive, EpubPackage package) : DocumentLoader
{
    public const string BaseUrl = "https://epub.invalid/";

    private readonly HashSet<string> _reportedPaths = new(StringComparer.Ordinal);

    /// <summary>Gets the method called with a message, once for each document that is not valid.</summary>
    public Action<string>? Warn { get; init; }

    /// <summary>Gets the path in the archive of a URL, or null when it is not the URL of a file of the book.</summary>
    public static string? GetPath(string url) => url.StartsWith(BaseUrl, StringComparison.Ordinal) ? EpubPackage.ResolvePath(basePath: "", url[BaseUrl.Length..]) : null;

    public static string GetUrl(string path) => BaseUrl + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(Load(request.Url));
    }

    private DocumentResource? Load(string url)
    {
        if (!url.StartsWith(BaseUrl, StringComparison.Ordinal))
            return null;

        var path = GetPath(url);
        if (path is null)
            return null;

        var entry = archive.GetEntry(path);
        if (entry is null)
            return new DocumentResource("Not found") { StatusCode = 404, Headers = [new("Content-Type", "text/plain")] };

        var data = ZipFiles.ReadEntry(entry);
        var mediaType = package.GetItemByPath(path)?.MediaType is { Length: > 0 } manifestMediaType ? manifestMediaType : MediaTypes.FromPath(path);
        if (mediaType is "application/xhtml+xml" && XhtmlRepair.GetError(data) is { } error)
        {
            // A browser shows the error of the XML parser instead of the document: it is read as HTML, whose parser accepts any text
            if (_reportedPaths.Add(path))
            {
                Warn?.Invoke($"the document '{path}' is not valid XML, and is read as HTML: {error}");
            }

            return new DocumentResource(XhtmlRepair.ToHtml(data)) { Headers = [new("Content-Type", "text/html; charset=" + XhtmlRepair.GetEncodingName(data))] };
        }

        return new DocumentResource(data) { Headers = [new("Content-Type", mediaType)] };
    }
}
