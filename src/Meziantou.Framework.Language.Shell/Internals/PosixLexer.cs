using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>
/// Character-level scanner for the POSIX shell family. The parser drives it and chooses the lexical mode, because
/// the same characters mean different things in command position, in argument position, and inside quotes.
/// </summary>
/// <remarks>
/// The scanner reads <see cref="Text"/>, which is the source or a region of it. The shells remove a level of
/// backslashes from the text between backquotes before they parse it, so the text of such a region is not the one of the
/// source: <see cref="GetSourcePosition"/> maps a position back. Every position the scanner takes or returns is one of
/// <see cref="Text"/>, except the ones of the tokens and of the diagnostics.
/// <para>
/// The shells also remove a backslash and the line break after it anywhere but inside single quotes, so an operator or a
/// keyword can hold one. <see cref="Peek"/> and the other methods that count characters do not count them.
/// </para>
/// </remarks>
internal sealed class PosixLexer
{
    /// <summary>The position in the source of the first character of the region, when <see cref="_map"/> is null.</summary>
    private int _offset;

    /// <summary>The position in the source of each character of the region and of its end, when it was unescaped.</summary>
    private int[]? _map;

    public PosixLexer(SourceText source, ShellDialect dialect)
    {
        Source = source;
        Text = source.Text;
        Dialect = dialect;
    }

    public SourceText Source { get; }

    /// <summary>The text being read: the source, or the content of the region entered last.</summary>
    public string Text { get; private set; }

    public ShellDialect Dialect { get; }
    public int Position { get; set; }
    public bool IsAtEnd => Position >= Text.Length;
    public char Current => Position < Text.Length ? Text[Position] : '\0';

    /// <summary>The position in the source of <see cref="Position"/>.</summary>
    public int SourcePosition => GetSourcePosition(Position);

    public int GetSourcePosition(int position)
    {
        position = Math.Clamp(position, 0, Text.Length);

        return _map is null ? position + _offset : _map[position];
    }

    /// <summary>Returns the span of the source that the text between two positions was read from.</summary>
    public TextSpan GetSourceSpan(int start, int length)
        => TextSpan.FromBounds(GetSourcePosition(start), GetSourcePosition(start + Math.Max(0, length)));

    /// <summary>Returns the source between two positions, which differs from <see cref="Text"/> in an unescaped region.</summary>
    public string GetSourceText(int start, int end)
        => _map is null ? Text[start..end] : Source.Text[GetSourcePosition(start)..GetSourcePosition(end)];

    // ---- regions ----

    /// <summary>What <see cref="Leave"/> needs to go back to the text around a region.</summary>
    public readonly record struct State(string Text, int[]? Map, int Offset, int Position);

    /// <summary>Restricts the scanner to the text between two positions.</summary>
    public State EnterRegion(int start, int end)
    {
        var state = new State(Text, _map, _offset, Position);
        _offset += start;
        _map = _map?[start..(end + 1)];
        Text = Text[start..end];
        Position = 0;

        return state;
    }

    /// <summary>
    /// Restricts the scanner to the text between two backquotes, without the backslashes that quote a <c>$</c>, a
    /// <c>`</c>, or a <c>\</c> there, or a <c>"</c> when the backquotes are inside double quotes.
    /// </summary>
    public State EnterBackquotedRegion(int start, int end, bool inDoubleQuotes)
    {
        if (!Text.AsSpan(start, end - start).Contains('\\'))
            return EnterRegion(start, end);

        var state = new State(Text, _map, _offset, Position);
        var text = new StringBuilder(end - start);
        var map = new List<int>(end - start + 1);
        for (var index = start; index < end; index++)
        {
            map.Add(GetSourcePosition(index));
            if (Text[index] == '\\' && index + 1 < end && (Text[index + 1] is '$' or '`' or '\\' || (inDoubleQuotes && Text[index + 1] == '"')))
            {
                index++;
            }

            text.Append(Text[index]);
        }

        map.Add(GetSourcePosition(end));
        Text = text.ToString();
        _map = [.. map];
        _offset = 0;
        Position = 0;

        return state;
    }

