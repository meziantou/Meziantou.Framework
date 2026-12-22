using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>Maps characters to glyphs with the <c>cmap</c> table.</summary>
/// <remarks>
/// <para>
/// OpenType specification, "cmap - Character to Glyph Index Mapping Table". One subtable is selected when the font is
/// loaded, by decreasing preference: the full Unicode repertoire (formats 10, 12 and 13), the Basic Multilingual Plane
/// (formats 4 and 6), a Windows symbol encoding, the Macintosh Roman encoding, whose codes are converted from Unicode. The
/// Unicode variation sequences come from the format 14 subtable, when there is one.
/// </para>
/// <para>
/// A font with a Windows symbol encoding and no Unicode encoding for Windows is a symbol font, whatever it has for the other
/// platforms: the characters its selected subtable does not have are looked up in the symbol subtable, then at U+F000
/// plus their code for the characters below U+0100.
/// </para>
/// <para>
/// A font with no subtable in a supported format and encoding (Shift-JIS, Big5, the formats 2 and 8...) maps every
/// character to the glyph 0: its glyphs can still be used by their identifiers.
/// </para>
/// <para>
/// The structure of the selected subtables is validated when the font is loaded, so that a lookup never fails: a
/// character without glyph, or with a glyph the font does not have, maps to the glyph 0.
/// </para>
/// </remarks>
internal sealed class CmapTable
{
    private const int MaxCodePoint = 0x10FFFF;
    private const int SymbolScore = 20;
    private const int MacintoshScore = 10;

    private readonly ReadOnlyMemory<byte> _table;
    private readonly int _glyphCount;
    private readonly Subtable _main;
    private readonly Subtable _symbol;
    private readonly bool _isMacintosh;
    private readonly bool _hasSupplementaryPlanes;
    private readonly int _variationOffset;
    private readonly int _variationCount;

    // The glyphs of the pages of 256 characters of the Basic Multilingual Plane that were looked up.
    private ushort[]?[]? _pages;

    // The same pages for each of the supplementary planes, which only the subtables of the full repertoire have.
    private ushort[]?[]?[]? _supplementaryPlanes;

    private CmapTable(ReadOnlyMemory<byte> table, int glyphCount, Subtable main, Subtable symbol, bool isMacintosh, int variationOffset, int variationCount)
    {
        _table = table;
        _glyphCount = glyphCount;
        _main = main;
        _symbol = symbol;
        _isMacintosh = isMacintosh;
        _hasSupplementaryPlanes = main.Format >= 10 || symbol.Format >= 10;
        _variationOffset = variationOffset;
        _variationCount = variationCount;
    }

    /// <summary>Gets a value indicating whether the font has Unicode variation sequences.</summary>
    public bool HasVariationSequences => _variationCount > 0;

