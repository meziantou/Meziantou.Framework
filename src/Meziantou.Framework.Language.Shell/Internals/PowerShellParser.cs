using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>Parser for the PowerShell family. Never throws; unrecognized text is kept as skipped text plus a diagnostic.</summary>
internal sealed partial class PowerShellParser
{
    private readonly PowerShellLexer _lexer;
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly ShellParseOptions _options;
    private readonly List<GreenNode?> _pendingTrivia = [];
    private int _pendingTriviaStart;
    private int _depth;
    private int _lineBreakTriviaEnd = -1;

    // Where the `&` that runs the value of an assignment or of a `return` in the background ends. It ends the statement.
    private int _backgroundOperatorEnd = -1;

    // The number of `workflow` definitions the parser is in, which is where Windows PowerShell has `foreach -parallel`.
    private int _workflowDepth;

    // The deepest nesting a TryEnterRecursion call started from, which tells whether a speculative parse reached the limit.
    private int _deepestRecursion = -1;

    // The hash literal keys that turned out to be followed by no `=`. Each failed key is read again as statements, so
    // without this a key that nests another hash literal would be parsed twice per level of nesting.
    private readonly Dictionary<HashKeyStart, FailedHashKey> _failedHashKeys = [];

    public PowerShellParser(SourceText source, ShellParseOptions options)
    {
        _options = options;
        _lexer = new PowerShellLexer(source, options.Dialect, _diagnostics);
    }

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>Whether the dialect is PowerShell 7, as opposed to Windows PowerShell 5.1.</summary>
    private bool IsPowerShellCore => _options.Dialect.HasFeature(ShellDialectFeatures.PipelineChainOperators);

    public ShellScriptSyntax ParseScript()
    {
        var statements = ParseStatementList(stopCharacter: '\0', StatementListKind.Script);
        var (trivia, fullStart) = TakeTrivia();
        var endOfFileToken = new ScannedToken(SyntaxKind.EndOfFileToken, string.Empty, string.Empty, leadingTrivia: trivia, fullStart: fullStart);

        return new ShellScriptSyntax(statements, endOfFileToken);
    }

    // ---- statements ----

    /// <summary>What a statement list is the body of, which decides what it may contain.</summary>
    private enum StatementListKind
    {
        /// <summary>A whole script: <c>using</c> statements, then a script body.</summary>
        Script,

        /// <summary>The body of a script block or function: either named blocks or plain statements, never both.</summary>
        ScriptBlock,

        /// <summary>The body of a function that has parameters after its name, which rules out a <c>param</c> block.</summary>
        FunctionBodyWithParameters,

        /// <summary>The body of a class method, which cannot have a <c>param</c> block or named blocks.</summary>
        MethodBody,

        /// <summary>The inside of <c>$( )</c> or <c>@( )</c>, or the block of a statement such as <c>if</c>.</summary>
        SubExpression,
    }

    private ShellStatementListSyntax ParseStatementList(char stopCharacter, StatementListKind kind = StatementListKind.SubExpression)
    {
        var statements = new List<ShellStatementSyntax>();
        var separators = new List<ScannedToken>();

        // A script body opens with its `using` statements and `param` block. What comes first after them decides
        // whether the body is made of named blocks (`begin { } process { }`) or of plain statements.
        var hasBody = kind is StatementListKind.Script or StatementListKind.ScriptBlock or StatementListKind.FunctionBodyWithParameters;
        var inPreamble = hasBody;
        var usingAllowed = kind == StatementListKind.Script;
        var hasParamBlock = false;
        HashSet<string>? namedBlocks = null;

        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || (stopCharacter != '\0' && _lexer.Current == stopCharacter))
                break;

            var positionBefore = _lexer.Position;

            // Only `;` separates statements. A leading `,` is the unary array operator, as in `$a = ,1`.
            if (_lexer.Current == ';')
            {
                // In `; param($a)`, `param` is a command, although `; begin { }` still is a named block.
                if (statements.Count == 0)
                {
                    hasParamBlock = true;
                    usingAllowed = false;
                }

                AddSeparator(statements, separators, ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1));

