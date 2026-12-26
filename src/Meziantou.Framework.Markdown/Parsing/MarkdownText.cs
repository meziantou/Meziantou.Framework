using System.Text;

namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>Reads the values of the text of the tokens.</summary>
internal static class MarkdownText
{
    /// <summary>Removes the backslash escapes and decodes the entities.</summary>
    public static string Unescape(string text) => Decode(text, backslashes: true);

    /// <summary>Decodes the entities of a text, where a backslash escapes nothing.</summary>
    public static string DecodeEntities(string text) => Decode(text, backslashes: false);

    private static string Decode(string text, bool backslashes)
    {
        if (!(backslashes ? text.AsSpan().ContainsAny('\\', '&') : text.AsSpan().Contains('&')))
        {
            return text;
        }

        using var builder = new PooledStringBuilder(text.Length);
        UnescapeCore(text.AsSpan(), builder, backslashes);
        return builder.ToString();
    }

    /// <summary>Removes backslash escapes and decodes HTML entities, returning <paramref name="text"/> directly when unchanged or writing to <paramref name="scratch"/>.</summary>
    public static ReadOnlySpan<char> Unescape(ReadOnlySpan<char> text, PooledStringBuilder scratch)
    {
        if (!text.ContainsAny('\\', '&'))
        {
            return text;
        }

        scratch.Clear();
        UnescapeCore(text, scratch, backslashes: true);
        return scratch.AsSpan();
    }

    private static void UnescapeCore(ReadOnlySpan<char> text, PooledStringBuilder builder, bool backslashes)
    {
        Span<char> entityBuffer = stackalloc char[2];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (backslashes && c == '\\' && i + 1 < text.Length && Scanners.IsEscapable(text[i + 1]))
            {
                builder.Append(text[i + 1]);
                i++;
            }
            else if (c == '&' && MatchEntity(text[i..]) is > 0 and var entityLength)
            {
                builder.Append(HtmlEntities.Decode(text.Slice(i, entityLength), entityBuffer));
                i += entityLength - 1;
            }
            else
            {
                builder.Append(c);
            }
        }
    }

    /// <summary>Matches an HTML entity or numeric character reference at the start of <paramref name="text"/>. Returns its length, or 0.</summary>
    public static int MatchEntity(ReadOnlySpan<char> text)
    {
        if (text.Length < 4 || text[0] != '&')
        {
            return 0;
        }

        if (text[1] == '#')
        {
            if (text[2] is 'x' or 'X')
            {
                var i = 3;
                var limit = Math.Min(text.Length, 9);
                while (i < limit && char.IsAsciiHexDigit(text[i]))
                {
                    i++;
                }

                return i > 3 && i < text.Length && text[i] == ';' ? i + 1 : 0;
            }
            else
            {
                var i = 2;
                var limit = Math.Min(text.Length, 9);
                while (i < limit && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }

                return i > 2 && i < text.Length && text[i] == ';' ? i + 1 : 0;
            }
        }

        if (!char.IsAsciiLetter(text[1]))
        {
            return 0;
        }

        var end = 2;
        var maxEnd = Math.Min(text.Length, 33);
        while (end < maxEnd && char.IsAsciiLetterOrDigit(text[end]))
        {
            end++;
        }

        return end > 2 && end < text.Length && text[end] == ';' ? end + 1 : 0;
    }

    /// <summary>Gets the text of a line without its line ending.</summary>
    public static ReadOnlySpan<char> TrimLineEnding(string text) => text.AsSpan().TrimEnd("\r\n");

    /// <summary>Gets the text of a line without its line ending.</summary>
    public static ReadOnlySpan<char> TrimLineEnding(ReadOnlySpan<char> text) => text.TrimEnd("\r\n");
}
