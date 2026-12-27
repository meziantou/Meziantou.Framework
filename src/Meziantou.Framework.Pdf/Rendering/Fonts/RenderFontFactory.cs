using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Rendering.Fonts;

/// <summary>
/// Makes the render font of a font dictionary (ISO 32000-2, 9.6 to 9.9): its embedded program (TrueType, CFF, Type 1)
/// and how a code selects a glyph of it, the glyph procedures of a Type 3 font, or a font that replaces a font the
/// document does not embed.
/// </summary>
internal static class RenderFontFactory
{
    // The flags of a font descriptor (9.8.2)
    private const int FixedPitch = 1;
    private const int Serif = 2;
    private const int Symbolic = 4;
    private const int Italic = 64;
    private const int ForceBold = 1 << 18;

    // The index of a glyph that no font has: it paints nothing
    private const int NoGlyph = -1;

    public static RenderFont? Create(PdfDictionary font, RenderCache cache)
    {
        var decoder = PdfFontDecoder.Create(font, cache.DerivedObjects);
        var subtype = font.GetName(PdfNames.Subtype)?.Value;
        return subtype switch
        {
            "Type3" when decoder is SimpleFontDecoder simple => new Type3RenderFont(decoder, new Type3Glyphs(font, simple)),
            "Type0" when decoder is CompositeFontDecoder composite => CreateComposite(font, composite, cache),
            _ when decoder is GbkFontDecoder gbk => CreateGbk(font, gbk, cache),
            _ when decoder is SimpleFontDecoder simple => CreateSimple(font, simple, cache),
            _ => null,
        };
    }

    private static RenderFont? CreateComposite(PdfDictionary font, CompositeFontDecoder decoder, RenderCache cache)
    {
        if (font.Get<PdfArray>(PdfNames.DescendantFonts) is not { } descendants || !descendants.TryGetResolved<PdfDictionary>(0, out var descendant))
            return null;

        var descriptor = descendant.Get<PdfDictionary>(PdfNames.FontDescriptor);
        var program = LoadProgram(descriptor, cache);
        switch (program)
        {
            case TrueTypeFontProgram trueType:
                {
                    // CIDFontType2: the CID selects a glyph through /CIDToGIDMap, the identity by default (9.7.4.2)
                    var map = ReadCidToGidMap(descendant, cache);
                    return new RenderFont(decoder, trueType.FontMatrix, code => trueType.GetPath(MapCid(map, decoder.GetCid(code))));
                }

            case CffFontProgram cff:
                return new RenderFont(decoder, cff.FontMatrix, code => cff.GetPath(cff.GetGlyphByCid(decoder.GetCid(code))));

            case Type1FontProgram { GlyphNames.Count: > 0 } type1:
                // A program a CIDFont cannot have (9.7.4.1: its glyphs have names, not CIDs): the other readers draw the
                // glyphs of these indexes
                return new RenderFont(decoder, type1.FontMatrix, code => decoder.GetCid(code) is var cid && cid < type1.GlyphNames.Count ? type1.GetPath(type1.GlyphNames[cid], cache) : null);
        }

        // Not embedded: the text of the codes in a font of the system
        var collection = CidCollection.TryGet(descendant) is not null ? CidCollection.TryGetOrdering(descendant) : null;
        var request = CreateRequest(font, descriptor, collection);
        var substitute = FontSubstitution.Resolve(request, cache);
        var byText = substitute is { } value ? CreateSubstitute(decoder, value, code => decoder.GetText(code), cache, widensGlyphs: collection is null) : null;
        if (descendant.GetName(PdfNames.Subtype)?.Value != "CIDFontType2" || !decoder.HasIdentityCids)
            return byText;

        // The codes without text are glyphs of the font the document names (9.7.4.2), when the system has it
        RenderFont? sameFont = null;
        var isSameFontResolved = false;
        return new RenderFont(decoder, PdfMatrix.Identity, code =>
        {
            if (decoder.GetText(code) is { Length: > 0 })
                return byText?.GetGlyphPath(code);

            if (!isSameFontResolved)
            {
                isSameFontResolved = true;
                if (FontSubstitution.ResolveSameFont(request, substitute, cache) is { } face)
                {
                    var map = ReadCidToGidMap(descendant, cache);
                    sameFont = CreateFromFace(decoder, face, glyphCode => MapCid(map, decoder.GetCid(glyphCode)), fitsWidths: false, cache);
                }
            }

            return sameFont?.GetGlyphPath(code);
        });
    }

