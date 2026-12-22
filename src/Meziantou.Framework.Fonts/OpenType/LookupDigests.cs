namespace Meziantou.Framework.Fonts;

/// <summary>
/// The glyphs each lookup of a GSUB or GPOS table, and each subtable of a lookup, may apply at, as a digest: a lookup
/// or a subtable is tried at a glyph only when the digest of its first coverage tables may contain it.
/// </summary>
/// <remarks>
/// <para>
/// Every subtable of every lookup type starts by looking its current glyph up in one coverage table (the first glyph
/// of a sequence, a mark, the glyph a pair starts with), and does nothing when the glyph is not covered: the union of
/// these coverage tables is a superset of the glyphs a lookup applies at. The digest of a set is three masks of 64
/// bits, each with a bit for a part of the glyph index; a glyph whose three bits are not all set is not in the set.
/// </para>
/// <para>
/// Nothing is skipped that could have thrown: the digest of a subtable whose first coverage table cannot be read
/// completely (a reference outside the table) contains every glyph, so that the lookup is tried, and fails, as before.
/// What a subtable reads before it looks the glyph up is read here as well.
/// </para>
/// <para>
/// The digests also keep the coverage indexes of the first coverage tables the subtables look glyphs up in
/// (<see cref="GetCoverage"/>).
/// </para>
/// <para>
/// <b>Bounds.</b> What the digests compute depends on the font alone, and is kept as long as they are: a font can point
/// thousands of lookups at one lookup of thousands of subtables, or thousands of subtables at coverage tables of every
/// glyph. The lookups at one offset share their digests, and so do the subtables of one large coverage table. The
/// entries of the tables they read are charged to a work in proportion with the size of the table, and what they keep
/// (the digests of the subtables and of the shared coverage tables, the pages of the coverage caches) to a memory: once
/// either is spent, a lookup gets the digest of every glyph, a subtable is tried at every glyph, and a glyph is looked
/// up in its coverage table, which gives the same glyphs as before at the cost of the lookups of the font. The offsets
/// read from the table are hashed with a random seed (<see cref="RandomizedEqualityComparer{T}"/>).
/// </para>
/// </remarks>
internal sealed class LookupDigests
{
    /// <summary>The memory the digests of the subtables and the coverage caches of a table keep, together.</summary>
    internal const long MaxMemory = 8 << 20;

    /// <summary>The work of the digests and of the coverage caches of a table, beyond <see cref="WorkPerByte"/>.</summary>
    internal const long MinimumWork = 1 << 20;

    /// <summary>The work of the digests and of the coverage caches per byte of the table: far more than an ordinary font needs.</summary>
    internal const int WorkPerByte = 16;

    // A coverage table of this number of entries or more is read once, whatever the number of subtables that refer to it.
    private const int MinSharedCoverage = 64;

    // The memory of the digest of a subtable of a lookup that has several: its digest and its bits in the sets of
    // SubtableDigests.
    private const int SubtableDigestSize = 48;

    // The memory of the digest of a large coverage table that the subtables share: the digest and its entry in the dictionary.
    private const int SharedCoverageSize = 48;

    // A power of 2.
    private const int RecentCoverageCount = 32;

    // The memory of the digest of a lookup, with where its subtables are kept.
    private const int LookupSize = 48;

    private const int SubstitutionContext = 5;
    private const int SubstitutionChainedContext = 6;
    private const int SubstitutionExtension = 7;
    private const int PositioningCursive = 3;
    private const int PositioningContext = 7;
    private const int PositioningChainedContext = 8;
    private const int PositioningExtension = 9;

    private readonly LayoutTable _table;
    private readonly ReadOnlyMemory<byte> _data;
    private readonly bool _isPositioning;
    private GlyphDigest[]? _digests;
    private SubtableDigests?[]? _subtableDigests;
    private bool[]? _isComputed;
    private bool[]? _isSimpleSubstitution;
    private Dictionary<int, CoverageCache>? _coverages;

    // The coverage caches used last, each one at a place that depends on its offset: a lookup looks a glyph up in the
    // coverage of each of its subtables, and the lookups of a run come back to the same ones.
    private readonly CoverageCache?[] _recentCoverages = new CoverageCache?[RecentCoverageCount];

