using System.Numerics;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Applies the lookups of a GSUB or GPOS table to a buffer of glyphs: OpenType specification, "GSUB - Glyph
/// Substitution Table", "GPOS - Glyph Positioning Table" and "OpenType Layout Common Table Formats".
/// </summary>
/// <remarks>
/// <para>
/// <b>What a lookup sees.</b> A lookup walks the glyphs it does not skip: its flag names classes of glyphs to ignore
/// (bases, ligatures, marks, or the marks outside an attachment class or a set of the GDEF table). The glyphs of
/// characters that have no visible form of their own (joiners, variation selectors, format characters) are seen
/// through when they are not what a sequence asks for, so that they do not come between the glyphs of a sequence;
/// the zero width non-joiner still keeps a ligature from forming, which is what it is for.
/// </para>
/// <para>
/// <b>Ligature components.</b> When glyphs become a ligature, the marks that followed each of them must later be
/// attached to the right part of the ligature: each ligature gets an identifier and a number of components, and each
/// mark the identifier of its ligature and the component it follows.
/// </para>
/// <para>
/// <b>Bounds.</b> A font is untrusted input. Every read is checked; the nesting of contextual lookups is limited; each
/// application is charged to the budget of the buffer, and the buffer refuses to grow beyond its limit.
/// </para>
/// </remarks>
internal sealed partial class LayoutApplier
{
    /// <summary>The deepest nesting of lookups applied by contextual lookups.</summary>
    private const int MaxNesting = 16;

    /// <summary>The longest input sequence of a ligature or of a contextual rule.</summary>
    private const int MaxSequenceLength = 64;

    private const int SubstitutionExtension = 7;
    private const int SubstitutionReverseChain = 8;
    private const int PositioningExtension = 9;

    private GlyphBuffer _buffer;
    private FontFace _face;
    private GdefTable? _gdef;
    private ReadOnlyMemory<byte> _gdefData;
    private bool _hasVariations;
    private LayoutTable? _table;
    private ReadOnlyMemory<byte> _data;
    private LookupDigests? _digests;

    // The coverage cache the last subtable looked a glyph up in.
    private CoverageCache? _coverage;
    private bool _isPositioning;
    private bool _isRightToLeft;

    // The run is a vertical line: a value record gives its vertical advance, and not its horizontal one
    private bool _isVertical;

    // The lookup being applied: its flag, its mark filtering set, the bits of the values of the features that enable it,
    // and the first bit of each of these values.
    private int _flag;
    private int _markSet;
    private uint _mask;
    private uint _firstBits;
    private ShaperFeatureFlags _featureFlags;
    private int _syllable;

    // A question about a sequence of glyphs, not the shaping of a text: the flags of the lookups are not applied and,
    // unless a rule may have no context, the context of the rules is not looked at.
    private bool _isQuery;
    private bool _ignoresContext;
    private int _nesting;

    // The positions of the glyphs of the sequence a rule or a ligature matches, one slice per level of nesting (a lookup a
    // rule applies has its own), kept from a glyph to the next: a stackalloc would clear them each time a subtable is
    // tried. The slices of the levels that are used are allocated, two to start with.
    private int[] _positions = [];

    // The glyphs of the buffer, or more, while the lookups of the applier are the only changes to them (see TrackGlyphs).
    private GlyphDigest _glyphs;
    private bool _tracksGlyphs;

    // The pass writes the glyphs it changes the number of to the output of the buffer (GlyphBuffer.BeginOutput): the
    // glyphs before the one the pass is at are no longer in GlyphBuffer.Info.
    private bool _isOutputting;

    // The lookup being applied is a substitution without context (LookupDigests.IsSimpleSubstitution): its pass changes
    // the number of glyphs in an output, unless the tests make it change them in place to compare the two ways.
    private bool _isSimplePass;

    // What the long searches of the lookup passed over, forward and backward.
    private readonly PassedOverGlyphs _passedOverForward = new();
    private readonly PassedOverGlyphs _passedOverBackward = new();

    // The glyphs the lookup marked unsafe to break (MarkUnsafeToBreak): a range from the start of the glyphs, empty when
    // its end is not after its start, and a range from their end, empty when its start is not larger than its end.
    private int _unsafeBeforeStart;
    private int _unsafeBeforeEnd;
    private int _unsafeAfterStart;
    private int _unsafeAfterEnd;

    // Whether the clusters do not decrease along the glyphs; null until a lookup needs to know it.
    private bool? _hasIncreasingClusters;

