using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>
/// Reads the emphasis of inline Markdown as CommonMark and the strikethrough of GitHub Flavored Markdown are read, to check
/// that the delimiters of each mark are read as the start and the end of this mark. The text is escaped, so the delimiters
/// are the ones of the marks, and the ones of the Markdown of the other nodes, such as the format of a mention.
/// </summary>
/// <param name="isOneLine">Whether the line endings are replaced with <c>&lt;br&gt;</c> before the Markdown is read.</param>
internal sealed class EmphasisReader(bool isOneLine)
{
    private readonly List<Element> _elements = [];
    private readonly List<DelimiterRun> _runs = [];

    /// <summary>Gets a value indicating whether a mark is written with delimiters.</summary>
    public bool HasDelimiters { get; private set; }

    public void Clear()
    {
        _elements.Clear();
        HasDelimiters = false;
    }

    /// <summary>Adds the delimiter that starts or ends the mark <paramref name="spanIndex"/>.</summary>
    public void AddDelimiter(int start, int length, int spanIndex, bool isOpening)
    {
        _elements.Add(new Element(isOpening ? ElementKind.Opening : ElementKind.Closing, start, start + length, spanIndex));
        HasDelimiters = true;
    }

    /// <summary>Adds Markdown that can hold delimiters and links.</summary>
    public void AddMarkdown(int start, int end) => _elements.Add(new Element(ElementKind.Markdown, start, end, SpanIndex: -1));

    public void AddLinkStart() => _elements.Add(new Element(ElementKind.LinkStart, 0, 0, SpanIndex: -1));

    public void AddLinkEnd() => _elements.Add(new Element(ElementKind.LinkEnd, 0, 0, SpanIndex: -1));

    public void AddParagraphEnd() => _elements.Add(new Element(ElementKind.ParagraphEnd, 0, 0, SpanIndex: -1));

    /// <summary>Returns, for each mark, whether its delimiters are read as its start and its end. A mark without delimiters is not read.</summary>
    public bool[] Read(string markdown, int spanCount)
    {
        var result = Read(markdown, spanCount, symbolsArePunctuation: true, out var hasSymbols);

        // CommonMark reads the Unicode symbols, such as the currencies and the emoji, as punctuation since its version 0.31.
        // The parsers that follow a previous one, such as the one of GitHub, read them as letters.
        if (hasSymbols)
        {
            var otherResult = Read(markdown, spanCount, symbolsArePunctuation: false, out _);
            for (var i = 0; i < result.Length; i++)
            {
                result[i] &= otherResult[i];
            }
        }

        return result;
    }

    private bool[] Read(string markdown, int spanCount, bool symbolsArePunctuation, out bool hasSymbols)
    {
        hasSymbols = false;
        var result = new bool[spanCount];
        _runs.Clear();

        // The delimiters of the text of a link are read before the others. A link that holds another link or a blank line is
        // not read as a link: its delimiters are read with the others.
        var linkStart = -1;
        foreach (var element in _elements)
        {
            switch (element.Kind)
            {
                case ElementKind.Opening or ElementKind.Closing:
                    AddRun(markdown, element.Start, element.End, symbolsArePunctuation, ref hasSymbols);
                    break;

                case ElementKind.Markdown:
                    if (AddRunsOfMarkdown(markdown, element.Start, element.End, symbolsArePunctuation, ref hasSymbols))
                    {
                        linkStart = -1;
                    }

                    break;

                case ElementKind.LinkStart:
                    linkStart = _runs.Count;
                    break;

                case ElementKind.LinkEnd:
                    if (linkStart >= 0)
                    {
                        ReadRuns(linkStart, result);
                        linkStart = -1;
                    }

                    break;

                case ElementKind.ParagraphEnd:
                    ReadRuns(0, result);
                    linkStart = -1;
                    break;
            }
        }

        ReadRuns(0, result);
        return result;
    }

    // The consecutive delimiters are a single run, whatever the mark they are written for
    private void AddRun(string markdown, int start, int end, bool symbolsArePunctuation, ref bool hasSymbols)
    {
        var character = markdown[start];
        if (_runs.Count > 0 && _runs[^1] is var previous && previous.Start + previous.Length == start && previous.Character == character)
        {
            previous.Length += end - start;
            previous.Remaining = previous.Length;
        }
        else
        {
            previous = new DelimiterRun { Character = character, Start = start, Length = end - start, Remaining = end - start };
            _runs.Add(previous);
        }

        var before = GetCharacterClassBefore(markdown, previous.Start);
        var after = GetCharacterClassAfter(markdown, end);
        hasSymbols |= before is CharacterClass.Symbol || after is CharacterClass.Symbol;
        var isPunctuationBefore = before is CharacterClass.Punctuation || (symbolsArePunctuation && before is CharacterClass.Symbol);
        var isPunctuationAfter = after is CharacterClass.Punctuation || (symbolsArePunctuation && after is CharacterClass.Symbol);
        var isLeftFlanking = after is not CharacterClass.Whitespace && (!isPunctuationAfter || before is CharacterClass.Whitespace || isPunctuationBefore);
        var isRightFlanking = before is not CharacterClass.Whitespace && (!isPunctuationBefore || after is CharacterClass.Whitespace || isPunctuationAfter);
        if (character is '_')
        {
            previous.CanOpen = isLeftFlanking && (!isRightFlanking || isPunctuationBefore);
            previous.CanClose = isRightFlanking && (!isLeftFlanking || isPunctuationAfter);
        }
        else
        {
            // A strikethrough is one or two tildes
            var isDelimiter = character is not '~' || previous.Length <= 2;
            previous.CanOpen = isLeftFlanking && isDelimiter;
            previous.CanClose = isRightFlanking && isDelimiter;
        }
    }

