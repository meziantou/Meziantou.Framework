using System.Buffers;
using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>
/// The two expression grammars the POSIX family has: arithmetic, used by <c>$(( ))</c> and <c>(( ))</c>, and the
/// conditional used by <c>[[ ]]</c>.
/// </summary>
/// <remarks>
/// Both entry points parse the text between the delimiters and check that the whole of it was consumed. Anything
/// left over means the grammar did not fit, and the caller falls back to keeping the text verbatim, so a construct
/// this file does not understand still round-trips.
/// </remarks>
internal sealed partial class PosixParser
{
    /// <summary>Binary arithmetic operators, longest first so that <c>&lt;&lt;=</c> wins over <c>&lt;&lt;</c> and <c>&lt;</c>.</summary>
    private static readonly (string Text, int Precedence, bool RightAssociative)[] ArithmeticOperators =
    [
        ("<<=", 1, true), (">>=", 1, true),
        ("+=", 1, true), ("-=", 1, true), ("*=", 1, true), ("/=", 1, true), ("%=", 1, true),
        ("&=", 1, true), ("^=", 1, true), ("|=", 1, true),
        ("||", 3, false), ("&&", 4, false),
        ("==", 8, false), ("!=", 8, false),
        ("<<", 10, false), (">>", 10, false),
        ("<=", 9, false), (">=", 9, false),
        ("**", 13, true),
        ("=", 1, true),
        ("|", 5, false), ("^", 6, false), ("&", 7, false),
        ("<", 9, false), (">", 9, false),
        ("+", 11, false), ("-", 11, false),
        ("*", 12, false), ("/", 12, false), ("%", 12, false),
        (",", 0, false),
    ];

    private const int TernaryPrecedence = 2;

    /// <summary>
    /// Set when the grammar does not fit, for instance an operator with nothing to operate on. The partial tree is
    /// then thrown away and the caller keeps the text verbatim, so a half-built node never reaches the tree.
    /// </summary>
    private bool _expressionFailed;

    /// <summary>Where <see cref="_expressionFailed"/> was first set.</summary>
    private int _expressionFailurePosition;

    /// <summary>Whether an expression was abandoned because it is nested too deeply.</summary>
    private bool _expressionExceedsDepth;

    /// <summary>Where the text of the arithmetic expression being read ends.</summary>
    private int _arithmeticEnd;

    /// <summary>Unary tests in a conditional expression, such as <c>-f</c> in <c>[[ -f path ]]</c>.</summary>
    private static readonly string[] ConditionalUnaryOperators =
    [
        "-a", "-b", "-c", "-d", "-e", "-f", "-g", "-h", "-k", "-p", "-r", "-s", "-t", "-u", "-w", "-x",
        "-G", "-L", "-N", "-O", "-S", "-R", "-o", "-v", "-z", "-n",
    ];

    /// <summary>The characters of a condition code of zsh, such as <c>-prefix</c>, after its dash.</summary>
    private static readonly SearchValues<char> ConditionCodeCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

    /// <summary>Comparisons in a conditional expression. Longest first so <c>==</c> wins over <c>=</c>.</summary>
    private static readonly string[] ConditionalBinaryOperators =
    [
        "==", "!=", "=~", "<=", ">=", "=", "<", ">",
        "-eq", "-ne", "-lt", "-le", "-gt", "-ge", "-nt", "-ot", "-ef",
    ];

    // ---- entry points ----

    /// <summary>
    /// Reads the text up to <paramref name="end"/> as an arithmetic expression, or keeps it as it is when the grammar does not
    /// fit.
    /// </summary>
    private ShellExpressionSyntax ParseArithmeticExpression(ScannedToken openToken, int end)
        => ParseArithmeticText(openToken, end, () => ParseArithmetic(minimumPrecedence: 0));

