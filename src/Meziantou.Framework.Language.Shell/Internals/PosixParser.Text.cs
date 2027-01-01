using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>
/// The text that has no structure of its own but can hold commands (the operand of <c>${ }</c>, subscripts, glob groups,
/// here-document bodies, expressions that do not parse), and the look-ahead that finds where a construct ends.
/// </summary>
internal sealed partial class PosixParser
{
    /// <summary>What the parser learnt about the region of the text being read.</summary>
    private Region _region = new();

    /// <summary>How many command and process substitutions were read, to know whether a part holds one.</summary>
    private int _commandCount;

    /// <summary>How many variable references and arithmetic expansions were read, to know whether a part holds one.</summary>
    private int _expansionCount;

    /// <summary>Not 0 while reading text that is read again afterwards, so its substitutions are worth remembering.</summary>
    private int _tentativeDepth;

    /// <summary>How the characters of a text with nested commands are read.</summary>
    private enum TextMode
    {
        /// <summary>A part of a word: both kinds of quotes work as usual.</summary>
        Word,

        /// <summary>An arithmetic expression or a subscript, which the shell expands as if it were in double quotes.</summary>
        Arithmetic,

        /// <summary>A here-document with an unquoted delimiter, where the quotes are ordinary characters.</summary>
        HereDocument,

        /// <summary>The content of <c>[[ ]]</c>: several words, and comments.</summary>
        Conditional,
    }

    /// <summary>
    /// The results of the scans of a region, by position. A construct can be read several times, to find where the one
    /// around it ends or because the expression around it does not parse. Its content is parsed only the first time;
    /// otherwise the time would double at each level of nesting.
    /// </summary>
    private sealed class Region
    {
        /// <summary>The content of the substitutions, by position of their content.</summary>
        public Dictionary<int, SubstitutionBody> Bodies { get; } = [];

        /// <summary>Where the <c>$</c> constructs end.</summary>
        public Dictionary<(int Position, bool InDoubleQuotes), int> Ends { get; } = [];

        /// <summary>Where the arithmetic constructs end, by position of their content.</summary>
        public Dictionary<int, int> ArithmeticEnds { get; } = [];

        /// <summary>Where the groups of the extended globs end, by position of their parenthesis, or -1.</summary>
        public Dictionary<int, int> ExtendedGlobEnds { get; } = [];

        /// <summary>Where the subscripts end, by position of their bracket, or -1.</summary>
        public Dictionary<(int Position, bool AllowsBlanks), int> SubscriptEnds { get; } = [];

        /// <summary>No bracket expression that starts between these positions is closed.</summary>
        public (int Start, int End) UnclosedBrackets { get; set; } = (-1, -1);

        /// <summary>Whether a subscript that is not closed was reported, which bash stops at.</summary>
        public bool HasUnclosedSubscript { get; set; }
    }

    /// <summary>The content of a substitution or of an arithmetic expansion, and what reading it produced.</summary>
    private sealed record SubstitutionBody(GreenNode Content, ScannedToken CloseToken, int End, Diagnostic[] Diagnostics, PendingHereDocument[] HereDocuments, bool HasCommand);

    /// <summary>
    /// Collects the parts of a text from the first one that has to be in the tree, such as one that holds a command; the
    /// ones before it stay plain text.
    /// </summary>
    private sealed class TextParts(bool keepsAll = false)
    {
        public List<ShellWordPartSyntax>? Parts { get; private set; }

        /// <summary>The position of the first part.</summary>
        public int Start { get; private set; }

        public void Add(ShellWordPartSyntax part, int start, bool isInTree)
        {
            if (Parts is null)
            {
                if (!isInTree && !keepsAll)
                    return;

                Parts = [];
                Start = start;
            }

            Parts.Add(part);
        }
    }

    // ---- regions ----

    private readonly record struct RegionState(PosixLexer.State Lexer, Region Region, int ContextBase);

    /// <summary>Reads what follows as a text of its own, which ends where the region does whatever it holds.</summary>
    private RegionState EnterRegion(PosixLexer.State lexerState)
    {
        var state = new RegionState(lexerState, _region, _contextBase);
        _region = new Region();
        _contextBase = _contexts.Count;

        return state;
    }

    private void LeaveRegion(RegionState state, int position)
    {
        _lexer.Leave(state.Lexer, position);
        _region = state.Region;
        _contextBase = state.ContextBase;
    }

    // ---- look-ahead ----

