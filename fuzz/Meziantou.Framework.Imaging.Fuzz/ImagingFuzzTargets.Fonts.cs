using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The most fonts of a collection <see cref="FontTarget"/> reads.</summary>
    private const int MaxFontsOfCollection = 4;

    /// <summary>
    /// Characters of the fonts of the corpus (with pairs that kern, ligatures, marks to compose and to attach, a fraction),
    /// a character none of them has, a line break and a variation selector.
    /// </summary>
    private const string FontSampleText = "AVo fi\u00C9B\uFE00 e\u0301\u0302 ffl To. 1\u20442\n\u65E5\u306E \U0001F600";

    private const uint SvgTag = 0x53564720; // "SVG "
    private const uint CpalTag = 0x4350414C; // "CPAL"
    private const uint TrueTypeTag = 0x00010000;

    /// <summary>Small enough for a glyph that expands without end to be stopped quickly, large enough for the glyphs of the corpus.</summary>
    private static readonly ImageConfiguration FontConfiguration = new()
    {
        Limits = new ImageResourceLimits { MaxFontBytes = 16 * 1024 * 1024, MaxGlyphComplexity = 50_000, MaxLiveAllocationBytes = 64 * 1024 * 1024 },
    };

    /// <summary>The bitmaps without colors of a font are read like its other tables.</summary>
    private static readonly FontLoadOptions FontOptions = new() { UseEmbeddedBitmaps = true, Configuration = FontConfiguration };

    /// <summary>The same limits, with the outlines of the glyphs that have bitmaps without colors.</summary>
    private static readonly FontLoadOptions FontOptionsWithoutBitmaps = new() { UseEmbeddedBitmaps = false, Configuration = FontConfiguration };

    private static readonly SolidBrush FontTextBrush = new(new Rgba32(10, 20, 30, 200));
    private static readonly LinearGradientBrush FontColorGradient = new(new PointD(0, 0), new PointD(60, 40), [new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255, 80))]);
    private static readonly VectorPath FontColorPath = new VectorPathBuilder().MoveTo(4, 40).QuadraticBezierTo(30, -10, 60, 30).Build();
    private static readonly Pen FontTextPen = new(new SolidBrush(new Rgba32(200, 100, 0)), 1.5);

    /// <summary>The tags of the tables, and the signatures of the containers and of the outlines.</summary>
    private static byte[][] FontTokens =>
    FuzzDictionary.Binary([
        "\0\u0001\0\0", "OTTO", "true", "ttcf", "wOFF", "wOF2", "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "glyf", "loca",
        "CFF ", "CFF2", "fvar", "gvar", "avar", "HVAR", "MVAR", "STAT", "COLR", "CPAL", "sbix", "CBDT", "CBLC", "EBDT", "EBLC", "SVG ", "GSUB", "GPOS", "GDEF",
        "kern", "morx", "\0\0", "\0\u0001", "ÿÿ", "\u0080\0", "\u007Fÿ",
    ]);

    /// <summary>
    /// The markup of SVG the mutations insert: elements, attributes and values the renderer of the SVG glyphs reads, and the
    /// magic number of gzip.
    /// </summary>
    private static string[] SvgGlyphTokens =>
    [
        "<g>", "</g>", "<use href=\"#glyph2\"/>", "<use href=\"#img\"/>", "<use xlink:href=\"#loop\"/>", "<rect width=\"1e9\" height=\"-1\"/>", "<path d=\"M0 0L1e30 1e30Z\"/>",
        "transform=\"scale(0)\"", "transform=\"rotate(1e300)\"", "transform=\"skewX(90)\"", "fill=\"url(#r)\"", "stroke-width=\"1e308\"", "opacity=\"NaN\"",
        "clip-path=\"url(#left)\"", "viewBox=\"0 0 0 0\"", "r=\"-5\"", "offset=\"200%\"", "var(--color99)", "&#x1F600;", "<!DOCTYPE svg [<!ENTITY a \"&a;\">]>", "&a;",
        "id=\"glyph2\"", "id=\"glyph3\"", "id=\"glyph4\"", "<symbol", "<clipPath", "<linearGradient", "<radialGradient", "<stop", "<image", "<polyline", "<polygon",
    ];

    /// <summary>The documents of the unit tests, and the features of the renderer: gradients, clips, uses, symbols, strokes, images.</summary>
    private static readonly string[] SvgGlyphDocuments =
    [
        """<svg version="1.1" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><defs><rect id="half" x="64" y="0" width="384" height="256"/><linearGradient id="fade" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#000"/><stop offset="100%" style="stop-color: rgb(0, 0, 255)"/></linearGradient></defs><g id="glyph2" fill="red"><rect x="128" y="-768" width="768" height="768"/><rect x="384" y="-512" width="256" height="256" fill="var(--color0, black)"/></g><g id="glyph3" transform="translate(0,-512)"><use xlink:href="#half" fill="var(--color1, yellow)"/><use xlink:href="#half" y="256" style="fill: url(#missing) #00ffff"/></g><path id="glyph4" d="M0 0V-512H512V0Z" fill="url(#fade)"/></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" id="glyph2" viewBox="0 1024 1024 1024" preserveAspectRatio="xMinYMax slice"><clipPath id="left" transform="rotate(10 512 512)"><rect x="0" y="0" width="384" height="4096"/><circle cx="512" cy="512" r="100" clip-rule="evenodd"/></clipPath><rect x="0" y="192" width="768" height="1024" rx="32" fill="#0000ff" clip-path="url(#left)" opacity="0.5"/></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><defs><radialGradient id="r" cx="50%" cy="50%" r="50%" fx="10%" fy="90%" spreadMethod="reflect" gradientTransform="skewX(20) scale(1.5)"><stop offset="0.2" stop-color="gold" stop-opacity="0.5"/><stop offset="0.1" stop-color="navy"/></radialGradient><radialGradient id="r2" xlink:href="#r" gradientUnits="userSpaceOnUse" r="300"/><symbol id="s"><ellipse cx="200" cy="-200" rx="150" ry="80" fill="url(#r2)"/></symbol></defs><g id="glyph2"><use xlink:href="#s" x="10"/><polyline points="0,0 100,-100 200,0 300" fill="none" stroke="url(#r)" stroke-width="40" stroke-dasharray="20 10" stroke-linecap="round" stroke-linejoin="bevel"/><polygon points="0,-800 500,-800 250,-400" fill-rule="evenodd" fill="currentColor" stroke="red" stroke-opacity="0.5" stroke-miterlimit="2"/><line x1="0" y1="0" x2="1000" y2="-1000" stroke="context-stroke"/></g></svg>""",
        """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="2048" height="1024"><g id="glyph2" transform="matrix(1 0 0.2 1 0 0) translate(0 -800)"><image id="img" x="0" y="0" width="500" height="300" preserveAspectRatio="xMidYMid meet" xlink:href="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=="/><g id="loop"><use xlink:href="#loop"/><use xlink:href="#glyph2"/></g><text>A</text><switch><rect width="10" height="10"/></switch></g></svg>""",
    ];

    /// <summary>The tables of boxes.ttf (the glyphs 2 to 5 are A to D) with two palettes, which the SVG table of <see cref="SvgGlyphsTarget"/> completes.</summary>
    private static readonly Lazy<SortedDictionary<uint, byte[]>> SvgGlyphBaseTables = new(() =>
    {
        var face = LoadFontResource("Fonts/boxes.ttf").Face;
        var tables = new SortedDictionary<uint, byte[]>();
        foreach (var tag in face.TableTags)
        {
            if (face.TryGetTable(tag, out var table))
            {
                tables[tag] = table.ToArray();
            }
        }

        tables[CpalTag] = [0, 0, 0, 2, 0, 2, 0, 4, 0, 0, 0, 16, 0, 0, 0, 2, 255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 255, 255, 255, 0];
        return tables;
    });

    /// <summary>
    /// A font file read from the input, loaded by <see cref="FontCollection.Load(ReadOnlySpan{byte}, FontLoadOptions?)"/>
    /// and used as the library uses its fonts: loading it may only fail with the documented exceptions, and without its
    /// bitmaps without colors (fewer tables to read) it loads whenever it loads with them, with the same fonts and glyph
    /// counts. Each font (at most 4 of a collection), the ends of its variation axes, a place between them and its last
    /// named instance give their names, a number of units per em from 16 to 16384, a glyph count from 1 to 65535 and a
    /// finite line height; a text laid out with each of them is refused with a documented exception or has two lines of
    /// finite measures, is filled (and stroked), and has a path that is not empty when its ink bounds are not (unless the
    /// font draws glyphs with colors or images); the glyphs the font draws with colors or images are laid out and filled
    /// with a solid color and a gradient along a path. The input is a byte of options (bits 0 and 1: the style, as it is,
    /// synthetic bold and oblique in Serbian, or synthetic bold in traditional Chinese; bit 2: stroked), then the font.
    /// </summary>
    [FuzzTarget("imaging-font", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetFontSeeds))]
    [FuzzDictionary(nameof(FontTokens))]
    internal static void FontTarget(byte options, ReadOnlySpan<byte> data)
    {
        FontCollection? withBitmaps;
        try
        {
            withBitmaps = FontCollection.Load(data, FontOptions);
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or UnknownImageFormatException or ImageResourceLimitException)
        {
            withBitmaps = null;
        }

        FontCollection outlinesOnly;
        try
        {
            outlinesOnly = FontCollection.Load(data, FontOptionsWithoutBitmaps);
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or UnknownImageFormatException or ImageResourceLimitException)
        {
            FuzzAssert.True(withBitmaps is null, $"The font loads with its bitmaps but not without them: {exception.GetType().Name}: {exception.Message}");
            return;
        }

        FuzzAssert.True(withBitmaps is null || (withBitmaps.Count == outlinesOnly.Count && withBitmaps.Select(font => font.GlyphCount).SequenceEqual(outlinesOnly.Select(font => font.GlyphCount))), $"The file has {withBitmaps?.Count} font(s) with its bitmaps and {outlinesOnly.Count} without them, or their glyphs differ");

        // The instances of a variable font are fonts too: the ends of the axes, a place between them and a named instance
        var collection = withBitmaps ?? outlinesOnly;
        var fonts = new List<Font>();
        foreach (var font in collection.Take(MaxFontsOfCollection))
        {
            fonts.Add(font);
            try
            {
                var axes = font.VariationAxes;
                if (axes.Count == 0)
                    continue;

                _ = font.NamedInstances.Count;
                fonts.Add(font.WithVariations([.. axes.Select(axis => new FontVariationSetting(axis.Tag, axis.Minimum))]));
                fonts.Add(font.WithVariations([.. axes.Select(axis => new FontVariationSetting(axis.Tag, axis.Maximum))]));
                fonts.Add(font.WithVariations([.. axes.Select((axis, index) => new FontVariationSetting(axis.Tag, axis.Minimum + ((axis.Maximum - axis.Minimum) * (index % 2 == 0 ? 0.37 : 0.81))))]));
                if (font.NamedInstances.Count > 0)
                {
                    fonts.Add(font.WithVariations(font.NamedInstances[^1]));
                }
            }
            catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
            {
                // A malformed variation table: the documented outcomes
            }
        }

        foreach (var font in fonts)
        {
            _ = (font.FamilyName, font.SubfamilyName, font.PostScriptName, font.Weight, font.IsItalic, font.IsMonospaced);
            var metrics = font.GetMetrics(16);
            FuzzAssert.True(font.UnitsPerEm is >= 16 and <= 16384 && font.GlyphCount is >= 1 and <= 65535 && double.IsFinite(metrics.LineHeight), $"The font has {font.UnitsPerEm} units per em, {font.GlyphCount} glyphs and a line height of {metrics.LineHeight}");
            CheckFontText(font, options);
        }
    }

    /// <summary>
    /// Lays out a text with a font and draws it: a layout is refused with a documented exception or is created, and a
    /// layout that was created is drawn, filled, stroked and converted to a path, without any exception.
    /// </summary>
    private static void CheckFontText(Font font, byte options)
    {
        var style = (options & 3) switch
        {
            1 => new TextStyle(font, 16) { Synthesis = FontSynthesis.Bold | FontSynthesis.Oblique, Language = "sr" },
            2 => new TextStyle(font, 12) { Synthesis = FontSynthesis.Bold, Language = "zh-Hant" },
            _ => new TextStyle(font, 13.5),
        };

        TextLayout layout;
        try
        {
            layout = TextLayout.Create(FontSampleText, style);
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            return;
        }

        FuzzAssert.True(double.IsFinite(layout.Width) && layout.Width >= 0 && layout.LineCount == 2 && double.IsFinite(layout.InkBounds.Width) && double.IsFinite(layout.InkBounds.Height), $"The layout is {layout.Width} wide, has {layout.LineCount} lines and the ink bounds {layout.InkBounds}");

        using (var image = new Image<Rgba32>(40, 28))
        {
            image.Draw((layout, withStroke: (options & 4) != 0), static (canvas, state) =>
            {
                canvas.FillText(FontTextBrush, state.layout, new PointD(1.5, 2));
                if (state.withStroke)
                {
                    canvas.StrokeText(FontTextPen, state.layout, new PointD(-3, 1.25));
                }
            });
        }

        // A color glyph, or a glyph that is an image, can draw something without having an outline of its own
        var path = layout.ToPath(new PointD(1.5, 2));
        FuzzAssert.False(path.IsEmpty && !layout.InkBounds.IsEmpty && !font.HasColorGlyphs && !font.Face.HasBitmapGlyphs, "The layout has ink bounds and an empty path");
        if (font.HasColorGlyphs)
        {
            CheckFontColorGlyphs(font);
        }
    }

    /// <summary>
    /// Lays out and draws characters a font draws with its own colors, at a point and along a path, with a solid brush and
    /// with a gradient as the color of the text: a layout is refused with a documented exception or is drawn without any.
    /// </summary>
    private static void CheckFontColorGlyphs(Font font)
    {
        var text = new StringBuilder();
        var count = 0;
        try
        {
            _ = font.ColorPalettes.Count;
            foreach (var (first, last) in (ReadOnlySpan<(int, int)>)[(0x21, 0x7E), (0x263A, 0x263A), (0x1F600, 0x1F64F), (0x1F970, 0x1F970), (0xF0100, 0xF1500)])
            {
                for (var codePoint = first; codePoint <= last && count < 14; codePoint += first == 0xF0100 ? 0x51 : 1)
                {
                    var glyph = font.Face.MapCodePoint(codePoint);
                    if (font.Face.IsColorGlyph(glyph) || font.Face.TryGetBitmapGlyph(glyph, 11.5, out _))
                    {
                        text.Append(char.ConvertFromUtf32(codePoint));
                        count++;
                    }
                }
            }
        }
        catch (Exception exception) when (exception is FontException or ImageResourceLimitException)
        {
            return;
        }

        if (count == 0)
            return;

        TextLayout layout;
        try
        {
            layout = TextLayout.Create(text.ToString(), new TextStyle(font, 11.5) { ColorPaletteIndex = count & 1 }, new TextLayoutOptions { MaxWidth = 60 });
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            return;
        }

        FuzzAssert.True(double.IsFinite(layout.InkBounds.Width) && double.IsFinite(layout.InkBounds.Height), $"The layout of color glyphs has the ink bounds {layout.InkBounds}");
        using var image = new Image<Rgba32>(64, 48);
        image.Draw(layout, static (canvas, layout) =>
        {
            canvas.FillText(FontTextBrush, layout, new PointD(0.5, 1.25));
            canvas.FillText(FontColorGradient, layout, FontColorPath);
        });
    }

    /// <summary>
    /// The glyphs A to D of a font whose <c>SVG </c> table has a document read from the input, for the glyphs 2 and 3 as it
    /// is and for the glyphs 4 and 5 compressed with gzip (or as it is too), laid out and drawn, also turned and from their
    /// glyph identifiers: the renderer of the SVG glyphs reads untrusted XML, paths, transformations, paints and images. Only
    /// the documented exceptions may escape, and the box of the text is finite. The input is a byte of options (bit 0: the
    /// second copy is not compressed, bit 1: the second palette), then the document.
    /// </summary>
    [FuzzTarget("imaging-svg-glyphs")]
    [FuzzSeedSource(nameof(GetSvgGlyphSeeds))]
    [FuzzDictionary(nameof(SvgGlyphTokens))]
    internal static void SvgGlyphsTarget(byte options, ReadOnlySpan<byte> data)
    {
        var document = data.ToArray();
        var compressed = (options & 1) == 0 ? Gzip(document) : document;
        var table = new byte[10 + 2 + 24 + document.Length + compressed.Length];
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(2), 10);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(10), 2);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(14), 3);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(16), 26);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(20), (uint)document.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(26), 5);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(28), 26 + (uint)document.Length);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(32), (uint)compressed.Length);
        document.CopyTo(table, 36);
        compressed.CopyTo(table, 36 + document.Length);
        var tables = new SortedDictionary<uint, byte[]>(SvgGlyphBaseTables.Value) { [SvgTag] = table };

        // The other tables are those of a valid font: a document that is not one does not make the font unloadable
        var font = Font.Load(WriteSfnt(tables), FontOptions);
        TextLayout layout;
        try
        {
            layout = TextLayout.Create("ABCD", new TextStyle(font, 11.5) { ColorPaletteIndex = (options >> 1) & 1 }, new TextLayoutOptions { MaxWidth = 60 });
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            return;
        }

        FuzzAssert.True(double.IsFinite(layout.InkBounds.Width) && double.IsFinite(layout.InkBounds.Height), $"The layout of SVG glyphs has the ink bounds {layout.InkBounds}");
        try
        {
            using var image = new Image<Rgba32>(64, 48);
            image.Draw((layout, font), static (canvas, state) =>
            {
                canvas.FillText(FontTextBrush, state.layout, new PointD(0.5, 1.25));
                canvas.Transform(AffineTransform.CreateRotation(30), state, static (canvas, state) => canvas.FillGlyphs(FontTextBrush, state.font, 23, [new PositionedGlyph(2, new PointD(10, 30)), new PositionedGlyph(4, new PointD(30, 30))]));
            });
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException)
        {
            // A document that is refused when it is drawn
        }
    }

    /// <summary>Writes a TrueType font from its tables, sorted by tag.</summary>
    private static byte[] WriteSfnt(SortedDictionary<uint, byte[]> tables)
    {
        var count = tables.Count;
        var directoryLength = 12 + (16 * count);
        var output = new byte[directoryLength + tables.Values.Sum(table => (table.Length + 3) & ~3)];
        var entrySelector = BitOperations.Log2((uint)count);
        var searchRange = (1 << entrySelector) * 16;
        BinaryPrimitives.WriteUInt32BigEndian(output, TrueTypeTag);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(6), (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(8), (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(10), (ushort)((count * 16) - searchRange));
        var offset = directoryLength;
        var record = 12;
        foreach (var (tag, data) in tables)
        {
            data.CopyTo(output.AsSpan(offset));
            var padded = (data.Length + 3) & ~3;
            uint checksum = 0;
            for (var i = 0; i < padded; i += 4)
            {
                checksum += BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(offset + i));
            }

            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(record), tag);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(record + 4), checksum);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(record + 8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(record + 12), (uint)data.Length);
            offset += padded;
            record += 16;
        }

        return output;
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFontSeeds()
    {
        var assembly = typeof(ImagingFuzzTargets).Assembly;
        var index = 0;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/fonts/", StringComparison.Ordinal) || name.StartsWith("Fonts/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            if (buffer.Length > 64 * 1024)
                continue;

            // Each font in one of the styles, stroked one time out of two
            yield return (name[(name.IndexOf('/', StringComparison.Ordinal) + 1)..], [(byte)index++, .. buffer.ToArray()]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgGlyphSeeds()
    {
        for (var i = 0; i < SvgGlyphDocuments.Length; i++)
        {
            for (var options = 0; options < 4; options++)
            {
                yield return FuzzSeed.FromText($"document-{i}-{options}", [(byte)options], SvgGlyphDocuments[i]);
            }
        }
    }
}
