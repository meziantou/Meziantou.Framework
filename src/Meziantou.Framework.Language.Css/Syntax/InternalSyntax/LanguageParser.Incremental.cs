using System.Diagnostics;
using Meziantou.Framework.Language.InternalSyntax;
using GreenList = Meziantou.Framework.Language.InternalSyntax.SyntaxList;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Css.Syntax.InternalSyntax;

/// <summary>Parses a style sheet again after an edit, keeping the statements of the top level the edit did not reach.</summary>
/// <remarks>
/// <para>
/// A statement of the top level that ends with its closing token depends on its own text and on two things only: whether it
/// is the first one, and what the statements before it declare, which <see cref="TopLevelChange"/> records. The brackets that
/// are open before it cannot matter: one that is never closed makes its statement run to the end of the text, so there is no
/// statement after it.
/// </para>
/// <para>
/// The statements before the edit are kept as they are. The text after them is then read one statement at a time, until a
/// statement ends where one of the previous style sheet did, with the same declarations before it. The rest of the text is the
/// same in both, and is read from the same state, so the rest of the statements are the same too. Nothing else is assumed
/// about the edit: when it opens a comment, a string or a block, no statement ends at such a place until it is closed.
/// </para>
/// </remarks>
internal sealed partial class LanguageParser
{
    private const int InitialTokenCapacity = 256;

    /// <summary>The namespace prefixes that either the statements parsed so far or the ones they replace declare, but not both.</summary>
    private readonly HashSet<string> _differentNamespacePrefixes = new(StringComparer.Ordinal);

    // The opening tokens that are not closed yet, and where the next token starts
    private readonly Stack<int> _openTokens = new();
    private int _tokenCount;
    private int _nextTokenStart;

    /// <summary>Creates a parser that reads the tokens from <paramref name="position"/> on, one statement at a time.</summary>
    /// <param name="previousToken">The token that ends at <paramref name="position"/>, or <see langword="null"/> at the start of the text.</param>
    private LanguageParser(CssParseOptions options, int position, GreenToken? previousToken)
    {
        _options = options;
        _tokens = new GreenToken[InitialTokenCapacity];
        _starts = new int[InitialTokenCapacity];
        _match = new int[InitialTokenCapacity];
        _nextTokenStart = position;
        _endOfFile = -1;

        // The first token of the text is not parsed like the other ones, and an error about something missing is reported at
        // the end of the token before it.
        if (previousToken is not null)
        {
            _nextTokenStart -= previousToken.FullWidth;
            AddToken(previousToken);
            _index = _tokenCount;
        }
    }

    /// <summary>Parses the whole text.</summary>
    public static ParsedStyleSheet ParseText(SourceText text, CssParseOptions options)
    {
        var parser = new LanguageParser(text, options);

        return new ParsedStyleSheet(parser.ParseStyleSheet(), parser._topLevelChanges ?? [], parser._hasReachedStackLimit);
    }

    /// <summary>Parses <paramref name="newText"/>, taking from <paramref name="previous"/> the statements the edit did not change.</summary>
    /// <param name="previous">What parsing the previous text with the same options gave.</param>
    /// <param name="newText">The text to parse.</param>
    /// <param name="change">What differs between the two texts.</param>
    /// <param name="options">The options.</param>
    public static ParsedStyleSheet ParseChangedText(ParsedStyleSheet previous, SourceText newText, TextChangeRange change, CssParseOptions options)
    {
        // The style of an element is too short to be worth it, and its statements do not end the same way
        if (options.SourceKind != CssSourceKind.StyleSheet || previous.HasReachedStackLimit)
            return ParseText(newText, options);

        var previousStatements = previous.StyleSheet.GetSlot(0);
        var keptCount = CountStatementsBefore(previousStatements, change.Span.Start);
        var position = GreenNodeList.OffsetAt(previousStatements, keptCount);
        var previousToken = keptCount == 0 ? null : (GreenToken?)GreenNodeList.ElementAt(previousStatements, keptCount - 1)!.GetLastTerminal();
        var parser = new LanguageParser(options, position, previousToken);

        return parser.ParseChangedStatements(previous, new Lexer(newText, position), keptCount, change);
    }

    /// <summary>Gets how many statements an edit at <paramref name="changeStart"/> cannot change.</summary>
    private static int CountStatementsBefore(GreenNode? statements, int changeStart)
    {
        // What follows a statement decides where its trivia ends: a line feed after a carriage return, or the two characters
        // that open a comment. The last statement is never counted, as it may only end because the text does.
        const int LookAhead = 2;

        return statements is GreenList list && changeStart >= LookAhead ? list.FindSlotIndexContainingOffset(changeStart - LookAhead) : 0;
    }