    /// <summary>Goes back to the text around a region, at <paramref name="position"/>.</summary>
    public void Leave(State state, int position)
    {
        (Text, _map, _offset, _) = state;
        Position = position;
    }

    // ---- characters ----

    /// <summary>Returns the character <paramref name="offset"/> ahead, or <c>\0</c> past the end.</summary>
    public char Peek(int offset)
    {
        var index = GetPositionOf(offset);

        return index < Text.Length ? Text[index] : '\0';
    }

    /// <summary>Returns the position of the character <paramref name="offset"/> ahead.</summary>
    public int GetPositionOf(int offset)
    {
        var index = Position;
        for (; offset > 0; offset--)
        {
            index = SkipLineContinuations(index + 1);
        }

        return index;
    }

    /// <summary>Moves past the next <paramref name="count"/> characters.</summary>
    public void Advance(int count)
    {
        if (count > 0)
        {
            Position = Math.Min(GetPositionOf(count - 1) + 1, Text.Length);
        }
    }

    /// <summary>Returns the first position from <paramref name="position"/> that does not start a line continuation.</summary>
    public int SkipLineContinuations(int position)
    {
        while (GetLineContinuationLength(position) is > 0 and var length)
        {
            position += length;
        }

        return position;
    }

    /// <summary>The length of the backslash and line break at <paramref name="position"/>, or 0 when there is none.</summary>
    public int GetLineContinuationLength(int position)
        => position < Text.Length && Text[position] == '\\' && GetLineBreakLength(position + 1) is > 0 and var length ? length + 1 : 0;

    /// <summary>The length of the line break at <paramref name="position"/>, or 0 when there is none.</summary>
    public int GetLineBreakLength(int position) => position < Text.Length ? SourceText.GetLineBreakLength(Text, position) : 0;

    public bool IsAtLineBreak => GetLineBreakLength(Position) > 0;

    /// <summary>Returns the position of the first line break from <paramref name="position"/>, or the end of the text.</summary>
    public int FindLineBreak(int position)
    {
        var length = Text.AsSpan(position).IndexOfAny('\r', '\n');

        return length < 0 ? Text.Length : position + length;
    }

    /// <summary>Returns whether <paramref name="value"/> is at <paramref name="position"/>.</summary>
    public bool Matches(int position, string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (index > 0)
            {
                position = SkipLineContinuations(position);
            }

            if (position >= Text.Length || Text[position] != value[index])
                return false;

            position++;
        }

