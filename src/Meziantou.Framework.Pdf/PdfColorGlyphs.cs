namespace Meziantou.Framework.Pdf;

/// <summary>How the glyphs of the color tables of a font are drawn (<see cref="PdfFontOptions.ColorGlyphs"/>).</summary>
public enum PdfColorGlyphs
{
    /// <summary>
    /// The glyphs of the color tables (<c>COLR</c> versions 0 and 1, <c>sbix</c>, <c>CBDT</c>) are drawn with their colors,
    /// in Type 3 fonts; the other glyphs are embedded as outlines.
    /// </summary>
    Auto,

    /// <summary>The color tables are not used: every glyph is drawn as its outline, with the color of the text. A font without outlines is still drawn with its bitmaps.</summary>
    Monochrome,
}
