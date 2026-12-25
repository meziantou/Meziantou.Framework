using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.StaticFiles;

namespace Meziantou.Framework.Html.Tool;

/// <summary>Replaces the reference of an attribute with the content of its file.</summary>
internal static class ResourceInliner
{
    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

    /// <summary>Returns whether the browsers still use the attribute to load a resource when its URL is a data URL.</summary>
    public static bool CanInline(Attr attribute)
    {
        return attribute.OwnerElement switch
        {
            // The browsers do not support the data URLs in these elements
            { NamespaceUri: Namespaces.Svg, LocalName: "use" } => false,
            { NamespaceUri: Namespaces.Svg, LocalName: "script" } => attribute.LocalName is "href",
            { NamespaceUri: Namespaces.Html, LocalName: "script" } => attribute.LocalName is "src",
            _ => true,
        };
    }

    /// <param name="attribute">The attribute that references the file.</param>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The content of the file.</param>
    /// <param name="fragment">The fragment of the URL, with its <c>#</c>, or an empty string.</param>
    /// <param name="encoding">The encoding of the page.</param>
    public static void Inline(Attr attribute, string path, ReadOnlySpan<byte> content, string fragment, HtmlFileEncoding encoding)
    {
        var element = attribute.OwnerElement!;
        if (element.LocalName is "script" && element.NamespaceUri is Namespaces.Html or Namespaces.Svg)
        {
            var (text, isUtf8) = DecodeText(content, encoding);
            if (CanInlineScriptText(element, text, encoding))
            {
                element.RemoveAttributeNode(attribute);
                element.TextContent = text;
            }
            else
            {
                attribute.Value = CreateDataUrl(isUtf8 ? "text/javascript;charset=utf-8" : "text/javascript", content);
            }
        }
        else if (element is { LocalName: "link", NamespaceUri: Namespaces.Html })
        {
            // The DOM cannot rename an element, so the link is replaced with a new style element
            var style = element.OwnerDocument!.CreateElement("style");
            style.TextContent = EscapeStyleSheet(DecodeText(content, encoding).Text, encoding);
            element.ReplaceWith(style);
        }
        else
        {
            var contentType = ContentTypeProvider.TryGetContentType(path, out var value) ? value : "application/octet-stream";
            attribute.Value = CreateDataUrl(contentType, content) + fragment;
        }
    }

    private static string CreateDataUrl(string contentType, ReadOnlySpan<byte> content) => $"data:{contentType};base64,{Convert.ToBase64String(content)}";

    /// <summary>Decodes a script or a style sheet: in UTF-8 when it is valid, else in the encoding of the page as the browsers do.</summary>
    private static (string Text, bool IsUtf8) DecodeText(ReadOnlySpan<byte> content, HtmlFileEncoding encoding)
    {
        if (!System.Text.Unicode.Utf8.IsValid(content))
            return (encoding.Decode(content), false);

        var preamble = Encoding.UTF8.Preamble;
        return (Encoding.UTF8.GetString(content.StartsWith(preamble) ? content[preamble.Length..] : content), true);
    }

    /// <summary>Returns whether the script runs in the same way when it is the text of the element.</summary>
    internal static bool CanInlineScriptText(Element script, string text, HtmlFileEncoding encoding)
    {
        // The text of the SVG scripts is escaped as the one of any other element, and these scripts are never deferred
        if (script.NamespaceUri is Namespaces.Svg)
            return true;

        // The attributes have no effect on a classic script without src: it would run before the page is parsed. A module is always deferred.
        var isModule = string.Equals(script.GetAttribute("type")?.Trim(), "module", StringComparison.OrdinalIgnoreCase);
        if (!isModule && (script.HasAttribute("defer") || script.HasAttribute("async")))
            return false;

        // The parser ends the element at the first "</script", but not when it is after "<!--" and "<script"
        // https://html.spec.whatwg.org/multipage/scripting.html#restrictions-for-contents-of-script-elements
        if (text.Contains("</script", StringComparison.OrdinalIgnoreCase))
            return false;

        var commentIndex = text.IndexOf("<!--", StringComparison.Ordinal);
        if (commentIndex >= 0 && text.AsSpan(commentIndex).Contains("<script", StringComparison.OrdinalIgnoreCase))
            return false;

        return encoding.CanEncode(text);
    }

    /// <summary>
    /// Escapes what cannot be written in a style element: its end tag, and the characters that the encoding of the page cannot
    /// represent. These are only valid in the strings, the URLs, the identifiers and the comments, where CSS accepts the escapes.
    /// </summary>
    internal static string EscapeStyleSheet(string css, HtmlFileEncoding encoding)
    {
        if (!css.Contains("</style", StringComparison.OrdinalIgnoreCase) && encoding.CanEncode(css))
            return css;

        var result = new StringBuilder(css.Length);
        var backslashCount = 0;
        var index = 0;
        foreach (var rune in css.EnumerateRunes())
        {
            if (!encoding.CanEncode(rune))
            {
                // The character can already be escaped
                if (backslashCount % 2 is 0)
                {
                    result.Append('\\');
                }

                result.Append(CultureInfo.InvariantCulture, $"{rune.Value:X} ");
            }
            else if (rune.Value is '/' && index > 0 && css[index - 1] is '<' && css.AsSpan(index + 1).StartsWith("style", StringComparison.OrdinalIgnoreCase))
            {
                result.Append("\\/");
            }
            else
            {
                result.Append(css, index, rune.Utf16SequenceLength);
            }

            backslashCount = rune.Value is '\\' ? backslashCount + 1 : 0;
            index += rune.Utf16SequenceLength;
        }

        return result.ToString();
    }
}
