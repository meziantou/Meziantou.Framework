using System.Buffers;
using System.Collections.Immutable;
using System.Text;

namespace Meziantou.Framework.Markdown;

/// <summary>Writes the URLs, the raw HTML and the escaped text of the HTML renderers.</summary>
internal static class MarkdownHtmlText
{
    // The characters that code escapes
    private static readonly SearchValues<char> SoftEscapedCharacters = SearchValues.Create("&<\0");

    // The characters a URL keeps as they are: a % is kept only before two hexadecimal digits, so it is not one of them
    private static readonly SearchValues<char> UriSafeCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789;/?:@&=+$,-_.!~*'()#");

    // The characters that a browser removes from the start of a URL: the C0 controls and the space
    private static readonly SearchValues<char> UrlLeadingCharacters = SearchValues.Create("\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\v\f\r\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F ");

    /// <summary>Appends a URL to the value of an attribute, resolved, rewritten and percent-encoded as the options ask. A URL whose scheme is not allowed is empty.</summary>
    /// <param name="output">Where to write the URL.</param>
    /// <param name="uri">The URL, which must not be in <paramref name="scratch"/>.</param>
    /// <param name="options">How to write the URL.</param>
    /// <param name="scratch">The buffer of the caller that the URL is encoded in, which is created when it is needed.</param>
    public static void AppendUrl(PooledStringBuilder output, ReadOnlySpan<char> uri, MarkdownHtmlRendererOptions options, ref PooledStringBuilder? scratch)
    {
        if (options.BaseUrl is not null || options.LinkRewriter is not null)
        {
            var str = uri.ToString();
            if (options.BaseUrl is { } baseUrl && Uri.TryCreate(str, UriKind.RelativeOrAbsolute, out var relative) && !relative.IsAbsoluteUri && Uri.TryCreate(baseUrl, relative, out var absolute))
            {
                str = absolute.AbsoluteUri;
            }

            if (options.LinkRewriter is { } rewriter)
            {
                str = rewriter(str);
            }

            uri = str.AsSpan();
        }

        var escapeNonAscii = options.EscapeNonAsciiUrlCharacters;
        var isSafe = !uri.ContainsAnyExcept(UriSafeCharacters) || (!escapeNonAscii && IsSafeExceptNonAscii(uri));
        if (isSafe)
        {
            if (options.AllowedUrlSchemes is { } allowedSchemes && !IsAllowedUrl(uri, allowedSchemes))
            {
                return;
            }

            output.AppendHtmlEscaped(uri);
            return;
        }

        var sb = scratch ??= new PooledStringBuilder(128);
        sb.Clear();
        AppendPercentEncoded(uri, escapeNonAscii, sb);
        var normalized = sb.AsSpan();
        if (options.AllowedUrlSchemes is { } schemes && !IsAllowedUrl(normalized, schemes))
        {
            return;
        }

        output.AppendHtmlEscaped(normalized);
    }

    /// <summary>Appends a URL that is in <paramref name="sb"/>, which can be the scratch buffer.</summary>
    public static void AppendUrlFromScratch(PooledStringBuilder output, PooledStringBuilder sb, MarkdownHtmlRendererOptions options, ref PooledStringBuilder? scratch)
    {
        if (options.BaseUrl is not null || options.LinkRewriter is not null)
        {
            AppendUrl(output, sb.ToString(), options, ref scratch);
            return;
        }

        var uri = sb.AsSpan();
        var escapeNonAscii = options.EscapeNonAsciiUrlCharacters;
        var isSafe = !uri.ContainsAnyExcept(UriSafeCharacters) || (!escapeNonAscii && IsSafeExceptNonAscii(uri));
        if (isSafe)
        {
            if (options.AllowedUrlSchemes is { } allowedSchemes && !IsAllowedUrl(uri, allowedSchemes))
            {
                return;
            }

            output.AppendHtmlEscaped(uri);
            return;
        }

        var str = uri.ToString();
        sb.Clear();
        AppendPercentEncoded(str.AsSpan(), escapeNonAscii, sb);
        var normalized = sb.AsSpan();
        if (options.AllowedUrlSchemes is { } schemes && !IsAllowedUrl(normalized, schemes))
        {
            return;
        }

        output.AppendHtmlEscaped(normalized);
    }