    public LayoutApplier(GlyphBuffer buffer, FontFace face)
    {
        _buffer = buffer;
        _face = face;
        _gdef = face.Gdef;
        _gdefData = face.GdefData;
        _hasVariations = face.Instance is not null && face.Gdef is { VariationStore: not 0 };
    }

    /// <summary>Makes the applier apply the lookups of another font to another buffer, as a new one would.</summary>
    public void Reset(GlyphBuffer buffer, FontFace face)
    {
        _buffer = buffer;
        _face = face;
        _gdef = face.Gdef;
        _gdefData = face.GdefData;
        _hasVariations = face.Instance is not null && face.Gdef is { VariationStore: not 0 };
        _table = null;
        _data = default;
        _digests = null;
        _coverage = null;
        _nesting = 0;
        _tracksGlyphs = false;
        ResetSearches();
    }

    /// <summary>Starts applying the lookups of a table.</summary>
    /// <param name="table">The table.</param>
    /// <param name="data">The data of the table.</param>
    /// <param name="isPositioning"><see langword="true"/> for a GPOS table, <see langword="false"/> for a GSUB table.</param>
    /// <param name="isRightToLeft"><see langword="true"/> when the run is laid out from right to left.</param>
    /// <param name="isVertical"><see langword="true"/> when the run is laid out from top to bottom.</param>
    /// <param name="digests">The glyphs each lookup of the table may apply at, or <see langword="null"/> to try each lookup at every glyph.</param>
    public void Begin(LayoutTable table, ReadOnlyMemory<byte> data, bool isPositioning, bool isRightToLeft, bool isVertical = false, LookupDigests? digests = null)
    {
        _table = table;
        _data = data;
        _digests = digests;
        _coverage = null;
        _isPositioning = isPositioning;
        _isRightToLeft = isRightToLeft;
        _isVertical = isVertical;
        _nesting = 0;
        _tracksGlyphs = false;
        ResetSearches();
    }

    /// <summary>
    /// Starts keeping a digest of the glyphs of the buffer, until <see cref="StopTrackingGlyphs"/>: a lookup whose digest
    /// has none of them is passed over, rather than tried at each glyph to find that it applies at none. In between, the
    /// glyphs must change only by the lookups of the applier (<see cref="ApplyLookup"/>), whose substitutions add their
    /// glyphs to the digest.
    /// </summary>
    public void TrackGlyphs()
    {
        _glyphs = default;
        foreach (ref readonly var info in _buffer.Info)
        {
            _glyphs.Add(info.Glyph);
        }

        _tracksGlyphs = true;
    }

    /// <summary>Stops keeping the digest of the glyphs of the buffer: something else than the lookups may change them.</summary>
    public void StopTrackingGlyphs() => _tracksGlyphs = false;

    /// <summary>
    /// Gives each glyph its class. The GDEF table has it; a font without glyph classes is given the obvious ones: the
    /// glyphs of nonspacing marks are marks, the others are bases.
    /// </summary>
    public void SetGlyphClasses()
    {
        var gdef = _gdefData.Span;
        foreach (ref var info in _buffer.Info)
        {
            if (_gdef is { HasGlyphClasses: true })
            {
                var classes = _gdef.GetGlyphClasses(gdef, info.Glyph);
                info.Props = (byte)classes;
                info.MarkAttachmentClass = (byte)(classes >> 8);
            }
            else
            {
                info.Props = (byte)(info.Category == UnicodeCategory.NonSpacingMark && (info.Flags & GlyphInfo.DefaultIgnorable) == 0 ? GlyphInfo.MarkGlyph : GlyphInfo.BaseGlyph);
            }
        }
    }

