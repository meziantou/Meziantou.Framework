using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The size of the grid of <see cref="PathCombineTarget"/>: the bits of a row.</summary>
    private const int PathCombineGrid = 128;

    /// <summary>The most rectangles of an input of <see cref="PathCombineTarget"/>.</summary>
    private const int MaxPathCombineRectangles = 400;

    /// <summary>
    /// The outline of rectangles of whole pixels, the outlines of two sets of them combined, and those of a set moved by
    /// one pixel outward and inward, against sets of pixels: the outlines must have the area of the pixels, and contain
    /// their centers. Many bars, in a row or in a column, share an extent, which the segments are then not compared along.
    /// The input is a byte of layout (bit 0: bars in a column, bit 1: bars in a row, bits 2 and 3: the combination), then
    /// 4 bytes per rectangle: its position, and its size.
    /// </summary>
    [FuzzTarget("imaging-path-combine")]
    [FuzzSeedSource(nameof(GetPathCombineSeeds))]
    internal static void PathCombineTarget(ReadOnlySpan<byte> data)
    {
        var layout = FuzzReader.ReadByte(ref data);
        var first = new VectorPathBuilder();
        var second = new VectorPathBuilder();
        var firstRows = new UInt128[PathCombineGrid];
        var secondRows = new UInt128[PathCombineGrid];
        for (var i = 0; i < MaxPathCombineRectangles && !data.IsEmpty; i++)
        {
            // Two pixels are left around the shapes, which grow by one
            var x = 2 + (FuzzReader.ReadByte(ref data) % (PathCombineGrid - 12));
            var y = 2 + (FuzzReader.ReadByte(ref data) % (PathCombineGrid - 12));
            var width = 1 + (FuzzReader.ReadByte(ref data) % 8);
            var height = 1 + (FuzzReader.ReadByte(ref data) % 8);
            if ((layout & 1) != 0)
            {
                (x, width) = (2 + (x % 8), PathCombineGrid - 20);
            }
            else if ((layout & 2) != 0)
            {
                (y, height) = (2 + (y % 8), PathCombineGrid - 20);
            }

            var isSecond = i % 5 == 4;
            (isSecond ? second : first).AddRectangle(new RectangleD(x, y, width, height));
            var rows = isSecond ? secondRows : firstRows;
            for (var row = y; row < y + height; row++)
            {
                rows[row] |= ((UInt128.One << width) - 1) << x;
            }
        }

        var (firstPath, secondPath) = (first.Build(), second.Build());
        CheckPixels(firstPath.Simplify(), firstRows, "outline");

        var mode = (PathCombineMode)((layout >> 2) & 3);
        var combined = new UInt128[PathCombineGrid];
        for (var row = 0; row < PathCombineGrid; row++)
        {
            combined[row] = mode switch
            {
                PathCombineMode.Union => firstRows[row] | secondRows[row],
                PathCombineMode.Intersect => firstRows[row] & secondRows[row],
                PathCombineMode.Exclude => firstRows[row] & ~secondRows[row],
                _ => firstRows[row] ^ secondRows[row],
            };
        }

        CheckPixels(firstPath.Combine(secondPath, mode), combined, $"combination ({mode})");

        // The corners are mitered: a pixel is in the shape that grows when one of the 9 pixels around it is, and in the one
        // that shrinks when the 9 are
        var grown = new UInt128[PathCombineGrid];
        var shrunk = new UInt128[PathCombineGrid];
        for (var row = 1; row < PathCombineGrid - 1; row++)
        {
            var any = firstRows[row - 1] | firstRows[row] | firstRows[row + 1];
            var all = firstRows[row - 1] & firstRows[row] & firstRows[row + 1];
            grown[row] = any | (any << 1) | (any >> 1);
            shrunk[row] = all & (all << 1) & (all >> 1);
        }

        CheckPixels(firstPath.Offset(1), grown, "outline that grows");
        CheckPixels(firstPath.Offset(-1), shrunk, "outline that shrinks");
    }

    private static void CheckPixels(VectorPath outline, UInt128[] rows, string name)
    {
        // The area by the sum of the products of the coordinates, which are whole numbers: exact
        var area = 0.0;
        var start = default(PointD);
        var current = default(PointD);
        foreach (var segment in outline.EnumerateSegments())
        {
            FuzzAssert.True(segment.Kind is PathSegmentKind.MoveTo or PathSegmentKind.LineTo or PathSegmentKind.Close, $"The {name} has a segment of kind {segment.Kind}");
            var next = segment.Kind == PathSegmentKind.Close ? start : segment.Point;
            if (segment.Kind == PathSegmentKind.MoveTo)
            {
                start = next;
            }
            else
            {
                area += (current.X * next.Y) - (next.X * current.Y);
            }

            current = next;
        }

        var count = 0;
        foreach (var row in rows)
        {
            count += (int)UInt128.PopCount(row);
        }

        FuzzAssert.Equal(count, Math.Abs(area) / 2, $"The area of the {name}");
        for (var i = 0; i < 64; i++)
        {
            var (x, y) = ((i * 37) % PathCombineGrid, (i * 53) % PathCombineGrid);
            FuzzAssert.Equal(((rows[y] >> x) & UInt128.One) != UInt128.Zero, outline.Contains(new PointD(x + 0.5, y + 0.5)), $"The {name} contains the pixel ({x}, {y})");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPathCombineSeeds()
    {
        for (var i = 0; i < 24; i++)
        {
            yield return ($"rectangles-{i}", [(byte)i, .. CreateDrawingSeedBytes((uint)(6000 + i), i % 3 == 0 ? 1600 : 4 * (1 + i))]);
        }
    }
}
