using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>A text directive (https://wicg.github.io/scroll-to-text-fragment/#text-directive): <c>text=[prefix-,]start[,end][,-suffix]</c>.</summary>
internal sealed record TextDirective(string? Prefix, string Start, string? End, string? Suffix);

/// <summary>
/// URL Fragment Text Directives (https://wicg.github.io/scroll-to-text-fragment/): the fragment directive of a URL (the part
/// of its fragment after <c>:~:</c>) is removed from the URL of the document when it is navigated, and its text directives
/// are searched in the text of the document. The ranges found are the target text of the document, which the
/// <c>::target-text</c> pseudo-element styles (https://drafts.csswg.org/css-pseudo-4/#selectordef-target-text); the first one
/// is the indicated part of the document.
/// </summary>
/// <remarks>
/// The search is a simplification of "find a range from a text directive": the text nodes that are rendered (not in a
/// search-invisible subtree such as <c>display: none</c>, a form control or an embedded content element, visible, in a
/// <c>content-visibility: hidden</c> subtree only when it is <c>hidden=until-found</c>) are collected in the
/// shadow-including tree order, with their white space collapsed. A text is searched case-insensitively (the invariant
/// culture, not the collation of the locale of the document) in the text of a block: the text between two block
/// boundaries, which are the start and the end of every element that is not an inline box, whether it has visible text or
/// not. The word boundaries are the ones of UAX #29 (see <see cref="Unicode.WordBoundaries"/>: there is no dictionary, so
/// each ideograph is a word). The prefix, the end and the suffix are searched in the text that follows, also in the next
/// blocks.
/// </remarks>
internal static class TextDirectives
{
    /// <summary>https://wicg.github.io/scroll-to-text-fragment/#fragment-directive-delimiter</summary>
    private const string Delimiter = ":~:";

    /// <summary>
    /// https://wicg.github.io/scroll-to-text-fragment/#remove-the-fragment-directive: removes the fragment directive from the
    /// fragment of a URL and returns it, or returns null when the fragment has none.
    /// </summary>
    public static string? RemoveFragmentDirective(UrlRecord url)
    {
        if (url.Fragment is not { } fragment)
            return null;

        var position = fragment.IndexOf(Delimiter, StringComparison.Ordinal);
        if (position < 0)
            return null;

        // An empty fragment directive is null (the fragment still ends at the delimiter)
        url.Fragment = fragment[..position];
        return position + Delimiter.Length < fragment.Length ? fragment[(position + Delimiter.Length)..] : null;
    }

    /// <summary>Whether the fragment of a URL has a fragment directive delimiter.</summary>
    public static bool HasFragmentDirective(UrlRecord url) => url.Fragment is { } fragment && fragment.Contains(Delimiter, StringComparison.Ordinal);

    /// <summary>https://wicg.github.io/scroll-to-text-fragment/#parse-the-fragment-directive: the valid text directives of a fragment directive (none for null).</summary>
    public static List<TextDirective> Parse(string? fragmentDirective)
    {
        var result = new List<TextDirective>();
        if (fragmentDirective is null)
            return result;

        foreach (var directive in fragmentDirective.Split('&'))
        {
            if (directive.StartsWith("text=", StringComparison.Ordinal) && ParseTextDirective(directive["text=".Length..]) is { } textDirective)
            {
                result.Add(textDirective);
            }
        }

        return result;
    }

    /// <summary>https://wicg.github.io/scroll-to-text-fragment/#parse-a-text-directive</summary>
    private static TextDirective? ParseTextDirective(string value)
    {
        var tokens = new List<string>(value.Split(','));
        if (tokens.Count > 4)
            return null;

        string? prefix = null;
        string? suffix = null;
        if (tokens[0].EndsWith('-', StringComparison.Ordinal))
        {
            prefix = tokens[0][..^1];
            tokens.RemoveAt(0);
            if (!IsValidTerm(prefix) || tokens.Count == 0)
                return null;
        }

        if (tokens[^1].StartsWith('-', StringComparison.Ordinal))
        {
            suffix = tokens[^1][1..];
            tokens.RemoveAt(tokens.Count - 1);
            if (!IsValidTerm(suffix) || tokens.Count == 0)
                return null;
        }

        if (tokens.Count > 2 || !IsValidTerm(tokens[0]) || (tokens.Count == 2 && !IsValidTerm(tokens[1])))
            return null;

        return new TextDirective(Decode(prefix), Decode(tokens[0])!, tokens.Count == 2 ? Decode(tokens[1]) : null, Decode(suffix));

        // "If start is the empty string or contains any instances of U+002D (-), return null": as in the browsers, a term can
        // contain a "-" that is not percent-encoded (e.g. text=well-known)
        static bool IsValidTerm(string term) => term.Length > 0;

        // https://wicg.github.io/scroll-to-text-fragment/#percent-decode-a-text-directive-term: UTF-8 decode without BOM
        static string? Decode(string? term) => term is null ? null : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(PercentEncoding.PercentDecode(term));
    }

    /// <summary>Returns the ranges of the text directives that are found in the document, in the order of the directives.</summary>
    public static List<Range> FindRanges(Document document, List<TextDirective> directives)
    {
        var result = new List<Range>();
        if (directives.Count == 0 || document.DocumentElement is null)
            return result;

        var text = SearchableText.Create(document);

        // A directive that is repeated is searched once
        var matches = new Dictionary<TextDirective, (int Start, int End)?>();
        foreach (var directive in directives)
        {
            if (!matches.TryGetValue(directive, out var match))
            {
                match = FindRange(text, directive);
                matches.Add(directive, match);
            }

            if (match is var (start, end))
            {
                var (startNode, startOffset) = text.GetPosition(start, isEnd: false);
                var (endNode, endOffset) = text.GetPosition(end, isEnd: true);

                // A live range cannot start in a tree and end in another one (e.g. a match that ends in a shadow tree)
                if (!ReferenceEquals(startNode.GetRoot(), endNode.GetRoot()))
                    continue;

                var range = document.CreateRange();
                range.SetStart(startNode, (uint)startOffset);
                range.SetEnd(endNode, (uint)endOffset);
                result.Add(range);
            }
        }

        return result;
    }

    /// <summary>https://wicg.github.io/scroll-to-text-fragment/#find-a-range-from-a-text-directive: the positions of the match in the searchable text, or null.</summary>
    private static (int Start, int End)? FindRange(SearchableText text, TextDirective directive)
    {
        var searchStart = 0;
        var prefixTerm = SearchTerm.Create(directive.Prefix);
        var startTerm = new SearchTerm(directive.Start);
        var endTerm = SearchTerm.Create(directive.End);
        var suffixTerm = SearchTerm.Create(directive.Suffix);
        while (searchStart < text.Length)
        {
            int matchStart;
            int matchEnd;

            // "mustEndAtWordBoundary: true if parsedValues's end is non-null or parsedValues's suffix is null"
            var startEndsAtWordBoundary = endTerm is not null || suffixTerm is null;
            if (prefixTerm is { } prefix)
            {
                if (text.Find(prefix, searchStart, wordStartBounded: true, wordEndBounded: false) is not var (prefixStart, prefixEnd))
                    return null;

                // The next candidate is searched after the start of this prefix
                searchStart = prefixStart + 1;
                var position = text.SkipWhiteSpace(prefixEnd);
                if (text.MatchAt(startTerm, position, wordEndBounded: startEndsAtWordBoundary) is not { } end)
                    continue;

                (matchStart, matchEnd) = (position, end);
            }
            else
            {
                if (text.Find(startTerm, searchStart, wordStartBounded: true, wordEndBounded: startEndsAtWordBoundary) is not var (start, end))
                    return null;

                (matchStart, matchEnd) = (start, end);
                searchStart = start + 1;
            }

            if (endTerm is { } endText)
            {
                // "mustEndAtWordBoundary: true if parsedValues's suffix is null"
                var rangeSearchStart = matchEnd;
                var found = false;
                while (text.Find(endText, rangeSearchStart, wordStartBounded: true, wordEndBounded: suffixTerm is null) is var (endStart, endEnd))
                {
                    if (suffixTerm is null || text.MatchAt(suffixTerm, text.SkipWhiteSpace(endEnd), wordEndBounded: true) is not null)
                    {
                        matchEnd = endEnd;
                        found = true;
                        break;
                    }

                    rangeSearchStart = endStart + 1;
                }

                // No end text (followed by the suffix) after this start: the following starts end after this one, so the end
                // texts after them are among the ones already tried, and they have none either. Trying them would take a
                // quadratic time in the number of matches.
                if (!found)
                    return null;
            }
            else if (suffixTerm is { } suffix && text.MatchAt(suffix, text.SkipWhiteSpace(matchEnd), wordEndBounded: true) is null)
            {
                continue;
            }

            return (matchStart, matchEnd);
        }

        return null;
    }

    /// <summary>
    /// A text that is searched in a <see cref="SearchableText"/>, with its white space collapsed. An instance is used with a
    /// single searchable text.
    /// </summary>
    internal sealed class SearchTerm
    {
        /// <summary>The length above which the occurrences of the term are found once, by an algorithm that does not compare the whole term at each position.</summary>
        private const int MaxComparedLength = 64;

        public SearchTerm(string text, bool caseSensitive = false)
        {
            Text = CollapseWhiteSpace(text);
            Comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        }

        public string Text { get; }

        public int Length => Text.Length;

        public StringComparison Comparison { get; }

        public bool IsLong => Text.Length > MaxComparedLength;

        /// <summary>The positions of the occurrences of a long term, once they are searched.</summary>
        public List<int>? Occurrences { get; set; }

        [return: NotNullIfNotNull(nameof(text))]
        public static SearchTerm? Create(string? text) => text is null ? null : new SearchTerm(text);

        private static string CollapseWhiteSpace(string text)
        {
            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (!char.IsWhiteSpace(c))
                {
                    builder.Append(c);
                }
                else if (builder.Length == 0 || builder[^1] != ' ')
                {
                    builder.Append(' ');
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// The text of the document that the text directives are searched in: the data of the searchable text nodes, with the
    /// white space collapsed to a single space, and the block of each character (a match of a text does not span blocks).
    /// </summary>
    internal sealed class SearchableText
    {
        private readonly bool _skipInert;
        private readonly StringBuilder _text = new();
        private readonly List<(Text Node, int Offset)> _positions = [];
        private readonly List<int> _blocks = [];
        private string? _string;

        public int Length => _text.Length;

        private string Value => _string ??= _text.ToString();

        // The block of the next character (incremented at each block boundary), and whether a boundary was crossed since
        // the last character
        private int _block;
        private bool _blockBoundary;
        private bool[]? _wordBoundaries;

        // What the search of the long terms uses (see GetOccurrences)
        private Dictionary<string, int>? _characterIds;
        private int[]? _caseInsensitiveValue;

        private SearchableText(bool skipInert) => _skipInert = skipInert;

        /// <summary>Collects the searchable text of a document; <paramref name="skipInert"/> excludes the text of the inert nodes (find-in-page).</summary>
        public static SearchableText Create(Document document, bool skipInert = false)
        {
            var result = new SearchableText(skipInert);
            var engine = document.GetStyleEngine();

            // The open elements are kept in a list, as the nesting of the elements is not limited
            var openElements = new List<OpenElement>();
            if (document.DocumentElement is { } root)
            {
                Enter(root);
            }

            // https://wicg.github.io/scroll-to-text-fragment/#find-a-string-in-range: the nodes in shadow-including tree order
            while (openElements.Count > 0)
            {
                ref var current = ref CollectionsMarshal.AsSpan(openElements)[^1];
                if (current.NextChild is not { } child)
                {
                    if (current.LightTreeParent is { } parent)
                    {
                        current.LightTreeParent = null;
                        current.NextChild = parent.FirstChild;
                    }
                    else
                    {
                        result._blockBoundary |= current.IsBlock;
                        openElements.RemoveAt(openElements.Count - 1);
                    }

                    continue;
                }

                current.NextChild = child.NextSibling;

                // The children of a shadow host are rendered when they are assigned to a slot
                if (current.IsShadowHost && current.LightTreeParent is null && child.Slottable?.AssignedSlot is null)
                    continue;

                if (child is Element childElement)
                {
                    Enter(childElement);
                }
                else if (child is Text text && current.IsVisible)
                {
                    // https://wicg.github.io/scroll-to-text-fragment/#visible-text-node
                    result.AppendText(text);
                }
            }

            return result;

            void Enter(Element element)
            {
                // https://wicg.github.io/scroll-to-text-fragment/#search-invisible, #non-searchable-subtree. The contents of a select
                // element without multiple attribute are in its picker; an open select popover renders them, as a list box
                // does: they are searched (https://html.spec.whatwg.org/multipage/rendering.html#the-select-element-2)
                if (element.IsHtmlNamespace && (element.LocalName is "iframe" or "img" or "video" or "audio" or "canvas" or "object" or "embed" or "textarea" or "input" or "script" or "style" or "noscript" or "head" or "title" or "meter" or "progress"
                    || (element.LocalName == "select" && !element.HasAttributeWithLocalName("multiple") && !IsSelectPopoverShowing(element))))
                    return;

                var style = engine.GetStyle(element);
                var display = style.GetComputedValue("display");
                if (display == "none")
                    return;

                // The skipped contents are not rendered; the ones of a hidden=until-found element are revealed when they match
                if (style.GetComputedValue("content-visibility") == "hidden" && !InfraAscii.EqualsIgnoreAsciiCase(element.GetAttributeValue("hidden") ?? "", "until-found"))
                    return;

                // https://wicg.github.io/scroll-to-text-fragment/#has-block-level-display: an element that is not an inline box
                // ends the text of the block before it, and the text after it is another block
                var isBlock = display is not ("inline" or "contents");
                result._blockBoundary |= isBlock;

                // The shadow tree of a shadow host, then its children. The children of a slot (its fallback content) are
                // rendered when no node is assigned to it.
                var shadowRoot = element.AttachedShadowRoot;
                Node? lightTreeParent = element is HtmlSlotElement { AssignedNodesList.Count: > 0 } ? null : element;
                openElements.Add(new OpenElement
                {
                    NextChild = shadowRoot is not null ? shadowRoot.FirstChild : lightTreeParent?.FirstChild,
                    LightTreeParent = shadowRoot is not null ? lightTreeParent : null,
                    IsShadowHost = shadowRoot is not null,
                    IsBlock = isBlock,
                    IsVisible = style.GetComputedValue("visibility") == "visible",
                });
            }

            bool IsSelectPopoverShowing(Element element) => element is HtmlSelectElement { IsPickerOpen: true } select && engine.IsSelectPickerRendered(engine.GetStyle(select));
        }

        /// <summary>An element whose nodes are being collected.</summary>
        [StructLayout(LayoutKind.Auto)]
        private struct OpenElement
        {
            /// <summary>The next node to collect, or null at the end of the shadow tree or of the children.</summary>
            public Node? NextChild { get; set; }

            /// <summary>The shadow host whose children are collected after the nodes of its shadow tree, or null.</summary>
            public Node? LightTreeParent { get; set; }

            public bool IsShadowHost { get; init; }

            public bool IsBlock { get; init; }

            public bool IsVisible { get; init; }
        }

        private void AppendText(Text text)
        {
            // https://html.spec.whatwg.org/multipage/interaction.html#inert-subtrees: the find-in-page feature ignores the inert nodes
            if (_skipInert && FocusModel.IsInert(text))
                return;

            var data = text.Data;
            for (var i = 0; i < data.Length; i++)
            {
                // The white space (also the no-break spaces) is a single space, also across the nodes and the blocks
                if (char.IsWhiteSpace(data[i]))
                {
                    if (_text.Length > 0 && _text[^1] != ' ')
                    {
                        Append(' ', text, i, _blockBoundary ? -1 : _block);
                    }

                    continue;
                }

                if (_blockBoundary)
                {
                    // The text of another block does not continue the last word of this one
                    if (_text.Length > 0 && _text[^1] != ' ')
                    {
                        Append(' ', text, i, -1);
                    }

                    _block++;
                    _blockBoundary = false;
                }

                Append(data[i], text, i, _block);
            }
        }

        private void Append(char c, Text node, int offset, int block)
        {
            _text.Append(c);
            _positions.Add((node, offset));
            _blocks.Add(block);
            _string = null;
        }

        /// <summary>Returns the boundary point of a position of the text: before its character, or after the previous character for the end of a match.</summary>
        public (Text Node, int Offset) GetPosition(int position, bool isEnd)
        {
            if (isEnd)
            {
                var (node, offset) = _positions[position - 1];
                return (node, offset + 1);
            }

            return _positions[position];
        }

        public int SkipWhiteSpace(int position)
        {
            var value = Value;
            while (position < value.Length && value[position] == ' ')
            {
                position++;
            }

            return position;
        }

        /// <summary>
        /// https://wicg.github.io/scroll-to-text-fragment/#find-a-string-in-range: the first match of a text at or after a
        /// position, case-insensitively, that starts and ends at a word boundary when required.
        /// </summary>
        public (int Start, int End)? Find(SearchTerm term, int start, bool wordStartBounded, bool wordEndBounded)
        {
            for (var index = start; index < Length; index++)
            {
                index = IndexOf(term, index, Length);
                if (index < 0)
                    return null;

                var end = index + term.Length;
                if ((!wordStartBounded || IsWordBoundary(index)) && (!wordEndBounded || IsWordBoundary(end)) && IsInOneBlock(index, end))
                    return (index, end);
            }

            return null;
        }

        /// <summary>Returns the end of the match of a text at a position, or null.</summary>
        public int? MatchAt(SearchTerm term, int position, bool wordEndBounded)
        {
            var end = position + term.Length;
            if (term.Length == 0 || end > Length || !IsMatchAt(term, position))
                return null;

            return (!wordEndBounded || IsWordBoundary(end)) && IsInOneBlock(position, end) ? end : null;
        }

        /// <summary>
        /// The first match (or the last one, <paramref name="backwards"/>) of a text in the range [<paramref name="start"/>,
        /// <paramref name="end"/>) of the text, as the find-in-page feature searches it: at word boundaries when
        /// <paramref name="wholeWord"/>, in one block.
        /// </summary>
        public (int Start, int End)? FindInRange(SearchTerm term, int start, int end, bool wholeWord, bool backwards)
        {
            if (term.Length == 0 || start < 0 || end > Length || end - start < term.Length)
                return null;

            if (backwards)
            {
                for (var index = end - term.Length; index >= start; index--)
                {
                    index = LastIndexOf(term, start, index + term.Length);
                    if (index < 0)
                        return null;

                    if (IsFindMatch(index, index + term.Length, wholeWord))
                        return (index, index + term.Length);
                }

                return null;
            }

            for (var index = start; index <= end - term.Length; index++)
            {
                index = IndexOf(term, index, end);
                if (index < 0)
                    return null;

                if (IsFindMatch(index, index + term.Length, wholeWord))
                    return (index, index + term.Length);
            }

            return null;
        }

        /// <summary>The position of the first occurrence of a term in the range [<paramref name="start"/>, <paramref name="end"/>) of the text, or -1.</summary>
        private int IndexOf(SearchTerm term, int start, int end)
        {
            if (term.Length == 0)
                return -1;

            if (!term.IsLong)
                return Value.IndexOf(term.Text, start, end - start, term.Comparison);

            var occurrences = GetOccurrences(term);
            var index = occurrences.BinarySearch(start);
            index = index < 0 ? ~index : index;
            return index < occurrences.Count && occurrences[index] <= end - term.Length ? occurrences[index] : -1;
        }

        /// <summary>The position of the last occurrence of a term in the range [<paramref name="start"/>, <paramref name="end"/>) of the text, or -1.</summary>
        private int LastIndexOf(SearchTerm term, int start, int end)
        {
            if (!term.IsLong)
                return Value.LastIndexOf(term.Text, end - 1, end - start, term.Comparison);

            var occurrences = GetOccurrences(term);
            var index = occurrences.BinarySearch(end - term.Length);
            index = index < 0 ? ~index - 1 : index;
            return index >= 0 && occurrences[index] >= start ? occurrences[index] : -1;
        }

        private bool IsMatchAt(SearchTerm term, int position)
            => term.IsLong ? GetOccurrences(term).BinarySearch(position) >= 0 : string.Compare(Value, position, term.Text, 0, term.Length, term.Comparison) == 0;

        /// <summary>
        /// The positions of all the occurrences of a long term in the text, in order. They are found by the Knuth-Morris-Pratt
        /// algorithm, in a time that is linear in the length of the text: comparing a long term at each position of a
        /// repetitive text takes a time proportional to the product of the two lengths.
        /// </summary>
        private List<int> GetOccurrences(SearchTerm term)
        {
            if (term.Occurrences is { } known)
                return known;

            var occurrences = new List<int>();
            term.Occurrences = occurrences;
            if (term.Length > Length)
                return occurrences;

            var ids = term.Comparison == StringComparison.Ordinal ? null : _characterIds ??= new(StringComparer.OrdinalIgnoreCase);
            var pattern = GetCharacterIds(term.Text, ids);
            var text = ids is null ? GetCharacterIds(Value, ids: null) : _caseInsensitiveValue ??= GetCharacterIds(Value, ids);

            // The length of the longest proper prefix of the term that is also a suffix of its first characters
            var prefixLengths = new int[pattern.Length];
            for (int i = 1, length = 0; i < pattern.Length; i++)
            {
                while (length > 0 && pattern[i] != pattern[length])
                {
                    length = prefixLengths[length - 1];
                }

                if (pattern[i] == pattern[length])
                {
                    length++;
                }

                prefixLengths[i] = length;
            }

            for (int i = 0, length = 0; i < text.Length; i++)
            {
                while (length > 0 && text[i] != pattern[length])
                {
                    length = prefixLengths[length - 1];
                }

                if (text[i] == pattern[length])
                {
                    length++;
                }

                if (length == pattern.Length)
                {
                    occurrences.Add(i - length + 1);
                    length = prefixLengths[length - 1];
                }
            }

            return occurrences;
        }

        /// <summary>
        /// A number for each UTF-16 code unit of a text, the same for the characters that differ only by their case (as
        /// <see cref="StringComparison.OrdinalIgnoreCase"/> compares them) when <paramref name="ids"/> is not null.
        /// </summary>
        private static int[] GetCharacterIds(string value, Dictionary<string, int>? ids)
        {
            var result = new int[value.Length];
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (ids is null || char.IsAscii(c))
                {
                    result[i] = ids is null || !char.IsAsciiLetterLower(c) ? c : c - 'a' + 'A';
                    continue;
                }

                // The number of a character follows the ones of the ASCII characters. The one of a surrogate pair is the one of
                // both of its code units (the second one is negated).
                var length = char.IsSurrogatePair(value, i) ? 2 : 1;
                var lookup = ids.GetAlternateLookup<ReadOnlySpan<char>>();
                var character = value.AsSpan(i, length);
                if (!lookup.TryGetValue(character, out var id))
                {
                    id = 128 + ids.Count;
                    lookup[character] = id;
                }

                result[i] = id;
                if (length == 2)
                {
                    i++;
                    result[i] = -id;
                }
            }

            return result;
        }

        private bool IsFindMatch(int start, int end, bool wholeWord) => IsInOneBlock(start, end) && (!wholeWord || (IsWordBoundary(start) && IsWordBoundary(end)));

        /// <summary>The index of the first character of the text that is at or after a boundary point (<see cref="Length"/> when there is none).</summary>
        public int GetIndexAfter(Node node, uint offset)
        {
            for (var i = 0; i < _positions.Count; i++)
            {
                var (text, textOffset) = _positions[i];
                if (AbstractRange.CompareComposedPoints(text, (uint)textOffset, node, offset) != AbstractRange.BoundaryPointPosition.Before)
                    return i;
            }

            return _positions.Count;
        }

        /// <summary>The index after the last character of the text that ends at or before a boundary point (0 when there is none).</summary>
        public int GetIndexBefore(Node node, uint offset)
        {
            for (var i = _positions.Count - 1; i >= 0; i--)
            {
                var (text, textOffset) = _positions[i];
                if (AbstractRange.CompareComposedPoints(text, (uint)textOffset + 1, node, offset) != AbstractRange.BoundaryPointPosition.After)
                    return i + 1;
            }

            return 0;
        }

        // The blocks are numbered in the order of the text, and the space added between two blocks belongs to no block
        private bool IsInOneBlock(int start, int end) => _blocks[start] >= 0 && _blocks[start] == _blocks[end - 1];

        /// <summary>
        /// https://wicg.github.io/scroll-to-text-fragment/#word-bounded: a word boundary of UAX #29 in the text of the block, or
        /// an edge of a block.
        /// </summary>
        private bool IsWordBoundary(int position)
        {
            if (position <= 0 || position >= Length || _blocks[position - 1] != _blocks[position] || _blocks[position] < 0)
                return true;

            return (_wordBoundaries ??= ComputeWordBoundaries())[position];
        }

        private bool[] ComputeWordBoundaries()
        {
            // The word boundaries of each block (the text between two block boundaries)
            var value = Value;
            var boundaries = new bool[value.Length];
            for (var start = 0; start < value.Length;)
            {
                var end = start + 1;
                while (end < value.Length && _blocks[end] == _blocks[start])
                {
                    end++;
                }

                Unicode.WordBoundaries.GetBoundaries(value.AsSpan(start, end - start), boundaries.AsSpan(start, end - start));
                start = end;
            }

            return boundaries;
        }
    }
}
