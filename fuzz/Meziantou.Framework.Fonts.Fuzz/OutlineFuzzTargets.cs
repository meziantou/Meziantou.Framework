using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Fonts.Fuzz;

/// <summary>
/// A font file must only fail to load with <see cref="FontException"/>, and load without its bitmaps without colors
/// whenever it loads with them, with the same faces. The character map gives glyphs of the font, the advances of a font
/// are 16-bit values, and every glyph of a face and of its instances decodes to well-formed contours with coordinates in
/// range, or fails with <see cref="FontException"/>. An instance gives the same advances each time they are read, and the
/// variation data it reads again and again is bounded by the size of the font.
/// </summary>
public static class OutlineFuzzTargets
{
    /// <summary>The most faces of a collection the target reads.</summary>
    private const int MaxFaces = 4;

    /// <summary>The most glyphs of a face the target decodes: a sample of the glyphs of a larger face.</summary>
    private const int MaxDecodedGlyphs = 400;

    // Small enough for a glyph that expands without end to be stopped quickly, large enough for the glyphs of the corpus
    private static readonly FontResourceLimits Limits = new()
    {
        MaxEncodedBytes = 4 * 1024 * 1024,
        MaxFontBytes = 16 * 1024 * 1024,
        MaxGlyphComplexity = 50_000,
    };

    private static readonly PooledFontEnvironment Environment = new(Limits, 64 * 1024 * 1024);

    // The tags of the tables of the outlines, of the character map, of the variations and of the bitmaps, the signatures
    // of the containers, and the ends of the 16-bit values
    private static readonly byte[][] OutlineTokens =
    FuzzDictionary.Binary([
        "\0\x01\0\0", "OTTO", "true", "ttcf", "wOFF", "wOF2", "cmap", "head", "hhea", "hmtx", "maxp", "glyf", "loca", "CFF ", "CFF2",
        "fvar", "gvar", "avar", "HVAR", "VVAR", "MVAR", "GDEF", "vhea", "vmtx", "VORG", "EBLC", "EBDT", "CBLC", "CBDT", "sbix", "\0\0", "\0\x01", "\xFF\xFF", "\x80\0", "\x7F\xFF",
    ]);