                continue;
            }

            ShellStatementSyntax statement;
            if (_lexer.Current is ')' or '}')
            {
                // A closing character that does not close this list closes nothing at all.
                statement = ConsumeUnexpectedCharacter();
            }
            else
            {
                var keyword = PeekKeyword();
                var isNamedBlock = hasBody && IsNamedBlockKeyword(keyword);

                // Only the first `param (…)` of a body declares its parameters, and only when nothing but `using` statements
                // precede it; anywhere else `param` is a command.
                var isParamBlock = inPreamble && !hasParamBlock && IsParamBlockStart(keyword);
                hasParamBlock |= isParamBlock;
                if (inPreamble && !isParamBlock && !(keyword == "using" && usingAllowed))
                {
                    inPreamble = false;
                    if (isNamedBlock)
                    {
                        namedBlocks = new HashSet<string>(StringComparer.Ordinal);
                    }
                }

                if (keyword == "using" && !usingAllowed)
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, keyword.Length), "SHELL0024", "A 'using' statement must appear before any other statement in a script.");
                }
                else if (keyword != "using")
                {
                    usingAllowed = false;
                }

                if (isParamBlock)
                {
                    if (kind == StatementListKind.FunctionBodyWithParameters)
                    {
                        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0029", "The function already declares its parameters after its name.");
                    }

                    statement = ParseParamBlock(ParseAttributeList());
                }
                else if (namedBlocks is not null && isNamedBlock)
                {
                    if (!namedBlocks.Add(keyword!))
                    {
                        AddDiagnostic(new TextSpan(_lexer.Position, keyword!.Length), "SHELL0029", $"The script block already has a '{keyword}' block.");
                    }

                    statement = ParseNamedBlock(keyword!);
                }
                else
                {
                    if (namedBlocks is not null)
                    {
                        // Once a body is made of named blocks, nothing else may stand beside them.
                        AddUnexpectedTokenDiagnostic();
                    }
                    else if (kind == StatementListKind.MethodBody && statements.Count == 0 && (IsNamedBlockKeyword(keyword) || IsParamBlockStart(keyword)))
                    {
                        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0002", "The body of a method cannot have a 'param' block or named blocks.");
                    }

                    statement = ParseStatement(keyword);
                }
            }

            AddStatement(statements, separators, statement);

            // The `&` of `$a = b &` belongs to the value, and it ends the statement.
            var isTerminated = _backgroundOperatorEnd == _lexer.Position;
            AccumulateInlineTrivia();
            if (!_lexer.IsAtEnd && _lexer.Current == ';')
            {
                separators.Add(ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1));
            }
            else if (_lexer.Current == '&' && _lexer.Peek(1) != '&' && RequiresTerminator(statement) && statement.Kind != SyntaxKind.PowerShellUsingStatement)
            {
                // `Start-Job … &` runs the pipeline in the background, which PowerShell 7 introduced.
                var separator = ReadOperatorToken(SyntaxKind.AmpersandToken, length: 1);
                if (!IsPowerShellCore)
                {
                    AddDiagnostic(separator.Span, "SHELL0002", "The '&' background operator requires PowerShell 7.");
                }

                separators.Add(separator);
            }
            else if ((_lexer.Current, _lexer.Peek(1)) is ('&', '&') or ('|', '|'))
            {
                // Only reachable where pipeline chains do not exist; keeping the operator lets the text round-trip.
                var separator = ReadOperatorToken(_lexer.Current == '&' ? SyntaxKind.AmpersandAmpersandToken : SyntaxKind.PipePipeToken, length: 2);
                AddDiagnostic(separator.Span, "SHELL0002", IsPowerShellCore ? $"Unexpected token '{separator.Text}'." : $"The '{separator.Text}' operator requires PowerShell 7.");
                separators.Add(separator);
            }
            else if (!isTerminated && !IsAtStatementEnd(stopCharacter) && RequiresTerminator(statement))
            {
                // `$x = 1 2` and `Get-Date) ` leave something on the line that no statement can start with here.
                AddUnexpectedTokenDiagnostic();
            }

            if (_lexer.Position == positionBefore)
            {
                AddStatement(statements, separators, ConsumeUnexpectedCharacter());
            }
        }

        return new ShellStatementListSyntax(ParserHelpers.Separated(statements, separators));
    }

    /// <summary>
    /// Adds a statement to a list. <c>SeparatorTokens[i]</c> follows <c>Statements[i]</c>, so a statement that a line
    /// break ended rather than a <c>;</c> still needs a placeholder; without one the next <c>;</c> would be rebuilt
    /// against the wrong statement.
    /// </summary>
    private void AddStatement(List<ShellStatementSyntax> statements, List<ScannedToken> separators, ShellStatementSyntax statement)
    {
        while (separators.Count < statements.Count)
        {
            separators.Add(MissingToken(SyntaxKind.SemicolonToken, _lexer.Position));
        }

        statements.Add(statement);
    }

    /// <summary>Adds a <c>;</c> that stands on its own to a statement list, after the statement in front of it.</summary>
    private static void AddSeparator(List<ShellStatementSyntax> statements, List<ScannedToken> separators, ScannedToken separator)
    {
        while (separators.Count + 1 < statements.Count)
        {
            separators.Add(MissingToken(SyntaxKind.SemicolonToken, separator.FullSpan.Start));
        }

        if (separators.Count == statements.Count)
        {
            // An empty statement is legal, so `;; Get-Date` is not an error.
            statements.Add(new ShellEmptyStatementSyntax());
        }

        separators.Add(separator);
    }

    private bool IsNamedBlockKeyword(string? keyword) => keyword switch
    {
        "begin" or "process" or "end" or "dynamicparam" => true,
        "clean" => _options.Dialect.HasFeature(ShellDialectFeatures.CleanBlock),
        _ => false,
    };

    /// <summary>Returns whether a <c>param</c> block, possibly preceded by attributes, starts at the current position.</summary>
    private bool IsParamBlockStart(string? keyword)
    {
        if (keyword == "param")
            return _lexer.SkipTrivia(_lexer.Position + keyword.Length, includeLineBreaks: true) is var next && next < _lexer.Text.Length && _lexer.Text[next] == '(';

        return _lexer.Current == '[' && PeekKeywordAfterAttributes() == "param";
    }

    /// <summary>Returns whether nothing but the end of the statement follows on the current line.</summary>
    private bool IsAtStatementEnd(char stopCharacter)
    {
        if (_lexer.IsAtEnd || IsAtLineBreak() || FollowsLineBreakTrivia())
            return true;

        return _lexer.Current is ';' or ')' or '}' || (stopCharacter != '\0' && _lexer.Current == stopCharacter);
    }

    private bool IsAtLineBreak() => !_lexer.IsAtEnd && SourceText.GetLineBreakLength(_lexer.Text, _lexer.Position) > 0;

    /// <summary>
    /// Returns whether <paramref name="statement"/> is a pipeline, which has to be ended by a line break or a
    /// <c>;</c>. A statement that ends with a block, such as <c>if ($a) { } Get-Date</c>, needs no terminator.
    /// </summary>
    private static bool RequiresTerminator(ShellStatementSyntax statement) => statement.Kind is
        SyntaxKind.Command or SyntaxKind.Pipeline or SyntaxKind.CommandList or SyntaxKind.PowerShellExpressionStatement
        or SyntaxKind.PowerShellReturnStatement or SyntaxKind.PowerShellThrowStatement or SyntaxKind.PowerShellExitStatement
        or SyntaxKind.PowerShellUsingStatement;

    /// <summary>Reports the token at the current position as unexpected, without consuming it.</summary>
    private void AddUnexpectedTokenDiagnostic()
    {
        var text = _lexer.Text;
        var start = _lexer.Position;
        var end = Math.Min(start + 1, text.Length);
        if (start < text.Length && (PowerShellLexer.IsNameCharacter(text[start]) || text[start] == '$' || PowerShellLexer.IsDash(text[start])))
        {
            while (end < text.Length && end - start < 40 && !PowerShellLexer.IsArgumentBoundary(text[end]))
            {
                end++;
            }
        }

        AddDiagnostic(TextSpan.FromBounds(start, end), "SHELL0002", $"Unexpected token '{text[start..end]}'.");
    }

    /// <summary>Reads a statement that starts with <paramref name="keyword"/>, or that is a pipeline.</summary>
    private ShellStatementSyntax ParseStatement(string? keyword)
    {
        // `[Attribute()] class X {}` keeps its attributes; a bare `[int]$x` is a cast. The `param` block is read by the
        // statement list, which knows whether one may stand here.
        if (_lexer.Current == '[' && PeekKeywordAfterAttributes() is "class" or "enum")
            return ParseTypeDefinition(ParseAttributeList());

        // Statement keywords are reserved at the start of a statement: `if` with no condition is a malformed `if`, not a
        // command named `if`. `param` is the exception, and so are the named blocks, which only count as keywords at
        // the start of a script body (see ParseStatementList); elsewhere `param 1` or `process { }` is a command.
        switch (keyword)
        {
            case "if":
                return ParseIfStatement();
            case "while":
                return ParseWhileStatement();
            case "do":
                return ParseDoStatement();
            case "for":
                return ParseForStatement();
            case "foreach":
                return ParseForEachStatement();
            case "switch":
                return ParseSwitchStatement();
            case "try":
                return ParseTryStatement();
            case "trap":
                return ParseTrapStatement();
            case "function":
                return ParseFunctionDefinition(SyntaxKind.PowerShellFunctionDefinition);
            case "filter":
                return ParseFunctionDefinition(SyntaxKind.PowerShellFilterDefinition);
            case "workflow":
                return ParseWorkflowDefinition();
            case "class" or "enum":
                return ParseTypeDefinition([]);
            case "data":
                return ParseDataStatement();
            case "using":
                return ParseUsingStatement();
            case "from" or "define" or "var":
                AddDiagnostic(new TextSpan(_lexer.Position, keyword.Length), "SHELL0025", $"The '{keyword}' keyword is reserved for future use.");
                break;
            case "parallel" or "sequence":
                // Workflows, where these keywords belong, do not exist in PowerShell 7.
                if (IsPowerShellCore || _workflowDepth == 0)
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, keyword.Length), "SHELL0025", $"The '{keyword}' keyword can only be used in a workflow.");
                }

                return ParseNamedBlock(keyword);
            case "break":
                return ParseFlowStatement(SyntaxKind.PowerShellBreakStatement);
            case "continue":
                return ParseFlowStatement(SyntaxKind.PowerShellContinueStatement);
            case "return":
                return ParseFlowStatement(SyntaxKind.PowerShellReturnStatement);
            case "exit":
                return ParseFlowStatement(SyntaxKind.PowerShellExitStatement);
            case "throw":
                return ParseFlowStatement(SyntaxKind.PowerShellThrowStatement);
        }

        // A label only ever precedes a loop. `:name` followed by anything else is an ordinary command word.
        if (_lexer.Current == ':' && PowerShellLexer.IsNameStart(_lexer.Peek(1)) && IsLabelOnALoop())
            return ParseLabeledStatement();

        return ParsePipelineChain();
    }

    /// <summary>
    /// Reads what an assignment, a hash literal entry, or a label holds: a whole statement, so that
    /// <c>$x = if ($a) { 1 }</c> and <c>$x = $y = 1</c> assign what the statement outputs.
    /// </summary>
    private ShellSyntaxNode ParseStatementValue()
    {
        if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
            return ConsumeRestAsSkippedText();

        try
        {
            return CompleteValue(ParseStatement(PeekKeyword()));
        }
        finally
        {
            _depth--;
        }
    }

    /// <summary>
    /// Reads a pipeline that is part of something else, as in <c>return a | b</c> or <c>for ($i = 0; …)</c>. Unlike the
    /// value of an assignment, a keyword is a command name there.
    /// </summary>
    private ShellSyntaxNode ParsePipelineValue() => CompleteValue(ParsePipelineChain());

    /// <summary>
    /// Reads the <c>&amp;</c> that runs a value in the background, which leaves a list of one statement, and returns the
    /// expression itself for a statement that is nothing but an expression.
    /// </summary>
    private ShellSyntaxNode CompleteValue(ShellStatementSyntax statement)
    {
        AccumulateInlineTrivia();
        if (IsPowerShellCore && _lexer.Current == '&' && _lexer.Peek(1) != '&' && RequiresTerminator(statement))
        {
            var statements = new ShellStatementListSyntax(ParserHelpers.Separated([statement], [ReadOperatorToken(SyntaxKind.AmpersandToken, length: 1)]));
            _backgroundOperatorEnd = _lexer.Position;

            return statements;
        }

        return statement.Kind == SyntaxKind.PowerShellExpressionStatement && statement.GetSlot(1) is null && statement.GetSlot(0) is ShellSyntaxNode expression
            ? expression
            : statement;
    }

    /// <summary>
    /// Reads an assignment or a pipeline chain, <c>a | b &amp;&amp; c</c>. An assignment takes all that follows it, so it is
    /// only possible at the start: <c>$x = a | b</c> assigns the output of <c>a | b</c>.
    /// </summary>
    private ShellStatementSyntax ParsePipelineChain()
    {
        AccumulateInlineTrivia();
        if (!IsExpressionStart())
            return ContinuePipelineChain(ContinuePipeline(ParseCommand()));

        var expression = ParseExpression();
        AccumulateInlineTrivia();
        if (GetAssignmentOperatorLength() is var length and > 0)
            return new PowerShellExpressionStatementSyntax(ParseAssignment(expression, length), redirections: null);

        return ContinuePipelineChain(ContinuePipeline(CompleteExpressionStatement(expression)));
    }

    /// <summary>Continues a pipeline chain, <c>a &amp;&amp; b || c</c>, whose first pipeline has already been read.</summary>
    private ShellStatementSyntax ContinuePipelineChain(ShellStatementSyntax first)
    {
        if (!IsPowerShellCore)
            return first;

        List<ShellStatementSyntax>? pipelines = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();
            var kind = (_lexer.Current, _lexer.Peek(1)) switch
            {
                ('&', '&') => SyntaxKind.AmpersandAmpersandToken,
                ('|', '|') => SyntaxKind.PipePipeToken,
                _ => SyntaxKind.None,
            };

            if (kind == SyntaxKind.None)
                break;

            pipelines ??= [first];
            operators ??= [];
            operators.Add(ReadOperatorToken(kind, length: 2));
            AccumulateStatementTrivia();
            pipelines.Add(ContinuePipeline(ParsePipelineElement()));
        }

        return pipelines is null ? first : new ShellCommandListSyntax(ParserHelpers.Separated(pipelines, operators));
    }

    /// <summary>Continues a pipeline whose first element has already been read.</summary>
    private ShellStatementSyntax ContinuePipeline(ShellStatementSyntax first)
    {
        List<ShellStatementSyntax>? elements = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();
            if (IsAtLeadingPipeOnNextLine())
            {
                AccumulateStatementTrivia();
            }

            if (_lexer.Current != '|' || _lexer.Peek(1) == '|')
                break;

            elements ??= [first];
            operators ??= [];
            operators.Add(ReadOperatorToken(SyntaxKind.PipeToken, length: 1));
            AccumulateStatementTrivia();
            var elementStart = _lexer.Position;
            var element = ParsePipelineElement();
            if (element.Kind == SyntaxKind.PowerShellExpressionStatement)
            {
                // `Get-Item | $x` has nothing to pipe into: only a command can receive pipeline input.
                AddDiagnostic(new TextSpan(elementStart, 0), "SHELL0002", "An expression is only allowed as the first element of a pipeline.");
            }

            elements.Add(element);
        }

        return elements is null ? first : new ShellPipelineSyntax(bangToken: null, ParserHelpers.Separated(elements, operators));
    }

    /// <summary>
    /// Returns whether the pipeline continues with a <c>|</c> or a <c>||</c> at the start of a following line, which
    /// PowerShell 7 accepts, unlike <c>&amp;&amp;</c>. Only comments may come between the two lines; a blank line ends the pipeline.
    /// </summary>
    private bool IsAtLeadingPipeOnNextLine()
    {
        if (!IsPowerShellCore || (!IsAtLineBreak() && _lexer.Current != '#'))
            return false;

        var text = _lexer.Text;
        var scan = _lexer.Position;
        var crossedLineBreak = false;
        var lineHasContent = true;
        while (scan < text.Length)
        {
            if (SourceText.GetLineBreakLength(text, scan) is var lineBreak and > 0)
            {
                if (!lineHasContent)
                    return false;

                scan += lineBreak;
                crossedLineBreak = true;
                lineHasContent = false;
                continue;
            }

            var next = _lexer.SkipTrivia(scan, includeLineBreaks: false);
            if (next == scan)
                return crossedLineBreak && text[scan] == '|';

            while (scan < next)
            {
                lineHasContent |= !PowerShellLexer.IsWhitespace(text[scan]);
                scan++;
            }
        }

        return false;
    }

    private ShellStatementSyntax ParsePipelineElement()
    {
        AccumulateInlineTrivia();

        return IsExpressionStart() ? CompleteExpressionStatement(ParseExpression()) : ParseCommand();
    }

    /// <summary>
    /// Reads the redirections of an expression. PowerShell has no <c>&gt;</c> operator, so after an expression <c>&gt;</c>
    /// always redirects, even in <c>$x>out.txt</c>.
    /// </summary>
    private PowerShellExpressionStatementSyntax CompleteExpressionStatement(ShellExpressionSyntax expression)
    {
        List<ShellSyntaxNode>? redirections = null;
        var redirectedStreams = 0;
        while (true)
        {
            AccumulateInlineTrivia();
            if (!TryParseRedirection(ref redirectedStreams, out var redirection))
                break;

            redirections ??= [];
            redirections.Add(redirection);
        }

        return new PowerShellExpressionStatementSyntax(expression, ParserHelpers.List(redirections));
    }

    /// <summary>Returns whether the label at the current position is followed by a loop keyword.</summary>
    private bool IsLabelOnALoop()
    {
        var text = _lexer.Text;
        var scan = _lexer.Position + 1;
        while (scan < text.Length && PowerShellLexer.IsNameCharacter(text[scan]))
        {
            scan++;
        }

        var start = _lexer.SkipTrivia(scan, includeLineBreaks: true);

        return start > scan && _lexer.Text[scan] != '`' && GetKeyword(start) is "while" or "for" or "foreach" or "do" or "switch";
    }

    // ---- infrastructure ----

    /// <summary>Returns whether <paramref name="trivia"/>, a single piece or a list of pieces, contains a line break.</summary>
    private static bool ContainsEndOfLine(GreenNode trivia)
    {
        if (!trivia.IsList)
            return trivia.RawKind == (int)SyntaxKind.EndOfLineTrivia;

        for (var index = 0; index < trivia.SlotCount; index++)
        {
            if (trivia.GetSlot(index)?.RawKind == (int)SyntaxKind.EndOfLineTrivia)
                return true;
        }

        return false;
    }

    private void AccumulateInlineTrivia()
    {
        if (_pendingTrivia.Count == 0)
        {
            _pendingTriviaStart = _lexer.Position;
        }

        AddTrivia(_lexer.ReadInlineTrivia());
    }

    private void AccumulateWhitespace()
    {
        if (_pendingTrivia.Count == 0)
        {
            _pendingTriviaStart = _lexer.Position;
        }

        AddTrivia(_lexer.ReadWhitespace());
    }

    private void AccumulateStatementTrivia()
    {
        if (_pendingTrivia.Count == 0)
        {
            _pendingTriviaStart = _lexer.Position;
        }

        var trivia = _lexer.ReadStatementTrivia();
        AddTrivia(trivia);
        if (trivia is not null && ContainsEndOfLine(trivia))
        {
            _lineBreakTriviaEnd = _lexer.Position;
        }
    }

    /// <summary>
    /// Returns whether a line break was read as trivia right before the current position. A token the parser had to
    /// synthesize, such as a missing <c>)</c>, may have taken that line break as its trivia, and the statement still
    /// ended there.
    /// </summary>
    private bool FollowsLineBreakTrivia() => _lineBreakTriviaEnd == _lexer.Position;

    /// <summary>A point the parser can go back to, when what it read turns out to belong to something else.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ParserCheckpoint(int Position, GreenNode?[] PendingTrivia, int PendingTriviaStart, int DiagnosticCount, int LineBreakTriviaEnd);

    private ParserCheckpoint CreateCheckpoint() => new(_lexer.Position, [.. _pendingTrivia], _pendingTriviaStart, _diagnostics.Count, _lineBreakTriviaEnd);

    private void Restore(ParserCheckpoint checkpoint)
    {
        _lexer.Position = checkpoint.Position;
        _pendingTrivia.Clear();
        _pendingTrivia.AddRange(checkpoint.PendingTrivia);
        _pendingTriviaStart = checkpoint.PendingTriviaStart;
        _diagnostics.RemoveRange(checkpoint.DiagnosticCount, _diagnostics.Count - checkpoint.DiagnosticCount);
        _lineBreakTriviaEnd = checkpoint.LineBreakTriviaEnd;
        _backgroundOperatorEnd = -1;
    }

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
            return (null, _lexer.Position);

        var trivia = GreenFactory.List(CollectionsMarshal.AsSpan(_pendingTrivia));
        var start = _pendingTriviaStart;
        _pendingTrivia.Clear();

        return (trivia, start);
    }

    private ScannedToken ReadOperatorToken(SyntaxKind kind, int length) => ReadToken(kind, length, valueText: null);

    private ScannedToken ReadToken(SyntaxKind kind, int length, string? valueText)
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _lexer.Position;
        _lexer.Position = Math.Min(_lexer.Position + length, _lexer.Text.Length);

        return _lexer.CreateToken(kind, start, trivia, fullStart, valueText);
    }

    /// <summary>
    /// Enters a construct that can hold itself. Each one counts for one level, whatever the number of methods that read
    /// it. The stack is checked too, since a caller can set a limit that is too high for the stack of its thread.
    /// </summary>
    private bool TryEnterRecursion(TextSpan span)
    {
        _deepestRecursion = Math.Max(_deepestRecursion, _depth);
        if (_depth >= _options.MaxRecursionDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            _deepestRecursion = _options.MaxRecursionDepth;
            AddDiagnostic(span, "SHELL0100", "The script nests constructs more deeply than the configured maximum.");
            return false;
        }

        _depth++;

        return true;
    }

    private ShellSkippedTextSyntax ConsumeRestAsSkippedText() => new(ParserHelpers.SkippedTokens([ConsumeRestAsToken()]));

    private ScannedToken ConsumeRestAsToken() => ReadOperatorToken(SyntaxKind.BadToken, _lexer.Text.Length - _lexer.Position);

    private ShellSkippedTextSyntax ConsumeUnexpectedCharacter()
    {
        var token = ReadOperatorToken(SyntaxKind.BadToken, length: 1);
        AddDiagnostic(token.Span, "SHELL0002", $"Unexpected '{token.Text}'.");

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([token]));
    }

    private static ScannedToken MissingToken(SyntaxKind kind, int position, GreenNode? leadingTrivia = null)
    {
        return new ScannedToken(kind, string.Empty, string.Empty, isMissing: true, leadingTrivia: leadingTrivia, fullStart: position);
    }

    private static GreenNode? GetLeadingTrivia(GreenNode node) => (node.GetFirstTerminal() as Meziantou.Framework.Language.InternalSyntax.SyntaxToken)?.LeadingTrivia;

    /// <summary>Creates a missing token that takes the pending trivia.</summary>
    private ScannedToken MissingToken(SyntaxKind kind)
    {
        var (trivia, fullStart) = TakeTrivia();

        return MissingToken(kind, fullStart, trivia);
    }

    private PowerShellLiteralExpressionSyntax MissingExpression() => new(SyntaxKind.PowerShellBareWord, MissingToken(SyntaxKind.GenericToken));

    private void AddDiagnostic(TextSpan span, string id, string message)
    {
        // One mistake tends to leave several expected pieces missing at the same place, as in `function f(` with no
        // `)` and no body. Reporting each of them would bury the actual error, so only the first one is kept.
        if (_diagnostics.Count > 0 && _diagnostics[^1].Location.SourceSpan.Start == span.Start && (span.Length == 0 || _diagnostics[^1].Id == id))
            return;

        _diagnostics.Add(new Diagnostic(id, message, DiagnosticSeverity.Error, new Location(span, _lexer.Source)));
    }
}
