using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The command bytes of the paths of <see cref="PathTransformTarget"/>, and the bytes of the matrices.</summary>
    /// <remarks>A property: <see cref="All"/>, in another part of the class, may be initialized first.</remarks>
    private static string[] PathTransformTokens =>
    [
        "\0", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\u0010", "\u007F", "\u0080", "ð", "ÿ",
        "\u0010\0\0\u0010", "\u0010\0\0ð", "\0\u0010ð\0",
    ];

    /// <summary>
    /// <see cref="VectorPath.Transform(AffineTransform)"/> of a path read from the input: the result has the elements of the
    /// path, an ellipse becoming its center and two half-diameters when the matrix turns, skews or mirrors it; each point is
    /// the image of the point of the path, bit for bit; the bounds are those of the coordinates of the result; and the path
    /// itself is unchanged. A coordinate the matrix takes beyond the limit of the canvas is rejected. The input is a byte of
    /// scale (a power of 2), the four coefficients of the matrix and its offsets as signed bytes (in 1/16 and in units), then
    /// commands: a byte (move, line, quadratic and cubic curve, close, ellipse, turned ellipse, arc to a point, arc of a
    /// center) and its values as signed bytes, the points in half units.
    /// </summary>
    private static void PathTransformTarget(ReadOnlySpan<byte> data)
    {
        var scale = Math.ScaleB(1, (FuzzInput.ReadByte(ref data) % 40) - 8);
        double ReadCoefficient(ref ReadOnlySpan<byte> data) => (sbyte)FuzzInput.ReadByte(ref data) / 16.0 * scale;
        var m11 = ReadCoefficient(ref data);
        var m12 = ReadCoefficient(ref data);
        var m21 = ReadCoefficient(ref data);
        var m22 = ReadCoefficient(ref data);
        var transform = new AffineTransform(m11, m12, m21, m22, (sbyte)FuzzInput.ReadByte(ref data), (sbyte)FuzzInput.ReadByte(ref data));
        var path = ReadFuzzPath(ref data);
        var commandsBefore = path.Commands.ToArray();
        var pointsBefore = path.Points.ToArray();
        VectorPath transformed;
        try
        {
            transformed = path.Transform(transform);
        }
        catch (ArgumentOutOfRangeException)
        {
            FuzzAssert.True(path.Commands.SequenceEqual(commandsBefore) && path.Points.SequenceEqual(pointsBefore), "A transformation that is rejected changed the path");

            // A coordinate of the result is at most the largest coordinate of the path times the sum of the coefficients,
            // plus the offsets (the unit vectors of the arcs are copied): a path that stays within the limit is not rejected
            var largest = 0d;
            foreach (var value in pointsBefore)
            {
                largest = Math.Max(largest, Math.Abs(value));
            }

            var reach = (largest * (Math.Abs(m11) + Math.Abs(m12) + Math.Abs(m21) + Math.Abs(m22))) + Math.Abs(transform.OffsetX) + Math.Abs(transform.OffsetY);
            FuzzAssert.True(reach > DrawingGuard.MaxCoordinate, "A transformation that keeps the path within the limit of the canvas is rejected");
            return;
        }

        FuzzAssert.True(path.Commands.SequenceEqual(commandsBefore) && path.Points.SequenceEqual(pointsBefore), "The transformation changed the path");
        if (transform.IsIdentity || path.IsEmpty)
        {
            FuzzAssert.True(ReferenceEquals(path, transformed), "The identity or an empty path did not return the path");
            return;
        }

        var keepsEllipses = m12 == 0 && m21 == 0 && m11 > 0 && m22 > 0;
        var commands = transformed.Commands;
        var points = transformed.Points;
        FuzzAssert.Equal(commandsBefore.Length, commands.Length, "The number of elements of the transformed path");
        var source = 0;
        var output = 0;
        for (var i = 0; i < commands.Length; i++)
        {
            var command = commandsBefore[i];
            var expected = command == PathCommand.Ellipse && !keepsEllipses ? PathCommand.EllipseAxes : command;
            FuzzAssert.Equal(expected, commands[i], $"The element {i} of the transformed path");

            // The point of each element that is a position (the end points and the control points, the centers), transformed
            int[] positions = command switch
            {
                PathCommand.MoveTo or PathCommand.LineTo => [0],
                PathCommand.QuadraticTo => [0, 2],
                PathCommand.CubicTo => [0, 2, 4],
                PathCommand.Ellipse or PathCommand.EllipseAxes => [0],
                PathCommand.Arc or PathCommand.ArcContinuation => [0, 10],
                _ => [],
            };

            for (var j = 0; j < positions.Length; j++)
            {
                var x = pointsBefore[source + positions[j]];
                var y = pointsBefore[source + positions[j] + 1];
                FuzzAssert.True(
                    points[output + positions[j]].Equals(transform.TransformX(x, y)) && points[output + positions[j] + 1].Equals(transform.TransformY(x, y)),
                    $"The point of the element {i} of the transformed path is not the image of its point");
            }

            var (consumed, produced) = command switch
            {
                PathCommand.MoveTo or PathCommand.LineTo => (2, 2),
                PathCommand.QuadraticTo => (4, 4),
                PathCommand.CubicTo => (6, 6),
                PathCommand.Ellipse => (4, keepsEllipses ? 4 : 6),
                PathCommand.EllipseAxes => (6, 6),
                PathCommand.Arc or PathCommand.ArcContinuation => (ArcPiece.CoordinateCount, ArcPiece.CoordinateCount),
                _ => (0, 0),
            };
            source += consumed;
            output += produced;
        }

        FuzzAssert.Equal(pointsBefore.Length, source, "The coordinates of the path consumed by its elements");
        FuzzAssert.Equal(points.Length, output, "The number of coordinates of the transformed path");
        foreach (var value in points)
        {
            FuzzAssert.True(Math.Abs(value) <= DrawingGuard.MaxCoordinate, "A coordinate of the transformed path is beyond the limit of the canvas");
        }

        FuzzAssert.Equal(VectorPath.ComputeBounds(commands, points), transformed.Bounds, "The bounds of the transformed path");
    }

    /// <summary>Reads the elements of a path: a byte for each element and its values as signed bytes, the points in half units.</summary>
    private static VectorPath ReadFuzzPath(ref ReadOnlySpan<byte> data)
    {
        var builder = new VectorPathBuilder();
        for (var elements = 0; !data.IsEmpty && elements < 64; elements++)
        {
            try
            {
                switch (FuzzInput.ReadByte(ref data) % 9)
                {
                    case 0:
                        builder.MoveTo(ReadTransformPoint(ref data));
                        break;
                    case 1:
                        builder.LineTo(ReadTransformPoint(ref data));
                        break;
                    case 2:
                        builder.QuadraticBezierTo(ReadTransformPoint(ref data), ReadTransformPoint(ref data));
                        break;
                    case 3:
                        builder.CubicBezierTo(ReadTransformPoint(ref data), ReadTransformPoint(ref data), ReadTransformPoint(ref data));
                        break;
                    case 4:
                        builder.Close();
                        break;
                    case 5:
                        builder.AddEllipse(ReadTransformPoint(ref data), FuzzInput.ReadByte(ref data) / 4.0, FuzzInput.ReadByte(ref data) / 4.0);
                        break;
                    case 6:
                        builder.AddEllipse(ReadTransformPoint(ref data), FuzzInput.ReadByte(ref data) / 4.0, FuzzInput.ReadByte(ref data) / 4.0, (sbyte)FuzzInput.ReadByte(ref data) * 3);
                        break;
                    case 7:
                        var control = FuzzInput.ReadByte(ref data);
                        builder.ArcTo(FuzzInput.ReadByte(ref data) / 4.0, FuzzInput.ReadByte(ref data) / 4.0, (sbyte)FuzzInput.ReadByte(ref data) * 3, (control & 1) != 0, (control & 2) != 0, ReadTransformPoint(ref data));
                        break;
                    default:
                        builder.AddArc(ReadTransformPoint(ref data), FuzzInput.ReadByte(ref data) / 4.0, FuzzInput.ReadByte(ref data) / 4.0, (sbyte)FuzzInput.ReadByte(ref data) * 3, (sbyte)FuzzInput.ReadByte(ref data) * 3);
                        break;
                }
            }
            catch (InvalidOperationException)
            {
                // An element that needs a current point, without one
            }
        }

        return builder.Build();
    }

    private static PointD ReadTransformPoint(ref ReadOnlySpan<byte> data)
        => new((sbyte)FuzzInput.ReadByte(ref data) / 2.0, (sbyte)FuzzInput.ReadByte(ref data) / 2.0);

    private static IEnumerable<FuzzSeed> GetPathTransformSeeds()
    {
        // The cases of the unit tests: a rectangle in the page space of PDF (the vertical axis flipped), the elements of a
        // contour turned and skewed, ellipses scaled (which keep their form) and mirrored, a turned ellipse, arcs, and a
        // scale that takes the path beyond the limit of the canvas
        // (the matrix: the scale byte, 8 for 1, m11, m12, m21, m22 in 1/16, the offsets; then each element: its byte and values)
        yield return new FuzzSeed("rectangle-flipped", (byte[])[8, 0x10, 0, 0, 0xF0, 0, 100, /* move */ 0, 0, 0, /* lines */ 1, 20, 0, 1, 20, 10, 1, 0, 10, /* close */ 4]);
        yield return new FuzzSeed("contour-turned", (byte[])[8, 0x18, 0x04, 0xF8, 0x10, 2, 0xFF, /* move */ 0, 2, 2, /* line */ 1, 6, 2, /* quadratic */ 2, 8, 4, 6, 6, /* cubic */ 3, 5, 8, 3, 8, 2, 6, /* close */ 4]);
        yield return new FuzzSeed("ellipses-scaled", (byte[])[8, 0x20, 0, 0, 0x18, 0xFF, 1, /* ellipses */ 5, 4, 6, 6, 4, 5, 0xF8, 10, 2, 9]);
        yield return new FuzzSeed("ellipses-mirrored", (byte[])[8, 0xD0, 0, 0, 0x20, 0, 0, /* move, line */ 0, 2, 4, 1, 3, 5, /* ellipse */ 5, 4, 6, 6, 4, /* line, cubic */ 1, 6, 6, 3, 2, 4, 4, 5, 0xFE, 0, /* ellipse, close */ 5, 4, 4, 4, 4, 4]);
        yield return new FuzzSeed("ellipse-turned", (byte[])[8, 0x10, 0, 0, 0x10, 3, 0, /* turned ellipse, then an ellipse that a turned matrix would turn */ 6, 4, 6, 6, 4, 10, 5, 0, 0, 8, 4]);
        yield return new FuzzSeed("ellipse-flipped", (byte[])[8, 0x10, 0, 0, 0xF0, 0, 100, /* ellipse */ 5, 10, 10, 8, 4]);
        yield return new FuzzSeed("arcs-skewed", (byte[])[8, 0x10, 0x08, 0x04, 0x10, 0, 0, /* move */ 0, 0, 0, /* arc to a point */ 7, 1, 20, 12, 7, 20, 4, /* arc of a center */ 8, 14, 8, 6, 6, 0xE2, 100]);
        yield return new FuzzSeed("beyond-limit", (byte[])[39, 0x10, 0, 0, 0x10, 0, 0, /* move, line */ 0, 0x7F, 0x7F, 1, 0x80, 0x80]);
    }
}