    public static CmapTable Read(ReadOnlyMemory<byte> table, int glyphCount)
    {
        var data = table.Span;
        var subtableCount = FontBinary.UInt16(data, 2);
        var records = FontBinary.Slice(data, 4, (long)subtableCount * 8);
        var bestScore = 0;
        var best = default(Subtable);
        var symbol = default(Subtable);
        var hasWindowsUnicode = false;
        var variationOffset = -1;
        for (var i = 0; i < subtableCount; i++)
        {
            var platform = FontBinary.UInt16(records, i * 8);
            var encoding = FontBinary.UInt16(records, (i * 8) + 2);
            var offset = FontBinary.Offset32(records, (i * 8) + 4);
            var format = FontBinary.UInt16(data, offset);
            if (format == 14)
            {
                if (platform == 0 && encoding == 5)
                {
                    variationOffset = offset;
                }

                continue;
            }

            if (format is not (0 or 4 or 6 or 10 or 12 or 13))
                continue;

            var score = (platform, encoding) switch
            {
                (3, 10) when format is 10 or 12 or 13 => 60,
                (0, 4 or 6) when format is 10 or 12 or 13 => 55,
                (0, _) when format is 10 or 12 or 13 => 50,
                (3, 1) => 40,
                (0, _) => 35,
                (3, 10) => 30,
                (3, 0) => SymbolScore,
                (1, 0) => MacintoshScore,
                _ => 0,
            };
            if (score > bestScore)
            {
                bestScore = score;
                best = new Subtable(offset, format, Count: 0);
            }

            hasWindowsUnicode |= platform == 3 && encoding is 1 or 10;
            if (platform == 3 && encoding == 0 && !symbol.Exists)
            {
                symbol = new Subtable(offset, format, Count: 0);
            }
        }

        if (best.Exists)
        {
            best = best with { Count = Validate(data, best.Offset, best.Format) };
        }

        if (hasWindowsUnicode)
        {
            symbol = default;
        }
        else if (symbol.Offset == best.Offset)
        {
            symbol = best;
        }
        else if (symbol.Exists)
        {
            try
            {
                symbol = symbol with { Count = Validate(data, symbol.Offset, symbol.Format) };
            }
            catch (InvalidFontException)
            {
                // The font has another character map, which is well formed: it is used alone.
                symbol = default;
            }
        }

        var variationCount = 0;
        if (variationOffset >= 0)
        {
            variationCount = ValidateVariations(data, variationOffset);
        }

        return new CmapTable(table, glyphCount, best, symbol, isMacintosh: bestScore == MacintoshScore, variationOffset, variationCount);
    }

    /// <summary>Gets the character map of another face with the same table, which has another number of glyphs.</summary>
    public CmapTable WithGlyphCount(int glyphCount)
        => glyphCount == _glyphCount ? this : new CmapTable(_table, glyphCount, _main, _symbol, _isMacintosh, _variationOffset, _variationCount);

    /// <summary>Gets the glyph of a character.</summary>
    /// <returns>The glyph identifier, or 0 when the font has no glyph for the character.</returns>
    /// <remarks>
    /// The glyphs of the characters are kept by pages of 256 characters, built the first time a character of the page is
    /// looked up: a text looks up the same few pages again and again. A page is complete when it is published, so
    /// concurrent readers see it whole or build their own.
    /// </remarks>
    public int Map(int codePoint)
    {
        ushort[]?[]? pages;
        if ((uint)codePoint <= 0xFFFF)
        {
            pages = Volatile.Read(ref _pages) ?? CreatePages(ref _pages);
        }
        else
        {
            // The other formats have characters of 16 bits only.
            if ((uint)codePoint > MaxCodePoint || !_hasSupplementaryPlanes)
                return 0;

            var planes = Volatile.Read(ref _supplementaryPlanes);
            if (planes is null)
            {
                planes = new ushort[]?[]?[16];
                planes = Interlocked.CompareExchange(ref _supplementaryPlanes, planes, null) ?? planes;
            }

            ref var plane = ref planes[(codePoint >> 16) - 1];
            pages = Volatile.Read(ref plane) ?? CreatePages(ref plane);
        }

        var page = Volatile.Read(ref pages[(codePoint >> 8) & 0xFF]) ?? CreatePage(pages, codePoint);
        return page[codePoint & 0xFF];
    }

    private static ushort[]?[] CreatePages(ref ushort[]?[]? location)
    {
        var pages = new ushort[]?[256];
        return Interlocked.CompareExchange(ref location, pages, null) ?? pages;
    }

    private ushort[] CreatePage(ushort[]?[] pages, int codePoint)
    {
        var page = new ushort[256];
        var first = codePoint & ~0xFF;
        for (var i = 0; i < page.Length; i++)
        {
            page[i] = (ushort)MapUncached(first + i);
        }

        Volatile.Write(ref pages[(codePoint >> 8) & 0xFF], page);
        return page;
    }

