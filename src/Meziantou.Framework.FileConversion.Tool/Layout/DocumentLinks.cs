namespace Meziantou.Framework.FileConversionTool.Layout;

/// <summary>
/// The links between the documents of an input that the web platform lays out. The documents are served from URLs that only exist
/// in the tool, so a link to one of them must go to its page in a PDF output, and not to its URL.
/// </summary>
/// <param name="baseUrl">The base of the URLs the documents are served from.</param>
/// <param name="getDocumentKey">Gets the key of the document of a URL, unique among the documents of all the inputs, or null.</param>
/// <param name="getFile">Gets the local file of a URL, which a link can go to when the output does not have it, or null.</param>
internal sealed class DocumentLinks(string baseUrl, Func<string, string?> getDocumentKey, Func<string, FullPath?>? getFile = null)
{
    /// <summary>Gets a value indicating whether a URL only exists in the tool.</summary>
    public bool IsInternalUrl(string url) => url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase);

    public string? GetDocumentKey(string url) => getDocumentKey(url);

    public FullPath? GetFile(string url) => getFile?.Invoke(url);
}