    /// <summary>Applies a lookup to every glyph it concerns.</summary>
    /// <param name="index">The index of the lookup in the lookup list.</param>
    /// <param name="mask">
    /// The bits of the mask of a glyph that hold the value of the feature of the lookup: the lookup applies at the glyphs
    /// where they are not zero.
    /// </param>
    /// <param name="flags">How the feature of the lookup treats the zero width joiners.</param>
    /// <param name="firstBits">The first bit of the value of each feature of the lookup, when it has several; 0 when the mask holds one value.</param>
    public void ApplyLookup(int index, uint mask, ShaperFeatureFlags flags = ShaperFeatureFlags.None, uint firstBits = 0)
    {
        _featureFlags = flags;
        ResetSearches();
        var data = _data.Span;
        var lookup = _table!.GetLookup(data, index);
        _flag = lookup.Flag;
        _markSet = lookup.MarkFilteringSet;
        _mask = mask;
        _firstBits = firstBits != 0 ? firstBits : mask & (0 - mask);
        _syllable = -1;
        if (lookup.SubtableCount == 0)
            return;

        _buffer.StartPass(lookup.SubtableCount);
        var isPerSyllable = flags.HasFlag(ShaperFeatureFlags.PerSyllable);

        // A glyph none of the first coverage tables of the subtables has is passed over: every subtable would look it
        // up and do nothing else. The checks of the glyph that can read the GDEF table come first, as they did.
        SubtableDigests? subtableDigests = null;
        var digest = _digests?.Get(index, out subtableDigests) ?? GlyphDigest.All;
        _isSimplePass = !_isPositioning && _digests is not null && _digests.IsSimpleSubstitution(index);

        var isReverse = !_isPositioning && GetEffectiveType(data, lookup) == SubstitutionReverseChain;

        // No glyph of the buffer is one the lookup may apply at. A lookup that reads the mark glyph sets of the GDEF table
        // to skip glyphs is still walked: a malformed set fails where it is read.
        if (_tracksGlyphs && !_glyphs.Intersects(digest) && ((_flag & LayoutLookup.UseMarkFilteringSet) == 0 || _gdef is null))
            return;

        if (isReverse)
        {
            // The one lookup type that goes from the end of the text to its start, one glyph at a time.
            for (var i = _buffer.Length - 1; i >= 0; i--)
            {
                ref var info = ref _buffer.Info[i];
                if ((info.Mask & mask) != 0 && !IsSkipped(info) && digest.MayContain(info.Glyph))
                {
                    var position = i;
                    _syllable = isPerSyllable ? info.Syllable : -1;
                    ApplySubtables(lookup, ref position, subtableDigests);
                }
            }

            return;
        }

        // A substitution without context reads no glyph before the one it is at: the glyphs it changes the number of are
        // written to an output, so that a pass does not move the rest of the glyphs at each ligature or sequence.
        if (_isSimplePass && _buffer.CanOutput)
        {
            _buffer.BeginOutput();
            _isOutputting = true;
            try
            {
                ApplyForward(lookup, mask, digest, subtableDigests, isPerSyllable);
            }
            finally
            {
                _isOutputting = false;
                _buffer.EndOutput();
            }

            return;
        }

        // The lookups the rules of a contextual lookup apply read the glyphs before and after the ones they change: the
        // glyphs stay where they are, but for a gap that follows the changes.
        if (!_isPositioning && !_isSimplePass)
        {
            _buffer.BeginGap();
            try
            {
                ApplyForward(lookup, mask, digest, subtableDigests, isPerSyllable);
            }
            finally
            {
                _buffer.EndGap();
            }

            return;
        }

        ApplyForward(lookup, mask, digest, subtableDigests, isPerSyllable);
    }

    /// <summary>Applies a lookup from the start of the glyphs to their end.</summary>
    private void ApplyForward(in LayoutLookup lookup, uint mask, GlyphDigest digest, SubtableDigests? subtableDigests, bool isPerSyllable)
    {
        // The glyphs are read again after each subtable that applies: it may have replaced, inserted or removed some.
        var current = 0;
        while (current < _buffer.Length)
        {
            // The glyphs from the current one, up to the gap of the pass when there is one after it.
            var glyphs = _buffer.GetGlyphsFrom(current);
            var next = 0;
            while (next < glyphs.Length)
            {
                ref readonly var info = ref glyphs[next];
                if ((info.Mask & mask) == 0 || IsSkipped(info) || !digest.MayContain(info.Glyph))
                {
                    next++;
                    continue;
                }

                _syllable = isPerSyllable ? info.Syllable : -1;
                var position = current + next;
                if (ApplySubtables(lookup, ref position, subtableDigests))
                {
                    next = position - current;
                    break;
                }

                next++;
            }

            current += next;
        }
    }