    // Adds the delimiters of the Markdown of a node. Returns whether it has a link.
    private bool AddRunsOfMarkdown(string markdown, int start, int end, bool symbolsArePunctuation, ref bool hasSymbols)
    {
        if (!markdown.AsSpan(start, end - start).ContainsAny("*_~["))
            return false;

        var hasLink = false;
        var images = new Stack<bool>();
        var i = start;
        while (i < end)
        {
            switch (markdown[i])
            {
                case '\\':
                    i += 2;
                    break;

                case '`':
                    i = MarkdownHelper.SkipCodeSpan(markdown, i);
                    break;

                case '<':
                    i += Math.Max(1, MarkdownHelper.GetAutolinkOrHtmlTagLength(markdown, i));
                    break;

                case '[':
                    images.Push(i > start && markdown[i - 1] is '!');
                    i++;
                    break;

                case ']':
                    i++;
                    if (images.TryPop(out var isImage) && i < end && markdown[i] is '(' && MarkdownHelper.GetInlineLinkEnd(markdown, i) is >= 0 and var linkEnd)
                    {
                        hasLink |= !isImage;
                        i = linkEnd;
                    }

                    break;

                case '*' or '_' or '~':
                    var runStart = i;
                    while (i < end && markdown[i] == markdown[runStart])
                    {
                        i++;
                    }

                    AddRun(markdown, runStart, i, symbolsArePunctuation, ref hasSymbols);
                    break;

                default:
                    i++;
                    break;
            }
        }

        return hasLink;
    }

    // The algorithm of the specification to read the emphasis: https://spec.commonmark.org/0.31.2/#phase-2-inline-structure
    private void ReadRuns(int start, bool[] result)
    {
        if (_runs.Count - start > 1)
        {
            for (var i = start; i < _runs.Count; i++)
            {
                _runs[i].Index = i;
                _runs[i].Previous = i > start ? _runs[i - 1] : null;
                _runs[i].Next = i + 1 < _runs.Count ? _runs[i + 1] : null;
            }

            // The index of the last run that cannot start an emphasis that a closing run ends, for each kind of closing run:
            // the runs before it are not looked at again
            Span<int> openersBottom = stackalloc int[3 * 2 * 3];
            openersBottom.Fill(-1);
            var closer = _runs[start];
            while (closer is not null)
            {
                if (!closer.CanClose)
                {
                    closer = closer.Next;
                    continue;
                }

                ref var bottom = ref openersBottom[((closer.Character is '*' ? 0 : closer.Character is '_' ? 1 : 2) * 6) + (closer.CanOpen ? 3 : 0) + (closer.Length % 3)];
                var opener = closer.Previous;
                while (opener is not null && opener.Index > bottom && !Matches(opener, closer))
                {
                    opener = opener.Previous;
                }

                if (opener is null || opener.Index <= bottom)
                {
                    bottom = closer.Previous?.Index ?? bottom;
                    var next = closer.Next;
                    if (!closer.CanOpen)
                    {
                        Remove(closer);
                    }

                    closer = next;
                    continue;
                }

                // The delimiters between them are text
                opener.Next = closer;
                closer.Previous = opener;

                // An opening run is read from its end, and a closing one from its start
                var length = opener.Remaining >= 2 && closer.Remaining >= 2 ? 2 : 1;
                SetRead(opener.Start + opener.Remaining - length, closer.Start, length, result);
                opener.Remaining -= length;
                closer.Remaining -= length;
                closer.Start += length;
                if (opener.Remaining == 0)
                {
                    Remove(opener);
                }

                if (closer.Remaining == 0)
                {
                    var next = closer.Next;
                    Remove(closer);
                    closer = next;
                }
            }
        }

        _runs.RemoveRange(start, _runs.Count - start);

        static bool Matches(DelimiterRun opener, DelimiterRun closer)
        {
            if (!opener.CanOpen || opener.Character != closer.Character)
                return false;

            if (closer.Character is '~')
                return opener.Length == closer.Length;

            // A run that can both open and close emphasis does not match another one when the sum of their lengths is a
            // multiple of 3, unless both lengths are
            return (!opener.CanClose && !closer.CanOpen) || (opener.Length + closer.Length) % 3 != 0 || closer.Length % 3 == 0;
        }

        static void Remove(DelimiterRun run)
        {
            if (run.Previous is not null)
            {
                run.Previous.Next = run.Next;
            }

            if (run.Next is not null)
            {
                run.Next.Previous = run.Previous;
            }
        }
    }