    /// <summary>
    /// Gets the characters that map to a glyph other than the glyph 0, as sorted and disjoint ranges: the first and the
    /// last character of each range, one range after the other.
    /// </summary>
    /// <remarks>
    /// The characters are the ones <see cref="Map"/> gives a glyph: the ranges of the subtable are merged, then each of
    /// their characters is mapped, so that the ranges say exactly what <see cref="Map"/> says. A subtable has at most
    /// all the characters of Unicode: the work is bounded by their number, whatever the ranges of the subtable.
    /// </remarks>
    public int[] GetCoveredRanges()
    {
        var ranges = new List<int>();

        // The codes of a Macintosh subtable are not characters, whatever its format.
        if (!_isMacintosh && !_symbol.Exists && _main.Format is 4 or 12 or 13 && TryAddOrderedRanges(ranges))
            return [.. ranges];

        ranges.Clear();
        var candidates = new List<(int Start, int End)>();
        AddCandidates(candidates, _main);
        if (_symbol.Exists)
        {
            if (_symbol.Offset != _main.Offset)
            {
                AddCandidates(candidates, _symbol);
            }

            // A symbol font also maps the characters below U+0100 to the ones it has at U+F000 plus their code.
            candidates.Add((0, 0xFF));
        }

        candidates.Sort((x, y) => x.Start.CompareTo(y.Start));
        var next = 0;
        foreach (var (start, end) in candidates)
        {
            for (var codePoint = Math.Max(start, next); codePoint <= end; codePoint++)
            {
                if (MapUncached(codePoint) != 0)
                {
                    AddRange(ranges, codePoint, codePoint);
                }
            }

            next = Math.Max(next, end + 1);
        }

        return [.. ranges];
    }

    /// <summary>
    /// Adds the characters of a subtable whose segments or groups are in the order of their characters and do not
    /// overlap, as in every well-formed font: the search of <see cref="Map"/> then finds the one that has a character, so
    /// that they are read one after the other, without a search per character.
    /// </summary>
    /// <returns><see langword="false"/> when they are not in order: what a search finds then depends on the search.</returns>
    private bool TryAddOrderedRanges(List<int> ranges)
    {
        var data = _table.Span[_main.Offset..];
        var count = _main.Count;
        long previousEnd = -1;
        if (_main.Format == 4)
        {
            var startCodes = 14 + (count * 2) + 2;
            for (var i = 0; i < count; i++)
            {
                int end = FontBinary.UInt16(data, 14 + (i * 2));
                int start = FontBinary.UInt16(data, startCodes + (i * 2));
                if (start <= previousEnd || end < start)
                    return false;

                previousEnd = end;
                for (var codePoint = start; codePoint <= end; codePoint++)
                {
                    if (MapSegment(data, count, i, start, codePoint) is var glyph && glyph != 0 && glyph < _glyphCount)
                    {
                        AddRange(ranges, codePoint, codePoint);
                    }
                }
            }

            return true;
        }

        for (var i = 0; i < count; i++)
        {
            var group = 16 + (i * 12);
            long start = FontBinary.UInt32(data, group);
            long end = FontBinary.UInt32(data, group + 4);
            long glyph = FontBinary.UInt32(data, group + 8);
            if (start <= previousEnd || end < start)
                return false;

            previousEnd = end;
            var last = Math.Min(end, MaxCodePoint);
            if (_main.Format == 12)
            {
                // Consecutive characters have consecutive glyphs: the ones from 1 to the last glyph of the font are there.
                if (glyph == 0)
                {
                    start++;
                    glyph = 1;
                }

                last = Math.Min(last, start + _glyphCount - 1 - glyph);
            }
            else if (glyph == 0 || glyph >= _glyphCount)
            {
                continue;
            }

            if (start <= last)
            {
                AddRange(ranges, (int)start, (int)last);
            }
        }

        return true;
    }

    /// <summary>Adds characters after the ones of the ranges, to the last range when they follow it.</summary>
    private static void AddRange(List<int> ranges, int start, int end)
    {
        if (ranges.Count > 0 && ranges[^1] == start - 1)
        {
            ranges[^1] = end;
        }
        else
        {
            ranges.Add(start);
            ranges.Add(end);
        }
    }

