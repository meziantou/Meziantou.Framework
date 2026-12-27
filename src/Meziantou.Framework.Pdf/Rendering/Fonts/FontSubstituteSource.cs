namespace Meziantou.Framework.Pdf.Rendering.Fonts;

internal enum FontSubstituteSource
{
    /// <summary>The font resolver of the options.</summary>
    Resolver,

    /// <summary>The bundled font of a standard font, whose glyphs have its widths.</summary>
    Standard,

    /// <summary>A font of the system, or the bundled font of the kind of the font.</summary>
    Similar,
}