    // The lookup computed first at each offset of the table, and the digests of the large coverage tables.
    private Dictionary<int, int>? _lookupsByOffset;
    private Dictionary<long, GlyphDigest>? _coverageDigests;
    private long _work;
    private long _memory;

    public LookupDigests(LayoutTable table, ReadOnlyMemory<byte> data, bool isPositioning)
    {
        _table = table;
        _data = data;
        _isPositioning = isPositioning;
        _work = MinimumWork + ((long)WorkPerByte * data.Length);
        _memory = MaxMemory;
    }

    /// <summary>Gets the work left to the digests and to the coverage caches.</summary>
    public long RemainingWork => _work;

    /// <summary>Gets the memory left to the digests of the subtables and to the coverage caches.</summary>
    public long RemainingMemory => _memory;

    /// <summary>Spends work on the entries of the table, when there is enough of it left.</summary>
    /// <returns><see langword="false"/> when the work is refused: what it computes is not computed.</returns>
    public bool TryCharge(long work)
    {
        if (work > _work)
            return false;

        _work -= work;
        return true;
    }

    /// <summary>Reserves memory for what the digests keep, when there is enough of it left.</summary>
    /// <returns><see langword="false"/> when the memory is refused: what it would keep is not kept.</returns>
    public bool TryReserve(long bytes)
    {
        if (bytes > _memory)
            return false;

        _memory -= bytes;
        return true;
    }

    /// <summary>Gets an estimate of the memory the digests and the coverage caches keep.</summary>
    public long RetainedMemory => MaxMemory - _memory + ((_digests?.Length ?? 0) * (long)LookupSize);

    /// <summary>Gets the digest of a lookup, which <see cref="LayoutTable.GetLookup"/> has read.</summary>
    /// <param name="index">The index of the lookup in the lookup list.</param>
    /// <param name="subtables">The digest of each subtable of the lookup, or <see langword="null"/> when the lookup has one subtable or cannot be read.</param>
    public GlyphDigest Get(int index, out SubtableDigests? subtables)
    {
        if (_digests is null)
        {
            var count = _table.GetLookupCount(_data.Span);
            _digests = new GlyphDigest[count];
            _subtableDigests = new SubtableDigests[count];
            _isComputed = new bool[count];
            _isSimpleSubstitution = new bool[count];
        }

        if ((uint)index >= (uint)_digests.Length)
        {
            subtables = null;
            return GlyphDigest.All;
        }

        if (!_isComputed![index])
        {
            // The lookups at one offset of the table are one lookup.
            var lookup = _table.GetLookup(_data.Span, index);
            _lookupsByOffset ??= new(RandomizedEqualityComparer<int>.Instance);
            if (_lookupsByOffset.TryGetValue(lookup.Offset, out var same))
            {
                _digests[index] = _digests[same];
                _subtableDigests![index] = _subtableDigests[same];
                _isSimpleSubstitution![index] = _isSimpleSubstitution[same];
            }
            else
            {
                _digests[index] = Compute(lookup, out _subtableDigests![index], out _isSimpleSubstitution![index]);
                _lookupsByOffset.Add(lookup.Offset, index);
            }

            _isComputed[index] = true;
        }

        subtables = _subtableDigests![index];
        return _digests[index];
    }

    /// <summary>
    /// Determines whether every subtable of a lookup whose digest <see cref="Get"/> gave is a substitution without
    /// context (GSUB lookup types 1 to 4, directly or through an extension): a pass of the lookup reads no glyph before
    /// the glyph it is at, and can write its glyphs to an output (<see cref="GlyphBuffer.BeginOutput"/>).
    /// </summary>
    public bool IsSimpleSubstitution(int index) => _isSimpleSubstitution is not null && (uint)index < (uint)_isSimpleSubstitution.Length && _isSimpleSubstitution[index];