    // The two delimiters are read as the start and the end of an emphasis: checks whether they were written for it
    private void SetRead(int openingStart, int closingStart, int length, bool[] result)
    {
        if (FindDelimiter(openingStart) is { Kind: ElementKind.Opening } opening
            && FindDelimiter(closingStart) is { Kind: ElementKind.Closing } closing
            && opening.SpanIndex == closing.SpanIndex
            && opening.End - opening.Start == length)
        {
            result[opening.SpanIndex] = true;
        }
    }

    private Element? FindDelimiter(int position)
    {
        // The elements without a position are skipped: the positions of the others are in order
        var low = 0;
        var high = _elements.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var index = middle;
            while (index <= high && _elements[index].End == 0)
            {
                index++;
            }

            if (index > high || _elements[index].Start > position)
            {
                high = middle - 1;
            }
            else if (_elements[index].Start == position && _elements[index].Kind is ElementKind.Opening or ElementKind.Closing)
            {
                return _elements[index];
            }
            else
            {
                low = index + 1;
            }
        }

        return null;
    }

    // An unpaired surrogate is replaced with U+FFFD, a symbol, when the text is encoded
    private CharacterClass GetCharacterClassBefore(string markdown, int index)
    {
        if (index == 0 || Rune.DecodeLastFromUtf16(markdown.AsSpan(0, index), out var rune, out _) is not System.Buffers.OperationStatus.Done)
            return index == 0 ? CharacterClass.Whitespace : CharacterClass.Symbol;

        var result = GetCharacterClass(rune);
        return result is CharacterClass.Whitespace && isOneLine && EndsWithLineEnding(markdown.AsSpan(0, index)) ? CharacterClass.Punctuation : result;

        static bool EndsWithLineEnding(ReadOnlySpan<char> text) => text[text.TrimEnd().Length..].Contains('\n');
    }

    private CharacterClass GetCharacterClassAfter(string markdown, int index)
    {
        if (index == markdown.Length || Rune.DecodeFromUtf16(markdown.AsSpan(index), out var rune, out _) is not System.Buffers.OperationStatus.Done)
            return index == markdown.Length ? CharacterClass.Whitespace : CharacterClass.Symbol;

        var result = GetCharacterClass(rune);
        return result is CharacterClass.Whitespace && isOneLine && StartsWithLineEnding(markdown.AsSpan(index)) ? CharacterClass.Punctuation : result;

        static bool StartsWithLineEnding(ReadOnlySpan<char> text) => text[..(text.Length - text.TrimStart().Length)].Contains('\n');
    }

    private static CharacterClass GetCharacterClass(Rune rune)
    {
        if (rune.Value is '\t' or '\n' or '\f' or '\r')
            return CharacterClass.Whitespace;

        // The ASCII symbols, such as '+' and '~', are punctuation in every version of CommonMark. The parser replaces U+0000
        // with U+FFFD, a symbol.
        if (rune.IsAscii)
            return rune.Value is ' ' ? CharacterClass.Whitespace : rune.Value is 0 ? CharacterClass.Symbol : char.IsAsciiLetterOrDigit((char)rune.Value) || rune.Value is < ' ' or 0x7F ? CharacterClass.Other : CharacterClass.Punctuation;

        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.SpaceSeparator => CharacterClass.Whitespace,
            UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation => CharacterClass.Punctuation,
            UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol => CharacterClass.Symbol,
            _ => CharacterClass.Other,
        };
    }

    private enum CharacterClass
    {
        Whitespace,
        Punctuation,

        /// <summary>A Unicode symbol, which is punctuation for some parsers only.</summary>
        Symbol,
        Other,
    }

    private enum ElementKind
    {
        Opening,
        Closing,
        Markdown,
        LinkStart,
        LinkEnd,
        ParagraphEnd,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Element(ElementKind Kind, int Start, int End, int SpanIndex);

    private sealed class DelimiterRun
    {
        public required char Character { get; init; }

        /// <summary>Gets or sets the index of the first delimiter that is not read yet.</summary>
        public required int Start { get; set; }

        public required int Length { get; set; }

        /// <summary>Gets or sets the number of delimiters that are not read yet.</summary>
        public required int Remaining { get; set; }

        public bool CanOpen { get; set; }

        public bool CanClose { get; set; }

        public int Index { get; set; }

        public DelimiterRun? Previous { get; set; }

        public DelimiterRun? Next { get; set; }
    }
}