    private static byte[]? ReadCidToGidMap(PdfDictionary descendant, RenderCache cache) => descendant.GetResolved(PdfNames.CIDToGIDMap) is PdfStream map ? cache.GetSharedData(map) : null;

    private static int MapCid(byte[]? map, int cid) => map is null ? cid : (2 * cid) + 1 < map.Length ? BinaryPrimitives.ReadUInt16BigEndian(map.AsSpan(2 * cid)) : 0;

    /// <summary>The font of a <see cref="ChineseTrueTypeFont"/>: the characters of its codes in the font of the system of its name, or in another Chinese font.</summary>
    private static RenderFont? CreateGbk(PdfDictionary font, GbkFontDecoder decoder, RenderCache cache)
    {
        var request = CreateRequest(font, font.Get<PdfDictionary>(PdfNames.FontDescriptor));
        request = new PdfFontRequest(ChineseTrueTypeFont.TryGetFamily(font)!, standardName: null, request.IsBold, request.IsItalic, request.IsFixedPitch, request.IsSerif, isSymbolic: false) { CharacterCollection = "GB1" };
        return FontSubstitution.Resolve(request, cache) is { } substitute ? CreateSubstitute(decoder, substitute, decoder.GetText, cache) : null;
    }

    private static RenderFont? CreateSimple(PdfDictionary font, SimpleFontDecoder decoder, RenderCache cache)
    {
        var descriptor = font.Get<PdfDictionary>(PdfNames.FontDescriptor);
        var flags = (int)(descriptor?.GetInteger(PdfNames.Flags, 0) ?? 0);
        var program = LoadProgram(descriptor, cache);
        var names = GetGlyphNames(font, decoder, program, cache);
        switch (program)
        {
            case Type1FontProgram type1:
                return new RenderFont(decoder, type1.FontMatrix, code => names(code) is { } name ? type1.GetPath(type1.HasGlyph(name) ? name : ".notdef", cache) : null);

            case CffFontProgram cff:
                return new RenderFont(decoder, cff.FontMatrix, code =>
                {
                    var glyph = names(code) is { } name ? cff.GetGlyphByName(name) : 0;
                    if (glyph == 0 && code < 256)
                    {
                        glyph = cff.GetGlyphByBuiltinCode((int)code);
                    }

                    return cff.GetPath(glyph);
                });

            case TrueTypeFontProgram trueType:
                return new RenderFont(decoder, trueType.FontMatrix, code => trueType.GetPath(GetTrueTypeGlyph(trueType, code, names(code), decoder.GetText(code), font, flags)));
        }

        // Not embedded: a font of the system, the glyphs found by the characters of their names
        var request = CreateRequest(font, descriptor);
        if (FontSubstitution.Resolve(request, cache) is not { } substitute)
            return null;

        // The glyph names say nothing of the pictures of these fonts: the codes are those of their own (3,0) cmap subtable
        if (IsPictureFont(request.Name) && FontSubstitution.IsSameFont(substitute.Face, request))
        {
            var face = substitute.Face;
            return CreateFromFace(decoder, face, code => face.MapCodePoint(0xF000 + (int)code) is not 0 and var glyph ? glyph : face.MapCodePoint((int)code), fitsWidths: true, cache);
        }

        var isZapfDingbats = request.StandardName == "ZapfDingbats";
        return CreateSubstitute(decoder, substitute, code => names(code) is { } name ? AdobeGlyphList.ToUnicode(name, isZapfDingbats) : decoder.GetText(code) ?? (code < 256 ? ((char)code).ToString() : null), cache);
    }