    /// <summary>
    /// Returns the position just past the quoting or substitution starting at <paramref name="position"/>, or -1 when
    /// none starts there. Scans that look for a closing delimiter use it so a delimiter inside quotes, or inside a
    /// nested substitution, does not end what they are scanning.
    /// </summary>
    private int SkipQuotedOrSubstitution(int position, bool inDoubleQuotes = false)
    {
        var text = _lexer.Text;
        if (position >= text.Length)
            return -1;

        switch (text[position])
        {
            case '\\':
                return Math.Min(position + Math.Max(2, _lexer.GetLineContinuationLength(position)), text.Length);

            case '\'' when !inDoubleQuotes:
                var singleQuoteEnd = text.IndexOf('\'', position + 1, StringComparison.Ordinal);
                return singleQuoteEnd < 0 ? text.Length : singleQuoteEnd + 1;

            case '"' when !inDoubleQuotes:
            {
                var scan = position + 1;
                while (scan < text.Length && text[scan] != '"')
                {
                    scan = SkipQuotedOrSubstitution(scan, inDoubleQuotes: true) is > 0 and var next ? next : scan + 1;
                }

                return Math.Min(scan + 1, text.Length);
            }

            case '`':
                return FindBackquoteEnd(position + 1) is >= 0 and var backquoteEnd ? backquoteEnd + 1 : text.Length;

            case '$':
            {
                var next = _lexer.SkipLineContinuations(position + 1);
                var isConstruct = next < text.Length && text[next] switch
                {
                    '(' or '{' => true,
                    '[' => !IsPosixSh,
                    '\'' or '"' => !inDoubleQuotes && _options.Dialect.HasFeature(ShellDialectFeatures.DollarQuoting),
                    _ => false,
                };

                return isConstruct ? FindDollarPartEnd(position, inDoubleQuotes) : -1;
            }

            default:
                return -1;
        }
    }

    /// <summary>Returns the position of the backquote that closes the one before <paramref name="position"/>, or -1.</summary>
    private int FindBackquoteEnd(int position)
    {
        var text = _lexer.Text;
        while (position < text.Length && text[position] != '`')
        {
            position += text[position] == '\\' ? 2 : 1;
        }

        return position < text.Length ? position : -1;
    }

    /// <summary>
    /// Returns where the expansion, substitution, or quoted string starting with the <c>$</c> at
    /// <paramref name="position"/> ends. Only the grammar tells: a <c>)</c> can close a pattern of a <c>case</c>, and an
    /// apostrophe can be in a comment. So this parses the construct and forgets the tree.
    /// </summary>
    private int FindDollarPartEnd(int position, bool inDoubleQuotes)
    {
        if (_region.Ends.TryGetValue((position, inDoubleQuotes), out var end))
            return end;

        // The parse this prepares reaches the same depth, and reports it.
        if (_depth >= _options.MaxRecursionDepth)
        {
            end = _lexer.Text.Length;
        }
        else
        {
            var state = BeginTentativeParse();
            _depth++;
            _lexer.Position = position;
            ParseDollarPart(leadingTrivia: null, position, inDoubleQuotes);
            end = Math.Min(_lexer.Position, _lexer.Text.Length);
            _depth--;
            RollBack(state);
        }

        _region.Ends[(position, inDoubleQuotes)] = end;

        return end;
    }

    private readonly record struct ParserState(
        int Position,
        GreenNode?[] Trivia,
        int TriviaStart,
        int DiagnosticCount,
        PendingHereDocument[] HereDocuments,
        PendingHereDocument[] NestedHereDocuments,
        bool LastCommandEndsWithExpressionDelimiter,
        bool LastCommandIsAnonymousFunction,
        bool HasUnclosedSubscript);

    private ParserState BeginTentativeParse()
    {
        _tentativeDepth++;
        var state = new ParserState(
            _lexer.Position,
            _pendingTrivia.Count == 0 ? [] : [.. _pendingTrivia],
            _pendingTriviaStart,
            _diagnostics.Count,
            _hereDocuments.Count == 0 ? [] : [.. _hereDocuments],
            _nestedHereDocuments.Count == 0 ? [] : [.. _nestedHereDocuments],
            _lastCommandEndsWithExpressionDelimiter,
            _lastCommandIsAnonymousFunction,
            _region.HasUnclosedSubscript);
        _pendingTrivia.Clear();

        return state;
    }

    /// <summary>Ends a tentative parse that is kept.</summary>
    private void Commit() => _tentativeDepth--;