    /// <summary>
    /// Asks whether a substitution lookup would replace a sequence of glyphs as a whole: whether it has a rule whose
    /// input is exactly the sequence. The buffer of the applier is a scratch one: it receives the sequence.
    /// </summary>
    /// <param name="index">The index of the lookup in the lookup list.</param>
    /// <param name="glyphs">The glyphs.</param>
    /// <param name="withoutContext">
    /// <see langword="true"/> when only the rules that have no context count; <see langword="false"/> when a rule
    /// counts whatever its context is.
    /// </param>
    /// <param name="run">
    /// The run the question is asked for: the subtables tried, and the lookups the rules apply, are charged to its budget.
    /// </param>
    /// <exception cref="InvalidFontException">The font asks for more work than a text can need.</exception>
    public bool WouldSubstitute(int index, ReadOnlySpan<int> glyphs, bool withoutContext, GlyphBuffer run)
    {
        var data = _data.Span;
        var lookup = _table!.GetLookup(data, index);
        if (lookup.SubtableCount == 0 || glyphs.IsEmpty)
            return false;

        // The lookup does not start at the first glyph: it replaces no sequence that starts with it.
        SubtableDigests? subtableDigests = null;
        if (_digests is not null && !_digests.Get(index, out subtableDigests).MayContain(glyphs[0]))
            return false;

        // The text asks the question for each new letter, and a font can have as many subtables as it wants.
        run.Charge(lookup.SubtableCount);
        _tracksGlyphs = false;
        _buffer.Clear();
        _buffer.BorrowBudget(run);
        foreach (var glyph in glyphs)
        {
            _buffer.Add(0, 0);
            ref var info = ref _buffer.Info[^1];
            info.Glyph = glyph;
            info.Mask = uint.MaxValue;
        }

        _flag = 0;
        _markSet = 0;
        _mask = uint.MaxValue;
        _firstBits = 1;
        _syllable = -1;
        _featureFlags = ShaperFeatureFlags.None;
        _nesting = 0;
        _isSimplePass = false;
        _isQuery = true;
        _ignoresContext = !withoutContext;
        try
        {
            // The rule that applies at the first glyph must take every glyph of the sequence.
            var position = 0;
            return ApplySubtables(lookup, ref position, subtableDigests) && position >= _buffer.Length;
        }
        finally
        {
            _buffer.ReturnBudget(run);
            _isQuery = false;
            _ignoresContext = false;
        }
    }

    /// <summary>
    /// Gets the coverage index of a glyph in the first coverage table of a subtable: the one each subtable starts with,
    /// which the digests keep the indexes of.
    /// </summary>
    private int GetFirstCoverage(ReadOnlySpan<byte> data, int offset, int glyph)
    {
        if (_digests is null)
            return LayoutCommon.GetCoverage(data, offset, glyph);

        var coverage = _coverage;
        if (coverage is null || coverage.Offset != offset)
        {
            // A font can have more coverage tables than the digests keep.
            coverage = _digests.GetCoverage(offset);
            if (coverage is null)
                return LayoutCommon.GetCoverage(data, offset, glyph);

            _coverage = coverage;
        }

        return coverage.Get(data, glyph);
    }

    /// <summary>Tries the subtables of a lookup at a glyph, in order; the first one that applies ends the lookup there.</summary>
    /// <param name="lookup">The lookup.</param>
    /// <param name="index">The glyph; when a subtable applies, the glyph the lookup continues at.</param>
    /// <param name="digests">The glyphs each subtable may apply at, or <see langword="null"/> to try each one.</param>
    private bool ApplySubtables(in LayoutLookup lookup, ref int index, SubtableDigests? digests = null)
    {
        var data = _data.Span;

        // A subtable that does not cover the glyph would look it up and do nothing else.
        var glyph = digests is not null && (uint)index < (uint)_buffer.Length ? _buffer.Glyphs[index].Glyph : -1;
        if (glyph >= 0 && digests!.IsIndexed)
        {
            // The subtables whose digests may contain the glyph, in order, without testing the digest of each one.
            for (var word = 0; word < digests.WordCount; word++)
            {
                var candidates = digests.GetCandidates(word, glyph);
                while (candidates != 0)
                {
                    var i = (word << 6) + BitOperations.TrailingZeroCount(candidates);
                    candidates &= candidates - 1;
                    if (ApplySubtable(data, lookup, i, ref index))
                        return true;
                }
            }

            return false;
        }

        for (var i = 0; i < lookup.SubtableCount; i++)
        {
            if (glyph >= 0 && !digests!.MayContain(i, glyph))
                continue;

            if (ApplySubtable(data, lookup, i, ref index))
                return true;
        }

        return false;
    }

    private bool ApplySubtable(ReadOnlySpan<byte> data, in LayoutLookup lookup, int subtable, ref int index)
    {
        // A null offset is no subtable.
        var start = index;
        var offset = LayoutTable.GetSubtable(data, lookup, subtable);
        if (offset == lookup.Offset || !Apply(data, lookup.Type, offset, ref index))
            return false;

        // A lookup that applies always moves on, even when it changed nothing after its first glyph.
        index = Math.Max(index, _isPositioning ? start + 1 : start);
        return true;
    }

