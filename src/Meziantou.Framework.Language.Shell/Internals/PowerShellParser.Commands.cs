using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>PowerShell commands: their names, arguments, and redirections, which are read in command mode.</summary>
internal sealed partial class PowerShellParser
{
    /// <summary>Decides between expression mode and command mode, which is the central ambiguity of PowerShell syntax.</summary>
    private bool IsExpressionStart()
    {
        var current = _lexer.Current;

        // A leading comma builds a one-element array: `,1` and `$a = ,$b`.
        if (current is '(' or '@' or '[' or '{' or ',' || PowerShellLexer.IsQuote(current))
            return true;

        // A `$` that names nothing, as in `$ foo`, is a command word.
        if (current == '$')
            return IsVariableNameStart(_lexer.Peek(1));

        // A number only starts an expression when it is a whole token: `1kb` is a number, but `1abc` and `1[int]` are
        // command names. The number of `1>&1` is part of a word too: only the other streams can be merged.
        if (IsNumberStart(0))
            return GetNumberLength(_lexer.Position) > 0 && !IsAtStreamMerge();

        var next = _lexer.Peek(1);
        if (current == '!')
        {
            // `!$a` and `!1` negate, but `!abc`, `!1a` and `!0x1` are command words.
            return IsNumberStart(1)
                ? GetNumberLength(_lexer.Position + 1) > 0 && !(next == '0' && _lexer.Peek(2) is 'x' or 'X' or 'b' or 'B')
                : !PowerShellLexer.IsNameStart(next) && next != '.';
        }

        var isDash = PowerShellLexer.IsDash(current);
        if (!isDash && current != '+')
            return false;

        // `-1` is a number and `-$a` an expression, but `-1a`, `-.a` and `-=` are command words.
        if (IsNumberStart(1))
            return GetNumberLength(_lexer.Position) > 0;

        if (next is '=' or '.')
            return isDash && next == '.' && IsSpaceOrLineEnd(2);

        // A leading `-not` or `-split` is a unary operator, not the start of a command name such as `-foo`.
        if (isDash && char.IsAsciiLetter(next))
            return IsUnaryWordOperator(PeekWordOperator());

        return true;
    }

    /// <summary>
    /// Returns whether a merging redirection such as <c>2&gt;&amp;1</c> is at the current position. At the start of a
    /// statement it is the name of a command, unlike <c>2&gt;a</c> which redirects the number 2.
    /// </summary>
    private bool IsAtStreamMerge() => _lexer.Current is (>= '1' and <= '6') or '*' && _lexer.Peek(1) == '>' && _lexer.Peek(2) == '&' && _lexer.Peek(3) is '1' or '2';

    /// <summary>Returns whether the character at <paramref name="offset"/> is whitespace, a line break, or the end of the text.</summary>
    private bool IsSpaceOrLineEnd(int offset)
    {
        var index = _lexer.Position + offset;

        return index >= _lexer.Text.Length || _lexer.Text[index] is '\r' or '\n' || PowerShellLexer.IsWhitespace(_lexer.Text[index]);
    }

    /// <summary>Returns whether the word that is being read ends at the current position.</summary>
    private bool IsAtWordEnd() => _lexer.IsAtEnd || PowerShellLexer.IsWordBoundary(_lexer.Current);

    /// <summary>Returns whether the current position, past the trivia, is where a command ends.</summary>
    private bool IsAtCommandEnd() => _lexer.IsAtEnd || PowerShellLexer.IsArgumentBoundary(_lexer.Current);

    // ---- redirections ----

