namespace Meziantou.Framework.Fonts;

/// <summary>The shaping model of Hangul: syllable blocks made of letters (jamo).</summary>
/// <remarks>
/// <para>
/// Microsoft, "Developing OpenType Fonts for Korean Hangul Script"; the Unicode Standard, section 3.12 "Conjoining
/// Jamo Behavior" (the arithmetic of the syllables) and section 18.6 "Hangul" (the tone marks).
/// </para>
/// <para>
/// <b>Syllables.</b> A syllable block is a leading consonant (L), a vowel (V) and an optional trailing consonant (T).
/// The blocks of modern Korean are also encoded as one character each, and a font draws them with one glyph: a
/// sequence of letters that makes such a block is composed, when the font has its glyph. The other blocks (the ones
/// of Old Hangul, or of a font without the glyph) are drawn with the glyphs of their letters, which the font shapes
/// with a feature per position: <c>ljmo</c>, <c>vjmo</c>, <c>tjmo</c>. A syllable character followed by a trailing
/// consonant is the same block as its letters followed by it.
/// </para>
/// <para>
/// <b>Tone marks.</b> The two tone marks of Middle Korean are written after the syllable and drawn on its left: a
/// mark that has a width is moved before the syllable; a mark without width is left where it is, for the font to
/// place. A tone mark without a syllable is shown with a dotted circle.
/// </para>
/// </remarks>
internal static class HangulShaper
{
    /// <summary>The value of <see cref="GlyphInfo.ShaperData"/> of a leading consonant of a block drawn with letters.</summary>
    public const byte Leading = 0x30;

    /// <summary>The value of <see cref="GlyphInfo.ShaperData"/> of a vowel of a block drawn with letters.</summary>
    public const byte Vowel = 0x31;

    /// <summary>The value of <see cref="GlyphInfo.ShaperData"/> of a trailing consonant of a block drawn with letters.</summary>
    public const byte Trailing = 0x32;

    // The arithmetic of the Unicode Standard, section 3.12.
    private const int SyllableBase = 0xAC00;
    private const int LeadingBase = 0x1100;
    private const int VowelBase = 0x1161;
    private const int TrailingBase = 0x11A7;
    private const int LeadingCount = 19;
    private const int VowelCount = 21;
    private const int TrailingCount = 28;
    private const int SyllableCount = LeadingCount * VowelCount * TrailingCount;
    private const int DottedCircle = 0x25CC;

    /// <summary>
    /// The features of the model: one per position in a block, applied with the features every script has. The
    /// contextual alternates (<c>calt</c>) are not in the standard order of the features of Hangul: some fonts give
    /// them the lookups of the letters of a block, which would also change the letters that are not in one. They
    /// apply to the other characters of the run.
    /// </summary>
    public static ShaperPlan Plan { get; } = new(
        [
            new(ShapingFeature.ToTag("ljmo"), 1, ShaperFeatureFlags.PerGlyph),
            new(ShapingFeature.ToTag("vjmo"), 1, ShaperFeatureFlags.PerGlyph),
            new(ShapingFeature.ToTag("tjmo"), 1, ShaperFeatureFlags.PerGlyph),
            new(ShapingFeature.ToTag("calt"), 1, ShaperFeatureFlags.PerGlyph),
        ],
        finalStage: 1);

    /// <summary>Composes the blocks the font has a glyph for, marks the letters of the others, and places the tone marks.</summary>
    /// <param name="buffer">The characters of the run, with their clusters.</param>
    /// <param name="face">The font.</param>
    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxTextGlyphs"/>.</exception>
    public static void ComposeSyllables(GlyphBuffer buffer, FontFace face)
    {
        // The glyphs are written to an output, which a pass fills once whatever the number of syllables it composes or
        // decomposes: the indexes are those of the characters as they were.
        buffer.BeginOutput();
        try
        {
            ComposeSyllables(buffer, face, buffer.Info);
        }
        finally
        {
            buffer.EndOutput();
        }
    }

