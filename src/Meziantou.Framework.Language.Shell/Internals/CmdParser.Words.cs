using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>Cmd words, variable references, trivia, and the shared token helpers.</summary>
internal sealed partial class CmdParser
{
    /// <summary>The character that ends a file for cmd, Ctrl+Z. In a batch file it ends a line, like a line feed.</summary>
    private const char EndOfFileCharacter = '\x1A';

    private const string MissingCommandAfterLabelMessage = "Expected a command; cmd requires one on the line after a label inside a block.";

    /// <summary>
    /// The commands cmd implements itself. Their name also ends at the punctuation that starts their argument, as in
    /// <c>cd..</c>, <c>echo.</c>, or <c>type.\file</c>, which is a part of the file name for any other command.
    /// </summary>
    private static readonly HashSet<string> InternalCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "assoc", "break", "call", "cd", "chdir", "cls", "color", "copy", "date", "del", "dir", "dpath", "echo", "endlocal", "erase", "exit",
        "ftype", "goto", "keys", "md", "mkdir", "mklink", "move", "path", "pause", "popd", "prompt", "pushd", "rd", "rem", "ren", "rename",
        "rmdir", "set", "setlocal", "shift", "start", "time", "title", "type", "ver", "verify", "vol",
    };

    // ---- words ----

    private bool IsDelayedExpansionEnabled => _options.Dialect.HasFeature(ShellDialectFeatures.DelayedExpansion);

    private ShellWordSyntax ParseWord(WordDelimiters delimiters)
    {
        var parts = new List<ShellWordPartSyntax>();
        var isFirst = true;
        var previousDelimiters = _wordDelimiters;
        _wordDelimiters = delimiters;

        while (!IsAtEndOfWord())
        {
            var (trivia, fullStart) = isFirst ? TakeTrivia() : (null, _position);
            isFirst = false;

            var positionBefore = _position;
            parts.Add(ParseWordPart(trivia, fullStart));
            if (_position == positionBefore)
            {
                _position++;
            }
        }

        _wordDelimiters = previousDelimiters;

        return new ShellWordSyntax(ParserHelpers.List(parts));
    }

    /// <summary>
    /// Reads the name of a command. cmd finds the name by itself in the text of the command, so <c>echo;a</c>,
    /// <c>dir/b</c>, and <c>cmd^ /c</c> run <c>echo</c>, <c>dir</c>, and <c>cmd</c>.
    /// </summary>
    private ShellWordSyntax ParseCommandName()
    {
        var end = GetCommandNameEnd(_position);
        var previousWordLimit = _wordLimit;
        _wordLimit = end;
        var name = ParseWord(WordDelimiters.None);
        _wordLimit = previousWordLimit;

        // The delimiter that ends the name is what separates it from the arguments, as a space does; `echo;;a` prints
        // `;a`
        if (_position == end && IsTokenDelimiter(Current))
        {
            _pendingTriviaStart = _position;
            _pendingTrivia.Add(GreenFactory.Trivia(SyntaxKind.WhitespaceTrivia, _text.AsSpan(_position, 1)));
            _position++;
        }

        return name;
    }

    /// <summary>
    /// Returns the length of the text that cmd loses in front of the name of a command that follows a redirection. When
    /// a caret at the end of a line joins two parts of that name, only the last part is left: <c>&gt;out.txt a^</c>
    /// followed by <c>echo b</c> runs <c>echo b</c>.
    /// </summary>
    private int MeasureLostNameText()
    {
        var length = 0;
        var scan = _position;
        while (scan < _text.Length && !IsWordBoundary(scan) && !IsTokenDelimiter(_text[scan]))
        {
            if (_text[scan] == '^' && SkipIgnoredCarriageReturns(scan + 1) is var next && GetLineBreakLength(next) is var lineBreakLength and > 0)
            {
                scan = next + lineBreakLength;
                length = scan - _position;
                continue;
            }

            scan = _text[scan] switch
            {
                '"' => GetQuotedTextEnd(scan),
                '^' => scan + MeasureEscapeSequence(scan),
                '%' => scan + MeasurePercentReference(scan),
                _ => scan + 1,
            };
        }

        return length;
    }

    private int GetCommandNameEnd(int start)
    {
        // The start of the name as long as it can be the one of an internal command
        var name = new StringBuilder();
        var isPlainText = true;
        var isLabel = At(start) == ':' && At(start + 1) != ':';
        var scan = start;
        while (scan < _text.Length && !IsWordBoundary(scan))
        {
            var value = _text[scan];
            var length = 1;
            switch (value)
            {
                case '"':
                    isPlainText = false;
                    scan = GetQuotedTextEnd(scan);
                    continue;

                case '%':
                    length = MeasurePercentReference(scan);
                    isPlainText &= length == 1;
                    scan += length;
                    continue;

                case '!' when IsDelayedExpansionEnabled && IsDelayedExpansion(scan, inQuotes: false):
                    isPlainText = false;
                    scan = FindClosing(scan, '!') + 1;
                    continue;

                case '\r':
                    scan++;
                    continue;

                case '^':
                    length = MeasureEscapeSequence(scan);
                    if (length == 1 || GetLineBreakLength(scan + length - 1) > 0)
                    {
                        scan += length;
                        continue;
                    }

                    // The carets are gone when cmd looks for the name, so an escaped delimiter ends it like any other
                    value = _text[scan + length - 1];
                    break;
            }

            if (scan > start)
            {
                if (IsBlank(value) || IsTokenDelimiter(value))
                    break;

                if (isLabel ? value is ':' or '+' : value == '/' || (value == '(' && length == 1))
                    break;

                if (value is '.' or ':' or '\\' or '+' or '[' or ']' && isPlainText && InternalCommands.Contains(name.ToString()))
                    break;
            }

            if (name.Length <= 8)
            {
                name.Append(value);
            }

            scan += length;
        }

        return scan;
    }

    /// <summary>Returns where the quoted text whose opening quote is at <paramref name="position"/> ends, on the same line.</summary>
    private int GetQuotedTextEnd(int position)
    {
        var scan = position + 1;
        while (scan < _text.Length && GetLineBreakLength(scan) == 0)
        {
            if (_text[scan] == '"')
                return scan + 1;

            scan += _text[scan] == '%' ? MeasurePercentReference(scan) : 1;
        }

        return Math.Min(scan, _text.Length);
    }

    /// <summary>
    /// Reads the value of a <c>set</c> statement up to <paramref name="end"/>. Unlike an ordinary argument it keeps
    /// its spaces, so parentheses and other metacharacters inside <c>set /a "x=(1+2)*3"</c> stay part of the value.
    /// </summary>
    private ShellWordSyntax? ParseSetValue(int end)
    {
        var parts = new List<ShellWordPartSyntax>();
        var isFirst = true;
        var inQuotes = false;

        while (_position < end)
        {
            var (trivia, fullStart) = isFirst ? TakeTrivia() : (null, _position);
            isFirst = false;

            var positionBefore = _position;
            if (Current == '"')
            {
                inQuotes = !inQuotes;
                _position++;
                parts.Add(new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.DoubleQuoteToken, positionBefore, trivia, fullStart)));
                continue;
            }

            parts.Add(Current switch
            {
                '^' when !inQuotes => ParseEscapeSequence(trivia, fullStart),
                '%' => ParsePercentReference(trivia, fullStart, end),
                '!' when IsDelayedExpansionEnabled && IsDelayedExpansion(_position, inQuotes, end) => ParseDelayedReference(trivia, fullStart),
                _ => ParseSetValueLiteralRun(trivia, fullStart, end, inQuotes),
            });
        }

        return parts.Count == 0 ? null : new ShellWordSyntax(ParserHelpers.List(parts));
    }

    private ShellLiteralWordPartSyntax ParseSetValueLiteralRun(GreenNode? leadingTrivia, int fullStart, int end, bool inQuotes)
    {
        var start = _position;
        while (_position < end && Current is not '"' and not '%' and not '!' && !(Current == '^' && !inQuotes))
        {
            _position++;
        }

        // A `!` that opens no delayed expansion is ordinary text, so it has to be taken into the run.
        if (_position == start)
        {
            _position++;
        }

        return new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, start, leadingTrivia, fullStart));
    }

    private ShellLiteralWordPartSyntax ParseLiteralRunUntil(int end, SyntaxKind kind)
    {
        var start = _position;
        while (_position < end && Current is not '%' and not '!')
        {
            _position++;
        }

        if (_position == start)
        {
            _position++;
        }

        return new ShellLiteralWordPartSyntax(CreateToken(kind, start, null, start));
    }

    private ShellWordPartSyntax ParseWordPart(GreenNode? leadingTrivia, int fullStart)
    {
        return Current switch
        {
            '"' => ParseQuotedString(leadingTrivia, fullStart),
            '^' => ParseEscapeSequence(leadingTrivia, fullStart),
            '%' => ParsePercentReference(leadingTrivia, fullStart),
            '!' when IsDelayedExpansionEnabled && IsDelayedExpansion(_position, inQuotes: false) => ParseDelayedReference(leadingTrivia, fullStart),
            '*' or '?' => ParseGlob(leadingTrivia, fullStart),
            '\r' => ParseCarriageReturn(leadingTrivia, fullStart),
            _ => ParseLiteralRun(leadingTrivia, fullStart),
        };
    }

    /// <summary>
    /// Returns whether the <c>!</c> at <paramref name="position"/> opens a delayed expansion. Delayed expansion runs after
    /// cmd has split the line, so the closing <c>!</c> cannot lie past a quote or, outside quotes, an operator:
    /// <c>echo Done! &amp; echo ok!</c> is two commands.
    /// </summary>
    private bool IsDelayedExpansion(int position, bool inQuotes, int limit = int.MaxValue)
    {
        limit = Math.Min(limit, _text.Length);
        var scan = position + 1;
        while (scan < limit && _text[scan] != '!' && GetLineBreakLength(scan) == 0)
        {
            var value = _text[scan];
            if (value == '"' || (!inQuotes && (value is '&' or '|' or '<' or '>' || (value == ')' && _stopAtCloseParen))))
                return false;

            scan++;
        }

        return scan < limit && _text[scan] == '!' && scan > position + 1;
    }

    private ShellLiteralWordPartSyntax ParseLiteralRun(GreenNode? leadingTrivia, int fullStart)
    {
        var start = _position;
        while (!IsAtEndOfWord() && Current is not '"' and not '^' and not '%' and not '!' and not '*' and not '?' and not '\r')
        {
            _position++;
        }

        if (_position == start)
        {
            _position++;
        }

        return new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, start, leadingTrivia, fullStart));
    }

    /// <summary>
    /// Reads a carriage return that no line feed follows. cmd removes it from the line before anything else, so it
    /// neither ends the line nor the word it is in.
    /// </summary>
    private ShellEscapeSequenceSyntax ParseCarriageReturn(GreenNode? leadingTrivia, int fullStart)
    {
        _position++;

        return new ShellEscapeSequenceSyntax(CreateToken(SyntaxKind.EscapeToken, _position - 1, leadingTrivia, fullStart, string.Empty));
    }

    private ShellGlobSyntax ParseGlob(GreenNode? leadingTrivia, int fullStart)
    {
        var kind = Current == '*' ? SyntaxKind.AsteriskToken : SyntaxKind.QuestionToken;
        var start = _position;
        _position++;

        return new ShellGlobSyntax(CreateToken(kind, start, leadingTrivia, fullStart));
    }

    private ShellEscapeSequenceSyntax ParseEscapeSequence(GreenNode? leadingTrivia, int fullStart)
    {
        var start = _position;
        _position = start + MeasureEscapeSequence(start);

        string value;
        var escapedStart = SkipIgnoredCarriageReturns(start + 1);
        if (_position == escapedStart)
        {
            // A caret at the end of the text escapes nothing; one before a percent expansion escapes a character the
            // expansion only produces when the line runs.
            value = escapedStart >= _text.Length ? "^" : string.Empty;
        }
        else if (GetLineBreakLength(escapedStart) is var lineBreakLength and > 0)
        {
            // A caret escaping a line break joins the two lines and escapes the first character of the second, so
            // `echo a^` followed by `&b` echoes `a&b`, and an empty second line makes the escaped character a line feed.
            var next = escapedStart + lineBreakLength;
            value = _position == next ? string.Empty : GetLineBreakLength(next) > 0 ? "\n" : _text[next].ToString();
        }
        else
        {
            value = _text[escapedStart].ToString();
        }

        return new ShellEscapeSequenceSyntax(CreateToken(SyntaxKind.EscapeToken, start, leadingTrivia, fullStart, value));
    }

    /// <summary>Returns the length of the escape sequence whose caret is at <paramref name="position"/>.</summary>
    private int MeasureEscapeSequence(int position)
    {
        var next = SkipIgnoredCarriageReturns(position + 1);
        if (next >= _text.Length)
            return next - position;

        var lineBreakLength = GetLineBreakLength(next);
        if (lineBreakLength > 0)
        {
            var afterLineBreak = next + lineBreakLength;
            if (afterLineBreak < _text.Length)
            {
                if (GetLineBreakLength(afterLineBreak) is var secondLineBreakLength and > 0)
                    return afterLineBreak + secondLineBreakLength - position;

                // Only the characters whose meaning the escape changes are taken; a letter or a space reads the same
                // either way, and leaving it alone keeps `msbuild ^` followed by an indented line two arguments.
                if (_text[afterLineBreak] is '&' or '|' or '<' or '>' or '(' or ')' or '"' or '^')
                    return afterLineBreak + 1 - position;
            }

            return afterLineBreak - position;
        }

        // Percent expansion happens before carets are processed, so `^%PATH%` does not escape the percent sign.
        return _text[next] == '%' ? next - position : next + 1 - position;
    }

    private ShellQuotedStringSyntax ParseQuotedString(GreenNode? leadingTrivia, int fullStart)
    {
        var quoteStart = _position;
        _position++;
        var openToken = CreateToken(SyntaxKind.DoubleQuoteToken, quoteStart, leadingTrivia, fullStart);

        var parts = new List<ShellWordPartSyntax>();
        while (!IsAtEnd && Current != '"' && GetLineBreakLength(_position) == 0)
        {
            var positionBefore = _position;
            parts.Add(Current switch
            {
                '%' => ParsePercentReference(null, _position),
                '!' when IsDelayedExpansionEnabled && IsDelayedExpansion(_position, inQuotes: true) => ParseDelayedReference(null, _position),
                _ => ParseQuotedLiteralRun(),
            });

            if (_position == positionBefore)
            {
                _position++;
            }
        }

        ScannedToken closeToken;
        if (IsAtEnd || Current != '"')
        {
            AddDiagnostic(openToken.Span, "SHELL0003", "Unterminated quoted string.");
            closeToken = MissingToken(SyntaxKind.DoubleQuoteToken, _position);
        }
        else
        {
            var closeStart = _position;
            _position++;
            closeToken = CreateToken(SyntaxKind.DoubleQuoteToken, closeStart, null, closeStart);
        }

        return new ShellQuotedStringSyntax(openToken, ParserHelpers.List(parts), closeToken);
    }

    private ShellLiteralWordPartSyntax ParseQuotedLiteralRun()
    {
        var start = _position;
        while (!IsAtEnd && Current is not '"' and not '%' and not '!' && GetLineBreakLength(_position) == 0)
        {
            _position++;
        }

        // A `!` that opens no delayed expansion is ordinary text, so it has to be taken into the run rather than
        // skipped; otherwise the character would be missing from the tree.
        if (_position == start && !IsAtEnd && GetLineBreakLength(_position) == 0)
        {
            _position++;
        }

        return new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.BareTextToken, start, null, start));
    }

    /// <summary>
    /// Reads <c>%VAR%</c>, a positional argument such as <c>%1</c> or <c>%~dp0</c>, or a loop variable <c>%%i</c>.
    /// A lone <c>%</c> that closes nothing, or whose reference would run past <paramref name="limit"/>, stays literal
    /// text.
    /// </summary>
    private ShellWordPartSyntax ParsePercentReference(GreenNode? leadingTrivia, int fullStart, int limit = int.MaxValue)
    {
        var start = _position;
        var length = MeasurePercentReference(start);
        if (length == 1 || start + length > limit)
        {
            _position++;

            // cmd drops the percent sign. An argument keeps it, but in the name of a command it would hide what runs.
            return _wordLimit == int.MaxValue
                ? new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, start, leadingTrivia, fullStart))
                : new ShellEscapeSequenceSyntax(CreateToken(SyntaxKind.EscapeToken, start, leadingTrivia, fullStart, string.Empty));
        }

        var end = start + length;

        // `%%` that names nothing is an escaped literal percent.
        if (Peek(1) == '%' && length == 2)
        {
            _position = end;

            return new ShellEscapeSequenceSyntax(CreateToken(SyntaxKind.EscapeToken, start, leadingTrivia, fullStart, "%"));
        }

        // `%%i` is a for-loop variable inside a batch file, and `%1`, `%*`, and `%~dp0` have no closing percent.
        if (Peek(1) == '%' || char.IsAsciiDigit(Peek(1)) || Peek(1) is '*' or '~')
        {
            _position += Peek(1) == '%' ? 2 : 1;
            var openToken = CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia, fullStart);
            var nameStart = _position;
            _position = end;
            var nameToken = CreateToken(SyntaxKind.VariableNameToken, nameStart, null, nameStart);

            return new CmdVariableReferenceSyntax(openToken, nameToken, closeToken: null);
        }

        _position++;
        var percentOpenToken = CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia, fullStart);
        var variableNameStart = _position;
        _position = end - 1;

        // The last character is the closing percent sign, or a colon when the reference has none
        var variableNameToken = CreateToken(SyntaxKind.VariableNameToken, variableNameStart, null, variableNameStart);
        var closeStart = _position;
        _position++;

        return new CmdVariableReferenceSyntax(percentOpenToken, variableNameToken, CreateToken(SyntaxKind.BareTextToken, closeStart, null, closeStart));
    }

    /// <summary>
    /// Returns how many characters the percent sign at <paramref name="position"/> starts: the whole reference, or 1
    /// for a lone percent. Percent expansion runs before the line is split, so a reference may contain spaces and
    /// operators, and every scan that looks for the end of a statement has to step over it the same way.
    /// </summary>
    private int MeasurePercentReference(int position)
    {
        var next = At(position + 1);
        if (next == '%')
        {
            var afterPercents = At(position + 2);

            return !IsNameCharacter(afterPercents) && afterPercents != '~' ? 2 : GetArgumentSelectorEnd(position + 2) - position;
        }

        if (char.IsAsciiDigit(next) || next is '*' or '~')
            return GetArgumentSelectorEnd(position + 1) - position;

        var closingIndex = FindClosing(position, '%');
        if (closingIndex >= 0 && IsVariableReference(position + 1, closingIndex))
            return closingIndex + 1 - position;

        // Without a valid modifier after it, the name of a variable that is not defined disappears with its colon
        var name = _text.AsSpan(position + 1, (closingIndex < 0 ? GetLineEnd(position) : closingIndex) - position - 1);
        var nameLength = name.IndexOfAny(":&|<>\"");

        return nameLength > 0 && name[nameLength] == ':' ? nameLength + 2 : 1;
    }

    private int GetLineEnd(int position)
    {
        while (position < _text.Length && GetLineBreakLength(position) == 0)
        {
            position++;
        }

        return position;
    }

    /// <summary>
    /// Returns whether cmd replaces the text between two percent signs. When the text has an operator, it matters: in
    /// <c>%A:&amp; echo b%</c>, the text after the colon is neither a <c>~start,length</c> nor a <c>search=replace</c>, so
    /// cmd does not look for the closing percent sign and runs <c>echo b</c>.
    /// </summary>
    private bool IsVariableReference(int start, int end)
    {
        var content = _text.AsSpan(start, end - start);
        if (content.IndexOfAny("&|<>\"") < 0)
            return true;

        var colon = content.IndexOf(':');
        if (colon < 0)
            return true;

        var modifier = content[(colon + 1)..];

        return colon > 0 && !modifier.StartsWith('~') && modifier.IndexOf('=') > 0;
    }

    private CmdVariableReferenceSyntax ParseDelayedReference(GreenNode? leadingTrivia, int fullStart)
    {
        var start = _position;
        _position++;
        var openToken = CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia, fullStart);

        var nameStart = _position;
        while (!IsAtEnd && Current != '!' && GetLineBreakLength(_position) == 0)
        {
            _position++;
        }

        var nameToken = CreateToken(SyntaxKind.VariableNameToken, nameStart, null, nameStart);

        ScannedToken closeToken;
        if (IsAtEnd || Current != '!')
        {
            closeToken = MissingToken(SyntaxKind.BareTextToken, _position);
        }
        else
        {
            var closeStart = _position;
            _position++;
            closeToken = CreateToken(SyntaxKind.BareTextToken, closeStart, null, closeStart);
        }

        return new CmdVariableReferenceSyntax(openToken, nameToken, closeToken);
    }

    private int GetArgumentSelectorEnd(int position)
    {
        var scan = position;
        if (At(scan) == '~')
        {
            scan++;
            while (char.IsAsciiLetter(At(scan)) || At(scan) == '$')
            {
                scan++;
            }

            if (At(scan) == ':')
            {
                scan++;
            }
        }

        if (char.IsAsciiLetterOrDigit(At(scan)) || At(scan) == '*')
        {
            scan++;
        }

        return scan;
    }

    private int FindClosing(int position, char terminator)
    {
        var scan = position + 1;
        while (scan < _text.Length && GetLineBreakLength(scan) == 0)
        {
            if (_text[scan] == terminator)
                return scan;

            scan++;
        }

        return -1;
    }

    // ---- set statements ----

    /// <summary>
    /// Returns where the command whose arguments start at <paramref name="position"/> ends: at the line end, or at an
    /// <c>&amp;</c>, <c>|</c>, or closing parenthesis that no quote or caret protects. Also returns whether there is a
    /// redirection before.
    /// </summary>
    private (int End, bool HasRedirection) FindCommandEnd(int position)
    {
        var inQuotes = false;
        var hasRedirection = false;
        var scan = position;
        while (scan < _text.Length && GetLineBreakLength(scan) == 0)
        {
            var value = _text[scan];
            if (value == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (value == '%')
            {
                scan += MeasurePercentReference(scan);
                continue;
            }
            else if (!inQuotes)
            {
                if (value is '<' or '>')
                {
                    hasRedirection = true;
                    scan = SkipRedirection(scan);
                    continue;
                }

                if (value is '&' or '|' || (value == ')' && _stopAtCloseParen))
                    break;

                if (value == '^')
                {
                    scan += MeasureEscapeSequence(scan);
                    continue;
                }
            }

            scan++;
        }

        return (Math.Min(scan, _text.Length), hasRedirection);
    }

    /// <summary>
    /// Returns whether a quote is still open at the end of <paramref name="text"/>, which is one or several whole commands.
    /// What is written after it on the same line would be quoted text, operators included.
    /// </summary>
    internal static bool MayEndInsideQuotes(string text)
    {
        // Only a quote of the last line can be open, because a line break closes them
        var lineStart = text.AsSpan().LastIndexOfAny('\n', EndOfFileCharacter) + 1;
        if (!text.AsSpan(lineStart).Contains('"'))
            return false;

        var parser = new CmdParser(SourceText.From(text), new ShellParseOptions(Red.ShellDialect.Cmd));
        if (parser.EndsInsideQuotes(lineStart))
            return true;

        // A caret at the end of the previous line escapes the quote that starts this one, unless the caret is in a comment.
        // The caller has a separator that works in both cases, so there is no need to know which one it is
        return text[lineStart] == '"'
            && text.AsSpan(0, lineStart).TrimEnd("\r\n\x1A") is [.., '^']
            && parser.EndsInsideQuotes(lineStart + 1);
    }

    private bool EndsInsideQuotes(int position)
    {
        var inQuotes = false;
        while (position < _text.Length)
        {
            var value = _text[position];
            if (value == '"')
            {
                inQuotes = !inQuotes;
            }

            position += value switch
            {
                '%' => MeasurePercentReference(position),
                '^' when !inQuotes => MeasureEscapeSequence(position),
                _ => 1,
            };
        }

        return inQuotes;
    }

    /// <summary>
    /// Returns the position after the redirection whose operator is at <paramref name="position"/>, what cmd ignores
    /// after it, and the redirections with an escaped operator that follow it.
    /// </summary>
    private int SkipRedirection(int position)
    {
        var scan = position + (_text[position] == '>' && At(position + 1) == '>' ? 2 : 1);

        // The `&` of `2>&1` belongs to the redirection
        var isHandleDuplication = At(scan) == '&';
        scan = SkipRedirectionTarget(isHandleDuplication ? scan + 1 : scan, isHandleDuplication);

        while (true)
        {
            var operatorStart = char.IsAsciiDigit(At(scan)) && At(scan + 1) == '^' && IsAfterTokenEnd(scan) ? scan + 1 : scan;
            var (kind, length) = MeasureEscapedRedirectionOperator(operatorStart);
            if (kind == SyntaxKind.None)
                break;

            scan = SkipRedirectionTarget(operatorStart + length, IsHandleDuplication(kind));
        }

        return scan;
    }

    private int SkipRedirectionTarget(int position, bool isHandleDuplication)
    {
        var scan = SkipDelimiters(position);

        if (isHandleDuplication && char.IsAsciiDigit(At(scan)))
        {
            scan++;
        }
        else
        {
            scan = SkipToken(scan);
        }

        // A caret at the end of a line does not escape the first character of the next line here
        while (MeasurePlainLineContinuation(scan) is var length and > 0)
        {
            scan += length;
        }

        return SkipBlanks(scan);
    }

    /// <summary>Returns the position after the characters at <paramref name="position"/> that no unprotected blank, delimiter, or operator ends.</summary>
    private int SkipToken(int position)
    {
        while (!IsWordBoundary(position) && !IsTokenDelimiter(At(position)))
        {
            position = _text[position] switch
            {
                '"' => GetQuotedTextEnd(position),
                '^' => position + MeasureEscapeSequence(position),
                '%' => position + MeasurePercentReference(position),
                _ => position + 1,
            };
        }

        return position;
    }

    /// <summary>
    /// Returns the length of the line continuation at <paramref name="position"/> and the delimiters in front of it,
    /// which cmd ignores with it after a redirection, or 0 when there is none.
    /// </summary>
    private int MeasurePlainLineContinuation(int position)
    {
        var caret = SkipDelimiters(position);

        return At(caret) == '^' && GetLineBreakLength(caret + 1) is var lineBreakLength and > 0 ? caret + 1 + lineBreakLength - position : 0;
    }

    /// <summary>
    /// Returns where the redirections at the end of a <c>set</c> statement start, or <paramref name="end"/> when it
    /// has none. <c>set /p V=&lt;file</c> reads <c>file</c>, but a redirection followed by more text is left in the
    /// value, because the node keeps its redirections after the value.
    /// </summary>
    private int FindTrailingRedirections(int start, int end)
    {
        var inQuotes = false;
        var scan = start;
        while (scan < end)
        {
            var value = _text[scan];
            if (value == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (value == '%')
            {
                scan += MeasurePercentReference(scan);
                continue;
            }
            else if (!inQuotes && value == '^')
            {
                scan += MeasureEscapeSequence(scan);
                continue;
            }
            else if (!inQuotes && value is '<' or '>')
            {
                var mismatch = FindRedirectionTailMismatch(scan, end);
                if (mismatch < 0)
                {
                    return scan > start && IsRedirectionHandle(scan - 1) ? scan - 1 : scan;
                }

                // Every operator up to the mismatch belongs to the same failed chain, so resuming there keeps the scan
                // linear.
                scan = mismatch;
                continue;
            }

            scan++;
        }

        return end;
    }

    /// <summary>
    /// Returns -1 when only redirections follow the operator at <paramref name="operatorPosition"/> up to
    /// <paramref name="end"/>, or otherwise the position of the first text that is not part of a redirection.
    /// </summary>
    private int FindRedirectionTailMismatch(int operatorPosition, int end)
    {
        var scan = operatorPosition;
        while (true)
        {
            scan = SkipRedirection(scan);
            if (scan >= end)
                return -1;

            if (IsRedirectionHandle(scan))
            {
                scan++;
            }

            if (_text[scan] is not ('<' or '>'))
                return scan;
        }
    }

    private int TrimTrailingWhitespace(int start, int end)
    {
        while (end > start && IsBlank(_text[end - 1]))
        {
            end--;
        }

        return end;
    }

    // ---- comments and labels ----

    /// <summary>
    /// Returns where the line of a label ends, for a label that hides the rest of its line. Quotes and carets keep their
    /// meaning, so a caret at the end of the line hides the next line too.
    /// </summary>
    private int GetDiscardedLineEnd(int position, bool isLabel = true)
    {
        var inQuotes = false;
        var scan = position;
        while (scan < _text.Length && GetLineBreakLength(scan) == 0)
        {
            // Without a label, cmd reads the line token by token, and a token that starts with a line break ends it
            if (!isLabel && !inQuotes && _text[scan] == '^' && scan > position && (IsBlank(_text[scan - 1]) || IsTokenDelimiter(_text[scan - 1])))
            {
                var lineBreakLength = GetLineBreakLength(scan + 1);
                if (lineBreakLength > 0 && GetLineBreakLength(scan + 1 + lineBreakLength) > 0)
                    return scan + 1 + lineBreakLength;
            }

            if (_text[scan] == '"')
            {
                inQuotes = !inQuotes;
            }

            scan = _text[scan] == '^' && !inQuotes ? SkipCaret(scan) : scan + 1;
        }

        return Math.Min(scan, _text.Length);
    }

    /// <summary>
    /// Returns where the line of a <c>rem</c> ends. cmd reads the first token after the <c>rem</c> as it reads any other
    /// token, so a caret at the end of it joins the next line, and ignores the rest of the line, carets included.
    /// </summary>
    private int GetRemLineEnd(int position)
    {
        var inQuotes = false;
        var scan = SkipDelimiters(position);
        while (scan < _text.Length && GetLineBreakLength(scan) == 0)
        {
            var value = _text[scan];
            if (!inQuotes && (IsBlank(value) || IsTokenDelimiter(value) || value is '&' or '|' or '<' or '>' || (value == ')' && _blockDepth > 0)))
                break;

            if (value == '"')
            {
                inQuotes = !inQuotes;
            }

            scan = value switch
            {
                '^' when !inQuotes => SkipCaret(scan),
                '%' => scan + MeasurePercentReference(scan),
                _ => scan + 1,
            };
        }

        while (scan < _text.Length && GetLineBreakLength(scan) == 0)
        {
            scan++;
        }

        return Math.Min(scan, _text.Length);
    }

    /// <summary>
    /// Returns the position after a caret and the character it escapes, which for a caret at the end of a line is the
    /// first one of the next line, even when that is a line break.
    /// </summary>
    private int SkipCaret(int position)
    {
        var next = SkipIgnoredCarriageReturns(position + 1);
        next += GetLineBreakLength(next);

        return next >= _text.Length ? _text.Length : next + Math.Max(1, GetLineBreakLength(next));
    }

    /// <summary>
    /// Returns the length of the <c>rem</c> at <paramref name="position"/>, or 0 when there is none. A <c>rem</c> has to
    /// form a whole token, and unlike the other keywords it is a comment only then: <c>rem.</c> is a command.
    /// </summary>
    private int MeasureRemKeyword(int position)
    {
        var length = MatchText(position, "rem");

        return length > 0 && IsTokenEnd(position + length) ? length : 0;
    }

    /// <summary>
    /// Returns the length of the comment that starts the line at <paramref name="position"/>, blanks and <c>@</c>
    /// included, or 0 when the line starts with something else.
    /// </summary>
    private int MeasureComment(int position, bool allowAt)
    {
        var start = SkipCommandPrefix(position, allowAt);
        if (MeasureRemKeyword(start) is var remLength and > 0)
            return GetRemLineEnd(start + remLength) - position;

        return IsDoubleColon(start) ? GetDiscardedLineEnd(start) - position : 0;
    }

    private bool IsDoubleColon(int position) => MatchText(position, ":") is var length and > 0 && At(position + length) == ':';

    /// <summary>
    /// Returns the position after what cmd ignores in front of a command: blanks, delimiters, line continuations, and,
    /// when <paramref name="allowAt"/> is set, any number of <c>@</c>.
    /// </summary>
    private int SkipCommandPrefix(int position, bool allowAt)
    {
        while (true)
        {
            position = SkipDelimiters(position);
            if (IsIgnoredPercent(position) || (allowAt && At(position) == '@'))
            {
                position++;
            }
            else if (At(position) == '^' && GetLineBreakLength(position + 1) is var lineBreakLength and > 0 && MeasureEscapeSequence(position) == 1 + lineBreakLength)
            {
                position += 1 + lineBreakLength;
            }
            else
            {
                return position;
            }
        }
    }

    // ---- trivia and tokens ----

    [Flags]
    private enum TriviaOptions
    {
        None = 0,

        /// <summary>Line breaks do not end the construct.</summary>
        LineBreaks = 1,

        /// <summary>The delimiters <c>,</c>, <c>;</c>, and <c>=</c> are ignored like blanks.</summary>
        Delimiters = 2,

        /// <summary>A command can start here, so a percent sign that cmd drops is not a part of an argument.</summary>
        CommandStart = 16,

        /// <summary>A command can start here, so a <c>rem</c> or a <c>::</c> is a comment.</summary>
        Comments = 4,

        /// <summary>
        /// A caret at the end of the line joins the next line without escaping its first character, as it does after a
        /// block and after a redirection.
        /// </summary>
        PlainLineContinuations = 8,
    }

    private void AccumulateInlineTrivia() => AccumulateTrivia(TriviaOptions.None);

    private void AccumulateDelimiterTrivia() => AccumulateTrivia(TriviaOptions.Delimiters);

    private void AccumulateStatementTrivia() => AccumulateTrivia(TriviaOptions.LineBreaks | TriviaOptions.Delimiters | TriviaOptions.CommandStart | TriviaOptions.Comments);

    private void AccumulateCommandPrefixTrivia() => AccumulateTrivia(TriviaOptions.Delimiters | TriviaOptions.CommandStart);

    /// <summary>
    /// Accumulates the trivia in front of a command that an operator or a keyword asks for. Outside a block the line
    /// ends at its line break, so the command has to start on the same line; inside a block cmd keeps reading.
    /// </summary>
    private void AccumulateCommandTrivia() => AccumulateTrivia(TriviaOptions.Delimiters | TriviaOptions.CommandStart | (_blockDepth > 0 ? TriviaOptions.LineBreaks : TriviaOptions.None));

    private void AccumulateTrivia(TriviaOptions options)
    {
        if (_pendingTrivia.Count == 0)
        {
            _pendingTriviaStart = _position;
        }

        while (!IsAtEnd)
        {
            var start = _position;

            // Without a line continuation after them, the delimiters after a redirection are an argument
            var whitespaceOptions = options.HasFlag(TriviaOptions.PlainLineContinuations) && IsTokenDelimiter(Current) && MeasurePlainLineContinuation(_position) > 0
                ? options | TriviaOptions.Delimiters
                : options;
            if (IsWhitespaceTrivia(whitespaceOptions))
            {
                while (!IsAtEnd && IsWhitespaceTrivia(whitespaceOptions))
                {
                    _position++;
                }

                _pendingTrivia.Add(GreenFactory.Trivia(SyntaxKind.WhitespaceTrivia, _text.AsSpan(start, _position - start)));
                continue;
            }

            // A caret immediately before a line break joins two physical lines. When it also escapes a character
            // that matters, such as the `&` of `echo a ^` followed by `& b`, the word parser has to read it instead.
            if (Current == '^'
                && GetLineBreakLength(_position + 1) is var lineBreakLength and > 0
                && (options.HasFlag(TriviaOptions.PlainLineContinuations) || MeasureEscapeSequence(_position) == 1 + lineBreakLength))
            {
                _position += 1 + lineBreakLength;
                _pendingTrivia.Add(GreenFactory.Trivia(SyntaxKind.LineContinuationTrivia, _text.AsSpan(start, _position - start)));
                continue;
            }

            if (options.HasFlag(TriviaOptions.Comments) && TryAccumulateComment())
                continue;

            if (options.HasFlag(TriviaOptions.LineBreaks) && GetLineBreakLength(_position) is var lineBreak and > 0)
            {
                if (_blockLabelState == BlockLabelState.OnLabelLine)
                {
                    _blockLabelState = BlockLabelState.OnNextLine;
                }
                else if (_blockLabelState == BlockLabelState.OnNextLine)
                {
                    AddDiagnostic(new TextSpan(_position, 0), "SHELL0001", MissingCommandAfterLabelMessage);
                    _blockLabelState = BlockLabelState.None;
                }

                _position += lineBreak;
                _pendingTrivia.Add(GreenFactory.Trivia(SyntaxKind.EndOfLineTrivia, _text.AsSpan(start, _position - start)));
                continue;
            }

            break;
        }
    }

    private bool IsWhitespaceTrivia(TriviaOptions options)
    {
        if (IsBlank(Current) || IsIgnoredCarriageReturn(_position))
            return true;

        if (options.HasFlag(TriviaOptions.CommandStart) && IsIgnoredPercent(_position))
            return true;

        return options.HasFlag(TriviaOptions.Delimiters) && IsTokenDelimiter(Current) && !IsAtEqualityOperator();
    }

    /// <summary>
    /// Reads a <c>rem</c> or a <c>::</c> with the rest of its line. A leading <c>@</c> only suppresses echoing, so
    /// <c>@rem</c> is a comment too.
    /// </summary>
    private bool TryAccumulateComment()
    {
        var isAfterBlockLabel = _blockLabelState == BlockLabelState.OnNextLine;
        var length = MeasureComment(_position, allowAt: !isAfterBlockLabel);
        if (length == 0)
            return false;

        var start = _position;
        var commentStart = SkipCommandPrefix(start, allowAt: !isAfterBlockLabel);
        var isRem = MeasureRemKeyword(commentStart) > 0;
        if (!isRem && isAfterBlockLabel)
        {
            // A second `::` in a row in a block no longer hides what follows an operator, so it is only a comment when
            // the line has none
            var previousStopAtCloseParen = _stopAtCloseParen;
            _stopAtCloseParen = true;
            var (end, hasRedirection) = FindCommandEnd(commentStart);
            _stopAtCloseParen = previousStopAtCloseParen;
            if (hasRedirection || (end < _text.Length && GetLineBreakLength(end) == 0))
                return false;

            length = end - start;
        }

        _blockLabelState = !isRem && !isAfterBlockLabel && _blockDepth > 0 ? BlockLabelState.OnLabelLine : BlockLabelState.None;
        _position = start + length;
        _pendingTrivia.Add(GreenFactory.Trivia(isRem ? SyntaxKind.CmdRemCommentTrivia : SyntaxKind.CmdDoubleColonCommentTrivia, _text.AsSpan(start, length)));

        return true;
    }

    /// <summary>
    /// Where the next token's text starts once its leading trivia is counted. It has to be read before the scan that
    /// measures the token, because <see cref="TakeTrivia"/> falls back to the current position when no trivia is
    /// pending, which by then would be the end of the token rather than its start.
    /// </summary>
    private int PendingFullStart => _pendingTrivia.Count == 0 ? _position : _pendingTriviaStart;

    private (GreenNode? Trivia, int FullStart) TakeTrivia()
    {
        if (_pendingTrivia.Count == 0)
            return (null, _position);

        var trivia = GreenFactory.List(CollectionsMarshal.AsSpan(_pendingTrivia));
        var start = _pendingTriviaStart;
        _pendingTrivia.Clear();

        return (trivia, start);
    }

    private ScannedToken CreateToken(SyntaxKind kind, int tokenStart, GreenNode? leadingTrivia, int fullStart, string? valueText = null)
    {
        _position = Math.Clamp(_position, 0, _text.Length);
        tokenStart = Math.Clamp(tokenStart, 0, _position);
        var text = _text[tokenStart.._position];

        return new ScannedToken(kind, text, valueText ?? text, leadingTrivia: leadingTrivia, fullStart: fullStart);
    }

    private ScannedToken ReadToken(SyntaxKind kind, int length)
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position = Math.Min(_position + length, _text.Length);

        return CreateToken(kind, start, trivia, fullStart);
    }

    /// <summary>Reads a token, including the <c>@</c> in front of it, whose value is the token alone.</summary>
    private ScannedToken ReadPrefixedToken(SyntaxKind kind, int prefixLength, int length)
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position = Math.Min(_position + prefixLength + length, _text.Length);

        return CreateToken(kind, start, trivia, fullStart, RemoveCarets(_text[Math.Min(start + prefixLength, _position).._position]));
    }

    private ScannedToken ReadKeyword(int prefixLength, int keywordLength) => ReadPrefixedToken(SyntaxKind.KeywordToken, prefixLength, keywordLength);

    /// <summary>Removes the carets of a word that has no other special character, and what cmd ignores after them.</summary>
    private static string RemoveCarets(string text)
    {
        if (!text.AsSpan().ContainsAny("^\r%"))
            return text;

        var builder = new StringBuilder(text.Length);
        foreach (var value in text)
        {
            if (value is not ('^' or '%' or '\r' or '\n' or EndOfFileCharacter))
            {
                builder.Append(value);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Returns the lowercased run of ASCII letters at <paramref name="position"/> and the length of its text, or
    /// <see langword="null"/> when there is none. The carets are removed before cmd looks for a keyword, so
    /// <c>i^f</c> is an <c>if</c>.
    /// </summary>
    private (string? Word, int Length) ReadLetters(int position)
    {
        var builder = new StringBuilder();
        var scan = position;
        while (true)
        {
            var next = SkipIgnoredCaret(scan);
            if (!char.IsAsciiLetter(At(next)))
                break;

            builder.Append(char.ToLowerInvariant(_text[next]));
            scan = next + 1;
        }

        return (builder.Length == 0 ? null : builder.ToString(), scan - position);
    }

    /// <summary>
    /// Returns the length of the text at <paramref name="position"/> that cmd reads as <paramref name="expected"/>, which
    /// is lowercase, or 0 when it reads something else.
    /// </summary>
    private int MatchText(int position, string expected)
    {
        var scan = position;
        foreach (var value in expected)
        {
            scan = SkipIgnoredCaret(scan);
            if (char.ToLowerInvariant(At(scan)) != value)
                return 0;

            scan++;
        }

        return scan - position;
    }

    /// <summary>Returns the position after a caret, the line break it joins, and the characters that cmd drops.</summary>
    private int SkipIgnoredCaret(int position)
    {
        while (IsIgnoredCarriageReturn(position) || IsIgnoredPercent(position))
        {
            position++;
        }

        if (At(position) == '^')
        {
            position = SkipIgnoredCarriageReturns(position + 1);
            position += GetLineBreakLength(position);
        }

        return position;
    }

    /// <summary>
    /// Returns the command keyword starting <paramref name="offset"/> characters ahead. cmd only recognizes one that
    /// ends its token, so <c>for_each.bat</c> and <c>goto2</c> run programs, while <c>set/a</c>, <c>goto:eof</c>, and
    /// <c>call:sub</c> are the keyword followed by its argument.
    /// </summary>
    private (string? Keyword, int Length) PeekCommandKeyword(int offset)
    {
        var (word, length) = ReadLetters(_position + offset);
        var end = _position + offset + length;
        var next = At(end);
        var isKeyword = word switch
        {
            "if" or "for" => IsTokenEnd(end) || next == '/',
            "goto" or "call" or "set" => IsTokenEnd(end) || next is '/' or ':' or '.' or '\\' or '+' or '[' or ']',
            "else" => IsTokenEnd(end),
            _ => false,
        };

        return isKeyword ? (word, length) : (null, 0);
    }

    /// <summary>
    /// Returns the lowercased word at the current position when it forms a whole token, as <c>in</c>, <c>do</c>,
    /// <c>not</c>, <c>else</c>, and the <c>if</c> operators must. A <c>(</c> does not end the token, but the keywords in
    /// front of a parenthesis are recognized and reported when <paramref name="allowOpenParen"/> is set.
    /// </summary>
    private (string? Word, int Length) PeekClauseKeyword(bool allowOpenParen = false)
    {
        var (word, length) = ReadLetters(_position);
        if (word is null || !IsTokenEnd(_position + length) || (!allowOpenParen && At(_position + length) == '('))
            return (null, 0);

        return (word, length);
    }

    /// <summary>Returns the length of the switch at the current position, a slash and a letter, or 0 when there is none.</summary>
    private int MeasureSwitch()
    {
        var slash = SkipIgnoredCaret(_position);
        if (At(slash) != '/')
            return 0;

        var letter = SkipIgnoredCaret(slash + 1);

        return char.IsAsciiLetter(At(letter)) ? letter + 1 - _position : 0;
    }

    private void ReportOpenParenAfterKeyword(string keyword, int length)
    {
        if (Peek(length) == '(')
        {
            AddDiagnostic(new TextSpan(_position + length, 1), "SHELL0002", $"Unexpected '('; cmd requires a space after '{keyword}'.");
        }
    }

    private ScannedToken ExpectKeyword(string keyword)
    {
        AccumulateDelimiterTrivia();
        var (word, length) = PeekClauseKeyword(allowOpenParen: true);
        if (string.Equals(word, keyword, StringComparison.Ordinal))
        {
            ReportOpenParenAfterKeyword(keyword, length);

            return ReadPrefixedToken(SyntaxKind.KeywordToken, prefixLength: 0, length);
        }

        AddDiagnostic(new TextSpan(_position, 0), "SHELL0012", $"Expected '{keyword}'.");
        var (trivia, fullStart) = TakeTrivia();

        return MissingToken(SyntaxKind.KeywordToken, fullStart, trivia);
    }

    private ScannedToken ExpectCharacter(char expected, SyntaxKind kind)
    {
        AccumulateDelimiterTrivia();
        if (Current == expected)
            return ReadToken(kind, length: 1);

        AddDiagnostic(new TextSpan(_position, 0), "SHELL0012", $"Expected '{expected}'.");
        var (trivia, fullStart) = TakeTrivia();

        return MissingToken(kind, fullStart, trivia);
    }

    private bool TryEnterRecursion(TextSpan span)
    {
        if (_depth >= _options.MaxRecursionDepth)
        {
            AddDiagnostic(span, "SHELL0100", "The script nests constructs more deeply than the configured maximum.");
            return false;
        }

        _depth++;

        return true;
    }

    private ShellSkippedTextSyntax ConsumeRestAsSkippedText()
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position = _text.Length;
        var text = _text[start..];

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([new ScannedToken(SyntaxKind.BadToken, text, text, leadingTrivia: trivia, fullStart: fullStart)]));
    }

    private ShellSkippedTextSyntax ConsumeUnexpectedCharacter()
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position = Math.Min(_position + 1, _text.Length);
        var token = CreateToken(SyntaxKind.BadToken, start, trivia, fullStart);
        AddDiagnostic(token.Span, "SHELL0002", $"Unexpected '{token.Text}'.");

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([token]));
    }

    private static ScannedToken MissingToken(SyntaxKind kind, int position, GreenNode? leadingTrivia = null)
    {
        return new ScannedToken(kind, string.Empty, string.Empty, isMissing: true, leadingTrivia: leadingTrivia, fullStart: position);
    }

    private void AddDiagnostic(TextSpan span, string id, string message)
    {
        // Once one piece is missing, the pieces expected after it are missing at the same position too; reporting the
        // first is enough to explain the rest.
        if (span.Length == 0 && _diagnostics.Count > 0 && _diagnostics[^1].Location.SourceSpan is { Length: 0 } previous && previous.Start == span.Start)
            return;

        _diagnostics.Add(new Diagnostic(id, message, DiagnosticSeverity.Error, new Location(span, _source)));
    }

    /// <summary>
    /// Returns the length of the line break at <paramref name="position"/>, or 0. cmd reads a Ctrl+Z as a line break, and
    /// ignores a carriage return that no line feed follows.
    /// </summary>
    private int GetLineBreakLength(int position) => At(position) switch
    {
        '\n' or EndOfFileCharacter => 1,
        '\r' when At(position + 1) == '\n' => 2,
        _ => 0,
    };

    private bool IsIgnoredCarriageReturn(int position) => At(position) == '\r' && At(position + 1) != '\n';

    /// <summary>Returns whether the character at <paramref name="position"/> is a percent sign that starts no reference, which cmd drops.</summary>
    private bool IsIgnoredPercent(int position) => At(position) == '%' && MeasurePercentReference(position) == 1;

    private int SkipIgnoredCarriageReturns(int position)
    {
        while (IsIgnoredCarriageReturn(position))
        {
            position++;
        }

        return position;
    }

    private char At(int index) => index >= 0 && index < _text.Length ? _text[index] : '\0';

    private int SkipBlanks(int position)
    {
        while (IsBlank(At(position)) || IsIgnoredCarriageReturn(position))
        {
            position++;
        }

        return position;
    }

    private int SkipDelimiters(int position)
    {
        while (IsBlank(At(position)) || IsTokenDelimiter(At(position)) || IsIgnoredCarriageReturn(position))
        {
            position++;
        }

        return position;
    }

    /// <summary>
    /// Returns <see langword="true"/> when a <c>==</c> starts here and the caller asked to stop at one. Only the left
    /// operand of a cmd comparison does: <c>=</c> is an ordinary word character everywhere else, so <c>if a==b</c>
    /// would otherwise read as the single word <c>a==b</c>.
    /// </summary>
    private bool IsAtEqualityOperator() => _stopAtEquality && MeasureEqualityOperator() > 0;

    /// <summary>Returns the length of the <c>==</c> at the current position, whose second character can have a caret.</summary>
    private int MeasureEqualityOperator() => Current == '=' ? MatchText(_position, "==") : 0;

    private bool IsAtEndOfWord() => IsAtEnd || _position >= _wordLimit || IsWordBoundary(_position) || IsAtEqualityOperator();

    /// <summary>
    /// Characters that end a word. <c>(</c> is not among them: it only opens a block at the start of a command, so
    /// <c>echo a(b</c> is a single word. <c>)</c> ends a word only inside a block or a <c>for</c> item list. The handle
    /// of a redirection is not a part of the word before it.
    /// </summary>
    private bool IsWordBoundary(int position)
    {
        var value = At(position);

        return value is '\0' or '&' or '|' or '<' or '>'
            || IsBlank(value)
            || (value == ')' && _stopAtCloseParen)
            || (_wordDelimiters is WordDelimiters.All && value == '=')
            || (_wordDelimiters is not WordDelimiters.None && value is ',' or ';')
            || GetLineBreakLength(position) > 0
            || IsRedirectionHandle(position);
    }

    /// <summary>
    /// Returns whether the token of a keyword ends at <paramref name="position"/>: at a blank or a delimiter, a line
    /// break, an operator, a parenthesis, or the end of the text. A <c>)</c> is an ordinary character outside a block.
    /// </summary>
    private bool IsTokenEnd(int position)
    {
        var value = At(position);

        return position >= _text.Length
            || value is '\0' or '&' or '|' or '<' or '>' or '('
            || (value == ')' && (_stopAtCloseParen || _blockDepth > 0))
            || IsBlank(value)
            || IsTokenDelimiter(value)
            || GetLineBreakLength(position) > 0;
    }

    private static bool IsBlank(char value) => value is ' ' or '\t' or '\v' or '\f';

    private static bool IsTokenDelimiter(char value) => value is ',' or ';' or '=';

    private static bool IsNameCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';
}
