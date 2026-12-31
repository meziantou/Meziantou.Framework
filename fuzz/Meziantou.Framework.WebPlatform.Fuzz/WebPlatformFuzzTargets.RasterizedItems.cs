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

    /// <summary>
    /// Compares the alpha mask of a blurred shape with the alpha of the pixels the backend draws: the input is a shape and its
    /// transform, then the changes of the transform (its scales can be negative).
    /// </summary>
    [FuzzTarget("webplatform-blurred-shape-mask", MaxLength = RasterizedItemLength + 2)]
    [FuzzSeedSource(nameof(GetBlurredShapeSeeds))]
    public static void BlurredShapes(ReadOnlySpan<byte> input)
    {
        if (input.Length < RasterizedItemLength + 2)
            return;

        var data = input[..RasterizedItemLength].ToArray();
        data[13] = 0;
        var (items, transform) = CreateRasterizedItems(data, source: null);
        transform = transform.PreConcat(DisplayMatrix.Scale((sbyte)input[RasterizedItemLength] / 64d, (sbyte)input[RasterizedItemLength + 1] / 64d));
        const int Size = RasterizedItemsBitmapSize;
        var mask = new byte[Size * Size];
        mask.AsSpan().Fill(42);
        var isMask = BlurredShapeMask.TryRasterize(items[0], transform, Size, Size, RasterCullingBackend, mask);
        FuzzAssert.Equal(data[6] != 0 && transform.A != 0 && transform.D != 0, isMask, "A blurred shape is not an alpha mask, or another shape is one");
        if (!isMask)
            return;

        // The backend leaves out a part of a blur that is large for its bitmap: the bitmap extends beyond the mask by the reach of
        // the largest blur of the target
        const int Margin = 96;
        const int SurfaceSize = Size + (2 * Margin);
        using var surface = RasterCullingBackend.CreateSurface(SurfaceSize, SurfaceSize, RenderingSurfaceOptions.Default)!;
        surface.Draw(new DisplayList([SaveItem.Instance, new TransformItem(DisplayMatrix.Translation(Margin, Margin).PreConcat(transform)), items[0], RestoreItem.Instance], new PhysicalSize(SurfaceSize, SurfaceSize)));
        var pixels = new byte[Size * Size * 4];
        surface.ReadPixels(Margin, Margin, Size, Size, pixels);
        for (var i = 0; i < mask.Length; i++)
        {
            FuzzAssert.True(Math.Abs(mask[i] - pixels[(i * 4) + 3]) <= 1, $"The alpha of the pixel ({i % Size}, {i / Size}) is {mask[i]}, not {pixels[(i * 4) + 3]}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBlurredShapeSeeds()
    {
        // Each kind of shape, with a deviation below and above 2 pixels, then flipped, stretched and flattened
        for (byte kind = 0; kind < 4; kind++)
        {
            foreach (var deviation in (byte[])[0, 20, 64, 70, 100, 255])
            {
                yield return ($"shape-{kind}-{deviation}", [kind, 20, 20, 160, 120, 40, deviation, 255, 0, 0, 200, 0, 0, 0, 64, 64]);
            }

            yield return ($"shape-{kind}-flipped", [kind, 200, 20, 160, 120, 40, 64, 255, 0, 0, 200, 0, 0, 0, 0xC0, 32]);

            // Out of the mask, where the blur is only as wide as a pixel along y
            yield return ($"shape-{kind}-outside", [kind, 20, 20, 160, 135, 215, 155, 0, 122, 211, 155, 223, 11, 0, 0x90, 4]);
            yield return ($"shape-{kind}-flat", [kind, 20, 20, 160, 120, 40, 64, 255, 0, 0, 200, 0, 0, 0, 64, 0]);
        }
    }

    // The bytes of a shape: its kind, its rectangle (4), its radius, its blur, its color (4), its transform (2), its layer
    private const int RasterizedItemLength = 14;

    private static (DisplayItem[] Items, DisplayMatrix Transform) CreateRasterizedItems(byte[] data, Node? source)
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
        return (CreateLayer(data[13], item), new DisplayMatrix(1 + ((data[11] & 15) / 16d), 0, 0, 1, (sbyte)data[12] / 8d, data[11] >> 4));

        // Bits of the layer: the filter (2), the filter of the backdrop (2), the clip of the backdrop (2), the opacity (2). No layer when it is 0
        static DisplayItem[] CreateLayer(byte layer, DisplayItem item)
        {
            if (layer == 0)
                return [item];

            var clip = new PhysicalRect(0, 0, 8 * (((layer >> 4) & 3) + 1), 24);
            var clipRadius = (4d, 4d);
            return
            [
                new DrawRectItem(new PhysicalRect(0, 0, 24, 24), new DisplayPaint(new DisplayColor(1, 0.75f, 0, 1))),
                new SaveLayerItem(1 - ((layer >> 6) / 4d), BlendMode.Normal, CreateFilters(layer & 3))
                {
                    BackdropFilters = CreateFilters((layer >> 2) & 3),
                    BackdropClip = new RoundedRect(clip, new BorderRadii(clipRadius, clipRadius, clipRadius, clipRadius)),
                },
                item,
                RestoreItem.Instance,
            ];
        }

        static DisplayFilter[]? CreateFilters(int kind) => kind switch
        {
            0 => null,
            1 => [new BlurFilter(2, 2)],
            2 => [new ColorMatrixFilter([-1, 0, 0, 0, 1, 0, -1, 0, 0, 1, 0, 0, -1, 0, 1, 0, 0, 0, 1, 0])],
            _ => [new ColorMatrixFilter([0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0])],
        };
    }

    private static RasterizedItems CreateRasterizedItemsKey(byte[] data, Node? source)
    {
        var (items, transform) = CreateRasterizedItems(data, source);
        return new RasterizedItems(items, transform, (0, 0, RasterizedItemsBitmapSize, RasterizedItemsBitmapSize));
    }

    private static byte[] DrawRasterizedItems(byte[] data)
    {
        var (items, transform) = CreateRasterizedItems(data, source: null);
        using var surface = RasterCullingBackend.CreateSurface(RasterizedItemsBitmapSize, RasterizedItemsBitmapSize, RenderingSurfaceOptions.Default)!;
        surface.Draw(new DisplayList([SaveItem.Instance, new TransformItem(transform), .. items, RestoreItem.Instance], new PhysicalSize(RasterizedItemsBitmapSize, RasterizedItemsBitmapSize)));
        var pixels = new byte[RasterizedItemsBitmapSize * RasterizedItemsBitmapSize * 4];
        surface.ReadPixels(0, 0, RasterizedItemsBitmapSize, RasterizedItemsBitmapSize, pixels);
        return pixels;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRasterizedItemsSeeds()
    {
        // The same shape, then shapes with another kind, place, color, blur, transform or layer
        byte[] shape = [0, 20, 20, 160, 120, 40, 64, 255, 0, 0, 255, 0, 0, 0];
        yield return ("same", [.. shape, .. new byte[RasterizedItemLength]]);
        yield return ("same-path", [2, .. shape[1..], .. new byte[RasterizedItemLength]]);
        foreach (var index in (int[])[0, 1, 5, 6, 8, 11, 12, 13])
        {
            var changes = new byte[RasterizedItemLength];
            changes[index] = 1;
            yield return ("change-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. shape, .. changes]);
        }

        // A transparent shape in a layer: another filter of the layer, filter of its backdrop, clip of its backdrop or opacity
        byte[] layer = [0, 20, 20, 40, 40, 0, 0, 0, 0, 0, 0, 0, 0, 0b0001_1010];
        yield return ("same-layer", [.. layer, .. new byte[RasterizedItemLength]]);
        foreach (var bits in (byte[])[0b01, 0b0100, 0b01_0000, 0b0100_0000])
        {
            yield return ("change-layer-" + bits.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. layer, .. new byte[RasterizedItemLength - 1], bits]);
        }
    }
}