    private static void ComposeSyllables(GlyphBuffer buffer, FontFace face, Span<GlyphInfo> characters)
    {
        // The syllable before the current character: [start, end) of the characters, and the first of its glyphs in
        // the output.
        var start = 0;
        var end = 0;
        var syllable = 0;
        var i = 0;
        while (i < characters.Length)
        {
            var codePoint = characters[i].CodePoint;
            if (codePoint is 0x302E or 0x302F)
            {
                var hasWidth = !(face.MapCodePoint(codePoint) is not 0 and var glyph && face.GetAdvanceWidth(glyph) == 0);
                if (start < end && end == i)
                {
                    if (hasWidth)
                    {
                        // The mark goes before the glyphs of its syllable, in the output.
                        buffer.MergeOutputClusters(syllable, i, i + 1);
                        var output = buffer.GetOutputGlyphs(i + 1);
                        var mark = output[^1];
                        mark.Cluster = output[syllable].Cluster;
                        output[syllable..^1].CopyTo(output[(syllable + 1)..]);
                        output[syllable] = mark;
                    }
                }
                else if (face.MapCodePoint(DottedCircle) != 0)
                {
                    // The circle is the base of the mark: after a mark that has a width, as a syllable would be;
                    // before a mark without width. It stays with its mark: for the order of the marks around them,
                    // it is a mark of the same class.
                    var glyphs = buffer.OutputSequence(i, 2);
                    var mark = glyphs[0];
                    ref var circle = ref glyphs[hasWidth ? 1 : 0];
                    TextShaper.SetCharacterProperties(ref circle, DottedCircle);
                    circle.Category = mark.Category;
                    circle.CombiningClass = mark.CombiningClass;
                }

                i++;
                start = end = i;
                continue;
            }

            start = i;
            syllable = buffer.GetOutputLength(i);
            if (IsLeading(codePoint) && i + 1 < characters.Length && IsVowel(characters[i + 1].CodePoint))
            {
                var vowel = characters[i + 1].CodePoint;
                var trailing = i + 2 < characters.Length && IsTrailing(characters[i + 2].CodePoint) ? characters[i + 2].CodePoint : 0;
                var length = trailing != 0 ? 3 : 2;
                if (IsModernLeading(codePoint) && IsModernVowel(vowel) && (trailing == 0 || IsModernTrailing(trailing)))
                {
                    var composed = SyllableBase + ((((codePoint - LeadingBase) * VowelCount) + (vowel - VowelBase)) * TrailingCount) + (trailing != 0 ? trailing - TrailingBase : 0);
                    if (face.MapCodePoint(composed) != 0)
                    {
                        Replace(buffer, i, length, composed);
                        i += length;
                        end = i;
                        continue;
                    }
                }

                MarkLetters(buffer, i, length);
                i += length;
                end = i;
                continue;
            }

            if (codePoint is >= SyllableBase and < SyllableBase + SyllableCount)
            {
                var index = codePoint - SyllableBase;
                var hasTrailing = index % TrailingCount != 0;
                var next = i + 1 < characters.Length ? characters[i + 1].CodePoint : 0;
                var hasGlyph = face.MapCodePoint(codePoint) != 0;
                if (!hasTrailing && IsModernTrailing(next) && face.MapCodePoint(codePoint + (next - TrailingBase)) != 0)
                {
                    Replace(buffer, i, 2, codePoint + (next - TrailingBase));
                    i += 2;
                    end = i;
                    continue;
                }

                // The block is drawn with its letters when the font does not have its glyph, or when a trailing
                // consonant follows it that no syllable character includes.
                var isFollowed = !hasTrailing && IsTrailing(next);
                if (!hasGlyph || isFollowed)
                {
                    var leading = LeadingBase + (index / (VowelCount * TrailingCount));
                    var vowel = VowelBase + ((index / TrailingCount) % VowelCount);
                    var trailing = TrailingBase + (index % TrailingCount);
                    if (face.MapCodePoint(leading) != 0 && face.MapCodePoint(vowel) != 0 && (!hasTrailing || face.MapCodePoint(trailing) != 0))
                    {
                        // The trailing consonant that follows a block the font has is part of it; one that follows a
                        // block the font does not have is left alone. The letters of the block have the cluster of its
                        // character, which takes the one of the trailing consonant first.
                        var isJoined = hasGlyph && isFollowed;
                        if (isJoined)
                        {
                            buffer.MergeOutputClusters(i, i + 2);
                            characters[i + 1].ShaperData = Trailing;
                        }

                        var letters = buffer.OutputSequence(i, hasTrailing ? 3 : 2);
                        TextShaper.SetCharacterProperties(ref letters[0], leading);
                        TextShaper.SetCharacterProperties(ref letters[1], vowel);
                        letters[0].ShaperData = Leading;
                        letters[1].ShaperData = Vowel;
                        if (hasTrailing)
                        {
                            TextShaper.SetCharacterProperties(ref letters[2], trailing);
                            letters[2].ShaperData = Trailing;
                        }

                        i += isJoined ? 2 : 1;
                        end = i;
                        continue;
                    }
                }

                if (hasGlyph)
                {
                    end = i + 1;
                }
            }

            i++;
        }
    }

