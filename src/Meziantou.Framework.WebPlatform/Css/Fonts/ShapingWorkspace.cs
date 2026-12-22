using Meziantou.Framework.Fonts;
using Meziantou.Framework.WebPlatform.Unicode;
using SharedFontFace = Meziantou.Framework.Fonts.FontFace;

namespace Meziantou.Framework.WebPlatform.Css.Fonts;

/// <summary>
/// What the shaping of the runs of a text with the shaper of Meziantou.Framework.Fonts needs, kept from a text to the
/// next one by the <see cref="TextShapeCache"/> of a font list: the glyphs, the scratch memory of the outlines, the plans
/// of the fonts and the language systems of the languages. It is used by one shaping at a time.
/// </summary>
internal sealed class ShapingWorkspace : IDisposable
{
    /// <summary>The largest run whose glyph buffer is kept for the next texts.</summary>
    internal const int MaxKeptLength = 4096;

    /// <summary>The number of languages whose language systems are kept.</summary>
    private const int MaxLanguages = 64;

    /// <summary>
    /// The glyphs a run can have per character, as HarfBuzz (Chromium and Firefox): the lookups of a font cannot multiply
    /// the glyphs of a short text without end.
    /// </summary>
    internal const int MaxGlyphsPerCharacter = 64;

    // The glyphs of the kept buffer: the default limit of the fonts, enough for the runs of up to 15,625 characters. A run is
    // as long as the text of the document that has it: a longer run gets a buffer of its own (GetBuffer).
    private static readonly FontResourceLimits Limits = new() { MaxFontBytes = FontFile.Environment.Limits.MaxFontBytes, MaxTextGlyphs = FontResourceLimits.DefaultMaxTextGlyphs };

    private readonly Dictionary<(string? Language, uint Override), uint[]> _languages = [];

    public GlyphBuffer Buffer { get; private set; } = new(Limits);

    public GlyphScratch Scratch { get; } = new(FontFile.Environment.CreateAllocator(nameof(TextShaper)));

    public ShapingCache Cache { get; } = new();

    /// <summary>The features of the run being shaped.</summary>
    public List<ShapingFeature> Features { get; } = [];

    /// <summary>The number of glyphs of the longest run shaped with the glyph buffer.</summary>
    public int LargestRun { get; set; }

    /// <summary>
    /// Gets the glyph buffer of a run of a number of characters, whose glyphs are bounded by
    /// <see cref="MaxGlyphsPerCharacter"/> per character, and at least by the default limit of the fonts: the kept buffer,
    /// or a new buffer for a longer run.
    /// </summary>
    public GlyphBuffer GetBuffer(int characterCount)
    {
        var maxGlyphs = (long)characterCount * MaxGlyphsPerCharacter;
        if (maxGlyphs <= Limits.MaxTextGlyphs)
            return Buffer;

        return new GlyphBuffer(new FontResourceLimits { MaxFontBytes = Limits.MaxFontBytes, MaxTextGlyphs = maxGlyphs });
    }

    /// <summary>
    /// Replaces the glyph buffer when a long run made it grow beyond what is kept for the next texts; the plans of the fonts
    /// are kept.
    /// </summary>
    public void TrimBuffer()
    {
        if (LargestRun > MaxKeptLength)
        {
            Buffer = new GlyphBuffer(Limits);
            LargestRun = 0;
        }
    }

    /// <summary>
    /// The script of the shaper for a script of the text: a run of Hiragana and Katakana together is shaped as Katakana,
    /// whose OpenType tag (<c>kana</c>) is the one of both.
    /// </summary>
    public static UnicodeScript GetScript(UnicodeScript script) => script == UnicodeScript.KatakanaOrHiragana ? UnicodeScript.Katakana : script;

    /// <summary>
    /// The tags of the language systems of a run, by order of preference: the one of <c>font-language-override</c>, then
    /// the ones of the content language (https://drafts.csswg.org/css-fonts-4/#font-language-override-prop).
    /// </summary>
    public uint[] GetLanguages(string? language, uint languageOverride)
    {
        if (_languages.TryGetValue((language, languageOverride), out var tags))
            return tags;

        tags = language is null ? [] : OpenTypeLanguage.GetTags(language);
        if (languageOverride != 0)
        {
            tags = [languageOverride, .. tags];
        }

        if (_languages.Count >= MaxLanguages)
        {
            _languages.Clear();
        }

        _languages.Add((language, languageOverride), tags);
        return tags;
    }

    /// <summary>
    /// Gives the characters of the buffer the glyphs of the character map and the advances of the font, without the
    /// layout tables: the shaping of a font whose layout tables cannot be used. The glyphs of an upright run are placed by the
    /// painting, as the ones of the shaper.
    /// </summary>
    public static void ShapeWithoutLayout(GlyphBuffer buffer, SharedFontFace face, bool isVertical)
    {
        buffer.CreatePositions();
        var info = buffer.Info;
        var positions = buffer.Positions;
        for (var i = 0; i < info.Length; i++)
        {
            var glyph = info[i].Glyph = face.MapCodePoint(info[i].CodePoint);
            if (isVertical)
            {
                positions[i].YAdvance = -GetAdvance(face, glyph, isVertical);
            }
            else
            {
                positions[i].XAdvance = GetAdvance(face, glyph, isVertical);
            }
        }
    }

    /// <summary>The advance of a glyph: a glyph whose variations are malformed has the advance of the default instance.</summary>
    private static int GetAdvance(SharedFontFace face, int glyph, bool isVertical)
    {
        try
        {
            return isVertical ? face.GetAdvanceHeight(glyph) : face.GetAdvanceWidth(glyph);
        }
        catch (FontException)
        {
            var defaultFace = face.WithCoordinates([]);
            return isVertical ? defaultFace.GetAdvanceHeight(glyph) : defaultFace.GetAdvanceWidth(glyph);
        }
    }

    public void Dispose() => Scratch.Dispose();
}
