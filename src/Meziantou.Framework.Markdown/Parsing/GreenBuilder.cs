using System.Runtime.CompilerServices;
using Meziantou.Framework.Language.InternalSyntax;
using Green = Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;

namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>
/// Builds the green tree from the nodes and tokens found by the parser. The characters between two tokens are trivia: the
/// ones up to the end of the line of the first token are its trailing trivia, and the others are the leading trivia of the
/// second token, as in Roslyn. Every character of the text is in a token or in trivia, so the tree reproduces the text.
/// </summary>
internal ref struct GreenBuilder
{
    // The strings of one ASCII character, which most tokens and trivia are
    private static readonly string[] AsciiStrings = CreateAsciiStrings();

    // The most common trivia: green nodes have no position or parent, so trees share them, as Roslyn does
    private static readonly Green.SyntaxTrivia LineFeed = new((int)SyntaxKind.EndOfLineTrivia, "\n");
    private static readonly Green.SyntaxTrivia CarriageReturn = new((int)SyntaxKind.EndOfLineTrivia, "\r");
    private static readonly Green.SyntaxTrivia CarriageReturnLineFeed = new((int)SyntaxKind.EndOfLineTrivia, "\r\n");
    private static readonly Green.SyntaxTrivia Tab = new((int)SyntaxKind.WhitespaceTrivia, "\t");
    private static readonly Green.SyntaxTrivia BlockQuoteMarker = new((int)SyntaxKind.BlockQuoteMarkerTrivia, ">");
    private static readonly Green.SyntaxTrivia[] Spaces = [.. Enumerable.Range(1, 8).Select(count => new Green.SyntaxTrivia((int)SyntaxKind.WhitespaceTrivia, new string(' ', count)))];
    private static readonly Green.SyntaxTrivia[] ListItemIndents = [.. Enumerable.Range(1, 8).Select(count => new Green.SyntaxTrivia((int)SyntaxKind.ListItemIndentTrivia, new string(' ', count)))];
    private static readonly GreenNode DoubleLineFeed = Green.SyntaxList.ListNonNull([LineFeed, LineFeed])!;
    private static readonly GreenNode SpaceAndLineFeed = Green.SyntaxList.ListNonNull([Spaces[0], LineFeed])!;
    private static readonly GreenNode LineFeedAndSpace = Green.SyntaxList.ListNonNull([LineFeed, Spaces[0]])!;
    private static readonly GreenNode BlockQuoteMarkerAndSpace = Green.SyntaxList.ListNonNull([BlockQuoteMarker, Spaces[0]])!;

    // The tokens of one ASCII character without trivia, such as line endings, brackets and delimiters, by kind then character:
    // the trees of every document share them
    private static readonly Green.SyntaxToken?[]?[] AsciiTokens = new Green.SyntaxToken?[]?[(int)SyntaxKind.Document];

    private readonly string _text;
    private readonly MarkdownSyntaxExtension[]? _syntaxExtensions;
    private readonly ReadOnlySpan<TriviaSpan> _triviaSpans;
    private readonly ReadOnlySpan<BuildElement> _elements;
    private readonly CachedToken[] _tokenCache;
    private GreenNodeStack _trivia;

    // The children of the nodes being built: the children of a node are at the end, from where the node started
    private GreenNodeStack _children;

    // The recent tokens of a thread, by a hash of their kind, text, and trivia: a token of the same kind, text, and trivia
    // reuses the cached token itself, and otherwise reuses the string of the cached one. Documents repeat many tokens, such as
    // the fences and the info strings of the code blocks, the lines of code, and the delimiters. The cache is lossy, as the
    // string table of Roslyn: a token replaces the one of the same hash, so that it costs a fixed array per thread, not an entry
    // per distinct text. The tokens and cached trivia are short, so that a thread keeps at most about 1 MB.
    private const int TokenCacheSize = 4096;
    private const int MaximumCachedTokenLength = 64;
    private const int MaximumCachedTriviaWidth = 16;

    [ThreadStatic]
    private static CachedToken[]? s_tokenCache;

    // The token before the one being built: where it starts and ends, and where the trivia after it splits
    private bool _hasPrevious;
    private int _previousStart;
    private int _previousEnd;
    private int _previousSplit;
    private int _triviaSpanIndex;

    private GreenBuilder(string text, ReadOnlySpan<BuildElement> elements, ReadOnlySpan<TriviaSpan> triviaSpans, MarkdownSyntaxExtension[]? syntaxExtensions)
    {
        _text = text;
        _syntaxExtensions = syntaxExtensions;
        _triviaSpans = triviaSpans;
        _elements = elements;
        _tokenCache = s_tokenCache ??= new CachedToken[TokenCacheSize];
        _trivia = new GreenNodeStack(16);
        _children = new GreenNodeStack(Math.Min(Math.Max(64, elements.Length / 4), 4096));
    }

    /// <summary>Builds the tree of a document, the first element, which the other elements are the descendants of.</summary>
    public static GreenNode Build(string text, TreeBuffer elements, MarkdownSyntaxExtension[]? syntaxExtensions)
    {
        var builder = new GreenBuilder(text, elements.AsSpan(), elements.AsTriviaSpan(), syntaxExtensions);
        try
        {
            var document = builder._elements[0];
            var end = 1 + document.Value;
            var index = 1;
            var rareKinds = builder.BuildChildren(ref index, end);

            // The end of file token has the trivia after the last token
            builder._children.Push(new Green.SyntaxToken((int)SyntaxKind.EndOfFileToken, "", builder.CreateTrivia(builder._previousSplit, text.Length), trailingTrivia: null, isMissing: false));
            return new MarkdownNode(SyntaxKind.Document, builder._children.From(0), rareKinds);
        }
        finally
        {
            builder._trivia.Dispose();
            builder._children.Dispose();
        }
    }

    // Where the trivia between the previous token and a token that starts at nextStart is split: the trailing trivia of the
    // previous token goes up to the end of its line, unless the token ends the line itself (a line ending, or a line of code)
    private readonly int GetTriviaSplit(int nextStart)
    {
        var start = _previousEnd;
        if (!_hasPrevious || (_previousEnd > _previousStart && _text[_previousEnd - 1] is '\r' or '\n'))
        {
            return start;
        }

        var split = start;
        var text = _text;
        while (split < nextStart && text[split] is not ('\r' or '\n'))
        {
            split++;
        }

        if (split < nextStart)
        {
            split += text[split] == '\r' && split + 1 < nextStart && text[split + 1] == '\n' ? 2 : 1;
        }

        return split;
    }

    // Where the token after the element at index starts, or where the text ends
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int GetNextTokenStart(int index)
    {
        var elements = _elements;
        for (var i = index + 1; i < elements.Length; i++)
        {
            if (elements[i].IsToken)
            {
                return elements[i].Start;
            }
        }

        return _text.Length;
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowOverlappingToken(SyntaxKind kind, int start, int previousEnd)
        => throw new InvalidOperationException($"The token {kind} at {start} starts before the end of the previous token, at {previousEnd}.");

    private GreenNode BuildToken(BuildElement element, int tokenIndex)
    {
        if (element.Start < _previousEnd)
        {
            ThrowOverlappingToken(element.Kind, element.Start, _previousEnd);
        }

        var leading = _previousSplit < element.Start ? CreateTrivia(_previousSplit, element.Start) : null;
        _hasPrevious = true;
        _previousStart = element.Start;
        _previousEnd = element.End;
        var nextStart = GetNextTokenStart(tokenIndex);
        var trailingEnd = element.End < nextStart ? GetTriviaSplit(nextStart) : element.End;
        _previousSplit = trailingEnd;
        var trailing = element.End < trailingEnd ? CreateTrivia(element.End, trailingEnd) : null;

        // The tokens without trivia, such as line endings, brackets and delimiters, are shared: green nodes do not know their
        // position
        var length = element.End - element.Start;
        if (leading is null && trailing is null && element.Value == 0 && length == 1 && _text[element.Start] is var c && char.IsAscii(c))
        {
            var tokens = Volatile.Read(ref AsciiTokens[(int)element.Kind]);
            if (tokens is null)
            {
                tokens = new Green.SyntaxToken?[128];
                tokens = Interlocked.CompareExchange(ref AsciiTokens[(int)element.Kind], tokens, comparand: null) ?? tokens;
            }

            if (Volatile.Read(ref tokens[c]) is not { } token)
            {
                token = new Green.SyntaxToken((int)element.Kind, AsciiStrings[c], leadingTrivia: null, trailingTrivia: null, isMissing: false);
                token = Interlocked.CompareExchange(ref tokens[c], token, comparand: null) ?? token;
            }

            return token;
        }

        string text;
        if (length is >= 1 and <= MaximumCachedTokenLength && (element.Kind != SyntaxKind.TextToken || length <= 16))
        {
            var span = _text.AsSpan(element.Start, length);
            var leadingWidth = leading?.FullWidth ?? 0;
            var trailingWidth = trailing?.FullWidth ?? 0;
            ref var entry = ref GetCachedToken(element.Kind, span, leadingWidth, trailingWidth);
            if (entry.Text is { } cachedText && span.SequenceEqual(cachedText))
            {
                if (element.Value == 0 && entry.Token is { } cachedToken && cachedToken.RawKind == (int)element.Kind && ReferenceEquals(cachedToken.LeadingTrivia, leading) && ReferenceEquals(cachedToken.TrailingTrivia, trailing))
                {
                    return cachedToken;
                }

                text = cachedText;
            }
            else
            {
                text = length == 1 && span[0] < AsciiStrings.Length ? AsciiStrings[span[0]] : span.ToString();
                entry.Text = text;
                entry.Token = null;
            }

            if (element.Value == 0)
            {
                var token = new Green.SyntaxToken((int)element.Kind, text, leading, trailing, isMissing: false);
                if (leadingWidth <= MaximumCachedTriviaWidth && trailingWidth <= MaximumCachedTriviaWidth)
                {
                    entry.Token = token;
                }

                return token;
            }
        }
        else
        {
            text = GetString(element.Start, element.End);
        }

        // The first token of the construct of a syntax extension has the name of the extension, whose index the value is
        if (element.Value != 0 && element.Kind is SyntaxKind.ExtensionMarkerToken or SyntaxKind.ExtensionTextToken or SyntaxKind.ExtensionFenceToken)
        {
            return new Green.SyntaxTokenWithValue<string>((int)element.Kind, text, _syntaxExtensions![element.Value - 1].Name, text, leading, trailing, isMissing: false);
        }

        if (element.Value != 0)
        {
            return new Green.SyntaxTokenWithValue<int>((int)element.Kind, text, element.Value, text, leading, trailing, isMissing: false);
        }

        return new Green.SyntaxToken((int)element.Kind, text, leading, trailing, isMissing: false);
    }

    private MarkdownNode BuildNode(BuildElement element, ref int index)
    {
        var end = index + 1 + element.Value;
        var first = _children.Count;
        index++;
        var rareKinds = BuildChildren(ref index, end);
        var node = new MarkdownNode(element.Kind, _children.From(first), rareKinds);
        _children.Truncate(first);
        return node;
    }

    // Builds the elements up to end, which are pushed to the children. Returns the rare kinds of the nodes among them and below
    // them: the elements tell which children are nodes, so that the children are not read again to find them.
    private MarkdownRareKinds BuildChildren(ref int index, int end)
    {
        var rareKinds = MarkdownRareKinds.None;
        var elements = _elements;
        while (index < end)
        {
            var element = elements[index];
            if (element.IsToken)
            {
                var token = BuildToken(element, index);
                index++;
                _children.Push(token);
            }
            else
            {
                var child = BuildNode(element, ref index);
                rareKinds |= MarkdownNode.GetRareKindsOfNode(child);
                _children.Push(child);
            }
        }

        return rareKinds;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly ref CachedToken GetCachedToken(SyntaxKind kind, ReadOnlySpan<char> text, int leadingWidth, int trailingWidth)
    {
        // The hash reads a few characters, not the whole text: a collision only costs a miss, as the text is compared
        var hash = (uint)kind;
        hash = (hash * 31) + (uint)text.Length;
        hash = (hash * 31) + (uint)((leadingWidth << 5) ^ trailingWidth);
        hash = (hash * 31) + text[0];
        if (text.Length > 1)
        {
            hash = (hash * 31) + text[1];
            hash = (hash * 31) + text[text.Length >> 2];
            hash = (hash * 31) + text[text.Length >> 1];
            hash = (hash * 31) + text[(text.Length * 3) >> 2];
            hash = (hash * 31) + text[^1];
            hash = (hash * 31) + text[^2];
        }

        hash ^= hash >> 15;
        hash *= 0x2C1B3C6D;
        hash ^= hash >> 12;
        return ref _tokenCache[hash & (TokenCacheSize - 1)];
    }

    private readonly string GetString(int start, int end)
    {
        if (end - start == 1 && _text[start] < AsciiStrings.Length)
        {
            return AsciiStrings[_text[start]];
        }

        return _text[start..end];
    }

    private GreenNode? CreateTrivia(int start, int end)
    {
        if (start >= end)
        {
            return null;
        }

        var text = _text;
        var triviaSpans = _triviaSpans;
        while (_triviaSpanIndex < triviaSpans.Length && triviaSpans[_triviaSpanIndex].End <= start)
        {
            _triviaSpanIndex++;
        }

        var nextSpanStart = _triviaSpanIndex < triviaSpans.Length ? triviaSpans[_triviaSpanIndex].Start : int.MaxValue;
        var len = end - start;
        if (nextSpanStart >= end)
        {
            if (len == 1)
            {
                var ch = text[start];
                if (ch == '\n')
                {
                    return LineFeed;
                }

                if (ch == ' ')
                {
                    return Spaces[0];
                }

                if (ch == '\r')
                {
                    return CarriageReturn;
                }

                if (ch == '\t')
                {
                    return Tab;
                }
            }
            else if (len == 2)
            {
                var c0 = text[start];
                var c1 = text[start + 1];
                if (c0 == '\n')
                {
                    if (c1 == '\n')
                    {
                        return DoubleLineFeed;
                    }

                    if (c1 == ' ')
                    {
                        return LineFeedAndSpace;
                    }
                }
                else if (c0 == ' ')
                {
                    if (c1 == ' ')
                    {
                        return Spaces[1];
                    }

                    if (c1 == '\n')
                    {
                        return SpaceAndLineFeed;
                    }
                }
                else if (c0 == '\r' && c1 == '\n')
                {
                    return CarriageReturnLineFeed;
                }
            }
            else if (len <= Spaces.Length && text[start] == ' ' && IsAllSpaces(text, start + 1, end))
            {
                return Spaces[len - 1];
            }
        }
        else if (nextSpanStart <= start)
        {
            var span = triviaSpans[_triviaSpanIndex];
            if (span.End >= end)
            {
                if (span.Kind == SyntaxKind.BlockQuoteMarkerTrivia && len == 1 && text[start] == '>')
                {
                    return BlockQuoteMarker;
                }

                if (span.Kind == SyntaxKind.ListItemIndentTrivia && len <= ListItemIndents.Length && IsAllSpaces(text, start, end))
                {
                    return ListItemIndents[len - 1];
                }

                return new Green.SyntaxTrivia((int)span.Kind, GetString(start, end));
            }

            if (len == 2 && span.Kind == SyntaxKind.BlockQuoteMarkerTrivia && span.End == start + 1 && text[start] == '>' && text[start + 1] == ' ' && (_triviaSpanIndex + 1 >= triviaSpans.Length || triviaSpans[_triviaSpanIndex + 1].Start >= end))
            {
                return BlockQuoteMarkerAndSpace;
            }
        }

        _trivia.Truncate(0);
        var position = start;
        while (position < end)
        {
            // The trivia spans of the block parser are in the order of the text, as are the ranges asked for
            while (_triviaSpanIndex < triviaSpans.Length && triviaSpans[_triviaSpanIndex].End <= position)
            {
                _triviaSpanIndex++;
            }

            if (_triviaSpanIndex < triviaSpans.Length && triviaSpans[_triviaSpanIndex] is var span && span.Start <= position)
            {
                var spanEnd = Math.Min(span.End, end);
                var spanLen = spanEnd - position;
                if (span.Kind == SyntaxKind.BlockQuoteMarkerTrivia && spanLen == 1 && text[position] == '>')
                {
                    _trivia.Push(BlockQuoteMarker);
                }
                else if (span.Kind == SyntaxKind.ListItemIndentTrivia && spanLen <= ListItemIndents.Length && IsAllSpaces(text, position, spanEnd))
                {
                    _trivia.Push(ListItemIndents[spanLen - 1]);
                }
                else
                {
                    _trivia.Push(new Green.SyntaxTrivia((int)span.Kind, GetString(position, spanEnd)));
                }

                position = spanEnd;
                continue;
            }

            var spanStart = _triviaSpanIndex < triviaSpans.Length ? Math.Min(triviaSpans[_triviaSpanIndex].Start, end) : end;
            var c = text[position];
            var runEnd = position + 1;
            if (c is '\r' or '\n')
            {
                if (c == '\r' && runEnd < end && text[runEnd] == '\n')
                {
                    runEnd++;
                    _trivia.Push(CarriageReturnLineFeed);
                }
                else
                {
                    _trivia.Push(c == '\n' ? LineFeed : CarriageReturn);
                }
            }
            else if (c is ' ' or '\t' or '\v' or '\f')
            {
                // A vertical tab or a form feed is whitespace around the cells of a table
                var onlySpaces = c == ' ';
                while (runEnd < spanStart && text[runEnd] is ' ' or '\t' or '\v' or '\f')
                {
                    onlySpaces &= text[runEnd] == ' ';
                    runEnd++;
                }

                _trivia.Push(onlySpaces && runEnd - position <= Spaces.Length ? Spaces[runEnd - position - 1] : runEnd - position == 1 && c == '\t' ? Tab : new Green.SyntaxTrivia((int)SyntaxKind.WhitespaceTrivia, GetString(position, runEnd)));
            }
            else
            {
                // Text that no construct reads, which the parser should not leave: kept so that the tree has every character
                while (runEnd < spanStart && text[runEnd] is not (' ' or '\t' or '\v' or '\f' or '\r' or '\n'))
                {
                    runEnd++;
                }

                _trivia.Push(new Green.SyntaxTrivia((int)SyntaxKind.SkippedTextTrivia, GetString(position, runEnd)));
            }

            position = runEnd;
        }

        return Green.SyntaxList.ListNonNull(_trivia.From(0));
    }

    private static bool IsAllSpaces(string text, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (text[i] != ' ')
            {
                return false;
            }
        }

        return true;
    }

    private static string[] CreateAsciiStrings()
    {
        var strings = new string[128];
        for (var i = 0; i < strings.Length; i++)
        {
            strings[i] = ((char)i).ToString();
        }

        return strings;
    }

    private struct CachedToken
    {
        public string? Text;
        public Green.SyntaxToken? Token;
    }
}
