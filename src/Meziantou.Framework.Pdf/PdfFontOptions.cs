namespace Meziantou.Framework.Pdf;

/// <summary>The options of the fonts to embed (<see cref="PdfFont.Load(string, int, PdfFontOptions)"/>).</summary>
public sealed record PdfFontOptions
{
    /// <summary>Gets the default options.</summary>
    public static PdfFontOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether a font whose embedding permissions (<c>fsType</c> in the <c>OS/2</c> table) do not
    /// allow embedding its outlines is embedded anyway. The default is <see langword="false"/>: loading such a font throws.
    /// It also embeds a subset of a font whose permissions forbid subsetting, which is embedded with all its glyphs by default.
    /// </summary>
    /// <remarks>The permissions are those the font declares. The caller is responsible for having the right to embed the font.</remarks>
    public bool IgnoreEmbeddingRestrictions { get; init; }

    /// <summary>
    /// Gets how the glyphs of the color tables of the font (<c>COLR</c>, <c>sbix</c>, <c>CBDT</c>) are drawn. The default is
    /// <see cref="PdfColorGlyphs.Auto"/>: with their colors.
    /// </summary>
    public PdfColorGlyphs ColorGlyphs { get; init; }
}
