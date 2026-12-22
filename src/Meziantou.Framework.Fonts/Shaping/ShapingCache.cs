namespace Meziantou.Framework.Fonts;

/// <summary>
/// What shaping computes from a font alone, kept for the runs of a layout: the glyphs each lookup of its layout tables
/// may apply at, the plan of the runs of each font and settings, and the advances a variable font computes from the
/// outlines of its glyphs. A font keeps none of it; the caller keeps the cache as long as it wants, and uses it for one
/// shaping at a time.
/// </summary>
/// <remarks>
/// A cache is bounded, however many fonts it is used with: it keeps what it computed for the 512 faces (the instances
/// of a variable font are different faces) used last, or for fewer of them when that takes more than about 64 MiB. A
/// face that comes back after it was dropped is computed again. A cache refers to the faces it keeps, and so to the data
/// of their fonts: drop the cache to release them.
/// </remarks>
public sealed class ShapingCache
{
    /// <summary>The number of plans of a font a cache keeps once a layout is done: the settings of the runs of the next layouts are likely the same.</summary>
    internal const int MaxRetainedPlans = 64;

    /// <summary>
    /// The number of plans of a font a cache keeps during a layout: a caller that never trims the cache, or a layout whose
    /// runs have many different settings, starts again from no plan beyond it, so that finding a plan stays cheap.
    /// </summary>
    internal const int MaxPlans = 4 * MaxRetainedPlans;

    /// <summary>
    /// The memory of the plans of a font a cache keeps: a font can have plans of tens of thousands of lookups. An
    /// ordinary plan takes less than 1 MiB, even for a text of a great number of pairs of glyphs.
    /// </summary>
    internal const long MaxPlanMemory = 32 << 20;

    /// <summary>
    /// The number of faces a cache keeps. A page can use a font cut into a hundred files or more, in a few weights: the
    /// limit is beyond what its lines go through again and again.
    /// </summary>
    internal const int MaxFaces = 512;

    /// <summary>The memory of the faces a cache keeps, estimated; the face being shaped is kept whatever it takes. An ordinary font takes less than 256 KiB.</summary>
    internal const long MaxMemory = 64 << 20;

    private readonly Dictionary<FontFace, FaceEntry> _faces = [];

    // The face used last: only what is kept for it changes.
    private FaceEntry? _current;

    // The memory of the faces, as it was when each one was last replaced as the current one.
    private long _memory;
    private long _clock;
    private LayoutApplier? _applier;

    /// <summary>Gets the number of pairs of glyphs whose kerning a plan keeps; the tests lower it to go beyond it with a short text.</summary>
    internal int MaxKerningPairs { get; init; } = PairKerningCache.MaxPairs;

    /// <summary>Gets the number of faces kept.</summary>
    internal int FaceCount => _faces.Count;

    /// <summary>
    /// Prepares the cache to be kept after a layout: the applier is dropped (it refers to the glyphs of the layout), and
    /// so are the plans of a font shaped with too many different settings.
    /// </summary>
    public void Trim()
    {
        _applier = null;
        foreach (var entry in _faces.Values)
        {
            if (entry.Plans.Count > MaxRetainedPlans)
            {
                entry.Plans.Clear();
                UpdateMemory(entry);
            }
        }
    }

    /// <summary>Gets the applier of the lookups of a run, kept from a run to the next one.</summary>
    internal LayoutApplier GetApplier(GlyphBuffer buffer, FontFace face)
    {
        if (_applier is null)
        {
            _applier = new LayoutApplier(buffer, face);
        }
        else
        {
            _applier.Reset(buffer, face);
        }

        return _applier;
    }

    /// <summary>
    /// Gets the advance width of a glyph: kept for a font whose advances come from the outlines of its glyphs, where
    /// each one decodes the variations of the glyph.
    /// </summary>
    public int GetAdvanceWidth(FontFace face, int glyph)
    {
        if (!face.VariesAdvancesWithOutlines || (uint)glyph >= (uint)face.GlyphCount)
            return face.GetAdvanceWidth(glyph);

        var advances = GetEntry(face).Advances;
        if (!advances.TryGetValue(glyph, out var advance))
        {
            advance = face.GetAdvanceWidth(glyph);
            advances.Add(glyph, advance);
        }

        return advance;
    }

