using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using System.Xml;
using Meziantou.Framework.WebPlatform;

namespace Meziantou.Framework.FileConversionTool.Epub;

/// <summary>Reads the XHTML documents that are not well-formed XML as HTML documents.</summary>
internal static partial class XhtmlRepair
{
    // The encoding is in the XML declaration, at the start of the document
    private const int MaxDeclarationLength = 256;

    /// <summary>Gets the error of the XML parser that loads a document, or null when the document is well-formed. The entities that the XHTML document types declare are valid.</summary>
    public static string? GetError(byte[] data)
    {
        try
        {
            _ = XmlDocumentParser.ParseDocument(data.AsSpan(), new XmlParserOptions { ContentType = "application/xhtml+xml" });
            return null;
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or DecoderFallbackException)
        {
            return ex.Message;
        }
    }

    /// <summary>Gets the encoding of the XML declaration of a document, or UTF-8.</summary>
    public static string GetEncodingName(byte[] data)
    {
        var declaration = Encoding.Latin1.GetString(data, 0, Math.Min(data.Length, MaxDeclarationLength));
        return EncodingRegex().Match(declaration) is { Success: true } match ? match.Groups["name"].Value : "utf-8";
    }

    /// <summary>
    /// Converts the tags of the empty elements (<c>&lt;title/&gt;</c>, <c>&lt;a id="a"/&gt;</c>) to a start tag and an end tag: the HTML parser reads
    /// them as start tags, which hides the rest of the document after a <c>title</c> or a <c>script</c> element.
    /// </summary>
    public static byte[] ToHtml(byte[] data)
    {
        // Latin-1 maps each byte to one character: the bytes of the text are kept as they are
        var text = Encoding.Latin1.GetString(data);
        var result = EmptyElementRegex().Replace(text, match => IsVoidElement(match.Groups["name"].ValueSpan) ? match.Value : $"<{match.Groups["name"].ValueSpan}{match.Groups["attributes"].ValueSpan.TrimEnd('/')}></{match.Groups["name"].ValueSpan}>");
        return Encoding.Latin1.GetBytes(result);
    }

    // https://html.spec.whatwg.org/multipage/syntax.html#void-elements
    private static bool IsVoidElement(ReadOnlySpan<char> name)
    {
        Span<char> lowerName = stackalloc char[8];
        if (name.Length > lowerName.Length)
            return false;

        var length = name.ToLowerInvariant(lowerName);
        return lowerName[..length] is "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "link" or "meta" or "param" or "source" or "track" or "wbr";
    }

    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The regex matches in linear time: the start of the text is short")]
    [GeneratedRegex("""^[^<]{0,3}<\?xml[^>]*\sencoding\s*=\s*["'](?<name>[A-Za-z][A-Za-z0-9._-]*)["']""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex EncodingRegex();

    // Without NonBacktracking, a tag with many slashes takes a quadratic time
    [GeneratedRegex("""<(?<name>[A-Za-z][A-Za-z0-9:_-]*)(?<attributes>(?:\s[^<>]*)?)/>""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex EmptyElementRegex();
}
