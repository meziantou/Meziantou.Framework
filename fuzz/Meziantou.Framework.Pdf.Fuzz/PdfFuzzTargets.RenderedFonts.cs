using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Fonts;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.Rendering.Images;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static readonly string[] Type1Tokens = ["/CharStrings", "/Subrs", "/lenIV", "-1 def\n", "4 def\n", "dup ", " begin\n", "/.notdef", "/A", " RD ", " -| ", " ND\n", " |-\n", "end\n", " 1 ", " 5 "];

    private static readonly byte[][] Jpeg2000BoxTokens = FuzzDictionary.Binary("jp2c", "jp2h", "ftyp", "jP  ", "\0\0\0\0", "\0\0\0\u0001", "\0\0\0\u0008", "\0\0\0\0\0\0\0\u0010", "ÿÿÿÿ");

    /// <summary>
    /// The locations of the glyphs of a TrueType program. Each byte is the size of the square of a glyph, the first byte the
    /// step between the glyphs in the order of the data: a program draws the same glyphs whatever the order of their data.
    /// </summary>
    [FuzzTarget("pdf-truetype-glyph-order", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetGlyphOrderSeeds))]
    internal static void TrueTypeGlyphOrder(byte step, ReadOnlySpan<byte> sizes)
    {
        if (sizes.IsEmpty)
            return;

        var glyphs = new byte[sizes.Length][];
        for (var i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = CreateSquareGlyph(sizes[i] + 1);
        }

        // A permutation of the glyphs: a rotation, then a reversal for the odd steps
        var order = Enumerable.Range(0, glyphs.Length).Select(i => (i + (step >> 1)) % glyphs.Length).ToArray();
        if ((step & 1) != 0)
        {
            Array.Reverse(order);
        }

        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var program = TrueTypeFontProgram.Read(CreateProgram(glyphs, order), cache);
        FuzzAssert.Equal(glyphs.Length, program.GlyphCount, "The number of glyphs");
        for (var i = 0; i < glyphs.Length; i++)
        {
            var bounds = program.GetPath(i)?.GetTightBounds();
            FuzzAssert.True(bounds is { } value && Math.Abs(value.Width - (sizes[i] + 1)) < 1e-6 && Math.Abs(value.Height - (sizes[i] + 1)) < 1e-6, $"The glyph {i} has the bounds {bounds}, not a side of {sizes[i] + 1}");
        }
    }

    private static byte[] Shorts(params int[] values)
    {
        var result = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(result.AsSpan(i * 2), (short)values[i]);
        }

        return result;
    }

    private static byte[] CreateSquareGlyph(int side) => [.. Shorts(1, 0, 0, side, side, 3, 0), 1, 1, 1, 1, .. Shorts(0, side, 0, -side, 0, 0, side, 0), 0, 0];

    private static byte[] CreateProgram(byte[][] glyphs, int[] order, params (string Tag, byte[] Data)[] metrics) => CreateProgram(glyphs, order, int.MaxValue, metrics);

    private static byte[] CreateProgram(byte[][] glyphs, int[] order, int glyfLength, params (string Tag, byte[] Data)[] metrics)
    {
        var locations = new int[glyphs.Length + 1];
        var glyf = new List<byte>();
        foreach (var glyph in order)
        {
            locations[glyph] = glyf.Count / 2;
            glyf.AddRange(glyphs[glyph]);
        }

        locations[^1] = glyf.Count / 2;
        (string Tag, byte[] Data)[] tables = [("glyf", [.. glyf.Take(glyfLength)]), ("head", [.. new byte[18], .. Shorts(1000), .. new byte[34]]), ("loca", Shorts(locations)), ("maxp", Shorts(0, 1, glyphs.Length)), .. metrics];
        var directory = new List<byte>(Shorts(0, 1, tables.Length, 0, 0, 0));
        var data = new List<byte>();
        foreach (var (tag, table) in tables)
        {
            directory.AddRange(Encoding.Latin1.GetBytes(tag));
            directory.AddRange(Shorts(0, 0, 0, 12 + (tables.Length * 16) + data.Count, 0, table.Length));
            data.AddRange(table);
        }

        return [.. directory, .. data];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGlyphOrderSeeds()
    {
        yield return ("ordered", [0, 99, 199, 49, 49]);
        yield return ("reversed", [1, 99, 199, 49, 49]);
        yield return ("rotated", [6, 10, 20, 30, 40, 50, 60]);
        yield return ("rotated-reversed", [7, 10, 20, 30, 40, 50, 60]);
    }

    /// <summary>
    /// The end of the glyphs of a TrueType program. The first byte is the number of bytes that the data lacks, and each other
    /// byte the size of the square of a glyph: the glyphs whose data is there are drawn as they are, and one that lacks its
    /// padding only is too.
    /// </summary>
    [FuzzTarget("pdf-truetype-truncated-glyphs", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetTruncatedGlyphSeeds))]
    internal static void TrueTypeTruncatedGlyphs(byte missing, ReadOnlySpan<byte> sizes)
    {
        if (sizes.IsEmpty)
            return;

        // The two last bytes of each glyph are its padding
        const int PaddingLength = 2;
        var glyphs = new byte[sizes.Length][];
        for (var i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = CreateSquareGlyph(sizes[i] + 1);
        }

        var length = Math.Max(0, (glyphs.Length * glyphs[0].Length) - missing);
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var program = TrueTypeFontProgram.Read(CreateProgram(glyphs, [.. Enumerable.Range(0, glyphs.Length)], length), cache);
        for (var i = 0; i < glyphs.Length; i++)
        {
            try
            {
                var bounds = program.GetPath(i)?.GetTightBounds();
                if (((i + 1) * glyphs[0].Length) - PaddingLength <= length)
                {
                    FuzzAssert.True(bounds is { } value && Math.Abs(value.Width - (sizes[i] + 1)) < 1e-6 && Math.Abs(value.Height - (sizes[i] + 1)) < 1e-6, $"The glyph {i} has the bounds {bounds}, not a side of {sizes[i] + 1}");
                }
            }
            catch (Exception ex) when (RenderCache.IsContentError(ex) && ((i + 1) * glyphs[0].Length) - PaddingLength > length)
            {
                // The data of the glyph is truncated
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTruncatedGlyphSeeds()
    {
        yield return ("complete", [0, 99, 199, 49]);
        yield return ("padding", [2, 99, 199, 49]);
        yield return ("odd", [1, 99, 199, 49]);
        yield return ("last-glyph", [20, 99, 199, 49]);
        yield return ("two-glyphs", [50, 99, 199, 49]);
        yield return ("empty", [255, 99]);
    }

    /// <summary>
    /// The CIDs of the codes of the predefined CMaps. The first byte is the CMap, and the data the text: the character of the
    /// CID of a code in the collection of the font is the text of the code, and its width is the one of the CID.
    /// </summary>
    [FuzzTarget("pdf-predefined-cmap-cids", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetPredefinedCMapSeeds))]
    internal static void PredefinedCMapCids(byte encoding, ReadOnlySpan<byte> text)
    {
        var (name, ordering) = FuzzReader.Pick(PredefinedEncodings, encoding);
        var collection = new PdfDictionary { [PdfNames.Registry] = PdfString.FromText("Adobe"), [PdfNames.Ordering] = PdfString.FromText(ordering), [PdfName.Create("Supplement")] = PdfInteger.Get(0) };
        var characters = CidCollection.TryGet(new PdfDictionary { [PdfNames.CIDSystemInfo] = collection })!;
        var descendant = new PdfDictionary { [PdfNames.Subtype] = PdfName.Create("CIDFontType0"), [PdfNames.CIDSystemInfo] = collection, [PdfNames.DW] = PdfInteger.Get(1000), [PdfNames.W] = PdfArray.FromNumbers(1, 65535, 500) };
        var font = new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfName.Create("Type0"), [PdfNames.Encoding] = PdfName.Create(name), [PdfNames.DescendantFonts] = new PdfArray(descendant) };
        var decoder = (CompositeFontDecoder)PdfFontDecoder.Create(font, new DerivedObjectCache());
        while (!text.IsEmpty)
        {
            var (code, length) = decoder.ReadCode(text);
            FuzzAssert.True(length >= 1 && length <= 4, $"The code has {length} bytes");
            var cid = decoder.GetCid(code);
            FuzzAssert.Equal(cid == 0 ? 1 : 0.5, decoder.GetWidth(code), "The width of the code");

            // In the collections, the half-width backslash and tilde of Japan and Korea are a yen sign and an overline, and the half-width space of GB1 is an en space
            if (cid != 0 && decoder.GetText(code) is var expected && characters.GetText(cid) is { } character && (expected, character) is not (("\\", "\u00A5") or ("~", "\u203E") or (" ", "\u2002")))
            {
                FuzzAssert.Equal(expected, character, "The character of the CID of the code");
            }

            text = text[Math.Min(length, text.Length)..];
        }
    }

    private static readonly (string Name, string Ordering)[] PredefinedEncodings =
    [
        ("90ms-RKSJ-H", "Japan1"), ("90msp-RKSJ-V", "Japan1"), ("EUC-H", "Japan1"), ("H", "Japan1"), ("UniJIS-UTF16-H", "Japan1"), ("UniJIS-UCS2-HW-H", "Japan1"),
        ("GBK-EUC-H", "GB1"), ("GBKp-EUC-H", "GB1"), ("UniGB-UTF8-H", "GB1"), ("ETen-B5-H", "CNS1"), ("UniCNS-UTF32-H", "CNS1"), ("KSCms-UHC-H", "Korea1"), ("KSCms-UHC-HW-H", "Korea1"), ("UniAKR-UTF16-H", "KR"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetPredefinedCMapSeeds()
    {
        yield return ("shift-jis", [0, 0x93, 0xFA, 0x96, 0x7B, 0x41, 0xB1]);
        yield return ("shift-jis-proportional", [1, 0x93, 0xFA, 0x41, 0x7E]);
        yield return ("euc", [2, 0xC6, 0xFC, 0x41]);
        yield return ("utf-16", [4, 0x65, 0xE5, 0, 0x41, 0xD8, 0x40, 0xDC, 0x0B]);
        yield return ("half-width", [5, 0, 0x20, 0, 0x7E]);
        yield return ("gbk", [6, 0xD6, 0xD0, 0x41]);
        yield return ("big5", [9, 0xA4, 0xA4, 0x41]);
        yield return ("uhc", [12, 0xC7, 0xD1, 0x41]);
        yield return ("korean", [13, 0xAC, 0]);
    }

    /// <summary>
    /// The horizontal metrics of a TrueType program. The first byte is the number of glyphs with an advance width, the second
    /// one the number of bytes that the table lacks, and each
    /// other byte the side bearing of a glyph, whose outline starts at 0: the bearing places the outline, and a glyph whose
    /// bearing is not in the table keeps its coordinates. The size of the glyphs does not change.
    /// </summary>
    [FuzzTarget("pdf-truetype-side-bearings", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSideBearingSeeds))]
    internal static void TrueTypeSideBearings(byte metricCount, byte missing, ReadOnlySpan<byte> bearings)
    {
        if (bearings.IsEmpty)
            return;

        var glyphs = new byte[bearings.Length][];
        var hmtx = new List<byte>();
        for (var i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = CreateSquareGlyph(100);
            hmtx.AddRange(i < metricCount ? Shorts(100, (sbyte)bearings[i]) : Shorts((sbyte)bearings[i]));
        }

        var length = Math.Max(0, hmtx.Count - missing);
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var program = TrueTypeFontProgram.Read(CreateProgram(glyphs, [.. Enumerable.Range(0, glyphs.Length)], ("hhea", [.. new byte[34], .. Shorts(metricCount)]), ("hmtx", [.. hmtx.Take(length)])), cache);
        for (var i = 0; i < glyphs.Length; i++)
        {
            var end = i < metricCount ? (i + 1) * 4 : (metricCount * 4) + ((i - metricCount + 1) * 2);
            var expected = metricCount > 0 && end <= length ? (sbyte)bearings[i] : 0;
            var bounds = program.GetPath(i)?.GetTightBounds();
            FuzzAssert.True(bounds is { } value && Math.Abs(value.Left - expected) < 1e-6 && Math.Abs(value.Width - 100) < 1e-6, $"The glyph {i} has the bounds {bounds}, not the left {expected}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSideBearingSeeds()
    {
        yield return ("all", [3, 0, 80, 0, 246]);
        yield return ("shared-width", [1, 0, 80, 10, 20, 30]);
        yield return ("truncated", [2, 3, 80, 10, 20, 30]);
        yield return ("no-metrics", [0, 0, 80, 10]);
    }

    /// <summary>
    /// The keys of an inline image. Each byte writes a key, abbreviated or not, with its position as the value: the last
    /// abbreviated key wins over the full keys, wherever they are.
    /// </summary>
    [FuzzTarget("pdf-inline-image-keys", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetInlineImageKeySeeds))]
    internal static void InlineImageKeys(ReadOnlySpan<byte> data)
    {
        (string Abbreviation, string Name)[] keys = [("W", "Width"), ("H", "Height"), ("BPC", "BitsPerComponent"), ("CS", "ColorSpace"), ("D", "Decode"), ("DP", "DecodeParms"), ("F", "Filter"), ("IM", "ImageMask"), ("I", "Interpolate")];
        var inline = new PdfDictionary();
        for (var i = 0; i < data.Length; i++)
        {
            var (abbreviation, name) = keys[(data[i] >> 1) % keys.Length];
            inline[PdfName.Create((data[i] & 1) == 0 ? abbreviation : name)] = PdfInteger.Get(i);
        }

        foreach (var expanded in (PdfDictionary[])[PdfImageOccurrence.ExpandInlineKeys(inline), PdfImageOccurrence.ExpandInlineDictionary(inline)])
        {
            foreach (var (abbreviation, name) in keys)
            {
                var expected = inline[PdfName.Create(abbreviation)] ?? inline[PdfName.Create(name)];
                FuzzAssert.Equal((expected as PdfInteger)?.Value, (expanded[PdfName.Create(name)] as PdfInteger)?.Value, $"The value of {name}");
                FuzzAssert.True(expanded[PdfName.Create(abbreviation)] is null, $"The key {abbreviation} is not expanded");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInlineImageKeySeeds()
    {
        yield return ("abbreviated-first", [0, 2, 4, 1, 3, 5]);
        yield return ("full-first", [1, 3, 5, 0, 2, 4]);
        yield return ("full-only", [1, 3, 5, 7, 9, 11, 13, 15, 17]);
    }

    /// <summary>
    /// The encrypted part of a Type 1 program, given in clear: the names of its glyphs are those of its charstrings, each
    /// once, <c>.notdef</c> first, and a composite font draws the glyph of each index.
    /// </summary>
    [FuzzTarget("pdf-type1-glyph-names", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetType1Seeds))]
    [FuzzDictionary(nameof(Type1Tokens))]
    internal static void Type1GlyphNames(ReadOnlySpan<byte> privateText)
    {
        var data = new List<byte>("%!PS-AdobeFont-1.0: Test\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\ncurrentfile eexec\n"u8.ToArray());
        var key = 55665;
        foreach (var value in (byte[])[1, 2, 3, 4, .. privateText])
        {
            var encrypted = (byte)(value ^ (key >> 8));
            key = (((encrypted + key) * 52845) + 22719) & 0xFFFF;
            data.Add(encrypted);
        }

        var bytes = data.ToArray();
        Type1FontProgram program;
        try
        {
            program = Type1FontProgram.Read(bytes, length2: 0);
        }
        catch (InvalidPdfContentException)
        {
            return;
        }

        var names = program.GlyphNames;
        FuzzAssert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count(), "The number of distinct names");
        FuzzAssert.True(names.All(program.HasGlyph), "A name has no charstring");
        FuzzAssert.True(!program.HasGlyph(".notdef") || names[0] == ".notdef", ".notdef is not the first glyph");

        var stream = new PdfStream(new PdfDictionary());
        stream.SetData(bytes);
        var descendant = new PdfDictionary { [PdfNames.Subtype] = PdfName.Create("CIDFontType0"), [PdfNames.FontDescriptor] = new PdfDictionary { [PdfNames.FontFile] = stream } };
        var font = new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfName.Create("Type0"), [PdfNames.Encoding] = PdfName.Create("Identity-H"), [PdfNames.DescendantFonts] = new PdfArray(descendant) };
        using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
        var renderFont = RenderFontFactory.Create(font, cache);
        for (var i = 0; i <= Math.Min(names.Count, 32) && renderFont is not null; i++)
        {
            var path = renderFont.GetGlyphPath(renderFont.Decoder.ReadCode([0, (byte)i]).Code);
            FuzzAssert.True(path is null || i < names.Count, $"The CID {i} has a glyph");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetType1Seeds()
    {
        // hsbw, rmoveto, three lines, closepath and endchar, not encrypted
        byte[] square = [139, 239, 13, 139, 139, 21, 169, 139, 5, 139, 169, 5, 109, 139, 5, 9, 14];
        yield return ("notdef-last", Create("first", "last", ".notdef"));
        yield return ("duplicate", Create(".notdef", "A", "A"));
        yield return ("empty", []);
        yield return ("two-subroutine-arrays", [.. "dup /Private 2 dict dup begin\n/lenIV -1 def\n/Subrs 1 array\ndup 0 1 RD \u000B NP\n/Subrs 1 array\ndup 0 1 RD \u000B NP\n"u8, .. Create(".notdef", "A")]);

        byte[] Create(params string[] names)
        {
            var result = new List<byte>("dup /Private 2 dict dup begin\n/lenIV -1 def\n2 index /CharStrings 3 dict dup begin\n"u8.ToArray());
            foreach (var name in names)
            {
                result.AddRange(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"/{name} {square.Length} RD ")));
                result.AddRange(square);
                result.AddRange(" ND\n"u8);
            }

            result.AddRange("end\nend\nmark currentfile closefile\n"u8);
            return [.. result];
        }
    }

    /// <summary>A TrueType font named in Chinese: its codes have the text of the same bytes in a composite font with the <c>GBK-EUC-H</c> CMap.</summary>
    [FuzzTarget("pdf-gbk-truetype", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetGbkSeeds))]
    internal static void GbkTrueTypeFont(ReadOnlySpan<byte> text)
    {
        var cache = new DerivedObjectCache();
        var simple = PdfFontDecoder.Create(new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfNames.TrueType, [PdfNames.BaseFont] = PdfName.Create("\u00CB\u00CE\u00CC\u00E5") }, cache);
        var collection = new PdfDictionary { [PdfName.Create("Registry")] = PdfString.FromText("Adobe"), [PdfName.Create("Ordering")] = PdfString.FromText("GB1"), [PdfName.Create("Supplement")] = PdfInteger.Get(2) };
        var descendant = new PdfDictionary { [PdfNames.Subtype] = PdfName.Create("CIDFontType2"), [PdfName.Create("CIDSystemInfo")] = collection };
        var composite = PdfFontDecoder.Create(new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfName.Create("Type0"), [PdfNames.Encoding] = PdfName.Create("GBK-EUC-H"), [PdfNames.DescendantFonts] = new PdfArray(descendant) }, cache);
        FuzzAssert.True(simple is GbkFontDecoder, "The font is not recognized by its name");

        while (!text.IsEmpty)
        {
            var (code, length) = simple.ReadCode(text);
            var (expectedCode, expectedLength) = composite.ReadCode(text);
            FuzzAssert.Equal(expectedLength, length, "The length of the code");
            FuzzAssert.True(length >= 1 && length <= text.Length, $"The code has {length} bytes");
            FuzzAssert.Equal(composite.GetText(expectedCode), simple.GetText(code), "The text of the code");
            FuzzAssert.Equal(length == 2 ? 1 : 0.5, simple.GetWidth(code), "The width of the code");
            text = text[length..];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGbkSeeds()
    {
        yield return ("mixed", [0x41, 0xD6, 0xD0, 0x41]);
        yield return ("edges", [0x7F, 0x80, 0x81, 0x40, 0xFE, 0xFE, 0xFF, 0x20, 0xD6]);
    }

    /// <summary>
    /// The boxes of a JP2 file: the codestream is a part of the data. The first byte is the number of boxes written before a
    /// codestream made of the data, which is then found as it was written.
    /// </summary>
    [FuzzTarget("pdf-jpeg2000-boxes", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetJpeg2000BoxSeeds))]
    [FuzzDictionary(nameof(Jpeg2000BoxTokens))]
    internal static void Jpeg2000Codestream(byte options, ReadOnlySpan<byte> data)
    {
        if (Jpeg2000Boxes.GetCodestream(data) is { } codestream)
        {
            FuzzAssert.True(data.IndexOf("jp2c"u8) >= 0 && data.IndexOf(codestream) >= 0, "The codestream is not a part of the data");
        }

        var file = new List<byte>();
        for (var i = 0; i < (options & 15); i++)
        {
            AddBox("free", data[..Math.Min(i, data.Length)], isLong: (i & 1) != 0);
        }

        AddBox("jp2c", data, isLong: (options & 16) != 0);
        FuzzAssert.True(Jpeg2000Boxes.GetCodestream(file.ToArray()).AsSpan().SequenceEqual(data), "The codestream is not the one of the file");

        void AddBox(string type, ReadOnlySpan<byte> content, bool isLong)
        {
            Span<byte> header = stackalloc byte[16];
            BinaryPrimitives.WriteInt32BigEndian(header, isLong ? 1 : content.Length + 8);
            Encoding.Latin1.GetBytes(type, header[4..]);
            BinaryPrimitives.WriteInt64BigEndian(header[8..], content.Length + 16);
            file.AddRange(isLong ? header : header[..8]);
            file.AddRange(content);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpeg2000BoxSeeds()
    {
        yield return ("codestream", [2, 0, 0, 0, 8, .. "free"u8, 0, 0, 0, 12, .. "jp2c"u8, 1, 2, 3, 4]);
        yield return ("to-the-end", [16, 0, 0, 0, 0, .. "jp2c"u8, 0xFF, 0x4F]);
        yield return ("long", [19, 0, 0, 0, 1, .. "jp2c"u8, 0, 0, 0, 0, 0, 0, 0, 18, 0xFF, 0x4F]);
        yield return ("truncated", [0, 0, 0, 1, 0, .. "jp2c"u8, 1]);
    }

    /// <summary>
    /// The rectangle a generated appearance is drawn in. The first byte is the type of the annotation, and the data its
    /// coordinates, two bytes each: the rectangle contains the one of the annotation and its points, and is the one of the
    /// annotation when it already contains them.
    /// </summary>
    [FuzzTarget("pdf-annotation-bounds", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetAnnotationBoundsSeeds))]
    internal static void AnnotationBounds(byte type, ReadOnlySpan<byte> data)
    {
        var (subtype, entry) = FuzzReader.Pick([("Line", "L"), ("PolyLine", "Vertices"), ("Polygon", "Vertices"), ("Ink", "InkList"), ("Highlight", "QuadPoints"), ("Squiggly", "QuadPoints")], type);
        var points = new List<double>();
        while (data.Length >= 2 && points.Count < 64)
        {
            points.Add(BinaryPrimitives.ReadInt16BigEndian(data) / 16d);
            data = data[2..];
        }

        if (points.Count % 2 != 0)
        {
            points.RemoveAt(points.Count - 1);
        }

        var coordinates = PdfArray.FromNumbers([.. points]);
        var annotation = new PdfDictionary { [PdfNames.Subtype] = PdfName.Create(subtype), [PdfName.Create(entry)] = subtype == "Ink" ? new PdfArray(new PdfObject[] { coordinates }) : coordinates };
        var rectangle = new PdfRectangle(0, 0, 100, 100);
        var bounds = AppearanceGenerator.GetBounds(annotation, rectangle);
        FuzzAssert.True(bounds.Left <= 0 && bounds.Bottom <= 0 && bounds.Right >= 100 && bounds.Top >= 100, $"The bounds {bounds} do not contain the rectangle");

        // The quadrilaterals up to 1 point outside of the rectangle do not change it, nor do the lines, 1 point wide, that it contains
        var margin = entry == "QuadPoints" ? -1 : 0.5;
        var isInside = points.TrueForAll(value => value >= margin && value <= 100 - margin);
        FuzzAssert.Equal(isInside, bounds == rectangle, "Whether the rectangle is kept");
        for (var i = 0; i < points.Count && !isInside; i += 2)
        {
            FuzzAssert.True(points[i] >= bounds.Left && points[i] <= bounds.Right && points[i + 1] >= bounds.Bottom && points[i + 1] <= bounds.Top, $"The bounds {bounds} do not contain the point ({points[i]}, {points[i + 1]})");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAnnotationBoundsSeeds()
    {
        yield return ("inside", [0, 0, 160, 3, 32, 5, 160, 3, 32]);
        yield return ("outside", [0, 0, 160, 3, 32, 32, 0, 3, 32]);
        yield return ("ink", [3, 0xFF, 0, 3, 32, 32, 0, 3, 32, 0, 0, 0x80, 0]);
        yield return ("empty", [1]);
    }
}