        return true;
    }

    /// <summary>Returns the text between two positions without its line continuations.</summary>
    public string GetTextWithoutLineContinuations(int start, int end)
    {
        var text = Text[start..end];
        if (!text.Contains('\\', StringComparison.Ordinal))
            return text;

        var builder = new StringBuilder(text.Length);
        for (var index = start; index < end; index++)
        {
            if (GetLineContinuationLength(index) is > 0 and var length && index + length <= end)
            {
                index += length - 1;
                continue;
            }

            builder.Append(Text[index]);
            if (Text[index] == '\\' && index + 1 < end)
            {
                builder.Append(Text[++index]);
            }
        }

        return builder.ToString();
    }

    // ---- trivia and tokens ----

    /// <summary>Reads blanks, line continuations, and a trailing comment. Stops at a line break.</summary>
    /// <param name="startsWord">Whether a word can start at the current position whatever the character in front of it, so that a <c>#</c> starts a comment.</param>
    public GreenNode? ReadInlineTrivia(bool startsWord = false) => ReadTrivia(includeLineBreaks: false, includeComments: true, startsWord);

    /// <summary>Reads blanks, line continuations, comments, and line breaks.</summary>
    public GreenNode? ReadStatementTrivia() => ReadTrivia(includeLineBreaks: true, includeComments: true);

    /// <summary>Reads blanks, line continuations, and line breaks. An arithmetic expression holds no comment.</summary>
    public GreenNode? ReadArithmeticTrivia() => ReadTrivia(includeLineBreaks: true, includeComments: false);

    private GreenNode? ReadTrivia(bool includeLineBreaks, bool includeComments, bool startsWord = false)
    {
        var wordStart = startsWord ? Position : -1;
        List<GreenNode?>? trivia = null;
        while (!IsAtEnd)
        {
            var start = Position;
            var current = Current;

            if (current is ' ' or '\t')
            {
                while (!IsAtEnd && Current is ' ' or '\t')
                {
                    Position++;
                }

                Add(ref trivia, SyntaxKind.WhitespaceTrivia, start);
                continue;
            }

            // A backslash immediately before a line break joins two physical lines; it is never part of a word.
            if (GetLineContinuationLength(Position) is > 0 and var continuationLength)
            {
                Position += continuationLength;
                Add(ref trivia, SyntaxKind.LineContinuationTrivia, start);
                continue;
            }

            if (includeComments && (IsAtComment(start) || (start == wordStart && current == '#')))
            {
                Position = FindLineBreak(Position);
                Add(ref trivia, SyntaxKind.SingleLineCommentTrivia, start);
                continue;
            }

            if (includeLineBreaks && GetLineBreakLength(Position) is > 0 and var lineBreakLength)
            {
                Position += lineBreakLength;
                Add(ref trivia, SyntaxKind.EndOfLineTrivia, start);
                continue;
            }

            break;
        }

        return trivia is null ? null : GreenFactory.List(CollectionsMarshal.AsSpan(trivia));
    }

    /// <summary>
    /// Returns whether a comment starts at <paramref name="position"/>. A <c>#</c> only starts one at the beginning of a
    /// word, not in the middle of one.
    /// </summary>
    public bool IsAtComment(int position)
        => position < Text.Length
            && Text[position] == '#'
            && (position == 0 || Text[position - 1] is ' ' or '\t' or '\n' or '\r' or ';' or '&' or '|' or '(' or ')');

    public ScannedToken CreateToken(SyntaxKind kind, int tokenStart, GreenNode? leadingTrivia, int fullStart, string? valueText = null)
    {
        // Clamp defensively: a scan that runs off the end must still produce a valid token rather than throw.
        Position = Math.Clamp(Position, 0, Text.Length);
        tokenStart = Math.Clamp(tokenStart, 0, Position);
        var value = Text[tokenStart..Position];
        var text = _map is null ? value : GetSourceText(tokenStart, Position);

        _ = fullStart;

        return new ScannedToken(GreenFactory.TokenWithValue(leadingTrivia, kind, text, valueText ?? value, trailing: null), GetSourcePosition(tokenStart), GetSourcePosition(Position));
    }

    private void Add(ref List<GreenNode?>? trivia, SyntaxKind kind, int start)
    {
        trivia ??= [];
        trivia.Add(_map is null
            ? GreenFactory.Trivia(kind, Text.AsSpan(start, Position - start))
            : GreenFactory.Trivia(kind, GetSourceText(start, Position)));
    }

    /// <summary>Returns <see langword="true"/> for characters that cannot appear unquoted inside a word.</summary>
    public static bool IsWordBoundary(char value) =>
        value is '\0' or ' ' or '\t' or '\r' or '\n' or ';' or '&' or '|' or '<' or '>' or '(' or ')';

    public static bool IsNameStart(char value) => char.IsAsciiLetter(value) || value == '_';
    public static bool IsNameCharacter(char value) => char.IsAsciiLetterOrDigit(value) || value == '_';

    /// <summary>The single-character special parameters: <c>$?</c>, <c>$@</c>, <c>$1</c>, and friends.</summary>
    public static bool IsSpecialParameter(char value) => value is '?' or '@' or '*' or '#' or '$' or '!' or '-' or '0' or (>= '1' and <= '9');
}