    /// <summary>
    /// Loads a font file with and without its bitmaps without colors, and reads every face (at most 4 of a collection)
    /// and the instances at the ends of its axes and between them: the character map from U+0000 to U+30FF and a
    /// variation sequence give glyphs of the font, the advances of a face are 16-bit values (those of an instance add
    /// deltas that can be anything), and each glyph (a sample of 400 of a larger face) decodes to contours that are
    /// opened, drawn and closed, with coordinates within the largest one, or fails with <see cref="FontException"/>.
    /// </summary>
    [FuzzTarget("fonts-outlines", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetOutlineSeeds))]
    [FuzzDictionary(nameof(OutlineTokens))]
    internal static void Outlines(ReadOnlySpan<byte> data)
    {
        FontFace[]? withBitmaps;
        try
        {
            withBitmaps = FontLoader.Load(data, Environment, useEmbeddedBitmaps: true);
        }
        catch (FontException)
        {
            withBitmaps = null;
        }

        FontFace[] outlinesOnly;
        try
        {
            outlinesOnly = FontLoader.Load(data, Environment, useEmbeddedBitmaps: false);
        }
        catch (FontException exception)
        {
            FuzzAssert.True(withBitmaps is null, $"The font loads with its bitmaps but not without them: {exception.GetType().Name}: {exception.Message}");
            return;
        }

        FuzzAssert.True(withBitmaps is null || (withBitmaps.Length == outlinesOnly.Length && withBitmaps.Select(face => face.GlyphCount).SequenceEqual(outlinesOnly.Select(face => face.GlyphCount))), $"The file has {withBitmaps?.Length} face(s) with its bitmaps and {outlinesOnly.Length} without them, or their glyphs differ");

        var faces = new List<FontFace>();
        foreach (var face in (withBitmaps ?? outlinesOnly).Take(MaxFaces))
        {
            faces.Add(face);
            var axes = face.Axes;
            if (axes.Length == 0)
                continue;

            var minimum = new int[axes.Length];
            var maximum = new int[axes.Length];
            var between = new int[axes.Length];
            for (var i = 0; i < axes.Length; i++)
            {
                minimum[i] = axes[i].Minimum;
                maximum[i] = axes[i].Maximum;
                between[i] = (int)(axes[i].Minimum + ((axes[i].Maximum - (long)axes[i].Minimum) * (i % 2 == 0 ? 37 : 81) / 100));
            }

            foreach (var coordinates in (ReadOnlySpan<int[]>)[minimum, maximum, between])
            {
                try
                {
                    faces.Add(face.WithCoordinates(coordinates));
                }
                catch (InvalidFontException)
                {
                    // A malformed table that varies the font
                }
            }
        }

        using var scratch = new GlyphScratch(Environment.CreateAllocator("fuzz"));
        foreach (var face in faces)
        {
            CheckCharacterMap(face);
            var isInstance = face.Instance is not null;
            var step = Math.Max(1, face.GlyphCount / MaxDecodedGlyphs);
            for (var glyph = 0; glyph < face.GlyphCount; glyph += step)
            {
                CheckMetrics(face, glyph, scratch);
                var sink = new CheckingSink();
                try
                {
                    // The advance of an instance is the one of the font and a delta, which can be anything
                    var advance = face.GetAdvanceWidth(glyph);
                    FuzzAssert.True(isInstance || advance is >= 0 and <= ushort.MaxValue, $"The advance of the glyph {glyph} is {advance}");
                    var budget = new GlyphBudget(face.Data.Limits);
                    face.DecodeOutline(glyph, sink, scratch, ref budget);
                }
                catch (FontException)
                {
                    // A malformed glyph: what was emitted before the error is not checked, since the error interrupted a contour
                    continue;
                }

                FuzzAssert.True(sink.Defect is null, $"The outline of the glyph {glyph} is malformed: {sink.Defect}");
            }

            // The deltas of the items of many regions are added up once: a table can be read twice at most
            if (face.Instance is { } instance)
            {
                foreach (var deltas in new[] { instance.AdvanceDeltas, instance.VerticalDeltas, instance.BaselineDeltas, instance.LayoutDeltas })
                {
                    FuzzAssert.True(deltas is null || deltas.KeptRegionsRead <= 2L * face.Data.Bytes.Length, $"The instance read {deltas?.KeptRegionsRead} regions of a font of {face.Data.Bytes.Length} bytes");
                }
            }
        }
    }

    /// <summary>
    /// The advances an instance keeps are those it computes, and the box and the vertical origin of a glyph are read or fail
    /// with <see cref="FontException"/>.
    /// </summary>
    private static void CheckMetrics(FontFace face, int glyph, GlyphScratch scratch)
    {
        var width = Read(() => face.GetAdvanceWidth(glyph));
        FuzzAssert.Equal(width, Read(() => face.GetAdvanceWidth(glyph)), $"The advance width of the glyph {glyph} changes");
        FuzzAssert.Equal(width, Read(() =>
        {
            var budget = new GlyphBudget(face.Data.Limits);
            return face.GetAdvanceWidth(glyph, ref budget);
        }), $"The advance width the instance keeps for the glyph {glyph} is not the one of its tables");

        var height = Read(() => face.GetAdvanceHeight(glyph));
        FuzzAssert.Equal(height, Read(() => face.GetAdvanceHeight(glyph)), $"The advance height of the glyph {glyph} changes");
        Read(() =>
        {
            face.GetVerticalOrigin(glyph, scratch, out _, out var y);
            return y;
        });

        Read(() => face.GetLayoutDelta(glyph >> 8, glyph & 0xFF));
        Read(() =>
        {
            var hasBounds = face.TryGetGlyphBounds(glyph, scratch, out var bounds);
            FuzzAssert.True(!hasBounds || (bounds.XMin <= bounds.XMax && bounds.YMin <= bounds.YMax), $"The glyph {glyph} has the box {bounds}");
            return hasBounds ? 1 : 0;
        });

        static string Read(Func<int> read)
        {
            try
            {
                return read().ToString(CultureInfo.InvariantCulture);
            }
            catch (FontException exception)
            {
                return exception.GetType().Name;
            }
        }
    }

    /// <summary>The character map never gives a glyph the font does not have.</summary>
    private static void CheckCharacterMap(FontFace face)
    {
        for (var codePoint = 0; codePoint < 0x3100; codePoint++)
        {
            var glyph = face.MapCodePoint(codePoint);
            FuzzAssert.True((uint)glyph < (uint)face.GlyphCount, $"U+{codePoint:X4} maps to the glyph {glyph} of a font of {face.GlyphCount} glyphs");
        }

        face.MapVariation('A', 0xFE00, out var variationGlyph);
        FuzzAssert.True((uint)variationGlyph < (uint)face.GlyphCount, $"A variation sequence maps to the glyph {variationGlyph} of a font of {face.GlyphCount} glyphs");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutlineSeeds()
    {
        var assembly = typeof(OutlineFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/", StringComparison.Ordinal) && !name.EndsWith(".afm", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            if (memory.Length <= 128 * 1024)
            {
                yield return (name["Seeds/".Length..], memory.ToArray());
            }
        }
    }

    /// <summary>Checks the structure of an outline: contours that are opened, drawn and closed, with coordinates in range.</summary>
    private sealed class CheckingSink : OutlineSink
    {
        private bool _isOpen;
        private string? _defect;

        /// <summary>Gets the first defect of the outline, or <see langword="null"/>.</summary>
        public string? Defect => _defect ?? (_isOpen ? "an outline ends inside a contour" : null);

        public override void MoveTo(double x, double y)
        {
            if (_isOpen)
            {
                _defect ??= "a contour starts inside another one";
            }

            _isOpen = true;
            Check(x, y);
        }

        public override void LineTo(double x, double y)
        {
            EnsureOpen();
            Check(x, y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            EnsureOpen();
            Check(controlX, controlY);
            Check(x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            EnsureOpen();
            Check(control1X, control1Y);
            Check(control2X, control2Y);
            Check(x, y);
        }

        public override void Close()
        {
            EnsureOpen();
            _isOpen = false;
        }

        private void EnsureOpen()
        {
            if (!_isOpen)
            {
                _defect ??= "a segment is outside a contour";
            }
        }

        private void Check(double x, double y)
        {
            if (!(Math.Abs(x) <= FontErrors.MaxCoordinate && Math.Abs(y) <= FontErrors.MaxCoordinate))
            {
                _defect ??= string.Create(CultureInfo.InvariantCulture, $"the point ({x}, {y}) is out of range");
            }
        }
    }
}
