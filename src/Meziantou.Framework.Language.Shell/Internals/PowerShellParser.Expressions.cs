using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>PowerShell expressions, in precedence order from assignment down to primary expressions.</summary>
internal sealed partial class PowerShellParser
{
    // From the loosest to the tightest. The ternary operator is looser than all of them, and the comma is tighter: the
    // operands of these operators are lists, as in `$x -replace 'a', 'b'`.
    private const int LogicalPrecedence = 1;
    private const int BitwisePrecedence = 2;
    private const int ComparisonPrecedence = 3;
    private const int NullCoalescingPrecedence = 4;
    private const int AdditivePrecedence = 5;
    private const int MultiplicativePrecedence = 6;
    private const int FormatPrecedence = 7;
    private const int RangePrecedence = 8;

    /// <summary>
    /// The comparison operators, which also exist with an <c>i</c> or a <c>c</c> in front. The operators that have no
    /// such form are in <see cref="GetWordOperatorPrecedence"/>.
    /// </summary>
    private static readonly string[] CaseSensitiveOperators =
    [
        "eq", "ne", "gt", "ge", "lt", "le", "like", "notlike", "match", "notmatch", "contains", "notcontains", "in", "notin", "replace", "split",
    ];

    // Set in the arguments of a method or of an attribute, and in the default value of a parameter, where a comma
    // separates the arguments instead of building an array.
    private bool _commaDisabled;

    // Set in the branches of a ternary expression, where `?` and `:` end a number: `$a ? 1:2`.
    private bool _inTernaryBranch;

    /// <summary>The state that depends on the innermost brackets.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ExpressionContext(bool CommaDisabled, bool InTernaryBranch);

    /// <summary>Enters brackets, and returns what <see cref="LeaveBrackets"/> needs to leave them.</summary>
    private ExpressionContext EnterBrackets(bool commaDisabled = false)
    {
        var context = new ExpressionContext(_commaDisabled, _inTernaryBranch);
        _commaDisabled = commaDisabled;
        _inTernaryBranch = false;

        return context;
    }

    private void LeaveBrackets(ExpressionContext context) => (_commaDisabled, _inTernaryBranch) = (context.CommaDisabled, context.InTernaryBranch);

    /// <summary>
    /// Reads a single expression from the start of the text, for <c>ShellSyntaxTree.ParseExpression</c>.
    /// </summary>
    /// <param name="hasTrailingContent">Set when something other than trivia follows the expression.</param>
    public ShellExpressionSyntax ParseSingleExpression(out bool hasTrailingContent)
    {
        AccumulateStatementTrivia();
        if (_lexer.IsAtEnd)
        {
            hasTrailingContent = false;
            var (trivia, fullStart) = TakeTrivia();

            return new ShellRawExpressionSyntax(new ScannedToken(
                SyntaxKind.BareTextToken, string.Empty, string.Empty, leadingTrivia: trivia, fullStart: fullStart));
        }

        var expression = ParseExpression();
        AccumulateInlineTrivia();
        if (GetAssignmentOperatorLength() is var length and > 0)
        {
            expression = ParseAssignment(expression, length);
        }

        AccumulateStatementTrivia();
        hasTrailingContent = !_lexer.IsAtEnd;

        return expression;
    }

    private PowerShellAssignmentExpressionSyntax ParseAssignment(ShellExpressionSyntax target, int operatorLength)
    {
        var operatorToken = ReadOperatorToken(SyntaxKind.OperatorToken, operatorLength);
        if (!IsAssignable(target))
        {
            AddDiagnostic(operatorToken.Span, "SHELL0027", "The left-hand side of an assignment must be a variable, a property, or an array element.");
        }
        else if (operatorLength > 1 && IsList(target))
        {
            AddDiagnostic(operatorToken.Span, "SHELL0027", $"The '{operatorToken.Text}' operator cannot assign to a list.");
        }

        AccumulateStatementTrivia();

        return new PowerShellAssignmentExpressionSyntax(target, operatorToken, ParseStatementValue());
    }

    /// <summary>
    /// Returns whether <paramref name="target"/> can be assigned to. PowerShell checks this while parsing, so
    /// <c>1 = 2</c> and <c>-$x = 1</c> are syntax errors, while <c>[int]$x, $y = 1, 2</c> is not.
    /// </summary>
    private static bool IsAssignable(GreenNode? target)
    {
        // The loop goes through the casts, whose number the nesting limit bounds but which take no stack this way.
        while (true)
        {
            switch (target)
            {
                case PowerShellVariableExpressionSyntax or PowerShellMemberAccessExpressionSyntax or PowerShellIndexExpressionSyntax
                    or PowerShellInvocationExpressionSyntax:
                    return true;

                // `($x) = 1` assigns to what the parentheses hold.
                case PowerShellParenthesizedExpressionSyntax:
                    target = GetParenthesizedExpression(target);
                    continue;

                case PowerShellCastExpressionSyntax or PowerShellAttributedExpressionSyntax:
                    target = target.GetSlot(1);
                    continue;

                // `,$x = 1` assigns to a one-element array of assignable targets.
                case PowerShellUnaryExpressionSyntax when IsUnaryComma(target):
                    target = target.GetSlot(1);
                    continue;

                case PowerShellArrayLiteralSyntax when target.GetSlot(0) is { IsList: true } elements:
                    for (var index = 0; index < elements.SlotCount; index += 2)
                    {
                        if (!IsAssignable(elements.GetSlot(index)))
                            return false;
                    }

                    return true;

                default:
                    return false;
            }
        }
    }

    /// <summary>Returns the expression in parentheses, or <see langword="null"/> when they hold something else, such as a command.</summary>
    private static ShellExpressionSyntax? GetParenthesizedExpression(GreenNode node)
    {
        var statement = node.GetSlot(1)?.GetSlot(0);
        if (statement is { IsList: true })
        {
            statement = statement.GetSlot(0);
        }

        return statement is PowerShellExpressionStatementSyntax && statement.GetSlot(1) is null && statement.GetSlot(0) is ShellExpressionSyntax expression and not PowerShellAssignmentExpressionSyntax
            ? expression
            : null;
    }

    private static bool IsUnaryComma(GreenNode node) => node.GetSlot(0)?.RawKind == (int)SyntaxKind.CommaToken;