    /// <summary>Adds the ranges of characters a subtable declares, whether they have a glyph or not.</summary>
    private void AddCandidates(List<(int Start, int End)> candidates, Subtable subtable)
    {
        if (!subtable.Exists)
            return;

        var data = _table.Span[subtable.Offset..];
        var count = subtable.Count;
        if (_isMacintosh)
        {
            // The codes of the subtable are the ones of Macintosh Roman, not characters.
            candidates.Add((0, 0x7F));
            foreach (var character in NameTable.MacintoshRomanUpperHalf)
            {
                candidates.Add((character, character));
            }

            return;
        }

        switch (subtable.Format)
        {
            case 0:
                candidates.Add((0, 0xFF));
                break;

            case 4:
                {
                    var endCodes = 14;
                    var startCodes = endCodes + (count * 2) + 2;
                    for (var i = 0; i < count; i++)
                    {
                        Add(FontBinary.UInt16(data, startCodes + (i * 2)), FontBinary.UInt16(data, endCodes + (i * 2)));
                    }

                    break;
                }

            case 6:
                {
                    var first = FontBinary.UInt16(data, 6);
                    Add(first, (long)first + count - 1);
                    break;
                }

            case 10:
                {
                    var first = FontBinary.UInt32(data, 12);
                    Add(first, (long)first + count - 1);
                    break;
                }

            default:
                for (var i = 0; i < count; i++)
                {
                    var group = 16 + (i * 12);
                    Add(FontBinary.UInt32(data, group), FontBinary.UInt32(data, group + 4));
                }

                break;
        }

        void Add(long start, long end)
        {
            if (start > end || start > MaxCodePoint)
                return;

            candidates.Add(((int)start, (int)Math.Min(end, MaxCodePoint)));
        }
    }

    private int MapUncached(int codePoint)
    {
        if ((uint)codePoint > 0x10FFFF)
            return 0;

        var code = codePoint;
        if (_isMacintosh && codePoint >= 0x80)
        {
            code = NameTable.GetMacintoshRomanCode(codePoint);
            if (code == 0)
                return 0;
        }

        var glyph = MapCore(_main, code);
        if (glyph == 0 && _symbol.Exists)
        {
            if (_symbol.Offset != _main.Offset)
            {
                glyph = MapCore(_symbol, codePoint);
            }

            // A symbol font maps its characters in the Private Use Area, at U+F000 plus the character code.
            if (glyph == 0 && codePoint < 0x100)
            {
                glyph = MapCore(_symbol, 0xF000 + codePoint);
            }
        }

        return glyph < _glyphCount ? glyph : 0;
    }

    /// <summary>Gets the glyph of a variation sequence.</summary>
    /// <param name="codePoint">The base character.</param>
    /// <param name="selector">The variation selector.</param>
    /// <param name="glyph">The glyph of the sequence, when the method returns <see cref="CmapVariation.Glyph"/>.</param>
    public CmapVariation MapVariation(int codePoint, int selector, out int glyph)
    {
        glyph = 0;
        if (_variationCount == 0 || (uint)codePoint > 0x10FFFF)
            return CmapVariation.NotFound;

        var data = _table.Span[_variationOffset..];

        // Records of 11 bytes sorted by selector: the selector, then the offsets of its two tables.
        var low = 0;
        var high = _variationCount - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var record = 10 + (middle * 11);
            var value = FontBinary.UInt24(data, record);
            if (selector < value)
            {
                high = middle - 1;
            }
            else if (selector > value)
            {
                low = middle + 1;
            }
            else
            {
                var defaultOffset = FontBinary.Offset32(data, record + 3);
                var nonDefaultOffset = FontBinary.Offset32(data, record + 7);
                if (nonDefaultOffset != 0 && TryFindVariationGlyph(data[nonDefaultOffset..], codePoint, out glyph))
                {
                    if (glyph >= _glyphCount)
                    {
                        glyph = 0;
                        return CmapVariation.NotFound;
                    }

                    return CmapVariation.Glyph;
                }

                return defaultOffset != 0 && IsDefaultVariation(data[defaultOffset..], codePoint) ? CmapVariation.UseDefault : CmapVariation.NotFound;
            }
        }

