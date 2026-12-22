using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using GreenFactory = Meziantou.Framework.Language.Shell.Syntax.InternalSyntax.SyntaxFactory;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>Parser for the Windows command interpreter. Never throws; unrecognized text is kept as skipped text.</summary>
/// <remarks>
/// The structure follows the grammar cmd.exe itself implements: a line is <c>s0 -&gt; s1 [&amp; s0]</c>,
/// <c>s1 -&gt; s2 [|| s1]</c>, <c>s2 -&gt; s3 [&amp;&amp; s2]</c>, <c>s3 -&gt; s4 [| s3]</c>, where <c>s4</c> is a block,
/// an <c>if</c>, a <c>for</c>, or a simple command with its redirections. The command of an <c>if</c>, an <c>else</c>, or
/// a <c>for ... do</c> is a whole <c>s0</c>, so it runs to the end of the logical line, <c>&amp;</c> included.
/// </remarks>
internal sealed partial class CmdParser
{
    private readonly SourceText _source;
    private readonly string _text;
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly ShellParseOptions _options;
    private readonly List<GreenNode?> _pendingTrivia = [];
    private int _position;
    private int _pendingTriviaStart;
    private int _depth;

    /// <summary>
    /// Whether a <c>)</c> ends the text being read. Outside a block cmd treats parentheses as ordinary characters, so
    /// <c>echo a)b</c> prints <c>a)b</c>, while inside one the same <c>)</c> closes the block.
    /// </summary>
    private bool _stopAtCloseParen;
    private bool _stopAtEquality;

    /// <summary>Which of the delimiters <c>,</c>, <c>;</c>, and <c>=</c> end the word being read.</summary>
    private WordDelimiters _wordDelimiters;

    /// <summary>Where the word being read ends at the latest. Only a command name has such a limit.</summary>
    private int _wordLimit = int.MaxValue;

    /// <summary>The number of parenthesized blocks the parser is inside.</summary>
    private int _blockDepth;

    /// <summary>
    /// Where the text after the most recently closed block starts. An <c>else</c> is only recognized right there,
    /// because a simple command would have taken the word as one of its arguments.
    /// </summary>
    private int _lastBlockEnd = -1;

    /// <summary>
    /// How far the parser is from the command that a label in the current block needs. cmd drops the line of the label
    /// and reads the next one as the command that the label is in front of, where a second label does not hide anything.
    /// </summary>
    private BlockLabelState _blockLabelState;

    public CmdParser(SourceText source, ShellParseOptions options)
    {
        _source = source;
        _text = source.Text;
        _options = options;
    }

    /// <summary>Where a command starts, which decides how cmd reads a label, a <c>)</c>, and the prefix of the command.</summary>
    private enum CommandPosition
    {
        /// <summary>At the start of a line, or after a <c>&amp;</c> or a <c>@</c>. A label hides the rest of its line.</summary>
        LineStart,

        /// <summary>After <c>&amp;&amp;</c>, <c>||</c>, or <c>|</c>. A label is a command that does nothing, so it ends at the next operator.</summary>
        Operator,

        /// <summary>The command of an <c>if</c>, an <c>else</c>, or a <c>for ... do</c>, which cannot be a label.</summary>
        Body,

        /// <summary>On the line after a label of a block, where neither <c>@</c> nor <c>(</c> has a meaning.</summary>
        BlockLabel,

        /// <summary>After <c>call</c>, where cmd only reads a name and arguments: there is no comment, block, or <c>if</c>.</summary>
        Call,
    }

    private enum WordDelimiters
    {
        /// <summary>The argument of a command, whose delimiters belong to its text.</summary>
        None,

        /// <summary>The operand after a <c>==</c>, where <c>=</c> does not end a word.</summary>
        CommaAndSemicolon,

        /// <summary>A redirection target, an item of a <c>for</c> set, and the words of an <c>if</c> or <c>for</c> header.</summary>
        All,
    }

    private enum BlockLabelState
    {
        None,

        /// <summary>The label is read, but not the line break after it.</summary>
        OnLabelLine,

        /// <summary>The next thing to read is the line after the label.</summary>
        OnNextLine,
    }

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    private bool IsAtEnd => _position >= _text.Length;
    private char Current => _position < _text.Length ? _text[_position] : '\0';

    private char Peek(int offset)
    {
        var index = _position + offset;

        return index >= 0 && index < _text.Length ? _text[index] : '\0';
    }

    public ShellScriptSyntax ParseScript()
    {
        var statements = ParseStatementList(stopAtCloseParen: false);
        var (trivia, fullStart) = TakeTrivia();
        var endOfFileToken = new ScannedToken(SyntaxKind.EndOfFileToken, string.Empty, string.Empty, leadingTrivia: trivia, fullStart: fullStart);

        return new ShellScriptSyntax(statements, endOfFileToken);
    }

    // ---- statements ----

    private ShellStatementListSyntax ParseStatementList(bool stopAtCloseParen)
    {
        var statements = new List<ShellStatementSyntax>();
        var separators = new List<ScannedToken>();

        while (true)
        {
            AccumulateStatementTrivia();
            if (IsAtEnd || (stopAtCloseParen && Current == ')'))
                break;

            var positionBefore = _position;

            if (Current == '&' && Peek(1) != '&')
            {
                var stray = ReadToken(SyntaxKind.AmpersandToken, length: 1);

                // The separator belongs to the statement in front of it, so pad first to land at the right index.
                while (separators.Count + 1 < statements.Count)
                {
                    separators.Add(MissingToken(SyntaxKind.AmpersandToken, stray.FullSpan.Start));
                }

                if (separators.Count < statements.Count)
                {
                    separators.Add(stray);
                }
                else
                {
                    AddDiagnostic(stray.Span, "SHELL0002", "Unexpected '&'.");
                    statements.Add(new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([stray])));
                    separators.Add(MissingToken(SyntaxKind.AmpersandToken, _position));
                }

                continue;
            }

            // `SeparatorTokens[i]` follows `Statements[i]`, so a statement that a line break ended rather than an `&`
            // still needs a placeholder; without one the next `&` would be rebuilt against the wrong statement.
            while (separators.Count < statements.Count)
            {
                separators.Add(MissingToken(SyntaxKind.AmpersandToken, _position));
            }

            var commandPosition = _blockLabelState == BlockLabelState.OnNextLine ? CommandPosition.BlockLabel : CommandPosition.LineStart;
            _blockLabelState = BlockLabelState.None;
            statements.Add(ParseAndOrList(commandPosition, stopAtCloseParen));

            AccumulateInlineTrivia();
            if (!IsAtEnd && Current == '&' && Peek(1) != '&')
            {
                separators.Add(ReadToken(SyntaxKind.AmpersandToken, length: 1));
            }

            if (_position == positionBefore)
            {
                statements.Add(ConsumeUnexpectedCharacter());
            }
        }