    /// <summary>Ends a tentative parse, and puts the parser back to where it started.</summary>
    private void RollBack(ParserState state)
    {
        _tentativeDepth--;
        _lexer.Position = state.Position;
        _pendingTrivia.Clear();
        _pendingTrivia.AddRange(state.Trivia);
        _pendingTriviaStart = state.TriviaStart;
        Truncate(_diagnostics, state.DiagnosticCount);
        _hereDocuments.Clear();
        _hereDocuments.AddRange(state.HereDocuments);
        _nestedHereDocuments.Clear();
        _nestedHereDocuments.AddRange(state.NestedHereDocuments);
        _lastCommandEndsWithExpressionDelimiter = state.LastCommandEndsWithExpressionDelimiter;
        _lastCommandIsAnonymousFunction = state.LastCommandIsAnonymousFunction;
        _region.HasUnclosedSubscript = state.HasUnclosedSubscript;
    }

    private static void Truncate<T>(List<T> list, int count) => list.RemoveRange(count, list.Count - count);

    /// <summary>
    /// Reads the content of a substitution, from the current position to its closing token included, or takes it from the
    /// previous time it was read.
    /// </summary>
    private SubstitutionBody ReadBody(Func<(GreenNode Content, ScannedToken CloseToken, PendingHereDocument[] HereDocuments)> read)
    {
        var start = _lexer.Position;
        if (_region.Bodies.TryGetValue(start, out var known))
        {
            _lexer.Position = known.End;
            _diagnostics.AddRange(known.Diagnostics);
            if (known.HasCommand)
            {
                _commandCount++;
            }

            return known;
        }

        var diagnosticCount = _diagnostics.Count;
        var commandCount = _commandCount;
        var (content, closeToken, hereDocuments) = read();
        Diagnostic[] diagnostics = _tentativeDepth > 0 ? [.. CollectionsMarshal.AsSpan(_diagnostics)[diagnosticCount..]] : [];
        var body = new SubstitutionBody(content, closeToken, _lexer.Position, diagnostics, hereDocuments, _commandCount != commandCount);
        if (_tentativeDepth > 0)
        {
            _region.Bodies[start] = body;
        }

        return body;
    }

    // ---- text with nested commands ----

    /// <summary>
    /// Reads the text up to <paramref name="end"/> as one token when it holds no command. Otherwise the token stops at the
    /// first part that holds one, and the parts are returned from there. With <paramref name="keepsExpansions"/>, a variable
    /// reference or an arithmetic expansion counts as a command does.
    /// </summary>
    private (ScannedToken Token, List<ShellWordPartSyntax>? Parts) ReadText(SyntaxKind kind, GreenNode? leadingTrivia, int end, TextMode mode, bool keepsExpansions = false)
    {
        var start = _lexer.Position;
        end = Math.Clamp(end, start, _lexer.Text.Length);
        var parts = new TextParts();
        if (_lexer.Text.AsSpan(start, end - start).IndexOfAny("$`<>") >= 0)
        {
            while (_lexer.Position < end)
            {
                var partStart = _lexer.Position;
                var commandCount = _commandCount;
                var expansionCount = _expansionCount;
                var part = ReadTextPart(end, mode);
                parts.Add(part, partStart, _commandCount != commandCount || (keepsExpansions && _expansionCount != expansionCount));
            }
        }
        else
        {
            _lexer.Position = end;
        }

        return CreateTextToken(kind, start, leadingTrivia, parts);
    }

