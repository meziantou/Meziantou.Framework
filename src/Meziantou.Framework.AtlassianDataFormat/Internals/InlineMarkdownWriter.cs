using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>
/// Writes the inline nodes of a block. The nodes are collected first, because the Markdown of a mark depends on what is
/// around it: the marks that consecutive nodes share are written once around all of them, the whitespace at the edges of
/// emphasis is moved out of it, and the delimiters that a parser would not read are replaced (see <see cref="Write"/>).
/// </summary>
/// <param name="useUnderscore">Whether emphasis is written with <c>_</c> instead of <c>*</c>, where it can be.</param>
/// <param name="isOneLine">Whether the line endings of the result are replaced with <c>&lt;br&gt;</c> (see <see cref="MarkdownHelper.Flatten"/>).</param>
/// <param name="isInTableCell">Whether the result is in a cell of a pipe table.</param>
internal sealed class InlineMarkdownWriter(bool useUnderscore, bool isOneLine, bool isInTableCell)
{
    private const string HtmlLineBreak = "<br>";
    private const InlineMarks HtmlMarks = InlineMarks.Subscript | InlineMarks.Superscript;
    private const int MarkCount = 6;

    // The number of times the delimiters are checked before all of them are replaced with HTML elements. A document needs
    // one or two: the limit bounds the time of a document written to need more.
    private const int MaximumDelimiterChecks = 8;

    private readonly List<Token> _tokens = [];

    // The text of consecutive text nodes is escaped at once: a construct can be split over two nodes, such as an entity
    // reference ("&amp" and ";") or a run of dashes ("-" and "-")
    private StringAccumulator _text;
    private InlineStyle _textStyle;

    /// <summary>Appends the text of a node, which is escaped, or written in a code span when the style has a code mark.</summary>
    public void AppendText(string text, InlineStyle style)
    {
        if (text.Length == 0)
            return;

        if (!_text.IsEmpty && _textStyle != style)
        {
            FlushText();
        }

        _textStyle = style;
        _text.Append(text);
    }

    /// <summary>Appends the Markdown of a node that is not a text.</summary>
    public void AppendMarkdown(string markdown, InlineStyle style)
    {
        if (markdown.Length == 0)
            return;

        // A code span holds no other Markdown: the content is a part of its text
        if (style.Has(InlineMarks.Code))
        {
            AppendText(markdown, style);
            return;
        }

        FlushText();
        AppendContent(markdown.AsMemory(), style, isMarkdown: true);
    }

    /// <summary>Appends a hard break, written as <paramref name="markdown"/>.</summary>
    public void AppendLineBreak(string markdown, InlineStyle style)
    {
        FlushText();
        AppendWhitespace(new Token { Content = markdown.AsMemory(), Style = style.WithoutCode(), IsWhitespace = true, IsLineBreak = true, IsHardBreak = true });
    }

    private void FlushText()
    {
        if (_text.IsEmpty)
            return;

        var text = _text.ToStringAndClear();
        if (_textStyle.Has(InlineMarks.Code))
        {
            _tokens.Add(new Token { Content = MarkdownHelper.CodeSpan(text, isInTableCell).AsMemory(), Style = _textStyle.WithoutCode() });
        }
        else
        {
            AppendContent(MarkdownHelper.Escape(text).AsMemory(), _textStyle, isMarkdown: false);
        }
    }

    // Splits the whitespace that emphasis cannot hold from the content: at its start, at its end, and the blank lines, which
    // end the paragraph
    private void AppendContent(ReadOnlyMemory<char> content, InlineStyle style, bool isMarkdown)
    {
        var span = content.Span;
        var start = CountLeadingWhitespace(span);
        if (start > 0)
        {
            AppendWhitespace(content[..start], style);
        }

        var end = start + span[start..].TrimEnd().Length;
        if (style.Marks != InlineMarks.None)
        {
            for (var i = start; i < end; i++)
            {
                if (span[i] is not '\n')
                    continue;

                var whitespaceStart = span[..i].TrimEnd().Length;
                var whitespaceEnd = i + CountLeadingWhitespace(span[i..]);
                if (ContainsBlankLine(span[whitespaceStart..whitespaceEnd]))
                {
                    _tokens.Add(new Token { Content = content[start..whitespaceStart], Style = style, IsMarkdown = isMarkdown });
                    AppendWhitespace(content[whitespaceStart..whitespaceEnd], style);
                    start = whitespaceEnd;
                }

                i = whitespaceEnd - 1;
            }
        }

        if (end > start)
        {
            _tokens.Add(new Token { Content = content[start..end], Style = style, IsMarkdown = isMarkdown });
        }

        if (end >= start && end < span.Length)
        {
            AppendWhitespace(content[end..], style);
        }

        static int CountLeadingWhitespace(ReadOnlySpan<char> span) => span.Length - span.TrimStart().Length;
    }