    private bool Apply(ReadOnlySpan<byte> data, int type, int subtable, ref int index)
    {
        if (_isPositioning)
        {
            return type switch
            {
                1 => ApplySinglePositioning(data, subtable, ref index),
                2 => ApplyPairPositioning(data, subtable, ref index),
                3 => ApplyCursiveAttachment(data, subtable, ref index),
                4 => ApplyMarkToBase(data, subtable, ref index),
                5 => ApplyMarkToLigature(data, subtable, ref index),
                6 => ApplyMarkToMark(data, subtable, ref index),
                7 => ApplyContext(data, subtable, ref index),
                8 => ApplyChainedContext(data, subtable, ref index),
                PositioningExtension => ApplyExtension(data, subtable, PositioningExtension, ref index),
                _ => false,
            };
        }

        return type switch
        {
            1 => ApplySingleSubstitution(data, subtable, ref index),
            2 => ApplyMultipleSubstitution(data, subtable, ref index),
            3 => ApplyAlternateSubstitution(data, subtable, ref index),
            4 => ApplyLigatureSubstitution(data, subtable, ref index),
            5 => ApplyContext(data, subtable, ref index),
            6 => ApplyChainedContext(data, subtable, ref index),
            SubstitutionExtension => ApplyExtension(data, subtable, SubstitutionExtension, ref index),
            SubstitutionReverseChain => ApplyReverseChainedSubstitution(data, subtable, ref index),
            _ => false,
        };
    }

    /// <summary>An extension subtable holds a subtable of another type at a 32-bit offset.</summary>
    private bool ApplyExtension(ReadOnlySpan<byte> data, int subtable, int extensionType, ref int index)
    {
        var type = FontBinary.UInt16(data, subtable + 2);
        if (FontBinary.UInt16(data, subtable) != 1 || type == extensionType)
            return false;

        var offset = FontBinary.Offset32(data, subtable + 4);
        return offset != 0 && Apply(data, type, FontBinary.AddOffset(subtable, offset), ref index);
    }

    /// <summary>Gets the type of the subtables of a lookup, through an extension.</summary>
    private int GetEffectiveType(ReadOnlySpan<byte> data, in LayoutLookup lookup)
    {
        var extension = _isPositioning ? PositioningExtension : SubstitutionExtension;
        return lookup.Type == extension ? FontBinary.UInt16(data, LayoutTable.GetSubtable(data, lookup, 0) + 2) : lookup.Type;
    }

    /// <summary>
    /// Gets the coverage index of a glyph in a coverage table at an offset from a subtable: a null offset is a table that
    /// covers no glyph.
    /// </summary>
    private static int GetCoverageAt(ReadOnlySpan<byte> data, int subtable, int offset, int glyph)
        => offset == 0 ? LayoutCommon.NotCovered : LayoutCommon.GetCoverage(data, subtable + offset, glyph);

    /// <summary>
    /// Gets the class of a glyph in a class definition at an offset from a subtable: a null offset is a definition without
    /// glyph, and every glyph has the class 0.
    /// </summary>
    private static int GetClassAt(ReadOnlySpan<byte> data, int subtable, int offset, int glyph)
        => offset == 0 ? 0 : LayoutCommon.GetClass(data, subtable + offset, glyph);

    /// <summary>Applies a lookup at one glyph, for a contextual lookup.</summary>
    /// <param name="lookupIndex">The index of the lookup in the lookup list.</param>
    /// <param name="position">
    /// The glyph, or the length of the buffer when a lookup the rule applied before removed the last glyph: there is then
    /// nothing to apply the lookup at.
    /// </param>
    private void ApplyNested(int lookupIndex, int position)
    {
        if (position >= _buffer.Length)
            return;

        if (_nesting == MaxNesting)
            throw FontErrors.Invalid("the lookups of a layout table are nested too deeply.");

        var data = _data.Span;
        var lookup = _table!.GetLookup(data, lookupIndex);

        // A lookup that goes backward cannot be applied in the middle of a forward pass.
        if (lookup.SubtableCount == 0 || (!_isPositioning && GetEffectiveType(data, lookup) == SubstitutionReverseChain))
            return;

        // A lookup a rule applies is work the text did not ask for: it is what the budget bounds. A lookup with a
        // great number of subtables costs more than one.
        _buffer.Charge(1 + (lookup.SubtableCount >> 6));
        SubtableDigests? subtableDigests = null;
        if (_digests is not null && !_digests.Get(lookupIndex, out subtableDigests).MayContain(_buffer.Glyphs[position].Glyph))
            return;

        var (flag, markSet) = (_flag, _markSet);
        _flag = lookup.Flag;
        _markSet = lookup.MarkFilteringSet;
        _nesting++;
        try
        {
            ApplySubtables(lookup, ref position, subtableDigests);
        }
        finally
        {
            _nesting--;
            _flag = flag;
            _markSet = markSet;
        }
    }

