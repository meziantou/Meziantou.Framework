using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Tests;

namespace Meziantou.Framework.Fonts.Fuzz;

/// <summary>
/// The hinting of a font must only throw <see cref="FontException"/>. A hinted outline must have finite coordinates,
/// the contours of the outline the font draws, and, with the TrueType instructions, an advance that is a whole number of
/// pixels. It must not depend on the glyphs hinted before it nor on the storage the hinter rents. A subset must load,
/// and keep the advances and the bounds of the glyphs of its closure. Shaping a text must only throw
/// <see cref="FontException"/>, give glyph identifiers and clusters that are characters of the text in the order of the
/// run, and give the same glyphs with the plan a <see cref="ShapingCache"/> keeps; the lookups of the features are the
/// ones read one by one, for an instance too. A bitmap glyph must be inside the
/// font, decode to the pixels of the box it declares, and draw an outline of rectangles of whole pixels. The documents
/// of an <c>SVG </c> table must be in the table, and a compressed one must expand to what was compressed. The colors of
/// the palettes must be the color records of the <c>CPAL</c> table, and the values of a name must be distinct and no
/// longer, together, than the <c>name</c> table. The covered ranges of a character map must be the characters it gives a
/// glyph, and the faces of a collection must be the fonts they are made of.
/// </summary>
public static class FontsFuzzTargets
{
    private const int MaxHintedGlyphs = 24;
    private const int MaxComparedGlyphs = 512;
    private const int MaxShapedCharacters = 64;
    private const int MaxMappedCharacters = 240;

    // The instance whose axes are all at their maximum (GetInstanceCoordinates), and the lookups read one by one
    private const int InstanceOfMaximums = 0b10_10_10_10;
    private const int MaxComparedLookups = 1024;
    private const uint Cvt = ((uint)'c' << 24) | ((uint)'v' << 16) | ((uint)'t' << 8) | ' ';
    private const uint Fpgm = ((uint)'f' << 24) | ((uint)'p' << 16) | ((uint)'g' << 8) | 'm';
    private const uint Prep = ((uint)'p' << 24) | ((uint)'r' << 16) | ((uint)'e' << 8) | 'p';

    // A glyph program that loops forever exhausts the budget quickly
    private static readonly FontResourceLimits Limits = new()
    {
        MaxEncodedBytes = 4 * 1024 * 1024,
        MaxFontBytes = 16 * 1024 * 1024,
        MaxGlyphComplexity = 200_000,

        // A morx table that inserts glyphs at each glyph would otherwise grow a text of 64 characters for a long time
        MaxTextGlyphs = 16_384,
    };

    private static readonly PooledFontEnvironment SharedEnvironment = new(Limits, 64 * 1024 * 1024);

    // The fonts the bytecode target puts its programs in: hinted fonts, whose functions the programs can call, and a font without instructions
    private static readonly string[] BytecodeBaseNames =
    [
        "OpenSans-Regular.subset.ttf",
        "DroidSans.subset.ttf",
        "Roboto-Regular.subset.ttf",
        "57a9d9f83020155cbb1d2be1f43d82388cbecc88.ttf",
        "boxes.ttf",
    ];

    private static readonly Lazy<List<BaseFont>> BytecodeBases = new(LoadBytecodeBases);

    // The tables of the font the lookups of the input are put in
    private static readonly Lazy<SortedDictionary<uint, byte[]>> LookupBaseTables = new(() => CopyTables(FontLoader.Load(GetFontSeeds().First(seed => seed.Name == "boxes.ttf").Data, SharedEnvironment)[0]));

    // The scripts of the shaping target: the default model, the scripts that have a model of their own, and a script
    // that has none
    private static readonly UnicodeScript[] ShapingScripts =
    [
        UnicodeScript.Common, UnicodeScript.Latin, UnicodeScript.Arabic, UnicodeScript.Hebrew, UnicodeScript.Syriac,
        UnicodeScript.Devanagari, UnicodeScript.Bengali, UnicodeScript.Tamil, UnicodeScript.Khmer, UnicodeScript.Myanmar,
        UnicodeScript.Thai, UnicodeScript.Lao, UnicodeScript.Hangul, UnicodeScript.Han, UnicodeScript.Mongolian,
        UnicodeScript.Tibetan, UnicodeScript.Javanese, UnicodeScript.Adlam, UnicodeScript.Nko, UnicodeScript.Unknown,
    ];

    // The features a bit of the input turns on or off: OpenType features, which also select settings of the feat table
    // of a font of Apple Advanced Typography, features that turn a default one off, and a feature no font has
    private static readonly ShapingFeature[] ShapingFeatures =
    [
        new("liga", 0), new("liga"), new("dlig"), new("smcp"), new("c2sc"), new("ss01"), new("ss02"), new("onum"),
        new("frac"), new("swsh"), new("zero"), new("kern", 0), new("salt", 2), new("vert"), new("vrt2"), new("test"),
    ];

    // The features the shaping target sets for a range that has no character
    private static readonly string[] RangeFeatures =
    [
        "liga", "init", "medi", "fina", "kern", "mark", "ccmp", "vert", "rphf", "half", "pres", "blwf", "pref", "rtlm", "numr", "ss03", "ljmo", "stch", "curs",
    ];

    // The bit of the first feature of the Khmer model in the masks of the glyphs of the reordering target, and the categories
    // of its glyphs
    private const int KhmerFirstBit = 5;
    private static readonly byte[] KhmerReorderingCategories = GetKhmerReorderingCategories();

    // The language systems of the shaping target, by order of preference
    private static readonly uint[][] ShapingLanguages =
    [
        [],
        [ShapingFeature.ToTag("TRK ")],
        [ShapingFeature.ToTag("URD "), ShapingFeature.ToTag("ARA ")],
        [ShapingFeature.ToTag("SRB "), ShapingFeature.ToTag("dflt")],
    ];

    // The characters a byte of the text gives instead of a character of the font: spaces, joiners, marks, variation
    // selectors, a fraction slash, a mirrored character, a character outside the BMP and a lone surrogate
    private static readonly string[] SpecialCharacters =
    [
        " ", "\u200D", "\u200C", "\u0640", "\u0301", "\u0308", "\u2044", "\uFE0F",
        "\uFE00", "\u034F", "\u00AD", "\u25CC", "\U0001F600", "\uD800", "(", "\u05BC",
    ];

    // The tags of the tables shaping reads, and of the features of the target
    // The characters that change the runs of a text: the bidirectional controls, letters of scripts of both directions,
    // digits, punctuation and spaces, which take the script and the direction around them, a mark and a character outside the BMP
    private static readonly string[] SplitRunsTokens =
    [
        "\u202A", "\u202B", "\u202C", "\u202D", "\u202E", "\u2066", "\u2067", "\u2068", "\u2069", "\u200E", "\u200F", "\u061C",
        "a", "\u05D0", "\u0627", "\u0661", "\u0915", "\u4E00", "\u0410", "1", " ", "(", ")", ".", "\u0301", "\U0001F600", "\n",
    ];

    // The characters of the syllable target, for each model (Indic, Khmer, Myanmar, universal): letters, signs and
    // vowels of each class, joiners, placeholders and characters of other scripts
    private static readonly int[][] SyllableAlphabets =
    [
        [0x0915, 0x0930, 0x0905, 0x093F, 0x0940, 0x094D, 0x093C, 0x0902, 0x0903, 0x0951, 0x200C, 0x200D, 0x00A0, 0x25CC, 0x093D, 0x0964, 0x0041, 0x0A15, 0x0A02, 0x0D4E],
        [0x1780, 0x179A, 0x17A5, 0x17D2, 0x17C1, 0x17B6, 0x17B7, 0x17BB, 0x17C6, 0x17C7, 0x17CA, 0x200C, 0x200D, 0x25CC, 0x00A0, 0x17D4, 0x0041, 0x17D9],
        [0x1000, 0x1004, 0x1019, 0x1031, 0x102D, 0x102F, 0x1036, 0x1037, 0x1038, 0x1039, 0x103A, 0x103B, 0x103C, 0x103D, 0x103E, 0x102C, 0x1040, 0xFE00, 0x200C, 0x200D, 0x25CC, 0x0041],
        [0xA98F, 0xA9C0, 0xA9BF, 0xA9BA, 0xA9B6, 0xA981, 0xA983, 0x200C, 0x200D, 0x034F, 0x0020, 0x0041, 0x2060, 0x11052, 0x1107F, 0x0D9A, 0x0DD9, 0x0DCA, 0x1A60, 0x13000, 0x13430, 0x13437, 0x005B, 0x00B2],
    ];

    // Runs of the characters a pattern loops on without matching: joiners, the format controls of the hieroglyphs,
    // brackets, vowels drawn before the base (indexes in the characters of the models)
    private static readonly byte[][] SyllableTokens =
    FuzzDictionary.Binary(["\x0A\x0A\x0A\x0A", "\x0B\x0B\x0B\x0B", "\x05\x0B\x05\x0B", "\x03\x03\x03\x03", "\x13\x13\x13\x13", "\x15\x15\x15\x15", "\x16\x16\x16\x16", "\x10\x10\x10\x10"]);

    // The Sinhala characters of the reordering target of the universal model: a consonant, a vowel drawn before it and
    // one drawn after it
    private static readonly int[] UniversalReorderingCharacters = [0x0D9A, 0x0DD9, 0x0DCF];

    // The tags of the bitmap tables, of the image types of sbix, and the signature of a PNG image
    private static readonly byte[][] BitmapTokens =
    FuzzDictionary.Binary([
        "EBLC", "EBDT", "CBLC", "CBDT", "bloc", "bdat", "bhed", "head", "sbix", "glyf", "loca", "CFF ",
        "png ", "jpg ", "tiff", "dupe", "flip", "\x89PNG\r\n\x1A\n", "IHDR", "\0\x02\0\0", "\0\x03\0\0",
    ]);

    // The magic number of a gzip member, and the markup of the documents of the SVG table
    private static readonly byte[][] SvgTokens =
    FuzzDictionary.Binary([
        "\x1F\x8B\x08", "\x1F\x8B\x08\x00\x00\x00\x00\x00\x00\xFF", "\0\0", "\0\x01", "\xFF\xFF", "\0\0\0\x0A",
        "<svg", "</svg>", "xmlns=\"http://www.w3.org/2000/svg\"", "id=\"glyph", "<g", "<use", "<path", "<rect", "d=\"", "fill=\"",
    ]);

    // The header of the CPAL table, versions 0 and 1, and counts of palettes and of entries
    private static readonly byte[][] PaletteTokens =
    FuzzDictionary.Binary([
        "\0\0", "\0\x01", "\0\x04", "\xFF\xFF", "\0\0\0\x0C", "\0\0\0\x10", "\xFF\0\0\xFF", "\0\0\0\x01",
    ]);

    // The header of a COLR table of version 1, paints of each kind, and offsets
    private static readonly byte[][] ColorGlyphTokens =
    FuzzDictionary.Binary([
        "\0\x01\0\0", "\x01\0", "\x02\0\0\x40\0", "\x04\0\0", "\x06\0\0", "\x08\0\0", "\x0A\0\0\x06\0\x03", "\x0B\0\x01", "\x0C\0\0", "\x0E\0\0",
        "\x10\0\0", "\x18\0\0", "\x1C\0\0", "\x20\0\0", "\0\0\x06", "\0\0\0\x01", "\x40\0", "\x80\0", "\x7F\xFF", "\xFF\xFF",
    ]);

    // The platforms, encodings and languages of the name records, the identifiers of the family names, and a string
    private static readonly byte[][] NameTokens =
    FuzzDictionary.Binary([
        "\0\x03\0\x01\x04\x09\0\x01", "\0\x03\0\x01\x04\x0C\0\x10", "\0\0\0\x03\0\0\0\x01", "\0\x01\0\0\0\0\0\x01", "\0\x01", "\0\x10", "\xFF\xFF", "\0A\0r\0i\0a\0l",
    ]);

    // The platforms and encodings of the character maps, their formats, and the characters at the ends of the planes
    private static readonly byte[][] CharacterMapTokens =
    FuzzDictionary.Binary([
        "\0\x03\0\x01", "\0\x03\0\x0A", "\0\x03\0\0", "\0\0\0\x03", "\0\0\0\x04", "\0\x01\0\0", "\0\0\0\x05", "\0\x03\0\x02",
        "\0\x04", "\0\x06", "\0\x0A\0\0", "\0\x0C\0\0", "\0\x0D\0\0", "\0\x0E", "\0\x02", "\0\x08\0\0",
        "\xF0\x41", "\xFF\xFF", "\0\x01\0\0", "\0\x10\xFF\xFF", "\0\0\xFF\xFF", "\0\x11\0\0",
    ]);

    private static readonly Lazy<SortedDictionary<uint, byte[]>> SvgBaseTables = new(() =>
    {
        var seed = GetFontSeeds().First(seed => seed.Name == "boxes.ttf");
        return CopyTables(FontLoader.Load(seed.Data, SharedEnvironment)[0]);
    });

    private static readonly byte[][] ShapingTokens =
    FuzzDictionary.Binary([
        "cmap", "GSUB", "GPOS", "GDEF", "morx", "mort", "kerx", "kern", "feat", "trak", "ankr", "hmtx", "vmtx", "VORG", "maxp",
        "liga", "dlig", "smcp", "c2sc", "ss01", "onum", "frac", "swsh", "zero", "salt", "vert", "vrt2", "ccmp", "locl", "mark", "mkmk",
        "latn", "arab", "DFLT", "dflt", "TRK ", "\0\0", "\0\x01", "\xFF\xFF",
    ]);

    // The tokens of the tuple variation store: the version of the table, the flags of the tuple variations (embedded
    // peak, intermediate region, private points, shared points), the ends of an axis, and the control bytes of the runs
    // of packed point numbers and deltas
    private static readonly byte[][] TupleVariationTokens =
    FuzzDictionary.Binary([
        "\x00\x01\x00\x00", "\x80\x00", "\xA0\x00", "\xC0\x00", "\xE0\x00", "\x40\x00", "\xC0\x00", "\x20\x00",
        "\x00", "\x80", "\x40", "\x7F", "\xBF",
    ]);

    /// <summary>The <c>cvar</c> tables of the unit tests (one axis, four control values).</summary>
    private static readonly (string Name, byte[] Table)[] ControlValueVariationTables =
    [
        // Private points 1 and 3 with deltas 10 and -20 at the end of the axis; every value +4 in a region from 0 to 1 peaking at 0.5
        ("private-points", [0, 1, 0, 0, 0, 2, 0, 24, 0, 7, 0xA0, 0, 0x40, 0, 0, 5, 0xC0, 0, 0x20, 0, 0, 0, 0x40, 0, 2, 1, 1, 2, 1, 10, 0xEC, 3, 4, 4, 4, 4]),

        // The same with the shared points 0 and 2 for the second variation
        ("shared-points", [0, 1, 0, 0, 0x80, 2, 0, 24, 0, 7, 0xA0, 0, 0x40, 0, 0, 3, 0xC0, 0, 0x20, 0, 0, 0, 0x40, 0, 2, 1, 0, 2, 2, 1, 1, 2, 1, 10, 0xEC, 1, 4, 4]),
    ];

    // The signatures of the containers, a zlib header and the tokens of a WOFF metadata document
    private static readonly byte[][] WoffBlocksTokens =
    FuzzDictionary.Binary([
        "wOFF", "wOF2", "\0\x01\0\0", "OTTO", "x\xDA", "x\x9C", "\xEF\xBB\xBF",
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "<metadata version=\"1.0\">", "</metadata>", "<vendor name=\"", "<text xml:lang=\"", "\"/>",
    ]);