    /// <summary>Gets the plan of the runs of a font shaped with settings: a new one, not complete, for the first run.</summary>
    internal TextShaper.Plan GetPlan(FontFace face, UnicodeScript script, ReadOnlySpan<uint> languages, bool isRightToLeft, bool isVertical, ReadOnlySpan<ShapingFeature> features)
    {
        var entry = GetEntry(face);
        var plans = entry.Plans;
        foreach (var plan in plans)
        {
            if (plan.Matches(script, languages, isRightToLeft, isVertical, features))
                return plan;
        }

        if (plans.Count >= MaxPlans || entry.PlanMemory > MaxPlanMemory)
        {
            plans.Clear();
        }

        var created = new TextShaper.Plan { Script = script, Languages = languages.ToArray(), IsRightToLeft = isRightToLeft, IsVertical = isVertical, FeatureSettings = features.ToArray(), MaxKerningPairs = MaxKerningPairs };
        plans.Add(created);
        return created;
    }

    /// <summary>Gets the digests of the lookups of the GSUB or GPOS table of a font, which has the table.</summary>
    internal LookupDigests GetDigests(FontFace face, bool isPositioning)
    {
        var entry = GetEntry(face);
        return isPositioning
            ? entry.Positions ??= Create(face, isPositioning: true)
            : entry.Substitutions ??= Create(face, isPositioning: false);
    }

    /// <summary>Creates the digests of the lookups of the GSUB or GPOS table of a font, which has the table.</summary>
    internal static LookupDigests Create(FontFace face, bool isPositioning)
        => isPositioning ? new LookupDigests(face.Gpos!, face.GposData, isPositioning: true) : new LookupDigests(face.Gsub!, face.GsubData, isPositioning: false);

    /// <summary>Gets an estimate of the memory the plans of a face take.</summary>
    internal long GetPlanMemory(FontFace face) => _faces.TryGetValue(face, out var entry) ? entry.PlanMemory : 0;

    /// <summary>Gets what is kept for a face, which becomes the current one; the faces used the longest ago are dropped beyond the limits.</summary>
    private FaceEntry GetEntry(FontFace face)
    {
        if (_current is { } current)
        {
            if (ReferenceEquals(current.Face, face))
                return current;

            UpdateMemory(current);
        }

        if (!_faces.TryGetValue(face, out var entry))
        {
            entry = new FaceEntry(face);
            _faces.Add(face, entry);
        }

        entry.LastUse = ++_clock;
        _current = entry;
        while (_faces.Count > 1 && (_faces.Count > MaxFaces || _memory > MaxMemory))
        {
            RemoveOldest();
        }

        return entry;
    }

    /// <summary>Drops the face used the longest ago, which is not the current one when there are several.</summary>
    private void RemoveOldest()
    {
        FaceEntry? oldest = null;
        foreach (var entry in _faces.Values)
        {
            if (oldest is null || entry.LastUse < oldest.LastUse)
            {
                oldest = entry;
            }
        }

        _faces.Remove(oldest!.Face);
        _memory -= oldest.Memory;
    }

    private void UpdateMemory(FaceEntry entry)
    {
        _memory -= entry.Memory;
        entry.Memory = entry.RetainedMemory;
        _memory += entry.Memory;
    }

    /// <summary>What is kept for a face.</summary>
    private sealed class FaceEntry(FontFace face)
    {
        // The memory of the entry itself, and of an advance in its dictionary.
        private const int EntrySize = 512;
        private const int AdvanceSize = 24;

        public FontFace Face { get; } = face;

        public LookupDigests? Substitutions { get; set; }

        public LookupDigests? Positions { get; set; }

        public List<TextShaper.Plan> Plans { get; } = [];

        /// <summary>Gets the advances of the glyphs of a face that computes them from the outlines.</summary>
        public Dictionary<int, int> Advances { get; } = new(RandomizedEqualityComparer<int>.Instance);

        /// <summary>Gets or sets when the face was last used, as a number that increases.</summary>
        public long LastUse { get; set; }

        /// <summary>Gets or sets the memory the cache counts for the face.</summary>
        public long Memory { get; set; }

        /// <summary>Gets an estimate of the memory the plans take.</summary>
        public long PlanMemory
        {
            get
            {
                var memory = 0L;
                foreach (var plan in Plans)
                {
                    memory += plan.RetainedMemory;
                }

                return memory;
            }
        }

        /// <summary>Gets an estimate of the memory the entry takes.</summary>
        public long RetainedMemory
            => EntrySize + ((long)Advances.Count * AdvanceSize) + (Substitutions?.RetainedMemory ?? 0) + (Positions?.RetainedMemory ?? 0) + PlanMemory;
    }
}
