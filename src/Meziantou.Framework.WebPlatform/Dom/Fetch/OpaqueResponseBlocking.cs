using System.Text.Json;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Media.Containers;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// Opaque Response Blocking (https://github.com/annevk/orb), as Chromium and Firefox implement it: a cross-origin <c>no-cors</c>
/// response of an element (an image, a media resource or a script) that is neither an image, a media resource, a style sheet
/// nor a script is a network error, so that the data of the other origins is not given to the process of the page.
/// </summary>
/// <remarks>
/// The specification parses the response as JavaScript to decide whether a response with a blocked MIME type is a script. As
/// Chromium does, the response is blocked only when its content is identified as HTML, XML or JSON: the mislabeled scripts and
/// images still load. As in the browsers, the responses of <c>fetch()</c> are not blocked: the page cannot read them.
/// </remarks>
internal static class OpaqueResponseBlocking
{
    // The prefixes that prevent a resource from being included as a script
    private static readonly byte[][] JsonParserBreakers = [")]}'"u8.ToArray(), "{}&&"u8.ToArray(), "{} &&"u8.ToArray()];

    // https://github.com/annevk/orb#mime-type-classification: the opaque-blocklisted-never-sniffed MIME types
    private static readonly HashSet<string> NeverSniffedTypes = new(StringComparer.Ordinal)
    {
        "application/gzip", "application/msexcel", "application/mspowerpoint", "application/msword", "application/msword-template",
        "application/pdf", "application/vnd.ces-quickpoint", "application/vnd.ces-quicksheet", "application/vnd.ces-quickword",
        "application/vnd.ms-excel", "application/vnd.ms-excel.sheet.macroenabled.12", "application/vnd.ms-powerpoint",
        "application/vnd.ms-powerpoint.presentation.macroenabled.12", "application/vnd.ms-word", "application/vnd.ms-word.document.12",
        "application/vnd.ms-word.document.macroenabled.12", "application/vnd.msword",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "application/vnd.openxmlformats-officedocument.presentationml.template",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.template",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.template",
        "application/vnd.presentation-openxml", "application/vnd.presentation-openxmlm", "application/vnd.spreadsheet-openxml",
        "application/vnd.wordprocessing-openxml", "application/x-gzip", "application/x-protobuf", "application/x-protobuffer",
        "application/zip", "multipart/byteranges", "multipart/signed", "text/csv", "text/event-stream", "text/vtt",
    };

    /// <summary>Whether the response of a request is blocked.</summary>
    /// <param name="destination">The destination of the <c>no-cors</c> request.</param>
    /// <param name="status">The status of the response.</param>
    /// <param name="headers">The headers of the response.</param>
    /// <param name="content">The first bytes of the body.</param>
    public static bool IsBlocked(RequestDestination destination, int status, IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlySpan<byte> content)
    {
        if (destination is not (RequestDestination.Image or RequestDestination.Audio or RequestDestination.Video or RequestDestination.Script))
            return false;

        var mimeType = HeaderList.ExtractMimeType(headers);
        if (mimeType?.Essence == "text/css")
            return false;

        // The bytes of a range in the middle of a resource say nothing about its type
        var isStart = status != 206 || HttpCache.ParseContentRange(headers) is null or { First: 0 };
        if (isStart && StartsWithJsonParserBreaker(content))
            return true;

        if (mimeType is null || mimeType.IsJavaScript || mimeType.Essence == "image/svg+xml")
            return false;

        if (NeverSniffedTypes.Contains(mimeType.Essence))
            return true;

        var isBlocklisted = IsHtmlJsonOrXml(mimeType);
        if (!isBlocklisted && mimeType.Essence != "text/plain")
            return false;

        if ((status == 206 && isBlocklisted) || HeaderList.DetermineNosniff(headers))
            return true;

        if (!isStart || ImageHeaders.TryGetImageInfo(content, "", out _) || MediaContainer.SniffContainer(content) is not null)
            return false;

        return IsHtmlOrXmlContent(content) || IsJsonContent(content, isJsonType: IsJson(mimeType));
    }

    private static bool IsJson(MimeType mimeType) => mimeType.Essence is "application/json" or "text/json" || mimeType.Subtype.EndsWith("+json", StringComparison.Ordinal);

    /// <summary>The opaque-blocklisted MIME types. <c>application/dash+xml</c> is a media type.</summary>
    private static bool IsHtmlJsonOrXml(MimeType mimeType) => mimeType.Essence == "text/html" || IsJson(mimeType) || (mimeType.IsXml && mimeType.Essence != "application/dash+xml");

    private static bool StartsWithJsonParserBreaker(ReadOnlySpan<byte> content)
    {
        foreach (var prefix in JsonParserBreakers)
        {
            if (content.StartsWith(prefix))
                return true;
        }

        return false;
    }

    private static bool IsHtmlOrXmlContent(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            content = content[3..];
        }

        // An HTML comment is also a comment of JavaScript, up to the end of its line: the content after it is the one that
        // distinguishes a script from a document (WPT fetch/corb/script-html-js-polyglot.sub.html)
        content = TrimStart(content);
        while (content.StartsWith("<!--"u8))
        {
            var end = content.IndexOf("-->"u8);
            if (end < 0)
                return false;

            content = content[(end + 3)..];
            var newLine = content.IndexOfAny((byte)'\n', (byte)'\r');
            if (newLine < 0)
                return false;

            content = TrimStart(content[newLine..]);
        }

        return EmbeddedResources.SniffType(content) is "text/html" or "text/xml";

        static ReadOnlySpan<byte> TrimStart(ReadOnlySpan<byte> bytes) => bytes.TrimStart(" \t\r\n\f"u8);
    }

    /// <summary>
    /// Whether the first bytes are JSON: any JSON text (or an empty body) for a JSON MIME type, or an object with a member for
    /// the other types (a script can be another JSON text, e.g. <c>{}</c> or <c>"use strict"</c>).
    /// </summary>
    private static bool IsJsonContent(ReadOnlySpan<byte> content, bool isJsonType)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            content = content[3..];
        }

        var reader = new Utf8JsonReader(content, isFinalBlock: false, new JsonReaderState(new JsonReaderOptions { MaxDepth = 1000 }));
        var count = 0;
        try
        {
            while (reader.Read())
            {
                count++;
                if (count == 2 && !isJsonType && reader.TokenType == JsonTokenType.PropertyName)
                    return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return isJsonType;
    }
}
