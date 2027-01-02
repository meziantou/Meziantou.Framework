using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>Parser for the POSIX shell family (<c>sh</c>, <c>bash</c>, and <c>zsh</c>).</summary>
/// <remarks>
/// The parser never throws. Anything it cannot recognize is kept as <see cref="ShellSkippedTextSyntax"/> alongside a
/// diagnostic, so <c>ToFullString()</c> always reproduces the input exactly.
/// </remarks>
internal sealed partial class PosixParser
{
    private readonly PosixLexer _lexer;
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly ShellParseOptions _options;
    private readonly List<GreenNode?> _pendingTrivia = [];
    private int _pendingTriviaStart;
    private int _depth;
    private int _zshBraceDepth;

    /// <summary>Unmatched <c>{</c> in the word being read, which a <c>}</c> closes rather than ending a zsh group.</summary>
    private int _wordBraceDepth;

    /// <summary>Set while reading a pattern context, where a zsh glob group may hold blanks, as in <c>*list(| *)</c>.</summary>
    private int _patternDepth;

    /// <summary>The statement lists being parsed, outermost first, so an inner list can end where an outer one does.</summary>
    private readonly List<ParseContext> _contexts = [];

    /// <summary>The first of <see cref="_contexts"/> that belongs to the region being read; the others do not end a list in it.</summary>
    private int _contextBase;

    /// <summary>Whether the command parsed last was <c>(( ))</c> or <c>[[ ]]</c>, after which bash reads no reserved word.</summary>
    private bool _lastCommandEndsWithExpressionDelimiter;

    /// <summary>Whether the command parsed last was a zsh anonymous function, which the arguments it runs with can follow.</summary>
    private bool _lastCommandIsAnonymousFunction;

    /// <summary>Open-parenthesis count inside the pattern of a <c>=~</c>, or -1 when no pattern is being read.</summary>
    private int _regexParenDepth = -1;

    public PosixParser(SourceText source, ShellParseOptions options)
    {
        _options = options;
        _lexer = new PosixLexer(source, options.Dialect);
    }

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    public ShellScriptSyntax ParseScript()
    {
        var statements = ParseStatementList(ParseContext.TopLevel);
        var (trivia, fullStart) = TakeTrivia();
        var endOfFileToken = new ScannedToken(SyntaxKind.EndOfFileToken, string.Empty, string.Empty, leadingTrivia: trivia, fullStart: fullStart);

        return new ShellScriptSyntax(statements, endOfFileToken);
    }

    // ---- statements ----

    private ShellStatementListSyntax ParseStatementList(ParseContext context)
    {
        // What is open around a nested command does not extend into it. The braces of a word, as in `{$(cmd)}`, do not
        // close with a `}` of the command, and the command in the pattern of a `=~` is not a regular expression.
        var enclosingState = (_wordBraceDepth, _regexParenDepth, _patternDepth);
        (_wordBraceDepth, _regexParenDepth, _patternDepth) = (0, -1, 0);
        _contexts.Add(context);
        try
        {
            return ParseStatementListCore(context);
        }
        finally
        {
            _contexts.RemoveAt(_contexts.Count - 1);
            (_wordBraceDepth, _regexParenDepth, _patternDepth) = enclosingState;
        }
    }

    private ShellStatementListSyntax ParseStatementListCore(ParseContext context)
    {
        var statements = new List<ShellStatementSyntax>();
        var separators = new List<ScannedToken>();

        // Set while the statement just read still needs a `;`, a `&`, or a line break before another one can start.
        var awaitingSeparator = false;

        // Set while a separator would follow something on its line. A line cannot start with one, except in zsh.
        var acceptsSeparator = false;

        while (true)
        {
            if (AccumulateTriviaAndHereDocuments(statements, separators, SyntaxKind.SemicolonToken))
            {
                awaitingSeparator = false;
                acceptsSeparator = false;
            }

            if (_lexer.IsAtEnd)
                break;

            if (IsAtStop(context) || IsAtEnclosingStop())
            {
                if (awaitingSeparator)
                {
                    ReportReservedWordAfterDelimitedExpression();
                }

                break;
            }

            var positionBeforeItem = _lexer.Position;

            if (_lexer.Current is ';' or '&' && !IsAndOrOperator() && !IsAtCaseTerminator() && !IsAmpersandRedirection())
            {
                var separator = ReadSeparatorToken();
                var followsStatement = separators.Count < statements.Count && (acceptsSeparator || IsZsh);
                acceptsSeparator = false;

                // The separator belongs to the statement in front of it, so pad first to land at the right index.
                while (separators.Count + (followsStatement ? 1 : 0) < statements.Count)
                {
                    separators.Add(MissingToken(SyntaxKind.SemicolonToken, separator.FullSpan.Start));
                }

                if (followsStatement)
                {
                    separators.Add(separator);
                }
                else if (IsZsh && separator.Kind == SyntaxKind.SemicolonToken)
                {
                    // zsh accepts a `;` with nothing in front of it, as in `if ; then`: the statement is empty.
                    statements.Add(new ShellEmptyStatementSyntax());
                    separators.Add(separator);
                }
                else
                {
                    // A separator with nothing in front of it is not valid; keep it so the text still round-trips.
                    AddDiagnostic(separator.Span, "SHELL0002", $"Unexpected '{separator.Text}'.");
                    statements.Add(new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([separator])));
                    separators.Add(MissingToken(SyntaxKind.SemicolonToken, _lexer.SourcePosition));
                }

                awaitingSeparator = false;
                continue;
            }

            PadSeparators(statements, separators);

            if (TrySkipMisplacedToken(out var skipped))
            {
                statements.Add(skipped);
                awaitingSeparator = false;
                acceptsSeparator = true;
                continue;
            }

            // zsh defines several functions at once with `a b () body`, where the names before `()` read as a command,
            // and passes arguments to an anonymous function with `() { ... } args`, where they read as one.
            if (awaitingSeparator && !(IsZsh && (IsAtAnonymousFunction() || _lastCommandIsAnonymousFunction)))
            {
                ReportUnexpectedCurrentToken();
            }

            statements.Add(ParseAndOrList());
            awaitingSeparator = true;
            acceptsSeparator = true;

            AccumulateInlineTrivia();
            if (!_lexer.IsAtEnd && _lexer.Current is ';' or '&' && !IsAndOrOperator() && !IsAtCaseTerminator() && !IsAmpersandRedirection())
            {
                separators.Add(ReadSeparatorToken());
                awaitingSeparator = false;
                acceptsSeparator = false;
            }

            if (_lexer.Position == positionBeforeItem)
            {
                // Nothing was consumed: force progress so a malformed script cannot spin forever.
                PadSeparators(statements, separators);
                statements.Add(ConsumeUnexpectedCharacter());
                awaitingSeparator = false;
                acceptsSeparator = true;
            }
        }