    private void AppendWhitespace(ReadOnlyMemory<char> content, InlineStyle style)
        => AppendWhitespace(new Token { Content = content, Style = style, IsWhitespace = true, IsLineBreak = content.Span.Contains('\n') });

    // The consecutive whitespace is one token, so that the blank lines that it makes are found
    private void AppendWhitespace(Token token)
    {
        if (_tokens.Count == 0 || !_tokens[^1].IsWhitespace)
        {
            _tokens.Add(token);
            return;
        }

        var previous = _tokens[^1];
        var isHtml = IsHtmlLineBreak(previous) || IsHtmlLineBreak(token);
        var content = isHtml && !token.IsLineBreak ? previous.Content
            : isHtml && !previous.IsLineBreak ? token.Content
            : string.Concat(previous.Content.Span, token.Content.Span).AsMemory();
        _tokens[^1] = new Token
        {
            Content = content,
            Style = previous.Style.Intersect(token.Style),
            IsWhitespace = true,
            IsLineBreak = previous.IsLineBreak || token.IsLineBreak,
            IsHardBreak = previous.IsHardBreak || token.IsHardBreak,
        };

        static bool IsHtmlLineBreak(Token token) => token.Content.Span.StartsWith(HtmlLineBreak, StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns the Markdown of the nodes. The delimiters of the emphasis are read as CommonMark and GitHub Flavored
    /// Markdown read them. When they do not give back the marks of the nodes, for instance because the characters around
    /// them do not let them open or close emphasis, they are replaced: <c>_</c> with <c>*</c>, which emphasizes a part of a
    /// word, and the others with HTML elements, which do not depend on what is around them.
    /// </summary>
    public string Write()
    {
        FlushText();
        TrimTokens();
        if (_tokens.Count == 0)
            return "";

        var hasMarks = false;
        var length = 0;
        foreach (var token in _tokens)
        {
            hasMarks |= token.Style.Marks != InlineMarks.None;
            length += token.Content.Length;
        }

        if (!hasMarks)
        {
            if (_tokens.Count == 1)
                return _tokens[0].Content.ToString();

            var sb = new StringBuilder(length + 8);
            foreach (var token in _tokens)
            {
                AppendToken(sb, token);
            }

            return sb.ToString();
        }

        RemoveMarksOfWhitespace();
        var spans = new List<MarkSpan>();
        var pieces = CreatePieces(spans);
        var result = new StringBuilder(length + 16);
        var reader = new EmphasisReader(isOneLine);
        for (var i = 0; ; i++)
        {
            result.Clear();
            reader.Clear();
            WritePieces(result, pieces, spans, reader);
            var markdown = result.ToString();
            if (!reader.HasDelimiters || !ReplaceUnreadDelimiters(reader.Read(markdown, spans.Count), spans, replaceAll: i == MaximumDelimiterChecks))
                return markdown;
        }
    }

    // A line break at the start or at the end of a block has nothing to break: in a list item, the text after it would not be
    // in the item. The whitespace at the end is meaningless too, and two spaces would be read as a hard break.
    private void TrimTokens()
    {
        if (_tokens is [.., { IsWhitespace: true } last] && (last.IsLineBreak || !last.Style.Has(InlineMarks.Link)))
        {
            _tokens.RemoveAt(_tokens.Count - 1);
        }

        if (_tokens is [{ IsWhitespace: true, IsLineBreak: true }, ..])
        {
            _tokens.RemoveAt(0);
        }

        for (var i = 0; i < _tokens.Count; i++)
        {
            if (_tokens[i].IsHardBreak && _tokens[i].Content.Span.Contains('\\') && ContainsBlankLine(_tokens[i].Content.Span))
            {
                _tokens[i] = _tokens[i] with { Content = RemoveBackslashesBeforeBlankLines(_tokens[i].Content.Span).AsMemory() };
            }
        }
    }

    // A backslash is only a hard break when a line of the paragraph follows it: before a blank line, it would be read as text
    private static string RemoveBackslashesBeforeBlankLines(ReadOnlySpan<char> whitespace)
    {
        var lines = whitespace.ToString().Split('\n');
        for (var i = lines.Length - 2; i >= 0; i--)
        {
            // The last line is the start of the line of the next token
            if (lines[i] is [.., '\\'] && i + 1 < lines.Length - 1 && lines[i + 1].AsSpan().Trim(" \t").IsEmpty)
            {
                lines[i] = lines[i][..^1];
            }
        }

        return string.Join('\n', lines);
    }

    // Emphasis does not start or end with whitespace, and neither it nor a link holds a blank line: whitespace only has the emphasis of the
    // text on both sides
    private void RemoveMarksOfWhitespace()
    {
        for (var i = 0; i < _tokens.Count; i++)
        {
            var token = _tokens[i];
            if (!token.IsWhitespace || token.Style.Marks == InlineMarks.None)
                continue;

            var marks = i > 0 && i < _tokens.Count - 1 ? token.Style.Marks & _tokens[i - 1].Style.Marks & _tokens[i + 1].Style.Marks : InlineMarks.None;
            var hasLink = token.Style.Has(InlineMarks.Link);
            if (ContainsBlankLine(token.Content.Span))
            {
                marks = InlineMarks.None;
                hasLink = false;
            }

            marks = hasLink ? marks | InlineMarks.Link : marks & ~InlineMarks.Link;
            _tokens[i] = token with { Style = token.Style with { Marks = marks } };
        }
    }

    // Opens and closes the marks around the tokens. The marks that the next token has too stay open, and among the marks that
    // open at the same place, the one that ends last is the outermost, so that it does not have to be closed before its end.
    private List<Piece> CreatePieces(List<MarkSpan> spans)
    {
        // The index of the last consecutive token that has the mark, for each token and each mark
        var ends = new int[_tokens.Count * MarkCount];
        for (var i = _tokens.Count - 1; i >= 0; i--)
        {
            for (var mark = 0; mark < MarkCount; mark++)
            {
                ends[(i * MarkCount) + mark] = i + 1 < _tokens.Count && _tokens[i].Style.Shares((InlineMarks)(1 << mark), _tokens[i + 1].Style) ? ends[((i + 1) * MarkCount) + mark] : i;
            }
        }

        var pieces = new List<Piece>(_tokens.Count + 8);
        var openSpans = new List<int>(MarkCount);
        Span<int> newMarks = stackalloc int[MarkCount];
        for (var i = 0; i < _tokens.Count; i++)
        {
            var style = _tokens[i].Style;
            var kept = 0;
            while (kept < openSpans.Count && style.Shares(spans[openSpans[kept]].Mark, spans[openSpans[kept]].Style))
            {
                kept++;
            }

            CloseSpans(kept);

            var openMarks = InlineMarks.None;
            foreach (var index in openSpans)
            {
                openMarks |= spans[index].Mark;
            }

            var newMarkCount = 0;
            for (var mark = 0; mark < MarkCount; mark++)
            {
                if (!style.Has((InlineMarks)(1 << mark)) || (openMarks & (InlineMarks)(1 << mark)) != InlineMarks.None)
                    continue;

                // The marks that end at the same place keep their order
                var position = newMarkCount++;
                while (position > 0 && ends[(i * MarkCount) + newMarks[position - 1]] < ends[(i * MarkCount) + mark])
                {
                    newMarks[position] = newMarks[position - 1];
                    position--;
                }

                newMarks[position] = mark;
            }

            foreach (var mark in newMarks[..newMarkCount])
            {
                openSpans.Add(spans.Count);
                pieces.Add(new Piece(PieceKind.Open, spans.Count));
                spans.Add(new MarkSpan((InlineMarks)(1 << mark), style, GetInitialSyntax((InlineMarks)(1 << mark))));
            }

            pieces.Add(new Piece(PieceKind.Token, i));
        }

        CloseSpans(0);
        return pieces;

        void CloseSpans(int count)
        {
            for (var i = openSpans.Count - 1; i >= count; i--)
            {
                pieces.Add(new Piece(PieceKind.Close, openSpans[i]));
                openSpans.RemoveAt(i);
            }
        }
    }

    private MarkSyntax GetInitialSyntax(InlineMarks mark) => mark switch
    {
        InlineMarks.Link => MarkSyntax.Link,
        InlineMarks.Emphasis or InlineMarks.Strong when useUnderscore => MarkSyntax.Underscore,
        _ when (mark & HtmlMarks) != InlineMarks.None => MarkSyntax.Html,
        _ => MarkSyntax.Delimiter,
    };

    private void WritePieces(StringBuilder sb, List<Piece> pieces, List<MarkSpan> spans, EmphasisReader reader)
    {
        foreach (var piece in pieces)
        {
            if (piece.Kind is PieceKind.Token)
            {
                var token = _tokens[piece.Index];
                AppendToken(sb, token);
                if (token.IsMarkdown)
                {
                    reader.AddMarkdown(sb.Length - token.Content.Length, sb.Length);
                }
                else if (token.IsWhitespace && ContainsBlankLine(token.Content.Span))
                {
                    reader.AddParagraphEnd();
                }

                continue;
            }

            var span = spans[piece.Index];
            var isOpening = piece.Kind is PieceKind.Open;
            switch (span.Syntax)
            {
                case MarkSyntax.Link when isOpening:
                    EscapeExclamationMark(sb);
                    sb.Append('[');
                    reader.AddLinkStart();
                    break;

                case MarkSyntax.Link:
                    sb.Append(']');
                    MarkdownHelper.AppendLinkTarget(sb, span.Style.Href ?? "", span.Style.Title, isInTableCell);
                    reader.AddLinkEnd();
                    break;

                case MarkSyntax.Html:
                    sb.Append(isOpening ? "<" : "</").Append(GetElementName(span.Mark)).Append('>');
                    break;

                default:
                    var delimiter = GetDelimiter(span);
                    reader.AddDelimiter(sb.Length, delimiter.Length, piece.Index, isOpening);
                    sb.Append(delimiter);
                    break;
            }
        }
    }

    // Two code spans written one after the other, such as two statuses, would join their backticks into a longer run, which
    // ends neither of them: the first one would end at a backtick in the second one, whose content would be read as Markdown
    // or raw HTML. A space keeps them apart. Only a code span starts with a backtick that is not escaped. An escaped backtick
    // ("\`") is not a code span: the parser reads a code span that follows it as such, and a space would be read as text. A
    // code span never ends with "\`" (see MarkdownHelper.CodeSpan).
    private static void AppendToken(StringBuilder sb, Token token)
    {
        var content = token.Content.Span;
        if (content is ['`', ..] && sb.Length > 0 && sb[^1] is '`' && (sb.Length == 1 || sb[^2] is not '\\'))
        {
            sb.Append(' ');
        }
        else if (content is ['[', ..])
        {
            EscapeExclamationMark(sb);
        }

        sb.Append(content);
    }

    // An exclamation mark before a link would make it an image
    private static void EscapeExclamationMark(StringBuilder sb)
    {
        if (sb.Length == 0 || sb[^1] is not '!')
            return;

        // The text can be the Markdown of a format, where it can already be escaped
        var backslashes = 0;
        while (backslashes < sb.Length - 1 && sb[sb.Length - 2 - backslashes] is '\\')
        {
            backslashes++;
        }

        if (backslashes % 2 == 0)
        {
            sb.Insert(sb.Length - 1, '\\');
        }
    }

    private static string GetDelimiter(MarkSpan span) => span.Mark switch
    {
        InlineMarks.Strike => "~~",
        InlineMarks.Strong => span.Syntax is MarkSyntax.Underscore ? "__" : "**",
        _ => span.Syntax is MarkSyntax.Underscore ? "_" : "*",
    };

    private static string GetElementName(InlineMarks mark) => mark switch
    {
        InlineMarks.Emphasis => "em",
        InlineMarks.Strong => "strong",
        InlineMarks.Strike => "del",
        InlineMarks.Subscript => "sub",
        InlineMarks.Superscript => "sup",
        _ => throw new UnreachableException(),
    };

    // Returns whether a delimiter was replaced
    private static bool ReplaceUnreadDelimiters(bool[] readSpans, List<MarkSpan> spans, bool replaceAll)
    {
        if (!readSpans.Contains(value: false))
            return false;

        var replaced = false;
        for (var i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.Syntax is not (MarkSyntax.Delimiter or MarkSyntax.Underscore) || (readSpans[i] && !replaceAll))
                continue;

            spans[i] = span with { Syntax = span.Syntax is MarkSyntax.Underscore && !replaceAll ? MarkSyntax.Delimiter : MarkSyntax.Html };
            replaced = true;
        }

        return replaced;
    }

    // Whether the whitespace has a line without any other character: two line endings with only spaces and tabs between them
    private static bool ContainsBlankLine(ReadOnlySpan<char> whitespace)
    {
        while (true)
        {
            var index = whitespace.IndexOf('\n');
            if (index < 0)
                return false;

            whitespace = whitespace[(index + 1)..];
            if (whitespace.TrimStart(" \t") is ['\n', ..])
                return true;
        }
    }

    private enum PieceKind
    {
        Token,
        Open,
        Close,
    }

    private enum MarkSyntax
    {
        Link,
        Html,
        Delimiter,
        Underscore,
    }

    /// <summary>A token, or the start or the end of a mark. The index is the one of the token or of the mark.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Piece(PieceKind Kind, int Index);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MarkSpan(InlineMarks Mark, InlineStyle Style, MarkSyntax Syntax);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Token
    {
        public required ReadOnlyMemory<char> Content { get; init; }

        public required InlineStyle Style { get; init; }

        public bool IsWhitespace { get; init; }

        public bool IsLineBreak { get; init; }

        public bool IsHardBreak { get; init; }

        /// <summary>Gets whether the content can have Markdown syntax, such as the one of the format of a mention.</summary>
        public bool IsMarkdown { get; init; }
    }
}
