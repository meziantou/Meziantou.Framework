using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>Compound statements: control flow, function definitions, groups, and here-documents.</summary>
internal sealed partial class PosixParser
{
    private static readonly string[] IfConditionWords = ["then", "elif", "else", "fi"];
    private static readonly string[] IfBodyWords = ["elif", "else", "fi"];
    private static readonly string[] FiWord = ["fi"];
    private static readonly string[] DoWords = ["do", "done"];
    private static readonly string[] DoneWord = ["done"];
    private static readonly string[] CloseBraceWord = ["}"];
    private static readonly string[] EndWord = ["end"];

    /// <summary>Reads a command.</summary>
    /// <param name="isPipelineStart">Whether <c>time</c> can start here. bash runs a program with that name after a <c>|</c>.</param>
    private ShellStatementSyntax ParseCommandOrCompound(bool isPipelineStart = true)
    {
        AccumulateInlineTrivia();

        if (!TryEnterRecursion(new TextSpan(_lexer.SourcePosition, 0)))
            return ConsumeRestAsSkippedText();

        try
        {
            var isAnonymousFunction = IsZsh && IsAtAnonymousFunction();
            var statement = ParseCommandOrCompoundCore(isPipelineStart);
            _lastCommandEndsWithExpressionDelimiter = statement.Kind is SyntaxKind.PosixArithmeticCommand or SyntaxKind.PosixConditionalExpression;
            _lastCommandIsAnonymousFunction = isAnonymousFunction;

            return statement;
        }
        finally
        {
            _depth--;
        }
    }

    private ShellStatementSyntax ParseCommandOrCompoundCore(bool isPipelineStart)
    {
        var dialect = _options.Dialect;
        var word = PeekBareWord();

        // After an operator, as in `a && fi`, the word closes the construct around it, and the command is missing.
        if (word is not null && IsMisplacedReservedWord(word))
            return MissingCommand();

        switch (word)
        {
            case "if":
                return ParseRedirections(ParseIfStatement());
            case "while":
                return ParseRedirections(ParseWhileStatement(SyntaxKind.PosixWhileStatement));
            case "until":
                return ParseRedirections(ParseWhileStatement(SyntaxKind.PosixUntilStatement));
            case "for":
                return ParseRedirections(ParseForStatement(SyntaxKind.PosixForStatement));
            case "select" when dialect.HasFeature(ShellDialectFeatures.SelectLoop):
                return ParseRedirections(ParseForStatement(SyntaxKind.PosixSelectStatement));
            case "case":
                return ParseRedirections(ParseCaseStatement());
            case "function" when dialect.HasFeature(ShellDialectFeatures.FunctionKeyword):
                return ParseFunctionDefinitionWithKeyword();

            // POSIX sh has a `time` utility rather than a reserved word, so there it is an ordinary command.
            case "time" when IsZsh || (IsBash && isPipelineStart):
                return ParsePrefixedStatement(SyntaxKind.PosixTimeStatement, hasName: false);
            case "coproc" when dialect.HasFeature(ShellDialectFeatures.Coproc):
                return ParsePrefixedStatement(SyntaxKind.PosixCoprocStatement, hasName: true);
            case "{":
                return ParseRedirections(ParseBraceGroup());
            case "foreach" when dialect.HasFeature(ShellDialectFeatures.ZshExtensions):
                return ParseRedirections(ParseZshForeachStatement());
            case "repeat" when dialect.HasFeature(ShellDialectFeatures.ZshExtensions):
                return ParseZshRepeatStatement();
            case "!":
                // A `!` goes in front of the first command of a pipeline; ParsePipeline reads that one.
                return ParseMisplacedBang();
        }

        // zsh anonymous function: `() { ... }` or `() command`.
        if (dialect.HasFeature(ShellDialectFeatures.ZshExtensions) && IsAtAnonymousFunction())
            return ParseZshAnonymousFunction();

        if (_lexer.Current == '(' && _lexer.Peek(1) == '(' && _options.Dialect.HasFeature(ShellDialectFeatures.ArithmeticCommand) && FindArithmeticEnd(_lexer.GetPositionOf(1) + 1) >= 0)
            return ParseRedirections(ParseArithmeticCommand());

        if (_lexer.Current == '(')
            return ParseRedirections(ParseSubshell());

        if (IsAtConditionalCommand())
            return ParseRedirections(ParseConditionalExpression());

        if (TryParseFunctionDefinition(out var functionDefinition))
            return functionDefinition;

        return ParseSimpleCommand();
    }

    /// <summary>Reports a <c>!</c> that does not start a pipeline, then parses what it negates so nothing is lost.</summary>
    private ShellPipelineSyntax ParseMisplacedBang()
    {
        var bangToken = ReadOperatorToken(SyntaxKind.ExclamationToken, length: 1);
        AddDiagnostic(bangToken.Span, "SHELL0002", "Unexpected '!'.");

        return new ShellPipelineSyntax(bangToken, ParserHelpers.Separated([ParseCommandOrCompound()], []));
    }

    /// <summary>
    /// Reads the redirections that follow a compound command. A simple command keeps its redirections among its own
    /// elements; a compound command has no slot for them, so they wrap it.
    /// </summary>
    private ShellStatementSyntax ParseRedirections(ShellStatementSyntax statement)
    {
        List<ShellRedirectionSyntax>? redirections = null;
        while (true)
        {
            AccumulateInlineTrivia();
            if (_lexer.IsAtEnd || !TryParseRedirection(out var redirection))
                break;

            redirections ??= [];
            redirections.Add(redirection);
        }

        if (redirections is null)
            return statement;

        return new PosixRedirectedStatementSyntax(statement, ParserHelpers.List(redirections));
    }

