using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.VectorGraphics;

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

    private static readonly LinearGradientPaint Gradient = new(0, 0, Size, Size, [new(0, SceneColor.Black), new(1, SceneColor.White)]);

    /// <summary>
    /// The image of a scene, whose shapes share their brushes and their pens, is the image of its shapes drawn one after
    /// the other as scenes of their own, which share nothing. The input is a byte of options (the scale, and the transform of the shapes), then 4 bytes by
    /// shape: its kind and its paints, the style of its stroke, the width of its stroke, and its position. A shape whose
    /// position is not a number is not drawn, and does not prevent the others from being drawn.
    /// </summary>
    [FuzzTarget("imaging-vectorgraphics-shapes")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void ShapesTarget(byte options, ReadOnlySpan<byte> data)
    {
        var imageOptions = new SceneImageOptions { Scale = FuzzReader.Pick(Scales, options) };
        SceneTransform? transform = (options & 4) != 0 ? SceneTransform.Scale(1, 1.5) : null;
        using var actual = Draw([CreateScene(CreateShapes(data), transform)], imageOptions);
        using var expected = Draw([.. CreateShapes(data, includeInvalid: false).Select(shape => CreateScene([shape], transform))], imageOptions);
        FuzzAssert.Equal(expected is null, actual is null, "Only one of the drawings is rejected");
        if (expected is null || actual is null)
            return;

        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                FuzzAssert.Equal(expected.Frames[0][x, y], actual.Frames[0][x, y], $"The pixel ({x}, {y}) is different");
            }
        }
    }

    // Null when the canvas rejects a number, such as the width of a pen
    private static Image<Rgba32>? Draw(Scene[] scenes, SceneImageOptions options)
    {
        var size = (int)(Size * options.Scale);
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
        catch (ArgumentException)
        {
            image.Dispose();
            return null;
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
            SceneShape shape = (kind & 3) switch
            {
                0 => new SceneRectangle(x, y, 10, 8),
                1 => new SceneCircle(x, y, 5),
                2 => new SceneLine(x, y, Size - y, x),
                _ => new ScenePath(new PathBuilder().MoveTo(x, y).LineTo(x + 10, y + 3).LineTo(x, y + 6).Build()),
            };
            shape.Fill = ((kind >> 2) & 3) is var fill and not 3 ? (ScenePaint)Colors[fill] : null;
            shape.Stroke = ((kind >> 4) & 3) is var stroke && (style & 0x80) != 0 ? Gradient : (ScenePaint)Colors[stroke];
            shape.NonScalingStroke = (kind & 0x40) != 0;
            shape.StrokeDashArray = (kind & 0x80) != 0 ? [3, 2] : null;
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
        yield return ("invalid-width", [0, 0x20, 0, 2, 0x11, 0x20, 0, 11, 0x16]);
    }
}
