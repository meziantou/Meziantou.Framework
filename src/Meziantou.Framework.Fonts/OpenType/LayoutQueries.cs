namespace Meziantou.Framework.Fonts;

/// <summary>
/// Answers questions about the layout tables of a font without shaping a text: whether it has a feature, what a
/// feature does to a glyph or to a pair of glyphs. The lookups are those of the default language system of a script.
/// </summary>
/// <remarks>
/// <para>Each call reads the tables: a caller that asks often keeps the answers.</para>
/// <para>
/// The lookups of a feature are the ones <see cref="TextShaper.Shape"/> applies: for the instance of a variable font
/// (<see cref="FontFace.WithCoordinates"/>), those of the features that replace the ones of the table at its coordinates.
/// What a feature does then depends on the instance; whether the table has the feature does not.
/// </para>
/// </remarks>
public static class LayoutQueries
{
    /// <summary>The tag of the default script, and the scripts a feature of a script is looked for in after it.</summary>
    public static readonly uint DefaultScript = ShapingFeature.ToTag("DFLT");

    private static readonly uint LowerCaseDefaultScript = ShapingFeature.ToTag("dflt");
    private static readonly uint LatinScript = ShapingFeature.ToTag("latn");
    private static readonly uint Kern = ShapingFeature.ToTag("kern");
    private static readonly uint Vert = ShapingFeature.ToTag("vert");

    /// <summary>Determines whether a layout table of a font has a feature, whatever the scripts and the language systems that list it.</summary>
    /// <param name="face">The font.</param>
    /// <param name="isPositioning"><see langword="true"/> for the <c>GPOS</c> table, <see langword="false"/> for the <c>GSUB</c> table.</param>
    /// <param name="feature">The tag of the feature.</param>
    public static bool HasFeature(FontFace face, bool isPositioning, uint feature)
    {
        var (table, data) = GetTable(face, isPositioning);
        return table is not null && table.FindFeature(data.Span, feature) != LayoutTable.NoFeature;
    }

    /// <summary>Determines whether the default language system of a script has a feature in a layout table of a font.</summary>
    /// <exception cref="InvalidFontException">The table is malformed.</exception>
    public static bool HasFeature(FontFace face, bool isPositioning, UnicodeScript script, uint feature)
    {
        var (table, data) = GetTable(face, isPositioning);
        if (table is null)
            return false;

        Span<uint> scripts = stackalloc uint[OpenTypeScript.MaxTagCount];
        scripts = scripts[..OpenTypeScript.GetTags(script, scripts)];
        var span = data.Span;
        var system = table.FindLanguageSystem(span, scripts, languages: []);
        return system != 0 && table.HasFeature(span, system, feature);
    }

