using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.VectorGraphics;
using Meziantou.Framework.VectorGraphics.Fuzz;

namespace Meziantou.Framework.Imaging.VectorGraphics.Fuzz;

/// <summary>The images of the scenes.</summary>
public static class ImagingVectorGraphicsFuzzTargets
{
    private const int Size = 40;

    private static readonly double[] Widths = [0, 0.5, 1, 1.5, 2, 3, 8, 100, -1, 1e-9, 1e6, double.NaN, double.PositiveInfinity];
    private static readonly double[] MiterLimits = [4, 1, 1.5, 10, 0, double.NaN, double.PositiveInfinity];
    private static readonly double[] DashOffsets = [0, 1, -2.5, double.NaN];
    private static readonly double[] Scales = [1, 2, 0.5, 1.25];

    // The colors are few, so the shapes often share them
    private static readonly SceneColor[] Colors = [SceneColor.Black, new(255, 0, 0, 128), new(0, 0, 255), new(255, 0, 0)];

    private static readonly ScenePaint[] Gradients =
    [
        new LinearGradientPaint(0, 0, Size, Size, [new(0, SceneColor.Black), new(1, SceneColor.White)]),
        new LinearGradientPaint(0, 0, Size, Size, [new(0, new(255, 0, 0)), new(1, new(0, 0, 255, 0))]),
        new LinearGradientPaint(0, 0, Size, Size, [new(0.8, SceneColor.Black), new(-1, new(255, 0, 0, 10)), new(double.NaN, SceneColor.White), new(7, SceneColor.Black)]) { Spread = SceneGradientSpread.Repeat },
        new LinearGradientPaint(0, 0, Size, Size, []),
        new LinearGradientPaint(-1e9, 0, 1e300, 0, [new(0, SceneColor.Black), new(1, SceneColor.White)]),
        new LinearGradientPaint(0, double.NaN, 0, 0, [new(0, SceneColor.Black), new(1, SceneColor.White)]),
        new RadialGradientPaint(10, 10, 20, [new(0.5, SceneColor.Black), new(double.PositiveInfinity, SceneColor.White)]) { Transform = SceneTransform.Scale(1e-200, 1e200) },
        new RadialGradientPaint(1e9, 10, 1e9, [new(0.5, SceneColor.Black), new(1, SceneColor.White)]) { FocalRadius = 1e8 },
        new RadialGradientPaint(10, 10, -1, []) { Transform = SceneTransform.Scale(0, 1) },
    ];

    private static readonly double[][] Dashes = [[3, 2], [], [0, 0], [3, -2], [3, double.NaN], [double.PositiveInfinity], [1e-9, 1e-9], [1e9, 2], [0, 4], [0.5]];
    private static readonly double[] Far = [1e8, -1e8, 1e300, -1e300, double.NaN, double.NegativeInfinity];