        return new ShellStatementListSyntax(ParserHelpers.Separated(statements, separators));
    }

    /// <summary>
    /// Reads the command of an <c>if</c>, an <c>else</c>, or a <c>for ... do</c>: everything up to the end of the
    /// logical line, so <c>if errorlevel 1 echo failed &amp; exit /b 1</c> only exits on failure.
    /// </summary>
    private ShellStatementSyntax ParseBody()
    {
        AccumulateCommandTrivia();
        var stopAtCloseParen = _blockDepth > 0;
        var first = ParseAndOrList(CommandPosition.Body, stopAtCloseParen);
        List<ShellStatementSyntax>? commands = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();

            // An `&` with nothing after it on the line ends the statement rather than extending the body; cmd
            // accepts it either way, and leaving it to the enclosing list keeps the body a single command.
            if (Current != '&' || Peek(1) == '&' || !HasCommandAfterAmpersand(stopAtCloseParen))
                break;

            commands ??= [first];
            operators ??= [];
            operators.Add(ReadToken(SyntaxKind.AmpersandToken, length: 1));
            AccumulateInlineTrivia();
            commands.Add(ParseAndOrList(CommandPosition.LineStart, stopAtCloseParen));
        }

        return commands is null ? first : new ShellCommandListSyntax(ParserHelpers.Separated(commands, operators));
    }

    /// <summary>Returns whether the line goes on after the <c>&amp;</c> at the current position with something other than a comment.</summary>
    private bool HasCommandAfterAmpersand(bool stopAtCloseParen)
    {
        var scan = SkipCommandPrefix(_position + 1, allowAt: false);

        return scan < _text.Length
            && GetLineBreakLength(scan) == 0
            && _text[scan] != '&'
            && !(_text[scan] == ')' && stopAtCloseParen)
            && MeasureComment(_position + 1, allowAt: true) == 0;
    }

    private ShellStatementSyntax ParseAndOrList(CommandPosition position, bool stopAtCloseParen)
    {
        var first = ParsePipeline(position, stopAtCloseParen);
        List<ShellStatementSyntax>? pipelines = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();
            var kind = (Current, Peek(1)) switch
            {
                ('&', '&') => SyntaxKind.AmpersandAmpersandToken,
                ('|', '|') => SyntaxKind.PipePipeToken,
                _ => SyntaxKind.None,
            };

            if (kind == SyntaxKind.None)
                break;

            pipelines ??= [first];
            operators ??= [];
            operators.Add(ReadToken(kind, length: 2));
            AccumulateCommandTrivia();
            pipelines.Add(ParsePipeline(CommandPosition.Operator, stopAtCloseParen));
        }

        return pipelines is null ? first : new ShellCommandListSyntax(ParserHelpers.Separated(pipelines, operators));
    }

    private ShellStatementSyntax ParsePipeline(CommandPosition position, bool stopAtCloseParen)
    {
        var first = ParseStatement(position, stopAtCloseParen);
        List<ShellStatementSyntax>? commands = null;
        List<ScannedToken>? operators = null;

        while (true)
        {
            AccumulateInlineTrivia();
            if (Current != '|' || Peek(1) == '|')
                break;

            commands ??= [first];
            operators ??= [];
            operators.Add(ReadToken(SyntaxKind.PipeToken, length: 1));
            AccumulateCommandTrivia();
            commands.Add(ParseStatement(CommandPosition.Operator, stopAtCloseParen));
        }

        return commands is null ? first : new ShellPipelineSyntax(bangToken: null, ParserHelpers.Separated(commands, operators));
    }

    private ShellStatementSyntax ParseStatement(CommandPosition position, bool stopAtCloseParen)
    {
        // Callers have already consumed the line breaks they allow: outside a block a command must start on the line
        // that asks for it.
        AccumulateCommandPrefixTrivia();

        if (!TryEnterRecursion(new TextSpan(_position, 0)))
            return ConsumeRestAsSkippedText();

        var previousStopAtCloseParen = _stopAtCloseParen;
        _stopAtCloseParen = stopAtCloseParen;
        try
        {
            return ParseStatementCore(position, stopAtCloseParen);
        }
        finally
        {
            _stopAtCloseParen = previousStopAtCloseParen;
            _depth--;
        }
    }

    private ShellStatementSyntax ParseStatementCore(CommandPosition position, bool stopAtCloseParen)
    {
        // `@` only turns echoing off for the command, so `@if` is still an `if` and `@(` still opens a block. What
        // follows it is read like the start of a line, even after an operator.
        var prefixLength = 0;
        if (Current == '@' && position is not (CommandPosition.BlockLabel or CommandPosition.Call))
        {
            prefixLength = SkipCommandPrefix(_position, allowAt: true) - _position;
            position = CommandPosition.LineStart;
        }

        var start = _position + prefixLength;
        if (position is not CommandPosition.Call)
        {
            if (At(start) == '(' && position is not CommandPosition.BlockLabel)
                return ParseParenthesizedBlock(leadingElements: null, prefixLength);

            if (At(start) == ')'
                && !stopAtCloseParen
                && position is CommandPosition.LineStart or CommandPosition.Body
                && IsTokenEnd(start + 1))
            {
                return ParseStrayCloseParen(prefixLength);
            }

            if (MatchText(start, ":") > 0 && ParseLabel(position, prefixLength) is { } label)
                return label;
        }

        var (keyword, keywordLength) = PeekCommandKeyword(prefixLength);
        switch (keyword)
        {
            case "if" when position is not CommandPosition.Call:
                return ParseIfStatement(prefixLength, keywordLength);
            case "for" when position is not CommandPosition.Call:
                return ParseForStatement(prefixLength, keywordLength);
            case "goto":
                return ParseGotoStatement(prefixLength, keywordLength);
            case "call":
                return ParseCallStatement(prefixLength, keywordLength, stopAtCloseParen);
            case "set":
                return ParseSetStatement(prefixLength, keywordLength);
            case "else" when prefixLength == 0 && position is not CommandPosition.Call:
                AddDiagnostic(new TextSpan(_position, keywordLength), "SHELL0002", "Unexpected 'else'; it must follow the ')' that closes the command of an 'if', on the same line.");
                break;
        }

        return ParseCommand(position, prefixLength);
    }

    /// <summary>
    /// Reads a block. <paramref name="leadingElements"/> are the <c>@</c> and the redirections in front of it, which
    /// <c>&gt;out.txt (echo a &amp; echo b)</c> applies to the whole block.
    /// </summary>
    private CmdParenthesizedBlockSyntax ParseParenthesizedBlock(List<ShellSyntaxNode>? leadingElements, int prefixLength)
    {
        var openParen = ReadPrefixedToken(SyntaxKind.OpenParenToken, prefixLength, length: 1);

        _blockDepth++;
        ShellStatementListSyntax statements;
        try
        {
            statements = ParseStatementList(stopAtCloseParen: true);
        }
        finally
        {
            _blockDepth--;
        }

        AccumulateStatementTrivia();
        ScannedToken closeParen;
        GreenNode? redirections = null;
        if (Current == ')')
        {
            if (_blockLabelState == BlockLabelState.OnNextLine)
            {
                AddDiagnostic(new TextSpan(_position, 0), "SHELL0001", MissingCommandAfterLabelMessage);
            }

            // cmd rejects a block with nothing in it, which is why an empty `if` body needs at least a `rem`.
            else if (_text.AsSpan(openParen.End, _position - openParen.End).IndexOfAnyExcept(" \t\r\n") < 0)
            {
                AddDiagnostic(new TextSpan(_position, 0), "SHELL0001", "Expected a command inside the block.");
            }

            closeParen = ReadToken(SyntaxKind.CloseParenToken, length: 1);

            // `(echo a & echo b) > out.txt` redirects the output of the whole block.
            redirections = ParseTrailingRedirections(afterBlock: true);
            _lastBlockEnd = PendingFullStart;

            if (!IsAtEnd
                && GetLineBreakLength(_position) == 0
                && Current is not ('&' or '|')
                && !(Current == ')' && _stopAtCloseParen)
                && PeekClauseKeyword(allowOpenParen: true).Word != "else")
            {
                AddDiagnostic(new TextSpan(_position, 1), "SHELL0002", $"Unexpected '{Current}' after ')'.");
            }
        }
        else
        {
            AddDiagnostic(openParen.Span, "SHELL0009", "Expected ')' to close the block.");
            closeParen = MissingToken(SyntaxKind.CloseParenToken, _position);
        }

        _blockLabelState = BlockLabelState.None;

        return new CmdParenthesizedBlockSyntax(ParserHelpers.List(leadingElements), openParen, statements, closeParen, redirections);
    }

    /// <summary>
    /// With no block open, cmd discards a <c>)</c> at the start of a line together with the rest of its line, the way it
    /// discards a label. A script only has one when its parentheses do not balance, so it is reported.
    /// </summary>
    private ShellSkippedTextSyntax ParseStrayCloseParen(int prefixLength)
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position = GetDiscardedLineEnd(start, isLabel: false);

        AddDiagnostic(new TextSpan(start + prefixLength, 1), "SHELL0002", "Unexpected ')' with no open block; cmd ignores the rest of the line.");
        var token = CreateToken(SyntaxKind.BadToken, start, trivia, fullStart);

        return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([token]));
    }

    /// <summary>
    /// Reads a label. At the start of a line cmd discards the label with the rest of its line, the <c>)</c> of a block
    /// included. Anywhere else the label only takes the place of a command, so the line goes on at the next operator:
    /// <c>build &amp;&amp; :done &amp; echo ok</c> prints <c>ok</c>. Returns <see langword="null"/> for the text of the
    /// second kind that a label cannot hold: a redirection, and a <c>::</c>, which cmd tries to run.
    /// </summary>
    private CmdLabelStatementSyntax? ParseLabel(CommandPosition position, int prefixLength)
    {
        var isLineStart = position is CommandPosition.LineStart;
        var colonStart = _position + prefixLength;
        var colonLength = MatchText(colonStart, ":");
        if (position is CommandPosition.Body)
        {
            AddDiagnostic(new TextSpan(colonStart, colonLength), "SHELL0002", "Unexpected label; cmd rejects one as the command of an 'if', an 'else', or a 'for'.");
        }

        if (!isLineStart)
        {
            var (end, hasRedirection) = FindCommandEnd(colonStart);
            if (hasRedirection || At(colonStart + colonLength) == ':')
                return null;

            var colon = ReadPrefixedToken(SyntaxKind.ColonToken, prefixLength, colonLength);

            return CreateLabel(colon, TrimTrailingWhitespace(_position, end));
        }

        var colonToken = ReadPrefixedToken(SyntaxKind.ColonToken, prefixLength, colonLength);
        if (_blockDepth > 0)
        {
            _blockLabelState = BlockLabelState.OnLabelLine;
        }

        return CreateLabel(colonToken, GetDiscardedLineEnd(_position));
    }

    private CmdLabelStatementSyntax CreateLabel(ScannedToken colonToken, int end)
    {
        var start = _position;
        _position = Math.Max(start, end);

        // Only the first token names the label, so `:strLen string len -- returns the length` is the label `strLen`
        // followed by a description that `goto` and `call` never look at. They search the raw text of the script, where
        // a caret or a `;` is part of the name, which they can then never match.
        var nameStart = Math.Min(SkipDelimiters(start), _position);
        var nameEnd = nameStart;
        while (nameEnd < _position && !IsBlank(_text[nameEnd]) && GetLineBreakLength(nameEnd) == 0 && _text[nameEnd] is not (':' or '+' or '&' or '|' or '<' or '>'))
        {
            nameEnd++;
        }

        // A caret at the end of the line is the line continuation, not the last character of the name.
        var name = _text[nameStart..nameEnd];
        if (GetLineBreakLength(nameEnd) > 0 && nameEnd < _position)
        {
            name = name.TrimEnd('^');
        }

        return new CmdLabelStatementSyntax(colonToken, CreateToken(SyntaxKind.GenericToken, start, null, start, name));
    }

    private CmdGotoStatementSyntax ParseGotoStatement(int prefixLength, int keywordLength)
    {
        var gotoKeyword = ReadKeyword(prefixLength, keywordLength);
        AccumulateDelimiterTrivia();
        var fullStart = PendingFullStart;
        var start = _position;

        // `goto` only reads its first argument and ignores the rest of the command, which stays in the token rather than
        // turning into a command that never runs.
        var end = FindCommandEnd(start).End;
        var label = GetGotoLabel(start, end);
        var (trivia, _) = TakeTrivia();
        ScannedToken labelToken;
        if (label.Length == 0 || IsWordBoundary(start))
        {
            AddDiagnostic(new TextSpan(start, 0), "SHELL0013", "Expected a label after 'goto'.");
            labelToken = MissingToken(SyntaxKind.GenericToken, fullStart, trivia);
        }
        else
        {
            _position = TrimTrailingWhitespace(start, end);
            labelToken = CreateToken(SyntaxKind.GenericToken, start, trivia, fullStart, label);
        }

        return new CmdGotoStatementSyntax(gotoKeyword, labelToken);
    }

    /// <summary>
    /// Returns the label of a <c>goto</c>, with its leading colon and without its carets. It ends at the first
    /// delimiter, <c>:</c>, or <c>+</c>, even in quotes, because <c>goto</c> splits its argument by itself.
    /// </summary>
    private string GetGotoLabel(int start, int end)
    {
        var builder = new StringBuilder();
        var inQuotes = false;
        var scan = start;
        while (scan < end)
        {
            var value = _text[scan];
            var length = 1;
            if (value == '%')
            {
                length = MeasurePercentReference(scan);
                builder.Append(_text, scan, length);
                scan += length;
                continue;
            }

            if (value == '\r' || (value == '^' && !inQuotes && GetLineBreakLength(scan + 1) > 0))
            {
                scan += value == '\r' ? 1 : 1 + GetLineBreakLength(scan + 1);
                continue;
            }

            if (value == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (value == '^' && !inQuotes && scan + 1 < end && _text[scan + 1] != '%')
            {
                value = _text[scan + 1];
                length = 2;
            }

            if (IsBlank(value) || IsTokenDelimiter(value) || (value is ':' or '+' && scan > start) || (!inQuotes && length == 1 && value is '<' or '>'))
                break;

            builder.Append(value);
            scan += length;
        }

        return builder.ToString();
    }

    private CmdCallStatementSyntax ParseCallStatement(int prefixLength, int keywordLength, bool stopAtCloseParen)
    {
        var callKeyword = ReadKeyword(prefixLength, keywordLength);

        // `call :sub a b` is an ordinary command whose name is the label: its arguments, redirections, and the
        // operators after it are parsed like any other command's, so `call :sub || goto :error` is two commands.
        return new CmdCallStatementSyntax(callKeyword, ParseStatement(CommandPosition.Call, stopAtCloseParen));
    }

    private CmdSetStatementSyntax ParseSetStatement(int prefixLength, int keywordLength)
    {
        var setKeyword = ReadKeyword(prefixLength, keywordLength);

        ScannedToken switchToken = default;
        AccumulateInlineTrivia();
        if (MeasureSwitch() is var switchLength and > 0)
        {
            switchToken = ReadPrefixedToken(SyntaxKind.ParameterToken, prefixLength: 0, switchLength);
        }

        AccumulateInlineTrivia();
        var end = FindCommandEnd(_position).End;
        var redirectionStart = FindTrailingRedirections(_position, end);

        var (nameToken, equalsToken, value) = Current == '"'
            ? ParseQuotedSetAssignment(redirectionStart)
            : ParseSetAssignment(redirectionStart);

        return new CmdSetStatementSyntax(setKeyword, switchToken, nameToken, equalsToken, value, ParseTrailingRedirections(afterBlock: false));
    }

    private (ScannedToken Name, ScannedToken EqualsToken, ShellWordSyntax? Value) ParseSetAssignment(int end)
    {
        ScannedToken nameToken = default;
        ScannedToken equalsToken = default;
        ShellWordSyntax? value = null;

        var nameFullStart = PendingFullStart;
        var start = _position;
        var scan = start;
        while (scan < end && _text[scan] != '=')
        {
            scan++;
        }

        if (scan > start)
        {
            _position = scan;
            var (trivia, _) = TakeTrivia();
            nameToken = CreateToken(SyntaxKind.VariableNameToken, start, trivia, nameFullStart);
        }

        if (_position < end && Current == '=')
        {
            equalsToken = ReadToken(SyntaxKind.EqualsToken, length: 1);
            value = ParseSetValue(end);
        }

        return (nameToken, equalsToken, value);
    }

    /// <summary>
    /// Reads <c>set "NAME=value"</c>. cmd removes the first quote and the last one on the line, and ignores anything
    /// after the last, so the name and value exposed here are the ones without the quotes.
    /// </summary>
    private (ScannedToken Name, ScannedToken EqualsToken, ShellWordSyntax? Value) ParseQuotedSetAssignment(int end)
    {
        var openQuote = _position;
        var closeQuote = _text.AsSpan(openQuote + 1, end - openQuote - 1).LastIndexOf('"');
        if (closeQuote < 0)
        {
            AddDiagnostic(new TextSpan(openQuote, 1), "SHELL0003", "Unterminated quoted string.");
        }
        else
        {
            closeQuote += openQuote + 1;
        }

        var contentEnd = closeQuote < 0 ? end : closeQuote;
        var equalsIndex = _text.AsSpan(openQuote + 1, contentEnd - openQuote - 1).IndexOf('=');
        if (equalsIndex >= 0)
        {
            equalsIndex += openQuote + 1;
        }

        var nameFullStart = PendingFullStart;
        ScannedToken equalsToken = default;
        ShellWordSyntax? value = null;

        if (equalsIndex < 0)
        {
            // `set "PREFIX"` lists variables; the quotes and whatever follows them are not part of the name.
            _position = closeQuote < 0 ? end : TrimTrailingWhitespace(closeQuote + 1, end);
            var (trivia, _) = TakeTrivia();
            var name = _text[(openQuote + 1)..contentEnd];

            return (CreateToken(SyntaxKind.VariableNameToken, openQuote, trivia, nameFullStart, name), equalsToken, value);
        }

        _position = equalsIndex;
        var (nameTrivia, _) = TakeTrivia();
        var nameToken = CreateToken(SyntaxKind.VariableNameToken, openQuote, nameTrivia, nameFullStart, _text[(openQuote + 1)..equalsIndex]);
        equalsToken = ReadToken(SyntaxKind.EqualsToken, length: 1);

        var parts = new List<ShellWordPartSyntax>();
        while (_position < contentEnd)
        {
            var positionBefore = _position;
            parts.Add(Current switch
            {
                '%' => ParsePercentReference(null, _position, contentEnd),
                '!' when IsDelayedExpansionEnabled && IsDelayedExpansion(_position, inQuotes: true, contentEnd) => ParseDelayedReference(null, _position),
                _ => ParseLiteralRunUntil(contentEnd, SyntaxKind.GenericToken),
            });

            if (_position == positionBefore)
            {
                _position++;
            }
        }

        if (closeQuote >= 0)
        {
            _position = closeQuote + 1;
            parts.Add(new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.DoubleQuoteToken, closeQuote, null, closeQuote, string.Empty)));

            // Text after the closing quote is ignored, which is what makes `set "x=1" junk` assign `1`.
            var junkEnd = TrimTrailingWhitespace(_position, end);
            if (junkEnd > _position)
            {
                var junkStart = _position;
                _position = junkEnd;
                parts.Add(new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, junkStart, null, junkStart, string.Empty)));
            }
        }

        if (parts.Count > 0)
        {
            value = new ShellWordSyntax(ParserHelpers.List(parts));
        }

        return (nameToken, equalsToken, value);
    }

    /// <summary>
    /// Reads the redirections at the end of a statement. After a block cmd skips the delimiters <c>,</c>, <c>;</c>, and
    /// <c>=</c> too, so <c>(echo a); &gt;out.txt</c> redirects the block.
    /// </summary>
    private GreenNode? ParseTrailingRedirections(bool afterBlock)
    {
        List<ShellRedirectionSyntax>? redirections = null;
        while (true)
        {
            AccumulateTrivia((afterBlock ? TriviaOptions.Delimiters : TriviaOptions.None) | (afterBlock || redirections is not null ? TriviaOptions.PlainLineContinuations : TriviaOptions.None));
            if (IsAtEnd || !TryParseRedirection(allowEscapedOperator: afterBlock || redirections is not null, out var redirection))
                break;

            redirections ??= [];
            redirections.Add(redirection);
        }

        return ParserHelpers.List(redirections);
    }

    private CmdIfStatementSyntax ParseIfStatement(int prefixLength, int keywordLength)
    {
        var ifKeyword = ReadKeyword(prefixLength, keywordLength);
        var previousStopAtEquality = _stopAtEquality;
        ScannedToken caseInsensitiveToken = default;
        ScannedToken notKeyword = default;

        // The `==` of `if ==b` is the operator, not delimiters in front of an operand
        _stopAtEquality = true;
        try
        {
            AccumulateDelimiterTrivia();
            if (MatchText(_position, "/i") is var switchLength and > 0 && IsTokenEnd(_position + switchLength))
            {
                caseInsensitiveToken = ReadPrefixedToken(SyntaxKind.ParameterToken, prefixLength: 0, switchLength);
            }

            AccumulateDelimiterTrivia();
            if (PeekClauseKeyword() is ("not", var notLength))
            {
                notKeyword = ReadKeyword(prefixLength: 0, notLength);
            }

            AccumulateDelimiterTrivia();
        }
        finally
        {
            _stopAtEquality = previousStopAtEquality;
        }

        var condition = ParseIfCondition();
        var body = ParseBody();

        CmdElseClauseSyntax? elseClause = null;
        AccumulateInlineTrivia();
        if (PendingFullStart == _lastBlockEnd && PeekClauseKeyword(allowOpenParen: true) is ("else", var elseLength))
        {
            ReportOpenParenAfterKeyword("else", elseLength);
            var elseKeyword = ReadKeyword(prefixLength: 0, elseLength);
            elseClause = new CmdElseClauseSyntax(elseKeyword, ParseBody());
        }

        return new CmdIfStatementSyntax(ifKeyword, caseInsensitiveToken, notKeyword, condition, body, elseClause);
    }

    /// <summary>
    /// Reads the condition of an <c>if</c>. The <c>errorlevel</c>, <c>defined</c>, <c>exist</c>, and
    /// <c>cmdextversion</c> forms become a unary expression and the <c>==</c> and <c>EQU</c> forms a binary one, so
    /// each operand is an ordinary word with its quoting and variable references exposed.
    /// </summary>
    private ShellExpressionSyntax ParseIfCondition()
    {
        var (keyword, keywordLength) = PeekClauseKeyword();
        if (keyword is "errorlevel" or "defined" or "exist" or "cmdextversion")
        {
            var unaryToken = ReadPrefixedToken(SyntaxKind.OperatorToken, prefixLength: 0, keywordLength);
            AccumulateDelimiterTrivia();

            return new ShellUnaryExpressionSyntax(SyntaxKind.PrefixUnaryExpression, unaryToken, ParseIfConditionOperand($"'{unaryToken.Text}'", WordDelimiters.All), postfixOperatorToken: null);
        }

        var previousStopAtEquality = _stopAtEquality;
        _stopAtEquality = true;
        ShellOperandExpressionSyntax left;
        var leftStart = _position;
        int leftEnd;
        int equalityLength;
        try
        {
            left = ParseIfConditionOperand(description: null, WordDelimiters.All);
            leftEnd = _position;
            AccumulateDelimiterTrivia();
            equalityLength = MeasureEqualityOperator();
        }
        finally
        {
            _stopAtEquality = previousStopAtEquality;
        }

        if (equalityLength > 0)
        {
            var equalsToken = ReadPrefixedToken(SyntaxKind.OperatorToken, prefixLength: 0, equalityLength);

            // `if a===b` compares with `=b`, while `if a== =b` compares with `b`
            if (Current != '=')
            {
                AccumulateDelimiterTrivia();
            }

            return new ShellBinaryExpressionSyntax(left, equalsToken, ParseIfConditionOperand("'=='", WordDelimiters.CommaAndSemicolon));
        }

        var (comparison, comparisonLength) = PeekClauseKeyword();
        if (comparison is "equ" or "neq" or "lss" or "leq" or "gtr" or "geq")
        {
            var comparisonToken = ReadPrefixedToken(SyntaxKind.OperatorToken, prefixLength: 0, comparisonLength);
            AccumulateDelimiterTrivia();

            return new ShellBinaryExpressionSyntax(left, comparisonToken, ParseIfConditionOperand($"'{comparisonToken.Text}'", WordDelimiters.All));
        }

        if (leftEnd == leftStart)
        {
            AddDiagnostic(new TextSpan(leftStart, 0), "SHELL0040", "Expected a condition after 'if'.");
        }
        else if (_text.AsSpan(leftStart, leftEnd - leftStart).IndexOfAny('%', '!') < 0)
        {
            // Only an expansion can turn `if %C% echo hi` into a comparison when the line runs; without one, cmd
            // rejects the line.
            AddDiagnostic(new TextSpan(leftStart, leftEnd - leftStart), "SHELL0041", "Expected a comparison operator such as '==' after the operand of 'if'.");
        }

        return left;
    }

    private ShellOperandExpressionSyntax ParseIfConditionOperand(string? description, WordDelimiters delimiters)
    {
        var word = ParseWord(delimiters);
        if (word.PartCount() == 0)
        {
            if (description is not null)
            {
                AddDiagnostic(new TextSpan(_position, 0), "SHELL0040", $"Expected an operand after {description}.");
            }

            // A word with no parts reports no position of its own, which would leave every span around it wrong. An
            // empty token keeps the position and, with it, the trivia that has piled up in front of the missing operand.
            word = new ShellWordSyntax(GreenFactory.List([new ShellLiteralWordPartSyntax(ReadToken(SyntaxKind.BareTextToken, length: 0))]));
        }

        return new ShellOperandExpressionSyntax(word);
    }

    private CmdForStatementSyntax ParseForStatement(int prefixLength, int keywordLength)
    {
        var forKeyword = ReadKeyword(prefixLength, keywordLength);

        ScannedToken switchToken = default;
        AccumulateDelimiterTrivia();
        if (MeasureSwitch() is var switchLength and > 0)
        {
            switchToken = ReadPrefixedToken(SyntaxKind.ParameterToken, prefixLength: 0, switchLength);
        }

        var isForF = switchToken.IsPresent && switchToken.ValueText is "/f" or "/F";

        // `/f "tokens=1,2"` puts an option string between the switch and the loop variable, and `/r` a root path.
        var switchArguments = new List<ShellWordSyntax>();
        while (true)
        {
            AccumulateDelimiterTrivia();
            if (IsAtEnd || IsWordBoundary(_position) || PeekClauseKeyword(allowOpenParen: true).Word == "in")
                break;

            // `for /r %1 %%f in` has two tokens shaped like a loop variable; the variable is the one before `in`.
            if (GetForVariableLength(_position) is var candidateLength and > 0 && GetForVariableLength(SkipDelimiters(_position + candidateLength)) == 0)
                break;

            var positionBefore = _position;
            switchArguments.Add(ParseWord(WordDelimiters.All));
            if (_position == positionBefore)
                break;
        }

        AccumulateDelimiterTrivia();
        var variableFullStart = PendingFullStart;
        var variableStart = _position;
        if (GetForVariableLength(_position) is var variableLength and > 0)
        {
            _position += variableLength;
        }
        else
        {
            while (!IsAtEnd && (Current == '%' || IsNameCharacter(Current)))
            {
                _position++;
            }
        }

        var (variableTrivia, _) = TakeTrivia();
        ScannedToken variableToken;
        if (_position > variableStart)
        {
            variableToken = CreateToken(SyntaxKind.VariableNameToken, variableStart, variableTrivia, variableFullStart);
        }
        else
        {
            AddDiagnostic(new TextSpan(_position, 0), "SHELL0013", "Expected a loop variable such as '%%i'.");
            variableToken = MissingToken(SyntaxKind.VariableNameToken, variableFullStart, variableTrivia);
        }

        var inKeyword = ExpectKeyword("in");
        var openParen = ExpectCharacter('(', SyntaxKind.OpenParenToken);

        var items = new List<ShellWordSyntax>();
        var previousStopAtCloseParen = _stopAtCloseParen;
        _stopAtCloseParen = true;

        // `for /f` hands the text between the parentheses to its own parser, so only the other forms split on `,`.
        var delimiters = isForF ? WordDelimiters.None : WordDelimiters.All;
        var triviaOptions = isForF ? TriviaOptions.None : TriviaOptions.Delimiters;
        try
        {
            while (true)
            {
                // The set may span lines, but only once its `(` has opened it; without one, stopping at the line end
                // keeps a malformed header from swallowing the rest of the script.
                AccumulateTrivia(openParen.IsMissing ? triviaOptions : triviaOptions | TriviaOptions.LineBreaks);
                if (openParen.IsMissing && (IsAtEnd || GetLineBreakLength(_position) > 0 || PeekClauseKeyword(allowOpenParen: true).Word == "do"))
                    break;

                if (IsAtEnd || Current == ')')
                    break;

                // An operator cannot start an item, so the list is malformed. Stopping here leaves the text to the
                // enclosing statement list; skipping the character would drop it from the tree entirely.
                if (IsWordBoundary(_position))
                    break;

                var positionBefore = _position;
                items.Add(ParseWord(delimiters));
                if (_position == positionBefore)
                    break;
            }
        }
        finally
        {
            _stopAtCloseParen = previousStopAtCloseParen;
        }

        var closeParen = ExpectCharacter(')', SyntaxKind.CloseParenToken);
        var doKeyword = ExpectKeyword("do");

        return new CmdForStatementSyntax(forKeyword, switchToken, ParserHelpers.List(switchArguments), variableToken, inKeyword, openParen, ParserHelpers.List(items), closeParen, doKeyword, ParseBody());
    }

    /// <summary>
    /// Returns the length of the loop variable at <paramref name="position"/>: <c>%%</c> in a batch file or <c>%</c> on
    /// the command line, then any one character, then the end of the token. Returns 0 when there is none.
    /// </summary>
    private int GetForVariableLength(int position)
    {
        var percents = At(position) == '%' ? At(position + 1) == '%' ? 2 : 1 : 0;
        if (percents == 0)
            return 0;

        var name = At(position + percents);
        if (name is '%' or ')' || IsTokenEnd(position + percents))
            return 0;

        return At(position + percents + 1) == ')' || IsTokenEnd(position + percents + 1) ? percents + 1 : 0;
    }

    /// <summary>
    /// Reads a simple command: the <c>@</c> in front of it, its redirections, its name, and its arguments. The
    /// redirections in front of a <c>(</c> belong to the block it opens.
    /// </summary>
    private ShellStatementSyntax ParseCommand(CommandPosition position, int prefixLength)
    {
        var elements = new List<ShellSyntaxNode>();
        var prefixEnd = _position + prefixLength;
        while (_position < prefixEnd)
        {
            // The `@` is an element of its own rather than a part of the name, because redirections can separate them.
            // It is not part of what the command runs, hence the empty value.
            if (Current == '@')
            {
                elements.Add(ReadIgnoredText(length: 1));
            }

            AccumulateCommandPrefixTrivia();
        }

        var hasName = false;
        var hasRedirection = false;
        var isAfterRedirection = false;
        while (true)
        {
            // The delimiters in front of the command name are ignored; after it, they belong to the arguments.
            var triviaOptions = hasName ? TriviaOptions.None : TriviaOptions.Delimiters | TriviaOptions.CommandStart;
            AccumulateTrivia(isAfterRedirection ? triviaOptions | TriviaOptions.PlainLineContinuations : triviaOptions);
            if (IsAtEnd || GetLineBreakLength(_position) > 0)
                break;

            if (Current is '&' or '|' || (Current == ')' && _stopAtCloseParen))
                break;

            if (TryParseRedirection(allowEscapedOperator: position is not CommandPosition.Call && (!hasName || isAfterRedirection), out var redirection))
            {
                elements.Add(redirection);
                hasRedirection = true;
                isAfterRedirection = true;
                continue;
            }

            isAfterRedirection = false;

            if (!hasName && hasRedirection && position is not CommandPosition.Call && MeasureLostNameText() is var lostLength and > 0)
            {
                elements.Add(ReadIgnoredText(lostLength));
                continue;
            }

            // `call` reads its command a second time, without the carets of the first one: `call ^ echo a` runs `echo`
            if (!hasName && position is CommandPosition.Call && Current == '^' && (IsBlank(Peek(1)) || IsTokenDelimiter(Peek(1))))
            {
                elements.Add(ReadIgnoredText(length: 2));
                continue;
            }

            if (IsWordBoundary(_position))
                break;

            var positionBefore = _position;
            if (hasName)
            {
                elements.Add(ParseWord(WordDelimiters.None));
            }
            else
            {
                if (Current == '(' && hasRedirection && position is not CommandPosition.Call)
                    return ParseParenthesizedBlock(elements, prefixLength: 0);

                if (position is not CommandPosition.Call && MeasureRemKeyword(_position) is var remLength and > 0)
                {
                    ParseRemCommand(elements, remLength);
                    break;
                }

                elements.Add(ParseCommandName());
                hasName = true;
            }

            if (_position == positionBefore)
                break;
        }

        if (elements.Count == 0)
        {
            var (trivia, fullStart) = TakeTrivia();
            AddDiagnostic(new TextSpan(_position, 0), "SHELL0001", "Expected a command.");

            return new ShellSkippedTextSyntax(ParserHelpers.SkippedTokens([MissingToken(SyntaxKind.GenericToken, fullStart, trivia)]));
        }

        return new ShellCommandSyntax(ParserHelpers.List(elements));
    }

    /// <summary>Reads text that is not a part of what the command runs, as a literal with an empty value.</summary>
    private ShellLiteralWordPartSyntax ReadIgnoredText(int length)
    {
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position += length;

        return new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, start, trivia, fullStart, string.Empty));
    }

    /// <summary>
    /// Reads a <c>rem</c> where cmd needs a command, as in <c>build || rem ignore errors</c>. The rest of the line is its
    /// only argument, operators included, because nothing on it runs.
    /// </summary>
    private void ParseRemCommand(List<ShellSyntaxNode> elements, int remLength)
    {
        var end = GetRemLineEnd(_position + remLength);
        var (trivia, fullStart) = TakeTrivia();
        var start = _position;
        _position += remLength;
        elements.Add(new ShellWordSyntax(ParserHelpers.List([new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, start, trivia, fullStart, RemoveCarets(_text[start.._position])))])));

        AccumulateInlineTrivia();
        if (_position < end)
        {
            (trivia, fullStart) = TakeTrivia();
            start = _position;
            _position = TrimTrailingWhitespace(start, end);
            elements.Add(new ShellWordSyntax(ParserHelpers.List([new ShellLiteralWordPartSyntax(CreateToken(SyntaxKind.GenericToken, start, trivia, fullStart))])));
        }
    }

    /// <summary>Reads a redirection when there is one at the current position.</summary>
    /// <param name="allowEscapedOperator">
    /// Whether cmd expects a redirection rather than an argument, as it does in front of the command name and after a
    /// block or another redirection. It only looks at the first character of the word there, so an escaped operator is
    /// still one: <c>^&gt;a b echo c</c> runs <c>echo c</c> with its output in <c>b</c>.
    /// </param>
    private bool TryParseRedirection(bool allowEscapedOperator, [NotNullWhen(true)] out ShellRedirectionSyntax? redirection)
    {
        redirection = null;

        // Only a single digit names a handle: `echo 12>out` prints `12`
        var hasHandle = IsRedirectionHandle(_position);
        var scan = hasHandle ? _position + 1 : _position;
        var (kind, length) = (At(scan), At(scan + 1), At(scan + 2)) switch
        {
            ('>', '>', '&') => (SyntaxKind.GreaterThanGreaterThanAmpersandToken, 3),
            ('>', '>', _) => (SyntaxKind.GreaterThanGreaterThanToken, 2),
            ('>', '&', _) => (SyntaxKind.GreaterThanAmpersandToken, 2),
            ('>', _, _) => (SyntaxKind.GreaterThanToken, 1),
            ('<', '&', _) => (SyntaxKind.LessThanAmpersandToken, 2),
            ('<', _, _) => (SyntaxKind.LessThanToken, 1),
            _ => (SyntaxKind.None, 0),
        };

        if (kind == SyntaxKind.None && allowEscapedOperator)
        {
            hasHandle = char.IsAsciiDigit(Current) && At(_position + 1) == '^' && IsAfterTokenEnd(_position);
            scan = hasHandle ? _position + 1 : _position;
            (kind, length) = MeasureEscapedRedirectionOperator(scan);
        }

        if (kind == SyntaxKind.None)
            return false;

        var (trivia, fullStart) = TakeTrivia();
        ScannedToken ioNumberToken = default;
        if (hasHandle)
        {
            var ioStart = _position;
            _position = scan;
            ioNumberToken = CreateToken(SyntaxKind.IoNumberToken, ioStart, trivia, fullStart);
            trivia = null;
            fullStart = _position;
        }

        var operatorStart = _position;
        _position += length;
        var operatorToken = CreateToken(kind, operatorStart, trivia, fullStart, Red.SyntaxFacts.GetText(kind));

        var isHandleDuplication = IsHandleDuplication(kind);
        AccumulateDelimiterTrivia();
        ShellWordSyntax? target = null;
        if (isHandleDuplication && char.IsAsciiDigit(Current))
        {
            // The handle to duplicate is a single digit, and what follows it goes on with the command: `>&2echo a` runs
            // `echo`
            target = new ShellWordSyntax(ParserHelpers.List([new ShellLiteralWordPartSyntax(ReadToken(SyntaxKind.GenericToken, length: 1))]));
        }
        else if (IsAtEnd || IsWordBoundary(_position))
        {
            AddDiagnostic(operatorToken.Span, "SHELL0004", $"Expected a target after '{operatorToken.Text}'.");
        }
        else
        {
            if (isHandleDuplication && Current != '%')
            {
                AddDiagnostic(new TextSpan(_position, 1), "SHELL0004", $"Expected the number of a handle after '{operatorToken.Text}'.");
            }

            target = ParseWord(WordDelimiters.All);
        }

        redirection = new ShellRedirectionSyntax(ioNumberToken, operatorToken, target);

        return true;
    }

    /// <summary>
    /// Returns whether the character at <paramref name="position"/> is the handle of a redirection: a digit right before
    /// the operator that starts a token, so the <c>2</c> of <c>echo a 2&gt;out</c> but not the one of <c>echo 12&gt;out</c>.
    /// </summary>
    private bool IsRedirectionHandle(int position) =>
        char.IsAsciiDigit(At(position))
        && At(position + 1) is '<' or '>'
        && IsAfterTokenEnd(position);

    private static bool IsHandleDuplication(SyntaxKind kind) =>
        kind is SyntaxKind.LessThanAmpersandToken or SyntaxKind.GreaterThanAmpersandToken or SyntaxKind.GreaterThanGreaterThanAmpersandToken;

    private bool IsAfterTokenEnd(int position) =>
        position == 0
        || IsBlank(_text[position - 1])
        || _text[position - 1] is '\n' or '\r' or EndOfFileCharacter or ',' or ';' or '=' or '(' or ')' or '"' or '&' or '|';

    /// <summary>
    /// Returns the redirection operator that starts with a caret at <paramref name="position"/>. cmd ignores the rest of
    /// its word, which is a part of the operator token, and the next word is the target.
    /// </summary>
    private (SyntaxKind Kind, int Length) MeasureEscapedRedirectionOperator(int position)
    {
        var scan = SkipIgnoredCaret(position);
        if (At(position) != '^' || At(scan) is not ('<' or '>'))
            return (SyntaxKind.None, 0);

        var isInput = _text[scan] == '<';
        scan++;
        var isAppend = !isInput && MatchEscapedCharacter(scan, '>') > 0;
        if (isAppend)
        {
            scan += MatchEscapedCharacter(scan, '>');
        }

        if (MatchEscapedCharacter(scan, '&') is var ampersandLength and > 0)
            return (isInput ? SyntaxKind.LessThanAmpersandToken : isAppend ? SyntaxKind.GreaterThanGreaterThanAmpersandToken : SyntaxKind.GreaterThanAmpersandToken, scan + ampersandLength - position);

        return (isInput ? SyntaxKind.LessThanToken : isAppend ? SyntaxKind.GreaterThanGreaterThanToken : SyntaxKind.GreaterThanToken, SkipToken(scan) - position);
    }

    private int MatchEscapedCharacter(int position, char expected) =>
        At(position) == '^' && SkipIgnoredCaret(position) is var escaped && At(escaped) == expected ? escaped + 1 - position : 0;
}