    /// <summary>
    /// Gives the letters of the blocks drawn with letters the bit of the feature of their position, and the glyphs
    /// that are not letters the bit of the contextual alternates, which only a horizontal line has.
    /// </summary>
    /// <param name="info">The glyphs of the run.</param>
    /// <param name="firstBit">The bit of the first feature in the masks of the glyphs.</param>
    /// <param name="isVertical">Whether the run is a vertical line of upright glyphs.</param>
    public static void SetMasks(Span<GlyphInfo> info, int firstBit, bool isVertical)
    {
        foreach (ref var glyph in info)
        {
            if (glyph.ShaperData is >= Leading and <= Trailing)
            {
                glyph.Mask |= 1u << (firstBit + glyph.ShaperData - Leading);
                glyph.ShaperData = 0;
            }

            if (!isVertical && !IsLeading(glyph.CodePoint) && !IsVowel(glyph.CodePoint) && !IsTrailing(glyph.CodePoint))
            {
                glyph.Mask |= 1u << (firstBit + 3);
            }
        }
    }

    /// <summary>Marks the letters of a block at the cursor of the output, which then stay as they are.</summary>
    private static void MarkLetters(GlyphBuffer buffer, int index, int count)
    {
        buffer.Info[index].ShaperData = Leading;
        buffer.Info[index + 1].ShaperData = Vowel;
        if (count > 2)
        {
            buffer.Info[index + 2].ShaperData = Trailing;
        }

        buffer.MergeOutputClusters(index, index + count);
    }

    /// <summary>Replaces the letters of a block at the cursor of the output by a syllable.</summary>
    private static void Replace(GlyphBuffer buffer, int index, int count, int codePoint)
    {
        buffer.MergeOutputClusters(index, index + count);
        TextShaper.SetCharacterProperties(ref buffer.Info[index], codePoint);
        Span<int> letters = [index, index + 1, index + 2];
        buffer.OutputLigature(letters[..count]);
    }

    private static bool IsLeading(int codePoint) => codePoint is (>= 0x1100 and <= 0x115F) or (>= 0xA960 and <= 0xA97C);

    private static bool IsVowel(int codePoint) => codePoint is (>= 0x1160 and <= 0x11A7) or (>= 0xD7B0 and <= 0xD7C6);

    private static bool IsTrailing(int codePoint) => codePoint is (>= 0x11A8 and <= 0x11FF) or (>= 0xD7CB and <= 0xD7FB);

    private static bool IsModernLeading(int codePoint) => codePoint is >= LeadingBase and < LeadingBase + LeadingCount;

    private static bool IsModernVowel(int codePoint) => codePoint is >= VowelBase and < VowelBase + VowelCount;

    private static bool IsModernTrailing(int codePoint) => codePoint is > TrailingBase and < TrailingBase + TrailingCount;
}
