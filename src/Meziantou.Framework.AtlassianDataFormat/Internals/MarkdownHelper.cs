using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

internal static class MarkdownHelper
{
    // The parentheses that cmark reads nested in a link destination
    private const int MaximumLinkDestinationParentheses = 32;

    /// <summary>The characters that <see cref="Escape"/> escapes or replaces, in some contexts at least.</summary>
    private static readonly SearchValues<char> EscapedCharacters = SearchValues.Create("\\*`[]<>|&\r_~-\0");

    /// <summary>Escapes the characters that would otherwise be read as Markdown syntax.</summary>
    /// <remarks>
    /// The constructs that only start a line, such as a heading or a list item, are escaped by <see cref="EscapeLineStarts"/>
    /// on the Markdown of the whole block: the start of a text is not always the start of a line, and a line can start in
    /// the middle of a text, or in the node that follows a hard break. The line endings are written as LF, so that the lines
    /// can be prefixed and their start escaped.
    /// </remarks>
    public static string Escape(string text)
    {
        var i = text.AsSpan().IndexOfAny(EscapedCharacters);
        if (i < 0)
            return text;

        var sb = new StringBuilder(text.Length + 16);
        sb.Append(text, 0, i);
        for (; i < text.Length; i++)
        {
            // The run of characters that need no escaping is copied at once
            var next = text.AsSpan(i).IndexOfAny(EscapedCharacters);
            if (next < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            i += next;
            sb.Append(text, i - next, next);

            var c = text[i];
            switch (c)
            {
                // Always escape. GitHub Flavored Markdown reads a strikethrough between single '~' too.
                case '\\' or '*' or '`' or '[' or ']' or '<' or '>' or '|' or '~':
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

                // The parsers replace U+0000, before or after they read the emphasis: replacing it here gives the same result in all of them
                case '\0':
                    sb.Append('\uFFFD');
                    break;

                // '_' is only emphasis at a word boundary, so snake_case is left alone
                case '_':
                    if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) || (i + 1 >= text.Length || !char.IsLetterOrDigit(text[i + 1])))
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
                    Debug.Fail($"'{c}' is in {nameof(EscapedCharacters)} but is not handled");
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Escapes the constructs that would start a block at the start of the lines of a block of inline content: a heading
    /// (<c>#</c>), a list item (<c>-</c>, <c>+</c> or <c>*</c> followed by a space, <c>1.</c>, <c>2024)</c>), a thematic
    /// break (<c>---</c>), a setext heading underline (<c>===</c>), a delimiter row of a table (<c>:-</c>) and a block quote (<c>&gt;</c>). The spaces and the
    /// tabs that start a line are removed: the parser removes them from a paragraph, and four of them would start an
    /// indented code block.
    /// </summary>
    /// <remarks>
    /// It runs on the Markdown of the block once its inline nodes are joined, so that a line that starts after a hard
    /// break, or a construct split over two nodes (<c>1</c> and <c>. text</c>), is escaped too. The Markdown written for
    /// the marks and the other inline nodes (<c>**</c>, <c>[</c>, <c>`</c>, ...) does not start a block.
    /// </remarks>
    /// <param name="markdown">The Markdown of the block, whose line endings are LF.</param>
    public static string EscapeLineStarts(string markdown)
    {
        // Most blocks are a single line that starts with neither a space, a tab nor a block marker
        if (!markdown.Contains('\n', StringComparison.Ordinal) && markdown is not [' ' or '\t', ..] && GetBlockStartIndex(markdown) < 0)
            return markdown;

        var sb = new StringBuilder(markdown.Length + 8);
        var remaining = markdown.AsSpan();
        while (true)
        {
            var lineEnd = remaining.IndexOf('\n');
            var line = (lineEnd < 0 ? remaining : remaining[..lineEnd]).TrimStart(" \t");
            var index = GetBlockStartIndex(line);
            if (index < 0)
            {
                sb.Append(line);
            }
            else
            {
                sb.Append(line[..index]).Append('\\').Append(line[index..]);
            }

            if (lineEnd < 0)
                break;

            sb.Append('\n');
            remaining = remaining[(lineEnd + 1)..];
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

            // Some parsers ignore any whitespace after the underline of a setext heading, not only the spaces and the tabs
            '-' or '=' when line.TrimStart(line[0]).IsWhiteSpace() => 0,

            // The delimiter row of a table with one column: the line before it would be the header, even without a pipe
            '-' or ':' when line.Contains('-') && line.TrimStart("-:").IsWhiteSpace() => 0,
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

    /// <summary>Writes an ATX heading (<c># text</c>) from the Markdown of its inline content, which is a single line.</summary>
    public static string AtxHeading(int level, string text)
    {
        var marker = new string('#', level);
        if (text.Length == 0)
            return marker;

        // A run of '#' that ends the line, alone or after a space, is the closing sequence of the heading, which the
        // parser removes
        var line = text.AsSpan().TrimEnd(" \t");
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
        var sb = new StringBuilder(content.Length + firstPrefix.Length + 16);
        sb.Append(firstPrefix);
        var remaining = content.AsSpan();
        while (true)
        {
            var lineEnd = remaining.IndexOf('\n');
            if (lineEnd < 0)
            {
                sb.Append(remaining);
                break;
            }

            sb.Append(remaining[..lineEnd]).Append('\n');
            remaining = remaining[(lineEnd + 1)..];
            sb.Append(remaining is [] or ['\n', ..] ? emptyPrefix : otherPrefix);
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

    /// <summary>Replaces the line endings of the Markdown syntax (LF, CR and CRLF) with spaces.</summary>
    public static string ReplaceLineEndingsWithSpaces(string text)
    {
        return text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>
    /// Wraps text in a code span, using a backtick fence long enough for the content. An empty text is written as nothing:
    /// two backticks are not a code span, and they would pair with the fence of a code span that follows. In a cell of a pipe
    /// table, the pipes are escaped (see <see cref="EscapePipes"/>).
    /// </summary>
    public static string CodeSpan(string text, bool isInTableCell)
    {
        if (text.Length == 0)
            return "";

        // The parser reads a line ending of a code span as a space, and the line it would start could start a block
        text = ReplaceLineEndingsWithSpaces(text);

        var fence = CreateFence(text, '`', minimumLength: 1);

        // A backtick next to the fence would lengthen it, and the parser removes one space on each side when both sides
        // are spaces, unless the content is only spaces. A backslash before the closing fence does not escape it, but the
        // fence would end as an escaped backtick does ("\`"): a space keeps them apart, so that a backtick that follows
        // the Markdown of a text (escaped) can be told apart from the end of a code span.
        var padding = text[0] is '`' || text[^1] is '`' or '\\' || (text[0] is ' ' && text[^1] is ' ' && text.AsSpan().ContainsAnyExcept(' ')) ? " " : "";
        return fence + padding + (isInTableCell ? EscapePipes(text) : text) + padding + fence;
    }

    /// <summary>Collapses a block into a single line, for contexts that cannot hold block content.</summary>
    public static string Flatten(string content)
    {
        // Most contents are a single line, which is kept as it is when there is no whitespace to trim
        if (content.Length == 0 || (!char.IsWhiteSpace(content[0]) && !char.IsWhiteSpace(content[^1]) && !content.Contains('\n', StringComparison.Ordinal)))
            return content;

        var sb = new StringBuilder(content.Length);
        foreach (var range in content.AsSpan().Split('\n'))
        {
            var trimmed = content.AsSpan(range).Trim();
            if (trimmed.IsEmpty)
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

    /// <summary>Formats an inline link, including its optional title.</summary>
    public static string Link(string text, string url, string? title, bool isInTableCell)
    {
        var sb = new StringBuilder(text.Length + url.Length + 4);
        sb.Append('[').Append(text).Append(']');
        AppendLinkTarget(sb, url, title, isInTableCell);
        return sb.ToString();
    }

    /// <summary>Appends the destination and the optional title of an inline link, with their parentheses.</summary>
    public static void AppendLinkTarget(StringBuilder sb, string url, string? title, bool isInTableCell)
    {
        sb.Append('(');
        if (url.Length == 0 && title is { Length: > 0 })
        {
            // A title alone would be read as the destination
            sb.Append("<>");
        }
        else
        {
            AppendLinkDestination(sb, url, isInTableCell);
        }

        if (title is { Length: > 0 })
        {
            sb.Append(" \"");
            AppendLinkTitle(sb, title);
            sb.Append('"');
        }

        sb.Append(')');
    }

    /// <summary>
    /// Appends a link destination. The whitespace, the control characters, <c>&lt;</c>, <c>&gt;</c> and the backticks are
    /// percent-encoded, as a renderer encodes them in the URL it writes, and the backslashes, the character references and,
    /// in a cell of a pipe table, the pipes are escaped. The parentheses
    /// are escaped when they are unbalanced or nested more than 32 times, which ends the destination in cmark and in
    /// Meziantou.Framework.Markdown. Angle brackets around the destination would not be enough: when the link is not read,
    /// for instance because its text holds a blank line, the destination is read as text, where
    /// <c>&lt;img src=x onerror=...&gt;</c> would be raw HTML, and a backtick could start a code span that ends in the
    /// middle of another one.
    /// </summary>
    private static void AppendLinkDestination(StringBuilder sb, string url, bool isInTableCell)
    {
        var escapeParentheses = !CanKeepParentheses(url);
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < url.Length; i++)
        {
            var c = url[i];

            // The whitespace characters are not surrogates: each one is a rune
            if (c is < ' ' or '\u007F' or '<' or '>' or '`' || char.IsWhiteSpace(c))
            {
                var length = new Rune(c).EncodeToUtf8(utf8);
                foreach (var b in utf8[..length])
                {
                    sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"%{b:X2}");
                }

                continue;
            }

            if (c is '\\' || (escapeParentheses && c is '(' or ')') || (isInTableCell && c is '|') || (c is '&' && IsCharacterReferenceStart(url.AsSpan(i + 1))))
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }

        static bool CanKeepParentheses(string url)
        {
            var depth = 0;
            foreach (var c in url)
            {
                if (c is '(')
                {
                    if (++depth > MaximumLinkDestinationParentheses)
                        return false;
                }
                else if (c is ')' && --depth < 0)
                {
                    return false;
                }
            }

            return depth == 0;
        }
    }

    /// <summary>
    /// Appends a link title, written between double quotes. The quotes and the backslashes would end the title, and the line
    /// endings are written as character references: a blank line would end the paragraph, and with it the link. The
    /// characters that start raw HTML or a code span when the link is not read, and the brackets and the pipes, are
    /// escaped too.
    /// </summary>
    private static void AppendLinkTitle(StringBuilder sb, string title)
    {
        for (var i = 0; i < title.Length; i++)
        {
            var c = title[i];
            switch (c)
            {
                case '\r':
                    sb.Append("&#13;");
                    break;

                case '\n':
                    sb.Append("&#10;");
                    break;

                // A backslash escape does not keep them from starting raw HTML or a code span when the link is not read
                case '<':
                    sb.Append("&lt;");
                    break;

                case '>':
                    sb.Append("&gt;");
                    break;

                case '`':
                    sb.Append("&#96;");
                    break;

                case '\\' or '"' or '[' or ']' or '|':
                    sb.Append('\\').Append(c);
                    break;

                case '&' when IsCharacterReferenceStart(title.AsSpan(i + 1)):
                    sb.Append("&amp;");
                    break;

                default:
                    sb.Append(c);
                    break;
            }
        }
    }

    /// <summary>
    /// Returns whether <paramref name="url"/> can be written as an autolink (<c>&lt;https://example.com&gt;</c>): an absolute
    /// URI, a scheme followed by a colon, without whitespace, control characters, <c>&lt;</c> or <c>&gt;</c>. Anything else
    /// between angle brackets, such as <c>img src=x onerror=...</c>, would be read as raw HTML. The backticks are rejected
    /// as well: the autolink is not read inside a code span, and they could end one. So are the character references, which
    /// cannot be escaped in an autolink.
    /// </summary>
    public static bool IsAutolink(string url)
    {
        var colon = url.IndexOf(':', StringComparison.Ordinal);
        if (colon is < 2 or > 32 || !char.IsAsciiLetter(url[0]))
            return false;

        foreach (var c in url.AsSpan(1, colon - 1))
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '.' or '-'))
                return false;
        }

        for (var i = colon + 1; i < url.Length; i++)
        {
            var c = url[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>' or '`' || (c is '&' && IsCharacterReferenceStart(url.AsSpan(i + 1))))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Returns the info string of a fenced code block for <paramref name="language"/>, or an empty string. The value is
    /// written after the opening fence, so a line ending or a fence character would end the code block and let the rest
    /// of the value be read as Markdown or raw HTML. Letters and digits are accepted, including non-ASCII ones, and
    /// anything outside the accepted set drops the language.
    /// </summary>
    public static string InfoString(string? language)
    {
        if (language is null)
            return "";

        foreach (var c in language)
        {
            if (!char.IsLetterOrDigit(c) && c is not ('-' or '+' or '_' or '.' or '#'))
                return "";
        }

        return language;
    }

    /// <summary>
    /// Escapes a text that is written in an HTML block, where Markdown escapes do not apply. Its line endings become spaces:
    /// a blank line would end the HTML block, and the rest of the text would be read as Markdown. The characters that
    /// Markdown reads as syntax are written as character references too, which both HTML and Markdown read as text: in a
    /// pipe table cell, the block is flattened into one line of Markdown, where a backtick of the text could start a code
    /// span that ends in the middle of another one.
    /// </summary>
    public static string HtmlText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in ReplaceLineEndingsWithSpaces(text))
        {
            switch (c)
            {
                case '<':
                    sb.Append("&lt;");
                    break;

                case '>':
                    sb.Append("&gt;");
                    break;

                case '&':
                    sb.Append("&amp;");
                    break;

                case '"':
                    sb.Append("&quot;");
                    break;

                case '\\' or '`' or '*' or '_' or '[' or ']' or '|' or '~':
                    sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"&#{(int)c};");
                    break;

                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Escapes all the pipes of a text that is written in a pipe table cell where a backslash is not an escape, such as a
    /// code span: the table reads a pipe as the end of the cell, even in a code span, and the rest of the cell as another
    /// cell, where the content of the code span would be read as Markdown or raw HTML. The table removes the backslash that
    /// precedes a pipe before it reads the content of the cell, so a pipe that already follows a backslash gets one too.
    /// </summary>
    public static string EscapePipes(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    /// <summary>
    /// Escapes the pipes of the Markdown of a pipe table cell that a backslash does not already escape: the ones of a table
    /// in the cell, and of the formats of the options. The pipes of the text, the code spans and the links are already
    /// escaped.
    /// </summary>
    public static string EscapeTableCellPipes(string cell)
    {
        if (!cell.Contains('|', StringComparison.Ordinal))
            return cell;

        var sb = new StringBuilder(cell.Length + 8);
        for (var i = 0; i < cell.Length; i++)
        {
            if (cell[i] is '|' && (i == 0 || cell[i - 1] is not '\\'))
            {
                sb.Append('\\');
            }

            sb.Append(cell[i]);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Escapes the starts of the extended autolinks that GitHub Flavored Markdown and Markdig read in the text of inline
    /// Markdown: the colon of <c>http://</c>, <c>https://</c>, <c>ftp://</c>, <c>mailto:</c> and <c>tel:</c>, and the dot of
    /// <c>www.</c>. Such a link runs to the next whitespace or <c>&lt;</c>, through the backtick that opens a code span, and
    /// in cmark-gfm through the backslash of an escaped <c>&lt;</c>: the rest of the code span, or the <c>&lt;</c>, would be
    /// read as Markdown or raw HTML.
    /// </summary>
    /// <remarks>
    /// The Markdown is read as these parsers read it, for the constructs the converter writes. These links do not start in
    /// code spans, autolinks and HTML tags, link destinations and titles, and link texts, which are left as they are. The
    /// brackets and the destination of a link that is not read are text, such as a link whose text holds a blank line, or
    /// that is in the text of another link. When the Markdown is not one of these constructs, it is read as text.
    /// </remarks>
    public static string EscapeExtendedAutolinks(string markdown)
    {
        if (!markdown.Contains(':', StringComparison.Ordinal) && !markdown.Contains("www.", StringComparison.Ordinal))
            return markdown;

        StringBuilder? result = null;
        var copied = 0;

        // The brackets that are open, and how many of them can still be a link or an image: these links do not start in them
        var brackets = new List<(bool Image, bool Active)>();
        var activeBrackets = 0;
        var i = 0;
        while (i < markdown.Length)
        {
            var c = markdown[i];
            switch (c)
            {
                case '\\':
                    i += i + 1 < markdown.Length && (IsAsciiPunctuation(markdown[i + 1]) || markdown[i + 1] is '\n') ? 2 : 1;
                    break;

                case '`':
                    i = SkipCodeSpan(markdown, i);
                    break;

                case '<':
                    i += Math.Max(1, GetAutolinkOrHtmlTagLength(markdown, i));
                    break;

                case '[':
                case '!' when i + 1 < markdown.Length && markdown[i + 1] is '[':
                    brackets.Add((Image: c is '!', Active: true));
                    activeBrackets++;
                    i += c is '!' ? 2 : 1;
                    break;

                case ']':
                    i++;
                    if (brackets.Count == 0)
                        break;

                    var opener = brackets[^1];
                    brackets.RemoveAt(brackets.Count - 1);
                    if (!opener.Active)
                        break;

                    activeBrackets--;
                    var linkEnd = i < markdown.Length && markdown[i] is '(' ? GetInlineLinkEnd(markdown, i) : -1;
                    if (linkEnd < 0)
                        break;

                    // There are no links in links: the brackets around a link are text
                    if (!opener.Image)
                    {
                        for (var j = brackets.Count - 1; j >= 0 && (brackets[j].Image || brackets[j].Active); j--)
                        {
                            if (!brackets[j].Image)
                            {
                                brackets[j] = (Image: false, Active: false);
                                activeBrackets--;
                            }
                        }
                    }

                    i = linkEnd;
                    break;

                // A blank line ends the paragraph, and the brackets that are open
                case '\n':
                    i++;
                    if (IsBlankLine(markdown, i))
                    {
                        brackets.Clear();
                        activeBrackets = 0;
                    }

                    break;

                case ':' when activeBrackets == 0 && IsExtendedAutolinkColon(markdown, i):
                case '.' when activeBrackets == 0 && IsExtendedAutolinkDot(markdown, i):
                    result ??= new StringBuilder(markdown.Length + 8);
                    result.Append(markdown, copied, i - copied).Append('\\');
                    copied = i;
                    i++;
                    break;

                default:
                    i++;
                    break;
            }
        }

        if (result is null)
            return markdown;

        result.Append(markdown, copied, markdown.Length - copied);
        return result.ToString();
    }

    // The colon after http, https or ftp, whatever their case, and before //. cmark-gfm reads all the letters before the
    // colon as the scheme; the letters only need to end with it here, for the parsers that read only the last ones, such
    // as whttps://, where a w that does not start www. was read as a text of its own. Markdig also links mailto: and tel:.
    private static bool IsExtendedAutolinkColon(string markdown, int index)
    {
        var start = index;
        while (start > 0 && char.IsAsciiLetter(markdown[start - 1]))
        {
            start--;
        }

        var letters = markdown.AsSpan(start, index - start);
        if (letters is "mailto" or "tel")
            return true;

        return markdown.AsSpan(index + 1).StartsWith("//", StringComparison.Ordinal)
            && (letters.EndsWith("http", StringComparison.OrdinalIgnoreCase) || letters.EndsWith("https", StringComparison.OrdinalIgnoreCase) || letters.EndsWith("ftp", StringComparison.OrdinalIgnoreCase));
    }

    // The dot of www., at the start or after a character that is not a letter or a digit: the parsers link it after
    // whitespace or one of *, _, ~ and (
    private static bool IsExtendedAutolinkDot(string markdown, int index)
        => index >= 3 && markdown.AsSpan(index - 3, 3) is "www" && (index == 3 || !char.IsAsciiLetterOrDigit(markdown[index - 4]));

    private static bool IsAsciiPunctuation(char c) => c is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');

    // Whether the line that starts at index is blank, which ends the paragraph
    private static bool IsBlankLine(string markdown, int index)
    {
        while (index < markdown.Length && markdown[index] is ' ' or '\t')
        {
            index++;
        }

        return index < markdown.Length && markdown[index] is '\n';
    }

    // The index after the code span that starts at index, or after its backticks when they open none: the closing backticks
    // are a run of as many backticks, in the same paragraph
    public static int SkipCodeSpan(string markdown, int index)
    {
        var length = CountBackticks(markdown, index);
        var i = index + length;
        while (i < markdown.Length)
        {
            if (markdown[i] is '`')
            {
                var run = CountBackticks(markdown, i);
                if (run == length)
                    return i + run;

                i += run;
            }
            else if (markdown[i] is '\n' && IsBlankLine(markdown, i + 1))
            {
                break;
            }
            else
            {
                i++;
            }
        }

        return index + length;

        static int CountBackticks(string markdown, int index)
        {
            var end = index;
            while (end < markdown.Length && markdown[end] is '`')
            {
                end++;
            }

            return end - index;
        }
    }

    // The length of the autolink or the HTML open or closing tag that starts at index, or 0
    public static int GetAutolinkOrHtmlTagLength(string markdown, int index)
    {
        // A scheme of 2 to 32 characters, a colon, and no space, ASCII control character, < or >
        var i = index + 1;
        while (i < markdown.Length && (char.IsAsciiLetterOrDigit(markdown[i]) || markdown[i] is '+' or '.' or '-'))
        {
            i++;
        }

        if (i - index - 1 is >= 2 and <= 32 && char.IsAsciiLetter(markdown[index + 1]) && i < markdown.Length && markdown[i] is ':')
        {
            for (i++; i < markdown.Length && markdown[i] is > ' ' and not ('<' or '>' or '\x7F'); i++)
            {
            }

            if (i < markdown.Length && markdown[i] is '>')
                return i + 1 - index;
        }

        return GetHtmlTagLength(markdown, index);
    }

    // The length of the HTML open or closing tag that starts at index, or 0. Its whitespace can hold a line ending, not a
    // blank line.
    private static int GetHtmlTagLength(string markdown, int index)
    {
        var i = index + 1;
        var closing = i < markdown.Length && markdown[i] is '/';
        if (closing)
        {
            i++;
        }

        if (i >= markdown.Length || !char.IsAsciiLetter(markdown[i]))
            return 0;

        while (i < markdown.Length && (char.IsAsciiLetterOrDigit(markdown[i]) || markdown[i] is '-'))
        {
            i++;
        }

        if (closing)
        {
            SkipWhitespace(markdown, ref i);
            return i < markdown.Length && markdown[i] is '>' ? i + 1 - index : 0;
        }

        while (true)
        {
            var hasWhitespace = SkipWhitespace(markdown, ref i);
            if (i >= markdown.Length)
                return 0;

            if (markdown[i] is '>')
                return i + 1 - index;

            if (markdown[i] is '/')
                return i + 1 < markdown.Length && markdown[i + 1] is '>' ? i + 2 - index : 0;

            // An attribute, after whitespace: a name, and an optional value
            if (!hasWhitespace || !(char.IsAsciiLetter(markdown[i]) || markdown[i] is '_' or ':'))
                return 0;

            while (i < markdown.Length && (char.IsAsciiLetterOrDigit(markdown[i]) || markdown[i] is '_' or '.' or ':' or '-'))
            {
                i++;
            }

            var afterName = i;
            SkipWhitespace(markdown, ref i);
            if (i >= markdown.Length || markdown[i] is not '=')
            {
                i = afterName;
                continue;
            }

            i++;
            SkipWhitespace(markdown, ref i);
            if (i >= markdown.Length)
                return 0;

            if (markdown[i] is '"' or '\'')
            {
                var length = markdown.AsSpan(i + 1).IndexOf(markdown[i]);
                if (length < 0 || ContainsBlankLine(markdown, i + 1, i + 1 + length))
                    return 0;

                i += length + 2;
            }
            else
            {
                var start = i;
                while (i < markdown.Length && markdown[i] is not (' ' or '\t' or '\n' or '"' or '\'' or '=' or '<' or '>' or '`'))
                {
                    i++;
                }

                if (i == start)
                    return 0;
            }
        }

        static bool SkipWhitespace(string markdown, ref int i)
        {
            var start = i;
            var lineEndings = 0;
            while (i < markdown.Length && markdown[i] is ' ' or '\t' or '\n' && (markdown[i] is not '\n' || lineEndings++ == 0))
            {
                i++;
            }

            return i > start;
        }

        static bool ContainsBlankLine(string markdown, int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                if (markdown[i] is '\n' && IsBlankLine(markdown, i + 1))
                    return true;
            }

            return false;
        }
    }

    // The index after the destination and the title of an inline link, from the parenthesis that opens them, or -1 when
    // they are not a destination and a title. Only the forms the converter writes are read: the others are text.
    public static int GetInlineLinkEnd(string markdown, int index)
    {
        var i = index + 1;
        if (i < markdown.Length && markdown[i] is '<')
        {
            for (i++; i < markdown.Length && markdown[i] is not '>'; i++)
            {
                if (markdown[i] is '<' or '\n')
                    return -1;

                if (markdown[i] is '\\' && i + 1 < markdown.Length && IsAsciiPunctuation(markdown[i + 1]))
                {
                    i++;
                }
            }

            if (i >= markdown.Length)
                return -1;

            i++;
        }
        else
        {
            // The parentheses are balanced, and nested 32 times at most, as in cmark
            var depth = 0;
            for (; i < markdown.Length; i++)
            {
                var c = markdown[i];
                if (c is '\\' && i + 1 < markdown.Length && IsAsciiPunctuation(markdown[i + 1]))
                {
                    i++;
                }
                else if (c is '(')
                {
                    depth++;
                    if (depth > MaximumLinkDestinationParentheses)
                        return -1;
                }
                else if (c is ')')
                {
                    if (depth == 0)
                        break;

                    depth--;
                }
                else if (c is <= ' ' or '\x7F')
                {
                    break;
                }
            }

            if (depth != 0)
                return -1;
        }

        // A title between double quotes, on one line
        if (i < markdown.Length && markdown[i] is ' ')
        {
            while (i < markdown.Length && markdown[i] is ' ')
            {
                i++;
            }

            if (i < markdown.Length && markdown[i] is '"')
            {
                for (i++; i < markdown.Length && markdown[i] is not '"'; i++)
                {
                    if (markdown[i] is '\n')
                        return -1;

                    if (markdown[i] is '\\' && i + 1 < markdown.Length && IsAsciiPunctuation(markdown[i + 1]))
                    {
                        i++;
                    }
                }

                if (i >= markdown.Length)
                    return -1;

                i++;
                while (i < markdown.Length && markdown[i] is ' ')
                {
                    i++;
                }
            }
        }

        return i < markdown.Length && markdown[i] is ')' ? i + 1 : -1;
    }
}