    private ShellWordPartSyntax ReadTextPart(int end, TextMode mode)
    {
        var start = _lexer.Position;
        switch (_lexer.Current)
        {
            case '$':
                return ParseDollarPart(leadingTrivia: null, start, inDoubleQuotes: mode is TextMode.HereDocument);
            case '`':
                return ParseBackquoteSubstitution(leadingTrivia: null, start);
            case '\\':
                return ParseEscapeSequence(leadingTrivia: null, start, inDoubleQuotes: mode is TextMode.HereDocument);
            case '\'' when mode is not TextMode.HereDocument:
                return ParseSingleQuotedString(leadingTrivia: null, start, isExpanded: mode is TextMode.Arithmetic);
            case '"' when mode is not TextMode.HereDocument:
                return ParseDoubleQuotedString(leadingTrivia: null, start);
            case '<' or '>' when mode is TextMode.Word or TextMode.Conditional && IsAtProcessSubstitution():
                return ParseProcessSubstitution(leadingTrivia: null);
        }

        do
        {
            _lexer.Position = mode is TextMode.Conditional && _lexer.IsAtComment(_lexer.Position)
                ? _lexer.FindLineBreak(_lexer.Position)
                : _lexer.Position + 1;
        }
        while (_lexer.Position < end && _lexer.Current is not ('$' or '`' or '\\' or '\'' or '"' or '<' or '>'));

        return new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia: null, start));
    }

    /// <summary>Creates the token of the text read since <paramref name="start"/> and of its parts.</summary>
    private (ScannedToken Token, List<ShellWordPartSyntax>? Parts) CreateTextToken(SyntaxKind kind, int start, GreenNode? leadingTrivia, TextParts parts)
    {
        var end = _lexer.Position;
        if (parts.Parts is not null)
        {
            _lexer.Position = parts.Start;
        }

        var token = kind is SyntaxKind.VariableNameToken
            ? CreateTokenWithoutLineContinuations(kind, start, leadingTrivia)
            : _lexer.CreateToken(kind, start, leadingTrivia, start);
        _lexer.Position = end;

        return (token, parts.Parts);
    }

    /// <summary>
    /// Adds the text up to <paramref name="end"/> to a word: one part of kind <paramref name="kind"/> when nothing in it is
    /// expanded, or the commands, the variable references and the arithmetic expansions, and the text around them.
    /// </summary>
    private void AddTextParts(List<ShellWordPartSyntax> parts, SyntaxKind kind, GreenNode? leadingTrivia, int end, TextMode mode)
    {
        var (token, nestedParts) = ReadText(kind, leadingTrivia, end, mode, keepsExpansions: true);
        if (nestedParts is null)
        {
            parts.Add(kind is SyntaxKind.BareTextToken ? new ShellLiteralWordPartSyntax(token) : new ShellGlobSyntax(token));
            return;
        }

        parts.Add(new ShellLiteralWordPartSyntax(new ScannedToken(SyntaxKind.BareTextToken, token.Text, token.ValueText, leadingTrivia: leadingTrivia)));
        parts.AddRange(nestedParts);
    }

    private ShellRawExpressionSyntax ReadRawExpression(int end, TextMode mode)
    {
        var (token, parts) = ReadText(SyntaxKind.BareTextToken, leadingTrivia: null, end, mode);

        return new ShellRawExpressionSyntax(token, ParserHelpers.List(parts));
    }

    /// <summary>
    /// Reads the content of quotes that do not prevent the expansions, such as <c>'$(cmd)'</c> in an arithmetic
    /// expression.
    /// </summary>
    private void ReadExpandedText(TextParts parts, int start, int end)
    {
        var state = EnterRegion(_lexer.EnterRegion(start, end));
        var outerHereDocuments = EnterHereDocumentScope('\0');
        while (!_lexer.IsAtEnd)
        {
            var partStart = _lexer.Position;
            var commandCount = _commandCount;
            var part = ReadTextPart(_lexer.Text.Length, TextMode.HereDocument);
            parts.Add(part, start + partStart, _commandCount != commandCount);
        }

        LeaveExpandedTextHereDocumentScope(outerHereDocuments);
        LeaveRegion(state, end);
    }

    // ---- parameter expansions ----

    private ShellWordPartSyntax ParseBracedVariableReference(GreenNode? leadingTrivia, int fullStart, bool inDoubleQuotes)
    {
        _expansionCount++;

        // Most expansions hold neither quotes nor another expansion.
        var dollarStart = _lexer.Position;
        var contentStart = _lexer.GetPositionOf(1) + 1;
        var special = _lexer.Text.AsSpan(contentStart).IndexOfAny("}{'\"`$\\<>");
        var isPlainText = special < 0 || _lexer.Text[contentStart + special] == '}';
        if (!isPlainText && !TryEnterRecursion(_lexer.GetSourceSpan(dollarStart, 2)))
            return new ShellLiteralWordPartSyntax(ConsumeRestAsText(dollarStart, leadingTrivia));

        _lexer.Position++;
        var dollarToken = _lexer.CreateToken(SyntaxKind.DollarToken, dollarStart, leadingTrivia, fullStart);

        var braceStart = _lexer.Position;
        _lexer.Position = contentStart;
        var openBraceToken = CreateTokenWithoutLineContinuations(SyntaxKind.OpenBraceToken, braceStart, leadingTrivia: null);

        var nameStart = _lexer.Position;
        var parts = new TextParts();
        if (isPlainText)
        {
            _lexer.Position = special < 0 ? _lexer.Text.Length : contentStart + special;
        }
        else
        {
            ReadBracedText(parts, inDoubleQuotes);
            _depth--;
        }

        var (nameToken, nameParts) = CreateTextToken(SyntaxKind.VariableNameToken, nameStart, leadingTrivia: null, parts);

        ScannedToken closeBraceToken;
        if (_lexer.IsAtEnd)
        {
            AddDiagnostic(openBraceToken.Span, "SHELL0005", "Unterminated parameter expansion.");
            closeBraceToken = MissingToken(SyntaxKind.CloseBraceToken, _lexer.SourcePosition);
        }
        else
        {
            var closeStart = _lexer.Position;
            _lexer.Position++;
            closeBraceToken = _lexer.CreateToken(SyntaxKind.CloseBraceToken, closeStart, null, closeStart);
        }

        return new ShellVariableReferenceSyntax(dollarToken, openBraceToken, nameToken, ParserHelpers.List(nameParts), closeBraceToken);
    }

    /// <summary>Reads the text between the braces of a parameter expansion, up to the closing one.</summary>
    private void ReadBracedText(TextParts parts, bool inDoubleQuotes)
    {
        var operatorPosition = FindExpansionOperator(_lexer.Position);
        var operandMode = GetExpansionOperandMode(operatorPosition);
        var depth = 0;
        while (!_lexer.IsAtEnd && (_lexer.Current != '}' || depth > 0))
        {
            var partStart = _lexer.Position;
            var commandCount = _commandCount;
            var mode = partStart < operatorPosition ? ExpansionOperandMode.Arithmetic : operandMode;
            var current = _lexer.Current;

            if (current == '\'' && inDoubleQuotes && mode is ExpansionOperandMode.Word && !IsPosixSh && !IsZsh)
            {
                // Inside double quotes, a quote in the operand is an ordinary character that does not prevent the
                // expansions. In bash it still protects a `}` though, so it has to be paired.
                ReadLiteralQuotes(parts);
                continue;
            }

            // Only bash pairs that quote; the other shells do it only in the operand of an operator that takes a pattern.
            var isLiteralQuote = current == '\'' && inDoubleQuotes && (IsZsh || (IsPosixSh && mode is not ExpansionOperandMode.Pattern));
            ShellWordPartSyntax? part = current switch
            {
                '\'' when !isLiteralQuote => ParseSingleQuotedString(leadingTrivia: null, partStart, isExpanded: mode is ExpansionOperandMode.Arithmetic),
                '"' => ParseDoubleQuotedString(leadingTrivia: null, partStart),
                '`' => ParseBackquoteSubstitution(leadingTrivia: null, partStart, inDoubleQuotes),

                // `$'...'` is a quoted string here even inside double quotes, as in `"${x//$'\''/}"`.
                '$' when _lexer.Peek(1) == '\'' => ParseDollarPart(leadingTrivia: null, partStart, inDoubleQuotes: false),
                '$' => ParseDollarPart(leadingTrivia: null, partStart, inDoubleQuotes),
                '\\' => ParseEscapeSequence(leadingTrivia: null, partStart, inDoubleQuotes),
                '<' or '>' when !inDoubleQuotes && IsAtProcessSubstitution() => ParseProcessSubstitution(leadingTrivia: null),
                _ => null,
            };

            if (part is null)
            {
                // Only zsh pairs a bare `{` with a `}`, and only outside double quotes: `${x:-{a}b}` is `{ab}` elsewhere.
                if (current == '{' && IsZsh && !inDoubleQuotes)
                {
                    depth++;
                }
                else if (current == '}')
                {
                    depth--;
                }

                do
                {
                    _lexer.Position++;
                }
                while (!_lexer.IsAtEnd && _lexer.Current is not ('}' or '{' or '\'' or '"' or '`' or '$' or '\\' or '<' or '>'));

                part = new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, partStart, leadingTrivia: null, partStart));
            }

            parts.Add(part, partStart, _commandCount != commandCount);
        }
    }

    private void ReadLiteralQuotes(TextParts parts)
    {
        var start = _lexer.Position;
        var end = _lexer.Text.IndexOf('\'', start + 1, StringComparison.Ordinal);
        _lexer.Position++;
        parts.Add(new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, start, leadingTrivia: null, start)), start, isInTree: false);
        if (end < 0)
        {
            AddDiagnostic(_lexer.GetSourceSpan(start, 1), "SHELL0003", "Unterminated single-quoted string.");
            return;
        }

        ReadExpandedText(parts, start + 1, end);
        _lexer.Position++;
        parts.Add(new ShellLiteralWordPartSyntax(_lexer.CreateToken(SyntaxKind.BareTextToken, end, leadingTrivia: null, end)), end, isInTree: false);
    }

    /// <summary>What the text after the operator of a parameter expansion is, which decides what a quote does there.</summary>
    private enum ExpansionOperandMode
    {
        /// <summary>A word, as in <c>${name:-word}</c>.</summary>
        Word,

        /// <summary>A pattern, as in <c>${name#pattern}</c>, where the quotes work even inside double quotes.</summary>
        Pattern,

        /// <summary>An offset and a length, as in <c>${name:1:2}</c>.</summary>
        Arithmetic,
    }

    /// <summary>Returns the position after the name and the subscript of the parameter that starts at <paramref name="position"/>.</summary>
    private int FindExpansionOperator(int position)
    {
        var text = _lexer.Text;
        char At(int index) => index < text.Length ? text[index] : '\0';

        // `${#name}` is the length of a parameter, and `${!name}` the parameter that another one names.
        if (At(position) is '#' or '!' && (PosixLexer.IsNameCharacter(At(position + 1)) || At(position + 1) is '@' or '*'))
        {
            position++;
        }

        if (PosixLexer.IsNameCharacter(At(position)))
        {
            position = SkipName(position);
        }
        else if (PosixLexer.IsSpecialParameter(At(position)))
        {
            position++;
        }

        return At(position) == '[' && FindSubscriptEnd(position, allowsBlanks: true) is > 0 and var end ? end : position;
    }

    private ExpansionOperandMode GetExpansionOperandMode(int position)
    {
        var text = _lexer.Text;
        char At(int index) => index < text.Length ? text[index] : '\0';

        return At(position) switch
        {
            '#' or '%' or '/' or '^' or ',' or '~' or '@' => ExpansionOperandMode.Pattern,
            ':' when !IsPosixSh && !IsZsh && At(position + 1) is not ('-' or '=' or '?' or '+') => ExpansionOperandMode.Arithmetic,
            _ => ExpansionOperandMode.Word,
        };
    }

    // ---- here-documents ----

    /// <summary>The here-documents announced since the last line break, by scope; the last scope is the current one.</summary>
    private readonly List<PendingHereDocument> _hereDocuments = [];

    /// <summary>
    /// The ones announced in a substitution that ended before the line break, which bash reads after it, in front of the
    /// ones of the scope around the substitution.
    /// </summary>
    private readonly List<PendingHereDocument> _nestedHereDocuments = [];

    private HereDocumentScope _hereDocumentScope;

    /// <summary>
    /// A substitution reads its own here-documents: a body announced inside it starts on a line inside it, and one
    /// announced before it is still waiting for the line break after it.
    /// </summary>
    /// <param name="Start">The index in <see cref="_hereDocuments"/> of the first one of the scope.</param>
    /// <param name="NestedStart">The index in <see cref="_nestedHereDocuments"/> of the first one of the scope.</param>
    /// <param name="CloseCharacter">The character that closes the substitution, unless it is known where it ends.</param>
    private readonly record struct HereDocumentScope(int Start, int NestedStart, char CloseCharacter);

    private bool HasPendingHereDocuments => _hereDocuments.Count > _hereDocumentScope.Start || _nestedHereDocuments.Count > _hereDocumentScope.NestedStart;

    private HereDocumentScope EnterHereDocumentScope(char closeCharacter)
    {
        var outer = _hereDocumentScope;
        _hereDocumentScope = new HereDocumentScope(_hereDocuments.Count, _nestedHereDocuments.Count, closeCharacter);

        return outer;
    }

    /// <summary>Goes back to the scope around a substitution, and returns the here-documents whose body was not found in it.</summary>
    private PendingHereDocument[] ExitHereDocumentScope(HereDocumentScope outer, ScannedToken closeToken)
    {
        var unread = TakePendingHereDocuments();
        foreach (var hereDocument in unread)
        {
            AddDiagnostic(new TextSpan(closeToken.Start, 0), "SHELL0011", $"The here-document is not closed by '{hereDocument.Delimiter}'.", DiagnosticSeverity.Warning);
        }

        _hereDocumentScope = outer;

        return unread;
    }

    /// <summary>
    /// Goes back to the scope around a text that the shell only parses when it expands it. The here-documents whose body was
    /// not found in it end with it: their body is not in the lines after the text. They are already reported.
    /// </summary>
    private void LeaveExpandedTextHereDocumentScope(HereDocumentScope outer)
    {
        TakePendingHereDocuments();
        _hereDocumentScope = outer;
    }

    private PendingHereDocument[] TakePendingHereDocuments()
    {
        if (!HasPendingHereDocuments)
            return [];

        PendingHereDocument[] pending =
        [
            .. CollectionsMarshal.AsSpan(_nestedHereDocuments)[_hereDocumentScope.NestedStart..],
            .. CollectionsMarshal.AsSpan(_hereDocuments)[_hereDocumentScope.Start..],
        ];
        Truncate(_nestedHereDocuments, _hereDocumentScope.NestedStart);
        Truncate(_hereDocuments, _hereDocumentScope.Start);

        return pending;
    }

    private void AddPendingHereDocument(ShellWordSyntax target, int targetStart, bool stripsTabs)
    {
        var text = _lexer.Text[targetStart.._lexer.Position];
        var isQuoted = false;
        for (var index = 0; index < target.PartCount(); index++)
        {
            isQuoted |= target.Part(index) switch
            {
                ShellQuotedStringSyntax => true,
                ShellEscapeSequenceSyntax escape => escape.GetSlot(0) is Meziantou.Framework.Language.InternalSyntax.SyntaxToken { ValueText.Length: > 0 },
                _ => false,
            };
        }

        _hereDocuments.Add(new PendingHereDocument(
            GetHereDocumentDelimiter(text, _options.Dialect),
            isQuoted,
            stripsTabs,
            IsFollowedByCarriageReturn: _lexer.Current == '\r'));
    }

    /// <summary>
    /// Returns the line that ends a here-document introduced with <paramref name="word"/>. The delimiter is the word
    /// with its quotes removed and nothing expanded, so <c>&lt;&lt;"$EOF"</c> ends at a line reading <c>$EOF</c>.
    /// </summary>
    internal static string GetHereDocumentDelimiter(string word, ShellDialect dialect)
    {
        var hasDollarQuoting = dialect.HasFeature(ShellDialectFeatures.DollarQuoting);
        var isZsh = dialect.HasFeature(ShellDialectFeatures.ZshExtensions);
        var delimiter = new StringBuilder(word.Length);
        var quote = '\0';
        for (var index = 0; index < word.Length; index++)
        {
            var current = word[index];
            if (quote == '\'')
            {
                if (current == '\'')
                {
                    quote = '\0';
                }
                else
                {
                    delimiter.Append(current);
                }
            }
            else if (current == '\\' && index + 1 < word.Length && SourceText.GetLineBreakLength(word, index + 1) is > 0 and var lineBreakLength)
            {
                index += lineBreakLength;
            }
            else if (current == '\\' && index + 1 < word.Length && (quote == '\0' || word[index + 1] is '$' or '`' or '"' or '\\'))
            {
                delimiter.Append(word[++index]);
            }
            else if (current == '"')
            {
                quote = quote == '"' ? '\0' : '"';
            }
            else if (current == '\'' && quote == '\0')
            {
                quote = '\'';
            }
            else if (current == '$' && quote == '\0' && hasDollarQuoting && index + 1 < word.Length && word[index + 1] is '\'' or '"')
            {
                // `$"EOF"` quotes the delimiter the same way the plain form does, and `$'EOF'` also has escapes.
                if (word[index + 1] == '\'')
                {
                    delimiter.Append(AnsiCString.Decode(word, index + 2, isZsh, out var end));
                    index = Math.Min(end, word.Length - 1);
                }
            }
            else
            {
                delimiter.Append(current);
            }
        }

        return delimiter.ToString();
    }

    /// <summary>
    /// Reads the bodies that start at the current position, when it is the end of a line. Used where the grammar allows a
    /// line break outside a statement list, as in <c>case $x in</c>.
    /// </summary>
    private GreenNode? ReadHereDocumentsAtEndOfLine()
    {
        if (!HasPendingHereDocuments)
            return null;

        AccumulateInlineTrivia();
        if (!_lexer.IsAtEnd && !_lexer.IsAtLineBreak)
            return null;

        return ParserHelpers.List(ReadPendingHereDocuments());
    }

    /// <summary>
    /// Reads the bodies announced by the <c>&lt;&lt;</c> redirections since the last line break. The current position
    /// is the line break the bodies start after, so they follow the command line rather than nest inside it.
    /// </summary>
    private PosixHereDocumentSyntax[] ReadPendingHereDocuments()
    {
        var pending = TakePendingHereDocuments();
        var hereDocuments = new PosixHereDocumentSyntax[pending.Length];
        for (var index = 0; index < pending.Length; index++)
        {
            hereDocuments[index] = ReadHereDocument(pending[index]);
        }

        return hereDocuments;
    }

    private PosixHereDocumentSyntax ReadHereDocument(PendingHereDocument hereDocument)
    {
        var (trivia, fullStart) = TakeTrivia();
        var bodyStart = _lexer.Position;
        _lexer.Position += _lexer.GetLineBreakLength(bodyStart);

        var (delimiterStart, delimiterEnd) = FindHereDocumentDelimiter(hereDocument);
        ScannedToken delimiterToken;
        if (delimiterEnd < 0)
        {
            // The shells read the body up to the end of the input and only warn about it.
            AddDiagnostic(new TextSpan(_lexer.SourcePosition, 0), "SHELL0011", $"The here-document is not closed by '{hereDocument.Delimiter}'.", DiagnosticSeverity.Warning);
            delimiterEnd = delimiterStart;
            delimiterToken = MissingToken(SyntaxKind.BareTextToken, _lexer.SourcePosition);
        }
        else
        {
            _lexer.Position = delimiterEnd;
            delimiterToken = _lexer.CreateToken(SyntaxKind.BareTextToken, delimiterStart, leadingTrivia: null, delimiterStart);
        }

        // The content of the body cannot reach past it, whatever it leaves open.
        ScannedToken bodyToken;
        List<ShellWordPartSyntax>? bodyParts = null;
        if (hereDocument.IsQuoted)
        {
            _lexer.Position = delimiterStart;
            bodyToken = _lexer.CreateToken(SyntaxKind.BareTextToken, bodyStart, trivia, fullStart);
        }
        else
        {
            var region = EnterRegion(_lexer.EnterRegion(bodyStart, delimiterStart));
            var outerHereDocuments = EnterHereDocumentScope('\0');
            (bodyToken, bodyParts) = ReadText(SyntaxKind.BareTextToken, trivia, _lexer.Text.Length, TextMode.HereDocument);
            LeaveExpandedTextHereDocumentScope(outerHereDocuments);
            LeaveRegion(region, delimiterStart);
        }

        _lexer.Position = delimiterEnd;

        return new PosixHereDocumentSyntax(bodyToken, ParserHelpers.List(bodyParts), delimiterToken);
    }

    /// <summary>
    /// Returns where the line that closes a here-document starts and ends, from the first line of the body. The end is -1
    /// when no line does, and the start is then the end of the text.
    /// </summary>
    private (int Start, int End) FindHereDocumentDelimiter(PendingHereDocument hereDocument)
    {
        var text = _lexer.Text;
        while (!_lexer.IsAtEnd)
        {
            var lineStart = _lexer.Position;
            var lineEnd = _lexer.FindLineBreak(lineStart);
            var line = text.AsSpan(lineStart, lineEnd - lineStart);

            // A backslash at the end of a line joins it with the next one before the shell looks for the delimiter.
            if (!hereDocument.IsQuoted && EndsWithLineContinuation(line) && lineEnd < text.Length)
            {
                var joinedLine = new StringBuilder();
                while (EndsWithLineContinuation(line) && lineEnd < text.Length)
                {
                    joinedLine.Append(line[..^1]);
                    var nextLineStart = lineEnd + _lexer.GetLineBreakLength(lineEnd);
                    lineEnd = _lexer.FindLineBreak(nextLineStart);
                    line = text.AsSpan(nextLineStart, lineEnd - nextLineStart);
                }

                joinedLine.Append(line);
                line = joinedLine.ToString();
            }

            var lineBreakLength = _lexer.GetLineBreakLength(lineEnd);
            var indentation = hereDocument.StripsTabs ? line.Length - line.TrimStart('\t').Length : 0;
            line = line[indentation..];
            if (line.SequenceEqual(hereDocument.Delimiter))
            {
                _lexer.Position = lineEnd + lineBreakLength;

                // A carriage return is part of the line on Linux, and of the delimiter when one follows it.
                if (lineBreakLength > 0 && hereDocument.IsFollowedByCarriageReturn != (text[lineEnd] == '\r'))
                {
                    AddDiagnostic(_lexer.GetSourceSpan(lineStart, lineEnd - lineStart), "SHELL0017", "The line breaks are not the same here and after the here-document operator, so this line does not close the here-document on Linux.", DiagnosticSeverity.Warning);
                }

                return (lineStart, _lexer.Position);
            }

            // In a command substitution, bash also takes the delimiter in front of the closing parenthesis, and warns.
            if (IsBash
                && _hereDocumentScope.CloseCharacter != '\0'
                && hereDocument.Delimiter.Length > 0
                && line.StartsWith(hereDocument.Delimiter, StringComparison.Ordinal)
                && line.Contains(_hereDocumentScope.CloseCharacter)
                && text.AsSpan(lineStart + indentation).StartsWith(hereDocument.Delimiter, StringComparison.Ordinal))
            {
                var end = lineStart + indentation + hereDocument.Delimiter.Length;
                AddDiagnostic(_lexer.GetSourceSpan(lineStart, end - lineStart), "SHELL0011", $"The here-document is not closed by a line that holds only '{hereDocument.Delimiter}'.", DiagnosticSeverity.Warning);

                return (lineStart, end);
            }

            _lexer.Position = lineEnd + lineBreakLength;
        }

        return (text.Length, -1);
    }

    private static bool EndsWithLineContinuation(ReadOnlySpan<char> line) => (line.Length - line.TrimEnd('\\').Length) % 2 == 1;
}