    /// <summary>
    /// Selects the glyph of a code of a simple TrueType font (9.6.5.4): through the (3,1) subtable by the character of the
    /// glyph name, or through the (3,0) and (1,0) subtables by the code; <see cref="NoGlyph"/> when nothing is painted.
    /// </summary>
    private static int GetTrueTypeGlyph(TrueTypeFontProgram program, uint code, string? name, string? characters, PdfDictionary font, int flags)
    {
        var hasEncoding = font.GetResolved(PdfNames.Encoding) is not null;
        var isSymbolic = (flags & Symbolic) != 0;
        if (name is not null && (hasEncoding || !isSymbolic))
        {
            if (program.HasCmap(3, 1) && AdobeGlyphList.ToUnicode(name) is { Length: > 0 } text)
            {
                var glyph = program.MapCharacter(3, 1, char.ConvertToUtf32(text, 0));
                if (glyph != 0)
                    return glyph;
            }

            if (program.HasCmap(1, 0) && FontEncodings.MacOsRoman.AsSpan().IndexOf(name) is >= 0 and var macCode)
            {
                var glyph = program.MapCharacter(1, 0, macCode);
                if (glyph != 0)
                    return glyph;
            }

            if (program.GetGlyphByPostName(name) is not 0 and var postGlyph)
                return postGlyph;

            // The names some applications give to the glyphs without character: g123 is the glyph 123
            if (TryGetGlyphOfName(name, out var namedGlyph) && namedGlyph < program.GlyphCount)
                return namedGlyph;
        }

        // A symbolic font: the code in the (3,0) subtable, which may hold it at 0xF000 + code, or in the (1,0) subtable
        foreach (var character in new[] { (int)code, 0xF000 + (int)code, 0xF100 + (int)code, 0xF200 + (int)code })
        {
            var glyph = program.MapCharacter(3, 0, character);
            if (glyph != 0)
                return glyph;
        }

        var macGlyph = program.MapCharacter(1, 0, (int)code);
        if (macGlyph != 0)
            return macGlyph;

        if (program.MapCharacter(3, 1, (int)code) is not 0 and var unicodeGlyph)
            return unicodeGlyph;

        // Without a subtable that maps the characters, the code is the best guess of the glyph. With one, the font does not
        // have the character: its codes and its glyphs are not related, and the glyph of the code can be any letter
        if (!program.HasCmap(3, 1) && !program.HasCmap(3, 0) && !program.HasCmap(1, 0))
            return (int)code;

        // The glyph 0 (.notdef) is often a box: it shows that a character is missing, which a space does not need. The code of
        // a space can be another character, though, whose glyph some subsets write as the glyph 0
        return string.IsNullOrWhiteSpace(characters) && (name is "space" or "nbspace" || (name is null && code == ' ')) ? NoGlyph : 0;
    }