    /// <summary>
    /// Parses the list of a compound command. The grammar requires at least one command there, although zsh accepts
    /// an empty one, as in <c>if true; then fi</c>.
    /// </summary>
    /// <param name="context">Where the list ends.</param>
    /// <param name="introducer">The keyword in front of the list; when it is missing, the error is already reported.</param>
    private ShellStatementListSyntax ParseCompoundList(ParseContext context, ScannedToken introducer)
    {
        var diagnosticCount = _diagnostics.Count;
        var list = ParseStatementList(context);
        if (!IsZsh && !introducer.IsMissing && !_lexer.IsAtEnd && diagnosticCount == _diagnostics.Count && !ContainsCommand(list))
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0001", "Expected a command.");
        }

        return list;
    }

    /// <summary>Returns whether a statement list holds anything other than here-document bodies.</summary>
    private static bool ContainsCommand(ShellStatementListSyntax list)
    {
        var statements = list.GetSlot(0);
        if (statements is null)
            return false;

        if (!statements.IsList)
            return statements is not PosixHereDocumentSyntax;

        for (var index = 0; index < statements.SlotCount; index++)
        {
            if (statements.GetSlot(index) is ShellStatementSyntax and not PosixHereDocumentSyntax)
                return true;
        }

        return false;
    }

    /// <summary>Returns whether the character <paramref name="offset"/> ahead is a word boundary or the end of input.</summary>
    private bool IsDelimiterAfter(int offset)
    {
        var index = _lexer.GetPositionOf(offset);

        return index >= _lexer.Text.Length || PosixLexer.IsWordBoundary(_lexer.Text[index]);
    }

    // ---- control flow ----

    private PosixIfStatementSyntax ParseIfStatement()
    {
        var ifKeyword = ReadKeyword();

        // The condition also stops at the keywords after `then`, so a missing `then` is reported once and the rest of
        // the statement still pairs up with its own keywords.
        var condition = ParseCompoundList(ParseContext.UntilWords(IfConditionWords), ifKeyword);
        var thenKeyword = ExpectKeyword("then");
        var body = ParseCompoundList(ParseContext.UntilWords(IfBodyWords), thenKeyword);

        var elifClauses = new List<PosixElifClauseSyntax>();
        while (PeekBareWordAfterTrivia() == "elif")
        {
            var elifKeyword = ReadKeyword();
            var elifCondition = ParseCompoundList(ParseContext.UntilWords(IfConditionWords), elifKeyword);
            var elifThenKeyword = ExpectKeyword("then");
            var elifBody = ParseCompoundList(ParseContext.UntilWords(IfBodyWords), elifThenKeyword);
            elifClauses.Add(new PosixElifClauseSyntax(elifKeyword, elifCondition, elifThenKeyword, elifBody));
        }

        PosixElseClauseSyntax? elseClause = null;
        if (PeekBareWordAfterTrivia() == "else")
        {
            var elseKeyword = ReadKeyword();
            elseClause = new PosixElseClauseSyntax(elseKeyword, ParseCompoundList(ParseContext.UntilWords(FiWord), elseKeyword));
        }

        return new PosixIfStatementSyntax(ifKeyword, condition, thenKeyword, body, ParserHelpers.List(elifClauses), elseClause, ExpectKeyword("fi"));
    }

    private PosixWhileStatementSyntax ParseWhileStatement(SyntaxKind kind)
    {
        var keyword = ReadKeyword();
        var condition = ParseCompoundList(ParseContext.UntilWords(DoWords), keyword);
        var doKeyword = ExpectKeyword("do");
        var body = ParseCompoundList(ParseContext.UntilWords(DoneWord), doKeyword);

        return new PosixWhileStatementSyntax(kind, keyword, condition, doKeyword, body, ExpectKeyword("done"));
    }

    /// <summary>
    /// Reads the body of a <c>for</c> or <c>select</c> loop: <c>do ... done</c>, or in bash and zsh a brace group,
    /// which leaves both keywords missing without that being an error.
    /// </summary>
    private (ScannedToken DoKeyword, ShellStatementListSyntax Body, ScannedToken DoneKeyword) ParseLoopBody()
    {
        if (!IsPosixSh && PeekBareWordAfterTrivia() == "{")
        {
            var doKeyword = MissingToken(SyntaxKind.KeywordToken, _lexer.SourcePosition);
            var group = ParseRedirections(ParseBraceGroup());

            return (doKeyword, new ShellStatementListSyntax(group), MissingToken(SyntaxKind.KeywordToken, _lexer.SourcePosition));
        }

        var expectedDo = ExpectKeyword("do");
        var body = ParseCompoundList(ParseContext.UntilWords(DoneWord), expectedDo);

        return (expectedDo, body, ExpectKeyword("done"));
    }

    private ShellStatementSyntax ParseForStatement(SyntaxKind kind)
    {
        var keyword = ReadKeyword();
        AccumulateInlineTrivia();

        // bash's C-style loop, `for (( i = 0; i < n; i++ ))`, keeps its header verbatim.
        if (_lexer.Current == '(' && _lexer.Peek(1) == '(' && _options.Dialect.HasFeature(ShellDialectFeatures.ArithmeticCommand))
        {
            var header = ParseArithmeticCommand(isLoopHeader: true);

            // The loop stands in for a `while` that has no text of its own, so anchor the placeholder at the header;
            // reading the position later would put the node's span after the text it covers.
            var hiddenWhileKeyword = MissingToken(SyntaxKind.KeywordToken, Math.Max(0, _lexer.SourcePosition - header.FullWidth));

            // A `;` may separate the header from the body, as in `for ((;;)); do`.
            AccumulateInlineTrivia();
            var headerStatements = new List<ShellStatementSyntax> { header };
            var headerSeparators = new List<ScannedToken>();
            if (_lexer.Current == ';' && !IsAtCaseTerminator())
            {
                headerSeparators.Add(ReadSeparatorToken());
                AccumulateInlineTrivia();
            }

            if (HasPendingHereDocuments && (_lexer.IsAtEnd || _lexer.IsAtLineBreak))
            {
                PadSeparators(headerStatements, headerSeparators);
                headerStatements.AddRange(ReadPendingHereDocuments());
            }

            var (cStyleDo, cStyleBody, cStyleDone) = ParseLoopBody();
            var headerList = new ShellStatementListSyntax(ParserHelpers.Separated(headerStatements, headerSeparators));

            return new PosixPrefixedStatementSyntax(
                kind,
                keyword,
                optionTokens: null,
                nameToken: null,
                new PosixWhileStatementSyntax(SyntaxKind.PosixWhileStatement, hiddenWhileKeyword, headerList, cStyleDo, cStyleBody, cStyleDone));
        }

        // zsh writes the word list in parentheses: `for x (a b) command`.
        if (_options.Dialect.HasFeature(ShellDialectFeatures.ZshExtensions) && kind == SyntaxKind.PosixForStatement && IsParenthesizedWordList())
            return ParseZshForeachStatement(keyword);

        var variableToken = ReadBareWordToken(SyntaxKind.VariableNameToken);

        // zsh takes several variables at once, as in `for key value in ${(kv)map}`.
        var additionalVariableTokens = new List<ScannedToken>();
        while (IsZsh && variableToken.IsPresent && !variableToken.IsMissing)
        {
            AccumulateInlineTrivia();
            if (PeekBareWord() is not { } nextName || nextName is "in" or "do" || !(IsName(nextName) || nextName.All(char.IsAsciiDigit)))
                break;

            additionalVariableTokens.Add(ReadOperatorToken(SyntaxKind.VariableNameToken, nextName.Length));
        }

        // zsh also loops over the positional parameters by number, as in `for 1 2 in ...`.
        if (variableToken.IsPresent && !variableToken.IsMissing && !IsName(variableToken.Text) && !(IsZsh && variableToken.Text.All(char.IsAsciiDigit)))
        {
            AddDiagnostic(variableToken.Span, "SHELL0013", "Expected a name.");
        }

        ScannedToken inKeyword = default;
        var items = new List<ShellWordSyntax>();

        // A body that starts on the line after `for x` is in front of the `do`.
        AccumulateInlineTrivia();
        var isAtHereDocument = HasPendingHereDocuments && (_lexer.IsAtEnd || _lexer.IsAtLineBreak);
        if (!isAtHereDocument && PeekBareWordAfterTrivia() == "in")
        {
            inKeyword = ReadKeyword();
            while (true)
            {
                AccumulateInlineTrivia();
                if (_lexer.IsAtEnd || _lexer.IsAtLineBreak)
                    break;

                if (_lexer.Current is ';' or '&' or '|' or ')')
                    break;

                if (IsWordTerminator(_lexer.Current) && !IsAtProcessSubstitution())
                    break;

                // `do` is an item like another: it only is a reserved word after a `;` or a line break.
                items.Add(ParseWord());
            }
        }

        ScannedToken listTerminatorToken = default;
        AccumulateInlineTrivia();
        if (_lexer.Current == ';' && !IsAtCaseTerminator())
        {
            listTerminatorToken = ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1);
        }

        var hereDocuments = ReadHereDocumentsAtEndOfLine();
        var (doKeyword, body, doneKeyword) = ParseLoopBody();

        return new PosixForStatementSyntax(kind, keyword, variableToken, ParserHelpers.TokenList(additionalVariableTokens), inKeyword, ParserHelpers.List(items), listTerminatorToken, hereDocuments, doKeyword, body, doneKeyword);
    }

    private static bool IsName(string text)
    {
        if (text.Length == 0 || !PosixLexer.IsNameStart(text[0]))
            return false;

        foreach (var character in text)
        {
            if (!PosixLexer.IsNameCharacter(character))
                return false;
        }

        return true;
    }

    private PosixCaseStatementSyntax ParseCaseStatement()
    {
        var caseKeyword = ReadKeyword();
        AccumulateInlineTrivia();
        var subject = _lexer.IsAtEnd || (PosixLexer.IsWordBoundary(_lexer.Current) && !IsAtProcessSubstitution())
            ? new ShellWordSyntax(null)
            : ParseWord();

        // zsh accepts a separator before `in`, as in `case $x; in`.
        ScannedToken subjectTerminatorToken = default;
        AccumulateInlineTrivia();
        if (IsZsh && _lexer.Current == ';' && !IsAtCaseTerminator())
        {
            subjectTerminatorToken = ReadSeparatorToken();
        }

        var inKeyword = ExpectKeyword("in");
        var hereDocuments = ReadHereDocumentsAtEndOfLine();
        var clauses = new List<PosixCaseClauseSyntax>();

        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || PeekBareWord() == "esac")
                break;

            var positionBefore = _lexer.Position;
            var clause = ParseCaseClause();
            clauses.Add(clause);

            if (clause.TerminatorToken() is null || _lexer.Position == positionBefore)
                break;
        }

        return new PosixCaseStatementSyntax(caseKeyword, subject, subjectTerminatorToken, inKeyword, hereDocuments, ParserHelpers.List(clauses), ExpectKeyword("esac"));
    }

    private bool IsAtZshCasePatternGroup()
    {
        if (!IsAtZshGlobGroup())
            return false;

        var end = FindGlobGroupEnd(_lexer.Position);

        return end < _lexer.Text.Length && _lexer.Text[end] is not (' ' or '\t' or '\r' or '\n' or '|');
    }

    private PosixCaseClauseSyntax ParseCaseClause()
    {
        AccumulateStatementTrivia();

        // In zsh a pattern can start with a group, as in `(net|open)bsd*)`; the optional `(` of the POSIX form is
        // followed by a blank or a pattern instead.
        ScannedToken openParenToken = default;
        if (_lexer.Current == '(' && !IsAtZshCasePatternGroup())
        {
            openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        }

        var patterns = new List<ShellWordSyntax>();
        var separators = new List<ScannedToken>();
        while (true)
        {
            AccumulateInlineTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == ')')
                break;

            _patternDepth++;
            var isAtGroup = IsAtZshGlobGroup();
            _patternDepth--;
            if (IsWordTerminator(_lexer.Current) && !IsAtProcessSubstitution() && !isAtGroup)
                break;

            _patternDepth++;
            patterns.Add(ParseWord());
            _patternDepth--;
            AccumulateInlineTrivia();
            if (_lexer.Current != '|' || _lexer.Peek(1) == '|')
                break;

            separators.Add(ReadOperatorToken(SyntaxKind.PipeToken, length: 1));
        }

        // zsh accepts an empty pattern, as in `(|a)`.
        if (!IsZsh && patterns.Count <= separators.Count && _lexer.Current is ')' or '|')
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0008", "Expected a case pattern.");
        }

        ScannedToken closeParenToken;
        AccumulateInlineTrivia();
        if (_lexer.Current == ')')
        {
            closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);
        }
        else
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0008", "Expected ')' after the case pattern.");
            closeParenToken = MissingToken(SyntaxKind.CloseParenToken, _lexer.SourcePosition);
        }

        var body = ParseStatementList(ParseContext.CaseClauseBody);

        ScannedToken terminatorToken = default;
        AccumulateStatementTrivia();
        if (IsAtCaseTerminator())
        {
            var (kind, length) = GetCaseTerminator();
            terminatorToken = ReadOperatorToken(kind, length);
        }

        var hereDocuments = terminatorToken.IsPresent ? ReadHereDocumentsAtEndOfLine() : null;

        return new PosixCaseClauseSyntax(openParenToken, ParserHelpers.Separated(patterns, separators), closeParenToken, body, terminatorToken, hereDocuments);
    }

    // ---- zsh extensions ----

    /// <summary>Returns whether a <c>name (</c> word list follows the loop keyword, which is the zsh short form.</summary>
    private bool IsParenthesizedWordList()
    {
        var text = _lexer.Text;
        var scan = _lexer.Position;
        while (scan < text.Length && PosixLexer.IsNameCharacter(text[scan]))
        {
            scan++;
        }

        if (scan == _lexer.Position)
            return false;

        while (scan < text.Length && text[scan] is ' ' or '\t')
        {
            scan++;
        }

        return scan < text.Length && text[scan] == '(';
    }

    /// <summary>Returns whether the text at the current position is an anonymous function header, <c>()</c>.</summary>
    /// <remarks>zsh reads <c>( )</c>, with a blank inside, as an empty subshell instead.</remarks>
    private bool IsAtAnonymousFunction() => _lexer.Current == '(' && _lexer.Peek(1) == ')';

    private PosixFunctionDefinitionSyntax ParseZshAnonymousFunction()
    {
        var openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        AccumulateInlineTrivia();
        var closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);
        var nameToken = MissingToken(SyntaxKind.VariableNameToken, openParenToken.FullSpan.Start);

        var hereDocuments = ReadHereDocumentsAtEndOfLine();

        return new PosixFunctionDefinitionSyntax(functionKeyword: null, nameToken, nameParts: null, openParenToken, closeParenToken, hereDocuments, ParseFunctionBody());
    }

    /// <summary>Reads <c>foreach x (a b) ... end</c> and the short <c>for x (a b) command</c> form.</summary>
    private ZshForeachStatementSyntax ParseZshForeachStatement(ScannedToken keyword = default)
    {
        if (!keyword.IsPresent)
        {
            keyword = ReadKeyword();
        }

        var variableToken = ReadBareWordToken(SyntaxKind.VariableNameToken);
        var openParenToken = ExpectCharacter('(', SyntaxKind.OpenParenToken);

        var items = new List<ShellWordSyntax>();
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == ')')
                break;

            if (IsWordTerminator(_lexer.Current) && !IsAtProcessSubstitution())
                break;

            items.Add(ParseWord());
        }

        var closeParenToken = ExpectCharacter(')', SyntaxKind.CloseParenToken);

        // `foreach` closes with `end`; the short `for` form takes a single statement and no terminator.
        var isForeach = string.Equals(keyword.Text, "foreach", StringComparison.Ordinal);
        if (!isForeach)
        {
            var shortBody = new ShellStatementListSyntax(ParseCommandOrCompound());

            return new ZshForeachStatementSyntax(keyword, variableToken, openParenToken, ParserHelpers.List(items), closeParenToken, shortBody, endKeyword: null);
        }

        AccumulateStatementTrivia();
        if (PeekBareWord() == "{")
        {
            var braceBody = new ShellStatementListSyntax(ParseBraceGroup());

            return new ZshForeachStatementSyntax(keyword, variableToken, openParenToken, ParserHelpers.List(items), closeParenToken, braceBody, endKeyword: null);
        }

        var body = ParseStatementList(ParseContext.UntilWords(EndWord));

        return new ZshForeachStatementSyntax(keyword, variableToken, openParenToken, ParserHelpers.List(items), closeParenToken, body, ExpectKeyword("end"));
    }

    /// <summary>Reads <c>repeat N</c> followed by a <c>do ... done</c> block, a brace group, or a single command.</summary>
    private ZshRepeatStatementSyntax ParseZshRepeatStatement()
    {
        var repeatKeyword = ReadKeyword();
        AccumulateInlineTrivia();
        var count = _lexer.IsAtEnd || PosixLexer.IsWordBoundary(_lexer.Current)
            ? new ShellWordSyntax(null)
            : ParseWord();

        ScannedToken listTerminatorToken = default;
        AccumulateInlineTrivia();
        if (_lexer.Current == ';')
        {
            listTerminatorToken = ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1);
        }

        if (PeekBareWordAfterTrivia() == "do")
        {
            var doKeyword = ReadKeyword();
            var doBody = ParseStatementList(ParseContext.UntilWords(DoneWord));

            return new ZshRepeatStatementSyntax(repeatKeyword, count, listTerminatorToken, doKeyword, doBody, ExpectKeyword("done"));
        }

        var body = new ShellStatementListSyntax(ParseCommandOrCompound());

        return new ZshRepeatStatementSyntax(repeatKeyword, count, listTerminatorToken, doKeyword: null, body, doneKeyword: null);
    }

    // ---- functions, groups, subshells ----

    private PosixFunctionDefinitionSyntax ParseFunctionDefinitionWithKeyword()
    {
        var functionKeyword = ReadKeyword();

        // `function { ... }` is an anonymous function in zsh; bash needs a name, and `{` cannot be one.
        ScannedToken nameToken;
        GreenNode? nameParts = null;
        AccumulateInlineTrivia();
        if (IsZsh && _lexer.Current == '(')
        {
            // zsh takes `function () { }` as an anonymous function.
            nameToken = MissingToken(SyntaxKind.VariableNameToken, _lexer.SourcePosition);
        }
        else if (!PosixLexer.IsWordBoundary(_lexer.Current) && PeekBareWord() is null)
        {
            // The name can be quoted, or in zsh built by an expansion, as in `function $w-by-keymap { }`.
            (nameToken, nameParts) = ReadFunctionName();
        }
        else if (PeekBareWord() == "{")
        {
            nameToken = MissingToken(SyntaxKind.VariableNameToken, _lexer.SourcePosition);
            if (!IsZsh)
            {
                AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0013", "Expected a name.");
            }
        }
        else
        {
            nameToken = ReadBareWordToken(SyntaxKind.VariableNameToken);
        }

        ScannedToken openParenToken = default;
        ScannedToken closeParenToken = default;
        AccumulateInlineTrivia();
        if (_lexer.Current == '(')
        {
            openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
            AccumulateInlineTrivia();
            if (_lexer.Current == ')')
            {
                closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);
            }
            else
            {
                AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0012", "Expected ')'.");
                closeParenToken = MissingToken(SyntaxKind.CloseParenToken, _lexer.SourcePosition);
            }
        }

        var hereDocuments = ReadHereDocumentsAtEndOfLine();

        return new PosixFunctionDefinitionSyntax(functionKeyword, nameToken, nameParts, openParenToken, closeParenToken, hereDocuments, ParseFunctionBody());
    }

    private bool TryParseFunctionDefinition([NotNullWhen(true)] out ShellStatementSyntax? functionDefinition)
    {
        functionDefinition = null;

        var text = _lexer.Text;
        var scan = FindFunctionNameEnd();
        if (scan == _lexer.Position || _lexer.SkipLineContinuations(SkipBlanks(scan)) is var open && (open >= text.Length || text[open] != '('))
            return false;

        var close = _lexer.SkipLineContinuations(SkipBlanks(_lexer.SkipLineContinuations(open + 1)));
        if (close >= text.Length || text[close] != ')')
            return false;

        var (nameToken, nameParts) = ReadFunctionName();
        AccumulateInlineTrivia();
        var openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        AccumulateInlineTrivia();
        var closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);
        var hereDocuments = ReadHereDocumentsAtEndOfLine();

        functionDefinition = new PosixFunctionDefinitionSyntax(functionKeyword: null, nameToken, nameParts, openParenToken, closeParenToken, hereDocuments, ParseFunctionBody());

        return true;
    }

    /// <summary>Returns the end of the word at the current position when it can be the name of a function, or the current position.</summary>
    private int FindFunctionNameEnd()
    {
        var text = _lexer.Text;
        var scan = _lexer.Position;
        while (scan < text.Length && !PosixLexer.IsWordBoundary(text[scan]))
        {
            if (text[scan] == '=')
                return _lexer.Position;

            var next = _lexer.SkipLineContinuations(scan);
            if (next == scan)
            {
                next = SkipQuotedOrSubstitution(scan);

                // bash and zsh take any word, and only complain when they run the definition; sh wants a name.
                if (IsPosixSh && (next > 0 || text[scan] == '$'))
                    return _lexer.Position;
            }

            scan = next > 0 ? next : scan + 1;
        }

        return scan;
    }

    private int SkipBlanks(int position)
    {
        while (position < _lexer.Text.Length && _lexer.Text[position] is ' ' or '\t')
        {
            position++;
        }

        return position;
    }

    /// <summary>
    /// Reads the body of a function definition. POSIX and bash require a compound command there, normally a brace
    /// group or a subshell; zsh also takes a simple command, as in <c>f() echo hi</c>.
    /// </summary>
    private ShellStatementSyntax ParseFunctionBody()
    {
        AccumulateStatementTrivia();
        if (!IsZsh && !_lexer.IsAtEnd && !IsAtCompoundCommand())
        {
            AddDiagnostic(_lexer.GetSourceSpan(_lexer.Position, GetCurrentTokenLength()), "SHELL0014", "Expected a compound command as the function body.");
        }

        return ParseCommandOrCompound();
    }

    private bool IsAtCompoundCommand() => PeekBareWord() switch
    {
        "if" or "while" or "until" or "for" or "case" or "{" => true,
        "select" => _options.Dialect.HasFeature(ShellDialectFeatures.SelectLoop),
        _ => _lexer.Current == '(' || IsAtConditionalCommand(),
    };

    /// <summary>
    /// Returns whether a <c>[[ ]]</c> command starts here. <c>[[</c> is a reserved word, so it only counts when it forms a
    /// whole word: <c>[[$x</c> is a command name.
    /// </summary>
    private bool IsAtConditionalCommand()
        => _lexer.Current == '[' && _lexer.Peek(1) == '[' && _options.Dialect.HasFeature(ShellDialectFeatures.ExtendedTest) && IsDelimiterAfter(2);

    private PosixCompoundStatementSyntax ParseBraceGroup()
    {
        var openToken = ReadKeyword(SyntaxKind.OpenBraceToken);
        _zshBraceDepth++;
        var statements = ParseCompoundList(ParseContext.UntilWords(CloseBraceWord), openToken);
        _zshBraceDepth--;

        AccumulateStatementTrivia();
        ScannedToken closeToken;
        if (PeekBareWord() == "}")
        {
            closeToken = ReadKeyword(SyntaxKind.CloseBraceToken);
        }
        else
        {
            AddDiagnostic(openToken.Span, "SHELL0009", "Expected '}' to close the group.");
            closeToken = MissingToken(SyntaxKind.CloseBraceToken, _lexer.SourcePosition);
        }

        return new PosixCompoundStatementSyntax(SyntaxKind.PosixGroup, openToken, statements, closeToken);
    }

    private PosixCompoundStatementSyntax ParseSubshell()
    {
        var openToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        var statements = ParseCompoundList(ParseContext.UntilCharacter(')'), openToken);

        AccumulateStatementTrivia();
        ScannedToken closeToken;
        if (_lexer.Current == ')')
        {
            closeToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);
        }
        else
        {
            AddDiagnostic(openToken.Span, "SHELL0009", "Expected ')' to close the subshell.");
            closeToken = MissingToken(SyntaxKind.CloseParenToken, _lexer.SourcePosition);
        }

        return new PosixCompoundStatementSyntax(SyntaxKind.PosixSubshell, openToken, statements, closeToken);
    }

    private PosixPrefixedStatementSyntax ParsePrefixedStatement(SyntaxKind kind, bool hasName)
    {
        var keyword = ReadKeyword();

        // bash has options for `time`; in zsh they are the command.
        var optionTokens = new List<ScannedToken>();
        if (kind == SyntaxKind.PosixTimeStatement && IsBash)
        {
            foreach (var option in new[] { "-p", "--" })
            {
                AccumulateInlineTrivia();
                if (PeekBareWord() == option)
                {
                    optionTokens.Add(ReadOperatorToken(SyntaxKind.BareTextToken, option.Length));
                }
            }
        }

        ScannedToken nameToken = default;
        if (hasName)
        {
            AccumulateInlineTrivia();
            if (FindCoprocNameEnd() is > 0 and var nameEnd)
            {
                var nameStart = _lexer.Position;
                var (trivia, _) = TakeTrivia();
                _lexer.Position = nameEnd;
                nameToken = CreateTokenWithoutLineContinuations(SyntaxKind.VariableNameToken, nameStart, trivia);
            }
        }

        // `time` is a complete statement on its own, and so is `coproc` in zsh.
        AccumulateInlineTrivia();
        var hasCommand = !_lexer.IsAtEnd
            && !_lexer.IsAtLineBreak
            && _lexer.Current is not ';' and not '&' and not '|' and not ')';
        if (!hasCommand && kind == SyntaxKind.PosixCoprocStatement && !IsZsh)
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0001", "Expected a command.");
        }

        // `time` measures a whole pipeline, and the `!` in front of one, while `coproc` takes a single command.
        var statement = !hasCommand ? new ShellEmptyStatementSyntax()
            : kind == SyntaxKind.PosixTimeStatement ? ParsePipeline()
            : ParseCommandOrCompound(isPipelineStart: false);

        return new PosixPrefixedStatementSyntax(kind, keyword, ParserHelpers.TokenList(optionTokens), nameToken, statement);
    }

    /// <summary>
    /// Returns the end of the name of a coprocess at the current position, or -1. The name is followed by a compound command;
    /// otherwise the word is the command itself.
    /// </summary>
    private int FindCoprocNameEnd()
    {
        if (PosixLexer.IsWordBoundary(_lexer.Current) || (PeekBareWord() is { } word && IsReservedWord(word)) || IsAtConditionalCommand())
            return -1;

        var start = _lexer.Position;
        var end = start;
        while (end < _lexer.Text.Length && !PosixLexer.IsWordBoundary(_lexer.Text[end]))
        {
            end = SkipQuotedOrSubstitution(end) is > 0 and var next ? next : end + 1;
        }

        _lexer.Position = _lexer.SkipLineContinuations(SkipBlanks(end));
        var isFollowedByCompoundCommand = !_lexer.IsAtEnd && IsAtCompoundCommand();
        _lexer.Position = start;

        return isFollowedByCompoundCommand ? end : -1;
    }

    // ---- delimited expressions ----

    private PosixDelimitedExpressionStatementSyntax ParseArithmeticCommand(bool isLoopHeader = false)
    {
        var openToken = ReadOperatorToken(SyntaxKind.OpenParenParenToken, length: 2);
        var expressionEnd = FindArithmeticEnd(_lexer.Position) is var end && end >= 0 ? end : _lexer.Text.Length;
        var expression = isLoopHeader ? ParseLoopHeader(openToken, expressionEnd) : ParseArithmeticExpression(openToken, expressionEnd);

        ScannedToken closeToken;
        if (_lexer.Matches(_lexer.Position, "))"))
        {
            closeToken = ReadOperatorToken(SyntaxKind.CloseParenParenToken, length: 2);
        }
        else
        {
            AddDiagnostic(openToken.Span, "SHELL0007", "Unterminated arithmetic command.");
            var (closeTrivia, closeFullStart) = TakeTrivia();
            closeToken = MissingToken(SyntaxKind.CloseParenParenToken, closeFullStart, closeTrivia);
        }

        return new PosixDelimitedExpressionStatementSyntax(SyntaxKind.PosixArithmeticCommand, openToken, expression, closeToken);
    }

    private PosixDelimitedExpressionStatementSyntax ParseConditionalExpression()
    {
        var openToken = ReadOperatorToken(SyntaxKind.OpenBracketBracketToken, length: 2);
        var expressionStart = _lexer.Position;
        var expression = TryParseConditionalExpression(out var failurePosition, out var exceedsDepth);
        if (expression is null)
        {
            // What was read before the failure cannot hold the end, so the search for it starts there.
            var expressionEnd = FindConditionalEnd(Math.Max(expressionStart, failurePosition));
            if (exceedsDepth)
            {
                ReportTooDeep(openToken.Span);
            }
            else if (expressionEnd < _lexer.Text.Length)
            {
                ReportInvalidConditionalExpression(expressionStart, expressionEnd, failurePosition);
            }

            if (_lexer.Text.AsSpan(expressionStart, expressionEnd - expressionStart).IndexOfAny('\r', '\n') >= 0)
            {
                ReportMisplacedHereDocuments();
            }

            expression = ReadRawExpression(expressionEnd, TextMode.Conditional);
        }

        ScannedToken closeToken;
        if (IsAtConditionalEnd(_lexer.Position))
        {
            closeToken = ReadOperatorToken(SyntaxKind.CloseBracketBracketToken, length: 2);
        }
        else
        {
            AddDiagnostic(openToken.Span, "SHELL0010", "Unterminated conditional expression.");
            var (closeTrivia, closeFullStart) = TakeTrivia();
            closeToken = MissingToken(SyntaxKind.CloseBracketBracketToken, closeFullStart, closeTrivia);
        }

        return new PosixDelimitedExpressionStatementSyntax(SyntaxKind.PosixConditionalExpression, openToken, expression, closeToken);
    }

    /// <summary>
    /// Returns the position of the <c>]]</c> that closes a conditional expression whose text goes on at
    /// <paramref name="position"/>, or the end of the text.
    /// </summary>
    private int FindConditionalEnd(int position)
    {
        var text = _lexer.Text;
        var scan = position;
        while (scan < text.Length)
        {
            if (IsAtConditionalEnd(scan))
                return scan;

            if (_lexer.IsAtComment(scan))
            {
                scan = _lexer.FindLineBreak(scan);
                continue;
            }

            scan = SkipQuotedOrSubstitution(scan) is > 0 and var next ? next : scan + 1;
        }

        return text.Length;
    }

    /// <summary>
    /// Returns whether the <c>]]</c> that closes a conditional expression is at <paramref name="position"/>. It is a word of
    /// its own there, so the one in <c>[[:alpha:]]</c> does not close the expression.
    /// </summary>
    private bool IsAtConditionalEnd(int position)
    {
        var text = _lexer.Text;
        if (position >= text.Length || text[position] != ']' || (position > 0 && text[position - 1] is not (' ' or '\t' or '\n' or '\r')) || !_lexer.Matches(position, "]]"))
            return false;

        var end = _lexer.SkipLineContinuations(_lexer.SkipLineContinuations(position + 1) + 1);

        return end >= text.Length || PosixLexer.IsWordBoundary(text[end]);
    }

    private void ReportInvalidConditionalExpression(int start, int end, int failurePosition)
    {
        if (_lexer.Text.AsSpan(start, end - start).IsWhiteSpace())
        {
            AddDiagnostic(_lexer.GetSourceSpan(end, 2), "SHELL0015", "Expected a conditional expression.");
            return;
        }

        var position = _lexer.Position;
        _lexer.Position = Math.Clamp(failurePosition, start, end);
        if (_lexer.GetLineBreakLength(_lexer.Position) is > 0 and var lineBreakLength)
        {
            AddDiagnostic(_lexer.GetSourceSpan(_lexer.Position, lineBreakLength), "SHELL0015", "Unexpected line break in the conditional expression.");
        }
        else
        {
            var length = _lexer.Position >= end ? 2 : Math.Min(GetCurrentTokenLength(), end - _lexer.Position);
            AddDiagnostic(_lexer.GetSourceSpan(_lexer.Position, length), "SHELL0015", $"Unexpected '{_lexer.Text.Substring(_lexer.Position, length)}' in the conditional expression.");
        }

        _lexer.Position = position;
    }

    // ---- arrays and process substitution ----

    private PosixArrayAssignmentSyntax ParseArrayAssignment(ScannedToken nameToken, GreenNode? nameParts, ScannedToken equalsToken)
    {
        var openParenToken = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        var elements = new List<ShellWordSyntax>();

        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == ')')
                break;

            if (IsWordTerminator(_lexer.Current) && !IsAtProcessSubstitution() && !IsAtZshGlobGroup())
                break;

            elements.Add(ParseWord(_lexer.Current == '[' && IsBash ? FindAssignmentSubscriptEnd(_lexer.Position) : -1));
        }

        AccumulateStatementTrivia();
        ScannedToken closeParenToken;
        if (_lexer.Current == ')')
        {
            closeParenToken = ReadOperatorToken(SyntaxKind.CloseParenToken, length: 1);
        }
        else
        {
            AddDiagnostic(openParenToken.Span, "SHELL0009", "Expected ')' to close the array assignment.");
            closeParenToken = MissingToken(SyntaxKind.CloseParenToken, _lexer.SourcePosition);
        }

        return new PosixArrayAssignmentSyntax(nameToken, nameParts, equalsToken, openParenToken, ParserHelpers.List(elements), closeParenToken);
    }

    private bool IsAtProcessSubstitution() => IsProcessSubstitutionAt(_lexer.Position);

    private bool IsProcessSubstitutionAt(int position)
    {
        if (!_options.Dialect.HasFeature(ShellDialectFeatures.ProcessSubstitution))
            return false;

        var text = _lexer.Text;
        if (position >= text.Length || text[position] is not ('<' or '>' or '='))
            return false;

        var next = _lexer.SkipLineContinuations(position + 1);
        if (next >= text.Length || text[next] != '(')
            return false;

        if (text[position] is '<' or '>')
            return true;

        // zsh also has `=(...)`, which passes a temporary file rather than a pipe.
        return text[position] == '=' && _options.Dialect.HasFeature(ShellDialectFeatures.ZshExtensions);
    }

    private ShellWordPartSyntax ParseProcessSubstitution(GreenNode? leadingTrivia)
    {
        var kind = _lexer.Current switch
        {
            '<' => SyntaxKind.LessThanOpenParenToken,
            '=' => SyntaxKind.EqualsOpenParenToken,
            _ => SyntaxKind.GreaterThanOpenParenToken,
        };
        var start = _lexer.Position;
        _lexer.Advance(2);
        var openToken = CreateTokenWithoutLineContinuations(kind, start, leadingTrivia);

        if (!TryEnterRecursion(openToken.Span))
            return new ShellLiteralWordPartSyntax(ConsumeRestAsText(start, leadingTrivia));

        var (statements, closeToken) = ReadSubstitution(openToken, ')', SyntaxKind.CloseParenToken, "SHELL0009", "Unterminated process substitution.");
        _depth--;

        return new PosixProcessSubstitutionSyntax(openToken, statements, closeToken);
    }

    // ---- reserved words ----

    private static readonly string[] ReservedWords =
    [
        "if", "then", "elif", "else", "fi",
        "for", "select", "while", "until", "do", "done",
        "case", "esac", "in",
        "function", "time", "coproc",
        "{", "}", "!",
    ];

    private static bool IsReservedWord(string word) => Array.IndexOf(ReservedWords, word) >= 0;

    /// <summary>
    /// Returns the unquoted word starting at the current position without consuming it, or <see langword="null"/>
    /// when the word continues into quoting or an expansion. A reserved word is only reserved when it forms a whole
    /// word, so <c>for$(cmd)</c> is a command name rather than the <c>for</c> keyword.
    /// </summary>
    private string? PeekBareWord()
    {
        // Every list around the current one looks at the word to know whether it ends there.
        if (_peekedWordPosition != _lexer.Position || !ReferenceEquals(_peekedWordText, _lexer.Text))
        {
            _peekedWord = PeekBareWordCore();
            _peekedWordPosition = _lexer.Position;
            _peekedWordText = _lexer.Text;
        }

        return _peekedWord;
    }

    private string? _peekedWord;
    private string? _peekedWordText;
    private int _peekedWordPosition = -1;

    private string? PeekBareWordCore()
    {
        var text = _lexer.Text;
        var start = _lexer.Position;
        var scan = start;
        while (scan < text.Length && !PosixLexer.IsWordBoundary(text[scan]) && text[scan] is not '\'' and not '"' and not '`' and not '$')
        {
            if (text[scan] != '\\')
            {
                scan++;
                continue;
            }

            var next = _lexer.SkipLineContinuations(scan);
            if (next == scan)
                break;

            scan = next;
        }

        if (scan == start)
            return null;

        // The scan stopped on quoting or an expansion, so the word carries on and is not a keyword.
        if (scan < text.Length && !PosixLexer.IsWordBoundary(text[scan]))
            return null;

        return _lexer.GetTextWithoutLineContinuations(start, scan);
    }

    private string? PeekBareWordAfterTrivia()
    {
        AccumulateStatementTrivia();

        return PeekBareWord();
    }

    private ScannedToken ReadKeyword(SyntaxKind kind = SyntaxKind.KeywordToken)
    {
        AccumulateStatementTrivia();
        var word = PeekBareWord() ?? string.Empty;

        return ReadOperatorToken(kind, word.Length);
    }

    private ScannedToken ExpectKeyword(string keyword)
    {
        AccumulateStatementTrivia();
        if (string.Equals(PeekBareWord(), keyword, StringComparison.Ordinal))
            return ReadOperatorToken(SyntaxKind.KeywordToken, keyword.Length);

        AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0012", $"Expected '{keyword}'.");
        var (trivia, fullStart) = TakeTrivia();

        return MissingToken(SyntaxKind.KeywordToken, fullStart, trivia);
    }

    private ScannedToken ExpectCharacter(char expected, SyntaxKind kind)
    {
        AccumulateStatementTrivia();
        if (_lexer.Current == expected)
            return ReadOperatorToken(kind, length: 1);

        AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0012", $"Expected '{expected}'.");
        var (trivia, fullStart) = TakeTrivia();

        return MissingToken(kind, fullStart, trivia);
    }

    /// <summary>Reads the word at the current position, quoting and expansions included, as the name of a function.</summary>
    private (ScannedToken Token, GreenNode? Parts) ReadFunctionName()
    {
        var end = _lexer.Position;
        while (end < _lexer.Text.Length && !PosixLexer.IsWordBoundary(_lexer.Text[end]))
        {
            end = SkipQuotedOrSubstitution(end) is > 0 and var next ? next : end + 1;
        }

        var (trivia, _) = TakeTrivia();
        var (token, parts) = ReadText(SyntaxKind.VariableNameToken, trivia, end, TextMode.Word);

        return (token, ParserHelpers.List(parts));
    }

    private ScannedToken ReadBareWordToken(SyntaxKind kind)
    {
        AccumulateInlineTrivia();
        if (!IsZsh && _lexer.IsAtLineBreak)
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0013", "Expected a name on the same line.");
        }

        AccumulateStatementTrivia();
        var word = PeekBareWord();
        if (word is null)
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0013", "Expected a name.");
            var (trivia, fullStart) = TakeTrivia();

            return MissingToken(kind, fullStart, trivia);
        }

        return ReadOperatorToken(kind, word.Length);
    }

    private ShellSkippedTextSyntax ConsumeRestAsSkippedText()
    {
        var (trivia, _) = TakeTrivia();

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([ConsumeRestAsText(_lexer.Position, trivia)]));
    }
}