        return new ShellStatementListSyntax(ParserHelpers.Separated(statements, separators));
    }

    /// <summary>
    /// <c>SeparatorTokens[i]</c> follows <c>Statements[i]</c>, so a statement that a line break ended rather than a
    /// <c>;</c> still needs a placeholder; without one the next <c>;</c> would be rebuilt against the wrong statement.
    /// </summary>
    private void PadSeparators<TNode>(List<TNode> elements, List<ScannedToken> separators, SyntaxKind kind = SyntaxKind.SemicolonToken)
    {
        while (separators.Count < elements.Count)
        {
            separators.Add(MissingToken(kind, _lexer.SourcePosition));
        }
    }

    /// <summary>
    /// Reads the trivia in front of the next element of a list. A line break read while here-documents are pending
    /// is where their bodies start, so the bodies are read there and added to the list as statements of their own.
    /// </summary>
    /// <returns>Whether a line break was crossed, which ends the element in front of it.</returns>
    private bool AccumulateTriviaAndHereDocuments<TNode>(List<TNode> elements, List<ScannedToken> separators, SyntaxKind separatorKind)
        where TNode : ShellStatementSyntax
    {
        var crossedLineBreak = false;
        if (HasPendingHereDocuments)
        {
            AccumulateInlineTrivia();
            if (!_lexer.IsAtEnd && !_lexer.IsAtLineBreak)
                return false;

            foreach (var hereDocument in ReadPendingHereDocuments())
            {
                PadSeparators(elements, separators, separatorKind);
                elements.Add((TNode)(ShellStatementSyntax)hereDocument);
            }

            crossedLineBreak = true;
        }

        var triviaCount = _pendingTrivia.Count;
        AccumulateStatementTrivia();
        for (var index = triviaCount; index < _pendingTrivia.Count; index++)
        {
            if (_pendingTrivia[index]?.RawKind == (int)SyntaxKind.EndOfLineTrivia)
                return true;
        }

        return crossedLineBreak;
    }

    /// <summary>Reports the token at the current position as unexpected, without consuming it.</summary>
    private void ReportUnexpectedCurrentToken()
    {
        var length = GetCurrentTokenLength();
        AddDiagnostic(_lexer.GetSourceSpan(_lexer.Position, length), "SHELL0002", $"Unexpected '{_lexer.Text.Substring(_lexer.Position, length)}'.");
    }

    /// <summary>The length of the operator or word at the current position, for a diagnostic that quotes it.</summary>
    private int GetCurrentTokenLength()
    {
        var text = _lexer.Text;
        var start = _lexer.Position;
        if (start >= text.Length)
            return 0;

        if (PosixLexer.IsWordBoundary(text[start]))
            return (_lexer.Current, _lexer.Peek(1)) is ('&', '&') or ('|', '|') or (';', ';') or ('>', '>') or ('<', '<') ? 2 : 1;

        var scan = start;
        while (scan < text.Length && !PosixLexer.IsWordBoundary(text[scan]))
        {
            scan++;
        }

        return scan - start;
    }

    /// <summary>
    /// Skips a token that can never start a statement: a reserved word that closes a construct nothing here opened, a
    /// <c>)</c> that closes nothing, or a case terminator outside a case clause.
    /// </summary>
    private bool TrySkipMisplacedToken([NotNullWhen(true)] out ShellStatementSyntax? skipped)
    {
        skipped = null;

        int length;
        if (PeekBareWord() is { } word && IsMisplacedReservedWord(word))
        {
            length = word.Length;
        }
        else if (_lexer.Current == ')')
        {
            length = 1;
        }
        else if (IsAtCaseTerminator())
        {
            length = GetCaseTerminator().Length;
        }
        else
        {
            return false;
        }

        var token = ReadOperatorToken(SyntaxKind.BadToken, length);
        AddDiagnostic(token.Span, "SHELL0002", $"Unexpected '{token.Text}'.");
        skipped = new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([token]));

        return true;
    }

    private bool IsMisplacedReservedWord(string word) => word switch
    {
        "then" or "elif" or "else" or "fi" or "do" or "done" or "esac" or "}" => true,

        // zsh only treats `in` as reserved inside `for` and `case`.
        "in" => !IsZsh,
        "]]" => IsBash,
        _ => false,
    };

    /// <summary>Returns whether a list that encloses the one being parsed ends here, so the inner list has to end too.</summary>
    private bool IsAtEnclosingStop()
    {
        for (var index = _contexts.Count - 2; index >= _contextBase; index--)
        {
            if (IsAtStop(_contexts[index]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// bash only recognizes a reserved word right after a closing delimiter of its own grammar, such as <c>)</c>,
    /// <c>}</c>, or <c>fi</c>; <c>))</c> and <c>]]</c> close an expression instead, so <c>if (( 1 )) then</c> is an
    /// error there. zsh accepts it.
    /// </summary>
    private void ReportReservedWordAfterDelimitedExpression()
    {
        if (!IsZsh && _lastCommandEndsWithExpressionDelimiter && PeekBareWord() is not null)
        {
            ReportUnexpectedCurrentToken();
        }
    }

    private ShellStatementSyntax ParseAndOrList()
    {
        var first = ParsePipeline();
        List<ShellStatementSyntax>? pipelines = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();
            var kind = _lexer.Current switch
            {
                '&' when _lexer.Peek(1) == '&' => SyntaxKind.AmpersandAmpersandToken,
                '|' when _lexer.Peek(1) == '|' => SyntaxKind.PipePipeToken,
                _ => SyntaxKind.None,
            };

            if (kind == SyntaxKind.None)
                break;

            pipelines ??= [first];
            operators ??= [];
            operators.Add(ReadOperatorToken(kind, length: 2));

            // A line break is allowed between the operator and the next pipeline, and a here-document announced
            // before the operator starts right after that line break.
            AccumulateTriviaAndHereDocuments(pipelines, operators, kind);
            PadSeparators(pipelines, operators, kind);
            pipelines.Add(ParsePipeline());
        }

        if (pipelines is null)
            return first;

        return new ShellCommandListSyntax(ParserHelpers.Separated(pipelines, operators, SyntaxKind.AmpersandAmpersandToken));
    }

    /// <summary>
    /// Wraps a brace group that a zsh <c>always</c> block follows. The construct only exists in zsh, and only after a
    /// group, so anywhere else the word <c>always</c> stays an ordinary command name.
    /// </summary>
    private ShellStatementSyntax TryAttachZshAlways(ShellStatementSyntax statement)
    {
        if (statement.Kind != SyntaxKind.PosixGroup || !_options.Dialect.HasFeature(ShellDialectFeatures.ZshExtensions))
            return statement;

        AccumulateInlineTrivia();
        if (PeekBareWord() != "always")
            return statement;

        var alwaysKeyword = ReadKeyword();

        return new ZshAlwaysStatementSyntax(statement, alwaysKeyword, ParseCommandOrCompound());
    }

    private ShellStatementSyntax ParsePipeline()
    {
        AccumulateInlineTrivia();

        ScannedToken bangToken = default;
        if (IsAtBang())
        {
            bangToken = ReadOperatorToken(SyntaxKind.ExclamationToken, length: 1);
            AccumulateInlineTrivia();

            if (IsBash && TryParseBangOperand(out var operand))
                return new ShellPipelineSyntax(bangToken, ParserHelpers.Separated([operand], []));
        }

        var first = TryAttachZshAlways(ParseCommandOrCompound());
        List<ShellStatementSyntax>? commands = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();
            if (_lexer.Current != '|' || _lexer.Peek(1) == '|')
                break;

            // `|&` is a bash and zsh shorthand for `2>&1 |`; in sh the `&` ends the pipeline instead.
            var isPipeAmpersand = _lexer.Peek(1) == '&' && !IsPosixSh;
            commands ??= [first];
            operators ??= [];
            operators.Add(isPipeAmpersand
                ? ReadOperatorToken(SyntaxKind.PipeAmpersandToken, length: 2)
                : ReadOperatorToken(SyntaxKind.PipeToken, length: 1));

            AccumulateTriviaAndHereDocuments(commands, operators, SyntaxKind.PipeToken);
            PadSeparators(commands, operators, SyntaxKind.PipeToken);
            commands.Add(TryAttachZshAlways(ParseCommandOrCompound(isPipelineStart: false)));
        }

        if (commands is null && !bangToken.IsPresent)
            return first;

        return new ShellPipelineSyntax(bangToken, ParserHelpers.Separated(commands ?? [first], operators ?? [], SyntaxKind.PipeToken));
    }

    private bool IsAtBang() => _lexer.Current == '!' && PosixLexer.IsWordBoundary(_lexer.Peek(1));

    /// <summary>
    /// Reads what bash accepts after a <c>!</c> besides a pipeline: another <c>!</c>, as in <c>! ! cmd</c>, or nothing.
    /// </summary>
    private bool TryParseBangOperand([NotNullWhen(true)] out ShellStatementSyntax? operand)
    {
        operand = null;
        if (IsAtBang())
        {
            if (!TryEnterRecursion(new TextSpan(_lexer.SourcePosition, 0)))
            {
                operand = ConsumeRestAsSkippedText();
                return true;
            }

            operand = ParsePipeline();
            _depth--;

            return true;
        }

        if (_lexer.IsAtEnd || _lexer.IsAtLineBreak || (_lexer.Current is ';' or '&' && !IsAndOrOperator() && !IsAtCaseTerminator() && !IsAmpersandRedirection()))
        {
            operand = new ShellEmptyStatementSyntax();
        }

        return operand is not null;
    }

    private ShellStatementSyntax ParseSimpleCommand()
    {
        var elements = new List<ShellSyntaxNode>();
        var sawWord = false;
        var isDeclarationCommand = false;

        while (true)
        {
            AccumulateInlineTrivia();
            if (_lexer.IsAtEnd)
                break;

            var current = _lexer.Current;
            if (_lexer.IsAtLineBreak)
                break;

            if (current == '(' && sawWord && IsAtZshGlobGroup())
            {
                elements.Add(ParseWord());
                continue;
            }

            if (current is ';' or '|' or '(' or ')')
                break;

            if (current == '&' && !IsAmpersandRedirection())
                break;

            if (TryParseRedirection(out var redirection))
            {
                elements.Add(redirection);
                continue;
            }

            // An assignment prefixes the command. A declaration command such as `local` also takes array assignments
            // as arguments, which bash parses as assignments rather than as a word followed by a subshell.
            var subscriptEnd = -1;
            if ((!sawWord || (isDeclarationCommand && IsAtArrayAssignment())) && TryParseAssignment(isCommandPosition: !sawWord, out var assignment, out subscriptEnd))
            {
                elements.Add(assignment);
                continue;
            }

            if (IsWordTerminator(current) && !IsAtProcessSubstitution())
                break;

            var word = ParseWord(subscriptEnd);
            if (!sawWord)
            {
                isDeclarationCommand = IsDeclarationCommandName(word.UnquotedValue());
            }

            elements.Add(word);
            sawWord = true;
        }

        return elements.Count == 0 ? MissingCommand() : new ShellCommandSyntax(ParserHelpers.List(elements));
    }

    private ShellSkippedTextSyntax MissingCommand()
    {
        var (trivia, fullStart) = TakeTrivia();
        AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0001", "Expected a command.");

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([MissingToken(SyntaxKind.BareTextToken, fullStart, trivia)]));
    }

    // ---- command parts ----

    private bool IsDeclarationCommandName(string? name) => _options.Dialect.HasFeature(ShellDialectFeatures.Arrays) && name switch
    {
        "declare" or "typeset" or "local" or "export" or "readonly" => true,
        "alias" or "eval" or "let" => IsBash,
        "integer" or "float" => IsZsh,
        _ => false,
    };

    /// <summary>Returns whether an array assignment such as <c>name=(...)</c> starts at the current position.</summary>
    private bool IsAtArrayAssignment()
    {
        var text = _lexer.Text;
        var scan = FindAssignmentOperator(allowsBlanksInSubscript: false, out _);
        if (scan < 0)
            return false;

        if (text[scan] == '+')
        {
            scan = _lexer.SkipLineContinuations(scan + 1);
        }

        scan = _lexer.SkipLineContinuations(scan + 1);

        return scan < text.Length && text[scan] == '(';
    }

    /// <summary>Returns the position after the name characters from <paramref name="position"/>, and after a line continuation.</summary>
    private int SkipName(int position)
    {
        var text = _lexer.Text;
        while (true)
        {
            position = _lexer.SkipLineContinuations(position);
            if (position >= text.Length || !PosixLexer.IsNameCharacter(text[position]))
                return position;

            position++;
        }
    }

    /// <summary>
    /// Returns the position of the <c>=</c> or <c>+=</c> of an assignment starting at the current position, or -1 when
    /// no assignment starts there. In bash and zsh the name may carry a subscript, as in <c>a[i+1]=x</c>.
    /// </summary>
    /// <param name="allowsBlanksInSubscript">Whether the subscript can hold blanks, as in <c>a[i + 1]=x</c>.</param>
    /// <param name="subscriptEnd">Where the subscript ends, whether it belongs to an assignment or not, or -1.</param>
    private int FindAssignmentOperator(bool allowsBlanksInSubscript, out int subscriptEnd)
    {
        subscriptEnd = -1;
        var text = _lexer.Text;
        if (!PosixLexer.IsNameStart(_lexer.Current))
            return -1;

        var scan = SkipName(_lexer.Position);
        var hasArrays = _options.Dialect.HasFeature(ShellDialectFeatures.Arrays);
        if (scan < text.Length && text[scan] == '[' && hasArrays)
        {
            subscriptEnd = allowsBlanksInSubscript ? FindAssignmentSubscriptEnd(scan) : FindSubscriptEnd(scan, allowsBlanks: false);
            if (subscriptEnd < 0)
                return -1;

            scan = _lexer.SkipLineContinuations(subscriptEnd);
        }

        // `name+=value` appends in bash and zsh; plain `sh` only has `name=value`.
        if (hasArrays && _lexer.Matches(scan, "+="))
            return scan;

        return scan < text.Length && text[scan] == '=' ? scan : -1;
    }

    /// <summary>Returns the position just past the <c>]</c> matching the <c>[</c> at <paramref name="position"/>, or -1.</summary>
    /// <param name="position">The position of the <c>[</c>.</param>
    /// <param name="allowsBlanks">Whether the blanks and the operators are part of the subscript instead of ending the word.</param>
    private int FindSubscriptEnd(int position, bool allowsBlanks)
    {
        // A scan also answers for the brackets it goes through.
        var ends = _region.SubscriptEnds;
        if (ends.TryGetValue((position, allowsBlanks), out var end))
            return end;

        end = FindSubscriptEnd(position, allowsBlanks, out var openBrackets);
        foreach (var bracket in openBrackets)
        {
            ends[(bracket, allowsBlanks)] = -1;
        }

        return end;
    }

    /// <param name="position">The position of the <c>[</c>.</param>
    /// <param name="allowsBlanks">Whether the blanks and the operators are part of the subscript instead of ending the word.</param>
    /// <param name="openBrackets">The positions of the brackets that are not closed where the scan stopped.</param>
    private int FindSubscriptEnd(int position, bool allowsBlanks, out Stack<int> openBrackets)
    {
        var text = _lexer.Text;
        openBrackets = new Stack<int>();
        var scan = position;
        while (scan < text.Length)
        {
            var current = text[scan];
            if (current == '[')
            {
                openBrackets.Push(scan);
            }
            else if (current == ']')
            {
                _region.SubscriptEnds[(openBrackets.Pop(), allowsBlanks)] = scan + 1;
                if (openBrackets.Count is 0)
                    return scan + 1;
            }
            else if (!allowsBlanks && PosixLexer.IsWordBoundary(current) && current is not '(' and not ')')
            {
                // zsh subscript flags such as `a[(Re)x]` use parentheses.
                return -1;
            }
            else if (SkipQuotedOrSubstitution(scan) is var next && next > 0)
            {
                scan = next;
                continue;
            }

            scan++;
        }

        return -1;
    }

    /// <summary>
    /// Returns where the subscript starting at <paramref name="position"/> ends, or -1. In a place where bash expects an
    /// assignment, it reads up to the matching bracket, whatever is in between, and rejects the script when there is none.
    /// </summary>
    private int FindAssignmentSubscriptEnd(int position)
    {
        if (!IsBash || _region.HasUnclosedSubscript)
            return FindSubscriptEnd(position, allowsBlanks: false);

        var end = FindSubscriptEnd(position, allowsBlanks: true);
        if (end < 0)
        {
            // Reported once: looking for the end of each of them would take a quadratic time.
            _region.HasUnclosedSubscript = true;
            AddDiagnostic(_lexer.GetSourceSpan(position, 1), "SHELL0009", "Expected ']' to close the subscript.");
            end = FindSubscriptEnd(position, allowsBlanks: false);
        }

        return end;
    }

    private bool TryParseAssignment(bool isCommandPosition, [NotNullWhen(true)] out ShellSyntaxNode? assignment, out int subscriptEnd)
    {
        assignment = null;
        var scan = FindAssignmentOperator(isCommandPosition, out subscriptEnd);
        if (scan < 0)
            return false;

        subscriptEnd = -1;
        var isAppend = _lexer.Text[scan] == '+';
        var (trivia, _) = TakeTrivia();
        var (nameToken, nameParts) = ReadText(SyntaxKind.VariableNameToken, trivia, scan, TextMode.Arithmetic);
        var nameNodes = ParserHelpers.List(nameParts);

        var equalsToken = ReadOperatorToken(isAppend ? SyntaxKind.PlusEqualsToken : SyntaxKind.EqualsToken, isAppend ? 2 : 1);

        // The value binds tightly: `FOO= bar` assigns an empty value and runs `bar`.
        var valueStart = _lexer.SkipLineContinuations(_lexer.Position);
        if (valueStart < _lexer.Text.Length && _lexer.Text[valueStart] == '(' && _options.Dialect.HasFeature(ShellDialectFeatures.Arrays))
        {
            AccumulateInlineTrivia();
            assignment = ParseArrayAssignment(nameToken, nameNodes, equalsToken);

            return true;
        }

        var value = _lexer.IsAtEnd || (PosixLexer.IsWordBoundary(_lexer.Current) && !IsAtProcessSubstitution()) ? null : ParseWord();
        assignment = new ShellAssignmentSyntax(nameToken, nameNodes, equalsToken, value);

        return true;
    }

    private bool TryParseRedirection([NotNullWhen(true)] out ShellRedirectionSyntax? redirection)
    {
        redirection = null;

        var operatorStart = FindRedirectionOperator();
        if (IsProcessSubstitutionAt(operatorStart) || FindZshNumericRangeEnd(operatorStart) > 0)
            return false;

        var (kind, length) = ReadRedirectionOperatorKind(operatorStart);
        if (kind == SyntaxKind.None)
            return false;

        ScannedToken ioNumberToken = default;
        if (operatorStart > _lexer.Position)
        {
            var ioStart = _lexer.Position;
            var (trivia, _) = TakeTrivia();
            _lexer.Position = operatorStart;
            ioNumberToken = CreateTokenWithoutLineContinuations(SyntaxKind.IoNumberToken, ioStart, trivia);
        }

        var operatorToken = ReadOperatorToken(kind, length);

        // The operator ends the word in front of it, so a `#` right after it starts a comment.
        AccumulateTrivia(static lexer => lexer.ReadInlineTrivia(startsWord: true));
        ShellWordSyntax? target = null;
        var targetStart = _lexer.Position;
        if (!_lexer.IsAtEnd && (!PosixLexer.IsWordBoundary(_lexer.Current) || IsAtProcessSubstitution()))
        {
            target = ParseWord();
        }
        else
        {
            AddDiagnostic(operatorToken.Span, "SHELL0004", $"Expected a target after '{operatorToken.Text}'.");
        }

        redirection = new ShellRedirectionSyntax(ioNumberToken, operatorToken, target);
        if (kind is SyntaxKind.LessThanLessThanToken or SyntaxKind.LessThanLessThanDashToken && target is not null)
        {
            AddPendingHereDocument(target, targetStart, stripsTabs: kind == SyntaxKind.LessThanLessThanDashToken);
        }

        return true;
    }

    /// <summary>
    /// Returns the position after the file descriptor that can precede a redirection operator: a number, or in bash and zsh
    /// the name of the variable that receives one, as in <c>exec {fd}&gt;file</c>.
    /// </summary>
    private int FindRedirectionOperator()
    {
        var text = _lexer.Text;
        var scan = _lexer.Position;
        if (_lexer.Current == '{' && !IsPosixSh)
        {
            scan++;
            if (scan >= text.Length || !PosixLexer.IsNameStart(text[scan]))
                return _lexer.Position;

            scan = SkipName(scan);
            if (scan < text.Length && text[scan] == '[')
            {
                scan = FindSubscriptEnd(scan, allowsBlanks: false);
            }

            return scan > 0 && scan < text.Length && text[scan] == '}' ? _lexer.SkipLineContinuations(scan + 1) : _lexer.Position;
        }

        while (scan < text.Length && char.IsAsciiDigit(text[scan]))
        {
            scan = _lexer.SkipLineContinuations(scan + 1);
        }

        return scan;
    }

    private (SyntaxKind Kind, int Length) ReadRedirectionOperatorKind(int position)
    {
        var text = _lexer.Text;
        char At(int index) => index < text.Length ? text[index] : '\0';

        var second = _lexer.SkipLineContinuations(position + 1);

        return (At(position), At(second), At(_lexer.SkipLineContinuations(second + 1))) switch
        {
            ('<', '<', '<') when _options.Dialect.HasFeature(ShellDialectFeatures.HereString) => (SyntaxKind.LessThanLessThanLessThanToken, 3),
            ('<', '<', '-') => (SyntaxKind.LessThanLessThanDashToken, 3),
            ('<', '<', _) => (SyntaxKind.LessThanLessThanToken, 2),
            ('<', '&', _) => (SyntaxKind.LessThanAmpersandToken, 2),
            ('<', '>', _) => (SyntaxKind.LessThanGreaterThanToken, 2),
            ('<', _, _) => (SyntaxKind.LessThanToken, 1),
            ('>', '>', '!') when IsZsh => (SyntaxKind.GreaterThanGreaterThanToken, 3),
            ('>', '>', _) => (SyntaxKind.GreaterThanGreaterThanToken, 2),
            ('>', '&', _) => (SyntaxKind.GreaterThanAmpersandToken, 2),
            ('>', '|', _) => (SyntaxKind.GreaterThanPipeToken, 2),

            // zsh also spells the clobbering redirections with `!`.
            ('>', '!', _) when IsZsh => (SyntaxKind.GreaterThanPipeToken, 2),
            ('>', _, _) => (SyntaxKind.GreaterThanToken, 1),
            ('&', '>', '>') when !IsPosixSh => (SyntaxKind.AmpersandGreaterThanGreaterThanToken, 3),
            ('&', '>', _) when !IsPosixSh => (SyntaxKind.AmpersandGreaterThanToken, 2),
            _ => (SyntaxKind.None, 0),
        };
    }

    /// <summary>Returns whether <c>&amp;&gt;</c> starts here. In sh the <c>&amp;</c> is a separator of its own.</summary>
    private bool IsAmpersandRedirection() => _lexer.Current == '&' && _lexer.Peek(1) == '>' && !IsPosixSh;

    /// <summary>Whether the dialect is plain POSIX sh, which has none of the bash and zsh extensions.</summary>
    private bool IsPosixSh => !_options.Dialect.HasFeature(ShellDialectFeatures.ExtendedTest);

    private bool IsZsh => _options.Dialect.HasFeature(ShellDialectFeatures.ZshExtensions);

    private bool IsBash => !IsPosixSh && !IsZsh;

    private bool IsAndOrOperator() =>
        (_lexer.Current == '&' && _lexer.Peek(1) == '&') || (_lexer.Current == '|' && _lexer.Peek(1) == '|');

    private ScannedToken ReadSeparatorToken()
    {
        var kind = _lexer.Current == ';' ? SyntaxKind.SemicolonToken : SyntaxKind.AmpersandToken;

        return ReadOperatorToken(kind, length: 1);
    }

    private ScannedToken ReadOperatorToken(SyntaxKind kind, int length)
    {
        var (trivia, _) = TakeTrivia();
        var start = _lexer.Position;
        _lexer.Advance(length);

        return CreateTokenWithoutLineContinuations(kind, start, trivia);
    }

    /// <summary>
    /// Creates the token of the text read since <paramref name="start"/>. The shell removes the line continuations inside an
    /// operator, a keyword, or a name, so its value does not hold them.
    /// </summary>
    private ScannedToken CreateTokenWithoutLineContinuations(SyntaxKind kind, int start, GreenNode? leadingTrivia)
        => _lexer.CreateToken(kind, start, leadingTrivia, start, _lexer.GetTextWithoutLineContinuations(start, _lexer.Position));

    private ShellSkippedTextSyntax ConsumeUnexpectedCharacter()
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _lexer.Position;
        _lexer.Position = Math.Min(_lexer.Position + 1, _lexer.Text.Length);
        var token = _lexer.CreateToken(SyntaxKind.BadToken, start, trivia, fullStart);
        AddDiagnostic(token.Span, "SHELL0002", $"Unexpected '{token.Text}'.");

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([token]));
    }

    // ---- words ----

    /// <summary>Reads a word.</summary>
    /// <param name="subscriptEnd">
    /// Where the subscript the word starts with ends, or -1. Bash reads <c>a[1 2]b</c> as one word where it expects an
    /// assignment, although the blank ends the word anywhere else.
    /// </param>
    private ShellWordSyntax ParseWord(int subscriptEnd = -1)
    {
        var enclosingWordBraceDepth = _wordBraceDepth;
        _wordBraceDepth = 0;
        try
        {
            return ParseWordCore(subscriptEnd);
        }
        finally
        {
            _wordBraceDepth = enclosingWordBraceDepth;
        }
    }

    private ShellWordSyntax ParseWordCore(int subscriptEnd)
    {
        var parts = new List<ShellWordPartSyntax>();
        if (subscriptEnd > 0 && _lexer.Text.AsSpan(_lexer.Position, subscriptEnd - _lexer.Position).IndexOfAny(" \t\r\n;&|<>()") >= 0)
        {
            var (trivia, _) = TakeTrivia();
            AddTextParts(parts, SyntaxKind.BareTextToken, trivia, subscriptEnd, TextMode.Arithmetic);
        }

        while (!_lexer.IsAtEnd && (!IsWordTerminator(_lexer.Current) || IsAtProcessSubstitution() || IsAtZshGlobGroup()))
        {
            var (trivia, fullStart) = parts.Count == 0 ? TakeTrivia() : (null, _lexer.Position);

            var positionBefore = _lexer.Position;
            ParseWordPart(parts, trivia, fullStart);
            if (_lexer.Position == positionBefore)
            {
                _lexer.Position++;
            }
        }

        return new ShellWordSyntax(ParserHelpers.List(parts));
    }

    private void ParseWordPart(List<ShellWordPartSyntax> parts, GreenNode? leadingTrivia, int fullStart)
    {
        if (IsAtProcessSubstitution())
        {
            parts.Add(ParseProcessSubstitution(leadingTrivia));
            return;
        }

        var groupEnd = FindExtendedGlobEnd();
        if (groupEnd < 0 && IsAtZshGlobGroup())
        {
            groupEnd = FindGlobGroupEnd(_lexer.Position);
        }

        if (groupEnd < 0)
        {
            groupEnd = FindZshNumericRangeEnd(_lexer.Position);
        }

        if (groupEnd > 0)
        {
            AddTextParts(parts, SyntaxKind.BareTextToken, leadingTrivia, groupEnd, TextMode.Word);
            return;
        }

        switch (_lexer.Current)
        {
            case '\'':
                parts.Add(ParseSingleQuotedString(leadingTrivia, fullStart));
                break;
            case '"':
                parts.Add(ParseDoubleQuotedString(leadingTrivia, fullStart));
                break;
            case '`':
                parts.Add(ParseBackquoteSubstitution(leadingTrivia, fullStart));
                break;
            case '$':
                parts.Add(ParseDollarPart(leadingTrivia, fullStart));
                break;
            case '\\':
                parts.Add(ParseEscapeSequence(leadingTrivia, fullStart));
                break;
            case '*' or '?':
                ParseGlob(parts, leadingTrivia, fullStart);
                break;
            case '[' when FindBracketExpressionEnd() is > 0 and var bracketEnd:
                AddTextParts(parts, SyntaxKind.BracketExpressionToken, leadingTrivia, bracketEnd, TextMode.Word);
                break;
            default:
                parts.Add(ParseLiteralRun(leadingTrivia, fullStart));
                break;
        }
    }

    /// <summary>
    /// Returns the position just past a bash extended glob such as <c>@(a|b)</c> or <c>!(*.txt)</c> starting here, or
    /// -1 when there is none. The pattern holds <c>(</c> and <c>|</c>, which would otherwise end the word.
    /// </summary>
    private int FindExtendedGlobEnd()
    {
        // zsh reads `*(...)` as a glob qualifier and the other forms as a character followed by a glob group.
        if (IsPosixSh || IsZsh || _lexer.Current is not ('?' or '*' or '+' or '@' or '!') || _lexer.Peek(1) != '(')
            return -1;

        var openPosition = _lexer.GetPositionOf(1);
        if (!_region.ExtendedGlobEnds.TryGetValue(openPosition, out var end))
        {
            FindExtendedGlobEnds(openPosition);
            end = _region.ExtendedGlobEnds[openPosition];
        }

        return end;
    }

    /// <summary>
    /// Finds where the group at <paramref name="position"/> ends, and the ones it holds. Only its parentheses count: bash
    /// takes the blanks, the operators and the line breaks in between as they are, as in <c>@(a b|c;d)</c>.
    /// </summary>
    private void FindExtendedGlobEnds(int position)
    {
        var text = _lexer.Text;
        var openPositions = new Stack<int>();
        var scan = position;
        do
        {
            if (text[scan] == '(')
            {
                openPositions.Push(scan);
            }
            else if (text[scan] == ')')
            {
                // An empty group is not a pattern: `f+()` defines a function.
                var openPosition = openPositions.Pop();
                _region.ExtendedGlobEnds[openPosition] = scan == openPosition + 1 ? -1 : scan + 1;
            }
            else if (SkipQuotedOrSubstitution(scan) is > 0 and var next)
            {
                scan = next;
                continue;
            }

            scan++;
        }
        while (openPositions.Count > 0 && scan < text.Length);

        foreach (var openPosition in openPositions)
        {
            _region.ExtendedGlobEnds[openPosition] = -1;
        }
    }

    /// <summary>
    /// Returns whether a zsh glob group such as <c>(a|b)</c> starts here. zsh reads it as part of a word wherever a
    /// word can continue, which is also why <c>echo a (b)</c> is a single command there.
    /// </summary>
    private bool IsAtZshGlobGroup() => IsZsh && _lexer.Current == '(' && _regexParenDepth < 0 && FindGlobGroupEnd(_lexer.Position) > 0;

    /// <summary>
    /// Returns the position just past a zsh numeric range glob such as <c>&lt;-&gt;</c> or <c>&lt;1-10&gt;</c> starting at
    /// <paramref name="position"/>, or -1 when there is none. zsh reads it as a pattern rather than as two redirections.
    /// </summary>
    private int FindZshNumericRangeEnd(int position)
    {
        var text = _lexer.Text;
        if (!IsZsh || position >= text.Length || text[position] != '<')
            return -1;

        var scan = position + 1;
        while (scan < text.Length && char.IsAsciiDigit(text[scan]))
        {
            scan++;
        }

        if (scan >= text.Length || text[scan] != '-')
            return -1;

        scan++;
        while (scan < text.Length && char.IsAsciiDigit(text[scan]))
        {
            scan++;
        }

        return scan < text.Length && text[scan] == '>' ? scan + 1 : -1;
    }

    /// <summary>Returns the position just past the <c>)</c> matching the <c>(</c> at <paramref name="position"/>, or -1.</summary>
    /// <remarks>A pattern group ends on its line and holds no blanks, so neither ends up inside one.</remarks>
    private int FindGlobGroupEnd(int position)
    {
        var text = _lexer.Text;
        var depth = 0;
        var scan = position;
        while (scan < text.Length)
        {
            var current = text[scan];
            switch (current)
            {
                case '(':
                    depth++;
                    break;

                // `()` is not a pattern: after a word, zsh reads it as a function definition.
                case ')' when scan == position + 1:
                    return -1;

                case '<' when FindZshNumericRangeEnd(scan) is var rangeEnd && rangeEnd > 0:
                    scan = rangeEnd;
                    continue;

                case ' ' or '\t' when _patternDepth > 0:
                    break;

                case ')':
                    depth--;
                    if (depth == 0)
                        return scan + 1;

                    break;

                case ' ' or '\t' or '\r' or '\n' or ';' or '&' or '<' or '>':
                    return -1;

                default:
                    if (SkipQuotedOrSubstitution(scan) is var next && next > 0)
                    {
                        scan = next;
                        continue;
                    }

                    break;
            }

            scan++;
        }

        return -1;
    }

    private ShellLiteralWordPartSyntax ParseLiteralRun(GreenNode? leadingTrivia, int fullStart)
    {
        var start = _lexer.Position;
        while (!_lexer.IsAtEnd && !IsWordTerminator(_lexer.Current) && !IsWordPartStart(_lexer.Current) && FindExtendedGlobEnd() < 0 && FindZshNumericRangeEnd(_lexer.Position) < 0)
        {
            // The `<` that starts a process substitution does not end the word in a group of a regular expression.
            if (_regexParenDepth > 0 && _lexer.Current is '<' or '>' && IsAtProcessSubstitution())
                break;

            if (_regexParenDepth >= 0 && _lexer.Current is '(' or ')')
            {
                _regexParenDepth += _lexer.Current == '(' ? 1 : -1;
            }

            if (_lexer.Current == '{')
            {
                _wordBraceDepth++;
            }
            else if (_lexer.Current == '}' && _wordBraceDepth > 0)
            {
                _wordBraceDepth--;
            }

            _lexer.Position++;
        }

        if (_lexer.Position == start)
        {
            _lexer.Position++;
        }

        return new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia, fullStart));
    }

    private static bool IsWordPartStart(char value) => value is '\'' or '"' or '`' or '$' or '\\' or '*' or '?' or '[';

    private void ParseGlob(List<ShellWordPartSyntax> parts, GreenNode? leadingTrivia, int fullStart)
    {
        var start = _lexer.Position;
        SyntaxKind kind;
        if (_lexer.Current == '*' && _lexer.Peek(1) == '*')
        {
            // `**` matches across directory separators, so it is one glob rather than two.
            kind = SyntaxKind.AsteriskAsteriskToken;
            _lexer.Advance(2);
        }
        else
        {
            kind = _lexer.Current == '*' ? SyntaxKind.AsteriskToken : SyntaxKind.QuestionToken;
            _lexer.Position++;
        }

        // zsh allows a qualifier group directly after the pattern, as in `*(.)` or `foo*(N)`.
        if (_lexer.Current == '(' && _options.Dialect.HasFeature(ShellDialectFeatures.ZshExtensions) && FindGlobQualifierEnd() is var end && end > 0)
        {
            _lexer.Position = start;
            AddTextParts(parts, kind, leadingTrivia, end, TextMode.Word);
            return;
        }

        parts.Add(new ShellGlobSyntax(_lexer.CreateToken(kind, start, leadingTrivia, fullStart)));
    }

    /// <summary>Returns the position just past a balanced glob qualifier group, or -1 when it is not one.</summary>
    private int FindGlobQualifierEnd()
    {
        var text = _lexer.Text;
        var scan = _lexer.Position;
        var depth = 0;
        while (scan < text.Length)
        {
            var current = text[scan];
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                depth--;
                if (depth == 0)
                    return scan + 1;
            }
            else if (current is '\r' or '\n' or ' ' or '\t')
            {
                return -1;
            }

            scan++;
        }

        return -1;
    }

    /// <summary>
    /// Returns the position just past a bracket expression such as <c>[abc]</c>, or -1 when the <c>[</c> is not one.
    /// A lone <c>[</c> is the name of the <c>test</c> command, so a closing bracket has to appear in the same word.
    /// </summary>
    private int FindBracketExpressionEnd()
    {
        var text = _lexer.Text;
        var start = _lexer.Position;
        var scan = start + 1;

        // A scan that reached the end of the word without finding a `]` answers for every `[` in between.
        var (unclosedStart, unclosedEnd) = _region.UnclosedBrackets;
        if (start >= unclosedStart && start < unclosedEnd)
            return -1;

        // A leading `!` or `^` negates the set, and a `]` right after it is a literal member.
        if (scan < text.Length && text[scan] is '!' or '^')
        {
            scan++;
        }

        if (scan < text.Length && text[scan] == ']')
        {
            scan++;
        }

        while (scan < text.Length && text[scan] != ']' && !PosixLexer.IsWordBoundary(text[scan]))
        {
            scan = SkipQuotedOrSubstitution(scan) is > 0 and var next ? next : scan + 1;
        }

        if (scan < text.Length && text[scan] == ']')
            return scan + 1;

        _region.UnclosedBrackets = (start, scan);

        return -1;
    }

    /// <summary>
    /// Reads a backslash escape. Unquoted, a backslash escapes any character. Inside double quotes it is only
    /// special before <c>$</c>, <c>`</c>, <c>"</c>, <c>\</c>, and a line break; anywhere else it stays literal,
    /// so <c>"a\qb"</c> really is <c>a\qb</c>.
    /// </summary>
    private ShellEscapeSequenceSyntax ParseEscapeSequence(GreenNode? leadingTrivia, int fullStart, bool inDoubleQuotes = false)
    {
        var start = _lexer.Position;
        _lexer.Position++;
        string value;
        if (_lexer.IsAtEnd)
        {
            value = "\\";
        }
        else if (_lexer.GetLineBreakLength(_lexer.Position) is > 0 and var lineBreak)
        {
            // A backslash before a line break joins the two lines and contributes nothing to the word.
            if (lineBreak > 1 && !inDoubleQuotes)
            {
                ReportCarriageReturnInLineContinuation(_lexer.GetSourceSpan(start, 1));
            }

            _lexer.Position += lineBreak;
            value = string.Empty;
        }
        else if (inDoubleQuotes && _lexer.Current is not '$' and not '`' and not '"' and not '\\')
        {
            value = "\\" + _lexer.Current;
            _lexer.Position++;
        }
        else
        {
            value = _lexer.Current.ToString();
            _lexer.Position++;
        }

        return new ShellEscapeSequenceSyntax(_lexer.CreateToken(SyntaxKind.EscapeToken, start, leadingTrivia, fullStart, value));
    }

    /// <summary>Reads a string in single quotes.</summary>
    /// <param name="leadingTrivia">The trivia in front of the string.</param>
    /// <param name="fullStart">Where the trivia starts.</param>
    /// <param name="isExpanded">
    /// Whether the shell still expands the content, as it does in an arithmetic expression: <c>$(( '$(cmd)' ))</c> runs the
    /// command.
    /// </param>
    private ShellQuotedStringSyntax ParseSingleQuotedString(GreenNode? leadingTrivia, int fullStart, bool isExpanded = false)
    {
        var quoteStart = _lexer.Position;
        _lexer.Position++;
        var openToken = _lexer.CreateToken(SyntaxKind.SingleQuoteToken, quoteStart, leadingTrivia, fullStart);

        var contentStart = _lexer.Position;
        var contentEnd = _lexer.Text.IndexOf('\'', contentStart, StringComparison.Ordinal);
        if (contentEnd < 0)
        {
            contentEnd = _lexer.Text.Length;
        }

        GreenNode? content = null;
        if (isExpanded && _lexer.Text.AsSpan(contentStart, contentEnd - contentStart).IndexOfAny('$', '`') >= 0)
        {
            var parts = new TextParts(keepsAll: true);
            ReadExpandedText(parts, contentStart, contentEnd);
            content = ParserHelpers.List(parts.Parts);
        }
        else if (contentEnd > contentStart)
        {
            _lexer.Position = contentEnd;
            content = new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, contentStart, null, contentStart));
        }

        ScannedToken closeToken;
        if (_lexer.IsAtEnd)
        {
            AddDiagnostic(openToken.Span, "SHELL0003", "Unterminated single-quoted string.");
            closeToken = MissingToken(SyntaxKind.SingleQuoteToken, _lexer.SourcePosition);
        }
        else
        {
            var closeStart = _lexer.Position;
            _lexer.Position++;
            closeToken = _lexer.CreateToken(SyntaxKind.SingleQuoteToken, closeStart, null, closeStart);
        }

        return new ShellQuotedStringSyntax(openToken, content, closeToken);
    }

    /// <summary>
    /// Reads the bash and zsh <c>$'...'</c> form. Unlike a plain single-quoted string it resolves ANSI-C escapes, so
    /// <c>$'a\tb'</c> holds a real tab.
    /// </summary>
    private ShellQuotedStringSyntax ParseAnsiCQuotedString(GreenNode? leadingTrivia)
    {
        var quoteStart = _lexer.Position;
        _lexer.Advance(2);
        var openToken = CreateTokenWithoutLineContinuations(SyntaxKind.DollarSingleQuoteToken, quoteStart, leadingTrivia);

        var contentStart = _lexer.Position;
        var value = AnsiCString.Decode(_lexer.Text, contentStart, IsZsh, out var contentEnd);
        var terminated = contentEnd < _lexer.Text.Length;
        _lexer.Position = contentEnd;
        ShellWordPartSyntax? content = contentEnd > contentStart
            ? new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, contentStart, null, contentStart, value))
            : null;

        ScannedToken closeToken;
        if (!terminated)
        {
            AddDiagnostic(openToken.Span, "SHELL0003", "Unterminated quoted string.");
            closeToken = MissingToken(SyntaxKind.SingleQuoteToken, _lexer.SourcePosition);
        }
        else
        {
            var closeStart = _lexer.Position;
            _lexer.Position++;
            closeToken = _lexer.CreateToken(SyntaxKind.SingleQuoteToken, closeStart, null, closeStart);
        }

        return new ShellQuotedStringSyntax(openToken, (GreenNode?)content, closeToken);
    }

    private ShellQuotedStringSyntax ParseDoubleQuotedString(
        GreenNode? leadingTrivia,
        int fullStart,
        SyntaxKind openKind = SyntaxKind.DoubleQuoteToken)
    {
        var quoteStart = _lexer.Position;
        _lexer.Advance(openKind == SyntaxKind.DollarDoubleQuoteToken ? 2 : 1);
        _ = fullStart;
        var openToken = CreateTokenWithoutLineContinuations(openKind, quoteStart, leadingTrivia);

        var parts = new List<ShellWordPartSyntax>();
        while (!_lexer.IsAtEnd && _lexer.Current != '"')
        {
            var positionBefore = _lexer.Position;
            parts.Add(_lexer.Current switch
            {
                '\\' => ParseEscapeSequence(null, _lexer.Position, inDoubleQuotes: true),
                '`' => ParseBackquoteSubstitution(null, _lexer.Position, inDoubleQuotes: true),
                '$' => ParseDollarPart(null, _lexer.Position, inDoubleQuotes: true),
                _ => ParseDoubleQuotedLiteral(),
            });

            if (_lexer.Position == positionBefore)
            {
                _lexer.Position++;
            }
        }

        ScannedToken closeToken;
        if (_lexer.IsAtEnd)
        {
            AddDiagnostic(openToken.Span, "SHELL0003", "Unterminated double-quoted string.");
            closeToken = MissingToken(SyntaxKind.DoubleQuoteToken, _lexer.SourcePosition);
        }
        else
        {
            var closeStart = _lexer.Position;
            _lexer.Position++;
            closeToken = _lexer.CreateToken(SyntaxKind.DoubleQuoteToken, closeStart, null, closeStart);
        }

        return new ShellQuotedStringSyntax(openToken, ParserHelpers.List(parts), closeToken);
    }

    private ShellLiteralWordPartSyntax ParseDoubleQuotedLiteral()
    {
        var start = _lexer.Position;
        while (!_lexer.IsAtEnd && _lexer.Current is not '"' and not '\\' and not '`' and not '$')
        {
            _lexer.Position++;
        }

        return new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, null, start));
    }

    private ShellWordPartSyntax ParseDollarPart(GreenNode? leadingTrivia, int fullStart, bool inDoubleQuotes = false)
    {
        var next = _lexer.Peek(1);

        // Inside double quotes `$'` and `$"` are not quoting: `"a$"` is the text `a$`.
        if (next == '\'' && !inDoubleQuotes && _options.Dialect.HasFeature(ShellDialectFeatures.DollarQuoting))
            return ParseAnsiCQuotedString(leadingTrivia);

        if (next == '"' && !inDoubleQuotes && _options.Dialect.HasFeature(ShellDialectFeatures.DollarQuoting))
            return ParseDoubleQuotedString(leadingTrivia, fullStart, SyntaxKind.DollarDoubleQuoteToken);

        if (next == '(' && _lexer.Peek(2) == '(' && _options.Dialect.HasFeature(ShellDialectFeatures.ArithmeticExpansion)
            && FindArithmeticEnd(_lexer.GetPositionOf(2) + 1) is >= 0 and var arithmeticEnd)
        {
            return ParseArithmeticExpansion(leadingTrivia, SyntaxKind.DollarOpenParenToken, 3, arithmeticEnd, SyntaxKind.CloseParenToken, "))");
        }

        if (next == '(')
            return ParseCommandSubstitution(leadingTrivia, SyntaxKind.DollarOpenParenToken, ')', SyntaxKind.CloseParenToken);

        // The form that bash had before `$(( ))`, and that it still accepts.
        if (next == '[' && !IsPosixSh)
        {
            var bracketEnd = FindSubscriptEnd(_lexer.GetPositionOf(1), allowsBlanks: true);

            return ParseArithmeticExpansion(leadingTrivia, SyntaxKind.DollarOpenBracketToken, 2, bracketEnd > 0 ? bracketEnd - 1 : _lexer.Text.Length, SyntaxKind.CloseBracketToken, "]");
        }

        // `${ cmd; }` and `${| cmd; }` run the commands in the current shell.
        if (next == '{' && !IsPosixSh && _lexer.Peek(2) is ' ' or '\t' or '\r' or '\n' or '|')
        {
            return ParseCommandSubstitution(leadingTrivia, _lexer.Peek(2) == '|' ? SyntaxKind.DollarOpenBracePipeToken : SyntaxKind.DollarOpenBraceToken, '}', SyntaxKind.CloseBraceToken);
        }

        if (next == '{')
            return ParseBracedVariableReference(leadingTrivia, fullStart, inDoubleQuotes);

        if (PosixLexer.IsNameStart(next) || PosixLexer.IsSpecialParameter(next))
            return ParseSimpleVariableReference(leadingTrivia, fullStart);

        // A bare '$' is literal text.
        var start = _lexer.Position;
        _lexer.Position++;

        return new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia, fullStart));
    }

    private ShellVariableReferenceSyntax ParseSimpleVariableReference(GreenNode? leadingTrivia, int fullStart)
    {
        _expansionCount++;
        var dollarStart = _lexer.Position;
        _lexer.Position++;
        var dollarToken = _lexer.CreateToken(SyntaxKind.DollarToken, dollarStart, leadingTrivia, fullStart);

        var nameStart = _lexer.Position;
        var firstCharacter = _lexer.SkipLineContinuations(nameStart);
        _lexer.Position = firstCharacter + 1;
        if (PosixLexer.IsNameStart(_lexer.Text[firstCharacter]))
        {
            while (_lexer.SkipLineContinuations(_lexer.Position) is var next && next < _lexer.Text.Length && PosixLexer.IsNameCharacter(_lexer.Text[next]))
            {
                _lexer.Position = next + 1;
            }
        }

        var nameToken = CreateTokenWithoutLineContinuations(SyntaxKind.VariableNameToken, nameStart, leadingTrivia: null);

        return new ShellVariableReferenceSyntax(dollarToken, openBraceToken: null, nameToken, nameParts: null, closeBraceToken: null);
    }

    private ShellWordPartSyntax ParseCommandSubstitution(GreenNode? leadingTrivia, SyntaxKind openKind, char close, SyntaxKind closeKind)
    {
        var start = _lexer.Position;
        _lexer.Advance(SyntaxFacts.GetText(openKind).Length);
        var openToken = CreateTokenWithoutLineContinuations(openKind, start, leadingTrivia);

        if (!TryEnterRecursion(openToken.Span))
            return new ShellLiteralWordPartSyntax(ConsumeRestAsText(start, leadingTrivia));

        var (statements, closeToken) = ReadSubstitution(openToken, close, closeKind, "SHELL0006", "Unterminated command substitution.");
        _depth--;

        return new ShellCommandSubstitutionSyntax(openToken, statements, closeToken);
    }

    /// <summary>Reads the statements of a substitution and the character that closes it.</summary>
    private (GreenNode Statements, ScannedToken CloseToken) ReadSubstitution(ScannedToken openToken, char close, SyntaxKind closeKind, string id, string message)
    {
        var body = ReadBody(() =>
        {
            _commandCount++;
            var outerHereDocuments = EnterHereDocumentScope(close);

            // As in a brace group, zsh needs no separator in front of the `}`.
            _zshBraceDepth += close == '}' ? 1 : 0;
            var statements = ParseStatementList(ParseContext.UntilCharacter(close));
            _zshBraceDepth -= close == '}' ? 1 : 0;
            var closeToken = ReadSubstitutionCloseToken(openToken, close, closeKind, id, message);

            return (statements, closeToken, ExitHereDocumentScope(outerHereDocuments, closeToken));
        });

        // In bash, the body of a here-document that is still not read starts after the line that ends the substitution.
        if (IsBash)
        {
            _nestedHereDocuments.AddRange(body.HereDocuments);
        }

        return (body.Content, body.CloseToken);
    }

    /// <summary>
    /// Reads the character that closes a substitution, or reports it missing. The list inside can also stop at a
    /// keyword that closes an enclosing construct, as in <c>{ echo $(date; }</c>, which must not be taken for it.
    /// </summary>
    private ScannedToken ReadSubstitutionCloseToken(ScannedToken openToken, char close, SyntaxKind kind, string id, string message)
    {
        var (trivia, closeFullStart) = TakeTrivia();
        if (_lexer.Current != close || _lexer.IsAtEnd)
        {
            AddDiagnostic(openToken.Span, id, message);

            return MissingToken(kind, closeFullStart, trivia);
        }

        var closeStart = _lexer.Position;
        _lexer.Position++;

        return _lexer.CreateToken(kind, closeStart, trivia, closeFullStart);
    }

    private ShellWordPartSyntax ParseBackquoteSubstitution(GreenNode? leadingTrivia, int fullStart, bool inDoubleQuotes = false)
    {
        var start = _lexer.Position;
        _lexer.Position++;
        var openToken = _lexer.CreateToken(SyntaxKind.BacktickToken, start, leadingTrivia, fullStart);

        if (!TryEnterRecursion(openToken.Span))
            return new ShellLiteralWordPartSyntax(ConsumeRestAsText(start, leadingTrivia));

        var body = ReadBody(() =>
        {
            _commandCount++;
            var outerHereDocuments = EnterHereDocumentScope('\0');
            ShellStatementListSyntax statements;
            if (FindBackquoteEnd(_lexer.Position) is >= 0 and var end)
            {
                // The shell looks for the closing backquote first, whatever the quotes and the comments in between, and
                // parses the text it delimits without its first level of backslashes.
                var region = EnterRegion(_lexer.EnterBackquotedRegion(_lexer.Position, end, inDoubleQuotes));
                statements = ParseStatementList(ParseContext.TopLevel);
                LeaveRegion(region, end);
            }
            else
            {
                statements = ParseStatementList(ParseContext.TopLevel);
            }

            var closeToken = ReadSubstitutionCloseToken(openToken, '`', SyntaxKind.BacktickToken, "SHELL0006", "Unterminated command substitution.");

            return (statements, closeToken, ExitHereDocumentScope(outerHereDocuments, closeToken));
        });
        _depth--;

        return new ShellCommandSubstitutionSyntax(openToken, body.Content, body.CloseToken);
    }

    /// <summary>
    /// Returns the position of the <c>))</c> that closes an arithmetic construct whose text starts at
    /// <paramref name="position"/>, or -1 when a <c>)</c> closes it alone. bash then reads the text as a command
    /// substitution or a subshell that happens to start with a subshell, as in <c>$((cd /tmp); ls)</c>.
    /// Running off the end returns the end of the text, so an unterminated construct is still arithmetic.
    /// </summary>
    private int FindArithmeticEnd(int position)
    {
        if (!_region.ArithmeticEnds.TryGetValue(position, out var end))
        {
            end = FindArithmeticEndCore(position);
            _region.ArithmeticEnds[position] = end;
        }

        return end;
    }

    private int FindArithmeticEndCore(int position)
    {
        var text = _lexer.Text;
        var depth = 0;
        var scan = position;
        while (scan < text.Length)
        {
            var current = text[scan];
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                if (depth == 0)
                    return _lexer.Matches(scan, "))") ? scan : -1;

                depth--;
            }
            else if (SkipQuotedOrSubstitution(scan) is var next && next > 0)
            {
                scan = next;
                continue;
            }

            scan++;
        }

        return text.Length;
    }

    private ShellWordPartSyntax ParseArithmeticExpansion(GreenNode? leadingTrivia, SyntaxKind openKind, int openLength, int expressionEnd, SyntaxKind closeKind, string close)
    {
        _expansionCount++;
        var start = _lexer.Position;
        _lexer.Advance(openLength);
        var openToken = CreateTokenWithoutLineContinuations(openKind, start, leadingTrivia);

        // `$(( ))` nests like `$( )` does, so it needs the same depth guard.
        if (!TryEnterRecursion(openToken.Span))
            return new ShellLiteralWordPartSyntax(ConsumeRestAsText(start, leadingTrivia));

        var body = ReadBody(() =>
        {
            var expression = ParseArithmeticExpression(openToken, expressionEnd);

            // Whatever trivia the expression left pending sits between it and `))`, so the close token owns it.
            if (_lexer.Matches(_lexer.Position, close))
                return (expression, ReadOperatorToken(closeKind, close.Length), []);

            AddDiagnostic(openToken.Span, "SHELL0007", "Unterminated arithmetic expansion.");
            var (closeTrivia, closeFullStart) = TakeTrivia();

            return (expression, MissingToken(closeKind, closeFullStart, closeTrivia), []);
        });

        _depth--;

        return new PosixArithmeticExpansionSyntax(openToken, body.Content, body.CloseToken);
    }

    // ---- helpers ----

    /// <summary>Returns whether <paramref name="value"/> ends a word here.</summary>
    private bool IsWordTerminator(char value)
    {
        // Inside a `=~` pattern the regular expression grammar wins: `(`, `|`, and everything up to the `)` that closes
        // an open group belong to the pattern. A `)` that closes nothing still ends it, so `[[ (a =~ b) ]]` keeps its
        // group, and so does the `]]` that a group left open would hide.
        if (_regexParenDepth >= 0)
        {
            if (value is '(' or '|')
                return false;

            if (_regexParenDepth > 0)
                return value == ']' && IsAtConditionalEnd(_lexer.Position);
        }

        if (PosixLexer.IsWordBoundary(value))
            return !(value == '<' && FindZshNumericRangeEnd(_lexer.Position) > 0);

        // Inside a zsh brace group a `}` closes the group even mid-word, so `{ echo a}` is complete, but only when a
        // delimiter follows it: `{ echo {a,b}x }` and `{ echo a}b }` keep the brace in the word.
        // A brace the word itself opened, as in `-{i,x}`, is closed by it instead.
        return value == '}' && _zshBraceDepth > 0 && IsZsh && _wordBraceDepth == 0 && PosixLexer.IsWordBoundary(_lexer.Peek(1));
    }

    private bool IsAtStop(ParseContext context)
    {
        if (context.StopCharacter != '\0' && _lexer.Current == context.StopCharacter)
            return true;

        if (context.StopAtCaseTerminator && IsAtCaseTerminator())
            return true;

        return context.StopWords is { Length: > 0 } stopWords && PeekBareWord() is { } word && Array.IndexOf(stopWords, word) >= 0;
    }

    /// <summary>
    /// Returns <see langword="true"/> at <c>;;</c>, <c>;&amp;</c>, <c>;;&amp;</c>, or the zsh <c>;|</c>, which only
    /// end a case clause.
    /// </summary>
    private bool IsAtCaseTerminator() => _lexer.Current == ';' && (_lexer.Peek(1) is ';' or '&' || (_lexer.Peek(1) == '|' && IsZsh));

    /// <summary>Returns the case terminator at the current position; <c>;;&amp;</c> is bash only.</summary>
    private (SyntaxKind Kind, int Length) GetCaseTerminator() => (_lexer.Peek(1), _lexer.Peek(2)) switch
    {
        (';', '&') when _options.Dialect.HasFeature(ShellDialectFeatures.ExtendedTest) && !IsZsh => (SyntaxKind.SemicolonSemicolonAmpersandToken, 3),
        (';', _) => (SyntaxKind.SemicolonSemicolonToken, 2),
        ('|', _) => (SyntaxKind.SemicolonPipeToken, 2),
        _ => (SyntaxKind.SemicolonAmpersandToken, 2),
    };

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

    /// <summary>Folds the text from <paramref name="start"/> into a single token so a too-deeply-nested script still round-trips.</summary>
    private ScannedToken ConsumeRestAsText(int start, GreenNode? leadingTrivia)
    {
        _lexer.Position = _lexer.Text.Length;

        return _lexer.CreateToken(SyntaxKind.BadToken, start, leadingTrivia, start);
    }

    private void AccumulateInlineTrivia() => AccumulateTrivia(static lexer => lexer.ReadInlineTrivia());

    /// <summary>
    /// Reads blanks, comments, and line breaks. A here-document that is still pending starts after the first line break; the
    /// places where a script can hold one read it before they call this.
    /// </summary>
    private void AccumulateStatementTrivia()
    {
        if (AccumulateTrivia(static lexer => lexer.ReadStatementTrivia()))
        {
            ReportMisplacedHereDocuments();
        }
    }

    /// <summary>Reports the here-documents whose body starts at a line break where the tree has no place for it.</summary>
    private void ReportMisplacedHereDocuments()
    {
        foreach (var hereDocument in TakePendingHereDocuments())
        {
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0018", $"The body of the here-document that ends with '{hereDocument.Delimiter}' is expected here, inside a construct where it is not supported.");
        }
    }

    /// <summary>Reads the trivia of an expression between parentheses. A here-document only starts after the line that ends it.</summary>
    private void AccumulateArithmeticTrivia() => AccumulateTrivia(static lexer => lexer.ReadArithmeticTrivia());

    /// <returns>Whether a line break was read.</returns>
    private bool AccumulateTrivia(Func<PosixLexer, GreenNode?> read)
    {
        if (_pendingTrivia.Count == 0)
        {
            _pendingTriviaStart = _lexer.SourcePosition;
        }

        var count = _pendingTrivia.Count;
        var position = _lexer.SourcePosition;
        AddTrivia(read(_lexer));

        var crossedLineBreak = false;
        for (var index = count; index < _pendingTrivia.Count; index++)
        {
            if (_pendingTrivia[index] is not { } trivia)
                continue;

            crossedLineBreak |= trivia.RawKind == (int)SyntaxKind.EndOfLineTrivia;
            if (trivia.RawKind == (int)SyntaxKind.LineContinuationTrivia && trivia.FullWidth > 2)
            {
                ReportCarriageReturnInLineContinuation(new TextSpan(position, 1));
            }

            position += trivia.FullWidth;
        }

        return crossedLineBreak;
    }

    /// <summary>
    /// A backslash only joins two lines when the line feed directly follows it. The shells that ignore the carriage returns,
    /// such as Git Bash, join them; elsewhere the next line is a command of its own.
    /// </summary>
    private void ReportCarriageReturnInLineContinuation(TextSpan backslash)
        => AddDiagnostic(backslash, "SHELL0017", "A carriage return follows this backslash, so it does not join the lines on Linux.", DiagnosticSeverity.Warning);

    /// <summary>Adds a green trivia node to the pending buffer as the pieces it was built from.</summary>
    private void AddTrivia(GreenNode? trivia)
    {
        if (trivia is null)
            return;

        if (!trivia.IsList)
        {
            _pendingTrivia.Add(trivia);
            return;
        }

        for (var index = 0; index < trivia.SlotCount; index++)
        {
            _pendingTrivia.Add(trivia.GetSlot(index));
        }
    }

    private (GreenNode? Trivia, int FullStart) TakeTrivia()
    {
        if (_pendingTrivia.Count == 0)
            return (null, _lexer.SourcePosition);

        var trivia = GreenFactory.List(CollectionsMarshal.AsSpan(_pendingTrivia));
        var start = _pendingTriviaStart;
        _pendingTrivia.Clear();

        return (trivia, start);
    }

    private static ScannedToken MissingToken(SyntaxKind kind, int position, GreenNode? leadingTrivia = null)
    {
        return new ScannedToken(kind, string.Empty, string.Empty, isMissing: true, leadingTrivia: leadingTrivia, fullStart: position);
    }

    private void AddDiagnostic(TextSpan span, string id, string message, DiagnosticSeverity severity = DiagnosticSeverity.Error)
    {
        _diagnostics.Add(new Diagnostic(id, message, severity, new Location(span, _lexer.Source)));
    }
}
