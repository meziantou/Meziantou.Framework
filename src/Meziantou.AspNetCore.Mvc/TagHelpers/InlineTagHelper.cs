using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace Meziantou.AspNetCore.Mvc.TagHelpers;

/// <summary>Base class for TagHelpers that inline external files into HTML elements with caching support.</summary>
/// <remarks>
/// This abstract class provides functionality to read files from the web root, cache their contents,
/// and automatically invalidate the cache when files change. It supports reading files as both text
/// and Base64-encoded strings.
/// </remarks>
public abstract partial class InlineTagHelper : TagHelper
{
    // The text and Base64 representations of a file must not share a cache entry, otherwise a file inlined
    // both ways (<inline-img> and <inline-style> for instance) serves whichever encoding was computed first.
    private const string TextCacheKeyPrefix = "InlineTagHelper-text-";
    private const string Base64CacheKeyPrefix = "InlineTagHelper-base64-";

    private readonly IWebHostEnvironment _webHostEnvironment;
    private readonly IMemoryCache _cache;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="InlineTagHelper"/> class.</summary>
    /// <param name="webHostEnvironment">The web host environment for accessing web root files.</param>
    /// <param name="cache">The memory cache for storing file contents.</param>
    /// <param name="logger">The logger used to report missing files.</param>
    protected InlineTagHelper(IWebHostEnvironment webHostEnvironment, IMemoryCache cache, ILogger logger)
    {
        _webHostEnvironment = webHostEnvironment;
        _cache = cache;
        _logger = logger;
    }

    private async Task<string?> GetContentAsync(ICacheEntry entry, string path, Func<IFileInfo, Task<string>> getContent)
    {
        var fileProvider = _webHostEnvironment.WebRootFileProvider;

        // Watch the path even when the file is missing, so the entry is invalidated if the file is created later
        entry.AddExpirationToken(fileProvider.Watch(path));

        var file = fileProvider.GetFileInfo(path);
        if (!file.Exists)
        {
            LogFileNotFound(path);

            // A size must be set on every entry when the application configures MemoryCacheOptions.SizeLimit
            entry.SetSize(1);
            return null;
        }

        var content = await getContent(file);
        entry.SetSize(content.Length);
        return content;
    }

    // "~/" is the web root in the Razor views
    private static string NormalizePath(string path) => path.StartsWith("~/", StringComparison.Ordinal) ? path[2..] : path;

    /// <summary>Gets the file content as a string with caching support.</summary>
    /// <param name="path">The path to the file, relative to the web root. It can start with <c>~/</c>.</param>
    /// <returns>The file content as a string, or <see langword="null"/> if the path is <see langword="null"/> or the file doesn't exist.</returns>
    protected Task<string?> GetFileContentAsync(string? path)
    {
        if (path is null)
            return Task.FromResult<string?>(null);

        path = NormalizePath(path);
        return _cache.GetOrCreateAsync(TextCacheKeyPrefix + path, entry =>
        {
            return GetContentAsync(entry, path, ReadFileContentAsStringAsync);
        });
    }

    /// <summary>Gets the file content as a Base64-encoded string with caching support.</summary>
    /// <param name="path">The path to the file, relative to the web root. It can start with <c>~/</c>.</param>
    /// <returns>The file content as a Base64 string, or <see langword="null"/> if the path is <see langword="null"/> or the file doesn't exist.</returns>
    protected Task<string?> GetFileContentBase64Async(string? path)
    {
        if (path is null)
            return Task.FromResult<string?>(null);

        path = NormalizePath(path);
        return _cache.GetOrCreateAsync(Base64CacheKeyPrefix + path, entry =>
        {
            return GetContentAsync(entry, path, ReadFileContentAsBase64Async);
        });
    }

    // The content of <script> and <style> is raw text: the element ends at the first matching close sequence,
    // whatever the JavaScript or CSS syntax around it. "<\/tag" is equivalent inside strings and regexes,
    // and "</tag" cannot legally appear anywhere else.
    internal static string EscapeClosingTag(string content, string tagName)
    {
        return ReplaceTagStart(content, startIndex: 0, "</" + tagName, "</".Length, static (result, _) => result.Append("<\\/"));
    }

    // https://html.spec.whatwg.org/multipage/scripting.html#restrictions-for-contents-of-script-elements
    // After "<!--" and until "-->", a "<script" tag makes the HTML parser ignore the next "</script>". When there is no "-->",
    // the element would contain the rest of the page. Only this "<script" is escaped: "<!--" can be a comment and
    // "i<scripts.length" an expression, where an escape sequence is a syntax error. "\u003C" is valid in strings, templates,
    // regular expressions and JSON.
    internal static string EscapeScript(string content)
    {
        content = EscapeClosingTag(content, "script");

        var commentStart = content.IndexOf("<!--", StringComparison.Ordinal);
        while (commentStart >= 0)
        {
            // The dashes of "<!--" can be the ones of "-->"
            var commentEnd = content.IndexOf("-->", commentStart + "<!".Length, StringComparison.Ordinal);
            if (commentEnd < 0)
                return ReplaceTagStart(content, commentStart, "<script", "<".Length, AppendEscapedLessThan, IsEndOfTagName);

            commentStart = content.IndexOf("<!--", commentEnd, StringComparison.Ordinal);
        }

        return content;

        static bool IsEndOfTagName(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r' or '/' or '>';

        static void AppendEscapedLessThan(StringBuilder result, int precedingBackslashCount)
        {
            // "\<" is already an escape sequence
            result.Append(precedingBackslashCount % 2 is 0 ? "\\u003C" : "u003C");
        }
    }

    /// <summary>Replaces the first characters of each tag, and keeps the case of its name.</summary>
    private static string ReplaceTagStart(string content, int startIndex, string tag, int replacedLength, Action<StringBuilder, int> appendReplacement, Func<char, bool>? isEndOfTagName = null)
    {
        StringBuilder? result = null;
        var copiedLength = 0;
        for (var index = content.IndexOf(tag, startIndex, StringComparison.OrdinalIgnoreCase); index >= 0; index = content.IndexOf(tag, index + tag.Length, StringComparison.OrdinalIgnoreCase))
        {
            if (isEndOfTagName is not null && (index + tag.Length == content.Length || !isEndOfTagName(content[index + tag.Length])))
                continue;

            var backslashCount = 0;
            while (backslashCount < index && content[index - backslashCount - 1] is '\\')
            {
                backslashCount++;
            }

            result ??= new StringBuilder(content.Length + 16);
            result.Append(content, copiedLength, index - copiedLength);
            appendReplacement(result, backslashCount);
            copiedLength = index + replacedLength;
        }

        return result is null ? content : result.Append(content, copiedLength, content.Length - copiedLength).ToString();
    }

    private static async Task<string> ReadFileContentAsStringAsync(IFileInfo file)
    {
        await using var stream = file.CreateReadStream();
        using var textReader = new StreamReader(stream);
        return await textReader.ReadToEndAsync();
    }

    [SuppressMessage("Usage", "MA0032:Use a cancellation token", Justification = "We don't want to cancel this task as it fills the cache for the next one and should be quick")]
    private static async Task<string> ReadFileContentAsBase64Async(IFileInfo file)
    {
        await using var stream = file.CreateReadStream();
        using var writer = new MemoryStream();

        await stream.CopyToAsync(writer);
        writer.Seek(0, SeekOrigin.Begin);
        return Convert.ToBase64String(writer.ToArray());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot inline '{Path}': the file does not exist in the web root")]
    private partial void LogFileNotFound(string path);
}
