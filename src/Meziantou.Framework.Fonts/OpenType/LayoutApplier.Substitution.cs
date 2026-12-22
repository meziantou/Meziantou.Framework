using System.Numerics;

namespace Meziantou.Framework.Fonts;

/// <content>The substitution lookups: OpenType specification, "GSUB - Glyph Substitution Table", lookup types 1 to 4 and 8.</content>
internal sealed partial class LayoutApplier
{
    /// <summary>Type 1: one glyph becomes another glyph.</summary>
    private bool ApplySingleSubstitution(ReadOnlySpan<byte> data, int subtable, ref int index)
    {
        ref var info = ref _buffer.Glyphs[index];
        var coverage = GetFirstCoverage(data, subtable + FontBinary.UInt16(data, subtable + 2), info.Glyph);
        if (coverage < 0)
            return false;

        int glyph;
        switch (FontBinary.UInt16(data, subtable))
        {
            // The same difference for every glyph, modulo 65536.
            case 1:
                glyph = (info.Glyph + FontBinary.Int16(data, subtable + 4)) & 0xFFFF;
                break;

            // One glyph per covered glyph.
            case 2:
                if (coverage >= FontBinary.UInt16(data, subtable + 4))
                    return false;

                glyph = FontBinary.UInt16(data, subtable + 6 + (coverage * 2));
                break;

            default:
                return false;
        }

        SetGlyph(ref info, glyph, history: 0, impliedClass: 0);
        OnGlyphsChanged(index, index);
        index++;
        return true;
    }

    /// <summary>Type 2: one glyph becomes a sequence of glyphs.</summary>
    private bool ApplyMultipleSubstitution(ReadOnlySpan<byte> data, int subtable, ref int index)
    {
        var coverage = GetFirstCoverage(data, subtable + FontBinary.UInt16(data, subtable + 2), _buffer.Glyphs[index].Glyph);
        if (FontBinary.UInt16(data, subtable) != 1 || coverage < 0 || coverage >= FontBinary.UInt16(data, subtable + 4))
            return false;

        // A null offset is an empty sequence, as in the reference shaper.
        var sequenceOffset = FontBinary.UInt16(data, subtable + 6 + (coverage * 2));
        var sequence = subtable + sequenceOffset;
        var count = sequenceOffset == 0 ? 0 : FontBinary.UInt16(data, sequence);
        switch (count)
        {
            // The specification asks for at least one glyph; fonts use an empty sequence to remove a glyph.
            case 0:
                if (_isOutputting)
                {
                    // The glyph is not written to the output: the pass goes on after it.
                    _buffer.OutputDelete(index);
                    OnGlyphsChanged(index, index);
                    index++;
                }
                else
                {
                    _buffer.Delete(index);
                    OnGlyphsMoved(index, index - 1);
                }

                return true;

            case 1:
                SetGlyph(ref _buffer.Glyphs[index], FontBinary.UInt16(data, sequence + 2), history: 0, impliedClass: 0);
                OnGlyphsChanged(index, index);
                index++;
                return true;
        }

        // The parts of a ligature that is taken apart are bases; the glyphs of the sequence remember their rank, so
        // that a mark is only attached to the first of them.
        var impliedClass = _buffer.Glyphs[index].IsLigature ? GlyphInfo.BaseGlyph : 0;

        // The glyphs of a glyph that is a ligature, or that follows a component of one, keep what ties them to it;
        // the others are numbered in their sequence.
        var isTiedToLigature = _buffer.Glyphs[index].LigatureId != 0;
        Span<GlyphInfo> glyphs;
        if (_isOutputting)
        {
            // The glyphs go to the output: the pass goes on after the glyph they replace.
            glyphs = _buffer.OutputSequence(index, count);
            OnGlyphsChanged(index, index);
            index++;
        }
        else
        {
            // The glyphs are before the gap of the pass, when there is one.
            _buffer.Resize(index, 1, count);
            glyphs = _buffer.GetGlyphsFrom(index)[..count];
            index += count;
            OnGlyphsMoved(index - count, index - 1);
        }

        for (var i = 0; i < count; i++)
        {
            ref var info = ref glyphs[i];
            SetGlyph(ref info, FontBinary.UInt16(data, sequence + 2 + (i * 2)), GlyphInfo.Multiplied, impliedClass);
            if (!isTiedToLigature)
            {
                info.Props &= unchecked((byte)~GlyphInfo.LigatureWithComponents);
                info.LigatureComponent = (byte)Math.Min(i + 1, byte.MaxValue);
            }
        }

        return true;
    }