    /// <summary>
    /// The image of a scene, whose shapes share their brushes and their pens, is the image of its shapes drawn one after
    /// the other as scenes of their own, which share nothing. The input is a byte of options (the scale, and the transform of the shapes), then 4 bytes by
    /// shape: its kind and its paints, the style of its stroke, the width of its stroke, and its position. A shape whose
    /// position is not a number is not drawn, and does not prevent the others from being drawn. No value of a shape makes
    /// the drawing throw.
    /// </summary>
    [FuzzTarget("imaging-vectorgraphics-shapes")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void ShapesTarget(byte options, ReadOnlySpan<byte> data)
    {
        var imageOptions = new SceneImageOptions { Scale = FuzzReader.Pick(Scales, options) };
        SceneTransform? transform = (options & 4) != 0 ? SceneTransform.Scale(1, 1.5) : null;
        using var actual = Draw([CreateScene(CreateShapes(data), transform)], imageOptions);
        using var expected = Draw([.. CreateShapes(data, includeInvalid: false).Select(shape => CreateScene([shape], transform))], imageOptions);
        AssertEqual(expected, actual);
    }

    /// <summary>
    /// The image of a scene of patterns, markers, uses, view boxes, texts, context paints and elements with a transform
    /// (<c>FeatureSceneBuilder</c>), some of whose values are not valid, is drawn, and drawing the scene again, with the
    /// effects of its root on a group that is its only child and the implicit moves of its paths written, gives the same image. The input is the scale, then the elements.
    /// </summary>
    // The limit of the campaigns (eng/run-fuzz.ps1), instead of the 10 s of the tests: a regression takes about a second
    // on an idle machine, and more than 10 s on a CI agent that runs several test projects at once
    [FuzzTarget("imaging-vectorgraphics-features", TimeoutMs = 30_000)]
    [FuzzSeedSource(nameof(GetFeaturesSeeds))]
    internal static void FeaturesTarget(byte options, ReadOnlySpan<byte> data)
    {
        var imageOptions = new SceneImageOptions { Scale = FuzzReader.Pick(Scales, options) / 2 };
        using var first = Draw([FeatureSceneBuilder.Create(data, allowFilters: false, out _, out _)], imageOptions);
        using var second = Draw([FeatureSceneBuilder.Create(data, allowFilters: false, out _, out _, wrapRoot: true, explicitMoves: true)], imageOptions);
        AssertEqual(first, second);
    }

    /// <summary>
    /// Clipping paths and masks nested in each other, of rectangles on whole pixels, show the pixels that are in a rectangle
    /// of each level. The input is a byte of options, then three bytes for each rectangle of the levels: its position, its
    /// size and flags (the next level cuts it, with a clipping path or a mask; the level ends after it).
    /// </summary>
    [FuzzTarget("imaging-vectorgraphics-nested-clips")]
    [FuzzSeedSource(nameof(GetNestedClipsSeeds))]
    internal static void NestedClipsTarget(byte options, ReadOnlySpan<byte> data)
    {
        var levels = new List<List<(int X, int Y, int Width, int Height, int Cut)>> { new() };
        while (data.Length >= 3 && levels.Sum(level => level.Count) < 16)
        {
            var (position, size, flags) = (FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
            levels[^1].Add((position & 15, position >> 4, 1 + (size & 15), 1 + (size >> 4), flags & 3));
            if ((flags & 4) != 0 && levels.Count < 5)
            {
                levels.Add([]);
            }
        }

        // From the last level to the first one
        var scene = new Scene(Size, Size, "sans-serif");
        var visible = new bool[Size * Size];
        Array.Fill(visible, true);
        SceneGroup? next = null;
        for (var i = levels.Count - 1; i >= 0; i--)
        {
            var group = i == 0 ? scene.Root : new SceneGroup();
            var levelVisible = new bool[visible.Length];
            foreach (var (x, y, width, height, cut) in levels[i])
            {
                // A mask is not a part of the silhouette that a clipping path has
                var usesMasks = (options & 1) != 0;
                var rectangle = new SceneRectangle(x, y, width, height) { Fill = SceneColor.White };
                if (next is not null && cut != 0)
                {
                    if (usesMasks)
                    {
                        rectangle.Mask = new SceneMask { Mode = cut == 1 ? SceneMaskMode.Alpha : SceneMaskMode.Luminance };
                        rectangle.Mask.Content.Add(next);
                    }
                    else
                    {
                        rectangle.ClippingPath = new SceneClipPath();
                        rectangle.ClippingPath.Content.Add(next);
                    }
                }

                group.Add(rectangle);
                for (var row = y; row < y + height; row++)
                {
                    for (var column = x; column < x + width; column++)
                    {
                        levelVisible[(row * Size) + column] |= next is null || cut == 0 || visible[(row * Size) + column];
                    }
                }
            }

            (visible, next) = (levelVisible, group);
        }

        using var image = Draw([scene], new SceneImageOptions());
        for (var i = 0; i < visible.Length; i++)
        {
            FuzzAssert.Equal((byte)(visible[i] ? 255 : 0), image.Frames[0][i % Size, i / Size].A, $"The alpha of the pixel ({i % Size}, {i / Size})");
        }
    }

    private static void AssertEqual(Image<Rgba32> expected, Image<Rgba32> actual)
    {
        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                FuzzAssert.Equal(expected.Frames[0][x, y], actual.Frames[0][x, y], $"The pixel ({x}, {y}) is different");
            }
        }
    }