    private static bool IsList(GreenNode? node) => node is PowerShellArrayLiteralSyntax || (node is PowerShellUnaryExpressionSyntax && IsUnaryComma(node));

    private int GetAssignmentOperatorLength()
    {
        var (a, b, c) = (_lexer.Current, _lexer.Peek(1), _lexer.Peek(2));

        return (a, b, c) switch
        {
            ('?', '?', '=') when _options.Dialect.HasFeature(ShellDialectFeatures.NullCoalescing) => 3,
            ('+' or '*' or '/' or '%', '=', _) => 2,
            (_, '=', _) when PowerShellLexer.IsDash(a) => 2,

            // PowerShell has no `==` operator: `$a == 1` assigns the result of a command named `=`.
            ('=', _, _) => 1,
            _ => 0,
        };
    }

    /// <summary>Reads an expression, without the assignment that only a statement can hold.</summary>
    private ShellExpressionSyntax ParseExpression()
    {
        var condition = ParseBinaryExpression(LogicalPrecedence);
        if (!_options.Dialect.HasFeature(ShellDialectFeatures.TernaryOperator))
            return condition;

        AccumulateInlineTrivia();
        if (_lexer.Current != '?' || _lexer.Peek(1) == '?')
            return condition;

        // The branches can be ternary expressions too, without any brackets in between.
        if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
            return condition;

        var wasInTernaryBranch = _inTernaryBranch;
        _inTernaryBranch = true;
        try
        {
            var questionToken = ReadOperatorToken(SyntaxKind.QuestionToken, length: 1);
            AccumulateStatementTrivia();
            var whenTrue = ParseExpression();
            var colonToken = ExpectCharacter(':', SyntaxKind.ColonToken);
            AccumulateStatementTrivia();

            return new PowerShellTernaryExpressionSyntax(condition, questionToken, whenTrue, colonToken, ParseExpression());
        }
        finally
        {
            _inTernaryBranch = wasInTernaryBranch;
            _depth--;
        }
    }

    /// <summary>
    /// Reads the binary operators at least as tight as <paramref name="minimumPrecedence"/>. All of them are
    /// left-associative, so a chain of any length only takes the stack of its tightest operand.
    /// </summary>
    private ShellExpressionSyntax ParseBinaryExpression(int minimumPrecedence)
    {
        var left = ParseArrayLiteralExpression();
        while (true)
        {
            AccumulateInlineTrivia();
            var (precedence, length) = PeekBinaryOperator();
            if (precedence < minimumPrecedence)
                return left;

            var operatorToken = ReadOperatorToken(precedence == NullCoalescingPrecedence ? SyntaxKind.QuestionQuestionToken : SyntaxKind.OperatorToken, length);
            AccumulateStatementTrivia();
            var right = ParseBinaryExpression(precedence + 1);
            left = new PowerShellBinaryExpressionSyntax(precedence == RangePrecedence ? SyntaxKind.PowerShellRangeExpression : SyntaxKind.PowerShellBinaryExpression, left, operatorToken, right);
        }
    }

    /// <summary>Returns the precedence and the length of the binary operator at the current position, or zeros when there is none.</summary>
    private (int Precedence, int Length) PeekBinaryOperator()
    {
        var current = _lexer.Current;
        var next = _lexer.Peek(1);
        if (PowerShellLexer.IsDash(current))
        {
            if (PeekWordOperator() is { Length: > 0 } name)
                return GetWordOperatorPrecedence(name) is var precedence and > 0 ? (precedence, name.Length + 1) : default;

            return PowerShellLexer.IsDash(next) || next == '=' || !IsAtOperatorDash() ? default : (AdditivePrecedence, 1);
        }

        return (current, next) switch
        {
            ('+', '+' or '=') => default,
            ('+', _) => (AdditivePrecedence, 1),
            ('*' or '/' or '%', '=') or ('*', '>') => default,
            ('*' or '/' or '%', _) => (MultiplicativePrecedence, 1),
            ('.', '.') => (RangePrecedence, 2),
            ('?', '?') when _lexer.Peek(2) != '=' && _options.Dialect.HasFeature(ShellDialectFeatures.NullCoalescing) => (NullCoalescingPrecedence, 2),
            _ => default,
        };
    }

    /// <summary>Returns the letters after the dash at the current position, which name an operator such as <c>-eq</c> when they are known.</summary>
    private ReadOnlySpan<char> PeekWordOperator()
    {
        var text = _lexer.Text;
        var start = _lexer.Position + 1;
        var scan = start;
        while (scan < text.Length && char.IsAsciiLetter(text[scan]))
        {
            scan++;
        }

        return start >= text.Length ? default : text.AsSpan(start, scan - start);
    }

    /// <summary>Returns whether the dash at the current position is an operator rather than the start of a word such as <c>-_a</c>.</summary>
    private bool IsAtOperatorDash() => !PowerShellLexer.IsNameStart(_lexer.Peek(1)) || _lexer.Peek(1) == '_';

