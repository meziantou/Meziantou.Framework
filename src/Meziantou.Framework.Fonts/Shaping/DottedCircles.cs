namespace Meziantou.Framework.Fonts;

/// <summary>The dotted circles the models of the scripts written in syllables show the syllables without a base on.</summary>
internal static class DottedCircles
{
    /// <summary>
    /// Inserts a dotted circle in each syllable of a kind, after the glyphs of a category that start it (a reph): the
    /// circle takes the cluster and the mask of the first glyph of the syllable. The circles are counted first, the
    /// glyphs grow once and are moved to their places from the end, each once: inserting the circles one at a time
    /// would move every glyph after each of them.
    /// </summary>
    /// <param name="buffer">The glyphs of the run, with their syllables (<see cref="GlyphInfo.Syllable"/>).</param>
    /// <param name="circle">The circle: its glyph and the properties the model gives it.</param>
    /// <param name="kind">The kind of the syllables that get a circle, in the low bits of <see cref="GlyphInfo.Syllable"/>.</param>
    /// <param name="skippedCategory">The category of the glyphs that start a syllable and stay before the circle, or -1.</param>
    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxTextGlyphs"/>.</exception>
    public static void Insert(GlyphBuffer buffer, in GlyphInfo circle, int kind, int skippedCategory)
    {
        // A syllable is told from the one before it: the numbers of the syllables come back after fifteen.
        var info = buffer.Info;
        var count = 0;
        var previous = 0;
        foreach (ref readonly var glyph in info)
        {
            if (glyph.Syllable != previous && (glyph.Syllable & 0x0F) == kind)
            {
                count++;
            }

            previous = glyph.Syllable;
        }

        if (count == 0)
            return;

        var length = info.Length;
        buffer.Resize(length, 0, count);
        info = buffer.Info;

        // From the last syllable: the glyphs of a syllable move by the number of circles up to it.
        var end = length;
        while (count > 0)
        {
            var syllable = info[end - 1].Syllable;
            var start = end - 1;
            while (start > 0 && info[start - 1].Syllable == syllable)
            {
                start--;
            }

            if ((syllable & 0x0F) != kind)
            {
                info[start..end].CopyTo(info[(start + count)..]);
                end = start;
                continue;
            }

            var first = info[start];
            var split = start;
            while (split < end && info[split].SyllableCategory == skippedCategory)
            {
                split++;
            }

            info[split..end].CopyTo(info[(split + count)..]);
            info[start..split].CopyTo(info[(start + count - 1)..]);
            ref var inserted = ref info[split + count - 1];
            inserted = circle;
            inserted.Cluster = first.Cluster;
            inserted.Mask = first.Mask;
            inserted.Syllable = syllable;
            count--;
            end = start;
        }
    }
}
