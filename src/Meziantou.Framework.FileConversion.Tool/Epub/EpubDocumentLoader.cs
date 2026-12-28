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

    /// <summary>The maximum decompressed size of the style sheets that a document of the book loads: 32 MiB.</summary>
    public const long MaxStyleSheetsLength = 32 * 1024 * 1024;

    /// <summary>The maximum decompressed size of all the files that a document of the book loads: 1 GiB.</summary>
    public const long MaxDocumentLength = 1024 * 1024 * 1024;

    private long _remainingLength = MaxDocumentLength;
    private long _remainingStyleSheetsLength = MaxStyleSheetsLength;

    private readonly HashSet<string> _reportedPaths = new(StringComparer.Ordinal);

    /// <summary>Gets the method called with a message, once for each document that is not valid.</summary>
    public Action<string>? Warn { get; init; }

    /// <summary>Starts a document of the reading order: the limits of the size of the files are the ones of a document.</summary>
    public void StartDocument()
    {
        _remainingLength = MaxDocumentLength;
        _remainingStyleSheetsLength = MaxStyleSheetsLength;
    }

    /// <summary>Gets the path in the archive of a URL, or null when it is not the URL of a file of the book.</summary>
    public static string? GetPath(string url) => url.StartsWith(BaseUrl, StringComparison.Ordinal) ? EpubPackage.ResolvePath(basePath: "", url[BaseUrl.Length..]) : null;

    public static string GetUrl(string path) => BaseUrl + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(Load(request.Url, isStyleSheet: request.Destination is RequestDestination.Style));
    }

    private DocumentResource? Load(string url, bool isStyleSheet)
    {
        if (!url.StartsWith(BaseUrl, StringComparison.Ordinal))
            return null;

        var path = GetPath(url);
        if (path is null)
            return null;

        var entry = archive.GetEntry(path);
        if (entry is null)
            return new DocumentResource("Not found") { StatusCode = 404, Headers = [new("Content-Type", "text/plain")] };

        // A file is counted each time it is loaded: a document can load the same file from several URLs
        var remainingLength = isStyleSheet ? Math.Min(_remainingLength, _remainingStyleSheetsLength) : _remainingLength;
        var data = remainingLength >= ZipFiles.MaxEntryLength ? ZipFiles.ReadEntry(entry) : ZipFiles.TryReadEntry(entry, (int)remainingLength);
        if (data is null)
        {
            if (_reportedPaths.Add(path))
            {
                Warn?.Invoke(isStyleSheet && remainingLength == _remainingStyleSheetsLength
                    ? $"the style sheet '{path}' is not loaded: the style sheets of a document cannot be larger than {(MaxStyleSheetsLength / 1024 / 1024).ToString(CultureInfo.InvariantCulture)} MiB"
                    : $"the file '{path}' is not loaded: the files of a document cannot be larger than {(MaxDocumentLength / 1024 / 1024).ToString(CultureInfo.InvariantCulture)} MiB");
            }

            return null;
        }

        _remainingLength -= data.Length;
        if (isStyleSheet)
        {
            _remainingStyleSheetsLength -= data.Length;
        }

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
