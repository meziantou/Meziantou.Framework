using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the region painted in a container timing root (https://w3c.github.io/container-timing/): the input is decoded to
/// rectangles of a small grid (4 bytes per rectangle: its position and its size). The region is compared with the cells covered by
/// the rectangles: its area, its bounding rectangle, and whether each rectangle adds cells to it.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ContainerTimingGridSize = 32;
    private const int ContainerTimingMaxRectangles = 64;

    [FuzzTarget("webplatform-container-timing-region")]
    [FuzzSeedSource(nameof(GetContainerTimingRegionSeeds))]
    public static void ContainerTimingRegions(ReadOnlySpan<byte> data)
    {
        var region = new ContainerTimingRegion();
        var cells = new HashSet<(int X, int Y)>();
        var (left, top, right, bottom) = (double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        for (var i = 0; i + 4 <= data.Length && i < ContainerTimingMaxRectangles * 4; i += 4)
        {
            var x = data[i] % ContainerTimingGridSize;
            var y = data[i + 1] % ContainerTimingGridSize;
            var width = data[i + 2] % ContainerTimingGridSize;
            var height = data[i + 3] % ContainerTimingGridSize;
            var count = cells.Count;
            for (var cellX = x; cellX < x + width; cellX++)
            {
                for (var cellY = y; cellY < y + height; cellY++)
                {
                    cells.Add((cellX, cellY));
                }
            }

            var rect = new PhysicalRect(x, y, width, height);
            var grows = region.Add(rect);
            FuzzAssert.Equal(cells.Count > count, grows, $"The region does not grow as its cells with {rect}");
            if (grows)
            {
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + width), Math.Max(bottom, y + height));
            }

            FuzzAssert.Equal(cells.Count, region.Area, $"The area of the region is not the one of its cells with {rect}");
            FuzzAssert.Equal(cells.Count == 0 ? default : new PhysicalRect(left, top, right - left, bottom - top), region.Bounds, "The bounds of the region are not the ones of its rectangles");
            FuzzAssert.False(region.Add(rect), $"The region grows twice with {rect}");

            // A band starts or ends at an edge of a rectangle
            FuzzAssert.True(region.BandCount < 2 * ((i / 4) + 1) && region.BandCount <= 2 * ContainerTimingGridSize, "The region has too many bands");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetContainerTimingRegionSeeds()
    {
        byte[][] inputs =
        [
            [0, 0, 4, 4],
            [0, 0, 4, 4, 2, 2, 4, 4],
            [0, 0, 4, 4, 8, 0, 4, 4, 4, 0, 4, 4],
            [0, 0, 4, 4, 0, 8, 4, 4, 0, 4, 4, 4],
            [4, 4, 4, 4, 0, 0, 16, 16, 2, 2, 2, 2],
            [0, 0, 0, 4, 1, 1, 1, 0],
            [0, 0, 31, 1, 0, 2, 31, 1, 0, 4, 31, 1, 3, 0, 2, 9],
        ];

        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ("container-timing-region-" + i.ToString(CultureInfo.InvariantCulture), inputs[i]);
        }
    }
}
