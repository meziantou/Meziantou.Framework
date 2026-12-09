using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

internal static class MarkdownHelper
{
    /// <summary>Escapes the characters that would otherwise be read as Markdown syntax.</summary>
    /// <remarks>
    /// The constructs that only start a line, such as a heading or a list item, are escaped by <see cref="EscapeLineStarts"/>
    /// on the Markdown of the whole block: the start of a text is not always the start of a line, and a line can start in
    /// the middle of a text, or in the node that follows a hard break. The line endings are written as LF, so that the lines
    /// can be prefixed and their start escaped.
    /// </remarks>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                // Always escape
                case '\\' or '*' or '`' or '[' or ']' or '<' or '>' or '|':
                    sb.Append('\\');
                    sb.Append(c);
                    break;

                // '&' is decoded when it starts an entity or a numeric character reference: '&amp;', '&#169;'
                case '&':
                    if (IsCharacterReferenceStart(text.AsSpan(i + 1)))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                // Markdown reads a CR as a line ending
                case '\r':
                    if (i + 1 >= text.Length || text[i + 1] is not '\n')
                        sb.Append('\n');
                    break;

                // '_' is only emphasis at a word boundary, so snake_case is left alone
                case '_':
                    if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) || (i + 1 >= text.Length || !char.IsLetterOrDigit(text[i + 1])))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                // '~' is only strikethrough in '~~' sequences
                case '~':
                    if ((i + 1 < text.Length && text[i + 1] == '~') || (i > 0 && text[i - 1] == '~'))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                // A run of '-' is a thematic break or a setext heading underline when it fills a line
                case '-':
                    if ((i + 1 < text.Length && text[i + 1] == '-') || (i > 0 && text[i - 1] == '-'))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Escapes the constructs that would start a block at the start of the lines of a block of inline content: a heading
    /// (<c>#</c>), a list item (<c>-</c>, <c>+</c> or <c>*</c> followed by a space, <c>1.</c>, <c>2024)</c>), a thematic
    /// break (<c>---</c>), a setext heading underline (<c>===</c>) and a block quote (<c>&gt;</c>). The spaces and the
    /// tabs that start a line are removed: the parser removes them from a paragraph, and four of them would start an
    /// indented code block.
    /// </summary>
    /// <remarks>
    /// It runs on the Markdown of the block once its inline nodes are joined, so that a line that starts after a hard
    /// break, or a construct split over two nodes (<c>1</c> and <c>. text</c>), is escaped too. The Markdown written for
    /// the marks and the other inline nodes (<c>**</c>, <c>[</c>, <c>`</c>, ...) does not start a block.
    /// </remarks>
    /// <param name="markdown">The Markdown of the block, whose line endings are LF.</param>
    /// <param name="startsLine">
    /// <see langword="false"/> when the first line follows a marker, as the text of an ATX heading does: only the
    /// next lines are escaped.
    /// </param>
    public static string EscapeLineStarts(string markdown, bool startsLine = true)
    {
        var sb = new StringBuilder(markdown.Length);
        var lines = markdown.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            if (i == 0 && !startsLine)
            {
                sb.Append(lines[i]);
                continue;
            }

            var line = lines[i].AsSpan().TrimStart(" \t");
            var index = GetBlockStartIndex(line);
            if (index < 0)
            {
                sb.Append(line);
            }
            else
            {
                sb.Append(line[..index]).Append('\\').Append(line[index..]);
            }
        }

        return sb.ToString();
    }

    /// <summary>Returns the index of the character to escape so that the line does not start a block, or -1.</summary>
    private static int GetBlockStartIndex(ReadOnlySpan<char> line)
    {
        if (line.IsEmpty)
            return -1;

        return line[0] switch
        {
            '#' or '>' => 0,
            '-' or '+' or '*' when line.Length == 1 || line[1] is ' ' or '\t' => 0,
            '-' when !line.ContainsAnyExcept('-', ' ', '\t') => 0,
            '=' when line.TrimStart('=').TrimEnd(" \t").IsEmpty => 0,
            _ => GetOrderedListDelimiterIndex(line),
        };

        // An ordered list marker is 1 to 9 digits followed by '.' or ')', then a space, a tab or the end of the line
        static int GetOrderedListDelimiterIndex(ReadOnlySpan<char> line)
        {
            var digits = line.IndexOfAnyExceptInRange('0', '9');
            if (digits is > 0 and <= 9 && line[digits] is '.' or ')' && (digits + 1 == line.Length || line[digits + 1] is ' ' or '\t'))
                return digits;

            return -1;
        }
    }

    /// <summary>Returns whether the text that follows a <c>&amp;</c> could make it a character reference.</summary>
    private static bool IsCharacterReferenceStart(ReadOnlySpan<char> text)
    {
        var length = text.Length > 0 && text[0] is '#' ? 1 : 0;
        while (length < text.Length && char.IsAsciiLetterOrDigit(text[length]))
        {
            length++;
        }

        return length > 0 && length < text.Length && text[length] is ';';
    }

    /// <summary>Writes an ATX heading (<c># text</c>) from the Markdown of its inline content.</summary>
    public static string AtxHeading(int level, string text)
    {
        var marker = new string('#', level);
        if (text.Length == 0)
            return marker;

        text = EscapeLineStarts(text, startsLine: false);

        // A run of '#' that ends the line, alone or after a space, is the closing sequence of the heading, which the
        // parser removes
        var lineEnd = text.IndexOf('\n', StringComparison.Ordinal);
        var line = text.AsSpan(0, lineEnd < 0 ? text.Length : lineEnd).TrimEnd(" \t");
        var hashes = line.Length - line.TrimEnd('#').Length;
        if (hashes > 0 && (hashes == line.Length || line[^(hashes + 1)] is ' ' or '\t'))
        {
            text = text.Insert(line.Length - hashes, "\\");
        }

        return marker + " " + text;
    }

    /// <summary>Prefixes every line of <paramref name="content"/>, used for block quotes and list items.</summary>
    public static string PrefixLines(string content, string firstPrefix, string otherPrefix, string emptyPrefix)
    {
        var sb = new StringBuilder();
        var isFirst = true;
        foreach (var line in content.Split('\n'))
        {
            if (!isFirst)
            {
                sb.Append('\n');
            }

            if (isFirst)
            {
                sb.Append(firstPrefix);
                isFirst = false;
            }
            else if (line.Length == 0)
            {
                sb.Append(emptyPrefix);
            }
            else
            {
                sb.Append(otherPrefix);
            }

            sb.Append(line);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Returns a fence long enough to wrap <paramref name="content"/>: it must be longer than the
    /// longest run of the fence character inside the content.
    /// </summary>
    public static string CreateFence(string content, char fenceCharacter, int minimumLength)
    {
        var longest = 0;
        var current = 0;
        foreach (var c in content)
        {
            if (c == fenceCharacter)
            {
                current++;
                if (current > longest)
                {
                    longest = current;
                }
            }
            else
            {
                current = 0;
            }
        }

        return new string(fenceCharacter, Math.Max(minimumLength, longest + 1));
    }

    /// <summary>
    /// Wraps <paramref name="text"/> between two delimiters, keeping the leading and trailing
    /// whitespace outside: <c>** bold **</c> is not emphasis, <c> **bold** </c> is.
    /// </summary>
    public static string Delimit(string text, string delimiter) => Delimit(text, delimiter, delimiter);

    public static string Delimit(string text, string opening, string closing)
    {
        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        var end = text.Length;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        if (start == end)
            return text;

        return string.Concat(text[..start], opening, text[start..end], closing, text[end..]);
    }

    /// <summary>Replaces the line endings of the Markdown syntax (LF, CR and CRLF) with spaces.</summary>
    public static string ReplaceLineEndingsWithSpaces(string text)
    {
        return text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>Wraps text in a code span, using a backtick fence long enough for the content.</summary>
    public static string CodeSpan(string text)
    {
        if (text.Length == 0)
            return "``";

        // The parser reads a line ending of a code span as a space, and the line it would start could start a block
        text = ReplaceLineEndingsWithSpaces(text);

        var fence = CreateFence(text, '`', minimumLength: 1);

        // A backtick next to the fence would lengthen it, and the parser removes one space on each side when both sides
        // are spaces, unless the content is only spaces
        var padding = text[0] is '`' || text[^1] is '`' || (text[0] is ' ' && text[^1] is ' ' && text.AsSpan().ContainsAnyExcept(' ')) ? " " : "";
        return fence + padding + text + padding + fence;
    }

    /// <summary>Collapses a block into a single line, for contexts that cannot hold block content.</summary>
    public static string Flatten(string content)
    {
        var lines = content.Split('\n');
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            if (sb.Length > 0)
            {
                sb.Append("<br>");
            }

            sb.Append(trimmed);
        }

        return sb.ToString();
    }

    /// <summary>Joins blocks with a blank line, dropping the empty ones.</summary>
    public static string JoinBlocks(IEnumerable<string> blocks)
    {
        var sb = new StringBuilder();
        foreach (var block in blocks)
        {
            if (string.IsNullOrEmpty(block))
                continue;

            if (sb.Length > 0)
            {
                sb.Append("\n\n");
            }

            sb.Append(block);
        }

        return sb.ToString();
    }

    /// <summary>Formats a link destination, wrapping it in angle brackets when it needs them.</summary>
    public static string LinkDestination(string url)
    {
        foreach (var c in url)
        {
            if (char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>')
                return "<" + url.Replace("<", "%3C", StringComparison.Ordinal).Replace(">", "%3E", StringComparison.Ordinal) + ">";
        }

        return url;
    }

    /// <summary>Formats an inline link, including its optional title.</summary>
    public static string Link(string text, string url, string? title)
    {
        var destination = LinkDestination(url);
        if (title is not { Length: > 0 })
            return $"[{text}]({destination})";

        var escapedTitle = title
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"[{text}]({destination} \"{escapedTitle}\")";
    }
}