    private static int GetWordOperatorPrecedence(ReadOnlySpan<char> name)
    {
        switch (name.Length)
        {
            case 1 when Is(name, "f"):
                return FormatPrecedence;
            case 2 when Is(name, "or"):
            case 3 when Is(name, "and") || Is(name, "xor"):
                return LogicalPrecedence;
            case 3 when Is(name, "bor"):
            case 4 when Is(name, "band") || Is(name, "bxor"):
                return BitwisePrecedence;
            case 2 when Is(name, "is") || Is(name, "as"):
            case 3 when Is(name, "shl") || Is(name, "shr"):
            case 4 when Is(name, "join"):
            case 5 when Is(name, "isnot"):
                return ComparisonPrecedence;
        }

        if (IsAny(name) || (name.Length > 2 && name[0] is 'i' or 'I' or 'c' or 'C' && IsAny(name[1..])))
            return ComparisonPrecedence;

        return 0;

        static bool Is(ReadOnlySpan<char> name, string value) => name.Equals(value, StringComparison.OrdinalIgnoreCase);

        static bool IsAny(ReadOnlySpan<char> name)
        {
            foreach (var value in CaseSensitiveOperators)
            {
                if (value.Length == name.Length && Is(name, value))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Returns whether <paramref name="name"/> is an operator that stands in front of its operand, such as <c>-not</c>.</summary>
    private static bool IsUnaryWordOperator(ReadOnlySpan<char> name) => name.Length switch
    {
        3 => name.Equals("not", StringComparison.OrdinalIgnoreCase),
        4 => name.Equals("bnot", StringComparison.OrdinalIgnoreCase) || name.Equals("join", StringComparison.OrdinalIgnoreCase),
        5 => name.Equals("split", StringComparison.OrdinalIgnoreCase),
        6 => name.Equals("isplit", StringComparison.OrdinalIgnoreCase) || name.Equals("csplit", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Reads a comma-separated list, which binds tighter than any binary operator, or a single element.</summary>
    private ShellExpressionSyntax ParseArrayLiteralExpression()
    {
        var first = ParseUnaryExpression();
        if (_commaDisabled)
            return first;

        AccumulateInlineTrivia();
        if (_lexer.Current != ',')
            return first;

        var elements = new List<ShellExpressionSyntax> { first };
        var separators = new List<ScannedToken>();
        while (_lexer.Current == ',')
        {
            separators.Add(ReadOperatorToken(SyntaxKind.CommaToken, length: 1));
            AccumulateStatementTrivia();
            elements.Add(ParseUnaryExpression());
            AccumulateInlineTrivia();
        }

        return new PowerShellArrayLiteralSyntax(ParserHelpers.Separated(elements, separators));
    }

    /// <param name="followsCast">Set for the operand of a cast, where <c>+1</c> is an operator and its operand, unlike <c>-1</c>.</param>
    private ShellExpressionSyntax ParseUnaryExpression(bool followsCast = false)
    {
        AccumulateStatementTrivia();

        var (kind, length) = PeekUnaryOperator(followsCast);
        if (length > 0)
        {
            var operatorToken = ReadOperatorToken(kind, length);
            if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
                return new PowerShellUnaryExpressionSyntax(SyntaxKind.PowerShellPrefixUnaryExpression, operatorToken, new ShellRawExpressionSyntax(ConsumeRestAsToken()), postfixOperatorToken: null);

            var operand = ParseUnaryExpression();
            _depth--;
            if (kind == SyntaxKind.OperatorToken && length == 2 && !PowerShellLexer.IsNameCharacter(operatorToken.Text[1]))
            {
                CheckIncrementOperand(operand, operatorToken);
            }

            return new PowerShellUnaryExpressionSyntax(SyntaxKind.PowerShellPrefixUnaryExpression, operatorToken, operand, postfixOperatorToken: null);
        }

        if (_lexer.Current == '[')
            return ParseBracketedExpression();

        return ParsePostfixIncrement(ParsePostfixOperators(ParsePrimaryExpression()));
    }

    private ShellExpressionSyntax ParsePostfixIncrement(ShellExpressionSyntax expression)
    {
        // `$x++` and `$x ++` are both postfix increments; the whitespace becomes the operator's leading trivia.
        AccumulateInlineTrivia();
        if (!IsAtIncrementOperator())
            return expression;

        var incrementToken = ReadOperatorToken(SyntaxKind.OperatorToken, length: 2);
        CheckIncrementOperand(expression, incrementToken);

        return new PowerShellUnaryExpressionSyntax(SyntaxKind.PowerShellPostfixUnaryExpression, prefixOperatorToken: null, expression, incrementToken);
    }

    private void CheckIncrementOperand(ShellExpressionSyntax operand, ScannedToken operatorToken)
    {
        GreenNode? target = operand;
        while (target is PowerShellParenthesizedExpressionSyntax)
        {
            target = GetParenthesizedExpression(target);
        }

        if (!operand.IsMissing && (!IsAssignable(target) || IsList(target)))
        {
            AddDiagnostic(operatorToken.Span, "SHELL0027", $"The '{operatorToken.Text}' operator works only on variables, properties, and array elements.");
        }
    }

    private bool IsAtIncrementOperator()
    {
        var (current, next) = (_lexer.Current, _lexer.Peek(1));

        return (current == '+' && next == '+') || (PowerShellLexer.IsDash(current) && PowerShellLexer.IsDash(next));
    }

    /// <summary>Returns the operator at the current position that stands in front of its operand, with a length of 0 when there is none.</summary>
    private (SyntaxKind Kind, int Length) PeekUnaryOperator(bool followsCast)
    {
        var current = _lexer.Current;
        if (current == '!')
            return (SyntaxKind.OperatorToken, 1);

        // The unary comma wraps its operand in a one-element array: `,1`.
        if (current == ',')
            return _commaDisabled ? default : (SyntaxKind.CommaToken, 1);

        var isDash = PowerShellLexer.IsDash(current);
        if (!isDash && current != '+')
            return default;

        if (IsAtIncrementOperator())
            return (SyntaxKind.OperatorToken, 2);

        // The sign that touches a number belongs to the number.
        if ((isDash || !followsCast) && IsNumberStart(1))
            return GetNumberLength(_lexer.Position) > 0 ? default : (SyntaxKind.OperatorToken, 1);

        if (isDash && PeekWordOperator() is { Length: > 0 } name)
            return IsUnaryWordOperator(name) ? (SyntaxKind.OperatorToken, name.Length + 1) : default;

        return _lexer.Peek(1) == '=' || (isDash && !IsAtOperatorDash()) ? default : (SyntaxKind.OperatorToken, 1);
    }

    /// <summary>Reads what starts with a <c>[</c>: a type literal, a cast, or an attribute with the expression it applies to.</summary>
    private ShellExpressionSyntax ParseBracketedExpression()
    {
        var (type, attribute) = ParseTypeOrAttribute();
        if (attribute is not null)
        {
            // An attribute may stand on its own line above what it applies to; a plain type literal cannot, so `[int]`
            // followed by a line break is a statement of its own.
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || !IsOperandStart())
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0002", "An attribute has to be followed by the expression it applies to.");

                return new PowerShellAttributedExpressionSyntax(attribute, MissingExpression());
            }
        }
        else
        {
            var typeEnd = _lexer.Position;
            AccumulateInlineTrivia();
            if (_lexer.IsAtEnd || type!.GetSlot(2) is { IsMissing: true } || !IsOperandStart())
                return _lexer.Position == typeEnd ? ParsePostfixIncrement(ParsePostfixOperators(type!)) : type!;
        }

        var operandStart = new TextSpan(_lexer.Position, 0);
        ShellExpressionSyntax operand;
        if (TryEnterRecursion(operandStart))
        {
            operand = ParseUnaryExpression(followsCast: true);
            _depth--;
        }
        else
        {
            operand = new ShellRawExpressionSyntax(ConsumeRestAsToken());
        }

        if (attribute is null)
            return new PowerShellCastExpressionSyntax(type!, operand);

        GreenNode? target = operand;
        while (target is PowerShellCastExpressionSyntax)
        {
            target = target.GetSlot(1);
        }

        if (target is not (PowerShellVariableExpressionSyntax or PowerShellAttributedExpressionSyntax or ShellRawExpressionSyntax))
        {
            AddDiagnostic(operandStart, "SHELL0002", "An attribute can only be applied to a variable.");
        }

        return new PowerShellAttributedExpressionSyntax(attribute, operand);
    }

    /// <summary>Returns whether what follows a type literal is the operand of a cast, as in <c>[int]$x</c> or <c>[int] -1</c>.</summary>
    private bool IsOperandStart()
    {
        var current = _lexer.Current;
        switch (current)
        {
            case '(' or '{':
                return true;
            case '$':
                return IsVariableNameStart(_lexer.Peek(1));
            case '@':
                return _lexer.Peek(1) is '(' or '{' || PowerShellLexer.IsQuote(_lexer.Peek(1)) || PowerShellLexer.IsNameCharacter(_lexer.Peek(1));

            // A comma continues the list the type is in, as in `[int], 1`.
            case ',':
                return false;
            case '[':
                return _lexer.SkipTrivia(_lexer.Position + 1, includeLineBreaks: true) is var name && name < _lexer.Text.Length && PowerShellLexer.IsNameStart(_lexer.Text[name]);
        }

        // A binary operator such as `-and` or `-is` is not an operand: `$x -is [int] -and $y`.
        return PowerShellLexer.IsQuote(current) || PeekUnaryOperator(followsCast: true).Length > 0 || GetNumberLength(_lexer.Position, isOperand: true) > 0;
    }

    /// <param name="expression">The expression the operators apply to.</param>
    /// <param name="argumentMode">
    /// Set for an expression inside a command argument, as in <c>Write-Host $a.b.c()</c>. There, a member name has to
    /// touch its <c>.</c>, and <c>..</c> starts another argument.
    /// </param>
    private ShellExpressionSyntax ParsePostfixOperators(ShellExpressionSyntax expression, bool argumentMode = false)
    {
        while (true)
        {
            var length = GetMemberAccessOperatorLength(argumentMode);
            if (length > 0)
            {
                var operatorToken = ReadOperatorToken(_lexer.Current == ':' ? SyntaxKind.ColonColonToken : SyntaxKind.DotToken, length);
                expression = ContinueMemberAccess(expression, operatorToken, argumentMode);
                continue;
            }

            // A type literal has no elements: the `[` in `[int][0]` starts a type that misses its name.
            if (GetIndexOperatorLength() is var indexLength and > 0 && expression is not PowerShellTypeLiteralSyntax)
            {
                expression = ParseIndex(expression, indexLength);
                continue;
            }

            return expression;
        }
    }

    /// <summary>
    /// Returns the length of the <c>.</c>, <c>::</c> or <c>?.</c> at the current position, or 0. The operator has to touch
    /// the expression it applies to; a detached <c>?</c> belongs to the ternary operator.
    /// </summary>
    private int GetMemberAccessOperatorLength(bool argumentMode) => (_lexer.Current, _lexer.Peek(1)) switch
    {
        // Two dots are the range operator instead.
        ('.', '.') => 0,

        // In expression mode, the name may follow after whitespace, as in `$x. y`.
        ('.', _) => argumentMode && IsSpaceOrLineEnd(1) ? 0 : 1,
        (':', ':') => argumentMode && IsSpaceOrLineEnd(2) ? 0 : 2,
        ('?', '.') when _options.Dialect.HasFeature(ShellDialectFeatures.NullCoalescing) => 2,
        _ => 0,
    };

    /// <summary>Returns the length of the <c>[</c> or <c>?[</c> at the current position, or 0.</summary>
    private int GetIndexOperatorLength() => (_lexer.Current, _lexer.Peek(1)) switch
    {
        ('[', _) => 1,
        ('?', '[') when _options.Dialect.HasFeature(ShellDialectFeatures.NullCoalescing) => 2,
        _ => 0,
    };

    private PowerShellIndexExpressionSyntax ParseIndex(ShellExpressionSyntax target, int operatorLength)
    {
        var openBracket = ReadOperatorToken(SyntaxKind.OpenBracketToken, operatorLength);
        var context = EnterBrackets();
        var index = ParseNestedExpression();
        LeaveBrackets(context);

        return new PowerShellIndexExpressionSyntax(target, openBracket, index, ExpectCharacter(']', SyntaxKind.CloseBracketToken));
    }

    /// <summary>Reads an expression between brackets, which counts for one level of nesting.</summary>
    private ShellExpressionSyntax ParseNestedExpression()
    {
        AccumulateStatementTrivia();
        if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
            return new ShellRawExpressionSyntax(ConsumeRestAsToken());

        try
        {
            return ParseExpression();
        }
        finally
        {
            _depth--;
        }
    }

    private ShellExpressionSyntax ContinueMemberAccess(ShellExpressionSyntax target, ScannedToken operatorToken, bool argumentMode)
    {
        var (nameToken, nameExpression) = ReadMemberName(argumentMode);
        ShellExpressionSyntax access = new PowerShellMemberAccessExpressionSyntax(target, operatorToken, nameToken, nameExpression);
        if (nameToken.Green is { IsMissing: true })
            return access;

        // `$x.Convert[int]('1')` gives the type arguments of a generic method.
        if (!argumentMode && TryParseTypeArguments(access) is { } genericMethod)
        {
            access = genericMethod;
        }

        // `$items.Where{ $_ }` calls the method with a script block and no parentheses at all.
        if (_lexer.Current == '{')
        {
            var missingOpen = MissingToken(SyntaxKind.OpenParenToken);

            return new PowerShellInvocationExpressionSyntax(access, missingOpen, ParserHelpers.Separated([ParseScriptBlock()], separators: null), MissingToken(SyntaxKind.CloseParenToken));
        }

        if (_lexer.Current != '(')
            return access;

        var openParen = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        var (arguments, separators) = ParseArgumentList(ParseExpression);

        return new PowerShellInvocationExpressionSyntax(access, openParen, ParserHelpers.Separated(arguments, separators), ExpectCharacter(')', SyntaxKind.CloseParenToken));
    }

    /// <summary>Reads the arguments of a method, a constructor, or an attribute, up to the <c>)</c> that closes them.</summary>
    private (List<ShellExpressionSyntax> Arguments, List<ScannedToken> Separators) ParseArgumentList(Func<ShellExpressionSyntax> parseArgument)
    {
        var arguments = new List<ShellExpressionSyntax>();
        var separators = new List<ScannedToken>();
        AccumulateStatementTrivia();
        if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
        {
            arguments.Add(new ShellRawExpressionSyntax(ConsumeRestAsToken()));

            return (arguments, separators);
        }

        var context = EnterBrackets(commaDisabled: true);
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == ')')
            {
                if (separators.Count > 0)
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected an expression after ','.");
                }

                break;
            }

            // The commas belong to the argument list, so an argument cannot start with the unary `,`.
            if (_lexer.Current == ',')
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected an expression.");
                break;
            }

            arguments.Add(parseArgument());
            AccumulateStatementTrivia();

            // Anything but a comma ends the argument list. The caller reports it when it is not a `)`; skipping it here
            // would drop it from the tree.
            if (_lexer.Current != ',')
                break;

            separators.Add(ReadOperatorToken(SyntaxKind.CommaToken, length: 1));
        }

