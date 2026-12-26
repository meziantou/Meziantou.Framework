using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Markdown.Mathematics;
using Meziantou.Framework.Markdown.Parsing;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Markdown;

/// <summary>Renders a Markdown syntax tree as HTML, as the CommonMark reference implementation does.</summary>
public static class MarkdownHtmlRenderer
{
    // The titles of the alerts of GitHub, with their icons (Octicons, MIT license), as Meziantou.Framework.Markdown 1.x writes them
    private static readonly Dictionary<string, string> AlertTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NOTE"] = "<p class=\"markdown-alert-title\"><svg viewBox=\"0 0 16 16\" version=\"1.1\" width=\"16\" height=\"16\" aria-hidden=\"true\"><path d=\"M0 8a8 8 0 1 1 16 0A8 8 0 0 1 0 8Zm8-6.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13ZM6.5 7.75A.75.75 0 0 1 7.25 7h1a.75.75 0 0 1 .75.75v2.75h.25a.75.75 0 0 1 0 1.5h-2a.75.75 0 0 1 0-1.5h.25v-2h-.25a.75.75 0 0 1-.75-.75ZM8 6a1 1 0 1 1 0-2 1 1 0 0 1 0 2Z\"></path></svg>Note</p>",
        ["TIP"] = "<p class=\"markdown-alert-title\"><svg viewBox=\"0 0 16 16\" version=\"1.1\" width=\"16\" height=\"16\" aria-hidden=\"true\"><path d=\"M8 1.5c-2.363 0-4 1.69-4 3.75 0 .984.424 1.625.984 2.304l.214.253c.223.264.47.556.673.848.284.411.537.896.621 1.49a.75.75 0 0 1-1.484.211c-.04-.282-.163-.547-.37-.847a8.456 8.456 0 0 0-.542-.68c-.084-.1-.173-.205-.268-.32C3.201 7.75 2.5 6.766 2.5 5.25 2.5 2.31 4.863 0 8 0s5.5 2.31 5.5 5.25c0 1.516-.701 2.5-1.328 3.259-.095.115-.184.22-.268.319-.207.245-.383.453-.541.681-.208.3-.33.565-.37.847a.751.751 0 0 1-1.485-.212c.084-.593.337-1.078.621-1.489.203-.292.45-.584.673-.848.075-.088.147-.173.213-.253.561-.679.985-1.32.985-2.304 0-2.06-1.637-3.75-4-3.75ZM5.75 12h4.5a.75.75 0 0 1 0 1.5h-4.5a.75.75 0 0 1 0-1.5ZM6 15.25a.75.75 0 0 1 .75-.75h2.5a.75.75 0 0 1 0 1.5h-2.5a.75.75 0 0 1-.75-.75Z\"></path></svg>Tip</p>",
        ["IMPORTANT"] = "<p class=\"markdown-alert-title\"><svg viewBox=\"0 0 16 16\" version=\"1.1\" width=\"16\" height=\"16\" aria-hidden=\"true\"><path d=\"M0 1.75C0 .784.784 0 1.75 0h12.5C15.216 0 16 .784 16 1.75v9.5A1.75 1.75 0 0 1 14.25 13H8.06l-2.573 2.573A1.458 1.458 0 0 1 3 14.543V13H1.75A1.75 1.75 0 0 1 0 11.25Zm1.75-.25a.25.25 0 0 0-.25.25v9.5c0 .138.112.25.25.25h2a.75.75 0 0 1 .75.75v2.19l2.72-2.72a.749.749 0 0 1 .53-.22h6.5a.25.25 0 0 0 .25-.25v-9.5a.25.25 0 0 0-.25-.25Zm7 2.25v2.5a.75.75 0 0 1-1.5 0v-2.5a.75.75 0 0 1 1.5 0ZM9 9a1 1 0 1 1-2 0 1 1 0 0 1 2 0Z\"></path></svg>Important</p>",
        ["WARNING"] = "<p class=\"markdown-alert-title\"><svg viewBox=\"0 0 16 16\" version=\"1.1\" width=\"16\" height=\"16\" aria-hidden=\"true\"><path d=\"M6.457 1.047c.659-1.234 2.427-1.234 3.086 0l6.082 11.378A1.75 1.75 0 0 1 14.082 15H1.918a1.75 1.75 0 0 1-1.543-2.575Zm1.763.707a.25.25 0 0 0-.44 0L1.698 13.132a.25.25 0 0 0 .22.368h12.164a.25.25 0 0 0 .22-.368Zm.53 3.996v2.5a.75.75 0 0 1-1.5 0v-2.5a.75.75 0 0 1 1.5 0ZM9 11a1 1 0 1 1-2 0 1 1 0 0 1 2 0Z\"></path></svg>Warning</p>",
        ["CAUTION"] = "<p class=\"markdown-alert-title\"><svg viewBox=\"0 0 16 16\" version=\"1.1\" width=\"16\" height=\"16\" aria-hidden=\"true\"><path d=\"M4.47.22A.749.749 0 0 1 5 0h6c.199 0 .389.079.53.22l4.25 4.25c.141.14.22.331.22.53v6a.749.749 0 0 1-.22.53l-4.25 4.25A.749.749 0 0 1 11 16H5a.749.749 0 0 1-.53-.22L.22 11.53A.749.749 0 0 1 0 11V5c0-.199.079-.389.22-.53Zm.84 1.28L1.5 5.31v5.38l3.81 3.81h5.38l3.81-3.81V5.31L10.69 1.5ZM8 4a.75.75 0 0 1 .75.75v3.5a.75.75 0 0 1-1.5 0v-3.5A.75.75 0 0 1 8 4Zm0 8a1 1 0 1 1 0-2 1 1 0 0 1 0 2Z\"></path></svg>Caution</p>",
    };

    internal static readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> AlertTitlesLookup = AlertTitles.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly SearchValues<char> EscapedCharacters = SearchValues.Create("&<>\"\0");

    // The characters that code escapes
    internal static readonly SearchValues<char> SoftEscapedCharacters = SearchValues.Create("&<\0");

    // The characters a URL keeps as they are: a % is kept only before two hexadecimal digits, so it is not one of them
    internal static readonly SearchValues<char> UriSafeCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789;/?:@&=+$,-_.!~*'()#");

    internal static readonly char[] PipeTableWhitespace = [' ', '\t', '\n', '\f', '\r', '\u00A0', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200A', '\u202F', '\u205F', '\u3000'];

    // The characters that a browser removes from the start of a URL: the C0 controls and the space
    private static readonly SearchValues<char> UrlLeadingCharacters = SearchValues.Create("\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\v\f\r\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F ");

    /// <summary>Renders the document as HTML.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static string ToHtml(MarkdownSyntaxTree tree) => ToHtml(tree, options: null);

    /// <summary>Renders the document as HTML.</summary>
    /// <param name="tree">The document.</param>
    /// <param name="options">How to write the HTML, or <see langword="null"/> for <see cref="MarkdownHtmlRendererOptions.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    /// <exception cref="MarkdownMathException">A formula has LaTeX that is not supported, with <see cref="MarkdownMathRendering.MathMLStrict"/>.</exception>
    public static string ToHtml(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions? options) => Render(tree, options, plainText: false);

    // The HTML, or the plain text: the text of the HTML, without its tags and its HTML, and not escaped
    internal static string Render(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions? options, bool plainText)
    {
        ArgumentNullException.ThrowIfNull(tree);

        return MarkdownGreenHtmlRenderer.Render(tree, options ?? MarkdownHtmlRendererOptions.Default, plainText);
    }

    internal static bool TryGetMimeType(IReadOnlyDictionary<string, string> extensionToMimeType, ReadOnlySpan<char> extension, [NotNullWhen(true)] out string? mimeType)
    {
        if (extensionToMimeType is FrozenDictionary<string, string> frozen && frozen.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup))
        {
            return lookup.TryGetValue(extension, out mimeType);
        }

        return extensionToMimeType.TryGetValue(extension.ToString(), out mimeType);
    }

    internal static bool IsSafeExceptNonAscii(ReadOnlySpan<char> uri)
    {
        foreach (var c in uri)
        {
            if (c < 128 && !UriSafeCharacters.Contains(c))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsDisallowedTag(ReadOnlySpan<char> tag, bool followedByLineEnding)
    {
        var name = tag[1..];
        if (name.StartsWith('/'))
        {
            name = name[1..];
        }

        foreach (var disallowed in (ReadOnlySpan<string>)["title", "textarea", "style", "xmp", "iframe", "noembed", "noframes", "script", "plaintext"])
        {
            // A name that ends the text is followed by the line ending after it, when there is one
            if (followedByLineEnding && name.Length == disallowed.Length && name.Equals(disallowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (name.Length > disallowed.Length && name.StartsWith(disallowed, StringComparison.OrdinalIgnoreCase))
            {
                var next = name[disallowed.Length..];
                if (next[0] is ' ' or '\t' or '\n' or '\v' or '\f' or '\r' or '>' || next.StartsWith("/>", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a value indicating whether two documents render as the same HTML, with the default options. A line ending of the HTML
    /// is the same as another one: the line endings of the code change with the line ending of the document.
    /// </summary>
    /// <remarks>
    /// The HTML is compared in the buffers that it is written to, without creating the strings. It includes the content of the
    /// footnotes that are not referred to, which the HTML does not show: the formatter must not change them either (fuzz
    /// regression: a table of such a footnote became a paragraph).
    /// </remarks>
    internal static bool RenderAsTheSameHtml(MarkdownSyntaxTree tree, MarkdownSyntaxTree other)
    {
        // The limits depend on the length of the text, which is not the same: the documents get the ones of the longest
        var length = Math.Max(tree.GetText().Length, other.GetText().Length);
        var rendererOptions = MarkdownHtmlRendererOptions.Default;
        using var writer = MarkdownGreenHtmlRenderer.Write(tree, rendererOptions, plainText: false, unreferencedFootnotes: true, length);
        using var otherWriter = MarkdownGreenHtmlRenderer.Write(other, rendererOptions, plainText: false, unreferencedFootnotes: true, length);
        return EqualsIgnoringLineEndings(writer.Written, otherWriter.Written);
    }

    // Whether two texts are the same, \r\n and \r being \n
    internal static bool EqualsIgnoringLineEndings(ReadOnlySpan<char> text, ReadOnlySpan<char> other)
    {
        while (true)
        {
            var common = text.CommonPrefixLength(other);
            var afterCarriageReturn = common > 0 && text[common - 1] == '\r';
            text = text[common..];
            other = other[common..];

            // The \r that ends the common text and the \n after it on one side are a single line ending
            if (afterCarriageReturn)
            {
                var textLineFeed = text is ['\n', ..];
                var otherLineFeed = other is ['\n', ..];
                text = textLineFeed ? text[1..] : text;
                other = otherLineFeed ? other[1..] : other;
                if (textLineFeed || otherLineFeed)
                {
                    continue;
                }
            }

            if (text.IsEmpty || other.IsEmpty)
            {
                return text.IsEmpty && other.IsEmpty;
            }

            if (!TrySkipLineEnding(ref text) || !TrySkipLineEnding(ref other))
            {
                return false;
            }
        }

        static bool TrySkipLineEnding(ref ReadOnlySpan<char> text)
        {
            switch (text)
            {
                case ['\r', '\n', ..]:
                    text = text[2..];
                    return true;
                case ['\r' or '\n', ..]:
                    text = text[1..];
                    return true;
                default:
                    return false;
            }
        }
    }

    // The text of the HTML that replaces a character of SmartyPants, without its tags
    internal static string GetSmartyPantText(string html)
    {
        var text = new StringBuilder(html.Length);
        var remaining = html.AsSpan();
        while (remaining.IndexOf('<') is >= 0 and var start && remaining[start..].IndexOf('>') is >= 0 and var length)
        {
            text.Append(remaining[..start]);
            remaining = remaining[(start + length + 1)..];
        }

        text.Append(remaining);
        return MarkdownText.DecodeEntities(text.ToString());
    }

    // Whether a URL is relative, or its scheme is one of the allowed ones, ignoring case. The scheme is read as a browser reads
    // it: after the spaces and the control characters at the start, which it ignores, and without the tabs and the line
    // endings, which it removes from the whole URL. "java\tscript:" is a javascript: URL.
    internal static bool IsAllowedUrl(ReadOnlySpan<char> url, ImmutableArray<string> allowedSchemes)
    {
        if (!TryGetUrlScheme(url, out var scheme))
        {
            return true;
        }

        foreach (var allowed in allowedSchemes)
        {
            if (scheme.Equals(allowed.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The scheme of a URL, as the URL Standard reads it: an ASCII letter, then ASCII letters, digits, +, - and ., then a colon
    internal static bool TryGetUrlScheme(ReadOnlySpan<char> url, out ReadOnlySpan<char> scheme)
    {
        scheme = default;
        var start = url.IndexOfAnyExcept(UrlLeadingCharacters);
        if (start < 0)
        {
            return false;
        }

        url = url[start..];

        // The characters of the scheme, without the tabs and the line endings
        var length = 0;
        for (var i = 0; i < url.Length; i++)
        {
            var c = url[i];
            if (c is '\t' or '\n' or '\r')
            {
                continue;
            }

            if (c == ':')
            {
                if (length == 0)
                {
                    return false;
                }

                scheme = length == i ? url[..i] : url[..i].ToString().Replace("\t", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);
                return true;
            }

            if (!(char.IsAsciiLetter(c) || (length > 0 && (char.IsAsciiDigit(c) || c is '+' or '-' or '.'))))
            {
                return false;
            }

            length++;
        }

        return false;
    }
}