    /// <summary>Runs <paramref name="parse"/> on the text up to <paramref name="end"/>, or keeps the text as it is.</summary>
    /// <param name="openToken">The token in front of the text.</param>
    /// <param name="end">Where the text ends.</param>
    /// <param name="parse">Reads the text.</param>
    /// <param name="getError">Returns what makes the shell reject the script, once <paramref name="parse"/> failed.</param>
    private ShellExpressionSyntax ParseArithmeticText(ScannedToken openToken, int end, Func<ShellExpressionSyntax> parse, Func<string?>? getError = null)
    {
        var start = _lexer.Position;
        var enclosingEnd = _arithmeticEnd;
        _arithmeticEnd = end;
        var expression = TryParseDelimited(parse, () => _lexer.Position == end, out _, out var exceedsDepth);
        _arithmeticEnd = enclosingEnd;
        if (expression is not null)
            return expression;

        var text = _lexer.Text.AsSpan(start, Math.Max(0, end - start));
        if (exceedsDepth)
        {
            ReportTooDeep(openToken.Span);
        }
        else if (end < _lexer.Text.Length && getError?.Invoke() is { } error)
        {
            AddDiagnostic(_lexer.GetSourceSpan(start, text.Length), "SHELL0016", error);
        }
        else if (!IsZsh && end < _lexer.Text.Length && !text.IsWhiteSpace() && text.IndexOfAny('$', '`') < 0)
        {
            // An expansion could produce what is missing, so only a text that holds none is wrong for sure.
            AddDiagnostic(_lexer.GetSourceSpan(start, text.Length), "SHELL0016", "The text is not an arithmetic expression.", DiagnosticSeverity.Warning);
        }

        return ReadRawExpression(end, TextMode.Arithmetic);
    }

    /// <summary>
    /// Reads the header of a C-style loop, <c>(( i = 0; i &lt; 10; i++ ))</c>, as its three expressions, any of which can be
    /// missing, with a <c>;</c> operator between them.
    /// </summary>
    private ShellExpressionSyntax ParseLoopHeader(ScannedToken openToken, int end)
    {
        var hasThreeSections = true;

        return ParseArithmeticText(openToken, end, () =>
        {
            var expression = ParseSection(end);
            for (var index = 0; index < 2; index++)
            {
                if (_lexer.Current != ';' || _lexer.Position >= end)
                {
                    hasThreeSections = _lexer.Position < end;
                    MarkExpressionFailed();
                    break;
                }

                var semicolonToken = ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1);
                expression = new ShellBinaryExpressionSyntax(expression, semicolonToken, ParseSection(end));
            }

            hasThreeSections &= _lexer.Current != ';' || _lexer.Position >= end;

            return expression;
        }, () => hasThreeSections ? null : "The header of the loop needs three expressions, separated by ';'.");

