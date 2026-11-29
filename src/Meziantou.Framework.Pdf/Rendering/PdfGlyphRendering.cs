namespace Meziantou.Framework.Pdf.Rendering;

/// <summary>How the renderer fills the glyphs of the text whose outlines it draws (embedded and replacement fonts).</summary>
public enum PdfGlyphRendering
{
    /// <summary>Each glyph is filled where it is, as a shape: the default.</summary>
    Exact,

    /// <summary>
    /// Each glyph is copied from a coverage mask computed once for each glyph, size, rotation and position in a pixel (a
    /// quarter of a pixel along each axis): a page of text is drawn much faster, and the glyphs move by up to an
    /// eighth of a pixel, which changes the pixels of their edges.
    /// </summary>
    Cached,
}