    /// <summary>Gets the cache of the coverage indexes of a coverage table of the layout table.</summary>
    /// <param name="offset">The offset of the coverage table in the layout table.</param>
    /// <returns>The cache, or <see langword="null"/> when the memory of a new one is refused: the glyphs are looked up in the table.</returns>
    public CoverageCache? GetCoverage(int offset)
    {
        ref var recent = ref _recentCoverages[((offset >> 1) ^ (offset >> 8)) & (RecentCoverageCount - 1)];
        if (recent is { } found && found.Offset == offset)
            return found;

        _coverages ??= new(RandomizedEqualityComparer<int>.Instance);
        if (!_coverages.TryGetValue(offset, out var coverage))
        {
            if (!TryReserve(CoverageCache.Size))
                return null;

            coverage = new CoverageCache(this, offset);
            _coverages.Add(offset, coverage);
        }

        recent = coverage;
        return coverage;
    }

    private GlyphDigest Compute(in LayoutLookup lookup, out SubtableDigests? subtables, out bool isSimpleSubstitution)
    {
        var data = _data.Span;
        subtables = null;
        isSimpleSubstitution = false;
        if (!TryUInt16(data, lookup.Offset + 6L + ((long)lookup.SubtableCount * 2) - 2, out _) && lookup.SubtableCount > 0)
            return GlyphDigest.All;

        // A lookup whose subtables are refused the work is tried at every glyph; one whose digests of the subtables are
        // refused the memory tries each of its subtables.
        var isDigested = TryCharge(lookup.SubtableCount);
        var digest = isDigested ? default : GlyphDigest.All;
        var digests = isDigested && lookup.SubtableCount > 1 && TryReserve((long)lookup.SubtableCount * SubtableDigestSize) ? new GlyphDigest[lookup.SubtableCount] : null;
        isSimpleSubstitution = !_isPositioning;
        for (var i = 0; i < lookup.SubtableCount; i++)
        {
            if (!isDigested && !isSimpleSubstitution)
                break;

            var offset = LayoutTable.GetSubtable(data, lookup, i);
            isSimpleSubstitution = isSimpleSubstitution && IsSimpleSubstitution(data, lookup.Type, offset);
            if (!isDigested)
                continue;

            var subtable = default(GlyphDigest);
            if (!AddSubtable(data, lookup.Type, offset, ref subtable))
            {
                subtable = GlyphDigest.All;
            }

            if (digests is not null)
            {
                digests[i] = subtable;
            }

            digest.Add(subtable);
        }

        subtables = digests is null ? null : new SubtableDigests(digests);
        return digest;
    }

    /// <summary>
    /// Determines whether a substitution subtable is of a type 1 to 4, or an extension that applies nowhere (another
    /// format). A subtable whose extension header cannot be read is not one.
    /// </summary>
    private static bool IsSimpleSubstitution(ReadOnlySpan<byte> data, int type, long subtable)
    {
        if (type != SubstitutionExtension)
            return type is >= 1 and <= 4;

        if (!TryUInt16(data, subtable, out var format) || !TryUInt16(data, subtable + 2, out var extensionType))
            return false;

        return format != 1 || extensionType is >= 1 and <= 4;
    }

