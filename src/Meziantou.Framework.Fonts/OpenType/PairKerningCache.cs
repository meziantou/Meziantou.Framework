using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// The kerning of the pairs of glyphs of a plan: the positioning lookups that only adjust the first glyph of pairs (the
/// usual kerning of a font) are applied to the pairs of glyphs from a cache, filled by applying them to each pair alone;
/// the other lookups of the plan are applied as usual, in the order of the plan.
/// </summary>
/// <remarks>
/// <para>
/// A pair positioning lookup tries each glyph with the glyph that follows it, and moves on to that glyph when it adjusts
/// the first glyph only (value format 2 is empty): every pair of consecutive glyphs is tried once, whatever the other
/// pairs gave. In a run without marks and without characters that have no visible form, no glyph is skipped either
/// (the lookups that skip bases or ligatures are not cached), so the adjustment of a pair depends on its two glyphs
/// alone. Such lookups add their values to the positions and read none, so consecutive ones add up, and applying them
/// from the cache between the other lookups gives the same positions.
/// </para>
/// <para>
/// The pairs come from the text and the lookups from the font, which are both untrusted. The cache keeps a limited
/// number of pairs, whatever the groups they belong to, and a plan of many groups has no cache: a pair would be looked
/// up in each of them. The place of a pair depends on a random number, so that a text cannot be written to put its
/// pairs at the same place. A pair that is not kept costs more than applying the lookups to it: once the cache is full,
/// the glyphs where most pairs are not kept (a long text of ideographs) get the lookups themselves, a part at a time.
/// </para>
/// <para>A cache belongs to a plan, which is used by one shaping at a time.</para>
/// </remarks>
internal sealed class PairKerningCache
{
    private const int PositioningPair = 2;
    private const int PositioningExtension = 9;

    /// <summary>The pairs kept by the groups of a plan, together; a text with more distinct pairs computes the others each time.</summary>
    internal const int MaxPairs = 16384;

    /// <summary>The groups of lookups of a plan that has a cache. The plans of ordinary fonts have one.</summary>
    internal const int MaxGroups = 4;

    private const int MinCapacity = 256;

    // Once the cache is full, the pairs that get the lookups themselves after this number of pairs, and most of the
    // pairs, were not kept.
    private const int ComputedPairs = 16;
    private const int UncachedPairs = 255;

    // The memory of the scratch buffer, of UncachedPairs pairs at most, and of an entry.
    private const int ScratchSize = 24 << 10;
    private const int EntrySize = 24;

    // A random odd number: the high bits of its product with a pair are where the pair is.
    private static readonly uint Multiplier = (uint)HashCode.Combine(0) | 1;

    private readonly Step[] _steps;
    private readonly int _maxPairs;
    private readonly GlyphBuffer _scratch = new(FontResourceLimits.Default);
    private LayoutApplier? _applier;
    private int _pairCount;

    private PairKerningCache(Step[] steps, int maxPairs)
    {
        _steps = steps;
        _maxPairs = maxPairs;
    }

    /// <summary>Gets the number of pairs kept.</summary>
    public int PairCount => _pairCount;

    /// <summary>Gets an estimate of the memory the cache keeps.</summary>
    public long RetainedMemory
    {
        get
        {
            var memory = (long)ScratchSize;
            foreach (var step in _steps)
            {
                memory += (step.Pairs?.Entries.Length ?? 0) * (long)EntrySize;
            }

            return memory;
        }
    }

