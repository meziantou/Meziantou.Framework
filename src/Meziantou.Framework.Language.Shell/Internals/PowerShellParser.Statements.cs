using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>PowerShell control flow, functions, and blocks.</summary>
internal sealed partial class PowerShellParser
{
    /// <summary>
    /// The words that mean something in at least one place, by length. Looking a word up here rather than converting it to
    /// lowercase avoids allocating a string for each command name.
    /// </summary>
    private static readonly string[][] Keywords =
    [
        [], [],
        ["do", "if", "in"],
        ["end", "for", "try", "var"],
        ["base", "data", "else", "enum", "exit", "from", "trap"],
        ["begin", "break", "catch", "class", "clean", "param", "throw", "until", "using", "while"],
        ["define", "elseif", "filter", "hidden", "module", "return", "static", "switch"],
        ["default", "finally", "foreach", "process"],
        ["assembly", "continue", "function", "parallel", "sequence", "workflow"],
        ["namespace"],
        [], [],
        ["dynamicparam"],
    ];

    private PowerShellIfStatementSyntax ParseIfStatement()
    {
        var ifKeyword = ReadKeywordToken();
        var (openParen, condition, closeParen) = ParseCondition();
        var body = ParseStatementBlock();

        var elseIfClauses = new List<PowerShellElseIfClauseSyntax>();
        while (PeekKeywordAfterTrivia() == "elseif")
        {
            var elseIfKeyword = ReadKeywordToken();
            var (elseIfOpen, elseIfCondition, elseIfClose) = ParseCondition();
            elseIfClauses.Add(new PowerShellElseIfClauseSyntax(elseIfKeyword, elseIfOpen, elseIfCondition, elseIfClose, ParseStatementBlock()));
        }

        PowerShellElseClauseSyntax? elseClause = null;
        if (PeekKeywordAfterTrivia() == "else")
        {
            elseClause = new PowerShellElseClauseSyntax(ReadKeywordToken(), ParseStatementBlock());
        }

        return new PowerShellIfStatementSyntax(ifKeyword, openParen, condition, closeParen, body, ParserHelpers.List(elseIfClauses), elseClause);
    }

    private PowerShellWhileStatementSyntax ParseWhileStatement()
    {
        var keyword = ReadKeywordToken();
        var (openParen, condition, closeParen) = ParseCondition();

        return new PowerShellWhileStatementSyntax(keyword, openParen, condition, closeParen, ParseStatementBlock());
    }

    private PowerShellDoStatementSyntax ParseDoStatement()
    {
        var doKeyword = ReadKeywordToken();
        var body = ParseStatementBlock();
        var conditionKeyword = ExpectKeyword("while", "until");
        var (openParen, condition, closeParen) = ParseCondition();

        return new PowerShellDoStatementSyntax(doKeyword, body, conditionKeyword, openParen, condition, closeParen);
    }

    private PowerShellForStatementSyntax ParseForStatement()
    {
        var forKeyword = ReadKeywordToken();
        var openParen = ExpectCharacter('(', SyntaxKind.OpenParenToken);
        if (openParen.IsMissing)
            return new PowerShellForStatementSyntax(forKeyword, openParen, null, null, null, null, null, MissingToken(SyntaxKind.CloseParenToken), ParseStatementBlock());

        var context = EnterBrackets();
        var initializer = ParseForClause();
        var firstSemicolon = ParseForClauseSeparator(initializer);
        var condition = ParseForClause();
        var secondSemicolon = ParseForClauseSeparator(condition);
        var iterator = ParseForClause();
        LeaveBrackets(context);
        var closeParen = ExpectCharacter(')', SyntaxKind.CloseParenToken);

        return new PowerShellForStatementSyntax(forKeyword, openParen, initializer, firstSemicolon.Green, condition, secondSemicolon.Green, iterator, closeParen, ParseStatementBlock());
    }

    /// <summary>
    /// Reads one clause of a <c>for</c> header, which may be empty. A clause is usually an expression, but it can be any
    /// pipeline, as in <c>for ($i = 0; Test-Path $p; $i++)</c>.
    /// </summary>
    private ShellSyntaxNode? ParseForClause()
    {
        AccumulateStatementTrivia();

        return _lexer.IsAtEnd || _lexer.Current is ';' or ')' ? null : ParsePipelineValue();
    }