    /// <summary>Adds the glyphs a subtable may apply at.</summary>
    /// <returns><see langword="false"/> when the subtable cannot be read: it is tried at every glyph.</returns>
    private bool AddSubtable(ReadOnlySpan<byte> data, int type, long subtable, ref GlyphDigest digest)
    {
        var extension = _isPositioning ? PositioningExtension : SubstitutionExtension;
        var context = _isPositioning ? PositioningContext : SubstitutionContext;
        var chainedContext = _isPositioning ? PositioningChainedContext : SubstitutionChainedContext;
        if (type == extension)
        {
            // The subtable of another type at a 32-bit offset; a subtable of an unknown format or that refers to an
            // extension applies nowhere.
            if (!TryUInt16(data, subtable, out var extensionFormat) || !TryUInt16(data, subtable + 2, out var extensionType) || !TryUInt32(data, subtable + 4, out var offset))
                return false;

            if (extensionFormat != 1 || extensionType == extension)
                return true;

            if (offset > int.MaxValue || subtable + offset > int.MaxValue)
                return false;

            return AddSubtable(data, extensionType, subtable + offset, ref digest);
        }

        // The second field is the offset of the first coverage table, or a count in the third format of the contexts.
        if (!TryUInt16(data, subtable, out var format) || !TryUInt16(data, subtable + 2, out var field))
            return false;

        if (type == context || type == chainedContext)
        {
            switch (format)
            {
                case 1 or 2:
                    return AddCoverage(data, subtable + field, ref digest);

                case 3 when type == context:
                    // The number of glyphs of the sequence, the number of lookups, then the coverage table of each glyph.
                    if (field == 0)
                        return true;

                    return TryUInt16(data, subtable + 6, out var first) && AddCoverage(data, subtable + first, ref digest);

                case 3:
                    {
                        // The coverage tables of the glyphs before, then the number of glyphs of the sequence and their coverage tables.
                        var input = subtable + 4 + (field * 2L);
                        if (!TryUInt16(data, input, out var inputCount))
                            return false;

                        if (inputCount == 0)
                            return true;

                        return TryUInt16(data, input + 2, out var inputCoverage) && AddCoverage(data, subtable + inputCoverage, ref digest);
                    }

                default:
                    return true;
            }
        }

        if (_isPositioning ? type is < 1 or > 6 : type is < 1 or > 8)
            return true;

        // A cursive attachment of an unknown format applies nowhere; the other types look the glyph up whatever their format.
        if (_isPositioning && type == PositioningCursive && format != 1)
            return true;

        return AddCoverage(data, subtable + field, ref digest);
    }

    /// <summary>
    /// Adds the glyphs of a coverage table. Its entries are charged to the work of the digests, and a table that has
    /// many of them is read once; a table whose work is refused may contain every glyph.
    /// </summary>
    private bool AddCoverage(ReadOnlySpan<byte> data, long offset, ref GlyphDigest digest)
    {
        if (!TryUInt16(data, offset, out var format) || !TryUInt16(data, offset + 2, out var count))
            return false;

        // A table of another format covers no glyph.
        if (format is not (1 or 2))
            return true;

        if (!TryUInt16(data, offset + 4 + (count * (format == 1 ? 2L : 6L)) - 2, out _) && count > 0)
            return false;

        var isShared = count >= MinSharedCoverage;
        if (isShared && _coverageDigests is not null && _coverageDigests.TryGetValue(offset, out var known))
        {
            digest.Add(known);
            return true;
        }

        if (!TryCharge(count))
        {
            digest.Add(GlyphDigest.All);
            return true;
        }

        var coverage = default(GlyphDigest);
        if (format == 1)
        {
            for (var i = 0; i < count; i++)
            {
                var glyph = (data[(int)offset + 4 + (i * 2)] << 8) | data[(int)offset + 5 + (i * 2)];
                coverage.Add(glyph);
            }
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                var record = (int)offset + 4 + (i * 6);
                var start = (data[record] << 8) | data[record + 1];
                var end = (data[record + 2] << 8) | data[record + 3];
                coverage.AddRange(start, end);
            }
        }

        // The digest of a large coverage table is kept while the memory allows it; past that, the table is read again for each subtable that refers to it.
        if (isShared && TryReserve(SharedCoverageSize))
        {
            (_coverageDigests ??= new(RandomizedEqualityComparer<long>.Instance))[offset] = coverage;
        }

        digest.Add(coverage);
        return true;
    }

    private static bool TryUInt16(ReadOnlySpan<byte> data, long offset, out int value)
    {
        if (offset < 0 || offset > data.Length - 2)
        {
            value = 0;
            return false;
        }

        value = (data[(int)offset] << 8) | data[(int)offset + 1];
        return true;
    }

    private static bool TryUInt32(ReadOnlySpan<byte> data, long offset, out long value)
    {
        if (offset < 0 || offset > data.Length - 4)
        {
            value = 0;
            return false;
        }

        value = ((long)data[(int)offset] << 24) | ((long)data[(int)offset + 1] << 16) | ((long)data[(int)offset + 2] << 8) | data[(int)offset + 3];
        return true;
    }
}
