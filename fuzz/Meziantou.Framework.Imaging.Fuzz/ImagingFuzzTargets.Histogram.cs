using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// <see cref="ImageProcessingExtensions.Equalize(Image, HistogramEqualizationOptions?, CancellationToken)"/> in adaptive
    /// mode: a byte of columns of tiles and one of rows (1 to 16), a byte of clip limit (1 to 32.875, or no limit), a byte of
    /// flags (bit 0 remaps each channel, bit 1 shares the histograms of the frames), then an image (<see cref="CreateImage"/>).
    /// Tiles of few 16-bit or floating-point samples are mapped without a table of every level: the pixels are the ones that
    /// the tables give. Fully transparent pixels keep their alpha, like the others.
    /// </summary>
    [FuzzTarget("imaging-adaptive-equalization")]
    [FuzzSeedSource(nameof(GetAdaptiveEqualizationSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void AdaptiveEqualizationTarget(byte tilesXByte, byte tilesYByte, byte clipLimitByte, byte flags, ReadOnlySpan<byte> data)
    {
        var options = new HistogramEqualizationOptions
        {
            Mode = HistogramEqualizationMode.Adaptive,
            TileCountX = 1 + (tilesXByte % 16),
            TileCountY = 1 + (tilesYByte % 16),
            ClipLimit = clipLimitByte == 0 ? double.PositiveInfinity : 1 + (clipLimitByte / 8d),
            ColorMode = (flags & 1) == 0 ? HistogramColorMode.Luminance : HistogramColorMode.PerChannel,
            ShareHistogramAcrossFrames = (flags & 2) != 0,
        };
        using var image = CreateImage(ref data, maxSide: 32);
        using var expected = image.Clone();
        var before = Snapshot(image);
        try
        {
            image.Equalize(options);
        }
        catch (UnsupportedImageFeatureException ex)
        {
            FuzzAssert.Equal(before, Snapshot(image), $"A rejected equalization changed the image: {ex.Message}");
            return;
        }

        ToneCurveMapper.TestForceTables = true;
        try
        {
            expected.Equalize(options);
        }
        finally
        {
            ToneCurveMapper.TestForceTables = false;
        }

        FuzzAssert.Equal(Snapshot(expected), Snapshot(image), $"The mappings of the tiles differ from their tables ({image.PixelFormat}, {options.TileCountX}x{options.TileCountY} tiles, clip limit {options.ClipLimit})");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAdaptiveEqualizationSeeds()
    {
        // Options, format, size, frames, pixels: the cases of the unit tests, in every depth
        yield return ("gray16-clipped", [3, 2, 16, 0, 3, 31, 23, 0, 0x34, 0x12, 0x78, 0x56, 0xBC, 0x9A, 0x35, 0x12, 1, 0, 2]);
        yield return ("gray16-one-tile", [0, 0, 8, 0, 3, 15, 15, 0, 0x30, 0x75, 0x31, 0x75, 0x38, 0x75, 0x3A, 0x75]);
        yield return ("gray16-no-limit", [7, 7, 0, 0, 3, 7, 7, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);
        yield return ("rgba64-per-channel-shared", [4, 1, 20, 3, 4, 12, 9, 0x82, 1, 2, 3, 4, 5, 6, 0xFF, 0xFF, 7, 8, 9, 10, 11, 12, 0, 0]);
        yield return ("rgb48-luminance", [2, 5, 1, 0, 11, 20, 10, 1, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110]);
        yield return ("floats", [1, 1, 12, 0, 6, 5, 5, 0, 0, 0, 0x80, 0x3E, 0, 0, 0, 0x3F, 0, 0, 0xC0, 0x7F, 0, 0, 0x80, 0x3F]);
        yield return ("halves", [2, 2, 12, 1, 7, 9, 5, 0, 0, 0x38, 0, 0x34, 0, 0x3A, 0, 0x3C]);
        yield return ("gray8", [3, 2, 16, 0, 2, 31, 23, 0, 52, 55, 61, 79, 85]);
        yield return ("one-pixel", [7, 7, 16, 0, 3, 0, 0, 0, 5, 5]);
    }
}