        ShellExpressionSyntax ParseSection(int end)
        {
            AccumulateArithmeticTrivia();
            var expression = _lexer.Current == ';' || _lexer.Position >= end
                ? new ShellOperandExpressionSyntax(new ShellWordSyntax(null))
                : ParseArithmetic(minimumPrecedence: 0);
            AccumulateArithmeticTrivia();

            return expression;
        }
    }

    /// <summary>Parses a conditional expression up to the <c>]]</c> that closes it, or returns null.</summary>
    /// <param name="failurePosition">When the grammar does not fit, the position where it stopped fitting.</param>
    /// <param name="exceedsDepth">Whether the expression is nested too deeply.</param>
    private ShellExpressionSyntax? TryParseConditionalExpression(out int failurePosition, out bool exceedsDepth)
        => TryParseDelimited(ParseConditionalOr, () => IsAtConditionalEnd(_lexer.Position), out failurePosition, out exceedsDepth);

    private void ReportTooDeep(TextSpan span) => AddDiagnostic(span, "SHELL0100", "The script nests constructs more deeply than the configured maximum.");

    /// <summary>Records that the grammar does not fit, and where; the first failure is the one worth reporting.</summary>
    private void MarkExpressionFailed() => MarkExpressionFailed(_lexer.Position);

    private void MarkExpressionFailed(int position)
    {
        if (!_expressionFailed)
        {
            _expressionFailurePosition = position;
        }

        _expressionFailed = true;
    }

    /// <summary>
    /// Runs <paramref name="parse"/> and keeps the result only if it stopped where <paramref name="isAtEnd"/> says the
    /// expression ends. On anything else the lexer, the pending trivia, and the diagnostics are rolled back to where they
    /// were.
    /// </summary>
    private ShellExpressionSyntax? TryParseDelimited(Func<ShellExpressionSyntax> parse, Func<bool> isAtEnd, out int failurePosition, out bool exceedsDepth)
    {
        var state = BeginTentativeParse();
        foreach (var trivia in state.Trivia)
        {
            _pendingTrivia.Add(trivia);
        }

        // A nested `$(( ))` runs this same method, so the outer attempt's flag has to survive the inner one.
        var enclosing = (_expressionFailed, _expressionFailurePosition, _expressionExceedsDepth, _patternDepth);
        (_expressionFailed, _expressionExceedsDepth, _patternDepth) = (false, false, _patternDepth + 1);
        var expression = parse();
        AccumulateArithmeticTrivia();

        // Trailing trivia belongs to the closing delimiter, so only real text left over is a failure.
        var succeeded = !_expressionFailed && isAtEnd();
        failurePosition = _expressionFailed ? _expressionFailurePosition : _lexer.Position;
        exceedsDepth = _expressionExceedsDepth;
        (_expressionFailed, _expressionFailurePosition, _expressionExceedsDepth, _patternDepth) = enclosing;

        if (succeeded)
        {
            Commit();

            return expression;
        }

        RollBack(state);

        return null;
    }

    /// <summary>
    /// Bounds the recursive descent of both expression grammars. Nesting past the limit marks the parse as failed,
    /// so the caller keeps the text verbatim instead of the stack running out.
    /// </summary>
    private bool TryEnterExpressionRecursion()
    {
        if (_depth >= _options.MaxRecursionDepth)
        {
            MarkExpressionFailed();
            _expressionExceedsDepth = true;

            return false;
        }

        _depth++;

        return true;
    }

    /// <summary>A zero-width placeholder for an abandoned subtree; the whole parse is discarded anyway.</summary>
    private static ShellRawExpressionSyntax AbandonedExpression() =>
        new ShellRawExpressionSyntax(new ScannedToken(SyntaxKind.BareTextToken, string.Empty, string.Empty), textParts: null);

    private ShellExpressionSyntax ParseArithmetic(int minimumPrecedence)
    {
        if (!TryEnterExpressionRecursion())
            return AbandonedExpression();

        try
        {
            return ParseArithmeticCore(minimumPrecedence);
        }
        finally
        {
            _depth--;
        }
    }

    private ShellExpressionSyntax ParseArithmeticUnary()
    {
        if (!TryEnterExpressionRecursion())
            return AbandonedExpression();

        try
        {
            return ParseArithmeticUnaryCore();
        }
        finally
        {
            _depth--;
        }
    }

    private ShellExpressionSyntax ParseConditionalOr()
    {
        if (!TryEnterExpressionRecursion())
            return AbandonedExpression();

        try
        {
            return ParseConditionalOrCore();
        }
        finally
        {
            _depth--;
        }
    }

    private ShellExpressionSyntax ParseConditionalUnary()
    {
        if (!TryEnterExpressionRecursion())
            return AbandonedExpression();

        try
        {
            return ParseConditionalUnaryCore();
        }
        finally
        {
            _depth--;
        }
    }

    // ---- arithmetic ----

    private ShellExpressionSyntax ParseArithmeticCore(int minimumPrecedence)
    {
        var left = ParseArithmeticUnary();

        while (true)
        {
            AccumulateArithmeticTrivia();

            if (_lexer.Current == '?' && TernaryPrecedence >= minimumPrecedence)
            {
                var questionToken = ReadOperatorToken(SyntaxKind.QuestionToken, length: 1);
                var whenTrue = ParseArithmetic(0);
                AccumulateArithmeticTrivia();
                if (_lexer.Current != ':')
                {
                    MarkExpressionFailed();

                    return left;
                }

                var colonToken = ReadOperatorToken(SyntaxKind.ColonToken, length: 1);
                left = new ShellConditionalExpressionSyntax(left, questionToken, whenTrue, colonToken, ParseArithmetic(TernaryPrecedence));
                continue;
            }

            var op = PeekArithmeticOperator();
            if (op is null || op.Value.Precedence < minimumPrecedence)
                break;

            var operatorToken = ReadOperatorToken(SyntaxKind.OperatorToken, op.Value.Text.Length);
            var next = op.Value.RightAssociative ? op.Value.Precedence : op.Value.Precedence + 1;
            left = new ShellBinaryExpressionSyntax(left, operatorToken, ParseArithmetic(next));
        }

        return left;
    }

    private (string Text, int Precedence, bool RightAssociative)? PeekArithmeticOperator()
    {
        foreach (var candidate in ArithmeticOperators)
        {
            if (!_lexer.Matches(_lexer.Position, candidate.Text))
                continue;

            // Exponentiation is a bash and zsh extension; in sh the text is not arithmetic this grammar fits.
            if (candidate.Text == "**" && !_options.Dialect.HasFeature(ShellDialectFeatures.ArithmeticExponentiation))
                return null;

            // `=` is assignment, but `==` is equality; the table is ordered so the longer one is seen first.
            return candidate;
        }

        return null;
    }

    private ShellExpressionSyntax ParseArithmeticUnaryCore()
    {
        AccumulateArithmeticTrivia();

        foreach (var prefix in new[] { "++", "--" })
        {
            if (_lexer.Matches(_lexer.Position, prefix))
            {
                var token = ReadOperatorToken(SyntaxKind.OperatorToken, prefix.Length);

                return new ShellUnaryExpressionSyntax(SyntaxKind.PrefixUnaryExpression, token, ParseArithmeticUnary(), postfixOperatorToken: null);
            }
        }

        if (_lexer.Current is '!' or '~' or '+' or '-')
        {
            var token = ReadOperatorToken(SyntaxKind.OperatorToken, length: 1);

            return new ShellUnaryExpressionSyntax(SyntaxKind.PrefixUnaryExpression, token, ParseArithmeticUnary(), postfixOperatorToken: null);
        }

        return ParseArithmeticPostfix();
    }

    private ShellExpressionSyntax ParseArithmeticPostfix()
    {
        var operand = ParseArithmeticPrimary();

        // A number cannot be incremented, so `1--1` is `1 - -1`.
        if (IsNumber(operand))
            return operand;

        AccumulateArithmeticTrivia();
        foreach (var postfix in new[] { "++", "--" })
        {
            if (_lexer.Matches(_lexer.Position, postfix))
            {
                var token = ReadOperatorToken(SyntaxKind.OperatorToken, postfix.Length);

                return new ShellUnaryExpressionSyntax(SyntaxKind.PostfixUnaryExpression, prefixOperatorToken: null, operand, token);
            }
        }

        return operand;
    }

    private static bool IsNumber(ShellExpressionSyntax operand)
        => operand is ShellOperandExpressionSyntax && operand.GetSlot(0) is ShellWordSyntax word && word.WordValue() is [>= '0' and <= '9', ..];

    private ShellExpressionSyntax ParseArithmeticPrimary()
    {
        AccumulateArithmeticTrivia();

        if (_lexer.Current == '(')
        {
            var openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
            var inner = ParseArithmetic(0);
            AccumulateArithmeticTrivia();
            if (_lexer.Current != ')')
            {
                MarkExpressionFailed();

                return inner;
            }

            var closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);

            return new ShellGroupedExpressionSyntax(openParenToken, inner, closeParenToken);
        }

        var start = _lexer.Position;
        var operand = ParseArithmeticOperand();
        if (!IsZsh && operand.PartCount() == 1 && IsInvalidArithmeticNumber(operand.WordValue(), isBash: IsBash))
        {
            AddDiagnostic(_lexer.GetSourceSpan(start, _lexer.Position - start), "SHELL0016", "The number is not valid in its base.", DiagnosticSeverity.Warning);
        }

        if (operand.PartCount() == 0)
        {
            // An operator with nothing to operate on: the text is not arithmetic.
            MarkExpressionFailed();
        }

        return new ShellOperandExpressionSyntax(operand);
    }

    /// <summary>
    /// Returns whether <paramref name="text"/> is a number that the shell refuses when it runs the expression. bash reads a
    /// decimal number, an octal one after a <c>0</c>, a hexadecimal one after <c>0x</c>, and the digits of any base up to 64
    /// as <c>base#digits</c>. The other shells only have the first three.
    /// </summary>
    private static bool IsInvalidArithmeticNumber(string? text, bool isBash)
    {
        if (text is not [>= '0' and <= '9', ..])
            return false;

        var numberBase = 10;
        var hasBase = false;
        var index = 0;
        if (text is ['0', ..])
        {
            hasBase = true;
            (numberBase, index) = text is ['0', 'x' or 'X', ..] ? (16, 2) : (8, 1);
        }
        else if (!isBash)
        {
            return false;
        }

        var value = 0;
        for (; index < text.Length; index++)
        {
            if (text[index] == '#')
            {
                if (hasBase || value is < 2 or > 64 || index + 1 >= text.Length || GetDigit(text[index + 1], numberBase: 64) < 0)
                    return true;

                (numberBase, hasBase, value) = (value, true, 0);
                continue;
            }

            // Another character is not in the number, and not in an operator either: the expression has another problem
            var digit = GetDigit(text[index], numberBase);
            if (digit < 0)
                return false;

            if (digit >= numberBase)
                return true;

            // Only the value of a base matters, and the largest one is 64
            value = Math.Min((value * numberBase) + digit, 1000);
        }

        return false;

        static int GetDigit(char value, int numberBase) => value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'a' and <= 'z' => value - 'a' + 10,
            >= 'A' and <= 'Z' => value - 'A' + (numberBase <= 36 ? 10 : 36),
            '@' => 62,
            '_' => 63,
            _ => -1,
        };
    }

    /// <summary>
    /// Reads one arithmetic operand. A bare name is a variable in arithmetic, so the run stops at any operator
    /// character rather than at the usual word boundaries. A subscript is an expression of its own, as in
    /// <c>a[i + 1]</c>, so the ones it holds do not end the operand.
    /// </summary>
    private ShellWordSyntax ParseArithmeticOperand()
    {
        var parts = new List<ShellWordPartSyntax>();
        var subscriptEnd = -1;

        while (!IsAtArithmeticOperandEnd(subscriptEnd))
        {
            var (trivia, fullStart) = parts.Count == 0 ? TakeTrivia() : (null, _lexer.Position);
            parts.Add(_lexer.Current switch
            {
                '$' => ParseDollarPart(trivia, fullStart),
                '\'' => ParseSingleQuotedString(trivia, fullStart, isExpanded: true),
                '"' => ParseDoubleQuotedString(trivia, fullStart),
                '`' => ParseBackquoteSubstitution(trivia, fullStart),
                '\\' when _lexer.GetLineContinuationLength(_lexer.Position) == 0 => ParseEscapeSequence(trivia, fullStart, inDoubleQuotes: true),
                _ => ParseArithmeticLiteralRun(trivia, ref subscriptEnd),
            });
        }

        return new ShellWordSyntax(ParserHelpers.List(parts));
    }

    private ShellLiteralWordPartSyntax ParseArithmeticLiteralRun(GreenNode? leadingTrivia, ref int subscriptEnd)
    {
        var start = _lexer.Position;
        while (!IsAtArithmeticOperandEnd(subscriptEnd) && _lexer.Current is not '$' and not '\'' and not '"' and not '`')
        {
            if (_lexer.Current == '\\')
            {
                var next = _lexer.SkipLineContinuations(_lexer.Position);
                if (next == _lexer.Position)
                    break;

                _lexer.Position = next;
                continue;
            }

            if (_lexer.Current == '[' && _lexer.Position >= subscriptEnd)
            {
                subscriptEnd = FindSubscriptEnd(_lexer.Position, allowsBlanks: true);
                if (subscriptEnd < 0 || subscriptEnd > _arithmeticEnd)
                {
                    // Nothing after it can be read, so do not look for the end of each of the next ones either.
                    MarkExpressionFailed();
                    subscriptEnd = _arithmeticEnd;
                }
            }

            _lexer.Position++;
        }

        return new ShellLiteralWordPartSyntax(CreateTokenWithoutLineContinuations(SyntaxKind.BareTextToken, start, leadingTrivia));
    }

    private bool IsAtArithmeticOperandEnd(int subscriptEnd)
        => _lexer.Position >= _arithmeticEnd || (_lexer.Position >= subscriptEnd && IsArithmeticOperandBoundary(_lexer.Current));

    private static bool IsArithmeticOperandBoundary(char value) =>
        value is ' ' or '\t' or '\r' or '\n' or '\0' or ';'
            or '+' or '-' or '*' or '/' or '%' or '=' or '!' or '~' or '<' or '>' or '&' or '|' or '^'
            or '?' or ':' or ',' or '(' or ')';

    // ---- conditional ----

    private ShellExpressionSyntax ParseConditionalOrCore()
    {
        var left = ParseConditionalAnd();

        while (true)
        {
            AccumulateStatementTrivia();
            if (!_lexer.Matches(_lexer.Position, "||"))
                break;

            var operatorToken = ReadOperatorToken(SyntaxKind.PipePipeToken, length: 2);
            left = new ShellBinaryExpressionSyntax(left, operatorToken, ParseConditionalAnd());
        }

        return left;
    }

    private ShellExpressionSyntax ParseConditionalAnd()
    {
        var left = ParseConditionalUnary();

        while (true)
        {
            AccumulateStatementTrivia();
            if (!_lexer.Matches(_lexer.Position, "&&"))
                break;

            var operatorToken = ReadOperatorToken(SyntaxKind.AmpersandAmpersandToken, length: 2);
            left = new ShellBinaryExpressionSyntax(left, operatorToken, ParseConditionalUnary());
        }

        return left;
    }

    private ShellExpressionSyntax ParseConditionalUnaryCore()
    {
        AccumulateStatementTrivia();

        // `!x` is a word in bash.
        if (_lexer.Current == '!' && (IsZsh || IsAtBang()))
        {
            var token = ReadOperatorToken(SyntaxKind.ExclamationToken, length: 1);

            return new ShellUnaryExpressionSyntax(SyntaxKind.PrefixUnaryExpression, token, ParseConditionalUnary(), postfixOperatorToken: null);
        }

        if (_lexer.Current == '(')
        {
            var openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
            var inner = ParseConditionalOr();
            AccumulateStatementTrivia();
            if (_lexer.Current != ')')
            {
                MarkExpressionFailed();

                return inner;
            }

            var closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);

            return new ShellGroupedExpressionSyntax(openParenToken, inner, closeParenToken);
        }

        // zsh reads a unary operator with nothing after it as a plain string, so `[[ -f ]]` tests that `-f` is not empty.
        // zsh modules add condition codes of their own, such as `-prefix` in completion functions.
        if (PeekBareWord() is { } unary
            && (Array.IndexOf(ConditionalUnaryOperators, unary) >= 0 || (IsZsh && unary.Length > 2 && unary[0] == '-' && unary.AsSpan(1).IndexOfAnyExcept(ConditionCodeCharacters) < 0 && !IsConditionalBinaryOperator(unary)))
            && !(IsZsh && IsAtConditionalOperandEnd(_lexer.GetPositionOf(unary.Length))))
        {
            var token = ReadOperatorToken(SyntaxKind.OperatorToken, unary.Length);

            return new ShellUnaryExpressionSyntax(SyntaxKind.PrefixUnaryExpression, token, ParseConditionalOperand(), postfixOperatorToken: null);
        }

        var left = ParseConditionalOperand();

        AccumulateInlineTrivia();
        foreach (var candidate in ConditionalBinaryOperators)
        {
            if (!_lexer.Matches(_lexer.Position, candidate))
                continue;

            // A `-eq` style operator has to be a whole word; `-eqx` is not one. bash wants a blank after `==` too, which it
            // reads as a word; it only knows `<` and `>` as operators, and has no `<=`.
            if ((candidate[0] == '-' || (!IsZsh && candidate[0] is '=' or '!')) && !IsDelimiterAfter(candidate.Length))
                continue;

            if (!IsZsh && candidate is "<=" or ">=")
                continue;

            var operatorToken = ReadOperatorToken(SyntaxKind.OperatorToken, candidate.Length);
            var right = candidate is "=~" ? ParseConditionalRegexOperand() : ParseConditionalOperand();

            return new ShellBinaryExpressionSyntax(left, operatorToken, right);
        }

        // bash looks for an operator after a word, and a line break is not one, while it can follow a whole test.
        if (!IsZsh && _lexer.IsAtLineBreak)
        {
            MarkExpressionFailed();
        }

        return left;
    }

    private static bool IsConditionalBinaryOperator(string word) => Array.IndexOf(ConditionalBinaryOperators, word) >= 0;

    /// <summary>Returns whether nothing but blanks separates <paramref name="position"/> from the end of an operand list.</summary>
    private bool IsAtConditionalOperandEnd(int position)
    {
        var text = _lexer.Text;
        while (position < text.Length && text[position] is ' ' or '\t')
        {
            position++;
        }

        return position >= text.Length || _lexer.Matches(position, "]]") || _lexer.Matches(position, "&&") || _lexer.Matches(position, "||") || text[position] == ')';
    }

    private ShellOperandExpressionSyntax ParseConditionalOperand()
    {
        AccumulateInlineTrivia();

        var word = _lexer.IsAtEnd
            || IsAtConditionalEnd(_lexer.Position)
            || (PosixLexer.IsWordBoundary(_lexer.Current) && !IsAtProcessSubstitution() && !IsAtZshGlobGroup() && FindZshNumericRangeEnd(_lexer.Position) < 0)
            ? new ShellWordSyntax(null)
            : ParseWord();

        if (word.PartCount() == 0)
        {
            MarkExpressionFailed();
        }

        return new ShellOperandExpressionSyntax(word);
    }

    /// <summary>
    /// Reads the pattern on the right of <c>=~</c>. It is an extended regular expression, so <c>(</c>, <c>|</c>, and
    /// the <c>)</c> that closes an open group are part of it rather than word boundaries. A <c>)</c> that closes
    /// nothing ends it, and a group left open means the text is not a conditional expression after all.
    /// </summary>
    private ShellOperandExpressionSyntax ParseConditionalRegexOperand()
    {
        AccumulateInlineTrivia();

        var start = _lexer.Position;
        var enclosingDepth = _regexParenDepth;
        _regexParenDepth = 0;
        try
        {
            var word = _lexer.IsAtEnd || IsAtConditionalEnd(start) || (IsWordTerminator(_lexer.Current) && !IsAtProcessSubstitution())
                ? new ShellWordSyntax(null)
                : ParseWord();

            if (word.PartCount() == 0 || _regexParenDepth != 0)
            {
                MarkExpressionFailed(start);
            }

            return new ShellOperandExpressionSyntax(word);
        }
        finally
        {
            _regexParenDepth = enclosingDepth;
        }
    }
}
