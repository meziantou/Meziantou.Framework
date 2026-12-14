namespace Meziantou.Framework.Pdf.Rendering.Fonts;

// The fonts that replace the standard fonts that are not embedded: the files of Rendering/Fonts/Substitution (Liberation
// and DejaVu Sans, subset by eng/pdf/update-substitution-fonts.cs). The generated part of the class (SubstitutionFontData.g.cs, written by
// the embedded-data step of eng/update-all.cs) holds the bytes of each file, compiled in the assembly: the trimmer removes
// them with this method when the application neither renders documents nor embeds substitute fonts.
internal static partial class SubstitutionFontData
{
    /// <summary>Gets the WOFF2 file of a family in a style, or an empty span when the library has no such file.</summary>
    /// <param name="family"><c>LiberationSans</c>, <c>LiberationSerif</c> or <c>LiberationMono</c>; <c>DejaVuSans</c> for the symbols.</param>
    /// <param name="style"><c>Regular</c>, <c>Bold</c>, <c>Italic</c> or <c>BoldItalic</c>; <c>Symbols</c> for <c>DejaVuSans</c>.</param>
    public static ReadOnlySpan<byte> Get(string family, string style) => (family, style) switch
    {
        ("LiberationSans", "Regular") => LiberationSansRegularBytes,
        ("LiberationSans", "Bold") => LiberationSansBoldBytes,
        ("LiberationSans", "Italic") => LiberationSansItalicBytes,
        ("LiberationSans", "BoldItalic") => LiberationSansBoldItalicBytes,
        ("LiberationSerif", "Regular") => LiberationSerifRegularBytes,
        ("LiberationSerif", "Bold") => LiberationSerifBoldBytes,
        ("LiberationSerif", "Italic") => LiberationSerifItalicBytes,
        ("LiberationSerif", "BoldItalic") => LiberationSerifBoldItalicBytes,
        ("LiberationMono", "Regular") => LiberationMonoRegularBytes,
        ("LiberationMono", "Bold") => LiberationMonoBoldBytes,
        ("LiberationMono", "Italic") => LiberationMonoItalicBytes,
        ("LiberationMono", "BoldItalic") => LiberationMonoBoldItalicBytes,
        ("DejaVuSans", "Symbols") => DejaVuSansSymbolsBytes,
        _ => [],
    };
}