        LeaveBrackets(context);
        _depth--;

        return (arguments, separators);
    }

    /// <summary>
    /// Reads the name of a member. A name that is a plain word, a constant string, or a plain variable is a token; any
    /// other one is computed, as in <c>$x.$(foo)</c>, and is an expression, so that the commands in it are in the tree.
    /// </summary>
    private (ScannedToken Token, ShellExpressionSyntax? Expression) ReadMemberName(bool argumentMode)
    {
        // In an argument, only a comment may separate the name from its operator.
        if (!argumentMode || _lexer.Current == '#' || (_lexer.Current == '<' && _lexer.Peek(1) == '#'))
        {
            AccumulateStatementTrivia();
        }

        var current = _lexer.Current;
        if (PowerShellLexer.IsNameStart(current))
            return (ReadIdentifierToken(), null);

        if (IsNumberStart(0))
        {
            var length = GetNumberLength(_lexer.Position);
            if (length > 0)
            {
                return _lexer.Text.AsSpan(_lexer.Position, length).ContainsAnyExceptInRange('0', '9')
                    ? (default, ParseNumberLiteral(length))
                    : (ReadOperatorToken(SyntaxKind.GenericToken, length), null);
            }
        }
        else if (PowerShellLexer.IsSingleQuote(current))
        {
            var literal = ParseVerbatimStringExpression();

            // The name keeps its quotes in the text of the token.
            var token = (Meziantou.Framework.Language.InternalSyntax.SyntaxToken)literal.GetSlot(0)!;

            return (new ScannedToken(token, _lexer.Position - token.Text.Length, _lexer.Position), null);
        }
        else if (PowerShellLexer.IsDoubleQuote(current))
        {
            var start = _lexer.Position;
            var fullStart = _pendingTrivia.Count == 0 ? start : _pendingTriviaStart;
            var trivia = _pendingTrivia.Count == 0 ? null : GreenFactory.List(CollectionsMarshal.AsSpan(_pendingTrivia));
            var expandable = ParseExpandableString();
            if (GetConstantValue(expandable) is { } value)
                return (new ScannedToken(SyntaxKind.GenericToken, _lexer.Text[start.._lexer.Position], value, leadingTrivia: trivia, fullStart: fullStart), null);

            return (default, expandable);
        }
        else if (current == '$' && PowerShellLexer.IsNameCharacter(_lexer.Peek(1)))
        {
            // A member name given by a variable keeps its scope prefix, as in `$info.$script:Version`.
            var end = ScanVariableName(_lexer.Position + 1);
            if (_lexer.Text[end - 1] != ':')
                return (ReadOperatorToken(SyntaxKind.GenericToken, end - _lexer.Position), null);

            return (default, ParseVariableExpression());
        }
        else if (current is '(' or '{' or '$' or '@' && IsOperandStart())
        {
            return (default, ParsePrimaryExpression());
        }
        else if (current == '[' && !argumentMode)
        {
            return (default, ParseTypeOrAttribute() is var (type, attribute) && type is not null ? type : new PowerShellAttributedExpressionSyntax(attribute!, MissingExpression()));
        }

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0021", "Expected a member name.");

        return (MissingToken(SyntaxKind.GenericToken), null);
    }

    // ---- primary expressions ----

    private ShellExpressionSyntax ParsePrimaryExpression()
    {
        AccumulateStatementTrivia();

        switch (_lexer.Current)
        {
            case '$' when _lexer.Peek(1) == '(':
                return ParseSubExpression(SyntaxKind.PowerShellSubExpression);
            case '$' when IsVariableNameStart(_lexer.Peek(1)):
                return ParseVariableExpression();
            case '@' when _lexer.Peek(1) == '(':
                return ParseSubExpression(SyntaxKind.PowerShellArrayExpression);
            case '@' when _lexer.Peek(1) == '{':
                return ParseHashLiteral();
            case '@' when PowerShellLexer.IsQuote(_lexer.Peek(1)):
                return IsAtHereStringStart() ? ParseHereString() : ParseMalformedHereStringHeader();
            case '@':
                if (ScanVariableName(_lexer.Position + 1) > _lexer.Position + 1)
                {
                    // `@args` splats, which only an argument of a command can do.
                    AddDiagnostic(new TextSpan(_lexer.Position, 1), "SHELL0002", "A splatted variable can only be used as a command argument.");
                }

                return ParseVariableExpression();
            case '(':
                return ParseParenthesizedExpression();
            case '{':
                return ParseScriptBlock();
            case '[':
                return ParseBracketedExpression();
            case var quote when PowerShellLexer.IsDoubleQuote(quote):
                return ParseExpandableString();
            case var quote when PowerShellLexer.IsSingleQuote(quote):
                return ParseVerbatimStringExpression();
        }

        if (GetNumberLength(_lexer.Position, isOperand: true) is var length and > 0)
            return ParseNumberLiteral(length);

        // Expression mode has no bare words: in `1 + abc` the operand is missing and `abc` is left for the statement
        // list, which reports it as unexpected. Not consuming it is what keeps `$x = 1 +` from swallowing the next
        // line's command.
        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected an expression.");

        return MissingExpression();
    }

    private PowerShellParenthesizedExpressionSyntax ParseParenthesizedExpression()
    {
        var (openParen, statements, closeParen) = ParseParenthesizedPipeline();

        return new PowerShellParenthesizedExpressionSyntax(openParen, statements, closeParen);
    }

    private PowerShellSubExpressionSyntax ParseSubExpression(SyntaxKind kind)
    {
        var openToken = ReadOperatorToken(kind == SyntaxKind.PowerShellArrayExpression ? SyntaxKind.AtParenToken : SyntaxKind.DollarOpenParenToken, length: 2);
        var statements = ParseNestedStatementList(')', StatementListKind.SubExpression);

        return new PowerShellSubExpressionSyntax(kind, openToken, statements, ExpectCharacter(')', SyntaxKind.CloseParenToken));
    }

    /// <summary>Reads the statements between brackets, which count for one level of nesting.</summary>
    private ShellStatementListSyntax ParseNestedStatementList(char stopCharacter, StatementListKind kind)
    {
        AccumulateStatementTrivia();
        if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
            return new ShellStatementListSyntax(ParserHelpers.Separated<ShellStatementSyntax>([ConsumeRestAsSkippedText()], separators: null));

        var context = EnterBrackets();
        try
        {
            return ParseStatementList(stopCharacter, kind);
        }
        finally
        {
            LeaveBrackets(context);
            _depth--;
        }
    }

    private PowerShellHashLiteralSyntax ParseHashLiteral()
    {
        var openToken = ReadOperatorToken(SyntaxKind.AtBraceToken, length: 2);
        var entries = new List<PowerShellHashEntrySyntax>();
        AccumulateStatementTrivia();
        if (TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
        {
            var context = EnterBrackets();
            ParseHashEntries(entries);
            LeaveBrackets(context);
            _depth--;
        }
        else
        {
            entries.Add(new PowerShellHashEntrySyntax(new ShellRawExpressionSyntax(ConsumeRestAsToken()), MissingToken(SyntaxKind.EqualsToken), MissingExpression(), separatorToken: null));
        }

        return new PowerShellHashLiteralSyntax(openToken, ParserHelpers.List(entries), ExpectCharacter('}', SyntaxKind.CloseBraceToken));
    }

    private void ParseHashEntries(List<PowerShellHashEntrySyntax> entries)
    {
        HashSet<string>? keys = null;
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == '}')
                break;

            if (_lexer.Current is ';' or ',' or ')')
            {
                // A separator with no entry in front of it is an error in PowerShell too. Leaving it unread ends the
                // literal here and keeps the text, which consuming the token would drop.
                AddDiagnostic(new TextSpan(_lexer.Position, 1), "SHELL0002", $"Unexpected '{_lexer.Current}'.");
                break;
            }

            var positionBefore = _lexer.Position;
            var isBareWord = PowerShellLexer.IsNameStart(_lexer.Current);
            var keyStart = new HashKeyStart(positionBefore, _pendingTrivia.Count > 0, FollowsLineBreakTrivia(), _lexer.QuoteDoublingLevel);
            if (!isBareWord && IsKnownFailedHashKey(keyStart))
            {
                AddMissingHashEntryEqualsDiagnostic(positionBefore);
                break;
            }

            var checkpoint = CreateCheckpoint();
            var deepestBefore = _deepestRecursion;
            _deepestRecursion = -1;

            // A key may be a bare word or an expression with no binary operator, as in `@{ $parameter.Name = $parameter.Value }`
            // or `@{ -1 = 2 }`, and a value may be any statement, as in `@{ Names = $items | Sort-Object }`.
            var key = isBareWord
                ? new PowerShellLiteralExpressionSyntax(SyntaxKind.PowerShellBareWord, ReadIdentifierToken())
                : ParseUnaryExpression();

            var deepest = _deepestRecursion;
            _deepestRecursion = Math.Max(deepestBefore, deepest);

            // The `=` has to be on the same line as the key.
            AccumulateInlineTrivia();
            if (_lexer.Current != '=')
            {
                if (deepest >= _options.MaxRecursionDepth)
                {
                    // The key goes deeper than the nesting limit, and so do the same characters when they are read as
                    // statements. Reading them again at each level above would only take time.
                    entries.Add(new PowerShellHashEntrySyntax(key, MissingToken(SyntaxKind.EqualsToken), MissingExpression(), separatorToken: null));
                    break;
                }

                // Without the `=` this is not an entry. Going back to where the key started and ending the literal
                // there leaves what follows, often the statements after a forgotten `}`, to be read as statements.
                Restore(checkpoint);
                if (!isBareWord)
                {
                    _failedHashKeys[keyStart] = new FailedHashKey(deepest < 0 ? -1 : deepest - _depth);
                }

                AddMissingHashEntryEqualsDiagnostic(positionBefore);
                break;
            }

            if (GetConstantKey(key) is { } constantKey && !(keys ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(constantKey))
            {
                AddDiagnostic(TextSpan.FromBounds(positionBefore, positionBefore + key.Width), "SHELL0029", $"The hash literal already has an entry for '{constantKey}'.");
            }

            var equalsToken = ReadOperatorToken(SyntaxKind.EqualsToken, length: 1);
            AccumulateStatementTrivia();
            ShellSyntaxNode value;
            if (_lexer.IsAtEnd || _lexer.Current is ';' or '}' or ')')
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected a value after '='.");
                value = MissingExpression();
            }
            else
            {
                value = ParseStatementValue();
            }

            // Entries are separated by `;` or by line breaks, and a `;` may start the next line.
            var isTerminated = FollowsLineBreakTrivia();
            AccumulateInlineTrivia();
            var separator = default(ScannedToken);
            var next = _lexer.SkipTrivia(_lexer.Position, includeLineBreaks: true);
            if (next < _lexer.Text.Length && _lexer.Text[next] == ';')
            {
                AccumulateStatementTrivia();
                separator = ReadSemicolonRun();
            }
            else if (!isTerminated && !_lexer.IsAtEnd && _lexer.Current != '}' && !IsAtLineBreak())
            {
                AddUnexpectedTokenDiagnostic();
                entries.Add(new PowerShellHashEntrySyntax(key, equalsToken, value, separator));
                break;
            }

            entries.Add(new PowerShellHashEntrySyntax(key, equalsToken, value, separator));
        }
    }

    /// <summary>The position of a hash literal key, and the state of the parser that the parse of the key can depend on.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct HashKeyStart(int Position, bool HasPendingTrivia, bool FollowsLineBreak, int QuoteDoublingLevel);

    /// <summary>
    /// A hash literal key that no <c>=</c> followed, and that did not reach the nesting limit. Only the limit makes the
    /// parse depend on the depth, and reaching it leaves no <c>=</c> either, so the key fails at any other level too.
    /// <paramref name="RelativeDeepest"/> tells how much deeper than its start it went, or -1 for not at all.
    /// </summary>
    private readonly record struct FailedHashKey(int RelativeDeepest);

    /// <summary>
    /// Returns whether the key that starts at <paramref name="keyStart"/> was already found to be followed by no
    /// <c>=</c>, which spares parsing it again, and accounts for the nesting its parse would reach.
    /// </summary>
    private bool IsKnownFailedHashKey(HashKeyStart keyStart)
    {
        if (!_failedHashKeys.TryGetValue(keyStart, out var failure))
            return false;

        if (failure.RelativeDeepest >= 0)
        {
            _deepestRecursion = Math.Max(_deepestRecursion, _depth + failure.RelativeDeepest);
        }

        return true;
    }

    /// <summary>Returns the value of a key that is a constant, for finding the keys that are written twice.</summary>
    private static string? GetConstantKey(ShellExpressionSyntax key)
    {
        if (key is PowerShellExpandableStringSyntax expandable)
            return GetConstantValue(expandable);

        if (key is not PowerShellLiteralExpressionSyntax || key.GetSlot(0) is not Meziantou.Framework.Language.InternalSyntax.SyntaxToken token)
            return null;

        // `1`, `0x1` and `'1'` are the same key.
        return key.Kind == SyntaxKind.PowerShellNumberLiteral && TryParseInteger(token.Text, out var number)
            ? number.ToString(CultureInfo.InvariantCulture)
            : token.ValueText;
    }

    private static bool TryParseInteger(string text, out long value) =>
        text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private void AddMissingHashEntryEqualsDiagnostic(int position)
    {
        AddDiagnostic(new TextSpan(position, 0), "SHELL0012", "Expected '=' after the key of a hash literal entry, or '}' to close the hash literal.");
    }

    /// <summary>Reads an identifier, which unlike a command word stops at <c>-</c>, <c>.</c>, and <c>:</c>.</summary>
    private ScannedToken ReadIdentifierToken()
    {
        var length = 0;
        while (PowerShellLexer.IsNameCharacter(_lexer.Peek(length)))
        {
            length++;
        }

        return ReadOperatorToken(SyntaxKind.GenericToken, length);
    }

    /// <summary>
    /// Reads a run of <c>;</c> as one separator, since an empty entry between two of them is allowed. The slot holds a
    /// single token, so whitespace between the semicolons, as in <c>; ;</c>, becomes part of its text.
    /// </summary>
    private ScannedToken ReadSemicolonRun()
    {
        var text = _lexer.Text;
        var end = _lexer.Position + 1;
        while (true)
        {
            var next = _lexer.SkipTrivia(end, includeLineBreaks: true);
            if (next >= text.Length || text[next] != ';')
                break;

            end = next + 1;
        }

        return ReadOperatorToken(SyntaxKind.SemicolonToken, end - _lexer.Position);
    }

    /// <summary>Returns whether <paramref name="value"/> can follow a <c>$</c> and still name a variable.</summary>
    private static bool IsVariableNameStart(char value) =>
        PowerShellLexer.IsNameCharacter(value) || value is '{' or '(' or '$' or '?' or '^' or ':';

    /// <summary>
    /// Returns the end of the variable name that starts at <paramref name="index"/>, just after the <c>$</c> or the
    /// <c>@</c>. The name is empty when no variable starts there.
    /// </summary>
    private int ScanVariableName(int index)
    {
        var text = _lexer.Text;
        if (index >= text.Length)
            return index;

        // `$$`, `$?` and `$^` are complete: `$?a` is not a name.
        if (text[index] is '$' or '?' or '^')
            return index + 1;

        // `::` is the static member operator, not part of a scope-qualified name: `$type::Name`. A `?` continues
        // the name, so `$a?.b` reads the member `b` of the variable `a?`; the null-conditional operators need the
        // braced form, `${a}?.b`.
        var start = index;
        while (index < text.Length
            && (PowerShellLexer.IsVariableNameCharacter(text[index]) || (text[index] == '?' && index > start))
            && !(text[index] == ':' && index > start && index + 1 < text.Length && text[index + 1] == ':'))
        {
            index++;
        }

        return index;
    }

    private PowerShellVariableExpressionSyntax ParseVariableExpression()
    {
        var sigilStart = _lexer.Position;
        var sigilToken = ReadOperatorToken(SyntaxKind.DollarToken, length: 1);
        if (_lexer.Current == '{')
            return new PowerShellVariableExpressionSyntax(sigilToken, ReadBracedVariableName(sigilToken));

        var nameStart = _lexer.Position;
        _lexer.Position = ScanVariableName(nameStart);
        if (_lexer.Position == nameStart)
        {
            // `@` splats a variable, so on its own, as in `@-Recurse`, it is not a token PowerShell knows.
            AddDiagnostic(sigilToken.Span, "SHELL0002", $"Unexpected '{sigilToken.Text}'.");
        }
        else if (_lexer.Peek(-1) == ':' && _lexer.Peek(-2) != ':')
        {
            // `"$name: value"` names a drive and then nothing; `${name}:` is how to write the variable.
            AddDiagnostic(TextSpan.FromBounds(sigilStart, _lexer.Position), "SHELL0013", "Expected a variable name after the scope or drive qualifier.");
        }

        return new PowerShellVariableExpressionSyntax(sigilToken, _lexer.CreateToken(SyntaxKind.VariableNameToken, nameStart, leadingTrivia: null, nameStart));
    }

    /// <summary>Reads the <c>{name}</c> of <c>${name}</c>. The value of the token is the name without its braces and its escapes.</summary>
    private ScannedToken ReadBracedVariableName(ScannedToken sigilToken)
    {
        var start = _lexer.Position;
        _lexer.Position++;
        var value = new StringBuilder();
        while (!_lexer.IsAtEnd && _lexer.Current != '}')
        {
            if (_lexer.Current == '`' && _lexer.Position + 1 < _lexer.Text.Length)
            {
                // A backtick escapes the next character, which is how `${a`}b}` names `a}b`.
                value.Append(ReadEscapeValue());
                continue;
            }

            if (_lexer.Current == '{')
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 1), "SHELL0002", "A '{' in a braced variable name must be escaped with a backtick.");
            }

            var length = Math.Max(1, _lexer.GetDoubleQuoteLength(_lexer.Position));
            _lexer.Position += length;
            value.Append(_lexer.Peek(-1));
        }

        if (_lexer.IsAtEnd)
        {
            AddDiagnostic(sigilToken.Span, "SHELL0005", "Unterminated variable name.");
        }
        else
        {
            _lexer.Position++;
            if (value.Length == 0)
            {
                AddDiagnostic(TextSpan.FromBounds(sigilToken.Start, _lexer.Position), "SHELL0013", "Expected a variable name between the braces.");
            }
        }

        return _lexer.CreateToken(SyntaxKind.VariableNameToken, start, leadingTrivia: null, start, value.ToString());
    }

    // ---- numbers ----

    /// <summary>Returns whether a digit, or a dot and a digit, is at <paramref name="offset"/>.</summary>
    private bool IsNumberStart(int offset) =>
        char.IsAsciiDigit(_lexer.Peek(offset)) || (_lexer.Peek(offset) == '.' && char.IsAsciiDigit(_lexer.Peek(offset + 1)));

    /// <summary>
    /// Returns the length of the number that starts at <paramref name="start"/>, sign included, or 0 when there is none. A
    /// number has to be a whole token: <c>1kb</c> is a number, but <c>1abc</c>, <c>1.a</c> and <c>1[0]</c> are words.
    /// </summary>
    private int GetNumberLength(int start, bool isOperand = false)
    {
        var text = _lexer.Text.AsSpan();
        var scan = start;
        if (scan < text.Length && (text[scan] == '+' || PowerShellLexer.IsDash(text[scan])))
        {
            scan++;
        }

        if (scan >= text.Length || !(char.IsAsciiDigit(text[scan]) || (text[scan] == '.' && scan + 1 < text.Length && char.IsAsciiDigit(text[scan + 1]))))
            return 0;

        if (text[scan] == '0' && scan + 1 < text.Length && text[scan + 1] is 'x' or 'X')
        {
            var digits = scan + 2;
            scan = digits;
            while (scan < text.Length && char.IsAsciiHexDigit(text[scan]))
            {
                scan++;
            }

            if (scan == digits && !IsPowerShellCore)
                return 0;
        }
        else if (IsPowerShellCore && text[scan] == '0' && scan + 2 < text.Length && text[scan + 1] is 'b' or 'B' && text[scan + 2] is '0' or '1')
        {
            scan += 2;
            while (scan < text.Length && text[scan] is '0' or '1')
            {
                scan++;
            }
        }
        else
        {
            scan = SkipDigits(text, scan);

            // Two dots are the range operator: `1..2`.
            if (scan < text.Length && text[scan] == '.' && !(scan + 1 < text.Length && text[scan + 1] == '.'))
            {
                scan = SkipDigits(text, scan + 1);
            }

            if (scan < text.Length && text[scan] is 'e' or 'E')
            {
                var exponent = scan + 1;
                if (exponent < text.Length && (text[exponent] == '+' || PowerShellLexer.IsDash(text[exponent])))
                {
                    exponent++;
                }

                if (exponent < text.Length && char.IsAsciiDigit(text[exponent]))
                {
                    scan = SkipDigits(text, exponent);
                }
            }
        }

        var suffixStart = scan;
        while (scan < text.Length && char.IsAsciiLetter(text[scan]))
        {
            scan++;
        }

        if (!IsNumberSuffix(text[suffixStart..scan]))
            return 0;

        var endsToken = scan >= text.Length
            || PowerShellLexer.IsWordBoundary(text[scan]) || PowerShellLexer.IsDash(text[scan])
            || text[scan] is '.' or ']' or '+' or '*' or '/' or '%' or '=' or '!' or '<' or '>' or '#'
            || (_inTernaryBranch && text[scan] is '?' or ':')
            || (isOperand && IsPowerShellCore && text[scan] == ':' && scan + 1 < text.Length && text[scan + 1] == ':');

        return endsToken ? scan - start : 0;

        static int SkipDigits(ReadOnlySpan<char> text, int index)
        {
            while (index < text.Length && char.IsAsciiDigit(text[index]))
            {
                index++;
            }

            return index;
        }
    }

    /// <summary>Returns whether <paramref name="suffix"/> is a numeric type suffix, a multiplier, or both, as in <c>1lkb</c>.</summary>
    private bool IsNumberSuffix(ReadOnlySpan<char> suffix)
    {
        if (suffix.Length >= 2 && suffix[^1] is 'b' or 'B' && suffix[^2] is 'k' or 'K' or 'm' or 'M' or 'g' or 'G' or 't' or 'T' or 'p' or 'P')
        {
            suffix = suffix[..^2];
        }

        if (suffix.Length == 0 || (suffix.Length == 1 && suffix[0] is 'l' or 'L' or 'd' or 'D'))
            return true;

        // Windows PowerShell only has the two suffixes above.
        return IsPowerShellCore && suffix.Length switch
        {
            1 => suffix[0] is 'u' or 'U' or 's' or 'S' or 'y' or 'Y' or 'n' or 'N',
            2 => suffix[0] is 'u' or 'U' && suffix[1] is 'l' or 'L' or 's' or 'S' or 'y' or 'Y',
            _ => false,
        };
    }

    private PowerShellLiteralExpressionSyntax ParseNumberLiteral(int length) => new(SyntaxKind.PowerShellNumberLiteral, ReadOperatorToken(SyntaxKind.NumberToken, length));
}