    /// <summary>
    /// Creates the cache of the positioning lookups of a plan, or returns <see langword="null"/> when none of them is a
    /// pair adjustment of the first glyph, or when they are not in a few groups.
    /// </summary>
    /// <param name="face">The font.</param>
    /// <param name="lookups">The positioning lookups of the plan, in the order they are applied.</param>
    /// <param name="isVertical">Whether the runs of the plan are vertical.</param>
    /// <param name="maxPairs">The number of pairs to keep.</param>
    public static PairKerningCache? TryCreate(FontFace face, List<TextShaper.PlannedLookup> lookups, bool isVertical, int maxPairs = MaxPairs)
    {
        if (isVertical || lookups.Count == 0 || face.Gpos is not { } table)
            return null;

        var data = face.GposData.Span;
        var steps = new List<Step>();
        var groupCount = 0;
        var subtableCount = 0;
        try
        {
            foreach (var planned in lookups)
            {
                // The lookups of a run that have more subtables fail when they are applied.
                var lookup = table.GetLookup(data, planned.Index);
                subtableCount += lookup.SubtableCount;
                if (subtableCount > GlyphBuffer.MaxSubtablesPerRun)
                    return null;

                if (!IsPairKerning(data, lookup))
                {
                    steps.Add(new Step(planned, Pairs: null));
                    continue;
                }

                if (steps.Count == 0 || steps[^1].Pairs is not { } group)
                {
                    groupCount++;
                    if (groupCount > MaxGroups)
                        return null;

                    group = new PairGroup();
                    steps.Add(new Step(planned, group));
                }

                group.Lookups.Add(planned);
                group.SubtableCount += lookup.SubtableCount;
            }
        }
        catch (InvalidFontException)
        {
            // The lookups are applied one by one, which reports the malformed table.
            return null;
        }

        return groupCount > 0 ? new PairKerningCache([.. steps], maxPairs) : null;
    }

    /// <summary>
    /// Applies the positioning lookups of the plan to a run without marks nor characters without visible form, the
    /// pair adjustments from the cache.
    /// </summary>
    /// <param name="buffer">The glyphs of the run.</param>
    /// <param name="face">The font.</param>
    /// <param name="applier">The applier of the run, which <see cref="LayoutApplier.Begin"/> started on the positioning table.</param>
    /// <param name="digests">The digests of the positioning table.</param>
    /// <param name="isRightToLeft">Whether the run is laid out from right to left.</param>
    /// <returns><see langword="false"/> when the run has such glyphs, or a glyph a cached lookup does not apply at: nothing was applied.</returns>
    /// <exception cref="InvalidFontException">The lookups of the run have more subtables than a font can need, whether the cache applies them or not.</exception>
    public bool TryApply(GlyphBuffer buffer, FontFace face, LayoutApplier applier, LookupDigests? digests, bool isRightToLeft)
    {
        var info = buffer.Info;
        var masks = uint.MaxValue;
        foreach (ref readonly var glyph in info)
        {
            if (glyph.IsMark || glyph.IsIgnorable)
                return false;

            masks &= glyph.Mask;
        }

        foreach (var step in _steps)
        {
            if (step.Pairs is { } group)
            {
                foreach (var lookup in group.Lookups)
                {
                    if ((lookup.Mask & masks) == 0)
                        return false;
                }
            }
        }

        foreach (var step in _steps)
        {
            if (step.Pairs is { } group)
            {
                ApplyPairs(group, buffer, face, digests, isRightToLeft);
            }
            else
            {
                applier.ApplyLookup(step.Lookup.Index, step.Lookup.Mask, step.Lookup.Flags & ~ShaperFeatureFlags.PerSyllable);
            }
        }

        return true;
    }

    private static bool IsPairKerning(ReadOnlySpan<byte> data, in LayoutLookup lookup)
    {
        if (lookup.SubtableCount == 0 || (lookup.Flag & (LayoutLookup.IgnoreBaseGlyphs | LayoutLookup.IgnoreLigatures)) != 0)
            return false;

        for (var i = 0; i < lookup.SubtableCount; i++)
        {
            var subtable = LayoutTable.GetSubtable(data, lookup, i);
            var type = lookup.Type;
            if (type == PositioningExtension)
            {
                if (FontBinary.UInt16(data, subtable) != 1)
                    return false;

                type = FontBinary.UInt16(data, subtable + 2);
                subtable = FontBinary.AddOffset(subtable, FontBinary.Offset32(data, subtable + 4));
            }

            // The format, the coverage, then the value formats of the first and of the second glyph.
            if (type != PositioningPair || FontBinary.UInt16(data, subtable) is not (1 or 2) || FontBinary.UInt16(data, subtable + 6) != 0)
                return false;
        }

        return true;
    }