    /// <summary>Gets the storage of the positions of a sequence for the lookups of the current level of nesting.</summary>
    private Span<int> GetPositions()
    {
        var start = _nesting * MaxSequenceLength;
        if (start + MaxSequenceLength > _positions.Length)
        {
            // The slices of the outer levels stay in the array they were taken from, which they keep alive.
            _positions = new int[Math.Max(start + MaxSequenceLength, 2 * MaxSequenceLength)];
        }

        return _positions.AsSpan(start, MaxSequenceLength);
    }

    /// <summary>Determines whether the lookup being applied ignores a glyph.</summary>
    private bool IsSkipped(in GlyphInfo info) => IsSkipped(info, _flag);

    private bool IsSkipped(in GlyphInfo info, int flag)
    {
        if (_isQuery)
            return false;

        // The bits of the three classes are the bits of the flags that ignore them.
        if ((info.Props & flag & (LayoutLookup.IgnoreBaseGlyphs | LayoutLookup.IgnoreLigatures | LayoutLookup.IgnoreMarks)) != 0)
            return true;

        if (info.IsMark)
        {
            if ((flag & LayoutLookup.UseMarkFilteringSet) != 0)
                return _gdef is null || !_gdef.IsInMarkGlyphSet(_gdefData.Span, _markSet, info.Glyph);

            if ((flag & LayoutLookup.MarkAttachmentTypeMask) != 0)
                return (flag >> 8) != info.MarkAttachmentClass;
        }

        return false;
    }

    /// <summary>
    /// Determines whether a glyph that is not the one a sequence expects is passed over: the glyph of a character
    /// without visible form.
    /// </summary>
    /// <param name="info">The glyph.</param>
    /// <param name="isContext">
    /// <see langword="true"/> for the sequences of contextual lookups, which see through the zero width non-joiner;
    /// <see langword="false"/> for the components of a ligature, which it separates.
    /// </param>
    /// <remarks>
    /// The zero width joiner is passed over everywhere, unless the feature of the lookup is one in which it also
    /// separates glyphs (<see cref="ShaperFeatureFlags.ManualZeroWidthJoiner"/>): the ligatures of the scripts whose
    /// letters join, and the placement of marks. Positioning always sees through the zero width non-joiner.
    /// </remarks>
    private bool IsTransparent(in GlyphInfo info, bool isContext)
    {
        if (!info.IsIgnorable)
            return false;

        if ((info.Flags & GlyphInfo.ZeroWidthNonJoiner) != 0)
            return _isPositioning || (isContext && !_featureFlags.HasFlag(ShaperFeatureFlags.ManualZeroWidthNonJoiner));

        if ((info.Flags & GlyphInfo.ZeroWidthJoiner) != 0)
            return isContext || !_featureFlags.HasFlag(ShaperFeatureFlags.ManualZeroWidthJoiner);

        return _isPositioning || (info.Flags & GlyphInfo.Hidden) == 0;
    }

    /// <summary>Finds the next glyph the lookup does not skip, or the length of the buffer.</summary>
    private int NextGlyph(int index)
    {
        var info = _buffer.Info;
        var start = index;
        for (index++; index < info.Length && (IsSkipped(info[index]) || IsTransparent(info[index], isContext: false)); index++)
        {
            if (index - start == PassedOverGlyphs.LongSearch)
                return NextFarGlyph(start, index);
        }

        return Math.Min(index, info.Length);
    }

    /// <summary>Goes on with a <see cref="NextGlyph"/> that passed over many glyphs, the last one at an index.</summary>
    private int NextFarGlyph(int start, int index)
    {
        var info = _buffer.Info;
        var search = new PassedOverGlyphs.Search(Value: 0, ValuesBase: 0, Kind: null, IsContext: false, _flag, _markSet, Syllable: -1);
        var checkpoint = index;
        do
        {
            if (index >= checkpoint)
            {
                _ = SkipForward(search, ref index, ref checkpoint);
            }

            index++;
        }
        while (index < info.Length && (IsSkipped(info[index]) || IsTransparent(info[index], isContext: false)));

        RememberForward(search, start, index);
        return index;
    }

    /// <summary>Finds the previous glyph a flag does not skip, or -1.</summary>
    private int PreviousGlyph(int index, int flag)
    {
        var info = _buffer.Info;
        var start = index;
        for (index--; index >= 0 && (IsSkipped(info[index], flag) || IsTransparent(info[index], isContext: false)); index--)
        {
            if (start - index == PassedOverGlyphs.LongSearch)
                return PreviousFarGlyph(start, index, flag);
        }

        return index;
    }

