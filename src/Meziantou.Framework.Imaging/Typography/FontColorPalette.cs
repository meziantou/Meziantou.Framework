using System.Collections;

namespace Meziantou.Framework.Imaging.Typography;

/// <summary>A palette of a color font: the colors its color glyphs are painted with.</summary>
/// <remarks>
/// Every palette of a font has the same number of colors: a glyph names its colors by their position, and another
/// palette gives it other colors (<see cref="TextStyle.ColorPaletteIndex"/>). The colors are sRGB values with an
/// opacity; like the colors of a brush, they are drawn as they are, without color management. An entry the font has no
/// color for is transparent black.
/// </remarks>
public sealed class FontColorPalette
{
    internal FontColorPalette(FontFace face, int palette)
    {
        Colors = new PaletteColors(face, palette);
        face.GetPaletteType(palette, out var isForLightBackground, out var isForDarkBackground);
        IsForLightBackground = isForLightBackground;
        IsForDarkBackground = isForDarkBackground;
    }

    /// <summary>Gets the colors of the palette.</summary>
    /// <remarks>The colors are read from the font when they are enumerated or indexed: the list holds no copy of them.</remarks>
    public IReadOnlyList<Rgba32> Colors { get; }

    /// <summary>Gets a value indicating whether the font says the palette is made for a light background.</summary>
    public bool IsForLightBackground { get; }

    /// <summary>Gets a value indicating whether the font says the palette is made for a dark background.</summary>
    public bool IsForDarkBackground { get; }

    private sealed class PaletteColors(FontFace face, int palette) : IReadOnlyList<Rgba32>
    {
        public int Count => face.PaletteEntryCount;

        public Rgba32 this[int index]
        {
            get
            {
                ArgumentOutOfRangeException.ThrowIfNegative(index);
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
                return face.TryGetPaletteColor(palette, index, out var red, out var green, out var blue, out var alpha)
                    ? new Rgba32((byte)red, (byte)green, (byte)blue, (byte)alpha)
                    : default;
            }
        }

        public IEnumerator<Rgba32> GetEnumerator()
        {
            for (var i = 0; i < Count; i++)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