    /// <summary>
    /// Reads the redirection at the current position, which has to be the start of a token: <c>a 2>b</c> redirects, but
    /// <c>a2>b</c> is a word.
    /// </summary>
    /// <param name="redirectedStreams">The streams that the command already redirects, as a set of <see cref="GetStreamFlag"/>.</param>
    /// <param name="redirection">The redirection.</param>
    private bool TryParseRedirection(ref int redirectedStreams, [NotNullWhen(true)] out ShellRedirectionSyntax? redirection)
    {
        redirection = null;
        if (!IsAtRedirection())
            return false;

        var stream = _lexer.Current is '>' or '<' ? '\0' : _lexer.Current;
        ScannedToken ioNumberToken = default;
        if (stream != '\0')
        {
            ioNumberToken = ReadOperatorToken(SyntaxKind.IoNumberToken, length: 1);
        }

        var isInput = _lexer.Current == '<';
        var (kind, length) = (_lexer.Current, _lexer.Peek(1), _lexer.Peek(2)) switch
        {
            ('>', '>', _) => (SyntaxKind.GreaterThanGreaterThanToken, 2),
            ('>', '&', '1') => (SyntaxKind.GreaterThanAmpersandToken, 3),
            ('>', '&', '2') when stream is not ('\0' or '*') => (SyntaxKind.GreaterThanAmpersandToken, 3),
            ('<', _, _) => (SyntaxKind.LessThanToken, 1),
            _ => (SyntaxKind.GreaterThanToken, 1),
        };

        var operatorToken = ReadOperatorToken(kind, length);
        var span = TextSpan.FromBounds(ioNumberToken.IsPresent ? ioNumberToken.Start : operatorToken.Start, operatorToken.End);
        ShellWordSyntax? target = null;
        if (kind == SyntaxKind.GreaterThanAmpersandToken)
        {
            if (operatorToken.Text[^1] != '1' || stream is '\0' or '1')
            {
                AddDiagnostic(span, "SHELL0028", "PowerShell can only redirect the other streams to the success stream, as in '2>&1'.");
            }
        }
        else
        {
            if (isInput)
            {
                AddDiagnostic(span, "SHELL0028", "The '<' operator is reserved for future use.");
            }

            AccumulateInlineTrivia();
            if (IsAtCommandEnd() || IsAtRedirection())
            {
                AddDiagnostic(operatorToken.Span, "SHELL0004", $"Expected a target after '{operatorToken.Text}'.");
            }
            else
            {
                var parts = new List<ShellWordPartSyntax>();
                CheckEndOfParameters();
                CheckSplatting();
                ParseWordElement(parts, expand: true);
                target = new ShellWordSyntax(ParserHelpers.List(parts));
            }
        }

        redirection = new ShellRedirectionSyntax(ioNumberToken, operatorToken, target);
        if (!isInput)
        {
            var streamFlag = GetStreamFlag(stream);
            if ((redirectedStreams & streamFlag) != 0)
            {
                AddDiagnostic(span, "SHELL0028", "The stream is already redirected.");
            }

            redirectedStreams |= streamFlag;
        }

        return true;
    }

    /// <summary>Returns whether a redirection operator starts at the current position. Only the streams 1 to 6 and <c>*</c> can be redirected.</summary>
    private bool IsAtRedirection() => _lexer.Current is '>' or '<' || (_lexer.Current is (>= '1' and <= '6') or '*' && _lexer.Peek(1) == '>');

    /// <summary>Gets the bit of a stream in a set of streams. <c>&gt;</c> alone redirects the stream 1.</summary>
    private static int GetStreamFlag(char stream) => stream switch
    {
        '\0' => 1 << 1,
        '*' => 1,
        _ => 1 << (stream - '0'),
    };

    // ---- commands ----