    private ParsedStyleSheet ParseChangedStatements(ParsedStyleSheet previous, Lexer lexer, int keptCount, TextChangeRange change)
    {
        var previousStatements = previous.StyleSheet.GetSlot(0);
        var previousCount = GreenNodeList.Count(previousStatements);
        var previousChanges = previous.TopLevelChanges;
        var previousState = TopLevelState.Start;
        var previousChangeIndex = 0;

        var statements = RentList();
        statements.EnsureCapacity(previousCount);
        AddPreviousStatements(0, keptCount);
        for (; previousChangeIndex < previousChanges.Count && previousChanges[previousChangeIndex] is var kept && kept.StatementIndex < keptCount; previousChangeIndex++)
        {
            _topLevelStatementIndex = kept.StatementIndex;
            ChangeTopLevelState(kept.State, kept.NamespacePrefix);
            previousState = kept.State;
        }

        _differentNamespacePrefixes.Clear();

        var reusedCount = keptCount;
        var previousIndex = keptCount;
        GreenNode endOfFileToken;
        while (true)
        {
            if (FindSameStatement())
            {
                // The statements move by as many places as the edit added or removed
                var shift = statements.Count - previousIndex;
                AddPreviousStatements(previousIndex, previousCount);
                reusedCount += previousCount - previousIndex;
                for (; previousChangeIndex < previousChanges.Count; previousChangeIndex++)
                {
                    var moved = previousChanges[previousChangeIndex];
                    (_topLevelChanges ??= []).Add(moved with { StatementIndex = moved.StatementIndex + shift });
                }

                endOfFileToken = previous.StyleSheet.GetRequiredSlot(1);
                break;
            }

            ReadStatementTokens(lexer);
            while (!AtEnd)
            {
                _topLevelStatementIndex = statements.Count;
                ParseStatement(BlockContext.TopLevel, isTopLevel: true, nested: false, statements);
            }

            if (_endOfFile >= 0)
            {
                endOfFileToken = _tokens[_endOfFile];
                break;
            }
        }

        Debug.Assert(_pending.Count == 0, "Every statement of the top level takes its own diagnostics.");

        return new ParsedStyleSheet(new CssStyleSheetSyntax(PooledList(statements), endOfFileToken), _topLevelChanges ?? [], _hasReachedStackLimit, reusedCount);

        void AddPreviousStatements(int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                statements.Add(GreenNodeList.ElementAt(previousStatements, i));
            }
        }

        // Moves to the statement of the previous style sheet that starts where the next token does, if any, and determines
        // whether it is parsed the same way here.
        bool FindSameStatement()
        {
            if (_nextTokenStart < change.Span.Start + change.NewLength)
                return false;

            var previousPosition = _nextTokenStart - change.Delta;
            while (previousIndex < previousCount && GreenNodeList.OffsetAt(previousStatements, previousIndex) < previousPosition)
            {
                for (; previousChangeIndex < previousChanges.Count && previousChanges[previousChangeIndex].StatementIndex <= previousIndex; previousChangeIndex++)
                {
                    previousState = previousChanges[previousChangeIndex].State;
                    ToggleDifferentNamespacePrefix(previousChanges[previousChangeIndex].NamespacePrefix);
                }

                previousIndex++;
            }

            return previousIndex < previousCount
                && GreenNodeList.OffsetAt(previousStatements, previousIndex) == previousPosition
                && previousIndex > 0
                && _nextTokenStart > 0
                && previousState == _topLevelState
                && _differentNamespacePrefixes.Count == 0;
        }
    }

    /// <summary>Reads the tokens of the next statement of the top level, or the end-of-file token when there is none left.</summary>
    /// <remarks>This follows the same rules as <see cref="ParseStatement"/>, which then parses exactly these tokens.</remarks>
    private void ReadStatementTokens(Lexer lexer)
    {
        var first = _tokenCount;
        while (true)
        {
            var token = lexer.Read();
            var index = AddToken(token);
            var isEnd = (SyntaxKind)token.RawKind switch
            {
                SyntaxKind.EndOfFileToken => true,
                SyntaxKind.CdoToken or SyntaxKind.CdcToken => index == first,

                // A rule ends with its first block that is not inside something else
                SyntaxKind.CloseBraceToken => _openTokens.Count == 0 && _match[index] >= 0,

                // Only an at-rule can do without a block. In a selector, a semicolon is an error like any other.
                SyntaxKind.SemicolonToken => _openTokens.Count == 0 && _tokens[first].RawKind == (int)SyntaxKind.AtKeywordToken,
                _ => false,
            };

            if (!isEnd)
                continue;

            if (token.RawKind == (int)SyntaxKind.EndOfFileToken)
            {
                _endOfFile = index;
                _limit = index;
            }
            else
            {
                _limit = _tokenCount;
            }

            return;
        }
    }

    private int AddToken(GreenToken token)
    {
        var index = _tokenCount;
        if (index == _tokens.Length)
        {
            Array.Resize(ref _tokens, index * 2);
            Array.Resize(ref _starts, index * 2);
            Array.Resize(ref _match, index * 2);
        }

        _tokens[index] = token;
        _starts[index] = _nextTokenStart;
        MatchBracket(_tokens, _match, _openTokens, index);
        _nextTokenStart += token.FullWidth;
        _tokenCount++;

        return index;
    }

    /// <summary>Records what the current statement of the top level changes for the ones after it.</summary>
    private void ChangeTopLevelState(TopLevelState state, string? namespacePrefix = null)
    {
        var isNewPrefix = namespacePrefix is not null && _namespacePrefixes.Add(namespacePrefix);
        if (state == _topLevelState && !isNewPrefix)
            return;

        _topLevelState = state;
        (_topLevelChanges ??= []).Add(new TopLevelChange(_topLevelStatementIndex, state, isNewPrefix ? namespacePrefix : null));
        if (isNewPrefix)
        {
            ToggleDifferentNamespacePrefix(namespacePrefix);
        }
    }

    private void ToggleDifferentNamespacePrefix(string? prefix)
    {
        if (prefix is not null && !_differentNamespacePrefixes.Remove(prefix))
        {
            _differentNamespacePrefixes.Add(prefix);
        }
    }
}