    /// <summary>Type 3: one glyph becomes one of several alternates, chosen by the value of the feature.</summary>
    private bool ApplyAlternateSubstitution(ReadOnlySpan<byte> data, int subtable, ref int index)
    {
        ref var info = ref _buffer.Glyphs[index];
        var coverage = GetFirstCoverage(data, subtable + FontBinary.UInt16(data, subtable + 2), info.Glyph);
        if (FontBinary.UInt16(data, subtable) != 1 || coverage < 0 || coverage >= FontBinary.UInt16(data, subtable + 4))
            return false;

        // The value of the feature at the glyph counts the alternates from 1.
        var value = GetFeatureValue(info.Mask);
        var alternatesOffset = FontBinary.UInt16(data, subtable + 6 + (coverage * 2));
        var alternates = subtable + alternatesOffset;
        if (alternatesOffset == 0 || value < 1 || value > FontBinary.UInt16(data, alternates))
            return false;

        SetGlyph(ref info, FontBinary.UInt16(data, alternates + (value * 2)), history: 0, impliedClass: 0);
        OnGlyphsChanged(index, index);
        index++;
        return true;
    }

    /// <summary>
    /// Gets the value of the feature of the lookup at a glyph. The features that share a lookup each have their value in
    /// the mask, in bits that follow the ones of the other features or not: the greatest value is the one of the lookup.
    /// </summary>
    private int GetFeatureValue(uint mask)
    {
        mask &= _mask;
        var value = 0u;
        var firstBits = _firstBits;
        while (firstBits != 0)
        {
            // The bits of the value end before the first bit of the next one.
            var firstBit = firstBits & (0 - firstBits);
            firstBits ^= firstBit;
            var end = firstBits & (0 - firstBits);
            value = Math.Max(value, (mask & (end - firstBit)) / firstBit);
        }

        return (int)value;
    }

    /// <summary>Type 4: a sequence of glyphs becomes one glyph.</summary>
    private bool ApplyLigatureSubstitution(ReadOnlySpan<byte> data, int subtable, ref int index)
    {
        var coverage = GetFirstCoverage(data, subtable + FontBinary.UInt16(data, subtable + 2), _buffer.Glyphs[index].Glyph);
        if (FontBinary.UInt16(data, subtable) != 1 || coverage < 0 || coverage >= FontBinary.UInt16(data, subtable + 4))
            return false;

        // The ligatures that start with the glyph, by order of preference.
        var setOffset = FontBinary.UInt16(data, subtable + 6 + (coverage * 2));
        if (setOffset == 0)
            return false;

        var set = subtable + setOffset;
        var count = FontBinary.UInt16(data, set);
        var positions = GetPositions();
        for (var i = 0; i < count; i++)
        {
            _buffer.ChargeComparisons(1);
            var ligatureOffset = FontBinary.UInt16(data, set + 2 + (i * 2));
            if (ligatureOffset == 0)
                continue;

            var ligature = set + ligatureOffset;
            var componentCount = FontBinary.UInt16(data, ligature + 2);
            if (componentCount is 0 or > MaxSequenceLength)
                continue;

            positions[0] = index;
            if (!MatchForward(index, componentCount - 1, LayoutMatchKind.Glyph, ligature + 4, 0, isContext: false, positions[1..componentCount], out _))
                continue;

            Ligate(positions[..componentCount], FontBinary.UInt16(data, ligature), ref index);
            return true;
        }

        return false;
    }