    /// <summary>
    /// Determines whether a feature of the default language system of a script substitutes a glyph on its own: whether
    /// one of its lookups has a rule whose input is the glyph alone, whatever its context.
    /// </summary>
    /// <exception cref="InvalidFontException">The <c>GSUB</c> table is malformed.</exception>
    public static bool WouldSubstitute(FontFace face, UnicodeScript script, uint feature, int glyph)
    {
        if (face.Gsub is not { } gsub)
            return false;

        Span<uint> scripts = stackalloc uint[OpenTypeScript.MaxTagCount];
        scripts = scripts[..OpenTypeScript.GetTags(script, scripts)];
        var data = face.GsubData.Span;
        if (GetFeatureLookups(face, gsub, data, scripts, feature) is not { Length: > 0 } lookups)
            return false;

        var applier = new LayoutApplier(new GlyphBuffer(face.Data.Limits), face);
        applier.Begin(gsub, face.GsubData, isPositioning: false, isRightToLeft: false);

        // The work and the subtables of the lookups are counted together, as those of the lookups of a run.
        var run = CreateBuffer(face, [glyph]);
        foreach (var lookup in lookups)
        {
            run.StartPass(gsub.GetLookup(data, lookup).SubtableCount);
            if (applier.WouldSubstitute(lookup, [glyph], withoutContext: false, run))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the glyph the lookups of a feature of the <c>GSUB</c> table substitute for a glyph (e.g. <c>rtlm</c>, the
    /// right-to-left mirrored forms), or the glyph itself when the feature does not substitute it by one glyph.
    /// </summary>
    /// <param name="face">The font.</param>
    /// <param name="feature">The tag of the feature.</param>
    /// <param name="glyph">The glyph.</param>
    /// <param name="scriptTag">The OpenType tag of the script, whose default language system is used; else the one of <c>DFLT</c>, <c>dflt</c> or <c>latn</c>.</param>
    /// <exception cref="InvalidFontException">The <c>GSUB</c> table is malformed.</exception>
    public static int GetSingleSubstitution(FontFace face, uint feature, int glyph, uint scriptTag) => GetSingleSubstitution(face, feature, glyph, scriptTag, uint.MaxValue);

    /// <summary>
    /// Gets the glyph the lookups of a feature of the <c>GSUB</c> table substitute for a glyph, or the glyph itself when the
    /// feature does not substitute it by one glyph.
    /// </summary>
    /// <param name="face">The font.</param>
    /// <param name="feature">The tag of the feature.</param>
    /// <param name="glyph">The glyph.</param>
    /// <param name="scriptTag">The OpenType tag of the script, whose default language system is used; else the one of <c>DFLT</c>, <c>dflt</c> or <c>latn</c>.</param>
    /// <param name="value">The value of the feature: the alternate an alternate substitution selects, counted from 1.</param>
    /// <exception cref="InvalidFontException">The <c>GSUB</c> table is malformed.</exception>
    public static int GetSingleSubstitution(FontFace face, uint feature, int glyph, uint scriptTag, uint value)
    {
        if (face.Gsub is not { } gsub)
            return glyph;

        if (GetFeatureLookups(face, gsub, face.GsubData.Span, [scriptTag], feature) is not { Length: > 0 } lookups)
            return glyph;

        var buffer = CreateBuffer(face, [glyph]);
        buffer.Info[0].Mask = value;
        var applier = new LayoutApplier(buffer, face);
        applier.SetGlyphClasses();
        applier.Begin(gsub, face.GsubData, isPositioning: false, isRightToLeft: false);
        foreach (var lookup in lookups)
        {
            applier.ApplyLookup(lookup, uint.MaxValue);
        }

        return buffer.Length == 1 ? buffer.Info[0].Glyph : glyph;
    }

    /// <summary>
    /// Determines whether the <c>vert</c> feature of a font, of any script, substitutes a glyph by one glyph: a character
    /// whose vertical orientation is "transformed rotated" (Tr) is upright in a vertical line when the font has a
    /// vertical alternate for it (Unicode Standard Annex #50).
    /// </summary>
    /// <exception cref="InvalidFontException">The <c>GSUB</c> table is malformed.</exception>
    public static bool HasVerticalAlternate(FontFace face, int glyph)
    {
        if (face.Gsub is not { } gsub)
            return false;

        var lookups = new LayoutFeatures(gsub, face.GsubData.Span, GetCoordinates(face)).GetLookups(Vert);
        if (lookups.Length == 0)
            return false;

        // Each lookup is asked about the glyph itself, but the work of all of them is counted together.
        var buffer = CreateBuffer(face, [glyph]);
        var applier = new LayoutApplier(buffer, face);
        applier.SetGlyphClasses();
        applier.Begin(gsub, face.GsubData, isPositioning: false, isRightToLeft: false, isVertical: true);
        var info = buffer.Info[0];
        foreach (var lookup in lookups)
        {
            applier.ApplyLookup(lookup, uint.MaxValue);
            if (buffer.Length == 1 && buffer.Info[0].Glyph != glyph)
                return true;

            buffer.Resize(0, buffer.Length, 1);
            buffer.Info[0] = info;
        }

        return false;
    }

    /// <summary>
    /// Gets the adjustments the lookups of a feature of the <c>GPOS</c> table make to two consecutive glyphs, in font
    /// units, from positions that are all 0: the advances and the offsets of the two glyphs, the y axis up. For the
    /// <c>kern</c> feature, a font without the feature in its <c>GPOS</c> table has the pairs of its legacy kerning
    /// table, added to the advance of the first glyph.
    /// </summary>
    /// <param name="face">The font.</param>
    /// <param name="feature">The tag of the feature.</param>
    /// <param name="first">The first glyph.</param>
    /// <param name="second">The second glyph.</param>
    /// <param name="scriptTag">The OpenType tag of the script, whose default language system is used; else the one of <c>DFLT</c>, <c>dflt</c> or <c>latn</c>.</param>
    /// <exception cref="InvalidFontException">The <c>GPOS</c> table is malformed.</exception>
    public static (GlyphPosition First, GlyphPosition Second) GetPairAdjustment(FontFace face, uint feature, int first, int second, uint scriptTag)
    {
        var lookups = face.Gpos is { } table ? GetFeatureLookups(face, table, face.GposData.Span, [scriptTag], feature) : null;
        if (lookups is null)
            return feature == Kern ? (new GlyphPosition { XAdvance = face.GetLegacyKerning(first, second) }, default) : default;

        var buffer = CreateBuffer(face, [first, second]);
        buffer.CreatePositions();
        var applier = new LayoutApplier(buffer, face);
        applier.SetGlyphClasses();
        applier.Begin(face.Gpos!, face.GposData, isPositioning: true, isRightToLeft: false);
        foreach (var lookup in lookups)
        {
            applier.ApplyLookup(lookup, uint.MaxValue);
        }

        var positions = buffer.Positions;
        return (positions[0], positions[1]);
    }

    /// <summary>
    /// Gets the lookups of a feature in the default language system of the first script the table has, in the order of
    /// the lookup list, each one once; the scripts <c>DFLT</c>, <c>dflt</c> and <c>latn</c> are tried after the given ones.
    /// </summary>
    /// <returns>The lookups, or <see langword="null"/> when the language system does not have the feature.</returns>
    private static int[]? GetFeatureLookups(FontFace face, LayoutTable table, ReadOnlySpan<byte> data, ReadOnlySpan<uint> scripts, uint feature)
    {
        Span<uint> tags = stackalloc uint[scripts.Length + 3];
        scripts.CopyTo(tags);
        tags[scripts.Length] = DefaultScript;
        tags[scripts.Length + 1] = LowerCaseDefaultScript;
        tags[scripts.Length + 2] = LatinScript;
        var system = table.FindLanguageSystem(data, tags, languages: []);
        return system == 0 || !table.HasFeature(data, system, feature) ? null : new LayoutFeatures(table, data, GetCoordinates(face)).GetLookups(system, feature);
    }

    /// <summary>Gets the normalized coordinates of the instance of a font; none for the default instance.</summary>
    private static ReadOnlySpan<int> GetCoordinates(FontFace face) => face.Instance is { } instance ? instance.Coordinates : default;

    private static (LayoutTable? Table, ReadOnlyMemory<byte> Data) GetTable(FontFace face, bool isPositioning)
        => isPositioning ? (face.Gpos, face.GposData) : (face.Gsub, face.GsubData);

    /// <summary>Creates a buffer of glyphs, each its own cluster, which every lookup applies to.</summary>
    private static GlyphBuffer CreateBuffer(FontFace face, ReadOnlySpan<int> glyphs)
    {
        var buffer = new GlyphBuffer(face.Data.Limits);
        for (var i = 0; i < glyphs.Length; i++)
        {
            buffer.Add(0, i);
            ref var info = ref buffer.Info[i];
            info.Glyph = glyphs[i];
            info.Mask = uint.MaxValue;
        }

        buffer.StartShaping();
        return buffer;
    }
}