    private static Image<Rgba32> Draw(Scene[] scenes, SceneImageOptions options)
    {
        var size = (int)(scenes.Select(scene => scene.Width).Append(Size).Max() * options.Scale);
        var image = new Image<Rgba32>(size, size);
        try
        {
            image.Draw(canvas =>
            {
                foreach (var scene in scenes)
                {
                    canvas.DrawScene(scene, new PointD(0, 0), options);
                }
            });
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static Scene CreateScene(IEnumerable<SceneShape> shapes, SceneTransform? transform)
    {
        var scene = new Scene(Size, Size, "sans-serif");
        var group = scene.Root.Add(new SceneGroup { Transform = transform });
        foreach (var shape in shapes)
        {
            group.Add(shape);
        }

        return scene;
    }

    private static List<SceneShape> CreateShapes(ReadOnlySpan<byte> data, bool includeInvalid = true)
    {
        var shapes = new List<SceneShape>();
        for (var count = 0; data.Length >= 4 && count < 50; count++)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var style = FuzzReader.ReadByte(ref data);
            var width = FuzzReader.Pick(Widths, FuzzReader.ReadByte(ref data));
            var position = FuzzReader.ReadByte(ref data);
            if (position is 0xFF && !includeInvalid)
                continue;

            var (x, y) = ((position & 15) * 2.5, position is 0xFF ? double.NaN : (position >> 4) * 2.5);

            // A position far beyond the limits of the canvas
            if ((position & 0xF0) is 0xE0)
            {
                x = FuzzReader.Pick(Far, position);
                if (!double.IsFinite(x) && !includeInvalid)
                    continue;
            }

            SceneShape shape = (kind & 3) switch
            {
                0 => new SceneRectangle(x, y, 10, 8),
                1 => new SceneCircle(x, y, 5),
                2 => new SceneLine(x, y, Size - y, x),
                _ => new ScenePath(new PathBuilder().MoveTo(x, y).LineTo(x + 10, y + 3).LineTo(x, y + 6).Build()),
            };
            shape.Fill = ((kind >> 2) & 3) is var fill and not 3 ? (ScenePaint)Colors[fill] : null;
            shape.Stroke = ((kind >> 4) & 3) is var stroke && (style & 0x80) != 0 ? FuzzReader.Pick(Gradients, (byte)(style & 0x7F)) : (ScenePaint)Colors[stroke];
            shape.NonScalingStroke = (kind & 0x40) != 0;
            shape.StrokeDashArray = (kind & 0x80) != 0 ? FuzzReader.Pick(Dashes, (byte)(style & 0x7F)) : null;
            shape.StrokeWidth = width;
            shape.LineCap = (SceneLineCap)(style % 3);
            shape.LineJoin = (SceneLineJoin)(style / 3 % 3);
            shape.MiterLimit = FuzzReader.Pick(MiterLimits, (byte)((style & 0x7F) / 9));
            shape.StrokeDashOffset = FuzzReader.Pick(DashOffsets, (byte)(style >> 5));
            shapes.Add(shape);
        }

        return shapes;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // The scenes of the unit tests
        yield return ("same-stroke", [0, 0x20, 0, 2, 0x11, 0x20, 0, 2, 0x16, 0x21, 0, 2, 0x99]);
        yield return ("alternating-widths", [5, 0x22, 0, 2, 0x11, 0x22, 0, 4, 0x21, 0x22, 0, 2, 0x31, 0x62, 0, 4, 0x41, 0x22, 0, 4, 0x51]);
        yield return ("styles", [1, 0x23, 0, 5, 0x11, 0x23, 1, 5, 0x15, 0x23, 3, 5, 0x19, 0x23, 9, 5, 0x91, 0xA3, 0, 5, 0x95, 0x23, 0, 5, 0x99]);
        yield return ("gradient-strokes", [2, 0x20, 0x80, 2, 0x11, 0x20, 0, 2, 0x16, 0x20, 0x80, 2, 0x99]);
        yield return ("invalid-position", [0, 0x20, 0, 2, 0x11, 0x20, 0, 2, 0xFF, 0x21, 0, 2, 0xFF, 0x22, 0, 2, 0xFF, 0x23, 0, 2, 0xFF]);
        yield return ("invalid-width", [0, 0x20, 0, 2, 0x11, 0x20, 0, 11, 0x16, 0x21, 0, 8, 0x55, 0x22, 0, 12, 0x36]);
        yield return ("dashes", [0, .. Enumerable.Range(0, Dashes.Length).SelectMany(i => new byte[] { 0xA2, (byte)i, 2, (byte)(0x10 * i) })]);
        yield return ("gradients", [0, .. Enumerable.Range(0, Gradients.Length).SelectMany(i => new byte[] { 0x20, (byte)(0x80 | i), 6, (byte)(0x11 * i) })]);
        yield return ("far", [0, .. Enumerable.Range(0, 4 * Far.Length).SelectMany(i => new byte[] { (byte)(0x20 | (i % 4)), 0, 2, (byte)(0xE0 | (i / 4)) })]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedClipsSeeds()
    {
        // Two rectangles at each level, each cut by the next level
        byte[] levels = [0x11, 0xAA, 1, 0x55, 0x77, 6, 0x22, 0x66, 1, 0x44, 0x99, 6, 0x33, 0x55, 1, 0x64, 0x35, 6, 0x00, 0xCC, 1];
        yield return ("clipping-paths", [0, .. levels]);
        yield return ("masks", [1, .. levels]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFeaturesSeeds()
    {
        // The context paints with a gradient, dashes, scales and turned markers, then the other elements of the builder
        yield return ("context-paints", [0, 0x0D, 0x0C, 0, 0x2D, 0x0E, 0, 0x2D, 0x14, 0, 0x0D, 0x46, 0]);
        yield return ("invalid-context-paints", [1, 0x2D, 0x1C, 0, 0x2D, 0x1E, 0, 0x2D, 0x3A, 0, 0x0D, 0x4C, 0]);
        yield return ("elements", [2, .. Enumerable.Range(0, 32).SelectMany(i => new byte[] { (byte)i, (byte)(i * 7), (byte)'a', 0 })]);

        // The effects of the root: each one alone, then all of them
        for (var i = 0; i < 8; i++)
        {
            yield return ("root-effect-" + i.ToString(CultureInfo.InvariantCulture), [0, 0, 5, 0, 8, 40, 0, 14 | 0x50, (byte)(1 << i), .. "hello"u8, 0]);
        }

        // Paths without a first move: a stroke that does not scale, and a clipping path
        yield return ("no-first-move", [0, 13, 32 | 128 | 4, 0, 13 | 16, 32 | 128 | 6, 0]);
        yield return ("root-effects", [0, 0, 5, 0, 8, 40, 0, 14 | 0x70, 255, .. "hello"u8, 0]);
    }
}