        return CmapVariation.NotFound;
    }

    private int MapCore(Subtable subtable, int codePoint)
    {
        if (!subtable.Exists)
            return 0;

        var data = _table.Span[subtable.Offset..];
        var count = subtable.Count;
        switch (subtable.Format)
        {
            case 0:
                return codePoint < 256 ? data[6 + codePoint] : 0;

            case 4:
                return codePoint > 0xFFFF ? 0 : MapFormat4(data, count, codePoint);

            // The characters have 16 bits, even when the count of a malformed table goes past them.
            case 6:
                {
                    var index = codePoint - FontBinary.UInt16(data, 6);
                    return codePoint <= 0xFFFF && (uint)index < (uint)count ? FontBinary.UInt16(data, 10 + (index * 2)) : 0;
                }

            // A range of characters with 32-bit codes, and one glyph for each.
            case 10:
                {
                    var index = (long)codePoint - FontBinary.UInt32(data, 12);
                    return index >= 0 && index < count ? FontBinary.UInt16(data, 20 + ((int)index * 2)) : 0;
                }

            default:
                return MapGroups(data, subtable.Format, count, codePoint);
        }
    }

    private static int MapFormat4(ReadOnlySpan<byte> data, int segmentCount, int codePoint)
    {
        // Four parallel arrays of segments: end codes, a reserved word, start codes, deltas, range offsets.
        var endCodes = 14;
        var startCodes = endCodes + (segmentCount * 2) + 2;

        // The first segment whose end code is not below the character.
        var low = 0;
        var high = segmentCount - 1;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (FontBinary.UInt16(data, endCodes + (middle * 2)) < codePoint)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (FontBinary.UInt16(data, endCodes + (low * 2)) < codePoint)
            return 0;

        var start = FontBinary.UInt16(data, startCodes + (low * 2));
        if (start > codePoint)
            return 0;

        return MapSegment(data, segmentCount, low, start, codePoint);
    }

    /// <summary>Gets the glyph of a character of a segment of a format 4 subtable.</summary>
    private static int MapSegment(ReadOnlySpan<byte> data, int segmentCount, int segment, int start, int codePoint)
    {
        var deltas = 16 + (segmentCount * 4);
        var rangeOffsets = deltas + (segmentCount * 2);
        var delta = FontBinary.UInt16(data, deltas + (segment * 2));
        var rangeOffsetPosition = rangeOffsets + (segment * 2);
        var rangeOffset = FontBinary.UInt16(data, rangeOffsetPosition);
        if (rangeOffset == 0)
            return (codePoint + delta) & 0xFFFF;

        // The range offset is counted from its own position to the entry of the first character of the segment.
        var position = rangeOffsetPosition + rangeOffset + ((codePoint - start) * 2);
        if (position > data.Length - 2)
            return 0;

        var glyph = FontBinary.UInt16(data, position);
        return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
    }

    private static int MapGroups(ReadOnlySpan<byte> data, int format, int count, int codePoint)
    {
        // Groups of 12 bytes sorted by character: first character, last character, glyph.
        var low = 0;
        var high = count - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var group = 16 + (middle * 12);
            var start = FontBinary.UInt32(data, group);
            if ((uint)codePoint < start)
            {
                high = middle - 1;
            }
            else if ((uint)codePoint > FontBinary.UInt32(data, group + 4))
            {
                low = middle + 1;
            }
            else
            {
                // Format 12 maps consecutive characters to consecutive glyphs; format 13 maps them to one glyph.
                // The sum is computed in 64 bits: a glyph past the 32-bit range is missing, not a small glyph.
                long glyph = FontBinary.UInt32(data, group + 8);
                if (format == 12)
                {
                    glyph += (uint)codePoint - start;
                }

                return glyph > int.MaxValue ? 0 : (int)glyph;
            }
        }

        return 0;
    }

    private static bool TryFindVariationGlyph(ReadOnlySpan<byte> table, int codePoint, out int glyph)
    {
        // Mappings of 5 bytes sorted by character: the character, then its glyph.
        var low = 0;
        var high = FontBinary.Offset32(table, 0) - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var mapping = 4 + (middle * 5);
            var value = FontBinary.UInt24(table, mapping);
            if (codePoint < value)
            {
                high = middle - 1;
            }
            else if (codePoint > value)
            {
                low = middle + 1;
            }
            else
            {
                glyph = FontBinary.UInt16(table, mapping + 3);
                return true;
            }
        }

        glyph = 0;
        return false;
    }

    private static bool IsDefaultVariation(ReadOnlySpan<byte> table, int codePoint)
    {
        // Ranges of 4 bytes sorted by character: the first character, then the number of characters that follow it.
        var low = 0;
        var high = FontBinary.Offset32(table, 0) - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var range = 4 + (middle * 4);
            var start = FontBinary.UInt24(table, range);
            if (codePoint < start)
            {
                high = middle - 1;
            }
            else if (codePoint > start + FontBinary.UInt8(table, range + 3))
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Checks that the arrays of a subtable lie inside the table, and returns its number of segments, entries or groups.</summary>
    private static int Validate(ReadOnlySpan<byte> table, int offset, int format)
    {
        var data = table[offset..];
        switch (format)
        {
            case 0:
                FontBinary.EnsureRange(data, 6, 256);
                return 256;

            case 4:
                {
                    var segmentCountTimesTwo = FontBinary.UInt16(data, 6);
                    if (segmentCountTimesTwo == 0 || (segmentCountTimesTwo & 1) != 0)
                        throw FontErrors.InvalidTable(FontTags.Cmap, "has a format 4 subtable with an invalid segment count.");

                    var segmentCount = segmentCountTimesTwo / 2;
                    FontBinary.EnsureRange(data, 14, ((long)segmentCount * 8) + 2);
                    return segmentCount;
                }

            case 6:
                {
                    var count = FontBinary.UInt16(data, 8);
                    FontBinary.EnsureRange(data, 10, (long)count * 2);
                    return count;
                }

            case 10:
                {
                    var count = FontBinary.Offset32(data, 16);
                    FontBinary.EnsureRange(data, 20, (long)count * 2);
                    return count;
                }

            default:
                {
                    var count = FontBinary.Offset32(data, 12);
                    FontBinary.EnsureRange(data, 16, (long)count * 12);
                    return count;
                }
        }
    }

    /// <summary>Checks the records of the variation subtable and the tables they point at, and returns the number of records.</summary>
    private static int ValidateVariations(ReadOnlySpan<byte> table, int offset)
    {
        var data = table[offset..];
        var count = FontBinary.Offset32(data, 6);
        FontBinary.EnsureRange(data, 10, (long)count * 11);
        for (var i = 0; i < count; i++)
        {
            var record = 10 + (i * 11);
            var defaultOffset = FontBinary.Offset32(data, record + 3);
            if (defaultOffset != 0)
            {
                FontBinary.EnsureRange(data, (long)defaultOffset + 4, (long)FontBinary.Offset32(data, defaultOffset) * 4);
            }

            var nonDefaultOffset = FontBinary.Offset32(data, record + 7);
            if (nonDefaultOffset != 0)
            {
                FontBinary.EnsureRange(data, (long)nonDefaultOffset + 4, (long)FontBinary.Offset32(data, nonDefaultOffset) * 5);
            }
        }

        return count;
    }

    /// <summary>A subtable: its position in the table, its format, and its number of segments, entries or groups. The default value is no subtable.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Subtable(int Offset, int Format, int Count)
    {
        // A subtable is after the header of the table.
        public bool Exists => Offset != 0;
    }
}