    /// <summary>Replaces the glyphs at the given positions by a ligature.</summary>
    private void Ligate(ReadOnlySpan<int> positions, int ligature, ref int index)
    {
        var first = positions[0];
        if (positions.Length == 1)
        {
            SetGlyph(ref _buffer.Glyphs[first], ligature, history: 0, impliedClass: 0);
            OnGlyphsChanged(first, first);
            index = first + 1;
            return;
        }

        var info = _buffer.Glyphs;

        // A base with its marks stays a base, and marks together stay a mark: marks that follow can still be attached
        // to the result as to a single glyph. Anything else is a ligature, with one component per glyph it replaces,
        // or more when some of them were ligatures already.
        var hasOnlyMarksAfterFirst = true;
        for (var i = 1; i < positions.Length; i++)
        {
            hasOnlyMarksAfterFirst &= info[positions[i]].IsMark;
        }

        var isLigature = !(hasOnlyMarksAfterFirst && (info[first].IsMark || info[first].IsBase));
        var id = isLigature ? _buffer.AllocateLigatureId() : (byte)0;

        // The marks the lookup skipped between two components stay in the buffer, and now follow a component of the
        // ligature. A mark that already followed a component of a ligature that is itself a component keeps its rank
        // inside it.
        var componentsBefore = 0;
        var last = positions[^1];
        for (var i = 0; i < positions.Length; i++)
        {
            ref readonly var component = ref info[positions[i]];
            var componentId = component.LigatureId;
            var componentSize = GetComponentCount(component);
            var end = i + 1 < positions.Length ? positions[i + 1] : info.Length;
            for (var j = positions[i] + 1; isLigature && j < end; j++)
            {
                ref var mark = ref info[j];
                if (i + 1 == positions.Length)
                {
                    // After the last component: only the marks that were its own follow it into the ligature.
                    if (componentId == 0 || mark.LigatureId != componentId || mark.LigatureComponent == 0 || IsLigatureItself(mark))
                        break;
                }

                var rank = mark.LigatureId == componentId && componentId != 0 && mark.LigatureComponent != 0 && !IsLigatureItself(mark) ? Math.Min(mark.LigatureComponent, componentSize) : componentSize;
                mark.LigatureId = id;
                mark.LigatureComponent = (byte)Math.Min(componentsBefore + rank, byte.MaxValue);
            }

            componentsBefore += componentSize;
        }

        if (_isOutputting)
        {
            _buffer.MergeOutputClusters(first, last + 1);
        }
        else
        {
            _buffer.MergeClusters(first, last + 1);
        }

        ref var target = ref info[first];
        SetGlyph(ref target, ligature, GlyphInfo.Ligated, isLigature ? GlyphInfo.LigatureGlyph : 0);
        if (isLigature)
        {
            target.Props |= GlyphInfo.LigatureWithComponents;
            target.LigatureId = id;
            target.LigatureComponent = (byte)Math.Min(componentsBefore, byte.MaxValue);

            // The glyph of a mark that starts a ligature is no longer the glyph of a mark.
            if (target.Category == UnicodeCategory.NonSpacingMark)
            {
                target.Category = UnicodeCategory.OtherLetter;
            }
        }

        // Remove the other components; the glyphs between them move once.
        if (_isOutputting)
        {
            _buffer.OutputLigature(positions);
            OnGlyphsChanged(first, last);
            index = last + 1;
        }
        else
        {
            if (!_isSimplePass)
            {
                // The rules of a contextual lookup can form ligatures again and again over the same glyphs.
                _buffer.ChargeComparisons(0, passedOver: last - first);
            }

            _buffer.Remove(positions[1..]);
            index = last - (positions.Length - 1) + 1;
            OnGlyphsMoved(first, index - 1);
        }
    }

    /// <summary>
    /// Gets the number of components a glyph stands for: those of a ligature the font classifies as one, or one. A
    /// ligature the font makes a mark or a base of (a subscript letter, a consonant with its sign) is one component of
    /// the ligatures it enters.
    /// </summary>
    private static int GetComponentCount(in GlyphInfo info) => IsLigatureItself(info) && info.IsLigature ? Math.Max((int)info.LigatureComponent, 1) : 1;

    /// <summary>Determines whether a glyph is a ligature formed by a lookup, whose component field is a count, not a rank.</summary>
    private static bool IsLigatureItself(in GlyphInfo info) => info.LigatureId != 0 && (info.Props & GlyphInfo.LigatureWithComponents) != 0;

    /// <summary>
    /// Type 8: one glyph becomes another one when the glyphs before and after it are the expected ones. The lookup is
    /// applied from the end of the text, so that it sees the glyphs after as it left them.
    /// </summary>
    private bool ApplyReverseChainedSubstitution(ReadOnlySpan<byte> data, int subtable, ref int index)
    {
        // Not inside another lookup: the specification excludes it.
        if (_nesting != 0)
            return false;

        ref var info = ref _buffer.Glyphs[index];
        var coverage = GetFirstCoverage(data, subtable + FontBinary.UInt16(data, subtable + 2), info.Glyph);
        if (FontBinary.UInt16(data, subtable) != 1 || coverage < 0)
            return false;

        var backtrackCount = FontBinary.UInt16(data, subtable + 4);
        var lookahead = subtable + 6 + (backtrackCount * 2);
        var lookaheadCount = FontBinary.UInt16(data, lookahead);
        var substitutes = lookahead + 2 + (lookaheadCount * 2);
        if (coverage >= FontBinary.UInt16(data, substitutes)
            || !MatchBackward(index, backtrackCount, LayoutMatchKind.Coverage, subtable + 6, subtable, out var first)
            || !MatchForward(index, lookaheadCount, LayoutMatchKind.Coverage, lookahead + 2, subtable, isContext: true, default, out var last))
        {
            return false;
        }

        MarkUnsafeToBreak(first, last + 1);
        SetGlyph(ref info, FontBinary.UInt16(data, substitutes + 2 + (coverage * 2)), history: 0, impliedClass: 0);
        OnGlyphsChanged(index, index);
        return true;
    }
}