    private static void AppendPercentEncoded(ReadOnlySpan<char> uri, bool escapeNonAscii, PooledStringBuilder target)
    {
        const string Hex = "0123456789ABCDEF";
        Span<byte> bytes = stackalloc byte[4];
        for (var i = 0; i < uri.Length; i++)
        {
            var c = uri[i];
            if (c == '%' && i + 2 < uri.Length && char.IsAsciiHexDigit(uri[i + 1]) && char.IsAsciiHexDigit(uri[i + 2]))
            {
                target.Append(c);
            }
            else if (UriSafeCharacters.Contains(c) || (!escapeNonAscii && c >= 128))
            {
                target.Append(c);
            }
            else
            {
                if (Rune.DecodeFromUtf16(uri[i..], out var rune, out var consumed) != OperationStatus.Done || c == '\0')
                {
                    rune = Rune.ReplacementChar;
                    consumed = 1;
                }

                var length = rune.EncodeToUtf8(bytes);
                for (var j = 0; j < length; j++)
                {
                    var b = bytes[j];
                    target.Append('%');
                    target.Append(Hex[b >> 4]);
                    target.Append(Hex[b & 0xF]);
                }

                i += consumed - 1;
            }
        }
    }

    /// <summary>Appends raw HTML, whose tags that GitHub does not allow are escaped with <see cref="MarkdownExtensions.TagFilter"/>.</summary>
    public static void AppendHtml(PooledStringBuilder output, ReadOnlySpan<char> html, bool tagFilter, bool followedByLineEnding)
    {
        while (!html.IsEmpty)
        {
            var index = tagFilter ? html.IndexOfAny('<', '\0') : html.IndexOf('\0');
            if (index < 0)
            {
                output.Append(html);
                return;
            }

            output.Append(html[..index]);
            if (html[index] == '\0')
            {
                output.Append('\uFFFD');
            }
            else
            {
                output.Append(IsDisallowedTag(html[index..], followedByLineEnding) ? "&lt;" : "<");
            }

            html = html[(index + 1)..];
        }
    }

    /// <summary>Appends text without escaping the characters &gt; and ".</summary>
    public static void AppendSoftEscaped(PooledStringBuilder output, scoped ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            var index = text.IndexOfAny(SoftEscapedCharacters);
            if (index < 0)
            {
                output.Append(text);
                return;
            }

            output.Append(text[..index]);
            output.Append(text[index] switch
            {
                '<' => "&lt;",
                '&' => "&amp;",
                _ => "\uFFFD",
            });
            text = text[(index + 1)..];
        }
    }

    public static void AppendWithoutTablePipes(ReadOnlySpan<char> span, PooledStringBuilder sb)
    {
        while (true)
        {
            var idx = span.IndexOf("\\|", StringComparison.Ordinal);
            if (idx < 0)
            {
                sb.Append(span);
                return;
            }

            sb.Append(span[..idx]);
            sb.Append('|');
            span = span[(idx + 2)..];
        }
    }

    /// <summary>Gets the scheme of a URL, as the URL Standard reads it: an ASCII letter, then ASCII letters, digits, +, - and ., then a colon.</summary>
    public static bool TryGetUrlScheme(ReadOnlySpan<char> url, out ReadOnlySpan<char> scheme)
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

    // Whether a URL is relative, or its scheme is one of the allowed ones, ignoring case. The scheme is read as a browser reads
    // it: after the spaces and the control characters at the start, which it ignores, and without the tabs and the line
    // endings, which it removes from the whole URL. "java\tscript:" is a javascript: URL.
    private static bool IsAllowedUrl(ReadOnlySpan<char> url, ImmutableArray<string> allowedSchemes)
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

    private static bool IsSafeExceptNonAscii(ReadOnlySpan<char> uri)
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

    private static bool IsDisallowedTag(ReadOnlySpan<char> tag, bool followedByLineEnding)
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
}
