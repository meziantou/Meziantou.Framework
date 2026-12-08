using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The bytes of the rectangles of <see cref="WholePixelGridTarget"/>: the fill rule, offsets around the center, sizes and directions.</summary>
    /// <remarks>A property: <see cref="All"/>, in another part of the class, may be initialized first.</remarks>
    private static string[] WholePixelGridTokens =>
    [
        "\0", "\u0001", "\u0002", "\u0010", "\u007F", "\u0080", "à", "ÿ",
        "ðð\u0008\u0008\u0000", "ðð\u0008\u0008\u0001",
    ];

    /// <summary>
    /// The coverages of rectangles of whole pixels, computed by the sweep and from the centers of the pixels
    /// (<see cref="CoverageRasterizer.SweepsWholePixelGrids"/>): they must be the same, bit for bit. The input is a byte of
    /// width (1 to 64), one of height (1 to 48), a byte of options (the fill rule), then rectangles of 5 bytes: the left
    /// and top sides as signed offsets from the center of the frame, which may be outside it, the width and the height
    /// (1 to 16), and the direction of the contour.
    /// </summary>
    private static void WholePixelGridTarget(ReadOnlySpan<byte> data)
    {
        var width = 1 + (FuzzInput.ReadByte(ref data) % 64);
        var height = 1 + (FuzzInput.ReadByte(ref data) % 48);
        var fillRule = (FuzzInput.ReadByte(ref data) & 1) == 0 ? FillRule.NonZero : FillRule.EvenOdd;
        var rectangles = new List<(int Left, int Top, int Right, int Bottom, bool Clockwise)>();
        while (data.Length >= 5 && rectangles.Count < 256)
        {
            var left = (width / 2) + ((sbyte)FuzzInput.ReadByte(ref data) / 2);
            var top = (height / 2) + ((sbyte)FuzzInput.ReadByte(ref data) / 2);
            var right = left + 1 + (FuzzInput.ReadByte(ref data) % 16);
            var bottom = top + 1 + (FuzzInput.ReadByte(ref data) % 16);
            rectangles.Add((left, top, right, bottom, (FuzzInput.ReadByte(ref data) & 1) == 0));
        }

        var swept = Rasterize(rectangles, width, height, fillRule, sweepsWholePixelGrids: true);
        var grid = Rasterize(rectangles, width, height, fillRule, sweepsWholePixelGrids: false);
        FuzzAssert.Equal(swept.Count, grid.Count, "The centers of the pixels give another number of rows than the sweep");
        for (var i = 0; i < swept.Count; i++)
        {
            FuzzAssert.Equal(swept[i], grid[i], "The centers of the pixels give other coverages than the sweep");
        }

        static List<string> Rasterize(List<(int Left, int Top, int Right, int Bottom, bool Clockwise)> rectangles, int width, int height, FillRule fillRule, bool sweepsWholePixelGrids)
        {
            var scope = AllocationScope.Create(configuration: null);
            using var edges = new EdgeBuilder(scope, width, height);
            foreach (var (left, top, right, bottom, clockwise) in rectangles)
            {
                (double X, double Y)[] points = clockwise ? [(left, top), (right, top), (right, bottom), (left, bottom)] : [(left, top), (left, bottom), (right, bottom), (right, top)];
                for (var i = 0; i < points.Length; i++)
                {
                    var next = points[(i + 1) % points.Length];
                    edges.Add(points[i].X, points[i].Y, next.X, next.Y);
                }
            }

            using var rasterizer = new CoverageRasterizer(scope, width, height) { SweepsWholePixelGrids = sweepsWholePixelGrids };
            var runs = new List<string>();
            if (!rasterizer.Begin(edges, fillRule, CancellationToken.None))
                return runs;

            FuzzAssert.True(sweepsWholePixelGrids || !rasterizer.CanRecordPieces, "Rectangles of whole pixels are swept");
            while (rasterizer.MoveNext())
            {
                FuzzAssert.True(rasterizer.X >= 0 && rasterizer.Coverage.Length >= 1 && rasterizer.X + rasterizer.Coverage.Length <= width, "The run is outside the frame");
                runs.Add(FormattableString.Invariant($"{rasterizer.Y}:{rasterizer.X}:{string.Join(',', rasterizer.Coverage.ToArray())}"));
            }

            return runs;
        }
    }

    private static IEnumerable<FuzzSeed> GetWholePixelGridSeeds()
    {
        // The rectangles of the unit tests: one, two that overlap in each direction and fill rule, modules that touch,
        // rectangles beyond the frame
        yield return new FuzzSeed("rectangle", (byte[])[32, 24, 0, 0xF0, 0xF4, 8, 8, 0]);
        yield return new FuzzSeed("overlapping-nonzero", (byte[])[40, 32, 0, 0xF0, 0xF0, 10, 10, 0, 0xFA, 0xFA, 10, 10, 1]);
        yield return new FuzzSeed("overlapping-evenodd", (byte[])[40, 32, 1, 0xF0, 0xF0, 10, 10, 0, 0xFA, 0xFA, 10, 10, 0]);
        yield return new FuzzSeed("modules", (byte[])[24, 24, 0, 0xFC, 0xFC, 0, 0, 0, 0xFE, 0xFC, 0, 0, 0, 0xFC, 0xFE, 0, 0, 0, 0x00, 0xFE, 0, 0, 0, 0xFE, 0x00, 0, 0, 0]);
        yield return new FuzzSeed("beyond-the-frame", (byte[])[16, 12, 1, 0x80, 0x80, 15, 15, 0, 0x7F, 0xF0, 15, 15, 1, 0xF8, 0x70, 15, 15, 0]);
    }
}