    private void ApplyPairs(PairGroup group, GlyphBuffer buffer, FontFace face, LookupDigests? digests, bool isRightToLeft)
    {
        // The pass of each lookup is counted as it is without the cache.
        buffer.StartPass(group.SubtableCount);

        // The lookups do nothing at a glyph none of them has as a first glyph.
        var digest = GetDigest(group, digests);
        var info = buffer.Info;
        var positions = buffer.Positions;
        var start = 0;
        var computed = 0;
        for (var i = 0; i + 1 < info.Length; i++)
        {
            var first = info[i].Glyph;
            if (!digest.MayContain(first))
                continue;

            var key = ((uint)first << 16) | (uint)info[i + 1].Glyph;
            ref var entry = ref Find(group.Entries, key);
            if (entry.IsSet)
            {
                if (entry.Moves)
                {
                    Move(ref positions[i], entry.Adjustment);
                    buffer.MarkUnsafeToBreak(i, i + 2);
                }

                continue;
            }

            if (_pairCount >= _maxPairs && ++computed > ComputedPairs && computed > (i - start) >> 1)
            {
                var end = Math.Min(i + UncachedPairs, info.Length - 1);
                ApplyToCopy(group, buffer, i, end, face, digests, isRightToLeft);
                i = end - 1;
                start = end;
                computed = 0;
                continue;
            }

            var pair = Compute(group, face, digests, key, isRightToLeft);
            if (pair.Moves)
            {
                Move(ref positions[i], pair.Adjustment);
                buffer.MarkUnsafeToBreak(i, i + 2);
            }

            Add(group, pair);
        }
    }

    private static void Move(ref GlyphPosition position, in Adjustment adjustment)
    {
        position.XAdvance += adjustment.XAdvance;
        position.YAdvance += adjustment.YAdvance;
        position.XOffset += adjustment.XOffset;
        position.YOffset += adjustment.YOffset;
    }

    /// <summary>Gets the glyphs the lookups of a group may apply at.</summary>
    private static GlyphDigest GetDigest(PairGroup group, LookupDigests? digests)
    {
        if (digests is null)
            return GlyphDigest.All;

        if (group.Digest is not { } digest)
        {
            digest = default;
            foreach (var lookup in group.Lookups)
            {
                digest.Add(digests.Get(lookup.Index, out _));
            }

            group.Digest = digest;
        }

        return digest;
    }

    /// <summary>Applies the lookups of a group to a pair of glyphs alone: the adjustment of the first one, and whether a lookup moved the pair.</summary>
    private Entry Compute(PairGroup group, FontFace face, LookupDigests? digests, uint key, bool isRightToLeft)
    {
        _scratch.Clear();
        _scratch.Add((int)(key >> 16), 0);
        _scratch.Add((int)(key & 0xFFFF), 1);
        ApplyToScratch(group, face, digests, isRightToLeft);
        ref readonly var position = ref _scratch.Positions[0];
        return new Entry
        {
            Key = key,
            IsSet = true,
            Moves = _scratch.Info[1].IsUnsafeToBreak,
            Adjustment = new Adjustment { XAdvance = position.XAdvance, YAdvance = position.YAdvance, XOffset = position.XOffset, YOffset = position.YOffset },
        };
    }

    /// <summary>Applies the lookups of a group to the pairs that start at the glyphs of a range, without keeping what they do.</summary>
    /// <param name="group">The group.</param>
    /// <param name="buffer">The glyphs of the run.</param>
    /// <param name="start">The first glyph of the first pair.</param>
    /// <param name="end">The second glyph of the last pair.</param>
    /// <param name="face">The font.</param>
    /// <param name="digests">The digests of the positioning table.</param>
    /// <param name="isRightToLeft">Whether the run is laid out from right to left.</param>
    private void ApplyToCopy(PairGroup group, GlyphBuffer buffer, int start, int end, FontFace face, LookupDigests? digests, bool isRightToLeft)
    {
        _scratch.Clear();
        var info = buffer.Info;
        for (var i = start; i <= end; i++)
        {
            _scratch.Add(info[i].Glyph, i - start);
        }

        ApplyToScratch(group, face, digests, isRightToLeft);

        // A lookup that moves a pair marks its second glyph, whose cluster is after the one of the first glyph.
        var copy = _scratch.Info;
        for (var i = start; i < end; i++)
        {
            if (copy[i + 1 - start].IsUnsafeToBreak)
            {
                ref readonly var position = ref _scratch.Positions[i - start];
                Move(ref buffer.Positions[i], new Adjustment { XAdvance = position.XAdvance, YAdvance = position.YAdvance, XOffset = position.XOffset, YOffset = position.YOffset });
                buffer.MarkUnsafeToBreak(i, i + 2);
            }
        }
    }

