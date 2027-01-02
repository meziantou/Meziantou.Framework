using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>A font of an XPS document.</summary>
internal sealed class XpsFont
{
    // The start of an obfuscated font that is mixed with its key
    private const int ObfuscatedLength = 32;

    private const long MaxLiveAllocationBytes = 512L * 1024 * 1024;

    private readonly FontEnvironment _environment;

    private XpsFont(FontFace face, PdfFont? pdfFont, FontEnvironment environment)
    {
        _environment = environment;
        Face = face;
        PdfFont = pdfFont;
    }

    public FontFace Face { get; }

    /// <summary>Gets the font to embed in the PDF document, or null when it cannot be embedded, such as when its license does not allow it: its glyphs are then drawn as paths.</summary>
    public PdfFont? PdfFont { get; private set; }

    /// <summary>Gets the glyphs that are shown with <see cref="PdfFont"/>.</summary>
    public SortedSet<int> UsedGlyphs { get; } = [];

    /// <summary>Gets the glyph of a character, or 0.</summary>
    public int MapCodePoint(int codePoint) => Face.MapCodePoint(codePoint);

    /// <summary>
    /// Checks that the used glyphs can be embedded. The outlines of a font are only read when the PDF document is saved: a font that is
    /// not valid would then fail the whole document.
    /// </summary>
    /// <returns><see langword="false"/> when they cannot: <see cref="PdfFont"/> is then null, and the text must be drawn again.</returns>
    public bool CheckEmbedding()
    {
        if (PdfFont is null || UsedGlyphs.Count is 0)
            return true;

        try
        {
            // The library chooses the glyphs it embeds: a font can forbid to embed only some of them
            var document = new PdfDocument();
            document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder().BeginText().SetFont(PdfFont, 10).ShowGlyphs([.. UsedGlyphs.Select(glyph => new PdfGlyph(glyph, 0, 0))]).EndText();
            document.Save(Stream.Null);
            return true;
        }
        catch (FontException)
        {
            PdfFont = null;
            return false;
        }
    }

    /// <summary>Creates the memory that decoding the outlines of the glyphs needs.</summary>
    public GlyphScratch CreateScratch() => new(_environment.CreateAllocator("XPS glyphs"));

    /// <summary>Loads a font.</summary>
    /// <exception cref="FontException">The font is not valid.</exception>
    /// <exception cref="InvalidDataException">The file does not have the face.</exception>
    public static XpsFont Load(byte[] data, int faceIndex)
    {
        var environment = new PooledFontEnvironment(FontResourceLimits.Default, MaxLiveAllocationBytes);
        var faces = FontLoader.Load(data, environment);
        if ((uint)faceIndex >= (uint)faces.Length)
            throw new InvalidDataException($"The file has {faces.Length.ToString(CultureInfo.InvariantCulture)} fonts");

        var face = faces[faceIndex];
        PdfFont? pdfFont;
        try
        {
            // XPS paints every glyph with its brush, whatever the color tables of the font
            pdfFont = PdfFont.FromFace(face, new PdfFontOptions { ColorGlyphs = PdfColorGlyphs.Monochrome });
        }
        catch (UnsupportedPdfFeatureException)
        {
            pdfFont = null;
        }

        return new XpsFont(face, pdfFont, environment);
    }

    /// <summary>
    /// Restores the first bytes of an obfuscated font (<c>.odttf</c>), which are combined with the GUID that is the name of the part
    /// (XPS specification, "Embedded Font Obfuscation"). The data is not changed when the name is not a GUID, or when it is already a font.
    /// </summary>
    public static void Deobfuscate(Span<byte> data, string partName)
    {
        var name = partName.AsSpan(partName.LastIndexOf('/', StringComparison.Ordinal) + 1);
        var extension = name.IndexOf('.');
        if (extension >= 0)
        {
            name = name[..extension];
        }

        if (data.Length < ObfuscatedLength || IsFont(data) || !Guid.TryParse(name, out var guid))
            return;

        Span<byte> key = stackalloc byte[16];
        guid.TryWriteBytes(key, bigEndian: true, out _);
        for (var i = 0; i < ObfuscatedLength; i++)
        {
            data[i] ^= key[15 - (i % 16)];
        }
    }

    private static bool IsFont(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]) || data.StartsWith("OTTO"u8) || data.StartsWith("ttcf"u8) || data.StartsWith("true"u8);
}