    /// <summary>Goes on with a <see cref="PreviousGlyph"/> that passed over many glyphs, the last one at an index.</summary>
    private int PreviousFarGlyph(int start, int index, int flag)
    {
        var info = _buffer.Info;
        var search = new PassedOverGlyphs.Search(Value: 0, ValuesBase: 0, Kind: null, IsContext: false, flag, _markSet, Syllable: -1);
        var checkpoint = index;
        do
        {
            if (index <= checkpoint)
            {
                _ = SkipBackward(search, ref index, ref checkpoint);
            }

            index--;
        }
        while (index >= 0 && (IsSkipped(info[index], flag) || IsTransparent(info[index], isContext: false)));

        RememberBackward(search, start, index);
        return index;
    }

    /// <summary>
    /// Moves a search that passed over many glyphs to the last glyph another search of the lookup passed over
    /// (<see cref="PassedOverGlyphs"/>), when it came to one of them.
    /// </summary>
    /// <param name="search">What is looked for.</param>
    /// <param name="index">The last glyph passed over.</param>
    /// <param name="checkpoint">The glyph to call the method again at.</param>
    /// <returns>The number of glyphs that were not read.</returns>
    private int SkipForward(in PassedOverGlyphs.Search search, ref int index, ref int checkpoint)
    {
        checkpoint = int.MaxValue;
        if (_isQuery || _buffer.ReadsEveryGlyph)
            return 0;

        var length = _buffer.Length;
        if (!_passedOverForward.TryGetStop(search, length - index, out var stop))
        {
            if (stop >= 0)
            {
                checkpoint = length - stop;
            }

            return 0;
        }

        var skipped = length - stop - 1 - index;
        index += skipped;
        return skipped;
    }

    /// <summary>Does what <see cref="SkipForward"/> does for a search that goes backward.</summary>
    private int SkipBackward(in PassedOverGlyphs.Search search, ref int index, ref int checkpoint)
    {
        checkpoint = int.MinValue;
        if (_isQuery || _buffer.ReadsEveryGlyph)
            return 0;

        if (!_passedOverBackward.TryGetStop(search, index, out var stop))
        {
            if (stop >= 0)
            {
                checkpoint = stop;
            }

            return 0;
        }

        var skipped = index - stop - 1;
        index -= skipped;
        return skipped;
    }

    /// <summary>Remembers a search that went from a glyph to another one (or to the end), when it passed over many glyphs.</summary>
    private void RememberForward(in PassedOverGlyphs.Search search, int start, int stop)
    {
        if (stop - start > PassedOverGlyphs.LongSearch && !_isQuery)
        {
            _passedOverForward.Add(search, _buffer.Length - start, _buffer.Length - stop);
        }
    }

    /// <summary>Remembers a search that went back from a glyph to another one (or to the start), when it passed over many glyphs.</summary>
    private void RememberBackward(in PassedOverGlyphs.Search search, int start, int stop)
    {
        if (start - stop > PassedOverGlyphs.LongSearch && !_isQuery)
        {
            _passedOverBackward.Add(search, start, stop);
        }
    }

    /// <summary>Forgets what the lookup remembers of the glyphs from a glyph to the next one: another lookup is applied.</summary>
    private void ResetSearches()
    {
        ResetMarkSearch();
        _passedOverForward.Clear();
        _passedOverBackward.Clear();
        _hasIncreasingClusters = null;
        _unsafeBeforeEnd = 0;
        _unsafeAfterStart = 0;
    }

    /// <summary>
    /// Tells that a substitution changed glyphs: what the searches of the lookup passed over is no longer known there.
    /// </summary>
    /// <param name="first">The first glyph that changed: the glyphs before it are where they were.</param>
    /// <param name="last">
    /// The last glyph that changed, once the number of glyphs did: the glyphs after it are the ones that were after the
    /// glyphs the substitution replaced. It is the glyph before <paramref name="first"/> when the substitution left none.
    /// </param>
    private void OnGlyphsChanged(int first, int last)
    {
        _passedOverForward.Change(_buffer.Length - last);
        _passedOverBackward.Change(first);
    }

    /// <summary>Tells that the number of glyphs changed, in the pass of a contextual lookup (<see cref="OnGlyphsChanged"/>).</summary>
    private void OnGlyphsMoved(int first, int last)
    {
        // The ranges of glyphs that are marked unsafe to break: what is left of each one is on its side of the change.
        _unsafeBeforeEnd = Math.Min(_unsafeBeforeEnd, first);
        _unsafeAfterStart = Math.Min(_unsafeAfterStart, _buffer.Length - last - 1);
        OnGlyphsChanged(first, last);
    }