    // The records of a zip archive, the methods Stored and Deflate, the flags of the data descriptor and encryption, and the name of the entry the build writes
    private static readonly byte[][] CompressedResourceTokens =
    FuzzDictionary.Binary([
        "PK\x03\x04", "PK\x01\x02", "PK\x05\x06", "\x14\0", "\0\0", "\x08\0", "\x02\0", "\x08\x08", "\x01\0", "\xFF\xFF\xFF\xFF", "content",
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetSubsetSeeds() => GetFontSeeds().Select((seed, index) => seed with { Data = (byte[])[(byte)index, (byte)(index * 13), .. seed.Data] });

    /// <summary>
    /// Reads a compressed resource (<c>common/CompressedResource.cs</c>, which the library compiles): the input is the
    /// resource, a zip archive whose only entry the build compresses. Invalid input must only throw
    /// <see cref="InvalidDataException"/>. The content has the uncompressed size of the local header, and the archive
    /// <see cref="ZipArchive"/> writes for it, as the build does, reads back to it.
    /// </summary>
    [FuzzTarget("fonts-compressed-resource", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetCompressedResourceSeeds))]
    [FuzzDictionary(nameof(CompressedResourceTokens))]
    internal static void ReadCompressedResource(ReadOnlySpan<byte> data)
    {
        byte[] content;
        try
        {
            content = CompressedResource.ReadContent(new MemoryStream(data.ToArray(), writable: false), "fuzz");
        }
        catch (InvalidDataException)
        {
            return;
        }

        FuzzAssert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(data[22..]), (uint)content.Length, "The content does not have the uncompressed size of the local header");

        var archive = CreateCompressedResource(content);
        var roundTrip = CompressedResource.ReadContent(new MemoryStream(archive, writable: false), "fuzz");
        FuzzAssert.True(roundTrip.AsSpan().SequenceEqual(content), "The archive ZipArchive writes for the content reads back to other bytes");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCompressedResourceSeeds()
    {
        // The smallest resources of the library, as the build compresses them
        var assembly = typeof(AfmFontMetrics).Assembly;
        foreach (var name in (string[])["Meziantou.Framework.Fonts.Type1.zapfdingbats.txt", "Meziantou.Framework.Fonts.Type1.glyphlist.txt"])
        {
            using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The resource '{name}' is missing.");
            using var memoryStream = new MemoryStream();
            stream.CopyTo(memoryStream);
            yield return (name, memoryStream.ToArray());
        }

        // An empty entry, which is stored, and a short entry
        yield return ("empty", CreateCompressedResource([]));
        yield return ("short", CreateCompressedResource("StartFontMetrics 4.1\nFontName Helvetica\nEndFontMetrics\n"u8.ToArray()));
    }

    /// <summary>Writes a compressed resource as the build does (<c>eng/CompressedEmbeddedResources.targets</c>): a zip archive whose only entry is named "content".</summary>
    private static byte[] CreateCompressedResource(byte[] content)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entryStream = zip.CreateEntry("content", CompressionLevel.SmallestSize).Open();
            entryStream.Write(content);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Reads the bitmap glyphs of a font file: option bytes give the size and whether the font uses its bitmaps
    /// without colors, then comes the font. Each glyph found is checked: the image of an encoded glyph is in the font,
    /// the pixels of the others are those of the box they declare, and the outline at the size is made of rectangles
    /// of whole pixels of a strike.
    /// </summary>
    [FuzzTarget("fonts-bitmaps")]
    [FuzzSeedSource(nameof(GetBitmapSeeds))]
    [FuzzDictionary(nameof(BitmapTokens))]
    internal static void Bitmaps(byte flags, byte sizeByte, ReadOnlySpan<byte> data)
    {
        var size = ReadSize(sizeByte);
        FontFace[] faces;
        try
        {
            faces = FontLoader.Load(data, SharedEnvironment, useEmbeddedBitmaps: (flags & 1) != 0);
        }
        catch (FontException)
        {
            return;
        }

        var allocator = SharedEnvironment.CreateAllocator("fuzz");
        using var scratch = new GlyphScratch(allocator);
        foreach (var face in faces.Take(2))
        {
            for (var glyph = 0; glyph < Math.Min(face.GlyphCount, MaxComparedGlyphs / 8); glyph++)
            {
                try
                {
                    CheckBitmapGlyph(face, glyph, size, scratch);
                }
                catch (FontException)
                {
                }
            }
        }
    }

    private static void CheckBitmapGlyph(FontFace face, int glyph, double size, GlyphScratch scratch)
    {
        if (face.TryGetBitmapGlyph(glyph, size, out var drawn))
        {
            FuzzAssert.True(face.HasBitmapGlyphs, "A font without bitmap glyphs gives one");
            FuzzAssert.False(drawn.Format == BitmapGlyphFormat.Mask && drawn.BitDepth == 1 && drawn.IsMonochromeTable, "A bitmap of one bit per pixel is drawn as an image, not as an outline");
            CheckBitmap(face, drawn);
        }

        if (face.TryGetAnyBitmapGlyph(glyph, size, out var any))
        {
            CheckBitmap(face, any);
        }

        // The outline at the size: the rectangles of the pixels of a strike (in a font without outlines, or one that
        // uses its bitmaps), or the outline of the glyph.
        var sink = new RecordingSink();
        var budget = new GlyphBudget(Limits);
        face.DecodeOutline(glyph, size, sink, scratch, ref budget);
        if (face.IsBitmapOnly)
        {
            FuzzAssert.True(sink.Values.Count == sink.Contours * 16, "The outline of a font without outlines is not made of rectangles");
        }

        if (face.TryGetGlyphBounds(glyph, scratch, out var bounds))
        {
            FuzzAssert.True(bounds.XMin <= bounds.XMax && bounds.YMin <= bounds.YMax, $"The glyph has the box {bounds}");
        }
    }

    private static void CheckBitmap(FontFace face, in BitmapGlyph bitmap)
    {
        FuzzAssert.True(bitmap.PixelsPerEmX > 0 && bitmap.PixelsPerEmY > 0, $"The strike of the glyph has {bitmap.PixelsPerEmX} by {bitmap.PixelsPerEmY} pixels per em");
        FuzzAssert.True(bitmap.Offset >= 0 && bitmap.Length >= 0 && (long)bitmap.Offset + bitmap.Length <= face.Data.Bytes.Length, $"The image of the glyph, {bitmap.Length} bytes at {bitmap.Offset}, is not in the font");
        if (bitmap.Format is not (BitmapGlyphFormat.Mask or BitmapGlyphFormat.Bgra))
            return;

        FuzzAssert.False(bitmap.IsMirrored, "A bitmap that is not encoded is the mirror image of another");
        FuzzAssert.True(bitmap.Width is >= 0 and <= 255 && bitmap.Height is >= 0 and <= 255, $"The bitmap is {bitmap.Width} by {bitmap.Height} pixels");
        FuzzAssert.True(bitmap.BitDepth is 1 or 2 or 4 or 8 or 32 && (bitmap.BitDepth == 32) == (bitmap.Format == BitmapGlyphFormat.Bgra), $"The bitmap of the format {bitmap.Format} has {bitmap.BitDepth} bits per pixel");
        var budget = new GlyphBudget(Limits);
        var image = face.DecodeBitmap(bitmap, ref budget);
        FuzzAssert.Equal((bitmap.Width, bitmap.Height, bitmap.Width * bitmap.Height * 4), (image.Width, image.Height, image.Pixels.Length), "The decoded bitmap does not have the size of its box");
        if (bitmap.Format == BitmapGlyphFormat.Mask)
        {
            for (var i = 0; i < image.Pixels.Length; i += 4)
            {
                FuzzAssert.True(image.Pixels[i] == 0 && image.Pixels[i + 1] == 0 && image.Pixels[i + 2] == 0, "A mask is not black");
            }
        }

        // The same glyph decodes to the same pixels.
        budget = new GlyphBudget(Limits);
        FuzzAssert.True(image.Pixels.SequenceEqual(face.DecodeBitmap(bitmap, ref budget).Pixels), "A bitmap decodes to other pixels the second time");
    }

    /// <summary>
    /// Gets the seeds of the bitmap target: the bitmap fonts of the fixtures, and the monochrome boxes font with the
    /// other formats of the tables (masks of several bits per pixel, colors of 32 bits per pixel, glyphs made of other
    /// glyphs), without outlines, and with the tags of Apple.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetBitmapSeeds()
    {
        var fonts = GetFontSeeds("Seeds/bitmaps/").Concat(GetFontSeeds().Where(font => font.Name == "monochrome-boxes.ttf")).ToList();
        foreach (var font in fonts)
        {
            yield return (font.Name, [1, 10, .. font.Data]);
            yield return ("bitmap-only-" + font.Name, [0, 26, .. WithoutOutlines(GetTables(font.Data), useAppleTags: false)]);
        }

        var tables = GetTables(fonts.Single(font => font.Name == "monochrome-boxes.ttf").Data);
        yield return ("monochrome-boxes-apple", [0, 0x80 | 2, .. WithoutOutlines(tables, useAppleTags: true)]);

        // Masks of 2, 4 and 8 bits per pixel, a glyph made of the others, and colors of 32 bits per pixel, at 16 pixels per em.
        foreach (var (bitDepth, imageFormat) in ((int, int)[])[(2, 1), (4, 7), (8, 2), (1, 6)])
        {
            var strike = new FontBitmapStrike { PixelsPerEm = 16, ImageFormat = imageFormat, BitDepth = bitDepth };
            strike.Glyphs.Add(new FontBitmapGlyph(2, 2, 0, 8, 4, FontBitmapWriter.PackPixels(8, 4, bitDepth, imageFormat is 1 or 6, (x, y) => (x + y) % (1 << bitDepth))));
            strike.Glyphs.Add(new FontBitmapGlyph(3, 1, 0, 5, 3, FontBitmapWriter.PackPixels(5, 3, bitDepth, imageFormat is 1 or 6, (x, y) => (x * y) % (1 << bitDepth))));
            strike.Glyphs.Add(new FontBitmapGlyph(6, 0, -2, 10, 8, []) { ImageFormat = 9, Components = [(2, 0, 0), (3, 4, 3), (5, 1, 1)] });
            var withMasks = new SortedDictionary<uint, byte[]>(tables);
            (withMasks[FontTags.Eblc], withMasks[FontTags.Ebdt]) = FontBitmapWriter.WriteMonochromeBitmaps([strike]);
            yield return ($"masks-{bitDepth}-{imageFormat}", [1, 10, .. FontSubsetter.WriteSfnt(FontTags.TrueType, withMasks)]);
        }

        // Images of an sbix table: a glyph that is the mirror image of another, itself mirrored, and a glyph that only one strike has.
        var small = new FontBitmapStrike { PixelsPerEm = 16 };
        small.Glyphs.Add(new FontBitmapGlyph(2, 1, 0, 1, 1, [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1]));
        small.Glyphs.Add(new FontBitmapGlyph(3, 0, 0, 0, 0, []) { MirrorOf = 2 });
        small.Glyphs.Add(new FontBitmapGlyph(5, 0, 0, 0, 0, []) { MirrorOf = 3 });
        var large = new FontBitmapStrike { PixelsPerEm = 32 };
        large.Glyphs.Add(small.Glyphs[0] with { GlyphId = 4 });
        var withMirroredImages = new SortedDictionary<uint, byte[]>(tables)
        {
            [FontTags.Sbix] = FontBitmapWriter.WriteSbix([small, large], FontBinary.UInt16(tables[FontTags.Maxp], 4)),
        };
        yield return ("sbix-mirrored", [0, 10, .. FontSubsetter.WriteSfnt(FontTags.TrueType, withMirroredImages)]);

        // Index subtables that list their glyphs (formats 4 and 5), which a lookup searches one by one, in three strikes
        // of the same size, and a glyph made of glyphs of the lists.
        foreach (var indexFormat in (int[])[4, 5])
        {
            var strikes = new List<FontBitmapStrike>();
            for (var i = 0; i < 3; i++)
            {
                var strike = new FontBitmapStrike { PixelsPerEm = 16, IndexFormat = indexFormat, ImageFormat = 1 };
                foreach (var glyph in (int[])[2, 3, 5])
                {
                    strike.Glyphs.Add(new FontBitmapGlyph(glyph, 1, 0, 4, 4, FontBitmapWriter.PackBits(4, 4, isByteAligned: true, (x, y) => ((x + y + glyph) & 1) == 0)));
                }

                strike.Glyphs.Add(new FontBitmapGlyph(6, 0, 0, 4, 4, []) { ImageFormat = 8, Components = [(2, 0, 0), (5, 0, 0), (3, 1, 1)] });
                strikes.Add(strike);
            }

            var withLists = new SortedDictionary<uint, byte[]>(tables);
            (withLists[FontTags.Eblc], withLists[FontTags.Ebdt]) = FontBitmapWriter.WriteMonochromeBitmaps(strikes);
            yield return ($"lists-{indexFormat}", [1, 10, .. FontSubsetter.WriteSfnt(FontTags.TrueType, withLists)]);
        }

        var colors = new FontBitmapStrike { PixelsPerEm = 16, IndexFormat = 3, ImageFormat = 1, BitDepth = 32 };
        colors.Glyphs.Add(new FontBitmapGlyph(2, 2, 0, 4, 4, FontBitmapWriter.PackBgra(4, 4, (x, y) => (x * 60, y * 60, 255, (x + y) * 30))));
        colors.Glyphs.Add(new FontBitmapGlyph(6, 0, 0, 6, 6, []) { ImageFormat = 8, Components = [(2, 0, 0), (2, 2, 2)] });
        var withColors = new SortedDictionary<uint, byte[]>(tables);
        (withColors[FontTags.Cblc], withColors[FontTags.Cbdt]) = FontBitmapWriter.WriteColorBitmaps([colors]);
        yield return ("colors", [0, 10, .. FontSubsetter.WriteSfnt(FontTags.TrueType, withColors)]);
        yield return ("colors-bitmap-only", [0, 0x80 | 10, .. WithoutOutlines(withColors, useAppleTags: false)]);

        static SortedDictionary<uint, byte[]> GetTables(ReadOnlySpan<byte> font) => CopyTables(FontLoader.Load(font, SharedEnvironment)[0]);

        static byte[] WithoutOutlines(SortedDictionary<uint, byte[]> tables, bool useAppleTags)
        {
            var result = new SortedDictionary<uint, byte[]>(tables);
            result.Remove(FontTags.Glyf);
            result.Remove(FontTags.Loca);
            if (useAppleTags)
            {
                foreach (var (tag, appleTag) in ((uint, uint)[])[(FontTags.Head, FontTags.Bhed), (FontTags.Eblc, FontTags.Bloc), (FontTags.Ebdt, FontTags.Bdat)])
                {
                    if (result.Remove(tag, out var table))
                    {
                        result[appleTag] = table;
                    }
                }
            }

            return FontSubsetter.WriteSfnt(FontTags.TrueType, result);
        }
    }

    /// <summary>
    /// Loads a font file from a span and from a stream, which expand a WOFF2 file by two code paths, then reads the
    /// metadata and the private data of the file. Both paths must agree, the blocks must only throw
    /// <see cref="FontException"/>, the private data cannot be longer than the file, and the blocks read the same at
    /// each call.
    /// </summary>
    [FuzzTarget("fonts-woff-blocks")]
    [FuzzSeedSource(nameof(GetWoffBlocksSeeds))]
    [FuzzDictionary(nameof(WoffBlocksTokens))]
    internal static void WoffBlocks(ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        var fromSpan = LoadOutcome(() => FontLoader.Load((ReadOnlySpan<byte>)copy, SharedEnvironment));
        var fromStream = LoadOutcome(() => FontLoader.Load(new MemoryStream(copy, writable: false), SharedEnvironment));
        FuzzAssert.Equal(fromSpan.Error, fromStream.Error, "A font file loads differently from a span and from a stream");
        if (fromSpan.Faces is null || fromStream.Faces is null)
            return;

        var spanData = fromSpan.Faces[0].Data;
        var streamData = fromStream.Faces[0].Data;
        FuzzAssert.True(spanData.Bytes.Span.SequenceEqual(streamData.Bytes.Span), "A font file expands to other bytes from a span and from a stream");

        var metadata = ReadMetadata(spanData);
        FuzzAssert.Equal(metadata, ReadMetadata(streamData), "The metadata of a WOFF file reads differently from a span and from a stream");
        FuzzAssert.Equal(metadata, ReadMetadata(spanData), "The metadata of a WOFF file reads differently at the second call");
        if (metadata.Text is not null)
        {
            FuzzAssert.True(metadata.Text.Length <= Limits.MaxFontBytes, "The metadata of a WOFF file is longer than the limit of the bytes of a font");
        }

        var privateData = ReadPrivateData(spanData);
        FuzzAssert.Equal(privateData.Error, ReadPrivateData(streamData).Error, "The private data of a WOFF file reads differently from a span and from a stream");
        if (privateData.Bytes is not null)
        {
            FuzzAssert.True(privateData.Bytes.Length <= data.Length, "The private data of a WOFF file is longer than the file");
            FuzzAssert.True(privateData.Bytes.AsSpan().SequenceEqual(ReadPrivateData(streamData).Bytes), "The private data of a WOFF file reads differently from a span and from a stream");
            FuzzAssert.True(data.IndexOf(privateData.Bytes) >= 0, "The private data of a WOFF file is not a part of the file");
        }

        static (string? Error, FontFace[]? Faces) LoadOutcome(Func<FontFace[]> load)
        {
            try
            {
                return (null, load());
            }
            catch (FontException exception)
            {
                return (exception.GetType().Name, null);
            }
        }

        static (string? Error, string? Text) ReadMetadata(FontData data)
        {
            try
            {
                return (null, data.GetWoffMetadata());
            }
            catch (FontException exception)
            {
                return (exception.GetType().Name + ": " + exception.Message, null);
            }
        }

        static (string? Error, byte[]? Bytes) ReadPrivateData(FontData data)
        {
            try
            {
                return (null, data.GetWoffPrivateData().ToArray());
            }
            catch (FontException exception)
            {
                return (exception.GetType().Name + ": " + exception.Message, null);
            }
        }
    }

    /// <summary>The containers of the font seeds, with and without a metadata block and a private data block.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetWoffBlocksSeeds()
    {
        var metadata = "\uFEFF<?xml version=\"1.0\" encoding=\"UTF-8\"?><metadata version=\"1.0\"><vendor name=\"Meziantou \u00E9\"/></metadata>"u8.ToArray();
        byte[] privateData = [1, 2, 3, 4, 5];
        foreach (var seed in GetFontSeeds())
        {
            var file = seed.Data.ToArray();
            var signature = BinaryPrimitives.ReadUInt32BigEndian(file);
            if (signature is not (FontTags.Woff or FontTags.Woff2))
                continue;

            var isWoff2 = signature == FontTags.Woff2;
            yield return seed;
            yield return ("metadata-" + seed.Name, AppendBlocks(file, isWoff2, metadata, privateData: null));
            yield return ("private-" + seed.Name, AppendBlocks(file, isWoff2, metadata: null, privateData));
            yield return ("both-" + seed.Name, AppendBlocks(file, isWoff2, metadata, privateData));
        }
    }

    /// <summary>Appends the blocks to a WOFF or WOFF2 file that has none, each at a 4-byte boundary, and updates its header.</summary>
    private static byte[] AppendBlocks(byte[] file, bool isWoff2, byte[]? metadata, byte[]? privateData)
    {
        var fields = isWoff2 ? 28 : 24;
        using var output = new MemoryStream();
        output.Write(file);
        var header = new byte[20];
        if (metadata is not null)
        {
            byte[] compressed;
            using (var buffer = new MemoryStream())
            {
                using (Stream compressor = isWoff2 ? new BrotliStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true) : new ZLibStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
                {
                    compressor.Write(metadata);
                }

                compressed = buffer.ToArray();
            }

            Pad(output);
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)output.Length);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)compressed.Length);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), (uint)metadata.Length);
            output.Write(compressed);
        }

        if (privateData is not null)
        {
            Pad(output);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), (uint)output.Length);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), (uint)privateData.Length);
            output.Write(privateData);
        }

        Pad(output);
        var result = output.ToArray();
        header.CopyTo(result, fields);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), (uint)result.Length);
        return result;

        static void Pad(MemoryStream stream)
        {
            while (stream.Length % 4 != 0)
            {
                stream.WriteByte(0);
            }
        }
    }

    /// <summary>
    /// Hints the glyphs of a font file: option bytes give the hinting mode, an instance of a variable font (the
    /// quotient of the first byte by 3, two bits per axis: the default, the minimum, the maximum or the middle of the
    /// default and the maximum) and the size.
    /// </summary>
    [FuzzTarget("fonts-hinting", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetHintingSeeds))]
    internal static void Hinting(byte options, byte sizeByte, ReadOnlySpan<byte> data)
    {
        var mode = (GlyphHinting)(options % 3);
        var instance = options / 3;
        var size = ReadSize(sizeByte);
        FontFace[] faces;
        try
        {
            faces = FontLoader.Load(data, SharedEnvironment);
        }
        catch (FontException)
        {
            return;
        }

        foreach (var face in faces.Take(2))
        {
            CheckHinting(face, size, mode, GetHintedGlyphs(face));
            if (instance != 0 && face.Axes.Length > 0 && TryGetInstance(face, instance) is { } instanceFace)
            {
                CheckHinting(instanceFace, size, mode, GetHintedGlyphs(face));
            }
        }
    }

    /// <summary>
    /// Gets the face of an instance (see <see cref="GetInstanceCoordinates"/>); <see langword="null"/> when a table that
    /// varies the font is malformed, which <see cref="FontFace.WithCoordinates"/> reports with a <see cref="FontException"/>
    /// (it reads the regions of the variation stores and the records of <c>MVAR</c>, which loading the font does not validate).
    /// </summary>
    private static FontFace? TryGetInstance(FontFace face, int selector)
    {
        try
        {
            return face.WithCoordinates(GetInstanceCoordinates(face, selector));
        }
        catch (FontException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the hints of the glyphs of a font with CFF or CFF2 outlines: an option byte gives an instance (see
    /// <see cref="Hinting"/>). The outline decoded with a sink of hints is the one decoded without, and the hinting
    /// values of the private DICTs are finite, with zones in pairs.
    /// </summary>
    [FuzzTarget("fonts-cff-hints", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetCffHintSeeds))]
    internal static void CffHints(byte instance, ReadOnlySpan<byte> data)
    {
        FontFace[] faces;
        try
        {
            faces = FontLoader.Load(data, SharedEnvironment);
        }
        catch (FontException)
        {
            return;
        }

        foreach (var defaultFace in faces.Take(2))
        {
            if (defaultFace.Outlines is not (FontOutlineKind.Cff or FontOutlineKind.Cff2))
                continue;

            var face = instance != 0 && defaultFace.Axes.Length > 0 ? TryGetInstance(defaultFace, instance) : defaultFace;
            if (face is null)
                continue;

            using var scratch = new GlyphScratch(SharedEnvironment.CreateAllocator("fuzz"));
            foreach (var glyph in GetHintedGlyphs(face))
            {
                var hinted = new HintCheckingSink();
                var plain = new RecordingSink();
                var hintedError = Decode(face, glyph, hinted, scratch);
                var plainError = Decode(face, glyph, plain, scratch);
                FuzzAssert.Equal(plainError, hintedError, $"The glyph {glyph} decodes differently with a sink of hints");
                if (plainError is null)
                {
                    FuzzAssert.True(plain.Values.SequenceEqual(hinted.Outline.Values), $"The outline of the glyph {glyph} changes with a sink of hints");
                }

                CheckHintValues(face, glyph);
            }
        }

        static string? Decode(FontFace face, int glyph, OutlineSink sink, GlyphScratch scratch)
        {
            try
            {
                var budget = new GlyphBudget(Limits);
                face.DecodeOutline(glyph, sink, scratch, ref budget);
                return null;
            }
            catch (FontException ex)
            {
                return ex.GetType().Name;
            }
        }

        static void CheckHintValues(FontFace face, int glyph)
        {
            CffHintValues? values;
            try
            {
                var budget = new GlyphBudget(face.Data.Limits);
                values = face.GetCffHintValues(glyph, ref budget);
            }
            catch (Exception ex) when (ex is InvalidFontException or FontResourceLimitException)
            {
                return;
            }

            FuzzAssert.True(values is not null, "A font with CFF outlines has no hinting values");
            foreach (var zones in (double[][])[values.BlueValues, values.OtherBlues, values.FamilyBlues, values.FamilyOtherBlues])
            {
                FuzzAssert.True(zones.Length % 2 == 0, "A list of zones is not made of pairs");
            }

            foreach (var value in values.BlueValues.Concat(values.OtherBlues).Concat(values.FamilyBlues).Concat(values.FamilyOtherBlues).Concat(values.StemSnapH).Concat(values.StemSnapV).Concat([values.BlueScale, values.BlueShift, values.BlueFuzz, values.StdHW, values.StdVW]))
            {
                FuzzAssert.True(double.IsFinite(value), $"A hinting value is {value}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCffHintSeeds()
    {
        foreach (var seed in GetFontSeeds())
        {
            if (seed.Name.EndsWith(".otf", StringComparison.Ordinal))
            {
                yield return (seed.Name, [0, .. seed.Data]);
                yield return ("instance-" + seed.Name, [6, .. seed.Data]);
            }
        }
    }

    /// <summary>
    /// Reads a CFF program on its own, as the ones embedded in PDF documents: the names, the CIDs and the codes give glyphs
    /// of the font, the names are together no longer than the program, the matrix is finite, and so are the outlines,
    /// whose contours are each closed once.
    /// </summary>
    [FuzzTarget("fonts-cff-program", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetCffProgramSeeds))]
    internal static void CffProgram(ReadOnlySpan<byte> data)
    {
        CffFont font;
        try
        {
            font = CffFont.Load(data);
        }
        catch (FontException)
        {
            return;
        }

        FuzzAssert.Equal(6, font.FontMatrix.Count, "A matrix has six values");
        FuzzAssert.True(font.FontMatrix.All(double.IsFinite), "A value of the matrix is not finite");
        for (var code = 0; code < 256; code++)
        {
            FuzzAssert.True((uint)font.GetGlyphByCode(code) < (uint)font.GlyphCount, "The encoding gives a glyph that is not in the font");
        }

        var names = new HashSet<string>(ReferenceEqualityComparer.Instance);
        var customNamesLength = 0L;
        for (var glyph = 0; glyph < font.GlyphCount; glyph++)
        {
            FuzzAssert.True((uint)font.GetGlyphByCid(glyph) < (uint)Math.Max(font.GlyphCount, glyph + 1), "A CID gives a glyph that is not in the font");
            if (font.GetGlyphName(glyph) is not { } name)
                continue;

            FuzzAssert.True(!font.IsCidKeyed, "A glyph of a CID-keyed font has a name");
            FuzzAssert.Equal(name, font.GetGlyphName(font.GetGlyphByName(name)), "The glyph of a name has another name");
            if (names.Add(name) && Array.IndexOf(CffStandardStrings.Names, name) < 0)
            {
                customNamesLength += name.Length;
            }
        }

        FuzzAssert.True(customNamesLength <= data.Length, $"The names of the glyphs have {customNamesLength} characters, more than the program");
        for (var glyph = 0; glyph < Math.Min(font.GlyphCount, 64); glyph++)
        {
            var sink = new ClosedContoursSink();
            var budget = new GlyphBudget(Limits);
            try
            {
                font.DecodeOutline(glyph, sink, ref budget);
            }
            catch (FontException)
            {
                continue;
            }

            FuzzAssert.True(!sink.IsOpen, $"The last contour of the glyph {glyph} is not closed");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCffProgramSeeds()
    {
        foreach (var seed in GetFontSeeds())
        {
            if (!seed.Name.EndsWith(".otf", StringComparison.Ordinal))
                continue;

            foreach (var face in FontLoader.Load(seed.Data, SharedEnvironment))
            {
                if (face.Outlines is FontOutlineKind.Cff && face.TryGetTable(FontTags.Cff, out var table))
                {
                    yield return (seed.Name, table.ToArray());
                    yield return ("subset-" + seed.Name, FontSubsetter.SubsetCff(face, [1, 2, 3], "ABCDEF+Fuzz"));
                }
            }
        }
    }

    private static int[] GetInstanceCoordinates(FontFace face, int selector)
    {
        var coordinates = new int[face.Axes.Length];
        for (var i = 0; i < coordinates.Length; i++)
        {
            var axis = face.Axes[i];
            coordinates[i] = ((selector >> (2 * (i % 4))) & 3) switch
            {
                0 => axis.Default,
                1 => axis.Minimum,
                2 => axis.Maximum,
                _ => (int)(((long)axis.Default + axis.Maximum) / 2),
            };
        }

        return coordinates;
    }

    /// <summary>
    /// Reads a <c>cvar</c> table: option bytes give the number of axes (1 to 4), the number of control values, and the
    /// normalized coordinates of the instance (16 bits each), then come the bytes of the table. The sums of the deltas
    /// must be finite, and none at the default instance, where every region has a scalar of zero, unless a tuple
    /// variation has a peak of zero on every axis: such a tuple ignores every axis, so it applies everywhere, the default
    /// included, as in HarfBuzz and FreeType.
    /// </summary>
    [FuzzTarget("fonts-cvar")]
    [FuzzSeedSource(nameof(GetControlValueVariationSeeds))]
    [FuzzDictionary(nameof(TupleVariationTokens))]
    internal static void ControlValueVariations(ReadOnlySpan<byte> data)
    {
        var axisCount = (FuzzReader.ReadByte(ref data) % 4) + 1;
        var controlValueCount = FuzzReader.ReadByte(ref data) * 4;
        var coordinates = new int[axisCount];
        for (var i = 0; i < axisCount; i++)
        {
            var value = (short)((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data));
            coordinates[i] = Math.Clamp((int)value, -FontInstance.TableOne, FontInstance.TableOne);
        }

        var sums = new double[controlValueCount];
        var budget = new GlyphBudget(Limits);
        try
        {
            CvarTable.AddDeltas(data, axisCount, coordinates, sums, ref budget);
        }
        catch (InvalidFontException)
        {
            return;
        }
        catch (FontResourceLimitException)
        {
            return;
        }

        foreach (var sum in sums)
        {
            FuzzAssert.True(double.IsFinite(sum), $"A control value has the delta {sum}");
        }

        var atDefault = new double[controlValueCount];
        budget = new GlyphBudget(Limits);
        CvarTable.AddDeltas(data, axisCount, new int[axisCount], atDefault, ref budget);
        FuzzAssert.True(atDefault.All(sum => sum == 0) || HasTupleWithoutAxes(data, axisCount), "The default instance has deltas");
    }

    /// <summary>
    /// Gets whether a <c>cvar</c> table that <see cref="CvarTable.AddDeltas"/> read has a tuple variation whose peak is
    /// zero on every axis. The headers of the tuple variations follow the header of the table: a size, a flags and
    /// index field, the peak, then the start and the end of an intermediate region.
    /// </summary>
    private static bool HasTupleWithoutAxes(ReadOnlySpan<byte> table, int axisCount)
    {
        var tupleCount = BinaryPrimitives.ReadUInt16BigEndian(table[4..]) & 0x0FFF;
        var header = 8;
        for (var tuple = 0; tuple < tupleCount; tuple++)
        {
            var index = BinaryPrimitives.ReadUInt16BigEndian(table[(header + 2)..]);
            var peak = table.Slice(header + 4, axisCount * 2);
            if (!peak.ContainsAnyExcept((byte)0))
                return true;

            header += 4 + (axisCount * 2) + ((index & 0x4000) != 0 ? axisCount * 4 : 0);
        }

        return false;
    }

    /// <summary>
    /// Runs TrueType programs from the input in a valid font: option bytes give the font, the size, the programs to
    /// replace and the glyph whose instructions are replaced, then come the font program, the control value program and
    /// the control values (each one a 16-bit big-endian length and its bytes), and the instructions of the glyph.
    /// </summary>
    [FuzzTarget("fonts-hinting-bytecode")]
    [FuzzSeedSource(nameof(GetBytecodeSeeds))]
    internal static void HintingBytecode(ReadOnlySpan<byte> data)
    {
        var bases = BytecodeBases.Value;
        var baseFont = bases[FuzzReader.ReadByte(ref data) % bases.Count];
        var size = ReadSize(FuzzReader.ReadByte(ref data));
        var flags = FuzzReader.ReadByte(ref data);
        var glyphChoice = FuzzReader.ReadByte(ref data);

        var tables = new SortedDictionary<uint, byte[]>(baseFont.Tables);
        var head = (byte[])tables[FontTags.Head].Clone();
        tables[FontTags.Head] = head;
        if ((flags & 0x10) != 0)
        {
            // Bit 3 of the flags of 'head': the size is rounded to a whole number of pixels
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(16), (ushort)(BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(16)) ^ 8));
        }

        if ((flags & 0x01) != 0)
        {
            // The sizes maxp declares for the state of the programs
            var maxp = (byte[])tables[FontTags.Maxp].Clone();
            tables[FontTags.Maxp] = maxp;
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(14), 2);
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(16), FuzzReader.ReadByte(ref data));
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(18), FuzzReader.ReadByte(ref data));
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(20), FuzzReader.ReadByte(ref data));
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(22), FuzzReader.ReadByte(ref data));
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(24), (ushort)(FuzzReader.ReadByte(ref data) * 4));
        }

        if ((flags & 0x02) != 0)
        {
            SetTable(tables, Fpgm, ReadSection(ref data));
        }

        if ((flags & 0x04) != 0)
        {
            SetTable(tables, Prep, ReadSection(ref data));
        }

        if ((flags & 0x08) != 0)
        {
            SetTable(tables, Cvt, ReadSection(ref data));
        }

        var glyph = baseFont.SimpleGlyphs[glyphChoice % baseFont.SimpleGlyphs.Length];
        var glyphs = (byte[][])baseFont.Glyphs.Clone();
        glyphs[glyph] = WithInstructions(glyphs[glyph], data.Length > ushort.MaxValue ? data[..ushort.MaxValue] : data);
        (tables[FontTags.Glyf], tables[FontTags.Loca]) = WriteGlyf(glyphs);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);

        var face = LoadSingle(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), "The font with the programs of the input");
        var hinted = new List<int> { glyph };
        hinted.AddRange(Enumerable.Range(0, Math.Min(face.GlyphCount, 8)).Where(other => other != glyph));
        CheckHinting(face, size, GlyphHinting.Full, hinted);
    }

    /// <summary>Subsets a font file, or an instance of it: option bytes give whether the instructions are kept, the glyphs to keep and the instance.</summary>
    [FuzzTarget("fonts-subset", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetSubsetSeeds))]
    internal static void Subset(byte flags, byte count, ReadOnlySpan<byte> data)
    {
        FontFace[] faces;
        try
        {
            faces = FontLoader.Load(data, SharedEnvironment);
        }
        catch (FontException)
        {
            return;
        }

        foreach (var face in faces.Take(2))
        {
            SubsetFace(face, keepHinting: (flags & 1) != 0, stride: ((flags >> 1) % 16) + 1, count: (count % 64) + 1);

            // The instances depend on the bits the other options do not use, with every end of the first axis
            for (var selector = 1; selector <= 3 && face.Axes.Length > 0; selector++)
            {
                if (TryGetInstance(face, selector | ((flags >> 5) << 2)) is { Instance: not null } instance)
                {
                    SubsetFace(instance, keepHinting: (flags & 1) != 0, stride: ((flags >> 1) % 16) + 1, count: (count % 64) + 1);
                }
            }
        }
    }

    /// <summary>
    /// Shapes a text with a font file: option bytes give the direction, the script, the language, the features and the
    /// size, then come the length of the text and a byte per character, which selects a character the font maps or one
    /// of <see cref="SpecialCharacters"/>, then the font.
    /// </summary>
    [FuzzTarget("fonts-shaping", MaxLength = 512 * 1024)]
    [FuzzSeedSource(nameof(GetShapingSeeds))]
    [FuzzDictionary(nameof(ShapingTokens))]
    internal static void Shaping(byte flags, byte scriptByte, byte featureBitsByte1, byte featureBitsByte2, byte pointSizeByte, byte lengthByte, ReadOnlySpan<byte> data)
    {
        var script = ShapingScripts[scriptByte % ShapingScripts.Length];
        var featureBits = (featureBitsByte1 << 8) | featureBitsByte2;
        var pointSize = ReadPointSize(pointSizeByte);
        var length = lengthByte % (MaxShapedCharacters + 1);
        var characters = data[..Math.Min(length, data.Length)];
        data = data[characters.Length..];

        FontFace[] faces;
        try
        {
            faces = FontLoader.Load(data, SharedEnvironment);
        }
        catch (FontException)
        {
            return;
        }

        // A feature of a part of the text only, when bit 6 is set
        var features = new List<ShapingFeature>();
        for (var i = 0; i < ShapingFeatures.Length; i++)
        {
            if ((featureBits & (1 << i)) != 0)
            {
                features.Add((flags & 0x40) != 0 && i % 2 == 0 ? ShapingFeatures[i] with { Start = 1, End = 4 } : ShapingFeatures[i]);
            }
        }

        var settings = new ShapingSettings(
            script,
            ShapingLanguages[(flags >> 4) & 3],
            IsRightToLeft: (flags & 0x01) != 0,
            IsVertical: (flags & 0x02) != 0,
            AreCharactersMirrored: (flags & 0x04) != 0,
            [.. features],
            pointSize);

        foreach (var face in faces.Take(2))
        {
            CheckLineMetrics(face);
            ShapeFace(face, characters, settings, compareWithCache: (flags & 0x08) != 0);
            CheckLayoutFeatures(face, script);
            CheckPlacedMarks(face);
            if ((flags & 0x80) != 0 && face.Axes.Length > 0 && TryGetInstance(face, InstanceOfMaximums) is { } instance)
            {
                ShapeFace(instance, characters, settings, compareWithCache: (flags & 0x08) != 0);
                CheckLayoutFeatures(instance, script);
            }
        }
    }

    /// <summary>
    /// Shapes a text with valid lookups of every type made from the input (<see cref="FontLookupProgram"/>), whose rules
    /// apply each other: an option byte gives the direction and whether the shaping with a cache is compared, then come the
    /// length of the text, a byte per run of characters, some of them long, and the lookups.
    /// </summary>
    [FuzzTarget("fonts-lookups", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLookupSeeds))]
    internal static void Lookups(byte flags, byte lengthByte, ReadOnlySpan<byte> data)
    {
        var length = Math.Min(lengthByte % (MaxShapedCharacters + 1), data.Length);
        var text = FontLookupProgram.WriteText(data[..length], longRun: 48);
        var tables = new SortedDictionary<uint, byte[]>(LookupBaseTables.Value);
        foreach (var (tag, table) in FontLookupProgram.Write(data[length..]))
        {
            tables[ShapingFeature.ToTag(tag)] = table;
        }

        var settings = new ShapingSettings(UnicodeScript.Latin, Languages: [], IsRightToLeft: (flags & 0x01) != 0, IsVertical: false, AreCharactersMirrored: false, Features: [], PointSize: 0);
        ShapeText(FontLoader.Load(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), SharedEnvironment)[0], text, settings, compareWithCache: (flags & 0x02) != 0);
    }

    /// <summary>
    /// Splits a text into the runs of the shaper: an option byte gives the direction of the paragraph, then comes the
    /// text. The runs, in the order of the text, must cover it without overlap, have one level and one script, and
    /// their order must be the one of the Unicode Bidirectional Algorithm.
    /// </summary>
    [FuzzTarget("fonts-split-runs")]
    [FuzzSeedSource(nameof(GetSplitRunsSeeds))]
    [FuzzDictionary(nameof(SplitRunsTokens))]
    internal static void SplitRuns(byte directionByte, string text)
    {
        var direction = (UnicodeBidiDirection)(directionByte % 3);
        var runs = TextShaper.SplitRuns(text, direction);

        // The levels of the line: its trailing white space has the level of the paragraph (rule L1)
        var levels = new byte[text.Length];
        var paragraphLevel = UnicodeBidi.ResolveLevels(text, direction, levels);
        UnicodeBidi.ResetLineLevels(text, paragraphLevel, levels);
        var logical = runs.OrderBy(run => run.Index).ToArray();
        var position = 0;
        foreach (var run in logical)
        {
            FuzzAssert.Equal(position, run.Index, "The runs cover the text without overlap");
            FuzzAssert.True(run.Length > 0, "A run is not empty");
            for (var i = run.Index; i < run.Index + run.Length; i++)
            {
                FuzzAssert.Equal(run.BidiLevel, levels[i], "A run has one level");
            }

            position += run.Length;
        }

        FuzzAssert.Equal(text.Length, position, "The runs cover the text");

        var scripts = new List<UnicodeScriptRun>();
        foreach (var scriptRun in Unicode.EnumerateScriptRuns(text))
        {
            scripts.Add(scriptRun);
        }

        foreach (var run in logical)
        {
            FuzzAssert.True(scripts.Exists(scriptRun => scriptRun.Index <= run.Index && run.Index + run.Length <= scriptRun.Index + scriptRun.Length && scriptRun.Script == run.Script), "A run is in one script run, and has its script");
        }

        // The runs are displayed in the order the algorithm gives to their levels
        var order = new int[logical.Length];
        UnicodeBidi.GetVisualOrder(logical.Select(run => run.BidiLevel).ToArray(), order);
        for (var i = 0; i < order.Length; i++)
        {
            FuzzAssert.Equal(logical[order[i]], runs[i], "The runs are in the order they are displayed");
        }
    }

    /// <summary>
    /// Cuts a text into the syllables of a model of complex scripts: an option byte gives the model, then a byte per
    /// character selects one of its characters. The matches from the start of each syllable, the matches found from the
    /// end of the text, and the matches from each syllable that switch to the others after some steps, give the same
    /// syllables.
    /// </summary>
    [FuzzTarget("fonts-syllables", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetSyllableSeeds))]
    [FuzzDictionary(nameof(SyllableTokens))]
    internal static void Syllables(byte modelByte, ReadOnlySpan<byte> data)
    {
        var model = modelByte % SyllableAlphabets.Length;
        var expected = FindSyllables(model, data, long.MaxValue);
        long[] steps = [-1, 0, modelByte * 4L];
        foreach (var maxSteps in steps)
        {
            var actual = FindSyllables(model, data, maxSteps);
            FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), $"The syllables are the same after {maxSteps} steps: {string.Join(' ', expected)} and {string.Join(' ', actual)}");
        }
    }

    /// <summary>
    /// Reorders the glyphs of a syllable in one pass: an option byte gives the reordering (the glyphs drawn before the
    /// base of the universal model, the sort of Myanmar, the matras of the Indic model, the subscript ro and the vowels of
    /// Khmer) and whether the clusters do not decrease, three bytes give the range, then two bytes per glyph give its class
    /// or its place, and its cluster. The glyphs and the clusters are those of the moves one at a time.
    /// </summary>
    [FuzzTarget("fonts-syllable-reordering", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetSyllableReorderingSeeds))]
    internal static void SyllableReordering(byte options, byte startByte, byte endByte, byte limitByte, ReadOnlySpan<byte> data)
    {
        var count = data.Length / 2;
        var buffer = new GlyphBuffer(Limits);
        var cluster = 0;
        for (var i = 0; i < count; i++)
        {
            var attribute = data[2 * i];
            cluster = (options & 0x80) != 0 ? cluster + (data[(2 * i) + 1] % 3) : data[(2 * i) + 1] % 8;
            buffer.Add((options % 3) == 0 ? UniversalReorderingCharacters[attribute % 3] : 0x1000 + i, cluster);
            buffer.Info[i].SyllablePosition = (byte)(attribute % IndicCategories.End);
            buffer.Info[i].LigatureComponent = (byte)(attribute >= 0xC0 ? 1 : 0);
        }

        var expected = new GlyphBuffer(Limits);
        if ((options & 0x40) != 0)
        {
            for (var i = 0; i < count; i++)
            {
                buffer.Info[i].SyllableCategory = KhmerReorderingCategories[data[2 * i] % KhmerReorderingCategories.Length];
            }

            var start = count == 0 ? 0 : startByte % count;
            var end = start + (endByte % (count - start + 1));
            var hasCfar = (limitByte & 1) != 0;
            CopyGlyphs(buffer, expected);
            MoveToStartOneAtATime(expected, start, end, hasCfar);
            KhmerShaper.MoveToStart(buffer, start, end, KhmerFirstBit, hasCfar);
            CheckReorderedGlyphs(expected, buffer);
            return;
        }

        switch (options % 3)
        {
            case 0:
            {
                UniversalShaper.FindSyllables(buffer.Info);
                var first = count == 0 ? 0 : startByte % count;
                var end = first + (endByte % (count - first + 1));
                CopyGlyphs(buffer, expected);
                MovePreBaseGlyphsOneAtATime(expected, first, end);
                UniversalShaper.MovePreBaseGlyphs(buffer, first, end);
                break;
            }

            case 1:
            {
                var start = count == 0 ? 0 : startByte % count;
                var end = start + (endByte % (count - start + 1));
                CopyGlyphs(buffer, expected);
                SortByPositionOneAtATime(expected, start, end);
                MyanmarShaper.SortByPosition(buffer, start, end);
                break;
            }

            default:
            {
                if (count < 3)
                    return;

                var start = startByte % (count - 2);
                var newPosition = start + 1 + (endByte % (count - start - 2));
                var limit = newPosition + 2 + (limitByte % (count - newPosition - 1));
                if (buffer.Info[newPosition].SyllablePosition == IndicCategories.PreMatra)
                {
                    buffer.Info[newPosition].SyllablePosition = IndicCategories.PreConsonant;
                }

                CopyGlyphs(buffer, expected);
                MovePreBaseMatrasOneAtATime(expected, start, newPosition, limit);
                IndicShaper.MovePreBaseMatras(buffer, start, newPosition, limit);
                break;
            }
        }

        CheckReorderedGlyphs(expected, buffer);
    }

    private static void CheckReorderedGlyphs(GlyphBuffer expected, GlyphBuffer buffer)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.Equal(expected.Info[i].Mask, buffer.Info[i].Mask, $"The features of the glyph {i} are not those of the moves one at a time");
            FuzzAssert.True(expected.Info[i].CodePoint == buffer.Info[i].CodePoint && expected.Info[i].Cluster == buffer.Info[i].Cluster && expected.Info[i].LigatureComponent == buffer.Info[i].LigatureComponent, $"The glyph {i} is {expected.Info[i].CodePoint:X4}={expected.Info[i].Cluster}, not {buffer.Info[i].CodePoint:X4}={buffer.Info[i].Cluster}");
        }
    }

    private static byte[] FindSyllables(int model, ReadOnlySpan<byte> data, long maxSteps)
    {
        var alphabet = SyllableAlphabets[model];
        var info = new GlyphInfo[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            var codePoint = alphabet[data[i] % alphabet.Length];
            info[i] = new GlyphInfo { CodePoint = codePoint, Category = UnicodeProperties.GetGeneralCategory(codePoint) };
        }

        switch (model)
        {
            case 0:
                IndicShaper.FindSyllables(info, maxSteps);
                break;

            case 1:
                KhmerShaper.FindSyllables(info, maxSteps);
                break;

            case 2:
                MyanmarShaper.FindSyllables(info, maxSteps);
                break;

            default:
                UniversalShaper.FindSyllables(info, maxSteps);
                break;
        }

        var syllables = new byte[info.Length];
        for (var i = 0; i < info.Length; i++)
        {
            syllables[i] = info[i].Syllable;
        }

        return syllables;
    }

    private static void CopyGlyphs(GlyphBuffer source, GlyphBuffer destination)
    {
        foreach (var glyph in source.Info)
        {
            destination.Add(glyph.CodePoint, glyph.Cluster);
            destination.Info[^1] = glyph;
        }
    }

    // The reorderings of the shaping models as they were written, one move at a time
    private static void MovePreBaseGlyphsOneAtATime(GlyphBuffer buffer, int first, int end)
    {
        var info = buffer.Info;
        var preBase = info.ToArray().FirstOrDefault(glyph => glyph.CodePoint == UniversalReorderingCharacters[1]).SyllableCategory;
        for (var i = first + 1; i < end; i++)
        {
            if (info[i].CodePoint == UniversalReorderingCharacters[1] && info[i].SyllableCategory == preBase && info[i].LigatureComponent == 0)
            {
                buffer.MergeClusters(first, i + 1);
                var moved = info[i];
                info[first..i].CopyTo(info[(first + 1)..]);
                info[first] = moved;
            }
        }
    }

    private static void SortByPositionOneAtATime(GlyphBuffer buffer, int start, int end)
    {
        var info = buffer.Info;
        for (var i = start + 1; i < end; i++)
        {
            var j = i;
            while (j > start && info[j - 1].SyllablePosition > info[i].SyllablePosition)
            {
                j--;
            }

            if (j == i)
                continue;

            buffer.MergeClusters(j, i + 1);
            var moved = info[i];
            info[j..i].CopyTo(info[(j + 1)..]);
            info[j] = moved;
        }
    }

    private static void MovePreBaseMatrasOneAtATime(GlyphBuffer buffer, int start, int newPosition, int limit)
    {
        var info = buffer.Info;
        for (var i = newPosition; i > start; i--)
        {
            if (info[i - 1].SyllablePosition != IndicCategories.PreMatra)
                continue;

            var matra = info[i - 1];
            info[i..(newPosition + 1)].CopyTo(info[(i - 1)..]);
            info[newPosition] = matra;
            buffer.MergeClusters(newPosition, limit);
            newPosition--;
        }
    }

    private static void MoveToStartOneAtATime(GlyphBuffer buffer, int start, int end, bool hasCfar)
    {
        var info = buffer.Info;
        var (coeng, ro, vowel) = (KhmerReorderingCategories[1], KhmerReorderingCategories[2], KhmerReorderingCategories[3]);
        _ = KhmerShaper.Plan.TryGet(ShapingFeature.ToTag("pref"), out _, out var pref);
        _ = KhmerShaper.Plan.TryGet(ShapingFeature.ToTag("cfar"), out _, out var cfar);
        var subscripts = 0;
        for (var i = start + 1; i < end; i++)
        {
            if (info[i].SyllableCategory == coeng && subscripts <= 2 && i + 1 < end)
            {
                subscripts++;
                if (info[i + 1].SyllableCategory != ro)
                    continue;

                info[i].Mask |= 1u << (KhmerFirstBit + pref);
                info[i + 1].Mask |= 1u << (KhmerFirstBit + pref);
                buffer.MergeClusters(start, i + 2);
                var pair = info[i..(i + 2)].ToArray();
                info[start..i].CopyTo(info[(start + 2)..]);
                pair.CopyTo(info[start..]);
                if (hasCfar)
                {
                    foreach (ref var following in info[(i + 2)..end])
                    {
                        following.Mask |= 1u << (KhmerFirstBit + cfar);
                    }
                }

                subscripts = 2;
            }
            else if (info[i].SyllableCategory == vowel)
            {
                buffer.MergeClusters(start, i + 1);
                var moved = info[i];
                info[start..i].CopyTo(info[(start + 1)..]);
                info[start] = moved;
            }
        }
    }

    private static byte[] GetKhmerReorderingCategories()
    {
        // A consonant, the coeng, the ro and a vowel drawn before the syllable
        GlyphInfo[] info = [new() { CodePoint = 0x1780 }, new() { CodePoint = 0x17D2 }, new() { CodePoint = 0x179A }, new() { CodePoint = 0x17C1 }];
        KhmerShaper.FindSyllables(info);
        return [.. info.Select(glyph => glyph.SyllableCategory)];
    }

    // The seeds of the syllable target: the runs of the unit tests, and every character of each model
    private static IEnumerable<(string Name, byte[] Data)> GetSyllableSeeds()
    {
        (string Name, byte Model, byte[] Prefix, byte[] Repeated)[] runs =
        [
            ("indic-zwj", 0, [0], [11]),
            ("indic-zwnj", 0, [0], [10]),
            ("indic-halant-zwj", 0, [0], [5, 11]),
            ("indic-zwnj-matra", 0, [], [10, 3]),
            ("khmer-zwnj", 1, [0], [11]),
            ("khmer-coeng-zwj", 1, [0], [3, 12]),
            ("myanmar-zwj", 2, [0], [19]),
            ("universal-hieroglyph-format", 3, [], [21]),
            ("universal-bracket", 3, [0], [22]),
            ("universal-pre-base", 3, [15], [16]),
        ];

        foreach (var run in runs)
        {
            yield return (run.Name, [run.Model, .. run.Prefix, .. Enumerable.Repeat(run.Repeated, 400 / run.Repeated.Length).SelectMany(bytes => bytes)]);
        }

        for (byte model = 0; model < SyllableAlphabets.Length; model++)
        {
            var characters = Enumerable.Range(0, SyllableAlphabets[model].Length).Select(index => (byte)index).ToArray();
            yield return ($"characters-{model}", [model, .. characters, .. characters.Reverse(), .. characters.SelectMany(index => new[] { index, index })]);
        }
    }

    // The seeds of the reordering target: each reordering, with clusters that do not decrease and with others
    private static IEnumerable<(string Name, byte[] Data)> GetSyllableReorderingSeeds()
    {
        for (byte options = 0; options < 8; options++)
        {
            var glyphs = Enumerable.Range(0, 40).SelectMany(i => new[] { (byte)((i * 7) + (i % 3 == 0 ? 2 : 0)), (byte)(i * 5) }).ToArray();
            var value = options switch { < 3 => options, < 6 => (byte)(0x80 | (options - 3)), 6 => (byte)0x40, _ => (byte)0xC0 };
            yield return ($"reordering-{value:X2}", [value, 3, 30, 40, .. glyphs]);
        }
    }

    // The metrics of a line are the ones of one of the tables that declare them, in the order of precedence
    private static void CheckLineMetrics(FontFace face)
    {
        var metrics = face.GetLineMetrics();
        var expected = (face.HasOs2 && face.UseTypoMetrics) || ((face.HorizontalAscender, face.HorizontalDescender) == (0, 0) && face.HasOs2 && (face.TypoAscender, face.TypoDescender) != (0, 0))
            ? new FontLineMetrics(face.TypoAscender, face.TypoDescender, face.TypoLineGap)
            : (face.HorizontalAscender, face.HorizontalDescender) != (0, 0)
                ? new FontLineMetrics(face.HorizontalAscender, face.HorizontalDescender, face.HorizontalLineGap)
                : new FontLineMetrics(face.WinAscent, -face.WinDescent, 0);
        FuzzAssert.Equal(expected, metrics, "The metrics of a line come from the table the font designates");
    }

    private static void ShapeFace(FontFace face, ReadOnlySpan<byte> characters, ShapingSettings settings, bool compareWithCache)
    {
        int[] mapped;
        try
        {
            mapped = GetMappedCharacters(face);
        }
        catch (FontException)
        {
            return;
        }

        var text = new System.Text.StringBuilder();
        foreach (var value in characters)
        {
            if (value >= 0xF0 || mapped.Length == 0)
            {
                text.Append(SpecialCharacters[value % SpecialCharacters.Length]);
                continue;
            }

            // A character of the BMP is appended as it is: a font can map a surrogate
            var codePoint = mapped[value % mapped.Length];
            if (codePoint > 0xFFFF)
            {
                text.Append(char.ConvertFromUtf32(codePoint));
            }
            else
            {
                text.Append((char)codePoint);
            }
        }

        ShapeText(face, text.ToString(), settings, compareWithCache);
    }

    // Shapes a text in every way that must give the same glyphs
    private static void ShapeText(FontFace face, string shapedText, ShapingSettings settings, bool compareWithCache)
    {
        var allocator = SharedEnvironment.CreateAllocator("fuzz");
        using var scratch = new GlyphScratch(allocator);
        var buffer = new GlyphBuffer(Limits);
        var expected = Shape(buffer, face, shapedText, settings, scratch, cache: null);
        if (expected.Glyphs is not null)
        {
            CheckShapedGlyphs(face, shapedText, settings, expected);
        }

        // The passes of the substitutions without context write their glyphs to a second array, and those of the contextual
        // lookups leave a gap: changing the glyphs in place gives every field of every glyph, and the same error
        var inPlace = new GlyphBuffer(Limits) { DisablesOutput = true };
        var inPlaceOutcome = Shape(inPlace, face, shapedText, settings, scratch, cache: null);
        FuzzAssert.Equal(expected.Error, inPlaceOutcome.Error, "Shaping in place does not fail as shaping with an output");
        if (expected.Glyphs is not null && inPlaceOutcome.Glyphs is not null)
        {
            FuzzAssert.True(inPlace.Info.SequenceEqual(buffer.Info, EqualityComparer<GlyphInfo>.Default), "Shaping in place does not give the glyphs of shaping with an output");
            FuzzAssert.True(inPlaceOutcome.Positions.AsSpan().SequenceEqual(expected.Positions), "Shaping in place does not give the positions of shaping with an output");
        }

        CheckEmptyRange(face, shapedText, settings, scratch, expected);

        // The searches of a lookup go on where the ones before them stopped: reading every glyph gives the same glyphs, for
        // more operations
        var everyGlyph = new GlyphBuffer(Limits) { ReadsEveryGlyph = true };
        var everyGlyphOutcome = Shape(everyGlyph, face, shapedText, settings, scratch, cache: null);
        if (expected.Glyphs is not null && everyGlyphOutcome.Glyphs is not null)
        {
            FuzzAssert.True(everyGlyph.Info.SequenceEqual(buffer.Info, EqualityComparer<GlyphInfo>.Default), "Reading every glyph a lookup passes over does not give the glyphs of shaping");
            FuzzAssert.True(everyGlyphOutcome.Positions.AsSpan().SequenceEqual(expected.Positions), "Reading every glyph a lookup passes over does not give the positions of shaping");
        }

        if (!compareWithCache)
            return;

        // The second run uses the plan the first one kept, in a buffer that was cleared,
        // and the last run keeps the kerning of two pairs only: the lookups are applied to the others
        var cache = new ShapingCache();
        var unsafeToBreak = GetUnsafeToBreak(buffer);
        for (var run = 0; run < 3; run++)
        {
            if (run == 2)
            {
                cache = new ShapingCache { MaxKerningPairs = 2 };
            }

            buffer.Clear();
            var actual = Shape(buffer, face, shapedText, settings, scratch, cache);
            FuzzAssert.Equal(expected.Error, actual.Error, $"The run {run} with a cache does not fail as the run without one");
            if (expected.Glyphs is not null && actual.Glyphs is not null)
            {
                FuzzAssert.Equal(expected.Glyphs.Length, actual.Glyphs.Length, $"The run {run} with a cache does not have the glyphs of the run without one");
                FuzzAssert.True(expected.Glyphs.AsSpan().SequenceEqual(actual.Glyphs), $"The run {run} with a cache does not have the glyphs of the run without one");
                FuzzAssert.True(expected.Positions.AsSpan().SequenceEqual(actual.Positions), $"The run {run} with a cache does not have the positions of the run without one");
                FuzzAssert.True(unsafeToBreak.AsSpan().SequenceEqual(GetUnsafeToBreak(buffer)), $"The run {run} with a cache is not safe to break where the run without one is");
            }
        }
    }

    private static bool[] GetUnsafeToBreak(GlyphBuffer buffer)
    {
        var result = new bool[buffer.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = buffer.Info[i].IsUnsafeToBreak;
        }

        return result;
    }

    /// <summary>
    /// Checks the lookups of the features of a script, which the plans and the queries read together, against the ones
    /// read one by one: the lookups of each feature the language system lists, or of the feature that replaces it in the
    /// instance.
    /// </summary>
    private static void CheckLayoutFeatures(FontFace face, UnicodeScript script)
    {
        Span<uint> scripts = stackalloc uint[OpenTypeScript.MaxTagCount];
        scripts = scripts[..OpenTypeScript.GetTags(script, scripts)];
        foreach (var isPositioning in new[] { false, true })
        {
            var data = isPositioning ? face.GposData.Span : face.GsubData.Span;
            if ((isPositioning ? face.Gpos : face.Gsub) is not { } table)
                continue;

            ReadOnlySpan<int> coordinates = face.Instance is { } instance ? instance.Coordinates : default;
            try
            {
                var system = table.FindLanguageSystem(data, scripts, languages: []);
                if (system == 0)
                    continue;

                var substitutions = table.FindFeatureSubstitutions(data, coordinates);
                var remaining = MaxComparedLookups;
                var tags = new HashSet<uint>();
                var count = Math.Min(LayoutTable.GetFeatureCount(data, system), MaxComparedLookups);
                for (var i = 0; i < count; i++)
                {
                    var tag = table.GetFeatureTag(data, LayoutTable.GetFeatureIndex(data, system, i));
                    if (!tags.Add(tag))
                        continue;

                    var actual = new LayoutFeatures(table, data, coordinates).GetLookups(system, tag);
                    if (ReadFeatureLookups(table, data, system, tag, substitutions, ref remaining) is not { } expected)
                        break;

                    FuzzAssert.True(expected.SequenceEqual(actual), "The lookups of a feature are not the ones read one by one");
                }
            }
            catch (FontException)
            {
                // A table is read when it is used: a feature can be malformed or name too many lookups
            }
        }
    }

    /// <summary>Reads the lookups of a feature one by one; <see langword="null"/> when they are too many.</summary>
    private static SortedSet<int>? ReadFeatureLookups(LayoutTable table, ReadOnlySpan<byte> data, int system, uint tag, int substitutions, ref int remaining)
    {
        var result = new SortedSet<int>();
        var lookupCount = table.GetLookupCount(data);
        for (var i = 0; i < LayoutTable.GetFeatureCount(data, system); i++)
        {
            var feature = LayoutTable.GetFeatureIndex(data, system, i);
            if (table.GetFeatureTag(data, feature) != tag)
                continue;

            var count = table.GetFeatureLookupCount(data, feature, substitutions);
            remaining -= count + 1;
            if (remaining < 0)
                return null;

            for (var j = 0; j < count; j++)
            {
                if (table.GetFeatureLookup(data, feature, j, substitutions) is var lookup && lookup < lookupCount)
                {
                    result.Add(lookup);
                }
            }
        }

        return result;
    }

    // A feature the caller sets for none of the characters has the value of a run that does not name it: the features
    // of every run, those of the shaping models, and one that is off
    private static void CheckEmptyRange(FontFace face, string text, ShapingSettings settings, GlyphScratch scratch, ShapingOutcome expected)
    {
        var tag = ShapingFeature.ToTag(RangeFeatures[(text.Length + settings.Features.Length) % RangeFeatures.Length]);
        if (expected.Glyphs is null || settings.Features.Any(feature => feature.Tag == tag))
            return;

        var feature = new ShapingFeature(tag, text.Length % 3, text.Length, text.Length + 1);
        var actual = Shape(new GlyphBuffer(Limits), face, text, settings with { Features = [.. settings.Features, feature] }, scratch, cache: null);

        // The lookups of a feature that is off are counted as soon as the caller names it
        if (actual.Glyphs is null)
            return;

        FuzzAssert.True(expected.Glyphs.AsSpan().SequenceEqual(actual.Glyphs), $"The feature {tag:X8} set for no character changes the glyphs");
        FuzzAssert.True(expected.Positions.AsSpan().SequenceEqual(actual.Positions), $"The feature {tag:X8} set for no character changes the positions");
    }

    private static ShapingOutcome Shape(GlyphBuffer buffer, FontFace face, string text, ShapingSettings settings, GlyphScratch scratch, ShapingCache? cache)
    {
        try
        {
            TextShaper.AddText(buffer, text);
            TextShaper.Shape(buffer, face, settings.Script, settings.Languages, settings.IsRightToLeft, settings.Features, settings.IsVertical, settings.IsVertical ? scratch : null, cache, settings.AreCharactersMirrored, settings.PointSize);
        }
        catch (FontException ex)
        {
            return new ShapingOutcome(ex.GetType().Name, Glyphs: null, Positions: []);
        }

        FuzzAssert.Equal(buffer.Length, buffer.Positions.Length, "The glyphs of a shaped run do not all have a position");
        var glyphs = new (int Glyph, int Cluster)[buffer.Length];
        var positions = new (int, int, int, int, int, byte)[buffer.Length];
        for (var i = 0; i < buffer.Length; i++)
        {
            var info = buffer.Info[i];
            var position = buffer.Positions[i];
            glyphs[i] = (info.Glyph, info.Cluster);
            positions[i] = (position.XAdvance, position.YAdvance, position.XOffset, position.YOffset, position.AttachmentChain, position.AttachmentType);
        }

        return new ShapingOutcome(Error: null, glyphs, positions);
    }

    /// <summary>A font without positioning tables gets its marks placed on their letters: they do not move the pen, whatever the classes of the glyphs of the font.</summary>
    private static void CheckPlacedMarks(FontFace face)
    {
        if (face.TryGetTable(FontTags.Gpos, out _) || face.TryGetTable(FontTags.Kerx, out _) || face.TryGetTable(FontTags.Morx, out _))
            return;

        foreach (var mark in (ReadOnlySpan<char>)['\u0301', '\u0323', '\u0345'])
        {
            var buffer = new GlyphBuffer(face.Data.Limits);
            TextShaper.AddText(buffer, "x" + mark + "x");
            try
            {
                TextShaper.Shape(buffer, face, UnicodeScript.Latin, languages: [], isRightToLeft: false, []);
            }
            catch (FontException)
            {
                return;
            }

            // The font may substitute the glyphs
            if (buffer.Length == 3 && buffer.Info[1].CodePoint == mark)
            {
                FuzzAssert.Equal((0, 0), (buffer.Positions[1].XAdvance, buffer.Positions[1].YAdvance), $"The advance of the mark {(int)mark:X4}");
            }
        }
    }

    private static void CheckShapedGlyphs(FontFace face, string text, ShapingSettings settings, ShapingOutcome outcome)
    {
        // The clusters are the indexes of the first code unit of the characters AddText adds
        var starts = new HashSet<int>();
        for (var index = 0; index < text.Length;)
        {
            starts.Add(index);
            System.Text.Rune.DecodeFromUtf16(text.AsSpan(index), out _, out var consumed);
            index += consumed;
        }

        var glyphs = outcome.Glyphs!;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var (glyph, cluster) = glyphs[i];

            // A substitution may name a glyph identifier the font does not have, as HarfBuzz keeps it: it is drawn as the glyph 0
            FuzzAssert.True(glyph is >= 0 and <= ushort.MaxValue, $"The shaper gives the glyph {glyph} ({face.GlyphCount} glyphs)");
            FuzzAssert.True(starts.Contains(cluster), $"The shaper gives the cluster {cluster}, which is not a character of the text of {text.Length} code units");
            if (i > 0)
            {
                var previous = glyphs[i - 1].Cluster;
                FuzzAssert.True(settings.IsRightToLeft ? cluster <= previous : cluster >= previous, $"The cluster {cluster} of the glyph {i} is out of the order of the run after the cluster {previous}");
            }
        }
    }

    /// <summary>Gets the first characters the font maps to a glyph, in the order of their code points.</summary>
    private static int[] GetMappedCharacters(FontFace face)
    {
        if (!face.TryGetTable(FontTags.Cmap, out var table))
            return [];

        var ranges = CmapTable.Read(table, face.GlyphCount).GetCoveredRanges();
        var characters = new List<int>();
        for (var i = 0; i + 1 < ranges.Length && characters.Count < MaxMappedCharacters; i += 2)
        {
            for (var codePoint = ranges[i]; codePoint <= ranges[i + 1] && characters.Count < MaxMappedCharacters; codePoint++)
            {
                characters.Add(codePoint);
            }
        }

        return [.. characters];
    }

    private static double ReadPointSize(byte value) => value switch
    {
        // Unknown, the sizes of text, and the large sizes, up to those of the last track entries of a trak table
        0 => 0,
        < 0x80 => value,
        _ => (value - 0x7F) * 16,
    };

    private static void CheckHinting(FontFace face, double size, GlyphHinting mode, List<int> glyphs)
    {
        var allocator = SharedEnvironment.CreateAllocator("fuzz");
        using var scratch = new GlyphScratch(allocator);
        GlyphOutcome[] forward;
        GlyphHinting hinting;
        double hintedSize;
        using (var first = CreateHinter(face, size, mode, scratch, allocator, out _))
        {
            if (first is null)
                return;

            hinting = first.Hinting;
            hintedSize = first.Size;
            FuzzAssert.True(mode == GlyphHinting.Full ? hinting is GlyphHinting.Full or GlyphHinting.Light : hinting == mode, $"The hinter hints with {hinting} when {mode} is asked for");
            forward = [.. glyphs.Select(glyph => Decode(first, glyph, scratch))];

            // The hinter restores the state the control value program left before each glyph
            for (var i = glyphs.Count - 1; i >= 0; i--)
            {
                CheckSameOutcome(forward[i], Decode(first, glyphs[i], scratch), $"The hinted outline of the glyph {glyphs[i]} depends on the glyphs hinted before it");
            }
        }

        for (var i = 0; i < glyphs.Count; i++)
        {
            if (forward[i].Error is not null)
                continue;

            // (the hinter draws the bitmap of one bit per pixel the font has for the size, as the outline at this size)
            var unhinted = DecodeUnhinted(face, glyphs[i], hintedSize, scratch);
            if (unhinted.Error is null)
            {
                FuzzAssert.Equal(unhinted.Contours, forward[i].Contours, $"The hinted outline of the glyph {glyphs[i]} does not have the contours of the outline");
            }
        }

        // A second hinter rents the storage the first one gave back, without clearing it
        using (var second = CreateHinter(face, size, mode, scratch, allocator, out var error))
        {
            if (second is null)
            {
                FuzzAssert.Fail($"A second hinter cannot be created: {error}");
                return;
            }

            FuzzAssert.Equal(hinting, second.Hinting, "A second hinter hints differently");
            for (var i = 0; i < glyphs.Count; i++)
            {
                CheckSameOutcome(forward[i], Decode(second, glyphs[i], scratch), $"A second hinter gives another outline for the glyph {glyphs[i]}");
            }
        }
    }

    private static GlyphHinter? CreateHinter(FontFace face, double size, GlyphHinting mode, GlyphScratch scratch, FontAllocator allocator, out string? error)
    {
        try
        {
            error = null;
            return GlyphHinter.Create(face, size, mode, scratch, allocator);
        }
        catch (FontException ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    private static GlyphOutcome Decode(GlyphHinter hinter, int glyph, GlyphScratch scratch)
    {
        var sink = new RecordingSink();
        var budget = new GlyphBudget(Limits);
        try
        {
            var advance = hinter.DecodeOutline(glyph, sink, scratch, ref budget);
            FuzzAssert.True(double.IsFinite(advance), $"The advance of the glyph {glyph} is {advance}");
            if (hinter.Hinting == GlyphHinting.Full)
            {
                FuzzAssert.Equal(Math.Round(advance, MidpointRounding.AwayFromZero), advance, $"The advance of the glyph {glyph} is not a whole number of pixels");
            }

            return new GlyphOutcome(Error: null, advance, [.. sink.Values], sink.Contours);
        }
        catch (FontException ex)
        {
            return new GlyphOutcome(ex.GetType().Name, Advance: 0, [], Contours: 0);
        }
    }

    private static GlyphOutcome DecodeUnhinted(FontFace face, int glyph, double size, GlyphScratch scratch)
    {
        var sink = new RecordingSink();
        var budget = new GlyphBudget(Limits);
        try
        {
            face.DecodeOutline(glyph, size, sink, scratch, ref budget);
            return new GlyphOutcome(Error: null, Advance: 0, [.. sink.Values], sink.Contours);
        }
        catch (FontException ex)
        {
            return new GlyphOutcome(ex.GetType().Name, Advance: 0, [], Contours: 0);
        }
    }

    private static void CheckSameOutcome(GlyphOutcome expected, GlyphOutcome actual, string message)
    {
        FuzzAssert.Equal(expected.Error, actual.Error, message);
        FuzzAssert.Equal(expected.Advance, actual.Advance, message);
        FuzzAssert.Equal(expected.Path.Length, actual.Path.Length, message);
        FuzzAssert.True(expected.Path.AsSpan().SequenceEqual(actual.Path), message);
    }

    private static List<int> GetHintedGlyphs(FontFace face)
    {
        var glyphs = new List<int>();
        for (var glyph = 0; glyph < Math.Min(face.GlyphCount, MaxHintedGlyphs - 6); glyph++)
        {
            glyphs.Add(glyph);
        }

        foreach (var codePoint in "Aag@\u00E9")
        {
            try
            {
                var glyph = face.MapCodePoint(codePoint);
                if (!glyphs.Contains(glyph))
                {
                    glyphs.Add(glyph);
                }
            }
            catch (FontException)
            {
            }
        }

        // The last glyph, and a glyph the font does not have
        if (face.GlyphCount > 0 && !glyphs.Contains(face.GlyphCount - 1))
        {
            glyphs.Add(face.GlyphCount - 1);
        }

        glyphs.Add(face.GlyphCount);
        return glyphs;
    }

    private static void SubsetFace(FontFace face, bool keepHinting, int stride, int count)
    {
        var requested = new List<int> { -1, face.GlyphCount, int.MaxValue };
        foreach (var codePoint in "AZae\u00E9fi\u672C")
        {
            try
            {
                requested.Add(face.MapCodePoint(codePoint));
            }
            catch (FontException)
            {
            }
        }

        for (int i = 0, glyph = 1; i < count && glyph < face.GlyphCount; i++, glyph += stride)
        {
            requested.Add(glyph);
        }

        SortedSet<int> closure;
        try
        {
            closure = FontSubsetter.GetClosure(face, requested);
        }
        catch (FontException)
        {
            return;
        }

        FuzzAssert.True(closure.Contains(0), "The closure does not have the glyph 0");
        foreach (var glyph in closure)
        {
            FuzzAssert.True(glyph == 0 || (glyph > 0 && glyph < face.GlyphCount), $"The closure has the glyph {glyph}, which the font does not have ({face.GlyphCount} glyphs)");
        }

        foreach (var glyph in requested.Where(glyph => glyph >= 0 && glyph < face.GlyphCount))
        {
            FuzzAssert.True(closure.Contains(glyph), $"The closure does not have the requested glyph {glyph}");
        }

        try
        {
            FuzzAssert.True(FontSubsetter.GetClosure(face, closure).SetEquals(closure), "The closure of the closure has other glyphs");
        }
        catch (FontException ex)
        {
            FuzzAssert.Fail($"The closure of the closure throws: {ex.GetType().Name}: {ex.Message}");
        }

        switch (face.Outlines)
        {
            case FontOutlineKind.Cff2:
            case FontOutlineKind.TrueType when face.Instance is not null:
                SubsetInstance(face, requested, closure, keepHinting);
                break;

            case FontOutlineKind.TrueType:
                SubsetTrueType(face, requested, closure, keepHinting);
                break;

            case FontOutlineKind.Cff:
                SubsetCff(face, requested, closure);
                break;

            default:
                CheckThrows<ArgumentException>(() => FontSubsetter.SubsetTrueType(face, requested), $"SubsetTrueType accepts a face with {face.Outlines} outlines");
                CheckThrows<ArgumentException>(() => FontSubsetter.SubsetCff(face, requested, "ABCDEF+Fuzz"), $"SubsetCff accepts a face with {face.Outlines} outlines");
                break;
        }
    }

    /// <summary>
    /// Subsets an instance of a variable font, or a font with CFF2 outlines: the result is a static font, whose glyphs have
    /// the box of those of the face, rounded, or are empty when those of the face cannot be read or described.
    /// </summary>
    private static void SubsetInstance(FontFace face, List<int> requested, SortedSet<int> closure, bool keepHinting)
    {
        var isTrueType = face.Outlines == FontOutlineKind.TrueType;
        var tables = new SortedDictionary<uint, byte[]>();
        byte[] program;
        try
        {
            program = isTrueType ? FontSubsetter.SubsetTrueType(face, requested, keepHinting) : FontSubsetter.SubsetCff(face, requested, "ABCDEF+Fuzz");
        }
        catch (FontException)
        {
            return;
        }

        foreach (var (tag, table) in CopyTables(face))
        {
            if (tag is FontTags.Cmap or FontTags.Head or FontTags.Hhea or FontTags.Maxp or FontTags.Hmtx)
            {
                tables[tag] = table;
            }
        }

        if (isTrueType)
        {
            foreach (var (tag, table) in ReadTables(program))
            {
                FuzzAssert.True(tag is not (FontTags.Fvar or FontTags.Gvar or FontTags.Avar or FontTags.Hvar or FontTags.Mvar), "The subset of an instance has a table of variations");
                tables[tag] = table;
            }
        }
        else
        {
            tables[FontTags.Cff] = program;
        }

        var subset = LoadSingle(FontSubsetter.WriteSfnt(isTrueType ? FontTags.TrueType : FontTags.OpenTypeCff, tables), "The subset of the instance");
        FuzzAssert.Equal(face.GlyphCount, subset.GlyphCount, "The subset of the instance does not have the glyphs of the font");
        using var scratch = new GlyphScratch(SharedEnvironment.CreateAllocator("fuzz"));

        // The advances cost less than the subset did: they fit in the budget of the font
        var fontBudget = GlyfInstanceWriter.CreateFontBudget(face);
        foreach (var glyph in closure)
        {
            if (isTrueType)
            {
                FuzzAssert.Equal(GlyfInstanceWriter.GetAdvance(face, glyph, ref fontBudget), subset.GetAdvanceWidth(glyph), $"The subset of the instance changes the advance of the glyph {glyph}");
            }

            GlyphBox? expected = null;
            var isMalformed = false;
            try
            {
                expected = DecodeBounds(face, glyph, scratch);
            }
            catch (FontException)
            {
                isMalformed = true;
            }

            var subsetBox = DecodeBounds(subset, glyph, scratch);
            if (isMalformed || expected is not { } bounds)
            {
                // The points of a glyph without curve have no box, and may be written
                FuzzAssert.True(subsetBox is null || !isMalformed, $"The subset of the instance has the glyph {glyph}, which is malformed");
                continue;
            }

            if (isTrueType && subsetBox is { } written)
            {
                // The subset declares the box of the points it writes, and the outline and its box are placed by the same bearing
                FuzzAssert.True(subset.TryGetGlyphBounds(glyph, scratch, out var declared), $"The glyph {glyph} of the subset of the instance has an outline without box");
                FuzzAssert.True(declared.XMin <= written.XMin && declared.YMin <= written.YMin && declared.XMax >= written.XMax && declared.YMax >= written.YMax, $"The outline of the glyph {glyph} of the subset of the instance is not in its box: {written}, {declared}");
            }

            // The differences between the points of a glyph in this range can always be described
            const int MaxCoordinate = 16000;
            if (subsetBox is not { } actual)
            {
                FuzzAssert.True(Math.Max(Math.Max(Math.Abs((long)bounds.XMin), Math.Abs((long)bounds.YMin)), Math.Max(Math.Abs((long)bounds.XMax), Math.Abs((long)bounds.YMax))) > MaxCoordinate, $"The subset of the instance does not have the glyph {glyph}");
                continue;
            }

            FuzzAssert.True(
                Math.Abs(bounds.XMin - actual.XMin) <= 1 && Math.Abs(bounds.YMin - actual.YMin) <= 1 && Math.Abs(bounds.XMax - actual.XMax) <= 1 && Math.Abs(bounds.YMax - actual.YMax) <= 1,
                $"The subset of the instance changes the bounds of the glyph {glyph}: {bounds}, {actual}");
        }

        if (isTrueType)
        {
            var again = ReadTables(FontSubsetter.SubsetTrueType(subset, closure, keepHinting));
            FuzzAssert.True(again[FontTags.Glyf].AsSpan().SequenceEqual(tables[FontTags.Glyf]), "Subsetting the subset of the instance gives another 'glyf' table");
        }
    }

    /// <summary>Gets the box of the outline of a glyph; the box the glyph declares, that <see cref="FontFace.TryGetGlyphBounds"/> can return, is not read.</summary>
    private static GlyphBox? DecodeBounds(FontFace face, int glyph, GlyphScratch scratch)
    {
        var sink = new GlyphBoundsSink();
        var budget = new GlyphBudget(Limits);
        face.DecodeOutline(glyph, sink, scratch, ref budget);
        return sink.IsEmpty ? null : new GlyphBox((int)Math.Floor(sink.MinX), (int)Math.Floor(sink.MinY), (int)Math.Ceiling(sink.MaxX), (int)Math.Ceiling(sink.MaxY));
    }

    private static void SubsetTrueType(FontFace face, List<int> requested, SortedSet<int> closure, bool keepHinting)
    {
        CheckThrows<ArgumentException>(() => FontSubsetter.SubsetCff(face, requested, "ABCDEF+Fuzz"), "SubsetCff accepts a face with TrueType outlines");

        byte[] program;
        try
        {
            program = FontSubsetter.SubsetTrueType(face, requested, keepHinting);
        }
        catch (FontException)
        {
            return;
        }

        // The other tables of the font are added to read the subset as a font
        var programTables = ReadTables(program);
        var tables = CopyTables(face);
        foreach (var (tag, table) in programTables)
        {
            tables[tag] = table;
        }

        var subset = LoadSingle(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), "The subset");
        CompareGlyphs(face, subset, closure);

        // Subsetting the subset to the same glyphs copies the same glyphs
        byte[] again;
        try
        {
            again = FontSubsetter.SubsetTrueType(subset, closure, keepHinting);
        }
        catch (FontException ex)
        {
            FuzzAssert.Fail($"The subset cannot be subset again: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        // The glyphs are copied as they are when the instructions are kept. Removing them is not stable for a glyph whose
        // instructions run past its end: the padding the subset adds after it can make them fit.
        if (!keepHinting)
            return;

        var againTables = ReadTables(again);
        FuzzAssert.True(againTables[FontTags.Glyf].AsSpan().SequenceEqual(programTables[FontTags.Glyf]), "Subsetting the subset gives another 'glyf' table");
        FuzzAssert.True(againTables[FontTags.Loca].AsSpan().SequenceEqual(programTables[FontTags.Loca]), "Subsetting the subset gives another 'loca' table");
    }

    private static void SubsetCff(FontFace face, List<int> requested, SortedSet<int> closure)
    {
        CheckThrows<ArgumentException>(() => FontSubsetter.SubsetTrueType(face, requested), "SubsetTrueType accepts a face with CFF outlines");

        byte[] cff;
        try
        {
            cff = FontSubsetter.SubsetCff(face, requested, "ABCDEF+Fuzz");
        }
        catch (FontException)
        {
            return;
        }

        var tables = CopyTables(face);
        tables[FontTags.Cff] = cff;
        var subset = LoadSingle(FontSubsetter.WriteSfnt(FontTags.OpenTypeCff, tables), "The CFF subset");
        CompareGlyphs(face, subset, closure);
        CompareFontMatrices(face, cff);
        CompareAccentedGlyphs(face, cff, closure);
    }

    /// <summary>
    /// Checks that the outlines of the subset have the size of the ones of the font: the matrix is the one of the font,
    /// or the one of its units per em when the font has none.
    /// </summary>
    private static void CompareFontMatrices(FontFace face, byte[] subset)
    {
        if (!face.TryGetTable(FontTags.Cff, out var table))
            return;

        CffFont original;
        try
        {
            original = CffFont.Load(table.Span);
        }
        catch (FontException)
        {
            return;
        }

        var actual = CffFont.Load(subset).FontMatrix;
        if (actual.SequenceEqual(original.FontMatrix))
            return;

        FuzzAssert.True(original.FontMatrix.SequenceEqual([0.001, 0, 0, 0.001, 0, 0]), "The subset changes the matrix of the font");
        FuzzAssert.True(actual.SequenceEqual([1d / face.UnitsPerEm, 0, 0, 1d / face.UnitsPerEm, 0, 0]), "The matrix of the subset is not the one of the units per em of the font");
    }

    /// <summary>
    /// Checks that the glyphs a CFF font makes of a base character and an accent by the deprecated form of endchar have
    /// the outlines of both in the subset, which is CID-keyed: the reader of CFF programs draws the two.
    /// </summary>
    private static void CompareAccentedGlyphs(FontFace face, byte[] subset, SortedSet<int> closure)
    {
        if (face.Outlines is not FontOutlineKind.Cff || !face.TryGetTable(FontTags.Cff, out var table))
            return;

        CffFont original;
        CffFont actual;
        try
        {
            original = CffFont.Load(table.Span);
            actual = CffFont.Load(subset);
        }
        catch (FontException)
        {
            return;
        }

        if (original.IsCidKeyed)
            return;

        var count = 0;
        foreach (var glyph in closure)
        {
            if (++count > MaxComparedGlyphs)
                break;

            var budget = new GlyphBudget(face.Data.Limits);
            try
            {
                if (original.GetAccentedGlyph(glyph, ref budget) is null)
                    continue;
            }
            catch (FontException)
            {
                continue;
            }

            var expected = GetCffBounds(original, glyph, face.Data.Limits);
            if (expected is null)
                continue;

            var bounds = GetCffBounds(actual, glyph, face.Data.Limits);
            FuzzAssert.True(bounds is not null, $"The subset cannot draw the accented glyph {glyph}");

            // The points of the subset are rounded to the 16.16 numbers of the format
            const double Tolerance = 1.0 / 65536;
            FuzzAssert.True(
                Math.Abs(expected.Value.MinX - bounds.Value.MinX) <= Tolerance && Math.Abs(expected.Value.MinY - bounds.Value.MinY) <= Tolerance
                && Math.Abs(expected.Value.MaxX - bounds.Value.MaxX) <= Tolerance && Math.Abs(expected.Value.MaxY - bounds.Value.MaxY) <= Tolerance,
                $"The subset changes the outline of the accented glyph {glyph}");
        }
    }

    private static (double MinX, double MinY, double MaxX, double MaxY)? GetCffBounds(CffFont font, int glyph, FontResourceLimits limits)
    {
        var sink = new GlyphBoundsSink();
        var budget = new GlyphBudget(limits);
        try
        {
            font.DecodeOutline(glyph, sink, ref budget);
        }
        catch (FontException)
        {
            return null;
        }

        return sink.IsEmpty ? (0, 0, 0, 0) : (sink.MinX, sink.MinY, sink.MaxX, sink.MaxY);
    }

    private static void CompareGlyphs(FontFace face, FontFace subset, SortedSet<int> closure)
    {
        FuzzAssert.Equal(face.GlyphCount, subset.GlyphCount, "The subset does not have the glyphs of the font");
        FuzzAssert.Equal(face.Outlines, subset.Outlines, "The subset does not have the outlines of the font");
        var allocator = SharedEnvironment.CreateAllocator("fuzz");
        using var scratch = new GlyphScratch(allocator);
        for (var glyph = 0; glyph < Math.Min(face.GlyphCount, MaxComparedGlyphs); glyph++)
        {
            FuzzAssert.Equal(face.GetAdvanceWidth(glyph), subset.GetAdvanceWidth(glyph), $"The subset changes the advance of the glyph {glyph}");
            var original = GetBounds(face, glyph, scratch);
            var actual = GetBounds(subset, glyph, scratch);

            // The font code does not draw a glyph a CFF font makes of two others by the deprecated form of endchar; the
            // subset draws both (SubsetCff checks them)
            if (face.Outlines is FontOutlineKind.Cff && original == "error " + nameof(UnsupportedFontFeatureException))
                continue;

            if (closure.Contains(glyph))
            {
                // A glyph whose data is cut has no outline, and the padding the subset adds after it can complete its last
                // component, whose metrics place the box: the box has the same size
                if (original != actual && face.Outlines is FontOutlineKind.TrueType && !HasValidOutline(face, glyph, scratch))
                {
                    original = GetBoundsSize(face, glyph, scratch);
                    actual = GetBoundsSize(subset, glyph, scratch);
                }

                FuzzAssert.Equal(original, actual, $"The subset changes the bounds of the glyph {glyph}");
            }
            else if (actual != "none")
            {
                // A glyph that is not kept is empty, unless what fails it is outside its outline, such as the font
                // DICT a CID-keyed font selects for it
                FuzzAssert.Equal(original, actual, $"The subset keeps the glyph {glyph}, which is not in the closure");
            }
        }
    }

    private static bool HasValidOutline(FontFace face, int glyph, GlyphScratch scratch)
    {
        try
        {
            _ = DecodeBounds(face, glyph, scratch);
            return true;
        }
        catch (FontException)
        {
            return false;
        }
    }

    private static string GetBoundsSize(FontFace face, int glyph, GlyphScratch scratch)
        => face.TryGetGlyphBounds(glyph, scratch, out var bounds) ? $"{bounds.XMax - bounds.XMin} from {bounds.YMin} to {bounds.YMax}" : "none";

    private static string GetBounds(FontFace face, int glyph, GlyphScratch scratch)
    {
        try
        {
            return face.TryGetGlyphBounds(glyph, scratch, out var bounds) ? bounds.ToString() : "none";
        }
        catch (FontException ex)
        {
            return "error " + ex.GetType().Name;
        }
    }

    private static void CheckThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        FuzzAssert.Fail(message);
    }

    private static FontFace LoadSingle(byte[] font, string name)
    {
        FontFace[] faces;
        try
        {
            faces = FontLoader.Load(font, SharedEnvironment);
        }
        catch (FontException ex)
        {
            FuzzAssert.Fail($"{name} cannot be loaded: {ex.GetType().Name}: {ex.Message}");
            throw;
        }

        FuzzAssert.Equal(1, faces.Length, $"{name} does not have one face");
        return faces[0];
    }

    private static SortedDictionary<uint, byte[]> CopyTables(FontFace face)
    {
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            if (face.TryGetTable(tag, out var table))
            {
                tables[tag] = table.ToArray();
            }
        }

        return tables;
    }

    /// <summary>Reads the tables of an sfnt that <see cref="FontSubsetter"/> wrote.</summary>
    private static Dictionary<uint, byte[]> ReadTables(byte[] font)
    {
        var tables = new Dictionary<uint, byte[]>();
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var i = 0; i < count; i++)
        {
            var record = font.AsSpan(12 + (i * 16), 16);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables[BinaryPrimitives.ReadUInt32BigEndian(record)] = font.AsSpan(offset, length).ToArray();
        }

        return tables;
    }

    private static double ReadSize(byte value)
    {
        // 6 to 69.5 pixels per em, by halves, and the same sizes times 4
        var size = 6 + (value & 0x3F) + ((value & 0x40) != 0 ? 0.5 : 0);
        return (value & 0x80) != 0 ? size * 4 : size;
    }

    private static byte[] ReadSection(ref ReadOnlySpan<byte> data)
    {
        var length = (FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data);
        length = Math.Min(length, data.Length);
        var section = data[..length].ToArray();
        data = data[length..];
        return section;
    }

    private static void SetTable(SortedDictionary<uint, byte[]> tables, uint tag, byte[] table)
    {
        if (table.Length == 0)
        {
            tables.Remove(tag);
        }
        else
        {
            tables[tag] = table;
        }
    }

    /// <summary>Replaces the instructions of a simple glyph (OpenType specification, "glyf", "Simple glyph description").</summary>
    private static byte[] WithInstructions(byte[] glyph, ReadOnlySpan<byte> instructions)
    {
        var offset = GetInstructionsOffset(glyph);
        var length = BinaryPrimitives.ReadUInt16BigEndian(glyph.AsSpan(offset));
        var rest = glyph.AsSpan(offset + 2 + length);
        var result = new byte[offset + 2 + instructions.Length + rest.Length];
        glyph.AsSpan(0, offset).CopyTo(result);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(offset), (ushort)instructions.Length);
        instructions.CopyTo(result.AsSpan(offset + 2));
        rest.CopyTo(result.AsSpan(offset + 2 + instructions.Length));
        return result;
    }

    private static int GetInstructionsOffset(byte[] glyph) => 10 + (2 * BinaryPrimitives.ReadInt16BigEndian(glyph));

    private static (byte[] Glyf, byte[] Loca) WriteGlyf(byte[][] glyphs)
    {
        var loca = new byte[(glyphs.Length + 1) * 4];
        var glyf = new List<byte>();
        for (var i = 0; i < glyphs.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(i * 4), (uint)glyf.Count);
            glyf.AddRange(glyphs[i]);
            while (glyf.Count % 4 != 0)
            {
                glyf.Add(0);
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyphs.Length * 4), (uint)glyf.Count);
        return ([.. glyf], loca);
    }

    private static List<BaseFont> LoadBytecodeBases()
    {
        var fonts = GetFontSeeds().ToDictionary(seed => seed.Name, seed => seed.Data, StringComparer.Ordinal);
        var bases = new List<BaseFont>();
        foreach (var name in BytecodeBaseNames)
        {
            var face = FontLoader.Load(fonts[name], SharedEnvironment)[0];
            var tables = CopyTables(face);

            // maxp version 1.0 has the sizes of the state of the programs
            var maxp = tables[FontTags.Maxp];
            if (maxp.Length < 32)
            {
                var extended = new byte[32];
                maxp.CopyTo(extended, 0);
                BinaryPrimitives.WriteUInt32BigEndian(extended, 0x00010000);
                BinaryPrimitives.WriteUInt16BigEndian(extended.AsSpan(14), 2);
                tables[FontTags.Maxp] = extended;
            }

            var glyf = tables[FontTags.Glyf];
            var loca = tables[FontTags.Loca];
            var isLong = BinaryPrimitives.ReadInt16BigEndian(tables[FontTags.Head].AsSpan(50)) != 0;
            var glyphs = new byte[face.GlyphCount][];
            var simpleGlyphs = new List<int>();
            for (var glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                var start = isLong ? (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(glyph * 4)) : BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(glyph * 2)) * 2;
                var end = isLong ? (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan((glyph + 1) * 4)) : BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan((glyph + 1) * 2)) * 2;
                glyphs[glyph] = glyf.AsSpan(start, end - start).ToArray();
                if (glyphs[glyph].Length >= 12 && BinaryPrimitives.ReadInt16BigEndian(glyphs[glyph]) > 0 && GetInstructionsOffset(glyphs[glyph]) + 2 <= glyphs[glyph].Length)
                {
                    simpleGlyphs.Add(glyph);
                }
            }

            bases.Add(new BaseFont(name, tables, glyphs, [.. simpleGlyphs]));
        }

        return bases;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHintingSeeds()
    {
        var index = 0;
        foreach (var seed in GetFontSeeds())
        {
            foreach (var mode in new[] { GlyphHinting.Full, GlyphHinting.Light })
            {
                byte[] prefix = [(byte)mode, (byte)(index++ * 11)];
                yield return ($"{mode}-{seed.Name}", [.. prefix, .. seed.Data]);
            }

            // An instance of a variable font too: the first axis at its maximum, the second one at its minimum
            byte[] instance = [(byte)((int)GlyphHinting.Full + (3 * 6)), (byte)(index++ * 11)];
            yield return ($"Full-instance-{seed.Name}", [.. instance, .. seed.Data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetControlValueVariationSeeds()
    {
        // The tables of the variable fonts of the seeds, at instances of their axes, and tables built by hand
        var index = 0;
        foreach (var seed in GetFontSeeds())
        {
            FontFace face;
            try
            {
                face = FontLoader.Load(seed.Data, SharedEnvironment)[0];
            }
            catch (FontException)
            {
                continue;
            }

            if (!face.TryGetTable(FontTags.Cvar, out var cvar) || !face.TryGetTable(Cvt, out var cvt))
                continue;

            foreach (var coordinates in new[] { (FontInstance.TableOne, 0), (-FontInstance.TableOne, FontInstance.TableOne / 2), (FontInstance.TableOne / 3, FontInstance.TableOne) })
            {
                byte[] prefix = [(byte)(face.Axes.Length - 1), (byte)((cvt.Length / 2 + 3) / 4), (byte)(coordinates.Item1 >> 8), (byte)coordinates.Item1, (byte)(coordinates.Item2 >> 8), (byte)coordinates.Item2];
                yield return ($"{seed.Name}-{index++}", [.. prefix, .. cvar.Span]);
            }
        }

        foreach (var (name, table) in ControlValueVariationTables)
        {
            yield return (name, [0, 1, 0x20, 0x00, .. table]);
        }

        // A tuple variation without its own point numbers, and 200 shared ones in runs of 1 that it uses
        byte[] manyRuns = [0, 1, 0, 0, 0x80, 1, 0, 14, 0, 104, 0x80, 0, 0x40, 0, 0x80, 200, .. new byte[400], 63, .. new byte[64], 63, .. new byte[64], 63, .. new byte[64], 7, .. new byte[8]];
        yield return ("many-point-runs", [0, 1, 0x40, 0, .. manyRuns]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBytecodeSeeds()
    {
        var bases = BytecodeBases.Value;
        for (var baseIndex = 0; baseIndex < bases.Count; baseIndex++)
        {
            var baseFont = bases[baseIndex];

            // The programs of the font itself, with the instructions of its first simple glyphs
            for (var glyphChoice = 0; glyphChoice < Math.Min(baseFont.SimpleGlyphs.Length, 3); glyphChoice++)
            {
                var glyph = baseFont.Glyphs[baseFont.SimpleGlyphs[glyphChoice]];
                var offset = GetInstructionsOffset(glyph);
                var instructions = glyph.AsSpan(offset + 2, BinaryPrimitives.ReadUInt16BigEndian(glyph.AsSpan(offset)));
                byte[] data =
                [
                    (byte)baseIndex, (byte)(12 + glyphChoice), 0x02 | 0x04 | 0x08, (byte)glyphChoice,
                    .. Section(baseFont.Tables.GetValueOrDefault(Fpgm)),
                    .. Section(baseFont.Tables.GetValueOrDefault(Prep)),
                    .. Section(baseFont.Tables.GetValueOrDefault(Cvt)),
                    .. instructions,
                ];
                yield return ($"{baseFont.Name}-{glyphChoice}", data);
            }
        }

        var boxes = bases.Count - 1;

        // A function that touches a point, called by the glyph (PUSHB 0, FDEF, PUSHB 1, MDAP[r], ENDF / PUSHB 0, CALL), with a control value program that does nothing (PUSHB 0, POP)
        yield return ("boxes-function", [(byte)boxes, 12, 0x01 | 0x02 | 0x04, 0, 0, 4, 2, 0, 16, 0, 7, 0xB0, 0, 0x2C, 0xB0, 1, 0x2F, 0x2D, 0, 3, 0xB0, 0, 0x21, 0xB0, 0, 0x2B]);

        // A function that calls itself, which exhausts the budget (FontTests)
        yield return ("boxes-recursion", [(byte)boxes, 12, 0x01 | 0x02 | 0x04, 0, 0, 0, 2, 0, 16, 0, 14, 0xB0, 0, 0x2C, 0x2D, 0xB0, 1, 0x2C, 0xB8, 0x7F, 0xFF, 0xB0, 0, 0x2A, 0x2D, 0, 3, 0xB0, 0, 0x21, 0xB8, 0x7F, 0xFF, 0xB0, 1, 0x2A]);

        // A glyph that changes the state the control value program left, restored after it (FontTests): it writes the
        // storage locations 0 and 254 (WS), and rounds the twilight point 199 (SZP0 0, MDAP[r])
        yield return ("boxes-state", [(byte)boxes, 12, 0x01 | 0x04, 0, 200, 255, 0, 0, 16, 0, 3, 0xB0, 0, 0x21, 0xB1, 0, 7, 0x42, 0xB1, 254, 7, 0x42, 0xB0, 0, 0x13, 0xB0, 199, 0x2F]);

        // The rules of the instructions, with the programs of the conformance tests of the hinting: the rounding mode the
        // control value program leaves (SROUND), IP between a point of the glyph and a twilight point, MIRP, MSIRP and
        // MIAP of twilight points along a diagonal freedom vector, ISECT, IUP, GETVARIATION and an IDEF of its opcode and
        // of the next one, and the values that are pushed and moved (NPUSHB, MINDEX)
        foreach (var (name, prep, fpgm, instructions) in ((string, string, string, string)[])
        [
            ("rounding-mode", "B00076", "", "01B50001020304052F2F2F2F2F2F"),
            ("ip-twilight", "", "", "01B00013B3010100003E3EB00113B00014B40504030201B00517B00011B0011239"),
            ("mirp", "", "", "01B00010B0001D400A05010401030102010101E4E4E4E4E4"),
            ("msirp-twilight", "", "", "03B92D412D410BB00016B100003EB00010B101643A01B00015B1020147B0011548"),
            ("miap-twilight", "", "", "03B92D412D410BB00016B3010100013E3F01B00015B1020046B0011548"),
            ("isect", "", "", "01B408070603020FB400080702010F"),
            ("iup", "", "", "01B102032FB1031448B1078248B108C8483100B1075A48B1080A48B9000102BC4830"),
            ("idef-91", "", "B09189202D", "01B10164916048"),
            ("idef-92", "", "B09289B10164482D", "0192"),
            ("getvariation", "", "", "9121"),
            ("push-mindex", "", "", "400401020304B0042621212121"),
        ])
        {
            var fpgmTable = Convert.FromHexString(fpgm);
            var prepTable = Convert.FromHexString(prep);
            yield return ("rule-" + name, [(byte)boxes, 12, 0x01 | 0x02 | 0x04, 0, 8, 4, 4, 2, 16, .. Section(fpgmTable), .. Section(prepTable), .. Convert.FromHexString(instructions)]);
        }

        static byte[] Section(byte[]? table) => table is null ? [0, 0] : [(byte)(table.Length >> 8), (byte)table.Length, .. table];
    }

    /// <summary>
    /// Gets the seeds of the shaping target: for each font, the first characters it maps, then each of them twice, in
    /// reverse order, so that the state machines of morx and kerx see sequences of the same class and the transitions
    /// between classes; once in a left-to-right run, and once with other settings: features and a size, a right-to-left
    /// run, a vertical one.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetShapingSeeds()
    {
        const int Characters = 20;
        byte[] text = [.. Enumerable.Range(0, Characters).Select(i => (byte)i), .. Enumerable.Range(0, Characters).Reverse().SelectMany(i => new[] { (byte)i, (byte)i })];
        var index = 0;
        foreach (var seed in GetFontSeeds().Concat(GetFontSeeds("Seeds/shaping/")))
        {
            byte[][] options =
            [
                [0x00, 1, 0x00, 0x00, 0],
                (index % 3) switch
                {
                    // Features that select settings of feat, with a cache, at the size of text and at a large size
                    0 => [0x08, 0, 0x01, 0x39, 9],
                    1 => [0x08 | 0x40, 1, 0x86, 0x28, 0xC0],
                    _ => (index % 2) == 0 ? [0x01 | 0x10, 2, 0x00, 0x00, 48] : [0x02, 13, 0x60, 0x00, 24],
                },
            ];

            for (var variant = 0; variant < options.Length; variant++)
            {
                yield return ($"{variant}-{seed.Name}", [.. options[variant], (byte)text.Length, .. text, .. seed.Data]);
            }

            index++;
        }

        // The texts of the unit tests of the presentation forms of Arabic, as long as the target allows, with the font
        // whose letters take them: many lams and alefs, with a mark between them or not, and runs of joiners after a
        // lam and between two behs, in a right-to-left run.
        var arabic = GetFontSeeds("Seeds/shaping/").First(seed => seed.Name == "arabic-forms.ttf").Data;
        var mapped = GetMappedCharacters(FontLoader.Load(arabic, SharedEnvironment)[0]);
        byte Character(int codePoint) => (byte)Array.IndexOf(mapped, codePoint);
        const byte Joiner = 0xF1;
        var lam = Character(0x0644);
        var alef = Character(0x0627);
        var beh = Character(0x0628);
        (string Name, byte[] Text)[] texts =
        [
            ("lam-alef", [.. Enumerable.Repeat<byte[]>([lam, alef], MaxShapedCharacters / 2).SelectMany(pair => pair)]),
            ("lam-fatha-alef", [.. Enumerable.Repeat<byte[]>([lam, Character(0x064E), alef], MaxShapedCharacters / 3).SelectMany(triple => triple)]),
            ("lam-joiners-alef", [lam, .. Enumerable.Repeat(Joiner, MaxShapedCharacters - 2), alef]),
            ("beh-joiners-beh", [beh, .. Enumerable.Repeat(Joiner, MaxShapedCharacters - 2), beh]),
        ];
        foreach (var (name, characters) in texts)
        {
            yield return ($"arabic-{name}", [0x01, 2, 0x00, 0x00, 0, (byte)characters.Length, .. characters, .. arabic]);
        }

        // Characters, marks of two classes, selectors and characters without visible form, which the shaper composes,
        // sorts and removes in passes that change the number of glyphs
        var boxes = GetFontSeeds().First(seed => seed.Name == "boxes.ttf").Data;
        byte[] marks = [.. Enumerable.Range(0, MaxShapedCharacters / 8).SelectMany(i => new byte[] { (byte)i, 0xF4, 0xF5, 0xF4, 0xF8, 0xFA, 0xF7, 0xF9 })];
        yield return ("marks-boxes.ttf", [0x00, 1, 0x00, 0x00, 0, (byte)marks.Length, .. marks, .. boxes]);

        // A substitution without context makes 64 glyphs of each A, and a contextual lookup doubles each of them, leaving a
        // gap where it does
        var tables = CopyTables(FontLoader.Load(boxes, SharedEnvironment)[0]);
        tables[FontTags.Gsub] = CreateMultiplyingSubstitutions(glyph: 2, copies: 64);
        yield return ("multiplying-boxes.ttf", [0x00, 1, 0x00, 0x00, 0, (byte)text.Length, .. text, .. FontSubsetter.WriteSfnt(FontTags.TrueType, tables)]);

        // boxes.ttf with layout tables that make the digests, the coverage caches and the search of the bases work: many
        // lookups that are one lookup of many subtables with one large coverage table, and marks placed on a base.
        var layoutTables = CopyTables(FontLoader.Load(boxes, SharedEnvironment)[0]);
        var shared = new SortedDictionary<uint, byte[]>(layoutTables) { [FontTags.Gsub] = WriteSharedLookups(lookupCount: 300, subtableCount: 200, coverageCount: 2000) };
        shared.Remove(FontTags.Gpos);
        yield return ("shared-lookups", [0x00, 1, 0x00, 0x00, 0, (byte)text.Length, .. text, .. FontSubsetter.WriteSfnt(FontTags.TrueType, shared)]);
        var markTables = new SortedDictionary<uint, byte[]>(layoutTables) { [FontTags.Gpos] = WriteMarkToBase(baseGlyph: 3, markGlyph: 9) };
        markTables.Remove(FontTags.Gsub);
        yield return ("mark-to-base", [0x00, 1, 0x00, 0x00, 0, (byte)text.Length, .. text, .. FontSubsetter.WriteSfnt(FontTags.TrueType, markTables)]);

        // Lookups that kern pairs in two groups, with a cache, and a language system that repeats its features
        var kerningTables = new SortedDictionary<uint, byte[]>(layoutTables) { [FontTags.Gpos] = WriteKerningGroups(firstGlyph: 2, glyphCount: 4) };
        kerningTables.Remove(FontTags.Gsub);
        yield return ("kerning-groups", [0x08, 1, 0x00, 0x00, 0, (byte)text.Length, .. text, .. FontSubsetter.WriteSfnt(FontTags.TrueType, kerningTables)]);

        // An instance whose features replace the ones of the table
        var replaced = GetFontSeeds("Seeds/shaping/").First(seed => seed.Name == "TestRVRN.ttf").Data;
        yield return ("instance-TestRVRN.ttf", [0x88, 1, 0x00, 0x00, 0, (byte)text.Length, .. text, .. replaced]);
    }

    /// <summary>
    /// Writes a GPOS table whose <c>kern</c> feature, which the language system names twice, has two lookups that adjust
    /// the first glyph of pairs, and between them a lookup that adjusts single glyphs.
    /// </summary>
    private static byte[] WriteKerningGroups(int firstGlyph, int glyphCount)
    {
        var last = firstGlyph + glyphCount - 1;

        // The lookup and its subtable: a pair adjustment of format 2, with a class for the glyphs that have the coverage
        int[] pairs = [2, 0, 1, 8, 2, 20, 4, 0, 30, 40, 1, 2, 0, 0xFFCE, 2, 1, firstGlyph, last, 0, 2, 0, 0, 0, 0, 2, 1, firstGlyph, last, 1];
        int[] single = [1, 0, 1, 8, 1, 8, 4, 7, 1, 1, firstGlyph];

        // The header, the script list at 10, the feature list at 32, the lookup list at 50
        int[] words =
        [
            1, 0, 10, 32, 50,
            1, 0x4446, 0x4C54, 8, 4, 0, 0, 0xFFFF, 2, 0, 0,
            1, 0x6B65, 0x726E, 8, 0, 3, 0, 1, 2,
            3, 8, 8 + (pairs.Length * 2), 8 + (pairs.Length * 2) + (single.Length * 2),
            .. pairs, .. single, .. pairs,
        ];
        var table = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(i * 2), (ushort)words[i]);
        }

        return table;
    }

    // The seeds of the lookup target: random lookups, with a text of every character and with long runs of each of them
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeds.")]
    private static IEnumerable<(string Name, byte[] Data)> GetLookupSeeds()
    {
        var random = new Random(97);
        for (var i = 0; i < 48; i++)
        {
            var program = new byte[400];
            random.NextBytes(program);
            var character = (byte)(i % FontLookupProgram.Characters.Length);
            var other = (byte)(random.Next(FontLookupProgram.Characters.Length));
            byte[] text = i % 2 == 0
                ? [.. Enumerable.Range(0, 40).Select(_ => (byte)random.Next(256))]
                : [0, (byte)(0xF0 | character), other, (byte)(0xF0 | character), 1, (byte)(0xF0 | other), (byte)(0xF0 | character), 2];
            yield return ($"lookups-{i}", [(byte)(i % 4), (byte)text.Length, .. text, .. program]);
        }
    }

    /// <summary>
    /// Creates a GSUB table whose <c>ccmp</c> feature has two lookups: a multiple substitution that replaces a glyph by
    /// copies of it, then a contextual lookup that applies a third lookup, which doubles the glyph, at each copy.
    /// </summary>
    private static byte[] CreateMultiplyingSubstitutions(int glyph, int copies)
    {
        var table = new List<byte>();
        void UInt16(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        void MultipleSubstitution(int count)
        {
            // The lookup, its subtable at 8, the sequence at 8 from the subtable, then the coverage table
            UInt16(2);
            UInt16(0);
            UInt16(1);
            UInt16(8);
            UInt16(1);
            UInt16(8 + 2 + (count * 2));
            UInt16(1);
            UInt16(8);
            UInt16(count);
            for (var i = 0; i < count; i++)
            {
                UInt16(glyph);
            }

            UInt16(1);
            UInt16(1);
            UInt16(glyph);
        }

        // The header, the script list (the default script, whose default language system has the feature 0) at 10,
        // the feature list at 30, the lookup list at 46
        UInt16(1);
        UInt16(0);
        UInt16(10);
        UInt16(30);
        UInt16(46);
        UInt16(1);
        table.AddRange("DFLT"u8.ToArray());
        UInt16(8);
        UInt16(4);
        UInt16(0);
        UInt16(0);
        UInt16(0xFFFF);
        UInt16(1);
        UInt16(0);
        UInt16(1);
        table.AddRange("ccmp"u8.ToArray());
        UInt16(8);
        UInt16(0);
        UInt16(2);
        UInt16(0);
        UInt16(1);

        // The lookup list: the multiple substitution of the copies, the contextual lookup (26 bytes), the doubling
        var first = 8;
        var second = first + 24 + (copies * 2);
        UInt16(3);
        UInt16(first);
        UInt16(second);
        UInt16(second + 26);
        MultipleSubstitution(copies);

        // The contextual lookup, format 3: one glyph, one lookup record, the coverage table at 12 from the subtable
        UInt16(5);
        UInt16(0);
        UInt16(1);
        UInt16(8);
        UInt16(3);
        UInt16(1);
        UInt16(1);
        UInt16(12);
        UInt16(0);
        UInt16(2);
        UInt16(1);
        UInt16(1);
        UInt16(glyph);
        MultipleSubstitution(2);
        return [.. table];
    }

    /// <summary>
    /// Writes a GSUB table whose <c>ccmp</c> feature has lookups that all are one lookup, whose subtables all are one
    /// single substitution of the glyphs from 1: they replace each glyph by itself.
    /// </summary>
    private static byte[] WriteSharedLookups(int lookupCount, int subtableCount, int coverageCount)
    {
        var table = new FontWriter();
        var featureList = 10 + 20;
        var lookupList = featureList + 12 + (lookupCount * 2);
        WriteLayoutHeader(table, featureList, lookupList, "ccmp", lookupCount);
        table.UInt16(lookupCount);
        for (var i = 0; i < lookupCount; i++)
        {
            table.UInt16(2 + (lookupCount * 2));
        }

        table.UInt16(1);
        table.UInt16(0);
        table.UInt16(subtableCount);
        for (var i = 0; i < subtableCount; i++)
        {
            table.UInt16(6 + (subtableCount * 2));
        }

        table.UInt16(1);
        table.UInt16(6);
        table.UInt16(0);
        table.UInt16(1);
        table.UInt16(coverageCount);
        for (var i = 0; i < coverageCount; i++)
        {
            table.UInt16(1 + i);
        }

        return table.ToArray();
    }

    /// <summary>Writes a GPOS table whose <c>mark</c> feature places a mark on a base.</summary>
    private static byte[] WriteMarkToBase(int baseGlyph, int markGlyph)
    {
        var table = new FontWriter();
        WriteLayoutHeader(table, featureList: 30, lookupList: 44, "mark", lookupCount: 1);

        // The lookup list, the lookup, and its subtable: the coverage tables, one class of marks, the mark array and
        // the base array.
        foreach (var value in (int[])[1, 4, 4, 0, 1, 8, 1, 12, 18, 1, 24, 36, 1, 1, markGlyph, 1, 1, baseGlyph, 1, 0, 6, 1, -50, 10, 1, 4, 1, 200, 700])
        {
            table.Int16(value);
        }

        return table.ToArray();
    }

    /// <summary>Writes the header of a layout table, its script list (the default script) and a feature of lookups from 0.</summary>
    private static void WriteLayoutHeader(FontWriter table, int featureList, int lookupList, string feature, int lookupCount)
    {
        table.UInt16(1);
        table.UInt16(0);
        table.UInt16(10);
        table.UInt16(featureList);
        table.UInt16(lookupList);
        table.UInt16(1);
        table.Bytes("DFLT"u8);
        table.UInt16(8);
        table.UInt16(4);
        table.UInt16(0);
        table.UInt16(0);
        table.UInt16(0xFFFF);
        table.UInt16(1);
        table.UInt16(0);
        table.UInt16(1);
        table.Bytes(System.Text.Encoding.ASCII.GetBytes(feature));
        table.UInt16(8);
        table.UInt16(0);
        table.UInt16(lookupCount);
        for (var i = 0; i < lookupCount; i++)
        {
            table.UInt16(i);
        }
    }

    // The seeds of the split target: the texts of the unit tests, in each direction
    private static IEnumerable<(string Name, byte[] Data)> GetSplitRunsSeeds()
    {
        string[] texts =
        [
            "",
            "abc",
            "Hi \u05E9\u05DC\u05D5\u05DD 42",
            "\u05D0\u05D1 cd \u05D2",
            "ab \u0627\u0644 \U0001F600",
            "\u0627\u0644\u0639\u0631\u0628\u064A\u0629 (\u0661\u0662\u0663) abc \u202Edef\u202C \u2067\u05D0 1\u2069.",
            "\u0915\u093F\u0924\u093E\u092C \u4E2D\u6587 \u0420\u0443\u0441",
            "a\u202B\u05D0 ",
            "\u05D0\u202Aab \t",
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            for (byte direction = 0; direction < 3; direction++)
            {
                yield return FuzzSeed.FromText($"{i}-{direction}", [direction], texts[i]);
            }
        }
    }

    /// <summary>
    /// Reads an <c>SVG </c> table from the input, in a valid font: the document of each glyph must be in the table, its
    /// range must contain the glyph, a document that is not compressed must be the bytes of the font, and expanding a
    /// compressed one must only throw <see cref="FontException"/>.
    /// </summary>
    [FuzzTarget("fonts-svg-table")]
    [FuzzSeedSource(nameof(GetSvgTableSeeds))]
    [FuzzDictionary(nameof(SvgTokens))]
    internal static void ReadSvgTable(ReadOnlySpan<byte> data)
    {
        var tables = new SortedDictionary<uint, byte[]>(SvgBaseTables.Value) { [FontTags.Svg] = data.ToArray() };
        var face = LoadSingle(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), "The font with the SVG table of the input");
        if (!face.TryFindTable(FontTags.Svg, out var tableOffset, out var tableLength))
        {
            FuzzAssert.False(face.HasSvgGlyphs, "The font has SVG glyphs without SVG table");
            return;
        }

        var bytes = face.Data.Bytes;
        for (var glyphId = -1; glyphId <= face.GlyphCount; glyphId++)
        {
            if (!face.TryGetSvgGlyph(glyphId, out var glyph))
                continue;

            FuzzAssert.True(face.HasSvgGlyphs && (uint)glyphId < (uint)face.GlyphCount, $"The glyph {glyphId} has a document in a font without SVG glyphs");
            FuzzAssert.True(glyph.GlyphId == glyphId && glyph.FirstGlyphId <= glyphId && glyphId <= glyph.LastGlyphId, $"The glyph {glyphId} is outside the range of its record ({glyph.FirstGlyphId}, {glyph.LastGlyphId})");
            FuzzAssert.True(glyph.Length > 0 && glyph.Offset >= tableOffset && (long)glyph.Offset + glyph.Length <= (long)tableOffset + tableLength, $"The document of the glyph {glyphId} is outside the table");
            FuzzAssert.Equal(bytes.Span.Slice(glyph.Offset, glyph.Length) is [0x1F, 0x8B, 0x08, ..], glyph.IsCompressed, $"The document of the glyph {glyphId} is not compressed as its bytes say");
            try
            {
                var document = face.GetSvgDocument(glyph);
                if (!glyph.IsCompressed)
                {
                    FuzzAssert.True(document.Span.SequenceEqual(bytes.Span.Slice(glyph.Offset, glyph.Length)), $"The document of the glyph {glyphId} is not the bytes of the font");
                }

                FuzzAssert.True(document.Length <= Limits.MaxFontBytes, $"The document of the glyph {glyphId} is larger than the limit");
                FuzzAssert.True(document.Length <= Limits.MaxGlyphComplexity * SvgTable.BytesPerOperation, $"The document of the glyph {glyphId} costs more than the complexity of a glyph");
            }
            catch (FontException)
            {
                FuzzAssert.True(glyph.IsCompressed, $"The document of the glyph {glyphId} cannot be read, and it is not compressed");
            }
        }
    }

    /// <summary>
    /// Puts a document from the input in an <c>SVG </c> table twice, as it is and compressed with gzip, for two ranges
    /// of glyphs: the text of both must be the input.
    /// </summary>
    [FuzzTarget("fonts-svg-document")]
    [FuzzSeedSource(nameof(GetSvgDocumentSeeds))]
    [FuzzDictionary(nameof(SvgTokens))]
    internal static void ExpandSvgDocument(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var compressed = Gzip(data);
        var tables = new SortedDictionary<uint, byte[]>(SvgBaseTables.Value) { [FontTags.Svg] = WriteSvgTable([(1, 1, data.ToArray()), (2, 3, compressed)]) };
        var face = LoadSingle(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), "The font with the SVG document of the input");
        FuzzAssert.True(face.HasSvgGlyphs, "The SVG table is left out");
        FuzzAssert.True(face.TryGetSvgGlyph(1, out var plain), "The glyph 1 has no document");
        FuzzAssert.True(face.TryGetSvgGlyph(3, out var packed), "The glyph 3 has no document");
        FuzzAssert.True(packed.IsCompressed && packed.FirstGlyphId == 2 && packed.LastGlyphId == 3, "The compressed document is not found");
        FuzzAssert.True(face.GetSvgDocument(packed).Span.SequenceEqual(data), "The compressed document does not expand to the input");
        if (!plain.IsCompressed)
        {
            FuzzAssert.True(face.GetSvgDocument(plain).Span.SequenceEqual(data), "The document is not the input");
        }
    }

    private static byte[] Gzip(ReadOnlySpan<byte> data, CompressionLevel level = CompressionLevel.Fastest)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, level, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>Writes an <c>SVG </c> table: the header, the document records, then the documents.</summary>
    private static byte[] WriteSvgTable(IReadOnlyList<(int First, int Last, byte[] Document)> records)
    {
        var size = 12 + (12 * records.Count) + records.Sum(record => record.Document.Length);
        var table = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(2), 10);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(10), (ushort)records.Count);
        var position = 2 + (12 * records.Count);
        for (var i = 0; i < records.Count; i++)
        {
            var entry = table.AsSpan(12 + (12 * i));
            BinaryPrimitives.WriteUInt16BigEndian(entry, (ushort)records[i].First);
            BinaryPrimitives.WriteUInt16BigEndian(entry[2..], (ushort)records[i].Last);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)position);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)records[i].Document.Length);
            records[i].Document.CopyTo(table, 10 + position);
            position += records[i].Document.Length;
        }

        return table;
    }

    // The documents of the unit tests: several glyphs in one document, the root as a glyph, a document that is not well-formed
    private static readonly string[] SvgDocuments =
    [
        """<svg version="1.1" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><defs><rect id="half" x="64" y="0" width="384" height="256"/></defs><g id="glyph2" fill="red"><rect x="128" y="-768" width="768" height="768"/></g><g id="glyph3" transform="translate(0,-512)"><use xlink:href="#half" fill="var(--color1, yellow)"/></g></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" id="glyph1" viewBox="0 1024 1024 1024"><clipPath id="left"><rect x="0" y="0" width="384" height="4096"/></clipPath><rect x="0" y="192" width="768" height="1024" fill="#0000ff" clip-path="url(#left)"/></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg"><g id="glyph1">""",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetSvgTableSeeds()
    {
        var documents = SvgDocuments.Select(System.Text.Encoding.UTF8.GetBytes).ToArray();
        yield return ("svg-boxes", WriteSvgTable([(1, 1, documents[1]), (2, 3, documents[0]), (4, 4, Gzip(documents[1])), (5, 5, documents[2])]));
        yield return ("svg-shared", WriteSvgTable([(1, 1, Gzip(documents[0])), (2, 2, documents[2])]));

        // A few kilobytes that expand to 3.5 MiB, more than the complexity of a glyph allows, for every glyph of a range
        yield return ("svg-expansion", WriteSvgTable([(1, 5, Gzip(new byte[7 * 512 * 1024], CompressionLevel.Optimal))]));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgDocumentSeeds()
        => SvgDocuments.Select((document, index) => ("svg-document-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Text.Encoding.UTF8.GetBytes(document)));

    /// <summary>
    /// Puts the input as the <c>CPAL</c> table of a font: its palettes hold at most
    /// <see cref="CpalTable.MaxPaletteColors"/> colors together, and every entry of a palette is a color record of the
    /// table, the one its first record and the entry give.
    /// </summary>
    [FuzzTarget("fonts-palettes", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPaletteSeeds))]
    [FuzzDictionary(nameof(PaletteTokens))]
    internal static void ReadPalettes(ReadOnlySpan<byte> data)
    {
        var tables = new SortedDictionary<uint, byte[]>(SvgBaseTables.Value) { [FontTags.Cpal] = data.ToArray() };
        FontFace face;
        try
        {
            face = FontLoader.Load(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), SharedEnvironment)[0];
        }
        catch (FontException)
        {
            // The index of the palettes or the color records are outside the table.
            return;
        }

        FuzzAssert.True((long)face.PaletteCount * face.PaletteEntryCount <= CpalTable.MaxPaletteColors, $"The font has {face.PaletteCount} palettes of {face.PaletteEntryCount} colors");
        if (face.PaletteCount == 0)
        {
            FuzzAssert.Equal(0, face.PaletteEntryCount, "A font without palette has colors");
            return;
        }

        FuzzAssert.True(face.PaletteCount <= BinaryPrimitives.ReadUInt16BigEndian(data[4..]), "The font has more palettes than its table");
        FuzzAssert.Equal(BinaryPrimitives.ReadUInt16BigEndian(data[2..]), face.PaletteEntryCount, "The palettes do not have the number of colors of the table");
        var colors = BinaryPrimitives.ReadInt32BigEndian(data[8..]);
        for (var palette = 0; palette < Math.Min(face.PaletteCount, 8); palette++)
        {
            var first = BinaryPrimitives.ReadUInt16BigEndian(data[(12 + (palette * 2))..]);
            for (var entry = 0; entry < face.PaletteEntryCount; entry++)
            {
                FuzzAssert.True(face.TryGetPaletteColor(palette, entry, out var red, out var green, out var blue, out var alpha), $"The entry {entry} of the palette {palette} has no color");
                var record = data.Slice(colors + ((first + entry) * 4), 4);
                FuzzAssert.True((blue, green, red, alpha) == (record[0], record[1], record[2], record[3]), $"The entry {entry} of the palette {palette} is not its color record");
            }

            FuzzAssert.False(face.TryGetPaletteColor(palette, face.PaletteEntryCount, out _, out _, out _, out _), $"The palette {palette} has a color after its last entry");
        }

        FuzzAssert.False(face.TryGetPaletteColor(face.PaletteCount, 0, out _, out _, out _, out _), "The font has a palette after its last one");
    }

    /// <summary>
    /// Reads the values of names of the input as a <c>name</c> table, two names into one list as the scan of the system
    /// fonts does: each value is there once, is not empty, and the values of a name are no longer, together, than the
    /// table.
    /// </summary>
    [FuzzTarget("fonts-names", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    internal static void ReadNames(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6)
            return;

        var names = new List<string>();
        try
        {
            NameTable.FindAll(data, NameTable.TypographicFamilyName, names);
            var typographic = names.Count;
            FuzzAssert.True(names.Sum(name => (long)name.Length) <= data.Length, "The values of a name are longer than the table");
            NameTable.FindAll(data, NameTable.FamilyName, names);
            FuzzAssert.True(names.Skip(typographic).Sum(name => (long)name.Length) <= data.Length, "The values of a name are longer than the table");
        }
        catch (InvalidFontException)
        {
            // The records are outside the table.
            return;
        }

        FuzzAssert.True(names.TrueForAll(name => name.Length > 0), "A name has an empty value");
        FuzzAssert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count(), "A name has a value twice");
    }

    /// <summary>
    /// Reads a <c>cmap</c> table for a number of glyphs. A character has the same glyph at each call, a glyph of the font, and
    /// the same one when the table was read for another number of glyphs that has it. The covered ranges are sorted and
    /// disjoint, and are the characters that have a glyph: they are compared for the Basic Multilingual Plane, and around the
    /// ends of the ranges and the values of the table for the other planes.
    /// </summary>
    [FuzzTarget("fonts-character-map", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetCharacterMapSeeds))]
    [FuzzDictionary(nameof(CharacterMapTokens))]
    internal static void ReadCharacterMap(ushort glyphCount, ReadOnlySpan<byte> data)
    {
        CmapTable map;
        try
        {
            map = CmapTable.Read(data.ToArray(), glyphCount);
        }
        catch (InvalidFontException)
        {
            return;
        }

        var ranges = map.GetCoveredRanges();
        FuzzAssert.True(ranges.Length % 2 == 0, "A range has no end");
        var characters = new HashSet<int>(Enumerable.Range(0, 0x10000));
        for (var i = 0; i < ranges.Length; i++)
        {
            FuzzAssert.True(i == 0 || ranges[i] >= ranges[i - 1] + (i % 2 == 0 ? 2 : 0), "The ranges are not sorted, disjoint and merged");
            if (i < 2048)
            {
                characters.UnionWith([ranges[i] - 1, ranges[i], ranges[i] + 1]);
            }
        }

        for (var i = 0; i + 4 <= data.Length && i < 8192; i += 2)
        {
            var value = BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
            if (value is >= 0x10000 and <= 0x110000)
            {
                characters.UnionWith([(int)value - 1, (int)value, (int)value + 1]);
            }
        }

        var other = CmapTable.Read(data.ToArray(), glyphCount: 0x10000).WithGlyphCount(glyphCount);
        foreach (var character in characters)
        {
            var glyph = map.Map(character);
            if (glyph < 0 || (glyph != 0 && glyph >= glyphCount) || glyph != map.Map(character))
                FuzzAssert.Fail($"The glyph of U+{character:X4} is not one of the font");

            if (glyph != other.Map(character))
                FuzzAssert.Fail($"The glyph of U+{character:X4} depends on the number of glyphs the table was read for");

            // The first range that ends at the character or after it
            var index = Array.BinarySearch(ranges, character);
            var isCovered = index >= 0 || ~index % 2 == 1;
            if (isCovered != (glyph != 0))
                FuzzAssert.Fail($"The covered ranges and the glyph of U+{character:X4} disagree");
        }
    }

    /// <summary>
    /// Loads a font alone, then as the two faces of a collection that have the same tables: both faces have the names, the
    /// style, the instances, the characters and the advances of the font, and the collection fails to load as the font does.
    /// </summary>
    [FuzzTarget("fonts-collection", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetCollectionSeeds))]
    internal static void ReadCollection(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(data) is not (FontTags.TrueType or FontTags.AppleTrueType or FontTags.OpenTypeCff))
            return;

        // The header of the collection, two copies of the directory, then the font with its own directory
        var directoryLength = 12 + (BinaryPrimitives.ReadUInt16BigEndian(data[4..]) * 16);
        if (directoryLength > data.Length)
            return;

        var start = 20 + (directoryLength * 2);
        var file = new byte[start + data.Length];
        "ttcf\0\x01\0\0\0\0\0\x02"u8.CopyTo(file);
        data.CopyTo(file.AsSpan(start));
        for (var i = 0; i < 2; i++)
        {
            var directory = file.AsSpan(20 + (i * directoryLength), directoryLength);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12 + (i * 4)), (uint)(20 + (i * directoryLength)));
            data[..directoryLength].CopyTo(directory);
            for (var record = 12; record < directoryLength; record += 16)
            {
                // A table outside the font stays outside the collection
                var offset = BinaryPrimitives.ReadUInt32BigEndian(directory[(record + 8)..]);
                BinaryPrimitives.WriteUInt32BigEndian(directory[(record + 8)..], (uint)Math.Min(uint.MaxValue, (long)offset + start));
            }
        }

        var (error, alone) = Load(data);
        var (collectionError, faces) = Load(file);

        // The tables of the font can overlap: a collection reads less of them
        if (collectionError is FontResourceLimitException { Kind: FontResourceLimitKind.FontBytes })
            return;

        FuzzAssert.Equal(error?.Message, collectionError?.Message, "A font loads differently in a collection");
        if (alone is null || faces is null)
            return;

        var font = alone[0];
        FuzzAssert.Equal(2, faces.Length, "The collection does not have two faces");
        foreach (var face in faces)
        {
            FuzzAssert.Equal(Describe(font), Describe(face), "A face of a collection is not the font it is made of");
            for (var i = 0; i < font.NamedInstances.Length; i++)
            {
                FuzzAssert.True(font.NamedInstances[i].Coordinates.SequenceEqual(face.NamedInstances[i].Coordinates), "A named instance of a face of a collection is not the one of the font");
            }

            for (var character = 0; character < 0x3000; character++)
            {
                if (font.MapCodePoint(character) != face.MapCodePoint(character))
                    FuzzAssert.Fail($"U+{character:X4} has another glyph in a collection");
            }

            for (var glyph = 0; glyph < Math.Min(font.GlyphCount, MaxComparedGlyphs); glyph++)
            {
                if (font.GetAdvanceWidth(glyph) != face.GetAdvanceWidth(glyph))
                    FuzzAssert.Fail($"The glyph {glyph} has another advance in a collection");
            }
        }

        FuzzAssert.True(faces[0].NamedInstances == faces[1].NamedInstances, "The faces of a collection do not share their instances");

        static (string, string, string?, int, int, int, FontOutlineKind, int, int, bool) Describe(FontFace face)
            => (face.FamilyName, face.SubfamilyName, face.PostScriptName, face.Weight, face.WidthClass, face.GlyphCount, face.Outlines, face.Axes.Length, face.NamedInstances.Length, face.HasLegacyKerning);

        static (FontException? Error, FontFace[]? Faces) Load(ReadOnlySpan<byte> file)
        {
            try
            {
                return (null, FontLoader.Load(file, SharedEnvironment));
            }
            catch (FontException exception)
            {
                return (exception, null);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCollectionSeeds()
        => GetFontSeeds().Where(seed => BinaryPrimitives.ReadUInt32BigEndian(seed.Data) is FontTags.TrueType or FontTags.AppleTrueType or FontTags.OpenTypeCff);

    private static IEnumerable<(string Name, byte[] Data)> GetCharacterMapSeeds()
    {
        // The tables of the fonts, then the ones of the unit tests: a symbol font with another subtable, groups in order
        // and out of order, the codes of Macintosh Roman, and an encoding that is not supported.
        foreach (var seed in GetFontSeeds())
        {
            var faces = FontLoader.Load(seed.Data, SharedEnvironment);
            if (faces[0].TryGetTable(FontTags.Cmap, out var table) && table.Length < 12 * 1024)
                yield return (seed.Name, WithGlyphCount(faces[0].GlyphCount, table.ToArray()));
        }

        byte[] symbol = WriteSegments((0xF041, 0xF043, 2));
        yield return ("symbol", WithGlyphCount(10, WriteCharacterMaps((0, 3, WriteSegments(('B', 'B', 5), (0x3B1, 0x3B1, 6))), (3, 0, symbol))));
        yield return ("segments-overlap", WithGlyphCount(10, WriteCharacterMaps((3, 1, WriteSegments((0x100, 0x120, 2), ('A', 'Z', 1), (0x110, 0x140, 1))))));
        yield return ("groups", WithGlyphCount(10, WriteCharacterMaps((3, 10, WriteGroups(12, ('A', 'C', 2), ('D', 'F', 0), (0x1FFFF, 0x20002, 1), (0x10FFFE, 0x110005, 3))))));
        yield return ("groups-many-to-one", WithGlyphCount(10, WriteCharacterMaps((3, 10, WriteGroups(13, ('A', 0x1FFFF, 1), ('B', 'C', 0), (0x20000, 0x20005, 2))))));
        yield return ("macintosh", WithGlyphCount(300, WriteCharacterMaps((1, 0, [0, 0, 1, 6, 0, 0, .. Enumerable.Range(0, 256).Select(code => (byte)code)]))));
        yield return ("unsupported", WithGlyphCount(10, WriteCharacterMaps((3, 2, symbol))));

        static byte[] WithGlyphCount(int glyphCount, byte[] table) => [(byte)glyphCount, (byte)(glyphCount >> 8), .. table];
    }

    private static byte[] WriteCharacterMaps(params (int Platform, int Encoding, byte[] Subtable)[] subtables)
    {
        var header = new byte[4 + (subtables.Length * 8)];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), (ushort)subtables.Length);
        var offset = header.Length;
        for (var i = 0; i < subtables.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4 + (i * 8)), (ushort)subtables[i].Platform);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6 + (i * 8)), (ushort)subtables[i].Encoding);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8 + (i * 8)), (uint)offset);
            offset += subtables[i].Subtable.Length;
        }

        return [.. header, .. subtables.SelectMany(subtable => subtable.Subtable)];
    }

    /// <summary>Writes a format 4 subtable: each segment maps consecutive characters to consecutive glyphs.</summary>
    private static byte[] WriteSegments(params (int Start, int End, int Glyph)[] segments)
    {
        var count = segments.Length;
        var result = new byte[16 + (count * 8)];
        BinaryPrimitives.WriteUInt16BigEndian(result, 4);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), (ushort)result.Length);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6), (ushort)(count * 2));
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(14 + (i * 2)), (ushort)segments[i].End);
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(16 + (count * 2) + (i * 2)), (ushort)segments[i].Start);
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(16 + (count * 4) + (i * 2)), (ushort)(segments[i].Glyph - segments[i].Start));
        }

        return result;
    }

    private static byte[] WriteGroups(int format, params (uint Start, uint End, int Glyph)[] groups)
    {
        var result = new byte[16 + (groups.Length * 12)];
        BinaryPrimitives.WriteUInt16BigEndian(result, (ushort)format);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)result.Length);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12), (uint)groups.Length);
        for (var i = 0; i < groups.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(16 + (i * 12)), groups[i].Start);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20 + (i * 12)), groups[i].End);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(24 + (i * 12)), (uint)groups[i].Glyph);
        }

        return result;
    }

    /// <summary>
    /// Puts the input as the <c>COLR</c> table of a font with three colors: the display list of a glyph must be
    /// balanced, refer to numbers, paints and stops it has, and be the same the second time; the offsets of the stops of
    /// a gradient go from 0 to 1 in order; and the box of the glyph contains the clip boxes its fills cover.
    /// </summary>
    [FuzzTarget("fonts-color-glyphs", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetColorGlyphSeeds))]
    [FuzzDictionary(nameof(ColorGlyphTokens))]
    internal static void ReadColorGlyphs(ReadOnlySpan<byte> data)
    {
        var tables = new SortedDictionary<uint, byte[]>(SvgBaseTables.Value)
        {
            [FontTags.Colr] = data.ToArray(),
            [FontTags.Cpal] = FontColorWriter.WriteCpal([[(255, 0, 0, 255), (0, 255, 0, 255), (0, 0, 255, 128)]]),
        };
        FontFace face;
        try
        {
            face = FontLoader.Load(FontSubsetter.WriteSfnt(FontTags.TrueType, tables), SharedEnvironment)[0];
        }
        catch (FontException)
        {
            return;
        }

        using var scratch = new GlyphScratch(SharedEnvironment.CreateAllocator("fuzz"));
        for (var glyphId = 0; glyphId < face.GlyphCount; glyphId++)
        {
            ColorGlyph? glyph;
            var budget = new GlyphBudget(Limits);
            try
            {
                glyph = face.BuildColorGlyph(glyphId, palette: 0, scratch, ref budget);
            }
            catch (FontException)
            {
                continue;
            }

            if (glyph is null)
                continue;

            FuzzAssert.True(glyph.Ops.Length <= Limits.MaxGlyphComplexity && glyph.Stops.Length <= Limits.MaxGlyphComplexity, $"The glyph {glyphId} has {glyph.Ops.Length} operations and {glyph.Stops.Length} stops, more than its budget");
            CheckColorPaints(glyph);
            CheckColorOperations(glyph);

            budget = new GlyphBudget(Limits);
            var other = face.BuildColorGlyph(glyphId, palette: 0, scratch, ref budget);
            FuzzAssert.True(other is not null && glyph.Ops.SequenceEqual(other.Ops) && glyph.Paints.SequenceEqual(other.Paints) && glyph.Stops.SequenceEqual(other.Stops) && glyph.Numbers.SequenceEqual(other.Numbers), $"The glyph {glyphId} has another display list the second time");
        }
    }

    private static void CheckColorPaints(ColorGlyph glyph)
    {
        foreach (var number in glyph.Numbers)
        {
            FuzzAssert.True(double.IsFinite(number), $"The display list has the number {number}");
        }

        foreach (var paint in glyph.Paints)
        {
            FuzzAssert.True(paint.Transform == -1 || (paint.Transform >= 0 && paint.Transform + 6 <= glyph.Numbers.Length), $"The transformation {paint.Transform} of a paint is not in the numbers");
            FuzzAssert.True(paint.FirstStop >= 0 && paint.StopCount > 0 && paint.FirstStop + paint.StopCount <= glyph.Stops.Length, $"The stops {paint.FirstStop} (+{paint.StopCount}) of a paint are not in the display list");
            if (paint.Kind == ColorPaintKind.Solid)
                continue;

            FuzzAssert.True((uint)paint.Geometry < (uint)glyph.Numbers.Length, $"The geometry {paint.Geometry} of a gradient is not in the numbers");
            var previous = 0d;
            foreach (var stop in glyph.Stops.Slice(paint.FirstStop, paint.StopCount))
            {
                FuzzAssert.True(stop.Offset >= previous && stop.Offset <= 1, $"A stop at {stop.Offset} follows a stop at {previous}");
                previous = stop.Offset;
            }
        }
    }

    private static void CheckColorOperations(ColorGlyph glyph)
    {
        // The box of each open clip, or null for an outline. The first operation can be the clip box of the glyph itself,
        // which is then the box of the glyph: the other boxes are only drawn within it.
        var clips = new Stack<(double XMin, double YMin, double XMax, double YMax)?>();
        var outlines = 0;
        var layers = 1;
        var maxClips = 0;
        var maxLayers = 1;
        (double XMin, double YMin, double XMax, double YMax)? root = null;
        for (var i = 0; i < glyph.Ops.Length; i++)
        {
            var op = glyph.Ops[i];
            FuzzAssert.True(op.Transform == -1 || (op.Transform >= 0 && op.Transform + 6 <= glyph.Numbers.Length), $"The transformation {op.Transform} of an operation is not in the numbers");
            switch (op.Kind)
            {
                case ColorOpKind.PushClipBox:
                    FuzzAssert.True(op.Paint >= 0 && op.Paint + 4 <= glyph.Numbers.Length, $"The clip box {op.Paint} is not in the numbers");
                    clips.Push(GetTransformedBox(glyph, op));
                    root ??= i == 0 ? clips.Peek() : null;
                    break;

                case ColorOpKind.PushClipGlyph:
                    clips.Push(null);
                    outlines++;
                    break;

                case ColorOpKind.PopClip:
                    FuzzAssert.True(clips.Count > 0, "The display list ends a clip that is not open");
                    outlines -= clips.Pop() is null ? 1 : 0;
                    break;

                case ColorOpKind.PushLayer:
                    layers++;
                    break;

                case ColorOpKind.PopLayer:
                    FuzzAssert.True(layers > 1, "The display list ends a layer that is not open");
                    layers--;
                    break;

                default:
                    FuzzAssert.True((uint)op.Paint < (uint)glyph.Paints.Length, $"The paint {op.Paint} is not in the display list");
                    if (op.Kind == ColorOpKind.FillClip && outlines == 0 && clips.TryPeek(out var clip) && clip is { } box)
                    {
                        var limit = root ?? box;
                        box = (Math.Max(box.XMin, limit.XMin), Math.Max(box.YMin, limit.YMin), Math.Min(box.XMax, limit.XMax), Math.Min(box.YMax, limit.YMax));
                        FuzzAssert.True(!(box.XMin < box.XMax && box.YMin < box.YMax) || (glyph.XMin <= box.XMin && glyph.YMin <= box.YMin && glyph.XMax >= box.XMax && glyph.YMax >= box.YMax), $"The glyph fills {box}, outside its box ({glyph.XMin}, {glyph.YMin}, {glyph.XMax}, {glyph.YMax})");
                    }

                    break;
            }

            maxClips = Math.Max(maxClips, clips.Count);
            maxLayers = Math.Max(maxLayers, layers);
        }

        FuzzAssert.Equal((0, 1), (clips.Count, layers), "The display list leaves clips or layers open");
        FuzzAssert.True(maxClips <= glyph.ClipDepth && maxLayers <= glyph.LayerDepth, $"The display list opens {maxClips} clips and {maxLayers} layers, and declares {glyph.ClipDepth} and {glyph.LayerDepth}");
    }

    private static (double XMin, double YMin, double XMax, double YMax) GetTransformedBox(ColorGlyph glyph, ColorOp op)
    {
        var sides = glyph.Numbers.Slice(op.Paint, 4);
        if (op.Transform < 0)
            return (sides[0], sides[1], sides[2], sides[3]);

        var matrix = glyph.Numbers.Slice(op.Transform, 6);
        var (xMin, yMin, xMax, yMax) = (double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var (x, y) in ((double, double)[])[(sides[0], sides[1]), (sides[0], sides[3]), (sides[2], sides[1]), (sides[2], sides[3])])
        {
            var tx = (matrix[0] * x) + (matrix[2] * y) + matrix[4];
            var ty = (matrix[1] * x) + (matrix[3] * y) + matrix[5];
            (xMin, yMin, xMax, yMax) = (Math.Min(xMin, tx), Math.Min(yMin, ty), Math.Max(xMax, tx), Math.Max(yMax, ty));
        }

        return (xMin, yMin, xMax, yMax);
    }

    /// <summary>
    /// Gets the seeds of the color glyphs, those of the unit tests: layers of version 0, each kind of gradient, linear
    /// gradients that are not drawn, a color line that several paints share, and glyphs painted by others with their clip boxes.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetColorGlyphSeeds()
    {
        yield return ("colr-layers", FontColorWriter.WriteColr(new() { [1] = [(2, 0), (3, 0xFFFF)], [4] = [(5, 2)] }));

        var line = new FontColorLine(1, (0.75, 0, 1), (0.25, 1, 0.5), (0.5, 2, 1));
        yield return ("colr-gradients", Write(
            new()
            {
                [1] = new FontColorPaint.Glyph(2, new FontColorPaint.Linear(line, 0, 0, 1024, 0, 0, 1024)),
                [2] = new FontColorPaint.Glyph(3, new FontColorPaint.Linear(line, 0, 0, 1, 2, 49, 98)),
                [3] = new FontColorPaint.Glyph(3, new FontColorPaint.Linear(line, 0, 0, 1024, 0, 0, 0)),
                [4] = new FontColorPaint.Layers([.. Enumerable.Repeat(new FontColorPaint.ColrGlyph(1), 8)]),
            }));

        var filled = new FontColorPaint.ColrGlyph(1);
        yield return ("colr-clip-boxes", Write(
            new()
            {
                [1] = new FontColorPaint.Solid(0),
                [2] = filled,
                [3] = new FontColorPaint.Layers(new FontColorPaint.Glyph(5, new FontColorPaint.Solid(1)), new FontColorPaint.Translate(filled, 64, 128)),
                [4] = new FontColorPaint.Glyph(5, filled),
                [5] = new FontColorPaint.Translate(filled, 64, 128),
            },
            new() { [1] = (128, 0, 896, 768), [5] = (0, 0, 512, 512) }));

        static byte[] Write(SortedDictionary<int, FontColorPaint> paints, SortedDictionary<int, (int XMin, int YMin, int XMax, int YMax)>? clipBoxes = null)
            => FontColorWriter.WriteColr([], paints, clipBoxes);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPaletteSeeds()
    {
        // Version 0: two palettes of two colors. Version 1: the backgrounds of the palettes, and palettes that share
        // their colors.
        yield return ("cpal-palettes", WritePaletteTable(entryCount: 2, [0, 2], colorCount: 4, types: null));
        yield return ("cpal-types", WritePaletteTable(entryCount: 2, [0, 1, 2], colorCount: 4, types: [1, 2, 3]));

        // Palettes with more colors than the table has records: the table is left out.
        yield return ("cpal-missing-colors", WritePaletteTable(entryCount: 4, [0, 2], colorCount: 4, types: null));

        // 800 palettes of 1,500 colors that share their records: the palettes beyond 2^20 colors are ignored.
        yield return ("cpal-shared", WritePaletteTable(entryCount: 1500, new int[800], colorCount: 1500, types: null));
    }

    private static byte[] WritePaletteTable(int entryCount, int[] firstRecords, int colorCount, int[]? types)
    {
        var headerLength = 12 + (firstRecords.Length * 2) + (types is null ? 0 : 12);
        var table = new byte[headerLength + (colorCount * 4) + (firstRecords.Length * 4)];
        BinaryPrimitives.WriteUInt16BigEndian(table, (ushort)(types is null ? 0 : 1));
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)entryCount);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), (ushort)firstRecords.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(6), (ushort)colorCount);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8), (uint)headerLength);
        for (var i = 0; i < firstRecords.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(12 + (i * 2)), (ushort)firstRecords[i]);
        }

        for (var i = 0; i < colorCount * 4; i++)
        {
            table[headerLength + i] = (byte)(i * 37);
        }

        if (types is not null)
        {
            var typesOffset = headerLength + (colorCount * 4);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(12 + (firstRecords.Length * 2)), (uint)typesOffset);
            for (var i = 0; i < types.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(typesOffset + (i * 4)), (uint)types[i]);
            }
        }

        return table;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        // The family names of the unit tests: the platforms Unicode, Windows (two languages, one value twice) and Macintosh.
        yield return ("names-platforms", WriteNameTable(
            [(0, 3, 0, 1, "Unicode"), (3, 1, 0x0409, 1, "Windows"), (3, 1, 0x040C, 1, "Windows"), (3, 1, 0x0409, 16, "Typographic"), (1, 0, 0, 1, "Mac")],
            overlapping: false));

        // Records whose strings overlap in the storage: each one a different value.
        yield return ("names-overlapping", WriteNameTable([.. Enumerable.Range(0, 200).Select(i => (3, 1, i, 1, "Overlapping family name"))], overlapping: true));
    }

    private static byte[] WriteNameTable((int Platform, int Encoding, int Language, int NameId, string Value)[] records, bool overlapping)
    {
        var storage = new List<byte>();
        var strings = new List<(int Offset, int Length)>();
        for (var i = 0; i < records.Length; i++)
        {
            var bytes = records[i].Platform == 1 ? System.Text.Encoding.Latin1.GetBytes(records[i].Value) : System.Text.Encoding.BigEndianUnicode.GetBytes(records[i].Value);
            if (overlapping)
            {
                // The strings start two bytes apart in one string: a window of the storage for each record.
                if (i == 0)
                {
                    storage.AddRange(System.Text.Encoding.BigEndianUnicode.GetBytes(string.Concat(Enumerable.Repeat(records[i].Value, 20))));
                }

                strings.Add((i * 2, bytes.Length));
                continue;
            }

            strings.Add((storage.Count, bytes.Length));
            storage.AddRange(bytes);
        }

        var storageOffset = 6 + (records.Length * 12);
        var table = new byte[storageOffset + storage.Count];
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)records.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), (ushort)storageOffset);
        for (var i = 0; i < records.Length; i++)
        {
            var record = table.AsSpan(6 + (i * 12), 12);
            BinaryPrimitives.WriteUInt16BigEndian(record, (ushort)records[i].Platform);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], (ushort)records[i].Encoding);
            BinaryPrimitives.WriteUInt16BigEndian(record[4..], (ushort)records[i].Language);
            BinaryPrimitives.WriteUInt16BigEndian(record[6..], (ushort)records[i].NameId);
            BinaryPrimitives.WriteUInt16BigEndian(record[8..], (ushort)strings[i].Length);
            BinaryPrimitives.WriteUInt16BigEndian(record[10..], (ushort)strings[i].Offset);
        }

        storage.CopyTo(table, storageOffset);
        return table;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFontSeeds(string prefix = "Seeds/fonts/")
    {
        var assembly = typeof(FontsFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[prefix.Length..], memory.ToArray());
        }
    }

    private sealed record BaseFont(string Name, SortedDictionary<uint, byte[]> Tables, byte[][] Glyphs, int[] SimpleGlyphs);

    private sealed record GlyphOutcome(string? Error, double Advance, double[] Path, int Contours);

    private sealed record ShapingSettings(UnicodeScript Script, uint[] Languages, bool IsRightToLeft, bool IsVertical, bool AreCharactersMirrored, ShapingFeature[] Features, double PointSize);

    private sealed record ShapingOutcome(string? Error, (int Glyph, int Cluster)[]? Glyphs, (int, int, int, int, int, byte)[] Positions);

    /// <summary>Records the commands of an outline, and checks that its coordinates are finite.</summary>
    /// <summary>
    /// Records an outline and checks the hints of its charstring: finite stems, and masks of one bit per stem given
    /// before them.
    /// </summary>
    private sealed class HintCheckingSink : OutlineSink, ICffHintSink
    {
        private int _stemCount;

        public RecordingSink Outline { get; } = new();

        public int HintCount { get; private set; }

        public void AddStem(bool isHorizontal, double edge, double width)
        {
            FuzzAssert.True(double.IsFinite(edge) && double.IsFinite(width), $"The glyph has the stem {edge} {width}");
            _stemCount++;
            HintCount++;
        }

        public void SetMask(ReadOnlySpan<byte> mask, bool isCounterMask)
        {
            FuzzAssert.Equal((_stemCount + 7) / 8, mask.Length, "A mask does not have one bit per stem");
            HintCount++;
        }

        public override void MoveTo(double x, double y) => Outline.MoveTo(x, y);

        public override void LineTo(double x, double y) => Outline.LineTo(x, y);

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => Outline.QuadraticTo(controlX, controlY, x, y);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Outline.CubicTo(control1X, control1Y, control2X, control2Y, x, y);

        public override void Close() => Outline.Close();
    }

    /// <summary>Checks that the coordinates of an outline are finite, and that each contour is closed once.</summary>
    private sealed class ClosedContoursSink : OutlineSink
    {
        public bool IsOpen { get; private set; }

        public override void MoveTo(double x, double y)
        {
            FuzzAssert.True(!IsOpen, "A contour starts before the previous one is closed");
            IsOpen = true;
            Check(x, y);
        }

        public override void LineTo(double x, double y) => Check(x, y);

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => Check(controlX, controlY, x, y);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => Check(control1X, control1Y, control2X, control2Y, x, y);

        public override void Close()
        {
            FuzzAssert.True(IsOpen, "A contour is closed twice");
            IsOpen = false;
        }

        private void Check(params ReadOnlySpan<double> coordinates)
        {
            FuzzAssert.True(IsOpen, "A line or a curve is outside a contour");
            foreach (var coordinate in coordinates)
            {
                FuzzAssert.True(double.IsFinite(coordinate), $"The outline has the coordinate {coordinate}");
            }
        }
    }

    private sealed class RecordingSink : OutlineSink
    {
        public List<double> Values { get; } = [];

        public int Contours { get; private set; }

        public override void MoveTo(double x, double y)
        {
            Contours++;
            Add(0, x, y);
        }

        public override void LineTo(double x, double y) => Add(1, x, y);

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            Add(2, controlX, controlY);
            Add(x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            Add(3, control1X, control1Y);
            Add(control2X, control2Y);
            Add(x, y);
        }

        public override void Close() => Values.Add(4);

        private void Add(int command, double x, double y)
        {
            Values.Add(command);
            Add(x, y);
        }

        private void Add(double x, double y)
        {
            FuzzAssert.True(double.IsFinite(x) && double.IsFinite(y), $"The outline has the point ({x}, {y})");
            Values.Add(x);
            Values.Add(y);
        }
    }
}