    private static bool TryGetGlyphOfName(string name, out int glyph)
    {
        glyph = 0;
        foreach (var prefix in (ReadOnlySpan<string>)["glyph", "gid", "g"])
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out glyph) && glyph > 0;
        }

        return false;
    }

    private static bool IsPictureFont(string name) => name.StartsWith("Wingdings", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Webdings", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the glyph names of the codes: the encoding of the font, or the built-in encoding of the program when the font has no base encoding, with the differences (9.6.5).</summary>
    private static Func<uint, string?> GetGlyphNames(PdfDictionary font, SimpleFontDecoder decoder, object? program, RenderCache cache)
    {
        var encoding = font.GetResolved(PdfNames.Encoding);
        var hasBaseEncoding = encoding is PdfName || (encoding is PdfDictionary dictionary && dictionary.GetResolved(PdfNames.BaseEncoding) is not null);
        if (hasBaseEncoding || program is not (Type1FontProgram or CffFontProgram))
            return decoder.GetGlyphName;

        var differences = encoding is PdfDictionary encodingDictionary && encodingDictionary.Get<PdfArray>(PdfNames.Differences) is { } array ? SimpleFontDecoder.GetDifferences(array, cache.DerivedObjects) : null;

        var builtin = program is Type1FontProgram { BuiltinEncoding: { } names } ? names : null;
        return code =>
        {
            if (code >= 256)
                return null;

            if (differences?[code] is { } difference)
                return difference;

            if (program is CffFontProgram)
                return null;

            return builtin is not null ? builtin[code] : FontEncodings.Standard[code];
        };
    }

    /// <summary>Loads the embedded font program of a font descriptor (9.9); <see langword="null"/> when there is none or it cannot be read.</summary>
    private static object? LoadProgram(PdfDictionary? descriptor, RenderCache cache)
    {
        if (descriptor is null)
            return null;

        // Several fonts can refer to the same program
        if (descriptor.Get<PdfStream>(PdfNames.FontFile2) is { } fontFile2)
            return GetProgram(fontFile2, PdfNames.FontFile2, cache);

        if (descriptor.Get<PdfStream>(PdfNames.FontFile3) is { } fontFile3)
            return GetProgram(fontFile3, PdfNames.FontFile3, cache);

        if (descriptor.Get<PdfStream>(PdfNames.FontFile) is { } fontFile)
            return GetProgram(fontFile, PdfNames.FontFile, cache);

        return null;
    }

    private static object? GetProgram(PdfStream stream, PdfName key, RenderCache cache)
    {
        var result = cache.DerivedObjects.GetOrCreate(stream, () => ReadProgram(stream, key, cache), static program => program.Length / DerivedObjectCache.BytesPerUnit)!;

        // A stream that is programs of several types is not a valid file: only the first one is kept
        return result.Key == key ? result.Program : ReadProgram(stream, key, cache).Program;
    }

    /// <summary>Reads a font program; it is <see langword="null"/> when it cannot be read.</summary>
    /// <param name="stream">The stream of the program.</param>
    /// <param name="key">The entry of the font descriptor that refers to the stream: the type of the program.</param>
    /// <param name="cache">The cache that owns the program.</param>
    private static FontProgram ReadProgram(PdfStream stream, PdfName key, RenderCache cache)
    {
        try
        {
            var data = stream.GetDecodedData();
            return new FontProgram(key, ReadProgram(data, stream, key, cache), data.Length);
        }
        catch (Exception ex) when (RenderCache.IsContentError(ex) || ex is ArgumentException)
        {
            // A program that cannot be read: the font is replaced as if it were not embedded
            return new FontProgram(key, Program: null, Length: 0);
        }
    }

    private static object? ReadProgram(byte[] data, PdfStream stream, PdfName key, RenderCache cache)
    {
        if (key == PdfNames.FontFile2)
            return TrueTypeFontProgram.Read(data, cache);

        if (key != PdfNames.FontFile3)
            return Type1FontProgram.Read(data, stream.Dictionary.GetInteger(PdfNames.Length2, 0));

        if (stream.Dictionary.GetName(PdfNames.Subtype)?.Value == "OpenType" || (data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) is 0x4F54544F or 0x00010000 or 0x74727565))
        {
            // An OpenType font: its CFF table, or its TrueType outlines
            var cff = FindTable(data, 0x43464620);
            return cff is not null ? new CffFontProgram(cff, cache) : TrueTypeFontProgram.Read(data, cache);
        }

        return new CffFontProgram(data, cache);
    }

    private static byte[]? FindTable(byte[] data, uint tag)
    {
        if (data.Length < 12)
            return null;

        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (i * 16);
            if (record + 16 > data.Length)
                break;

            if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record)) == tag)
            {
                var offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 8));
                var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 12));
                if (offset + (long)length <= data.Length)
                    return data.AsSpan((int)offset, (int)length).ToArray();
            }
        }

        return null;
    }

    private static PdfFontRequest CreateRequest(PdfDictionary font, PdfDictionary? descriptor, string? collection = null)
    {
        var baseFont = font.GetName(PdfNames.BaseFont)?.Value ?? "";
        var name = baseFont.Length > 7 && baseFont[6] == '+' ? baseFont[7..] : baseFont;
        var standardName = StandardFontMetrics.GetStandardName(baseFont);
        var flags = descriptor?.GetInteger(PdfNames.Flags, 0) ?? 0;
        var weight = descriptor?.GetNumber(PdfName.Create("FontWeight"), 0) ?? 0;
        var isBold = weight >= 600 || (flags & ForceBold) != 0 || name.Contains("Bold", StringComparison.OrdinalIgnoreCase) || name.Contains("Black", StringComparison.OrdinalIgnoreCase) || name.Contains("Heavy", StringComparison.OrdinalIgnoreCase);
        var isItalic = (flags & Italic) != 0 || name.Contains("Italic", StringComparison.OrdinalIgnoreCase) || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
        var isFixedPitch = (flags & FixedPitch) != 0 || standardName?.StartsWith("Courier", StringComparison.Ordinal) == true;
        var isSerif = (flags & Serif) != 0 || standardName?.StartsWith("Times", StringComparison.Ordinal) == true;
        var isSymbolic = standardName is "Symbol" or "ZapfDingbats";
        return new PdfFontRequest(name, standardName, isBold, isItalic, isFixedPitch, isSerif, isSymbolic) { CharacterCollection = collection };
    }

    /// <summary>
    /// A font that draws the characters of the codes with the glyphs of a font of the system, through its character map.
    /// The glyphs are scaled horizontally to the widths of the document, so that a replacement font of other metrics
    /// neither overlaps the glyphs nor leaves gaps between them (the widths place the glyphs, 9.2.4). The bundled font of a
    /// standard font already has its widths: a document that gives others spaces the glyphs without changing them. The
    /// glyphs of a Chinese, Japanese or Korean font are not widened: its Latin letters often have the width of an em by default.
    /// </summary>
    private static RenderFont CreateSubstitute(PdfFontDecoder decoder, FontSubstitute substitute, Func<uint, string?> text, RenderCache cache, bool widensGlyphs = true)
    {
        var face = substitute.Face;
        return CreateFromFace(decoder, face, code =>
        {
            if (text(code) is not { Length: > 0 } characters)
                return 0;

            var character = char.ConvertToUtf32(characters, 0);
            var glyph = face.MapCodePoint(character);
            return glyph == 0 && SymbolCharacters.GetEquivalent(character) is { } equivalent ? face.MapCodePoint(equivalent) : glyph;
        }, fitsWidths: substitute.Source != FontSubstituteSource.Standard, cache, widensGlyphs);
    }

    /// <summary>A font that draws the codes with the glyphs of a font that is not in the document; the glyph 0 paints nothing.</summary>
    private static RenderFont CreateFromFace(PdfFontDecoder decoder, FontFace face, Func<uint, int> getGlyph, bool fitsWidths, RenderCache cache, bool widensGlyphs = true)
    {
        // The undefined codes of a standard font have the width of its space, as the .notdef glyphs of the fonts of Adobe
        var standardName = StandardFontMetrics.GetStandardName(decoder.FontName ?? "");
        var undefinedWidth = standardName is null ? null : StandardFontMetrics.GetWidth(StandardFontMetrics.Get(standardName), "space") / 1000;
        var scale = 1.0 / face.UnitsPerEm;
        var scratch = cache.CreateGlyphScratch(face.Data.Environment, "PDF substituted font");
        return new RenderFont(decoder, new PdfMatrix(scale, 0, 0, scale, 0, 0), code =>
        {
            var glyph = getGlyph(code);
            if (glyph <= 0 || glyph >= face.GlyphCount)
                return null;

            var sink = new GlyphPathSink();
            var budget = new GlyphBudget(face.Data.Environment.Limits);
            face.DecodeOutline(glyph, sink, scratch, ref budget);
            var path = sink.ToPath();
            if (path is null || !fitsWidths || decoder.IsVertical)
                return path;

            var fit = GetWidthFit(decoder.GetWidth(code), face.GetAdvanceWidth(glyph) * scale);
            return fit == 1 || (fit > 1 && !widensGlyphs) ? path : path.Transform(Meziantou.Framework.Imaging.AffineTransform.CreateScale(fit, 1));
        }, code => undefinedWidth ?? (getGlyph(code) is var glyph && glyph >= 0 && glyph < face.GlyphCount ? face.GetAdvanceWidth(glyph) * scale : 0));
    }

    /// <summary>Gets the horizontal scale that gives a glyph of a replacement font the width of the document; 1 when one of the widths is unknown or they are too far apart to be the same glyph.</summary>
    internal static double GetWidthFit(double documentWidth, double glyphWidth)
    {
        if (!(documentWidth > 0) || !(glyphWidth > 0) || !double.IsFinite(documentWidth) || !double.IsFinite(glyphWidth))
            return 1;

        var fit = documentWidth / glyphWidth;
        return Math.Abs(fit - 1) < 0.01 || fit is < 0.25 or > 4 ? 1 : fit;
    }

    /// <summary>A font program, <see langword="null"/> when it cannot be read, the entry of the font descriptor it was read for and the length of its data.</summary>
    private sealed record FontProgram(PdfName Key, object? Program, int Length);
}