    /// <summary>
    /// Marks the glyphs a rule saw as unsafe to break, as <see cref="GlyphBuffer.MarkUnsafeToBreak"/> does: the glyphs of a
    /// long range that the rules before it marked are not read again, so that a lookup whose rules see far over the glyphs
    /// they pass over costs one walk over them.
    /// </summary>
    /// <remarks>
    /// The clusters do not decrease along the glyphs: the glyphs to mark are the last ones of the range, those after the
    /// cluster of its first glyph. The glyphs that are known to be marked are two ranges, one that ends about where the
    /// lookup is at, and that the rules that see the glyphs before extend, and one that starts there. The lookup changes the
    /// number of glyphs between the two: the first one is kept from the start of the glyphs, the second one from their end.
    /// </remarks>
    private void MarkUnsafeToBreak(int start, int end)
    {
        const int LongRange = 32;
        if (end - start <= LongRange || _buffer.ReadsEveryGlyph)
        {
            _buffer.MarkUnsafeToBreak(start, end);
            return;
        }

        // No substitution makes the clusters decrease when they do not: they are read once.
        var info = _buffer.Glyphs;
        if (_hasIncreasingClusters is null)
        {
            _hasIncreasingClusters = true;
            for (var i = 1; i < info.Length; i++)
            {
                if (info[i].Cluster < info[i - 1].Cluster)
                {
                    _hasIncreasingClusters = false;
                    break;
                }
            }
        }

        if (_hasIncreasingClusters == false)
        {
            _buffer.ChargeComparisons(0, passedOver: end - start);
            _buffer.MarkUnsafeToBreak(start, end);
            return;
        }

        var length = info.Length;
        var (beforeStart, beforeEnd) = (_unsafeBeforeStart, _unsafeBeforeEnd);
        var (afterStart, afterEnd) = (length - _unsafeAfterStart, length - _unsafeAfterEnd);
        var cluster = info[start].Cluster;
        var read = 0;
        var index = end - 1;
        while (index > start && info[index].Cluster != cluster)
        {
            read++;
            if (index >= beforeStart && index < beforeEnd)
            {
                index = beforeStart - 1;
            }
            else if (index >= afterStart && index < afterEnd)
            {
                index = afterStart - 1;
            }
            else
            {
                info[index].Flags |= GlyphInfo.UnsafeToBreak;
                index--;
            }
        }

        _buffer.ChargeComparisons(0, passedOver: read);

        // The glyphs from there to the end of the range are marked: they extend the ranges they touch, and replace a range
        // they do not touch when they are more.
        var first = Math.Max(index + 1, 0);
        if (first <= beforeEnd && beforeStart <= end && beforeEnd > beforeStart)
        {
            (beforeStart, beforeEnd) = (Math.Min(first, beforeStart), Math.Max(end, beforeEnd));
        }
        else if (end - first > beforeEnd - beforeStart)
        {
            (beforeStart, beforeEnd) = (first, end);
        }

        if (first <= afterEnd && afterStart <= end && afterEnd > afterStart)
        {
            (afterStart, afterEnd) = (Math.Min(first, afterStart), Math.Max(end, afterEnd));
        }
        else if (end - first > afterEnd - afterStart)
        {
            (afterStart, afterEnd) = (first, end);
        }

        (_unsafeBeforeStart, _unsafeBeforeEnd) = (beforeStart, beforeEnd);
        (_unsafeAfterStart, _unsafeAfterEnd) = (length - afterStart, length - afterEnd);
    }

    /// <summary>
    /// Sets the glyph of an entry after a substitution, and its class: the one of the GDEF table, or the one the
    /// substitution implies for a font without glyph classes.
    /// </summary>
    private void SetGlyph(ref GlyphInfo info, int glyph, int history, int impliedClass)
    {
        info.Glyph = glyph;
        _glyphs.Add(glyph);
        info.Flags |= GlyphInfo.Substituted;
        var kept = (info.Props & (GlyphInfo.Ligated | GlyphInfo.Multiplied | GlyphInfo.LigatureWithComponents)) | history;

        // A glyph that was one of several and is now a ligature is a ligature: what it was before is forgotten.
        if ((history & GlyphInfo.Ligated) != 0)
        {
            kept &= ~GlyphInfo.Multiplied;
        }

        if (_gdef is { HasGlyphClasses: true })
        {
            var classes = _gdef.GetGlyphClasses(_gdefData.Span, glyph);
            info.Props = (byte)(kept | (byte)classes);
            info.MarkAttachmentClass = (byte)(classes >> 8);
        }
        else
        {
            info.Props = (byte)(kept | (impliedClass != 0 ? impliedClass : info.Props & GlyphInfo.ClassMask));
        }
    }
}
