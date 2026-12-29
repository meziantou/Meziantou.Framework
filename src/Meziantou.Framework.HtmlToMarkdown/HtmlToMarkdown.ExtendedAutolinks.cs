using System.Runtime.InteropServices;

namespace Meziantou.Framework;

public static partial class HtmlToMarkdown
{
    /// <summary>
    /// Escapes the starts of the extended autolinks that GitHub Flavored Markdown and Markdig read in the text of the inline
    /// content of a block: the colon of <c>http://</c>, <c>https://</c>, <c>ftp://</c>, <c>mailto:</c> and <c>tel:</c>, and
    /// the dot of <c>www.</c>. Such a link runs to the next whitespace or <c>&lt;</c>, through the backtick that opens a code
    /// span: the rest of the code span would be read as Markdown or raw HTML. The Markdown is read as a whole, because a URL
    /// can be split over several elements, such as <c>ht&lt;b&gt;&lt;/b&gt;tps://</c>. For the same reason, the dollars of the text
    /// that can start a formula of the mathematics extensions are escaped (see <see cref="FormulaScanner"/>): a formula runs to the
    /// next dollar that can close it, through the backtick that opens a code span.
    /// </summary>
    /// <param name="escapeUrls">Whether to escape the starts of the extended autolinks.</param>
    /// <param name="escapeFormulas">Whether to escape the dollars.</param>
    /// <remarks>
    /// The Markdown is read as these parsers read it, for the constructs the converter writes. These links do not start in
    /// code spans, autolinks and HTML tags, link destinations and titles, and link texts, which are left as they are. The
    /// brackets and the destination of a link that is not read are text, such as a link whose text holds a blank line, or
    /// that is in the text of another link. When the Markdown is not one of these constructs, it is read as text. An escape
    /// before a colon, a dot or a dollar renders the same character in text, in a link text, and in a link destination or title.
    /// </remarks>
    private static string EscapeAutolinksAndFormulas(string markdown, bool escapeUrls = true, bool escapeFormulas = true)
    {
        escapeUrls = escapeUrls && (markdown.Contains(':', StringComparison.Ordinal) || markdown.Contains("www.", StringComparison.Ordinal));
        escapeFormulas = escapeFormulas && markdown.Contains('$', StringComparison.Ordinal);
        if (!escapeUrls && !escapeFormulas)
            return markdown;

        var formulas = new FormulaScanner(markdown);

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

                case ':' when escapeUrls && activeBrackets == 0 && IsExtendedAutolinkColon(markdown, i):
                case '.' when escapeUrls && activeBrackets == 0 && IsExtendedAutolinkDot(markdown, i):
                    result ??= new StringBuilder(markdown.Length + 8);
                    result.Append(markdown, copied, i - copied).Append('\\');
                    copied = i;
                    i++;
                    break;

                case '$' when escapeFormulas:
                    var dollarsEnd = i + 1;
                    while (dollarsEnd < markdown.Length && markdown[dollarsEnd] is '$')
                        dollarsEnd++;

                    if (!formulas.CanStartFormula(i, dollarsEnd))
                    {
                        i = dollarsEnd;
                        break;
                    }

                    result ??= new StringBuilder(markdown.Length + 8);
                    for (; i < dollarsEnd; i++)
                    {
                        result.Append(markdown, copied, i - copied).Append('\\');
                        copied = i;
                    }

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

    /// <summary>
    /// Finds the dollars that can start a formula. The rules are the ones of Markdig, which Meziantou.Framework.Markdown follows, and
    /// the ones of Pandoc, which are close to the ones of GitHub: a formula ends in the same paragraph, at a dollar that is not
    /// after whitespace and not before a digit; in Markdig, it also ends at a dollar after whitespace when it starts before
    /// whitespace. So the prices stay as they are: <c>$5 and $10</c>, <c>$5-$10</c>, <c>5$ and 10$</c>. Two dollars or more are
    /// always escaped: alone on a line, they start a block that has no end, and <c>$$$$</c> is a formula.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private struct FormulaScanner(string markdown)
    {
        // The last dollars that can end a formula in the paragraph that ends at _paragraphEnd, or -1
        private int _paragraphEnd = -1;
        private int _lastEnd;
        private int _lastEndAfterWhitespace;

        /// <param name="start">The index of the first dollar of the run.</param>
        /// <param name="end">The index after its last dollar.</param>
        public bool CanStartFormula(int start, int end)
        {
            if (end - start > 1)
                return true;

            if (start >= _paragraphEnd)
                ReadParagraph(start);

            var (isBeforeWhitespace, isBeforeText) = GetKind(end);
            return (isBeforeText && _lastEnd > start) || (isBeforeWhitespace && _lastEndAfterWhitespace > start);
        }

        // The dollars in the code, in the URLs... are read too: they can end a formula that starts in the text
        private void ReadParagraph(int start)
        {
            _lastEnd = -1;
            _lastEndAfterWhitespace = -1;
            var i = start;
            for (; i < markdown.Length; i++)
            {
                if (markdown[i] is '\n' && IsBlankLine(markdown, i + 1))
                    break;

                if (markdown[i] is not '$')
                    continue;

                var end = i + 1;
                while (end < markdown.Length && markdown[end] is '$')
                    end++;

                var (isAfterWhitespace, isAfterText) = GetKind(i - 1);
                if (isAfterText && (end == markdown.Length || !char.IsAsciiDigit(markdown[end])))
                    _lastEnd = i;

                if (isAfterWhitespace && (end == markdown.Length || !char.IsAsciiLetterOrDigit(markdown[end])))
                    _lastEndAfterWhitespace = i;

                i = end - 1;
            }

            _paragraphEnd = i;
        }

        // The parsers do not agree on the whitespace that is not ASCII
        private readonly (bool IsWhitespace, bool IsText) GetKind(int index)
        {
            if (index < 0 || index >= markdown.Length)
                return (true, false);

            var c = markdown[index];
            return char.IsWhiteSpace(c) ? (true, !char.IsAscii(c)) : (false, true);
        }
    }

    // The colon after http, https or ftp, whatever their case, and before //, as cmark-gfm reads the letters before the colon
    // as the scheme. The parser of Meziantou.Framework.Markdown reads a w where a www. link can start as a text of its own,
    // and the scheme only from the text after it: whttps:// is a link there. Markdig also links mailto: and tel:.
    private static bool IsExtendedAutolinkColon(string markdown, int index)
    {
        var start = index;
        while (start > 0 && char.IsAsciiLetter(markdown[start - 1]))
        {
            start--;
        }

        var scheme = markdown.AsSpan(start, index - start);
        if (scheme is "mailto" or "tel")
            return true;

        scheme = scheme.TrimStart('w');
        return markdown.AsSpan(index + 1).StartsWith("//", StringComparison.Ordinal)
            && (scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || scheme.Equals("ftp", StringComparison.OrdinalIgnoreCase));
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
    private static int SkipCodeSpan(string markdown, int index)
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
    private static int GetAutolinkOrHtmlTagLength(string markdown, int index)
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
    private static int GetInlineLinkEnd(string markdown, int index)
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
                    if (depth > 32)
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
