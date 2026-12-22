using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>
/// Character-level scanner for the PowerShell family. As with the POSIX lexer, the parser chooses the mode: the same
/// characters lex differently in expression position and in command-argument position.
/// </summary>
internal sealed class PowerShellLexer
{
    private readonly List<Diagnostic> _diagnostics;

    // For each `$(`, the `)` that closes it when every parenthesis of the text counts, quoted or not.
    private Dictionary<int, int>? _closingParentheses;

    public PowerShellLexer(SourceText source, ShellDialect dialect, List<Diagnostic> diagnostics)
    {
        Source = source;
        Text = source.Text;
        Dialect = dialect;
        _diagnostics = diagnostics;
    }

    public SourceText Source { get; }
    public string Text { get; }
    public ShellDialect Dialect { get; }
    public int Position { get; set; }

    /// <summary>
    /// The number of strings the current position is nested in, through their <c>$( )</c>. In a string, two double quotes
    /// stand for one, the code of a <c>$( )</c> included: <c>"$(echo ""a"")"</c> runs <c>echo "a"</c>. Each level of
    /// nesting doubles them again.
    /// </summary>
    public int QuoteDoublingLevel { get; set; }

    public bool IsAtEnd => Position >= Text.Length;
    public char Current => Position < Text.Length ? Text[Position] : '\0';

    public char Peek(int offset)
    {
        var index = Position + offset;

        return index >= 0 && index < Text.Length ? Text[index] : '\0';
    }

    public GreenNode? ReadInlineTrivia() => ReadTrivia(includeLineBreaks: false);

    public GreenNode? ReadStatementTrivia() => ReadTrivia(includeLineBreaks: true);

    /// <summary>Reads whitespace and nothing else: after <c>--%</c>, a <c>#</c> and a backtick are plain text.</summary>
    public GreenNode? ReadWhitespace()
    {
        var start = Position;
        while (!IsAtEnd && IsWhitespace(Current))
        {
            Position++;
        }

        if (Position == start)
            return null;

        List<GreenNode?>? trivia = null;
        Add(ref trivia, SyntaxKind.WhitespaceTrivia, start);

        return GreenFactory.List(CollectionsMarshal.AsSpan(trivia));
    }

    private GreenNode? ReadTrivia(bool includeLineBreaks)
    {
        List<GreenNode?>? trivia = null;
        while (!IsAtEnd)
        {
            var start = Position;
            var current = Current;

            // A backtick in front of whitespace escapes nothing: PowerShell skips both.
            if (IsWhitespace(current) || (current == '`' && IsWhitespace(Peek(1))))
            {
                Position++;
                while (!IsAtEnd && IsWhitespace(Current))
                {
                    Position++;
                }

                Add(ref trivia, SyntaxKind.WhitespaceTrivia, start);
                continue;
            }

            // A backtick immediately before a line break joins two physical lines.
            if (current == '`' && Position + 1 < Text.Length && SourceText.GetLineBreakLength(Text, Position + 1) > 0)
            {
                Position += 1 + SourceText.GetLineBreakLength(Text, Position + 1);
                Add(ref trivia, SyntaxKind.LineContinuationTrivia, start);
                continue;
            }

            if (current == '<' && Peek(1) == '#')
            {
                Position += 2;
                while (!IsAtEnd && !(Current == '#' && Peek(1) == '>'))
                {
                    Position++;
                }

                if (IsAtEnd)
                {
                    AddDiagnostic(start, Text.Length - start, "SHELL0020", "Unterminated block comment.");
                }
                else
                {
                    Position += 2;
                }

                Add(ref trivia, SyntaxKind.MultiLineCommentTrivia, start);
                continue;
            }

            if (current == '#')
            {
                while (!IsAtEnd && SourceText.GetLineBreakLength(Text, Position) == 0)
                {
                    Position++;
                }

                Add(ref trivia, SyntaxKind.SingleLineCommentTrivia, start);
                continue;
            }

            if (includeLineBreaks)
            {
                var lineBreakLength = SourceText.GetLineBreakLength(Text, Position);
                if (lineBreakLength > 0)
                {
                    Position += lineBreakLength;
                    Add(ref trivia, SyntaxKind.EndOfLineTrivia, start);
                    continue;
                }
            }

            break;
        }

        return trivia is null ? null : GreenFactory.List(CollectionsMarshal.AsSpan(trivia));
    }

