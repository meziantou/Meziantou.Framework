namespace Meziantou.Framework.Fonts;

/// <summary>
/// The coverage indexes of a coverage table, kept by pages of 256 glyphs built the first time a glyph of the page is
/// looked up: the glyphs of a text are looked up in the coverage of each subtable of each lookup, again and again.
/// </summary>
/// <remarks>
/// <para>Like the <see cref="LookupDigests"/> that keep it, a cache is used by one shaping at a time.</para>
/// <para>
/// A page of a table whose glyphs (format 1) or ranges (format 2) are in increasing order, as the specification requires,
/// is built in one pass over the entries of the page. The page of another table is built glyph by glyph, by the search
/// of <see cref="LayoutCommon.GetCoverage"/>, so that it has the indexes that search gives. A table that is not complete
/// has no page: the search fails for the glyphs that read past its end, and gives their index to the others.
/// </para>
/// <para>
/// A font is untrusted input: it can have thousands of coverage tables, each of which covers every glyph. The pages and
/// the directory are charged to the memory of the <see cref="LookupDigests"/>, and the first reading of the table (the
/// check of its order) to their work; once they are spent, a glyph is looked up in the table, which gives the same
/// index. The pages of an ordered table that cover no glyph are one page, shared.
/// </para>
/// </remarks>
internal sealed class CoverageCache
{
    /// <summary>The memory a cache takes in its <see cref="LookupDigests"/>, without its directory and its pages.</summary>
    internal const int Size = 96;

    /// <summary>The memory a page takes.</summary>
    internal const int PageSize = PageLength * sizeof(ushort);

    private const ushort NotCovered = ushort.MaxValue;
    private const int PageLength = 256;

    // Whether the entries of the table are in order: not checked yet, in order, or not; or the table is not complete.
    private const byte Unchecked = 0;
    private const byte Ordered = 1;
    private const byte Unordered = 2;
    private const byte Incomplete = 3;

    // The page of the glyphs an ordered table does not cover: the pages of every cache that have none of its entries.
    private static readonly ushort[] EmptyPage = CreateEmptyPage();

    private readonly LookupDigests _owner;

    // The directory has one entry per page up to the last page looked up.
    private ushort[]?[] _pages = [];
    private byte _order;

    public CoverageCache(LookupDigests owner, int offset)
    {
        _owner = owner;
        Offset = offset;
    }

    /// <summary>Gets the offset of the coverage table in its layout table.</summary>
    public int Offset { get; }

    /// <summary>Gets the coverage index of a glyph, or <see cref="LayoutCommon.NotCovered"/>.</summary>
    /// <exception cref="InvalidFontException">The coverage table is malformed.</exception>
    public int Get(ReadOnlySpan<byte> table, int glyph)
    {
        if ((uint)glyph > 0xFFFF)
            return LayoutCommon.GetCoverage(table, Offset, glyph);

        var pageIndex = glyph >> 8;
        var page = pageIndex < _pages.Length ? _pages[pageIndex] : null;
        if (page is null)
        {
            page = CreatePage(table, pageIndex);
            if (page is null)
                return LayoutCommon.GetCoverage(table, Offset, glyph);
        }

        var value = page[glyph & 0xFF];
        return value == NotCovered ? LayoutCommon.NotCovered : value;
    }

    private static ushort[] CreateEmptyPage()
    {
        var page = new ushort[PageLength];
        page.AsSpan().Fill(NotCovered);
        return page;
    }

    /// <summary>Builds and keeps a page, or returns <see langword="null"/> when it cannot be built or kept.</summary>
    private ushort[]? CreatePage(ReadOnlySpan<byte> table, int pageIndex)
    {
        if (_order == Unchecked)
        {
            _order = CheckOrder(table);
        }

        if (_order is Unchecked or Incomplete)
            return null;

        // The directory grows to the page.
        if (pageIndex >= _pages.Length)
        {
            if (!_owner.TryReserve((pageIndex + 1L - _pages.Length) * IntPtr.Size))
                return null;

            Array.Resize(ref _pages, pageIndex + 1);
        }

        var first = pageIndex << 8;
        ushort[]? page;
        if (_order == Ordered)
        {
            page = Fill(table, first);
        }
        else
        {
            page = AllocatePage();
            if (page is null)
                return null;

            for (var i = 0; i < page.Length; i++)
            {
                var index = LayoutCommon.GetCoverage(table, Offset, first + i);
                page[i] = index is >= 0 and < NotCovered ? (ushort)index : NotCovered;
            }
        }

        if (page is not null)
        {
            _pages[pageIndex] = page;
        }

        return page;
    }