    /// <summary>Applies the lookups of a group to the glyphs of the scratch buffer, from positions that are all 0.</summary>
    private void ApplyToScratch(PairGroup group, FontFace face, LookupDigests? digests, bool isRightToLeft)
    {
        foreach (ref var glyph in _scratch.Info)
        {
            glyph.Mask = uint.MaxValue;
        }

        _scratch.StartShaping();
        _scratch.CreatePositions();
        if (_applier is null)
        {
            _applier = new LayoutApplier(_scratch, face);
        }
        else
        {
            _applier.Reset(_scratch, face);
        }

        _applier.SetGlyphClasses();
        _applier.Begin(face.Gpos!, face.GposData, isPositioning: true, isRightToLeft, isVertical: false, digests);
        foreach (var lookup in group.Lookups)
        {
            _applier.ApplyLookup(lookup.Index, uint.MaxValue, lookup.Flags & ~ShaperFeatureFlags.PerSyllable);
        }
    }

    /// <summary>Finds the entry of a pair, or the free one where it goes: the entries of a group are never full.</summary>
    private static ref Entry Find(Entry[] entries, uint key)
    {
        var mask = entries.Length - 1;
        var index = (int)((key * Multiplier) >> (32 - BitOperations.Log2((uint)entries.Length)));
        while (entries[index].IsSet && entries[index].Key != key)
        {
            index = (index + 1) & mask;
        }

        return ref entries[index];
    }

    /// <summary>Keeps a pair that a group does not have, while the plan has less pairs than the limit.</summary>
    private void Add(PairGroup group, in Entry pair)
    {
        if (_pairCount >= _maxPairs)
            return;

        // At most half of the entries are used, so that a pair is found near its place.
        if (group.Count >= group.Entries.Length >> 1)
        {
            var entries = new Entry[group.Entries.Length * 2];
            foreach (ref readonly var entry in group.Entries.AsSpan())
            {
                if (entry.IsSet)
                {
                    Find(entries, entry.Key) = entry;
                }
            }

            group.Entries = entries;
        }

        _pairCount++;
        group.Count++;
        Find(group.Entries, pair.Key) = pair;
    }

    /// <summary>A lookup of the plan applied as usual, or a group of consecutive pair kerning lookups applied from the cache.</summary>
    private sealed record Step(TextShaper.PlannedLookup Lookup, PairGroup? Pairs);

    private sealed class PairGroup
    {
        public List<TextShaper.PlannedLookup> Lookups { get; } = [];

        /// <summary>Gets or sets the number of subtables of the lookups, together.</summary>
        public int SubtableCount { get; set; }

        /// <summary>Gets or sets the glyphs the lookups may apply at, once they are read.</summary>
        public GlyphDigest? Digest { get; set; }

        /// <summary>Gets or sets the pairs kept: a hash table with open addressing, whose length is a power of 2.</summary>
        public Entry[] Entries { get; set; } = new Entry[MinCapacity];

        /// <summary>Gets or sets the number of pairs kept.</summary>
        public int Count { get; set; }
    }

    /// <summary>What the lookups of a group do to a pair of glyphs.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        public uint Key;
        public bool IsSet;

        /// <summary>Whether a lookup moved the pair.</summary>
        public bool Moves;
        public Adjustment Adjustment;
    }

    /// <summary>What is added to the position of the first glyph of a pair.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Adjustment
    {
        public int XAdvance;
        public int YAdvance;
        public int XOffset;
        public int YOffset;
    }
}
