using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The glyphs a font draws with its own colors: the expected pixels are computed by hand from the description of the
/// synthetic fonts (<see cref="FontSamples.ColorBoxes"/> and <see cref="FontSamples.ColorPaints"/>), whose shapes are
/// rectangles on whole pixels at 16 pixels per em, and drawn with <c>FillRectangle</c>. Real color fonts are compared
/// with the reference renderer in <c>Conformance/ColorFontConformanceTests</c>.
/// </summary>
public sealed class ColorFontTests
{
    private static readonly Rgba32 Red = new(255, 0, 0);
    private static readonly Rgba32 Green = new(0, 255, 0);
    private static readonly Rgba32 Black = new(0, 0, 0);
    private static readonly Rgba32 White = new(255, 255, 255);

    // The three layers of A at 16 pixels per em, when the layout is drawn at (0, 0): its baseline is at 13.
    private static readonly RectangleD Outer = new(2, 1, 12, 12);
    private static readonly RectangleD Middle = new(4, 3, 8, 8);
    private static readonly RectangleD Inner = new(6, 5, 4, 4);

    private static Font ColorBoxes { get; } = FontTestSupport.Load(FontSamples.ColorBoxes());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AColorGlyphIsItsLayersFromTheBottomToTheTop()
    {
        // A: red, then green, then the color of the text. B: blue at an opacity of 128 on 255, and white at 64 on 255
        // over its upper half. C has no color of its own: it is drawn with the brush of the text.
        foreach (var font in (Font[])[ColorBoxes, FontTestSupport.Load(FontSamples.ColorPaints())])
        {
            Assert.True(font.HasColorGlyphs);
            var actual = Draw(40, 20, canvas => canvas.FillText(Black, "ABC", font, 16, new PointD(0, 0)));
            var expected = Draw(40, 20, canvas =>
            {
                canvas.FillRectangle(Red, Outer);
                canvas.FillRectangle(Green, Middle);
                canvas.FillRectangle(Black, Inner);
                canvas.FillRectangle(new Rgba32(0, 0, 255, 128), new RectangleD(17, 5, 6, 8));
                canvas.FillRectangle(new Rgba32(255, 255, 255, 64), new RectangleD(17, 5, 6, 4));
                canvas.FillRectangle(Black, new RectangleD(24, 0, 12, 16));
            });

            // The layers of a glyph are composed with each other before the glyph is composed with the image: the
            // translucent ones differ by the rounding of one more step.
            AssertClose(expected, actual, tolerance: 1);
            Assert.Equal(expected.AsSpan(0, 40 * 4 * 5).ToArray(), actual.AsSpan(0, 40 * 4 * 5).ToArray());
            Assert.Equal(new Rgba32(255, 0, 0), GetPixel(actual, 40, 2, 1));
            Assert.Equal(new Rgba32(0, 255, 0), GetPixel(actual, 40, 4, 3));
            Assert.Equal(new Rgba32(0, 0, 0), GetPixel(actual, 40, 6, 5));
            Assert.Equal(new Rgba32(127, 127, 255), GetPixel(actual, 40, 17, 12));
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Gray16)]
    public void TheColorsAreConvertedLikeTheColorsOfABrush(int format)
    {
        // Opaque layers on whole pixels: the same samples as the rectangles, in every pixel format.
        var pixelFormat = (PixelFormat)format;
        var blue = new Rgba64(0, 0, 65535, 65535);
        using var actual = DrawingTestSupport.Create(pixelFormat, 20, 16);
        actual.Draw(canvas => canvas.FillText(blue, "A", ColorBoxes, 16, new PointD(0, 0)), Ct);
        using var expected = DrawingTestSupport.Create(pixelFormat, 20, 16);
        expected.Draw(
            canvas =>
            {
                canvas.FillRectangle(Red, Outer);
                canvas.FillRectangle(Green, Middle);
                canvas.FillRectangle(blue, Inner);
            },
            Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]));
    }

    [Fact]
    public void ATranslucentTextFadesTheGlyphsThatHaveTheirOwnColors()
    {
        // As browsers draw an emoji in a translucent color: the glyph is composed with the color of the text opaque,
        // then faded as a whole by the alpha of that color and by the opacity of the brush. The inner rectangle is
        // blue, not blue over green, and the red and the green show the image through them.
        var faded = Draw(20, 16, canvas => canvas.Layer(0.6, layer =>
        {
            layer.FillRectangle(Red, Outer);
            layer.FillRectangle(Green, Middle);
            layer.FillRectangle(new Rgba32(0, 0, 255), Inner);
        }));
        AssertClose(faded, Draw(20, 16, canvas => canvas.FillText(new Rgba32(0, 0, 255, 153), "A", ColorBoxes, 16, new PointD(0, 0))), tolerance: 1);
        AssertClose(faded, Draw(20, 16, canvas => canvas.FillText(new SolidBrush(new Rgba32(0, 0, 255)) { Opacity = 0.6 }, "A", ColorBoxes, 16, new PointD(0, 0))), tolerance: 1);
        Assert.Equal(new Rgba32(255, 102, 102), GetPixel(faded, 20, 2, 1));

        // A glyph the font gives as an image fades the same way
        var bitmaps = FontTestSupport.Load(FontSamples.BitmapBoxes());
        var opaque = Draw(20, 16, canvas => canvas.FillText(Black, "A", bitmaps, 16, new PointD(0, 0)));
        var image = Draw(20, 16, canvas => canvas.FillText(new SolidBrush(Black) { Opacity = 0.5 }, "A", bitmaps, 16, new PointD(0, 0)));
        Assert.Contains(opaque, sample => sample != 255);
        for (var i = 0; i < opaque.Length; i++)
        {
            Assert.InRange(image[i], ((opaque[i] + 255) / 2) - 1, ((opaque[i] + 255) / 2) + 1);
        }
    }

    [Fact]
    public void TheTextColorOfAGlyphIsTheBrushOfTheText()
    {
        // A solid brush, the brush of a span, and a gradient: the inner rectangle of A is painted with it, where it is
        // on the image.
        var blue = new SolidBrush(new Rgba32(0, 0, 255));
        var actual = Draw(20, 16, canvas => canvas.FillText(blue, "A", ColorBoxes, 16, new PointD(0, 0)));
        Assert.Equal(new Rgba32(0, 0, 255), GetPixel(actual, 20, 7, 6));

        var layout = TextLayout.Create("A", new TextStyle(ColorBoxes, 16) { Brush = new SolidBrush(Red) });
        actual = Draw(20, 16, canvas => canvas.FillText(blue, layout, new PointD(0, 0)));
        Assert.Equal(new Rgba32(255, 0, 0), GetPixel(actual, 20, 7, 6));

        var gradient = new LinearGradientBrush(new PointD(6, 0), new PointD(10, 0), [new GradientStop(0, new Rgba32(0, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255))]);
        actual = Draw(20, 16, canvas => canvas.FillText(gradient, "A", ColorBoxes, 16, new PointD(0, 0)));
        var expected = Draw(20, 16, canvas =>
        {
            canvas.FillRectangle(Red, Outer);
            canvas.FillRectangle(Green, Middle);
            canvas.FillRectangle(gradient, Inner);
        });
        AssertClose(expected, actual, tolerance: 1);
        Assert.True(GetPixel(actual, 20, 6, 6).B < GetPixel(actual, 20, 9, 6).B);
    }

    [Fact]
    public void ThePalettesReadTheirColorsFromTheFont()
    {
        // 65,535 palettes of 65,535 entries that all start at the first of the 65,535 colors of the font: the palettes that
        // go beyond 1,048,576 colors in all are ignored, which leaves 16 of them, and their colors are read when they are used
        const int Count = 65535;
        const int PaletteCount = 16;
        var cpal = new byte[12 + (Count * 2) + (Count * 4)];
        BinaryPrimitives.WriteUInt16BigEndian(cpal.AsSpan(2), Count);
        BinaryPrimitives.WriteUInt16BigEndian(cpal.AsSpan(4), Count);
        BinaryPrimitives.WriteUInt16BigEndian(cpal.AsSpan(6), Count);
        BinaryPrimitives.WriteUInt32BigEndian(cpal.AsSpan(8), 12 + (Count * 2));
        ((ReadOnlySpan<byte>)[0x30, 0x20, 0x10, 0xFF]).CopyTo(cpal.AsSpan(12 + (Count * 2)));
        var builder = FontSamples.Boxes();
        builder.RawTables["CPAL"] = cpal;
        var font = FontTestSupport.Load(builder);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var palettes = font.ColorPalettes;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(allocated < 16 * 1024 * 1024, $"{allocated} bytes allocated");

        Assert.HasCount(PaletteCount, palettes);
        var last = palettes[PaletteCount - 1];
        Assert.HasCount(Count, last.Colors);
        Assert.Equal(new Rgba32(0x10, 0x20, 0x30), last.Colors[0]);
        Assert.Equal(default, last.Colors[1]);
        Assert.Equal(default, last.Colors[Count - 1]);
        Assert.Equal([new Rgba32(0x10, 0x20, 0x30), default], last.Colors.Take(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => last.Colors[Count]);
        Assert.Throws<ArgumentOutOfRangeException>(() => last.Colors[-1]);
        Assert.False(last.IsForLightBackground);
    }

    [Fact]
    public void AStyleChoosesThePaletteOfItsColorGlyphs()
    {
        var palettes = ColorBoxes.ColorPalettes;
        Assert.HasCount(2, palettes);
        Assert.Equal([new Rgba32(255, 0, 0), new Rgba32(0, 255, 0), new Rgba32(0, 0, 255, 128), new Rgba32(255, 255, 255, 64)], palettes[0].Colors);
        Assert.Equal([new Rgba32(255, 255, 0), new Rgba32(255, 0, 255), new Rgba32(0, 255, 255), new Rgba32(0, 0, 0, 128)], palettes[1].Colors);
        Assert.Equal((true, false, false, true), (palettes[0].IsForLightBackground, palettes[0].IsForDarkBackground, palettes[1].IsForLightBackground, palettes[1].IsForDarkBackground));

        // The second palette: yellow then magenta. A palette the font does not have is its first one.
        var second = TextLayout.Create("A", new TextStyle(ColorBoxes, 16) { ColorPaletteIndex = 1 });
        var actual = Draw(20, 16, canvas => canvas.FillText(Black, second, new PointD(0, 0)));
        Assert.Equal((new Rgba32(255, 255, 0), new Rgba32(255, 0, 255), new Rgba32(0, 0, 0)), (GetPixel(actual, 20, 2, 1), GetPixel(actual, 20, 4, 3), GetPixel(actual, 20, 6, 5)));
        var missing = TextLayout.Create("A", new TextStyle(ColorBoxes, 16) { ColorPaletteIndex = 7 });
        actual = Draw(20, 16, canvas => canvas.FillText(Black, missing, new PointD(0, 0)));
        Assert.Equal(new Rgba32(255, 0, 0), GetPixel(actual, 20, 2, 1));

        // Two palettes in one text.
        var rich = new RichTextBuilder()
            .Append("A", new TextStyle(ColorBoxes, 16))
            .Append("A", new TextStyle(ColorBoxes, 16) { ColorPaletteIndex = 1 })
            .Build();
        actual = Draw(40, 16, canvas => canvas.FillText(Black, TextLayout.Create(rich), new PointD(0, 0)));
        Assert.Equal((new Rgba32(255, 0, 0), new Rgba32(255, 255, 0)), (GetPixel(actual, 40, 2, 1), GetPixel(actual, 40, 18, 1)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TextStyle(ColorBoxes, 16) { ColorPaletteIndex = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextStyle(ColorBoxes, 16) { ColorPaletteIndex = 65536 });

        // A font without color.
        var boxes = FontTestSupport.Load(FontSamples.Boxes());
        Assert.False(boxes.HasColorGlyphs);
        Assert.Empty(boxes.ColorPalettes);

        // A font without palette: its layers have the color of the text.
        var builder = FontSamples.ColorBoxes();
        builder.ColorPalettes.Clear();
        var withoutPalette = FontTestSupport.Load(builder);
        Assert.Empty(withoutPalette.ColorPalettes);
        actual = Draw(20, 16, canvas => canvas.FillText(new Rgba32(0, 0, 255), "A", withoutPalette, 16, new PointD(0, 0)));
        Assert.Equal((new Rgba32(0, 0, 255), new Rgba32(0, 0, 255), new Rgba32(255, 255, 255)), (GetPixel(actual, 20, 2, 1), GetPixel(actual, 20, 6, 5), GetPixel(actual, 20, 1, 1)));
    }

    [Fact]
    public void ThePalettesOfAFontAreTheColorRecordsOfItsTable()
    {
        static Font Load(int entryCount, int paletteCount, int colorCount)
        {
            // Every palette starts at the first record: palettes can share their records.
            var cpal = new byte[12 + (paletteCount * 2) + (colorCount * 4)];
            BinaryPrimitives.WriteUInt16BigEndian(cpal.AsSpan(2), (ushort)entryCount);
            BinaryPrimitives.WriteUInt16BigEndian(cpal.AsSpan(4), (ushort)paletteCount);
            BinaryPrimitives.WriteUInt16BigEndian(cpal.AsSpan(6), (ushort)colorCount);
            BinaryPrimitives.WriteUInt32BigEndian(cpal.AsSpan(8), (uint)(12 + (paletteCount * 2)));
            for (var i = 0; i < colorCount; i++)
            {
                // Blue, green, red, alpha: opaque red.
                cpal[12 + (paletteCount * 2) + (i * 4) + 2] = 255;
                cpal[12 + (paletteCount * 2) + (i * 4) + 3] = 255;
            }

            var tables = FontSamples.ColorBoxes().BuildTables();
            return Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["CPAL"] = cpal }));
        }

        var exact = Load(entryCount: 4, paletteCount: 2, colorCount: 4);
        Assert.HasCount(2, exact.ColorPalettes);
        Assert.All(exact.ColorPalettes, palette => Assert.Equal([Red, Red, Red, Red], palette.Colors));

        // "numColorRecords must be greater than or equal to max(colorRecordIndices) + numPaletteEntries": a table whose
        // palettes have more colors than it has records is left out, and the layers have the color of the text.
        var missingColors = Load(entryCount: 4, paletteCount: 2, colorCount: 3);
        Assert.Empty(missingColors.ColorPalettes);
        var actual = Draw(20, 16, canvas => canvas.FillText(new Rgba32(0, 0, 255), "A", missingColors, 16, new PointD(0, 0)));
        Assert.Equal(new Rgba32(0, 0, 255), GetPixel(actual, 20, 2, 1));
        Assert.Empty(Load(entryCount: 65535, paletteCount: 65535, colorCount: 0).ColorPalettes);

        // 65,535 palettes of 65,535 colors in 400 kilobytes: the palettes beyond 2^20 colors are ignored.
        var shared = Load(entryCount: 65535, paletteCount: 65535, colorCount: 65535);
        Assert.HasCount((1 << 20) / 65535, shared.ColorPalettes);
        Assert.Equal(65535, shared.ColorPalettes[0].Colors.Count);
        Assert.Equal(Red, shared.ColorPalettes[^1].Colors[^1]);
    }

    [Fact]
    public void TheOutlineOfAColorGlyphIsTheOneOfItsOwnGlyph()
    {
        // The box of what is drawn is the box of the layers; a stroke and a path use the outline of the glyph itself.
        var layout = TextLayout.Create("A", ColorBoxes, 16);
        Assert.Equal(Outer, layout.InkBounds);
        var path = layout.ToPath(new PointD(0, 0));
        var actual = Draw(20, 16, canvas => canvas.Fill(Black, path));
        var expected = Draw(20, 16, canvas => canvas.FillRectangle(Black, Outer));
        Assert.Equal(expected, actual);

        var pen = new Pen(Black, 1);
        actual = Draw(20, 16, canvas => canvas.StrokeText(pen, layout, new PointD(0, 0)));
        expected = Draw(20, 16, canvas => canvas.StrokeRectangle(pen, Outer));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void AColorGlyphFollowsAPathAndIsClippedByTheImage()
    {
        // Down a vertical path from (50, 5): the letter is turned, its top on the right. Its layers are 2, 4 and 6
        // pixels from its origin along the path, and 0, 2 and 4 pixels from the path.
        var layout = TextLayout.Create("A", ColorBoxes, 16);
        var path = new VectorPathBuilder().MoveTo(50, 5).LineTo(50, 60).Build();
        var actual = Draw(70, 30, canvas => canvas.FillText(Black, layout, path));
        var expected = Draw(70, 30, canvas =>
        {
            canvas.FillRectangle(Red, new RectangleD(50, 7, 12, 12));
            canvas.FillRectangle(Green, new RectangleD(52, 9, 8, 8));
            canvas.FillRectangle(Black, new RectangleD(54, 11, 4, 4));
        });
        Assert.Equal(expected, actual);

        // A glyph that is partly, or entirely, outside the image.
        actual = Draw(8, 8, canvas => canvas.FillText(Black, layout, new PointD(-5, -4)));
        expected = Draw(8, 8, canvas =>
        {
            canvas.FillRectangle(Red, new RectangleD(-3, -3, 12, 12));
            canvas.FillRectangle(Green, new RectangleD(-1, -1, 8, 8));
            canvas.FillRectangle(Black, new RectangleD(1, 1, 4, 4));
        });
        Assert.Equal(expected, actual);
        Assert.Equal(Draw(8, 8, static _ => { }), Draw(8, 8, canvas => canvas.FillText(Black, layout, new PointD(100, 100))));
        Assert.Equal(Draw(8, 8, static _ => { }), Draw(8, 8, canvas => canvas.FillText(Black, layout, new PointD(-100, 2))));

        // Between two pixels: the edges of the layers are covered like the edges of the rectangles.
        actual = Draw(20, 16, canvas => canvas.FillText(Black, layout, new PointD(0.25, 0.5)));
        expected = Draw(20, 16, canvas =>
        {
            canvas.FillRectangle(Red, new RectangleD(2.25, 1.5, 12, 12));
            canvas.FillRectangle(Green, new RectangleD(4.25, 3.5, 8, 8));
            canvas.FillRectangle(Black, new RectangleD(6.25, 5.5, 4, 4));
        });
        AssertClose(expected, actual, tolerance: 1);
    }

    [Fact]
    public void AColorGlyphInPerspectiveIsDrawnInThePlaneOfTheText()
    {
        var layout = TextLayout.Create("A", ColorBoxes, 16);

        // A transformation whose W changes by a billionth: the glyph is drawn on an image of the plane, at the scale
        // of the transformation and on the pixels of the canvas, then that image in perspective. The result is the one
        // of the affine transformation, up to rounding.
        var expected = Draw(40, 32, canvas => canvas.Transform(new AffineTransform(2, 0, 0, 2, 3, 1), inner => inner.FillText(Black, layout, new PointD(0, 0))));
        var actual = Draw(40, 32, canvas => canvas.Transform(new ProjectiveTransform(2, 0, 1e-9, 0, 2, 0, 3, 1, 1), inner => inner.FillText(Black, layout, new PointD(0, 0))));
        AssertClose(expected, actual, tolerance: 2);

        // In a strong perspective, the inside of each layer has its color: the pixels that the middle of the red, the
        // green and the black parts of the plane are drawn on. A pixel shows about a third of a unit of the plane,
        // read from an image of the plane of about three pixels per unit.
        var plane = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 16, 16), new PointD(3, 6), new PointD(50, 2), new PointD(58, 50), new PointD(2, 44));
        actual = Draw(64, 56, canvas => canvas.Transform(plane, inner => inner.FillText(Black, layout, new PointD(0, 0))));
        AssertColor(new PointD(3, 7), Red);
        AssertColor(new PointD(13, 7), Red);
        AssertColor(new PointD(5, 7), Green);
        AssertColor(new PointD(8, 4), Green);
        AssertColor(new PointD(8, 7), Black);
        AssertColor(new PointD(8, 15), White);

        void AssertColor(PointD point, Rgba32 color)
        {
            Assert.True(plane.TryTransform(point, out var pixel));
            Assert.Equal(color, GetPixel(actual, 64, (int)pixel.X, (int)pixel.Y));
        }
    }

    [Fact]
    public void ThePaintsOfAGlyphAreTransformedClippedAndComposed()
    {
        // Glyph 3 is the outer rectangle of A, (128, 0)-(896, 768); glyph 4 its middle one, (256, 128)-(768, 640);
        // glyph 5 its inner one, (384, 256)-(640, 512); glyph 8 the upper half of B, (64, 256)-(448, 512).
        var font = FontTestSupport.Load(FontSamples.ColorTransforms());

        // An opacity of one half.
        AssertGlyph(font, "D", Black, 1, (new Rgba32(255, 0, 0, 128), Outer));

        // The inner rectangle moved by (128, 128): two pixels right and two pixels up.
        AssertGlyph(font, "E", Black, 0, (Green, new RectangleD(8, 3, 4, 4)));

        // The inner rectangle one and a half times as large, around its center: 6 pixels instead of 4.
        AssertGlyph(font, "F", Black, 0, (Red, new RectangleD(5, 4, 6, 6)));

        // The upper half of B, 6 pixels wide and 4 pixels tall, turned by a quarter of a turn around its center.
        AssertGlyph(font, "G", Black, 0, (Red, new RectangleD(2, 4, 4, 6)));

        // A fill within two outlines: what they both cover.
        AssertGlyph(font, "H", Black, 0, (Red, Middle));

        // The source where the backdrop is; the backdrop where the source is not; the two colors multiplied where both
        // are, which is black.
        AssertGlyph(font, "I", Black, 0, (Red, Inner));
        AssertGlyph(font, "J", Black, 0, (Green, Outer), (White, Inner));
        AssertGlyph(font, "K", Black, 0, (Green, Outer), (Black, Inner));

        // The color of the text at an opacity of one half.
        AssertGlyph(font, "L", new Rgba32(0, 0, 255), 1, (new Rgba32(0, 0, 255, 128), Outer));

        // A matrix: twice as tall, then moved by (64, -256): the rectangle (448, 256)-(704, 768).
        AssertGlyph(font, "M", Black, 0, (Red, new RectangleD(7, 1, 4, 8)));

        // A skew without angle; a paint of an unknown format, which draws nothing; a scale around the origin.
        AssertGlyph(font, "N", Black, 0, (Red, Inner));
        AssertGlyph(font, "O", Black, 0, (Green, Middle));
        AssertGlyph(font, "P", Black, 0, (Red, new RectangleD(3, 1, 2, 6)));
    }

    [Fact]
    public void GradientsAreEvaluatedAtTheCenterOfEachPixel()
    {
        var font = FontTestSupport.Load(FontSamples.ColorGradients());

        // Linear: from red at the left of the rectangle, x = 2, to green at its right, x = 14.
        var pixels = Draw(20, 16, canvas => canvas.FillText(Black, "D", font, 16, new PointD(0, 0)));
        for (var x = 2; x < 14; x++)
        {
            var t = (x + 0.5 - 2) / 12;
            AssertColor(255 * (1 - t), 255 * t, 0, GetPixel(pixels, 20, x, 6));
            Assert.Equal(GetPixel(pixels, 20, x, 1), GetPixel(pixels, 20, x, 12));
        }

        // The point that turns the gradient: with P2 above P0, a P1 that is also higher changes nothing.
        Assert.Equal(pixels, Draw(20, 16, canvas => canvas.FillText(Black, "L", font, 16, new PointD(0, 0))));

        // Radial: from red at the center, the corner of pixels (8, 7), to green 6 pixels from it.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "E", font, 16, new PointD(0, 0)));
        foreach (var (x, y) in ((int, int)[])[(10, 6), (8, 7), (3, 2), (13, 11), (7, 1)])
        {
            var t = Math.Min(1, Math.Sqrt(((x + 0.5 - 8) * (x + 0.5 - 8)) + ((y + 0.5 - 7) * (y + 0.5 - 7))) / 6);
            AssertColor(255 * (1 - t), 255 * t, 0, GetPixel(pixels, 20, x, y));
        }

        // Sweep: from red on the right of the center to green on its left, counter-clockwise: through the top of the
        // image. Under the center, the angle is beyond the end of the color line.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "F", font, 16, new PointD(0, 0)));
        foreach (var (x, y) in ((int, int)[])[(10, 6), (8, 2), (3, 6), (12, 3)])
        {
            var t = Math.Atan2(7 - (y + 0.5), x + 0.5 - 8) / Math.PI;
            AssertColor(255 * (1 - t), 255 * t, 0, GetPixel(pixels, 20, x, y));
        }

        Assert.Equal(Green, GetPixel(pixels, 20, 10, 8));
        Assert.Equal(Green, GetPixel(pixels, 20, 4, 11));

        // A color line from 0.25 to 0.75 that repeats: its period is half of the rectangle, 6 pixels, from x = 5.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "G", font, 16, new PointD(0, 0)));
        for (var x = 2; x < 14; x++)
        {
            var t = (((x + 0.5 - 2) / 12) - 0.25) / 0.5;
            t -= Math.Floor(t);
            AssertColor(255 * (1 - t), 255 * t, 0, GetPixel(pixels, 20, x, 6));
        }

        // A color line from 0 to 0.5 that reflects: red at 2, green at 8, red at 14.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "H", font, 16, new PointD(0, 0)));
        for (var x = 2; x < 14; x++)
        {
            var t = (x + 0.5 - 2) / 6;
            t = t > 1 ? 2 - t : t;
            AssertColor(255 * (1 - t), 255 * t, 0, GetPixel(pixels, 20, x, 6));
        }

        // A gradient without length is not drawn.
        Assert.Equal(Draw(20, 16, static _ => { }), Draw(20, 16, canvas => canvas.FillText(Black, "I", font, 16, new PointD(0, 0))));

        // Stops at one place: the first color before it, the last one from it. The place is the middle, x = 8.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "J", font, 16, new PointD(0, 0)));
        Assert.Equal((Red, Red, Green, Green), (GetPixel(pixels, 20, 2, 6), GetPixel(pixels, 20, 7, 6), GetPixel(pixels, 20, 8, 6), GetPixel(pixels, 20, 13, 6)));

        // A sweep that starts and ends at the same angle, a quarter of a turn: with a color line that pads, the first
        // color before the angle and the last one from it; with one that repeats or reflects, nothing. The same holds
        // for a color line whose stops are at one place.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "M", font, 16, new PointD(0, 0)));
        Assert.Equal((Red, Green, Green, Green), (GetPixel(pixels, 20, 10, 6), GetPixel(pixels, 20, 3, 6), GetPixel(pixels, 20, 4, 11), GetPixel(pixels, 20, 10, 8)));
        Assert.Equal(Draw(20, 16, static _ => { }), Draw(20, 16, canvas => canvas.FillText(Black, "N", font, 16, new PointD(0, 0))));
        Assert.Equal(Draw(20, 16, static _ => { }), Draw(20, 16, canvas => canvas.FillText(Black, "O", font, 16, new PointD(0, 0))));
        Assert.True(TextLayout.Create("N", font, 16).InkBounds.IsEmpty);

        // A sweep whose start is after its end: the color line goes the other way, from red on the left of the center
        // to green on its right, through the top; under the center, the angle is before the color line.
        pixels = Draw(20, 16, canvas => canvas.FillText(Black, "P", font, 16, new PointD(0, 0)));
        foreach (var (x, y) in ((int, int)[])[(10, 6), (8, 2), (3, 6), (12, 3)])
        {
            var t = 1 - (Math.Atan2(7 - (y + 0.5), x + 0.5 - 8) / Math.PI);
            AssertColor(255 * (1 - t), 255 * t, 0, GetPixel(pixels, 20, x, y));
        }

        Assert.Equal(Red, GetPixel(pixels, 20, 10, 8));

        // A stop that is the color of the text, at half its opacity: the colors are interpolated with their opacity.
        pixels = Draw(20, 16, canvas => canvas.FillText(new Rgba32(0, 0, 255), "K", font, 16, new PointD(0, 0)));
        for (var x = 2; x < 14; x++)
        {
            // Red at an opacity from 1 to 0 and blue at an opacity from 0 to 0.5, over white.
            var t = (x + 0.5 - 2) / 12;
            var alpha = (1 - t) + (0.5 * t);
            AssertColor((255 * (1 - t)) + (255 * (1 - alpha)), 255 * (1 - alpha), (255 * 0.5 * t) + (255 * (1 - alpha)), GetPixel(pixels, 20, x, 6));
        }
    }

    [Fact]
    public void AClipBoxBoundsAGlyphAndAGlyphCanPaintAnotherOne()
    {
        var font = FontTestSupport.Load(FontSamples.ColorClips());

        // The left half of the outer rectangle: the clip box stops at 512 units, 8 pixels.
        AssertGlyph(font, "D", Black, 0, (Red, new RectangleD(2, 1, 6, 12)));
        Assert.Equal(new RectangleD(2, 1, 6, 12), TextLayout.Create("D", font, 16).InkBounds);

        // The paint of D, with its clip box, over the inner rectangle.
        AssertGlyph(font, "E", Black, 0, (Green, Inner), (Red, new RectangleD(2, 1, 6, 12)));

        // A fill without outline fills the clip box.
        AssertGlyph(font, "F", Black, 0, (Green, Middle));

        // A glyph that paints itself: the paint that would never end is left out.
        AssertGlyph(font, "G", Black, 0, (Red, Middle));

        // The paint of D moved by two pixels, with its clip box.
        AssertGlyph(font, "H", Black, 0, (Red, new RectangleD(4, 1, 6, 12)));

        // The paint of D twice, side by side: a glyph that is painted again after it was painted is not a cycle.
        AssertGlyph(font, "I", Black, 0, (Red, Outer));
    }

    [Fact]
    public void AGlyphContainsTheClipBoxesItsFillsCover()
    {
        // D (glyph 10) fills its clip box. The others paint it, and have no clip box of their own.
        var d = new FontColorPaint.ColrGlyph(10);
        var builder = FontSamples.ColorPaints(
            ('D', new FontColorPaint.Solid(0)),
            ('E', d),
            ('F', new FontColorPaint.Layers(new FontColorPaint.Glyph(5, new FontColorPaint.Solid(1)), d)),
            ('G', new FontColorPaint.Translate(d, 64, 128)),
            ('H', new FontColorPaint.Glyph(5, d)),
            ('I', new FontColorPaint.Layers(new FontColorPaint.ColrGlyph(16), new FontColorPaint.Glyph(5, new FontColorPaint.Solid(1)))),
            ('J', new FontColorPaint.Glyph(4, new FontColorPaint.Solid(0))));
        builder.ColorClipBoxes[10] = (128, 0, 896, 768);
        builder.ColorClipBoxes[16] = (0, 0, 1024, 832);
        var font = FontTestSupport.Load(builder);

        Assert.Equal((128, 0, 896, 768), GetBox('D'));
        Assert.Equal((128, 0, 896, 768), GetBox('E'));
        Assert.Equal((128, 0, 896, 768), GetBox('F'));
        Assert.Equal((192, 128, 960, 896), GetBox('G'));

        // The fill is in the outline of the glyph 5, and the outline of J is in its clip box: the clip boxes add nothing.
        Assert.Equal((384, 256, 640, 512), GetBox('H'));
        Assert.Equal((256, 128, 768, 640), GetBox('I'));

        AssertGlyph(font, "E", Black, 0, (Red, Outer));
        AssertGlyph(font, "F", Black, 0, (Red, Outer));
        AssertGlyph(font, "H", Black, 0, (Red, Inner));

        (double XMin, double YMin, double XMax, double YMax) GetBox(char character)
        {
            using var scratch = new GlyphScratch(font.Face.Data.Environment.CreateAllocator("test"));
            var budget = new GlyphBudget(font.Face.Data.Limits);
            var glyph = font.Face.BuildColorGlyph(font.Face.MapCodePoint(character), 0, scratch, ref budget)!;
            return (glyph.XMin, glyph.YMin, glyph.XMax, glyph.YMax);
        }
    }

    [Fact]
    public void TheWorkAndTheMemoryOfAColorGlyphAreLimited()
    {
        // Paints nested beyond the depth a graph can have.
        FontColorPaint deep = new FontColorPaint.Glyph(3, new FontColorPaint.Solid(0));
        for (var i = 0; i < 70; i++)
        {
            deep = new FontColorPaint.Translate(new FontColorPaint.Layers(deep), 1, 0);
        }

        var font = FontTestSupport.Load(FontSamples.ColorPaints(('D', deep)));
        var exception = Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("D", font, 16));
        Assert.Contains("'COLR'", exception.Message, StringComparison.Ordinal);

        // The paints of a glyph count in its complexity: A has three layers of four points.
        var limited = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = 40 } } };
        var small = Font.Load(FontSamples.ColorBoxes().Build(), limited);
        Assert.Equal(12, TextLayout.Create("C", small, 16).Width);
        var limit = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", small, 16));
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, limit.Kind);

        // The surface of a glyph is charged to the image: a text that needs more than the image allows changes no
        // pixel, not even with the glyphs that come before the color glyph.
        var layout = TextLayout.Create("CA", ColorBoxes, 400);
        using var image = new Image<Rgba32>(700, 420, White, new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 2_400_000 } });
        limit = Assert.Throws<ImageResourceLimitException>(() => image.Draw(canvas => canvas.FillText(Black, layout, new PointD(0, 0)), Ct));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, limit.Kind);
        Assert.Equal(White, image.Frames[0][10, 10]);
        Assert.Equal(White, image.Frames[0][400, 200]);

        // The same image without the color glyph has room for the text.
        image.Draw(canvas => canvas.FillText(Black, TextLayout.Create("CC", ColorBoxes, 400), new PointD(0, 0)), Ct);
        Assert.Equal(Black, image.Frames[0][10, 10]);

        // Layers that refer to glyphs the font does not have, and to layers outside the table.
        var builder = FontSamples.ColorBoxes();
        builder.ColorLayers[FontSamples.ColorA] = [(3, 0), (200, 1), (1, 1)];
        AssertGlyph(FontTestSupport.Load(builder), "A", Black, 0, (Red, Outer));
        var tables = FontSamples.ColorBoxes().BuildTables();
        var colr = (byte[])tables["COLR"].Clone();
        colr[13] = 2;
        var truncated = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["COLR"] = colr }));
        Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("B", truncated, 16));

        // A table of a version that is not known: the glyphs are drawn with their outlines.
        colr = (byte[])tables["COLR"].Clone();
        colr[1] = 9;
        var unknown = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["COLR"] = colr }));
        Assert.False(unknown.HasColorGlyphs);
        AssertGlyph(unknown, "A", Black, 0, (Black, Outer));
    }

    [Fact]
    public void TheSurfaceAColorGlyphPaintsIsChargedBeforeItIsDrawn()
    {
        // Groups of ten layers of ten: a small table fills the whole glyph with 100 composites of two fills each
        FontColorPaint square = new FontColorPaint.Glyph(3, new FontColorPaint.Solid(0, 0.5));
        FontColorPaint composite = new FontColorPaint.Composite(square, 3, square);
        var ten = new FontColorPaint.Layers([.. Enumerable.Repeat(composite, 10)]);
        var hundred = new FontColorPaint.Layers([.. Enumerable.Repeat<FontColorPaint>(ten, 10)]);
        foreach (var size in (double[])[16, 2000])
        {
            // Ten of them load, whatever the size
            Assert.True(TextLayout.Create("D", FontTestSupport.Load(FontSamples.ColorPaints(('D', ten))), size).HasColorGlyphs);
            var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("D", FontTestSupport.Load(FontSamples.ColorPaints(('D', hundred))), size));
            Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
        }
    }

    [Fact]
    public void TheStopsOfAColorLineAreSortedAndThoseAtTheSameOffsetKeepTheirOrder()
    {
        // The stops in the opposite order, two of them at the middle: the one of a quarter opacity, then the one of
        // three quarters.
        var glyph = BuildGradient([(1, 1, 1), (0.5, 0, 0.25), (0.5, 1, 0.75), (0, 0, 1)]);
        Assert.Equal([0, 0.5, 0.5, 1], ToArray(glyph.Stops, static stop => stop.Offset));
        Assert.Equal([1, 0.25, 0.75, 1], ToArray(glyph.Stops, static stop => stop.Alpha));

        // A long color line in the opposite order, each stop with its own opacity: they are sorted at once, not one at
        // a time.
        var count = 4096;
        var stops = new (double Offset, int PaletteIndex, double Alpha)[count];
        for (var i = 0; i < count; i++)
        {
            stops[i] = ((count - 1 - i) / (double)count, 0, i / (double)count);
        }

        glyph = BuildGradient(stops);
        Assert.HasCount(count, glyph.Stops.ToArray());
        for (var i = 0; i < count; i++)
        {
            Assert.Equal((i / (double)(count - 1), (count - 1 - i) / (double)count), (glyph.Stops[i].Offset, glyph.Stops[i].Alpha));
        }

        static ColorGlyph BuildGradient((double Offset, int PaletteIndex, double Alpha)[] stops)
        {
            var face = FontTestSupport.Load(FontSamples.ColorPaints(('D', new FontColorPaint.Glyph(3, new FontColorPaint.Linear(new FontColorLine(0, stops), 0, 0, 1024, 0, 0, 1024))))).Face;
            using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
            var budget = new GlyphBudget(face.Data.Limits);
            return face.BuildColorGlyph(face.MapCodePoint('D'), 0, scratch, ref budget)!;
        }

        static double[] ToArray(ReadOnlySpan<ColorStop> stops, Func<ColorStop, double> selector)
        {
            var result = new double[stops.Length];
            for (var i = 0; i < stops.Length; i++)
            {
                result[i] = selector(stops[i]);
            }

            return result;
        }
    }

    [Fact]
    public void TheStopsOfAColorLineAreChargedAndSharedByThePaintsThatUseIt()
    {
        // E paints D 50 times, whose gradient has 1,000 stops: the stops are read once.
        var stops = new (double Offset, int PaletteIndex, double Alpha)[1000];
        for (var i = 0; i < stops.Length; i++)
        {
            stops[i] = (i / 1000.0, i % 2, 1);
        }

        var face = FontTestSupport.Load(FontSamples.ColorPaints(
            ('D', new FontColorPaint.Glyph(3, new FontColorPaint.Linear(new FontColorLine(0, stops), 0, 0, 1024, 0, 0, 1024))),
            ('E', new FontColorPaint.Layers([.. Enumerable.Repeat(new FontColorPaint.ColrGlyph(10), 50)])))).Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        var budget = new GlyphBudget(face.Data.Limits);
        var glyph = face.BuildColorGlyph(face.MapCodePoint('E'), 0, scratch, ref budget)!;
        Assert.HasCount(50, glyph.Paints.ToArray());
        Assert.HasCount(1000, glyph.Stops.ToArray());
        Assert.All(glyph.Paints.ToArray(), paint => Assert.Equal((0, 1000), (paint.FirstStop, paint.StopCount)));

        // A stop of 48 bytes costs more than a point of an outline.
        budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 4000 });
        var isLimited = false;
        try
        {
            face.BuildColorGlyph(face.MapCodePoint('D'), 0, scratch, ref budget);
        }
        catch (FontResourceLimitException)
        {
            isLimited = true;
        }

        Assert.True(isLimited);
    }

    // OpenType specification, "PaintLinearGradient": "If either point p1 or p2 is the same as point p0, the gradient is
    // ill-formed and must not be rendered. If line p0p2 is parallel to line p0p1 (...), then the gradient is ill-formed and
    // must not be rendered".
    [Theory]
    [InlineData(1, 2, 49, 98, false)]
    [InlineData(1, 2, -49, -98, false)]
    [InlineData(49, 98, 1, 2, false)]
    [InlineData(1024, 0, 512, 0, false)]
    [InlineData(1024, 0, 0, 0, false)]
    [InlineData(0, 0, 0, 1024, false)]
    [InlineData(1, 2, 49, 99, true)]
    [InlineData(32767, 32766, 32766, 32765, true)]
    [InlineData(1024, 0, 0, 1024, true)]
    public void ALinearGradientWhoseLinesAreParallelIsNotDrawn(int x1, int y1, int x2, int y2, bool isDrawn)
    {
        var face = FontTestSupport.Load(FontSamples.ColorPaints(('D', new FontColorPaint.Glyph(3, new FontColorPaint.Linear(new FontColorLine(0, (0, 0, 1), (1, 1, 1)), 0, 0, x1, y1, x2, y2))))).Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        var budget = new GlyphBudget(face.Data.Limits);
        var glyph = face.BuildColorGlyph(face.MapCodePoint('D'), 0, scratch, ref budget)!;
        Assert.HasCount(isDrawn ? 1 : 0, glyph.Paints.ToArray());
        Assert.HasCount(isDrawn ? 1 : 0, glyph.Ops.ToArray());
    }

    [Fact]
    public void TheDeltasOfAColorPaintAreChargedForEachRegionOfTheirItem()
    {
        // A PaintVarSolid at half opacity whose item has deltas for 1,000 regions: only the first one applies, at the
        // heaviest weight, where the opacity is full. Each region of the item costs an operation of the budget of the
        // glyph; the default instance reads no delta.
        var store = new FontVariationStore();
        store.Regions.Add(new FontVariationRegion((0, 1, 1), (0, 0, 0)));
        var subtable = new FontVariationSubtable { Regions = new int[1000] };
        var deltas = new int[1000];
        deltas[0] = 8192;
        subtable.Items.Add(deltas);
        store.Subtables.Add(subtable);

        var colr = new List<byte>();
        colr.AddRange([0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 34, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 53]);
        colr.AddRange([0, 0, 0, 1, 0, 1, 0, 0, 0, 10]);
        colr.AddRange([3, 0, 0, 0x20, 0x00, 0, 0, 0, 0]);
        colr.AddRange(FontVariationWriter.WriteStore(store, axisCount: 2));
        var builder = FontSamples.Variable();
        builder.RawTables["COLR"] = [.. colr];
        var face = FontTestSupport.Load(builder).Face;
        var heaviest = face.WithCoordinates([900 << 16, 100 << 16]);

        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("test"));
        var limits = new FontResourceLimits { MaxGlyphComplexity = 500 };
        var budget = new GlyphBudget(limits);
        Assert.Equal(0.5, face.BuildColorGlyph(1, 0, scratch, ref budget)!.Stops[0].Alpha);
        Assert.Throws<FontResourceLimitException>(() =>
        {
            var small = new GlyphBudget(limits);
            heaviest.BuildColorGlyph(1, 0, scratch, ref small);
        });

        budget = new GlyphBudget(new FontResourceLimits { MaxGlyphComplexity = 2000 });
        Assert.Equal(1, heaviest.BuildColorGlyph(1, 0, scratch, ref budget)!.Stops[0].Alpha);
    }

    [Theory]
    [InlineData(false, 1, 17)]
    [InlineData(true, 1, 17)]
    [InlineData(true, 3, 18)]
    [InlineData(true, 4, 17)]
    [InlineData(true, 5, 19)]
    [InlineData(true, 2, 19)]
    [InlineData(true, 5, 18)]
    public void AGlyphThatIsAnImageIsDrawnPixelForPixelAtTheSizeOfItsStrike(bool useColorBitmapTables, int indexFormat, int imageFormat)
    {
        var font = FontTestSupport.Load(FontSamples.BitmapBoxes(useColorBitmapTables, indexFormat, imageFormat));
        Assert.True(font.HasColorGlyphs);
        Assert.Empty(font.ColorPalettes);

        // At 16 pixels per em: the image of A, 12 by 12 pixels, 2 pixels from the origin and on the baseline, which is
        // at 13. Red, a green square in its middle, and a last row of blue at half opacity over the white image.
        var pixels = Draw(48, 20, canvas => canvas.FillText(Black, "AC", font, 16, new PointD(0, 0)));
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var expected = x is < 2 or >= 14 || y is < 1 or >= 13 ? White
                    : x is >= 6 and < 10 && y is >= 5 and < 9 ? Green
                    : y == 12 ? new Rgba32(127, 127, 255)
                    : Red;
                Assert.Equal(expected, GetPixel(pixels, 48, x, y));
            }
        }

        // C has no image: its outline, with the brush of the text.
        Assert.Equal((Black, Black, White), (GetPixel(pixels, 48, 16, 0), GetPixel(pixels, 48, 27, 15), GetPixel(pixels, 48, 28, 15)));
        Assert.Equal(new RectangleD(2, 0, 26, 16), TextLayout.Create("AC", font, 16).InkBounds);

        // At 32 pixels per em, the other strike: yellow with a magenta square, 4 pixels from the origin, on the baseline
        // at 26.
        pixels = Draw(48, 40, canvas => canvas.FillText(Black, "A", font, 32, new PointD(0, 0)));
        Assert.Equal((new Rgba32(255, 255, 0), new Rgba32(255, 0, 255), new Rgba32(255, 255, 0), White, White), (GetPixel(pixels, 48, 4, 2), GetPixel(pixels, 48, 12, 10), GetPixel(pixels, 48, 27, 25), GetPixel(pixels, 48, 3, 2), GetPixel(pixels, 48, 28, 25)));

        // Between two pixels: the image is interpolated, and its edges are covered like the edges of a rectangle.
        pixels = Draw(48, 20, canvas => canvas.FillText(Black, "A", font, 16, new PointD(0.5, 0)));
        AssertColor(255, 127.5, 127.5, GetPixel(pixels, 48, 2, 3));
        AssertColor(255, 127.5, 127.5, GetPixel(pixels, 48, 14, 3));
        Assert.Equal((Red, White), (GetPixel(pixels, 48, 4, 3), GetPixel(pixels, 48, 15, 3)));

        // The glyphs of the fonts whose images all have the size of the first one.
        if (useColorBitmapTables && indexFormat is 2 or 5)
        {
            pixels = Draw(48, 20, canvas => canvas.FillText(Black, "B", font, 16, new PointD(0, 0)));
            Assert.Equal((Red, Green), (GetPixel(pixels, 48, 2, 1), GetPixel(pixels, 48, 6, 5)));
            return;
        }

        // B: 6 by 8 pixels of cyan, 1 pixel from the origin, whose first pixel is transparent.
        pixels = Draw(48, 20, canvas => canvas.FillText(Black, "B", font, 16, new PointD(0, 0)));
        Assert.Equal((White, new Rgba32(0, 255, 255), new Rgba32(0, 255, 255), White, White), (GetPixel(pixels, 48, 1, 5), GetPixel(pixels, 48, 2, 5), GetPixel(pixels, 48, 6, 12), GetPixel(pixels, 48, 7, 12), GetPixel(pixels, 48, 1, 4)));

        // D has the image of A.
        Assert.Equal(
            Draw(48, 20, canvas => canvas.FillText(Black, "A", font, 16, new PointD(0, 0))),
            Draw(48, 20, canvas => canvas.FillText(Black, "D", font, 16, new PointD(0, 0))));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(3, 6)]
    [InlineData(4, 7)]
    public void AColorBitmapOfPixelsThatAreNotEncodedIsDrawnLikeTheSameImageInPng(int indexFormat, int imageFormat)
    {
        // The color bitmaps font with the pixels of its PNG images in the image formats of EBDT, at 32 bits per pixel:
        // blue, green, red and opacity, the colors multiplied by the opacity.
        var png = FontSamples.BitmapBoxes(useColorBitmapTables: true);
        var builder = FontSamples.BitmapBoxes(useColorBitmapTables: true);
        builder.BitmapStrikes.Clear();
        foreach (var strike in png.BitmapStrikes)
        {
            var raw = new FontBitmapStrike { PixelsPerEm = strike.PixelsPerEm, IndexFormat = indexFormat, ImageFormat = imageFormat, BitDepth = 32 };
            foreach (var glyph in strike.Glyphs)
            {
                using var image = Image.Load<Rgba32>(glyph.Data);
                raw.Glyphs.Add(glyph with { Data = FontBitmapWriter.PackBgra(image.Width, image.Height, (x, y) => (image.Frames[0][x, y].R, image.Frames[0][x, y].G, image.Frames[0][x, y].B, image.Frames[0][x, y].A)) });
            }

            builder.BitmapStrikes.Add(raw);
        }

        var expected = FontTestSupport.Load(png);
        var font = FontTestSupport.Load(builder);
        Assert.True(font.HasColorGlyphs);
        foreach (var size in (double[])[16, 32, 12, 20.5])
        {
            Assert.Equal(
                Draw(64, 40, canvas => canvas.FillText(Black, "ABCD", expected, size, new PointD(0.25, 0))),
                Draw(64, 40, canvas => canvas.FillText(Black, "ABCD", font, size, new PointD(0.25, 0))));
        }

        // A font without outlines draws them as well.
        builder.OmittedTables.Add("glyf");
        builder.OmittedTables.Add("loca");
        var bitmapOnly = FontTestSupport.Load(builder);
        Assert.True(bitmapOnly.Face.IsBitmapOnly);
        Assert.Equal(
            Draw(64, 40, canvas => canvas.FillText(Black, "ABD", expected, 16, new PointD(0, 0))),
            Draw(64, 40, canvas => canvas.FillText(Black, "ABD", bitmapOnly, 16, new PointD(0, 0))));
        Assert.Equal(new RectangleD(2, 1, 12, 12), TextLayout.Create("A", bitmapOnly, 16).InkBounds);
    }

    [Fact]
    public void AColorBitmapMadeOfOtherBitmapsDrawsThemOverEachOther()
    {
        // E, a glyph added after the others, is A, with B 6 pixels to the right and 4 down from the top left corner
        // of its box: B is cyan and its first pixel is transparent, so the green of A shows through it.
        var builder = FontSamples.BitmapBoxes(useColorBitmapTables: true);
        var e = builder.AddGlyph(FontGlyph.Rectangle(1024, 128, 0, 896, 768), 'E');
        builder.BitmapStrikes.Clear();
        var strike = new FontBitmapStrike { PixelsPerEm = 16, ImageFormat = 1, BitDepth = 32 };
        strike.Glyphs.Add(new FontBitmapGlyph(FontSamples.BitmapA, 2, 0, 12, 12, FontBitmapWriter.PackBgra(12, 12, (x, y) => x is >= 4 and < 8 && y is >= 4 and < 8 ? (0, 255, 0, 255) : (255, 0, 0, 255))));
        strike.Glyphs.Add(new FontBitmapGlyph(FontSamples.BitmapB, 1, 0, 6, 8, FontBitmapWriter.PackBgra(6, 8, (x, y) => x == 0 && y == 0 ? (0, 0, 0, 0) : (0, 255, 255, 255))));
        strike.Glyphs.Add(new FontBitmapGlyph(e, 2, 0, 12, 12, []) { ImageFormat = 9, Components = [(FontSamples.BitmapA, 0, 0), (FontSamples.BitmapB, 6, 4)] });
        builder.BitmapStrikes.Add(strike);
        var font = FontTestSupport.Load(builder);

        using var glyph = font.DecodeBitmapGlyph(new Rune('E'), 16);
        Assert.NotNull(glyph);
        Assert.False(glyph.IsMask);
        Assert.Equal((12, 12, 2, 12), (glyph.Image.Width, glyph.Image.Height, glyph.Left, glyph.Top));
        Assert.Equal((Red, Green, Green, new Rgba32(0, 255, 255), new Rgba32(0, 255, 255)), (glyph.Image.Frames[0][0, 0], glyph.Image.Frames[0][5, 5], glyph.Image.Frames[0][6, 4], glyph.Image.Frames[0][7, 4], glyph.Image.Frames[0][11, 11]));

        var pixels = Draw(20, 20, canvas => canvas.FillText(Black, "E", font, 16, new PointD(0, 0)));
        Assert.Equal((Red, Green, new Rgba32(0, 255, 255)), (GetPixel(pixels, 20, 2, 1), GetPixel(pixels, 20, 8, 5), GetPixel(pixels, 20, 9, 5)));
    }

    [Fact]
    public void TheImageOfABitmapGlyphCanBeDecoded()
    {
        var font = Font.Load(FontSamples.BitmapBoxes().Build());

        // The image of the strike that suits the size, at the size of the strike: 16 pixels per em here.
        using var glyph = font.DecodeBitmapGlyph(new Rune('A'), size: 16);
        Assert.NotNull(glyph);
        Assert.Equal(16, glyph.PixelsPerEmX);
        Assert.Equal((12, 12), (glyph.Image.Width, glyph.Image.Height));

        // Where the font places it: pixels from the origin of the glyph to the left, and from the baseline up to the top
        Assert.Equal((2, 12), (glyph.Left, glyph.Top));

        // A mask has no colors of its own: a text draws it with its color
        Assert.False(glyph.IsMask);

        Assert.Equal((Red, Green, new Rgba32(0, 0, 255, 128)), (glyph.Image.Frames[0][0, 0], glyph.Image.Frames[0][5, 5], glyph.Image.Frames[0][0, 11]));

        // A larger size: the strike of 32 pixels per em. A larger one than every strike: the largest one.
        foreach (var size in (double[])[20, 100])
        {
            using var large = font.DecodeBitmapGlyph(new Rune('A'), size);
            Assert.NotNull(large);
            Assert.Equal((32, 24, 24, 4, 24), (large.PixelsPerEmY, large.Image.Width, large.Image.Height, large.Left, large.Top));
        }

        // A glyph without image, a glyph the font does not have, and a size that is not one.
        Assert.Null(font.DecodeBitmapGlyph(new Rune('C'), 16));
        Assert.Null(font.DecodeBitmapGlyph(font.GlyphCount, 16));
        Assert.Throws<ArgumentOutOfRangeException>("size", () => font.DecodeBitmapGlyph(new Rune('A'), 0));
        Assert.Null(FontTestSupport.Load(FontSamples.Boxes()).DecodeBitmapGlyph(new Rune('A'), 16));

        // The bitmaps without colors of a font that was not loaded to use them: a black mask.
        using var mask = FontTestSupport.Load(FontSamples.MonochromeBoxes()).DecodeBitmapGlyph(new Rune('A'), 16);
        Assert.NotNull(mask);
        Assert.True(mask.IsMask);
        Assert.Equal((new Rgba32(0, 0, 0, 255), new Rgba32(0, 0, 0, 0)), (mask.Image.Frames[0][0, 0], mask.Image.Frames[0][1, 1]));

        // A malformed image is an error.
        var builder = FontSamples.BitmapBoxes();
        builder.BitmapStrikes[0].Glyphs[0] = builder.BitmapStrikes[0].Glyphs[0] with { Data = builder.BitmapStrikes[0].Glyphs[0].Data[..40] };
        Assert.Throws<InvalidImageContentException>(() => FontTestSupport.Load(builder).DecodeBitmapGlyph(new Rune('A'), 16));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void TheSearchOfABitmapGlyphIsChargedToTheComplexityBudget(int indexFormat)
    {
        // The strike of 16 pixels per em has one index subtable whose list has A, then B: finding B reads the record of
        // the subtable and the two glyphs of the list, three operations, and each strike of the table is one more. The
        // strikes of a size and the glyphs made of other glyphs can search long lists again and again: the search is
        // bounded by the budget of the glyph.
        var strikes = FontSamples.MonochromeBoxes(indexFormat).MonochromeBitmapStrikes.Count;
        Assert.True(Load(strikes + 3).TryGetAnyBitmapGlyph(FontSamples.BoxB, 16, out var glyph));
        Assert.Equal((16, FontSamples.BoxB), (glyph.PixelsPerEmY, glyph.GlyphId));
        Assert.Throws<FontResourceLimitException>(() => Load(strikes + 2).TryGetAnyBitmapGlyph(FontSamples.BoxB, 16, out _));

        FontFace Load(long complexity) => FontTestSupport.Load(FontSamples.MonochromeBoxes(indexFormat), new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = complexity } } }).Face;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheStrikesThatAreSearchedAreCharged(bool useColorBitmapTables)
    {
        // 300 strikes more than the two of the font, for a glyph without image or with one.
        var builder = FontSamples.BitmapBoxes(useColorBitmapTables);
        var strike = builder.BitmapStrikes[0];
        for (var i = 0; i < 300; i++)
        {
            var copy = new FontBitmapStrike { PixelsPerEm = strike.PixelsPerEm, ImageFormat = strike.ImageFormat, IndexFormat = strike.IndexFormat, BitDepth = strike.BitDepth };
            foreach (var glyph in strike.Glyphs)
            {
                copy.Glyphs.Add(glyph);
            }

            builder.BitmapStrikes.Add(copy);
        }

        Assert.True(Load(320).TryGetBitmapGlyph(FontSamples.BitmapA, 16, out _));
        Assert.Throws<FontResourceLimitException>(() => Load(280).TryGetBitmapGlyph(FontSamples.BitmapA, 16, out _));

        FontFace Load(long complexity) => FontTestSupport.Load(builder, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = complexity } } }).Face;
    }

    [Fact]
    public void ThePixelsOfTheBitmapsAGlyphIsMadeOfAreCharged()
    {
        // E is made of 20 bitmaps of 255 by 255 pixels, F of 20 that are out of its box but for one column of ten rows,
        // and G of 20 that are out of its box.
        var builder = FontSamples.BitmapBoxes(useColorBitmapTables: true);
        var e = builder.AddGlyph(FontGlyph.Rectangle(1024, 128, 0, 896, 768), 'E');
        var f = builder.AddGlyph(FontGlyph.Rectangle(1024, 128, 0, 896, 768), 'F');
        var g = builder.AddGlyph(FontGlyph.Rectangle(1024, 128, 0, 896, 768), 'G');
        builder.BitmapStrikes.Clear();
        var strike = new FontBitmapStrike { PixelsPerEm = 16, ImageFormat = 1, BitDepth = 32 };
        strike.Glyphs.Add(new FontBitmapGlyph(FontSamples.BitmapA, 0, 0, 255, 255, FontBitmapWriter.PackBgra(255, 255, static (x, _) => x < 100 ? (0, 255, 0, 255) : (255, 0, 0, 255))));
        strike.Glyphs.Add(new FontBitmapGlyph(e, 0, 0, 255, 255, []) { ImageFormat = 9, Components = [.. Enumerable.Repeat((FontSamples.BitmapA, 0, 0), 20)] });
        strike.Glyphs.Add(new FontBitmapGlyph(f, 0, 0, 100, 100, []) { ImageFormat = 9, Components = [.. Enumerable.Repeat((FontSamples.BitmapA, 99, 90), 20)] });
        strike.Glyphs.Add(new FontBitmapGlyph(g, 0, 0, 100, 100, []) { ImageFormat = 9, Components = [.. Enumerable.Repeat((FontSamples.BitmapA, 100, 0), 20)] });
        builder.BitmapStrikes.Add(strike);
        var face = FontTestSupport.Load(builder).Face;

        // A row of 255 pixels costs 17 operations: one, and one for each 16 pixels.
        var (image, used) = Decode(e);
        Assert.InRange(used, 20 * 255 * 17, 20 * ((255 * 17) + 10));
        Assert.Equal((0, 255, 255, 0), (image[99 * 4], image[(99 * 4) + 1], image[100 * 4], image[(100 * 4) + 1]));

        (image, used) = Decode(f);
        Assert.InRange(used, 20 * 10 * 2, 20 * ((10 * 2) + 10));
        Assert.Equal((0, 0, 255), (image[(((89 * 100) + 99) * 4) + 3], image[(((90 * 100) + 98) * 4) + 3], image[(((90 * 100) + 99) * 4) + 3]));

        (image, used) = Decode(g);
        Assert.InRange(used, 20, 20 * 10);
        Assert.True(image.AsSpan().IndexOfAnyExcept((byte)0) < 0);

        (byte[] Pixels, long Used) Decode(int glyphId)
        {
            Assert.True(face.TryGetBitmapGlyph(glyphId, 16, out var glyph));
            var budget = new GlyphBudget(face.Data.Limits);
            var pixels = face.DecodeBitmap(glyph, ref budget).Pixels;
            return (pixels.ToArray(), budget.Used);
        }
    }

    // The image of A of the bitmap boxes font, without its blue row: 12 by 12 red pixels with a green square of 4
    // pixels in the middle, encoded by cjpeg of libjpeg-turbo (-quality 100 -sample 1x1 -optimize). Its djpeg decodes
    // the red as (254, 0, 0) and the green as (0, 255, 1), and one pixel of the square as (1, 255, 2).
    private static ReadOnlySpan<byte> JpegImageOfA =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xDB, 0x00, 0x43,
        0x00, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0xFF, 0xDB, 0x00, 0x43, 0x01, 0x01, 0x01,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x0C, 0x00, 0x0C, 0x03,
        0x01, 0x11, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01, 0xFF, 0xC4, 0x00, 0x16, 0x00, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x08, 0x09, 0xFF, 0xC4, 0x00, 0x21, 0x10, 0x00, 0x00, 0x05, 0x02, 0x07, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x08, 0x14, 0x15, 0x16, 0x05, 0x13, 0x17, 0x23, 0x26, 0x43, 0x46, 0x64, 0x65, 0xFF, 0xC4, 0x00, 0x17,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x09, 0x07, 0x0A, 0xFF, 0xC4, 0x00,
        0x2A, 0x11, 0x00, 0x00, 0x03, 0x06, 0x01, 0x0D, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x15, 0x17, 0x07, 0x09, 0x13,
        0x14, 0x16, 0x18, 0x45, 0x04, 0x12, 0x19, 0x22, 0x24, 0x25, 0x28, 0x42, 0x47, 0x63, 0x64, 0x65, 0x67, 0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00,
        0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00, 0xCF, 0x32, 0xF2, 0x5E, 0x71, 0xEA, 0x5F, 0xAB, 0xE2, 0x91, 0x48, 0xFF, 0x00, 0x1F, 0x7D, 0x5E, 0xFA,
        0xF7, 0xED, 0xD1, 0xD2, 0xA5, 0x67, 0xEC, 0xDF, 0x53, 0xB3, 0x67, 0x36, 0x2A, 0xB4, 0xA6, 0x94, 0x9E, 0x12, 0xEE, 0x53, 0x83, 0x83, 0x2C, 0x48,
        0xBE, 0x5C, 0xBE, 0x43, 0xC0, 0xCB, 0x63, 0x46, 0x9D, 0xED, 0x43, 0x85, 0xCF, 0x9F, 0xA9, 0xD1, 0x23, 0xEA, 0x1F, 0x51, 0xA1, 0xFE, 0xDA, 0xB8,
        0x6A, 0xB8, 0x7B, 0x87, 0x59, 0x3A, 0xC8, 0x92, 0xD2, 0x09, 0x2A, 0x57, 0xF2, 0xB6, 0x9B, 0x50, 0x54, 0x0A, 0x6F, 0xA4, 0x2A, 0x24, 0xC4, 0x8C,
        0xB6, 0x09, 0xAC, 0x6A, 0x42, 0xEA, 0x00, 0x00, 0x00, 0x0F, 0xFF, 0xD9,
    ];

    [Fact]
    public void ThePixelsOfTheImageOfAGlyphAreChargedBeforeItIsDecoded()
    {
        // A PNG image of 4,000 x 4,001 pixels whose image data is cut: more pixels than the default budget of a glyph
        // decodes (16 for each of its 1,000,000 operations), so the image is not decoded
        var builder = FontSamples.BitmapBoxes();
        var image = builder.BitmapStrikes[0].Glyphs[0];
        builder.BitmapStrikes[0].Glyphs[0] = image with { Data = new Meziantou.Framework.Imaging.Tests.Codecs.SyntheticImages.PngBuilder().Header(4000, 4001, 8, 0).Chunk("IDAT", [0x78, 0x9C]).End().ToArray() };
        var font = FontTestSupport.Load(builder);
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => font.DecodeBitmapGlyph(image.GlyphId, 16)).Kind);
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", new TextStyle(font, 16))).Kind);

        // 4,000 x 4,000 pixels are within the budget: the image is decoded, and its cut data is an error
        builder.BitmapStrikes[0].Glyphs[0] = image with { Data = new Meziantou.Framework.Imaging.Tests.Codecs.SyntheticImages.PngBuilder().Header(4000, 4000, 8, 0).Chunk("IDAT", [0x78, 0x9C]).End().ToArray() };
        font = FontTestSupport.Load(builder);
        Assert.Throws<InvalidImageContentException>(() => font.DecodeBitmapGlyph(image.GlyphId, 16));
    }

    [Fact]
    public void GlyphsThatAreTheSameImageOfTheFontShareItsPixels()
    {
        // D is a 'dupe' of A in the sbix table: one decode of the image, whose pixels both glyphs draw
        var font = FontTestSupport.Load(FontSamples.BitmapBoxes());
        var layout = TextLayout.Create("ADA", new TextStyle(font, 16));
        var a = layout.GetColorGlyph(0);
        var d = layout.GetColorGlyph(1);
        Assert.NotNull(a?.Image);
        Assert.NotSame(a, d);
        Assert.Same(a.Image, d?.Image);
        Assert.Same(a, layout.GetColorGlyph(2));

        // At another size, the image is scaled down again
        var smaller = TextLayout.Create(new RichTextBuilder().Append("A", new TextStyle(font, 16)).Append("D", new TextStyle(font, 8)).Build());
        Assert.NotSame(smaller.GetColorGlyph(0)?.Image, smaller.GetColorGlyph(1)?.Image);
    }

    [Fact]
    public void AGlyphOfAnSbixTableCanBeTheMirrorImageOfAnother()
    {
        // B has one transparent pixel, in its top left corner. D is B mirrored, and C is D mirrored: B again.
        var builder = FontSamples.BitmapBoxes();
        var strike = builder.BitmapStrikes[0];
        strike.Glyphs.RemoveAll(glyph => glyph.GlyphId == FontSamples.BitmapD);
        strike.Glyphs.Add(new FontBitmapGlyph(FontSamples.BitmapD, 0, 0, 0, 0, []) { MirrorOf = FontSamples.BitmapB });
        strike.Glyphs.Add(new FontBitmapGlyph(FontSamples.BitmapC, 0, 0, 0, 0, []) { MirrorOf = FontSamples.BitmapD });
        var font = FontTestSupport.Load(builder);

        foreach (var (character, isMirrored) in new[] { ('B', false), ('D', true), ('C', false) })
        {
            using var glyph = font.DecodeBitmapGlyph(new Rune(character), 16);
            Assert.NotNull(glyph);
            Assert.Equal((6, 8, 1, 8), (glyph.Image.Width, glyph.Image.Height, glyph.Left, glyph.Top));
            Assert.Equal(isMirrored ? 255 : 0, glyph.Image.Frames[0][0, 0].A);
            Assert.Equal(isMirrored ? 0 : 255, glyph.Image.Frames[0][5, 0].A);

            // The box of the image is one pixel from the origin, its top at 5
            var pixels = Draw(20, 20, canvas => canvas.FillText(Black, character.ToString(), font, 16, new PointD(0, 0)));
            var cyan = new Rgba32(0, 255, 255);
            Assert.Equal(isMirrored ? (cyan, White) : (White, cyan), (GetPixel(pixels, 20, 1, 5), GetPixel(pixels, 20, 6, 5)));
        }

        // In one text, the image and its mirror image are not confused
        var layout = TextLayout.Create("BD", new TextStyle(font, 16));
        Assert.NotSame(layout.GetColorGlyph(0)?.Image, layout.GetColorGlyph(1)?.Image);
    }

    [Fact]
    public void AGlyphThatAStrikeOfAnSbixTableLacksIsTakenFromAnother()
    {
        // Only the strike of 32 pixels per em has C, and only the one of 16 has B
        var builder = FontSamples.BitmapBoxes();
        var (small, large) = (builder.BitmapStrikes[0], builder.BitmapStrikes[1]);
        large.Glyphs.Add(large.Glyphs.Single(glyph => glyph.GlyphId == FontSamples.BitmapA) with { GlyphId = FontSamples.BitmapC });
        large.Glyphs.RemoveAll(glyph => glyph.GlyphId == FontSamples.BitmapB);
        var font = FontTestSupport.Load(builder);

        foreach (var (character, size, expected) in new[] { ('C', 16d, 32), ('C', 8d, 32), ('B', 32d, 16), ('B', 100d, 16), ('A', 16d, 16), ('A', 17d, 32) })
        {
            using var glyph = font.DecodeBitmapGlyph(new Rune(character), size);
            Assert.Equal(expected, glyph?.PixelsPerEmX);
        }
    }

    [Fact]
    public void AnImageOfAnSbixTableIsAPngAJpegOrATiffFile()
    {
        // A TIFF image: the pixels of the PNG image of the font, in one uncompressed strip.
        var builder = FontSamples.BitmapBoxes();
        var image = builder.BitmapStrikes[0].Glyphs[0];
        var rgba = new byte[12 * 12 * 4];
        for (var y = 0; y < 12; y++)
        {
            for (var x = 0; x < 12; x++)
            {
                var (red, green, blue, alpha) = x is >= 4 and < 8 && y is >= 4 and < 8 ? (0, 255, 0, 255) : y == 11 ? (0, 0, 255, 128) : (255, 0, 0, 255);
                rgba[(((y * 12) + x) * 4) + 0] = (byte)red;
                rgba[(((y * 12) + x) * 4) + 1] = (byte)green;
                rgba[(((y * 12) + x) * 4) + 2] = (byte)blue;
                rgba[(((y * 12) + x) * 4) + 3] = (byte)alpha;
            }
        }

        builder.BitmapStrikes[0].Glyphs[0] = image with { Type = "tiff", Data = WriteTiff(12, 12, rgba) };
        var expected = Draw(20, 20, canvas => canvas.FillText(Black, "A", FontTestSupport.Load(FontSamples.BitmapBoxes()), 16, new PointD(0, 0)));
        Assert.Equal(expected, Draw(20, 20, canvas => canvas.FillText(Black, "A", FontTestSupport.Load(builder), 16, new PointD(0, 0))));

        // A JPEG image, which has no opacity: 2 pixels from the origin, on the baseline at 13.
        builder.BitmapStrikes[0].Glyphs[0] = image with { Type = "jpg ", Data = JpegImageOfA.ToArray() };
        var font = FontTestSupport.Load(builder);
        Assert.True(font.HasColorGlyphs);
        var pixels = Draw(20, 20, canvas => canvas.FillText(Black, "A", font, 16, new PointD(0, 0)));
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                var actual = GetPixel(pixels, 20, x, y);
                if (x is < 2 or >= 14 || y is < 1 or >= 13)
                {
                    Assert.Equal(White, actual);
                }
                else if (x is >= 6 and < 10 && y is >= 5 and < 9)
                {
                    AssertColor(0.5, 255, 1.5, actual);
                }
                else
                {
                    AssertColor(254, 0, 0, actual);
                }
            }
        }

        // The data is the image the font says it is: a PNG image under the type of a JPEG image is an error, like a
        // JPEG image that is cut.
        builder.BitmapStrikes[0].Glyphs[0] = image with { Type = "jpg " };
        var exception = Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("A", FontTestSupport.Load(builder), 16));
        Assert.Contains("format the font gives", exception.Message, StringComparison.Ordinal);
        builder.BitmapStrikes[0].Glyphs[0] = image with { Type = "jpg ", Data = JpegImageOfA[..200].ToArray() };
        Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("A", FontTestSupport.Load(builder), 16));
    }

    /// <summary>
    /// Writes a TIFF image of 8-bit red, green, blue and alpha samples: "TIFF Revision 6.0", a baseline RGB image in one
    /// uncompressed strip, with one extra sample that is an opacity the colors are not multiplied by.
    /// </summary>
    /// <param name="width">The width, in pixels.</param>
    /// <param name="height">The height, in pixels.</param>
    /// <param name="rgba">The pixels, row by row from the top: four bytes each, with a color that is not multiplied by its opacity.</param>
    private static byte[] WriteTiff(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length != width * height * 4)
            throw new ArgumentException("The pixels are four bytes each", nameof(rgba));

        // The header, the directory of eleven fields, the four values of BitsPerSample, then the pixels.
        const int FieldCount = 11;
        const int BitsOffset = 8 + 2 + (FieldCount * 12) + 4;
        const int PixelsOffset = BitsOffset + 8;
        var data = new List<byte>();
        void UInt16(int value)
        {
            data.Add((byte)value);
            data.Add((byte)(value >> 8));
        }

        void UInt32(int value)
        {
            UInt16(value & 0xFFFF);
            UInt16(value >> 16);
        }

        void Field(int tag, int type, int count, int value)
        {
            UInt16(tag);
            UInt16(type);
            UInt32(count);
            if (type == 3 && count == 1)
            {
                UInt16(value);
                UInt16(0);
            }
            else
            {
                UInt32(value);
            }
        }

        // Little-endian, version 42, the directory at 8.
        data.AddRange("II"u8.ToArray());
        UInt16(42);
        UInt32(8);
        UInt16(FieldCount);
        Field(256, 3, 1, width);
        Field(257, 3, 1, height);
        Field(258, 3, 4, BitsOffset);
        Field(259, 3, 1, 1);
        Field(262, 3, 1, 2);
        Field(273, 4, 1, PixelsOffset);
        Field(277, 3, 1, 4);
        Field(278, 3, 1, height);
        Field(279, 4, 1, rgba.Length);
        Field(284, 3, 1, 1);
        Field(338, 3, 1, 2);
        UInt32(0);
        for (var i = 0; i < 4; i++)
        {
            UInt16(8);
        }

        data.AddRange(rgba);
        return [.. data];
    }

    [Fact]
    public void AnImageIsScaledToTheSizeOfTheText()
    {
        var font = FontTestSupport.Load(FontSamples.BitmapBoxes());

        // At 64 pixels per em, the largest strike is enlarged twice: 48 by 48 pixels, 8 pixels from the origin, on the
        // baseline at 52. Away from its edges and from its square, it is yellow; the middle of its square is magenta.
        var pixels = Draw(72, 70, canvas => canvas.FillText(Black, "A", font, 64, new PointD(0, 0)));
        Assert.Equal((new Rgba32(255, 255, 0), new Rgba32(255, 0, 255), new Rgba32(255, 255, 0), White, White), (GetPixel(pixels, 72, 10, 6), GetPixel(pixels, 72, 32, 28), GetPixel(pixels, 72, 54, 50), GetPixel(pixels, 72, 7, 20), GetPixel(pixels, 72, 56, 20)));

        // At 24 pixels per em, the strike of 32 is reduced when the text is laid out: 18 by 18 pixels, 3 pixels from
        // the origin, on the baseline at 19.5.
        pixels = Draw(72, 70, canvas => canvas.FillText(Black, "A", font, 24, new PointD(0, 0.5)));
        AssertColor(255, 255, 0, GetPixel(pixels, 72, 5, 4));
        AssertColor(255, 255, 0, GetPixel(pixels, 72, 19, 18));
        var square = GetPixel(pixels, 72, 12, 11);
        Assert.True(square.R > 245 && square.G < 12 && square.B > 245, $"The middle is {square}");
        Assert.Equal((White, White), (GetPixel(pixels, 72, 2, 10), GetPixel(pixels, 72, 21, 10)));

        // At 8 pixels per em, the strike of 16 is reduced by half: 6 by 6 pixels, 1 pixel from the origin, on the
        // baseline at 6.5: red around, green in the middle.
        pixels = Draw(72, 70, canvas => canvas.FillText(Black, "A", font, 8, new PointD(0, 0.5)));
        var corner = GetPixel(pixels, 72, 1, 1);
        var middle = GetPixel(pixels, 72, 3, 3);
        Assert.True(corner.R > 200 && corner.G < 60 && corner.B < 60, $"The corner is {corner}");
        Assert.True(middle.G > 150 && middle.R < 110, $"The middle is {middle}");
        Assert.Equal((White, White), (GetPixel(pixels, 72, 0, 3), GetPixel(pixels, 72, 7, 3)));

        // Along a path that goes down, the image is turned by a quarter of a turn: its top is on the right, and each
        // of its pixels is still a pixel. The green square is 4 pixels from its left, which is now its top.
        var layout = TextLayout.Create("A", font, 16);
        var path = new VectorPathBuilder().MoveTo(50, 5).LineTo(50, 60).Build();
        pixels = Draw(72, 70, canvas => canvas.FillText(Black, layout, path));
        Assert.Equal((Red, Red, Green, Green, new Rgba32(127, 127, 255), White, White), (GetPixel(pixels, 72, 61, 7), GetPixel(pixels, 72, 51, 18), GetPixel(pixels, 72, 54, 11), GetPixel(pixels, 72, 57, 14), GetPixel(pixels, 72, 50, 12), GetPixel(pixels, 72, 62, 7), GetPixel(pixels, 72, 49, 12)));

        // A stroke and a path use the outline of the glyph.
        var outline = Draw(72, 70, canvas => canvas.Fill(Black, layout.ToPath(new PointD(0, 0))));
        Assert.Equal(Draw(72, 70, canvas => canvas.FillRectangle(Black, Outer)), outline);
        Assert.Equal(Outer, layout.InkBounds);
    }

    [Fact]
    public void AMalformedImageIsRejectedWhenTheTextIsLaidOut()
    {
        // An image that is cut, and one that is not an image.
        var builder = FontSamples.BitmapBoxes();
        var image = builder.BitmapStrikes[0].Glyphs[0];
        builder.BitmapStrikes[0].Glyphs[0] = image with { Data = image.Data[..40] };
        var font = FontTestSupport.Load(builder);
        Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("A", font, 16));
        Assert.Equal(8, TextLayout.Create("B", font, 16).Width);
        Assert.NotNull(TextLayout.Create("A", font, 32));

        builder.BitmapStrikes[0].Glyphs[0] = image with { Data = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12] };
        var exception = Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("A", FontTestSupport.Load(builder), 16));
        Assert.Contains("image of a glyph", exception.Message, StringComparison.Ordinal);

        // An image of a type the specification does not have, a glyph that refers to itself, and a glyph that refers to
        // a glyph the font does not have: the glyph is drawn with its outline.
        foreach (var replacement in (FontBitmapGlyph[])[image with { Type = "pdf " }, image with { DuplicateOf = FontSamples.BitmapA }, image with { DuplicateOf = 200 }])
        {
            builder.BitmapStrikes[0].Glyphs[0] = replacement;
            AssertGlyph(FontTestSupport.Load(builder), "A", Black, 0, (Black, Outer));
        }

        // An image larger than the configuration of the font allows.
        builder = FontSamples.BitmapBoxes();
        var limited = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = 100 } } };
        var small = Font.Load(builder.Build(), limited);
        Assert.Equal(8, TextLayout.Create("B", small, 16).Width);
        Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", small, 16));

        // Tables of a version that is not known, or without strike: the glyphs are drawn with their outlines.
        var tables = FontSamples.BitmapBoxes().BuildTables();
        var sbix = (byte[])tables["sbix"].Clone();
        sbix[1] = 9;
        var unknown = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["sbix"] = sbix }));
        Assert.False(unknown.HasColorGlyphs);
        AssertGlyph(unknown, "A", Black, 0, (Black, Outer));

        // A table that is cut inside the data of a glyph.
        var truncated = Font.Load(FontBuilder.WriteSfnt(new SortedDictionary<string, byte[]>(tables, StringComparer.Ordinal) { ["sbix"] = tables["sbix"][..80] }));
        Assert.Throws<InvalidImageContentException>(() => TextLayout.Create("A", truncated, 16));
    }

    /// <summary>Asserts that a text of one glyph, drawn at (0, 0) at 16 pixels per em on a white image, is rectangles painted in order.</summary>
    private static void AssertGlyph(Font font, string text, Rgba32 brush, int tolerance, params (Rgba32 Color, RectangleD Rectangle)[] fills)
    {
        var actual = Draw(20, 16, canvas => canvas.FillText(brush, text, font, 16, new PointD(0, 0)));
        var expected = Draw(20, 16, canvas =>
        {
            foreach (var (color, rectangle) in fills)
            {
                canvas.FillRectangle(color, rectangle);
            }
        });
        if (tolerance == 0)
        {
            Assert.Equal(expected, actual);
        }
        else
        {
            AssertClose(expected, actual, tolerance);
        }
    }

    [Fact]
    public void AnSvgGlyphIsDrawnFromItsDocument()
    {
        var font = FontTestSupport.Load(FontSamples.SvgBoxes());
        Assert.True(font.HasColorGlyphs);
        var magenta = new Rgba32(255, 0, 255);
        var blue = new Rgba32(0, 0, 255);

        // At 16 pixels per em the baseline is at 13 and a unit is 1/64 pixel: A at 0, B at 16, C at 24, D at 36, E at 52.
        var pixels = Draw(64, 20, canvas => canvas.FillText(Black, "ABCDE", font, 16, new PointD(0, 0)));
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                // A: red, the first color of the palette in its middle, and a last row of blue at half opacity.
                var actual = GetPixel(pixels, 64, x, y);
                if (x is >= 2 and < 14 && y == 12)
                {
                    AssertColor(127.5, 0, 127.5, actual);
                    continue;
                }

                var expected = x is < 2 or >= 14 || y is < 1 or >= 13 ? White
                    : x is >= 6 and < 10 && y is >= 5 and < 9 ? Green
                    : Red;
                Assert.Equal(expected, actual);
            }
        }

        // B: the second color of the palette, then the fallback of a gradient that does not exist.
        Assert.Equal((White, magenta, magenta, new Rgba32(0, 255, 255), new Rgba32(0, 255, 255), White, White), (GetPixel(pixels, 64, 16, 6), GetPixel(pixels, 64, 17, 5), GetPixel(pixels, 64, 22, 8), GetPixel(pixels, 64, 17, 9), GetPixel(pixels, 64, 22, 12), GetPixel(pixels, 64, 23, 6), GetPixel(pixels, 64, 17, 4)));

        // C: the root of a compressed document, placed by its viewBox and clipped to its left half.
        Assert.Equal((blue, blue, White, White), (GetPixel(pixels, 64, 24, 0), GetPixel(pixels, 64, 29, 15), GetPixel(pixels, 64, 30, 0), GetPixel(pixels, 64, 24, 16)));

        // D: a document that is not well-formed draws the outline of the glyph, with the brush of the text.
        Assert.Equal((White, Black, Black, White), (GetPixel(pixels, 64, 37, 6), GetPixel(pixels, 64, 38, 1), GetPixel(pixels, 64, 49, 12), GetPixel(pixels, 64, 50, 12)));

        // E: a gradient from black to blue across its box.
        Assert.Equal((White, White), (GetPixel(pixels, 64, 51, 8), GetPixel(pixels, 64, 60, 8)));
        for (var x = 52; x < 59; x++)
        {
            var left = GetPixel(pixels, 64, x, 8);
            var right = GetPixel(pixels, 64, x + 1, 8);
            Assert.Equal((0, 0), (left.R, left.G));
            Assert.True(left.B < right.B);
        }

        Assert.InRange(GetPixel(pixels, 64, 52, 8).B, 0, 32);
        Assert.InRange(GetPixel(pixels, 64, 59, 8).B, 223, 255);
    }

    [Fact]
    public void AnSvgGlyphIsDrawnAtTheSizeOfTheText()
    {
        // At 32 pixels per em, the rectangles of A are twice as large, and still on whole pixels.
        var font = FontTestSupport.Load(FontSamples.SvgBoxes());
        var pixels = Draw(40, 40, canvas => canvas.FillText(Black, "A", font, 32, new PointD(0, 0)));
        Assert.Equal((White, Red, Red, Green, Green, White), (GetPixel(pixels, 40, 3, 10), GetPixel(pixels, 40, 4, 2), GetPixel(pixels, 40, 27, 23), GetPixel(pixels, 40, 12, 10), GetPixel(pixels, 40, 19, 17), GetPixel(pixels, 40, 28, 10)));
        Assert.Equal(new RectangleD(2, 1, 12, 12), TextLayout.Create("A", font, 16).InkBounds);

        // The glyphs placed by the caller are drawn the same way, with the palette of the options.
        var expected = Draw(64, 20, canvas => canvas.FillText(Black, "AB", font, 16, new PointD(0, 0)));
        var glyphs = Draw(64, 20, canvas => canvas.FillGlyphs(Black, font, 16, [new PositionedGlyph(FontSamples.SvgA, new PointD(0, 13)), new PositionedGlyph(FontSamples.SvgB, new PointD(16, 13))]));
        Assert.Equal(expected, glyphs);
    }

    [Fact]
    public void TheElementsOfAnSvgGlyph()
    {
        // The shapes, the transformations, the strokes and the groups of a document, each compared with the drawing of the
        // same shape on the canvas at 16 pixels per em (a unit is 1/64 pixel, the baseline of the glyph at 13). The glyph
        // is an image composited onto the canvas: a pixel an edge crosses can differ by one step of rounding.
        static byte[] DrawSvg(string content) => DrawSvgDocument(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><g id=\"glyph" + FontSamples.BoxA.ToString(CultureInfo.InvariantCulture) + "\" transform=\"translate(0,-832)\">" + content + "</g></svg>");

        void Check(string content, DrawingAction expected, int tolerance = 0) => AssertClose(Draw(20, 20, expected), DrawSvg(content), tolerance);

        Check("<rect x='128' y='64' width='256' height='512' fill='#ff0000'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8)));
        Check("<circle cx='512' cy='512' r='256' fill='lime'/>", canvas => canvas.FillCircle(Green, new PointD(8, 8), 4), tolerance: 1);
        Check("<ellipse cx='512' cy='512' rx='256' ry='128' fill='lime'/>", canvas => canvas.FillEllipse(Green, new PointD(8, 8), 4, 2), tolerance: 1);
        Check("<polygon points='128,64 640,64 128,576' fill='rgb(255, 0, 0)'/>", canvas => canvas.FillPolygon(Red, [new PointD(2, 1), new PointD(10, 1), new PointD(2, 9)]), tolerance: 1);
        Check("<path d='M128 64h512v512h-512z' transform='translate(64 64) scale(0.5)' fill='red'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1.5, 4, 4)), tolerance: 1);
        Check("<rect x='128' y='64' width='512' height='512' fill='none' stroke='red' stroke-width='128'/>", canvas => canvas.StrokeRectangle(new Pen(new SolidBrush(Red), 2), new RectangleD(2, 1, 8, 8)));
        Check("<line x1='128' y1='320' x2='640' y2='320' stroke='red' stroke-width='128' fill='blue'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 4, 8, 2)));
        Check("<g opacity='0.5'><rect x='128' y='64' width='512' height='512' fill='red'/><rect x='384' y='64' width='512' height='512' fill='red'/></g>", canvas => canvas.FillRectangle(new Rgba32(255, 0, 0, 128), new RectangleD(2, 1, 12, 8)), tolerance: 1);
        Check("<rect x='128' y='64' width='512' height='512' style='fill: red; display: none'/>", _ => { });
        Check("<rect x='128' y='64' width='512' height='512' fill='red' visibility='hidden'/>", _ => { });
        Check("<rect x='128' y='64' width='512' height='512' fill='red' opacity='0'/>", _ => { });
        Check("<text x='0' y='512'>A</text><foreignObject width='512' height='512'/>", _ => { });

        // An image in a data URL, stretched to its box when preserveAspectRatio is none.
        var png = Convert.ToBase64String(FontSamples.CreateBitmap(2, 1, static (_, _) => (255, 0, 0, 255)));
        Check("<image x='128' y='64' width='256' height='256' preserveAspectRatio='none' xlink:href='data:image/png;base64," + png + "'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 4)), tolerance: 1);
        Check("<image x='128' y='64' width='256' height='256' xlink:href='data:image/gif;base64,AAAA'/>", _ => { });

        // A use element that refers to itself, or to its ancestor, draws nothing more.
        Check("<g id='loop'><rect x='128' y='64' width='256' height='256' fill='red'/><use xlink:href='#loop' x='256'/></g>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 4)));

        // A symbol has its own opacity.
        Check("<defs><symbol id='s' opacity='0.5'><rect x='128' y='64' width='256' height='512' fill='red'/></symbol></defs><use xlink:href='#s'/>", canvas => canvas.FillRectangle(new Rgba32(255, 0, 0, 128), new RectangleD(2, 1, 4, 8)), tolerance: 1);

        // The viewBox of a symbol is fitted into the width and height of the use element, the percentages of its content
        // are of its viewBox, and what overflows the viewport of the symbol is clipped.
        Check("<defs><symbol id='s' viewBox='0 0 512 512'><rect x='64' y='32' width='25%' height='256' fill='red'/></symbol></defs><use xlink:href='#s' width='1024' height='1024'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8)), tolerance: 1);
        Check("<defs><symbol id='s' viewBox='0 0 512 512' width='512' height='512'><rect x='128' y='64' width='256' height='512' fill='red'/></symbol></defs><use xlink:href='#s'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 7)), tolerance: 1);
        Check("<defs><symbol id='s'><rect x='128' y='64' width='512' height='512' fill='red'/></symbol></defs><use xlink:href='#s' width='256' height='256'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 2, 3)), tolerance: 1);
        Check("<defs><symbol id='s'><rect x='128' y='64' width='512' height='512' fill='red'/></symbol></defs><use xlink:href='#s' width='0'/>", _ => { });
        Check("<defs><symbol id='s' transform='translate(512 0)'><rect x='0' y='64' width='512' height='512' fill='red'/></symbol></defs><use xlink:href='#s' width='256' height='256'/>", canvas => canvas.FillRectangle(Red, new RectangleD(8, 1, 4, 3)), tolerance: 1);

        // Each child of a clipping path has its own clip rule: the hole of the even-odd square stays open.
        Check(
            "<clipPath id='c'><rect x='128' y='64' width='128' height='512'/><path clip-rule='evenodd' d='M384 64h512v512h-512z M512 192h256v256h-256z'/></clipPath><rect width='1024' height='1024' fill='red' clip-path='url(#c)'/>",
            canvas =>
            {
                canvas.FillRectangle(Red, new RectangleD(2, 1, 2, 8));
                canvas.Fill(new SolidBrush(Red), VectorPath.ParseSvgPathData("M6 1h8v8h-8z M8 3h4v4h-4z"), FillRule.EvenOdd);
            },
            tolerance: 1);

        // A paint has a few fallbacks; a longer chain is not valid, and the fill is inherited.
        Check("<rect x='128' y='64' width='256' height='512' fill='var(--a, var(--b, url(#none) red))'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8)));
        Check("<rect x='128' y='64' width='256' height='512' fill='" + string.Concat(Enumerable.Repeat("var(--a, ", 5000)) + "red" + new string(')', 5000) + "'/>", canvas => canvas.FillRectangle(Black, new RectangleD(2, 1, 4, 8)));
        Check("<rect x='128' y='64' width='256' height='512' fill='" + string.Concat(Enumerable.Repeat("url(#none) ", 5000)) + "red'/>", canvas => canvas.FillRectangle(Black, new RectangleD(2, 1, 4, 8)));

        // The elements nested too deep are not drawn, and do not exhaust the stack.
        Check(string.Concat(Enumerable.Repeat("<g>", 20_000)) + "<rect x='128' y='64' width='256' height='512' fill='red'/>" + string.Concat(Enumerable.Repeat("</g>", 20_000)), _ => { });
        Check("<g><g><rect x='128' y='64' width='256' height='512' fill='red'/></g></g>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8)));

        // A clipping path of many shapes is made of its first ones, and stays within the budget.
        Check("<clipPath id='c'>" + string.Concat(Enumerable.Repeat("<rect x='128' y='64' width='256' height='512'/>", 3000)) + "</clipPath><rect width='1024' height='1024' fill='red' clip-path='url(#c)'/>", canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8)), tolerance: 1);

        // The lengths of the dashes take units; a list with a value that is not a length is ignored.
        var dashed = DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128' stroke-dasharray='128 64'/>");
        Assert.Equal(dashed, DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128' stroke-dasharray='128px, 64px'/>"));
        Assert.NotEqual(dashed, DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128' stroke-dasharray='128'/>"));
        Assert.Equal(DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128'/>"), DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128' stroke-dasharray='128 a'/>"));
        Assert.Equal(DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128'/>"), DrawSvg("<line x1='0' y1='320' x2='1024' y2='320' stroke='red' stroke-width='128' stroke-dasharray='a " + string.Concat(Enumerable.Repeat("1 ", 100_000)) + "'/>"));

        // The coordinates of a gradient in user space take units.
        AssertClose(
            DrawSvg("<linearGradient id='g' gradientUnits='userSpaceOnUse' x1='128' x2='640'><stop stop-color='red'/><stop offset='1' stop-color='blue'/></linearGradient><rect x='128' y='64' width='512' height='512' fill='url(#g)'/>"),
            DrawSvg("<linearGradient id='g' gradientUnits='userSpaceOnUse' x1='128px' x2='640px'><stop stop-color='red'/><stop offset='1' stop-color='blue'/></linearGradient><rect x='128' y='64' width='512' height='512' fill='url(#g)'/>"),
            tolerance: 0);
    }

    [Fact]
    public void TheRootOfAnSvgDocumentPlacesItsGlyph()
    {
        var glyph = FontSamples.BoxA.ToString(CultureInfo.InvariantCulture);

        // A viewBox of half an em fitted into the em square: the percentages are of the viewBox.
        var actual = DrawSvgDocument("<svg xmlns='http://www.w3.org/2000/svg' id='glyph" + glyph + "' viewBox='0 -416 512 512'><rect x='12.5%' y='-800' width='25%' height='50%' fill='red'/></svg>");
        AssertClose(Draw(20, 20, canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8))), actual, tolerance: 0);

        // Without viewBox, a user unit is a font unit, and the percentages are of the width and height of the root.
        actual = DrawSvgDocument("<svg xmlns='http://www.w3.org/2000/svg' id='glyph" + glyph + "' width='512' height='1024'><rect x='25%' y='-768' width='50%' height='50%' fill='red'/></svg>");
        AssertClose(Draw(20, 20, canvas => canvas.FillRectangle(Red, new RectangleD(2, 1, 4, 8))), actual, tolerance: 0);

        // A root that is not displayed draws nothing, not even the outline of the glyph.
        actual = DrawSvgDocument("<svg xmlns='http://www.w3.org/2000/svg' id='glyph" + glyph + "' display='none'><rect y='-768' width='512' height='512' fill='red'/></svg>");
        Assert.Equal(Draw(20, 20, _ => { }), actual);
    }

    [Fact]
    public void AnSvgGlyphIsDrawnUnderTheLimitsOfTheFont()
    {
        // The image of the glyph is allocated under the limits of the configuration the font was loaded with.
        var font = FontSamples.Boxes();
        font.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, System.Text.Encoding.UTF8.GetBytes(
            "<svg xmlns='http://www.w3.org/2000/svg'><rect id='glyph" + FontSamples.BoxA.ToString(CultureInfo.InvariantCulture) + "' y='-768' width='1024' height='768' fill='red'/></svg>"))]);
        var limited = FontTestSupport.Load(font, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = 16 } } });
        Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", limited, 16));
        Assert.NotEqual(Draw(20, 20, _ => { }), Draw(20, 20, canvas => canvas.FillText(Black, "A", FontTestSupport.Load(font), 16, new PointD(0, 0))));

        // The data of an image, the points of a polygon and a transformation list are charged to the complexity of the glyph
        // before they are read, and so are the dashes of a stroke, however small the transformation makes them.
        var options = new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = 10_000 } } };
        foreach (var element in new[]
        {
            "<image width='256' height='256' href='data:image/png;base64," + new string('A', 100_000) + "'/>",
            "<polygon points='" + string.Concat(Enumerable.Repeat("1 ", 50_000)) + "'/>",
            "<rect width='1' height='1' transform='" + string.Concat(Enumerable.Repeat("scale(1)", 12_000)) + "'/>",
            "<path d='M0 0L16000000 16000000' stroke='red' stroke-dasharray='0.0005' transform='scale(0.000001)'/>",
        })
        {
            font.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, System.Text.Encoding.UTF8.GetBytes(
                "<svg xmlns='http://www.w3.org/2000/svg'><g id='glyph" + FontSamples.BoxA.ToString(CultureInfo.InvariantCulture) + "'>" + element + "</g></svg>"))]);
            var limit = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", FontTestSupport.Load(font, options), 16));
            Assert.Equal(ImageResourceLimitKind.GlyphComplexity, limit.Kind);
        }

        // The pixels of an image are charged before it is decoded, an operation for every 16 of them: a few bytes of PNG
        // describe a large image. An image element that use elements repeat is decoded, and charged, once.
        var large = Convert.ToBase64String(FontSamples.CreateBitmap(1000, 1000, static (_, _) => (255, 0, 0, 255)));
        var image = "<image id='i' width='256' height='256' href='data:image/png;base64," + large + "'/>";
        SetGlyph(image);
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", FontTestSupport.Load(font, options), 16)).Kind);
        SetGlyph("<defs>" + image + "</defs>" + string.Concat(Enumerable.Repeat("<use href='#i'/>", 20)));
        var repeated = FontTestSupport.Load(font, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = 100_000 } } });
        Assert.NotEqual(Draw(20, 20, _ => { }), Draw(20, 20, canvas => canvas.FillText(Black, "A", repeated, 16, new PointD(0, 0))));

        // The union of the shapes of a clipping path is charged for the pairs of segments it compares: thin rectangles
        // across each other make a number of crossings that grows with the square of theirs.
        var rows = string.Concat(Enumerable.Range(0, 300).Select(i => "M0 " + (i * 3).ToString(CultureInfo.InvariantCulture) + "h1000v1h-1000z"));
        var columns = string.Concat(Enumerable.Range(0, 300).Select(i => "M" + (i * 3).ToString(CultureInfo.InvariantCulture) + " 0h1v1000h-1z"));
        SetGlyph("<clipPath id='c'><path d='" + rows + "'/><path d='" + columns + "'/></clipPath><rect width='1024' height='1024' fill='red' clip-path='url(#c)'/>");
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", FontTestSupport.Load(font), 16)).Kind);

        // The images of the SVG glyphs a layout keeps count in all, 64 pixels for each operation of the budget of a glyph:
        // 640,000 pixels with a budget of 10,000. A is an image of about 300 by 225 pixels at 300 pixels per em, one for
        // each size.
        SetGlyph("<rect y='-768' width='1024' height='768' fill='red'/>");
        var sized = FontTestSupport.Load(font, options);
        RichText Sizes(int count)
        {
            var builder = new RichTextBuilder();
            for (var i = 0; i < count; i++)
            {
                builder.Append("A", new TextStyle(sized, 300 + i));
            }

            return builder.Build();
        }

        Assert.NotEqual(0, TextLayout.Create(Sizes(2)).Width);
        Assert.Equal(ImageResourceLimitKind.GlyphComplexity, Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create(Sizes(10))).Kind);

        void SetGlyph(string element)
        {
            font.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, System.Text.Encoding.UTF8.GetBytes(
                "<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'><g id='glyph" + FontSamples.BoxA.ToString(CultureInfo.InvariantCulture) + "'>" + element + "</g></svg>"))]);
        }
    }

    [Fact]
    public void TheCompressedBytesOfAnSvgDocumentAreCharged()
    {
        // A gzip member of one byte of text ("a"), after 100,000 empty stored blocks of 5 bytes: they expand to nothing, but
        // they are read.
        var document = new List<byte> { 0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 3 };
        for (var i = 0; i < 100_000; i++)
        {
            document.AddRange([0, 0, 0, 0xFF, 0xFF]);
        }

        document.AddRange([1, 1, 0, 0xFE, 0xFF, (byte)'a', 0x43, 0xBE, 0xB7, 0xE8, 1, 0, 0, 0]);
        var builder = FontSamples.Boxes();
        builder.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, document.ToArray())]);

        // 500,024 bytes: 31,252 operations of 16 bytes.
        Assert.Equal("a"u8.ToArray(), Read(31_252).ToArray());
        Assert.Throws<FontResourceLimitException>(() => Read(31_251));

        // The document is read from the bytes of the font, without a copy.
        var face = Load(31_252);
        Assert.True(face.TryGetSvgGlyph(FontSamples.BoxA, out var glyph));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _ = face.GetSvgDocument(glyph);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 100_000);

        ReadOnlyMemory<byte> Read(long complexity)
        {
            var limited = Load(complexity);
            Assert.True(limited.TryGetSvgGlyph(FontSamples.BoxA, out var limitedGlyph));
            return limited.GetSvgDocument(limitedGlyph);
        }

        FontFace Load(long complexity) => FontTestSupport.Load(builder, new FontLoadOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxGlyphComplexity = complexity } } }).Face;
    }

    [Theory]
    [InlineData("<rect id='l0' y='-1024' width='1024' height='1024' fill='red' opacity='.5'/>")]
    [InlineData("<rect id='l0' y='-1024' width='1024' height='1024' fill='red' stroke='blue'/>")]
    [InlineData("<clipPath id='c'><rect y='-1024' width='1024' height='1024'/></clipPath><g id='l0' clip-path='url(#c)'><rect y='-1024' width='1024' height='1024' fill='red'/></g>")]
    public void TheSurfaceAnSvgGlyphPaintsIsChargedBeforeItIsDrawn(string leaf)
    {
        // Groups of ten uses of the group before: a few elements paint the whole glyph 10, then 1,000 times
        foreach (var size in (double[])[16, 400])
        {
            Assert.True(TextLayout.Create("A", CreateFont(1), size).HasColorGlyphs);
            var exception = Assert.Throws<ImageResourceLimitException>(() => TextLayout.Create("A", CreateFont(3), size));
            Assert.Equal(ImageResourceLimitKind.GlyphComplexity, exception.Kind);
        }

        Font CreateFont(int levels)
        {
            var groups = string.Concat(Enumerable.Range(1, levels).Select(level => $"<g id='l{level}'>{string.Concat(Enumerable.Repeat($"<use href='#l{level - 1}'/>", 10))}</g>"));
            var font = FontSamples.Boxes();
            font.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, System.Text.Encoding.UTF8.GetBytes(
                $"<svg xmlns='http://www.w3.org/2000/svg'><defs>{leaf}{groups}</defs><use id='glyph{FontSamples.BoxA}' href='#l{levels}'/></svg>"))]);
            return FontTestSupport.Load(font);
        }
    }

    [Theory]
    [InlineData("noto-color-emoji/Noto-COLRv1.subset.ttf")]
    [InlineData("color-fonts/test_glyphs-glyf_colr_1.ttf")]
    [InlineData("color-fonts/twemoji_smiley-glyf_colr_1.ttf")]
    public void TheGlyphsOfEmojiFontsAreFarFromTheDefaultComplexityLimit(string path)
    {
        // What a glyph paints is measured in its em: it does not depend on the size of the text
        var face = Font.Load(FixtureRoot.GetDirectory() / "fonts" / path).Face;
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("Tests"));
        var count = 0;
        for (var glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            if (!face.IsColorGlyph(glyph))
                continue;

            var budget = new GlyphBudget(face.Data.Limits);
            Assert.NotNull(face.BuildColorGlyph(glyph, palette: 0, scratch, ref budget));
            Assert.InRange(budget.Used, 1, ImageResourceLimits.Default.MaxGlyphComplexity / 8);
            count++;
        }

        Assert.InRange(count, 1, face.GlyphCount);
    }

    [Fact]
    public void ALayerOfAnSvgGlyphCoversWhatIsDrawnOnIt()
    {
        // Many small translucent groups, as the shadows of an emoji, paint a small part of the glyph: they are not charged
        // for the whole of it. Each one is drawn as a rectangle of the same opacity.
        var groups = new System.Text.StringBuilder();
        var rectangles = new System.Text.StringBuilder();
        for (var i = 0; i < 1024; i++)
        {
            var rectangle = $"x='{(i % 32) * 32}' y='{((i / 32) * 32) - 1024}' width='32' height='32' fill='#{i * 4:x6}'";
            groups.Append(CultureInfo.InvariantCulture, $"<g opacity='.5'><rect {rectangle}/></g>");
            rectangles.Append(CultureInfo.InvariantCulture, $"<rect {rectangle} fill-opacity='.5'/>");
        }

        var expected = DrawSvgDocument($"<svg xmlns='http://www.w3.org/2000/svg'><g id='glyph{FontSamples.BoxA}'>{rectangles}</g></svg>");
        AssertClose(expected, DrawSvgDocument($"<svg xmlns='http://www.w3.org/2000/svg'><g id='glyph{FontSamples.BoxA}'>{groups}</g></svg>"), 2);
        Assert.NotEqual(Draw(20, 20, _ => { }), expected);

        // The pixels around the layers are larger than the groups at small sizes: they are not charged
        var font = FontSamples.Boxes();
        font.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, System.Text.Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg'><g id='glyph{FontSamples.BoxA}'>{groups}</g></svg>"))]);
        foreach (var size in (double[])[1, 4, 8, 16, 400])
        {
            Assert.True(TextLayout.Create("A", FontTestSupport.Load(font), size).HasColorGlyphs);
        }
    }

    /// <summary>Draws A at 16 pixels per em with a font whose SVG table has one document for A.</summary>
    private static byte[] DrawSvgDocument(string document)
    {
        var font = FontSamples.Boxes();
        font.RawTables["SVG "] = FontSamples.WriteSvgTable([(FontSamples.BoxA, FontSamples.BoxA, System.Text.Encoding.UTF8.GetBytes(document))]);
        return Draw(20, 20, canvas => canvas.FillText(Black, "A", FontTestSupport.Load(font), 16, new PointD(0, 0)));
    }

    private static void AssertColor(double red, double green, double blue, Rgba32 actual)
    {
        if (Math.Abs(actual.R - red) > 1.01 || Math.Abs(actual.G - green) > 1.01 || Math.Abs(actual.B - blue) > 1.01)
        {
            Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"The pixel is {actual}, expected ({red:0.##}, {green:0.##}, {blue:0.##})"));
        }
    }

    private static void AssertClose(byte[] expected, byte[] actual, int tolerance)
    {
        Assert.HasCount(expected.Length, actual);
        for (var i = 0; i < expected.Length; i++)
        {
            if (Math.Abs(expected[i] - actual[i]) > tolerance)
            {
                Assert.Fail($"The sample {i % 4} of the pixel {i / 4} is {actual[i]}, expected {expected[i]}");
            }
        }
    }

    private static Rgba32 GetPixel(byte[] pixels, int width, int x, int y)
    {
        var offset = ((y * width) + x) * 4;
        return new Rgba32(pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }

    /// <summary>Draws on a white image and returns its samples.</summary>
    private static byte[] Draw(int width, int height, DrawingAction action)
    {
        using var image = new Image<Rgba32>(width, height, White);
        image.Draw(action, Ct);
        var pixels = new Rgba32[width * height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return unsafe(MemoryMarshal.AsBytes(pixels.AsSpan())).ToArray();
    }
}
