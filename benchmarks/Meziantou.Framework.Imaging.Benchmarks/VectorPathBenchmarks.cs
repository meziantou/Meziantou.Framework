using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// Transforms paths to device space, as the PDF renderer does for each path it paints: a rectangle, a glyph of a few
/// dozen curves, and a path of a thousand segments, by a transformation that flips the vertical axis (the page space of
/// PDF), so that the ellipses lose their compact form.
/// </summary>
[MemoryDiagnoser]
public class VectorPathBenchmarks
{
    private static readonly AffineTransform DeviceTransform = new(1.5, 0, 0, -1.5, 12, 1180);

    private VectorPath _path = null!;

    [Params("Rectangle", "Glyph", "Large")]
    public string Shape { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var builder = new VectorPathBuilder();
        switch (Shape)
        {
            case "Rectangle":
                builder.AddRectangle(new RectangleD(36, 700, 523.28, 10.5));
                break;

            case "Glyph":
                builder.MoveTo(10, 0);
                for (var i = 0; i < 24; i++)
                {
                    builder.CubicBezierTo(10 + i, i * 2, 12 + i, (i * 2) + 1, 11 + i, (i * 2) + 2);
                    builder.LineTo(9 + i, (i * 2) + 3);
                }

                builder.Close();
                break;

            default:
                builder.MoveTo(0, 0);
                for (var i = 0; i < 1000; i++)
                {
                    builder.LineTo(i % 97, i * 0.5);
                }

                builder.Close();
                break;
        }

        _path = builder.Build();
    }

    [Benchmark(Baseline = true)]
    public VectorPath Original() => TransformOriginal(_path, DeviceTransform);

    [Benchmark]
    public VectorPath Transform() => _path.Transform(DeviceTransform);

    // The implementation before the optimization: a copy of the commands, and the coordinates collected in a list
    private static VectorPath TransformOriginal(VectorPath path, AffineTransform transform)
    {
        if (transform.IsIdentity || path.IsEmpty)
            return path;

        var keepsEllipses = transform.M12 == 0 && transform.M21 == 0 && transform.M11 > 0 && transform.M22 > 0;
        var commands = path.Commands.ToArray();
        var source = path.Points;
        var points = new List<double>(source.Length);
        var index = 0;
        for (var i = 0; i < commands.Length; i++)
        {
            switch (commands[i])
            {
                case PathCommand.MoveTo or PathCommand.LineTo:
                    AddPoint(points, transform, source[index], source[index + 1]);
                    index += 2;
                    break;

                case PathCommand.QuadraticTo:
                    AddPoint(points, transform, source[index], source[index + 1]);
                    AddPoint(points, transform, source[index + 2], source[index + 3]);
                    index += 4;
                    break;

                case PathCommand.CubicTo:
                    AddPoint(points, transform, source[index], source[index + 1]);
                    AddPoint(points, transform, source[index + 2], source[index + 3]);
                    AddPoint(points, transform, source[index + 4], source[index + 5]);
                    index += 6;
                    break;

                case PathCommand.Ellipse:
                    AddPoint(points, transform, source[index], source[index + 1]);
                    if (keepsEllipses)
                    {
                        points.Add(transform.M11 * source[index + 2]);
                        points.Add(transform.M22 * source[index + 3]);
                    }
                    else
                    {
                        commands[i] = PathCommand.EllipseAxes;
                        AddVector(points, transform, source[index + 2], 0);
                        AddVector(points, transform, 0, source[index + 3]);
                    }

                    index += 4;
                    break;

                case PathCommand.EllipseAxes:
                    AddPoint(points, transform, source[index], source[index + 1]);
                    AddVector(points, transform, source[index + 2], source[index + 3]);
                    AddVector(points, transform, source[index + 4], source[index + 5]);
                    index += 6;
                    break;

                case PathCommand.Arc or PathCommand.ArcContinuation:
                    AddPoint(points, transform, source[index], source[index + 1]);
                    AddVector(points, transform, source[index + 2], source[index + 3]);
                    AddVector(points, transform, source[index + 4], source[index + 5]);
                    points.Add(source[index + 6]);
                    points.Add(source[index + 7]);
                    points.Add(source[index + 8]);
                    points.Add(source[index + 9]);
                    AddPoint(points, transform, source[index + 10], source[index + 11]);
                    index += ArcPiece.CoordinateCount;
                    break;
            }
        }

        var result = points.ToArray();
        foreach (var value in result)
        {
            if (!(Math.Abs(value) <= DrawingGuard.MaxCoordinate))
                throw new ArgumentOutOfRangeException(nameof(transform), "The magnitude of a coordinate of the transformed path exceeds 16777216.");
        }

        return new VectorPath(commands, result, VectorPath.ComputeBounds(commands, result));

        static void AddPoint(List<double> points, AffineTransform transform, double x, double y)
        {
            points.Add(transform.TransformX(x, y));
            points.Add(transform.TransformY(x, y));
        }

        static void AddVector(List<double> points, AffineTransform transform, double x, double y)
        {
            points.Add((transform.M11 * x) + (transform.M21 * y));
            points.Add((transform.M12 * x) + (transform.M22 * y));
        }
    }
}
