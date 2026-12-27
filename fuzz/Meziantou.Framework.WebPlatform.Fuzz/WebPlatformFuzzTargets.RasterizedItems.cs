using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.PdfRendering;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    private const int RasterizedItemsBitmapSize = 32;

    /// <summary>
    /// Compares the keys of the images that a PDF document shares between its pages: the first bytes of the input are a blurred
    /// shape and its transform, the next ones the changes of a second shape. The keys of the same shapes are equal whatever
    /// the elements they come from, and the shapes whose keys are equal have the same pixels.
    /// </summary>
    [FuzzTarget("webplatform-rasterized-items", MaxLength = 2 * RasterizedItemLength)]
    [FuzzSeedSource(nameof(GetRasterizedItemsSeeds))]
    public static void RasterizedItems(ReadOnlySpan<byte> input)
    {
        if (input.Length < 2 * RasterizedItemLength)
            return;

        var first = input[..RasterizedItemLength].ToArray();
        var second = new byte[RasterizedItemLength];
        for (var i = 0; i < second.Length; i++)
        {
            second[i] = (byte)(first[i] ^ input[RasterizedItemLength + i]);
        }

        var document = HtmlDocumentParser.ParseDocument("<p>");
        var firstKey = CreateRasterizedItemsKey(first, source: null);
        var secondKey = CreateRasterizedItemsKey(second, source: null);
        FuzzAssert.True(firstKey.Equals(CreateRasterizedItemsKey(first, document.DocumentElement)), "The key depends on the element of the shape");
        FuzzAssert.Equal(firstKey.GetHashCode(), CreateRasterizedItemsKey(first, document.DocumentElement).GetHashCode(), "The hash code depends on the element of the shape");
        FuzzAssert.Equal(firstKey.Equals(secondKey), secondKey.Equals(firstKey), "The equality is not symmetric");
        if (firstKey.Equals(secondKey))
        {
            FuzzAssert.True(DrawRasterizedItems(first).AsSpan().SequenceEqual(DrawRasterizedItems(second)), "The shapes with the same key have different pixels");
        }
    }

    // The bytes of a shape: its kind, its rectangle (4), its radius, its blur, its color (4), its transform (2)
    private const int RasterizedItemLength = 13;

    private static (DisplayItem Item, DisplayMatrix Transform) CreateRasterizedItem(byte[] data, Node? source)
    {
        var rect = new PhysicalRect((sbyte)data[1] / 4d, (sbyte)data[2] / 4d, data[3] / 8d, data[4] / 8d);
        var paint = new DisplayPaint(new DisplayColor(data[7] / 255f, data[8] / 255f, data[9] / 255f, data[10] / 255f)) { BlurSigma = data[6] / 32d };
        var radius = (data[5] / 16d, data[5] / 16d);
        var rounded = new RoundedRect(rect, new BorderRadii(radius, radius, radius, radius));
        DisplayItem item = (data[0] % 4) switch
        {
            0 => new DrawRectItem(rect, paint) { Source = source, IsRepeated = source is not null },
            1 => new DrawRoundedRectItem(rounded, paint) { Source = source, IsAfterContent = source is not null },
            2 => new DrawPathItem(DisplayPath.FromRoundedRect(rounded), paint) { Source = source },
            _ => new DrawRingItem(new RoundedRect(new PhysicalRect(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4), rounded.Radii), rounded, paint) { Source = source, GeneratedContent = source is null ? null : "before" },
        };
        return (item, new DisplayMatrix(1 + ((data[11] & 15) / 16d), 0, 0, 1, (sbyte)data[12] / 8d, data[11] >> 4));
    }

    private static RasterizedItems CreateRasterizedItemsKey(byte[] data, Node? source)
    {
        var (item, transform) = CreateRasterizedItem(data, source);
        return new RasterizedItems([item], transform, (0, 0, RasterizedItemsBitmapSize, RasterizedItemsBitmapSize));
    }

    private static byte[] DrawRasterizedItems(byte[] data)
    {
        var (item, transform) = CreateRasterizedItem(data, source: null);
        using var surface = RasterCullingBackend.CreateSurface(RasterizedItemsBitmapSize, RasterizedItemsBitmapSize, RenderingSurfaceOptions.Default)!;
        surface.Draw(new DisplayList([SaveItem.Instance, new TransformItem(transform), item, RestoreItem.Instance], new PhysicalSize(RasterizedItemsBitmapSize, RasterizedItemsBitmapSize)));
        var pixels = new byte[RasterizedItemsBitmapSize * RasterizedItemsBitmapSize * 4];
        surface.ReadPixels(0, 0, RasterizedItemsBitmapSize, RasterizedItemsBitmapSize, pixels);
        return pixels;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRasterizedItemsSeeds()
    {
        // The same shape, then shapes with another kind, place, color, blur or transform
        byte[] shape = [0, 20, 20, 160, 120, 40, 64, 255, 0, 0, 255, 0, 0];
        yield return ("same", [.. shape, .. new byte[RasterizedItemLength]]);
        yield return ("same-path", [2, .. shape[1..], .. new byte[RasterizedItemLength]]);
        foreach (var index in (int[])[0, 1, 5, 6, 8, 11, 12])
        {
            var changes = new byte[RasterizedItemLength];
            changes[index] = 1;
            yield return ("change-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. shape, .. changes]);
        }
    }
}
