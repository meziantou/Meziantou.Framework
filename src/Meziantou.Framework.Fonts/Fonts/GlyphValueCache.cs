namespace Meziantou.Framework.Fonts;

/// <summary>
/// A number for each glyph of an instance of a variable font, computed the first time it is asked for: an advance. The
/// numbers are kept by pages of 256 glyphs, so that a text of a few scripts does not pay for a font of 65,535 glyphs.
/// </summary>
/// <remarks>
/// Several threads can use a cache at the same time. A page is filled with <see cref="Missing"/> before it is
/// published, and a number is written at once: a thread that does not see it computes the same one.
/// </remarks>
internal sealed class GlyphValueCache
{
    /// <summary>The number of a glyph that was not computed. No metric has this value: <see cref="ItemVariationStore.Round"/>.</summary>
    private const int Missing = int.MinValue;

    private readonly int[]?[] _pages;

    public GlyphValueCache(int glyphCount)
    {
        _pages = new int[]?[(glyphCount + 255) >> 8];
    }

    /// <summary>Gets the number of a glyph of the font.</summary>
    /// <returns><see langword="false"/> when it was not computed.</returns>
    public bool TryGetValue(int glyphId, out int value)
    {
        var page = Volatile.Read(ref _pages[glyphId >> 8]);
        value = page is null ? Missing : page[glyphId & 0xFF];
        return value != Missing;
    }

    /// <summary>Keeps the number of a glyph of the font.</summary>
    public void SetValue(int glyphId, int value)
    {
        ref var location = ref _pages[glyphId >> 8];
        var page = Volatile.Read(ref location);
        if (page is null)
        {
            page = new int[256];
            Array.Fill(page, Missing);
            page = Interlocked.CompareExchange(ref location, page, null) ?? page;
        }

        page[glyphId & 0xFF] = value;
    }
}
