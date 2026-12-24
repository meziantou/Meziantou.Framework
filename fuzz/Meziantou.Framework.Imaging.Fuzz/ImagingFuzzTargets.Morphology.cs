using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// <see cref="ImageProcessingExtensions.Erode(Image, StructuringElement, ConvolutionEdgeMode, CancellationToken)"/> and
    /// <see cref="ImageProcessingExtensions.Dilate(Image, StructuringElement, ConvolutionEdgeMode, CancellationToken)"/>: a byte
    /// of flags (bit 0 dilates, bit 1 uses an ellipse), a byte of edge mode, a byte of horizontal radius and one of vertical
    /// radius (0 to 39, larger than the image too), a byte of width and one of height (1 to 24), then the bytes of the gray
    /// pixels, repeated when the input is shorter. Every pixel is the extremum of the pixels of the element around it.
    /// </summary>
    [FuzzTarget("imaging-morphology")]
    [FuzzSeedSource(nameof(GetMorphologySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void MorphologyTarget(byte flags, byte edgeModeIndex, byte radiusXByte, byte radiusYByte, byte widthByte, byte heightByte, ReadOnlySpan<byte> data)
    {
        var dilate = (flags & 1) != 0;
        var radiusX = radiusXByte % 40;
        var radiusY = radiusYByte % 40;
        var element = (flags & 2) != 0 ? StructuringElement.CreateEllipse(radiusX, radiusY) : StructuringElement.CreateRectangle(radiusX, radiusY);
        var edgeMode = FuzzReader.Pick(ThresholdEdgeModes, edgeModeIndex);
        var width = 1 + (widthByte % 24);
        var height = 1 + (heightByte % 24);
        using var image = Create<Gray8>(data, width, height);
        var source = ReadLuma(image, format: 0);
        if (dilate)
        {
            image.Dilate(element, edgeMode);
        }
        else
        {
            image.Erode(element, edgeMode);
        }

        var actual = ReadLuma(image, format: 0);
        var rows = new int[height + (2 * radiusY)];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = ConvolutionPlan.MapIndex(i - radiusY, height, edgeMode);
        }

        var columns = new int[width + (2 * radiusX)];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = ConvolutionPlan.MapIndex(i - radiusX, width, edgeMode);
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int expected = source[(y * width) + x];
                for (var dy = -radiusY; dy <= radiusY; dy++)
                {
                    var row = rows[y + dy + radiusY];
                    for (var dx = -radiusX; dx <= radiusX; dx++)
                    {
                        if (!element.Contains(dx, dy))
                            continue;

                        var column = columns[x + dx + radiusX];
                        int value = row < 0 || column < 0 ? 0 : source[(row * width) + column];
                        expected = dilate ? Math.Max(expected, value) : Math.Min(expected, value);
                    }
                }

                FuzzAssert.Equal(expected, (int)actual[(y * width) + x], $"The pixel ({x}, {y}) of a {width}x{height} image is not the extremum of its neighborhood ({flags & 3}, radii {radiusX} and {radiusY}, {edgeMode})");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMorphologySeeds()
    {
        // Flags, edge mode, radii, size, pixels: every edge mode, elements smaller and larger than the image
        yield return ("erode-rectangle", [0, 1, 1, 1, 7, 5, 10, 200, 30, 40, 5, 60]);
        yield return ("dilate-ellipse", [3, 0, 3, 2, 11, 9, 10, 200, 30, 40, 5, 60, 7]);
        yield return ("large-ellipse-clamp", [2, 1, 39, 39, 7, 7, 100, 20, 200, 50, 90]);
        yield return ("large-ellipse-mirror", [2, 0, 20, 9, 6, 4, 100, 20, 200, 50, 90]);
        yield return ("large-ellipse-wrap", [3, 2, 9, 20, 4, 6, 100, 20, 200, 50, 90]);
        yield return ("large-ellipse-zero", [2, 3, 30, 5, 7, 7, 100, 20, 200, 50, 90]);
        yield return ("tall-line", [0, 3, 0, 30, 0, 23, 100, 20, 200, 50, 90]);
        yield return ("one-pixel", [2, 0, 39, 39, 0, 0, 9]);
    }
}