    private ShellStatementSyntax ParseCommand()
    {
        var elements = new List<ShellSyntaxNode>();
        AccumulateInlineTrivia();

        // The call operator, `& $command args`, and the dot-source operator, which needs no space either: `.'a.ps1'`.
        // Only one of them starts a command, and only then are the variables of the command name replaced.
        var isInvoked = false;
        if ((_lexer.Current == '&' && _lexer.Peek(1) != '&') || IsAtDotSourceOperator())
        {
            isInvoked = true;
            var operatorToken = ReadOperatorToken(_lexer.Current == '&' ? SyntaxKind.AmpersandToken : SyntaxKind.DotToken, length: 1);
            elements.Add(new ShellWordSyntax(GreenFactory.List([new ShellLiteralWordPartSyntax(operatorToken)])));
            AccumulateInlineTrivia();
            if (IsAtCommandEnd())
            {
                AddDiagnostic(operatorToken.Span, "SHELL0001", $"Expected a command after '{operatorToken.Text}'.");
            }
        }

        if (!IsAtCommandEnd())
        {
            var nameParts = new List<ShellWordPartSyntax>();
            var isVerbatim = GetStopParsingTokenLength() > 0;
            CheckSplatting(allowed: true);
            ParseWordElement(nameParts, expand: isInvoked);
            elements.Add(new ShellWordSyntax(ParserHelpers.List(nameParts)));
            ParseCommandElements(elements, isVerbatim);
        }

        if (elements.Count == 0)
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0001", "Expected a command.");

            return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([MissingToken(SyntaxKind.GenericToken)]));
        }

        return new ShellCommandSyntax(ParserHelpers.List(elements));
    }

    /// <summary>Returns whether a <c>.</c> that runs what follows it is at the current position, at the start of a command.</summary>
    private bool IsAtDotSourceOperator()
    {
        if (_lexer.Current != '.')
            return false;

        return _lexer.Position + 1 >= _lexer.Text.Length || IsAfterDotOperator(_lexer.Peek(1)) || PowerShellLexer.IsArgumentBoundary(_lexer.Peek(1));
    }

    /// <summary>Returns whether a <c>.</c> at the start of a word is a word of its own in front of <paramref name="value"/>, as in <c>.$a</c>.</summary>
    private static bool IsAfterDotOperator(char value) => value is '$' or '(' or '{' || PowerShellLexer.IsQuote(value);

    /// <summary>Reads the arguments and the redirections of a command.</summary>
    /// <param name="elements">The list that receives them.</param>
    /// <param name="isVerbatim">Set when the name of the command is the stop-parsing token itself, as in <c>&amp; --% a</c>.</param>
    private void ParseCommandElements(List<ShellSyntaxNode> elements, bool isVerbatim)
    {
        if (isVerbatim)
        {
            if (ReadRestOfLineVerbatim() is { } arguments)
            {
                elements.Add(arguments);
            }

            return;
        }

        // After `--`, a word that starts with a dash is not a parameter.
        var allowsParameters = true;
        var redirectedStreams = 0;
        while (true)
        {
            AccumulateInlineTrivia();
            if (IsAtCommandEnd())
                break;

            if (TryParseRedirection(ref redirectedStreams, out var redirection))
            {
                elements.Add(redirection);
                continue;
            }

            // After the stop-parsing token the rest of the line is passed through verbatim, so nothing in it is a
            // variable or a redirection.
            if (GetStopParsingTokenLength() is var stopParsingLength and > 0)
            {
                var stopParsingParts = new List<ShellWordPartSyntax>();
                if (stopParsingLength == "--%".Length)
                {
                    AddLiteral(stopParsingParts, stopParsingLength);
                }
                else
                {
                    ParseBareWord(stopParsingParts, expand: true);
                }

                elements.Add(new ShellWordSyntax(ParserHelpers.List(stopParsingParts)));
                if (ReadRestOfLineVerbatim() is { } verbatim)
                {
                    elements.Add(verbatim);
                }

                break;
            }

            var isEndOfParameters = IsAtEndOfParameters();
            elements.Add(ParseArgument(allowsParameters));
            allowsParameters &= !isEndOfParameters;
        }
    }

    /// <summary>
    /// Returns the length of the stop-parsing token at the current position, or 0 when there is none. It is a whole word
    /// that starts with an ASCII dash, so <c>--%x</c> and <c>'--%'</c> are ordinary words, but <c>--%,x</c> stops the
    /// parsing. PowerShell looks at the value of the word, so <c>`--%</c> and <c>--"%"</c> stop it too.
    /// </summary>
    private int GetStopParsingTokenLength()
    {
        if (_lexer.Current is not ('-' or '`'))
            return 0;

        const string Value = "--%";
        var text = _lexer.Text;
        var scan = _lexer.Position;
        var matched = 0;
        var inDoubleQuotes = false;
        var inSingleQuotes = false;
        while (scan < text.Length && (inDoubleQuotes || inSingleQuotes || !PowerShellLexer.IsWordBoundary(text[scan])))
        {
            if (!inSingleQuotes && _lexer.GetDoubleQuoteLength(scan) is var quoteLength and > 0)
            {
                inDoubleQuotes = !inDoubleQuotes;
                scan += quoteLength;
                continue;
            }

            if (!inDoubleQuotes && PowerShellLexer.IsSingleQuote(text[scan]))
            {
                inSingleQuotes = !inSingleQuotes;
                scan++;
                continue;
            }

            if (!inSingleQuotes && text[scan] == '`')
            {
                scan++;
            }

            if (matched == Value.Length || scan >= text.Length || text[scan] != Value[matched])
                return 0;

            matched++;
            scan++;
        }

        return matched == Value.Length && !inDoubleQuotes && !inSingleQuotes ? scan - _lexer.Position : 0;
    }

    /// <summary>
    /// Reads the text after the <c>--%</c> stop-parsing token as a single literal word. Like PowerShell, the word ends
    /// at the end of the line, or at a <c>|</c> or a <c>&amp;&amp;</c> outside double quotes: <c>cmd --% $x | more</c>
    /// is a pipeline of two commands. Anything else, a single <c>&amp;</c>, a <c>;</c>, a single quote, or a comment,
    /// is part of the word.
    /// </summary>
    private ShellWordSyntax? ReadRestOfLineVerbatim()
    {
        AccumulateWhitespace();
        var text = _lexer.Text;
        var start = _lexer.Position;
        var end = start;
        var inQuotes = false;
        while (end < text.Length && SourceText.GetLineBreakLength(text, end) == 0)
        {
            var current = text[end];
            if (_lexer.GetDoubleQuoteLength(end) is var quoteLength and > 0)
            {
                inQuotes = !inQuotes;
                end += quoteLength;
                continue;
            }

            if (!inQuotes && (current == '|' || (current == '&' && end + 1 < text.Length && text[end + 1] == '&')))
            {
                break;
            }

            end++;
        }

        // The whitespace before the operator that ends the word is trivia, as it is before any other operator.
        while (end > start && PowerShellLexer.IsWhitespace(text[end - 1]))
        {
            end--;
        }

        return end == start
            ? null
            : new ShellWordSyntax(GreenFactory.List([new ShellLiteralWordPartSyntax(ReadOperatorToken(SyntaxKind.GenericToken, end - start))]));
    }

    // ---- arguments ----

    /// <summary>
    /// Reads one argument: a parameter, with its value after a <c>:</c>, or a value. A comma keeps the argument going,
    /// which is how <c>a,b</c>, <c>a , b</c>, and <c>'a','b'</c> stay one array argument.
    /// </summary>
    /// <param name="allowsParameters">Not set after <c>--</c>, where a parameter is a word, and the value after its <c>:</c> another one.</param>
    private ShellWordSyntax ParseArgument(bool allowsParameters = true)
    {
        var parts = new List<ShellWordPartSyntax>();
        if (GetParameterLength() is var length and > 0)
        {
            var parameter = ReadOperatorToken(SyntaxKind.GenericToken, length);
            parts.Add(new ShellLiteralWordPartSyntax(parameter));
            AccumulateInlineTrivia();
            if (allowsParameters && parameter.Text[^1] == ':')
            {
                // `-Path:` binds the argument that follows it, so it cannot end the command.
                if (IsAtCommandEnd() || IsAtRedirection())
                {
                    AddParameterRequiresArgumentDiagnostic(parameter);
                    if (_lexer.Current != ',')
                        return new ShellWordSyntax(ParserHelpers.List(parts));
                }
                else
                {
                    CheckEndOfParameters();
                    CheckSplatting();
                    ParseWordElement(parts, expand: true);
                }
            }
            else if (_lexer.Current == ',')
            {
                // A parameter name is not a value, so it cannot start an array: `-Path ,a` and `-Path,a` are errors.
                AddParameterRequiresArgumentDiagnostic(parameter);
            }
            else
            {
                return new ShellWordSyntax(ParserHelpers.List(parts));
            }
        }
        else
        {
            if (IsAtEndOfParameters() && _lexer.Peek(2) == ',')
            {
                CheckEndOfParameters();
            }

            CheckSplatting(allowed: true);
            ParseWordElement(parts, expand: true);
        }

        while (true)
        {
            AccumulateInlineTrivia();
            if (_lexer.Current != ',')
                break;

            parts.Add(new ShellLiteralWordPartSyntax(ReadOperatorToken(SyntaxKind.CommaToken, length: 1)));

            // The next element may even start on the following line.
            AccumulateStatementTrivia();
            if (IsAtCommandEnd() || IsAtRedirection())
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected an argument after ','.");
                break;
            }

            CheckEndOfParameters();
            CheckSplatting();
            ParseWordElement(parts, expand: true);
        }

        return new ShellWordSyntax(ParserHelpers.List(parts));
    }

    private void AddParameterRequiresArgumentDiagnostic(ScannedToken parameter)
    {
        AddDiagnostic(new TextSpan(parameter.Span.End, 0), "SHELL0026", $"The parameter '{parameter.Text}' requires an argument.");
    }

    /// <summary>
    /// Returns the length of the parameter at the current position, the <c>:</c> in front of its value included, or 0 when
    /// there is none. The name goes on up to a character that ends it, so <c>-a$b</c> and <c>-a=b</c> are parameters
    /// whose variables and escapes are not read. A quote makes it a plain word, as in <c>-a"b"</c>.
    /// </summary>
    private int GetParameterLength() => ScanParameter(out var hasQuote) is var length && hasQuote ? 0 : length;

    /// <summary>Returns the length of the text in front of the first quote of what looks like a parameter, or 0 when it has no quote.</summary>
    private int GetQuotedParameterLength() => ScanParameter(out var hasQuote) is var length && hasQuote ? length : 0;

    private int ScanParameter(out bool hasQuote)
    {
        hasQuote = false;
        if (!PowerShellLexer.IsDash(_lexer.Current) || !(PowerShellLexer.IsNameStart(_lexer.Peek(1)) || _lexer.Peek(1) == '?'))
            return 0;

        var text = _lexer.Text;
        var scan = _lexer.Position + 1;
        while (scan < text.Length && !PowerShellLexer.IsWordBoundary(text[scan]) && text[scan] is not '.' and not '[')
        {
            if (PowerShellLexer.IsQuote(text[scan]))
            {
                hasQuote = true;
                break;
            }

            scan++;
            if (text[scan - 1] == ':')
                break;
        }

        return scan - _lexer.Position;
    }

    /// <summary>Reports the <c>--</c> that ends the parameters of a command where only a value can stand.</summary>
    private void CheckEndOfParameters()
    {
        if (IsAtEndOfParameters())
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 2), "SHELL0002", "Unexpected token '--'.");
        }
    }

    private bool IsAtEndOfParameters() =>
        PowerShellLexer.IsDash(_lexer.Current) && PowerShellLexer.IsDash(_lexer.Peek(1))
        && (_lexer.Position + 2 >= _lexer.Text.Length || PowerShellLexer.IsWordBoundary(_lexer.Peek(2)));

    /// <summary>
    /// Reports a splatted variable that is not an argument of its own, as in <c>@a.b</c>, <c>@a, 1</c>, or
    /// <c>-x:@a</c>.
    /// </summary>
    private void CheckSplatting(bool allowed = false)
    {
        if (_lexer.Current != '@' || GetSplattedVariableEnd() is not (> 0 and var end))
            return;

        if (allowed)
        {
            if (end >= _lexer.Text.Length || _lexer.Text[end] is not ('.' or '[' or ':'))
            {
                var next = _lexer.SkipTrivia(end, includeLineBreaks: false);
                if (next >= _lexer.Text.Length || _lexer.Text[next] != ',')
                    return;
            }
        }

        AddDiagnostic(TextSpan.FromBounds(_lexer.Position, end), "SHELL0002", "A splatted variable can only be used as an argument of its own.");
    }

    /// <summary>
    /// Returns the end of the splatted variable at the current position, or -1 when the <c>@</c> starts something else. In
    /// <c>@a/b</c>, it is the first character of a word.
    /// </summary>
    private int GetSplattedVariableEnd()
    {
        var start = _lexer.Position + 1;
        var end = ScanVariableName(start);
        if (end == start)
            return -1;

        return end >= _lexer.Text.Length || PowerShellLexer.IsWordBoundary(_lexer.Text[end]) || (_lexer.Peek(1) is not ('$' or '?' or '^') && (_lexer.Text[end] is '.' or '[' or ':' || IsEqualsAfterVariable(end))) ? end : -1;
    }

    /// <summary>
    /// Returns whether an <c>=</c> at <paramref name="index"/> ends the variable in front of it. In PowerShell 7,
    /// <c>x $a=b</c> passes two arguments, while Windows PowerShell passes a single one.
    /// </summary>
    private bool IsEqualsAfterVariable(int index) => IsPowerShellCore && index < _lexer.Text.Length && _lexer.Text[index] == '=';

    /// <summary>
    /// Reads one element of an argument, a command name, or a redirection target. An element that starts with a value ends
    /// with it: <c>Write-Output 'a'b</c> passes two arguments, while <c>Write-Output a'b'c</c> passes the single argument
    /// <c>abc</c>. It may go on with member access, indexing, or a method call, as in
    /// <c>Write-Host $item.Name.ToUpper()</c> or <c>Join-Path (Get-Location).Path x</c>.
    /// </summary>
    /// <param name="parts">The list that receives the parts of the element.</param>
    /// <param name="expand">
    /// Not set for a command name that no operator runs. Its quotes are removed, but its variables are plain text:
    /// <c>a$b</c> runs a command named <c>a$b</c>.
    /// </param>
    private void ParseWordElement(List<ShellWordPartSyntax> parts, bool expand)
    {
        var current = _lexer.Current;
        var next = _lexer.Peek(1);
        if (PowerShellLexer.IsSingleQuote(current))
        {
            var (trivia, fullStart) = TakeTrivia();
            var quoted = ParseVerbatimString(trivia, fullStart);
            parts.Add(GetMemberAccessOperatorLength(argumentMode: true) > 0 || GetIndexOperatorLength() > 0
                ? new ShellEmbeddedExpressionSyntax(ParsePostfixOperators(CreateStringLiteral(quoted, trivia, fullStart), argumentMode: true))
                : quoted);

            return;
        }

        if (current is '(' or '{' || PowerShellLexer.IsDoubleQuote(current) || (current is '$' or '@' && next == '(') || (current == '@' && (next == '{' || PowerShellLexer.IsQuote(next))))
        {
            parts.Add(new ShellEmbeddedExpressionSyntax(ParsePostfixOperators(ParsePrimaryExpression(), argumentMode: true)));

            return;
        }

        switch (current)
        {
            // `$?`, `$$` and `$^` have no members: `$?.a` is a word made of the variable and `.a`.
            case '$' when IsVariableNameStart(next) && next is not ('?' or '$' or '^'):
                var variable = ParseVariableExpression();
                if (_lexer.Current is '.' or '[' || (_lexer.Current == ':' && _lexer.Peek(1) == ':' && next != '{'))
                {
                    parts.Add(new ShellEmbeddedExpressionSyntax(ParsePostfixOperators(variable, argumentMode: true)));

                    return;
                }

                parts.Add(new ShellEmbeddedExpressionSyntax(variable));
                if (next != '{' && IsEqualsAfterVariable(_lexer.Position))
                    return;

                break;

            case '@' when GetSplattedVariableEnd() > 0:
                parts.Add(new ShellEmbeddedExpressionSyntax(ParsePostfixOperators(ParseVariableExpression(), argumentMode: true)));

                return;

            case '@' when !PowerShellLexer.IsNameCharacter(next) && next is not ('$' or '?' or '^' or ':'):
                AddDiagnostic(new TextSpan(_lexer.Position, 1), "SHELL0002", "Unexpected '@'.");
                AddLiteral(parts, length: 1);

                return;

            case (>= '1' and <= '6') or '*' when IsAtStreamMerge():
                AddLiteral(parts, length: 4);

                return;

            case (>= '1' and <= '6') or '*' when next == '>':
                AddLiteral(parts, _lexer.Peek(2) == '>' ? 3 : 2);

                return;

            // These are always tokens of their own.
            case ']':
            case '.' when IsAfterDotOperator(next):
            case '<':
            case '>':
                AddLiteral(parts, current == '>' && next == '>' ? 2 : 1);

                return;
        }

        // The character after what looks like a label is plain text, even when it is a quote: `:a" ; b` is the word `:a"`
        // and a second command.
        if (current == ':' && PowerShellLexer.IsNameStart(next))
        {
            var labelLength = 2;
            while (PowerShellLexer.IsNameCharacter(_lexer.Peek(labelLength)))
            {
                labelLength++;
            }

            if (_lexer.Peek(labelLength) is '`' or '$' || PowerShellLexer.IsQuote(_lexer.Peek(labelLength)))
            {
                AddLiteral(parts, labelLength + 1);
            }
        }

        // What looks like a parameter is plain text up to its quote, backticks included: `-a`" b"` is `-a` and a backtick,
        // followed by a string.
        if (current != '$' && GetQuotedParameterLength() is var quotedLength and > 0)
        {
            AddLiteral(parts, quotedLength);
        }

        // The name of a parameter keeps its rules wherever it stands, so the value of `-a:-b:c` is `-b:`.
        if (current != '$' && GetParameterLength() is var length and > 0)
        {
            AddLiteral(parts, length);

            return;
        }

        ParseBareWord(parts, expand);
    }

    private void AddLiteral(List<ShellWordPartSyntax> parts, int length) => parts.Add(new ShellLiteralWordPartSyntax(ReadOperatorToken(SyntaxKind.GenericToken, length)));

    /// <summary>Reads the rest of a word that did not start with a value: literal text mixed with quoting, variables, and sub-expressions.</summary>
    private void ParseBareWord(List<ShellWordPartSyntax> parts, bool expand)
    {
        while (!IsAtWordEnd())
        {
            var current = _lexer.Current;
            if (current == '`')
            {
                if (parts.Count == 0 && _lexer.Position + 1 == _lexer.Text.Length)
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 1), "SHELL0030", "Expected a character after the backtick.");
                }

                var (trivia, fullStart) = TakeTrivia();
                parts.Add(ParseEscapeSequence(trivia, fullStart));
            }
            else if (PowerShellLexer.IsSingleQuote(current))
            {
                var (trivia, fullStart) = TakeTrivia();
                parts.Add(ParseVerbatimString(trivia, fullStart));
            }
            else if (PowerShellLexer.IsDoubleQuote(current))
            {
                var expandable = ParseExpandableString(expand);
                parts.Add(expand || GetConstantValue(expandable) is not null
                    ? new ShellEmbeddedExpressionSyntax(expandable)
                    : CreateLiteralPart(expandable, GetUnexpandedValue(expandable)));
            }
            else if (!expand && GetUnexpandedSubExpressionLength() is var length and > 0)
            {
                AddLiteral(parts, length);
            }
            else if (current == '$' && IsVariableNameStart(_lexer.Peek(1)))
            {
                ShellExpressionSyntax expression = _lexer.Peek(1) == '(' ? ParseSubExpressionInString(isHereString: false) : ParseVariableExpression();
                parts.Add(expand ? new ShellEmbeddedExpressionSyntax(expression) : CreateLiteralPart(expression, expression.ToString()));
            }
            else
            {
                // `@` only splats or opens `@( )` at the start of an argument, and a `$` that names nothing is literal
                // text: `Write-Output $` passes a single dollar sign.
                var scan = _lexer.Position + 1;
                while (scan < _lexer.Text.Length && _lexer.Text[scan] is not '`' and not '$' && !PowerShellLexer.IsQuote(_lexer.Text[scan]) && !PowerShellLexer.IsWordBoundary(_lexer.Text[scan]))
                {
                    scan++;
                }

                AddLiteral(parts, scan - _lexer.Position);
            }
        }
    }

    /// <summary>
    /// Returns the length of the <c>$( )</c> at the current position of a word whose variables are not replaced, or 0. Its
    /// code does not run and does not have to be valid: only its parentheses count.
    /// </summary>
    private int GetUnexpandedSubExpressionLength()
    {
        if (_lexer.Current != '$' || _lexer.Peek(1) != '(')
            return 0;

        var end = _lexer.GetClosingParenthesis(_lexer.Position + 1);

        return end < 0 ? 0 : end + 1 - _lexer.Position;
    }

    /// <summary>Replaces an expression by a literal with the same text.</summary>
    private static ShellLiteralWordPartSyntax CreateLiteralPart(ShellExpressionSyntax expression, string value)
    {
        return new ShellLiteralWordPartSyntax(new ScannedToken(SyntaxKind.GenericToken, expression.ToString(), value, leadingTrivia: GetLeadingTrivia(expression)));
    }

    /// <summary>
    /// Reads a word where only one value can stand, such as the pattern of a <c>switch</c> clause. It is read like an
    /// argument, so <c>[int]</c> and <c>-1</c> are text, but a value made of a single piece is the expression itself.
    /// </summary>
    /// <param name="wordAsLiteral">Set to return a bare word as a literal expression rather than as a word.</param>
    private ShellSyntaxNode ParseSingleValue(bool wordAsLiteral = false)
    {
        if (GetNumberLength(_lexer.Position) is var length and > 0 && IsNumberStart(0)
            && (_lexer.Position + length >= _lexer.Text.Length || PowerShellLexer.IsWordBoundary(_lexer.Text[_lexer.Position + length])))
        {
            return ParseNumberLiteral(length);
        }

        CheckSplatting();
        var parts = new List<ShellWordPartSyntax>();
        ParseWordElement(parts, expand: true);
        if (parts is [ShellEmbeddedExpressionSyntax embedded])
            return (ShellSyntaxNode)embedded.GetSlot(0)!;

        if (parts is [ShellQuotedStringSyntax quoted])
            return CreateStringLiteral(quoted, GetLeadingTrivia(quoted), fullStart: 0);

        return wordAsLiteral && parts is [ShellLiteralWordPartSyntax literal]
            ? new PowerShellLiteralExpressionSyntax(SyntaxKind.PowerShellBareWord, literal.GetSlot(0)!)
            : new ShellWordSyntax(ParserHelpers.List(parts));
    }
}
