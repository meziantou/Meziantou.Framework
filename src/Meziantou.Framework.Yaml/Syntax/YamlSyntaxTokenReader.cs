using System.Buffers;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Yaml.Syntax;

/// <summary>
/// Reads the significant tokens of <see cref="YamlSyntaxTree"/> with a <see cref="Utf8YamlReader"/>: the nodes, their
/// indicators and properties, and the tokens without text that mark the structure of the block collections.
/// </summary>
/// <remarks>
/// <para>
/// The tokens follow the model of a YAML scanner. A block mapping starts with an empty
/// <see cref="YamlSyntaxKind.BlockMappingStart"/>, each implicit key with an empty <see cref="YamlSyntaxKind.Key"/>, and a
/// block collection ends with an empty <see cref="YamlSyntaxKind.BlockEnd"/> where the next token starts. A block
/// sequence that is the value of a key, at the indentation of the key, has no start and end tokens: its entries are
/// the <see cref="YamlSyntaxKind.BlockEntry"/> tokens. Like a scanner, which only reads a simple key on one line, an
/// implicit key of a flow mapping is a <see cref="YamlSyntaxKind.Key"/> when its ':' is on the line where it starts.
/// </para>
/// <para>
/// The trivia is added in the text between two tokens, while the tokens are read in source order.
/// </para>
/// <para>
/// The positions are computed by a cursor that only moves forward over the text, like the one of the trivia: a
/// <c>\r\n</c> pair is one line break, and a lone <c>\r</c> or <c>\n</c> is one too.
/// </para>
/// </remarks>
internal ref struct YamlSyntaxTokenReader
{
    // The most tokens of the list kept for the next parse of the thread, about 1.3 MB
    private const int MaxCachedTokenCount = 32 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The list the tokens of a small document are read into, before they are copied into a list of their exact count.
    // It is taken while a parse uses it, so a parse that throws does not give it back.
    [ThreadStatic]
    private static List<YamlSyntaxToken>? s_cachedTokens;

    private readonly string _text;
    private readonly ReadOnlySpan<byte> _utf8;
    private readonly List<YamlSyntaxToken> _tokens;

    // The block collections and the flow collections that are open, for the keys and the block ends
    private readonly List<Collection> _collections;

    // The cursor: a byte offset of the UTF-8 text, and its position in the text
    private int _cursorByte;
    private int _cursorChar;
    private int _cursorLine;
    private int _cursorColumn;

    // The block ends whose position is the start of the next token
    private int _pendingBlockEnds;

    // The trivia is added before each token, from the end of the text that the tokens before it cover
    private readonly bool _includeTrivia;
    private int _coveredEndByte;
    private Mark _coveredEnd;

    // A token is before the previous one: the tokens are not in source order
    private bool _isOutOfOrder;
    private int _previousStart;
    private int _previousEnd;

    private YamlSyntaxTokenReader(string text, ReadOnlySpan<byte> utf8, List<YamlSyntaxToken> tokens, bool includeTrivia)
    {
        _text = text;
        _utf8 = utf8;
        _tokens = tokens;
        _collections = [];
        _includeTrivia = includeTrivia;
    }

    /// <summary>Reads the significant tokens of <paramref name="text"/>, in source order.</summary>
    /// <exception cref="YamlException">The text is not valid YAML.</exception>
    public static List<YamlSyntaxToken> Read(string text) => Read(text, includeTrivia: false, out _);

    /// <summary>
    /// Reads the tokens of <paramref name="text"/> in source order, with the trivia between them when
    /// <paramref name="includeTrivia"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="text">The YAML text.</param>
    /// <param name="includeTrivia">Whether the whitespace, the line breaks and the comments are tokens too.</param>
    /// <param name="isInSourceOrder">
    /// <see langword="false"/> when a token starts before the end of the previous one: the tokens are then not sorted,
    /// and the trivia, which is added in the text between them, is missing.
    /// </param>
    /// <exception cref="YamlException">The text is not valid YAML.</exception>
    public static List<YamlSyntaxToken> Read(string text, bool includeTrivia, out bool isInSourceOrder)
    {
        // The tokens hold positions in the text, not in its UTF-8 copy: the copy is a pooled buffer, given back at the end
        int byteCount;
        try
        {
            byteCount = StrictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new SyntaxErrorException(string.Create(CultureInfo.InvariantCulture, $"The input contains an invalid UTF-16 sequence at character index {ex.Index}."), ex);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(byteCount, 1));
        try
        {
            var utf8 = buffer.AsSpan(0, StrictUtf8.GetBytes(text, buffer));
            // The capacity estimated from the length of the text is often twice the number of tokens. The tokens of a
            // small document are read into a list that the next parse of the thread reuses, and copied into a list of
            // their exact count, so the tree does not keep the unused capacity. A large document keeps its list.
            var capacity = Math.Max(16, text.Length / (includeTrivia ? 2 : 4));
            List<YamlSyntaxToken>? tokens = null;
            if (capacity <= MaxCachedTokenCount)
            {
                tokens = s_cachedTokens;
                s_cachedTokens = null;
                tokens?.EnsureCapacity(capacity);
            }

            tokens ??= new List<YamlSyntaxToken>(capacity);
            var reader = new YamlSyntaxTokenReader(text, utf8, tokens, includeTrivia);
            reader.ReadAll();
            isInSourceOrder = !reader._isOutOfOrder;
            if (tokens.Capacity > MaxCachedTokenCount)
                return tokens;

            var result = new List<YamlSyntaxToken>(tokens);
            tokens.Clear();
            s_cachedTokens = tokens;
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void ReadAll()
    {
        Add(YamlSyntaxKind.StreamStart, 0, 0);
        var reader = new Utf8YamlReader(_utf8);
        while (reader.Read())
        {
            ReadToken(ref reader);
        }

        // The block collections that are still open end at the end of the input, like the stream
        AddPendingBlockEnds(_utf8.Length);
        Add(YamlSyntaxKind.StreamEnd, _utf8.Length, 0);
    }

    private void ReadToken(ref Utf8YamlReader reader)
    {
        var start = reader.TokenStart;
        var length = reader.TokenLength;
        switch (reader.TokenKind)
        {
            case Utf8YamlTokenKind.ByteOrderMark:
                return;

            case Utf8YamlTokenKind.Directive:
            {
                var directive = _utf8.Slice(start, length);
                AddAfterPendingBlockEnds(IsDirective(directive, "%YAML"u8) ? YamlSyntaxKind.VersionDirective : IsDirective(directive, "%TAG"u8) ? YamlSyntaxKind.TagDirective : YamlSyntaxKind.ReservedDirective, start, length);
                return;
            }

            case Utf8YamlTokenKind.DocumentStart:
                if (length > 0)
                {
                    AddAfterPendingBlockEnds(YamlSyntaxKind.DocumentStart, start, length);
                }

                return;

            case Utf8YamlTokenKind.DocumentEnd or Utf8YamlTokenKind.DocumentEndMarker:
                if (length > 0)
                {
                    AddAfterPendingBlockEnds(YamlSyntaxKind.DocumentEnd, start, length);
                }

                return;

            case Utf8YamlTokenKind.MappingEnd or Utf8YamlTokenKind.SequenceEnd:
            {
                // A key without a value on its line is not a key for the scanner
                ResolveFlowKey(isValueOnLine: false);
                var collection = _collections[^1];
                _collections.RemoveAt(_collections.Count - 1);
                if (collection.IsFlow)
                {
                    // The ',' of the last entry, before the end of the collection
                    if (reader.IndicatorOffset >= 0)
                    {
                        AddAfterPendingBlockEnds(YamlSyntaxKind.FlowEntry, reader.IndicatorOffset, 1);
                    }

                    if (collection.HasTokens)
                    {
                        AddAfterPendingBlockEnds(collection.IsMapping ? YamlSyntaxKind.FlowMappingEnd : YamlSyntaxKind.FlowSequenceEnd, start, length);
                    }

                    CompleteNode();
                }
                else
                {
                    if (collection.HasTokens)
                    {
                        _pendingBlockEnds++;
                    }

                    CompleteNode();
                }

                return;
            }
        }

        // A node: its indicator, the key that it starts, its properties, then the node
        AddNodePrefix(ref reader);
        switch (reader.TokenKind)
        {
            case Utf8YamlTokenKind.MappingStart:
                if (reader.IsFlow)
                {
                    // A single pair of a flow sequence has no '{' and '}': the mapping has no start and end tokens
                    if (length > 0)
                    {
                        AddAfterPendingBlockEnds(YamlSyntaxKind.FlowMappingStart, start, length);
                    }

                    _collections.Add(new Collection(isMapping: true, isFlow: true, hasTokens: length > 0, column: 0));
                }
                else
                {
                    AddAfterPendingBlockEnds(YamlSyntaxKind.BlockMappingStart, start, 0);
                    _collections.Add(new Collection(isMapping: true, isFlow: false, hasTokens: true, column: _cursorColumn));
                }

                return;

            case Utf8YamlTokenKind.SequenceStart:
                if (reader.IsFlow)
                {
                    AddAfterPendingBlockEnds(YamlSyntaxKind.FlowSequenceStart, start, length);
                    _collections.Add(new Collection(isMapping: false, isFlow: true, hasTokens: true, column: 0));
                }
                else
                {
                    // A sequence that is the value of a key, at the indentation of the key, has no start and end tokens
                    MoveTo(start);
                    var indentless = _collections.Count > 0 && _collections[^1] is { IsMapping: true, IsFlow: false } parent && parent.Column == _cursorColumn;
                    if (!indentless)
                    {
                        AddAfterPendingBlockEnds(YamlSyntaxKind.BlockSequenceStart, start, 0);
                    }

                    _collections.Add(new Collection(isMapping: false, isFlow: false, hasTokens: !indentless, column: _cursorColumn));
                }

                return;

            case Utf8YamlTokenKind.Alias:
                AddAfterPendingBlockEnds(YamlSyntaxKind.AnchorAlias, start, length);
                CompleteNode();
                return;

            default:
                // An empty scalar, such as the missing value of a key, has no token
                if (length > 0)
                {
                    AddAfterPendingBlockEnds(YamlSyntaxKind.Scalar, start, length);
                }

                CompleteNode();
                return;
        }
    }

    // The indicator of the node, the empty Key of an implicit key, and the anchor and the tag, in source order
    private void AddNodePrefix(ref Utf8YamlReader reader)
    {
        var indicator = reader.IndicatorOffset;
        var explicitKey = reader.ExplicitKeyIndicatorOffset;
        var anchor = reader.AnchorStart;
        var tag = reader.TagStart;

        var nodeStart = reader.TokenStart;
        if (anchor >= 0)
        {
            nodeStart = Math.Min(nodeStart, anchor);
        }

        if (tag >= 0)
        {
            nodeStart = Math.Min(nodeStart, tag);
        }

        var hasExplicitKey = explicitKey >= 0;
        if (explicitKey >= 0 && (indicator < 0 || explicitKey < indicator))
        {
            AddAfterPendingBlockEnds(YamlSyntaxKind.Key, explicitKey, 1);
            explicitKey = -1;
        }

        if (indicator >= 0)
        {
            var kind = _utf8[indicator] switch
            {
                (byte)'-' => YamlSyntaxKind.BlockEntry,
                (byte)'?' => YamlSyntaxKind.Key,
                (byte)':' => YamlSyntaxKind.Value,
                _ => YamlSyntaxKind.FlowEntry,
            };
            AddAfterPendingBlockEnds(kind, indicator, 1);
            // The key of a flow mapping is a key for the scanner, a simple key, when its ':' is on the line where it starts
            if (kind is YamlSyntaxKind.Value && _collections.Count > 0 && _collections[^1].PendingKeyToken >= 0)
            {
                ResolveFlowKey(isValueOnLine: _tokens[^1].Span.Start.Line == _tokens[_collections[^1].PendingKeyToken].Span.Start.Line);
            }
        }

        ResolveFlowKey(isValueOnLine: false);

        // An empty key, such as the one of ": value", has no Key token
        var isEmptyNode = reader.TokenKind is Utf8YamlTokenKind.Scalar && reader.TokenLength == 0 && anchor < 0 && tag < 0;
        if (explicitKey >= 0)
        {
            AddAfterPendingBlockEnds(YamlSyntaxKind.Key, explicitKey, 1);
        }
        else if (!hasExplicitKey && !isEmptyNode && IsImplicitKey())
        {
            AddAfterPendingBlockEnds(YamlSyntaxKind.Key, nodeStart, 0);
            if (_collections[^1].IsFlow)
            {
                // The Key of a flow mapping stays when the value follows on the line of the key
                var collection = _collections[^1];
                collection.PendingKeyToken = _tokens.Count - 1;
                _collections[^1] = collection;
            }
        }

        if (anchor >= 0 && (tag < 0 || anchor < tag))
        {
            AddAfterPendingBlockEnds(YamlSyntaxKind.Anchor, anchor, reader.AnchorLength);
            anchor = -1;
        }

        if (tag >= 0)
        {
            AddAfterPendingBlockEnds(YamlSyntaxKind.Tag, tag, reader.TagLength);
        }

        if (anchor >= 0)
        {
            AddAfterPendingBlockEnds(YamlSyntaxKind.Anchor, anchor, reader.AnchorLength);
        }
    }

    // Keeps or removes the Key of the current flow mapping, if it has one that waits for its value
    private void ResolveFlowKey(bool isValueOnLine)
    {
        if (_collections.Count == 0 || _collections[^1].PendingKeyToken < 0)
            return;

        var collection = _collections[^1];
        if (!isValueOnLine)
        {
            _tokens.RemoveAt(collection.PendingKeyToken);
        }

        collection.PendingKeyToken = -1;
        _collections[^1] = collection;
    }

    // The name of a directive ends with a blank or with the directive
    private static bool IsDirective(ReadOnlySpan<byte> directive, ReadOnlySpan<byte> name) => directive.StartsWith(name) && (directive.Length == name.Length || directive[name.Length] is (byte)' ' or (byte)'\t');

    // A node where its mapping expects a key, which has no '?' indicator: an implicit key
    private readonly bool IsImplicitKey() => _collections.Count > 0 && _collections[^1] is { IsMapping: true, ExpectsKey: true };

    // A node of a mapping alternates between a key and a value
    private readonly void CompleteNode()
    {
        if (_collections.Count > 0 && _collections[^1].IsMapping)
        {
            var collection = _collections[^1];
            collection.ExpectsKey = !collection.ExpectsKey;
            _collections[^1] = collection;
        }
    }

    private void AddAfterPendingBlockEnds(YamlSyntaxKind kind, int start, int length)
    {
        AddPendingBlockEnds(start);
        Add(kind, start, length);
    }

    private void AddPendingBlockEnds(int position)
    {
        for (; _pendingBlockEnds > 0; _pendingBlockEnds--)
        {
            Add(YamlSyntaxKind.BlockEnd, position, 0);
        }
    }

    private void Add(YamlSyntaxKind kind, int start, int length)
    {
        // The tokens are sorted by their start, then by their end; a token that overlaps the previous one, which has no
        // text between them, is in source order
        if (start < _previousStart || (start == _previousStart && start + length < _previousEnd))
        {
            _isOutOfOrder = true;
        }

        _previousStart = start;
        _previousEnd = start + length;

        var startMark = MoveTo(start);
        if (_includeTrivia && start > _coveredEndByte)
        {
            YamlSyntaxTree.AddTriviaTokens(_text, _tokens, _coveredEnd.Index, startMark.Index, _coveredEnd);
        }

        var endMark = length == 0 ? startMark : MoveTo(start + length);
        _tokens.Add(new YamlSyntaxToken(kind, new YamlSourceSpan(startMark, endMark), GetText(_text, startMark.Index, endMark.Index - startMark.Index)));
        if (start + length >= _coveredEndByte)
        {
            _coveredEndByte = start + length;
            _coveredEnd = endMark;
        }
    }

    // The single characters, the indicators and the markers of the tokens are the same strings for every token
    private static readonly string[] SingleCharacters = CreateSingleCharacters();

    internal static string GetText(string text, int start, int length)
    {
        switch (length)
        {
            case 0:
                return string.Empty;

            case 1 when text[start] < 0x80:
                return SingleCharacters[text[start]];

            case 3 when string.CompareOrdinal(text, start, "---", 0, 3) == 0:
                return "---";

            case 3 when string.CompareOrdinal(text, start, "...", 0, 3) == 0:
                return "...";

            default:
                return text.Substring(start, length);
        }
    }

    private static string[] CreateSingleCharacters()
    {
        var result = new string[0x80];
        for (var c = 0; c < result.Length; c++)
        {
            result[c] = ((char)c).ToString();
        }

        return result;
    }

    // Moves the cursor to a byte offset, which is usually after the last one
    private Mark MoveTo(int target)
    {
        if (target < _cursorByte)
        {
            _cursorByte = 0;
            _cursorChar = 0;
            _cursorLine = 0;
            _cursorColumn = 0;
        }

        var utf8 = _utf8;
        while (_cursorByte < target)
        {
            var b = utf8[_cursorByte];
            if (b < 0x80)
            {
                if (b == '\r' || (b == '\n' && (_cursorByte == 0 || utf8[_cursorByte - 1] != '\r')))
                {
                    _cursorLine++;
                    _cursorColumn = 0;
                }
                else if (b != '\n')
                {
                    _cursorColumn++;
                }

                _cursorChar++;
                _cursorByte++;
                continue;
            }

            // A character of 4 bytes is a surrogate pair: 2 characters of the text
            var width = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
            var chars = width == 4 ? 2 : 1;
            _cursorChar += chars;
            _cursorColumn += chars;
            _cursorByte += width;
        }

        return new Mark(_cursorChar, _cursorLine, _cursorColumn);
    }

    private struct Collection(bool isMapping, bool isFlow, bool hasTokens, int column)
    {
        public bool IsMapping = isMapping;
        public bool IsFlow = isFlow;

        // An indentless sequence has no start and end tokens
        public bool HasTokens = hasTokens;
        public int Column = column;
        public bool ExpectsKey = true;

        // The index of the Key of a flow mapping that waits for its value
        public int PendingKeyToken = -1;
    }
}