    /// <summary>Reads what ends a clause of a <c>for</c> header: a <c>;</c> on the same line, or a line break.</summary>
    private ScannedToken ParseForClauseSeparator(ShellSyntaxNode? clause)
    {
        AccumulateInlineTrivia();
        if (_lexer.Current == ';')
            return ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1);

        if (clause is not null && !_lexer.IsAtEnd && _lexer.Current != ')' && !IsAtLineBreak() && !FollowsLineBreakTrivia())
        {
            AddUnexpectedTokenDiagnostic();
        }

        return default;
    }

    private PowerShellForEachStatementSyntax ParseForEachStatement()
    {
        var forEachKeyword = ReadKeywordToken();

        // `foreach -parallel -throttlelimit 5 ($a in $b) { }` only exists in the workflows of Windows PowerShell.
        List<ShellWordSyntax>? parameters = null;
        AccumulateStatementTrivia();
        while (GetParameterLength() is var length and > 0)
        {
            var start = _lexer.Position;
            var name = _lexer.Text.AsSpan(start + 1, length - 1).TrimEnd(':');
            var isThrottleLimit = IsAbbreviationOf(name, "throttlelimit");
            if (!isThrottleLimit && !IsAbbreviationOf(name, "parallel"))
            {
                AddDiagnostic(new TextSpan(start, length), "SHELL0002", $"'{_lexer.Text.Substring(start, length)}' is not a valid foreach statement parameter.");
            }
            else if (IsPowerShellCore || _workflowDepth == 0)
            {
                AddDiagnostic(new TextSpan(start, length), "SHELL0025", $"The '{_lexer.Text.Substring(start, length)}' parameter can only be used in a workflow.");
            }

            var hasArgument = _lexer.Text[start + length - 1] == ':';
            parameters ??= [];
            parameters.Add(ParseArgument());
            AccumulateStatementTrivia();
            if (isThrottleLimit && !hasArgument)
            {
                if (IsAtCommandEnd())
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0026", "Expected the throttle limit.");
                    break;
                }

                parameters.Add(ParseArgument());
                AccumulateStatementTrivia();
            }
        }

        var openParen = ExpectCharacter('(', SyntaxKind.OpenParenToken);
        if (openParen.IsMissing)
        {
            return new PowerShellForEachStatementSyntax(
                forEachKeyword,
                ParserHelpers.List(parameters),
                openParen,
                new PowerShellVariableExpressionSyntax(MissingToken(SyntaxKind.DollarToken), MissingToken(SyntaxKind.VariableNameToken)),
                MissingToken(SyntaxKind.KeywordToken),
                MissingExpression(),
                MissingToken(SyntaxKind.CloseParenToken),
                ParseStatementBlock());
        }

        var context = EnterBrackets();
        var variable = ExpectVariable();
        var inKeyword = ExpectKeyword("in");
        AccumulateStatementTrivia();
        ShellSyntaxNode collection;
        if (inKeyword.IsMissing || _lexer.IsAtEnd || _lexer.Current is ')' or ';')
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected the collection to enumerate.");
            collection = MissingExpression();
        }
        else
        {
            collection = ParsePipelineValue();
        }

        LeaveBrackets(context);
        var closeParen = ExpectCharacter(')', SyntaxKind.CloseParenToken);

        return new PowerShellForEachStatementSyntax(forEachKeyword, ParserHelpers.List(parameters), openParen, variable, inKeyword, collection, closeParen, ParseStatementBlock());
    }

    /// <summary>Returns whether <paramref name="name"/> is <paramref name="parameter"/>, which may be abbreviated.</summary>
    private static bool IsAbbreviationOf(ReadOnlySpan<char> name, string parameter) => name.Length > 0 && parameter.StartsWith(name, StringComparison.OrdinalIgnoreCase);

    // ---- switch ----

    private PowerShellSwitchStatementSyntax ParseSwitchStatement()
    {
        var switchKeyword = ReadKeywordToken();
        var parameters = new List<ScannedToken>();
        var trailingParameters = new List<ScannedToken>();
        ShellSyntaxNode? file = null;
        AccumulateStatementTrivia();
        while (GetParameterLength() is var length and > 0)
        {
            var parameter = ReadToken(SyntaxKind.ParameterToken, length, valueText: null);
            (file is null ? parameters : trailingParameters).Add(parameter);
            var name = parameter.Text.AsSpan(1).TrimEnd(':');
            AccumulateInlineTrivia();
            if (IsAbbreviationOf(name, "file"))
            {
                AccumulateStatementTrivia();
                if (file is not null || IsAtCommandEnd() || _lexer.Current == '{')
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0026", $"The parameter '{parameter.Text}' requires an argument.");
                    break;
                }

                // `switch -File data.txt { }` gives the value without parentheses, and other parameters may follow it.
                file = ParseSingleValue();
                AccumulateInlineTrivia();
            }
            else if (IsAbbreviationOf(name, "parallel"))
            {
                AddDiagnostic(parameter.Span, "SHELL0025", $"The '{parameter.Text}' parameter is not supported.");
            }
            else if (!IsAbbreviationOf(name, "regex") && !IsAbbreviationOf(name, "wildcard") && !IsAbbreviationOf(name, "exact") && !IsAbbreviationOf(name, "casesensitive"))
            {
                AddDiagnostic(parameter.Span, "SHELL0002", $"'{parameter.Text}' is not a valid switch statement parameter.");
            }
        }

        GreenNode? openParen = null;
        GreenNode? closeParen = null;
        ShellStatementListSyntax condition;
        if (file is PowerShellParenthesizedExpressionSyntax parenthesized)
        {
            openParen = parenthesized.GetSlot(0);
            condition = (ShellStatementListSyntax)parenthesized.GetSlot(1)!;
            closeParen = parenthesized.GetSlot(2);
        }
        else if (file is not null)
        {
            condition = new ShellStatementListSyntax(new PowerShellExpressionStatementSyntax(file, null));
        }
        else
        {
            if (parameters.Count > 0 && IsAtLineBreak())
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected the value to switch on.");
            }

            (openParen, condition, closeParen) = ParseCondition();
        }

        var trailing = ParserHelpers.TokenList(trailingParameters);
        var openBrace = ExpectCharacter('{', SyntaxKind.OpenBraceToken);
        if (openBrace.IsMissing)
        {
            // Without the `{` there are no clauses to read; the rest belongs to whatever comes next.
            return new PowerShellSwitchStatementSyntax(switchKeyword, ParserHelpers.TokenList(parameters), openParen, condition, closeParen, trailing, openBrace, null, MissingToken(SyntaxKind.CloseBraceToken));
        }

        var clauses = new List<PowerShellSwitchClauseSyntax>();
        AccumulateStatementTrivia();
        if (TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
        {
            var context = EnterBrackets();
            ParseSwitchClauses(clauses);
            LeaveBrackets(context);
            _depth--;
        }
        else
        {
            clauses.Add(new PowerShellSwitchClauseSyntax(new ShellRawExpressionSyntax(ConsumeRestAsToken()), CreateMissingBlock(), null));
        }

        return new PowerShellSwitchStatementSyntax(switchKeyword, ParserHelpers.TokenList(parameters), openParen, condition, closeParen, trailing, openBrace, ParserHelpers.List(clauses), ExpectCharacter('}', SyntaxKind.CloseBraceToken));
    }

    private void ParseSwitchClauses(List<PowerShellSwitchClauseSyntax> clauses)
    {
        var hasDefault = false;
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == '}')
                break;

            // What is not a value followed by a block ends the clause list here, and what remains is left to the
            // enclosing statement list rather than read as clauses that are not there.
            if (IsAtCommandEnd() || IsAtRedirection())
            {
                AddUnexpectedTokenDiagnostic();
                break;
            }

            // A pattern is read like a command argument, so `[int]` is the text "[int]" rather than a type.
            var start = _lexer.Position;
            var pattern = ParseSingleValue(wordAsLiteral: true);
            if (_lexer.Text.AsSpan(start, _lexer.Position - start).Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                if (hasDefault)
                {
                    AddDiagnostic(TextSpan.FromBounds(start, _lexer.Position), "SHELL0029", "The switch statement already has a 'default' clause.");
                }

                hasDefault = true;
            }

            var body = ParseStatementBlock();
            if (body.GetSlot(0) is { IsMissing: true })
            {
                clauses.Add(new PowerShellSwitchClauseSyntax(pattern, body, null));

                return;
            }

            // Clauses need no separator, and a `;` may start the next line.
            var separator = default(ScannedToken);
            var next = _lexer.SkipTrivia(_lexer.Position, includeLineBreaks: true);
            if (next < _lexer.Text.Length && _lexer.Text[next] == ';')
            {
                AccumulateStatementTrivia();
                separator = ReadSemicolonRun();
            }

            clauses.Add(new PowerShellSwitchClauseSyntax(pattern, body, separator.Green));
        }

        if (clauses.Count == 0)
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected a switch clause.");
        }
    }

    // ---- try and trap ----

    private PowerShellTryStatementSyntax ParseTryStatement()
    {
        var tryKeyword = ReadKeywordToken();
        var body = ParseStatementBlock();

        var catchClauses = new List<PowerShellCatchClauseSyntax>();
        var hasCatchAll = false;
        while (PeekKeywordAfterTrivia() == "catch")
        {
            var catchKeyword = ReadKeywordToken();
            if (hasCatchAll)
            {
                AddDiagnostic(catchKeyword.Span, "SHELL0002", "A 'catch' block without a type must be the last one.");
            }

            var types = new List<PowerShellTypeLiteralSyntax>();
            var separators = new List<ScannedToken>();
            AccumulateStatementTrivia();
            while (_lexer.Current == '[')
            {
                types.Add(ParseTypeLiteral());
                AccumulateStatementTrivia();
                if (_lexer.Current != ',')
                    break;

                separators.Add(ReadOperatorToken(SyntaxKind.CommaToken, length: 1));
                AccumulateStatementTrivia();
                if (_lexer.Current != '[')
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", "Expected a type after ','.");
                }
            }

            hasCatchAll |= types.Count == 0;
            catchClauses.Add(new PowerShellCatchClauseSyntax(catchKeyword, ParserHelpers.Separated(types, separators), ParseStatementBlock()));
        }

        PowerShellFinallyClauseSyntax? finallyClause = null;
        if (PeekKeywordAfterTrivia() == "finally")
        {
            finallyClause = new PowerShellFinallyClauseSyntax(ReadKeywordToken(), ParseStatementBlock());
        }
        else if (catchClauses.Count == 0 && body.GetSlot(2) is { IsMissing: false })
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", "Expected 'catch' or 'finally'.");
        }

        return new PowerShellTryStatementSyntax(tryKeyword, body, ParserHelpers.List(catchClauses), finallyClause);
    }

    private PowerShellTrapStatementSyntax ParseTrapStatement()
    {
        var trapKeyword = ReadKeywordToken();
        AccumulateStatementTrivia();
        var typeFilter = _lexer.Current == '[' ? ParseTypeLiteral() : null;

        return new PowerShellTrapStatementSyntax(trapKeyword, typeFilter, ParseStatementBlock());
    }

    // ---- functions ----

    private PowerShellFunctionDefinitionSyntax ParseFunctionDefinition(SyntaxKind kind)
    {
        var workflowDepth = _workflowDepth;
        _workflowDepth = 0;
        var definition = ParseFunction(kind);
        _workflowDepth = workflowDepth;

        return definition;
    }

    private PowerShellFunctionDefinitionSyntax ParseWorkflowDefinition()
    {
        if (IsPowerShellCore)
        {
            AddDiagnostic(new TextSpan(_lexer.Position, "workflow".Length), "SHELL0025", "Workflows only exist in Windows PowerShell.");
        }

        _workflowDepth++;
        var definition = ParseFunction(SyntaxKind.PowerShellWorkflowDefinition);
        _workflowDepth--;

        return definition;
    }

    private PowerShellFunctionDefinitionSyntax ParseFunction(SyntaxKind kind)
    {
        var keyword = ReadKeywordToken();
        var nameToken = ReadFunctionName();
        ScannedToken openParen = default;
        ScannedToken closeParen = default;
        var parameters = new List<PowerShellParameterSyntax>();
        var separators = new List<ScannedToken>();

        AccumulateStatementTrivia();
        if (_lexer.Current == '(')
        {
            openParen = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
            ParseParameterList(parameters, separators);
            closeParen = ExpectCharacter(')', SyntaxKind.CloseParenToken);
        }

        var body = ParseScriptBlock(parameters.Count > 0 ? StatementListKind.FunctionBodyWithParameters : StatementListKind.ScriptBlock);

        return new PowerShellFunctionDefinitionSyntax(kind, keyword, nameToken, openParen.Green, ParserHelpers.Separated(parameters, separators), closeParen.Green, body);
    }

    /// <summary>
    /// Reads a function name, which is a command word: it can be a number or hold quotes and escapes, but its variables
    /// are plain text, and it cannot start with a value.
    /// </summary>
    private ScannedToken ReadFunctionName()
    {
        AccumulateStatementTrivia();
        if (IsAtCommandEnd() || IsAtRedirection() || _lexer.Current is '$' or '@' or '(' or '{' || PowerShellLexer.IsQuote(_lexer.Current))
            return ReportMissingName();

        var (trivia, fullStart) = TakeTrivia();
        var start = _lexer.Position;
        var parts = new List<ShellWordPartSyntax>();
        ParseWordElement(parts, expand: false);

        return _lexer.CreateToken(SyntaxKind.GenericToken, start, trivia, fullStart, string.Concat(parts.Select(GetNamePartValue)));

        static string? GetNamePartValue(ShellWordPartSyntax part) => part switch
        {
            ShellQuotedStringSyntax quoted => (quoted.FirstPart()?.GetSlot(0) as GreenToken)?.ValueText,
            ShellEmbeddedExpressionSyntax embedded when embedded.GetSlot(0) is PowerShellExpandableStringSyntax expandable => GetConstantValue(expandable),
            _ => (part.GetSlot(0) as GreenToken)?.ValueText,
        };
    }

    /// <summary>Reports a missing name without consuming anything, for a declaration whose name is not a valid one.</summary>
    private ScannedToken ReportMissingName()
    {
        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", "Expected a name.");

        return MissingToken(SyntaxKind.GenericToken);
    }

    private PowerShellParamBlockSyntax ParseParamBlock(IReadOnlyList<PowerShellAttributeSyntax> attributes)
    {
        CheckTypeConstraints(attributes, "A 'param' block");
        var paramKeyword = ReadKeywordToken();
        var openParen = ExpectCharacter('(', SyntaxKind.OpenParenToken);
        var parameters = new List<PowerShellParameterSyntax>();
        var separators = new List<ScannedToken>();
        ParseParameterList(parameters, separators);

        return new PowerShellParamBlockSyntax(ParserHelpers.List(attributes), paramKeyword, openParen, ParserHelpers.Separated(parameters, separators), ExpectCharacter(')', SyntaxKind.CloseParenToken));
    }

    private void ParseParameterList(List<PowerShellParameterSyntax> parameters, List<ScannedToken> separators)
    {
        var context = EnterBrackets(commaDisabled: true);
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == ')')
            {
                if (separators.Count > 0)
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", "Expected a parameter after ','.");
                }

                break;
            }

            var positionBefore = _lexer.Position;
            parameters.Add(ParseParameter());
            AccumulateStatementTrivia();
            if (_lexer.Current != ',')
                break;

            separators.Add(ReadOperatorToken(SyntaxKind.CommaToken, length: 1));
            if (_lexer.Position == positionBefore)
                break;
        }

        LeaveBrackets(context);
    }

    private PowerShellParameterSyntax ParseParameter()
    {
        var attributes = ParseAttributeList();
        var variable = ExpectVariable();

        ScannedToken equalsToken = default;
        ShellSyntaxNode? defaultValue = null;
        AccumulateStatementTrivia();
        if (_lexer.Current == '=')
        {
            equalsToken = ReadOperatorToken(SyntaxKind.EqualsToken, length: 1);
            AccumulateStatementTrivia();
            if (_lexer.Current is ',' or ')' || _lexer.IsAtEnd)
            {
                // The comma separates parameters, so `$a = , $b` leaves `$a` without a default value.
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected a default value after '='.");
                defaultValue = MissingExpression();
            }
            else
            {
                defaultValue = ParseExpression();
            }
        }

        return new PowerShellParameterSyntax(ParserHelpers.List(attributes), variable, equalsToken.Green, defaultValue);
    }

    /// <summary>Reads the variable a parameter or a <c>foreach</c> loop declares, reporting anything else.</summary>
    private PowerShellVariableExpressionSyntax ExpectVariable()
    {
        AccumulateStatementTrivia();
        if (_lexer.Current == '$' && _lexer.Peek(1) != '(' && IsVariableNameStart(_lexer.Peek(1)))
            return ParseVariableExpression();

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", "Expected a variable name.");

        return new PowerShellVariableExpressionSyntax(MissingToken(SyntaxKind.DollarToken), MissingToken(SyntaxKind.VariableNameToken));
    }

    private PowerShellNamedBlockSyntax ParseNamedBlock(string keyword)
    {
        var kind = keyword switch
        {
            "begin" => SyntaxKind.PowerShellBeginBlock,
            "process" => SyntaxKind.PowerShellProcessBlock,
            "end" => SyntaxKind.PowerShellEndBlock,
            "clean" => SyntaxKind.PowerShellCleanBlock,
            "parallel" => SyntaxKind.PowerShellParallelBlock,
            "sequence" => SyntaxKind.PowerShellSequenceBlock,
            _ => SyntaxKind.PowerShellDynamicParamBlock,
        };

        return new(kind, ReadKeywordToken(), ParseStatementBlock());
    }

    // ---- return, break, using, data, labels ----

    private PowerShellFlowStatementSyntax ParseFlowStatement(SyntaxKind kind)
    {
        var keyword = ReadKeywordToken();
        AccumulateInlineTrivia();
        if (kind is SyntaxKind.PowerShellBreakStatement or SyntaxKind.PowerShellContinueStatement)
            return new PowerShellFlowStatementSyntax(kind, keyword, ParseLoopLabel());

        // `return`, `throw`, and `exit` take a whole pipeline, which is why `return $x | Where-Object { $_ }` returns the
        // piped result rather than piping the return statement.
        var hasValue = !_lexer.IsAtEnd && !IsAtLineBreak() && _lexer.Current is not (';' or '}' or ')' or '|');

        return new PowerShellFlowStatementSyntax(kind, keyword, hasValue ? ParsePipelineValue() : null);
    }

    /// <summary>
    /// Reads the label of a <c>break</c> or a <c>continue</c>, which is an identifier or a value. Anything else, even on the
    /// same line, is the next statement: <c>break -a</c> is a <c>break</c> and a command.
    /// </summary>
    private ShellSyntaxNode? ParseLoopLabel()
    {
        var current = _lexer.Current;
        if (PowerShellLexer.IsNameStart(current))
            return new ShellWordSyntax(ParserHelpers.List([new ShellLiteralWordPartSyntax(ReadIdentifierToken())]));

        var isValue = PowerShellLexer.IsQuote(current) || current is '(' or '{'
            || (current == '$' && IsVariableNameStart(_lexer.Peek(1)))
            || (current == '@' && (_lexer.Peek(1) is '(' or '{' || PowerShellLexer.IsQuote(_lexer.Peek(1))))
            || (IsNumberStart(0) && GetNumberLength(_lexer.Position) > 0);
        if (!isValue)
            return null;

        // `break 2>a` is a `break` and a number that is redirected.
        if (GetNumberLength(_lexer.Position) is var length and > 0 && _lexer.Peek(length) == '>')
            return null;

        var checkpoint = CreateCheckpoint();
        var value = ParsePostfixOperators(ParsePrimaryExpression());
        if (current == '$' && IsAtIncrementOperator())
        {
            // `break $a++` increments the variable, in a statement that never runs.
            Restore(checkpoint);

            return null;
        }

        return value;
    }

    private PowerShellUsingStatementSyntax ParseUsingStatement()
    {
        var usingKeyword = ReadKeywordToken();
        AccumulateInlineTrivia();
        ScannedToken kindToken;
        if (PeekKeyword() is "namespace" or "module" or "assembly")
        {
            kindToken = ReadIdentifierToken();
        }
        else
        {
            // `using` alone, or followed by anything but its three directives, is not a statement PowerShell knows.
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", "Expected 'namespace', 'module', or 'assembly'.");
            kindToken = MissingToken(SyntaxKind.GenericToken);
        }

        AccumulateInlineTrivia();
        ShellSyntaxNode target;
        if (kindToken.IsMissing || IsAtCommandEnd() || IsAtRedirection())
        {
            if (!kindToken.IsMissing)
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", $"Expected a name after 'using {kindToken.Text}'.");
            }

            target = new ShellWordSyntax(ParserHelpers.List([new ShellLiteralWordPartSyntax(MissingToken(SyntaxKind.GenericToken))]));
        }
        else
        {
            var start = _lexer.Position;
            target = ParseSingleValue();
            if (!IsUsingTarget(target, kindToken.Text))
            {
                AddDiagnostic(TextSpan.FromBounds(start, _lexer.Position), "SHELL0013", $"The name after 'using {kindToken.Text}' must be a constant.");
            }
        }

        return new PowerShellUsingStatementSyntax(usingKeyword, kindToken, target);

        static bool IsUsingTarget(ShellSyntaxNode target, string kind) => target switch
        {
            PowerShellLiteralExpressionSyntax => target.Kind != SyntaxKind.PowerShellNumberLiteral,
            PowerShellExpandableStringSyntax expandable => GetConstantValue(expandable) is not null,
            PowerShellHashLiteralSyntax => string.Equals(kind, "module", StringComparison.OrdinalIgnoreCase),
            ShellWordSyntax word => IsConstantWord(word),
            _ => false,
        };
    }

    /// <summary>Returns whether nothing in a word is replaced when the command runs.</summary>
    private static bool IsConstantWord(ShellWordSyntax word)
    {
        var parts = word.GetSlot(0);
        if (parts is not { IsList: true })
            return IsConstantPart(parts);

        for (var index = 0; index < parts.SlotCount; index++)
        {
            if (!IsConstantPart(parts.GetSlot(index)))
                return false;
        }

        return true;

        static bool IsConstantPart(GreenNode? part) => part is not ShellEmbeddedExpressionSyntax embedded || embedded.GetSlot(0) is PowerShellExpandableStringSyntax expandable && GetConstantValue(expandable) is not null;
    }

    private PowerShellDataStatementSyntax ParseDataStatement()
    {
        var dataKeyword = ReadKeywordToken();

        // The section name, which is optional, is an identifier; the block may start on a following line.
        ScannedToken nameToken = default;
        AccumulateStatementTrivia();
        if (PowerShellLexer.IsNameStart(_lexer.Current))
        {
            nameToken = ReadIdentifierToken();
            AccumulateStatementTrivia();
        }

        // `-SupportedCommand` is the only parameter a data section takes, and it needs a list of commands after it. These
        // are arguments, so they can run commands themselves.
        var parameters = new List<ScannedToken>();
        ShellWordSyntax? supportedCommands = null;
        if (GetParameterLength() is var length and > 0)
        {
            var parameter = ReadToken(SyntaxKind.ParameterToken, length, valueText: null);
            parameters.Add(parameter);
            if (!IsAbbreviationOf(parameter.Text.AsSpan(1).TrimEnd(':'), "supportedcommand"))
            {
                AddDiagnostic(parameter.Span, "SHELL0002", $"'{parameter.Text}' is not a valid data section parameter.");
            }

            AccumulateStatementTrivia();
            if (_lexer.Current == '{' || IsAtCommandEnd() || IsAtRedirection())
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", $"Expected a command name after '{parameter.Text}'.");
            }
            else
            {
                supportedCommands = ParseArgument();
            }
        }

        return new PowerShellDataStatementSyntax(dataKeyword, nameToken.Green, ParserHelpers.TokenList(parameters), supportedCommands, ParseStatementBlock());
    }

    private PowerShellLabeledStatementSyntax ParseLabeledStatement()
    {
        var length = 1;
        while (PowerShellLexer.IsNameCharacter(_lexer.Peek(length)))
        {
            length++;
        }

        var labelToken = ReadToken(SyntaxKind.LabelToken, length, valueText: null);
        AccumulateStatementTrivia();

        return new PowerShellLabeledStatementSyntax(labelToken, ParseStatement(PeekKeyword()));
    }

    // ---- shared pieces ----

    private (ScannedToken OpenParen, ShellStatementListSyntax Condition, ScannedToken CloseParen) ParseCondition()
    {
        AccumulateStatementTrivia();
        if (_lexer.Current == '(')
            return ParseParenthesizedPipeline();

        // Without the `(` there is no condition to read; the rest belongs to whatever comes next.
        var openParen = ExpectCharacter('(', SyntaxKind.OpenParenToken);

        return (openParen, new ShellStatementListSyntax(null), MissingToken(SyntaxKind.CloseParenToken));
    }

    /// <summary>
    /// Reads parentheses and the pipeline in them. Unlike <c>$( )</c>, they hold exactly one pipeline, so <c>(1; 2)</c> is
    /// an error, a line break cannot separate two statements there, and <c>(if (1) { })</c> runs a command named <c>if</c>.
    /// </summary>
    private (ScannedToken OpenParen, ShellStatementListSyntax Statements, ScannedToken CloseParen) ParseParenthesizedPipeline()
    {
        var openParen = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        AccumulateStatementTrivia();
        if (_lexer.IsAtEnd || _lexer.Current is ')' or ';' or '}')
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected an expression.");

            return (openParen, new ShellStatementListSyntax(null), _lexer.Current == ')' ? ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1) : ExpectCharacter(')', SyntaxKind.CloseParenToken));
        }

        ShellStatementListSyntax statements;
        if (TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
        {
            var context = EnterBrackets();
            var statement = ParsePipelineChain();

            // `(Start-Job { } &)` runs the pipeline in the background.
            AccumulateInlineTrivia();
            statements = IsPowerShellCore && _lexer.Current == '&' && _lexer.Peek(1) != '&'
                ? new ShellStatementListSyntax(ParserHelpers.Separated([statement], [ReadOperatorToken(SyntaxKind.AmpersandToken, length: 1)]))
                : new ShellStatementListSyntax(statement);
            LeaveBrackets(context);
            _depth--;
        }
        else
        {
            statements = new ShellStatementListSyntax(ConsumeRestAsSkippedText());
        }

        return (openParen, statements, ExpectCharacter(')', SyntaxKind.CloseParenToken));
    }

    /// <summary>Reads the block of a statement such as <c>if</c>, where <c>param</c> and <c>begin</c> are command names.</summary>
    private PowerShellScriptBlockSyntax ParseStatementBlock() => ParseScriptBlock(StatementListKind.SubExpression);

    private PowerShellScriptBlockSyntax ParseScriptBlock(StatementListKind kind = StatementListKind.ScriptBlock)
    {
        var openBrace = ExpectCharacter('{', SyntaxKind.OpenBraceToken);

        // A missing body is reported once; reading statements for it would swallow the rest of the script.
        if (openBrace.IsMissing)
            return new PowerShellScriptBlockSyntax(openBrace, new ShellStatementListSyntax(null), MissingToken(SyntaxKind.CloseBraceToken));

        var statements = ParseNestedStatementList('}', kind);

        return new PowerShellScriptBlockSyntax(openBrace, statements, ExpectCharacter('}', SyntaxKind.CloseBraceToken));
    }

    private PowerShellScriptBlockSyntax CreateMissingBlock() =>
        new(MissingToken(SyntaxKind.OpenBraceToken), new ShellStatementListSyntax(null), MissingToken(SyntaxKind.CloseBraceToken));

    // ---- token helpers ----

    /// <summary>
    /// Returns the keyword at the current position in lowercase, without consuming it. A keyword is a whole word, so there
    /// is none in <c>iffy</c>, <c>for-each</c>, or <c>if$a</c>.
    /// </summary>
    private string? PeekKeyword() => GetKeyword(_lexer.Position);

    private string? GetKeyword(int start)
    {
        var text = _lexer.Text;
        var end = start;
        while (end < text.Length && char.IsAsciiLetter(text[end]))
        {
            end++;
        }

        if (end - start >= Keywords.Length || (end < text.Length && !PowerShellLexer.IsWordBoundary(text[end])))
            return null;

        var word = text.AsSpan(start, end - start);
        foreach (var keyword in Keywords[word.Length])
        {
            if (word.Equals(keyword, StringComparison.OrdinalIgnoreCase))
                return keyword;
        }

        return null;
    }

    private string? PeekKeywordAfterTrivia()
    {
        AccumulateStatementTrivia();

        return PeekKeyword();
    }

    private ScannedToken ReadKeywordToken()
    {
        AccumulateStatementTrivia();

        return ReadOperatorToken(SyntaxKind.KeywordToken, PeekKeyword()?.Length ?? 0);
    }

    private ScannedToken ExpectKeyword(params ReadOnlySpan<string> keywords)
    {
        AccumulateStatementTrivia();
        if (PeekKeyword() is { } actual && keywords.Contains(actual))
            return ReadOperatorToken(SyntaxKind.KeywordToken, actual.Length);

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", $"Expected '{string.Join("' or '", keywords)}'.");

        return MissingToken(SyntaxKind.KeywordToken);
    }

    private ScannedToken ExpectCharacter(char expected, SyntaxKind kind)
    {
        AccumulateStatementTrivia();
        if (_lexer.Current == expected && !_lexer.IsAtEnd)
            return ReadOperatorToken(kind, length: 1);

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", $"Expected '{expected}'.");

        return MissingToken(kind);
    }
}
