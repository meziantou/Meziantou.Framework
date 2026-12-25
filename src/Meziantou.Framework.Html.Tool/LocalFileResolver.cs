using System.Buffers;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.Html.Tool;

/// <summary>
/// Finds the files that the URLs of a page name. The URLs are not trusted: only the files under the root folder are found.
/// </summary>
internal sealed class LocalFileResolver
{
    // The path of the URLs is the full path of the files, whose first segment is the root of the file system: "https://local.invalid/C%3A%5C/site/index.html"
    private const string LocalOrigin = "https://local.invalid";

    private static readonly XPathExpression BaseExpression = new XPathEvaluator().CreateExpression("//base/@href");

    // A decoded segment must be a single name: a separator would start another path, and ':' a drive or a stream on Windows
    private static readonly SearchValues<char> InvalidNameChars = SearchValues.Create(OperatingSystem.IsWindows() ? "/\\:\0" : "/\0");

    private readonly FullPath _rootDirectory;
    private readonly string _rootUrl;

    // Null when the relative URLs are external
    private readonly string? _baseUrl;

    /// <param name="htmlFile">The page, whose first base element, if any, gives the base of the relative URLs.</param>
    /// <param name="path">The path of the page.</param>
    /// <param name="rootDirectory">The folder of the root-relative URLs, which contains all the files.</param>
    public LocalFileResolver(HtmlFile htmlFile, FullPath path, FullPath rootDirectory)
    {
        _rootDirectory = rootDirectory;
        _rootUrl = CreateUrl(rootDirectory);
        _baseUrl = CreateUrl(path);
        if (htmlFile.SelectNodes(BaseExpression).FirstOrDefault() is Attr { Value: var value } && !string.IsNullOrWhiteSpace(value) && Url.CanParse(value, _baseUrl))
        {
            _baseUrl = ResolveUrl(value)?.Href;
        }
    }

    /// <summary>Finds the file of a URL, without its query and its fragment.</summary>
    public LocalFileResult TryGetFile(string url, out FullPath path)
    {
        path = default;
        if (ResolveUrl(url) is not { } resolvedUrl)
            return LocalFileResult.NotFound;

        // The segments are checked before a path is created from them: on Windows, a path such as "\\server\share" connects to the server
        var segments = resolvedUrl.Pathname[1..].Split('/').Select(Uri.UnescapeDataString).ToArray();
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(segments[0], Path.GetPathRoot(_rootDirectory.Value), pathComparison) ||
            segments[^1] is "" ||
            segments.Skip(1).Any(segment => segment.AsSpan().ContainsAny(InvalidNameChars)))
        {
            return LocalFileResult.NotFound;
        }

        try
        {
            path = FullPath.FromPath(Path.Combine(segments));
        }
        catch (PathTooLongException)
        {
            return LocalFileResult.NotFound;
        }

        if (!File.Exists(path))
            return LocalFileResult.NotFound;

        // The links are resolved too: a link of the root folder must not give access to the files of another folder
        return path.IsChildOf(_rootDirectory) &&
            path.TryGetCanonicalPath(out var canonicalPath) &&
            _rootDirectory.TryGetCanonicalPath(out var canonicalRootDirectory) &&
            canonicalPath.Value.IsChildOf(canonicalRootDirectory.Value) ? LocalFileResult.Found : LocalFileResult.OutsideRootDirectory;
    }

    /// <summary>Resolves a URL as a browser does. Returns null when it is not the URL of a local file.</summary>
    private Url? ResolveUrl(string url)
    {
        // The characters that the URL parser ignores
        url = string.Concat(url.Where(c => c is not ('\t' or '\n' or '\r')));
        url = url[url.TakeWhile(c => c <= ' ').Count()..];
        if (_baseUrl is null || url is "" || Url.CanParse(url))
            return null;

        var isRootRelative = url[0] is '/' or '\\' && url is not [_, '/' or '\\', ..];
        var result = isRootRelative ? Url.Parse(_rootUrl + url) : Url.Parse(url, _baseUrl);
        return result?.Origin is LocalOrigin ? result : null;
    }

    private static string CreateUrl(FullPath path)
    {
        var root = Path.GetPathRoot(path.Value)!;
        var segments = path.Value[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', [LocalOrigin, Uri.EscapeDataString(root), .. segments.Select(Uri.EscapeDataString)]);
    }
}