    /// <summary>Allocates a page that covers nothing, or returns <see langword="null"/> when its memory is refused.</summary>
    private ushort[]? AllocatePage()
    {
        if (!_owner.TryReserve(PageSize))
            return null;

        var page = new ushort[PageLength];
        page.AsSpan().Fill(NotCovered);
        return page;
    }

    /// <summary>
    /// Determines whether the table is complete and its glyphs are in strictly increasing order (format 1), or its ranges
    /// are in increasing order without overlap (format 2); a table of another format covers nothing. The entries it reads
    /// are charged to the work of the <see cref="LookupDigests"/>.
    /// </summary>
    /// <returns>
    /// <see cref="Ordered"/>, <see cref="Unordered"/>, <see cref="Incomplete"/>, or <see cref="Unchecked"/> when the work
    /// is refused.
    /// </returns>
    private byte CheckOrder(ReadOnlySpan<byte> table)
    {
        // The table is not read past its end, rather than failing: a font can have thousands of incomplete tables.
        if ((uint)Offset > (uint)table.Length || table.Length - Offset < 4)
            return Incomplete;

        var format = FontBinary.UInt16(table, Offset);
        if (format is not (1 or 2))
            return Ordered;

        var count = FontBinary.UInt16(table, Offset + 2);
        if (table.Length - Offset - 4 < count * (format == 1 ? 2 : 6))
            return Incomplete;

        if (!_owner.TryCharge(count))
            return Unchecked;

        return IsOrdered(table, format, count) ? Ordered : Unordered;
    }

    /// <summary>Determines whether the entries of a complete table of format 1 or 2 are in order.</summary>
    private bool IsOrdered(ReadOnlySpan<byte> table, int format, int count)
    {
        if (format == 1)
        {
            var glyphs = FontBinary.Slice(table, Offset + 4, count * 2L);
            for (var i = 1; i < count; i++)
            {
                if (FontBinary.UInt16(glyphs, (i - 1) * 2) >= FontBinary.UInt16(glyphs, i * 2))
                    return false;
            }

            return true;
        }

        var ranges = FontBinary.Slice(table, Offset + 4, count * 6L);
        for (var i = 0; i < count; i++)
        {
            var start = FontBinary.UInt16(ranges, i * 6);
            var end = FontBinary.UInt16(ranges, (i * 6) + 2);
            if (start > end || (i > 0 && FontBinary.UInt16(ranges, (i * 6) - 4) >= start))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Builds a page of the coverage of an ordered table: the entries of the table from the first one of the page. A page
    /// without entries is the shared empty page; <see langword="null"/> when the memory of a page is refused.
    /// </summary>
    private ushort[]? Fill(ReadOnlySpan<byte> table, int first)
    {
        var end = first + PageLength;
        var count = FontBinary.UInt16(table, Offset + 2);
        switch (FontBinary.UInt16(table, Offset))
        {
            case 1:
                {
                    var glyphs = FontBinary.Slice(table, Offset + 4, count * 2L);
                    var i = LowerBound(glyphs, 2, 0, count, first);
                    if (i >= count || FontBinary.UInt16(glyphs, i * 2) >= end)
                        return EmptyPage;

                    var page = AllocatePage();
                    if (page is null)
                        return null;

                    for (; i < count; i++)
                    {
                        var glyph = FontBinary.UInt16(glyphs, i * 2);
                        if (glyph >= end)
                            break;

                        page[glyph - first] = (ushort)i;
                    }

                    return page;
                }

            case 2:
                {
                    var ranges = FontBinary.Slice(table, Offset + 4, count * 6L);
                    var i = LowerBound(ranges, 6, 2, count, first);
                    if (i >= count || FontBinary.UInt16(ranges, i * 6) >= end)
                        return EmptyPage;

                    var page = AllocatePage();
                    if (page is null)
                        return null;

                    for (; i < count; i++)
                    {
                        var start = FontBinary.UInt16(ranges, i * 6);
                        if (start >= end)
                            break;

                        var last = Math.Min(FontBinary.UInt16(ranges, (i * 6) + 2), end - 1);
                        var startIndex = FontBinary.UInt16(ranges, (i * 6) + 4);
                        for (var glyph = Math.Max(start, first); glyph <= last; glyph++)
                        {
                            var index = startIndex + (glyph - start);
                            page[glyph - first] = index < NotCovered ? (ushort)index : NotCovered;
                        }
                    }

                    return page;
                }

            default:
                return EmptyPage;
        }
    }

    /// <summary>Gets the first record whose field (a glyph, or the last glyph of a range) is at least a glyph.</summary>
    private static int LowerBound(ReadOnlySpan<byte> records, int recordLength, int field, int count, int glyph)
    {
        var low = 0;
        var high = count;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (FontBinary.UInt16(records, (middle * recordLength) + field) < glyph)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