    /// <summary>
    /// Returns the index of the first character at or after <paramref name="index"/> that is not trivia, without
    /// consuming anything. It has to be called where a token can start: a <c>#</c> inside a word is not a comment.
    /// </summary>
    public int SkipTrivia(int index, bool includeLineBreaks)
    {
        while (index < Text.Length)
        {
            var current = Text[index];
            if (IsWhitespace(current))
            {
                index++;
            }
            else if (current == '`' && index + 1 < Text.Length && (IsWhitespace(Text[index + 1]) || SourceText.GetLineBreakLength(Text, index + 1) > 0))
            {
                index += 1 + Math.Max(1, SourceText.GetLineBreakLength(Text, index + 1));
            }
            else if (current == '#')
            {
                index = SkipLine(index);
            }
            else if (current == '<' && index + 1 < Text.Length && Text[index + 1] == '#')
            {
                var end = Text.IndexOf("#>", index + 2, StringComparison.Ordinal);
                index = end < 0 ? Text.Length : end + 2;
            }
            else if (includeLineBreaks && SourceText.GetLineBreakLength(Text, index) is var lineBreakLength and > 0)
            {
                index += lineBreakLength;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    /// <summary>Returns the index of the line break that ends the line of <paramref name="index"/>, or of the end of the text.</summary>
    public int SkipLine(int index)
    {
        while (index < Text.Length && SourceText.GetLineBreakLength(Text, index) == 0)
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// Returns how many characters stand for one double quote at <paramref name="index"/>, or 0 when there is none. See
    /// <see cref="QuoteDoublingLevel"/>.
    /// </summary>
    public int GetDoubleQuoteLength(int index)
    {
        if (index >= Text.Length || !IsDoubleQuote(Text[index]))
            return 0;

        var maximum = 1 << Math.Min(QuoteDoublingLevel, 30);
        var length = 1;
        while (length < maximum && index + length < Text.Length && IsDoubleQuote(Text[index + length]))
        {
            length++;
        }

        return length;
    }

    /// <summary>Returns the text of a literal with the double quotes that a string around it doubled read as one.</summary>
    public string GetLiteralValue(int start, int end)
    {
        if (QuoteDoublingLevel == 0 || !Text.AsSpan(start, end - start).ContainsAny(DoubleQuotes))
            return Text[start..end];

        var value = new StringBuilder(end - start);
        while (start < end)
        {
            var length = Math.Clamp(GetDoubleQuoteLength(start), 1, end - start);
            value.Append(Text[start + length - 1]);
            start += length;
        }

        return value.ToString();
    }

    /// <summary>
    /// Returns the index of the <c>)</c> that closes the <c>$(</c> of a string whose <c>(</c> is at <paramref name="index"/>,
    /// or -1. PowerShell looks for the end of a <c>$( )</c> in a string before reading the code inside, so the parentheses
    /// in the comments and in the strings of this code count too.
    /// </summary>
    public int GetClosingParenthesis(int index)
    {
        if (_closingParentheses is null)
        {
            _closingParentheses = [];
            var open = new Stack<int>();
            for (var scan = 0; scan < Text.Length; scan++)
            {
                if (Text[scan] == '(')
                {
                    open.Push(scan);
                }
                else if (Text[scan] == ')' && open.TryPop(out var start) && start > 0 && Text[start - 1] == '$')
                {
                    _closingParentheses.Add(start, scan);
                }
            }
        }

        return _closingParentheses.GetValueOrDefault(index, -1);
    }

    public ScannedToken CreateToken(SyntaxKind kind, int tokenStart, GreenNode? leadingTrivia, int fullStart, string? valueText = null)
    {
        Position = Math.Clamp(Position, 0, Text.Length);
        tokenStart = Math.Clamp(tokenStart, 0, Position);
        var text = Text[tokenStart..Position];

        return new ScannedToken(kind, text, valueText ?? text, leadingTrivia: leadingTrivia, fullStart: fullStart);
    }

    public void AddDiagnostic(int start, int length, string id, string message)
    {
        _diagnostics.Add(new Diagnostic(id, message, DiagnosticSeverity.Error, new Location(new TextSpan(start, Math.Max(0, length)), Source)));
    }

    private void Add(ref List<GreenNode?>? trivia, SyntaxKind kind, int start)
    {
        trivia ??= [];
        trivia.Add(GreenFactory.Trivia(kind, Text.AsSpan(start, Position - start)));
    }

    private const string DoubleQuotes = "\"\u201C\u201D\u201E";

    /// <summary>
    /// Returns whether <paramref name="value"/> separates tokens like a space does. Besides the ASCII ones, PowerShell
    /// accepts the no-break space, the next line character, and the Unicode separators, line separator included. A
    /// carriage return and a line feed end the line instead.
    /// </summary>
    public static bool IsWhitespace(char value) =>
        value is ' ' or '\t' or '\f' or '\v' or '\u0085' or '\u00A0' || (value > '\u0100' && char.IsSeparator(value));

    /// <summary>
    /// Characters that end a bare command word, besides <c>(</c> and <c>{</c>. Note that <c>&gt;</c> and <c>&lt;</c> are
    /// not among them: they only start a redirection at the start of a token, so <c>in&gt;</c> is a single word.
    /// </summary>
    public static bool IsArgumentBoundary(char value) =>
        value is '\r' or '\n' or '|' or ';' or '&' or ',' or ')' or '}' || IsWhitespace(value);

    /// <summary>Characters that end a bare command word: what follows <c>iex</c> in <c>iex('a')</c> is an argument.</summary>
    public static bool IsWordBoundary(char value) => value is '(' or '{' || IsArgumentBoundary(value);

    /// <summary>
    /// Returns whether <paramref name="value"/> is a dash. PowerShell accepts the en dash, the em dash and the horizontal
    /// bar wherever it accepts <c>-</c>, except in the stop-parsing token <c>--%</c>.
    /// </summary>
    public static bool IsDash(char value) => value is '-' or '\u2013' or '\u2014' or '\u2015';

    /// <summary>
    /// Returns whether <paramref name="value"/> delimits a verbatim string. Besides the ASCII apostrophe, PowerShell
    /// accepts the typographic single quotes U+2018 to U+201B, and any of them closes a string that another opened.
    /// </summary>
    public static bool IsSingleQuote(char value) => value is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B';

    /// <summary>
    /// Returns whether <paramref name="value"/> delimits an expandable string. Besides the ASCII quote, PowerShell
    /// accepts the typographic double quotes U+201C to U+201E, and any of them closes a string that another opened.
    /// </summary>
    public static bool IsDoubleQuote(char value) => value is '"' or '\u201C' or '\u201D' or '\u201E';

    public static bool IsQuote(char value) => IsSingleQuote(value) || IsDoubleQuote(value);

    public static bool IsNameStart(char value) => char.IsLetter(value) || value == '_';
    public static bool IsNameCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';

    /// <summary>Variable names may carry a scope or provider prefix, as in <c>$env:PATH</c> or <c>$script:x</c>.</summary>
    public static bool IsVariableNameCharacter(char value) => IsNameCharacter(value) || value == ':';
}
