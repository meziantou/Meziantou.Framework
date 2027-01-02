using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The vectorized kernels must give exactly the results of their scalar references.
/// Inputs are seeded random data plus edge cases (lengths around the vector size, every bytes-per-pixel value, ties).
/// On hardware without vector support both paths are the scalar one and the tests are trivially true.
/// </summary>
public sealed class VectorizedKernelTests
{
    // VectorizedKernelFallbackTests runs this class again with instruction sets turned off: each setting must turn off what it
    // is meant to, otherwise that run silently tests the default paths a second time
    [Fact]
    public void InstructionSetsTurnedOffByTheEnvironmentAreOff()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic") is "0")
        {
            Assert.False(Vector128.IsHardwareAccelerated);
            Assert.False(Vector.IsHardwareAccelerated);
        }

        if (Environment.GetEnvironmentVariable("DOTNET_EnableAVX2") is "0")
        {
            Assert.False(Avx2.IsSupported);
            Assert.False(Fma.IsSupported);
            Assert.False(Vector256.IsHardwareAccelerated);
            Assert.False(Vector512.IsHardwareAccelerated);
        }

        if (Environment.GetEnvironmentVariable("DOTNET_EnableAVX512") is "0")
        {
            Assert.False(Vector512.IsHardwareAccelerated);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngFiltersMatchTheScalarReference(int bytesPerPixel)
    {
        var random = new Random(bytesPerPixel);
        int[] lengths = [0, 1, bytesPerPixel, 15, 16, 17, 31, 32, 33, 47, 63, 64, 65, 100, 255, 256, 271, 480, 495, 496, 1000, 4099];
        foreach (var length in lengths)
        {
            for (var round = 0; round < 8; round++)
            {
                var row = new byte[length];
                var previous = new byte[length];
                random.NextBytes(row);
                random.NextBytes(previous);
                if (round == 1)
                {
                    // Smooth data (small differences, many Paeth ties)
                    for (var i = 0; i < length; i++)
                    {
                        row[i] = (byte)(i / 7);
                        previous[i] = (byte)((i / 7) + (i % 3));
                    }
                }
                else if (round == 2)
                {
                    Array.Fill(row, (byte)255);
                    Array.Fill(previous, (byte)0);
                }
                else if (round == 3)
                {
                    Array.Clear(previous);
                }

                for (byte type = PngFilters.None; type <= PngFilters.Paeth; type++)
                {
                    var expected = new byte[length];
                    var actual = new byte[length];
                    PngFilters.FilterScalar(type, row, previous, bytesPerPixel, expected);
                    PngFilters.Filter(type, row, previous, bytesPerPixel, actual);
                    Assert.Equal(expected, actual);
                    Assert.Equal(PngFilters.GetAdaptiveCostScalar(expected), PngFilters.GetAdaptiveCost(actual));

                    // The filter is reversible: unfiltering gives the row back
                    PngFilters.Unfilter(type, actual, previous, bytesPerPixel);
                    Assert.Equal(row, actual);

                    // Any bytes are a valid filtered scanline: the reconstruction of the row itself (wrapping sums
                    // included) is the one of the scalar reference
                    var reconstructed = (byte[])row.Clone();
                    var reference = (byte[])row.Clone();
                    PngFilters.Unfilter(type, reconstructed, previous, bytesPerPixel);
                    PngFilters.UnfilterScalar(type, reference, previous, bytesPerPixel);
                    Assert.Equal(reference, reconstructed);
                }
            }
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void PngPaethUnfilterReconstructsEveryTriple(int bytesPerPixel)
    {
        // The pixels at odd indices have every (above, upper left) pair in the row above; the rows give every left byte to
        // each pair (one value per channel and row)
        var length = 2 * 256 * 256 * bytesPerPixel;
        var previous = new byte[length];
        for (var pair = 0; pair < 256 * 256; pair++)
        {
            for (var channel = 0; channel < bytesPerPixel; channel++)
            {
                previous[(((2 * pair) + 0) * bytesPerPixel) + channel] = (byte)(pair >> 8);
                previous[(((2 * pair) + 1) * bytesPerPixel) + channel] = (byte)pair;
            }
        }

        var expected = new byte[length];
        var filtered = new byte[length];
        for (var round = 0; round < (256 + bytesPerPixel - 1) / bytesPerPixel; round++)
        {
            for (var pair = 0; pair < 256 * 256; pair++)
            {
                for (var channel = 0; channel < bytesPerPixel; channel++)
                {
                    expected[(((2 * pair) + 0) * bytesPerPixel) + channel] = (byte)(pair + (round * bytesPerPixel) + channel);
                    expected[(((2 * pair) + 1) * bytesPerPixel) + channel] = (byte)(pair * 7);
                }
            }

            PngFilters.FilterScalar(PngFilters.Paeth, expected, previous, bytesPerPixel, filtered);
            PngFilters.Unfilter(PngFilters.Paeth, filtered, previous, bytesPerPixel);
            Assert.True(expected.AsSpan().SequenceEqual(filtered), $"The Paeth reconstruction differs from the row in round {round}.");
        }
    }

    [Fact]
    public void PngPaethVectorMatchesTheScalarPredictorForEveryTriple()
    {
        var count = Vector<byte>.Count;
        var upperLeft = new byte[count];
        for (var a = 0; a < 256; a++)
        {
            var left = new Vector<byte>((byte)a);
            for (var b = 0; b < 256; b++)
            {
                var above = new Vector<byte>((byte)b);
                for (var c0 = 0; c0 < 256; c0 += count)
                {
                    for (var lane = 0; lane < count; lane++)
                    {
                        upperLeft[lane] = (byte)(c0 + lane);
                    }

                    var c = new Vector<byte>(upperLeft);
                    var actual = PngFilters.PaethVector(left, above, c);
                    if (actual != PngFilters.PaethVectorWide(left, above, c))
                        Assert.Fail($"The Paeth predictors of the vector paths differ for a = {a}, b = {b}, c = {c0}..{c0 + count - 1}.");

                    for (var lane = 0; lane < count; lane++)
                    {
                        if (actual[lane] != PngFilters.PaethPredictor((byte)a, (byte)b, upperLeft[lane]))
                            Assert.Fail($"The vector Paeth predictor differs from the scalar one for a = {a}, b = {b}, c = {upperLeft[lane]}.");
                    }
                }
            }
        }
    }

    [Fact]
    public void PngAdaptiveCostMatchesTheScalarReferenceOnLongRows()
    {
        // Long rows of extreme values exercise the 16-bit partial sums and their flushes
        foreach (var value in new byte[] { 0x80, 0x7F, 0xFF, 0x01, 0x00 })
        {
            var data = new byte[(64 * 1024) + 13];
            Array.Fill(data, value);
            Assert.Equal(PngFilters.GetAdaptiveCostScalar(data), PngFilters.GetAdaptiveCost(data));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SampleExpansionsMatchTheScalarReferences()
    {
        var random = new Random(59);
        for (var width = 0; width <= 37; width++)
        {
            var scanline = new byte[width * 6];
            random.NextBytes(scanline);
            Check(PngSampleFormat.ExpandGrayAlpha8Scalar, PngSampleFormat.ExpandGrayAlpha8, scanline.AsSpan(0, width * 2).ToArray(), width, width * 4);

            // The transparent color of a tRNS chunk: one pixel in 3 has it, or a color that differs in one sample, or a
            // color beyond 8 bits
            var rgb = scanline.AsSpan(0, width * 3).ToArray();
            int[] key = [random.Next(256), random.Next(256), random.Next(256)];
            for (var x = 0; x < width; x++)
            {
                if (random.Next(3) == 0)
                {
                    rgb[3 * x] = (byte)key[0];
                    rgb[(3 * x) + 1] = (byte)key[1];
                    rgb[(3 * x) + 2] = (byte)(key[2] ^ (random.Next(4) == 0 ? 1 << random.Next(8) : 0));
                }
            }

            foreach (var (red, green, blue) in new[] { (key[0], key[1], key[2]), (key[0], key[1], key[2] + 256), (0, 0, 0) })
            {
                Check((s, w, d) => PngSampleFormat.ExpandRgb8WithKeyScalar(s, w, d, red, green, blue), (s, w, d) => PngSampleFormat.ExpandRgb8WithKey(s, w, d, red, green, blue), rgb, width, width * 4);
            }

            foreach (var bigEndian in new[] { false, true })
            {
                Check((s, w, d) => SixteenBitSamples.ExpandGrayAlphaScalar(s, w, d, bigEndian), (s, w, d) => SixteenBitSamples.ExpandGrayAlpha(s, w, d, bigEndian), scanline.AsSpan(0, width * 4).ToArray(), width, width * 8);
                Check((s, w, d) => SixteenBitSamples.ExpandRgbOpaqueScalar(s, w, d, bigEndian), (s, w, d) => SixteenBitSamples.ExpandRgbOpaque(s, w, d, bigEndian), scanline, width, width * 8);
            }

            // The two byte orders read the same samples from byte-swapped rows
            var swapped = new byte[scanline.Length];
            for (var i = 0; i + 1 < scanline.Length; i += 2)
            {
                swapped[i] = scanline[i + 1];
                swapped[i + 1] = scanline[i];
            }

            var bigEndianPixels = new byte[width * 8];
            var littleEndianPixels = new byte[width * 8];
            SixteenBitSamples.ExpandRgbOpaqueScalar(scanline, width, bigEndianPixels, bigEndian: true);
            SixteenBitSamples.ExpandRgbOpaqueScalar(swapped, width, littleEndianPixels, bigEndian: false);
            Assert.Equal(bigEndianPixels, littleEndianPixels);
            SixteenBitSamples.ExpandGrayAlphaScalar(scanline, width, bigEndianPixels, bigEndian: true);
            SixteenBitSamples.ExpandGrayAlphaScalar(swapped, width, littleEndianPixels, bigEndian: false);
            Assert.Equal(bigEndianPixels, littleEndianPixels);
        }

        static void Check(Expansion reference, Expansion expansion, byte[] scanline, int width, int length)
        {
            // The bytes after the row must not be written
            var expected = new byte[length + 9];
            var actual = new byte[length + 9];
            reference(scanline, width, expected);
            expansion(scanline, width, actual);
            Assert.Equal(expected, actual);
        }
    }

    private delegate void Expansion(ReadOnlySpan<byte> scanline, int width, Span<byte> destination);

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngIndexPackingMatchesTheScalarReference()
    {
        var random = new Random(61);
        foreach (var bitDepth in new[] { 1, 2, 4 })
        {
            foreach (var count in Enumerable.Range(0, 80).Append(1000).Append(4099))
            {
                // Random samples, often the largest one
                var indexes = new byte[count];
                for (var i = 0; i < count; i++)
                {
                    indexes[i] = random.Next(3) == 0 ? (byte)((1 << bitDepth) - 1) : (byte)random.Next(1 << bitDepth);
                }

                // The bytes after the scanline must not be written
                var length = ((count * bitDepth) + 7) / 8;
                var expected = new byte[length + 5];
                var actual = new byte[length + 5];
                Array.Fill(expected, (byte)0xA5);
                Array.Fill(actual, (byte)0xA5);
                PngEncodedLayout.PackScalar(indexes, bitDepth, expected);
                PngEncodedLayout.Pack(indexes, bitDepth, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngAdaptiveCostsOfEveryFilterMatchTheScalarReference()
    {
        var random = new Random(53);
        foreach (var bytesPerPixel in new[] { 1, 2, 3, 4, 6, 8 })
        {
            foreach (var length in new[] { 1, 2, 7, 15, 16, 17, 31, 32, 33, 40, 100, 1000, (300 * 32) + 5 })
            {
                if (length < bytesPerPixel)
                    continue;

                var row = new byte[length];
                var previous = new byte[length];
                for (var round = 0; round < 4; round++)
                {
                    random.NextBytes(row);
                    random.NextBytes(previous);
                    if (round == 1)
                    {
                        // Extremes: the largest magnitudes, and long rows whose partial sums are flushed
                        Array.Fill(row, (byte)0x80);
                        Array.Fill(previous, (byte)0);
                    }
                    else if (round == 2)
                    {
                        Array.Fill(row, (byte)0xFF);
                    }

                    var expected = new long[5];
                    var actual = new long[5];
                    PngFilters.GetAdaptiveCostsScalar(row, previous, bytesPerPixel, expected);
                    PngFilters.GetAdaptiveCosts(row, previous, bytesPerPixel, actual);
                    Assert.Equal(expected, actual);

                    // The Paeth bytes written with the costs are the ones of the filter (the bytes after the row untouched)
                    var expectedPaeth = new byte[length + 5];
                    var actualPaeth = new byte[length + 5];
                    PngFilters.FilterScalar(PngFilters.Paeth, row, previous, bytesPerPixel, expectedPaeth);
                    Array.Clear(actual);
                    PngFilters.GetAdaptiveCosts(row, previous, bytesPerPixel, actual, actualPaeth);
                    Assert.Equal(expected, actual);
                    Assert.Equal(expectedPaeth, actualPaeth);
                }
            }
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngIndexedKeysMatchTheScalarReference(PixelFormat pixelFormat)
    {
        var random = new Random(61);
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(pixelFormat);
        var scope = new AllocationScope(new ImageResourceLimits());
        foreach (var width in new[] { 1, 2, 3, 4, 5, 7, 8, 15, 16, 17, 31, 33, 64, 100, 1001 })
        {
            using var rows = new PngIndexedRows(scope, pixelFormat, width);
            var row = new byte[(width * bytesPerPixel) + 7];
            random.NextBytes(row);
            foreach (var (start, step) in new[] { (0, 1), (1, 1), (width / 3, 1), (0, 2), (1, 8) })
            {
                var count = start >= width ? 0 : ((width - start - 1) / step) + 1;
                var expected = new uint[count + 3];
                var actual = new uint[count + 3];
                Assert.Equal(rows.ReadKeysScalar(row, start, step, expected.AsSpan(0, count)), rows.ReadKeys(row, start, step, actual.AsSpan(0, count)));
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData(0, 8, false)]
    [InlineData(2, 8, false)]
    [InlineData(4, 8, false)]
    [InlineData(6, 8, false)]
    [InlineData(0, 8, true)]
    [InlineData(2, 8, true)]
    [InlineData(4, 8, true)]
    [InlineData(6, 8, true)]
    [InlineData(0, 16, true)]
    [InlineData(2, 16, true)]
    [InlineData(4, 16, true)]
    [InlineData(6, 16, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngOptimizedSamplesMatchTheScalarReference(byte colorType, byte bitDepth, bool isWide16)
    {
        var random = new Random(colorType + bitDepth);
        var layout = PngOptimizedLayout.Truecolor(colorType, bitDepth, isWide16);
        foreach (var width in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 15, 16, 17, 21, 31, 32, 33, 100 })
        {
            var row = new byte[width * layout.WideBytesPerPixel];
            random.NextBytes(row);
            foreach (var (start, step) in new[] { (0, 1), (1, 1), (width / 3, 1), (0, 2) })
            {
                var count = start >= width ? 0 : ((width - start - 1) / step) + 1;
                var length = layout.GetScanlineLength(count);
                // The bytes after the scanline must not be written
                var expected = new byte[length + 16];
                var actual = new byte[length + 16];
                Array.Fill(expected, (byte)0xCD);
                Array.Fill(actual, (byte)0xCD);
                var unpacked = new byte[count];
                layout.WriteSamplesScalar(row, start, step, count, mask: default, unpacked, expected.AsSpan(0, length));
                layout.WriteSamples(row, start, step, count, mask: default, unpacked, actual.AsSpan(0, length));
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void PngPackedSamplesOfASingleColorMatchTheScalarReference(byte bitDepth)
    {
        var layout = PngOptimizedLayout.Truecolor(colorType: 0, bitDepth, isWide16: false);
        for (var width = 1; width <= 40; width++)
        {
            for (var level = 0; level < 1 << bitDepth; level++)
            {
                var row = new byte[width * 4];
                Array.Fill(row, (byte)(level * 255 / ((1 << bitDepth) - 1)));
                var length = layout.GetScanlineLength(width);
                var expected = new byte[length + 4];
                var actual = new byte[length + 4];
                Array.Fill(expected, (byte)0xCD);
                Array.Fill(actual, (byte)0xCD);
                layout.WriteSamplesScalar(row, start: 0, step: 1, width, mask: default, new byte[width], expected.AsSpan(0, length));
                layout.WriteSamples(row, start: 0, step: 1, width, mask: default, new byte[width], actual.AsSpan(0, length));
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngRowContentMatchesTheScalarReference(int bytesPerPixel)
    {
        // The long row overflows the byte counters of the vectors when they are not added up in time
        var random = new Random(bytesPerPixel);
        foreach (var width in new[] { 1, 2, 5, 15, 16, 17, 33, 64, 100, 20_000 })
        {
            foreach (var range in new[] { 2, 20, 256 })
            {
                var row = new byte[width * bytesPerPixel];
                var previous = new byte[row.Length];
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] = (byte)random.Next(range);
                    previous[i] = (byte)random.Next(range);
                }

                Assert.Equal(PngRowContent.CountScalar(row, previous, bytesPerPixel, bytesPerPixel), PngRowContent.Count(row, previous, bytesPerPixel));
            }
        }

        var steps = new byte[20_000 * bytesPerPixel];
        for (var i = 0; i < steps.Length; i++)
        {
            steps[i] = (byte)(i / bytesPerPixel);
        }

        var above = new byte[steps.Length];
        Array.Fill(above, (byte)1);
        Assert.Equal(PngRowContent.CountScalar(steps, above, bytesPerPixel, bytesPerPixel), PngRowContent.Count(steps, above, bytesPerPixel));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngQuietPixelCountMatchesTheScalarReference()
    {
        var random = new Random(67);
        foreach (var width in new[] { 4, 5, 7, 8, 15, 16, 17, 31, 32, 33, 63, 64, 65, 100 })
        {
            for (var round = 0; round < 40; round++)
            {
                // Opaque gray pixels, with a pixel that is not quiet (or none) at a random column
                var pixels = new byte[width * 4];
                for (var x = 0; x < width; x++)
                {
                    var value = (byte)random.Next(256);
                    pixels.AsSpan(x * 4, 4).Fill(value);
                    pixels[(x * 4) + 3] = byte.MaxValue;
                }

                var column = random.Next(width + 1);
                if (column < width)
                {
                    pixels[(column * 4) + random.Next(4)] ^= (byte)(1 << random.Next(8));
                }

                foreach (var gray in new[] { false, true })
                {
                    Assert.Equal(PngLayoutAnalysis.CountQuietPixelsScalar(pixels, gray), PngLayoutAnalysis.CountQuietPixels(pixels, gray));
                }
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(64)]
    [InlineData(255)]
    [InlineData(256)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void GifNearestColorMatchesTheScalarReference(int colors)
    {
        var random = new Random(colors);
        using var quantizer = new PaletteQuantizer(new AllocationScope(new ImageResourceLimits()));
        quantizer.Begin(256);

        // Distinct random colors: an exact palette, sorted by key
        var keys = new HashSet<int>();
        while (keys.Count < colors)
        {
            keys.Add(random.Next(0, 1 << 24));
        }

        quantizer.Add([.. keys]);
        quantizer.BuildPalette(256);
        Assert.Equal(colors, quantizer.PaletteCount);
        for (var i = 0; i < 20_000; i++)
        {
            var (r, g, b) = (random.Next(256), random.Next(256), random.Next(256));
            Assert.Equal(quantizer.FindNearestScalar(r, g, b), quantizer.FindNearest(r, g, b));
        }

        // Palette colors themselves (distance 0)
        foreach (var key in quantizer.Palette)
        {
            Assert.Equal(quantizer.FindNearestScalar(key >> 16, (key >> 8) & 0xFF, key & 0xFF), quantizer.FindNearest(key >> 16, (key >> 8) & 0xFF, key & 0xFF));
        }
    }

    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(2, 0, true)]
    [InlineData(7, 0, true)]
    [InlineData(64, 0, true)]
    [InlineData(255, 0, true)]
    [InlineData(256, 0, true)]
    [InlineData(256, 0, false)]
    [InlineData(256, 3, true)]
    [InlineData(256, 3, false)]
    [InlineData(256, 6, true)]
    [InlineData(256, 6, false)]
    [InlineData(40, 7, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void GifColorMappingMatchesTheLinearSearch(int colors, int clusterBits, bool useVectors)
    {
        // clusterBits > 0 packs the palette into a small cube (many candidates per cell, ties, and cells that cannot hold
        // their candidates); clusterBits 7 with few colors gives every entry the same red sample
        var random = new Random(colors + clusterBits);
        using var quantizer = new PaletteQuantizer(new AllocationScope(new ImageResourceLimits())) { UseVectors = useVectors };
        quantizer.Begin(256);
        var keys = new HashSet<int>();
        while (keys.Count < colors)
        {
            keys.Add(clusterBits switch
            {
                0 => random.Next(0, 1 << 24),
                7 => (100 << 16) | random.Next(0, 1 << 16),
                _ => (random.Next(96, 96 + (1 << clusterBits)) << 16) | (random.Next(30, 30 + (1 << clusterBits)) << 8) | random.Next(200, 200 + (1 << clusterBits)),
            });
        }

        quantizer.Add([.. keys]);
        quantizer.BuildPalette(256);
        Assert.Equal(colors, quantizer.PaletteCount);
        for (var i = 0; i < 50_000; i++)
        {
            // Uniform colors, and colors around the palette (the previous result is the hint of the next search)
            var (r, g, b) = (random.Next(256), random.Next(256), random.Next(256));
            if (i % 2 == 1)
            {
                var near = quantizer.Palette[random.Next(colors)];
                r = Math.Clamp((near >> 16) + random.Next(-20, 21), 0, 255);
                g = Math.Clamp(((near >> 8) & 0xFF) + random.Next(-20, 21), 0, 255);
                b = Math.Clamp((near & 0xFF) + random.Next(-20, 21), 0, 255);
            }

            var expected = quantizer.FindNearestScalar(r, g, b);
            Assert.Equal(expected, quantizer.Map((r << 16) | (g << 8) | b));
            Assert.Equal(expected, quantizer.FindNearest(r, g, b, random.Next(colors)));
            Assert.Equal(expected, quantizer.FindNearestSorted(r, g, b, random.Next(colors)));

            // Mapped again: from the cache of the mapped colors
            Assert.Equal(expected, quantizer.Map((r << 16) | (g << 8) | b));
        }

        foreach (var key in quantizer.Palette.ToArray())
        {
            Assert.Equal(key, quantizer.Palette[quantizer.Map(key)]);
        }

        // White is the key an empty slot of the mapping cache reads as; a new palette empties the cache
        int[] mapped = [0xFF_FFFF, 0, 0x80_8080, 0x01_0203];
        for (var palette = 0; palette < 2; palette++)
        {
            foreach (var key in mapped)
            {
                var expected = quantizer.FindNearestScalar(key >> 16, (key >> 8) & 0xFF, key & 0xFF);
                Assert.Equal(expected, quantizer.Map(key));
                Assert.Equal(expected, quantizer.Map(key));
            }

            quantizer.Begin(256);
            quantizer.Add([.. keys.Take(Math.Max(1, colors / 2))]);
            quantizer.BuildPalette(256);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RowSwapsMatchASwapOfCopies()
    {
        var random = new Random(42);
        foreach (var forceScalar in new[] { false, true })
        {
            for (var length = 0; length <= 200; length++)
            {
                var first = new byte[length];
                var second = new byte[length];
                random.NextBytes(first);
                random.NextBytes(second);
                var expectedFirst = second.ToArray();
                var expectedSecond = first.ToArray();
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    ProcessingKernels.SwapRows(first, second);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                Assert.Equal(expectedFirst, first);
                Assert.Equal(expectedSecond, second);
            }
        }
    }

    [Fact]
    public void DeviceCmykConversionMatchesTheDoubleFormulasForEveryInkAndBlack()
    {
        // Every (ink, black) pair, the ink in the cyan, magenta and yellow positions, in rows whose lengths are not multiples of the vector width
        var inks = new byte[65536 * 4];
        var expected = new byte[65536 * 3];
        for (var i = 0; i < 65536; i++)
        {
            var ink = (byte)i;
            var black = (byte)(i >> 8);
            var other = (byte)(i * 7);
            var c = (i % 3) is 0 ? ink : other;
            var m = (i % 3) is 1 ? ink : other;
            var y = (i % 3) is 2 ? ink : other;
            inks[4 * i] = c;
            inks[(4 * i) + 1] = m;
            inks[(4 * i) + 2] = y;
            inks[(4 * i) + 3] = black;
            var color = new Cmyk(c / 255.0, m / 255.0, y / 255.0, black / 255.0).ToRgba32();
            expected[3 * i] = color.R;
            expected[(3 * i) + 1] = color.G;
            expected[(3 * i) + 2] = color.B;
        }

        foreach (var forceScalar in new[] { false, true })
        {
            foreach (var length in new[] { 0, 1, 15, 16, 17, 33, 65536 })
            {
                var actual = new byte[length * 3];
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    CmykColorConversion.DeviceCmyk8ToRgb24(inks.AsSpan(0, length * 4), actual);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                Assert.Equal(expected.AsSpan(0, length * 3).ToArray(), actual);
            }
        }
    }

    [Fact]
    public void GifSortKeysAreSortedByTheRadixPasses()
    {
        // Unique 23-bit keys, below and above the length from which the counting passes are used
        foreach (var length in new[] { 0, 1, 2, 255, 256, 257, 1000, 32768 })
        {
            var keys = new int[length];
            for (var i = 0; i < length; i++)
            {
                keys[i] = (int)(((uint)i * 2654435761u) >> 9) ^ (i & 1);
            }

            keys = [.. keys.Distinct()];
            var expected = keys.Order().ToArray();
            PaletteQuantizer.SortKeys(keys, new int[keys.Length], new int[PaletteQuantizer.SortKeysCountsLength]);
            Assert.Equal(expected, keys);
        }
    }

    [Fact]
    public void GifNearestColorTiesSelectTheLowestIndex()
    {
        using var quantizer = new PaletteQuantizer(new AllocationScope(new ImageResourceLimits()));
        quantizer.Begin(256);

        // A grid with step 2: (2i, 0, 0) for i in 0..31; odd red values are equidistant from two entries
        var keys = Enumerable.Range(0, 32).Select(i => (2 * i) << 16).ToArray();
        quantizer.Add(keys);
        quantizer.BuildPalette(256);
        for (var red = 0; red < 64; red++)
        {
            var expected = quantizer.FindNearestScalar(red, 0, 0);
            Assert.Equal(red / 2, expected);
            Assert.Equal(expected, quantizer.FindNearest(red, 0, 0));
            Assert.Equal(expected, quantizer.FindNearestSorted(red, 0, 0, hint: 31));
            Assert.Equal(expected, quantizer.Map(red << 16));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PaletteRefinementWithBoundsMatchesTheScalarReferenceOverPasses()
    {
        // The passes of a refinement: the items move with the bounds of the previous passes, then the entries move a little,
        // a lot or not at all, and sometimes one changes class. Few coordinate values give ties
        var random = new Random(43);
        using var quantizer = new PaletteQuantizer(new AllocationScope(new ImageResourceLimits()), translucent: true);
        var colors = new int[1 << 16];
        foreach (var entries in new[] { 2, 3, 16, 17, 64, 255, 256 })
        {
            for (var round = 0; round < 8; round++)
            {
                var range = round % 2 == 0 ? 256 : 4;
                var coordinates = new int[entries * 4];
                var entryTranslucent = new bool[entries];
                for (var entry = 0; entry < entries; entry++)
                {
                    for (var c = 0; c < 4; c++)
                    {
                        coordinates[(4 * entry) + c] = random.Next(range);
                    }

                    entryTranslucent[entry] = round >= 4 && random.Next(2) == 0;
                }

                var itemCount = random.Next(1, 2000);
                var items = new int[itemCount];
                var owners = new int[itemCount];
                for (var i = 0; i < itemCount; i++)
                {
                    items[i] = random.Next(1 << 16);
                    owners[i] = random.Next(entries);
                    colors[items[i]] = (random.Next(range) << 24) | (random.Next(range) << 16) | (random.Next(range) << 8) | random.Next(range);
                }

                var bounds = new PaletteQuantizer.RefinementBounds(new float[itemCount]);
                for (var pass = 0; pass < 6; pass++)
                {
                    var expected = owners.ToArray();
                    var expectedMoved = quantizer.AssignItemsScalar(entries, itemCount, items, colors, [], expected, coordinates, entryTranslucent);
                    var actual = owners.ToArray();
                    var actualMoved = quantizer.AssignItemsBounded(entries, itemCount, items, colors, [], actual, coordinates, entryTranslucent, ref bounds);
                    Assert.Equal(expected, actual);
                    Assert.Equal(expectedMoved, actualMoved);
                    owners = expected;

                    var previous = coordinates.ToArray();
                    var step = (pass % 3) switch
                    {
                        0 => 0,
                        1 => 2,
                        _ => 40,
                    };
                    for (var c = 0; c < coordinates.Length; c++)
                    {
                        coordinates[c] = Math.Clamp(coordinates[c] + random.Next(-step, step + 1), 0, 255);
                    }

                    var sameClasses = round < 4 || random.Next(3) != 0;
                    if (!sameClasses)
                    {
                        var flipped = random.Next(entries);
                        entryTranslucent[flipped] = !entryTranslucent[flipped];
                    }

                    bounds.Move(previous, coordinates, sameClasses);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PaletteRefinementAssignmentMatchesTheScalarReference()
    {
        // Items below 2^15 are opaque histogram buckets, the others translucent ones; the coordinates span every value or a
        // few (ties between entries and with the current entry), and the extremes (the largest distance). Every other round,
        // the opaque items and the entries have the alpha 255, as in a palette build (the alpha plane is then skipped)
        var random = new Random(41);
        using var quantizer = new PaletteQuantizer(new AllocationScope(new ImageResourceLimits()), translucent: true);
        var colors = new int[1 << 16];
        foreach (var entries in new[] { 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 32, 33, 64, 100, 255, 256 })
        {
            for (var round = 0; round < 12; round++)
            {
                var range = round % 3 switch
                {
                    0 => 256,
                    1 => 3,
                    _ => 2,
                };
                int Sample() => range == 2 ? random.Next(2) * 255 : random.Next(range);
                var coordinates = new int[entries * 4];
                var entryTranslucent = new bool[entries];
                for (var entry = 0; entry < entries; entry++)
                {
                    coordinates[4 * entry] = Sample();
                    coordinates[(4 * entry) + 1] = Sample();
                    coordinates[(4 * entry) + 2] = Sample();
                    coordinates[(4 * entry) + 3] = round % 2 == 0 ? 255 : Sample();
                    entryTranslucent[entry] = (round / 3) switch
                    {
                        0 => false,
                        1 => true,
                        _ => random.Next(2) == 0,
                    };
                }

                var itemCount = random.Next(1, 300);
                var items = new int[itemCount];
                var owners = new int[itemCount];
                for (var i = 0; i < itemCount; i++)
                {
                    items[i] = random.Next(1 << 16);
                    owners[i] = random.Next(entries);
                    colors[items[i]] = ((round % 2 == 0 && items[i] < (1 << 15) ? 255 : Sample()) << 24) | (Sample() << 16) | (Sample() << 8) | Sample();
                }

                var expected = owners.ToArray();
                var expectedMoved = quantizer.AssignItemsScalar(entries, itemCount, items, colors, [], expected, coordinates, entryTranslucent);
                var actual = owners.ToArray();
                var actualMoved = quantizer.AssignItemsVector(entries, itemCount, items, colors, [], actual, coordinates, entryTranslucent);
                Assert.Equal(expected, actual);
                Assert.Equal(expectedMoved, actualMoved);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PaletteTranslucentSearchMatchesTheScalarReference()
    {
        // Palettes of every size around the vector sizes, of opaque, translucent and transparent entries, and a palette of grays
        // two units apart (colors between two entries are at the same distance of both); colors of any alpha and the extremes
        var random = new Random(43);
        using var quantizer = new PaletteQuantizer(new AllocationScope(new ImageResourceLimits()), translucent: true);
        foreach (var entries in new[] { 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 100, 255, 256 })
        {
            for (var round = 0; round < 3; round++)
            {
                var keys = new HashSet<int>();
                for (var attempt = 0; keys.Count < entries && attempt < 10_000; attempt++)
                {
                    keys.Add(round switch
                    {
                        0 => PaletteQuantizer.GetKey(random.Next(256), random.Next(256), random.Next(256), random.Next(256)),
                        1 => 2 * keys.Count * 0x01_0101,
                        _ => PaletteQuantizer.GetKey(random.Next(2) * 255, random.Next(2) * 255, random.Next(2) * 255, random.Next(3) * 127),
                    });

                    if (round == 1 && keys.Count == 128)
                        break;
                }

                quantizer.SetPalette([.. keys]);
                for (var i = 0; i < 2000; i++)
                {
                    var key = (i % 4) switch
                    {
                        0 => PaletteQuantizer.GetKey(random.Next(256), random.Next(256), random.Next(256), random.Next(256)),
                        1 => PaletteQuantizer.GetKey(random.Next(2) * 255, random.Next(2) * 255, random.Next(2) * 255, random.Next(2) * 255),
                        2 => ((2 * random.Next(128)) + 1) * 0x01_0101,
                        _ => quantizer.Palette[random.Next(quantizer.PaletteCount)],
                    };

                    var alpha = PaletteQuantizer.GetAlpha(key);
                    var (red, green, blue) = key == PaletteQuantizer.TransparentKey ? (0, 0, 0) : (((key >> 16) & 0xFF) * alpha, ((key >> 8) & 0xFF) * alpha, (key & 0xFF) * alpha);
                    var expected = quantizer.FindNearestPremultipliedScalar(red, green, blue, alpha * 255);
                    Assert.Equal(expected, quantizer.FindNearestPremultipliedVector(red, green, blue, alpha * 255));
                    Assert.Equal(expected, quantizer.FindNearestPremultipliedSorted(red, green, blue, alpha * 255));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PaletteColorKeysMatchTheScalarReference()
    {
        // Every alpha (0 and 255 included) with random colors, at every length around the vector sizes
        var random = new Random(47);
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 32, 33, 100, 256, 257 })
        {
            var rgba = new byte[4 * length];
            for (var round = 0; round < 8; round++)
            {
                random.NextBytes(rgba);
                for (var x = 0; x < length; x++)
                {
                    rgba[(4 * x) + 3] = (round % 4) switch
                    {
                        0 => rgba[(4 * x) + 3],
                        1 => (byte)(random.Next(3) * 127),
                        2 => (byte)(random.Next(2) * 255),
                        _ => (byte)((x + round) % 256),
                    };
                }

                var expected = new int[length + 1];
                var actual = new int[length + 1];
                FrameQuantization.GetKeysScalar(rgba, expected);
                FrameQuantization.GetKeys(rgba, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void GifEncoderKeysAndCanvasPixelsMatchTheScalarReferences()
    {
        // Every alpha around the thresholds, transparent and opaque frame pixels equal or not to the canvas (one byte differs),
        // and keys converted back to canvas pixels, at every length around the vector size
        var random = new Random(53);
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 100, 257 })
        {
            var rgba = new byte[4 * length];
            var canvas = new byte[4 * length];
            for (var round = 0; round < 8; round++)
            {
                random.NextBytes(rgba);
                foreach (var threshold in new[] { 0, 1, 128, 254, 255 })
                {
                    var expected = new int[length + 1];
                    var actual = new int[length + 1];
                    GifEncoderCodec.GetThresholdKeysScalar(rgba, expected, threshold);
                    GifEncoderCodec.GetThresholdKeys(rgba, actual, threshold);
                    Assert.Equal(expected, actual);

                    var expectedPixels = new byte[(4 * length) + 4];
                    var actualPixels = new byte[(4 * length) + 4];
                    GifEncoderCodec.ToCanonicalScalar(expected.AsSpan(0, length), expectedPixels);
                    GifEncoderCodec.ToCanonical(expected.AsSpan(0, length), actualPixels);
                    Assert.Equal(expectedPixels, actualPixels);
                }

                // The frame pixels of a canvas: transparent black or opaque
                for (var x = 0; x < length; x++)
                {
                    if (random.Next(3) == 0)
                    {
                        rgba.AsSpan(4 * x, 4).Clear();
                    }
                    else
                    {
                        rgba[(4 * x) + 3] = byte.MaxValue;
                    }

                    rgba.AsSpan(4 * x, 4).CopyTo(canvas.AsSpan(4 * x));
                    if (random.Next(2) == 0)
                    {
                        canvas[(4 * x) + random.Next(4)] ^= (byte)(1 << random.Next(8));
                    }
                }

                foreach (var keepUnchanged in new[] { false, true })
                {
                    var expected = new int[length + 1];
                    var actual = new int[length + 1];
                    var expectedKept = GifEncoderCodec.GetRegionKeysScalar(rgba, canvas, expected, keepUnchanged);
                    var actualKept = GifEncoderCodec.GetRegionKeys(rgba, canvas, actual, keepUnchanged);
                    Assert.Equal(expected, actual);
                    Assert.Equal(expectedKept, actualKept);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void GifInvalidIndexSearchMatchesTheScalarReference()
    {
        var random = new Random(31);
        foreach (var length in new[] { 0, 1, 15, 16, 17, 31, 32, 33, 64, 100, 257 })
        {
            foreach (var entries in new[] { 1, 2, 16, 100, 128, 255, 256 })
            {
                foreach (var transparent in new[] { -1, 0, entries - 1, entries, 200, 255 })
                {
                    var indices = new byte[length];
                    for (var round = 0; round < 8; round++)
                    {
                        // Valid indices, with zero, one or several invalid ones (the transparent index included)
                        for (var i = 0; i < length; i++)
                        {
                            indices[i] = (byte)random.Next(entries);
                        }

                        for (var k = 0; k < round % 3 && length > 0; k++)
                        {
                            indices[random.Next(length)] = (byte)random.Next(256);
                        }

                        if (length > 0 && transparent >= 0 && round == 7)
                        {
                            indices[random.Next(length)] = (byte)transparent;
                        }

                        Assert.Equal(GifDecoder.FindInvalidIndexScalar(indices, entries, transparent), GifDecoder.FindInvalidIndex(indices, entries, transparent));
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void AnimationOverRowsMatchTheScalarReference()
    {
        var random = new Random(37);
        foreach (var pixels in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 16, 33, 100 })
        {
            for (var round = 0; round < 64; round++)
            {
                // Runs of opaque, transparent and translucent pixels over canvases of every kind
                var source = new byte[pixels * 4];
                var canvas = new byte[pixels * 4];
                random.NextBytes(source);
                random.NextBytes(canvas);
                var run = 1 + random.Next(8);
                for (var i = 0; i < pixels; i++)
                {
                    var mode = ((i / run) + round) % 4;
                    source[(i * 4) + 3] = mode switch
                    {
                        0 => 0,
                        1 => byte.MaxValue,
                        2 => (byte)random.Next(256),
                        _ => (byte)(random.Next(2) * 255),
                    };

                    canvas[(i * 4) + 3] = (round % 3) switch
                    {
                        0 => 0,
                        1 => byte.MaxValue,
                        _ => canvas[(i * 4) + 3],
                    };
                }

                var expected = canvas.ToArray();
                var actual = canvas.ToArray();
                AnimationCompositor.BlendOverRow8Scalar(source, expected);
                AnimationCompositor.BlendOverRow8(source, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PackedGrayRowsMatchTheScalarReference()
    {
        var random = new Random(61);
        foreach (var bits in new[] { 1, 2, 4 })
        {
            foreach (var width in new[] { 1, 2, 3, 4, 7, 8, 9, 15, 16, 17, 31, 33, 100, 2049 })
            {
                var packed = new byte[((width * bits) + 7) / 8];
                for (var round = 0; round < 4; round++)
                {
                    random.NextBytes(packed);
                    foreach (var invert in new[] { false, true })
                    {
                        // The bytes after the row must not be written
                        var expected = new byte[width + 9];
                        var actual = new byte[width + 9];
                        PackedGraySamples.ExpandScalar(packed, bits, width, invert, expected);
                        PackedGraySamples.Expand(packed, bits, width, invert, actual);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }

        // Every byte value, in both orders
        var values = new byte[256];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = (byte)i;
        }

        foreach (var bits in new[] { 1, 2, 4 })
        {
            foreach (var invert in new[] { false, true })
            {
                var width = values.Length * 8 / bits;
                var expected = new byte[width];
                var actual = new byte[width];
                PackedGraySamples.ExpandScalar(values, bits, width, invert, expected);
                PackedGraySamples.Expand(values, bits, width, invert, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void IndexedRowsMatchTheScalarReferences()
    {
        var random = new Random(43);
        var palette = new uint[256];
        for (var i = 0; i < palette.Length; i++)
        {
            palette[i] = (uint)random.Next() ^ ((uint)random.Next() << 16);
        }

        foreach (var bits in new[] { 1, 2, 4, 8 })
        {
            foreach (var width in new[] { 1, 2, 3, 7, 8, 9, 15, 16, 17, 31, 33, 100 })
            {
                var packed = new byte[((width * bits) + 7) / 8];
                for (var round = 0; round < 8; round++)
                {
                    random.NextBytes(packed);
                    foreach (var rgba in new[] { false, true })
                    {
                        var bytesPerPixel = rgba ? 4 : 3;

                        // The bytes after the row must not be written
                        var expected = new byte[(width * bytesPerPixel) + 5];
                        var actual = new byte[(width * bytesPerPixel) + 5];
                        IndexedPixels.ExpandScalar(packed, bits, width, palette, expected, rgba);
                        IndexedPixels.Expand(packed, bits, width, palette, actual, rgba);
                        Assert.Equal(expected, actual);
                    }

                    foreach (var entries in new[] { 1, 2, 3, 15, 16, 100, 255, 256 })
                    {
                        var expectedColumn = -1;
                        for (var x = 0; x < width; x++)
                        {
                            if (IndexedPixels.ReadIndex(packed, x, bits) >= entries)
                            {
                                expectedColumn = x;
                                break;
                            }
                        }

                        Assert.Equal(expectedColumn, IndexedPixels.FindIndexOutside(packed, bits, width, entries));
                        if (bits == 8)
                        {
                            Assert.Equal(IndexedPixels.FindAtLeastScalar(packed, entries), IndexedPixels.FindAtLeast(packed, entries));
                        }
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void BgrxToRgbMatchesTheScalarReference()
    {
        var random = new Random(47);
        for (var pixels = 0; pixels <= 40; pixels++)
        {
            var source = new byte[pixels * 4];
            random.NextBytes(source);

            // The bytes after the row must not be written
            var expected = new byte[(pixels * 3) + 7];
            var actual = new byte[(pixels * 3) + 7];
            PackedPixels.Bgrx32ToRgb24Scalar(source, expected);
            PackedPixels.Bgrx32ToRgb24(source, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TiffPlaneInterleavingMatchesTheScalarReference()
    {
        var random = new Random(6924);
        foreach (var samplesPerPixel in new[] { 1, 2, 3, 4, 5 })
        {
            foreach (var bytesPerSample in new[] { 1, 2, 3, 4 })
            {
                foreach (var pixels in new[] { 0, 1, 3, 4, 7, 8, 15, 16, 17, 31, 32, 33, 100 })
                {
                    // The bytes after the row must not change
                    var expected = new byte[(pixels * samplesPerPixel * bytesPerSample) + 7];
                    random.NextBytes(expected);
                    var actual = expected.ToArray();
                    var length = expected.Length - 7;
                    for (var plane = 0; plane < samplesPerPixel; plane++)
                    {
                        var samples = new byte[pixels * bytesPerSample];
                        random.NextBytes(samples);
                        TiffPlaneInterleaver.InterleaveScalar(samples, expected.AsSpan(0, length), plane, samplesPerPixel, bytesPerSample);
                        TiffPlaneInterleaver.Interleave(samples, actual.AsSpan(0, length), plane, samplesPerPixel, bytesPerSample);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    [Fact]
    public void TiffYCbCrConversionMatchesTheScalarReferenceExhaustively()
    {
        // Every color once: a block of 256 rows of 256 pixels for each Cb value, one data unit per pixel
        var converter = TiffYCbCrConverter.Create(coefficients: null, reference: null, 1, 1)!;
        var units = new byte[256 * 256 * 3];
        var expected = new byte[units.Length];
        var actual = new byte[units.Length];
        for (var blue = 0; blue < 256; blue++)
        {
            for (var i = 0; i < 256 * 256; i++)
            {
                units[i * 3] = (byte)i;
                units[(i * 3) + 1] = (byte)blue;
                units[(i * 3) + 2] = (byte)(i >> 8);
            }

            converter.ConvertScalar(units, expected, 256, 256);
            converter.Convert(units, actual, 256, 256);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Cb {blue}");
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TiffYCbCrConversionMatchesTheScalarReferenceForEverySubsampling()
    {
        var random = new Random(6923);
        foreach (var horizontal in new[] { 1, 2, 4 })
        {
            foreach (var vertical in new[] { 1, 2, 4 })
            {
                foreach (var width in new[] { 1, 15, 16, 17, 31, 32, 47, 63, 64, 65, 130, 511, 512, 513, 1027 })
                {
                    foreach (var rowCount in new[] { 1, 3, 8 })
                    {
                        // The defaults, then other coefficients, which only the scalar code converts
                        foreach (var coefficients in new[] { null, new double[] { 0.2126, 0.7152, 0.0722 } })
                        {
                            var converter = TiffYCbCrConverter.Create(coefficients, reference: null, horizontal, vertical)!;
                            var units = new byte[converter.GetStoredLength(width, rowCount)];
                            random.NextBytes(units);
                            var expected = new byte[width * rowCount * 3];
                            var actual = new byte[width * rowCount * 3];
                            converter.ConvertScalar(units, expected, width, rowCount);
                            converter.Convert(units, actual, width, rowCount);
                            Assert.Equal(expected, actual);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TiffSixteenBitDifferencingMatchesTheScalarReference()
    {
        var random = new Random(41);
        foreach (var samplesPerPixel in new[] { 1, 2, 3, 4, 5 })
        {
            foreach (var pixels in new[] { 1, 2, 3, 5, 8, 9, 16, 17, 33, 100 })
            {
                foreach (var bigEndian in new[] { false, true })
                {
                    var line = new byte[pixels * samplesPerPixel * 2];
                    for (var round = 0; round < 4; round++)
                    {
                        // Random differences, and extremes whose sums wrap around
                        random.NextBytes(line);
                        if (round == 1)
                        {
                            line.AsSpan().Fill(0xFF);
                        }
                        else if (round == 2)
                        {
                            for (var i = 0; i < line.Length; i++)
                            {
                                line[i] = (i & 2) == 0 ? (byte)0xFF : (byte)0x80;
                            }
                        }

                        var expected = line.ToArray();
                        var actual = line.ToArray();
                        TiffBlockReader.UndoDifferencing16Scalar(expected, samplesPerPixel, bigEndian);
                        TiffBlockReader.UndoDifferencing16(actual, samplesPerPixel, bigEndian);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TiffEncoderDifferencingMatchesTheScalarReference()
    {
        var random = new Random(4134);
        foreach (var samplesPerPixel in new[] { 1, 2, 3, 4, 5, 8, 9 })
        {
            foreach (var pixels in new[] { 1, 2, 3, 5, 8, 9, 16, 17, 33, 100 })
            {
                foreach (var bigEndian in new[] { false, true })
                {
                    for (var round = 0; round < 3; round++)
                    {
                        // Random samples, and extremes whose differences wrap around
                        var line = new byte[pixels * samplesPerPixel * 2];
                        random.NextBytes(line);
                        if (round == 1)
                        {
                            for (var i = 0; i < line.Length; i++)
                            {
                                line[i] = (i & 2) == 0 ? (byte)0xFF : (byte)0x01;
                            }
                        }

                        var expected = line.ToArray();
                        var actual = line.ToArray();
                        TiffDocumentWriter.ApplyDifferencing16Scalar(expected, samplesPerPixel, bigEndian);
                        TiffDocumentWriter.ApplyDifferencing16(actual, samplesPerPixel, bigEndian);
                        Assert.Equal(expected, actual);

                        // The differences undone are the samples
                        TiffBlockReader.UndoDifferencing16(actual, samplesPerPixel, bigEndian);
                        Assert.Equal(line, actual);
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RunLengthSearchesMatchTheScalarReferences()
    {
        var random = new Random(4130);
        for (var length = 0; length <= 120; length++)
        {
            for (var round = 0; round < 12; round++)
            {
                // Element runs of every length, with elements that share all but one byte
                var elementSize = round % 3 == 0 ? 1 : round % 3 == 1 ? 3 : 4;
                var values = CreateRunLengthRow(random, (length + elementSize - 1) / elementSize, elementSize, longRuns: round >= 6)[..length];
                Assert.Equal(RunLengthSearch.IndexOfPairScalar(values), RunLengthSearch.IndexOfPair(values));
                Assert.Equal(RunLengthSearch.IndexOfTripleScalar(values), RunLengthSearch.IndexOfTriple(values));
                Assert.Equal(RunLengthSearch.IndexOfPairAtDistance2Scalar(values), RunLengthSearch.IndexOfPairAtDistance2(values));
                Assert.Equal(RunLengthSearch.IndexOfPair24Scalar(values.AsSpan(0, length / 3 * 3)), RunLengthSearch.IndexOfPair24(values.AsSpan(0, length / 3 * 3)));
                var words = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(values.AsSpan(0, length / 4 * 4)));
                Assert.Equal(RunLengthSearch.IndexOfPairScalar(words), RunLengthSearch.IndexOfPair(words));
                if (length > 0)
                {
                    var maximum = random.Next(1, length + 2);
                    var expectedRun = 1;
                    while (expectedRun < Math.Min(length, maximum) && values[expectedRun] == values[0])
                    {
                        expectedRun++;
                    }

                    Assert.Equal(expectedRun, RunLengthSearch.CountRun<byte>(values, maximum));
                }
            }
        }
    }

    [Fact]
    public void RunLengthEncodersMatchTheScalarReferences()
    {
        var random = new Random(4131);
        var scope = AllocationScope.Create(configuration: null);
        foreach (var width in Enumerable.Range(0, 70).Concat([127, 128, 129, 254, 255, 256, 257, 300, 513, 1000]))
        {
            for (var round = 0; round < 6; round++)
            {
                var longRuns = round >= 3;
                foreach (var bytesPerPixel in new[] { 1, 3, 4 })
                {
                    var stored = CreateRunLengthRow(random, width, bytesPerPixel, longRuns);
                    var expected = new byte[stored.Length + (((width + 127) / 128) * 2)];
                    var actual = new byte[expected.Length];
                    Assert.Equal(TgaRunLengthEncoder.EncodeRowScalar(stored, bytesPerPixel, expected), TgaRunLengthEncoder.EncodeRow(stored, bytesPerPixel, actual));
                    Assert.Equal(expected, actual);
                }

                foreach (var fourBit in new[] { false, true })
                {
                    var indexes = CreateRunLengthRow(random, width, 1, longRuns);
                    if (fourBit)
                    {
                        for (var i = 0; i < indexes.Length; i++)
                        {
                            indexes[i] &= 15;
                        }
                    }

                    var expected = new byte[BmpRunLengthEncoder.GetMaxEncodedRowLength(width)];
                    var actual = new byte[expected.Length];
                    Assert.Equal(BmpRunLengthEncoder.EncodeRowScalar(indexes, fourBit, expected), BmpRunLengthEncoder.EncodeRow(indexes, fourBit, actual));
                    Assert.Equal(expected, actual);
                }

                var bytes = CreateRunLengthRow(random, width, 1, longRuns);
                foreach (var capacity in new[] { width + (width / 127) + 2, width / 2, width / 4 })
                {
                    // A destination that is too short gives -1 at the same packet
                    var expected = new byte[capacity];
                    var actual = new byte[capacity];
                    Assert.Equal(ExrRle.EncodeScalar(bytes, expected), ExrRle.Encode(bytes, actual));
                    Assert.Equal(expected, actual);
                }

                using var expectedOutput = new ImageOutputBuffer(scope);
                using var actualOutput = new ImageOutputBuffer(scope);
                TiffPackBits.EncodeRowScalar(bytes, expectedOutput);
                TiffPackBits.EncodeRow(bytes, actualOutput);
                Assert.Equal(expectedOutput.WrittenMemory.ToArray(), actualOutput.WrittenMemory.ToArray());
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void IndexPackingMatchesTheScalarReferences()
    {
        var random = new Random(4132);
        for (var width = 0; width <= 100; width++)
        {
            for (var round = 0; round < 6; round++)
            {
                // Zeros and other bytes, indexes of 4 bits and any byte (the scalar loop keeps the low half of an even one)
                var values = new byte[width];
                random.NextBytes(values);
                for (var i = 0; i < width; i++)
                {
                    values[i] = round switch
                    {
                        0 => random.Next(2) == 0 ? (byte)0 : byte.MaxValue,
                        1 => (byte)(values[i] & 15),
                        2 => random.Next(4) == 0 ? (byte)0 : values[i],
                        _ => values[i],
                    };
                }

                // The bytes after the packed row must not be written
                foreach (var setWhenZero in new[] { false, true })
                {
                    var expected = Enumerable.Repeat((byte)0xA5, ((width + 7) / 8) + 3).ToArray();
                    var actual = (byte[])expected.Clone();
                    IndexPacking.PackBitsScalar(values, setWhenZero, expected);
                    IndexPacking.PackBits(values, setWhenZero, actual);
                    Assert.Equal(expected, actual);
                }

                var expectedNibbles = Enumerable.Repeat((byte)0xA5, ((width + 1) / 2) + 3).ToArray();
                var actualNibbles = (byte[])expectedNibbles.Clone();
                IndexPacking.PackNibblesScalar(values, expectedNibbles);
                IndexPacking.PackNibbles(values, actualNibbles);
                Assert.Equal(expectedNibbles, actualNibbles);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SixteenBitColorsMatchTheScalarReference()
    {
        var random = new Random(4133);

        // Every 16-bit value, then random rows of every width up to 40
        var every = new byte[65536 * 2];
        for (var value = 0; value < 65536; value++)
        {
            every[2 * value] = (byte)value;
            every[(2 * value) + 1] = (byte)(value >> 8);
        }

        var rows = Enumerable.Range(0, 41).Select(width =>
        {
            var row = new byte[width * 2];
            random.NextBytes(row);
            return row;
        }).Append(every);
        foreach (var row in rows)
        {
            var width = row.Length / 2;
            foreach (var (sixBitGreen, alpha) in new[] { (false, false), (false, true), (true, false) })
            {
                // The bytes after the row must not be written
                var bytesPerPixel = alpha ? 4 : 3;
                var expected = Enumerable.Repeat((byte)0xA5, (width * bytesPerPixel) + 5).ToArray();
                var actual = (byte[])expected.Clone();
                SixteenBitColors.ExpandScalar(row, width, sixBitGreen, alpha, expected);
                SixteenBitColors.Expand(row, width, sixBitGreen, alpha, actual.AsSpan(0, width * bytesPerPixel));
                Assert.Equal(expected, actual);
            }
        }

        // The expansions of the TGA decoder
        var pixel = new byte[3];
        for (var value = 0; value < 32; value++)
        {
            SixteenBitColors.ExpandScalar([(byte)value, 0], 1, sixBitGreen: false, alpha: false, pixel);
            Assert.Equal(TgaSamples.Expand5(value), pixel[2]);
        }
    }

    /// <summary>
    /// Creates elements in runs: short runs of 1 to 3 equal elements, or runs of up to 300 elements, drawn from 4 elements of
    /// which 3 differ by one byte only.
    /// </summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] CreateRunLengthRow(Random random, int elements, int elementSize, bool longRuns)
    {
        var palette = new byte[4][];
        palette[0] = new byte[elementSize];
        random.NextBytes(palette[0]);
        for (var i = 1; i < 3; i++)
        {
            palette[i] = (byte[])palette[0].Clone();
            palette[i][random.Next(elementSize)] ^= (byte)random.Next(1, 256);
        }

        palette[3] = new byte[elementSize];
        random.NextBytes(palette[3]);
        var row = new byte[elements * elementSize];
        for (var position = 0; position < elements;)
        {
            var element = palette[random.Next(4)];
            var run = longRuns && random.Next(6) == 0 ? random.Next(1, 300) : random.Next(1, 4);
            for (var i = 0; i < run && position < elements; i++, position++)
            {
                element.CopyTo(row, position * elementSize);
            }
        }

        return row;
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ExrPredictorMatchesTheScalarReference()
    {
        var random = new Random(4127);
        var lengths = Enumerable.Range(0, 100).Concat([255, 256, 257, 1023, 4096, 4099, 65537]);
        foreach (var length in lengths)
        {
            for (var round = 0; round < 3; round++)
            {
                // Random bytes, and runs of extremes whose sums wrap around
                var data = new byte[length];
                random.NextBytes(data);
                if (round == 1)
                {
                    data.AsSpan().Fill(0xFF);
                }
                else if (round == 2)
                {
                    for (var i = 0; i < data.Length; i++)
                    {
                        data[i] = (i & 4) == 0 ? (byte)0xFF : (byte)0x00;
                    }
                }

                var expectedEncoded = new byte[length];
                var actualEncoded = new byte[length];
                ExrPredictor.EncodeScalar(data, expectedEncoded);
                ExrPredictor.Encode(data, actualEncoded);
                Assert.Equal(expectedEncoded, actualEncoded);

                var expectedSource = (byte[])data.Clone();
                var actualSource = (byte[])data.Clone();
                var expectedDecoded = new byte[length];
                var actualDecoded = new byte[length];
                ExrPredictor.DecodeScalar(expectedSource, expectedDecoded);
                ExrPredictor.Decode(actualSource, actualDecoded);
                Assert.Equal(expectedDecoded, actualDecoded);

                ExrPredictor.Decode(actualEncoded, actualDecoded);
                Assert.Equal(data, actualDecoded);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ExrLineKernelsMatchTheScalarReference()
    {
        var random = new Random(4128);
        for (var count = 0; count <= 70; count++)
        {
            for (var round = 0; round < 8; round++)
            {
                // Every kind of half: random bits (infinities and values that are not numbers included), subnormals, ones,
                // zeros of both signs; alpha random, 0, -0, 1 or a mix
                var red = CreateHalves(random, count, round);
                var green = CreateHalves(random, count, round + 1);
                var blue = CreateHalves(random, count, round + 2);
                var alpha = round switch
                {
                    0 => CreateHalves(random, count, 7),
                    1 => Enumerable.Repeat((ushort)0x3C00, count).ToArray(),
                    2 => Enumerable.Range(0, count).Select(_ => (ushort)(random.Next(2) == 0 ? 0x0000 : 0x8000)).ToArray(),
                    3 => Enumerable.Range(0, count).Select(_ => (ushort)random.Next(0x3C01)).ToArray(),
                    _ => Enumerable.Range(0, count).Select(_ => random.Next(4) switch { 0 => (ushort)0x3C00, 1 => (ushort)0, 2 => (ushort)random.Next(0x400), _ => (ushort)random.Next(0x7C00) }).ToArray(),
                };

                // A longer destination: only the pixels of the samples are written
                var expectedFloats = Enumerable.Repeat(-7f, (count * 4) + 3).ToArray();
                var actualFloats = (float[])expectedFloats.Clone();
                ExrLineKernels.WriteFloatPixelsScalar(red, green, blue, alpha, expectedFloats);
                ExrLineKernels.WriteFloatPixels(red, green, blue, alpha, actualFloats);
                Assert.Equal(expectedFloats.Select(BitConverter.SingleToInt32Bits), actualFloats.Select(BitConverter.SingleToInt32Bits));

                var expectedHalves = Enumerable.Repeat((ushort)0xA5A5, (count * 4) + 3).ToArray();
                var actualHalves = (ushort[])expectedHalves.Clone();
                ExrLineKernels.WriteHalfPixelsScalar(red, green, blue, expectedHalves);
                ExrLineKernels.WriteHalfPixels(red, green, blue, actualHalves);
                Assert.Equal(expectedHalves, actualHalves);

                // The blocks of finite samples of the opaque pixels, up to the first one that has another sample
                expectedFloats.AsSpan().Fill(-7f);
                actualFloats.AsSpan().Fill(-7f);
                var written = ExrLineKernels.WriteOpaqueFloatPixels(red, green, blue, actualFloats);
                var finite = Enumerable.Range(0, count).TakeWhile(x => ((ushort[])[red[x], green[x], blue[x]]).All(half => (half & 0x7C00) != 0x7C00)).Count();
                Assert.Equal(Vector128.IsHardwareAccelerated ? finite - (finite % ExrLineKernels.OpaquePixelBlock) : 0, written);
                ExrLineKernels.WriteFloatPixelsScalar(red.AsSpan(0, written), green.AsSpan(0, written), blue.AsSpan(0, written), Enumerable.Repeat((ushort)0x3C00, written).ToArray(), expectedFloats);
                Assert.Equal(expectedFloats.Select(BitConverter.SingleToInt32Bits), actualFloats.Select(BitConverter.SingleToInt32Bits));
            }
        }

        // The FLOAT samples, at an odd address, and the pixels written back as FLOAT samples; the bits are compared, those of
        // the values that are not numbers included
        for (var count = 0; count <= 40; count++)
        {
            for (var round = 0; round < 12; round++)
            {
                var red = CreateSingles(random, count, round);
                var green = CreateSingles(random, count, round + 1);
                var blue = CreateSingles(random, count, round / 2);
                var alpha = CreateSingles(random, count, (round % 4) + 2);
                foreach (var hasAlpha in new[] { true, false })
                {
                    var expected = Enumerable.Repeat(-7f, (count * 4) + 3).ToArray();
                    var actual = (float[])expected.Clone();
                    ExrLineKernels.WriteSinglePixelsScalar(red.AsSpan(1), green.AsSpan(1), blue.AsSpan(1), hasAlpha ? alpha.AsSpan(1) : [], expected);
                    ExrLineKernels.WriteSinglePixels(red.AsSpan(1), green.AsSpan(1), blue.AsSpan(1), hasAlpha ? alpha.AsSpan(1) : [], actual);
                    Assert.Equal(expected.Select(BitConverter.SingleToInt32Bits), actual.Select(BitConverter.SingleToInt32Bits));

                    var pixels = new float[count * 4];
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        pixels[i] = BitConverter.ToSingle((i & 3) switch { 0 => red, 1 => green, 2 => blue, _ => alpha }, 1 + (4 * (i / 4)));
                    }

                    foreach (var components in new int[][] { [3, 2, 1, 0], [2, 1, 0], [3, 0], [0] })
                    {
                        var expectedLine = Enumerable.Repeat(-7f, (count * components.Length) + 3).ToArray();
                        var actualLine = (float[])expectedLine.Clone();
                        ExrLineKernels.WriteSingleSamplesScalar(pixels, expectedLine, components, hasAlpha, 0, count);
                        ExrLineKernels.WriteSingleSamples(pixels, actualLine, components, hasAlpha);
                        Assert.Equal(expectedLine.Select(BitConverter.SingleToInt32Bits), actualLine.Select(BitConverter.SingleToInt32Bits));
                    }
                }
            }
        }

        static byte[] CreateSingles(Random random, int count, int kind)
        {
            var bytes = new byte[(count * 4) + 1];
            for (var i = 0; i < count; i++)
            {
                uint bits = (kind % 6) switch
                {
                    0 => (uint)random.NextInt64(1L << 32),
                    1 => (uint)random.Next(1 << 23) | ((uint)random.Next(2) << 31),
                    2 => 0x3F80_0000,
                    3 => random.Next(6) switch { 0 => 0x7F80_0000, 1 => 0xFFC1_2345, 2 => 0x7F81_2345, 3 => 0x8000_0000, 4 => 0u, _ => BitConverter.SingleToUInt32Bits((float)random.NextDouble()) },
                    4 => BitConverter.SingleToUInt32Bits((float)random.NextDouble()),
                    _ => random.Next(3) switch { 0 => 0x3F80_0000, 1 => (uint)random.Next(2) << 31, _ => (uint)random.NextInt64(1L << 32) },
                };
                BitConverter.TryWriteBytes(bytes.AsSpan(1 + (4 * i)), bits);
            }

            return bytes;
        }

        static ushort[] CreateHalves(Random random, int count, int kind)
        {
            var halves = new ushort[count];
            for (var i = 0; i < count; i++)
            {
                halves[i] = (kind % 4) switch
                {
                    0 => (ushort)random.Next(0x10000),
                    1 => (ushort)(random.Next(0x400) | (random.Next(2) << 15)),
                    2 => (ushort)random.Next(0x3C01),
                    _ => random.Next(8) switch { 0 => (ushort)0x7C00, 1 => (ushort)0xFE01, 2 => (ushort)0x8000, _ => (ushort)random.Next(0x7C00) },
                };
            }

            return halves;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ExrSampleRangeChecksMatchTheScalarReference()
    {
        var random = new Random(4129);
        ushort[] halfLimits = [0, 0x3BFF, 0x3C00, 0x3C01, 0x7BFF, 0x7C00, 0x7FFF];
        uint[] singleLimits = [0, 0x3F7F_FFFF, 0x3F80_0000, 0x477F_E000, 0x7F7F_FFFF, 0x7F80_0000, 0x7FFF_FFFF];
        for (var pixels = 0; pixels <= 40; pixels++)
        {
            for (var round = 0; round < 24; round++)
            {
                // Values around the limits with both signs, infinities and values that are not numbers, one at a random
                // position so that every lane and every tail decides the result
                var halves = new ushort[pixels * 4];
                var singles = new uint[pixels * 4];
                for (var i = 0; i < halves.Length; i++)
                {
                    var sign = random.Next(2) == 0 ? 0 : 0x8000;
                    halves[i] = (ushort)(sign | (round % 3 == 0 ? random.Next(0x10000) & 0x7FFF : random.Next(0x3C01)));
                    singles[i] = ((uint)sign << 16) | (round % 3 == 0 ? (uint)random.Next() : (uint)random.Next(0x3F80_0001));
                }

                if (halves.Length > 0 && round % 3 == 2)
                {
                    var position = random.Next(halves.Length);
                    halves[position] = halfLimits[random.Next(halfLimits.Length)];
                    singles[position] = singleLimits[random.Next(singleLimits.Length)] | (random.Next(2) == 0 ? 0 : 0x8000_0000);
                }

                for (var limit = 0; limit < halfLimits.Length; limit++)
                {
                    var alphaLimit = halfLimits[random.Next(halfLimits.Length)];
                    Assert.Equal(ExrLineKernels.AreHalfMagnitudesWithinScalar(halves, halfLimits[limit], alphaLimit), ExrLineKernels.AreHalfMagnitudesWithin(halves, halfLimits[limit], alphaLimit));
                    var singleAlphaLimit = singleLimits[random.Next(singleLimits.Length)];
                    Assert.Equal(ExrLineKernels.AreSingleMagnitudesWithinScalar(singles, singleLimits[limit], singleAlphaLimit), ExrLineKernels.AreSingleMagnitudesWithin(singles, singleLimits[limit], singleAlphaLimit));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RadianceRowChecksMatchTheScalarReference()
    {
        var random = new Random(4131);
        float[] colors = [0f, -0f, float.Epsilon, -float.Epsilon, MathF.BitDecrement(MathF.ScaleB(1f, 127)), MathF.ScaleB(1f, 127), float.PositiveInfinity, float.NegativeInfinity, float.NaN, 65504f];
        float[] alphas = [1f, MathF.BitIncrement(1f), MathF.BitDecrement(1f), 0f, -1f, float.NaN, float.PositiveInfinity];
        ushort[] halfColors = [0, 1, 0x3C00, 0x7BFF, 0x7C00, 0x7E00, 0x8000, 0x8001, 0xFC00, 0xFFFF];
        ushort[] halfAlphas = [0x3C00, 0x3BFF, 0x3C01, 0, 0xBC00, 0x7C00, 0x7E00];
        for (var count = 0; count <= 9; count++)
        {
            for (var round = 0; round < 200; round++)
            {
                // Valid pixels but for one sample, at any position
                var floats = Enumerable.Range(0, count * 4).Select(i => (i & 3) == 3 ? 1f : (float)random.NextDouble() * 100).ToArray();
                var halves = floats.Select(value => BitConverter.HalfToUInt16Bits((Half)value)).ToArray();
                Assert.True(RadianceFormat.AreOpaqueAndStorable(floats));
                Assert.True(RadianceFormat.AreOpaqueAndStorable(halves));
                if (count == 0)
                    continue;

                var position = random.Next(floats.Length);
                floats[position] = (position & 3) == 3 ? alphas[random.Next(alphas.Length)] : colors[random.Next(colors.Length)];
                Assert.Equal(RadianceFormat.AreOpaqueAndStorableScalar(floats), RadianceFormat.AreOpaqueAndStorable(floats));

                // The check of the halves only refuses more than the one of the floats for a negative zero
                halves[position] = (position & 3) == 3 ? halfAlphas[random.Next(halfAlphas.Length)] : halfColors[random.Next(halfColors.Length)];
                var expected = halves[position] != 0x8000 && RadianceFormat.AreOpaqueAndStorableScalar(halves.Select(value => (float)BitConverter.UInt16BitsToHalf(value)).ToArray());
                Assert.Equal(expected, RadianceFormat.AreOpaqueAndStorable(halves));
            }
        }
    }

    [Fact]
    public void FloatingPointConversionsMatchTheScalarReference()
    {
        CheckFloatConversion<RgbaFloat, Rgba32>();
        CheckFloatConversion<RgbaFloat, Rgba64>();
        CheckFloatConversion<RgbaFloat, Rgb24>();
        CheckFloatConversion<RgbaFloat, Gray8>();
        CheckFloatConversion<RgbaFloat, RgbaHalf>();
        CheckFloatConversion<RgbaHalf, RgbaFloat>();
        CheckFloatConversion<RgbaHalf, Rgba32>();
        CheckFloatConversion<RgbaHalf, Rgba64>();
        CheckFloatConversion<RgbaHalf, Rgb48>();
        CheckFloatConversion<RgbaHalf, Gray16>();
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void CheckFloatConversion<TSource, TDestination>()
        where TSource : unmanaged
        where TDestination : unmanaged
    {
        var random = new Random(typeof(TSource).Name.Length + (37 * typeof(TDestination).Name.Length));
        var policies = new[] { FloatSampleConversion.Strict, FloatSampleConversion.Clipping };
        Rgba64?[] backgrounds = [null, new Rgba64(0x1234, 0xABCD, 0x00FF, ushort.MaxValue)];
        for (var length = 0; length <= 40; length++)
        {
            for (var round = 0; round < 8; round++)
            {
                var samples = new float[length * 4];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = round switch
                    {
                        // In [0, 1], opaque or not
                        0 or 1 => (i & 3) == 3 && round == 0 ? 1f : (float)random.NextDouble(),

                        // The ties of 8 and 16 bits, and the floats next to them
                        2 => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits((float)((random.Next(255) + 0.5) / (random.Next(2) == 0 ? 255 : 65535))) + random.Next(-1, 2)),

                        // Mostly in [0, 1], with one sample out of range here and there
                        _ => random.Next(64) switch
                        {
                            0 => float.NaN,
                            1 => float.PositiveInfinity,
                            2 => -0f,
                            3 => 1.0000001f,
                            4 => -1e-30f,
                            5 => 70000f,
                            6 => -65519f,
                            7 => 1e-40f,
                            _ => (i & 3) == 3 && round > 4 ? 1f : (float)random.NextDouble(),
                        },
                    };
                }

                var source = new TSource[length];
                if (typeof(TSource) == typeof(RgbaFloat))
                {
                    samples.AsSpan().CopyTo(unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<TSource, float>(source.AsSpan())));
                }
                else
                {
                    var halves = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<TSource, Half>(source.AsSpan()));
                    for (var i = 0; i < samples.Length; i++)
                    {
                        halves[i] = (Half)samples[i];
                    }
                }

                foreach (var policy in policies)
                {
                    foreach (var background in backgrounds)
                    {
                        var expected = new TDestination[length + 2];
                        var actual = new TDestination[length + 2];
                        var expectedBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan()));
                        var actualBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(actual.AsSpan()));
                        expectedBytes.Fill(0xA5);
                        actualBytes.Fill(0xA5);
                        var expectedError = Record.Exception(() => PixelConverter.ConvertRowScalar<TSource, TDestination>(source, expected, background, floats: policy));
                        var actualError = Record.Exception(() => PixelConverter.ConvertRow<TSource, TDestination>(source, actual, background, floats: policy));
                        Assert.Equal(expectedError?.GetType(), actualError?.GetType());
                        Assert.Equal(expectedError?.Message, actualError?.Message);
                        Assert.Equal(expectedBytes.ToArray(), actualBytes.ToArray());

                        // The validation of a conversion plan gives the error of the conversion
                        var planError = Record.Exception(() => PixelConverter.ValidateFloatRow<TSource>(source, PixelFormats.GetPixelFormat<TSource>(), PixelFormats.GetPixelFormat<TDestination>(), background, ImageFormat.Unknown, policy));
                        Assert.Equal(expectedError?.Message, planError?.Message);
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ExrHalfSampleWriterMatchesTheScalarReference()
    {
        var random = new Random(4129);
        int[][] layouts = [[3, 2, 1, 0], [2, 1, 0], [0]];
        for (var width = 0; width <= 40; width++)
        {
            for (var round = 0; round < 8; round++)
            {
                // Integer fractions, floats of every magnitude around the subnormal and the largest halves (their ties
                // included), samples that are not finite; alpha 1 or not
                var pixels = new float[width * 4];
                for (var i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = (round, random.Next(16)) switch
                    {
                        (0, _) => random.Next(256) / 255f,
                        (1, _) => random.Next(65536) / 65535f,
                        (2, _) => (float)((random.NextDouble() - 0.5) * Math.Pow(2, random.Next(-30, 18))),
                        (3, _) => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits((random.Next(2048) + 0.5f) * MathF.Pow(2, random.Next(-25, 6))) + random.Next(-1, 2)),
                        (_, 0) => float.NaN,
                        (_, 1) => float.NegativeInfinity,
                        (_, 2) => 65519.996f,
                        (_, 3) => -65520f,
                        (_, 4) => -0f,
                        _ => (float)random.NextDouble(),
                    };

                    if ((i & 3) == 3)
                    {
                        // Alphas of 1, alphas whose half is 0, alphas beyond the largest half, translucent alphas
                        pixels[i] = (round % 2, random.Next(20)) switch
                        {
                            (0, 0) => 0.5f,
                            (0, _) => 1f,
                            (_, 0) => 0f,
                            (_, 1) => 1e-8f,
                            (_, 2) => 70000f,
                            (_, 3) => -0.25f,
                            _ => (float)random.NextDouble(),
                        };
                    }
                }

                // The same kinds of samples as halves, with random bits (values that are not numbers included) in some rounds
                var halves = pixels.Select(value => BitConverter.HalfToUInt16Bits((Half)value)).ToArray();
                if (round % 4 >= 2)
                {
                    for (var i = 0; i < halves.Length; i++)
                    {
                        if (random.Next(4) == 0)
                        {
                            halves[i] = (ushort)random.Next(round % 4 == 2 ? 0x7C00 : 0x10000);
                        }
                    }
                }

                foreach (var components in layouts)
                {
                    foreach (var hasAlpha in new[] { true, false })
                    {
                        var expected = Enumerable.Repeat((ushort)0xA5A5, (components.Length * width) + 3).ToArray();
                        var actual = (ushort[])expected.Clone();
                        ExrLineKernels.WriteHalfSamplesScalar(pixels, expected, components, hasAlpha, 0, width);
                        ExrLineKernels.WriteHalfSamples(pixels, actual, components, hasAlpha);
                        Assert.Equal(expected, actual);

                        // Half pixels: the bits of the pixels converted to floats first
                        expected.AsSpan().Fill(0xA5A5);
                        actual.AsSpan().Fill(0xA5A5);
                        var singles = halves.Select(value => (float)BitConverter.UInt16BitsToHalf(value)).ToArray();
                        ExrLineKernels.WriteHalfSamplesScalar(singles, expected, components, hasAlpha, 0, width);
                        ExrLineKernels.WriteHalfSamples(halves, actual, components, hasAlpha);
                        Assert.Equal(expected, actual);
                        actual.AsSpan().Fill(0xA5A5);
                        ExrLineKernels.WriteHalfSamplesScalar(halves, actual, components, hasAlpha, 0, width);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ExrWaveletMatchesTheScalarReference()
    {
        var random = new Random(4130);
        foreach (var (nx, ny) in new[] { (1, 1), (16, 2), (17, 3), (31, 5), (32, 32), (33, 16), (48, 7), (100, 9), (2048, 2) })
        {
            foreach (var xStride in new[] { 1, 2 })
            {
                foreach (var fourteenBits in new[] { true, false })
                {
                    // Words of the 14-bit range or of any value, with an offset and a row stride larger than a row
                    var offset = random.Next(3);
                    var yStride = (nx * xStride) + random.Next(3);
                    var words = new ushort[offset + (ny * yStride) + 1];
                    for (var i = 0; i < words.Length; i++)
                    {
                        words[i] = (ushort)(fourteenBits ? random.Next(1 << 14) : random.Next(1 << 16));
                    }

                    var expected = (ushort[])words.Clone();
                    var actual = (ushort[])words.Clone();
                    ExrWavelet.EncodeScalar(expected, offset, nx, xStride, ny, yStride, fourteenBits);
                    ExrWavelet.Encode(actual, offset, nx, xStride, ny, yStride, fourteenBits);
                    Assert.Equal(expected, actual);

                    // The coefficients of any value, and back to the words
                    for (var i = 0; i < words.Length; i += 7)
                    {
                        expected[i] = (ushort)random.Next(1 << 16);
                    }

                    actual = (ushort[])expected.Clone();
                    ExrWavelet.DecodeScalar(expected, offset, nx, xStride, ny, yStride, fourteenBits);
                    ExrWavelet.Decode(actual, offset, nx, xStride, ny, yStride, fourteenBits);
                    Assert.Equal(expected, actual);

                    actual = (ushort[])words.Clone();
                    ExrWavelet.Encode(actual, offset, nx, xStride, ny, yStride, fourteenBits);
                    ExrWavelet.Decode(actual, offset, nx, xStride, ny, yStride, fourteenBits);
                    Assert.Equal(words, actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegInverseDctMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(20);
        const int Stride = 13;
        for (var round = 0; round < 20_000; round++)
        {
            // Dequantized coefficients: sparse or dense, small or extreme (12-bit range times 16-bit quantization values, and
            // 16-bit coefficients times 16-bit quantization values, whose samples are beyond the range of 32-bit integers)
            // Every other block only has coefficients in its top-left 4x4 corner (the sparse transform)
            var block = new double[64];
            var density = random.NextDouble();
            var magnitude = round % 8 == 4 ? short.MaxValue * ushort.MaxValue : round % 4 == 0 ? 2047 * 255 : round % 4 == 1 ? 1023 : 64;
            var sparse = round % 2 == 1;
            for (var i = 0; i < 64; i++)
            {
                if ((i == 0 || random.NextDouble() < density) && (!sparse || ((i & 0b100_100) == 0)))
                {
                    block[i] = random.Next(-magnitude, magnitude + 1);
                }
            }

            var expected = new byte[(8 * Stride) + 8];
            JpegIdct.TransformScalar(block.ToArray(), expected, Stride);
            AssertTransform(block, expected, (coefficients, destination) => JpegIdct.Transform(coefficients, destination, Stride));
            AssertTransform(block, expected, (coefficients, destination) => JpegIdct.Transform(coefficients, destination, Stride, sparse));
            if (System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated)
            {
                AssertTransform(block, expected, (coefficients, destination) => JpegIdct.TransformVector128(coefficients, destination, Stride, sparse));
            }

            if (System.Numerics.Vector.IsHardwareAccelerated && System.Numerics.Vector<double>.Count is 2 or 4 or 8)
            {
                AssertTransform(block, expected, (coefficients, destination) => JpegIdct.TransformVector(coefficients, destination, Stride, sparse));
            }

            if (Avx2.IsSupported)
            {
                AssertTransform(block, expected, (coefficients, destination) => JpegIdct.TransformAvx2(coefficients, destination, Stride, sparse));
            }

            if (Avx512F.IsSupported)
            {
                AssertTransform(block, expected, (coefficients, destination) => JpegIdct.TransformAvx512(coefficients, destination, Stride, sparse));
            }
        }

        static void AssertTransform(double[] block, byte[] expected, Action<double[], byte[]> transform)
        {
            var actual = new byte[expected.Length];
            transform(block.ToArray(), actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegReducedInverseDctMatchesTheScalarReferenceBitForBit()
    {
        // Every reduced block size of a scaled decoding (1, 2, 4 or 8 samples in each direction), on dense, sparse and
        // extreme coefficients; every other block only has coefficients in its top-left 4x4 corner (the sparse transform)
        var random = new Random(22);
        int[] sizes = [1, 2, 4, 8];
        for (var round = 0; round < 4_000; round++)
        {
            var block = new double[64];
            var density = random.NextDouble();
            var magnitude = round % 8 == 4 ? short.MaxValue * ushort.MaxValue : round % 4 == 0 ? 2047 * 255 : 1023;
            var sparse = round % 2 == 1;
            for (var i = 0; i < 64; i++)
            {
                if ((i == 0 || random.NextDouble() < density) && (!sparse || ((i & 0b100_100) == 0)))
                {
                    block[i] = random.Next(-magnitude, magnitude + 1);
                }
            }

            foreach (var width in sizes)
            {
                foreach (var height in sizes)
                {
                    var expected = block.ToArray();
                    JpegIdct.TransformReducedScalar(expected, width, height);
                    var actual = block.ToArray();
                    JpegIdct.TransformReduced(actual, width, height, sparse);
                    AssertRows(expected, actual, width, height);
                    actual = block.ToArray();
                    JpegIdct.TransformReducedScalar(actual, width, height, sparse);
                    AssertRows(expected, actual, width, height);
                    if (System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated)
                    {
                        actual = block.ToArray();
                        JpegIdct.TransformReducedVector128(actual, width, height);
                        AssertRows(expected, actual, width, height);
                        actual = block.ToArray();
                        JpegIdct.TransformReducedVector128(actual, width, height, sparse);
                        AssertRows(expected, actual, width, height);
                        if (width == height && width is 2 or 4)
                        {
                            AssertSquareSamples(expected, block, width, sparse);
                        }
                    }
                }
            }
        }

        // The samples of the square kernel are the rounded values of the reference, and nothing else of the plane is written
        static void AssertSquareSamples(double[] expected, double[] block, int size, bool sparse)
        {
            const int Stride = 11;
            var samples = new byte[(Stride * size) + 3];
            samples.AsSpan().Fill(0xA5);
            var coefficients = block.ToArray();
            JpegIdct.TransformReducedSquareVector128(coefficients, samples, Stride, size, sparse);
            Assert.Equal(block, coefficients);
            for (var i = 0; i < samples.Length; i++)
            {
                var (y, x) = Math.DivRem(i, Stride);
                var value = y < size && x < size ? (byte)Math.Clamp(Math.Floor(expected[(y * 8) + x] + 128.5), 0, 255) : (byte)0xA5;
                Assert.Equal(value, samples[i]);
            }
        }

        // The samples are the first width values of the first height rows
        static void AssertRows(double[] expected, double[] actual, int width, int height)
        {
            for (var y = 0; y < height; y++)
            {
                Assert.Equal(expected.AsSpan(y * 8, width).ToArray(), actual.AsSpan(y * 8, width).ToArray());
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegDequantizationMatchesTheScalarReference()
    {
        var random = new Random(21);
        var coefficients = new short[64];
        var quantization = new double[64];
        for (var round = 0; round < 2_000; round++)
        {
            // Every magnitude of a coefficient and of a 16-bit quantization value, and the extremes of both
            for (var i = 0; i < 64; i++)
            {
                coefficients[i] = round % 5 == 0 ? (random.Next(2) == 0 ? short.MinValue : short.MaxValue) : (short)random.Next(short.MinValue, short.MaxValue + 1);
                quantization[i] = round % 7 == 0 ? ushort.MaxValue : random.Next(1, ushort.MaxValue + 1);
            }

            var expected = new double[64];
            var actual = new double[64];
            JpegIdct.DequantizeScalar(coefficients, quantization, expected);
            JpegIdct.Dequantize(coefficients, quantization, actual);
            Assert.Equal(expected, actual);
            if (Vector128.IsHardwareAccelerated)
            {
                Array.Clear(actual);
                JpegIdct.DequantizeVector128(coefficients, quantization, actual);
                Assert.Equal(expected, actual);
            }

            if (Sse2.IsSupported)
            {
                Array.Clear(actual);
                JpegIdct.DequantizeSse2(coefficients, quantization, actual);
                Assert.Equal(expected, actual);
            }

            if (Avx2.IsSupported)
            {
                Array.Clear(actual);
                JpegIdct.DequantizeAvx2(coefficients, quantization, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegQuantizedInverseDctMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(23);
        const int Stride = 13;
        var coefficients = new short[64];
        var quantization = new double[64];
        for (var round = 0; round < 10_000; round++)
        {
            // Sparse or dense blocks of small or extreme coefficients and quantization values (samples beyond the range of
            // 32-bit integers); every other block only has coefficients in its top-left 4x4 corner (the sparse transform)
            Array.Clear(coefficients);
            var density = random.NextDouble();
            var magnitude = round % 8 == 4 ? short.MaxValue : round % 4 == 0 ? 2047 : round % 4 == 1 ? 255 : 16;
            var sparse = round % 2 == 1;
            for (var i = 0; i < 64; i++)
            {
                quantization[i] = round % 8 == 4 ? ushort.MaxValue : random.Next(1, 256);
                if ((i == 0 || random.NextDouble() < density) && (!sparse || ((i & 0b100_100) == 0)))
                {
                    coefficients[i] = (short)random.Next(-magnitude, magnitude + 1);
                }
            }

            var block = new double[64];
            JpegIdct.DequantizeScalar(coefficients, quantization, block);
            var expected = new byte[(8 * Stride) + 8];
            JpegIdct.TransformScalar(block, expected, Stride);
            var actual = new byte[expected.Length];
            JpegIdct.TransformQuantized(coefficients, quantization, new double[64], actual, Stride, sparse);
            Assert.Equal(expected, actual);
            if (Avx2.IsSupported)
            {
                Array.Clear(actual);
                JpegIdct.TransformQuantizedAvx2(coefficients, quantization, new double[64], actual, Stride, sparse);
                Assert.Equal(expected, actual);
            }

            if (Avx512F.IsSupported)
            {
                Array.Clear(actual);
                JpegIdct.TransformQuantizedAvx512(coefficients, quantization, actual, Stride, sparse);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegSinglePrecisionInverseDctMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(25);
        const int Stride = 11;
        var coefficients = new short[64];
        var quantization = new ushort[64];
        const int Rounds = 40_000;
        var proven = 0;
        for (var round = 0; round < Rounds; round++)
        {
            // Blocks like the ones of photographs, blocks of extreme values, and blocks whose samples are often exactly between
            // two integers: the coefficients that only have rational terms (0 and 4 in each direction), and the
            // coefficients of opposite signs that cancel each other on the diagonal
            Array.Clear(coefficients);
            var kind = round % 8;
            var sparse = round % 16 < 8;
            var density = random.NextDouble();
            for (var i = 0; i < 64; i++)
            {
                quantization[i] = (ushort)(kind == 7 ? 255 : kind >= 4 ? 1 << random.Next(0, 5) : random.Next(1, 40));
                if ((sparse && (i & 0b100_100) != 0) || (kind is 4 or 5 && (i & 0b011_011) != 0) || random.NextDouble() >= density)
                    continue;

                var magnitude = kind == 7 ? short.MaxValue : kind >= 4 ? 8 : 1 + (200 / (1 + i));
                coefficients[i] = (short)random.Next(-magnitude, magnitude + 1);
            }

            if (kind == 6)
            {
                for (var i = 0; i < 64; i++)
                {
                    var transposed = ((i & 7) << 3) | (i >> 3);
                    quantization[transposed] = quantization[i];
                    if (transposed != i)
                    {
                        coefficients[transposed] = (short)-coefficients[i];
                    }
                }
            }

            var block = new double[64];
            JpegIdct.DequantizeScalar(coefficients, Array.ConvertAll(quantization, value => (double)value), block);
            var expected = new byte[(7 * Stride) + 8];
            JpegIdct.TransformScalar(block, expected, Stride);
            var actual = new byte[expected.Length];
            var isProven = JpegSingleIdct.TryTransform(coefficients, JpegSingleIdct.CreateTable(quantization), actual, Stride, sparse);
            Assert.Equal(isProven ? expected : new byte[expected.Length], actual);
            proven += isProven ? 1 : 0;
        }

        // The transform is worth it only when it seldom fails; it fails on most blocks of the kinds 4 to 7
        if (JpegSingleIdct.IsSupported)
        {
            Assert.True(proven > Rounds / 3, $"Only {proven} blocks are proven.");
        }
        else
        {
            Assert.Equal(0, proven);
        }
    }

    [Fact]
    public void JpegSinglePrecisionInverseDctRejectsLargeQuantizationValues()
    {
        var quantization = new ushort[64];
        Array.Fill(quantization, (ushort)255);
        Assert.HasCount(JpegSingleIdct.IsSupported ? 64 : 0, JpegSingleIdct.CreateTable(quantization));
        quantization[63] = 256;
        Assert.Empty(JpegSingleIdct.CreateTable(quantization));
        Assert.False(JpegSingleIdct.TryTransform(new short[64], [], new byte[64], 8, sparse: false));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegNonzeroMaskMatchesTheScalarReference()
    {
        var random = new Random(24);
        var coefficients = new short[64];
        for (var round = 0; round < 2_000; round++)
        {
            var density = round < 64 ? 0 : random.NextDouble();
            for (var i = 0; i < 64; i++)
            {
                coefficients[i] = random.NextDouble() < density ? (short)random.Next(short.MinValue, short.MaxValue + 1) : (short)0;
            }

            // One coefficient at each position, then random blocks
            if (round < 64)
            {
                coefficients[round] = (short)(round % 2 == 0 ? short.MinValue : 1);
            }

            var expected = JpegIdct.GetNonzeroMaskScalar(coefficients);
            for (var i = 0; i < 64; i++)
            {
                Assert.Equal(coefficients[i] != 0, (expected & (1UL << i)) != 0);
            }

            Assert.Equal(expected, JpegIdct.GetNonzeroMask(coefficients));
        }
    }

    [Fact]
    public void JpegSparseBlocksAreTheTopLeftQuadrant()
    {
        var coefficients = new short[64];
        Assert.True(JpegIdct.IsSparse(JpegIdct.GetNonzeroMask(coefficients)));
        for (var i = 0; i < 64; i++)
        {
            Array.Clear(coefficients);
            coefficients[i] = -1;
            var inQuadrant = i / 8 < 4 && i % 8 < 4;
            Assert.Equal(inQuadrant, JpegIdct.IsSparse(JpegIdct.GetNonzeroMask(coefficients)));
            Assert.Equal(inQuadrant, JpegIdct.IsSparse(i | 64));
        }

        // The first 10 coefficients in zig-zag order are all in the quadrant
        var naturalIndexes = 0;
        foreach (var natural in JpegIdct.ZigZag[..10])
        {
            naturalIndexes |= natural;
        }

        Assert.True(JpegIdct.IsSparse(naturalIndexes));
        Assert.False(JpegIdct.IsSparse(naturalIndexes | JpegIdct.ZigZag[10]));
    }

    [Fact]
    public void JpegColorConversionMatchesTheScalarReferenceExhaustively()
    {
        // Every (Y, Cb, Cr) triple: one row per (Cb, Cr) pair with Y = 0..255, plus odd row lengths for the remainders
        var luma = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            luma[i] = (byte)i;
        }

        var blue = new byte[256];
        var red = new byte[256];
        var expected = new byte[768];
        var actual = new byte[768];
        for (var cb = 0; cb < 256; cb++)
        {
            for (var cr = 0; cr < 256; cr++)
            {
                Array.Fill(blue, (byte)cb);
                Array.Fill(red, (byte)cr);
                var length = 256 - ((cb + cr) % 23);
                JpegRowWriter.ConvertYCbCrScalar(luma.AsSpan(0, length), blue.AsSpan(0, length), red.AsSpan(0, length), expected.AsSpan(0, 3 * length));
                JpegRowWriter.ConvertYCbCr(luma.AsSpan(0, length), blue.AsSpan(0, length), red.AsSpan(0, length), actual.AsSpan(0, 3 * length));
                Assert.True(expected.AsSpan(0, 3 * length).SequenceEqual(actual.AsSpan(0, 3 * length)), $"Cb = {cb}, Cr = {cr}");
            }
        }
    }

    [Fact]
    public void JpegColorConversionToRgbaMatchesTheScalarReferenceExhaustively()
    {
        // The RGB reference with an opaque alpha, for every (Y, Cb, Cr) triple and odd row lengths for the remainders
        var luma = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            luma[i] = (byte)i;
        }

        var blue = new byte[256];
        var red = new byte[256];
        var rgb = new byte[768];
        var expected = new byte[1024];
        var scalar = new byte[1024];
        var actual = new byte[1024];
        for (var cb = 0; cb < 256; cb++)
        {
            for (var cr = 0; cr < 256; cr++)
            {
                Array.Fill(blue, (byte)cb);
                Array.Fill(red, (byte)cr);
                var length = 256 - ((cb + cr) % 23);
                JpegRowWriter.ConvertYCbCrScalar(luma.AsSpan(0, length), blue.AsSpan(0, length), red.AsSpan(0, length), rgb.AsSpan(0, 3 * length));
                for (var x = 0; x < length; x++)
                {
                    expected[4 * x] = rgb[3 * x];
                    expected[(4 * x) + 1] = rgb[(3 * x) + 1];
                    expected[(4 * x) + 2] = rgb[(3 * x) + 2];
                    expected[(4 * x) + 3] = 255;
                }

                JpegRowWriter.ConvertYCbCrToRgbaScalar(luma.AsSpan(0, length), blue.AsSpan(0, length), red.AsSpan(0, length), scalar.AsSpan(0, 4 * length));
                JpegRowWriter.ConvertYCbCrToRgba(luma.AsSpan(0, length), blue.AsSpan(0, length), red.AsSpan(0, length), actual.AsSpan(0, 4 * length));
                Assert.True(expected.AsSpan(0, 4 * length).SequenceEqual(scalar.AsSpan(0, 4 * length)), $"Scalar, Cb = {cb}, Cr = {cr}");
                Assert.True(expected.AsSpan(0, 4 * length).SequenceEqual(actual.AsSpan(0, 4 * length)), $"Cb = {cb}, Cr = {cr}");
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegOpaquePlaneInterleavingMatchesTheScalarReference()
    {
        var random = new Random(423);
        for (var length = 0; length < 100; length++)
        {
            var first = new byte[length];
            var second = new byte[length];
            var third = new byte[length];
            random.NextBytes(first);
            random.NextBytes(second);
            random.NextBytes(third);
            var expected = new byte[4 * length];
            var actual = new byte[4 * length];
            for (var x = 0; x < length; x++)
            {
                expected[4 * x] = first[x];
                expected[(4 * x) + 1] = second[x];
                expected[(4 * x) + 2] = third[x];
                expected[(4 * x) + 3] = 255;
            }

            JpegRowWriter.InterleaveOpaque(first, second, third, actual);
            Assert.Equal(expected, actual);
            JpegRowWriter.InterleaveOpaqueScalar(first, second, third, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegPlaneInterleavingMatchesTheScalarReference()
    {
        var random = new Random(422);
        for (var length = 0; length < 100; length++)
        {
            var first = new byte[length];
            var second = new byte[length];
            var third = new byte[length];
            random.NextBytes(first);
            random.NextBytes(second);
            random.NextBytes(third);
            var expected = new byte[3 * length];
            var actual = new byte[3 * length];
            JpegRowWriter.InterleaveScalar(first, second, third, expected);
            JpegRowWriter.Interleave(first, second, third, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegUpsamplingMatchesTheScalarReference()
    {
        var random = new Random(420);
        for (var length = 1; length < 200; length++)
        {
            for (var round = 0; round < 6; round++)
            {
                var near = new byte[length];
                var far = new byte[length];
                random.NextBytes(near);
                random.NextBytes(far);
                if (round == 1)
                {
                    Array.Fill(near, (byte)255);
                    Array.Fill(far, (byte)255);
                }

                // Output widths of 2n and 2n - 1 (odd frame widths)
                foreach (var outputLength in new[] { 2 * length, (2 * length) - 1 })
                {
                    var expected = new byte[outputLength];
                    var actual = new byte[outputLength];
                    JpegRowWriter.UpsampleBothScalar(near, far, expected);
                    JpegRowWriter.UpsampleBoth(near, far, actual, new ushort[length + round]);
                    Assert.Equal(expected, actual);

                    JpegRowWriter.UpsampleHorizontalScalar(near, expected);
                    JpegRowWriter.UpsampleHorizontal(near, actual);
                    Assert.Equal(expected, actual);
                }

                foreach (var bias in new[] { 1, 2 })
                {
                    var expected = new byte[length];
                    var actual = new byte[length];
                    JpegRowWriter.UpsampleVerticalScalar(near, far, bias, expected);
                    JpegRowWriter.UpsampleVertical(near, far, bias, actual);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegForwardDctMatchesTheScalarReference()
    {
        var random = new Random(85);
        var samples = new float[64];
        var quantization = new ushort[64];
        var divisors = new double[64];
        var scratch = new double[64];
        var expected = new int[64];
        var actual = new int[64];

        // The same block as rows of a plane (a stride above 8, the rows not contiguous)
        const int Stride = 11;
        var plane = new float[(7 * Stride) + 8];
        for (var round = 0; round < 20_000; round++)
        {
            for (var i = 0; i < 64; i++)
            {
                // Level-shifted samples: integers, chroma means (multiples of 0.25) and flat blocks (exact DC quotients and ties),
                // and samples far out of range (the clamping of the DC and AC coefficients)
                samples[i] = round % 7 == 6 ? random.Next(-20_000, 20_000) : round % 5 == 0 ? (round % 256) - 128 : round % 5 == 1 ? (random.Next(0, 1021) / 4f) - 128 : random.Next(-128, 128);
                quantization[i] = (ushort)(round % 3 == 0 ? 1 : random.Next(1, 256));
            }

            plane.AsSpan().Fill(float.NaN);
            for (var y = 0; y < 8; y++)
            {
                samples.AsSpan(y * 8, 8).CopyTo(plane.AsSpan(y * Stride));
            }

            JpegForwardDct.CreateDivisors(quantization, divisors);
            JpegForwardDct.TransformAndQuantizeScalar(samples, 8, divisors, scratch, expected);
            AssertPath((samples, stride, coefficients) => JpegForwardDct.TransformAndQuantize(samples, stride, divisors, scratch, coefficients));
            AssertPath((samples, stride, coefficients) => JpegForwardDct.TransformAndQuantizeScalar(samples, stride, divisors, scratch, coefficients));
            if (System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated)
            {
                AssertPath((samples, stride, coefficients) => JpegForwardDct.TransformAndQuantizeVector128(samples, stride, divisors, scratch, coefficients));
            }

            if (Avx2.IsSupported)
            {
                AssertPath((samples, stride, coefficients) => JpegForwardDct.TransformAndQuantizeAvx2(samples, stride, divisors, scratch, coefficients));
            }

            if (System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported)
            {
                // The 16-bit coefficients reordered by table lookups, from contiguous rows and from the rows of a plane
                var stored = new short[64];
                JpegForwardDct.TransformAndQuantizeArm64(samples, 8, divisors, scratch, stored);
                Assert.Equal(expected, Array.ConvertAll(stored, value => (int)value));
                Array.Clear(stored);
                JpegForwardDct.TransformAndQuantizeArm64(plane, Stride, divisors, scratch, stored);
                Assert.Equal(expected, Array.ConvertAll(stored, value => (int)value));
            }

            if (Avx512F.IsSupported)
            {
                AssertPath((samples, stride, coefficients) => JpegForwardDct.TransformAndQuantizeAvx512(samples, stride, divisors, coefficients));

                // The 16-bit coefficients stored directly
                var stored = new short[64];
                JpegForwardDct.TransformAndQuantizeAvx512<short>(plane, Stride, divisors, stored);
                Assert.Equal(expected, Array.ConvertAll(stored, value => (int)value));
            }
        }

        void AssertPath(ForwardDct transform)
        {
            Array.Clear(actual);
            transform(samples, 8, actual);
            Assert.Equal(expected, actual);
            Array.Clear(actual);
            transform(plane, Stride, actual);
            Assert.Equal(expected, actual);
        }
    }

    private delegate void ForwardDct(ReadOnlySpan<float> samples, int stride, Span<int> coefficients);

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegForwardDctRoundingBiasRoundsHalfAwayFromZero()
    {
        // The truncation of the value plus the bias is the rounding of Math.Round: halves, the doubles next to them, the
        // largest double below one half, integers, and random values up to the 16-bit range
        var values = new List<double> { 0, -0.0, 0.49999999999999994, -0.49999999999999994, 2047.5, -2047.5, 1024, -1024 };
        for (var k = -2048; k <= 2048; k++)
        {
            var half = k + 0.5;
            values.Add(half);
            values.Add(Math.BitDecrement(half));
            values.Add(Math.BitIncrement(half));
            values.Add(k);
            values.Add(Math.BitDecrement((double)k));
            values.Add(Math.BitIncrement((double)k));
        }

        var random = new Random(86);
        for (var i = 0; i < 100_000; i++)
        {
            values.Add((random.NextDouble() - 0.5) * (i % 2 == 0 ? 4 : 65536));
        }

        foreach (var value in values)
        {
            var expected = (long)Math.Round(value, MidpointRounding.AwayFromZero);
            Assert.Equal(expected, (long)Math.Truncate(JpegForwardDct.AddRoundingBias(Vector128.Create(value), Vector128.Create(JpegForwardDct.RoundingBias)).ToScalar()));
            Assert.Equal(expected, (long)Math.Truncate(JpegForwardDct.AddRoundingBias(Vector256.Create(value), Vector256.Create(JpegForwardDct.RoundingBias)).ToScalar()));
            Assert.Equal(expected, (long)Math.Truncate(JpegForwardDct.AddRoundingBias(Vector512.Create(value), Vector512.Create(JpegForwardDct.RoundingBias)).ToScalar()));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegEncoderColorConversionMatchesTheScalarReference()
    {
        var random = new Random(601);
        for (var length = 0; length < 100; length++)
        {
            for (var round = 0; round < 4; round++)
            {
                // Random pixels, then the extremes: black, white and saturated primaries
                var source = new byte[3 * length];
                random.NextBytes(source);
                if (round > 0)
                {
                    for (var i = 0; i < source.Length; i++)
                    {
                        source[i] = (byte)(round == 1 ? 0 : round == 2 ? 255 : (i / 3 + i) % 3 == 0 ? 255 : 0);
                    }
                }

                var expected = new float[3][];
                for (var c = 0; c < 3; c++)
                {
                    expected[c] = new float[length];
                }

                JpegEncoderCodec.ConvertRgbToYCbCrScalar(source, expected[0], expected[1], expected[2]);
                AssertConversion(source, expected, JpegEncoderCodec.ConvertRgbToYCbCr);
            }
        }

        // Every gray level and every value of one channel with the others at both ends
        var all = new byte[3 * 256 * 3 * 4];
        var count = 0;
        for (var value = 0; value < 256; value++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                foreach (var other in new byte[] { 0, 255, 128, (byte)value })
                {
                    all[(3 * count) + channel] = (byte)value;
                    all[(3 * count) + ((channel + 1) % 3)] = other;
                    all[(3 * count) + ((channel + 2) % 3)] = (byte)(255 - other);
                    count++;
                }
            }
        }

        var expectedAll = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            expectedAll[c] = new float[count];
        }

        JpegEncoderCodec.ConvertRgbToYCbCrScalar(all, expectedAll[0], expectedAll[1], expectedAll[2]);
        AssertConversion(all, expectedAll, JpegEncoderCodec.ConvertRgbToYCbCr);

        // Each vector path on its own: whole 16-pixel groups, then the scalar reference for the rest
        static void AssertConversion(byte[] source, float[][] expected, ConvertRgbToYCbCr convert)
        {
            AssertPath(source, expected, convert);
            if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                AssertPath(source, expected, (source, luma, blue, red) => Complete(source, luma, blue, red, JpegEncoderCodec.ConvertRgbToYCbCrVector(source, luma, blue, red)));
            }

            if (Avx2.IsSupported)
            {
                AssertPath(source, expected, (source, luma, blue, red) => Complete(source, luma, blue, red, JpegEncoderCodec.ConvertRgbToYCbCrAvx2(source, luma, blue, red)));
            }

            if (Avx512F.IsSupported)
            {
                AssertPath(source, expected, (source, luma, blue, red) => Complete(source, luma, blue, red, JpegEncoderCodec.ConvertRgbToYCbCrAvx512(source, luma, blue, red)));
            }

            AssertRationalPaths(source, expected);
            AssertFourByteLayouts(source, expected);
        }

        static void AssertPath(byte[] source, float[][] expected, ConvertRgbToYCbCr convert)
        {
            var actual = new float[3][];
            for (var c = 0; c < 3; c++)
            {
                actual[c] = new float[expected[c].Length];
            }

            convert(source, actual[0], actual[1], actual[2]);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(expected[c], actual[c]);
            }
        }

        static void Complete(ReadOnlySpan<byte> source, Span<float> luma, Span<float> blue, Span<float> red, int done) =>
            JpegEncoderCodec.ConvertRgbToYCbCrScalar(source[(3 * done)..], luma[done..], blue[done..], red[done..]);
    }

    [Fact]
    public void JpegEncoderColorConversionFromFractionsMatchesTheScalarReferenceForEveryColor()
    {
        // The 2^16 colors of each red level, those that the fractions convert first (in whole 16-pixel groups), then the
        // gray levels and the colors whose luma is 128, which are converted in double precision: every color goes through
        // the computation that converts it in an image
        var source = new byte[3 * 65536];
        var expected = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            expected[c] = new float[65536];
        }

        for (var red = 0; red < 256; red++)
        {
            var count = 0;
            foreach (var fractions in new[] { true, false })
            {
                for (var green = 0; green < 256; green++)
                {
                    for (var blue = 0; blue < 256; blue++)
                    {
                        var converted = (red != green || green != blue) && (299 * red) + (587 * green) + (114 * blue) != 128000;
                        if (converted == fractions)
                        {
                            source[3 * count] = (byte)red;
                            source[(3 * count) + 1] = (byte)green;
                            source[(3 * count) + 2] = (byte)blue;
                            count++;
                        }
                    }
                }
            }

            JpegEncoderCodec.ConvertRgbToYCbCrScalar(source, expected[0], expected[1], expected[2]);
            AssertRationalPaths(source, expected);
        }
    }

    // Each conversion from the fractions on its own, then the scalar reference for the rest
    private static void AssertRationalPaths(byte[] source, float[][] expected)
    {
        if (System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported)
        {
            AssertConversionPath(source, expected, JpegEncoderCodec.ConvertRgbToYCbCrRationalArm64);
        }

        if (Avx2.IsSupported)
        {
            AssertConversionPath(source, expected, JpegEncoderCodec.ConvertRgbToYCbCrRationalAvx2);
        }

        if (Avx512F.IsSupported)
        {
            AssertConversionPath(source, expected, JpegEncoderCodec.ConvertRgbToYCbCrRationalAvx512);
        }

        AssertConversionPath(source, expected, (source, luma, blue, red) =>
        {
            JpegEncoderCodec.ConvertRgbToYCbCr(source, luma, blue, red);
            return luma.Length;
        });
    }

    // The same pixels as RGBA and BGRA with any alpha (it is ignored), through each path that reads them
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void AssertFourByteLayouts(byte[] source, float[][] expected)
    {
        var random = new Random(source.Length);
        var count = source.Length / 3;
        var rgba = new byte[4 * count];
        var bgra = new byte[4 * count];
        for (var x = 0; x < count; x++)
        {
            var alpha = (byte)random.Next(256);
            rgba[4 * x] = source[3 * x];
            rgba[(4 * x) + 1] = source[(3 * x) + 1];
            rgba[(4 * x) + 2] = source[(3 * x) + 2];
            rgba[(4 * x) + 3] = alpha;
            bgra[4 * x] = source[(3 * x) + 2];
            bgra[(4 * x) + 1] = source[(3 * x) + 1];
            bgra[(4 * x) + 2] = source[3 * x];
            bgra[(4 * x) + 3] = alpha;
        }

        AssertLayout<JpegRgbaLayout>(rgba, expected);
        AssertLayout<JpegBgraLayout>(bgra, expected);

        static void AssertLayout<TLayout>(byte[] pixels, float[][] expected)
            where TLayout : struct, IJpegSourceLayout
        {
            AssertLayoutPath<TLayout>(pixels, expected, (source, luma, blue, red) =>
            {
                JpegEncoderCodec.ConvertRgbToYCbCr<TLayout>(source, luma, blue, red);
                return luma.Length;
            });
            AssertLayoutPath<TLayout>(pixels, expected, (source, luma, blue, red) => 0);
            if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                AssertLayoutPath<TLayout>(pixels, expected, JpegEncoderCodec.ConvertRgbToYCbCrVector<TLayout>);
            }

            if (System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported)
            {
                AssertLayoutPath<TLayout>(pixels, expected, JpegEncoderCodec.ConvertRgbToYCbCrRationalArm64<TLayout>);
            }

            if (Avx2.IsSupported)
            {
                AssertLayoutPath<TLayout>(pixels, expected, JpegEncoderCodec.ConvertRgbToYCbCrRationalAvx2<TLayout>);
            }

            if (Avx512F.IsSupported)
            {
                AssertLayoutPath<TLayout>(pixels, expected, JpegEncoderCodec.ConvertRgbToYCbCrRationalAvx512<TLayout>);
            }
        }

        static void AssertLayoutPath<TLayout>(byte[] pixels, float[][] expected, ConvertRgbToYCbCrGroups convert)
            where TLayout : struct, IJpegSourceLayout
        {
            var length = expected[0].Length;
            var luma = new float[length];
            var blue = new float[length];
            var red = new float[length];
            var done = convert(pixels, luma, blue, red);
            JpegEncoderCodec.ConvertRgbToYCbCrScalar<TLayout>(pixels.AsSpan(4 * done), luma.AsSpan(done), blue.AsSpan(done), red.AsSpan(done));
            Assert.Equal(expected[0], luma);
            Assert.Equal(expected[1], blue);
            Assert.Equal(expected[2], red);
        }
    }

    private static void AssertConversionPath(byte[] source, float[][] expected, ConvertRgbToYCbCrGroups convert)
    {
        var length = expected[0].Length;
        var luma = new float[length];
        var blue = new float[length];
        var red = new float[length];
        var done = convert(source, luma, blue, red);
        JpegEncoderCodec.ConvertRgbToYCbCrScalar(source.AsSpan(3 * done), luma.AsSpan(done), blue.AsSpan(done), red.AsSpan(done));
        Assert.Equal(expected[0], luma);
        Assert.Equal(expected[1], blue);
        Assert.Equal(expected[2], red);
    }

    private delegate void ConvertRgbToYCbCr(ReadOnlySpan<byte> source, Span<float> luma, Span<float> blue, Span<float> red);

    private delegate int ConvertRgbToYCbCrGroups(ReadOnlySpan<byte> source, Span<float> luma, Span<float> blue, Span<float> red);

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegEncoderNonZeroMaskMatchesTheScalarReference()
    {
        var random = new Random(603);
        var coefficients = new int[64];
        for (var round = 0; round < 5_000; round++)
        {
            // Sparse and dense blocks, every magnitude of a coefficient (multiples of 256 included), and single coefficients
            var density = random.NextDouble();
            for (var i = 0; i < 64; i++)
            {
                coefficients[i] = random.NextDouble() < density ? random.Next(-2048, 2048) * (round % 3 == 0 ? 256 : 1) : 0;
            }

            if (round < 64)
            {
                Array.Clear(coefficients);
                coefficients[round] = round % 2 == 0 ? int.MinValue : 1 << 16;
            }

            Assert.Equal(JpegEncoderCodec.GetNonZeroMaskScalar(coefficients), JpegEncoderCodec.GetNonZeroMask(coefficients));

            // The same values stored as 16-bit coefficients (truncated)
            var stored = Array.ConvertAll(coefficients, value => (short)value);
            Assert.Equal(JpegEncoderCodec.GetNonZeroMaskScalar(stored), JpegEncoderCodec.GetNonZeroMask(stored));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegProgressiveSignificantMaskMatchesTheScalarReference()
    {
        var random = new Random(604);
        var block = new short[64];
        for (var round = 0; round < 5_000; round++)
        {
            // Sparse and dense blocks of every magnitude, the 16-bit extremes, and single coefficients
            var density = random.NextDouble();
            for (var i = 0; i < 64; i++)
            {
                block[i] = random.NextDouble() < density ? (short)(round % 4 == 0 ? random.Next(short.MinValue, short.MaxValue + 1) : random.Next(-1024, 1024)) : (short)0;
            }

            if (round < 64)
            {
                Array.Clear(block);
                block[round] = round % 3 == 0 ? short.MinValue : round % 3 == 1 ? short.MaxValue : (short)(1 << (round % 11));
            }

            for (var shift = 0; shift < 16; shift++)
            {
                Assert.Equal(JpegProgressiveScanEncoder.GetSignificantMaskScalar(block, shift), JpegProgressiveScanEncoder.GetSignificantMask(block, shift));
                if (shift < 15)
                {
                    Assert.Equal((JpegProgressiveScanEncoder.GetSignificantMaskScalar(block, shift), JpegProgressiveScanEncoder.GetSignificantMaskScalar(block, shift + 1)), JpegProgressiveScanEncoder.GetSignificantMasks(block, shift));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegEncoderChromaSubsamplingMatchesTheScalarReference()
    {
        var random = new Random(602);
        for (var length = 0; length < 40; length++)
        {
            foreach (var twoRows in new[] { false, true })
            {
                for (var round = 0; round < 20; round++)
                {
                    // Level-shifted chroma values (any float), including the extremes of the range
                    var first = new float[2 * length];
                    var second = new float[twoRows ? 2 * length : 0];
                    for (var i = 0; i < first.Length; i++)
                    {
                        // Negative zeros too, whose sums give the sign of the reference
                        first[i] = round % 4 == 0 ? (random.Next(2) == 0 ? -128f : 127f) : round % 4 == 1 && random.Next(3) == 0 ? -0f : (float)((random.NextDouble() * 256) - 128);
                        if (twoRows)
                        {
                            second[i] = round % 4 == 1 && random.Next(3) == 0 ? -0f : (float)((random.NextDouble() * 256) - 128);
                        }
                    }

                    var expected = new float[length];
                    JpegEncoderCodec.DownsampleRowScalar(first, second, expected);
                    AssertPath(first, second, expected, JpegEncoderCodec.DownsampleRow);
                    if (Vector128.IsHardwareAccelerated)
                    {
                        AssertPath(first, second, expected, (first, second, destination) => Complete(first, second, destination, JpegEncoderCodec.DownsampleRowVector(first, second, destination)));
                    }

                    if (Avx2.IsSupported)
                    {
                        AssertPath(first, second, expected, (first, second, destination) => Complete(first, second, destination, JpegEncoderCodec.DownsampleRowAvx2(first, second, destination)));
                    }

                    if (System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported)
                    {
                        AssertPath(first, second, expected, (first, second, destination) => Complete(first, second, destination, JpegEncoderCodec.DownsampleRowArm64(first, second, destination)));
                    }

                    if (Avx512F.IsSupported)
                    {
                        AssertPath(first, second, expected, (first, second, destination) => Complete(first, second, destination, JpegEncoderCodec.DownsampleRowAvx512(first, second, destination)));
                    }
                }
            }
        }

        // A block copied from the rows of a plane
        const int Stride = 21;
        var plane = new float[(7 * Stride) + 8];
        for (var i = 0; i < plane.Length; i++)
        {
            plane[i] = i;
        }

        var block = new float[64];
        JpegEncoderCodec.CopyBlock(plane, Stride, block);
        for (var i = 0; i < 64; i++)
        {
            Assert.Equal(plane[(i / 8 * Stride) + (i % 8)], block[i]);
        }

        static void AssertPath(float[] first, float[] second, float[] expected, DownsampleRow downsample)
        {
            var actual = new float[expected.Length];
            downsample(first, second, actual);
            Assert.Equal(expected, actual);
        }

        static void Complete(ReadOnlySpan<float> first, ReadOnlySpan<float> second, Span<float> destination, int done) =>
            JpegEncoderCodec.DownsampleRowScalar(first[(2 * done)..], second.IsEmpty ? second : second[(2 * done)..], destination[done..]);
    }

    private delegate void DownsampleRow(ReadOnlySpan<float> first, ReadOnlySpan<float> second, Span<float> destination);

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlInverseDctMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(181);
        var sizes = new[] { 4, 8, 16, 32, 64, 128, 256 };
        var expectedScratch = new float[JpegXlInverseTransform.ScratchLength];
        var actualScratch = new float[JpegXlInverseTransform.ScratchLength];
        foreach (var rows in sizes)
        {
            foreach (var columns in sizes)
            {
                var rounds = rows * columns >= 128 * 128 ? 2 : 40;
                for (var round = 0; round < rounds; round++)
                {
                    // Dequantized coefficients: sparse or dense, small or large, with signed zeros and extremes
                    var coefficients = new float[rows * columns];
                    var density = random.NextDouble();
                    for (var i = 0; i < coefficients.Length; i++)
                    {
                        if (i == 0 || random.NextDouble() < density)
                        {
                            coefficients[i] = (round % 5) switch
                            {
                                0 => random.Next(-2048, 2049),
                                1 => (float)((random.NextDouble() - 0.5) * 1e-3),
                                2 => random.Next(2) == 0 ? -0f : float.MaxValue / 1e6f,
                                _ => (float)((random.NextDouble() - 0.5) * 64),
                            };
                        }
                    }

                    var stride = columns + (round % 3);
                    var expected = new float[rows * stride];
                    var actual = new float[rows * stride];
                    JpegXlInverseTransform.InverseDctScalar(coefficients.ToArray(), rows, columns, expected, stride, expectedScratch);
                    JpegXlInverseTransform.InverseDct(coefficients.ToArray(), rows, columns, actual, stride, actualScratch);
                    Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
                }
            }
        }
    }

    /// <summary>
    /// The lines of coefficients from the first one that is known to hold positive zeros only are not transformed: the
    /// samples are the same, for every shape and number of such lines.
    /// </summary>
    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlInverseDctSkipsTheLinesOfZeros()
    {
        var random = new Random(189);
        var sizes = new[] { 8, 16, 32, 64, 128, 256 };
        var scratch = new float[JpegXlInverseTransform.ScratchLength];
        foreach (var rows in sizes)
        {
            foreach (var columns in sizes)
            {
                var lineLength = Math.Max(rows, columns);
                var lineCount = Math.Min(rows, columns);
                for (var round = 0; round < 12; round++)
                {
                    var codedLines = round switch
                    {
                        0 => 0,
                        1 => 1,
                        2 => lineCount,
                        _ => random.Next(0, lineCount + 1),
                    };
                    var coefficients = new float[rows * columns];
                    for (var i = 0; i < codedLines * lineLength; i++)
                    {
                        coefficients[i] = random.Next(3) == 0 ? random.Next(2) == 0 ? 0f : -0f : (float)((random.NextDouble() - 0.5) * 64);
                    }

                    var expected = new float[rows * columns];
                    var actual = new float[rows * columns];
                    JpegXlInverseTransform.InverseDctScalar(coefficients.ToArray(), rows, columns, expected, columns, scratch);
                    JpegXlInverseTransform.InverseDct(coefficients.ToArray(), rows, columns, actual, columns, scratch, codedLines);
                    Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlLowestFrequenciesMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(190);
        var sizes = new[] { 1, 2, 4, 8, 16, 32 };
        var scratch = new float[JpegXlInverseTransform.ScratchLength];
        foreach (var blocksHigh in sizes)
        {
            foreach (var blocksWide in sizes)
            {
                for (var round = 0; round < 12; round++)
                {
                    var stride = blocksWide + (round % 3);
                    var lowFrequency = new float[blocksHigh * stride];
                    for (var i = 0; i < lowFrequency.Length; i++)
                    {
                        lowFrequency[i] = random.Next(6) == 0 ? random.Next(2) == 0 ? 0f : -0f : (float)((random.NextDouble() - 0.5) * (round % 2 == 0 ? 1 : 1e5));
                    }

                    var expected = new float[blocksHigh * blocksWide * 64];
                    expected.AsSpan().Fill(5);
                    var actual = expected.ToArray();
                    JpegXlInverseTransform.SetLowestFrequenciesScalar(lowFrequency, stride, blocksHigh, blocksWide, expected, scratch);
                    JpegXlInverseTransform.SetLowestFrequencies(lowFrequency, stride, blocksHigh, blocksWide, actual, scratch);
                    Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlTransformsOfSmallBlocksMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(191);
        for (var round = 0; round < 2000; round++)
        {
            var coefficients = new float[64];
            for (var i = 0; i < coefficients.Length; i++)
            {
                coefficients[i] = random.Next(3) switch
                {
                    0 => random.Next(2) == 0 ? 0f : -0f,
                    1 => (float)((random.NextDouble() - 0.5) * 64),
                    _ => (float)((random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-20, 20))),
                };
            }

            var stride = 8 + (round % 5);
            var expected = new float[(7 * stride) + 8];
            var actual = new float[expected.Length];
            JpegXlInverseTransform.ApplyIdentityScalar(coefficients, expected, stride);
            JpegXlInverseTransform.ApplyIdentity(coefficients, actual, stride);
            AssertSameBits();

            JpegXlInverseTransform.ApplyDct2Scalar(coefficients.ToArray(), expected, stride);
            JpegXlInverseTransform.ApplyDct2(coefficients.ToArray(), actual, stride);
            AssertSameBits();

            for (var kind = 0; kind < 4; kind++)
            {
                JpegXlInverseTransform.ApplyAfvCornerScalar(kind, coefficients, expected, stride);
                JpegXlInverseTransform.ApplyAfvCorner(kind, coefficients, actual, stride);
                AssertSameBits();
            }

            void AssertSameBits() => Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }
    }

    /// <summary>The coefficients that are outside the coded lines and columns of a block are those a whole dequantization gives.</summary>
    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlDequantizationOfTheCodedAreaMatchesTheOneOfTheBlock()
    {
        var random = new Random(192);
        for (var round = 0; round < 1500; round++)
        {
            var blockLines = 1 << random.Next(0, 4);
            var blockColumns = blockLines << random.Next(0, 3);
            var lineLength = blockColumns * 8;
            var size = blockLines * 8 * lineLength;
            var quantized = new int[3][];
            var matrices = new float[3][];
            var expected = new float[3][];
            var actual = new float[3][];
            byte codedChannels = 0;
            for (var c = 0; c < 3; c++)
            {
                quantized[c] = new int[size];
                matrices[c] = new float[size];
                expected[c] = new float[size];
                actual[c] = new float[size];
                actual[c].AsSpan().Fill(7);
                for (var k = 0; k < size; k++)
                {
                    matrices[c][k] = (float)random.NextDouble() + 1e-6f;
                }

                // A few coefficients, up to a frequency, in some of the channels
                var count = random.Next(3) == 0 ? 0 : random.Next(1, 12);
                var maxLine = random.Next(1, (blockLines * 8) + 1);
                var maxColumn = random.Next(1, lineLength + 1);
                for (var k = 0; k < count; k++)
                {
                    quantized[c][(random.Next(maxLine) * lineLength) + random.Next(maxColumn)] = random.Next(-3, 4);
                }

                codedChannels |= (byte)(count > 0 ? 1 << c : 0);
            }

            // The biases and the correlations of a file can be negative
            var steps = new JpegXlVarDctDecoder.DequantizationSteps(
                StepY: (float)random.NextDouble() * 3,
                StepX: (float)random.NextDouble(),
                StepB: (float)random.NextDouble() * 2,
                CorrelationX: (float)(random.NextDouble() - 0.5),
                CorrelationB: (float)(random.NextDouble() - 0.5),
                BiasX: (float)(random.NextDouble() - 0.5),
                BiasY: (float)(random.NextDouble() - 0.5),
                BiasB: (float)(random.NextDouble() - 0.5),
                BiasNumerator: (float)random.NextDouble());
            JpegXlVarDctDecoder.DequantizeScalar(quantized[0], quantized[1], quantized[2], matrices[0], matrices[1], matrices[2], steps, expected[0], expected[1], expected[2]);
            var lines = JpegXlVarDctDecoder.DequantizeCodedArea(codedChannels, blockLines, blockColumns, quantized[0], quantized[1], quantized[2], matrices[0], matrices[1], matrices[2], steps, actual[0], actual[1], actual[2]);
            Assert.InRange(lines, blockLines, blockLines * 8);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[c], BitConverter.SingleToInt32Bits));
                foreach (var value in expected[c].AsSpan(lines * lineLength))
                {
                    Assert.Equal(0, BitConverter.SingleToInt32Bits(value));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlLfSmoothingMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(193);
        for (var round = 0; round < 1000; round++)
        {
            var width = round < 60 ? 3 + (round % 30) : random.Next(3, 100);
            var range = round % 2 == 0 ? 0.01 : 4;
            float[] Row() => [.. Enumerable.Range(0, width).Select(_ => (float)((random.NextDouble() - 0.5) * range))];
            var top = Row();
            var middle = Row();
            var bottom = Row();
            var factor = (float)random.NextDouble() + 1e-3f;
            var expectedGaps = new float[width - 2];
            expectedGaps.AsSpan().Fill(0.5f);
            var actualGaps = expectedGaps.ToArray();
            var expected = middle.ToArray();
            var actual = middle.ToArray();
            for (var x = 1; x < width - 1; x++)
            {
                const float SideWeight = 0.20345139757231578f;
                const float CornerWeight = 0.0334829185968739f;
                const float CenterWeight = 1f - (4f * (SideWeight + CornerWeight));
                var corners = top[x - 1] + top[x + 1] + bottom[x - 1] + bottom[x + 1];
                var sides = middle[x - 1] + middle[x + 1] + top[x] + bottom[x];
                var smoothed = (corners * CornerWeight) + ((sides * SideWeight) + (middle[x] * CenterWeight));
                var gap = MathF.Max(0.5f, MathF.Abs((middle[x] - smoothed) / factor));
                expectedGaps[x - 1] = gap;
                expected[x] = ((smoothed - middle[x]) * MathF.Max(0, 3f - (4f * gap))) + middle[x];
            }

            JpegXlVarDctDecoder.SmoothLfRow(top, middle, bottom, factor, actualGaps, actual);
            JpegXlVarDctDecoder.BlendSmoothedLfRow(middle, actualGaps, actual);
            Assert.Equal(Array.ConvertAll(expectedGaps, BitConverter.SingleToInt32Bits), Array.ConvertAll(actualGaps, BitConverter.SingleToInt32Bits));
            Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }
    }

    /// <summary>
    /// A DCT of 8x8 samples whose coefficients are zeros (of either sign) but the lowest frequency gives that value to
    /// every sample, bit for bit, which lets the decoder fill such a block: any value but a negative zero and NaN.
    /// </summary>
    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlInverseDctOfABlockWithoutAcCoefficientIsItsLowestFrequency()
    {
        var random = new Random(188);
        var scratch = new float[JpegXlInverseTransform.ScratchLength];
        float[] specials = [0f, float.Epsilon, -float.Epsilon, 1e-30f, -1e-30f, float.MaxValue, -float.MaxValue, 1f, -1f];
        for (var round = 0; round < 3000; round++)
        {
            var value = round < specials.Length ? specials[round] : (float)((random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-45, 39)));
            if (BitConverter.SingleToInt32Bits(value) == int.MinValue)
            {
                // A negative value too small for a float: the negative zero is left to the inverse DCT
                value = -float.Epsilon;
            }

            Assert.True(JpegXlInverseTransform.IsConstantBlockExact(value));
            var coefficients = new float[64];
            for (var k = 1; k < 64; k++)
            {
                coefficients[k] = random.Next(2) == 0 ? 0f : -0f;
            }

            coefficients[0] = value;
            var stride = 8 + (round % 3);
            var expected = new float[8 * stride];
            var expectedScalar = new float[8 * stride];
            var actual = new float[8 * stride];
            JpegXlInverseTransform.Apply(JpegXlVarDctTables.TransformDct8, coefficients.ToArray(), expected, stride, scratch);
            JpegXlInverseTransform.InverseDctScalar(coefficients.ToArray(), 8, 8, expectedScalar, stride, scratch);
            JpegXlInverseTransform.FillConstantBlock(value, actual, stride);
            Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
            Assert.Equal(Array.ConvertAll(expectedScalar, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }

        Assert.False(JpegXlInverseTransform.IsConstantBlockExact(-0f));
        Assert.False(JpegXlInverseTransform.IsConstantBlockExact(float.NaN));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlForwardDctMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(187);
        var sizes = new[] { 4, 8, 16, 32, 64 };
        foreach (var rows in sizes)
        {
            foreach (var columns in sizes)
            {
                for (var round = 0; round < 30; round++)
                {
                    // Samples of a plane wider than the block: XYB-like values, flat blocks, signed zeros and large values
                    var stride = columns + (round % 5);
                    var samples = new float[rows * stride];
                    for (var i = 0; i < samples.Length; i++)
                    {
                        samples[i] = (round % 4) switch
                        {
                            0 => 0.125f,
                            1 => random.Next(2) == 0 ? 0f : -0f,
                            2 => (float)((random.NextDouble() - 0.5) * 1e6),
                            _ => (float)(random.NextDouble() - 0.3),
                        };
                    }

                    var expected = new float[rows * columns];
                    var actual = new float[rows * columns];
                    JpegXlForwardTransform.ForwardDctScalar(samples, stride, rows, columns, expected, new float[rows * columns]);
                    JpegXlForwardTransform.ForwardDct(samples, stride, rows, columns, actual, new float[rows * columns]);
                    Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlQuantizationCostMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(191);
        float[] specials = [0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon, -float.Epsilon, 1e30f, -1e30f, 3e9f, -3e9f, 2.5e7f, 1.6777215e7f];
        (int Rows, int Columns)[] shapes = [(8, 8), (8, 16), (16, 16), (16, 32), (32, 32), (8, 64), (32, 64), (64, 64)];
        foreach (var (rows, columns) in shapes)
        {
            var size = rows * columns;
            for (var round = 0; round < 40; round++)
            {
                var coefficients = new float[size];
                var matrix = new float[size];
                var ranks = new int[size];
                var scale = round % 7 == 0 ? 1f : (float)(0.01 + (random.NextDouble() * 4));
                for (var i = 0; i < size; i++)
                {
                    matrix[i] = (float)(0.001 + (random.NextDouble() * 3));
                    ranks[i] = random.Next(size);

                    // Quotients around the zero threshold, one, the threshold of the quarters and one half, then large ones
                    var quotient = (round % 4) switch
                    {
                        0 => (random.NextDouble() - 0.5) * 4,
                        1 => (random.Next(2) == 0 ? -1 : 1) * (0.4 + (random.NextDouble() * 1.2)),
                        2 => (random.NextDouble() - 0.5) * 1e5,
                        _ => random.Next(6) == 0 ? (random.Next(2) == 0 ? -1 : 1) * (random.Next(4) * 0.5) : random.NextDouble() - 0.5,
                    };
                    coefficients[i] = round % 3 == 0 && random.Next(12) == 0 ? specials[random.Next(specials.Length)] : (float)(quotient * matrix[i] * scale);
                }

                float[] thresholds = [(float)(0.4 + (random.NextDouble() * 0.4)), (float)(0.4 + (random.NextDouble() * 0.4)), (float)(0.4 + (random.NextDouble() * 0.4)), (float)(0.4 + (random.NextDouble() * 0.4))];
                var lowestRows = rows / 8;
                var lowestColumns = columns / 8;
                var expected = JpegXlVarDctEncoder.GetQuantizationCostScalar(coefficients, matrix, scale, ranks, rows, columns, lowestRows, lowestColumns, thresholds);
                var actual = JpegXlVarDctEncoder.GetQuantizationCost(coefficients, matrix, scale, ranks, rows, columns, lowestRows, lowestColumns, thresholds);
                Assert.Equal(BitConverter.SingleToInt32Bits(expected.Error), BitConverter.SingleToInt32Bits(actual.Error));
                Assert.Equal(BitConverter.SingleToInt32Bits(expected.Bits), BitConverter.SingleToInt32Bits(actual.Bits));
                Assert.Equal(expected.NonZeroCount, actual.NonZeroCount);
                Assert.Equal(expected.LastRank, actual.LastRank);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlCoefficientCostMatchesTheScalarReference()
    {
        var random = new Random(193);
        int[] specials = [0, 1, -1, 2, 0xFFFFFF, 0x1000000, -0x1000000, 0x1FFFFFF, 0x1000001, 0x7FFFFF80, 0x40000000, int.MaxValue, -int.MaxValue];
        for (var length = 0; length <= 70; length++)
        {
            for (var round = 0; round < 8; round++)
            {
                var values = new int[length];
                for (var i = 0; i < length; i++)
                {
                    values[i] = (round % 4) switch
                    {
                        0 => random.Next(-3, 4),
                        1 => specials[random.Next(specials.Length)],
                        2 => random.Next(-int.MaxValue, int.MaxValue),
                        _ => random.Next(4) == 0 ? random.Next(-100000, 100000) : 0,
                    };
                }

                Assert.Equal(JpegXlVarDctEncoder.GetCoefficientCostScalar(values), JpegXlVarDctEncoder.GetCoefficientCost(values));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlZeroThresholdsMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(197);
        float[] specials = [0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon, 1e30f, -1e30f];
        (int Rows, int Columns)[] shapes = [(8, 8), (8, 16), (16, 16), (16, 32), (32, 32), (8, 64), (64, 64)];
        foreach (var (rows, columns) in shapes)
        {
            var size = rows * columns;
            for (var round = 0; round < 24; round++)
            {
                var coefficients = new float[size];
                var luma = new float[size];
                var matrix = new float[size];
                var quantized = new int[size];
                var dequantized = new float[size];
                var scale = (float)(0.01 + (random.NextDouble() * 4));
                var factor = (float)((random.NextDouble() - 0.5) * 2);
                for (var i = 0; i < size; i++)
                {
                    matrix[i] = (float)(0.001 + (random.NextDouble() * 3));
                    quantized[i] = round % 5 == 0 && random.Next(3) == 0 ? 0 : random.Next(-2, 3);
                    dequantized[i] = (float)(random.NextDouble() - 0.5);
                    luma[i] = round % 3 == 0 && random.Next(16) == 0 ? specials[random.Next(specials.Length)] : (float)((random.NextDouble() - 0.5) * matrix[i] * scale);
                    var quotient = (random.Next(2) == 0 ? -1 : 1) * (0.3 + (random.NextDouble() * 0.6));
                    coefficients[i] = round % 3 == 0 && random.Next(16) == 0 ? specials[random.Next(specials.Length)] : (float)(quotient * matrix[i] * scale);
                }

                float[] thresholds = [(float)(0.4 + (random.NextDouble() * 0.4)), (float)(0.4 + (random.NextDouble() * 0.4)), (float)(0.4 + (random.NextDouble() * 0.4)), (float)(0.4 + (random.NextDouble() * 0.4))];
                var isLuma = round % 2 == 0;
                var expectedQuantized = quantized.ToArray();
                var actualQuantized = quantized.ToArray();
                float[] expectedDequantized = isLuma ? dequantized.ToArray() : [];
                float[] actualDequantized = isLuma ? dequantized.ToArray() : [];
                JpegXlVarDctEncoder.ZeroBelowThresholdsScalar(coefficients, isLuma ? default : luma, factor, matrix, scale, rows, columns, thresholds, expectedQuantized, expectedDequantized);
                JpegXlVarDctEncoder.ZeroBelowThresholds(coefficients, isLuma ? default : luma, factor, matrix, scale, rows, columns, thresholds, actualQuantized, actualDequantized);
                Assert.Equal(expectedQuantized, actualQuantized);
                Assert.Equal(Array.ConvertAll(expectedDequantized, BitConverter.SingleToInt32Bits), Array.ConvertAll(actualDequantized, BitConverter.SingleToInt32Bits));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlDequantizationMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(182);
        for (var round = 0; round < 3000; round++)
        {
            // Every length up to two blocks (remainders included); quantized values around the bias cases and extremes
            var size = round < 200 ? round % 131 : 64 << (round % 4);
            int Quantized() => (round % 7) switch
            {
                0 => random.Next(-3, 4),
                1 => random.Next(2) == 0 ? int.MaxValue - random.Next(3) : int.MinValue + random.Next(3),
                _ => random.Next(-300, 301),
            };

            var quantized = new int[3][];
            var matrices = new float[3][];
            for (var c = 0; c < 3; c++)
            {
                quantized[c] = new int[size];
                matrices[c] = new float[size];
                for (var k = 0; k < size; k++)
                {
                    quantized[c][k] = Quantized();
                    matrices[c][k] = (float)(random.NextDouble() * (round % 5 == 0 ? 1e-6 : 4)) * (round % 11 == 0 ? -1 : 1);
                }
            }

            var steps = new JpegXlVarDctDecoder.DequantizationSteps(
                StepY: (float)random.NextDouble() * 3,
                StepX: (float)random.NextDouble(),
                StepB: (float)random.NextDouble() * 2,
                CorrelationX: (float)(random.NextDouble() - 0.5),
                CorrelationB: round % 3 == 0 ? 0 : (float)random.NextDouble(),
                BiasX: (float)random.NextDouble(),
                BiasY: (float)random.NextDouble(),
                BiasB: round % 13 == 0 ? 0 : (float)random.NextDouble(),
                BiasNumerator: (float)random.NextDouble());
            var expected = new float[3][];
            var actual = new float[3][];
            for (var c = 0; c < 3; c++)
            {
                expected[c] = new float[size];
                actual[c] = new float[size];
            }

            JpegXlVarDctDecoder.DequantizeScalar(quantized[0], quantized[1], quantized[2], matrices[0], matrices[1], matrices[2], steps, expected[0], expected[1], expected[2]);
            JpegXlVarDctDecoder.Dequantize(quantized[0], quantized[1], quantized[2], matrices[0], matrices[1], matrices[2], steps, actual[0], actual[1], actual[2]);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[c], BitConverter.SingleToInt32Bits));
            }

            JpegXlVarDctDecoder.DequantizeScalar(quantized[2], matrices[2], steps.StepB, steps.BiasB, steps.BiasNumerator, expected[2]);
            JpegXlVarDctDecoder.Dequantize(quantized[2], matrices[2], steps.StepB, steps.BiasB, steps.BiasNumerator, actual[2]);
            Assert.Equal(Array.ConvertAll(expected[2], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[2], BitConverter.SingleToInt32Bits));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlModularResidualsMatchTheScalarReference()
    {
        var random = new Random(186);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(JpegXlModularResidualsMatchTheScalarReference));
        for (var round = 0; round < 600; round++)
        {
            // Pixel values, signed values near the limit of the 32-bit sums, and any value (the scalar 64-bit path)
            var width = round < 60 ? 1 + (round % 20) : random.Next(1, 70);
            var height = random.Next(1, 8);
            using var channel = new JpegXlModularChannel(width, height, 0, 0);
            channel.Allocate(scope);
            var samples = channel.Samples;
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (round % 4) switch
                {
                    0 => random.Next(256),
                    1 => random.Next(-(1 << 26) + 1, 1 << 26),
                    2 => random.Next(2) == 0 ? int.MaxValue - random.Next(4) : int.MinValue + random.Next(4),
                    _ => random.Next(-70000, 70000),
                };
            }

            if (round % 4 == 1 && samples.Length > 1)
            {
                samples[random.Next(samples.Length)] = (1 << 26) - 1;
                samples[random.Next(samples.Length)] = -(1 << 26) + 1;
            }

            for (var predictor = 0; predictor < JpegXlMaTree.PredictorCount; predictor++)
            {
                var expected = new uint[samples.Length];
                var actual = new uint[samples.Length];
                JpegXlModularEncoder.ComputeResidualsScalar(channel, predictor, expected, scope);
                JpegXlModularEncoder.ComputeResiduals(channel, predictor, actual, scope);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXrRowsMatchTheScalarReference()
    {
        var random = new Random(189);
        for (var round = 0; round < 500; round++)
        {
            // Samples of 8 or 16 bits, and any integer: the sums of a malformed file overflow alike
            var width = round < 40 ? round : random.Next(1, 200);
            var limit = (round % 3) switch { 0 => 300, 1 => 70_000, _ => int.MaxValue };
            var expected = new int[3][];
            for (var c = 0; c < 3; c++)
            {
                expected[c] = new int[width];
                for (var x = 0; x < width; x++)
                {
                    expected[c][x] = random.Next(-limit, limit);
                }
            }

            int[][] actual = [[.. expected[0]], [.. expected[1]], [.. expected[2]]];
            JpegXrRowReader.InvertColorsScalar(expected[0], expected[1], expected[2]);
            JpegXrRowReader.InvertColors(actual[0], actual[1], actual[2]);
            Assert.Equal(expected, actual);

            var (bias, rightShift, leftShift) = (random.Next(-300, 300_000), random.Next(5), random.Next(17));
            JpegXrRowReader.ScaleScalar(expected[0], bias, rightShift, leftShift);
            JpegXrRowReader.Scale(actual[0], bias, rightShift, leftShift);
            Assert.Equal(expected[0], actual[0]);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlIntegerRowsMatchTheScalarReference()
    {
        var random = new Random(188);
        for (var round = 0; round < 1500; round++)
        {
            // Samples in range, out of range on both sides, and other bit depths (scaled, never vectorized)
            var width = round < 80 ? round : random.Next(1, 200);
            var max = round % 5 == 4 ? (1 << random.Next(1, 17)) - 1 : byte.MaxValue;
            var alphaMax = (round % 3) switch
            {
                0 => 0,
                1 => byte.MaxValue,
                _ => (1 << random.Next(1, 17)) - 1,
            };
            int Sample(int largest) => round % 2 == 0 ? random.Next(largest + 1) : random.Next(-300, largest + 300);
            var channels = new int[4][];
            for (var c = 0; c < 4; c++)
            {
                channels[c] = new int[width];
                for (var x = 0; x < width; x++)
                {
                    channels[c][x] = Sample(c == 3 ? Math.Max(alphaMax, 1) : max);
                }
            }

            var expected = new byte[width * 3];
            var actual = new byte[width * 3];
            JpegXlDecoder.WriteRgb24RowScalar(channels[0], channels[1], channels[2], max, expected);
            JpegXlDecoder.WriteRgb24Row(channels[0], channels[1], channels[2], max, actual);
            Assert.Equal(expected, actual);

            expected = new byte[width * 4];
            actual = new byte[width * 4];
            JpegXlDecoder.WriteRgba32RowScalar(channels[0], channels[1], channels[2], channels[3], max, alphaMax, expected);
            JpegXlDecoder.WriteRgba32Row(channels[0], channels[1], channels[2], channels[3], max, alphaMax, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlVerticalUnsqueezeMatchesTheScalarReference()
    {
        var random = new Random(191);
        for (var round = 0; round < 3000; round++)
        {
            // Monotonic and non-monotonic neighborhoods, equal values, and 32-bit extremes whose sums need 64 bits
            var length = round < 80 ? round : random.Next(1, 200);
            var rows = new int[4][];
            for (var r = 0; r < 4; r++)
            {
                rows[r] = new int[length];
            }

            for (var x = 0; x < length; x++)
            {
                switch (round % 5)
                {
                    case 0:
                        var start = random.Next(-1000, 1000);
                        var step = random.Next(-40, 41);
                        rows[0][x] = start;
                        rows[1][x] = start + step + random.Next(-3, 4);
                        rows[2][x] = start + (2 * step) + random.Next(-3, 4);
                        break;

                    case 1:
                        rows[0][x] = rows[1][x] = rows[2][x] = random.Next(-5, 5);
                        break;

                    case 2:
                        rows[0][x] = random.Next(2) == 0 ? int.MaxValue - random.Next(3) : int.MinValue + random.Next(3);
                        rows[1][x] = random.Next(int.MinValue, int.MaxValue);
                        rows[2][x] = random.Next(2) == 0 ? int.MaxValue : int.MinValue;
                        break;

                    default:
                        rows[0][x] = random.Next(-300, 300);
                        rows[1][x] = random.Next(-300, 300);
                        rows[2][x] = random.Next(-300, 300);
                        break;
                }

                rows[3][x] = round % 5 == 2 ? random.Next(int.MinValue, int.MaxValue) : random.Next(-50, 50);
            }

            var expectedFirst = new int[length];
            var expectedSecond = new int[length];
            var actualFirst = new int[length];
            var actualSecond = new int[length];
            JpegXlModularTransform.UnsqueezeRowsScalar(rows[0], rows[1], rows[2], rows[3], expectedFirst, expectedSecond);
            JpegXlModularTransform.UnsqueezeRows(rows[0], rows[1], rows[2], rows[3], actualFirst, actualSecond);
            Assert.Equal(expectedFirst, actualFirst);
            Assert.Equal(expectedSecond, actualSecond);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlUpsamplingMatchesTheScalarReferenceBitForBit(int factor)
    {
        var random = new Random(192 + factor);
        for (var round = 0; round < 600; round++)
        {
            // Every width up to 24 (the edges, the vector body and its tails), then larger ones, and targets cropped on both sides
            var width = round < 24 ? round + 1 : random.Next(1, 70);
            var height = random.Next(1, 7);
            var stride = width + random.Next(3);
            var targetWidth = round % 3 == 0 ? width * factor : random.Next(1, (width * factor) + 1);
            var targetHeight = round % 4 == 0 ? height * factor : random.Next(1, (height * factor) + 1);
            var source = new float[(stride * (height - 1)) + width];
            for (var i = 0; i < source.Length; i++)
            {
                source[i] = (round % 5) switch
                {
                    0 => random.Next(4) == 0 ? -0f : 0f,
                    1 => (float)random.NextDouble() * 1e-38f,
                    2 => (float)((random.NextDouble() - 0.5) * 1e30),
                    _ => (float)(random.NextDouble() - 0.25),
                };
            }

            var kernels = new float[factor * factor * 25];
            for (var i = 0; i < kernels.Length; i++)
            {
                kernels[i] = (float)((random.NextDouble() * 0.3) - 0.05);
            }

            var expected = new float[targetWidth * targetHeight];
            var actual = new float[targetWidth * targetHeight];
            JpegXlUpsampler.UpsampleScalar(source, stride, width, height, factor, kernels, expected, targetWidth, targetHeight, TestContext.Current.CancellationToken);
            JpegXlUpsampler.Upsample(source, stride, width, height, factor, kernels, actual, targetWidth, targetHeight, TestContext.Current.CancellationToken);
            Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlNoiseHighPassMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(195);
        for (var round = 0; round < 1000; round++)
        {
            // Every width up to 24 (the edges, the vector body and its tails), then larger ones
            var width = round < 24 ? round + 1 : random.Next(1, 90);
            var height = random.Next(1, 8);
            var plane = new float[width * height];
            for (var i = 0; i < plane.Length; i++)
            {
                plane[i] = (round % 4) switch
                {
                    0 => random.Next(4) == 0 ? -0f : 0f,
                    1 => (float)((random.NextDouble() - 0.5) * 1e30),
                    _ => 1f + (float)random.NextDouble(),
                };
            }

            var expected = new float[plane.Length];
            var actual = new float[plane.Length];
            for (var y = 0; y < height; y++)
            {
                // The rows that the filter reads, or more
                var firstRow = random.Next(0, Math.Max(0, y - 2) + 1);
                JpegXlNoise.HighPassRowScalar(plane, 0, expected.AsSpan(y * width, width), width, height, y);
                JpegXlNoise.HighPassRow(plane.AsSpan(firstRow * width), firstRow, actual.AsSpan(y * width, width), width, height, y);
            }

            Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlCanvasRowsMatchTheScalarReference()
    {
        var random = new Random(189);
        float[] special = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, -0f, 0f, 1f, 254.5f / 255, 0.5f / 255, 1e30f, -1e30f, float.Epsilon];
        for (var round = 0; round < 1500; round++)
        {
            // Samples in range (rounding ties included), slightly and far out of range, and non-finite values
            var width = round < 80 ? round : random.Next(1, 200);
            var channels = new float[4][];
            for (var c = 0; c < 4; c++)
            {
                channels[c] = new float[width];
                for (var x = 0; x < width; x++)
                {
                    channels[c][x] = (round % 4) switch
                    {
                        0 => random.Next(256) / 255f,
                        1 => (float)((random.NextDouble() * 1.4) - 0.2),
                        2 => special[random.Next(special.Length)],
                        _ => (random.Next(512) + 0.5f) / 510f,
                    };
                }
            }

            foreach (var hasAlphaFormat in new[] { false, true })
            {
                foreach (var hasAlpha in new[] { false, true })
                {
                    var length = width * (hasAlphaFormat ? 4 : 3);
                    var expected = new byte[length];
                    var actual = new byte[length];
                    JpegXlDecoder.WriteCanvasRowScalar(channels[0], channels[1], channels[2], channels[3], hasAlphaFormat, hasAlpha, expected);
                    JpegXlDecoder.WriteCanvasRow(channels[0], channels[1], channels[2], channels[3], hasAlphaFormat, hasAlpha, actual);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlColorMatricesMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(185);
        for (var round = 0; round < 2000; round++)
        {
            var length = round < 100 ? round : random.Next(1, 300);
            var channels = new float[3][];
            for (var c = 0; c < 3; c++)
            {
                channels[c] = new float[length];
                for (var i = 0; i < length; i++)
                {
                    // XYB and YCbCr ranges, with zeros, signed zeros, values far out of range and subnormal values
                    channels[c][i] = (round % 5) switch
                    {
                        0 => random.Next(2) == 0 ? 0f : -0f,
                        1 => (float)((random.NextDouble() - 0.5) * 1e5),
                        2 => (float)random.NextDouble() * 1e-40f,
                        _ => (float)(random.NextDouble() - 0.5),
                    };
                }
            }

            var matrix = new float[9];
            for (var i = 0; i < matrix.Length; i++)
            {
                matrix[i] = (float)((random.NextDouble() - 0.3) * 12);
            }

            float[] biasRoot = [(float)random.NextDouble() * 0.2f, (float)random.NextDouble() * 0.2f, (float)random.NextDouble() * 0.2f];
            float[] bias = [-biasRoot[0] * biasRoot[0] * biasRoot[0], -biasRoot[1] * biasRoot[1] * biasRoot[1], -biasRoot[2] * biasRoot[2] * biasRoot[2]];
            var expected = Array.ConvertAll(channels, c => c.ToArray());
            var actual = Array.ConvertAll(channels, c => c.ToArray());
            JpegXlOutputColor.XybToLinearScalar(expected[0], expected[1], expected[2], matrix, biasRoot, bias);
            JpegXlOutputColor.XybToLinear(actual[0], actual[1], actual[2], matrix, biasRoot, bias);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[c], BitConverter.SingleToInt32Bits));
            }

            expected = Array.ConvertAll(channels, c => c.ToArray());
            actual = Array.ConvertAll(channels, c => c.ToArray());
            JpegXlColorTransform.YCbCrToRgbScalar(expected[0], expected[1], expected[2]);
            JpegXlColorTransform.YCbCrToRgb(actual[0], actual[1], actual[2]);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[c], BitConverter.SingleToInt32Bits));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlSrgbTransferMatchesTheScalarReferenceBitForBit()
    {
        var random = new Random(186);
        for (var round = 0; round < 2000; round++)
        {
            var length = round < 100 ? round : random.Next(1, 300);
            var samples = new float[length];
            for (var i = 0; i < length; i++)
            {
                // Linear samples of both segments and of both signs, with zeros, the limit of the segments, values far out
                // of range, infinities, subnormal values, and every exponent around the table of the vector paths (2^-9
                // to 2^6), in runs that leave it
                samples[i] = (round % 7) switch
                {
                    0 => random.Next(4) switch
                    {
                        0 => 0f,
                        1 => -0f,
                        2 => float.PositiveInfinity,
                        _ => float.NegativeInfinity,
                    },
                    1 => (float)((random.NextDouble() - 0.5) * 1e30),
                    2 => (float)random.NextDouble() * 1e-40f,
                    3 => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(0.0031308f) + random.Next(-3, 4)),
                    4 => (float)((random.NextDouble() - 0.5) * 0.01),
                    5 => MathF.ScaleB(1 + (float)random.NextDouble(), random.Next(-12, 9)) * (random.Next(2) == 0 ? 1 : -1),
                    _ => (float)((random.NextDouble() * 1.4) - 0.2),
                };
            }

            var expected = samples.ToArray();
            var actual = samples.ToArray();
            JpegXlColorTransform.LinearToSrgbScalar(expected);
            JpegXlColorTransform.LinearToSrgb(actual);
            Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlGaborishRowsMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(184);
        for (var round = 0; round < 2000; round++)
        {
            var width = round < 100 ? 1 + round : random.Next(1, 300);
            var rows = new float[3][];
            for (var r = 0; r < 3; r++)
            {
                rows[r] = new float[width + 2];
                for (var i = 0; i < rows[r].Length; i++)
                {
                    rows[r][i] = (round % 4) switch
                    {
                        0 => -0f,
                        1 => (float)random.NextDouble() * 1e-30f,
                        2 => (float)((random.NextDouble() - 0.5) * 1e6),
                        _ => (float)random.NextDouble(),
                    };
                }
            }

            var side = (float)random.NextDouble() * 0.2f;
            var corner = (float)random.NextDouble() * 0.1f;
            var scale = 1f / (1f + (4f * (side + corner)));
            var expected = new float[width];
            var actual = new float[width];
            JpegXlRestorationFilters.GaborishRowScalar(rows[0], rows[1], rows[2], scale, side * scale, corner * scale, expected);
            JpegXlRestorationFilters.GaborishRow(rows[0], rows[1], rows[2], scale, side * scale, corner * scale, actual);
            Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlEdgePreservingFilterRowsMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(183);
        for (var round = 0; round < 1500; round++)
        {
            var width = round < 120 ? 1 + (round % 40) : random.Next(1, 200);
            var step = round % 3;
            var neighbors = JpegXlRestorationFilters.GetNeighbors(step);
            var patch = JpegXlRestorationFilters.GetPatch(step);
            var directions = JpegXlRestorationFilters.GetDirections(step);
            var border = step switch
            {
                0 => 3,
                1 => 2,
                _ => 1,
            };
            var paddedWidth = width + (2 * border);

            // The rows of a ring are in any order: the ring turns, and the frame is mirrored at its top and bottom
            var rowCount = (2 * border) + 1;
            var order = Enumerable.Range(0, rowCount).OrderBy(_ => random.Next()).ToArray();
            var rowOffsets = Array.ConvertAll(order, r => (r * paddedWidth) + border);
            var channelLength = (rowCount * paddedWidth) + random.Next(3);

            // Smooth, noisy, flat (equal samples: zero differences) and extreme planes
            var samples = new float[3 * channelLength];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (round % 4) switch
                {
                    0 => 0.25f,
                    1 => (float)random.NextDouble() * 1e-3f,
                    2 => (float)((random.NextDouble() - 0.5) * 1e4),
                    _ => (float)random.NextDouble(),
                };
            }

            var parameters = new JpegXlRestorationFilters.EdgePreservingStep(
                SigmaScale: (float)random.NextDouble() * 2,
                BorderScale: (float)random.NextDouble() * 3,
                ScaleX: (float)random.NextDouble() * 40,
                ScaleY: (float)random.NextDouble() * 2,
                ScaleB: (float)random.NextDouble());

            // The distance of the samples of the rows a neighbor reads to their neighbor in each direction: the sum of the
            // absolute differences over the patch, weighted by channel, from the deepest direction above the row to the row
            var deepest = 0;
            for (var d = 0; d < directions.Length; d += 2)
            {
                deepest = Math.Max(deepest, directions[d]);
            }

            var directionLength = (deepest + 1) * paddedWidth;
            var distances = new float[directions.Length / 2 * directionLength];
            for (var d = 0; d < directions.Length / 2; d++)
            {
                int dy = directions[d * 2], dx = directions[(d * 2) + 1];
                for (var y = -deepest; y <= 0; y++)
                {
                    for (var x = Math.Min(0, -dx); x <= width - 1 + Math.Max(0, -dx); x++)
                    {
                        Span<float> sums = [0, 0, 0];
                        for (var c = 0; c < 3; c++)
                        {
                            for (var k = 0; k < patch.Length; k += 2)
                            {
                                var sample = samples[(c * channelLength) + rowOffsets[border + y + patch[k]] + x + patch[k + 1]];
                                var neighbor = samples[(c * channelLength) + rowOffsets[border + y + patch[k] + dy] + x + patch[k + 1] + dx];
                                sums[c] += MathF.Abs(sample - neighbor);
                            }
                        }

                        distances[(d * directionLength) + ((y + deepest) * paddedWidth) + border + x] = (sums[0] * parameters.ScaleX) + (sums[1] * parameters.ScaleY) + (sums[2] * parameters.ScaleB);
                    }
                }
            }

            // A neighbor reads the distance in its direction, or the distance of the neighbor in the opposite direction
            var distanceOffsets = new int[neighbors.Length / 2];
            for (var i = 0; i < distanceOffsets.Length; i++)
            {
                int d = 0, rowShift = 0, columnShift = 0;
                for (; d < directions.Length / 2; d++)
                {
                    if (directions[d * 2] == neighbors[i * 2] && directions[(d * 2) + 1] == neighbors[(i * 2) + 1])
                        break;

                    if (directions[d * 2] == -neighbors[i * 2] && directions[(d * 2) + 1] == -neighbors[(i * 2) + 1])
                    {
                        rowShift = -directions[d * 2];
                        columnShift = -directions[(d * 2) + 1];
                        break;
                    }
                }

                distanceOffsets[i] = (d * directionLength) + ((rowShift + deepest) * paddedWidth) + border + columnShift;
            }

            // Inverse strengths: blocks the filter leaves, and others
            var sigmaRow = new float[(width + 7) / 8];
            for (var i = 0; i < sigmaRow.Length; i++)
            {
                sigmaRow[i] = random.Next(5) == 0 ? -10 : (float)(-random.NextDouble() * 4);
            }

            var isBorderRow = random.Next(2) == 0;
            var initial = new float[width];
            for (var i = 0; i < width; i++)
            {
                initial[i] = (float)random.NextDouble();
            }

            var expected = new[] { initial.ToArray(), initial.ToArray(), initial.ToArray() };
            var actual = new[] { initial.ToArray(), initial.ToArray(), initial.ToArray() };
            var row = new JpegXlRestorationFilters.EdgePreservingRow(samples, channelLength, rowOffsets, neighbors, patch, distances, distanceOffsets, sigmaRow, isBorderRow, parameters);
            JpegXlRestorationFilters.FilterRowScalar(row, expected[0], expected[1], expected[2]);
            JpegXlRestorationFilters.FilterRow(row, actual[0], actual[1], actual[2]);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[c], BitConverter.SingleToInt32Bits));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void JpegXlEdgePreservingDistancesMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(187);
        for (var length = 0; length < 70; length++)
        {
            var first = new float[length + 3];
            var second = new float[length + 3];
            for (var i = 0; i < first.Length; i++)
            {
                first[i] = random.Next(5) == 0 ? -0f : (float)((random.NextDouble() - 0.5) * 1e3);
                second[i] = random.Next(5) == 0 ? first[i] : (float)((random.NextDouble() - 0.5) * 1e3);
            }

            var actual = new float[length];
            JpegXlRestorationFilters.AbsoluteDifferences(first.AsSpan(1), second.AsSpan(2), actual);
            for (var i = 0; i < length; i++)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(MathF.Abs(first[i + 1] - second[i + 2])), BitConverter.SingleToInt32Bits(actual[i]));
            }

            // The weighted sums over a patch of 1, 3 (scalar only) or 5 differences, at positions on either side of the start
            foreach (var patchLength in new[] { 1, 3, 5 })
            {
                var terms = new int[patchLength];
                for (var k = 0; k < patchLength; k++)
                {
                    terms[k] = random.Next(0, 6);
                }

                var channelLength = length + 8 + random.Next(3);
                var differences = new float[3 * channelLength];
                for (var i = 0; i < differences.Length; i++)
                {
                    differences[i] = random.Next(6) == 0 ? 0 : MathF.Abs(first[i % first.Length] - second[(i * 7) % second.Length]);
                }

                var start = random.Next(0, 3);
                var sums = new float[length];
                var parameters = new JpegXlRestorationFilters.EdgePreservingStep(1, 1, ScaleX: (float)random.NextDouble() * 40, ScaleY: (float)random.NextDouble() * 5, ScaleB: (float)random.NextDouble() * 4);
                JpegXlRestorationFilters.SumPatch(differences, channelLength, terms, start, parameters, sums);
                for (var i = 0; i < length; i++)
                {
                    float sumX = 0, sumY = 0, sumB = 0;
                    foreach (var term in terms)
                    {
                        sumX += differences[term + start + i];
                        sumY += differences[channelLength + term + start + i];
                        sumB += differences[(2 * channelLength) + term + start + i];
                    }

                    var expected = (sumX * parameters.ScaleX) + (sumY * parameters.ScaleY) + (sumB * parameters.ScaleB);
                    Assert.Equal(BitConverter.SingleToInt32Bits(expected), BitConverter.SingleToInt32Bits(sums[i]));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FloatSolidSourceOverMatchesTheGeneralLoop()
    {
        var random = new Random(17);
        const int Width = 37;
        const int Height = 23;
        for (var round = 0; round < 32; round++)
        {
            // Opaque, transparent and translucent pixels and paints; colors out of [0, 1], which floating-point pixels keep
            var pixels = new RgbaFloat[Width * Height];
            for (var i = 0; i < pixels.Length; i++)
            {
                var alpha = random.Next(4) switch
                {
                    0 => 0f,
                    1 => 1f,
                    _ => random.NextSingle(),
                };
                pixels[i] = new RgbaFloat((random.NextSingle() * 2) - 0.5f, random.NextSingle(), random.NextSingle() * 1.5f, alpha);
            }

            var paintAlpha = (round % 4) switch
            {
                0 => ushort.MaxValue,
                1 => (ushort)0,
                _ => (ushort)random.Next(1, ushort.MaxValue),
            };
            var paint = new Rgba64((ushort)random.Next(ushort.MaxValue + 1), (ushort)random.Next(ushort.MaxValue + 1), (ushort)random.Next(ushort.MaxValue + 1), paintAlpha);
            var center = new PointD(random.NextDouble() * Width, random.NextDouble() * Height);
            var radiusX = 2 + (random.NextDouble() * Width);
            var radiusY = 2 + (random.NextDouble() * Height);
            Assert.Equal(Draw(forceGeneral: true), Draw(forceGeneral: false));

            byte[] Draw(bool forceGeneral)
            {
                using var image = new Image<RgbaFloat>(Width, Height);
                image.Frames[0].ProcessPixelRows(pixels, static (accessor, pixels) =>
                {
                    for (var y = 0; y < accessor.Height; y++)
                    {
                        pixels.AsSpan(y * Width, Width).CopyTo(accessor.GetRowSpan(y));
                    }
                });

                FloatDrawingKernels.TestForceGeneral = forceGeneral;
                try
                {
                    image.Draw(canvas => canvas.FillEllipse(new SolidBrush(paint), center, radiusX, radiusY));
                }
                finally
                {
                    FloatDrawingKernels.TestForceGeneral = false;
                }

                var result = new byte[Width * Height * 16];
                image.Frames[0].CopyPixelBytesTo(result);
                return result;
            }
        }
    }

    public static TheoryData<PixelFormat, ResamplingFilter, ResizeWorkingSpace> ResizeCases()
    {
        var data = new TheoryData<PixelFormat, ResamplingFilter, ResizeWorkingSpace>();
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Rgba64, PixelFormat.Gray16 })
        {
            foreach (var filter in new[] { ResamplingFilter.NearestNeighbor, ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
            {
                data.Add(format, filter, ResizeWorkingSpace.Encoded);
            }

            data.Add(format, ResamplingFilter.Bicubic, ResizeWorkingSpace.LinearSrgb);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ResizeCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ResizeVectorizedPassesMatchTheScalarLoops(PixelFormat format, ResamplingFilter filter, ResizeWorkingSpace workingSpace)
    {
        var random = new Random((int)format);
        (int Width, int Height, int TargetWidth, int TargetHeight)[] sizes = [(37, 23, 11, 9), (37, 23, 80, 51), (5, 64, 3, 7), (64, 5, 129, 2), (1, 9, 4, 4), (101, 77, 100, 76)];
        foreach (var (width, height, targetWidth, targetHeight) in sizes)
        {
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            random.NextBytes(bytes);
            var options = new ResizeOptions(targetWidth, targetHeight) { Mode = ResizeMode.Stretch, Filter = filter, WorkingSpace = workingSpace, AllowUpscaling = true };
            var expected = Resize(bytes, forceScalar: true);
            var actual = Resize(bytes, forceScalar: false);
            Assert.Equal(expected, actual);

            // Opaque pixels are filtered as their colors
            if (MakeOpaque(format, bytes))
            {
                Assert.Equal(Resize(bytes, forceScalar: true), Resize(bytes, forceScalar: false));
            }

            byte[] Resize(byte[] source, bool forceScalar)
            {
                using var image = ImportBytes(format, source, width, height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    image.Resize(options);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(format)];
                image.Frames[0].CopyPixelBytesTo(result);
                return result;
            }
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DyadicResizeMatchesTheDoublePrecisionPath(PixelFormat format)
    {
        // Every width of the loops and of their tails, and all the windows of 1 to 8 taps whose sums are exact in float
        var random = new Random((int)format);
        (int Source, int Output)[] axes = [(1, 2), (2, 1), (2, 4), (4, 2), (3, 6), (6, 3), (10, 5), (7, 14), (9, 18), (22, 11), (32, 16), (16, 32), (37, 74), (74, 37), (5, 5), (12, 48), (48, 12), (64, 8), (8, 64)];
        var supported = 0;
        foreach (var filter in new[] { ResamplingFilter.Box, ResamplingFilter.Bilinear })
        {
            foreach (var (width, targetWidth) in axes)
            {
                foreach (var (height, targetHeight) in axes)
                {
                    var options = new ResizeOptions(targetWidth, targetHeight) { Mode = ResizeMode.Stretch, Filter = filter, AllowUpscaling = true };
                    using (var plan = new ResizePlan(ResizeGeometry.Compute(new Size(width, height), options), filter, ResizeWorkingSpace.Encoded, format))
                    {
                        plan.Prepare(AllocationScope.Create(configuration: null));
                        supported += plan.IsDyadic ? 1 : 0;

                        // Doubling and halving always take this path
                        if (width != height && (targetWidth == width * 2 || width == targetWidth * 2) && (targetHeight == height * 2 || height == targetHeight * 2))
                        {
                            Assert.Equal(Resampler.IsFmaAccelerated && Vector128.IsHardwareAccelerated, plan.IsDyadic);
                        }
                    }

                    for (var content = 0; content < 4; content++)
                    {
                        var bytes = new byte[width * height * 4];
                        random.NextBytes(bytes);
                        for (var i = 0; i < bytes.Length; i += 4)
                        {
                            // Alphas of every value, of 0 and 255, close to 0, then the same alpha for all the pixels (many ties)
                            bytes[i + 3] = content switch
                            {
                                0 => bytes[i + 3],
                                1 => bytes[i + 3] < 128 ? (byte)0 : byte.MaxValue,
                                2 => (byte)(bytes[i + 3] % 3),
                                _ => 77,
                            };
                        }

                        Assert.Equal(Resize(forceScalar: true), Resize(forceScalar: false));

                        byte[] Resize(bool forceScalar)
                        {
                            using var image = ImportBytes(format, bytes, width, height);
                            Resampler.TestForceScalar = forceScalar;
                            try
                            {
                                image.Resize(options);
                            }
                            finally
                            {
                                Resampler.TestForceScalar = false;
                            }

                            var result = new byte[targetWidth * targetHeight * 4];
                            image.Frames[0].CopyPixelBytesTo(result);
                            return result;
                        }
                    }
                }
            }
        }

        Assert.Equal(Resampler.IsFmaAccelerated && Vector128.IsHardwareAccelerated, supported > 500);
    }

    [Fact]
    public void DyadicResizeRoundsEveryQuotientNextToATieAsTheDoublePrecisionPath()
    {
        // Every sum of the alphas (n / 128) with, for each tie k + 0.5, the closest colors below and at or above it
        const int One = 1 << DyadicResampler.MaxFractionBits;
        var differences = 0;
        for (var n = 1; n <= byte.MaxValue * One; n++)
        {
            for (var k = 0; k < byte.MaxValue; k++)
            {
                var above = (((2 * k) + 1) * n + 1) / 2;
                var below = above - 1;
                var actual = DyadicResampler.Unpremultiply(Vector128.Create(below / (float)One, above / (float)One, 255f * n / One, n / (float)One));
                var expected = n < One / 2
                    ? Vector128<int>.Zero
                    : Vector128.Create(Round(below, n), Round(above, n), byte.MaxValue, (n + (One / 2)) / One);
                if (actual != expected || ((2 * below) + n) / (2 * n) != Round(below, n) || ((2 * above) + n) / (2 * n) != Round(above, n))
                {
                    differences++;
                }
            }
        }

        Assert.Equal(0, differences);

        static int Round(int color, int alpha) => (int)Math.Floor((color / (double)One / (alpha / (double)One)) + WorkingSamples.RoundingOffset);
    }

    [Theory]
    [InlineData(ResamplingFilter.Bicubic, 32, 64)] // negative weights
    [InlineData(ResamplingFilter.Hermite, 32, 64)] // 2 x 5 fractional bits
    [InlineData(ResamplingFilter.Bilinear, 32, 96)] // thirds
    [InlineData(ResamplingFilter.Box, 96, 32)]
    [InlineData(ResamplingFilter.Box, 128, 8)] // 16 taps
    public void TheWeightsWhoseSumsAreNotExactKeepTheDoublePrecisionPath(ResamplingFilter filter, int source, int output)
    {
        var geometry = ResizeGeometry.Compute(new Size(source, source), new ResizeOptions(output, output) { Mode = ResizeMode.Stretch, Filter = filter, AllowUpscaling = true });
        using var plan = new ResizePlan(geometry, filter, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32);
        plan.Prepare(AllocationScope.Create(configuration: null));
        Assert.False(plan.IsDyadic);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ResampleHorizontalMatchesTheScalarLoopBitForBit(int channels)
    {
        // Doubles, not rounded samples: the interleaved loops must keep the exact summation order of every output sample.
        // Output lengths that are not multiples of the pixels of an iteration leave tails; downscales give windows of
        // different lengths, padded with zero weights after them, or before them at the right edge; small sources give
        // padded windows longer than the source (whose samples after the last used column are read, and must be finite).
        // Every term is added with a fused multiply-add: the sums must differ from those of separate multiplications and
        // additions somewhere.
        var random = new Random(channels);
        var fusedDiffers = 0;
        (int Source, int Output)[] sizes = [(1, 1), (2, 5), (7, 3), (37, 11), (37, 80), (101, 100), (300, 7), (64, 129), (3, 30), (9, 17), (50, 19), (1000, 9), (5, 23), (20, 15)];
        var group = Resampler.GetHorizontalWeightsGroup(channels);
        foreach (var filter in new[] { ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
        {
            foreach (var (sourceLength, outputLength) in sizes)
            {
                var axis = ResampleAxis.FullExtent(sourceLength, outputLength);
                using var weights = ResampleWeights.Create(AllocationScope.Create(configuration: null), axis, filter);
                using var padded = group is 0 ? ResampleWeights.Create(AllocationScope.Create(configuration: null), axis, filter) : ResampleWeights.CreatePadded(AllocationScope.Create(configuration: null), axis, filter, group);
                Assert.Equal(weights.First, padded.First);
                Assert.Equal(weights.Last, padded.Last);
                var working = new double[(Math.Max(padded.PaddedSourceLength, weights.Last - weights.First + 1) * channels) + 1];
                for (var i = 0; i < working.Length; i++)
                {
                    working[i] = (random.NextDouble() * 70000) - 3000;
                }

                // The output is followed by values that the loops must not overwrite
                var expected = new double[outputLength * channels];
                var actual = new double[(outputLength * channels) + 8];
                actual.AsSpan(expected.Length).Fill(-1);
                Resampler.ResampleHorizontalScalar(working, expected, weights, channels);
                for (var dx = 0; dx < outputLength; dx++)
                {
                    var taps = weights.GetWeights(dx);
                    var start = (weights.GetStart(dx) - weights.First) * channels;
                    for (var c = 0; c < channels; c++)
                    {
                        var fused = 0d;
                        var unfused = 0d;
                        for (var k = 0; k < taps.Length; k++)
                        {
                            fused = Math.FusedMultiplyAdd(taps[k], working[start + (k * channels) + c], fused);
                            unfused += taps[k] * working[start + (k * channels) + c];
                        }

                        Assert.Equal(BitConverter.DoubleToInt64Bits(fused), BitConverter.DoubleToInt64Bits(expected[(dx * channels) + c]));
                        fusedDiffers += BitConverter.DoubleToInt64Bits(fused) == BitConverter.DoubleToInt64Bits(unfused) ? 0 : 1;
                    }
                }

                Resampler.ResampleHorizontal(working, actual.AsSpan(0, expected.Length), padded, channels);
                for (var i = 0; i < expected.Length; i++)
                {
                    Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i]), BitConverter.DoubleToInt64Bits(actual[i]));
                }

                Assert.All(actual[expected.Length..], value => Assert.Equal(-1, value));
                if (padded.Group == 1)
                {
                    // The scalar loop reads the weights of the windows from the padded table too
                    Resampler.ResampleHorizontalScalar(working, actual, padded, channels);
                    for (var i = 0; i < expected.Length; i++)
                    {
                        Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i]), BitConverter.DoubleToInt64Bits(actual[i]));
                    }
                }
            }
        }

        Assert.True(fusedDiffers > 100, $"{fusedDiffers} sums differ from separate multiplications and additions");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FixedPointHorizontalPassMatchesTheScalarLoop(int channels)
    {
        // The windows of the 8-bit integer resize, padded with zero weights, over rows of every length (tails of the loads),
        // with every intermediate precision the weights allow
        var random = new Random(channels + 40);
        var lanes = FixedPointResampler.GetLanes(channels);
        var bytesChecked = 0;
        (int Source, int Output)[] sizes = [(1, 1), (2, 5), (7, 3), (37, 11), (37, 80), (101, 100), (300, 7), (64, 129), (3, 30), (1000, 9), (5, 23)];
        foreach (var filter in new[] { ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
        {
            foreach (var (sourceLength, outputLength) in sizes)
            {
                var scope = AllocationScope.Create(configuration: null);
                var axis = ResampleAxis.FullExtent(sourceLength, outputLength);
                using var weights = ResampleWeights.Create(scope, axis, filter);
                using var table = FixedPointWeights.Create(scope, weights, channels is 1 ? FixedPointResampler.GrayTapMultiple : FixedPointResampler.ColorTapMultiple)!;
                using var vertical = FixedPointWeights.Create(scope, weights, tapMultiple: 0)!;
                var precision = FixedPointResampler.GetPrecision(table, vertical);
                Assert.InRange(precision, filter == ResamplingFilter.Bilinear ? 7 : 6, 7);

                // 8-bit samples loaded from bytes, then padded windows reading whatever follows them (zero weights)
                var bytes = new byte[(weights.Last - weights.First + 1) * channels];
                random.NextBytes(bytes);
                var working = new short[table.SourceLength * lanes];
                for (var i = 0; i < working.Length; i++)
                {
                    working[i] = (short)random.Next(short.MinValue, short.MaxValue + 1);
                }

                var expectedWorking = working.ToArray();
                Resampler.TestForceScalar = true;
                try
                {
                    FixedPointResampler.LoadRow(bytes, channels, expectedWorking);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                FixedPointResampler.LoadRow(bytes, channels, working);
                Assert.Equal(expectedWorking, working);

                // The output is followed by values that the loops must not overwrite
                var shift = FixedPointWeights.FractionBits - precision;
                var expected = new short[outputLength * lanes];
                var actual = new short[(outputLength * lanes) + 8];
                actual.AsSpan(expected.Length).Fill(-1);
                FixedPointResampler.ResampleHorizontalScalar(working, expected, table, lanes, shift);
                FixedPointResampler.ResampleHorizontal(working, actual.AsSpan(0, expected.Length), table, lanes, shift);
                Assert.Equal(expected, actual[..expected.Length]);
                Assert.All(actual[expected.Length..], value => Assert.Equal(-1, value));

                // 4-sample pixels read from their bytes (x64), when no padded window reads after the row
                if (FixedPointResampler.CanResampleBytes(table, channels, bytes.Length))
                {
                    var fromBytes = new short[(outputLength * lanes) + 8];
                    fromBytes.AsSpan(expected.Length).Fill(-1);
                    FixedPointResampler.ResampleHorizontalBytes(bytes, fromBytes.AsSpan(0, expected.Length), table, shift);
                    Assert.Equal(expected, fromBytes[..expected.Length]);
                    Assert.All(fromBytes[expected.Length..], value => Assert.Equal(-1, value));
                    bytesChecked++;
                }

                // Each window adds up to exactly 1 in fixed point
                for (var d = 0; d < outputLength; d++)
                {
                    Assert.Equal(FixedPointWeights.One, table.GetPaddedWeights(d).ToArray().Sum(weight => weight));
                }
            }
        }

        Assert.Equal(channels is 4 && FixedPointResampler.IsByteRowAccelerated, bytesChecked > 0);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FixedPointVerticalPassMatchesTheScalarLoop()
    {
        // Lengths that cover the 16- and 8-sample loops and every tail, odd and even numbers of taps (the pairs of pmaddwd),
        // windows that wrap around the ring, negative weights, and sums that saturate below 0 and above 255
        var random = new Random(77);
        const int RingSize = 7;
        for (var length = 0; length <= 70; length++)
        {
            var stride = length + random.Next(5);
            var ring = new short[RingSize * Math.Max(stride, 1)];
            for (var i = 0; i < ring.Length; i++)
            {
                ring[i] = (short)random.Next(-3000, 20000);
            }

            foreach (var count in new[] { 1, 2, 3, 6, 7 })
            {
                var weights = new short[count];
                for (var k = 0; k < count; k++)
                {
                    weights[k] = (short)random.Next(-4000, 12000);
                }

                var firstSlot = random.Next(RingSize);
                var shift = 20 - random.Next(3);
                var expected = new byte[length + 4];
                var actual = new byte[length + 4];
                expected.AsSpan(length).Fill(0xA5);
                actual.AsSpan(length).Fill(0xA5);
                FixedPointResampler.ResampleVerticalScalar(ring, stride, firstSlot, RingSize, weights, expected.AsSpan(0, length), shift);
                FixedPointResampler.ResampleVertical(ring, stride, firstSlot, RingSize, weights, actual.AsSpan(0, length), shift);
                Assert.Equal(expected, actual);
            }
        }

        // Packing 4-lane pixels into 3-sample pixels
        for (var pixels = 0; pixels <= 21; pixels++)
        {
            var source = new byte[pixels * 4];
            random.NextBytes(source);
            var packed = new byte[(pixels * 3) + 4];
            packed.AsSpan(pixels * 3).Fill(0xA5);
            FixedPointResampler.PackRgb(source, packed.AsSpan(0, pixels * 3));
            for (var p = 0; p < pixels; p++)
            {
                Assert.Equal(source.AsSpan(p * 4, 3).ToArray(), packed.AsSpan(p * 3, 3).ToArray());
            }

            Assert.All(packed[(pixels * 3)..], value => Assert.Equal(0xA5, value));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ResamplerRowAdditionsMatchTheScalarLoopsBitForBit()
    {
        // Lengths that cover the 512-, 256- and 128-bit loops and every tail; samples of both signs, zeros of both signs (the
        // first term 0 + w x turns -0 into +0), and weights that are zero or negative. Every term after the first one is a
        // fused multiply-add: the sums must differ from those of separate multiplications and additions somewhere
        var random = new Random(512);
        var fusedDiffers = 0;
        for (var length = 0; length <= 100; length++)
        {
            for (var rows = 1; rows <= 4; rows++)
            {
                var buffer = new double[(rows + 1) * length];
                for (var i = 0; i < buffer.Length; i++)
                {
                    buffer[i] = random.Next(6) switch
                    {
                        0 => 0d,
                        1 => -0d,
                        2 => random.Next(65536) * (double)random.Next(65536),
                        _ => (random.NextDouble() - 0.3) * 1e5,
                    };
                }

                var weights = new double[rows];
                var offsets = new int[rows];
                for (var t = 0; t < rows; t++)
                {
                    weights[t] = random.Next(5) == 0 ? 0 : random.NextDouble() - 0.25;
                    offsets[t] = (t + 1) * length;
                }

                foreach (var accumulate in new[] { false, true })
                {
                    var expected = new double[length];
                    for (var i = 0; i < length; i++)
                    {
                        var sum = Math.FusedMultiplyAdd(weights[0], buffer[offsets[0] + i], accumulate ? buffer[i] : 0d);
                        var unfused = (accumulate ? buffer[i] : 0d) + (weights[0] * buffer[offsets[0] + i]);
                        for (var t = 1; t < rows; t++)
                        {
                            sum = Math.FusedMultiplyAdd(weights[t], buffer[offsets[t] + i], sum);
                            unfused += weights[t] * buffer[offsets[t] + i];
                        }

                        expected[i] = sum;
                        fusedDiffers += BitConverter.DoubleToInt64Bits(sum) == BitConverter.DoubleToInt64Bits(unfused) ? 0 : 1;
                    }

                    var actual = buffer.ToArray();
                    Resampler.SetWeightedSum(actual, 0, length, offsets, weights, accumulate);
                    Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Take(length).Select(BitConverter.DoubleToInt64Bits));
                    Assert.Equal(buffer.Skip(length), actual.Skip(length));
                }

                // One row at a time: 0 + w0 x0 + w1 x1 + ...
                var accumulator = new double[length];
                var reference = new double[length];
                for (var t = 0; t < rows; t++)
                {
                    var row = buffer.AsSpan(offsets[t], length);
                    if (t == 0)
                    {
                        Resampler.SetScaled(accumulator, row, weights[t]);
                    }
                    else
                    {
                        Resampler.AddScaled(accumulator, row, weights[t]);
                    }

                    for (var i = 0; i < length; i++)
                    {
                        reference[i] = t == 0 ? 0d + (weights[t] * row[i]) : Math.FusedMultiplyAdd(weights[t], row[i], reference[i]);
                    }

                    Assert.Equal(reference.Select(BitConverter.DoubleToInt64Bits), accumulator.Select(BitConverter.DoubleToInt64Bits));
                }
            }
        }

        Assert.True(fusedDiffers > 1000, $"{fusedDiffers} sums differ from separate multiplications and additions");
    }

    [Theory]
    [InlineData((int)WorkingAlpha.None)]
    [InlineData((int)WorkingAlpha.Premultiplied)]
    [InlineData((int)WorkingAlpha.Preserved)]
    [InlineData((int)WorkingAlpha.Opaque)]
    public void WorkingSampleConversionsMatchTheScalarReference(int alphaMode)
    {
        CheckWorkingSamples<byte>((WorkingAlpha)alphaMode, byte.MaxValue);
        CheckWorkingSamples<ushort>((WorkingAlpha)alphaMode, ushort.MaxValue);

        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckWorkingSamples<TSample>(WorkingAlpha alpha, int max)
            where TSample : unmanaged
        {
            var random = new Random(max + (int)alpha);
            for (var pixels = 0; pixels <= 40; pixels++)
            {
                // Random samples, with every sample (alpha included) often 0 or the maximum
                var samples = new TSample[pixels * 4];
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = random.Next(4) switch
                    {
                        0 => 0,
                        1 => max,
                        _ => random.Next(max + 1),
                    };
                    samples[i] = typeof(TSample) == typeof(byte) ? (TSample)(object)(byte)value : (TSample)(object)(ushort)value;
                }

                // Opaque pixels give their 3 colors: nothing is written after them
                var workingLength = WorkingSamples.GetWorkingLength(samples.Length, alpha);
                var expected = new double[workingLength];
                var actual = new double[workingLength + 4];
                actual.AsSpan(workingLength).Fill(-7);
                WorkingSamples.LoadScalar<TSample>(samples, expected, alpha, transfer: 0);
                WorkingSamples.Load<TSample>(samples, actual.AsSpan(0, workingLength), alpha, transfer: 0);
                Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Take(workingLength).Select(BitConverter.DoubleToInt64Bits));
                Assert.All(actual[workingLength..], value => Assert.Equal(-7, value));

                // Filtered values: out of range, negative, around the rounding boundaries (k + 0.5 - 2^-20), and alphas
                // that round to zero or not
                var boundary = 0.5 - (1.0 / (1 << 20));
                var filtered = new double[samples.Length + 1];
                for (var i = 0; i < filtered.Length; i++)
                {
                    filtered[i] = random.Next(8) switch
                    {
                        0 => 0,
                        1 => random.Next(-2, max + 2) + boundary,
                        2 => Math.BitDecrement(random.Next(-2, max + 2) + boundary),
                        3 => (random.NextDouble() * 1.4 * max) - (0.2 * max),
                        4 => random.Next(max + 1) * (double)random.Next(max + 1),
                        5 => random.Next(4) - 1.5,
                        _ => random.NextDouble() * max,
                    };
                }

                var expectedSamples = new TSample[filtered.Length];
                var actualSamples = new TSample[filtered.Length];
                foreach (var count in new[] { samples.Length, filtered.Length })
                {
                    if (alpha != WorkingAlpha.None && count % 4 != 0)
                        continue;

                    var values = filtered.AsSpan(0, WorkingSamples.GetWorkingLength(count, alpha));
                    WorkingSamples.StoreScalar<TSample>(values, expectedSamples.AsSpan(0, count), alpha, transfer: 0, max);
                    WorkingSamples.Store<TSample>(values, actualSamples.AsSpan(0, count), alpha, transfer: 0, max);
                    Assert.Equal(expectedSamples, actualSamples);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FloatWorkingSampleStoreMatchesTheScalarReference()
    {
        var random = new Random(20261115);
        foreach (var alpha in new[] { WorkingAlpha.Opaque, WorkingAlpha.None })
        {
            for (var pixels = 0; pixels <= 21; pixels++)
            {
                // Values that round to floats in every way: ties, values beyond the range of floats, subnormals, infinities
                // and values that are not numbers
                var count = pixels * 4;
                var values = new double[WorkingSamples.GetWorkingLength(count, alpha)];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = random.Next(9) switch
                    {
                        0 => 0,
                        1 => (double)BitConverter.Int32BitsToSingle(random.Next()) + (Math.BitIncrement(1.0) - 1.0),
                        2 => 1e39 * (random.Next(2) * 2 - 1),
                        3 => 1e-42,
                        4 => double.PositiveInfinity,
                        5 => BitConverter.Int64BitsToDouble(0x7FF8_0000_1234_5678),
                        6 => -1.5e-45,
                        _ => (random.NextDouble() * 4) - 2,
                    };
                }

                var expected = new float[count];
                var actual = new float[count];
                WorkingSamples.StoreScalar<float>(values, expected, alpha, transfer: 0, max: 1);
                WorkingSamples.Store<float>(values, actual, alpha, transfer: 0, max: 1);
                Assert.Equal(expected.Select(BitConverter.SingleToInt32Bits), actual.Select(BitConverter.SingleToInt32Bits));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FloatOpacityScanMatchesTheScalarReference()
    {
        // Opaque rows with at most one other alpha, at every position: values next to 1, zeros, values that are not numbers
        var random = new Random(1115);
        float[] others = [MathF.BitDecrement(1f), MathF.BitIncrement(1f), 0f, -0f, -1f, float.NaN, float.PositiveInfinity, 2f];
        for (var length = 0; length <= 40; length++)
        {
            for (var position = -1; position < length; position++)
            {
                var row = new RgbaFloat[length];
                for (var i = 0; i < length; i++)
                {
                    row[i] = new RgbaFloat((float)random.NextDouble(), float.NaN, 1f, 1f);
                }

                if (position >= 0)
                {
                    row[position].A = others[random.Next(others.Length)];
                }

                Assert.Equal(PixelConverter.IndexOfNonOpaqueScalar<RgbaFloat>(row), PixelConverter.IndexOfNonOpaque<RgbaFloat>(row));
                Assert.Equal(position, PixelConverter.IndexOfNonOpaque<RgbaFloat>(row));
            }
        }
    }

    [Theory]
    [InlineData((int)WorkingAlpha.None)]
    [InlineData((int)WorkingAlpha.Premultiplied)]
    [InlineData((int)WorkingAlpha.Preserved)]
    [InlineData((int)WorkingAlpha.Opaque)]
    public void LinearWorkingSampleConversionsMatchTheScalarReference(int alphaMode)
    {
        var alpha = (WorkingAlpha)alphaMode;
        foreach (var transfer in (byte[])[CicpTransfer.Srgb, 1, 4, 9, 18])
        {
            CheckLoad<byte>(alpha, transfer, byte.MaxValue);
            CheckLoad<ushort>(alpha, transfer, ushort.MaxValue);
            CheckStore(alpha, transfer);
        }

        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckLoad<TSample>(WorkingAlpha alpha, byte transfer, int max)
            where TSample : unmanaged
        {
            var random = new Random(max + (int)alpha + transfer);
            for (var pixels = 0; pixels <= 40; pixels++)
            {
                var samples = new TSample[pixels * 4];
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = random.Next(4) switch
                    {
                        0 => 0,
                        1 => max,
                        _ => random.Next(max + 1),
                    };
                    samples[i] = typeof(TSample) == typeof(byte) ? (TSample)(object)(byte)value : (TSample)(object)(ushort)value;
                }

                // Opaque pixels give their 3 colors: nothing is written after them
                var workingLength = WorkingSamples.GetWorkingLength(samples.Length, alpha);
                var expected = new double[workingLength];
                var actual = new double[workingLength + 4];
                actual.AsSpan(workingLength).Fill(-7);
                WorkingSamples.LoadScalar<TSample>(samples, expected, alpha, transfer);
                WorkingSamples.Load<TSample>(samples, actual.AsSpan(0, workingLength), alpha, transfer);
                Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Take(workingLength).Select(BitConverter.DoubleToInt64Bits));
                Assert.All(actual[workingLength..], value => Assert.Equal(-7, value));
            }
        }

        // Linear light around every threshold of the encoding and random values, out of range too, times alphas that
        // round to zero or not
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckStore(WorkingAlpha alpha, byte transfer)
        {
            // The thresholds of sRGB have the intervals of the vector search
            var thresholds = WorkingSamples.GetThresholds8(transfer);
            Assert.True(transfer is not CicpTransfer.Srgb || !thresholds!.Intervals.IsEmpty);
            var inputs = thresholds is null ? GetQuantizationInputs() : GetQuantizationInputs(thresholds);
            var random = new Random(transfer + (int)alpha);
            double[] alphas = [0, 0.49, 0.5, 1, 3, 127.5, 254.5, 255, 256, double.NaN];
            var length = 4 * 5000;
            var values = new double[length];
            for (var i = 0; i < length; i++)
            {
                values[i] = inputs[random.Next(inputs.Length)];
            }

            for (var i = 3; alpha is WorkingAlpha.Premultiplied or WorkingAlpha.Preserved && i < length; i += 4)
            {
                var a = random.Next(3) == 0 ? alphas[random.Next(alphas.Length)] : random.NextDouble() * 255;
                values[i] = a;
                if (alpha == WorkingAlpha.Premultiplied)
                {
                    values[i - 3] *= a;
                    values[i - 2] *= a;
                    values[i - 1] *= a;
                }
            }

            foreach (var pixels in (int[])[0, 1, 2, 3, 4, 5, 7, 8, 9, 17, length / 4])
            {
                var count = pixels * 4;
                var working = values.AsSpan(0, WorkingSamples.GetWorkingLength(count, alpha));
                var expected = new byte[count];
                var actual = new byte[count];
                for (var i = 3; i < count; i += 4)
                {
                    expected[i] = (byte)i;
                    actual[i] = (byte)i;
                }

                WorkingSamples.StoreScalar<byte>(working, expected, alpha, transfer, byte.MaxValue);
                WorkingSamples.Store<byte>(working, actual, alpha, transfer, byte.MaxValue);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData((int)WorkingAlpha.None)]
    [InlineData((int)WorkingAlpha.Premultiplied)]
    [InlineData((int)WorkingAlpha.Preserved)]
    [InlineData((int)WorkingAlpha.Opaque)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FloatingPointWorkingSamplesMatchTheScalarReference(int alphaMode)
    {
        var alpha = (WorkingAlpha)alphaMode;
        var random = new Random(alphaMode);
        float[] special = [0, -0f, 1, -1, 0.5f, float.Epsilon, float.MaxValue, float.MinValue, float.PositiveInfinity, float.NegativeInfinity, float.NaN, BitConverter.Int32BitsToSingle(0x7FA00001), 1e-40f, 65504];
        for (var pixels = 0; pixels <= 40; pixels++)
        {
            var samples = new float[pixels * 4];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = random.Next(3) == 0 ? special[random.Next(special.Length)] : (float)((random.NextDouble() * 1.4) - 0.2);
            }

            var workingLength = WorkingSamples.GetWorkingLength(samples.Length, alpha);
            var expected = new double[workingLength];
            var actual = new double[workingLength + 4];
            actual.AsSpan(workingLength).Fill(-7);
            WorkingSamples.LoadScalar<float>(samples, expected, alpha, transfer: 0);
            WorkingSamples.Load<float>(samples, actual.AsSpan(0, workingLength), alpha, transfer: 0);
            Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Take(workingLength).Select(BitConverter.DoubleToInt64Bits));
            Assert.All(actual[workingLength..], value => Assert.Equal(-7, value));
        }
    }

    public static TheoryData<byte> TransferCharacteristics() => [1, 4, 5, 6, 7, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18];

    [Theory]
    [MemberData(nameof(TransferCharacteristics))]
    public void LinearLightThresholdsMatchTheTransferFunctions(byte transfer)
    {
        // The encoding of the filters clips linear light to [0, 1]; the one of drawing clips the encoded value only. A
        // function that is not monotone at the scale of the last bits of its inputs has no table (PQ, whose exponent of
        // 78.84 magnifies the errors of rounding): it keeps the samples of the function
        var store = WorkingSamples.GetThresholds8(transfer);
        var draw = DrawingKernels.GetLinearThresholds8(transfer);
        if (transfer is CicpTransfer.Srgb)
        {
            Assert.NotNull(store);
            Assert.NotNull(draw);
        }

        var inputs = GetQuantizationInputs([.. new[] { store, draw }.OfType<QuantizationThresholds>()]);
        var expected = new byte[inputs.Length];
        var actual = new byte[inputs.Length];
        WorkingSamples.StoreScalar<byte>(inputs, expected, WorkingAlpha.None, transfer, byte.MaxValue);
        WorkingSamples.Store<byte>(inputs, actual, WorkingAlpha.None, transfer, byte.MaxValue);
        Assert.Equal(expected, actual);

        for (var i = 0; draw is not null && i < inputs.Length; i++)
        {
            Assert.Equal((int)DrawingKernels.EncodeLight(inputs[i], byte.MaxValue, transfer, curves: null, channel: 0), draw.Quantize(inputs[i]));
        }
    }

    [Fact]
    public void QuantizationThresholdsRefuseFunctionsThatDecrease()
    {
        static int Round(double value) => value <= 0 ? 0 : value >= 1 ? byte.MaxValue : (int)Math.Floor((value * byte.MaxValue) + 0.5);

        var table = QuantizationThresholds.Create(Round, byte.MaxValue);
        Assert.NotNull(table);
        var threshold = table.GetThreshold(100);
        Assert.Equal(100, Round(threshold));
        Assert.Equal(99, Round(Math.BitDecrement(threshold)));

        // One sample less just after a threshold, one sample more at the start of an interval of the coarse index, and a
        // value that is not a number with a sample of its own
        Assert.Null(QuantizationThresholds.Create(value => value == Math.BitIncrement(threshold) ? 99 : Round(value), byte.MaxValue));
        Assert.Null(QuantizationThresholds.Create(value => value == 0.75 ? Round(value) + 1 : Round(value), byte.MaxValue));
        Assert.Null(QuantizationThresholds.Create(value => double.IsNaN(value) ? 1 : Round(value), byte.MaxValue));

        // Samples that no input reaches, and samples that are skipped
        foreach (var quantize in new Func<double, int>[] { value => Round(value) / 2, value => Round(value) / 2 * 2 })
        {
            var other = QuantizationThresholds.Create(quantize, byte.MaxValue);
            Assert.NotNull(other);
            foreach (var value in GetQuantizationInputs(other))
            {
                Assert.Equal(quantize(value), other.Quantize(value));
            }
        }
    }

    // Every threshold and the inputs around it, the inputs around the junctions of the transfer functions, a sweep of
    // the floats from 0 to 2, special values and random values
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static double[] GetQuantizationInputs(params QuantizationThresholds[] tables)
    {
        var inputs = new List<double> { 0, -0.0, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue, double.Epsilon, 1, Math.BitIncrement(1), Math.BitDecrement(1) };
        foreach (var table in tables)
        {
            for (var sample = 1; sample <= byte.MaxValue; sample++)
            {
                var threshold = table.GetThreshold(sample);
                if (!double.IsNaN(threshold))
                {
                    AddAround(threshold, 1024);
                }
            }
        }

        foreach (var junction in (double[])[0.0031308, 0.018053968510807, 0.0228, 0.01, Math.Sqrt(10) / 1000, 1.0 / 12, 0.04045])
        {
            AddAround(junction, 4096);
        }

        for (var bits = 0; bits <= BitConverter.SingleToInt32Bits(2f); bits += 1 << 12)
        {
            inputs.Add(BitConverter.Int32BitsToSingle(bits));
        }

        var random = new Random(42);
        for (var i = 0; i < 100_000; i++)
        {
            inputs.Add((random.NextDouble() * 1.5) - 0.1);
        }

        return [.. inputs];

        void AddAround(double value, int count)
        {
            var bits = BitConverter.DoubleToInt64Bits(value);
            for (var i = -count; i <= count; i++)
            {
                inputs.Add(BitConverter.Int64BitsToDouble(bits + i));
            }
        }
    }

    public static TheoryData<PixelFormat, ConvolutionEdgeMode, ConvolutionWorkingSpace, bool> ConvolutionCases()
    {
        var data = new TheoryData<PixelFormat, ConvolutionEdgeMode, ConvolutionWorkingSpace, bool>();
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Rgba64, PixelFormat.Gray16 })
        {
            foreach (var mode in Enum.GetValues<ConvolutionEdgeMode>())
            {
                data.Add(format, mode, ConvolutionWorkingSpace.Encoded, false);
            }

            data.Add(format, ConvolutionEdgeMode.Mirror, ConvolutionWorkingSpace.Encoded, true);
            data.Add(format, ConvolutionEdgeMode.Clamp, ConvolutionWorkingSpace.LinearSrgb, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ConvolutionCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ConvolutionVectorizedRowsMatchTheScalarLoops(PixelFormat format, ConvolutionEdgeMode mode, ConvolutionWorkingSpace workingSpace, bool preserveAlpha)
    {
        // Row lengths that are and are not multiples of the vector width, kernels wider or taller than the image, and kernels
        // of more taps than are summed a block of samples at a time
        var random = new Random((int)format);
        (int Width, int Height, int KernelWidth, int KernelHeight)[] cases = [(37, 23, 3, 3), (37, 23, 5, 7), (5, 64, 9, 1), (64, 5, 1, 9), (1, 9, 3, 5), (2, 2, 7, 7), (101, 77, 3, 3), (70, 9, 61, 1), (9, 70, 1, 61), (40, 30, 31, 31), (21, 19, 33, 33)];
        foreach (var (width, height, kernelWidth, kernelHeight) in cases)
        {
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            random.NextBytes(bytes);
            var weights = new double[kernelWidth * kernelHeight];
            for (var i = 0; i < weights.Length; i++)
            {
                // Signed weights of various magnitudes, some of them zero (skipped terms)
                weights[i] = i % 4 == 3 ? 0 : (random.NextDouble() - 0.4) / weights.Length * 3;
            }

            var options = new ConvolutionOptions(new ConvolutionKernel(kernelWidth, kernelHeight, weights)) { EdgeMode = mode, WorkingSpace = workingSpace, PreserveAlpha = preserveAlpha };
            var expected = Convolve(bytes, forceScalar: true);
            var actual = Convolve(bytes, forceScalar: false);
            Assert.Equal(expected, actual);

            byte[] Convolve(byte[] source, bool forceScalar)
            {
                using var image = ImportBytes(format, source, width, height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    image.Convolve(options);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[source.Length];
                image.Frames[0].CopyPixelBytesTo(result);
                return result;
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void EdgeCombinationsAndSharpenBlendMatchTheScalarLoops()
    {
        // Every tail length, values that are not numbers (in either or both operands), infinities, zeros of both signs,
        // equal values, and differences on both sides of the thresholds
        var random = new Random(400);
        double[] specials = [double.NaN, -double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0, -0.0, 1, -1, 1e-300];
        for (var length = 0; length <= 37; length++)
        {
            var left = CreateValues(length);
            var right = CreateValues(length);
            Check((result, other, vectorized) => Convolver.SetMagnitudes(result, other, vectorized), left, right);
            Check((result, other, vectorized) => Convolver.SetMaximums(result, other, absolute: false, vectorized), left, right);
            Check((result, other, vectorized) => Convolver.SetMaximums(result, other, absolute: true, vectorized), left, right);
            Check((result, _, vectorized) => Convolver.SetMaximums(result, result, absolute: true, vectorized), left, right);
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var thresholds = Enumerable.Range(0, channels).Select(c => c * 0.4).ToArray();
                var count = length / channels * channels;
                var nearby = right.Take(count).Select((value, i) => random.Next(3) == 0 ? value : left[i] + ((random.NextDouble() - 0.5) * 2.4)).ToArray();
                Check((result, other, vectorized) => Convolver.BlendSharpened(other, result, thresholds, 1.7, vectorized), nearby, left.Take(count).ToArray());
            }
        }

        double[] CreateValues(int length)
            => [.. Enumerable.Range(0, length).Select(_ => random.Next(4) == 0 ? specials[random.Next(specials.Length)] : (random.NextDouble() - 0.5) * 8)];

        static void Check(Action<Span<double>, ReadOnlySpan<double>, bool> operation, double[] result, double[] other)
        {
            var expected = result.ToArray();
            var actual = result.ToArray();
            operation(expected, other, false);
            operation(actual, other, true);
            Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Select(BitConverter.DoubleToInt64Bits));
        }
    }

    public static TheoryData<PixelFormat, ConvolutionEdgeMode, ConvolutionWorkingSpace> BlurCases()
    {
        var data = new TheoryData<PixelFormat, ConvolutionEdgeMode, ConvolutionWorkingSpace>();
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Rgba64, PixelFormat.Gray16 })
        {
            foreach (var mode in Enum.GetValues<ConvolutionEdgeMode>())
            {
                data.Add(format, mode, ConvolutionWorkingSpace.Encoded);
            }

            data.Add(format, ConvolutionEdgeMode.Clamp, ConvolutionWorkingSpace.LinearSrgb);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BlurCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void GaussianBlurVectorizedRowsMatchTheScalarLoops(PixelFormat format, ConvolutionEdgeMode mode, ConvolutionWorkingSpace workingSpace)
    {
        // The rows filtered by the row weights then combined by the column: row lengths that are and are not multiples of the
        // vector width, deviations wider than the image, and one of more row weights than are summed a block at a time
        var random = new Random((int)format + 1);
        (int Width, int Height, double Sigma)[] cases = [(37, 23, 0.7), (37, 23, 2.2), (5, 64, 3), (64, 5, 3), (1, 9, 1), (2, 2, 4), (101, 77, 1.5), (40, 30, 180)];
        foreach (var (width, height, sigma) in cases)
        {
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            random.NextBytes(bytes);
            var expected = Blur(bytes, forceScalar: true);
            var actual = Blur(bytes, forceScalar: false);
            Assert.Equal(expected, actual);

            // Opaque pixels are filtered as their colors
            if (MakeOpaque(format, bytes))
            {
                Assert.Equal(Blur(bytes, forceScalar: true), Blur(bytes, forceScalar: false));
            }

            byte[] Blur(byte[] source, bool forceScalar)
            {
                using var image = ImportBytes(format, source, width, height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    image.GaussianBlur(sigma, mode, workingSpace);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[source.Length];
                image.Frames[0].CopyPixelBytesTo(result);
                return result;
            }
        }
    }

    public static TheoryData<PixelFormat, ConvolutionEdgeMode> BilateralCases()
    {
        var data = new TheoryData<PixelFormat, ConvolutionEdgeMode>();
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Rgba64, PixelFormat.RgbaFloat })
        {
            foreach (var mode in Enum.GetValues<ConvolutionEdgeMode>())
            {
                data.Add(format, mode);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BilateralCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void BilateralFilterVectorizedRowsMatchTheScalarLoops(PixelFormat format, ConvolutionEdgeMode mode)
    {
        // Rows narrower than the disk, rows whose vector part leaves every possible tail, opaque and translucent pixels,
        // range deviations that give weights of 0, and floating-point samples that are not numbers or infinite
        var random = new Random(((int)format * 8) + (int)mode);
        (int Width, int Height, int Radius, double RangeSigma)[] cases = [(1, 7, 2, 0.1), (5, 6, 3, 0.2), (12, 9, 2, 0.1), (13, 8, 2, 0.05), (14, 8, 5, 0.3), (15, 7, 1, 0.01), (37, 11, 4, 0.1), (40, 9, 6, 1e-3)];
        foreach (var (width, height, radius, rangeSigma) in cases)
        {
            var source = CreateSource(width, height);
            Assert.Equal(Filter(source, forceScalar: true), Filter(source, forceScalar: false));
            if (format != PixelFormat.RgbaFloat && MakeOpaque(format, source))
            {
                Assert.Equal(Filter(source, forceScalar: true), Filter(source, forceScalar: false));
            }

            byte[] Filter(byte[] bytes, bool forceScalar)
            {
                using var image = format == PixelFormat.RgbaFloat
                    ? Image.ImportPixelBytes<RgbaFloat>(bytes, width, height)
                    : ImportBytes(format, bytes, width, height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    image.BilateralFilter(radius, radius / 1.5, rangeSigma, mode);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[bytes.Length];
                image.Frames[0].CopyPixelBytesTo(result);
                return NormalizeNaNs(format, result);
            }
        }

        byte[] CreateSource(int width, int height)
        {
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            if (format == PixelFormat.RgbaFloat)
            {
                var floats = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan()));
                for (var i = 0; i < floats.Length; i++)
                {
                    floats[i] = random.Next(40) switch
                    {
                        0 => float.NaN,
                        1 => float.PositiveInfinity,
                        2 => -0.25f,
                        3 => 1.5f,
                        _ => random.Next(8) == 0 ? (float)random.NextDouble() : (float)(0.5 + (random.NextDouble() * 0.05)),
                    };
                }
            }
            else
            {
                // Smooth areas with noise, so that most weights are neither 0 nor 1
                for (var i = 0; i < bytes.Length; i++)
                {
                    bytes[i] = random.Next(6) == 0 ? (byte)random.Next(256) : (byte)(128 + random.Next(-8, 9));
                }
            }

            return bytes;
        }
    }

    [Theory]
    [MemberData(nameof(BilateralCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RadialBlurVectorizedSumsMatchTheScalarLoops(PixelFormat format, ConvolutionEdgeMode mode)
    {
        // Zooms and spins (whole circle included) around centers inside and outside the frame, whose samples read pixels
        // beyond the edges, pixel centers (weights of 0) and floating-point samples that are not numbers or infinite
        var random = new Random(((int)format * 8) + (int)mode + 100);
        const int Width = 23;
        const int Height = 17;
        RadialBlurOptions[] options =
        [
            new(RadialBlurKind.Zoom, new PointD(11.5, 8.5), 0.3) { EdgeMode = mode },
            new(RadialBlurKind.Zoom, new PointD(3, 20), 1.5) { EdgeMode = mode, MaxSampleCount = 7 },
            new(RadialBlurKind.Spin, new PointD(10, 7), 30) { EdgeMode = mode },
            new(RadialBlurKind.Spin, new PointD(-4, 9.25), 360) { EdgeMode = mode },
        ];
        var bytes = new byte[Width * Height * PixelFormats.GetBytesPerPixel(format)];
        if (format == PixelFormat.RgbaFloat)
        {
            var floats = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan()));
            for (var i = 0; i < floats.Length; i++)
            {
                floats[i] = random.Next(60) switch
                {
                    0 => float.NaN,
                    1 => float.PositiveInfinity,
                    2 => -0.25f,
                    _ => (float)random.NextDouble(),
                };
            }
        }
        else
        {
            random.NextBytes(bytes);
        }

        foreach (var option in options)
        {
            Assert.Equal(Blur(forceScalar: true), Blur(forceScalar: false));

            byte[] Blur(bool forceScalar)
            {
                using var image = format == PixelFormat.RgbaFloat
                    ? Image.ImportPixelBytes<RgbaFloat>(bytes, Width, Height)
                    : ImportBytes(format, bytes, Width, Height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    image.RadialBlur(option);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[bytes.Length];
                image.Frames[0].CopyPixelBytesTo(result);
                return NormalizeNaNs(format, result);
            }
        }
    }

    [Theory]
    [MemberData(nameof(BilateralCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void GuidedFilterAndBoxBlurVectorizedWindowSumsMatchTheScalarLoops(PixelFormat format, ConvolutionEdgeMode mode)
    {
        // Window sums of 1 to 25 values per pixel: windows wider and taller than the frame, and blocks of windows that end
        // at every offset of a row
        var random = new Random(((int)format * 8) + (int)mode + 200);
        (int Width, int Height, int Radius)[] cases = [(1, 5, 1), (3, 2, 4), (17, 13, 1), (17, 13, 2), (23, 9, 3), (40, 21, 7)];
        foreach (var (width, height, radius) in cases)
        {
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            if (format == PixelFormat.RgbaFloat)
            {
                var floats = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan()));
                for (var i = 0; i < floats.Length; i++)
                {
                    floats[i] = random.Next(50) == 0 ? -0.5f : (float)random.NextDouble();
                }
            }
            else
            {
                random.NextBytes(bytes);
            }

            Assert.Equal(Filter(image => image.GuidedFilter(radius, 0.01, mode), forceScalar: true), Filter(image => image.GuidedFilter(radius, 0.01, mode), forceScalar: false));
            Assert.Equal(Filter(image => image.BoxBlur(radius, mode), forceScalar: true), Filter(image => image.BoxBlur(radius, mode), forceScalar: false));

            byte[] Filter(Action<Image> filter, bool forceScalar)
            {
                using var image = format == PixelFormat.RgbaFloat
                    ? Image.ImportPixelBytes<RgbaFloat>(bytes, width, height)
                    : ImportBytes(format, bytes, width, height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    filter(image);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[bytes.Length];
                image.Frames[0].CopyPixelBytesTo(result);
                return NormalizeNaNs(format, result);
            }
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.RgbaFloat)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void CannyEdgesVectorizedRowsMatchTheScalarLoops(PixelFormat format)
    {
        // Frames narrower and shorter than the blur and the 3x3 neighborhoods, rows whose vector part leaves every possible
        // tail, smooth areas (equal magnitudes, gradients on the boundaries of the sectors) and noise, with and without blur
        var random = new Random((int)format + 300);
        (int Width, int Height, double Sigma)[] cases = [(1, 1, 1.4), (2, 5, 1.4), (3, 3, 0), (7, 4, 1), (13, 9, 0), (14, 11, 1.4), (15, 12, 2.5), (41, 23, 0.8)];
        foreach (var ((width, height, sigma), noisy) in cases.SelectMany(item => new[] { (item, false), (item, true) }))
        {
            // Vertical steps (equal magnitudes on both sides of the edge, horizontal sectors) with and without noise
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
            if (format == PixelFormat.RgbaFloat)
            {
                var floats = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan()));
                for (var i = 0; i < floats.Length; i++)
                {
                    floats[i] = noisy && random.Next(3) == 0 ? (float)random.NextDouble() : (i / 4 % width) < width / 2 ? 0.25f : 0.75f;
                }
            }
            else
            {
                for (var i = 0; i < bytes.Length; i++)
                {
                    bytes[i] = noisy && random.Next(3) == 0 ? (byte)random.Next(256) : (i / bytesPerPixel % width) < width / 2 ? (byte)40 : (byte)200;
                }
            }

            foreach (var options in new[] { new CannyEdgeOptions { Sigma = sigma }, new CannyEdgeOptions { Sigma = sigma, LowThreshold = 0.02, HighThreshold = 0.3 } })
            {
                Assert.Equal(Detect(forceScalar: true), Detect(forceScalar: false));

                byte[] Detect(bool forceScalar)
                {
                    using var image = format == PixelFormat.RgbaFloat
                        ? Image.ImportPixelBytes<RgbaFloat>(bytes, width, height)
                        : ImportBytes(format, bytes, width, height);
                    Resampler.TestForceScalar = forceScalar;
                    try
                    {
                        image.DetectCannyEdges(options);
                    }
                    finally
                    {
                        Resampler.TestForceScalar = false;
                    }

                    var result = new byte[bytes.Length];
                    image.Frames[0].CopyPixelBytesTo(result);
                    return result;
                }
            }
        }
    }

    public static TheoryData<PixelFormat, ResamplingFilter, ResizeWorkingSpace> WarpCases()
    {
        var data = new TheoryData<PixelFormat, ResamplingFilter, ResizeWorkingSpace>();
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Rgba64, PixelFormat.RgbaFloat })
        {
            foreach (var filter in new[] { ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3, ResamplingFilter.Box })
            {
                data.Add(format, filter, ResizeWorkingSpace.Encoded);
            }

            data.Add(format, ResamplingFilter.Bicubic, ResizeWorkingSpace.LinearSrgb);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WarpCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TransformationVectorizedSumsMatchTheScalarLoops(PixelFormat format, ResamplingFilter filter, ResizeWorkingSpace workingSpace)
    {
        // Rotations, skews and perspectives (which shrink parts of the frame, widening the kernels), with translucent
        // backgrounds (opaque without alpha) read beyond the edges, and fully transparent pixels
        var random = new Random(((int)format * 8) + (int)filter + 500);
        const int Width = 29;
        const int Height = 19;
        var bytes = new byte[Width * Height * PixelFormats.GetBytesPerPixel(format)];
        if (format == PixelFormat.RgbaFloat)
        {
            var floats = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan()));
            for (var i = 0; i < floats.Length; i++)
            {
                floats[i] = random.Next(10) == 0 ? 0 : (float)random.NextDouble();
            }
        }
        else
        {
            random.NextBytes(bytes);
            for (var i = 0; i < bytes.Length; i += 7 * PixelFormats.GetBytesPerPixel(format))
            {
                bytes.AsSpan(i, PixelFormats.GetBytesPerPixel(format)).Clear();
            }
        }

        var options = new TransformOptions { Filter = filter, WorkingSpace = workingSpace, BackgroundColor = new Rgba64(9000, 30000, 65535, PixelFormats.HasAlpha(format) ? (ushort)40000 : ushort.MaxValue) };
        Action<Image>[] transformations =
        [
            image => image.Rotate(17, options),
            image => image.Rotate(-3, options),
            image => image.Skew(10, -20, options),
            image => image.CorrectPerspective(new PointD(2, 1), new PointD(27, 4), new PointD(25, 18), new PointD(0, 15), new Size(41, 23), options),
        ];
        foreach (var transformation in transformations)
        {
            Assert.Equal(Transform(forceScalar: true), Transform(forceScalar: false));

            byte[] Transform(bool forceScalar)
            {
                using var image = format == PixelFormat.RgbaFloat
                    ? Image.ImportPixelBytes<RgbaFloat>(bytes, Width, Height)
                    : ImportBytes(format, bytes, Width, Height);
                Resampler.TestForceScalar = forceScalar;
                try
                {
                    transformation(image);
                }
                finally
                {
                    Resampler.TestForceScalar = false;
                }

                var result = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(format)];
                image.Frames[0].CopyPixelBytesTo(result);
                return result;
            }
        }
    }

    // The sign of a NaN depends on the order of the operands of an addition, which the JIT may swap in the scalar loops too
    private static byte[] NormalizeNaNs(PixelFormat format, byte[] bytes)
    {
        if (format == PixelFormat.RgbaFloat)
        {
            var floats = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan()));
            for (var i = 0; i < floats.Length; i++)
            {
                if (float.IsNaN(floats[i]))
                {
                    floats[i] = float.NaN;
                }
            }
        }

        return bytes;
    }

    [Fact]
    public void MedianNetworkSelectsTheKeysOfTheSortedWindows()
    {
        CheckMedianNetwork<byte>(16, 0xFF);
        CheckMedianNetwork<ushort>(17, 0xFFFF);
        CheckMedianNetwork<uint>(18, uint.MaxValue);

        // Every rank of rows of every length up to two 512-bit vectors and beyond, every number of channels, keys from a
        // small set (ties, every 0-1 window) and from the whole range (extremes)
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckMedianNetwork<TKey>(int seed, ulong max)
            where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
        {
            var random = new Random(seed);
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                foreach (var length in new[] { 1, 2, 3, 7, 8, 15, 16, 17, 31, 32, 33, 63, 64, 65, 129, 1000 })
                {
                    foreach (var alphabet in new ulong[] { 2, 3, max })
                    {
                        var rows = new TKey[3][];
                        for (var j = 0; j < 3; j++)
                        {
                            rows[j] = new TKey[length + (2 * channels)];
                            for (var i = 0; i < rows[j].Length; i++)
                            {
                                var value = alphabet == max ? (ulong)random.NextInt64() : (ulong)random.NextInt64((long)alphabet);
                                rows[j][i] = TKey.CreateTruncating(alphabet == max && random.Next(4) == 0 ? (random.Next(2) == 0 ? 0 : max) : value);
                            }
                        }

                        for (var rank = 0; rank < 9; rank++)
                        {
                            var expected = new TKey[length];
                            var actual = new TKey[length];
                            MedianFilter.SelectRowScalar<TKey>(rows[0], rows[1], rows[2], expected, channels, rank);
                            MedianFilter.SelectRow<TKey>(rows[0], rows[1], rows[2], actual, channels, rank);
                            Assert.Equal(expected, actual);
                        }

                        // The median of 5x5 windows: 5 rows padded by 2 pixels on each side, in one array
                        var paddedLength = length + (4 * channels);
                        var keys = new TKey[5 * paddedLength];
                        for (var i = 0; i < keys.Length; i++)
                        {
                            var value = alphabet == max ? (ulong)random.NextInt64() : (ulong)random.NextInt64((long)alphabet);
                            keys[i] = TKey.CreateTruncating(alphabet == max && random.Next(4) == 0 ? (random.Next(2) == 0 ? 0 : max) : value);
                        }

                        int[] offsets = [2 * paddedLength, 0, 4 * paddedLength, paddedLength, 3 * paddedLength];
                        var expectedMedians = new TKey[length];
                        var actualMedians = new TKey[length];
                        MedianFilter.SelectMedian25Scalar<TKey>(keys, offsets, paddedLength, expectedMedians, channels);
                        MedianFilter.SelectMedian25<TKey>(keys, offsets, paddedLength, new TKey[5 * paddedLength], actualMedians, channels);
                        Assert.Equal(expectedMedians, actualMedians);
                    }
                }
            }
        }
    }

    [Fact]
    public void MedianBitSelectionSelectsTheKeysOfTheSortedWindows()
    {
        CheckBitSelection<byte>(19, 256);
        CheckBitSelection<ushort>(20, 65536);

        // Windows of 25 to 961 keys (for 8-bit keys, sums of 8 bits and of 16 bits), the extreme and middle ranks, rows of
        // every length up to two 512-bit vectors and beyond, every number of channels, keys from a small set (ties) and from
        // the whole range
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckBitSelection<TKey>(int seed, int range)
            where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
        {
            var random = new Random(seed);
            foreach (var diameter in new[] { 5, 7, 15, 17, 21, 31 })
            {
                var count = diameter * diameter;
                foreach (var channels in new[] { 1, 3, 4 })
                {
                    foreach (var length in new[] { 1, 7, 8, 9, 15, 16, 17, 33, 64, 65, 129, 300 })
                    {
                        foreach (var alphabet in new[] { 2, range })
                        {
                            var paddedLength = length + ((diameter - 1) * channels);
                            var keys = new TKey[diameter * paddedLength];
                            for (var i = 0; i < keys.Length; i++)
                            {
                                keys[i] = TKey.CreateTruncating(alphabet == range && random.Next(8) == 0 ? (random.Next(2) == 0 ? 0 : range - 1) : random.Next(alphabet));
                            }

                            // The rows of the window in the order of a ring: any order of the rows selects the same keys
                            var rows = Enumerable.Range(0, diameter).Select(j => ((j * 3) % diameter) * paddedLength).ToArray();
                            foreach (var rank in new[] { 0, 1, count / 2, count - 2, count - 1, random.Next(count) })
                            {
                                var expected = new TKey[length];
                                var window = new TKey[count];
                                for (var i = 0; i < length; i++)
                                {
                                    for (var j = 0; j < diameter; j++)
                                    {
                                        for (var k = 0; k < diameter; k++)
                                        {
                                            window[(j * diameter) + k] = keys[rows[j] + i + (k * channels)];
                                        }
                                    }

                                    Array.Sort(window);
                                    expected[i] = window[rank];
                                }

                                var actual = new TKey[length];
                                MedianFilter.SelectBits<TKey>(keys, rows, diameter, channels, rank, actual);
                                Assert.Equal(expected, actual);
                            }
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void MedianKeyConversionsMatchTheScalarReference()
    {
        // Every half-precision value, and single-precision values around the infinities, the zeros and the numbers that are
        // not numbers, in rows that are and are not multiples of the vector width
        var halves = new ushort[65536 + 5];
        for (var i = 0; i < halves.Length; i++)
        {
            halves[i] = (ushort)i;
        }

        var singles = new List<uint>();
        foreach (var center in new uint[] { 0, 0x8000_0000, 0x7F80_0000, 0xFF80_0000, 0x3F80_0000, 0x7FFF_FFFF, 0xFFFF_FFFF })
        {
            for (var delta = -20; delta <= 20; delta++)
            {
                singles.Add(unchecked(center + (uint)delta));
            }
        }

        var halfKeys = halves.ToArray();
        MedianFilter.ConvertKeys<Half, ushort>(halfKeys, toKeys: true);
        for (var i = 0; i < halves.Length; i++)
        {
            Assert.Equal(MedianFilter.ToKey(BitConverter.UInt16BitsToHalf(halves[i])), halfKeys[i]);
        }

        var halfSamples = halves.ToArray();
        MedianFilter.ConvertKeys<Half, ushort>(halfSamples, toKeys: false);
        for (var i = 0; i < halves.Length; i++)
        {
            Assert.Equal(BitConverter.HalfToUInt16Bits(MedianFilter.FromKey<Half>(halves[i])), halfSamples[i]);
        }

        var singleKeys = singles.ToArray();
        MedianFilter.ConvertKeys<float, uint>(singleKeys, toKeys: true);
        var singleSamples = singles.ToArray();
        MedianFilter.ConvertKeys<float, uint>(singleSamples, toKeys: false);
        for (var i = 0; i < singles.Count; i++)
        {
            Assert.Equal(MedianFilter.ToKey(BitConverter.UInt32BitsToSingle(singles[i])), singleKeys[i]);
            Assert.Equal(BitConverter.SingleToUInt32Bits(MedianFilter.FromKey<float>(singles[i])), singleSamples[i]);
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Gray16)]
    [InlineData(PixelFormat.RgbaHalf)]
    [InlineData(PixelFormat.RgbaFloat)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void MedianNetworkFiltersAsTheHistograms(PixelFormat format)
    {
        // Radius 1 (every rank) and the median of radius 2 select with networks, and the other ranks of 8-bit samples
        // up to a radius of 10 (15 with 256-bit vectors) and of 16-bit samples up to a radius of 4 to 10 a bit at a
        // time (for 8-bit samples, in 16-bit sums beyond 255 keys), which the scalar loops replace by the histograms:
        // images narrower and wider than the vectors, every edge mode, the median and other percentiles
        var random = new Random((int)format + 2);
        (int Width, int Height)[] cases = [(1, 1), (1, 7), (7, 1), (2, 3), (37, 23), (101, 9)];
        foreach (var (width, height) in cases)
        {
            var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
            random.NextBytes(bytes);
            foreach (var mode in Enum.GetValues<ConvolutionEdgeMode>())
            {
                foreach (var (radius, percentile) in new (int, double)[] { (1, 0), (1, 30), (1, 50), (1, 80), (1, 100), (2, 50), (2, 30), (3, 50), (3, 0), (4, 100), (7, 70), (5, 60), (6, 50), (8, 50), (10, 20), (11, 50), (15, 50), (16, 40) })
                {
                    Assert.Equal(Filter(bytes, forceScalar: true), Filter(bytes, forceScalar: false));

                    byte[] Filter(byte[] source, bool forceScalar)
                    {
                        using var image = format switch
                        {
                            PixelFormat.RgbaHalf => Image.ImportPixelBytes<RgbaHalf>(source, width, height),
                            PixelFormat.RgbaFloat => Image.ImportPixelBytes<RgbaFloat>(source, width, height),
                            _ => ImportBytes(format, source, width, height),
                        };
                        Resampler.TestForceScalar = forceScalar;
                        try
                        {
                            if (percentile == 50)
                            {
                                image.MedianBlur(radius, mode);
                            }
                            else
                            {
                                image.PercentileFilter(radius, percentile, mode);
                            }
                        }
                        finally
                        {
                            Resampler.TestForceScalar = false;
                        }

                        var result = new byte[source.Length];
                        image.Frames[0].CopyPixelBytesTo(result);
                        return result;
                    }
                }
            }
        }
    }

    [Fact]
    public void AutoCropMassSumsMatchTheScalarReference()
    {
        CheckMassSums<Rgba32>(20);
        CheckMassSums<Bgra32>(21);
        CheckMassSums<Rgba64>(22);

        // Chunks of every length up to the 512 pixels of a chunk around the vector widths, random pixels and backgrounds, and
        // the extremes: the largest masses (opposite colors, opaque) and transparent pixels
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckMassSums<TPixel>(int seed)
            where TPixel : unmanaged
        {
            var random = new Random(seed);
            var size = System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>();
            foreach (var length in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 33, 100, 255, 504, 511, 512 })
            {
                foreach (var pattern in new[] { 0, 1, 2 })
                {
                    var bytes = new byte[length * size];
                    random.NextBytes(bytes);
                    if (pattern > 0)
                    {
                        // Samples at 0 or at their maximum, alpha too (pattern 1) or opaque (pattern 2)
                        for (var i = 0; i < bytes.Length; i++)
                        {
                            bytes[i] = (pattern == 2 && i % size >= size * 3 / 4) || random.Next(2) == 0 ? (byte)0xFF : (byte)0;
                        }
                    }

                    var pixels = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, TPixel>(bytes.AsSpan()));
                    var background = pattern == 0
                        ? new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536))
                        : new Rgba64((ushort)(random.Next(2) * 65535), (ushort)(random.Next(2) * 65535), (ushort)(random.Next(2) * 65535), 65535);
                    Assert.Equal(AutoCropAnalyzer.SumMasses(pixels, background, scalar: true), AutoCropAnalyzer.SumMasses(pixels, background, scalar: false));
                }
            }
        }
    }

    [Fact]
    public void AutoCropBackgroundSkipsFindTheContentOfTheScalarScan()
    {
        CheckContent<Rgba32>(23);
        CheckContent<Bgra32>(24);
        CheckContent<Rgba64>(25);

        // Rows of background pixels, pixels around the tolerances (colors and alpha), transparent pixels of any color (read
        // as transparent black) and a few content pixels, of lengths around the vector widths
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckContent<TPixel>(int seed)
            where TPixel : unmanaged
        {
            var random = new Random(seed);
            var wide = typeof(TPixel) == typeof(Rgba64);
            var size = wide ? 8 : 4;
            foreach (var threshold in new[] { 0, 1, 10, 35, 255 })
            {
                foreach (var length in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 16, 17, 31, 33, 64, 100 })
                {
                    for (var iteration = 0; iteration < 20; iteration++)
                    {
                        var background = new Rgba64((ushort)(random.Next(256) * 257), (ushort)(random.Next(256) * 257), (ushort)(random.Next(256) * 257), (ushort)(iteration % 3 == 0 ? 65535 : random.Next(256) * 257));
                        var bytes = new byte[length * size];
                        var contentRate = iteration % 4 == 0 ? 0 : iteration % 4 == 1 ? 0.01 : 0.1;
                        for (var i = 0; i < length; i++)
                        {
                            var kind = random.NextDouble();
                            int r = background.R, g = background.G, b = background.B, a = background.A;
                            if (kind < contentRate)
                            {
                                (r, g, b, a) = (random.Next(65536), random.Next(65536), random.Next(65536), random.Next(65536));
                            }
                            else if (kind < 0.3)
                            {
                                // Around the tolerances
                                var delta = (threshold + 1) * 257;
                                (r, g, b, a) = (Nudge(r, delta), Nudge(g, delta), Nudge(b, delta), Nudge(a, delta));
                            }
                            else if (kind < 0.4)
                            {
                                (r, g, b, a) = (random.Next(65536), random.Next(65536), random.Next(65536), 0);
                            }

                            if (wide)
                            {
                                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8 * i), (ushort)r);
                                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan((8 * i) + 2), (ushort)g);
                                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan((8 * i) + 4), (ushort)b);
                                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan((8 * i) + 6), (ushort)a);
                            }
                            else
                            {
                                var bgr = typeof(TPixel) == typeof(Bgra32);
                                bytes[4 * i] = (byte)((bgr ? b : r) >> 8);
                                bytes[(4 * i) + 1] = (byte)(g >> 8);
                                bytes[(4 * i) + 2] = (byte)((bgr ? r : b) >> 8);
                                bytes[(4 * i) + 3] = (byte)(a >> 8);
                            }
                        }

                        var pixels = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, TPixel>(bytes.AsSpan()));
                        Assert.Equal(AutoCropAnalyzer.FindContent(pixels, background, threshold, scalar: true), AutoCropAnalyzer.FindContent(pixels, background, threshold, scalar: false));
                    }
                }
            }

            int Nudge(int value, int delta) => Math.Clamp(value + random.Next(-delta, delta + 1), 0, 65535);
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32, LutInterpolation.Tetrahedral)]
    [InlineData(PixelFormat.Rgba32, LutInterpolation.Trilinear)]
    [InlineData(PixelFormat.Bgra32, LutInterpolation.Tetrahedral)]
    [InlineData(PixelFormat.Rgb24, LutInterpolation.Trilinear)]
    [InlineData(PixelFormat.Rgba64, LutInterpolation.Tetrahedral)]
    [InlineData(PixelFormat.Rgba64, LutInterpolation.Trilinear)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void CubeLutLanesMatchTheScalarReference(PixelFormat format, LutInterpolation interpolation)
    {
        // Tables of several sizes with values beyond [0, 1] (both ends of the quantization), domains that clip the colors, and
        // colors whose fractions tie (every tetrahedron and its edges); rows that are and are not multiples of the lanes
        var random = new Random((int)format + (10 * (int)interpolation));
        foreach (var size in new[] { 2, 3, 5, 17 })
        {
            foreach (var domain in new[] { "", "DOMAIN_MIN 0.1 0.2 0\nDOMAIN_MAX 0.9 1 0.5\n" })
            {
                var text = new System.Text.StringBuilder();
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"LUT_3D_SIZE {size}\n{domain}");
                for (var i = 0; i < size * size * size; i++)
                {
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{(random.NextDouble() * 1.4) - 0.2:R} {(random.NextDouble() * 1.4) - 0.2:R} {(random.NextDouble() * 1.4) - 0.2:R}\n");
                }

                var lut = CubeLut.Parse(text.ToString());
                foreach (var width in new[] { 1, 2, 3, 5, 9, 37 })
                {
                    var height = 7;
                    var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
                    random.NextBytes(bytes);
                    if (width % 2 == 1)
                    {
                        // Samples from a small set: equal fractions
                        for (var i = 0; i < bytes.Length; i++)
                        {
                            bytes[i] = (byte)(random.Next(3) * 0x7F);
                        }
                    }

                    Assert.Equal(Map(bytes, forceScalar: true), Map(bytes, forceScalar: false));

                    byte[] Map(byte[] source, bool forceScalar)
                    {
                        using var image = ImportBytes(format, source, width, height);
                        Resampler.TestForceScalar = forceScalar;
                        try
                        {
                            image.ApplyLut(lut, interpolation);
                        }
                        finally
                        {
                            Resampler.TestForceScalar = false;
                        }

                        var result = new byte[source.Length];
                        image.Frames[0].CopyPixelBytesTo(result);
                        return result;
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ImageBilinearSumsMatchTheScalarReferenceBitForBit()
    {
        if (!Avx.IsSupported)
            return;

        var random = new Random(4242);
        var colors = new Rgba64[4];
        var weights = new double[4];
        for (var round = 0; round < 200_000; round++)
        {
            // The fractions of a bilinear interpolation: any, on a dyadic grid, tiny, or close to 1
            var fx = NextFraction(random);
            var fy = NextFraction(random);
            weights[0] = (1 - fx) * (1 - fy);
            weights[1] = fx * (1 - fy);
            weights[2] = (1 - fx) * fy;
            weights[3] = fx * fy;
            for (var i = 0; i < 4; i++)
            {
                colors[i] = new Rgba64(NextSample(random), NextSample(random), NextSample(random), random.Next(6) switch
                {
                    0 => 0,
                    1 => ushort.MaxValue,
                    2 => (ushort)random.Next(1, 16),
                    _ => NextSample(random),
                });
            }

            // The pixels outside the image are not added: any subset of the four, in order
            var taps = random.Next(1, 16);
            var expected = default(ImageEvaluator.Accumulator);
            var actual = default(ImageEvaluator.VectorAccumulator);
            for (var i = 0; i < 4; i++)
            {
                if ((taps & (1 << i)) != 0)
                {
                    expected.Add(colors[i], weights[i]);
                    actual.Add(colors[i], weights[i]);
                }
            }

            Assert.Equal(expected.ToColor(), actual.ToColor());
        }

        static double NextFraction(Random random) => random.Next(5) switch
        {
            0 => random.Next(1024) / 1024.0,
            1 => random.NextDouble() * 1e-12,
            2 => 1 - (random.NextDouble() * 1e-12),
            _ => random.NextDouble(),
        };

        static ushort NextSample(Random random) => random.Next(5) switch
        {
            0 => 0,
            1 => ushort.MaxValue,
            _ => (ushort)random.Next(ushort.MaxValue + 1),
        };
    }

    #region Similarity metrics

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PsnrRowErrorsMatchTheScalarReference()
    {
        var random = new Random(20261113);
        foreach (var width in Enumerable.Range(0, 40).Append(1000).Append(70_001))
        {
            // Random pixels, with samples often 0 or 255, and rows that are identical or the most different everywhere
            var expected = new Rgba32[width];
            var actual = new Rgba32[width];
            for (var x = 0; x < width; x++)
            {
                expected[x] = NextPixel(random);
                actual[x] = random.Next(4) == 0 ? expected[x] : NextPixel(random);
            }

            Check(expected, actual);
            Check(expected, expected);
            Check(Enumerable.Repeat(new Rgba32(255, 255, 255, 255), width).ToArray(), new Rgba32[width]);
        }

        static void Check(Rgba32[] expected, Rgba32[] actual)
        {
            ulong expectedColor = 7;
            ulong expectedAlpha = 3;
            ulong actualColor = 7;
            ulong actualAlpha = 3;
            PsnrCalculator.SumRowErrorsScalar(expected, actual, ref expectedColor, ref expectedAlpha);
            PsnrCalculator.SumRowErrors(expected, actual, ref actualColor, ref actualAlpha);
            Assert.Equal(expectedColor, actualColor);
            Assert.Equal(expectedAlpha, actualAlpha);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PerceptualHashRowReductionMatchesTheScalarReference()
    {
        var random = new Random(20261114);
        foreach (var cells in new[] { 9, 32 })
        {
            foreach (var width in Enumerable.Range(1, 80).Append(1000).Append(1920).Append(70_001))
            {
                var pixels = new Rgba32[width];
                for (var x = 0; x < width; x++)
                {
                    pixels[x] = random.Next(8) == 0 ? new Rgba32(255, 255, 255, 255) : NextPixel(random);
                }

                foreach (var whiteBackground in new[] { false, true })
                {
                    var expected = Enumerable.Range(0, cells).Select(_ => (long)random.Next()).ToArray();
                    var actual = (long[])expected.Clone();
                    PerceptualHasher.ReduceRowScalar(pixels, whiteBackground, expected);
                    PerceptualHasher.ReduceRow(pixels, whiteBackground, actual);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Rgba32 NextPixel(Random random)
    {
        byte Next() => random.Next(4) switch
        {
            0 => 0,
            1 => 255,
            _ => (byte)random.Next(256),
        };

        return new Rgba32(Next(), Next(), Next(), Next());
    }

    [Fact]
    public void ButteraugliMaltaLinesMatchTheScalarReference()
    {
        const int Rows = 3;
        var random = new Random(20261112);
        foreach (var lowFrequency in new[] { false, true })
        {
            foreach (var width in new[] { 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 32, 33, 47, 48, 64, 79 })
            {
                var stride = width + (2 * ButteraugliMalta.Padding);
                var offsets = ButteraugliMalta.GetLineOffsets(lowFrequency, stride, out var lineEnds);

                // The kernel does not need the margin to be zero: every sample is random
                var diffs = Enumerable.Range(0, (Rows + (2 * ButteraugliMalta.Padding)) * stride).Select(_ => NextSimilarityValue(random)).ToArray();
                var expected = Enumerable.Range(0, Rows * width).Select(_ => NextSimilarityValue(random)).ToArray();
                var actual = (float[])expected.Clone();
                for (var y = 0; y < Rows; y++)
                {
                    var center = ((y + ButteraugliMalta.Padding) * stride) + ButteraugliMalta.Padding;
                    ButteraugliMalta.AddLinesScalar(diffs, expected.AsSpan(y * width, width), offsets, lineEnds, center);
                    ButteraugliMalta.AddLines(diffs, actual.AsSpan(y * width, width), offsets, lineEnds, center);
                }

                Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ButteraugliBlursMatchTheTransposingScalarReference()
    {
        // The sigmas of ButteraugliCalculator: kernels of 5 (separable), 7, 13, 15 and 33 taps
        float[] sigmas = [1.2f, 1.56416327805f, 2.7f, 3.22489901262f, 7.15593339443f];
        int[] sizes = [1, 2, 3, 5, 6, 8, 13, 16, 17, 31, 33, 34, 40, 71];
        var random = new Random(20261113);
        var scope = AllocationScope.Create(configuration: null);
        using var arena = new FloatPlaneArena(scope);
        foreach (var sigma in sigmas)
        {
            foreach (var width in sizes)
            {
                foreach (var height in sizes)
                {
                    if (width * height > 1000 && random.Next(3) != 0)
                        continue;

                    var input = arena.Rent(width, height);
                    for (var i = 0; i < input.Span.Length; i++)
                    {
                        input.Span[i] = NextSimilarityValue(random);
                    }

                    // Into another plane (the separable kernel for 5 taps), then in place
                    var expected = arena.Rent(width, height);
                    var actual = arena.Rent(width, height);
                    ButteraugliBlur.BlurScalar(arena, input, sigma, expected, maxDegreeOfParallelism: 1);
                    ButteraugliBlur.Blur(arena, input, sigma, actual, maxDegreeOfParallelism: 1);
                    Assert.Equal(Array.ConvertAll(expected.Span.ToArray(), BitConverter.SingleToInt32Bits), Array.ConvertAll(actual.Span.ToArray(), BitConverter.SingleToInt32Bits));

                    input.Span.CopyTo(expected.Span);
                    input.Span.CopyTo(actual.Span);
                    ButteraugliBlur.BlurScalar(arena, expected, sigma, expected, maxDegreeOfParallelism: 1);
                    ButteraugliBlur.Blur(arena, actual, sigma, actual, maxDegreeOfParallelism: 1);
                    Assert.Equal(Array.ConvertAll(expected.Span.ToArray(), BitConverter.SingleToInt32Bits), Array.ConvertAll(actual.Span.ToArray(), BitConverter.SingleToInt32Bits));
                    arena.Release([input, expected, actual]);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ButteraugliPlaneKernelsMatchTheScalarReference()
    {
        var random = new Random(20261117);
        foreach (var length in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 33, 100 })
        {
            for (var round = 0; round < 4; round++)
            {
                // Values around the thresholds of the branches, on both sides and exactly on them
                var a = Enumerable.Range(0, length).Select(_ => NextBandValue(random)).ToArray();
                var b = Enumerable.Range(0, length).Select(_ => NextBandValue(random)).ToArray();
                for (var channel = 0; channel < 2; channel++)
                {
                    var (expected0, expected1, actual0, actual1) = ((float[])a.Clone(), (float[])b.Clone(), (float[])a.Clone(), (float[])b.Clone());
                    ButteraugliCalculator.SeparateMediumFrequenciesScalar(expected0, expected1, channel);
                    ButteraugliCalculator.SeparateMediumFrequencies(actual0, actual1, channel);
                    AssertBits(expected0, actual0);
                    AssertBits(expected1, actual1);

                    (expected0, expected1, actual0, actual1) = ((float[])a.Clone(), (float[])b.Clone(), (float[])a.Clone(), (float[])b.Clone());
                    ButteraugliCalculator.SeparateHighFrequenciesScalar(expected0, expected1, channel);
                    ButteraugliCalculator.SeparateHighFrequencies(actual0, actual1, channel);
                    AssertBits(expected0, actual0);
                    AssertBits(expected1, actual1);
                }

                var diffmap = Enumerable.Range(0, length).Select(_ => NextSimilarityValue(random)).ToArray();
                var expected = (float[])diffmap.Clone();
                var actual = (float[])diffmap.Clone();
                var weight = (float)(random.NextDouble() * 400);
                ButteraugliCalculator.L2DiffAsymmetricScalar(a, b, weight, weight, expected);
                ButteraugliCalculator.L2DiffAsymmetric(a, b, weight, weight, actual);
                AssertBits(expected, actual);
            }
        }

        foreach (var width in new[] { 1, 3, 4, 6, 7, 8, 10, 11, 14, 19, 22, 40 })
        {
            foreach (var height in new[] { 1, 3, 4, 6, 7, 9 })
            {
                var from = Enumerable.Range(0, width * height).Select(_ => random.Next(4) == 0 ? random.Next(4) : NextSimilarityValue(random)).ToArray();
                var expected = Enumerable.Repeat(float.NaN, width * height).ToArray();
                var actual = (float[])expected.Clone();
                for (var y = 0; y < height; y++)
                {
                    ButteraugliCalculator.FuzzyErosionRowScalar(from, expected, width, height, y, 0, width);
                    ButteraugliCalculator.FuzzyErosionRow(from, actual, width, height, y);
                }

                AssertBits(expected, actual);
            }
        }

        static void AssertBits(float[] expected, float[] actual) => Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));

        static float NextBandValue(Random random)
        {
            float[] thresholds = [0.04f, 0.1f, 0.132f, 0.29f, 1.5f, 5.19175294647f, 28.4691806922f];
            var threshold = thresholds[random.Next(thresholds.Length)];
            return random.Next(6) switch
            {
                0 => threshold,
                1 => -threshold,
                2 => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(threshold) + random.Next(-1, 2)) * (random.Next(2) == 0 ? 1 : -1),
                3 => (float)((random.NextDouble() - 0.5) * 4 * threshold),
                _ => NextSimilarityValue(random),
            };
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Ssimulacra2BlurPassesMatchTheScalarReference()
    {
        var gaussian = new Ssimulacra2Calculator.RecursiveGaussian(1.5);
        var random = new Random(20261116);
        foreach (var length in new[] { 1, 2, 3, 5, 7, 8, 9, 11, 12, 13, 15, 16, 17, 19, 20, 31, 33, 64, 101 })
        {
            for (var round = 0; round < 5; round++)
            {
                var input = Enumerable.Range(0, length).Select(_ => round == 0 ? (float)random.NextDouble() : NextSimilarityValue(random)).ToArray();
                var expected = Enumerable.Repeat(float.NaN, length).ToArray();
                var actual = (float[])expected.Clone();
                gaussian.BlurRowScalar(input, expected);
                gaussian.BlurRow(input, actual);
                Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
            }
        }

        foreach (var width in new[] { 1, 3, 4, 5, 8, 15, 16, 17, 33, 40 })
        {
            foreach (var height in new[] { 1, 2, 5, 6, 7, 12, 30 })
            {
                var input = Enumerable.Range(0, width * height).Select(_ => random.Next(2) == 0 ? (float)random.NextDouble() : NextSimilarityValue(random)).ToArray();

                // The whole plane, then a range of columns; the state starts with anything
                foreach (var (first, end) in new[] { (0, width), (random.Next(width), width) })
                {
                    var expected = Enumerable.Repeat(float.NaN, width * height).ToArray();
                    var actual = (float[])expected.Clone();
                    var expectedState = Enumerable.Range(0, Ssimulacra2Calculator.RecursiveGaussian.StateRows * width).Select(_ => NextSimilarityValue(random)).ToArray();
                    var actualState = (float[])expectedState.Clone();
                    gaussian.BlurColumnsScalar(input, expected, expectedState, width, height, first, end);
                    gaussian.BlurColumns(input, actual, actualState, width, height, first, end);
                    Assert.Equal(Array.ConvertAll(expected, BitConverter.SingleToInt32Bits), Array.ConvertAll(actual, BitConverter.SingleToInt32Bits));
                    Assert.Equal(Array.ConvertAll(expectedState, BitConverter.SingleToInt32Bits), Array.ConvertAll(actualState, BitConverter.SingleToInt32Bits));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Ssimulacra2XybConversionMatchesTheScalarReference()
    {
        var random = new Random(20261119);
        foreach (var length in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 33, 1000 })
        {
            // Linear samples in [0, 1], out of gamut, zeros of both signs, tiny and huge, and every exact 8-bit level
            var red = Enumerable.Range(0, length).Select(i => length == 1000 ? i % 256 / 255f : NextLinear(random)).ToArray();
            var green = Enumerable.Range(0, length).Select(i => length == 1000 ? (i * 7) % 256 / 255f : NextLinear(random)).ToArray();
            var blue = Enumerable.Range(0, length).Select(i => length == 1000 ? (i * 13) % 256 / 255f : NextLinear(random)).ToArray();
            var expected = Enumerable.Range(0, 3).Select(_ => Enumerable.Repeat(float.NaN, length).ToArray()).ToArray();
            var actual = Enumerable.Range(0, 3).Select(_ => Enumerable.Repeat(float.NaN, length).ToArray()).ToArray();
            Ssimulacra2Calculator.ToPositiveXybScalar(red, green, blue, expected[0], expected[1], expected[2]);
            Ssimulacra2Calculator.ToPositiveXyb(red, green, blue, actual[0], actual[1], actual[2]);
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Array.ConvertAll(expected[c], BitConverter.SingleToInt32Bits), Array.ConvertAll(actual[c], BitConverter.SingleToInt32Bits));
            }
        }

        static float NextLinear(Random random) => random.Next(10) switch
        {
            0 => 0f,
            1 => -0f,
            2 => (float)-random.NextDouble(),
            3 => (float)(random.NextDouble() * 1e-30),
            4 => (float)(random.NextDouble() * 1e6),
            5 => 1f,
            _ => (float)random.NextDouble(),
        };
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SsimMapStatisticsAndScoresMatchTheScalarReference()
    {
        var random = new Random(20261114);
        foreach (var width in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 13, 20 })
        {
            foreach (var windowHeight in new[] { 1, 3, 5, 7 })
            {
                for (var round = 0; round < 4; round++)
                {
                    var windowWidth = width >= 7 ? 7 : width % 2 == 0 ? width - 1 : width;
                    var rowLength = width * 4;
                    var expectedRows = Enumerable.Range(0, windowHeight * rowLength).Select(_ => NextFraction(random)).ToArray();
                    var actualRows = expectedRows.Select(value => random.Next(3) == 0 ? value : NextFraction(random)).ToArray();

                    // The rows of a window near a border repeat some rows
                    var slots = Enumerable.Range(0, windowHeight).Select(k => round == 0 ? k : random.Next(windowHeight)).ToArray();
                    var expectedColumns = Enumerable.Repeat(double.NaN, rowLength * 5).ToArray();
                    var actualColumns = (double[])expectedColumns.Clone();
                    DifferenceMapper.SumColumnsScalar(expectedRows, actualRows, slots, rowLength, expectedColumns);
                    DifferenceMapper.SumColumns(expectedRows, actualRows, slots, rowLength, actualColumns);
                    Assert.Equal(Array.ConvertAll(expectedColumns, BitConverter.DoubleToInt64Bits), Array.ConvertAll(actualColumns, BitConverter.DoubleToInt64Bits));

                    var expectedSsim = new double[width];
                    var actualSsim = new double[width];
                    DifferenceMapper.ComputeScoresScalar(expectedColumns, windowWidth, windowHeight, expectedSsim);
                    DifferenceMapper.ComputeScores(expectedColumns, windowWidth, windowHeight, actualSsim);
                    Assert.Equal(Array.ConvertAll(expectedSsim, BitConverter.DoubleToInt64Bits), Array.ConvertAll(actualSsim, BitConverter.DoubleToInt64Bits));
                }
            }
        }

        static double NextFraction(Random random) => random.Next(6) switch
        {
            0 => 0,
            1 => 1,
            2 => random.Next(65536) / 65535.0,
            3 => random.Next(65536) / 65535.0 * (random.Next(65536) / 65535.0),
            _ => random.NextDouble(),
        };
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SsimStatisticsAndScoresMatchTheScalarReference()
    {
        var random = new Random(20261118);
        foreach (var width in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 13, 20 })
        {
            foreach (var windowHeight in new[] { 1, 2, 5, 7 })
            {
                // The statistics of a window of rows, then of the next one: a row leaves and another one enters
                var rows = Enumerable.Range(0, windowHeight + 1).Select(_ => NextRow(random, width)).ToArray();
                var expectedColumns = new int[width * 20];
                var actualColumns = new int[width * 20];
                for (var row = 0; row < windowHeight; row++)
                {
                    SsimAccumulator.UpdateColumnStatisticsScalar(rows[row].Expected, rows[row].Actual, expectedColumns, 1);
                    SsimAccumulator.UpdateColumnStatistics(rows[row].Expected, rows[row].Actual, actualColumns, 1);
                }

                Assert.Equal(expectedColumns, actualColumns);
                var windowWidth = Math.Min(7, width);
                AssertScores(expectedColumns, width, windowWidth, windowHeight, random);

                SsimAccumulator.UpdateColumnStatisticsScalar(rows[0].Expected, rows[0].Actual, expectedColumns, -1);
                SsimAccumulator.UpdateColumnStatistics(rows[0].Expected, rows[0].Actual, actualColumns, -1);
                SsimAccumulator.UpdateColumnStatisticsScalar(rows[windowHeight].Expected, rows[windowHeight].Actual, expectedColumns, 1);
                SsimAccumulator.UpdateColumnStatistics(rows[windowHeight].Expected, rows[windowHeight].Actual, actualColumns, 1);
                Assert.Equal(expectedColumns, actualColumns);
                AssertScores(expectedColumns, width, windowWidth, windowHeight, random);
            }
        }

        static void AssertScores(int[] columns, int width, int windowWidth, int windowHeight, Random random)
        {
            var expected = Enumerable.Range(0, 4).Select(_ => random.NextDouble() * 100).ToArray();
            var actual = (double[])expected.Clone();
            SsimAccumulator.AccumulateWindowsScalar(columns, width, windowWidth, windowHeight, expected);
            SsimAccumulator.AccumulateWindows(columns, width, windowWidth, windowHeight, actual);
            Assert.Equal(Array.ConvertAll(expected, BitConverter.DoubleToInt64Bits), Array.ConvertAll(actual, BitConverter.DoubleToInt64Bits));
        }

        static (byte[] Expected, byte[] Actual) NextRow(Random random, int width)
        {
            var expected = Enumerable.Range(0, width * 4).Select(_ => random.Next(4) switch
            {
                0 => (byte)0,
                1 => byte.MaxValue,
                _ => (byte)random.Next(256),
            }).ToArray();
            var actual = expected.Select(value => random.Next(3) == 0 ? value : (byte)random.Next(256)).ToArray();
            return (expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WideSsimStatisticsAndScoresMatchTheScalarReference()
    {
        var random = new Random(20261115);
        foreach (var sixteenBit in new[] { true, false })
        {
            foreach (var width in new[] { 1, 2, 3, 4, 5, 7, 8, 9, 13, 20 })
            {
                foreach (var windowHeight in new[] { 1, 2, 5, 7 })
                {
                    var windowWidth = Math.Min(7, width);
                    var rowLength = width * 4;
                    var expectedRing = Enumerable.Range(0, windowHeight * rowLength).Select(_ => NextValue(random, sixteenBit)).ToArray();
                    var actualRing = expectedRing.Select(value => random.Next(3) == 0 ? value : NextValue(random, sixteenBit)).ToArray();
                    var windowRow = random.Next(20);
                    var expectedColumns = Enumerable.Repeat(double.NaN, rowLength * 5).ToArray();
                    var actualColumns = (double[])expectedColumns.Clone();
                    WideSimilarityCalculator.ComputeColumnStatisticsScalar(expectedRing, actualRing, expectedColumns, windowRow, windowHeight, rowLength);
                    WideSimilarityCalculator.ComputeColumnStatistics(expectedRing, actualRing, actualColumns, windowRow, windowHeight, rowLength);
                    Assert.Equal(Array.ConvertAll(expectedColumns, BitConverter.DoubleToInt64Bits), Array.ConvertAll(actualColumns, BitConverter.DoubleToInt64Bits));

                    // The sums of the band accumulate the windows of every window row
                    var colorRange = sixteenBit ? 65535 : random.Next(2) == 0 ? 1 : 255;
                    var alphaRange = sixteenBit ? 65535 : 1;
                    var expectedSums = Enumerable.Range(0, 4).Select(_ => random.NextDouble() * 100).ToArray();
                    var actualSums = (double[])expectedSums.Clone();
                    WideSimilarityCalculator.AccumulateWindowsScalar(expectedColumns, width, windowWidth, windowHeight, colorRange, alphaRange, expectedSums);
                    WideSimilarityCalculator.AccumulateWindows(expectedColumns, width, windowWidth, windowHeight, colorRange, alphaRange, actualSums);
                    Assert.Equal(Array.ConvertAll(expectedSums, BitConverter.DoubleToInt64Bits), Array.ConvertAll(actualSums, BitConverter.DoubleToInt64Bits));
                }
            }
        }

        static double NextValue(Random random, bool sixteenBit) => random.Next(5) switch
        {
            0 => 0,
            1 => sixteenBit ? 65535 : 1,
            _ => sixteenBit ? random.Next(65536) : random.NextDouble() * 1.5,
        };
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1LevelsCostMatchesTheContextsOfTheSpecification()
    {
        var random = new Random(20261201);
        for (var txSz = 0; txSz < Av1Constants.TxSizesAll; txSz++)
        {
            var adjTxSz = Av1Tables.AdjustedTxSize[txSz];
            var bwl = (int)Av1Tables.TxWidthLog2[adjTxSz];
            var width = 1 << bwl;
            var height = (int)Av1Tables.TxHeight[adjTxSz];

            // Any scan whose positions come after the ones above and on their left: the anti-diagonals
            var scan = Enumerable.Range(0, width * height).OrderBy(pos => (pos >> bwl) + (pos & (width - 1))).ThenBy(pos => pos).Select(pos => (ushort)pos).ToArray();
            for (var round = 0; round < 20; round++)
            {
                var eob = round < 4 ? round + 1 : random.Next(1, scan.Length + 1);
                var levels = new int[eob];
                for (var i = 0; i < eob; i++)
                {
                    levels[i] = random.Next(4) switch { 0 => 0, 1 => random.Next(-2, 3), 2 => random.Next(-20, 21), _ => random.Next(-5000, 5001) };
                }

                levels[^1] = levels[^1] is 0 ? -1 : levels[^1];
                var baseEobCdf = RandomCdf(random, Av1CdfLayout.CoeffBaseEobSize, Av1Constants.SigCoefContextsEob);
                var eobCtx = random.Next(Av1Constants.SigCoefContextsEob);
                var baseCdf = RandomCdf(random, Av1CdfLayout.CoeffBaseSize, Av1Constants.SigCoefContexts);
                var brCdf = RandomCdf(random, Av1CdfLayout.CoeffBrSize, Av1Constants.LevelContexts);

                // get_coeff_base_ctx and the context of coeff_br (section 8.3.2), from the levels of the neighbors
                var stride = width + 2;
                var coded = new int[(height + 2) * stride];
                var expected = 0;
                for (var c = eob - 1; c >= 0; c--)
                {
                    var row = scan[c] >> bwl;
                    var col = scan[c] & (width - 1);
                    var level = Math.Min(Math.Abs(levels[c]), 15);
                    if (c == eob - 1)
                    {
                        expected += Cost(baseEobCdf, eobCtx * Av1CdfLayout.CoeffBaseEobSize, Math.Min(level, 3) - 1);
                    }
                    else
                    {
                        int[] neighbors = [coded[(row * stride) + col + 1], coded[((row + 1) * stride) + col], coded[((row + 1) * stride) + col + 1], coded[(row * stride) + col + 2], coded[((row + 2) * stride) + col]];
                        var ctx = row == 0 && col == 0 ? 0 : Math.Min((neighbors.Sum(value => Math.Min(value, 3)) + 1) >> 1, 4) + Av1Tables.CoeffBaseCtxOffset[(((txSz * 5) + Math.Min(row, 4)) * 5) + Math.Min(col, 4)];
                        expected += Cost(baseCdf, ctx * Av1CdfLayout.CoeffBaseSize, Math.Min(level, 3));
                    }

                    if (level > 2)
                    {
                        var mag = Math.Min((coded[(row * stride) + col + 1] + coded[((row + 1) * stride) + col] + coded[((row + 1) * stride) + col + 1] + 1) >> 1, 6);
                        var ctx = row == 0 && col == 0 ? mag : row < 2 && col < 2 ? mag + 7 : mag + 14;
                        var remaining = level - 3;
                        for (var i = 0; i < 4; i++)
                        {
                            var symbol = Math.Min(remaining, 3);
                            expected += Cost(brCdf, ctx * Av1CdfLayout.CoeffBrSize, symbol);
                            remaining -= symbol;
                            if (symbol < 3)
                                break;
                        }
                    }

                    coded[(row * stride) + col] = level;
                }

                var map = new byte[(height + Av1TileScratch.LevelMapPadding) * (width + Av1TileScratch.LevelMapPadding)];
                var costs = new ushort[Av1CoefficientCosts.Length];
                Av1CoefficientCosts.Fill(baseEobCdf, baseCdf, brCdf, costs);
                Assert.Equal(expected, Av1TileCoder.GetLevelsCost2D<ushort>(costs, eobCtx, scan.AsSpan(0, eob), levels, map, Av1CoefficientContexts.GetPositions(txSz), bwl));

                // The classes of one dimension read the next levels of the row (the horizontal one) or of the column
                foreach (var isHorizontal in new[] { true, false })
                {
                    map.AsSpan().Clear();
                    expected = GetExpectedCost1D(isHorizontal);
                    Assert.Equal(expected, Av1TileCoder.GetLevelsCost1D<ushort>(costs, eobCtx, scan.AsSpan(0, eob), levels, map, bwl, isHorizontal));
                }

                int GetExpectedCost1D(bool isHorizontal)
                {
                    var codedLevels = new int[(height + 4) * (width + 4)];
                    var cost = 0;
                    for (var c = eob - 1; c >= 0; c--)
                    {
                        var row = scan[c] >> bwl;
                        var col = scan[c] & (width - 1);
                        var index = isHorizontal ? col : row;
                        var level = Math.Min(Math.Abs(levels[c]), 15);
                        int[] neighbors = isHorizontal
                            ? [Coded(0, 1), Coded(1, 0), Coded(0, 2), Coded(0, 3), Coded(0, 4)]
                            : [Coded(1, 0), Coded(0, 1), Coded(2, 0), Coded(3, 0), Coded(4, 0)];
                        if (c == eob - 1)
                        {
                            cost += Cost(baseEobCdf, eobCtx * Av1CdfLayout.CoeffBaseEobSize, Math.Min(level, 3) - 1);
                        }
                        else
                        {
                            var ctx = Math.Min((neighbors.Sum(value => Math.Min(value, 3)) + 1) >> 1, 4) + (index switch { 0 => 26, 1 => 31, _ => 36 });
                            cost += Cost(baseCdf, ctx * Av1CdfLayout.CoeffBaseSize, Math.Min(level, 3));
                        }

                        if (level > 2)
                        {
                            var ctx = Math.Min((neighbors[0] + neighbors[1] + neighbors[2] + 1) >> 1, 6) + (scan[c] is 0 ? 0 : index is 0 ? 7 : 14);
                            var remaining = level - 3;
                            for (var i = 0; i < 4; i++)
                            {
                                var symbol = Math.Min(remaining, 3);
                                cost += Cost(brCdf, ctx * Av1CdfLayout.CoeffBrSize, symbol);
                                remaining -= symbol;
                                if (symbol < 3)
                                    break;
                            }
                        }

                        codedLevels[(row * (width + 4)) + col] = level;

                        int Coded(int rows, int columns) => codedLevels[((row + rows) * (width + 4)) + col + columns];
                    }

                    return cost;
                }
            }
        }

        static int Cost(ushort[] cdf, int offset, int symbol) => Av1Cost.GetCost(cdf[offset + symbol] - (symbol == 0 ? 0 : cdf[offset + symbol - 1]));

        static ushort[] RandomCdf(Random random, int size, int count)
        {
            var result = new ushort[size * count];
            for (var i = 0; i < count; i++)
            {
                var values = Enumerable.Range(0, size - 2).Select(_ => (ushort)random.Next(1, 32768)).Order().Append((ushort)32768).ToArray();
                values.CopyTo(result, i * size);
            }

            return result;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void IncrementalWideSsimMatchesTheStatisticsOfWholeWindows()
    {
        var random = new Random(20261130);
        foreach (var width in new[] { 1, 2, 3, 4, 5, 7, 8, 9, 13, 20, 64 })
        {
            foreach (var windowHeight in new[] { 1, 2, 5, 7 })
            {
                var windowWidth = Math.Min(7, width);
                var rowLength = width * 4;
                var expectedRing = Enumerable.Range(0, windowHeight * rowLength).Select(_ => NextValue(random)).ToArray();
                var actualRing = expectedRing.Select(value => random.Next(3) == 0 ? value : NextValue(random)).ToArray();
                var slid = new double[rowLength * 5];
                WideSimilarityCalculator.ComputeColumnStatisticsScalar(expectedRing, actualRing, slid, windowRow: 0, windowHeight, rowLength);
                var slidScalar = (double[])slid.Clone();
                var whole = new double[rowLength * 5];
                for (var windowRow = 1; windowRow < 20; windowRow++)
                {
                    var slot = (windowRow - 1) % windowHeight * rowLength;
                    var expectedNext = Enumerable.Range(0, rowLength).Select(_ => NextValue(random)).ToArray();
                    var actualNext = Enumerable.Range(0, rowLength).Select(_ => NextValue(random)).ToArray();
                    WideSimilarityCalculator.SlideColumnStatistics(expectedRing.AsSpan(slot, rowLength), actualRing.AsSpan(slot, rowLength), expectedNext, actualNext, slid);
                    WideSimilarityCalculator.SlideColumnStatisticsScalar(expectedRing.AsSpan(slot, rowLength), actualRing.AsSpan(slot, rowLength), expectedNext, actualNext, slidScalar);
                    expectedNext.CopyTo(expectedRing, slot);
                    actualNext.CopyTo(actualRing, slot);
                    WideSimilarityCalculator.ComputeColumnStatisticsScalar(expectedRing, actualRing, whole, windowRow, windowHeight, rowLength);
                    Assert.Equal(Array.ConvertAll(whole, BitConverter.DoubleToInt64Bits), Array.ConvertAll(slid, BitConverter.DoubleToInt64Bits));
                    Assert.Equal(Array.ConvertAll(whole, BitConverter.DoubleToInt64Bits), Array.ConvertAll(slidScalar, BitConverter.DoubleToInt64Bits));

                    var expectedSums = Enumerable.Range(0, 4).Select(_ => random.NextDouble() * 100).ToArray();
                    var actualSums = (double[])expectedSums.Clone();
                    var scalarSums = (double[])expectedSums.Clone();
                    var colorRange = random.Next(2) == 0 ? 65535 : 4095;
                    WideSimilarityCalculator.AccumulateWindowsScalar(whole, width, windowWidth, windowHeight, colorRange, 65535, expectedSums);
                    WideSimilarityCalculator.AccumulateWindowsIncremental(whole, width, windowWidth, windowHeight, colorRange, 65535, actualSums);
                    WideSimilarityCalculator.AccumulateWindowsIncrementalScalar(whole, width, windowWidth, windowHeight, colorRange, 65535, scalarSums);
                    Assert.Equal(Array.ConvertAll(expectedSums, BitConverter.DoubleToInt64Bits), Array.ConvertAll(actualSums, BitConverter.DoubleToInt64Bits));
                    Assert.Equal(Array.ConvertAll(expectedSums, BitConverter.DoubleToInt64Bits), Array.ConvertAll(scalarSums, BitConverter.DoubleToInt64Bits));
                }
            }
        }

        static double NextValue(Random random) => random.Next(5) switch
        {
            0 => 0,
            1 => 65535,
            _ => random.Next(65536),
        };
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static float NextSimilarityValue(Random random) => random.Next(12) switch
    {
        0 => 0f,
        1 => -0f,
        2 => (float)(random.NextDouble() * 1e-38),
        3 => (float)((random.NextDouble() - 0.5) * 1e30),
        4 => random.Next(-3, 4),
        _ => (float)((random.NextDouble() - 0.5) * random.Next(1, 200)),
    };

    #endregion

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ImageReductionByRowsMatchesTheScalarReference()
    {
        // Reductions along x, y or both, with columns that depend on the row or not, every wrap mode, smooth and box
        // sampling, regions of the frame; runs repeated over rows (the taps and the sums of the rows are kept), moved,
        // rows read in any order, and leases renewed
        var random = new Random(20261112);
        var scope = AllocationScope.Create(configuration: null);
        using var narrow = new Image<Rgba32>(37, 29);
        using var wide = new Image<Rgba64>(23, 41);
        for (var y = 0; y < narrow.Height; y++)
        {
            for (var x = 0; x < narrow.Width; x++)
            {
                narrow.Frames[0][x, y] = new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), random.Next(4) switch
                {
                    0 => 0,
                    1 => 255,
                    _ => (byte)random.Next(256),
                });
            }
        }

        for (var y = 0; y < wide.Height; y++)
        {
            for (var x = 0; x < wide.Width; x++)
            {
                wide.Frames[0][x, y] = new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), random.Next(4) switch
                {
                    0 => 0,
                    1 => ushort.MaxValue,
                    _ => (ushort)random.Next(1, 65536),
                });
            }
        }

        const int CanvasWidth = 64;
        using var canvas = new Image<Rgba64>(CanvasWidth, 4);
        var modes = Enum.GetValues<ImageWrapMode>();
        for (var round = 0; round < 400; round++)
        {
            ImageFrame frame = (round & 1) == 0 ? narrow.Frames[0] : wide.Frames[0];
            Rectangle? region = null;
            if (random.Next(3) == 0)
            {
                var left = random.Next(frame.Width);
                var top = random.Next(frame.Height);
                region = new Rectangle(left, top, random.Next(1, frame.Width - left + 1), random.Next(1, frame.Height - top + 1));
            }

            // The second number is zero: the rows of the canvas stay rows of the image
            var scaleX = random.Next(4) == 0 ? 1 + random.NextDouble() : 0.03 + random.NextDouble();
            var scaleY = random.Next(4) == 0 ? 1 + random.NextDouble() : 0.03 + random.NextDouble();
            var skew = random.Next(2) == 0 ? 0 : (random.NextDouble() - 0.5) * 2;
            var transform = new AffineTransform(scaleX, 0, skew, scaleY, (random.NextDouble() - 0.5) * 40, (random.NextDouble() - 0.5) * 40);
            var modeX = modes[random.Next(modes.Length)];
            var modeY = modes[random.Next(modes.Length)];
            var sampling = random.Next(3) == 0 ? ImageSampling.Box : ImageSampling.Smooth;

            // Two leases of runs: the same run over consecutive rows, sometimes moved, sometimes on any row
            var calls = new List<(int Lease, int Y, int X, int Count)>();
            for (var lease = 0; lease < 2; lease++)
            {
                var start = random.Next(-8, CanvasWidth);
                var count = random.Next(1, CanvasWidth + 1);
                var row = random.Next(-20, 40);
                for (var i = 0; i < 16; i++)
                {
                    if (random.Next(6) == 0)
                    {
                        start = random.Next(-8, CanvasWidth);
                        count = random.Next(1, CanvasWidth + 1);
                    }

                    row = random.Next(6) == 0 ? random.Next(-20, 60) : row + 1;
                    calls.Add((lease, row, start, count));
                }
            }

            var expected = Evaluate(useVectorKernels: false);
            var actual = Evaluate(useVectorKernels: true);
            Assert.Equal(expected, actual);

            ushort[] Evaluate(bool useVectorKernels)
            {
                using var evaluator = new ImageEvaluator(scope) { UseVectorKernels = useVectorKernels };
                evaluator.Prepare(frame, region, transform, modeX, modeY, sampling, canvas.Frames[0], CanvasWidth, "region");
                var colors = new List<ushort>();
                for (var lease = 0; lease < 2; lease++)
                {
                    evaluator.Begin();
                    try
                    {
                        foreach (var call in calls)
                        {
                            if (call.Lease == lease)
                            {
                                colors.AddRange(evaluator.Evaluate(call.Y, call.X, call.Count));
                            }
                        }
                    }
                    finally
                    {
                        evaluator.End();
                    }
                }

                return [.. colors];
            }
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 0.5)]
    [InlineData(true, 0.5)]
    public void ReducedImageObservesTheCancellationTokenForEachPixel(bool useVectorKernels, double skew)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var canvas = new Image<Rgba32>(16, 16);
        using var image = new Image<Rgba32>(1024, 1024);
        using var evaluator = new ImageEvaluator(AllocationScope.Create(configuration: null)) { UseVectorKernels = useVectorKernels, CancellationToken = cancellation.Token };
        var transform = new AffineTransform(1 / 512d, skew / 512, 0, 1 / 512d, 0, 0);
        evaluator.Prepare(image.Frames[0], new Rectangle(0, 0, 1024, 1024), transform, ImageWrapMode.Repeat, ImageWrapMode.Repeat, ImageSampling.Box, canvas.Frames[0], 16, "region");
        evaluator.Begin();
        try
        {
            Assert.Throws<OperationCanceledException>(() => evaluator.Evaluate(0, 0, 1).Length);
        }
        finally
        {
            evaluator.End();
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ImagePixelsReadOneByOneMatchTheScalarReference()
    {
        // Turned, skewed, scaled and mirrored images, read with the cubic filter or interpolated, every wrap mode, regions
        // of the frame, rectangles that are not made of whole pixels, and a limit that leaves no room for the segments
        var random = new Random(20261113);
        var roomy = AllocationScope.Create(configuration: null);
        var tight = AllocationScope.Create(new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 16384 } });
        using var narrow = new Image<Rgba32>(37, 29);
        using var wide = new Image<Rgba64>(70, 9);
        for (var y = 0; y < narrow.Height; y++)
        {
            for (var x = 0; x < narrow.Width; x++)
            {
                narrow.Frames[0][x, y] = new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), random.Next(4) switch
                {
                    0 => 0,
                    1 => 255,
                    _ => (byte)random.Next(256),
                });
            }
        }

        for (var y = 0; y < wide.Height; y++)
        {
            for (var x = 0; x < wide.Width; x++)
            {
                wide.Frames[0][x, y] = new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), random.Next(4) switch
                {
                    0 => 0,
                    1 => ushort.MaxValue,
                    _ => (ushort)random.Next(1, 65536),
                });
            }
        }

        const int CanvasWidth = 48;
        using var canvas = new Image<Rgba64>(CanvasWidth, 4);
        var modes = Enum.GetValues<ImageWrapMode>();
        for (var round = 0; round < 600; round++)
        {
            ImageFrame frame = (round & 1) == 0 ? narrow.Frames[0] : wide.Frames[0];
            Rectangle? region = null;
            if (random.Next(3) == 0)
            {
                var left = random.Next(frame.Width);
                var top = random.Next(frame.Height);
                region = new Rectangle(left, top, random.Next(1, frame.Width - left + 1), random.Next(1, frame.Height - top + 1));
            }

            var angle = random.Next(4) == 0 ? 0 : random.NextDouble() * 360;
            var scale = random.Next(4) == 0 ? 1 : 0.3 + (random.NextDouble() * 3);
            var transform = AffineTransform.CreateScale(random.Next(5) == 0 ? -scale : scale, scale)
                .Then(AffineTransform.CreateRotation(angle, new PointD(random.Next(-10, 40), random.Next(-10, 40))))
                .Then(AffineTransform.CreateTranslation((random.NextDouble() - 0.5) * 30, (random.NextDouble() - 0.5) * 30));
            var modeX = modes[random.Next(modes.Length)];
            var modeY = modes[random.Next(modes.Length)];
            var sampling = random.Next(3) switch
            {
                0 => ImageSampling.Bilinear,
                _ => ImageSampling.Bicubic,
            };
            var domain = random.Next(5) == 0 ? new RectangleD(random.NextDouble() * 4, random.NextDouble() * 4, random.NextDouble() * 20, random.NextDouble() * 6) : (RectangleD?)null;
            var scope = random.Next(4) == 0 ? tight : roomy;
            var calls = new List<(int Y, int X, int Count)>();
            for (var i = 0; i < 12; i++)
            {
                calls.Add((random.Next(-10, 50), random.Next(-8, CanvasWidth), random.Next(1, CanvasWidth + 1)));
            }

            var expected = Evaluate(useVectorKernels: false);
            var actual = Evaluate(useVectorKernels: true);
            Assert.Equal(expected, actual);

            ushort[] Evaluate(bool useVectorKernels)
            {
                using var evaluator = new ImageEvaluator(scope) { UseVectorKernels = useVectorKernels };
                evaluator.Prepare(frame, region, transform, modeX, modeY, sampling, canvas.Frames[0], CanvasWidth, "region");
                if (domain is { } rectangle)
                {
                    evaluator.SetDomain(rectangle);
                }

                var colors = new List<ushort>();
                evaluator.Begin();
                try
                {
                    foreach (var (y, x, count) in calls)
                    {
                        colors.AddRange(evaluator.Evaluate(y, x, count));
                    }
                }
                finally
                {
                    evaluator.End();
                }

                return [.. colors];
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingSourceOverOf8BitPixelsMatchesTheScalarReference()
    {
        // The division of the vectorized path: by 2^16, then by 255 as a product and a shift, below 2^32
        var scale = 255UL * CoverageRasterizer.FullCoverage;
        Assert.True((255 * scale) + (scale / 2) < (1UL << 32));
        for (uint y = 0; y < 65536; y++)
        {
            Assert.True((ulong)y * 32897 < (1UL << 32));
            Assert.Equal(y / 255, (y * 32897) >> 23);
        }

        // Over a transparent pixel, the general formulas give the paint and the alpha (E + Q / 2) >> 16
        var mismatches = 0;
        for (ulong paintAlpha = 1; paintAlpha <= 255; paintAlpha++)
        {
            for (ulong q = 1; q <= CoverageRasterizer.FullCoverage; q++)
            {
                var total = paintAlpha * q * 255;
                var isSame = (total + (scale / 2)) / scale == ((paintAlpha * q) + (CoverageRasterizer.FullCoverage / 2)) >> 16
                    && ((255 * total) + (total / 2)) / total == 255
                    && (total + (total / 2)) / total == 1;
                mismatches += isSame ? 0 : 1;
            }
        }

        Assert.Equal(0, mismatches);

        var random = new Random(20261014);
        int[] lengths = [1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 33, 64, 101, 160];
        foreach (var length in lengths)
        {
            for (var round = 0; round < 64; round++)
            {
                var pixels = new byte[length * 4];
                random.NextBytes(pixels);
                var opaqueShare = round % 4;
                var backdrop = round / 16 % 2 == 0 ? (byte)255 : (byte)0;
                for (var i = 0; i < length; i++)
                {
                    // Runs of opaque pixels (or of transparent ones, as on a layer), translucent and transparent ones
                    pixels[(i * 4) + 3] = opaqueShare == 0 || random.Next(4) < opaqueShare ? backdrop : random.Next(3) == 0 ? (byte)0 : (byte)random.Next(256);
                }

                var coverage = new uint[length];
                for (var i = 0; i < length; i++)
                {
                    coverage[i] = random.Next(4) switch
                    {
                        0 => 0,
                        1 => CoverageRasterizer.FullCoverage,
                        2 => (uint)random.Next(1, 256),
                        _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                    };
                }

                if (round % 2 == 1)
                {
                    // Runs covered entirely, as inside a shape: an opaque paint is written to their whole blocks
                    for (var i = random.Next(8); i < length; i += random.Next(1, 24))
                    {
                        var end = Math.Min(length, i + random.Next(1, 48));
                        coverage.AsSpan(i..end).Fill(CoverageRasterizer.FullCoverage);
                        i = end;
                    }
                }

                if (round >= 32)
                {
                    // Runs without coverage, as outside of a clip: they are skipped up to the block of the next covered pixel
                    for (var i = random.Next(8); i < length; i += random.Next(1, 24))
                    {
                        var end = Math.Min(length, i + random.Next(1, 40));
                        coverage.AsSpan(i..end).Clear();
                        i = end;
                    }
                }

                var colors = new ushort[length * 4];
                for (var i = 0; i < colors.Length; i++)
                {
                    colors[i] = (i & 3) == 3 && random.Next(3) == 0 ? (random.Next(2) == 0 ? (ushort)0 : (ushort)255) : (ushort)random.Next(256);
                }

                var paintAlpha = (round / 4 % 4) switch
                {
                    0 => 255,
                    1 => 0,
                    _ => random.Next(256),
                };
                var color = new DrawingColor((ushort)random.Next(256), (ushort)random.Next(256), (ushort)random.Next(256), (ushort)paintAlpha);

                var expected = (byte[])pixels.Clone();
                var actual = (byte[])pixels.Clone();
                DrawingKernels.CompositeOverScalar<byte>(expected, 4, coverage, new DrawingSource(color));
                DrawingKernels.CompositeOver8(actual, coverage, new DrawingSource(color));
                Assert.Equal(expected, actual);
                if (Avx2.IsSupported)
                {
                    actual = (byte[])pixels.Clone();
                    DrawingKernels.CompositeOver8Avx2(actual, coverage, new DrawingSource(color));
                    Assert.Equal(expected, actual);
                }

                if (Avx512BW.IsSupported)
                {
                    actual = (byte[])pixels.Clone();
                    DrawingKernels.CompositeOver8Avx512(actual, coverage, new DrawingSource(color));
                    Assert.Equal(expected, actual);
                }

                expected = (byte[])pixels.Clone();
                actual = (byte[])pixels.Clone();
                DrawingKernels.CompositeOverScalar<byte>(expected, 4, coverage, new DrawingSource(colors));
                DrawingKernels.CompositeOver8(actual, coverage, new DrawingSource(colors));
                Assert.Equal(expected, actual);
                if (Avx2.IsSupported)
                {
                    actual = (byte[])pixels.Clone();
                    DrawingKernels.CompositeOver8Avx2(actual, coverage, new DrawingSource(colors));
                    Assert.Equal(expected, actual);
                }

                if (Avx512BW.IsSupported)
                {
                    actual = (byte[])pixels.Clone();
                    DrawingKernels.CompositeOver8Avx512(actual, coverage, new DrawingSource(colors));
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingEventSortMatchesTheScalarSort()
    {
        // The packed events of a row: random, many equal values, a descending run, and the value the network pads with
        var random = new Random(20261125);
        for (var length = 0; length <= CoverageRasterizer.MaxVectorSortLength; length++)
        {
            for (var round = 0; round < 4; round++)
            {
                var values = new ulong[length];
                for (var i = 0; i < length; i++)
                {
                    values[i] = round switch
                    {
                        0 => (ulong)random.NextInt64(long.MinValue, long.MaxValue),
                        1 => (ulong)random.Next(8),
                        2 => (ulong)(length - i),
                        _ => random.Next(4) == 0 ? ulong.MaxValue : (ulong)random.NextInt64() << 1,
                    };
                }

                var expected = values.ToArray();
                expected.AsSpan().Sort();
                if (Vector512.IsHardwareAccelerated)
                {
                    CoverageRasterizer.SortVector512(values);
                    Assert.Equal(expected, values);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingSourceOverOf16BitPixelsMatchesTheScalarReference()
    {
        // The products stay below 2^48, and the color below 2^49: a double holds them exactly
        var scale = 65535UL * CoverageRasterizer.FullCoverage;
        Assert.True(65535 * scale < (1UL << 48));
        Assert.True((65535 * scale) + (scale / 2) < (1UL << 49));

        var random = new Random(20261019);
        int[] lengths = [2, 3, 4, 5, 7, 8, 9, 16, 17, 33, 64, 101];
        foreach (var channels in new[] { 4, 1 })
        {
            foreach (var length in lengths)
            {
                for (var round = 0; round < 96; round++)
                {
                    var pixels = new ushort[length * channels];
                    var colors = new ushort[length * 4];
                    var coverage = new uint[length];
                    var opaqueShare = round % 4;
                    for (var i = 0; i < length; i++)
                    {
                        for (var c = 0; c < channels; c++)
                        {
                            pixels[(i * channels) + c] = (ushort)random.Next(65536);
                        }

                        if (channels == 4)
                        {
                            // Runs of opaque pixels, translucent and transparent ones
                            pixels[(i * 4) + 3] = opaqueShare == 0 || random.Next(4) < opaqueShare ? ushort.MaxValue : random.Next(3) == 0 ? (ushort)0 : (ushort)random.Next(65536);
                        }

                        for (var c = 0; c < 4; c++)
                        {
                            colors[(i * 4) + c] = (ushort)random.Next(65536);
                        }

                        colors[(i * 4) + 3] = random.Next(4) switch
                        {
                            0 => 0,
                            1 => ushort.MaxValue,
                            2 => 32768,
                            _ => (ushort)random.Next(65536),
                        };

                        coverage[i] = random.Next(5) switch
                        {
                            0 => 0,
                            1 => CoverageRasterizer.FullCoverage,
                            2 => (uint)random.Next(1, 256),
                            3 => random.Next(2) == 0 ? 32768u : 65535u,
                            _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                        };

                        if (round >= 48)
                        {
                            // A paint one step from the pixel with half of the full weight: x / S is a whole number
                            var step = random.Next(2) == 0 ? -1 : 1;
                            for (var c = 0; c < Math.Min(channels, 3); c++)
                            {
                                colors[(i * 4) + c] = (ushort)Math.Clamp(pixels[(i * channels) + c] + step, 0, 65535);
                            }
                        }
                    }

                    if (round % 8 == 7)
                    {
                        // Runs without coverage, as outside of a clip
                        for (var i = random.Next(8); i < length; i += random.Next(1, 24))
                        {
                            var end = Math.Min(length, i + random.Next(1, 40));
                            coverage.AsSpan(i..end).Clear();
                            i = end;
                        }
                    }

                    var paintAlpha = (round / 4 % 4) switch
                    {
                        0 => 65535,
                        1 => 32768,
                        2 => 0,
                        _ => random.Next(65536),
                    };
                    var color = new DrawingColor(colors[0], colors[1], colors[2], (ushort)paintAlpha);

                    var expected = (ushort[])pixels.Clone();
                    var actual = (ushort[])pixels.Clone();
                    DrawingKernels.CompositeOverScalar<ushort>(expected, channels, coverage, new DrawingSource(color));
                    DrawingKernels.CompositeOver16(actual, channels, coverage, new DrawingSource(color));
                    Assert.Equal(expected, actual);

                    expected = (ushort[])pixels.Clone();
                    actual = (ushort[])pixels.Clone();
                    DrawingKernels.CompositeOverScalar<ushort>(expected, channels, coverage, new DrawingSource(colors));
                    DrawingKernels.CompositeOver16(actual, channels, coverage, new DrawingSource(colors));
                    Assert.Equal(expected, actual);
                }
            }
        }

        // Every paint one step from the pixel, at the weights that make x / S whole, and their neighbors
        foreach (var (paintAlpha, q) in new (ushort, uint)[] { (65535, 32768), (32768, 65535), (65535, 32767), (65535, 32769), (65535, 1), (1, 1), (65535, 65535) })
        {
            for (var value = 0; value < 65536; value += 7)
            {
                var pixel = (ushort)value;
                var paint = (ushort)Math.Min(value + 1, 65535);
                ushort[] expected = [pixel, pixel, pixel, ushort.MaxValue, pixel, pixel, pixel, ushort.MaxValue];
                ushort[] actual = [.. expected];
                var source = new DrawingSource(new DrawingColor(paint, (ushort)(pixel == 0 ? 0 : pixel - 1), pixel, paintAlpha));
                DrawingKernels.CompositeOverScalar<ushort>(expected, 4, [q, q], source);
                DrawingKernels.CompositeOver16(actual, 4, [q, q], source);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingSourceOfColorsMatchesThePixelByPixelFormulas()
    {
        // A run of full coverage stores the colors; a pixel on its own always goes through the formulas
        var random = new Random(20261018);
        CheckSource<byte>(random, byte.MaxValue);
        CheckSource<ushort>(random, ushort.MaxValue);

        static void CheckSource<TSample>(Random random, int max)
            where TSample : unmanaged, IBinaryInteger<TSample>, IMinMaxValue<TSample>
        {
            int[] lengths = [16, 17, 31, 64, 101];
            foreach (var length in lengths)
            {
                for (var round = 0; round < 64; round++)
                {
                    var pixels = new TSample[length * 4];
                    var colors = new ushort[length * 4];
                    var coverage = new uint[length];
                    var fullShare = round % 4;
                    for (var i = 0; i < length; i++)
                    {
                        for (var c = 0; c < 4; c++)
                        {
                            pixels[(i * 4) + c] = TSample.CreateTruncating(random.Next(max + 1));
                            colors[(i * 4) + c] = (ushort)random.Next(max + 1);
                        }

                        // Transparent pixels with a hidden color, and paints without opacity
                        if (random.Next(4) == 0)
                        {
                            pixels[(i * 4) + 3] = TSample.Zero;
                        }

                        if (random.Next(4) == 0)
                        {
                            colors[(i * 4) + 3] = 0;
                        }

                        coverage[i] = fullShare == 3 || random.Next(3) < fullShare ? CoverageRasterizer.FullCoverage : random.Next(3) switch
                        {
                            0 => 0,
                            1 => (uint)random.Next(1, 256),
                            _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                        };
                    }

                    var expected = (TSample[])pixels.Clone();
                    for (var i = 0; i < length; i++)
                    {
                        DrawingKernels.Composite<TSample>(expected.AsSpan(i * 4, 4), 4, coverage.AsSpan(i, 1), new DrawingSource(colors.AsSpan(i * 4, 4), CompositeMode.Source));
                    }

                    var actual = (TSample[])pixels.Clone();
                    DrawingKernels.Composite<TSample>(actual, 4, coverage, new DrawingSource(colors, CompositeMode.Source));
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingSampleTablesMatchTheFormulas()
    {
        // Every operator with the separable blend modes, on the stored samples and in linear light, for gray, color and
        // color with alpha: the pixels covered entirely of the alpha of the table get its samples, the others the formulas
        var random = new Random(20261112);
        byte[] transfers = [0, CicpTransfer.Srgb, CicpTransfer.Linear];
        int[] lengths = [256, 300, 1031];
        foreach (var transfer in transfers)
        {
            for (var blend = BlendMode.Normal; blend < BlendMode.Hue; blend++)
            {
                foreach (var mode in Enum.GetValues<CompositeMode>())
                {
                    if (transfer == 0 && blend == BlendMode.Normal && mode is CompositeMode.SourceOver or CompositeMode.Source)
                        continue;

                    foreach (var (channels, isBlueFirst) in new[] { (1, false), (3, false), (4, false), (4, true) })
                    {
                        Check(random, channels, isBlueFirst, new DrawingSource(NextPaint(random), mode, blend, transfer), lengths[random.Next(lengths.Length)]);
                    }
                }
            }
        }

        static void Check(Random random, int channels, bool isBlueFirst, DrawingSource source, int length)
        {
            // Most pixels of one alpha (the one of the first pixel covered entirely), some of others
            var alpha = (byte)(random.Next(4) switch
            {
                0 => byte.MaxValue,
                1 => 0,
                _ => random.Next(256),
            });

            var pixels = new byte[length * channels];
            var coverage = new uint[length];
            random.NextBytes(pixels);
            for (var i = 0; i < length; i++)
            {
                if (channels == 4)
                {
                    pixels[(i * 4) + 3] = i == 0 || random.Next(8) != 0 ? alpha : (byte)random.Next(256);
                }

                coverage[i] = i == 0 || random.Next(4) != 0 ? CoverageRasterizer.FullCoverage : random.Next(3) switch
                {
                    0 => 0,
                    1 => (uint)random.Next(1, 256),
                    _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                };
            }

            var expected = (byte[])pixels.Clone();
            DrawingKernels.CompositeWithFormulas<byte>(expected, channels, coverage, source, isBlueFirst);
            var actual = (byte[])pixels.Clone();
            Assert.True(DrawingKernels.TryCompositeWithTable(actual, channels, coverage, source, isBlueFirst));
            Assert.Equal(expected, actual);
        }

        static DrawingColor NextPaint(Random random)
        {
            var alpha = random.Next(4) switch
            {
                0 => byte.MaxValue,
                1 => 0,
                _ => random.Next(256),
            };

            return new DrawingColor((ushort)random.Next(256), (ushort)random.Next(256), (ushort)random.Next(256), (ushort)alpha);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingPaintsBehindThePixelsMatchTheFormulas()
    {
        // A paint put behind 8-bit pixels with alpha (the paper behind a page): opaque, transparent and translucent pixels
        // in runs and alone, every coverage, opaque paints and others, in both orders of the colors and in linear light
        var random = new Random(20261129);
        for (var iteration = 0; iteration < 400; iteration++)
        {
            var length = random.Next(1, 700);
            var pixels = new byte[length * 4];
            var coverage = new uint[length];
            random.NextBytes(pixels);
            var alpha = (byte)0;
            var full = true;
            for (var i = 0; i < length; i++)
            {
                // Runs of one alpha and of one coverage, as in a row of a page
                if (random.Next(6) == 0)
                {
                    alpha = (byte)(random.Next(3) switch
                    {
                        0 => 0,
                        1 => byte.MaxValue,
                        _ => random.Next(256),
                    });
                }

                if (random.Next(8) == 0)
                {
                    full = !full;
                }

                pixels[(i * 4) + 3] = random.Next(10) == 0 ? (byte)random.Next(256) : alpha;
                coverage[i] = full ? CoverageRasterizer.FullCoverage : random.Next(3) switch
                {
                    0 => 0,
                    1 => (uint)random.Next(1, 256),
                    _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                };
            }

            var paintAlpha = random.Next(4) == 0 ? (ushort)random.Next(256) : byte.MaxValue;
            var paint = new DrawingColor((ushort)random.Next(256), (ushort)random.Next(256), (ushort)random.Next(256), paintAlpha);
            var transfer = random.Next(8) == 0 ? CicpTransfer.Srgb : (byte)0;
            var source = new DrawingSource(paint, CompositeMode.DestinationOver, BlendMode.Normal, transfer);
            var isBlueFirst = random.Next(2) == 0;
            var expected = (byte[])pixels.Clone();
            DrawingKernels.CompositeWithFormulas<byte>(expected, 4, coverage, source, isBlueFirst);
            var actual = (byte[])pixels.Clone();
            DrawingKernels.Composite<byte>(actual, 4, coverage, source, isBlueFirst);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingBlendedPaintsMatchTheScalarReference()
    {
        // Every blend mode with every operator, on 8-bit and 16-bit color pixels, with a paint per pixel or a single paint:
        // transparent and opaque paints and pixels, and every coverage
        var random = new Random(20261113);
        for (var blend = BlendMode.Multiply; blend <= BlendMode.Luminosity; blend++)
        {
            foreach (var mode in Enum.GetValues<CompositeMode>())
            {
                foreach (var (channels, isBlueFirst) in new[] { (3, false), (4, false), (4, true), (1, false) })
                {
                    Check<byte>(random, channels, isBlueFirst, blend, mode, random.Next(1, 200));
                    Check<ushort>(random, channels, isBlueFirst, blend, mode, random.Next(1, 200));
                }
            }
        }

        static void Check<TSample>(Random random, int channels, bool isBlueFirst, BlendMode blend, CompositeMode mode, int length)
            where TSample : unmanaged, IBinaryInteger<TSample>, IMinMaxValue<TSample>
        {
            var max = int.CreateTruncating(TSample.MaxValue);
            var pixels = new TSample[length * channels];
            var coverage = new uint[length];
            var colors = new ushort[length * 4];
            for (var i = 0; i < pixels.Length; i++)
            {
                pixels[i] = TSample.CreateTruncating(Next(random, max));
            }

            for (var i = 0; i < colors.Length; i++)
            {
                colors[i] = (ushort)Next(random, max);
            }

            for (var i = 0; i < length; i++)
            {
                coverage[i] = random.Next(3) switch
                {
                    0 => CoverageRasterizer.FullCoverage,
                    1 => 0,
                    _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                };
            }

            var single = new DrawingColor(colors[0], colors[1], colors[2], colors[3]);
            foreach (var isSingle in new[] { false, true })
            {
                var source = isSingle ? new DrawingSource(single, mode, blend) : new DrawingSource(colors, mode, blend);
                var expected = (TSample[])pixels.Clone();
                DrawingKernels.CompositeBlendedScalar<TSample>(expected, channels, coverage, source, isBlueFirst);
                var actual = (TSample[])pixels.Clone();
                DrawingKernels.CompositeWithFormulas<TSample>(actual, channels, coverage, source, isBlueFirst);
                Assert.Equal(expected, actual);
            }
        }

        // The extremes, for the branches of the blend modes, and any sample
        static int Next(Random random, int max) => random.Next(4) switch
        {
            0 => 0,
            1 => max,
            _ => random.Next(max + 1),
        };
    }

    [Fact]
    public void DrawingSamplesBlendedWithoutDoublesMatchTheFormulasForEveryPairAndWidthOfVectors()
    {
        // The proof of the separable modes of SampleBlendFunctions: the 65,536 pairs of a sample and an opaque backdrop
        const int Length = 256;
        var coverage = new uint[Length];
        coverage.AsSpan().Fill(CoverageRasterizer.FullCoverage);
        var paint = new ushort[Length * 4];
        var backdrop = new ushort[Length * 4];
        var expected = new ushort[Length * 4];
        for (var d = 0; d < Length; d++)
        {
            backdrop.AsSpan(d * 4, 3).Fill((ushort)d);
            backdrop[(d * 4) + 3] = 255;
        }

        for (var blend = BlendMode.Multiply; blend < BlendMode.Hue; blend++)
        {
            for (var s = 0; s < 256; s++)
            {
                for (var d = 0; d < Length; d++)
                {
                    paint.AsSpan(d * 4, 3).Fill((ushort)s);
                    paint[(d * 4) + 3] = 200;
                    BlendWithTheReference(blend, paint.AsSpan(d * 4, 4), backdrop.AsSpan(d * 4, 4), isBlueFirst: false, 255, expected.AsSpan(d * 4, 4));
                }

                CheckBlendedSamples(expected, blend, paint, backdrop, coverage, isBlueFirst: false);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingColorsBlendedWithoutDoublesMatchTheFormulasForEveryWidthOfVectors()
    {
        // The modes that take a whole color, on opaque pixels: the ends of the range, colors close to a gray (small
        // denominators, components just out of the range) and any color
        var random = new Random(20261230);
        const int Length = 256;
        var coverage = new uint[Length];
        coverage.AsSpan().Fill(CoverageRasterizer.FullCoverage);
        var paint = new ushort[Length * 4];
        var backdrop = new ushort[Length * 4];
        var expected = new ushort[Length * 4];
        for (var blend = BlendMode.Hue; blend <= BlendMode.Luminosity; blend++)
        {
            for (var round = 0; round < 300; round++)
            {
                for (var i = 0; i < Length; i++)
                {
                    Next(random, paint.AsSpan(i * 4, 4));
                    Next(random, backdrop.AsSpan(i * 4, 4));
                    BlendWithTheReference(blend, paint.AsSpan(i * 4, 4), backdrop.AsSpan(i * 4, 4), isBlueFirst: round % 2 == 0, 255, expected.AsSpan(i * 4, 4));
                }

                CheckBlendedSamples(expected, blend, paint, backdrop, coverage, isBlueFirst: round % 2 == 0);
            }
        }

        static void Next(Random random, Span<ushort> color)
        {
            ReadOnlySpan<byte> ends = [0, 1, 2, 127, 128, 253, 254, 255];
            var kind = random.Next(3);
            var gray = random.Next(256);
            for (var c = 0; c < 3; c++)
            {
                color[c] = (ushort)(kind switch
                {
                    0 => ends[random.Next(ends.Length)],
                    1 => Math.Clamp(gray + random.Next(-2, 3), 0, 255),
                    _ => random.Next(256),
                });
            }

            color[3] = 255;
        }
    }

    [Fact]
    public void DrawingSeparableBlendModesMatchTheScalarReferenceForEveryPairOfSamples()
    {
        // Each row blends one sample of the paint with every sample of an opaque or translucent pixel: the integer and the
        // floating-point paths of every separable mode, for pixels with and without alpha
        const int Length = 256;
        var coverage = new uint[Length];
        coverage.AsSpan().Fill(CoverageRasterizer.FullCoverage);
        var colors = new ushort[Length * 4];
        for (var blend = BlendMode.Multiply; blend < BlendMode.Hue; blend++)
        {
            foreach (var (channels, alpha) in new[] { (3, 255), (4, 255), (4, 200) })
            {
                var pixels = new byte[Length * channels];
                for (var d = 0; d < Length; d++)
                {
                    pixels.AsSpan(d * channels, channels).Fill((byte)d);
                    if (channels == 4)
                    {
                        pixels[(d * 4) + 3] = (byte)alpha;
                    }
                }

                for (var s = 0; s < 256; s++)
                {
                    for (var i = 0; i < Length; i++)
                    {
                        colors.AsSpan(i * 4, 3).Fill((ushort)s);
                        colors[(i * 4) + 3] = 255;
                    }

                    CheckBlendedPaint<byte>(pixels, channels, coverage, new DrawingSource(colors, CompositeMode.SourceOver, blend), isBlueFirst: false);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingBlendedPaintsOfEveryLengthMatchTheScalarReference()
    {
        // The values around the branches of the blend modes, grays and equal components, opaque and translucent blocks,
        // on every length around the blocks and the chunks of the kernel
        var random = new Random(20261228);
        for (var blend = BlendMode.Multiply; blend <= BlendMode.Luminosity; blend++)
        {
            for (var length = 1; length <= 70; length++)
            {
                foreach (var (channels, isBlueFirst) in new[] { (3, false), (3, true), (4, false), (4, true) })
                {
                    Check<byte>(random, channels, isBlueFirst, blend, length);
                    Check<ushort>(random, channels, isBlueFirst, blend, length);
                }
            }
        }

        static void Check<TSample>(Random random, int channels, bool isBlueFirst, BlendMode blend, int length)
            where TSample : unmanaged, IBinaryInteger<TSample>, IMinMaxValue<TSample>
        {
            var max = int.CreateTruncating(TSample.MaxValue);
            var pixels = new TSample[length * channels];
            var coverage = new uint[length];
            var colors = new ushort[length * 4];
            var pixelAlphas = random.Next(3);
            var paintAlphas = random.Next(3);
            var coverages = random.Next(3);
            Span<int> color = stackalloc int[4];
            for (var i = 0; i < length; i++)
            {
                NextBlendedColor(random, max, pixelAlphas, color);
                for (var c = 0; c < channels; c++)
                {
                    pixels[(i * channels) + c] = TSample.CreateTruncating(color[c]);
                }

                NextBlendedColor(random, max, paintAlphas, color);
                for (var c = 0; c < 4; c++)
                {
                    colors[(i * 4) + c] = (ushort)color[c];
                }

                // Every pixel covered, runs without coverage, any coverage
                coverage[i] = coverages switch
                {
                    0 => CoverageRasterizer.FullCoverage,
                    1 => i / 6 % 2 == 0 ? 0 : (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                    _ => (uint)random.Next((int)CoverageRasterizer.FullCoverage + 1),
                };
            }

            CheckBlendedPaint<TSample>(pixels, channels, coverage, new DrawingSource(colors, CompositeMode.SourceOver, blend), isBlueFirst);
            CheckBlendedPaint<TSample>(pixels, channels, coverage, new DrawingSource(new DrawingColor(colors[0], colors[1], colors[2], colors[3]), CompositeMode.SourceOver, blend), isBlueFirst);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingBlendedColorsAreTheSameForEveryWidthOfVectors()
    {
        // The widest vectors of the processor are the only ones a drawing uses: the others are computed here, by the
        // software fallback of the runtime when the processor does not have them
        var random = new Random(20261229);
        const int Length = 64;
        var backdrop = new ushort[Length * 4];
        var colors = new ushort[Length * 4];
        var coverage = new uint[Length];
        coverage.AsSpan().Fill(CoverageRasterizer.FullCoverage);
        for (var blend = BlendMode.Multiply; blend <= BlendMode.Luminosity; blend++)
        {
            for (var round = 0; round < 60; round++)
            {
                var max = round % 2 == 0 ? byte.MaxValue : ushort.MaxValue;
                for (var i = 0; i < Length; i++)
                {
                    NextBlendedColor(random, max, round % 3, backdrop.AsSpan(i * 4, 4));
                    NextBlendedColor(random, max, 2, colors.AsSpan(i * 4, 4));
                }

                foreach (var isBlueFirst in new[] { false, true })
                {
                    // The reference on pixels whose paint is opaque and replaces them: the blended colors
                    var expected = new ushort[Length * 4];
                    for (var i = 0; i < Length; i++)
                    {
                        BlendWithTheReference(blend, colors.AsSpan(i * 4, 4), backdrop.AsSpan(i * 4, 4), isBlueFirst, max, expected.AsSpan(i * 4, 4));
                    }

                    var narrow = (ushort[])colors.Clone();
                    DrawingKernels.BlendColors<DoubleLanes128, Vector128<double>>(blend, narrow, isSingle: false, backdrop, coverage, (ushort)max, isBlueFirst);
                    ClearTransparentColors(narrow);
                    Assert.Equal(expected, narrow);

                    var wide = (ushort[])colors.Clone();
                    DrawingKernels.BlendColors<DoubleLanes256, Vector256<double>>(blend, wide, isSingle: false, backdrop, coverage, (ushort)max, isBlueFirst);
                    ClearTransparentColors(wide);
                    Assert.Equal(expected, wide);
                    if (max == byte.MaxValue)
                    {
                        CheckBlendedSamples(expected, blend, colors, backdrop, coverage, isBlueFirst);
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingBlendFunctionsOfVectorsGiveTheBitsOfTheScalarOnes()
    {
        // Before any rounding to samples: a difference of one unit in the last place is a failure
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.MultiplyBlend>>(BlendMode.Multiply);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.ScreenBlend>>(BlendMode.Screen);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.OverlayBlend>>(BlendMode.Overlay);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.DarkenBlend>>(BlendMode.Darken);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.LightenBlend>>(BlendMode.Lighten);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.ColorDodgeBlend>>(BlendMode.ColorDodge);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.ColorBurnBlend>>(BlendMode.ColorBurn);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.HardLightBlend>>(BlendMode.HardLight);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.SoftLightBlend>>(BlendMode.SoftLight);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.DifferenceBlend>>(BlendMode.Difference);
        Check<BlendFunctions.SeparableColorBlend<BlendFunctions.ExclusionBlend>>(BlendMode.Exclusion);
        Check<BlendFunctions.HueBlend>(BlendMode.Hue);
        Check<BlendFunctions.SaturationBlend>(BlendMode.Saturation);
        Check<BlendFunctions.ColorBlend>(BlendMode.Color);
        Check<BlendFunctions.LuminosityBlend>(BlendMode.Luminosity);

        static void Check<TBlend>(BlendMode blend)
            where TBlend : BlendFunctions.IColorBlend
        {
            CheckLanes<TBlend, DoubleLanes128, Vector128<double>>(blend);
            CheckLanes<TBlend, DoubleLanes256, Vector256<double>>(blend);
        }

        static void CheckLanes<TBlend, TLanes, TVector>(BlendMode blend)
            where TBlend : BlendFunctions.IColorBlend
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            var random = new Random(20261230);
            var values = new double[6][];
            for (var c = 0; c < values.Length; c++)
            {
                values[c] = new double[TLanes.Count];
            }

            var actual = new double[3][];
            for (var c = 0; c < actual.Length; c++)
            {
                actual[c] = new double[TLanes.Count];
            }

            Span<int> color = stackalloc int[4];
            Span<double> s = stackalloc double[3];
            Span<double> d = stackalloc double[3];
            Span<double> expected = stackalloc double[3];
            for (var round = 0; round < 20_000; round++)
            {
                var max = round % 2 == 0 ? byte.MaxValue : ushort.MaxValue;
                for (var lane = 0; lane < TLanes.Count; lane++)
                {
                    for (var c = 0; c < values.Length; c += 3)
                    {
                        NextBlendedColor(random, max, 0, color);
                        values[c][lane] = color[0] / (double)max;
                        values[c + 1][lane] = color[1] / (double)max;
                        values[c + 2][lane] = color[2] / (double)max;
                    }
                }

                var source = new BlendFunctions.Color<TVector>(TLanes.Load(values[0]), TLanes.Load(values[1]), TLanes.Load(values[2]));
                var backdrop = new BlendFunctions.Color<TVector>(TLanes.Load(values[3]), TLanes.Load(values[4]), TLanes.Load(values[5]));
                TBlend.Blend<TLanes, TVector>(source, backdrop, out var result);
                TLanes.Store(result.Red, actual[0]);
                TLanes.Store(result.Green, actual[1]);
                TLanes.Store(result.Blue, actual[2]);
                for (var lane = 0; lane < TLanes.Count; lane++)
                {
                    for (var c = 0; c < 3; c++)
                    {
                        s[c] = values[c][lane];
                        d[c] = values[c + 3][lane];
                    }

                    BlendFunctions.Blend(blend, s, d, expected);
                    for (var c = 0; c < 3; c++)
                    {
                        if (expected[c] != actual[c][lane])
                            Assert.Fail($"{blend} of ({s[0]:R}, {s[1]:R}, {s[2]:R}) and ({d[0]:R}, {d[1]:R}, {d[2]:R}): component {c} is {actual[c][lane]:R} instead of {expected[c]:R}");
                    }
                }
            }
        }
    }

    private static void BlendWithTheReference(BlendMode blend, ReadOnlySpan<ushort> paint, ReadOnlySpan<ushort> backdrop, bool isBlueFirst, int max, Span<ushort> result)
    {
        // The color of a paint without opacity is unspecified
        result.Clear();
        if (paint[3] == 0)
            return;

        var red = isBlueFirst ? 2 : 0;
        double scale = max;
        Span<double> s = [paint[red] / scale, paint[1] / scale, paint[2 - red] / scale];
        Span<double> d = [backdrop[red] / scale, backdrop[1] / scale, backdrop[2 - red] / scale];
        Span<double> b = stackalloc double[3];
        BlendFunctions.Blend(blend, s, d, b);
        var opacity = backdrop[3] / scale;
        ReadOnlySpan<int> indices = [red, 1, 2 - red];
        for (var c = 0; c < 3; c++)
        {
            result[indices[c]] = (ushort)Math.Clamp(Math.Floor(((((1 - opacity) * s[c]) + (opacity * b[c])) * max) + 0.5 + (1.0 / 1048576)), 0, max);
        }

        result[3] = paint[3];
    }

    private static void ClearTransparentColors(Span<ushort> colors)
    {
        for (var i = 0; i < colors.Length; i += 4)
        {
            if (colors[i + 3] == 0)
            {
                colors.Slice(i, 4).Clear();
            }
        }
    }

    /// <summary>Blends 8-bit samples with every width of vectors: the processor computes those it does not have by software.</summary>
    private static void CheckBlendedSamples(ushort[] expected, BlendMode blend, ushort[] paint, ushort[] backdrop, uint[] coverage, bool isBlueFirst)
    {
        Check<SampleLanes128, Vector128<ushort>, Vector128<float>>(expected, blend, paint, backdrop, coverage, isBlueFirst);
        Check<SampleLanes256, Vector256<ushort>, Vector256<float>>(expected, blend, paint, backdrop, coverage, isBlueFirst);
        Check<SampleLanes512, Vector512<ushort>, Vector512<float>>(expected, blend, paint, backdrop, coverage, isBlueFirst);

        static void Check<TLanes, TWords, TFloats>(ushort[] expected, BlendMode blend, ushort[] paint, ushort[] backdrop, uint[] coverage, bool isBlueFirst)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            var actual = new ushort[paint.Length];
            DrawingKernels.BlendSamples<TLanes, TWords, TFloats>(blend, paint, isSingle: false, backdrop, coverage, actual, isBlueFirst);
            ClearTransparentColors(actual);
            if (!expected.AsSpan().SequenceEqual(actual))
            {
                var sample = expected.AsSpan().CommonPrefixLength(actual);
                var pixel = sample / 4 * 4;
                Assert.Fail($"{blend} of ({paint[pixel]}, {paint[pixel + 1]}, {paint[pixel + 2]}) and ({backdrop[pixel]}, {backdrop[pixel + 1]}, {backdrop[pixel + 2]}, {backdrop[pixel + 3]}) with {typeof(TLanes).Name}: component {sample % 4} is {actual[sample]} instead of {expected[sample]}");
            }
        }
    }

    private static void CheckBlendedPaint<TSample>(ReadOnlySpan<TSample> pixels, int channels, ReadOnlySpan<uint> coverage, scoped in DrawingSource source, bool isBlueFirst)
        where TSample : unmanaged, IBinaryInteger<TSample>, IMinMaxValue<TSample>
    {
        var expected = pixels.ToArray();
        DrawingKernels.CompositeBlendedScalar<TSample>(expected, channels, coverage, source, isBlueFirst);
        var actual = pixels.ToArray();
        DrawingKernels.CompositeWithFormulas<TSample>(actual, channels, coverage, source, isBlueFirst);
        if (!expected.AsSpan().SequenceEqual(actual))
        {
            var sample = expected.AsSpan().CommonPrefixLength(actual);
            Assert.Fail($"{source.Blend}, {channels} channels of {typeof(TSample).Name}, {coverage.Length} pixels, blue first: {isBlueFirst}: sample {sample} is {actual[sample]} instead of {expected[sample]}");
        }
    }

    /// <summary>A color around the branches of the blend modes; the alpha is opaque (0), opaque or transparent (1), or any (2).</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void NextBlendedColor<T>(Random random, int max, int alphas, Span<T> color)
        where T : IBinaryInteger<T>
    {
        var first = Next(random, max);
        var kind = random.Next(4);
        color[0] = T.CreateTruncating(first);
        color[1] = T.CreateTruncating(kind is 0 or 1 ? first : Next(random, max));
        color[2] = T.CreateTruncating(kind is 0 or 2 ? first : Next(random, max));
        color[3] = T.CreateTruncating(alphas switch
        {
            0 => max,
            1 => random.Next(2) * max,
            _ => Next(random, max),
        });

        static int Next(Random random, int max) => random.Next(12) switch
        {
            0 => 0,
            1 => 1,
            2 => max / 2,
            3 => (max / 2) + 1,
            4 => max - 1,
            5 => max,
            6 => max / 4,
            _ => random.Next(max + 1),
        };
    }

    [Fact]
    public void DrawingColorsReadFromAFrameOfTheSameFormatAreItsConvertedColors()
    {
        // Every sample of every channel (the channels are converted on their own), and every 16-bit gray
        CheckColors(256, i => new Rgba32((byte)i, (byte)(255 - i), (byte)(i * 37), (byte)(i * 101)));
        CheckColors(256, i => new Bgra32((byte)i, (byte)(255 - i), (byte)(i * 37), (byte)(i * 101)));
        CheckColors(256, i => new Rgb24((byte)i, (byte)(255 - i), (byte)(i * 37)));
        CheckColors(256, i => new Gray8((byte)i));
        CheckColors(65536, i => new Gray16((ushort)i));
        CheckColors(65536, i => new Rgba64((ushort)i, (ushort)(65535 - i), (ushort)(i * 37), (ushort)(i * 101)));

        static void CheckColors<TPixel>(int count, Func<int, TPixel> create)
            where TPixel : unmanaged
        {
            const int Width = 256;
            using var image = new Image<TPixel>(Width, count / Width);
            for (var i = 0; i < count; i++)
            {
                image.Frames[0][i % Width, i / Width] = create(i);
            }

            var storage = image.Frames[0].GetStorage();
            var colors = new Rgba64[Width];
            var expected = new ushort[Width * 4];
            for (var y = 0; y < image.Height; y++)
            {
                DrawingKernels.ReadColors<TPixel>(storage, y, 0, colors);
                DrawingKernels.ConvertColors<TPixel>(colors, expected);

                // Runs that start anywhere, around the length of a vector
                foreach (var (start, length) in new[] { (0, Width), (1, Width - 1), (3, 5), (5, 3), (7, 17), (2, 1) })
                {
                    var actual = new ushort[length * 4];
                    DrawingKernels.ReadDrawingColors<TPixel>(storage, y, start, actual);
                    Assert.Equal(expected.AsSpan(start * 4, length * 4).ToArray(), actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingConvertedColorsMatchTheConversionOfEachColor()
    {
        var random = new Random(20261112);
        CheckColors<Rgba32>(random);
        CheckColors<Bgra32>(random);
        CheckColors<Rgb24>(random);
        CheckColors<Rgba64>(random);
        CheckColors<Gray8>(random);
        CheckColors<Gray16>(random);

        static void CheckColors<TPixel>(Random random)
            where TPixel : unmanaged
        {
            foreach (var length in new[] { 1, 2, 3, 4, 5, 7, 8, 9, 63, 64, 65, 130 })
            {
                var colors = new Rgba64[length];
                for (var i = 0; i < length; i++)
                {
                    var alpha = random.Next(4) switch
                    {
                        0 => 0,
                        1 => ushort.MaxValue,
                        _ => random.Next(65536),
                    };

                    colors[i] = new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)alpha);
                }

                var actual = new ushort[length * 4];
                DrawingKernels.ConvertColors<TPixel>(colors, actual);
                for (var i = 0; i < length; i++)
                {
                    var expected = DrawingKernels.ConvertColor<TPixel>(colors[i]);
                    ushort[] expectedSamples = [expected.C0, expected.C1, expected.C2, expected.Alpha];
                    Assert.Equal(expectedSamples, actual.AsSpan(i * 4, 4).ToArray());
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingBlurSumsMatchTheScalarReference()
    {
        var random = new Random(20261015);
        int[] lengths = [1, 2, 3, 4, 5, 7, 8, 9, 16, 33, 100];
        int[] tapCounts = [1, 2, 3, 4, 7, 13, 38];
        foreach (var length in lengths)
        {
            foreach (var taps in tapCounts)
            {
                var weights = Enumerable.Range(0, taps).Select(_ => random.NextDouble() / taps).ToArray();
                for (var round = 0; round < 6; round++)
                {
                    // Rows that start before, at and after the first pixel, and that end beyond the last one
                    var firstColumn = random.Next(-taps - 2, Math.Max(1, length - taps + 3));
                    var count = random.Next(1, length + taps + 4);
                    var values = Enumerable.Range(0, length).Select(_ => random.Next(4) == 0 ? 0 : random.Next(3) == 0 ? 1 : random.NextDouble()).ToArray();
                    var premultiplied = Enumerable.Range(0, length * 4).Select(_ => random.Next(4) == 0 ? 0 : random.NextDouble() * 65535).ToArray();

                    var expected = new float[count * 4];
                    var actual = new float[count * 4];
                    BlurKernels.BlurRowScalar(premultiplied, weights, firstColumn, expected);
                    BlurKernels.BlurRow(premultiplied, weights, firstColumn, actual);
                    Assert.Equal(expected, actual);

                    expected = new float[count];
                    actual = new float[count];
                    BlurKernels.BlurValuesScalar(values, weights, firstColumn, expected);
                    BlurKernels.BlurValues(values, weights, firstColumn, actual);
                    Assert.Equal(expected, actual);

                    // Rows added in groups to sums that start from zero: what adding them one at a time to cleared sums gives
                    var sumLength = count * 4;
                    var rowCount = random.Next(1, (2 * BlurKernels.MaxSummedRows) + 3);
                    var rows = Enumerable.Range(0, (rowCount + 2) * sumLength).Select(_ => random.Next(5) == 0 ? 0f : (float)(random.NextDouble() * 70000)).ToArray();
                    var offsets = Enumerable.Range(0, rowCount).Select(_ => random.Next(rowCount + 2) * sumLength).ToArray();
                    var rowWeights = Enumerable.Range(0, rowCount).Select(_ => weights[random.Next(taps)]).ToArray();
                    var expectedSums = new double[sumLength];
                    for (var k = 0; k < rowCount; k++)
                    {
                        for (var i = 0; i < sumLength; i++)
                        {
                            expectedSums[i] += rowWeights[k] * rows[offsets[k] + i];
                        }
                    }

                    var actualSums = Enumerable.Range(0, sumLength).Select(_ => double.NaN).ToArray();
                    var scalarSums = (double[])actualSums.Clone();
                    for (var first = 0; first < rowCount; first += BlurKernels.MaxSummedRows)
                    {
                        var group = Math.Min(BlurKernels.MaxSummedRows, rowCount - first);
                        BlurKernels.SumRows(actualSums, rows, offsets.AsSpan(first, group), rowWeights.AsSpan(first, group), isFirst: first == 0);
                        BlurKernels.SumRowsScalar(scalarSums, rows, offsets.AsSpan(first, group), rowWeights.AsSpan(first, group), isFirst: first == 0);
                    }

                    Assert.Equal(expectedSums, actualSums);
                    Assert.Equal(expectedSums, scalarSums);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingFilterBlurColumnStripsMatchTheColumnByColumnReference()
    {
        // Surfaces narrower than a strip, between two strips, shorter than the windows; edges inside, around and across
        // the surface; the weights below a deviation of 2 and the three boxes of odd and even sizes above it, up to boxes
        // many times wider than the edges, whose first windows sum repeated positions once with a weight
        var random = new Random(20261019);
        var scope = AllocationScope.Create(configuration: null);
        (int Width, int Height)[] sizes = [(1, 1), (1, 19), (19, 1), (3, 2), (7, 13), (8, 8), (9, 30), (17, 5), (33, 12)];
        double[] sigmas = [0.4, 1, 1.7, 1.99, 2, 2.6, 3, 3.5, 5.5, 12, 60];
        foreach (var (width, height) in sizes)
        {
            foreach (var sigma in sigmas)
            {
                foreach (var mode in Enum.GetValues<FilterEdgeMode>())
                {
                    var bounds = new Rectangle(random.Next(-4, 5), random.Next(-4, 5), width, height);
                    var edges = random.Next(3) switch
                    {
                        0 => bounds,
                        1 => Rectangle.FromLTRB(bounds.Left - random.Next(4), bounds.Top - random.Next(4), bounds.Right + random.Next(4), bounds.Bottom + random.Next(4)),
                        _ => new Rectangle(bounds.Left + random.Next(-3, 4), bounds.Top + random.Next(-3, 4), Math.Max(1, width + random.Next(-3, 4)), Math.Max(1, height + random.Next(-3, 4))),
                    };
                    var extent = random.Next(2) == 0 ? edges : Rectangle.FromLTRB(edges.Left - 2, edges.Top - 3, edges.Right + 1, edges.Bottom + 2);
                    var values = Enumerable.Range(0, 4 * width * height).Select(_ => random.Next(5) == 0 ? 0f : (float)random.NextDouble()).ToArray();
                    var sigmaX = random.Next(3) == 0 ? 0 : sigma * random.NextDouble();
                    // The strips and the lines summed a pixel at a time, together and the lines alone (they blur the columns then)
                    var expected = Blur(useColumnStrips: false, useVectorPixels: false);
                    foreach (var actual in new[] { Blur(useColumnStrips: true, useVectorPixels: true), Blur(useColumnStrips: false, useVectorPixels: true) })
                    {
                        for (var i = 0; i < expected.Length; i++)
                        {
                            Assert.Equal(BitConverter.SingleToInt32Bits(expected[i]), BitConverter.SingleToInt32Bits(actual[i]));
                        }
                    }

                    float[] Blur(bool useColumnStrips, bool useVectorPixels)
                    {
                        using var processor = new FilterProcessor(scope, ImageConfiguration.Default) { UseColumnStrips = useColumnStrips, UseVectorPixels = useVectorPixels };
                        processor.Configure(edges, edgeOverride: null, 1, 1, 1, 0, 0, 1, 0, 0, CancellationToken.None);
                        processor.Extent = extent;
                        using var surface = new FilterSurface(scope, bounds);
                        values.CopyTo(surface.Values);
                        processor.Blur(surface, sigmaX, sigma, mode);
                        return surface.Values.ToArray();
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingGradientAnglesMatchTheDeterministicArcTangent()
    {
        // Both zeros, infinities, values that are not numbers, equal magnitudes, the axes and the diagonals, tiny and huge
        // ratios, then random vectors of every quadrant
        double[] specials = [0, -0.0, 1, -1, 0.5, -2.5, 3, 1e-300, -1e-300, double.Epsilon, 1e300, -1e300, double.MaxValue, double.PositiveInfinity, double.NegativeInfinity, double.NaN, 0.1, -0.3, 1e-8];
        var pairs = new List<(double Y, double X)>();
        foreach (var y in specials)
        {
            foreach (var x in specials)
            {
                pairs.Add((y, x));
            }
        }

        var random = new Random(20261112);
        for (var i = 0; i < 4000; i++)
        {
            var scale = random.Next(3) switch
            {
                0 => 1.0,
                1 => 1000.0,
                _ => 1e-5,
            };
            pairs.Add(((random.NextDouble() - 0.5) * scale, (random.NextDouble() - 0.5) * scale));
        }

        Check<DoubleLanes128, Vector128<double>>(pairs);
        Check<DoubleLanes256, Vector256<double>>(pairs);
        Check<DoubleLanes512, Vector512<double>>(pairs);

        static void Check<TLanes, TVector>(List<(double Y, double X)> pairs)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            var count = TLanes.Count;
            var ys = new double[count];
            var xs = new double[count];
            var angles = new double[count];
            for (var start = 0; start < pairs.Count; start += count)
            {
                for (var lane = 0; lane < count; lane++)
                {
                    (ys[lane], xs[lane]) = pairs[(start + lane) % pairs.Count];
                }

                TLanes.Store(GradientEvaluator.Atan2<TLanes, TVector>(TLanes.Load(ys), TLanes.Load(xs)), angles);
                for (var lane = 0; lane < count; lane++)
                {
                    var expected = DeterministicAngle.Atan2(ys[lane], xs[lane]);
                    Assert.True(double.IsNaN(expected) ? double.IsNaN(angles[lane]) : BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(angles[lane]), $"atan2({ys[lane]}, {xs[lane]})");
                }
            }
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Rgba64)]
    public void DrawingGradientsMatchTheScalarPaths(PixelFormat format)
    {
        // Every kind of gradient, spread mode and placement, with stops of every kind: the parameters, then the colors,
        // of runs of every length and start (the canvas is narrower than some vectors at its last columns)
        GradientStop[][] stopSets =
        [
            [new(0, new Rgba64(65535, 0, 0, 65535)), new(0.3, new Rgba64(0, 65535, 0, 65535)), new(0.7, new Rgba64(0, 0, 65535, 32768)), new(1, new Rgba64(65535, 65535, 0, 65535))],
            [new(0.2, new Rgba64(1000, 20000, 65535, 0)), new(0.2, new Rgba64(9000, 0, 300, 400)), new(0.5, new Rgba64(65535, 65535, 65535, 65535)), new(0.6, new Rgba64(0, 0, 0, 0))],
            [new(0.4, new Rgba64(12345, 23456, 34567, 45678))],
        ];
        var transforms = new[] { AffineTransform.Identity, AffineTransform.CreateRotation(27, new PointD(30, 10)).Then(AffineTransform.CreateScale(1.5, 0.75)) };
        var brushes = new List<Func<GradientStop[], GradientSpreadMode, AffineTransform, bool, GradientColorSpace, GradientBrush>>
        {
            (stops, s, t, d, c) => new LinearGradientBrush(new PointD(3.5, 2), new PointD(61, 19), stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new LinearGradientBrush(new PointD(5, 1), new PointD(50, 1), stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new LinearGradientBrush(new PointD(5, 1), new PointD(5, 20), stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new RadialGradientBrush(new PointD(30.25, 11.5), 17, stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new RadialGradientBrush(new PointD(30.25, 11.5), 17, 6, stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new RadialGradientBrush(new PointD(30.25, 11.5), 17, stops) { FocalPoint = new PointD(25, 8), SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new RadialGradientBrush(new PointD(30.25, 11.5), 17, 9, stops) { FocalPoint = new PointD(25, 8), FocalRadius = 3, SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new RadialGradientBrush(new PointD(30.25, 11.5), 4, stops) { FocalPoint = new PointD(5, 3), FocalRadius = 2, SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new SweepGradientBrush(new PointD(31, 11), stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
            (stops, s, t, d, c) => new SweepGradientBrush(new PointD(31.5, 11.5), -40, 200, stops) { SpreadMode = s, Transform = t, Dither = d, ColorSpace = c },
        };

        foreach (var stops in stopSets)
        {
            foreach (var create in brushes)
            {
                foreach (var spread in Enum.GetValues<GradientSpreadMode>())
                {
                    foreach (var transform in transforms)
                    {
                        foreach (var dither in new[] { false, true })
                        {
                            foreach (var colorSpace in new[] { GradientColorSpace.Encoded, GradientColorSpace.Oklab })
                            {
                                var brush = create(stops, spread, transform, dither, colorSpace);
                                Check(format, brush, $"{brush.GetType().Name} {spread} {transform.IsIdentity} {dither} {colorSpace} {stops.Length}");
                            }
                        }
                    }
                }
            }
        }

        static void Check(PixelFormat format, GradientBrush brush, string name)
        {
            using var expected = DrawingTestSupport.Create(format, 67, 23);
            using var actual = DrawingTestSupport.Create(format, 67, 23);
            Resampler.TestForceScalar = true;
            try
            {
                Draw(expected, brush);
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }

            Draw(actual, brush);
            Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]), message: name);
        }

        static void Draw(Image image, GradientBrush brush)
            => image.Draw(canvas =>
            {
                canvas.Fill(brush);
                canvas.FillRectangle(brush, new RectangleD(3.25, 2, 41, 9));
                canvas.FillEllipse(brush, new PointD(40, 15), 23.5, 6.25);
            }, TestContext.Current.CancellationToken);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingFilterPixelConversionsMatchTheScalarReferences()
    {
        // Every length up to a few pixels, extreme samples, and values that are not colors: negative, beyond one, tiny
        // alphas, infinities and values that are not numbers
        var random = new Random(20261113);
        float[] specials = [0, -0f, 1, -1, 2, 1e-30f, 1e-45f, float.Epsilon, 0.5f, 1 - 1e-7f, float.PositiveInfinity, float.NegativeInfinity, float.NaN, 1 / 65535f, 0.5f / 255];
        double[][] matrices =
        [
            ColorMatrix.CreateSepia(0.7).Values.ToArray(),
            ColorMatrix.CreateHueRotation(77).Values.ToArray(),
            [3, -2, 0.5, 1, -0.25, -1, 0, 0, 0, 1.5, 1e300, 1e300, 0, 0, 0, 1e308, -1e308, 1e308, -1e308, 0],
            [.. Enumerable.Range(0, 20).Select(_ => (random.NextDouble() * 4) - 2)],
        ];
        for (var round = 0; round < 2000; round++)
        {
            var count = random.Next(0, 12);
            var colors = new Rgba64[count];
            for (var i = 0; i < count; i++)
            {
                colors[i] = new Rgba64(NextSample(), NextSample(), NextSample(), NextSample());
            }

            var expected = new float[4 * count];
            var actual = new float[4 * count];
            FilterProcessor.ConvertRowScalar(colors, expected);
            FilterProcessor.ConvertRow(colors, actual);
            AssertSameBits(expected, actual);

            var values = new float[4 * count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = random.Next(4) switch
                {
                    0 => specials[random.Next(specials.Length)],
                    1 => (float)(random.NextDouble() * 1.2) - 0.1f,
                    _ => (float)random.NextDouble(),
                };
            }

            var expectedWide = new Rgba64[count];
            var actualWide = new Rgba64[count];
            FilterProcessor.WriteRowScalar(values, expectedWide, default, isWide: true);
            FilterProcessor.WriteRow(values, actualWide);
            Assert.Equal(expectedWide, actualWide);

            var expectedNarrow = new Rgba32[count];
            var actualNarrow = new Rgba32[count];
            FilterProcessor.WriteRowScalar(values, default, expectedNarrow, isWide: false);
            FilterProcessor.WriteRow(values, actualNarrow);
            Assert.Equal(expectedNarrow, actualNarrow);

            var matrix = matrices[random.Next(matrices.Length)];
            var expectedMatrix = values.ToArray();
            var actualMatrix = values.ToArray();
            FilterProcessor.ApplyColorMatrixScalar(expectedMatrix, matrix);
            FilterProcessor.ApplyColorMatrix(actualMatrix, matrix);
            AssertSameBits(expectedMatrix, actualMatrix);
        }

        ushort NextSample() => random.Next(4) switch
        {
            0 => 0,
            1 => ushort.MaxValue,
            _ => (ushort)random.Next(65536),
        };

        static void AssertSameBits(float[] expected, float[] actual)
        {
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(expected[i]), BitConverter.SingleToInt32Bits(actual[i]));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingFilterShadowCompositingMatchesTheScalarReference()
    {
        // Shadows inside, around and beyond the surface, translucent and opaque pixels, the shadow alone or under them
        var random = new Random(20261114);
        var scope = AllocationScope.Create(configuration: null);
        for (var round = 0; round < 300; round++)
        {
            var bounds = new Rectangle(random.Next(-4, 5), random.Next(-4, 5), random.Next(1, 12), random.Next(1, 9));
            var shadowBounds = new Rectangle(bounds.Left + random.Next(-3, 4), bounds.Top + random.Next(-3, 4), random.Next(1, 14), random.Next(1, 11));
            var values = Enumerable.Range(0, 4 * bounds.Width * bounds.Height).Select(_ => random.Next(5) == 0 ? 0f : (float)random.NextDouble()).ToArray();
            var alphas = Enumerable.Range(0, 4 * shadowBounds.Width * shadowBounds.Height).Select(_ => random.Next(6) == 0 ? (float)(random.NextDouble() * 3) - 1 : (float)random.NextDouble()).ToArray();
            var (shiftX, shiftY) = (random.Next(-3, 4), random.Next(-3, 4));
            var (red, green, blue, opacity) = (random.NextDouble(), random.NextDouble(), random.NextDouble(), random.Next(4) == 0 ? 1 : random.NextDouble() * 1.5);
            var shadowOnly = random.Next(3) == 0;
            using var shadow = new FilterSurface(scope, shadowBounds);
            alphas.CopyTo(shadow.Values);
            using var expected = new FilterSurface(scope, bounds);
            using var actual = new FilterSurface(scope, bounds);
            values.CopyTo(expected.Values);
            values.CopyTo(actual.Values);
            FilterProcessor.CompositeShadowScalar(expected, shadow, shiftX, shiftY, red, green, blue, opacity, shadowOnly, bounds.Top, bounds.Bottom);
            FilterProcessor.CompositeShadow(actual, shadow, shiftX, shiftY, red, green, blue, opacity, shadowOnly, bounds.Top, bounds.Bottom);
            for (var i = 0; i < values.Length; i++)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(expected.Values[i]), BitConverter.SingleToInt32Bits(actual.Values[i]));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingTurbulenceOfTheFourChannelsMatchesTheReferenceOfEachChannel()
    {
        var random = new Random(20261019);
        Span<double> sums = stackalloc double[4];
        foreach (var seed in new[] { 0, 7, 12345, -3, int.MaxValue })
        {
            var primitive = new TurbulencePrimitive(FilterTurbulenceType.Turbulence, 0.1, 0.1, 1, seed);
            for (var i = 0; i < 2000; i++)
            {
                // Points on both sides of the origin, near the lattice and far from it, and stitching on tiles of any position
                var scale = random.Next(3) switch
                {
                    0 => 4,
                    1 => 300,
                    _ => 3000,
                };
                var x = (random.NextDouble() - 0.5) * scale;
                var y = random.Next(8) == 0 ? Math.Floor(x) : (random.NextDouble() - 0.5) * scale;
                var octaves = random.Next(0, 9);
                var isFractal = random.Next(2) == 0;
                var isStitching = random.Next(2) == 0;
                var stitch = new TurbulencePrimitive.Stitch
                {
                    Width = random.Next(1, 300),
                    Height = random.Next(1, 300),
                    WrapX = 4096 + random.Next(-300, 600),
                    WrapY = 4096 + random.Next(-300, 600),
                };

                primitive.GetTurbulence(x, y, octaves, isFractal, isStitching, stitch, sums);
                var vector = primitive.GetTurbulenceVector(x, y, octaves, isFractal, isStitching, stitch);
                for (var channel = 0; channel < 4; channel++)
                {
                    Assert.Equal(BitConverter.DoubleToInt64Bits(primitive.GetTurbulence(channel, x, y, octaves, isFractal, isStitching, stitch)), BitConverter.DoubleToInt64Bits(sums[channel]));
                    Assert.Equal(BitConverter.DoubleToInt64Bits(sums[channel]), BitConverter.DoubleToInt64Bits(vector[channel]));
                }
            }
        }
    }

    [Fact]
    public void DrawingTurbulenceMatchesTheScalarPath()
    {
        // The pixels of the filter, from the noise to the premultiplied colors, on subregions that start anywhere
        foreach (var (type, format) in new[] { (FilterTurbulenceType.FractalNoise, PixelFormat.RgbaFloat), (FilterTurbulenceType.Turbulence, PixelFormat.RgbaFloat), (FilterTurbulenceType.FractalNoise, PixelFormat.Rgba64) })
        {
            foreach (var stitch in new[] { false, true })
            {
                Check(new FilterGraph(new TurbulencePrimitive(type, 0.07, 0.11, 3, 42) { StitchTiles = stitch, Subregion = new RectangleD(3, 2, 51, 17) }), format, $"{type} {format} {stitch}");
            }
        }

        static void Check(FilterGraph graph, PixelFormat format, string name)
        {
            using var expected = DrawingTestSupport.Create(format, 67, 23);
            using var actual = DrawingTestSupport.Create(format, 67, 23);
            Resampler.TestForceScalar = true;
            try
            {
                Draw(expected, graph);
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }

            Draw(actual, graph);
            Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]), message: name);
        }

        static void Draw(Image image, FilterGraph graph) => image.Draw(canvas => canvas.Filter(graph, _ => { }), TestContext.Current.CancellationToken);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingColorMatrixMatchesTheScalarReference()
    {
        var random = new Random(20261016);
        var matrices = new List<ColorMatrix>
        {
            ColorMatrix.CreateGrayscale(),
            ColorMatrix.CreateSepia(0.7),
            ColorMatrix.CreateHueRotation(77),
            ColorMatrix.CreateInvert(),
            ColorMatrix.CreateOpacity(0.37),

            // Sums beyond the samples, infinite ones, and sums that are not numbers
            new([3, -2, 0.5, 1, -0.25, -1, 0, 0, 0, 1.5, 1e300, 1e300, 0, 0, 0, 1e308, -1e308, 1e308, -1e308, 0]),
        };
        for (var i = 0; i < 30; i++)
        {
            matrices.Add(new ColorMatrix(Enumerable.Range(0, 20).Select(_ => (random.NextDouble() * 4) - 2).ToArray()));
        }

        // Without a constant column, and matrices whose rows each read one sample (looked up in tables on Arm64): with
        // and without a constant column, the alpha kept or not, and coefficients that are negative zeros
        for (var i = 0; i < 5; i++)
        {
            matrices.Add(new ColorMatrix(Enumerable.Range(0, 20).Select(index => index % 5 == 4 ? 0 : (random.NextDouble() * 4) - 2).ToArray()));
        }

        matrices.Add(ColorMatrix.CreateBrightness(1.7));
        matrices.Add(ColorMatrix.CreateContrast(1.3));
        matrices.Add(new([1, -0.0, 0, -0.0, 0, 0, 1, 0, 0, 0, -0.0, 0, 1, 0, 0, 0, 0, -0.0, 1, 0]));
        for (var i = 0; i < 10; i++)
        {
            var values = new double[20];
            for (var row = 0; row < 4; row++)
            {
                values[(row * 5) + row] = (random.NextDouble() * 6) - 3;
                values[(row * 5) + 4] = i % 2 == 0 ? 0 : (random.NextDouble() * 2) - 1;
            }

            if (i % 3 == 0)
            {
                values[18] = 1;
                values[19] = 0;
            }

            matrices.Add(new ColorMatrix(values));
        }

        CheckColorMatrix<Rgba32>(random, matrices, 4);
        CheckColorMatrix<Bgra32>(random, matrices, 4);
        CheckColorMatrix<Rgb24>(random, matrices, 3);
        CheckColorMatrix<Rgba64>(random, matrices, 8);
        CheckColorMatrix<Gray8>(random, matrices, 1);
        CheckColorMatrix<Gray16>(random, matrices, 2);

        static void CheckColorMatrix<TPixel>(Random random, List<ColorMatrix> matrices, int bytesPerPixel)
            where TPixel : unmanaged
        {
            foreach (var matrix in matrices)
            {
                var count = random.Next(1, 80);
                var x = random.Next(0, 3);
                var row = new byte[(count + x) * bytesPerPixel];
                random.NextBytes(row);
                var expected = new ushort[count * 4];
                var actual = new ushort[count * 4];
                ColorMatrixKernel.ApplyScalar<TPixel>(row, x, matrix, expected);
                ColorMatrixKernel.ApplyVector<TPixel>(row, x, matrix, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void DrawingColorMatrixDivisionBy255MatchesTheDivision()
    {
        // Every value of (c a + 127) for 8-bit samples, which the colors over black of RGB pixels divide by 255
        for (var i = 0; i <= (byte.MaxValue * byte.MaxValue) + (byte.MaxValue / 2); i += 8)
        {
            var values = Vector128.Create((ushort)i, (ushort)(i + 1), (ushort)(i + 2), (ushort)(i + 3), (ushort)(i + 4), (ushort)(i + 5), (ushort)(i + 6), (ushort)(i + 7));
            Assert.Equal(Vector128.Create((ushort)(i / 255), (ushort)((i + 1) / 255), (ushort)((i + 2) / 255), (ushort)((i + 3) / 255), (ushort)((i + 4) / 255), (ushort)((i + 5) / 255), (ushort)((i + 6) / 255), (ushort)((i + 7) / 255)), ColorMatrixKernel.DivideBy255(values));
        }
    }

    [Fact]
    public void DrawingColorMatrixConversionWithBiasMatchesTheConversion()
    {
        // Every sample of the 8-bit and 16-bit formats, which x64 converts this way, then the largest whole numbers it takes
        for (var i = 0; i <= ushort.MaxValue; i += 2)
        {
            Assert.Equal(Vector128.Create((long)i, i + 1), ColorMatrixKernel.ToInt64WithBias(Vector128.Create((double)i, i + 1)));
        }

        Assert.Equal(Vector128.Create((1L << 52) - 1, 1L << 52), ColorMatrixKernel.ToInt64WithBias(Vector128.Create((double)((1L << 52) - 1), 1L << 52)));
        Assert.Equal(Vector128.Create((long)ushort.MaxValue, 0), ColorMatrixKernel.ToInt64(Vector128.Create((double)ushort.MaxValue, 0)));
        for (var i = 0; i <= ushort.MaxValue; i += 4)
        {
            Assert.Equal(Vector256.Create((long)i, i + 1, i + 2, i + 3), ColorMatrixKernel.ToInt64(Vector256.Create((double)i, i + 1, i + 2, i + 3)));
        }

        Assert.Equal(Vector256.Create((1L << 52) - 1, 1L << 52, 0, ushort.MaxValue), ColorMatrixKernel.ToInt64(Vector256.Create((double)((1L << 52) - 1), 1L << 52, 0, ushort.MaxValue)));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DrawingCoverageProductsMatchTheScalarReference()
    {
        const uint Full = CoverageRasterizer.FullCoverage;
        var random = new Random(20261017);
        uint Coverage() => random.Next(5) switch
        {
            0 => 0,
            1 => Full,
            2 => (uint)random.Next((int)Full - 2, (int)Full),
            3 => (Full / 2) - 1 + (uint)random.Next(3),
            _ => (uint)random.Next((int)Full + 1),
        };

        foreach (var length in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 12, 13, 15, 16, 17, 64, 101 })
        {
            for (var round = 0; round < 20; round++)
            {
                var coverage = Enumerable.Range(0, length).Select(_ => round == 0 ? 0 : Coverage()).ToArray();
                var mask = Enumerable.Range(0, length).Select(_ => Coverage()).ToArray();
                var expected = new uint[length];
                var actual = new uint[length];
                Assert.Equal(CoverageKernels.MultiplyScalar(coverage, mask, expected), CoverageKernels.Multiply(coverage, mask, actual));
                Assert.Equal(expected, actual);

                var opacity = round % 3 == 0 ? Full - 1 : (uint)random.Next((int)Full);
                CoverageKernels.ScaleScalar(coverage, opacity, expected);
                CoverageKernels.Scale(coverage, opacity, actual);
                Assert.Equal(expected, actual);

                // In place, as the clip and the opacity use them
                var inPlace = (uint[])coverage.Clone();
                CoverageKernels.Multiply(inPlace, mask, inPlace);
                CoverageKernels.MultiplyScalar(coverage, mask, expected);
                Assert.Equal(expected, inPlace);
            }
        }
    }

    [Fact]
    public void PixelConversionsMatchTheScalarReference()
    {
        CheckConversionsFrom<Rgba32>();
        CheckConversionsFrom<Bgra32>();
        CheckConversionsFrom<Rgb24>();
        CheckConversionsFrom<Rgba64>();
        CheckConversionsFrom<Gray8>();
        CheckConversionsFrom<Gray16>();

        static void CheckConversionsFrom<TSource>()
            where TSource : unmanaged
        {
            CheckConversion<TSource, Rgba32>();
            CheckConversion<TSource, Bgra32>();
            CheckConversion<TSource, Rgb24>();
            CheckConversion<TSource, Rgba64>();
            CheckConversion<TSource, Gray8>();
            CheckConversion<TSource, Gray16>();
        }
    }

    [Fact]
    public void BridgedPixelConversionsMatchTheScalarReference()
    {
        // The copies of the processing bridge, both ways: rows of every length around the vector widths, of random and of
        // extreme samples, converted to another row and in place when the sizes match
        CheckBridged<La16, Rgba32>();
        CheckBridged<Rgba32, La16>();
        CheckBridged<A8, Rgba32>();
        CheckBridged<Rgba32, A8>();
        CheckBridged<Argb32, Rgba32>();
        CheckBridged<Rgba32, Argb32>();
        CheckBridged<Abgr32, Rgba32>();
        CheckBridged<Rgba32, Abgr32>();
        CheckBridged<La32, Rgba64>();
        CheckBridged<Rgba64, La32>();
        CheckBridged<Rgb48, Rgba64>();
        CheckOpaque();

        // The alpha that the 16-bit RGB pixels lose is opaque
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckOpaque()
        {
            var random = new Random(48);
            for (var length = 0; length <= 70; length++)
            {
                var source = new Rgba64[length];
                for (var i = 0; i < length; i++)
                {
                    source[i] = new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), ushort.MaxValue);
                }

                var expected = new Rgb48[length + 2];
                var actual = new Rgb48[length + 2];
                PixelConverter.ConvertRowScalar<Rgba64, Rgb48>(source, expected);
                PixelConverter.ConvertRow<Rgba64, Rgb48>(source, actual);
                Assert.Equal(expected, actual);
            }
        }

        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckBridged<TSource, TDestination>()
            where TSource : unmanaged
            where TDestination : unmanaged
        {
            var random = new Random(typeof(TSource).Name.Length + (31 * typeof(TDestination).Name.Length));
            for (var length = 0; length <= 70; length++)
            {
                for (var round = 0; round < 3; round++)
                {
                    var source = new TSource[length];
                    var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.AsSpan()));
                    random.NextBytes(bytes);
                    if (round == 2)
                    {
                        for (var i = 0; i < bytes.Length; i++)
                        {
                            bytes[i] = random.Next(2) == 0 ? (byte)0 : (byte)0xFF;
                        }
                    }

                    // A longer destination: only the pixels of the source are written
                    var expected = new TDestination[length + 2];
                    var actual = new TDestination[length + 2];
                    var expectedBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan()));
                    var actualBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(actual.AsSpan()));
                    expectedBytes.Fill(0xA5);
                    actualBytes.Fill(0xA5);
                    PixelConverter.ConvertRowScalar<TSource, TDestination>(source, expected);
                    PixelConverter.ConvertRow<TSource, TDestination>(source, actual);
                    Assert.Equal(expectedBytes.ToArray(), actualBytes.ToArray());

                    if (unsafe(System.Runtime.CompilerServices.Unsafe.SizeOf<TSource>()) == unsafe(System.Runtime.CompilerServices.Unsafe.SizeOf<TDestination>()))
                    {
                        PixelConverter.ConvertRow<TSource, TDestination>(source, unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<TSource, TDestination>(source.AsSpan())));
                        Assert.Equal(expectedBytes[..bytes.Length].ToArray(), bytes.ToArray());
                    }
                }
            }
        }
    }

    [Fact]
    public void PixelConversionArithmeticMatchesTheScalarFormulasExhaustively()
    {
        // Every 16-bit sample reduced to 8 bits
        var samples = new ushort[Vector128<ushort>.Count];
        for (var value = 0; value <= ushort.MaxValue; value += samples.Length)
        {
            for (var lane = 0; lane < samples.Length; lane++)
            {
                samples[lane] = (ushort)(value + lane);
            }

            var reduced = PixelConverter.To8BitVector(Vector128.Create(samples));
            for (var lane = 0; lane < samples.Length; lane++)
            {
                Assert.Equal(PixelConverter.To8Bit(samples[lane]), reduced[lane]);
            }
        }

        // Every luma sum of 8-bit samples (2126 R + 7152 G + 722 B + 5000) divided by 10000
        for (var value = 0; value <= 2_555_000; value += 4)
        {
            var quotients = PixelConverter.DivideBy10000Vector(Vector128.Create(value, value + 1, value + 2, value + 3));
            if (quotients != Vector128.Create(value / 10000, (value + 1) / 10000, (value + 2) / 10000, (value + 3) / 10000))
                Assert.Fail($"Wrong quotient from {value}: {quotients}");
        }

        // Luma sums of 16-bit samples, up to 655,355,000: the values around every multiple of 10000 and a stride over the range
        for (var multiple = 0; multiple <= 65535; multiple++)
        {
            CheckExactDivision(Math.Max((multiple * 10000) - 2, 0));
        }

        for (var value = 0; value <= 655_355_000 - 3; value += 997)
        {
            CheckExactDivision(value);
        }

        // Every 8-bit flattening sum (s * a + bg * (255 - a) <= 255 * 255), rounded division by 255
        for (var value = 0; value <= 255 * 255; value += 8)
        {
            var quotients = PixelConverter.DivideBy255Vector(Vector128.Create((ushort)value, (ushort)(value + 1), (ushort)(value + 2), (ushort)(value + 3), (ushort)(value + 4), (ushort)(value + 5), (ushort)(value + 6), (ushort)(value + 7)));
            for (var lane = 0; lane < 8; lane++)
            {
                if (value + lane <= 255 * 255 && quotients[lane] != (value + lane + 127) / 255)
                    Assert.Fail($"Wrong quotient for {value + lane}: {quotients[lane]}");
            }
        }

        // 16-bit flattening sums (up to 65535 * 65535): the values around every multiple of 65535 and of every half-way
        // point, where the rounded quotient changes, and a stride over the range
        for (var multiple = 0L; multiple <= 65535; multiple++)
        {
            CheckDivisionBy65535(Math.Max((multiple * 65535) - 2, 0));
            CheckDivisionBy65535(Math.Min((multiple * 65535) + 32765, (65535L * 65535) - 3));
        }

        for (var value = 0L; value <= (65535L * 65535) - 3; value += 65521)
        {
            CheckDivisionBy65535(value);
        }

        static void CheckExactDivision(int value)
        {
            var quotients = PixelConverter.DivideBy10000ExactVector(Vector128.Create(value, value + 1, value + 2, value + 3));
            if (quotients != Vector128.Create(value / 10000, (value + 1) / 10000, (value + 2) / 10000, (value + 3) / 10000))
                Assert.Fail($"Wrong quotient from {value}: {quotients}");
        }

        static void CheckDivisionBy65535(long value)
        {
            var quotients = PixelConverter.DivideBy65535Vector(Vector128.Create((uint)value, (uint)(value + 1), (uint)(value + 2), (uint)(value + 3)));
            if (quotients != Vector128.Create((uint)((value + 32767) / 65535), (uint)((value + 32768) / 65535), (uint)((value + 32769) / 65535), (uint)((value + 32770) / 65535)))
                Assert.Fail($"Wrong quotient from {value}: {quotients}");
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TransposingOrientationsMatchTheScalarLoops()
    {
        // Rotations by a quarter turn and diagonal reflections (with and without mirrors) of sizes that are and are not
        // multiples of the blocks and of the tiles
        var random = new Random(90);
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgba64, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Gray16 })
        {
            foreach (var (width, height) in new[] { (1, 1), (3, 5), (4, 4), (7, 9), (1, 50), (50, 1), (16, 16), (17, 48), (33, 31), (64, 40), (70, 101), (129, 47) })
            {
                var bytes = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
                random.NextBytes(bytes);
                foreach (var orientation in new[] { Metadata.ExifOrientation.LeftTop, Metadata.ExifOrientation.RightTop, Metadata.ExifOrientation.RightBottom, Metadata.ExifOrientation.LeftBottom })
                {
                    Assert.Equal(Orient(forceScalar: true), Orient(forceScalar: false));

                    byte[] Orient(bool forceScalar)
                    {
                        using var image = ImportBytes(format, bytes, width, height);
                        image.Metadata.Orientation = orientation;
                        Resampler.TestForceScalar = forceScalar;
                        try
                        {
                            image.AutoOrient();
                        }
                        finally
                        {
                            Resampler.TestForceScalar = false;
                        }

                        var result = new byte[bytes.Length];
                        image.Frames[0].CopyPixelBytesTo(result);
                        return result;
                    }
                }
            }
        }
    }

    [Fact]
    public void GrayscaleMatchesTheScalarReference()
    {
        CheckGrayscale<Rgba32>();
        CheckGrayscale<Bgra32>();
        CheckGrayscale<Rgb24>();
        CheckGrayscale<Rgba64>();

        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
        static void CheckGrayscale<TPixel>()
            where TPixel : unmanaged
        {
            var random = new Random(typeof(TPixel).Name.Length);
            for (var length = 0; length <= 40; length++)
            {
                // Random samples, often 0 or the maximum
                var pixels = new TPixel[length];
                var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()));
                random.NextBytes(bytes);
                for (var i = 0; i < bytes.Length; i++)
                {
                    bytes[i] = random.Next(4) switch
                    {
                        0 => 0,
                        1 => 0xFF,
                        _ => bytes[i],
                    };
                }

                var expected = pixels.ToArray();
                ProcessingKernels.GrayscaleScalar<TPixel>(expected);
                var done = ProcessingKernels.GrayscaleVector<TPixel>(pixels);
                Assert.True(Vector128.IsHardwareAccelerated is false || length < 6 || done > 0);
                ProcessingKernels.GrayscaleScalar(pixels.AsSpan(done));
                Assert.Equal(unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan())).ToArray(), bytes.ToArray());
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RedBlueExchangeMatchesTheScalarReference()
    {
        // Lengths around the 16-, 32- and 64-byte steps (4, 8 and 16 pixels)
        var random = new Random(605);
        for (var pixels = 0; pixels <= 80; pixels++)
        {
            var source = new byte[pixels * 3];
            random.NextBytes(source);
            var expected = new byte[source.Length];
            PixelConverter.SwapRedAndBlue24Scalar(source, expected);

            // A longer destination keeps its other bytes
            var actual = new byte[source.Length + 5];
            Array.Fill(actual, (byte)0xA5);
            PixelConverter.SwapRedAndBlue24(source, actual);
            Assert.Equal(expected, actual[..source.Length]);
            Assert.All(actual[source.Length..], value => Assert.Equal(0xA5, value));

            // In place
            PixelConverter.SwapRedAndBlue24(source, source);
            Assert.Equal(expected, source);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void RedBlueExchangeOf32BitPixelsMatchesTheScalarReference()
    {
        // Lengths around the 16-, 32- and 64-byte steps (4, 8 and 16 pixels)
        var random = new Random(3205);
        for (var pixels = 0; pixels <= 80; pixels++)
        {
            var source = new byte[pixels * 4];
            random.NextBytes(source);
            var expected = new Bgra32[pixels];
            PixelConverter.ConvertRowScalar<Rgba32, Bgra32>(unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Rgba32>(source)), expected);
            var expectedBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan())).ToArray();

            // A longer destination keeps its other bytes
            var actual = new byte[source.Length + 5];
            Array.Fill(actual, (byte)0xA5);
            PixelConverter.SwapRedAndBlue32(source, actual);
            Assert.Equal(expectedBytes, actual[..source.Length]);
            Assert.All(actual[source.Length..], value => Assert.Equal(0xA5, value));

            // In place
            PixelConverter.SwapRedAndBlue32(source, source);
            Assert.Equal(expectedBytes, source);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Rgb24ColorKeysMatchTheKeyDefinition()
    {
        // Lengths around the 16-, 32- and 64-byte loads (4, 8 and 16 pixels per step), and a longer destination that keeps its other keys
        var random = new Random(2406);
        for (var pixels = 0; pixels <= 80; pixels++)
        {
            var source = new byte[pixels * 3];
            random.NextBytes(source);
            var expected = new int[pixels];
            for (var x = 0; x < pixels; x++)
            {
                expected[x] = (source[3 * x] << 16) | (source[(3 * x) + 1] << 8) | source[(3 * x) + 2];
            }

            var actual = new int[pixels + 3];
            Array.Fill(actual, -5);
            PixelConverter.Rgb24ToColorKeys(source, actual);
            Assert.Equal(expected, actual[..pixels]);
            Assert.All(actual[pixels..], value => Assert.Equal(-5, value));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SwapRedAndBlue24ToOpaque32MatchesThePixelDefinition()
    {
        // Lengths around the 16-, 32- and 64-byte loads (4, 8 and 16 pixels per step), and a longer destination that keeps its other bytes
        var random = new Random(2405);
        for (var pixels = 0; pixels <= 80; pixels++)
        {
            var source = new byte[pixels * 3];
            random.NextBytes(source);
            var expected = new byte[pixels * 4];
            for (var x = 0; x < pixels; x++)
            {
                expected[4 * x] = source[(3 * x) + 2];
                expected[(4 * x) + 1] = source[(3 * x) + 1];
                expected[(4 * x) + 2] = source[3 * x];
                expected[(4 * x) + 3] = 0xFF;
            }

            var actual = new byte[expected.Length + 5];
            Array.Fill(actual, (byte)0xA5);
            PixelConverter.SwapRedAndBlue24ToOpaque32(source, actual);
            Assert.Equal(expected, actual[..expected.Length]);
            Assert.All(actual[expected.Length..], value => Assert.Equal(0xA5, value));
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void CheckConversion<TSource, TDestination>()
        where TSource : unmanaged
        where TDestination : unmanaged
    {
        var random = new Random(typeof(TSource).Name.Length + (31 * typeof(TDestination).Name.Length));
        var sourceSize = unsafe(System.Runtime.CompilerServices.Unsafe.SizeOf<TSource>());
        var sourceFormat = PixelFormats.GetPixelFormat<TSource>();
        Rgba64? opaqueBackground = new Rgba64(0x1234, 0xABCD, 0x00FF, ushort.MaxValue);
        Rgba64?[] backgrounds = [null, opaqueBackground, new Rgba64(0, 0, 0, ushort.MaxValue), new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue), new Rgba64(0x8000, 0x7F7F, 0x0101, ushort.MaxValue)];
        for (var length = 0; length <= 70; length++)
        {
            for (var round = 0; round < 7; round++)
            {
                var source = new TSource[length];
                var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.AsSpan()));
                random.NextBytes(bytes);
                if (round == 6 && PixelFormats.HasAlpha(sourceFormat))
                {
                    // Extreme samples: every component is 0, the maximum or random, and alpha is 0, the maximum or random
                    var alphaSize = sourceSize / 4;
                    for (var i = 0; i < bytes.Length; i += alphaSize)
                    {
                        var kind = random.Next(3);
                        if (kind < 2)
                        {
                            bytes.Slice(i, alphaSize).Fill(kind == 0 ? (byte)0 : (byte)0xFF);
                        }
                    }
                }
                else if (round >= 2 && PixelFormats.HasAlpha(sourceFormat))
                {
                    // Opaque rows (the only ones that convert without a background), with at most one other pixel
                    var alphaSize = sourceSize / 4;
                    for (var i = 0; i < length; i++)
                    {
                        bytes.Slice((i * sourceSize) + (3 * alphaSize), alphaSize).Fill(0xFF);
                    }

                    if (round == 5 && length > 0)
                    {
                        bytes[(random.Next(length) * sourceSize) + (3 * alphaSize)] = 0x7F;
                    }

                    Assert.Equal(PixelConverter.IndexOfNonOpaqueScalar<TSource>(source), PixelConverter.IndexOfNonOpaque<TSource>(source));
                }

                foreach (var background in backgrounds)
                {
                    // A longer destination: only the pixels of the source are written
                    var expected = new TDestination[length + 2];
                    var actual = new TDestination[length + 2];
                    var expectedBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan()));
                    var actualBytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(actual.AsSpan()));
                    expectedBytes.Fill(0xA5);
                    actualBytes.Fill(0xA5);
                    var expectedError = Record.Exception(() => PixelConverter.ConvertRowScalar<TSource, TDestination>(source, expected, background));
                    var actualError = Record.Exception(() => PixelConverter.ConvertRow<TSource, TDestination>(source, actual, background));
                    Assert.Equal(expectedError?.GetType(), actualError?.GetType());
                    Assert.Equal(expectedError?.Message, actualError?.Message);
                    Assert.Equal(expectedBytes.ToArray(), actualBytes.ToArray());
                }
            }
        }

        // In-place conversion between formats of the same size
        if (sourceSize == unsafe(System.Runtime.CompilerServices.Unsafe.SizeOf<TDestination>()))
        {
            var source = new TSource[37];
            var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.AsSpan()));
            random.NextBytes(bytes);
            var expected = new TDestination[source.Length];
            PixelConverter.ConvertRowScalar<TSource, TDestination>(source, expected, opaqueBackground);
            PixelConverter.ConvertRow<TSource, TDestination>(source, unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<TSource, TDestination>(source.AsSpan())), opaqueBackground);
            Assert.Equal(unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan())).ToArray(), bytes.ToArray());
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPForwardDctMatchesTheMatrixProducts()
    {
        var random = new Random(603);
        var residual = new int[16];
        var columns = new int[16];
        var expected = new int[16];
        var actual = new int[16];
        for (var round = 0; round < 200_000; round++)
        {
            for (var i = 0; i < residual.Length; i++)
            {
                // Residuals of 8-bit samples; extreme blocks maximize every sum
                residual[i] = (round % 4) switch
                {
                    0 => random.Next(-255, 256),
                    1 => random.Next(2) == 0 ? -255 : 255,
                    2 => random.Next(-3, 4),
                    _ => (round & (1 << i)) != 0 ? 255 : -255,
                };
            }

            Vp8ForwardTransforms.ForwardDctReference(residual, expected);
            Vp8ForwardTransforms.ForwardDct(residual, actual);
            Assert.Equal(expected, actual);
            for (var i = 0; i < 16; i++)
            {
                columns[((i & 3) * 4) + (i >> 2)] = residual[i];
            }

            Vp8ForwardTransforms.ForwardDctColumns(columns, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPInverseDctMatchesTheScalarReference()
    {
        // Dequantized coefficients of every magnitude (16-bit extremes make the 32-bit products wrap), added to random
        // predictions in planes of several strides, so that every clamp is taken
        var random = new Random(605);
        var block = new short[16];
        for (var round = 0; round < 100_000; round++)
        {
            for (var i = 0; i < block.Length; i++)
            {
                block[i] = (round % 6) switch
                {
                    0 => (short)random.Next(-2048, 2049),
                    1 => (short)(random.Next(2) == 0 ? short.MinValue : short.MaxValue),
                    2 => (short)random.Next(-40, 41),
                    3 => (short)(random.Next(2) == 0 ? -2047 : 2047), // the largest coefficients of the 16-bit lanes
                    4 => (short)(random.Next(8) == 0 ? random.Next(-2, 2) * 2048 : random.Next(-2047, 2048)),
                    _ => (short)random.Next(short.MinValue, short.MaxValue + 1),
                };
            }

            var stride = 4 + random.Next(0, 6);
            var expected = new byte[(3 * stride) + 4];
            random.NextBytes(expected);
            var actual = expected.ToArray();
            Vp8Transforms.InverseDctAddFullScalar(block, expected, stride);
            Vp8Transforms.InverseDctAddFull(block, actual, stride);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPQuantizationMatchesTheDivisions()
    {
        // Every step up to beyond the largest VP8 quantizer step, with every small magnitude, the magnitudes around the
        // multiples of the step and large ones
        var random = new Random(604);
        var coefficients = new int[16];
        var expected = new short[16];
        var actual = new short[16];
        for (var step = 1; step <= 1024; step++)
        {
            var dcStep = 1 + ((step * 7) % 500);
            for (var round = 0; round < 300; round++)
            {
                for (var i = 0; i < coefficients.Length; i++)
                {
                    var magnitude = (round % 4) switch
                    {
                        0 => (round * 16 / 4) + i, // 0, 1, 2, ...
                        1 => Math.Max(0, (random.Next(1, 3000) * step / 3) + random.Next(-2, 3)), // around the rounding boundaries
                        2 => random.Next(0, 70_000),
                        _ => random.Next(0, 10_000_000),
                    };
                    coefficients[i] = random.Next(2) == 0 ? magnitude : -magnitude;
                }

                foreach (var first in new[] { 0, 1 })
                {
                    Vp8Encoder.QuantizeReference(coefficients, expected, dcStep, step, first);
                    Vp8Encoder.Quantize(coefficients, actual, dcStep, step, first);
                    Assert.Equal(expected, actual);
                    Vp8Encoder.QuantizeScalar(coefficients, actual, dcStep, step, first);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    public void WebPLastLevelMatchesTheScalarReference()
    {
        // Every set of non-zero positions, with levels of both signs and of the extremes
        var levels = new short[16];
        for (var pattern = 0; pattern < 1 << 16; pattern++)
        {
            for (var i = 0; i < levels.Length; i++)
            {
                levels[i] = (pattern & (1 << i)) is 0 ? (short)0 : (i % 3) switch { 0 => (short)1, 1 => short.MinValue, _ => short.MaxValue };
            }

            foreach (var first in new[] { 0, 1 })
            {
                Assert.Equal(Vp8Encoder.GetLastLevelScalar(levels, first), Vp8Encoder.GetLastLevel(levels, first));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPEncoderBlockKernelsMatchTheScalarReference()
    {
        // Sources and predictions of every kind (random, close, extremes, flat) with the steps of every quantizer index and
        // random steps: the levels, the reconstruction and the squared error of the column-major kernels are the scalar ones
        var random = new Random(607);
        var source = new byte[16];
        var prediction = new byte[16];
        for (var round = 0; round < 100_000; round++)
        {
            random.NextBytes(source);
            for (var i = 0; i < 16; i++)
            {
                if (round % 4 == 2)
                {
                    source[i] = (byte)(random.Next(2) * 255);
                }

                prediction[i] = (round % 4) switch
                {
                    0 => (byte)random.Next(256),
                    1 => (byte)Math.Clamp(source[i] + random.Next(-6, 7), 0, 255),
                    2 => (byte)(random.Next(2) * 255),
                    _ => (byte)(round & 255),
                };
            }

            var index = random.Next(128);
            var (dcStep, acStep) = (round % 3) switch
            {
                0 => ((int)Vp8Tables.DcQuantizer[index], (int)Vp8Tables.AcQuantizer[index]),
                1 => (Math.Min(132, (int)Vp8Tables.DcQuantizer[index]), (int)Vp8Tables.AcQuantizer[index]),
                _ => (random.Next(1, 300), random.Next(1, 300)),
            };
            var sourceColumns = Vp8EncoderKernels.Transpose(Vector128.Create(source));
            var predictionColumns = Vp8EncoderKernels.Transpose(Vector128.Create(prediction));
            Vp8EncoderKernels.EncodeBlockReference(sourceColumns, predictionColumns, dcStep, acStep, out var expectedLow, out var expectedHigh, out var expectedPixels);
            Assert.True(Vp8EncoderKernels.TryEncodeBlock(sourceColumns, predictionColumns, new Vp8EncoderKernels.BlockQuantizer(dcStep, acStep), out var low, out var high, out var pixels));
            Assert.Equal(expectedLow, low);
            Assert.Equal(expectedHigh, high);
            Assert.Equal(expectedPixels, pixels);

            var expectedError = 0;
            for (var i = 0; i < 16; i++)
            {
                var difference = sourceColumns[i] - pixels[i];
                expectedError += difference * difference;
            }

            Assert.Equal(expectedError, Vp8EncoderKernels.SquaredError(sourceColumns, pixels));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPEncoderColumnKernelsMatchTheScalarReference()
    {
        // Column-major loads and stores of blocks of planes of several strides, sub-block predictions of every mode, the
        // squared error of whole planes
        var random = new Random(608);
        var edge = new byte[Vp8Reconstruction.SubBlockEdgeLength];
        var expected = new byte[16];
        var blockValues = new byte[16];
        for (var round = 0; round < 20_000; round++)
        {
            var stride = random.Next(4, 40);
            var plane = new byte[(3 * stride) + 4 + random.Next(0, 8)];
            random.NextBytes(plane);
            var offset = random.Next(0, plane.Length - (3 * stride) - 3);
            var columns = Vp8EncoderKernels.LoadColumns(plane, offset, stride);
            for (var i = 0; i < 16; i++)
            {
                Assert.Equal(plane[offset + ((i & 3) * stride) + (i >> 2)], columns[i]);
            }

            random.NextBytes(blockValues);
            var copy = plane.ToArray();
            Vp8EncoderKernels.StoreColumns(copy, offset, stride, Vector128.Create(blockValues));
            for (var i = 0; i < 16; i++)
            {
                plane[offset + ((i & 3) * stride) + (i >> 2)] = blockValues[i];
            }

            Assert.Equal(plane, copy);

            random.NextBytes(edge);
            if (round % 3 == 0)
            {
                for (var i = 0; i < 13; i++)
                {
                    edge[i] = (byte)(random.Next(2) * 255);
                }
            }

            var predictor = new Vp8EncoderKernels.SubBlockPredictor(edge);
            for (var mode = 0; mode < 10; mode++)
            {
                Vp8Reconstruction.PredictSubBlockScalar(edge, mode, expected);
                Assert.Equal(Vector128.Create(expected), Vp8EncoderKernels.Transpose(predictor.Predict(mode)));
            }
        }

        for (var round = 0; round < 200; round++)
        {
            var width = random.Next(1, 100);
            var height = random.Next(1, 6);
            var stride = width + random.Next(0, 20);
            var a = new byte[stride * height];
            var b = new byte[stride * height];
            random.NextBytes(a);
            random.NextBytes(b);
            long expectedError = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var difference = a[(y * stride) + x] - b[(y * stride) + x];
                    expectedError += difference * difference;
                }
            }

            Assert.Equal(expectedError, Vp8EncoderKernels.PlaneSquaredError(a, b, stride, width, height));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPEncoderWalshHadamardKernelsMatchTheScalarReference()
    {
        // DC coefficients of 8-bit residuals (and beyond), and dequantized Y2 coefficients of every 16-bit value (the inverse
        // wraps to 16 bits)
        var random = new Random(609);
        var dc = new int[16];
        var expectedY2 = new int[16];
        var y2 = new short[16];
        var expectedDc = new short[16 * 16];
        for (var round = 0; round < 100_000; round++)
        {
            for (var i = 0; i < 16; i++)
            {
                dc[i] = (round % 3) switch
                {
                    0 => random.Next(-2100, 2101),
                    1 => random.Next(2) == 0 ? -2040 : 2040,
                    _ => random.Next(-5, 6),
                };
                y2[i] = (round % 3) switch
                {
                    0 => (short)random.Next(short.MinValue, short.MaxValue + 1),
                    1 => random.Next(2) == 0 ? short.MinValue : short.MaxValue,
                    _ => (short)random.Next(-300, 301),
                };
            }

            Vp8ForwardTransforms.ForwardWalshHadamard(dc, expectedY2);
            Vp8EncoderKernels.ForwardWalshHadamard(Vector128.Create(dc.AsSpan(0, 4)), Vector128.Create(dc.AsSpan(4, 4)), Vector128.Create(dc.AsSpan(8, 4)), Vector128.Create(dc.AsSpan(12, 4)), out var w0, out var w1, out var w2, out var w3);
            Assert.Equal(expectedY2, Concatenate(w0, w1, w2, w3));

            Vp8Transforms.InverseWalshHadamard(y2, expectedDc);
            Vp8EncoderKernels.InverseWalshHadamard(Widen(y2, 0), Widen(y2, 4), Widen(y2, 8), Widen(y2, 12), out var o0, out var o1, out var o2, out var o3);
            var actualDc = Concatenate(o0, o1, o2, o3);
            for (var block = 0; block < 16; block++)
            {
                Assert.Equal(expectedDc[16 * block], actualDc[block]);
            }
        }

        static Vector128<int> Widen(short[] values, int start) => Vector128.Create(values[start], values[start + 1], values[start + 2], (int)values[start + 3]);

        static int[] Concatenate(Vector128<int> r0, Vector128<int> r1, Vector128<int> r2, Vector128<int> r3)
        {
            var values = new int[16];
            r0.CopyTo(values);
            r1.CopyTo(values, 4);
            r2.CopyTo(values, 8);
            r3.CopyTo(values, 12);
            return values;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPEncoderSourceConversionMatchesTheScalarReference()
    {
        // Two rows of every length whose 2x2 blocks have one alpha value (opaque, transparent, partial) or mixed values
        var random = new Random(610);
        var u = new byte[4];
        var v = new byte[4];
        for (var round = 0; round < 3_000; round++)
        {
            var width = random.Next(1, 70);
            var rgba = new byte[width * 2 * 4];
            random.NextBytes(rgba);
            var alphaKind = round % 5;
            for (var x = 0; x < width; x += 2)
            {
                var alpha = alphaKind switch
                {
                    0 => 255,
                    1 => 0,
                    _ => random.Next(256),
                };
                for (var dy = 0; dy < 2; dy++)
                {
                    for (var dx = 0; dx < 2 && x + dx < width; dx++)
                    {
                        rgba[((((dy * width) + x + dx) * 4) + 3)] = (byte)(alphaKind == 4 && random.Next(4) == 0 ? random.Next(256) : alpha);
                    }
                }
            }

            var luma = new byte[width];
            Vp8EncoderKernels.ConvertLumaRow(rgba.AsSpan(0, width * 4), luma);
            for (var x = 0; x < width; x++)
            {
                int r = rgba[x * 4], g = rgba[(x * 4) + 1], b = rgba[(x * 4) + 2];
                Assert.Equal((byte)(((16829 * r) + (33039 * g) + (6416 * b) + (16 << 16) + 32768) >> 16), luma[x]);
            }

            var hasTransparent = false;
            for (var i = 3; i < rgba.Length; i += 4)
            {
                hasTransparent |= rgba[i] == 0;
            }

            Assert.Equal(hasTransparent, Vp8EncoderKernels.HasTransparentPixel(rgba));

            for (var cx = 0; (2 * cx) + 8 <= width; cx++)
            {
                var uniform = true;
                for (var i = 0; i < 4; i++)
                {
                    var x = 2 * (cx + i) * 4;
                    var a = rgba[x + 3];
                    uniform &= rgba[x + 7] == a && rgba[(width * 4) + x + 3] == a && rgba[(width * 4) + x + 7] == a;
                }

                Assert.Equal(uniform, Vp8EncoderKernels.TryConvertChroma(rgba.AsSpan(cx * 8), rgba.AsSpan((width * 4) + (cx * 8)), u, v));
                if (!uniform)
                    continue;

                for (var i = 0; i < 4; i++)
                {
                    Vp8Encoder.ConvertChroma(rgba, width, 2, cx + i, 0, out var expectedU, out var expectedV);
                    Assert.Equal(expectedU, u[i]);
                    Assert.Equal(expectedV, v[i]);
                }
            }
        }
    }

    [Theory]
    [InlineData(83, 61, 75, 5, "F3FB20E8438A58920411CAA0D5ADA73845DCCE09578940C1A2FB6E89DB1F4629")]
    [InlineData(83, 61, 30, 2, "76E5307B62EB3C63E34254A99FB19DDFF25C9F5F6E5C0431F0B7312EF71F2353")]
    [InlineData(83, 61, 95, 9, "C1E0CCD9FAA99007BE55F91AC60B04FEA768D5D1B4D7932CABF2D474793D8EE6")]
    [InlineData(83, 61, 60, 0, "9568628E4E5FC59EE3F6C1EE5FE0E680EF3D7559BA9F2E0E71DAA2D6FA69989E")]
    [InlineData(160, 128, 75, 5, "44DD5BE6A02C48AB5AF01C516BC26DCAE7270FF0BB8B6AA3125CEB18DCB7565E")]
    [InlineData(160, 128, 90, 4, "55BA019628D09F15F562EEE95EA17FBA59302A4678934CDD3261DA5273442B94")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLossyEncoderGivesTheSameBytesOnEveryPath(int width, int height, int quality, int effort, string expectedHash)
    {
        // VectorizedKernelFallbackTests runs this again without vectors (and without the searches the vector paths skip): a
        // smooth gradient, noise, sharp edges, fully transparent areas and partial alpha, in an odd size; the larger image also
        // has flat areas, where most modes cannot be chosen
        var random = new Random(611);
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                var flat = width > 100 && (x < 64 || y < 32);
                var edge = ((x / 9) + (y / 7)) % 2 == 0 ? 60 : 0;
                rgba[i] = flat ? (byte)(x < 40 ? 90 : 160) : (byte)Math.Clamp((x * 3 % 256) + edge + random.Next(-8, 9), 0, 255);
                rgba[i + 1] = flat ? (byte)(y < 20 ? 30 : 200) : (byte)Math.Clamp((y * 4 % 256) - edge + random.Next(-20, 21), 0, 255);
                rgba[i + 2] = flat ? (byte)(100 + (x / 16)) : (byte)(((x * x) + (3 * y * y)) % 200);
                rgba[i + 3] = x > 60 && (width < 100 || x < 75) && y < 30 ? (byte)0 : y > 50 && y < 61 ? (byte)(x * 3) : (byte)255;
            }
        }

        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var payload = Vp8Encoder.Encode(scope, rgba, width, height, quality, effort, CancellationToken.None);
        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload.WrittenMemory.Span)));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPColorConversionMatchesTheScalarReference()
    {
        var random = new Random(601);
        for (var length = 0; length <= 70; length++)
        {
            for (var round = 0; round < 40; round++)
            {
                var luma = new byte[length];
                var blue = new byte[length];
                var red = new byte[length];
                var alpha = new byte[length];
                random.NextBytes(luma);
                random.NextBytes(blue);
                random.NextBytes(red);
                random.NextBytes(alpha);
                if (round % 4 == 1)
                {
                    // Extreme samples: every clamp, in both directions
                    for (var i = 0; i < length; i++)
                    {
                        luma[i] = (byte)(random.Next(2) * 255);
                        blue[i] = (byte)(random.Next(2) * 255);
                        red[i] = (byte)(random.Next(2) * 255);
                    }
                }

                foreach (var withAlpha in new[] { false, true })
                {
                    var expected = new byte[length * 4];
                    var actual = new byte[length * 4];
                    WebPYuvConverter.ConvertSamplesScalar(luma, blue, red, withAlpha ? alpha : [], expected);
                    WebPYuvConverter.ConvertSamples(luma, blue, red, withAlpha ? alpha : [], actual);
                    Assert.Equal(expected, actual);
                }

                var expectedRgb = new byte[length * 3];
                var actualRgb = new byte[length * 3];
                WebPYuvConverter.ConvertSamplesRgbScalar(luma, blue, red, expectedRgb);
                WebPYuvConverter.ConvertSamplesRgb(luma, blue, red, actualRgb);
                Assert.Equal(expectedRgb, actualRgb);
            }
        }

        // Every (luma, Cb, Cr) triple
        var lumas = new byte[256 * 256];
        var chromas = new byte[256 * 256];
        for (var i = 0; i < lumas.Length; i++)
        {
            lumas[i] = (byte)(i >> 8);
            chromas[i] = (byte)i;
        }

        for (var other = 0; other < 256; other++)
        {
            var constant = new byte[lumas.Length];
            Array.Fill(constant, (byte)other);
            foreach (var (blue, red) in new[] { (chromas, constant), (constant, chromas) })
            {
                var expected = new byte[lumas.Length * 4];
                var actual = new byte[lumas.Length * 4];
                WebPYuvConverter.ConvertSamplesScalar(lumas, blue, red, [], expected);
                WebPYuvConverter.ConvertSamples(lumas, blue, red, [], actual);
                Assert.Equal(expected, actual);
                var expectedRgb = new byte[lumas.Length * 3];
                var actualRgb = new byte[lumas.Length * 3];
                WebPYuvConverter.ConvertSamplesRgbScalar(lumas, blue, red, expectedRgb);
                WebPYuvConverter.ConvertSamplesRgb(lumas, blue, red, actualRgb);
                Assert.Equal(expectedRgb, actualRgb);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPChromaUpsamplingMatchesTheScalarReference()
    {
        var random = new Random(602);
        for (var length = 1; length <= 70; length++)
        {
            for (var round = 0; round < 30; round++)
            {
                var near = new byte[length];
                var far = new byte[length];
                random.NextBytes(near);
                random.NextBytes(far);
                if (round % 3 == 1)
                {
                    Array.Fill(near, (byte)255);
                    Array.Fill(far, (byte)255);
                }

                // An even and an odd luma width
                foreach (var width in new[] { 2 * length, (2 * length) - 1 })
                {
                    var expected = new byte[width];
                    var actual = new byte[width];
                    WebPYuvConverter.UpsampleSamplesScalar(near, far, expected, 0, length);
                    WebPYuvConverter.UpsampleSamples(near, far, actual);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPRowConversionMatchesTheScalarSteps()
    {
        // Odd and even widths around the groups of 32 pixels, random and extreme samples, RGBA with and without alpha, RGB
        var random = new Random(603);
        for (var width = 1; width <= 140; width++)
        {
            var chromaWidth = (width + 1) / 2;
            for (var round = 0; round < 12; round++)
            {
                var luma = new byte[width];
                var alpha = new byte[width];
                var rows = new byte[4][];
                random.NextBytes(luma);
                random.NextBytes(alpha);
                for (var i = 0; i < rows.Length; i++)
                {
                    rows[i] = new byte[chromaWidth];
                    random.NextBytes(rows[i]);
                    if (round % 4 == 1)
                    {
                        for (var x = 0; x < chromaWidth; x++)
                        {
                            rows[i][x] = (byte)(random.Next(2) * 255);
                        }
                    }
                }

                if (round % 4 == 1)
                {
                    for (var x = 0; x < width; x++)
                    {
                        luma[x] = (byte)(random.Next(2) * 255);
                    }
                }

                var upBlue = new byte[width];
                var upRed = new byte[width];
                WebPYuvConverter.UpsampleSamplesScalar(rows[0], rows[1], upBlue, 0, chromaWidth);
                WebPYuvConverter.UpsampleSamplesScalar(rows[2], rows[3], upRed, 0, chromaWidth);
                var scratch = new byte[2 * width];
                foreach (var withAlpha in new[] { false, true })
                {
                    var expected = new byte[width * 4];
                    var actual = new byte[width * 4];
                    WebPYuvConverter.ConvertSamplesScalar(luma, upBlue, upRed, withAlpha ? alpha : [], expected);
                    WebPYuvConverter.ConvertRowSamples(luma, rows[0], rows[1], rows[2], rows[3], withAlpha ? alpha : [], actual, scratch, bytesPerPixel: 4);
                    Assert.Equal(expected, actual);
                }

                var expectedRgb = new byte[width * 3];
                var actualRgb = new byte[width * 3];
                WebPYuvConverter.ConvertSamplesRgbScalar(luma, upBlue, upRed, expectedRgb);
                WebPYuvConverter.ConvertRowSamples(luma, rows[0], rows[1], rows[2], rows[3], [], actualRgb, scratch, bytesPerPixel: 3);
                Assert.Equal(expectedRgb, actualRgb);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPBoolDecoderMatchesTheByteAtATimeReference()
    {
        // Partitions of every short length (refills near and past the end, buffers shorter than 8 bytes), at the start, in
        // the middle and at the end of their buffer, read far past their end with skewed and uniform probabilities
        var random = new Random(605);
        for (var length = 0; length <= 40; length++)
        {
            for (var round = 0; round < 40; round++)
            {
                var before = round % 3 == 0 ? 0 : random.Next(1, 12);
                var after = round % 4 == 0 ? 0 : random.Next(1, 12);
                var data = new byte[before + length + after];
                random.NextBytes(data);
                if (round % 5 == 1)
                {
                    data.AsSpan(before, length).Fill(0xFF);
                }
                else if (round % 5 == 2 && length > 0)
                {
                    data[before] = 0xFF; // invalid: the window starts at the range
                }

                var reference = new ReferenceBoolDecoder(data, before, length);
                var actual = new Vp8BoolDecoder(data, before, length);
                var useLocals = round % 2 == 0;
                for (var i = 0; i < (length * 12) + 100; i++)
                {
                    var probability = (i % 3) switch
                    {
                        0 => random.Next(1, 256),
                        1 => 128,
                        _ => random.Next(2) == 0 ? 1 : 255,
                    };
                    var expected = reference.ReadBool(probability);
                    bool value;
                    if (useLocals)
                    {
                        // The state is refilled before every decision, or only when its window may miss bits
                        var state = actual.Load();
                        if (state.Bits < 0 || round % 4 == 0)
                        {
                            Vp8BoolDecoder.Refill(ref state.Data, ref state.Value, ref state.Bits, ref state.Position, state.End);
                            Assert.InRange(state.Bits, 33, 40);
                        }

                        if (probability == 128 && i % 2 == 0)
                        {
                            // A sign: the magnitude negated when the bit is set
                            var signed = Vp8BoolDecoder.ReadSigned(ref state.Value, ref state.Range, ref state.Bits, 1 + (i % 2047));
                            Assert.Equal(1 + (i % 2047), Math.Abs(signed));
                            value = signed < 0;
                        }
                        else
                        {
                            value = Vp8BoolDecoder.ReadBool(ref state.Value, ref state.Range, ref state.Bits, probability);
                        }

                        actual.Store(in state);
                    }
                    else
                    {
                        value = actual.ReadBool(probability);
                    }

                    Assert.Equal(expected, value);
                    Assert.Equal(reference.OverrunBytes, actual.OverrunBytes);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPBoolDecoderIsCompleteWhileTheBytesAfterThePartitionDoNotMatter()
    {
        var random = new Random(606);
        for (var round = 0; round < 2000; round++)
        {
            var length = random.Next(1, 12);
            var data = new byte[length + 64];
            random.NextBytes(data.AsSpan(0, length));
            data[0] = (byte)random.Next(0xFF);
            var partition = new Vp8BoolDecoder(data, 0, length);
            var withZeros = new Vp8BoolDecoder(data, 0, data.Length);
            byte[] ones = [.. data.AsSpan(0, length), .. Enumerable.Repeat((byte)0xFF, 64)];
            var withOnes = new Vp8BoolDecoder(ones, 0, ones.Length);
            var same = true;
            for (var i = 0; same; i++)
            {
                Assert.True(partition.IsComplete);
                var probability = i % 2 == 0 ? random.Next(1, 256) : 128;
                var value = partition.ReadBool(probability);
                Assert.Equal(value, withZeros.ReadBool(probability));
                same = value == withOnes.ReadBool(probability);
            }

            Assert.False(partition.IsComplete);
        }
    }

    /// <summary>The VP8 boolean decoder of RFC 6386 section 7: a two-byte window in a 32-bit register that reads one byte per 8 shifts.</summary>
    private sealed class ReferenceBoolDecoder
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _position;
        private uint _value;
        private uint _range = 255;
        private int _bitCount;

        public ReferenceBoolDecoder(byte[] data, int offset, int length)
        {
            _data = data;
            _position = offset;
            _end = offset + length;
            _value = ((uint)NextByte() << 8) | NextByte();
        }

        public int OverrunBytes { get; private set; }

        public bool ReadBool(int probability)
        {
            var split = 1 + (((_range - 1) * (uint)probability) >> 8);
            var bigSplit = split << 8;
            bool result;
            if (_value >= bigSplit)
            {
                result = true;
                _range -= split;
                _value -= bigSplit;
            }
            else
            {
                result = false;
                _range = split;
            }

            if (_range < 128)
            {
                // The excess bits of an invalid partition (one that starts with 0xFF) leave the 32-bit register 16 bits above the window
                var shift = System.Numerics.BitOperations.LeadingZeroCount(_range) - 24;
                _range <<= shift;
                _value <<= shift;
                _bitCount += shift;
                if (_bitCount >= 8)
                {
                    _bitCount -= 8;
                    _value |= (uint)NextByte() << _bitCount;
                }
            }

            return result;
        }

        private byte NextByte()
        {
            if (_position < _end)
                return _data[_position++];

            OverrunBytes++;
            return 0;
        }
    }

    [Theory]
    [InlineData(8, 8, 8)]
    [InlineData(8, 8, 10)]
    [InlineData(8, 8, 12)]
    [InlineData(4, 4, 8)]
    [InlineData(4, 8, 8)]
    [InlineData(8, 4, 8)]
    [InlineData(4, 3, 8)]
    [InlineData(4, 8, 12)]
    [InlineData(8, 4, 10)]
    [InlineData(4, 3, 10)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1CdefInteriorRowsMatchTheScalarReference(int width, int height, int bitDepth)
    {
        // A window of 2 rows and 2 samples around the block, in a wider buffer; every direction offset reaches at most 2
        // rows and 2 samples from a sample
        var random = new Random((width * 100) + (height * 10) + bitDepth);
        const int Stride = 24;
        var maxSample = (1 << bitDepth) - 1;
        var coeffShift = bitDepth - 8;
        var offsets = new int[12];
        for (var round = 0; round < 2000; round++)
        {
            var window = new ushort[(height + 4) * Stride];
            for (var i = 0; i < window.Length; i++)
            {
                window[i] = (round % 5) switch
                {
                    0 => (ushort)random.Next(maxSample + 1),
                    1 => (ushort)(random.Next(2) * maxSample), // extreme differences
                    2 => (ushort)Math.Clamp((maxSample / 2) + random.Next(-3, 4), 0, maxSample), // flat: small differences
                    3 => (ushort)Math.Clamp((i % Stride * maxSample / Stride) + random.Next(-8, 9), 0, maxSample), // a ramp
                    _ => random.Next(4) == 0 ? (ushort)random.Next(maxSample + 1) : (ushort)(maxSample / 3),
                };
            }

            for (var t = 0; t < offsets.Length; t += 2)
            {
                offsets[t] = (random.Next(-2, 3) * Stride) + random.Next(-2, 3);
                offsets[t + 1] = -offsets[t];
            }

            // Strengths of the frame header (primary 0 to 15, secondary 0 to 4) at the bit depth, and the damping shifts
            var priStr = random.Next(4) == 0 ? 0 : random.Next(1, 16) << coeffShift;
            var secStr = random.Next(4) == 0 ? 0 : random.Next(1, 5) << coeffShift;
            var damping = random.Next(3, 7) + coeffShift;
            var priShift = priStr == 0 ? 0 : Math.Max(0, damping - (int)Math.Floor(Math.Log2(priStr)));
            var secShift = secStr == 0 ? 0 : Math.Max(0, damping - 1 - (int)Math.Floor(Math.Log2(secStr)));
            var (priTap0, priTap1) = random.Next(2) == 0 ? (4, 2) : (3, 3);
            var expected = new ushort[height * Stride];
            var actual = new ushort[height * Stride];
            Av1Cdef.FilterInteriorRowsScalar(expected, window, Stride, width, height, offsets, priStr, secStr, priShift, secShift, priTap0, priTap1, 2, 1);
            Av1Cdef.FilterInteriorRows(actual, window, Stride, width, height, bitDepth == 8, offsets, priStr, secStr, priShift, secShift, priTap0, priTap1, 2, 1);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1LoopFilterLinesMatchTheScalarReference(int bitDepth)
    {
        // Vertical and horizontal edges of every filter size, with levels and sharpness over their whole range, on samples
        // that are flat (every mask passes), smooth steps, ramps, random and extreme
        var random = new Random(bitDepth * 13);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 24;
        for (var round = 0; round < 20000; round++)
        {
            var plane = random.Next(2);
            var filterSize = plane is 0 ? (4 << random.Next(3)) : (4 << random.Next(2));
            var level = random.Next(1, 64);
            var sharpness = random.Next(8);
            var shift = sharpness > 4 ? 2 : sharpness > 0 ? 1 : 0;
            var limit = sharpness > 0 ? Math.Clamp(level >> shift, 1, 9 - sharpness) : Math.Max(1, level >> shift);
            var blimit = (2 * (level + 2)) + limit;
            var thresh = level >> 4;
            var expected = new ushort[Stride * Stride];
            var baseValue = random.Next(maxSample + 1);
            var stepValue = random.Next(-24, 25) << (bitDepth - 8);
            for (var y = 0; y < Stride; y++)
            {
                for (var x = 0; x < Stride; x++)
                {
                    var along = random.Next(2) == 0 ? x : y;
                    expected[(y * Stride) + x] = (ushort)Math.Clamp((round % 5) switch
                    {
                        0 => baseValue + random.Next(-1, 2),
                        1 => baseValue + (along >= 12 ? stepValue : 0) + random.Next(-2, 3),
                        2 => baseValue + ((along - 12) * random.Next(0, 3)),
                        3 => random.Next(maxSample + 1),
                        _ => random.Next(2) * maxSample,
                    }, 0, maxSample);
                }
            }

            var actual = expected.ToArray();
            var vertical = random.Next(2) == 0;
            var position = vertical ? (random.Next(8, 16) * Stride) + 12 : (12 * Stride) + random.Next(8, 16);
            var (step, lineStep) = vertical ? (1, Stride) : (Stride, 1);
            Av1LoopFilter.FilterLinesScalar(expected, position, step, lineStep, plane, filterSize, bitDepth, limit, blimit, thresh);
            Av1LoopFilter.FilterLines(actual, position, step, lineStep, plane, filterSize, bitDepth, limit, blimit, thresh);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: plane {plane}, filter size {filterSize}, level {level}, sharpness {sharpness}, vertical {vertical}.");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1LoopFilterLinePairsMatchTheScalarReference(int bitDepth)
    {
        // Two consecutive vertical or horizontal edges of every filter size, each with its own levels over their whole range,
        // on samples that are flat (every mask passes), smooth steps, ramps, random and extreme
        var random = new Random((bitDepth * 13) + 1);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 32;
        for (var round = 0; round < 20000; round++)
        {
            var plane = random.Next(2);
            var filterSize = plane is 0 ? (4 << random.Next(3)) : (4 << random.Next(2));
            var levels = new (int Limit, int Blimit, int Thresh)[2];
            for (var edge = 0; edge < 2; edge++)
            {
                var level = random.Next(1, 64);
                var sharpness = random.Next(8);
                var shift = sharpness > 4 ? 2 : sharpness > 0 ? 1 : 0;
                var limit = sharpness > 0 ? Math.Clamp(level >> shift, 1, 9 - sharpness) : Math.Max(1, level >> shift);
                levels[edge] = (limit, (2 * (level + 2)) + limit, level >> 4);
            }

            var expected = new ushort[Stride * Stride];
            var baseValue = random.Next(maxSample + 1);
            var stepValue = random.Next(-24, 25) << (bitDepth - 8);
            for (var y = 0; y < Stride; y++)
            {
                for (var x = 0; x < Stride; x++)
                {
                    var along = random.Next(2) == 0 ? x : y;
                    expected[(y * Stride) + x] = (ushort)Math.Clamp((round % 5) switch
                    {
                        0 => baseValue + random.Next(-1, 2),
                        1 => baseValue + (along >= 16 ? stepValue : 0) + random.Next(-2, 3),
                        2 => baseValue + ((along - 16) * random.Next(0, 3)),
                        3 => random.Next(maxSample + 1),
                        _ => random.Next(2) * maxSample,
                    }, 0, maxSample);
                }
            }

            var actual = expected.ToArray();
            var vertical = random.Next(2) == 0;
            var position = vertical ? (random.Next(8, 17) * Stride) + 16 : (16 * Stride) + random.Next(8, 17);
            var (step, lineStep) = vertical ? (1, Stride) : (Stride, 1);
            Av1LoopFilter.FilterLinesScalar(expected, position, step, lineStep, plane, filterSize, bitDepth, levels[0].Limit, levels[0].Blimit, levels[0].Thresh);
            Av1LoopFilter.FilterLinesScalar(expected, position + (4 * lineStep), step, lineStep, plane, filterSize, bitDepth, levels[1].Limit, levels[1].Blimit, levels[1].Thresh);
            Av1LoopFilter.FilterLinePairs(actual, position, step, lineStep, plane, filterSize, bitDepth, levels[0].Limit, levels[0].Blimit, levels[0].Thresh, levels[1].Limit, levels[1].Blimit, levels[1].Thresh);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: plane {plane}, filter size {filterSize}, levels {levels[0]} {levels[1]}, vertical {vertical}.");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1CdefDirectionMatchesTheScalarReference(int bitDepth)
    {
        // Blocks of random, extreme, flat and directional samples (lines of every direction), at every column of a row
        var random = new Random(bitDepth * 3);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 40;
        for (var round = 0; round < 20000; round++)
        {
            var source = new ushort[Av1Cdef.SourceRows * Stride];
            var slopeX = random.Next(-4, 5);
            var slopeY = random.Next(-4, 5);
            for (var y = 0; y < Av1Cdef.SourceRows; y++)
            {
                for (var x = 0; x < Stride; x++)
                {
                    source[(y * Stride) + x] = (ushort)Math.Clamp((round % 5) switch
                    {
                        0 => random.Next(maxSample + 1),
                        1 => random.Next(2) * maxSample,
                        2 => (maxSample / 2) + random.Next(-2, 3),
                        3 => (((x * slopeX) + (y * slopeY)) & 1) * maxSample,
                        _ => ((x * slopeX) + (y * slopeY)) * (maxSample / 16),
                    }, 0, maxSample);
                }
            }

            // Flat blocks, with one sample that is not the same in half of them
            var x0 = random.Next(Stride - 8 + 1);
            if (round % 7 < 2)
            {
                source.AsSpan().Fill((ushort)random.Next(maxSample + 1));
                if (round % 7 is 1)
                    source[((2 + random.Next(8)) * Stride) + x0 + random.Next(8)] = (ushort)random.Next(maxSample + 1);
            }

            Av1Cdef.FindDirectionScalar(source, Stride, x0, bitDepth, out var expectedDirection, out var expectedVariance);
            Av1Cdef.FindDirection(source, Stride, x0, bitDepth, out var actualDirection, out var actualVariance);
            Assert.Equal((expectedDirection, expectedVariance), (actualDirection, actualVariance));
        }
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(4, 8)]
    [InlineData(8, 4)]
    [InlineData(8, 8)]
    public void Av1CdefFlatBlocksHaveNoDifferentSampleInReachOfTheirTaps(int w, int h)
    {
        const int Stride = 19;
        var window = new ushort[(h + 4) * Stride];
        window.AsSpan().Fill(1023);
        Assert.True(Av1Cdef.IsFlat(window, Stride, w, h));
        for (var i = 0; i < window.Length; i++)
        {
            window[i] = 1022;
            Assert.Equal(i % Stride >= w + 4, Av1Cdef.IsFlat(window, Stride, w, h));
            window[i] = 1023;
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1CdefEdgeBlocksMatchTheScalarReference(int bitDepth)
    {
        // Blocks of every plane size and subsampling at every position of small frames (the edges, the corners, and frames of
        // one block), with random, extreme, flat and ramp samples, every direction and strengths over their coded range
        var random = new Random(bitDepth);
        var maxSample = (1 << bitDepth) - 1;
        var coeffShift = bitDepth - 8;
        for (var round = 0; round < 3000; round++)
        {
            var (subX, subY) = (round % 4) switch
            {
                0 => (0, 0),
                1 => (1, 1),
                2 => (1, 0),
                _ => (0, 1),
            };
            var miRows = 2 * random.Next(1, 4);
            var miCols = 2 * random.Next(1, 4);
            var w = 8 >> subX;
            var h = 8 >> subY;
            var r = 2 * random.Next(miRows / 2);
            var c = 2 * random.Next(miCols / 2);
            var x0 = (c * 4) >> subX;
            var y0 = (r * 4) >> subY;
            var stride = ((miCols * 4) >> subX) + 4 + random.Next(3);
            var source = new ushort[Av1Cdef.SourceRows * stride];
            for (var i = 0; i < source.Length; i++)
            {
                source[i] = (round % 5) switch
                {
                    0 => (ushort)random.Next(maxSample + 1),
                    1 => (ushort)(random.Next(2) * maxSample),
                    2 => (ushort)Math.Clamp((maxSample / 2) + random.Next(-3, 4), 0, maxSample),
                    3 => (ushort)Math.Clamp((i % stride * maxSample / stride) + random.Next(-8, 9), 0, maxSample),
                    _ => random.Next(4) == 0 ? (ushort)random.Next(maxSample + 1) : (ushort)(maxSample / 3),
                };
            }

            var priStr = random.Next(4) == 0 ? 0 : random.Next(1, 16) << coeffShift;
            var secStr = random.Next(4) == 0 ? 0 : (1 << random.Next(3)) << coeffShift;
            var damping = random.Next(3, 7) + coeffShift - (subX | subY);
            var dir = random.Next(8);
            var priTaps = Av1Tables.CdefPriTaps.Slice(((priStr >> coeffShift) & 1) * 2, 2);
            var secTaps = Av1Tables.CdefSecTaps.Slice(((priStr >> coeffShift) & 1) * 2, 2);
            var expected = new ushort[(y0 + h + 1) * stride];
            for (var i = 0; i < expected.Length; i++)
            {
                expected[i] = (ushort)random.Next(maxSample + 1);
            }

            var actual = expected.ToArray();
            Av1Cdef.FilterEdgeBlockScalar(expected, stride, source, x0, y0, w, h, subX, subY, miRows, miCols, priStr, secStr, damping, dir, priTaps, secTaps);
            Av1Cdef.FilterEdgeBlock(actual, stride, source, x0, y0, w, h, subX, subY, miRows, miCols, priStr, secStr, damping, dir, priTaps, secTaps);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: {w}x{h} block at ({x0}, {y0}) of {miCols}x{miRows} blocks, direction {dir}, strengths {priStr}/{secStr}.");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1LoopRestorationFiltersMatchTheScalarReferences(int bitDepth)
    {
        // Blocks of every width around the vector size up to the largest one, on a padded source of random, extreme, flat and
        // ramp samples, with Wiener coefficients and self-guided weights over their whole coded range and every self-guided set.
        // The bounds of the 32-bit lanes of the self-guided boxes are reached by a source of maximum samples (the largest sums,
        // z = 0 and the largest b2) and by a checkerboard of 0 and the maximum (the largest variance of a 3x3 and a 5x5 box)
        var random = new Random(bitDepth);
        var maxSample = (1 << bitDepth) - 1;
        var scratch = new int[Av1LoopRestoration.ScratchLength];
        var vectorScratch = new int[Av1LoopRestoration.ScratchLength];
        const int Padding = Av1LoopRestoration.Padding;
        int[] widths = [1, 4, 7, 8, 9, 15, 16, 17, 31, 33, 63, Av1LoopRestoration.MaxBlockWidth];
        for (var round = 0; round < 240; round++)
        {
            var w = widths[round % widths.Length];
            var h = (round % 3) switch
            {
                0 => Av1LoopRestoration.MaxBlockHeight,
                1 => random.Next(1, 9),
                _ => random.Next(1, Av1LoopRestoration.MaxBlockHeight + 1),
            };
            var sourceStride = w + (2 * Padding) + random.Next(3);
            var source = new ushort[(h + (2 * Padding)) * sourceStride];
            for (var i = 0; i < source.Length; i++)
            {
                source[i] = (round / 16 % 6) switch
                {
                    0 => (ushort)random.Next(maxSample + 1),
                    1 => (ushort)(random.Next(2) * maxSample),
                    2 => (ushort)Math.Clamp((maxSample / 2) + random.Next(-3, 4), 0, maxSample),
                    3 => (ushort)Math.Clamp((i % sourceStride * maxSample / sourceStride) + random.Next(-8, 9), 0, maxSample),
                    4 => (ushort)maxSample,
                    _ => (ushort)(((i % sourceStride) + (i / sourceStride)) % 2 * maxSample),
                };
            }

            var unit = new sbyte[10];
            for (var pass = 0; pass < 2; pass++)
            {
                for (var i = 0; i < 3; i++)
                {
                    unit[1 + (3 * pass) + i] = (sbyte)random.Next(Av1Tables.WienerTapsMin[i], Av1Tables.WienerTapsMax[i] + 1);
                }
            }

            unit[7] = (sbyte)(round % 16);
            unit[8] = (sbyte)random.Next(Av1Tables.SgrprojXqdMin[0], Av1Tables.SgrprojXqdMax[0] + 1);
            unit[9] = (sbyte)random.Next(Av1Tables.SgrprojXqdMin[1], Av1Tables.SgrprojXqdMax[1] + 1);

            var destinationStride = w + random.Next(3);
            var sourceOffset = (Padding * sourceStride) + Padding;
            var expected = new ushort[h * destinationStride];
            var actual = new ushort[h * destinationStride];
            Av1LoopRestoration.ApplyWienerScalar(source, sourceStride, sourceOffset, expected, destinationStride, w, h, unit, bitDepth, scratch);
            FillWithGarbage(vectorScratch);
            Av1LoopRestoration.ApplyWiener(source, sourceStride, sourceOffset, actual, destinationStride, w, h, unit, bitDepth, vectorScratch);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Wiener filter, {w}x{h}, round {round}.");

            Av1LoopRestoration.ApplySelfGuidedScalar(source, sourceStride, sourceOffset, expected, destinationStride, w, h, unit, bitDepth, scratch);
            FillWithGarbage(vectorScratch);
            Av1LoopRestoration.ApplySelfGuided(source, sourceStride, sourceOffset, actual, destinationStride, w, h, unit, bitDepth, vectorScratch);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Self-guided filter, set {unit[7]}, {w}x{h}, round {round}.");
        }

        // The vector paths must not read scratch entries they did not write
        void FillWithGarbage(int[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = random.Next(int.MinValue, int.MaxValue);
            }
        }
    }

    [Fact]
    public void Av1SelfGuidedA2MatchesTheIntegerDivisionForEveryZ()
    {
        for (var z = 0; z <= 255; z++)
        {
            var expected = z switch
            {
                0 => 1,
                255 => 256,
                _ => ((z << Av1Constants.SgrprojSgrBits) + (z / 2)) / (z + 1),
            };
            Assert.Equal(Vector128.Create(expected), Av1LoopRestoration.GetA2(Vector128.Create(z)));
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1FilmGrainMatchesTheScalarReference(int bitDepth)
    {
        // Frames of every sample format, with odd sizes (a partial last stripe, an odd last chroma column), wider than a chunk
        // of the vector path, and random grain parameters over their coded range: scaling points, chroma scaling from luma,
        // auto-regression lags and coefficients, the shifts, the chroma multipliers, overlap and the restricted range
        var random = new Random(bitDepth * 7);
        var maxSample = (1 << bitDepth) - 1;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(Av1FilmGrainMatchesTheScalarReference));
        (int SubX, int SubY, bool Monochrome)[] formats = [(1, 1, false), (1, 0, false), (0, 0, false), (1, 1, true)];
        for (var round = 0; round < 64; round++)
        {
            var (subX, subY, monochrome) = formats[round % formats.Length];
            var width = round < 8 ? random.Next(1, 20) : random.Next(1, 600);
            var height = random.Next(1, 100);
            var identity = subX is 0 && !monochrome && random.Next(2) == 0;
            var sequenceParameters = new Av1SequenceParameters(width, height, bitDepth, monochrome, subX, subY, ColorPrimaries: 1, TransferCharacteristics: 13, MatrixCoefficients: identity ? 0 : 6, FullRange: true, ChromaSamplePosition: 0, StillPicture: true, Use128x128Superblock: false, EnableCdef: true, EnableRestoration: true, Av1Levels.GetLevelIndex(width, height));
            using var output = new PooledPayloadWriter(scope);
            Av1HeaderWriter.WriteSequenceHeader(output, sequenceParameters);
            var sequence = Av1SequenceHeader.Parse(output.WrittenSpan, operatingPoint: 0);
            var frame = new Av1FrameBuffer(sequence, new Av1FrameHeader { FrameWidth = width, FrameHeight = height, UpscaledWidth = width });
            frame.Allocate(scope);
            try
            {
                for (var plane = 0; plane < frame.PlaneCount; plane++)
                {
                    var samples = frame.GetPlane(plane);
                    for (var y = 0; y < samples.Height; y++)
                    {
                        var row = samples.GetRow(y);
                        for (var x = 0; x < row.Length; x++)
                        {
                            row[x] = (round / formats.Length % 3) switch
                            {
                                0 => (ushort)random.Next(maxSample + 1),
                                1 => (ushort)(random.Next(2) * maxSample),
                                _ => (ushort)Math.Clamp((maxSample / 2) + random.Next(-8, 9), 0, maxSample),
                            };
                        }
                    }
                }

                var grain = CreateGrainParameters(random, sequence);
                var expected = ApplyGrain(frame, grain, scalar: true);
                var actual = ApplyGrain(frame, grain, scalar: false);
                for (var plane = 0; plane < frame.PlaneCount; plane++)
                {
                    Assert.True(expected[plane].AsSpan().SequenceEqual(actual[plane]), $"Round {round}: plane {plane}, {width}x{height}, subsampling {subX}/{subY}, {grain.NumYPoints}/{grain.NumCbPoints}/{grain.NumCrPoints} points, CfL {grain.ChromaScalingFromLuma}, overlap {grain.OverlapFlag}, clip {grain.ClipToRestrictedRange}.");
                }
            }
            finally
            {
                frame.Release();
            }
        }

        ushort[][] ApplyGrain(Av1FrameBuffer frame, Av1FilmGrainParameters grain, bool scalar)
        {
            var luma = frame.GetPlane(0);
            var planes = new ushort[frame.PlaneCount][];
            for (var plane = 0; plane < planes.Length; plane++)
            {
                planes[plane] = new ushort[frame.GetPlane(plane).Width * frame.GetPlane(plane).Height];
            }

            using var filmGrain = new Av1FilmGrain(scope, frame.Sequence, grain, luma.Width, luma.Height, vectorized: !scalar);
            var chromaWidth = frame.PlaneCount > 1 ? frame.GetPlane(1).Width : 0;
            var chromaRowsPerStripe = Av1FilmGrain.StripeHeight >> frame.Sequence.SubsamplingY;
            for (var stripe = 0; stripe < filmGrain.StripeCount; stripe++)
            {
                var lumaRows = planes[0].AsSpan(stripe * Av1FilmGrain.StripeHeight * luma.Width);
                Span<ushort> uRows = default;
                Span<ushort> vRows = default;
                if (frame.PlaneCount > 1)
                {
                    uRows = planes[1].AsSpan(stripe * chromaRowsPerStripe * chromaWidth);
                    vRows = planes[2].AsSpan(stripe * chromaRowsPerStripe * chromaWidth);
                }

                filmGrain.ApplyStripe(frame, stripe, lumaRows, luma.Width, uRows, vRows, chromaWidth);
            }

            return planes;
        }

        // The parameters that film_grain_params can code for the sequence (section 5.9.30)
        static Av1FilmGrainParameters CreateGrainParameters(Random random, Av1SequenceHeader sequence)
        {
            var numYPoints = random.Next(4) == 0 ? 0 : random.Next(1, Av1FilmGrainParameters.MaxLumaPoints + 1);
            var chromaScalingFromLuma = !sequence.Monochrome && random.Next(4) == 0;
            var is420 = sequence.SubsamplingX is 1 && sequence.SubsamplingY is 1;
            var numCbPoints = 0;
            var numCrPoints = 0;
            if (!sequence.Monochrome && !chromaScalingFromLuma && !(is420 && numYPoints is 0))
            {
                numCbPoints = random.Next(Av1FilmGrainParameters.MaxChromaPoints + 1);
                numCrPoints = is420 && numCbPoints is 0 ? 0 : random.Next(is420 ? 1 : 0, Av1FilmGrainParameters.MaxChromaPoints + 1);
            }

            var lag = random.Next(4);
            var numPosLuma = 2 * lag * (lag + 1);
            var numPosChroma = numYPoints is not 0 ? numPosLuma + 1 : numPosLuma;
            return new Av1FilmGrainParameters
            {
                GrainSeed = random.Next(1 << 16),
                NumYPoints = numYPoints,
                PointYValue = Points(random, numYPoints),
                PointYScaling = Bytes(random, numYPoints),
                ChromaScalingFromLuma = chromaScalingFromLuma,
                NumCbPoints = numCbPoints,
                PointCbValue = Points(random, numCbPoints),
                PointCbScaling = Bytes(random, numCbPoints),
                NumCrPoints = numCrPoints,
                PointCrValue = Points(random, numCrPoints),
                PointCrScaling = Bytes(random, numCrPoints),
                GrainScaling = 8 + random.Next(4),
                ArCoeffLag = lag,
                ArCoeffsY = numYPoints is not 0 ? Coefficients(random, numPosLuma) : [],
                ArCoeffsCb = chromaScalingFromLuma || numCbPoints is not 0 ? Coefficients(random, numPosChroma) : [],
                ArCoeffsCr = chromaScalingFromLuma || numCrPoints is not 0 ? Coefficients(random, numPosChroma) : [],
                ArCoeffShift = 6 + random.Next(4),
                GrainScaleShift = random.Next(4),
                CbMult = numCbPoints is not 0 ? random.Next(256) : 0,
                CbLumaMult = numCbPoints is not 0 ? random.Next(256) : 0,
                CbOffset = numCbPoints is not 0 ? random.Next(512) : 0,
                CrMult = numCrPoints is not 0 ? random.Next(256) : 0,
                CrLumaMult = numCrPoints is not 0 ? random.Next(256) : 0,
                CrOffset = numCrPoints is not 0 ? random.Next(512) : 0,
                OverlapFlag = random.Next(2) == 0,
                ClipToRestrictedRange = random.Next(2) == 0,
            };
        }

        static byte[] Points(Random random, int count) => [.. Enumerable.Range(0, 256).OrderBy(_ => random.Next()).Take(count).Order().Select(value => (byte)value)];

        static byte[] Bytes(Random random, int count) => [.. Enumerable.Range(0, count).Select(_ => (byte)random.Next(256))];

        static sbyte[] Coefficients(Random random, int count) => [.. Enumerable.Range(0, count).Select(_ => (sbyte)random.Next(-128, 128))];
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1InterPredictionMatchesTheScalarReference(int bitDepth)
    {
        // Blocks of every size at every sub-sample position (whole-sample positions, which skip the filters, in a third of the
        // directions), inside the reference, across each of its edges and wider than it, with every filter type and the
        // rounding of the bit depth, of compound prediction and of test values
        short[] wholeSampleTaps = [0, 0, 0, 128, 0, 0, 0, 0];
        for (var filter = 0; filter < Av1Tables.SubpelFiltersLength0; filter++)
        {
            Assert.True(wholeSampleTaps.AsSpan().SequenceEqual(Av1Tables.SubpelFilters.Slice(filter * Av1Tables.SubpelFiltersLength1 * Av1Tables.SubpelFiltersLength2, 8)), $"Filter {filter}.");
        }

        var random = new Random(bitDepth * 23);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 96;
        const int Height = 80;
        var reference = new ushort[Stride * Height];
        for (var i = 0; i < reference.Length; i++)
        {
            reference[i] = (ushort)(random.Next(4) == 0 ? random.Next(2) * maxSample : random.Next(maxSample + 1));
        }

        var intermediate = new int[Av1InterPredictor.MaxIntermediateHeight * 128];
        for (var round = 0; round < 4000; round++)
        {
            var w = 4 << random.Next(6);
            var h = 2 << random.Next(6);
            var lastX = random.Next(8, Stride);
            var lastY = random.Next(8, Height);
            var x = (random.Next(-24, lastX + 24) << 10) + ((random.Next(3) == 0 ? 0 : random.Next(16)) << 6) + random.Next(64);
            var y = (random.Next(-24, lastY + 24) << 10) + ((random.Next(3) == 0 ? 0 : random.Next(16)) << 6) + random.Next(64);
            var horizontalFilter = random.Next(4);
            var verticalFilter = random.Next(4);
            var interRound0 = 3 + (bitDepth is 12 ? 2 : 0);
            var interRound1 = random.Next(3) switch
            {
                0 => 7,
                1 => 11 - interRound0,
                _ => 14 - interRound0,
            };
            var expected = new int[h * 130];
            var actual = new int[h * 130];
            Av1InterPredictor.PredictBlockScalar(reference, Stride, lastX, lastY, x, y, 1024, 1024, w, h, horizontalFilter, verticalFilter, interRound0, interRound1, intermediate, expected, 130);
            Av1InterPredictor.PredictBlock(reference, Stride, lastX, lastY, x, y, 1024, 1024, w, h, horizontalFilter, verticalFilter, interRound0, interRound1, intermediate, actual, 130);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: {w}x{h} at ({x}, {y}), limits ({lastX}, {lastY}), filters {horizontalFilter}/{verticalFilter}.");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1WarpPredictionMatchesTheScalarReference(int bitDepth)
    {
        // The sections of blocks of every size warped by valid models of every shear, inside the reference, across each of
        // its edges and outside it, with the rounding of the bit depth, of compound prediction and of test values
        var random = new Random(bitDepth * 29);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 96;
        const int Height = 80;
        const int PredStride = 70;
        var reference = new ushort[Stride * Height];
        for (var i = 0; i < reference.Length; i++)
        {
            reference[i] = (ushort)(random.Next(4) == 0 ? random.Next(2) * maxSample : random.Next(maxSample + 1));
        }

        var warpParams = new int[6];
        var shear = new int[4];
        for (var round = 0; round < 3000; round++)
        {
            do
            {
                var range = random.Next(4) switch
                {
                    0 => 0,
                    1 => 1 << 10,
                    _ => 1 << 13,
                };
                warpParams[0] = random.Next(-40 << 16, 40 << 16);
                warpParams[1] = random.Next(-40 << 16, 40 << 16);
                warpParams[2] = (1 << 16) + random.Next(-range, range + 1);
                warpParams[3] = random.Next(-range, range + 1);
                warpParams[4] = random.Next(-range, range + 1);
                warpParams[5] = (1 << 16) + random.Next(-range, range + 1);
            }
            while (!Av1WarpModel.SetupShear(warpParams, shear));

            var w = 8 << random.Next(4);
            var h = 8 << random.Next(4);
            var subX = random.Next(2);
            var subY = random.Next(2);
            var lastX = random.Next(8, Stride);
            var lastY = random.Next(8, Height);
            var x = random.Next(-16, lastX + 16);
            var y = random.Next(-16, lastY + 16);
            var i8 = random.Next(h >> 3);
            var j8 = random.Next(w >> 3);
            var interRound0 = 3 + (bitDepth is 12 ? 2 : 0);
            var interRound1 = random.Next(3) switch
            {
                0 => 7,
                1 => 11 - interRound0,
                _ => 14 - interRound0,
            };
            var expected = new int[h * PredStride];
            var actual = new int[h * PredStride];
            Av1InterPredictor.WarpBlockScalar(reference, Stride, lastX, lastY, warpParams, shear, x, y, i8, j8, w, h, subX, subY, interRound0, interRound1, expected, PredStride);
            Av1InterPredictor.WarpBlock(reference, Stride, lastX, lastY, warpParams, shear, x, y, i8, j8, w, h, subX, subY, interRound0, interRound1, actual, PredStride);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: section ({i8}, {j8}) of {w}x{h} at ({x}, {y}), limits ({lastX}, {lastY}).");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1QuantizationMatchesTheScalarReference(int bitDepth)
    {
        // The vector path zeroes groups of 4 coefficients below the dead zone: every quantizer, denominator and rounding
        // offset, on coefficients around the thresholds and of the whole 32-bit range (whose magnitudes overflow nothing)
        var random = new Random(bitDepth * 13);
        foreach (var denominator in new[] { 1, 2, 4 })
        {
            for (var round = 0; round < 400; round++)
            {
                var dcQuantizer = Av1Reconstruction.GetDcQuantizer(random.Next(256), bitDepth);
                var acQuantizer = Av1Reconstruction.GetAcQuantizer(random.Next(256), bitDepth);
                var rounding = random.Next(Av1Quantizer.RoundingScale + 1);
                var coefficients = new int[random.Next(1, 40)];
                for (var i = 0; i < coefficients.Length; i++)
                {
                    var quantizer = i is 0 ? dcQuantizer : acQuantizer;
                    coefficients[i] = (round % 4) switch
                    {
                        0 => random.Next(-2 * quantizer, (2 * quantizer) + 1) / denominator,
                        1 => random.Next(8) is 0 ? random.Next(-100 * quantizer, (100 * quantizer) + 1) : random.Next(-quantizer, quantizer + 1) / denominator,
                        2 => random.Next(int.MinValue + 1, int.MaxValue),
                        _ => (quantizer - (quantizer * rounding / Av1Quantizer.RoundingScale) + random.Next(-2, 3)) / denominator * (random.Next(2) is 0 ? 1 : -1),
                    };
                }

                var expected = new int[coefficients.Length];
                for (var i = 0; i < coefficients.Length; i++)
                {
                    long quantizer = i is 0 ? dcQuantizer : acQuantizer;
                    var offset = quantizer * rounding / Av1Quantizer.RoundingScale;
                    var maxLevel = Math.Min(0xFFFFFF, (((1L << (7 + bitDepth)) - 1) * denominator) + denominator - 1) / quantizer;
                    var magnitude = (long)Math.Abs(coefficients[i]) * denominator;
                    var level = magnitude < quantizer - offset ? 0 : Math.Min((magnitude + offset) / quantizer, maxLevel);
                    expected[i] = coefficients[i] < 0 ? -(int)level : (int)level;
                }

                var actual = new int[coefficients.Length];
                Av1Quantizer.Quantize(coefficients, actual, dcQuantizer, acQuantizer, denominator, bitDepth, rounding);
                Assert.Equal(expected, actual);

                // In place
                Av1Quantizer.Quantize(coefficients, coefficients, dcQuantizer, acQuantizer, denominator, bitDepth, rounding);
                Assert.Equal(expected, coefficients);
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    public void Av1QuantizationIsExactAroundEveryMultipleOfTheQuantizer(int bitDepth)
    {
        // The lanes divide by a reciprocal and correct the quotient: every quantizer, with numerators ( |c| * denominator +
        // offset ) on each side of multiples of the quantizer up to 2^24, where the lanes stop
        var coefficients = new int[64];
        var expected = new int[coefficients.Length];
        var actual = new int[coefficients.Length];
        for (var qIndex = 0; qIndex < 256; qIndex++)
        {
            var quantizer = Av1Reconstruction.GetAcQuantizer(qIndex, bitDepth);
            foreach (var denominator in new[] { 1, 2, 4 })
            {
                foreach (var rounding in new[] { 0, 64, 128, 256 })
                {
                    long offset = quantizer * rounding / Av1Quantizer.RoundingScale;
                    var maxLevel = Math.Min(0xFFFFFF, (((1L << (7 + bitDepth)) - 1) * denominator) + denominator - 1) / quantizer;
                    var multiple = 1L;
                    while (multiple * quantizer < 1 << 24)
                    {
                        for (var i = 0; i < coefficients.Length; i++)
                        {
                            // The coefficient whose numerator is closest to the multiple, plus or minus up to 2, of either sign
                            var magnitude = Math.Max(0, (((multiple * quantizer) - offset) / denominator) + (i % 5) - 2);
                            coefficients[i] = (int)(i % 2 is 0 ? magnitude : -magnitude);
                            var product = magnitude * denominator;
                            var level = product < quantizer - offset ? 0 : Math.Min((product + offset) / quantizer, maxLevel);
                            expected[i] = coefficients[i] < 0 ? -(int)level : (int)level;
                        }

                        Av1Quantizer.Quantize(coefficients, actual, quantizer, quantizer, denominator, bitDepth, rounding);
                        Assert.Equal(expected, actual);
                        multiple = (multiple * 5 / 4) + 1;
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1QuantizationErrorMatchesTheScalarReference(int bitDepth)
    {
        // The levels of the quantization of coefficients around the quantizers and of the whole 32-bit range, and levels up
        // to the largest one, of either sign, with every quantizer and denominator, for lengths that leave every tail
        var random = new Random(bitDepth * 17);
        foreach (var denominator in new[] { 1, 2, 4 })
        {
            for (var round = 0; round < 400; round++)
            {
                var dcQuantizer = Av1Reconstruction.GetDcQuantizer(round < 4 ? 255 * (round & 1) : random.Next(256), bitDepth);
                var acQuantizer = Av1Reconstruction.GetAcQuantizer(round < 4 ? 255 * (round >> 1) : random.Next(256), bitDepth);
                var length = round % 8 is 0 ? 1024 : random.Next(1, 40);
                var coefficients = new int[length];
                var levels = new int[length];
                for (var i = 0; i < length; i++)
                {
                    var quantizer = i is 0 ? dcQuantizer : acQuantizer;
                    coefficients[i] = (round % 3) switch
                    {
                        0 => random.Next(-4 * quantizer, (4 * quantizer) + 1) / denominator,
                        1 => random.Next(4) is 0 ? random.Next(int.MinValue, int.MaxValue) : random.Next(-1 << (8 + bitDepth), 1 << (8 + bitDepth)),
                        _ => random.Next(8) is 0 ? random.Next(-100 * quantizer, (100 * quantizer) + 1) : 0,
                    };
                }

                Av1Quantizer.Quantize(coefficients, levels, dcQuantizer, acQuantizer, denominator, bitDepth, random.Next(Av1Quantizer.RoundingScale + 1));
                if (round % 5 is 4)
                {
                    // Any level up to the largest one
                    for (var i = 0; i < length; i++)
                    {
                        var maxLevel = (int)(Math.Min(0xFFFFFF, (((1L << (7 + bitDepth)) - 1) * denominator) + denominator - 1) / (i is 0 ? dcQuantizer : acQuantizer));
                        levels[i] = random.Next(3) switch
                        {
                            0 => maxLevel,
                            1 => -maxLevel,
                            _ => random.Next(-maxLevel, maxLevel + 1),
                        };
                    }
                }

                var expected = Av1Quantizer.GetQuantizationErrorScalar(coefficients, levels, dcQuantizer, acQuantizer, denominator, bitDepth);
                Assert.Equal(expected, Av1Quantizer.GetQuantizationError(coefficients, levels, dcQuantizer, acQuantizer, denominator, bitDepth));
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1ResidualAdditionMatchesTheScalarReference(int bitDepth)
    {
        // Rows of every transform width, residuals that clamp at both ends and any 32-bit value
        var random = new Random(bitDepth * 19);
        var maxSample = (1 << bitDepth) - 1;
        foreach (var width in new[] { 4, 8, 16, 32, 64 })
        {
            for (var round = 0; round < 500; round++)
            {
                var expected = new ushort[width];
                var residual = new int[width];
                for (var i = 0; i < width; i++)
                {
                    expected[i] = (ushort)random.Next(maxSample + 1);
                    residual[i] = (round % 3) switch
                    {
                        0 => random.Next(-maxSample - 2, maxSample + 2),
                        1 => random.Next(-64, 65),
                        _ => random.Next(int.MinValue, int.MaxValue),
                    };
                }

                var actual = expected.ToArray();
                Av1Reconstruction.AddResidualScalar(expected, residual, maxSample);
                Av1Reconstruction.AddResidual(actual, residual, maxSample);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1DistributionAdaptationMatchesTheScalarReference()
    {
        // Every number of symbols and every counter, with distributions that hold the extreme values
        var random = new Random(43);
        for (var n = 2; n <= 16; n++)
        {
            for (var counter = 0; counter <= 32; counter++)
            {
                for (var round = 0; round < 20; round++)
                {
                    var cdf = new ushort[n + 1];
                    for (var i = 0; i < n - 1; i++)
                    {
                        cdf[i] = round is 0 ? (ushort)(i + 1) : round is 1 ? (ushort)(32768 - n + i + 1) : (ushort)random.Next(1, 32769);
                    }

                    cdf.AsSpan(0, n - 1).Sort();
                    cdf[n - 1] = 32768;
                    cdf[n] = (ushort)counter;
                    for (var symbol = 0; symbol < n; symbol++)
                    {
                        var expected = cdf.ToArray();
                        Av1Cdf.UpdateScalar(expected, symbol);
                        var actual = cdf.ToArray();
                        Av1Cdf.Update(actual, symbol);
                        Assert.Equal(expected, actual);
                        if (n > 8)
                            continue;

                        actual = cdf.ToArray();
                        Av1Cdf.UpdateSmall(ref actual[0], n, symbol);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1ColorMapDecodingMatchesThePaletteColorContext(bool disableCdfUpdate)
    {
        // Color maps of every palette size, written with the color order and the context of GetPaletteColorContext: noisy ones, and
        // ones whose samples are often the ones around them
        const int Stride = 64;
        var random = new Random(47);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(Av1ColorMapDecodingMatchesThePaletteColorContext));
        var colorOrder = new byte[Av1Constants.PaletteColors];
        int[] sizes = [4, 5, 8, 12, 16, 32, 60, 64];
        for (var round = 0; round < 700; round++)
        {
            var n = 2 + (round % 7);
            var width = sizes[random.Next(sizes.Length)];
            var height = sizes[random.Next(sizes.Length)];
            var noise = 1 + random.Next(10);
            var expected = new byte[Stride * Stride];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var choice = random.Next(10);
                    expected[(y * Stride) + x] = choice < noise || (x is 0 && y is 0)
                        ? (byte)random.Next(n)
                        : expected[y is 0 || (x > 0 && choice % 2 is 0) ? (y * Stride) + x - 1 : ((y - 1) * Stride) + x];
                }
            }

            var initial = new ushort[Av1Constants.PaletteColorContexts * (n + 1)];
            for (var context = 0; context < Av1Constants.PaletteColorContexts; context++)
            {
                var cdf = initial.AsSpan(context * (n + 1), n);
                for (var i = 0; i < n; i++)
                {
                    cdf[i] = (ushort)(32768 * (i + 1) / n);
                }
            }

            using var output = new PooledPayloadWriter(scope);
            var encoder = new Av1SymbolEncoder();
            encoder.Initialize(output, disableCdfUpdate);
            var encoded = initial.ToArray();
            encoder.WriteNonSymmetric(expected[0], n);
            for (var i = 1; i < height + width - 1; i++)
            {
                for (var j = Math.Min(i, width - 1); j >= Math.Max(0, i - height + 1); j--)
                {
                    var context = Av1Tables.PaletteColorContext[Av1TileCoder.GetPaletteColorContext(expected, i - j, j, colorOrder)];
                    var index = Array.IndexOf(colorOrder, expected[((i - j) * Stride) + j]);
                    encoder.WriteSymbol(encoded.AsSpan(context * (n + 1), n + 1), index);
                }
            }

            encoder.WriteLiteral(0x2A5, 10);
            var length = encoder.Finish();
            var data = output.WrittenSpan[..length].ToArray();
            var decoder = new Av1SymbolDecoder();
            decoder.Initialize(data, 0, data.Length, disableCdfUpdate);
            var decoded = initial.ToArray();
            var actual = new byte[Stride * Stride];
            Av1TileCoder.ReadColors(decoder, decoded, actual, n, width, height);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: {width}x{height}, {n} colors.");
            Assert.Equal(encoded, decoded);
            Assert.Equal(0x2A5, decoder.ReadLiteral(10));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1PaletteLookupMatchesTheScalarReference()
    {
        var random = new Random(53);
        var palette = new ushort[Av1Constants.PaletteColors];
        for (var length = 0; length <= 67; length++)
        {
            var indexes = new byte[length];
            random.NextBytes(indexes);
            for (var i = 0; i < indexes.Length; i++)
            {
                indexes[i] &= 7;
            }

            for (var i = 0; i < palette.Length; i++)
            {
                palette[i] = (ushort)random.Next(65536);
            }

            var expected = new ushort[length + 1];
            var actual = new ushort[length + 1];
            Av1TileCoder.LookUpColorsScalar(indexes, palette, expected);
            Av1TileCoder.LookUpColors(indexes, palette, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1ReconstructionOfDequantizedCoefficientsMatchesTheScalarReference(int bitDepth)
    {
        // Every transform size and type: the residual of the scalar transform added to the predicted samples (flipped as the
        // type says) and clamped, on coefficients of the dequantization range, with exact and larger bounds of their extent
        var random = new Random(bitDepth * 23);
        var limit = 1 << (7 + bitDepth);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 80;
        var residual = new int[64 * 64];
        var scratch = new int[1024 + 4096];
        for (var txSz = 0; txSz < Av1Constants.TxSizesAll; txSz++)
        {
            var w = 1 << Av1Tables.TxWidthLog2[txSz];
            var h = 1 << Av1Tables.TxHeightLog2[txSz];
            var tw = Math.Min(32, w);
            var th = Math.Min(32, h);
            var dequant = new int[tw * th];
            for (var txType = 0; txType < Av1Constants.TxTypes; txType++)
            {
                var rowKind = Av1InverseTransform.GetRowKind(txType);
                var columnKind = Av1InverseTransform.GetColumnKind(txType);
                if ((rowKind is Av1InverseTransform.Kind.Adst && w > 16) || (rowKind is Av1InverseTransform.Kind.Identity && w > 32)
                    || (columnKind is Av1InverseTransform.Kind.Adst && h > 16) || (columnKind is Av1InverseTransform.Kind.Identity && h > 32))
                {
                    continue;
                }

                for (var round = 0; round < 12; round++)
                {
                    Array.Clear(dequant);
                    var rows = 0;
                    var columns = 0;
                    for (var i = 0; i < dequant.Length; i++)
                    {
                        dequant[i] = (round % 5) switch
                        {
                            0 => random.Next(-300, 301),
                            1 => random.Next(6) == 0 ? random.Next(-limit, limit) : 0,
                            2 => i is 0 ? random.Next(-limit, limit) : 0,
                            3 => random.Next(2) == 0 ? -limit : limit - 1,
                            _ => (i % tw) < 4 && (i / tw) < 4 ? random.Next(-limit, limit) : 0,
                        };

                        if (dequant[i] is not 0)
                        {
                            rows = Math.Max(rows, (i / tw) + 1);
                            columns = Math.Max(columns, (i % tw) + 1);
                        }
                    }

                    if (round % 2 is 1)
                    {
                        rows = th;
                        columns = tw;
                    }

                    var predicted = new ushort[(h + 2) * Stride];
                    for (var i = 0; i < predicted.Length; i++)
                    {
                        predicted[i] = (ushort)random.Next(maxSample + 1);
                    }

                    var expected = predicted.ToArray();
                    Av1InverseTransform.TransformScalar(dequant, residual.AsSpan(0, w * h), txSz, txType, lossless: false, bitDepth);
                    var flipUD = txType is Av1Constants.FlipadstDct or Av1Constants.FlipadstAdst or Av1Constants.VFlipadst or Av1Constants.FlipadstFlipadst;
                    var flipLR = txType is Av1Constants.DctFlipadst or Av1Constants.AdstFlipadst or Av1Constants.HFlipadst or Av1Constants.FlipadstFlipadst;
                    for (var i = 0; i < h; i++)
                    {
                        for (var j = 0; j < w; j++)
                        {
                            var index = ((1 + (flipUD ? h - 1 - i : i)) * Stride) + 3 + (flipLR ? w - 1 - j : j);
                            expected[index] = (ushort)Math.Clamp(expected[index] + residual[(i * w) + j], 0, maxSample);
                        }
                    }

                    var actual = predicted.ToArray();
                    Av1Reconstruction.ReconstructDequantized(actual, Stride, 3, 1, dequant, eob: 2, scratch, txSz, txType, lossless: false, bitDepth, Math.Max(rows, 1), Math.Max(columns, 1));
                    Assert.True(expected.AsSpan().SequenceEqual(actual), $"Transform size {txSz}, type {txType}, round {round}.");
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1ShortLanesTransformsMatchTheScalarReferenceUpToTheirLargestMagnitudes(int bitDepth)
    {
        // The coefficients have the largest sum of magnitudes that the transforms in 16-bit lanes accept, in one coefficient or
        // in some whose signs add up at a sample
        const int Stride = 80;
        var random = new Random(47 + bitDepth);
        var maxSample = (1 << bitDepth) - 1;
        var scratch = new int[1024 + 4096];
        var residual = new int[4096];
        for (var txSz = 0; txSz < Av1Tables.TxWidth.Length; txSz++)
        {
            var w = 1 << Av1Tables.TxWidthLog2[txSz];
            var h = 1 << Av1Tables.TxHeightLog2[txSz];
            var tw = Math.Min(32, w);
            var th = Math.Min(32, h);
            for (var txType = 0; txType < Av1Constants.TxTypes; txType++)
            {
                var flipLR = txType is Av1Constants.DctFlipadst or Av1Constants.AdstFlipadst or Av1Constants.HFlipadst or Av1Constants.FlipadstFlipadst;
                var flipUD = txType is Av1Constants.FlipadstDct or Av1Constants.FlipadstAdst or Av1Constants.VFlipadst;
                var rowKind = Av1InverseTransform.GetRowKind(txType);
                var columnKind = Av1InverseTransform.GetColumnKind(txType);
                if (flipLR || (rowKind is Av1InverseTransform.Kind.Adst && w > 16) || (rowKind is Av1InverseTransform.Kind.Identity && w > 32)
                    || (columnKind is Av1InverseTransform.Kind.Adst && h > 16) || (columnKind is Av1InverseTransform.Kind.Identity && h > 32))
                {
                    continue;
                }

                Assert.False(Av1InverseTransform.FitsShortLanes(1 << 15, txSz, txType));
                Assert.False(Av1InverseTransform.FitsShortLanes(int.MaxValue, txSz, txType));
                var largest = 1 << 15;
                while (!Av1InverseTransform.FitsShortLanes(largest, txSz, txType))
                {
                    largest--;
                }

                for (var round = 0; round < 24; round++)
                {
                    // The low frequencies select the kernels of sparse inputs
                    var maxRow = Math.Min(th, (round % 3) switch { 0 => 4, 1 => 8, _ => 32 });
                    var maxColumn = Math.Min(tw, (round % 4) switch { 0 => 4, 1 => 8, _ => 32 });
                    var dequant = new int[tw * th];
                    var count = round < 6 ? 1 : random.Next(2, 40);
                    var sample = random.Next(w * h);
                    var remaining = largest;
                    var rows = 1;
                    var columns = 1;
                    for (var i = 0; i < count; i++)
                    {
                        var row = random.Next(maxRow);
                        var column = random.Next(maxColumn);
                        var index = (row * tw) + column;
                        var magnitude = i == count - 1 ? remaining : Math.Min(remaining, largest / count);
                        remaining -= magnitude;
                        if (dequant[index] is 0)
                        {
                            var unit = new int[tw * th];
                            unit[index] = 4096;
                            Av1InverseTransform.TransformScalar(unit, residual.AsSpan(0, w * h), txSz, txType, lossless: false, bitDepth);
                            dequant[index] = residual[sample] < 0 ? -magnitude : magnitude;
                        }
                        else
                        {
                            dequant[index] += dequant[index] < 0 ? -magnitude : magnitude;
                        }

                        rows = Math.Max(rows, row + 1);
                        columns = Math.Max(columns, column + 1);
                    }

                    Assert.Equal(largest, dequant.Sum(Math.Abs));
                    var predicted = new ushort[(h + 2) * Stride];
                    for (var i = 0; i < predicted.Length; i++)
                    {
                        predicted[i] = (ushort)random.Next(maxSample + 1);
                    }

                    var expected = predicted.ToArray();
                    Av1InverseTransform.TransformScalar(dequant, residual.AsSpan(0, w * h), txSz, txType, lossless: false, bitDepth);
                    for (var i = 0; i < h; i++)
                    {
                        for (var j = 0; j < w; j++)
                        {
                            var index = ((1 + (flipUD ? h - 1 - i : i)) * Stride) + 3 + j;
                            expected[index] = (ushort)Math.Clamp(expected[index] + residual[(i * w) + j], 0, maxSample);
                        }
                    }

                    var actual = predicted.ToArray();
                    Av1Reconstruction.ReconstructDequantized(actual, Stride, 3, 1, dequant, eob: 2, scratch, txSz, txType, lossless: false, bitDepth, rows, columns, largest);
                    Assert.True(expected.AsSpan().SequenceEqual(actual), $"Transform size {txSz}, type {txType}, round {round}.");
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1FourSymbolDecodingMatchesTheSymbolDecoder()
    {
        // The coefficient levels decoded on a copied state (with the adaptation of the distributions in vectors when they are
        // accelerated) and with the methods of the decoder
        var random = new Random(41);
        var distributions = new ushort[16][];
        for (var i = 0; i < distributions.Length; i++)
        {
            var cuts = new SortedSet<int>();
            while (cuts.Count < 3)
            {
                cuts.Add(random.Next(1, 32768));
            }

            distributions[i] = [.. cuts.Select(cut => (ushort)cut), 32768, 0];
        }

        var symbols = new (int Distribution, int Value)[20000];
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(Av1FourSymbolDecodingMatchesTheSymbolDecoder));
        using var output = new PooledPayloadWriter(scope);
        var encoder = new Av1SymbolEncoder();
        encoder.Initialize(output, disableCdfUpdate: false);
        var encoded = distributions.Select(cdf => (ushort[])cdf.Clone()).ToArray();
        for (var i = 0; i < symbols.Length; i++)
        {
            symbols[i] = (random.Next(distributions.Length), random.Next(4));
            if (random.Next(3) is 0)
                symbols[i].Value = 0;

            encoder.WriteSymbol(encoded[symbols[i].Distribution], symbols[i].Value);
        }

        var length = encoder.Finish();
        var data = output.WrittenSpan[..length].ToArray();
        var reference = new Av1SymbolDecoder();
        reference.Initialize(data, 0, data.Length, disableCdfUpdate: false);
        var referenceDistributions = distributions.Select(cdf => (ushort[])cdf.Clone()).ToArray();
        var decoder = new Av1SymbolDecoder();
        decoder.Initialize(data, 0, data.Length, disableCdfUpdate: false);
        var decoded = distributions.Select(cdf => (ushort[])cdf.Clone()).ToArray();
        var state = decoder.Save();
        foreach (var (distribution, value) in symbols)
        {
            Assert.Equal(value, reference.ReadSymbol(referenceDistributions[distribution]));
            Assert.Equal(value, decoder.ReadSymbol4Branchless(ref state, decoded[distribution]));
            Assert.Equal(referenceDistributions[distribution], decoded[distribution]);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1ChromaFromLumaMatchesTheScalarReference(int bitDepth)
    {
        // Every subsampling and transform size of the chroma from luma prediction, with the luma samples clamped at every
        // distance from the block (MaxLumaW and MaxLumaH), every alpha, on random and extreme samples
        var random = new Random(bitDepth * 17);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 160;
        var expectedLuma = new ushort[1024];
        var actualLuma = new ushort[1024];
        var sizes = Enumerable.Range(0, Av1Constants.TxSizesAll).Where(txSz => Av1Tables.TxWidth[txSz] <= 32 && Av1Tables.TxHeight[txSz] <= 32).ToArray();
        for (var round = 0; round < 6000; round++)
        {
            // Every block size with every subsampling
            var (subX, subY) = (round % 3) switch
            {
                0 => (0, 0),
                1 => (1, 0),
                _ => (1, 1),
            };
            var txSz = sizes[(round / 3) % sizes.Length];

            int w = Av1Tables.TxWidth[txSz];
            int h = Av1Tables.TxHeight[txSz];
            var startX = 4 * random.Next(4);
            var startY = 4 * random.Next(4);
            var maxLumaW = Math.Min(Stride, ((startX + random.Next(1, w + 1)) << subX) + (random.Next(2) << subX));
            var maxLumaH = Math.Min(Stride, ((startY + random.Next(1, h + 1)) << subY) + (random.Next(2) << subY));
            var luma = new ushort[Stride * Stride];
            for (var i = 0; i < luma.Length; i++)
            {
                luma[i] = round % 2 == 0 ? (ushort)random.Next(maxSample + 1) : (ushort)(random.Next(2) * maxSample);
            }

            var expected = new ushort[Stride * Stride];
            for (var i = 0; i < expected.Length; i++)
            {
                expected[i] = (ushort)random.Next(maxSample + 1);
            }

            var actual = expected.ToArray();
            var alpha = random.Next(-16, 17);
            Av1Reconstruction.PredictChromaFromLumaScalar(luma, Stride, expected, Stride, startX, startY, txSz, alpha, subX, subY, maxLumaW, maxLumaH, bitDepth, expectedLuma);
            Av1Reconstruction.PredictChromaFromLuma(luma, Stride, actual, Stride, startX, startY, txSz, alpha, subX, subY, maxLumaW, maxLumaH, bitDepth, actualLuma);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: transform size {txSz}, subsampling {subX}/{subY}, alpha {alpha}, limits {maxLumaW}x{maxLumaH}.");
            Assert.True(expectedLuma.AsSpan(0, w * h).SequenceEqual(actualLuma.AsSpan(0, w * h)), $"Round {round}: the subsampled luma samples of the transform size {txSz}, subsampling {subX}/{subY}, limits {maxLumaW}x{maxLumaH}.");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1DirectionalPredictionOfSmallBlocksMatchesTheScalarReference(int bitDepth)
    {
        // Every directional mode and angle delta of the block sizes whose edges are upsampled, with every edge availability,
        // with and without the edge filter and a smooth neighbor, inside the plane and at its right and bottom limits
        var random = new Random(bitDepth * 17);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 64;
        const int Height = 64;
        (int Log2W, int Log2H)[] sizes = [(2, 2), (2, 3), (3, 2), (3, 3), (2, 4), (4, 2), (4, 4)];
        foreach (var (log2W, log2H) in sizes)
        {
            for (var mode = Av1Constants.VPred; mode <= Av1Constants.D67Pred; mode++)
            {
                for (var angleDelta = -3; angleDelta <= 3; angleDelta++)
                {
                    for (var flags = 0; flags < 64; flags++)
                    {
                        var expected = new ushort[Stride * Height];
                        for (var i = 0; i < expected.Length; i++)
                        {
                            expected[i] = (ushort)random.Next(maxSample + 1);
                        }

                        var (x, y) = (flags & 32) is 0 ? (16, 16) : (32, 32);
                        var maxX = (flags & 32) is 0 ? Stride - 1 : x + (1 << log2W) - 1;
                        var maxY = (flags & 32) is 0 ? Height - 1 : y + (1 << log2H) - 1;
                        var parameters = new Av1IntraPredictor.Parameters(bitDepth, mode, angleDelta, -1, (flags & 1) is not 0, (flags & 2) is not 0);
                        var haveLeft = (flags & 4) is not 0;
                        var haveAbove = (flags & 8) is not 0;
                        var haveAboveRight = haveAbove && (flags & 16) is not 0;
                        var haveBelowLeft = haveLeft && (flags & 16) is not 0;
                        var actual = expected.ToArray();
                        Av1IntraPredictor.PredictScalar(expected, Stride, x, y, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, maxX, maxY, parameters);
                        Av1IntraPredictor.Predict(actual, Stride, x, y, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, maxX, maxY, parameters);
                        Assert.True(expected.AsSpan().SequenceEqual(actual), $"{1 << log2W}x{1 << log2H}, {parameters}, flags {flags}.");
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1IntraPredictionMatchesTheScalarReference(int bitDepth)
    {
        // Every mode, angle delta, recursive filter, block size and edge availability, near the right and bottom limits of
        // the plane, with and without the edge filter, on random, extreme and flat samples
        var random = new Random(bitDepth * 31);
        var maxSample = (1 << bitDepth) - 1;
        const int Stride = 160;
        const int Height = 160;
        for (var round = 0; round < 8000; round++)
        {
            var log2W = random.Next(2, 7);
            var log2H = Math.Clamp(log2W + random.Next(-2, 3), 2, 6);
            var w = 1 << log2W;
            var h = 1 << log2H;
            var x = 4 * random.Next((Stride - w) / 4);
            var y = 4 * random.Next((Height - h) / 4);
            var maxX = random.Next(3) == 0 ? Math.Min(Stride - 1, x + random.Next(2 * w)) : Stride - 1;
            var maxY = random.Next(3) == 0 ? Math.Min(Height - 1, y + random.Next(2 * h)) : Height - 1;
            var expected = new ushort[Stride * Height];
            for (var i = 0; i < expected.Length; i++)
            {
                expected[i] = (round % 4) switch
                {
                    0 => (ushort)random.Next(maxSample + 1),
                    1 => (ushort)(random.Next(2) * maxSample),
                    2 => (ushort)Math.Clamp((maxSample / 2) + random.Next(-3, 4), 0, maxSample),
                    _ => (ushort)Math.Clamp((i % Stride * maxSample / Stride) + random.Next(-8, 9), 0, maxSample),
                };
            }

            var mode = random.Next(Av1Constants.PaethPred + 1);
            var angleDelta = mode is >= Av1Constants.VPred and <= Av1Constants.D67Pred ? random.Next(-3, 4) : 0;
            var filterIntraMode = w <= 32 && h <= 32 && random.Next(4) == 0 ? random.Next(5) : -1;
            var parameters = new Av1IntraPredictor.Parameters(bitDepth, mode, angleDelta, filterIntraMode, random.Next(4) != 0, random.Next(2) == 0);
            var haveLeft = x > 0 && random.Next(5) != 0;
            var haveAbove = y > 0 && random.Next(5) != 0;
            var haveAboveRight = haveAbove && random.Next(2) == 0;
            var haveBelowLeft = haveLeft && random.Next(2) == 0;
            var actual = expected.ToArray();
            var fromEdges = expected.ToArray();
            Av1IntraPredictor.PredictScalar(expected, Stride, x, y, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, maxX, maxY, parameters);
            Av1IntraPredictor.Predict(actual, Stride, x, y, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, maxX, maxY, parameters);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Round {round}: {w}x{h} at ({x}, {y}), {parameters}, left {haveLeft}, above {haveAbove}, limits ({maxX}, {maxY}).");

            // The edges written once, then predicted from: the modes that are not directional leave them as they are
            var aboveEdge = new int[Av1IntraPredictor.GetEdgeStorageLength(log2W, log2H)];
            var leftEdge = new int[aboveEdge.Length];
            Av1IntraPredictor.PrepareEdges(fromEdges, Stride, x, y, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, maxX, maxY, bitDepth, aboveEdge, leftEdge);
            var (preparedAbove, preparedLeft) = (aboveEdge.ToArray(), leftEdge.ToArray());
            Av1IntraPredictor.PredictFromEdges(fromEdges, Stride, x, y, haveLeft, haveAbove, log2W, log2H, maxX, maxY, parameters, aboveEdge, leftEdge);
            Assert.True(expected.AsSpan().SequenceEqual(fromEdges), $"Round {round}: {w}x{h} from the edges, {parameters}.");
            if (filterIntraMode >= 0 || mode is < Av1Constants.VPred or > Av1Constants.D67Pred)
            {
                Assert.Equal(preparedAbove, aboveEdge);
                Assert.Equal(preparedLeft, leftEdge);
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1InverseTransformMatchesTheScalarReference(int bitDepth)
    {
        // Every transform size and every transform type that applies to it, on coefficients of the dequantized range (small,
        // sparse, a DC alone, the extremes) and on any 32-bit values, which saturate the intermediate clamps
        var random = new Random(bitDepth * 7);
        var limit = 1 << (7 + bitDepth);
        var expected = new int[64 * 64];
        var actual = new int[64 * 64];
        for (var txSz = 0; txSz < Av1Constants.TxSizesAll; txSz++)
        {
            var log2W = Av1Tables.TxWidthLog2[txSz];
            var log2H = Av1Tables.TxHeightLog2[txSz];
            var dequant = new int[Math.Min(32, 1 << log2W) * Math.Min(32, 1 << log2H)];
            var length = (1 << log2W) << log2H;
            for (var txType = 0; txType < Av1Constants.TxTypes; txType++)
            {
                if (!IsApplicable(Av1InverseTransform.GetRowKind(txType), log2W) || !IsApplicable(Av1InverseTransform.GetColumnKind(txType), log2H))
                    continue;

                for (var round = 0; round < 16; round++)
                {
                    Array.Clear(dequant);
                    for (var i = 0; i < dequant.Length; i++)
                    {
                        dequant[i] = (round % 6) switch
                        {
                            0 => random.Next(-300, 301),
                            1 => random.Next(6) == 0 ? random.Next(-limit, limit) : 0,
                            2 => i is 0 ? random.Next(-limit, limit) : 0,
                            3 => random.Next(2) == 0 ? -limit : limit - 1,
                            4 => random.Next(int.MinValue, int.MaxValue),
                            _ => i < 8 ? random.Next(-limit, limit) : 0,
                        };
                    }

                    Av1InverseTransform.TransformScalar(dequant, expected.AsSpan(0, length), txSz, txType, lossless: false, bitDepth);
                    actual.AsSpan().Fill(12345);
                    Av1InverseTransform.Transform(dequant, actual.AsSpan(0, length), txSz, txType, lossless: false, bitDepth);
                    Assert.True(expected.AsSpan(0, length).SequenceEqual(actual.AsSpan(0, length)), $"Transform size {txSz}, type {txType}, round {round}.");
                }
            }
        }

        static bool IsApplicable(Av1InverseTransform.Kind kind, int log2Size) => kind switch
        {
            Av1InverseTransform.Kind.Adst => log2Size <= 4,
            Av1InverseTransform.Kind.Identity => log2Size <= 5,
            _ => true,
        };
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1LosslessInverseTransformMatchesTheScalarReference(int bitDepth)
    {
        // The coefficients of the dequantized range (small, sparse, a DC alone, the extremes), the values around the clamps of
        // the columns, and any 32-bit values
        var random = new Random(bitDepth * 11);
        var limit = 1 << (7 + bitDepth);
        var clamp = 1 << (Math.Max(bitDepth + 6, 16) - 1);
        var dequant = new int[16];
        var expected = new int[16];
        var actual = new int[16];
        for (var round = 0; round < 4000; round++)
        {
            for (var i = 0; i < dequant.Length; i++)
            {
                dequant[i] = (round % 8) switch
                {
                    0 => random.Next(-300, 301),
                    1 => random.Next(6) == 0 ? random.Next(-limit, limit) : 0,
                    2 => i is 0 ? random.Next(-limit, limit) : 0,
                    3 => random.Next(2) == 0 ? -limit : limit - 1,
                    4 => random.Next(int.MinValue, int.MaxValue),
                    5 => i % 4 is 0 ? (4 * random.Next(-2, 3) * clamp) + random.Next(-8, 9) : 0,
                    6 => 0,
                    _ => i < 4 ? random.Next(-limit, limit) : 0,
                };
            }

            Av1InverseTransform.TransformScalar(dequant, expected, Av1Constants.Tx4x4, Av1Constants.DctDct, lossless: true, bitDepth);
            actual.AsSpan().Fill(12345);
            Av1InverseTransform.Transform(dequant, actual, Av1Constants.Tx4x4, Av1Constants.DctDct, lossless: true, bitDepth);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1ForwardTransformMatchesTheScalarReference()
    {
        // Every transform size and every transform type that applies to it, on residuals of random, extreme (the largest
        // differences of 12-bit samples), sparse and constant samples
        var random = new Random(42);
        var expected = new int[32 * 32];
        var actual = new int[32 * 32];
        for (var txSz = 0; txSz < Av1Constants.TxSizesAll; txSz++)
        {
            var log2W = Av1Tables.TxWidthLog2[txSz];
            var log2H = Av1Tables.TxHeightLog2[txSz];
            var count = Math.Min(32, 1 << log2W) * Math.Min(32, 1 << log2H);
            var residual = new int[(1 << log2W) << log2H];
            for (var txType = 0; txType < Av1Constants.TxTypes; txType++)
            {
                if (!IsApplicable(Av1InverseTransform.GetRowKind(txType), log2W) || !IsApplicable(Av1InverseTransform.GetColumnKind(txType), log2H))
                    continue;

                for (var round = 0; round < 12; round++)
                {
                    for (var i = 0; i < residual.Length; i++)
                    {
                        residual[i] = (round % 4) switch
                        {
                            0 => random.Next(-4095, 4096),
                            1 => random.Next(2) == 0 ? -4095 : 4095,
                            2 => random.Next(8) == 0 ? random.Next(-300, 301) : 0,
                            _ => round is 3 ? 4095 : -4095,
                        };
                    }

                    Av1ForwardTransform.ForwardScalar(residual, expected.AsSpan(0, count), txSz, txType);
                    Av1ForwardTransform.Forward(residual, actual.AsSpan(0, count), txSz, txType);
                    Assert.True(expected.AsSpan(0, count).SequenceEqual(actual.AsSpan(0, count)), $"Transform size {txSz}, type {txType}, round {round}.");
                }
            }
        }

        static bool IsApplicable(Av1InverseTransform.Kind kind, int log2Size) => kind switch
        {
            Av1InverseTransform.Kind.Adst => log2Size <= 4,
            Av1InverseTransform.Kind.Identity => log2Size <= 5,
            _ => true,
        };
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1RestorationSearchSumsMatchTheScalarReferences()
    {
        // Rows of every length around the vector size, of random and extreme 12-bit samples, and filtered rows of values
        // up to the range of the horizontal Wiener filter of 12-bit samples
        var random = new Random(11);
        int[] lengths = [0, 1, 3, 4, 5, 7, 8, 9, 63, 64, 65, 256, 300];
        foreach (var length in lengths)
        {
            for (var round = 0; round < 6; round++)
            {
                var row = new ushort[length + 6];
                var target = new ushort[length];
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] = round % 2 == 0 ? (ushort)random.Next(4096) : (ushort)(random.Next(2) * 4095);
                }

                for (var i = 0; i < target.Length; i++)
                {
                    target[i] = round % 2 == 0 ? (ushort)random.Next(4096) : (ushort)(random.Next(2) * 4095);
                }

                var expected = new long[9];
                var actual = new long[9];
                expected.AsSpan().Fill(round);
                actual.AsSpan().Fill(round);
                Av1RestorationSearch.AccumulateHorizontalScalar(row, target, expected);
                Av1RestorationSearch.AccumulateHorizontal(row, target, actual);
                Assert.Equal(expected, actual);

                var stride = length + random.Next(3);
                var rows = new int[(7 * stride) + 1];
                for (var i = 0; i < rows.Length; i++)
                {
                    rows[i] = round % 2 == 0 ? random.Next(-(1 << 22), 1 << 22) : (random.Next(2) == 0 ? -(1 << 22) : (1 << 22) - 1);
                }

                Av1RestorationSearch.AccumulateVerticalScalar(rows, stride, target, expected);
                Av1RestorationSearch.AccumulateVertical(rows, stride, target, actual);
                Assert.Equal(expected, actual);

                // The horizontal filter of the rows of the vertical pass, with coefficients of the range of the syntax
                var (h0, h1, h2) = (random.Next(-5, 11), random.Next(-23, 9), random.Next(-17, 47));
                var expectedRow = new int[length];
                var actualRow = new int[length];
                Av1RestorationSearch.FilterHorizontalScalar(row, expectedRow, h0, h1, h2);
                Av1RestorationSearch.FilterHorizontal(row, actualRow, h0, h1, h2);
                Assert.Equal(expectedRow, actualRow);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1SimdOperationsMatchTheirDefinitions()
    {
        // The operations on random and extreme lanes: the AdvSimd instructions on Arm64, the SSE ones on x64
        if (!Av1Simd.IsSupported)
            return;

        var random = new Random(5);
        for (var round = 0; round < 2000; round++)
        {
            var a = RandomInts(random, round);
            var b = RandomInts(random, round);
            var c = Vector128.Create(random.NextInt64(-(1L << 50), 1L << 50), random.NextInt64(-(1L << 50), 1L << 50));
            var va = Vector128.Create(a);
            var vb = Vector128.Create(b);
            Assert.Equal(Vector128.Create((long)a[0] * b[0], (long)a[1] * b[1]), Av1Simd.MultiplyWideningLower(va, vb));
            Assert.Equal(Vector128.Create((long)a[2] * b[2], (long)a[3] * b[3]), Av1Simd.MultiplyWideningUpper(va, vb));
            Assert.Equal(c + Av1Simd.MultiplyWideningLower(va, vb), Av1Simd.MultiplyWideningLowerAndAdd(c, va, vb));
            Assert.Equal(c + Av1Simd.MultiplyWideningUpper(va, vb), Av1Simd.MultiplyWideningUpperAndAdd(c, va, vb));
            Assert.Equal(c - Av1Simd.MultiplyWideningLower(va, vb), Av1Simd.MultiplyWideningLowerAndSubtract(c, va, vb));
            Assert.Equal(c - Av1Simd.MultiplyWideningUpper(va, vb), Av1Simd.MultiplyWideningUpperAndSubtract(c, va, vb));
            var d = Vector128.Create(-c.GetElement(1), c.GetElement(0) >> 7);
            Assert.Equal(Vector128.Create(Round(c.GetElement(0), 12), Round(c.GetElement(1), 12), Round(d.GetElement(0), 12), Round(d.GetElement(1), 12)), Av1Simd.RoundNarrow12(c, d));
            var shift = 1 + (round % 12);
            Assert.Equal(Vector128.Create(Round(a[0], shift), Round(a[1], shift), Round(a[2], shift), Round(a[3], shift)), Av1Simd.ShiftRightArithmeticRounded(va, shift));
            Assert.Equal(Vector128.Create(Saturate((long)a[0] + b[0]), Saturate((long)a[1] + b[1]), Saturate((long)a[2] + b[2]), Saturate((long)a[3] + b[3])), Av1Simd.AddSaturate(va, vb));
            Assert.Equal(Vector128.Create(Saturate((long)a[0] - b[0]), Saturate((long)a[1] - b[1]), Saturate((long)a[2] - b[2]), Saturate((long)a[3] - b[3])), Av1Simd.SubtractSaturate(va, vb));
            Assert.Equal(unchecked(a[0] + a[1] + a[2] + a[3]), Av1Simd.AddAcross(va));

            var e = RandomInts(random, round);
            var f = RandomInts(random, round);
            Av1Simd.Transpose(va, vb, Vector128.Create(e), Vector128.Create(f), out var r0, out var r1, out var r2, out var r3);
            Vector128<int>[] transposed = [r0, r1, r2, r3];
            int[][] rows = [a, b, e, f];
            for (var i = 0; i < 4; i++)
            {
                for (var j = 0; j < 4; j++)
                {
                    Assert.Equal(rows[i][j], transposed[j].GetElement(i));
                }
            }

            var x = new short[8];
            var y = new short[8];
            for (var i = 0; i < 8; i++)
            {
                x[i] = round % 3 is 0 ? (short)(random.Next(2) == 0 ? short.MinValue : short.MaxValue) : (short)random.Next(short.MinValue, short.MaxValue + 1);
                y[i] = (short)random.Next(short.MinValue, short.MaxValue + 1);
            }

            var vx = Vector128.Create(x);
            var vy = Vector128.Create(y);
            Assert.Equal(Vector128.Create(x[0] * y[0], x[1] * y[1], x[2] * y[2], x[3] * y[3]), Av1Simd.MultiplyWideningLower(vx, vy));
            Assert.Equal(Vector128.Create(x[4] * y[4], x[5] * y[5], x[6] * y[6], x[7] * y[7]), Av1Simd.MultiplyWideningUpper(vx, vy));
            Assert.Equal(unchecked((short)(x[0] + x[1] + x[2] + x[3] + x[4] + x[5] + x[6] + x[7])), Av1Simd.AddAcross(vx));
            var twelveBits = vx.AsUInt16() & Vector128.Create((ushort)0xFFF);
            var taps = vy >> 8;
            var dotProduct = 0;
            for (var i = 0; i < 8; i++)
            {
                dotProduct += twelveBits.GetElement(i) * taps.GetElement(i);
            }

            Assert.Equal(dotProduct, Av1Simd.DotProduct(taps, twelveBits.AsInt16()));
            Assert.Equal(Vector128.Create(unchecked((short)(x[0] + x[1])), (short)(x[2] + x[3]), (short)(x[4] + x[5]), (short)(x[6] + x[7]), 0, 0, 0, 0), Av1Simd.AddPairwise(vx));
            CheckExtract(x, y, 0, Av1Simd.ExtractVector128(vx, vy, 0));
            CheckExtract(x, y, 1, Av1Simd.ExtractVector128(vx, vy, 1));
            CheckExtract(x, y, 2, Av1Simd.ExtractVector128(vx, vy, 2));
            CheckExtract(x, y, 3, Av1Simd.ExtractVector128(vx, vy, 3));
            CheckExtract(x, y, 4, Av1Simd.ExtractVector128(vx, vy, 4));
            CheckExtract(x, y, 5, Av1Simd.ExtractVector128(vx, vy, 5));
            CheckExtract(x, y, 6, Av1Simd.ExtractVector128(vx, vy, 6));
            CheckExtract(x, y, 7, Av1Simd.ExtractVector128(vx, vy, 7));

            const int LineStep = 11;
            var samples = new ushort[(3 * LineStep) + 8 + 3];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (ushort)random.Next(ushort.MaxValue + 1);
            }

            var columns = new Vector128<int>[8];
            Av1Simd.LoadTransposed(samples, 3, LineStep, columns);
            for (var i = 0; i < 4; i++)
            {
                for (var j = 0; j < 8; j++)
                {
                    Assert.Equal(samples[3 + (i * LineStep) + j], columns[j].GetElement(i));
                }
            }

            var stored = new ushort[samples.Length];
            Av1Simd.StoreTransposed(stored, 3, LineStep, columns);
            for (var i = 0; i < 4; i++)
            {
                Assert.True(samples.AsSpan(3 + (i * LineStep), 8).SequenceEqual(stored.AsSpan(3 + (i * LineStep), 8)), $"Row {i}.");
            }
        }

        static int[] RandomInts(Random random, int round)
        {
            var values = new int[4];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (round % 4) switch
                {
                    0 => random.Next(2) == 0 ? int.MinValue : int.MaxValue,
                    1 => random.Next(-5000, 5001),
                    _ => random.Next(int.MinValue, int.MaxValue),
                };
            }

            return values;
        }

        static void CheckExtract(short[] upper, short[] lower, int index, Vector128<short> actual)
        {
            for (var i = 0; i < 8; i++)
            {
                Assert.Equal(i + index < 8 ? upper[i + index] : lower[i + index - 8], actual.GetElement(i));
            }
        }

        static int Round(long value, int bits) => (int)((value + (1L << (bits - 1))) >> bits);

        static int Saturate(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1EncoderKernelsMatchTheScalarReferences()
    {
        // Rows of every length around the vector sizes, longer than a chunk of the 32-bit sums, of random and extreme 12-bit
        // samples
        var random = new Random(7);
        int[] lengths = [0, 1, 3, 4, 7, 8, 9, 15, 16, 17, 31, 32, 33, 64, 100, 511, 512, 513, 1030, 4096, 5000];
        foreach (var length in lengths)
        {
            for (var round = 0; round < 8; round++)
            {
                var left = new ushort[length];
                var right = new ushort[length];
                for (var i = 0; i < length; i++)
                {
                    (left[i], right[i]) = (round % 4) switch
                    {
                        0 => ((ushort)random.Next(4096), (ushort)random.Next(4096)),
                        1 => ((ushort)4095, (ushort)0),
                        2 => ((ushort)0, (ushort)4095),
                        _ => ((ushort)random.Next(256), (ushort)random.Next(256)),
                    };
                }

                Assert.Equal(Av1EncoderKernels.SumOfAbsoluteDifferencesScalar(left, right), Av1EncoderKernels.SumOfAbsoluteDifferences(left, right));
                Assert.Equal(Av1EncoderKernels.SumOfSquaredDifferencesScalar(left, right), Av1EncoderKernels.SumOfSquaredDifferences(left, right));
                var expected = new int[length];
                var actual = new int[length];
                Av1EncoderKernels.SubtractScalar(left, right, expected);
                Av1EncoderKernels.Subtract(left, right, actual);
                Assert.Equal(expected, actual);

                // The chroma from luma error: source and DC prediction packed, luma minus its average (8 x 4095 at most)
                var packed = new int[length];
                var luma = new int[length];
                for (var i = 0; i < length; i++)
                {
                    packed[i] = left[i] | (right[i] << 16);
                    luma[i] = random.Next(-32760, 32761);
                }

                var alpha = random.Next(-16, 17);
                Assert.Equal(Av1EncoderKernels.GetChromaFromLumaErrorScalar(packed, luma, alpha, 4095), Av1EncoderKernels.GetChromaFromLumaError(packed, luma, alpha, 4095));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Av1EncoderBlockKernelsMatchTheScalarReferences()
    {
        // Blocks of the transform sizes and of visible parts of them (odd heights, widths below 4), of random and extreme
        // 12-bit samples, in planes whose stride is not the width
        var random = new Random(11);
        int[] sizes = [1, 2, 3, 4, 5, 7, 8, 16, 32, 64];
        foreach (var width in sizes)
        {
            foreach (var height in sizes)
            {
                for (var round = 0; round < 4; round++)
                {
                    var leftStride = width + random.Next(0, 9);
                    var rightStride = width + random.Next(0, 9);
                    var left = new ushort[leftStride * height];
                    var right = new ushort[rightStride * height];
                    for (var i = 0; i < left.Length; i++)
                    {
                        left[i] = round switch
                        {
                            0 => (ushort)random.Next(4096),
                            1 => 4095,
                            2 => 0,
                            _ => (ushort)random.Next(256),
                        };
                    }

                    for (var i = 0; i < right.Length; i++)
                    {
                        right[i] = round switch
                        {
                            0 => (ushort)random.Next(4096),
                            1 => 0,
                            2 => 4095,
                            _ => (ushort)random.Next(256),
                        };
                    }

                    Assert.Equal(
                        Av1EncoderKernels.SumOfSquaredDifferencesScalar(left, leftStride, right, rightStride, width, height),
                        Av1EncoderKernels.SumOfSquaredDifferences(left, leftStride, right, rightStride, width, height));

                    var expected = new int[width * height];
                    var actual = new int[width * height];
                    for (var i = 0; i < height; i++)
                    {
                        Av1EncoderKernels.SubtractScalar(left.AsSpan(i * leftStride, width), right.AsSpan(i * rightStride, width), expected.AsSpan(i * width, width));
                    }

                    Av1EncoderKernels.Subtract(left, leftStride, right, rightStride, width, height, actual);
                    Assert.Equal(expected, actual);

                    var unchanged = right.ToArray();
                    Assert.Equal(
                        Av1EncoderKernels.SumOfAbsoluteDifferencesAndCopyScalar(left, leftStride, right.ToArray(), rightStride, width, height),
                        Av1EncoderKernels.SumOfAbsoluteDifferences(left, leftStride, unchanged, rightStride, width, height));
                    Assert.Equal(right, unchanged);

                    var expectedCopy = right.ToArray();
                    var actualCopy = right.ToArray();
                    Assert.Equal(
                        Av1EncoderKernels.SumOfAbsoluteDifferencesAndCopyScalar(left, leftStride, expectedCopy, rightStride, width, height),
                        Av1EncoderKernels.SumOfAbsoluteDifferencesAndCopy(left, leftStride, actualCopy, rightStride, width, height));
                    Assert.Equal(expectedCopy, actualCopy);

                    if (width >= 4 && height >= 4)
                    {
                        var block = right.ToArray();
                        for (var i = 0; i < 4; i++)
                        {
                            left.AsSpan(i * leftStride, 4).CopyTo(block.AsSpan(i * rightStride));
                        }

                        var actualBlock = right.ToArray();
                        Av1EncoderKernels.Copy4x4(left, leftStride, actualBlock, rightStride);
                        Assert.Equal(block, actualBlock);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, false, false)]
    [InlineData(PixelFormat.Rgba32, false, false)]
    [InlineData(PixelFormat.Rgba32, false, true)]
    [InlineData(PixelFormat.Rgba32, true, false)]
    [InlineData(PixelFormat.Rgba32, true, true)]
    [InlineData(PixelFormat.Gray8, true, false)]
    [InlineData(PixelFormat.Rgba64, false, false)]
    [InlineData(PixelFormat.Rgba64, false, true)]
    [InlineData(PixelFormat.Rgba64, true, false)]
    [InlineData(PixelFormat.Gray16, true, false)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HeifYuvConversionMatchesTheScalarReference(PixelFormat layout, bool monochrome, bool limitedRangeAlpha)
    {
        // Every matrix that has no transfer characteristics, both ranges, the alpha planes of both ranges and of every bit depth,
        // and widths around the vector sizes, with random samples and the extremes of the range. The 8-bit pixels of 10 and
        // 12-bit samples are not what a decoder produces, but the matrices of their color planes have the vector path
        var bitDepths = layout is PixelFormat.Rgba64 or PixelFormat.Gray16 ? new[] { 10, 12 } : [8, 10, 12];
        int[] matrices = monochrome ? [Av1Constants.McBt601] : [Av1Constants.McIdentity, Av1Constants.McBt709, Av1Constants.McUnspecified, Av1Constants.McFcc, Av1Constants.McBt470BG, Av1Constants.McBt601, Av1Constants.McSmpte240, Av1Constants.McSmpteYcgco, Av1Constants.McBt2020Ncl, Av1Constants.McSmpte2085, Av1Constants.McChromatNcl];
        var random = new Random((int)layout + (monochrome ? 10 : 0) + (limitedRangeAlpha ? 100 : 0));
        foreach (var bitDepth in bitDepths)
        {
            var max = (1 << bitDepth) - 1;
            foreach (var matrix in matrices)
            {
                foreach (var fullRange in new[] { false, true })
                {
                    // 0 for an opaque image
                    foreach (var alphaBitDepth in layout is PixelFormat.Rgba32 or PixelFormat.Rgba64 ? new[] { 0, 8, 10, 12, 16 } : [0])
                    {
                        var withAlpha = alphaBitDepth is not 0;
                        if (limitedRangeAlpha && !withAlpha)
                            continue;

                        var alphaMax = (1 << alphaBitDepth) - 1;
                        var format = new HeifBitstreamFormat(bitDepth, monochrome, 0, 0, Av1Constants.CspUnknown, matrix, fullRange, ColorDescriptionPresent: true, ColorPrimaries: 1, TransferCharacteristics: 1);
                        HeifBitstreamFormat? alphaFormat = withAlpha ? new HeifBitstreamFormat(alphaBitDepth, IsMonochrome: true, 0, 0, Av1Constants.CspUnknown, Av1Constants.McIdentity, !limitedRangeAlpha, ColorDescriptionPresent: false, 2, 2) : null;
                        var converter = new HeifYuvConverter(AvifBinding.Instance, format, matrix, fullRange, alphaFormat, layout, isPremultiplied: false, colorPrimaries: 1, transferCharacteristics: 1);
                        if (!monochrome && matrix is not (Av1Constants.McIdentity or Av1Constants.McSmpte2085) && (layout is PixelFormat.Rgba64 || alphaBitDepth is 0 or 8))
                        {
                            // The matrices that the vector paths convert: Rgba64 pixels with or without alpha, and 8-bit pixels
                            // with an 8-bit alpha plane
                            Assert.True(converter.HasVectorPath, $"{layout} {bitDepth}-bit, matrix {matrix}, full range {fullRange}, {alphaBitDepth}-bit alpha");
                        }

                        // The planes of the identity matrix are converted as monochrome images: 8-bit samples to 8-bit pixels
                        if (matrix is Av1Constants.McIdentity && bitDepth is 8 && layout is PixelFormat.Rgb24 or PixelFormat.Rgba32 && alphaBitDepth is 0 or 8)
                            Assert.True(converter.HasVectorPath, $"{layout}, identity matrix, full range {fullRange}, {alphaBitDepth}-bit alpha");

                        foreach (var width in new[] { 1, 7, 8, 9, 10, 11, 15, 16, 17, 18, 19, 31, 33, 64, 101 })
                        {
                            var y = new ushort[width];
                            var u = new ushort[width];
                            var v = new ushort[width];
                            var a = new ushort[width];
                            for (var round = 0; round < 20; round++)
                            {
                                for (var x = 0; x < width; x++)
                                {
                                    y[x] = Sample(random, round, max);
                                    u[x] = Sample(random, round, max);
                                    v[x] = Sample(random, round, max);
                                    a[x] = Sample(random, round, alphaMax);
                                }

                                var expected = new byte[width * converter.BytesPerPixel];
                                var actual = new byte[width * converter.BytesPerPixel];
                                Array.Fill(actual, (byte)0xA5);
                                ReadOnlySpan<ushort> alpha = withAlpha ? a : [];
                                converter.ConvertRowScalar(y, u, v, alpha, expected);
                                converter.ConvertRow(y, u, v, alpha, actual);
                                Assert.Equal(expected, actual);
                            }
                        }
                    }
                }
            }
        }

        static ushort Sample(Random random, int round, int max) => (round % 4) switch
        {
            0 => (ushort)(random.Next(2) is 0 ? 0 : max),
            1 => (ushort)random.Next(Math.Min(max, 20)),
            2 => (ushort)(max - random.Next(Math.Min(max, 20))),
            _ => (ushort)random.Next(max + 1),
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeifYuvConversionMatchesTheScalarReferenceForEveryAlphaSample(bool limitedRangeAlpha)
    {
        // Every sample of alpha planes of every bit depth, in one row of Rgba64 pixels: the vector path computes the division
        // of the scalar path without dividing
        foreach (var alphaBitDepth in new[] { 8, 9, 10, 11, 12, 13, 14, 15, 16 })
        {
            var width = 1 << alphaBitDepth;
            var format = new HeifBitstreamFormat(10, false, 0, 0, Av1Constants.CspUnknown, Av1Constants.McBt709, false, ColorDescriptionPresent: true, ColorPrimaries: 1, TransferCharacteristics: 1);
            var alphaFormat = new HeifBitstreamFormat(alphaBitDepth, IsMonochrome: true, 0, 0, Av1Constants.CspUnknown, Av1Constants.McIdentity, !limitedRangeAlpha, ColorDescriptionPresent: false, 2, 2);
            var converter = new HeifYuvConverter(AvifBinding.Instance, format, Av1Constants.McBt709, fullRange: false, alphaFormat, PixelFormat.Rgba64);
            Assert.True(converter.HasVectorPath, $"{alphaBitDepth}-bit alpha");
            var y = new ushort[width];
            var u = new ushort[width];
            var v = new ushort[width];
            var a = new ushort[width];
            for (var x = 0; x < width; x++)
            {
                y[x] = (ushort)(x % 1024);
                u[x] = (ushort)((x * 7) % 1024);
                v[x] = (ushort)((x * 13) % 1024);
                a[x] = (ushort)x;
            }

            var expected = new byte[width * converter.BytesPerPixel];
            var actual = new byte[width * converter.BytesPerPixel];
            converter.ConvertRowScalar(y, u, v, a, expected);
            converter.ConvertRow(y, u, v, a, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 0)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HeifChromaUpsamplingMatchesTheScalarReference(int subsamplingX, int subsamplingY)
    {
        // Every chroma sample position of horizontally subsampled chroma, the bit depths of the codecs, and widths around
        // the vector sizes
        var random = new Random((subsamplingX * 2) + subsamplingY);
        foreach (var bitDepth in new[] { 8, 10, 12 })
        {
            var max = (1 << bitDepth) - 1;
            foreach (var position in new[] { Av1Constants.CspUnknown, Av1Constants.CspVertical, Av1Constants.CspColocated })
            {
                var format = new HeifBitstreamFormat(bitDepth, false, subsamplingX, subsamplingY, position, Av1Constants.McBt709, false, ColorDescriptionPresent: true, 1, 1);
                var converter = new HeifYuvConverter(AvifBinding.Instance, format, Av1Constants.McBt709, fullRange: false, alpha: null, bitDepth is 8 ? PixelFormat.Rgb24 : PixelFormat.Rgba64);
                foreach (var width in new[] { 1, 2, 3, 4, 17, 18, 19, 20, 21, 33, 34, 35, 36, 37, 38, 39, 40, 64, 65, 101, 128 })
                {
                    var chromaWidth = (width + subsamplingX) >> subsamplingX;
                    var near = new ushort[chromaWidth + 3];
                    var other = new ushort[chromaWidth + 3];
                    for (var round = 0; round < 20; round++)
                    {
                        for (var i = 0; i < near.Length; i++)
                        {
                            near[i] = (ushort)(round % 3 is 0 ? (random.Next(2) is 0 ? 0 : max) : random.Next(max + 1));
                            other[i] = (ushort)(round % 3 is 0 ? (random.Next(2) is 0 ? 0 : max) : random.Next(max + 1));
                        }

                        var parity = round & 1;
                        var expected = new ushort[width];
                        var actual = new ushort[width];
                        Array.Fill(actual, (ushort)0xA5A5);
                        converter.UpsampleRowScalar(near, subsamplingY is 0 ? near : other, parity, expected, 0, width);
                        converter.UpsampleRow(near, subsamplingY is 0 ? near : other, parity, actual);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 1, false)]
    [InlineData(1, 0, true)]
    [InlineData(0, 0, false)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HeifRgbaConversionMatchesTheReference(int subsamplingX, int subsamplingY, bool cositedColumns)
    {
        // The matrices, ranges and bit depths of the fast path for 8-bit RGBA pixels, with transparent pixels, the extremes
        // of the samples, and widths and heights that are odd
        var random = new Random((subsamplingX * 4) + (subsamplingY * 2) + (cositedColumns ? 1 : 0));
        foreach (var matrix in new[] { Av1Constants.McBt601, Av1Constants.McBt709, Av1Constants.McFcc, Av1Constants.McSmpte240, Av1Constants.McBt2020Ncl })
        {
            foreach (var bitDepth in new[] { 8, 10, 12 })
            {
                foreach (var fullRange in new[] { true, false })
                {
                    var converter = new HeifRgbConverter(PixelFormat.Rgba32, bitDepth, subsamplingX, subsamplingY, matrix, fullRange, clearTransparentColors: random.Next(2) is 0, cositedColumns);
                    foreach (var width in new[] { 1, 2, 3, 16, 17 })
                    {
                        var chromaWidth = (width + subsamplingX) >> subsamplingX;
                        for (var round = 0; round < 8; round++)
                        {
                            var rows = new byte[2][];
                            for (var i = 0; i < 2; i++)
                            {
                                rows[i] = new byte[width * 4];
                                for (var j = 0; j < rows[i].Length; j++)
                                {
                                    rows[i][j] = (byte)(round % 3 is 0 ? (random.Next(2) is 0 ? 0 : 255) : random.Next(256));
                                }
                            }

                            var hasSecondRow = subsamplingY is 1 && round % 4 is not 3;
                            var row1 = hasSecondRow ? rows[1] : rows[0];
                            var expected = new ushort[6][];
                            var actual = new ushort[6][];
                            for (var i = 0; i < 6; i++)
                            {
                                expected[i] = new ushort[i is 2 or 3 ? chromaWidth : width];
                                actual[i] = new ushort[i is 2 or 3 ? chromaWidth : width];
                            }

                            var expectedTransparent = converter.ConvertRowsReference(rows[0], row1, expected[0], expected[1], expected[2], expected[3], expected[4], expected[5], hasSecondRow);
                            var actualTransparent = converter.ConvertRows(rows[0], row1, actual[0], actual[1], actual[2], actual[3], actual[4], actual[5], hasSecondRow);
                            Assert.Equal(expectedTransparent, actualTransparent);
                            for (var i = 0; i < 6; i++)
                            {
                                Assert.Equal(expected[i], actual[i]);
                            }
                        }
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcTransformAndAddMatchesTheScalarReferences(int log2TrafoSize, int trType)
    {
        if (!HevcSimd.IsSupported)
            return;

        var random = new Random((log2TrafoSize * 10) + trType + 2000);
        var nTbS = 1 << log2TrafoSize;
        var stride = nTbS + 5;
        var scratch = new int[nTbS * nTbS];
        var residual = new int[nTbS * nTbS];
        foreach (var bitDepth in new[] { 8, 10, 12, HevcInverseTransform.MaxAddBitDepth })
        {
            var maxValue = (1 << bitDepth) - 1;
            for (var round = 0; round < 600; round++)
            {
                // The coefficients that the method may not read are garbage: those of the rows after the first ones, and those
                // of the columns after the multiple of 16 (8 for a block of 8x8 coefficients) that follows the first ones
                var onlyDc = round % 5 is 0;
                var rows = onlyDc ? 4 : random.Next(1, nTbS + 1);
                var columns = onlyDc ? 4 : 4 * random.Next(1, (nTbS / 4) + 1);
                var cleared = Math.Min(nTbS, (columns + 15) & ~15);
                var coefficients = new short[nTbS * nTbS];
                var expectedResidual = new int[nTbS * nTbS];
                for (var i = 0; i < coefficients.Length; i++)
                {
                    var (y, x) = (i / nTbS, i % nTbS);
                    if (y >= rows || x >= cleared)
                    {
                        coefficients[i] = log2TrafoSize > 3 ? (short)random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1) : (short)0;
                        continue;
                    }

                    if (x >= columns || (onlyDc && i > 0))
                        continue;

                    coefficients[i] = (short)((round % 4) switch
                    {
                        0 => random.Next(-512, 513),
                        1 => random.Next(5) is 0 ? random.Next(-64, 65) : 0,
                        2 => random.Next(2) is 0 ? HevcInverseTransform.CoeffMin : HevcInverseTransform.CoeffMax,
                        _ => random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1),
                    });
                    expectedResidual[i] = coefficients[i];
                }

                var expected = new ushort[stride * nTbS];
                for (var i = 0; i < expected.Length; i++)
                {
                    expected[i] = (ushort)(round % 3 is 0 ? random.Next(2) * maxValue : random.Next(maxValue + 1));
                }

                var actual = (ushort[])expected.Clone();
                HevcInverseTransform.TransformScalar(expectedResidual, log2TrafoSize, trType, scratch);
                var bdShift = 20 - bitDepth;
                for (var i = 0; i < expectedResidual.Length; i++)
                {
                    expectedResidual[i] = (expectedResidual[i] + (1 << (bdShift - 1))) >> bdShift;
                }

                for (var y = 0; y < nTbS; y++)
                {
                    HevcSliceCoder.AddResidualRowScalar(expected.AsSpan(y * stride, nTbS), expectedResidual.AsSpan(y * nTbS, nTbS), maxValue);
                }

                Array.Fill(scratch, int.MinValue);
                Array.Fill(residual, int.MinValue);
                HevcInverseTransform.TransformAndAdd(coefficients, log2TrafoSize, trType, rows, columns, onlyDc, scratch, residual, actual, stride, bitDepth);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcIntraPredictionMatchesTheScalarReferences(int bitDepth)
    {
        // Every angular mode, the planar mode and the filtering of the neighbouring samples, for every block size, with
        // random neighbouring samples and the extremes of the range
        var random = new Random(bitDepth);
        var maxValue = (1 << bitDepth) - 1;
        const int Stride = 40;
        for (var log2 = 2; log2 <= 5; log2++)
        {
            var nTbS = 1 << log2;
            var p = new ushort[HevcIntraPredictor.MaxNeighbourCount];
            for (var round = 0; round < 40; round++)
            {
                for (var i = 0; i < p.Length; i++)
                {
                    p[i] = (ushort)(round % 4 is 0 ? (random.Next(2) is 0 ? 0 : maxValue) : random.Next(maxValue + 1));
                }

                var neighbours = p.AsSpan(0, (4 * nTbS) + 1);
                for (var mode = 2; mode <= 34; mode++)
                {
                    foreach (var edgeFilter in new[] { false, true })
                    {
                        var expected = new ushort[Stride * nTbS];
                        var actual = new ushort[Stride * nTbS];
                        HevcIntraPredictor.PredictAngularScalar(neighbours, expected, Stride, nTbS, mode, edgeFilter, bitDepth);
                        HevcIntraPredictor.PredictAngular(neighbours, actual, Stride, nTbS, mode, edgeFilter, bitDepth);
                        Assert.Equal(expected, actual);
                    }
                }

                var expectedPlanar = new ushort[Stride * nTbS];
                var actualPlanar = new ushort[Stride * nTbS];
                HevcIntraPredictor.PredictPlanarScalar(neighbours, expectedPlanar, Stride, nTbS);
                HevcIntraPredictor.PredictPlanar(neighbours, actualPlanar, Stride, nTbS, bitDepth);
                Assert.Equal(expectedPlanar, actualPlanar);

                foreach (var edgeFilter in new[] { false, true })
                {
                    // Equations 8-47 to 8-51
                    var left = neighbours.Slice(nTbS, nTbS).ToArray();
                    Array.Reverse(left);
                    var above = neighbours.Slice((2 * nTbS) + 1, nTbS).ToArray();
                    var dcVal = (left.Sum(value => value) + above.Sum(value => value) + nTbS) >> (log2 + 1);
                    var expectedDc = new ushort[Stride * nTbS];
                    for (var i = 0; i < nTbS * nTbS; i++)
                    {
                        var (y, x) = (i / nTbS, i % nTbS);
                        expectedDc[(y * Stride) + x] = (ushort)(!edgeFilter || (x > 0 && y > 0) ? dcVal
                            : (x | y) is 0 ? (left[0] + (2 * dcVal) + above[0] + 2) >> 2
                            : ((x is 0 ? left[y] : above[x]) + (3 * dcVal) + 2) >> 2);
                    }

                    var actualDc = new ushort[Stride * nTbS];
                    HevcIntraPredictor.PredictDc(neighbours, actualDc, Stride, nTbS, edgeFilter);
                    Assert.Equal(expectedDc, actualDc);
                }

                foreach (var strong in new[] { false, true })
                {
                    var expectedFiltered = new ushort[neighbours.Length];
                    var actualFiltered = new ushort[neighbours.Length];
                    var expectedFlag = HevcIntraPredictor.FilterScalar(neighbours, expectedFiltered, nTbS, strong, bitDepth);
                    var actualFlag = HevcIntraPredictor.Filter(neighbours, actualFiltered, nTbS, strong, bitDepth);
                    Assert.Equal(expectedFlag, actualFlag);
                    Assert.Equal(expectedFiltered, actualFiltered);
                }
            }
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcInverseTransformMatchesTheScalarReference(int log2TrafoSize, int trType)
    {
        // Blocks of zeros, a DC coefficient, a few low frequencies, sparse and dense blocks, with coefficients over the whole
        // range of CoeffMinY to CoeffMaxY
        var random = new Random((log2TrafoSize * 10) + trType);
        var nTbS = 1 << log2TrafoSize;
        var scratch = new int[nTbS * nTbS];
        for (var round = 0; round < 1000; round++)
        {
            var block = new int[nTbS * nTbS];
            for (var i = 0; i < block.Length; i++)
            {
                var row = i / nTbS;
                var column = i % nTbS;
                block[i] = (round % 6) switch
                {
                    0 => 0,
                    1 => i is 0 ? random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1) : 0,
                    2 => row < 2 && column < 2 ? random.Next(-512, 513) : 0,
                    3 => random.Next(5) is 0 ? random.Next(-64, 65) : 0,
                    4 => random.Next(2) is 0 ? (random.Next(2) is 0 ? HevcInverseTransform.CoeffMin : HevcInverseTransform.CoeffMax) : 0,
                    _ => random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1),
                };
            }

            var expected = (int[])block.Clone();
            HevcInverseTransform.TransformScalar(expected, log2TrafoSize, trType, scratch);
            Array.Fill(scratch, int.MinValue);
            HevcInverseTransform.Transform(block, log2TrafoSize, trType, scratch);
            Assert.Equal(expected, block);
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcInverseTransformOfTheFirstRowsAndColumnsMatchesTheScalarReference(int log2TrafoSize, int trType)
    {
        // The coefficients outside the rows and the columns are not read: they are garbage here, and zeros for the reference,
        // whose residual is then rounded by Equation 8-299 for 8, 10 and 12 bits, or not
        var random = new Random((log2TrafoSize * 10) + trType + 1000);
        var nTbS = 1 << log2TrafoSize;
        var scratch = new int[nTbS * nTbS];
        for (var round = 0; round < 1000; round++)
        {
            var rows = random.Next(1, nTbS + 1);
            var columns = 4 * random.Next(1, (nTbS / 4) + 1);
            var residualShift = (round % 4) switch
            {
                0 => 0,
                1 => 12,
                2 => 10,
                _ => 8,
            };
            var block = new int[nTbS * nTbS];
            var expected = new int[nTbS * nTbS];
            for (var i = 0; i < block.Length; i++)
            {
                var inside = i / nTbS < rows && i % nTbS < columns;
                var value = (round % 5) switch
                {
                    0 => 0,
                    1 => i is 0 ? random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1) : 0,
                    2 => random.Next(5) is 0 ? random.Next(-64, 65) : 0,
                    3 => random.Next(2) is 0 ? (random.Next(2) is 0 ? HevcInverseTransform.CoeffMin : HevcInverseTransform.CoeffMax) : 0,
                    _ => random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1),
                };
                block[i] = inside ? value : random.Next(int.MinValue, int.MaxValue);
                expected[i] = inside ? value : 0;
            }

            HevcInverseTransform.TransformScalar(expected, log2TrafoSize, trType, scratch);
            if (residualShift > 0)
            {
                for (var i = 0; i < expected.Length; i++)
                {
                    expected[i] = (expected[i] + (1 << (residualShift - 1))) >> residualShift;
                }
            }

            Array.Fill(scratch, int.MinValue);
            HevcInverseTransform.Transform(block, log2TrafoSize, trType, scratch, rows, columns, residualShift);
            Assert.Equal(expected, block);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcPictureConstructionMatchesTheScalarReference(int bitDepth)
    {
        // Residuals that clip at both ends of the range of the samples, and rows of every block size and around them
        var random = new Random(bitDepth);
        var maxValue = (1 << bitDepth) - 1;
        foreach (var length in new[] { 1, 4, 7, 8, 9, 15, 16, 17, 32, 33 })
        {
            for (var round = 0; round < 200; round++)
            {
                var row = new ushort[length];
                var residual = new int[length];
                for (var x = 0; x < length; x++)
                {
                    row[x] = (ushort)random.Next(maxValue + 1);
                    residual[x] = (round % 3) switch
                    {
                        0 => random.Next(-maxValue - 1, maxValue + 2),
                        1 => random.Next(2) is 0 ? int.MinValue / 2 : int.MaxValue / 2,
                        _ => random.Next(-8, 9),
                    };
                }

                var expected = (ushort[])row.Clone();
                HevcSliceCoder.AddResidualRowScalar(expected, residual, maxValue);
                HevcSliceCoder.AddResidualRow(row, residual, maxValue);
                Assert.Equal(expected, row);
            }
        }

        // The 4x4 blocks, two rows per vector, in a plane whose rows are longer: the samples around the block are unchanged
        const int Stride = 7;
        for (var round = 0; round < 200; round++)
        {
            var samples = new ushort[Stride * 6];
            var residual = new int[16];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (ushort)random.Next(maxValue + 1);
            }

            for (var i = 0; i < residual.Length; i++)
            {
                residual[i] = (round % 3) switch
                {
                    0 => random.Next(-maxValue - 1, maxValue + 2),
                    1 => random.Next(2) is 0 ? int.MinValue / 2 : int.MaxValue / 2,
                    _ => random.Next(-8, 9),
                };
            }

            var expected = (ushort[])samples.Clone();
            for (var y = 0; y < 4; y++)
            {
                HevcSliceCoder.AddResidualRowScalar(expected.AsSpan(((y + 1) * Stride) + 2, 4), residual.AsSpan(y * 4, 4), maxValue);
            }

            HevcSliceCoder.AddResidual4x4(samples.AsSpan(Stride + 2), Stride, residual, maxValue);
            Assert.Equal(expected, samples);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(16)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcEncoderDistortionsMatchTheScalarReferences(int bitDepth)
    {
        // The block sizes of the encoder and others, with strides larger than the blocks, random samples, residuals that
        // clip, and the extremes of the range
        var random = new Random(bitDepth);
        var max = (1 << bitDepth) - 1;
        foreach (var (width, height) in new[] { (4, 4), (8, 8), (16, 16), (32, 32), (64, 64), (4, 16), (12, 16), (16, 4), (24, 32), (48, 64), (64, 16), (8, 32) })
        {
            for (var round = 0; round < 40; round++)
            {
                var first = new ushort[(width + 3) * height];
                var second = new ushort[(width + 7) * height];
                var residual = new int[width * width];
                for (var i = 0; i < first.Length; i++)
                {
                    first[i] = Sample(random, round, max);
                }

                for (var i = 0; i < second.Length; i++)
                {
                    second[i] = Sample(random, round, max);
                }

                for (var i = 0; i < residual.Length; i++)
                {
                    residual[i] = random.Next(-2 * max, (2 * max) + 1);
                }

                Assert.Equal(HevcSliceCoder.GetSadScalar(first, width + 3, second, width + 7, width, height), HevcSliceCoder.GetSad(first, width + 3, second, width + 7, width, height));
                Assert.Equal(HevcSliceCoder.GetSseScalar(first, width + 3, second, width + 7, width, height), HevcSliceCoder.GetSse(first, width + 3, second, width + 7, width, height, bitDepth));
                if (width != height || width > 32)
                    continue;

                Assert.Equal(HevcSliceCoder.GetReconstructionSseScalar(first, width + 3, second, width + 7, residual, width, bitDepth), HevcSliceCoder.GetReconstructionSse(first, width + 3, second, width + 7, residual, width, bitDepth));
                var expected = new int[width * width];
                var actual = new int[width * width];
                Assert.Equal(HevcSliceCoder.GetResidualScalar(first, width + 3, second, width + 7, expected, width), HevcSliceCoder.GetResidual(first, width + 3, second, width + 7, actual, width, bitDepth));
                Assert.Equal(expected, actual);
            }
        }

        static ushort Sample(Random random, int round, int max) => (ushort)(round % 4 is 0 ? (random.Next(2) is 0 ? 0 : max) : random.Next(max + 1));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcForwardTransformMatchesTheScalarReference(int bitDepth)
    {
        // Every size and type, with random residuals, residuals of the extremes of the range and sparse ones
        var random = new Random(bitDepth);
        var max = (1 << 12) - 1;
        for (var log2TrafoSize = 2; log2TrafoSize <= 5; log2TrafoSize++)
        {
            var count = 1 << (log2TrafoSize << 1);
            for (var trType = 0; trType <= (log2TrafoSize is 2 ? 1 : 0); trType++)
            {
                for (var round = 0; round < 300; round++)
                {
                    var residual = new int[count];
                    for (var i = 0; i < count; i++)
                    {
                        residual[i] = (round % 4) switch
                        {
                            0 => random.Next(2) is 0 ? -max : max,
                            1 => random.Next(8) is 0 ? random.Next(-max, max + 1) : 0,
                            _ => random.Next(-max, max + 1),
                        };
                    }

                    var expected = new int[count];
                    var actual = new int[count];
                    HevcForwardTransform.ForwardScalar(residual, expected, log2TrafoSize, trType, bitDepth);
                    HevcForwardTransform.Forward(residual, actual, log2TrafoSize, trType, bitDepth);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcQuantizationMatchesTheScalarReference(int bitDepth)
    {
        // Every size and quantization parameter, the rounding offsets of the encoder and others, with coefficients of the
        // range of the transforms, coefficients just around the steps, and magnitudes that the vector path leaves to the
        // scalar one
        var random = new Random(bitDepth);
        var qpBdOffset = 6 * (bitDepth - 8);
        for (var log2TrafoSize = 2; log2TrafoSize <= 5; log2TrafoSize++)
        {
            var count = 1 << (log2TrafoSize << 1);
            for (var qP = 0; qP <= 51 + qpBdOffset; qP++)
            {
                var factor = 16 * HevcQuantizer.GetLevelScale(qP);
                var bdShift = HevcQuantizer.GetBdShift(log2TrafoSize, bitDepth);
                foreach (var rounding in new[] { 0, 1, 43, 85, 128, 171, 255 })
                {
                    for (var round = 0; round < 6; round++)
                    {
                        var coefficients = new int[count];
                        for (var i = 0; i < count; i++)
                        {
                            var step = (int)Math.Max(1, factor >> bdShift);
                            coefficients[i] = (round % 6) switch
                            {
                                0 => random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1),
                                1 => random.Next(2) is 0 ? HevcInverseTransform.CoeffMin : HevcInverseTransform.CoeffMax,
                                2 => (random.Next(-4, 5) * step) + random.Next(-2, 3),
                                3 => random.Next(4) is 0 ? random.Next(int.MinValue, int.MaxValue) : random.Next(-step, step + 1),
                                4 => random.Next(2) is 0 ? int.MinValue : int.MaxValue,
                                _ => random.Next(-4 * step, (4 * step) + 1),
                            };
                        }

                        var expected = new int[count];
                        var actual = new int[count];
                        var expectedCount = HevcQuantizer.QuantizeFlatScalar(coefficients, expected, log2TrafoSize, qP, bitDepth, rounding);
                        Assert.Equal(expectedCount, HevcQuantizer.Quantize(coefficients, actual, log2TrafoSize, qP, bitDepth, [], rounding));
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcSignHidingMatchesTheReference(int bitDepth)
    {
        // Every size, scan order and quantization parameter, with coefficients around the steps, many of which tie or make
        // the first level of a sub-block appear or disappear, and the extremes of the range
        var random = new Random(bitDepth);
        for (var log2TrafoSize = 2; log2TrafoSize <= 5; log2TrafoSize++)
        {
            var count = 1 << (log2TrafoSize << 1);
            var bdShift = HevcQuantizer.GetBdShift(log2TrafoSize, bitDepth);
            for (var qP = 0; qP <= 51 + (6 * (bitDepth - 8)); qP++)
            {
                var step = (int)Math.Max(1, (16 * HevcQuantizer.GetLevelScale(qP)) >> bdShift);
                for (var round = 0; round < 30; round++)
                {
                    var coefficients = new int[count];
                    for (var i = 0; i < count; i++)
                    {
                        var value = (round % 5) switch
                        {
                            0 => random.Next(HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax + 1),
                            1 => random.Next(3) is 0 ? random.Next(-2, 3) * step : 0,
                            2 => random.Next(4) is 0 ? random.NextInt64(-2L * step, (2L * step) + 1) : 0,
                            3 => random.Next(2) is 0 ? HevcInverseTransform.CoeffMin : HevcInverseTransform.CoeffMax,
                            _ => random.NextInt64(-step, step + 1L),
                        };
                        coefficients[i] = (int)Math.Clamp(value, HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax);
                    }

                    var actual = new int[count];
                    HevcQuantizer.Quantize(coefficients, actual, log2TrafoSize, qP, bitDepth, [], (round % 3) switch { 0 => 85, 1 => 128, _ => 43 });
                    var expected = actual.ToArray();
                    var scanIdx = random.Next(3);
                    var expectedChanged = false;

                    // Without costs, with costs small next to a step, as those of the encoder, and with larger ones
                    var factor = (int)(16 * HevcQuantizer.GetLevelScale(qP));
                    var magnitudeCost = (round % 4) switch { 0 => 0, 1 => factor / 20, _ => random.Next(factor) };
                    var significanceCost = 2 * magnitudeCost;
                    for (var yS = 0; yS < 1 << (log2TrafoSize - 2); yS++)
                    {
                        for (var xS = 0; xS < 1 << (log2TrafoSize - 2); xS++)
                        {
                            expectedChanged |= HevcQuantizer.HideSign(coefficients, expected, log2TrafoSize, scanIdx, xS, yS, qP, bitDepth, [], significanceCost, magnitudeCost);
                        }
                    }

                    Assert.Equal(expectedChanged, HevcQuantizer.HideSigns(coefficients, actual, log2TrafoSize, scanIdx, qP, bitDepth, significanceCost, magnitudeCost));
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcResidualRateIsTheOneOfItsBins(int log2TrafoSize)
    {
        // Blocks with a few levels, with many of them and with the largest ones, from random context variables: the rate and
        // the context variables are those of the syntax elements written one bin at a time
        var random = new Random(log2TrafoSize);
        var count = 1 << (log2TrafoSize << 1);
        for (var round = 0; round < 3000; round++)
        {
            var levels = new int[count];
            var density = random.Next(1, 20);
            var max = (round % 4) switch { 0 => 1, 1 => 3, 2 => 40, _ => HevcInverseTransform.CoeffMax };
            for (var i = 0; i < count; i++)
            {
                levels[i] = random.Next(density) is 0 ? random.Next(-max, max + 1) : 0;
            }

            levels[random.Next(count)] = random.Next(2) is 0 ? 1 : -max;
            var expectedContexts = new byte[HevcContextLayout.Count];
            for (var i = 0; i < expectedContexts.Length; i++)
            {
                expectedContexts[i] = (byte)random.Next(126);
            }

            var actualContexts = expectedContexts.ToArray();
            var cIdx = random.Next(3);
            var scanIdx = random.Next(3);
            var transformSkipFlag = random.Next(-1, 2);

            // The signs are only hidden in levels whose parity tells them
            var signHidingAllowed = round % 2 is 0;
            if (signHidingAllowed)
            {
                HevcQuantizer.HideSigns(levels.Select(level => Math.Clamp(level * 40, HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax)).ToArray(), levels, log2TrafoSize, scanIdx, qP: 4, bitDepth: 8, significanceCost: 0, magnitudeCost: 0);
                if (!levels.AsSpan().ContainsAnyExcept(0))
                    continue;
            }

            var sink = new HevcBinSink { Mode = HevcBinSinkMode.Cost };
            HevcSliceCoder.WriteResidualCoding(sink, expectedContexts, levels, log2TrafoSize, cIdx, scanIdx, transformSkipFlag, signHidingAllowed);
            Assert.Equal(sink.Rate, HevcSliceCoder.MeasureResidualCoding(actualContexts, levels, log2TrafoSize, cIdx, scanIdx, transformSkipFlag, signHidingAllowed));
            Assert.Equal(expectedContexts, actualContexts);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(HevcDeblockingFilter.MaxSegmentBitDepth)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcDeblockingSegmentsMatchTheReferenceByLine(int bitDepth)
    {
        if (!HevcSimd.IsSupported)
            return;

        // Segments of vertical and horizontal edges: flat sides with a step, slopes and noise, so that the decisions select
        // the strong filter, the weak one and none, with the extremes of the range of the samples
        var random = new Random(bitDepth + 5000);
        var maxValue = (1 << bitDepth) - 1;
        const int Stride = 24;
        var strongCount = 0;
        var filteredCount = 0;
        for (var round = 0; round < 20_000; round++)
        {
            var vertical = random.Next(2) is 0;
            var (filterP, filterQ) = (random.Next(4) > 0, random.Next(4) > 0);
            var beta = random.Next(65) << (bitDepth - 8);
            var tC = random.Next(25) << (bitDepth - 8);
            var origin = (Stride * 8) + 10;
            var noise = random.Next(4) switch
            {
                0 => 1,
                1 => 3 << (bitDepth - 8),
                2 => 12 << (bitDepth - 8),
                _ => maxValue,
            };
            var sideP = random.Next(3) is 0 ? random.Next(2) * maxValue : random.Next(maxValue + 1);
            var sideQ = random.Next(4) is 0 ? random.Next(maxValue + 1) : sideP + random.Next(-(8 << (bitDepth - 8)), (8 << (bitDepth - 8)) + 1);
            var slope = random.Next(-2, 3) << (bitDepth - 8);
            var samples = new ushort[Stride * 16];
            for (var i = 0; i < samples.Length; i++)
            {
                var distance = vertical ? (i % Stride) - 10 : (i / Stride) - 8;
                samples[i] = (ushort)Math.Clamp((distance < 0 ? sideP : sideQ) + (slope * distance) + random.Next(noise), 0, maxValue);
            }

            var expected = (ushort[])samples.Clone();
            var actual = (ushort[])samples.Clone();
            var expectedStrong = HevcDeblockingFilter.FilterLumaSegmentByLine(expected, origin, vertical, Stride, beta, tC, filterP, filterQ, maxValue);
            var actualStrong = HevcDeblockingFilter.FilterLumaSegment(actual, origin, vertical, Stride, beta, tC, filterP, filterQ, maxValue);
            Assert.Equal(expectedStrong, actualStrong);
            Assert.Equal(expected, actual);
            strongCount += actualStrong ? 1 : 0;
            filteredCount += samples.AsSpan().SequenceEqual(actual) ? 0 : 1;

            // The 2 lines of an edge of both chroma planes
            var (tCCb, tCCr) = (random.Next(25) << (bitDepth - 8), random.Next(25) << (bitDepth - 8));
            var cr = (ushort[])samples.Clone();
            Array.Reverse(cr);
            var (expectedCb, expectedCr) = ((ushort[])samples.Clone(), (ushort[])cr.Clone());
            var (actualCb, actualCr) = ((ushort[])samples.Clone(), (ushort[])cr.Clone());
            HevcDeblockingFilter.FilterChromaLines(expectedCb, origin, vertical, Stride, 2, tCCb, filterP, filterQ, maxValue);
            HevcDeblockingFilter.FilterChromaLines(expectedCr, origin, vertical, Stride, 2, tCCr, filterP, filterQ, maxValue);
            HevcDeblockingFilter.FilterChromaSegments(actualCb, actualCr, origin, vertical, Stride, tCCb, tCCr, filterP, filterQ, maxValue);
            Assert.Equal(expectedCb, actualCb);
            Assert.Equal(expectedCr, actualCr);
        }

        Assert.True(strongCount > 1000);
        Assert.True(filteredCount - strongCount > 1000);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcInterPredictionMatchesTheScalarReferences(int bitDepth)
    {
        // Every fractional position of the luma and chroma filters, the block sizes of the prediction units, blocks inside
        // the reference picture and blocks that reach outside it, then the weighted sample prediction processes
        var random = new Random(bitDepth);
        var max = (1 << bitDepth) - 1;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(HevcInterPredictionMatchesTheScalarReferences));
        using var reference = Av1Plane.Create(scope, 96, 80, 16);
        for (var y = 0; y < reference.Height; y++)
        {
            for (var x = 0; x < reference.Width; x++)
            {
                reference.Samples[(y * reference.Stride) + x] = (ushort)(random.Next(4) is 0 ? (random.Next(2) is 0 ? 0 : max) : random.Next(max + 1));
            }
        }

        var intermediate = new short[71 * 64];
        var window = new ushort[71 * 71];
        foreach (var luma in new[] { true, false })
        {
            foreach (var (width, height) in new[] { (4, 4), (8, 8), (16, 16), (32, 32), (64, 64), (12, 16), (4, 8), (24, 32), (48, 64), (16, 4), (2, 4), (6, 8), (64, 16) })
            {
                for (var round = 0; round < 6; round++)
                {
                    var xInt = random.Next(-8, 96 - width + 8);
                    var yInt = random.Next(-8, 80 - height + 8);
                    for (var frac = 0; frac < (luma ? 16 : 64); frac++)
                    {
                        var xFrac = luma ? frac & 3 : frac & 7;
                        var yFrac = luma ? frac >> 2 : frac >> 3;
                        var expected = new short[width * height];
                        var actual = new short[width * height];
                        HevcInterPredictor.PredictScalar(reference, xInt, yInt, xFrac, yFrac, width, height, luma, bitDepth, expected, intermediate, window);
                        HevcInterPredictor.Predict(reference, xInt, yInt, xFrac, yFrac, width, height, luma, bitDepth, actual, intermediate, window);
                        Assert.Equal(expected, actual);
                    }

                    // The weighted sample prediction of two predictions
                    var prediction0 = new short[width * height];
                    var prediction1 = new short[width * height];
                    HevcInterPredictor.Predict(reference, xInt, yInt, 1, 2, width, height, luma, bitDepth, prediction0, intermediate, window);
                    HevcInterPredictor.Predict(reference, yInt + 3, xInt + 2, 3, 1, width, height, luma, bitDepth, prediction1, intermediate, window);
                    var stride = width + 5;
                    var weight0 = random.Next(-128, 128);
                    var weight1 = random.Next(-128, 128);
                    var offset0 = random.Next(-(1 << (bitDepth - 1)), 1 << (bitDepth - 1));
                    var offset1 = random.Next(-(1 << (bitDepth - 1)), 1 << (bitDepth - 1));
                    var log2Wd = random.Next(0, 8) + (14 - bitDepth);
                    for (var kind = 0; kind < 4; kind++)
                    {
                        var expectedSamples = new ushort[stride * height];
                        var actualSamples = new ushort[stride * height];
                        foreach (var (samples, useVectors) in new[] { (expectedSamples, false), (actualSamples, true) })
                        {
                            switch (kind)
                            {
                                case 0:
                                    HevcInterPredictor.WeightDefault(prediction0, samples, stride, width, height, bitDepth, useVectors);
                                    break;
                                case 1:
                                    HevcInterPredictor.WeightDefault(prediction0, prediction1, samples, stride, width, height, bitDepth, useVectors);
                                    break;
                                case 2:
                                    HevcInterPredictor.WeightExplicit(prediction0, samples, stride, width, height, bitDepth, weight0, offset0, log2Wd, useVectors);
                                    break;
                                default:
                                    HevcInterPredictor.WeightExplicit(prediction0, prediction1, samples, stride, width, height, bitDepth, weight0, weight1, offset0, offset1, log2Wd, useVectors);
                                    break;
                            }
                        }

                        Assert.Equal(expectedSamples, actualSamples);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcDeblockingLumaLinesMatchTheScalarReference(int bitDepth)
    {
        // Both orientations and both filters, with every combination of the decisions, random values of tC and samples
        // that are smooth (most lines filtered), noisy (some lines left as they are) or at the extremes of the range
        var random = new Random(bitDepth);
        var maxValue = (1 << bitDepth) - 1;
        const int Stride = 24;
        for (var round = 0; round < 4000; round++)
        {
            var expected = new ushort[Stride * 16];
            var level = random.Next(maxValue + 1);
            for (var i = 0; i < expected.Length; i++)
            {
                expected[i] = (round % 3) switch
                {
                    0 => (ushort)Math.Clamp(level + random.Next(-6, 7), 0, maxValue),
                    1 => (ushort)random.Next(maxValue + 1),
                    _ => (ushort)(random.Next(2) is 0 ? 0 : maxValue),
                };
            }

            var actual = (ushort[])expected.Clone();
            var vertical = random.Next(2) is 0;
            var origin = vertical ? (6 * Stride) + 8 : (8 * Stride) + 6;
            var dE = random.Next(1, 3);
            var dEp = random.Next(2) is 0;
            var dEq = random.Next(2) is 0;
            var tC = random.Next(0, 25) << (bitDepth - 8);
            var filterP = random.Next(4) is not 0;
            var filterQ = random.Next(4) is not 0;
            HevcDeblockingFilter.FilterLumaLinesScalar(expected, origin, vertical, Stride, dE, dEp, dEq, tC, filterP, filterQ, maxValue);
            HevcDeblockingFilter.FilterLumaLines(actual, origin, vertical, Stride, dE, dEp, dEq, tC, filterP, filterQ, maxValue);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(16)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcSampleAdaptiveOffsetRowsMatchTheScalarReferences(int bitDepth)
    {
        // Runs of every length around the vector size, with random, flat (equal neighbours) and extreme samples, and offsets of
        // the whole range of SaoOffsetVal (31 << ( bitDepth - 10 ) at most)
        var random = new Random(bitDepth);
        var maxValue = (1 << bitDepth) - 1;
        var maxOffset = 31 << Math.Max(0, bitDepth - 10);
        for (var round = 0; round < 2000; round++)
        {
            var length = random.Next(1, 70);
            var samples = new ushort[length];
            var neighbours0 = new ushort[length];
            var neighbours1 = new ushort[length];
            foreach (var values in new[] { samples, neighbours0, neighbours1 })
            {
                for (var i = 0; i < length; i++)
                {
                    values[i] = (round % 3) switch
                    {
                        0 => (ushort)random.Next(maxValue + 1),
                        1 => (ushort)((maxValue / 2) + random.Next(-1, 2)),
                        _ => (ushort)(random.Next(2) * maxValue),
                    };
                }
            }

            int[] offsets = [random.Next(-maxOffset, maxOffset + 1), random.Next(-maxOffset, maxOffset + 1), round % 4 is 0 ? 0 : random.Next(-maxOffset, maxOffset + 1), random.Next(-maxOffset, maxOffset + 1), random.Next(-maxOffset, maxOffset + 1)];
            var expected = new ushort[length];
            var actual = new ushort[length];
            HevcSampleAdaptiveOffset.EdgeOffsetRowScalar(samples, neighbours0, neighbours1, expected, offsets, maxValue);
            HevcSampleAdaptiveOffset.EdgeOffsetRow(samples, neighbours0, neighbours1, actual, offsets, maxValue);
            Assert.Equal(expected, actual);

            offsets[0] = 0;
            var saoLeftClass = random.Next(32);
            HevcSampleAdaptiveOffset.BandOffsetRowScalar(samples, expected, bitDepth - 5, saoLeftClass, offsets, maxValue);
            HevcSampleAdaptiveOffset.BandOffsetRow(samples, actual, bitDepth - 5, saoLeftClass, offsets, maxValue);
            Assert.Equal(expected, actual);

            // The coding tree blocks of the band offset are modified in place
            var inPlace = (ushort[])samples.Clone();
            HevcSampleAdaptiveOffset.BandOffsetRow(inPlace, inPlace, bitDepth - 5, saoLeftClass, offsets, maxValue);
            Assert.Equal(expected, inPlace);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(16)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void HevcSampleAdaptiveOffsetStatisticsMatchTheScalarReference(int bitDepth)
    {
        // Blocks of every size of a coding tree block of the luma and chroma planes, at the corners, on the edges and inside
        // pictures of every size, with random, flat (equal neighbours) and extreme samples
        var random = new Random(bitDepth);
        var maxValue = (1 << bitDepth) - 1;
        for (var round = 0; round < 600; round++)
        {
            var size = (round % 3) switch
            {
                0 => 64,
                1 => 32,
                _ => 16,
            };
            var pictureWidth = random.Next(1, (3 * size) + 1);
            var pictureHeight = random.Next(1, (3 * size) + 1);
            var stride = pictureWidth + random.Next(0, 9);
            var originalStride = pictureWidth + random.Next(0, 9);
            var samples = new ushort[stride * pictureHeight];
            var original = new ushort[originalStride * pictureHeight];
            var level = random.Next(maxValue + 1);
            foreach (var values in new[] { samples, original })
            {
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = (round % 4) switch
                    {
                        0 => (ushort)random.Next(maxValue + 1),
                        1 => (ushort)Math.Clamp(level + random.Next(-1, 2), 0, maxValue),
                        2 => (ushort)(random.Next(2) * maxValue),
                        _ => (ushort)Math.Clamp(level + random.Next(-40, 41), 0, maxValue),
                    };
                }
            }

            var xCtb = random.Next((pictureWidth + size - 1) / size) * size;
            var yCtb = random.Next((pictureHeight + size - 1) / size) * size;
            var width = Math.Min(size, pictureWidth - xCtb);
            var height = Math.Min(size, pictureHeight - yCtb);
            var expectedCounts = new long[48];
            var expectedSums = new long[48];
            var actualCounts = new long[48];
            var actualSums = new long[48];
            HevcSliceCoder.CollectSaoStatisticsScalar(samples, stride, original, originalStride, xCtb, yCtb, width, height, pictureWidth, pictureHeight, bitDepth, expectedCounts, expectedSums);
            HevcSliceCoder.CollectSaoStatistics(samples, stride, original, originalStride, xCtb, yCtb, width, height, pictureWidth, pictureHeight, bitDepth, actualCounts, actualSums);
            Assert.Equal(expectedCounts, actualCounts);
            Assert.Equal(expectedSums, actualSums);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLoopFilterMatchesTheScalarReference()
    {
        // Frames of 4x4 blocks of a random level each, with small or large variations inside them: the edges between the blocks
        // take every branch of the filters (not filtered, high edge variance, flat), at every level and sharpness
        var random = new Random(6386);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        for (var round = 0; round < 200; round++)
        {
            var width = random.Next(1, 72);
            var height = random.Next(1, 72);
            var mbWidth = (width + 15) >> 4;
            var mbHeight = (height + 15) >> 4;
            using var expected = Vp8Planes.Create(scope, width, height);
            using var actual = Vp8Planes.Create(scope, width, height);
            var noise = (round % 4) switch
            {
                0 => 1,
                1 => 3,
                2 => 8,
                _ => 40,
            };
            foreach (var (plane, stride) in new[] { (0, expected.YStride), (1, expected.UVStride), (2, expected.UVStride) })
            {
                var samples = plane switch
                {
                    0 => expected.Y,
                    1 => expected.U,
                    _ => expected.V,
                };
                var blocksPerRow = (stride >> 2) + 1;
                var blockLevels = new int[(((samples.Length / stride) >> 2) + 1) * blocksPerRow];
                for (var i = 0; i < blockLevels.Length; i++)
                {
                    blockLevels[i] = random.Next(256);
                }

                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = (byte)Math.Clamp(blockLevels[(((i / stride) >> 2) * blocksPerRow) + ((i % stride) >> 2)] + random.Next(-noise, noise + 1), 0, 255);
                }
            }

            expected.Y.CopyTo(actual.Y);
            expected.U.CopyTo(actual.U);
            expected.V.CopyTo(actual.V);
            var filterInfo = new byte[mbWidth * mbHeight];
            for (var i = 0; i < filterInfo.Length; i++)
            {
                filterInfo[i] = (byte)(random.Next(64) | (random.Next(2) << 7));
            }

            var sharpness = random.Next(8);
            Vp8LoopFilter.ApplyScalar(expected, filterInfo, mbWidth, mbHeight, simple: false, sharpness);
            Vp8LoopFilter.Apply(actual, filterInfo, mbWidth, mbHeight, simple: false, sharpness);
            Assert.True(expected.Y.SequenceEqual(actual.Y), $"Luma of a {width}x{height} frame, round {round}.");
            Assert.True(expected.U.SequenceEqual(actual.U), $"Cb of a {width}x{height} frame, round {round}.");
            Assert.True(expected.V.SequenceEqual(actual.V), $"Cr of a {width}x{height} frame, round {round}.");
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPIntraPredictionMatchesTheScalarReference()
    {
        // The ten sub-block modes on random, extreme and nearly flat edges (every clamp of TrueMotion, every rounding of the
        // averages), with random padding after the 13 edge pixels
        var random = new Random(6387);
        for (var round = 0; round < 3000; round++)
        {
            var edge = new byte[Vp8Reconstruction.SubBlockEdgeLength];
            random.NextBytes(edge);
            for (var i = 0; i < 13; i++)
            {
                edge[i] = (round % 4) switch
                {
                    0 => edge[i],
                    1 => (byte)(random.Next(2) * 255),
                    2 => (byte)(128 + random.Next(-2, 3)),
                    _ => (byte)random.Next(250, 256),
                };
            }

            for (var mode = 0; mode < 10; mode++)
            {
                var expected = new byte[16];
                var actual = new byte[16];
                Vp8Reconstruction.PredictSubBlockScalar(edge, mode, expected);
                Vp8Reconstruction.PredictSubBlock(edge, mode, actual);
                Assert.True(expected.AsSpan().SequenceEqual(actual), $"Sub-block mode {mode}, round {round}.");
            }
        }

        // The whole-block modes (16x16 luma and 8x8 chroma) at every frame position (missing edges), on random and extreme
        // planes
        for (var round = 0; round < 400; round++)
        {
            foreach (var size in new[] { 16, 8 })
            {
                const int Stride = 3 * 16;
                var expected = new byte[Stride * 3 * 16];
                random.NextBytes(expected);
                if (round % 2 == 1)
                {
                    for (var i = 0; i < expected.Length; i++)
                    {
                        expected[i] = (byte)(random.Next(2) * 255);
                    }
                }

                var actual = (byte[])expected.Clone();
                var mbX = random.Next(3);
                var mbY = random.Next(3);
                var offset = (mbY * size * Stride) + (mbX * size);
                for (var mode = 0; mode < 4; mode++)
                {
                    Vp8Reconstruction.PredictBlockScalar(expected, Stride, offset, size, mbX, mbY, mode);
                    Vp8Reconstruction.PredictBlock(actual, Stride, offset, size, mbX, mbY, mode);
                    Assert.True(expected.AsSpan().SequenceEqual(actual), $"Mode {mode} of a {size}x{size} block at ({mbX}, {mbY}), round {round}.");
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPMacroblockReconstructionMatchesTheScalarReference()
    {
        // Macroblocks of every luma mode (sub-block modes included) and chroma mode, with blocks without coefficient, with a
        // DC only and with AC coefficients: the vector paths (whole-block prediction written with the DC residuals, sub-block
        // prediction written with its residual) give the scalar predictions followed by the scalar inverse transforms, at the
        // frame edges too, with every clamp
        var random = new Random(6387);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var expected = Vp8Planes.Create(scope, 48, 48);
        using var actual = Vp8Planes.Create(scope, 48, 48);
        var coefficients = new short[25 * 16];
        var subModes = new byte[16];
        var edge = new byte[Vp8Reconstruction.SubBlockEdgeLength];
        var prediction = new byte[16];
        var aboveRight = new byte[4];
        for (var round = 0; round < 1500; round++)
        {
            for (var plane = 0; plane < 3; plane++)
            {
                var samples = plane switch
                {
                    0 => expected.Y,
                    1 => expected.U,
                    _ => expected.V,
                };
                random.NextBytes(samples);
                if (round % 3 == 1)
                {
                    for (var i = 0; i < samples.Length; i++)
                    {
                        samples[i] = (byte)(random.Next(2) * 255);
                    }
                }
            }

            expected.Y.CopyTo(actual.Y);
            expected.U.CopyTo(actual.U);
            expected.V.CopyTo(actual.V);
            Array.Clear(coefficients);
            var blocksWithCoefficients = 0u;
            var blocksWithAc = 0u;
            var acBlocks = round % 5 < 2 ? 0 : 3; // no AC coefficient at all in 2 rounds of 5
            for (var block = 0; block < 24; block++)
            {
                var kind = random.Next(3 + acBlocks);
                if (kind == 0)
                    continue;

                coefficients[block * 16] = (short)(round % 4 == 2 ? random.Next(-32768, 32768) : random.Next(-2100, 2100));
                blocksWithCoefficients |= 1u << block;
                if (kind >= 3)
                {
                    for (var i = 1; i < 16; i++)
                    {
                        coefficients[(block * 16) + i] = (short)(random.Next(2) == 0 ? 0 : random.Next(-600, 600));
                    }

                    blocksWithAc |= 1u << block;
                }
            }

            var mbX = random.Next(3);
            var mbY = random.Next(3);
            var yMode = random.Next(5);
            var uvMode = random.Next(4);
            for (var i = 0; i < 16; i++)
            {
                subModes[i] = (byte)random.Next(10);
            }

            // Both paths of the sub-block modes when the luma coefficients are small
            var lumaFitsInt16 = random.Next(4) != 0 && Array.TrueForAll(coefficients[..256], coefficient => Math.Abs((int)coefficient) < Vp8Transforms.Int16CoefficientLimit);
            Vp8Reconstruction.ReconstructMacroblock(actual, mbX, mbY, 3, yMode, subModes, uvMode, coefficients, blocksWithCoefficients, blocksWithAc, lumaOrigin: 0, lumaFitsInt16);
            var yStride = expected.YStride;
            var lumaOffset = (mbY * 16 * yStride) + (mbX * 16);
            if (yMode == Vp8Tables.BPred)
            {
                Vp8Reconstruction.GetMacroblockAboveRight(expected.Y, yStride, mbX, mbY, 3, aboveRight);
                for (var block = 0; block < 16; block++)
                {
                    var offset = lumaOffset + ((block >> 2) * 4 * yStride) + ((block & 3) * 4);
                    Vp8Reconstruction.GetSubBlockEdge(expected.Y, yStride, offset, (mbX * 16) + ((block & 3) * 4), (mbY * 16) + ((block >> 2) * 4), (block & 3) == 3 ? aboveRight : default, edge);
                    Vp8Reconstruction.PredictSubBlockScalar(edge, subModes[block], prediction);
                    for (var row = 0; row < 4; row++)
                    {
                        prediction.AsSpan(row * 4, 4).CopyTo(expected.Y[(offset + (row * yStride))..]);
                    }

                    AddResidual(block, expected.Y[offset..], yStride);
                }
            }
            else
            {
                Vp8Reconstruction.PredictBlockScalar(expected.Y, yStride, lumaOffset, 16, mbX, mbY, yMode);
                for (var block = 0; block < 16; block++)
                {
                    AddResidual(block, expected.Y[(lumaOffset + ((block >> 2) * 4 * yStride) + ((block & 3) * 4))..], yStride);
                }
            }

            for (var plane = 0; plane < 2; plane++)
            {
                var samples = plane == 0 ? expected.U : expected.V;
                var chromaOffset = (mbY * 8 * expected.UVStride) + (mbX * 8);
                Vp8Reconstruction.PredictBlockScalar(samples, expected.UVStride, chromaOffset, 8, mbX, mbY, uvMode);
                for (var block = 0; block < 4; block++)
                {
                    AddResidual(16 + (plane * 4) + block, samples[(chromaOffset + ((block >> 1) * 4 * expected.UVStride) + ((block & 1) * 4))..], expected.UVStride);
                }
            }

            Assert.True(expected.Y.SequenceEqual(actual.Y), $"Luma mode {yMode} at ({mbX}, {mbY}), round {round}.");
            Assert.True(expected.U.SequenceEqual(actual.U), $"Cb mode {uvMode} at ({mbX}, {mbY}), round {round}.");
            Assert.True(expected.V.SequenceEqual(actual.V), $"Cr mode {uvMode} at ({mbX}, {mbY}), round {round}.");

            void AddResidual(int block, Span<byte> destination, int stride)
            {
                if ((blocksWithAc & (1u << block)) != 0)
                {
                    Vp8Transforms.InverseDctAddFullScalar(coefficients.AsSpan(block * 16, 16), destination, stride);
                }
                else if ((blocksWithCoefficients & (1u << block)) != 0)
                {
                    AddDc(coefficients[block * 16], destination, stride);
                }
            }
        }

        // The inverse DCT of a block whose only coefficient is the DC, added with clamping
        static void AddDc(short dc, Span<byte> destination, int stride)
        {
            for (var y = 0; y < 4; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    destination[(y * stride) + x] = (byte)Math.Clamp(destination[(y * stride) + x] + ((dc + 4) >> 3), 0, 255);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLosslessTransformsMatchTheScalarReferences()
    {
        // Every predictor mode (14 and 15 included) on tiles of every size, with random, extreme and nearly flat pixels so that
        // the clamps and the select ties are taken; color transforms with every sign; widths around the vector size
        var random = new Random(4051);
        for (var round = 0; round < 1500; round++)
        {
            var width = round < 100 ? 1 + (round % 50) : random.Next(1, 140);
            var height = random.Next(1, 6);
            var sizeBits = random.Next(2, 6);
            var pixels = new uint[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                pixels[i] = (round % 4) switch
                {
                    0 => (uint)random.Next() ^ ((uint)random.Next() << 16),
                    1 => random.Next(2) == 0 ? 0u : 0xFFFFFFFFu,
                    2 => 0x80808080u + (uint)random.Next(-2, 3),
                    _ => (uint)(random.Next(0x100) * 0x01010101) ^ (uint)random.Next(0, 4),
                };
            }

            var tilesWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
            var tilesHeight = (height + (1 << sizeBits) - 1) >> sizeBits;
            var tiles = new uint[tilesWidth * tilesHeight];
            for (var i = 0; i < tiles.Length; i++)
            {
                tiles[i] = (uint)random.Next() ^ ((uint)random.Next() << 16);
            }

            var expected = pixels.ToArray();
            var actual = pixels.ToArray();
            Vp8LTransforms.InversePredictorScalar(expected, width, height, sizeBits, tiles, tilesWidth);
            Vp8LTransforms.InversePredictor(actual, width, height, sizeBits, tiles, tilesWidth);
            Assert.Equal(expected, actual);

            expected = pixels.ToArray();
            actual = pixels.ToArray();
            Vp8LTransforms.InverseColorTransformScalar(expected, width, height, sizeBits, tiles, tilesWidth);
            Vp8LTransforms.InverseColorTransform(actual, width, height, sizeBits, tiles, tilesWidth);
            Assert.Equal(expected, actual);

            expected = pixels.ToArray();
            actual = pixels.ToArray();
            Vp8LTransforms.AddGreenScalar(expected);
            Vp8LTransforms.AddGreen(actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLosslessColorIndexingMatchesTheScalarReference()
    {
        // Every bundling, with widths that leave every number of pixels in the last packed pixel of a row, below and above the
        // number of packed pixels that takes the table of groups
        var random = new Random(605);
        var palette = new uint[256];
        for (var widthBits = 0; widthBits <= 3; widthBits++)
        {
            for (var width = 1; width <= 67; width++)
            {
                foreach (var height in (ReadOnlySpan<int>)[1, 3, (Vp8LTransforms.ColorIndexingTableThreshold / width) + 8, 2000 / width * 8])
                {
                    FillRandom(palette);
                    var packedWidth = (width + (1 << widthBits) - 1) >> widthBits;
                    var expected = new uint[(width * height) + 3];
                    FillRandom(expected);
                    var actual = expected.ToArray();
                    Vp8LTransforms.InverseColorIndexingScalar(expected.AsSpan(0, width * height), packedWidth, width, height, widthBits, palette);
                    Vp8LTransforms.InverseColorIndexing(actual.AsSpan(0, width * height), packedWidth, width, height, widthBits, palette);
                    Assert.True(expected.AsSpan().SequenceEqual(actual), $"{widthBits} width bits, {width} x {height}.");
                }
            }
        }

        void FillRandom(uint[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (uint)random.NextInt64(1L << 32);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLosslessColorCacheUpdatesMatchAddingEveryPixel()
    {
        // Backward references (overlapping or not) and spans of pixels, with values that hash to few entries (runs of the
        // same values, as in alpha planes) or to many, at lengths around the groups of 4 and 16 pixels
        var random = new Random(4057);
        for (var round = 0; round < 3000; round++)
        {
            var cacheBits = 1 + (round % 4);
            var palette = new uint[1 + random.Next(round % 3 == 0 ? 3 : 64)];
            for (var i = 0; i < palette.Length; i++)
            {
                palette[i] = random.Next(4) == 0 ? (uint)random.Next(256) << 8 : (uint)random.Next() ^ ((uint)random.Next() << 16);
            }

            var pixels = new uint[random.Next(1, 120)];
            for (var i = 0; i < pixels.Length; i++)
            {
                pixels[i] = palette[random.Next(palette.Length)];
            }

            var initial = new uint[1 << cacheBits];
            for (var i = 0; i < initial.Length; i++)
            {
                initial[i] = (uint)random.Next();
            }

            // A copy of length pixels at distance, after the first pixels
            var position = random.Next(1, pixels.Length + 1);
            var distance = random.Next(1, position + 1);
            var length = random.Next(0, pixels.Length - position + 1);
            for (var i = 0; i < length; i++)
            {
                pixels[position + i] = pixels[position + i - distance];
            }

            var expected = initial.ToArray();
            foreach (var argb in pixels.AsSpan(position, length))
            {
                expected[Vp8LDecoder.ColorCacheHash(argb, cacheBits)] = argb;
            }

            var actual = initial.ToArray();
            Vp8LDecoder.InsertCopyIntoCache(pixels.AsSpan(position, length), distance, actual, cacheBits);
            Assert.Equal(expected, actual);

            if (cacheBits == 1)
            {
                expected = initial.ToArray();
                foreach (var argb in pixels)
                {
                    expected[Vp8LDecoder.ColorCacheHash(argb, cacheBits)] = argb;
                }

                actual = initial.ToArray();
                Vp8LDecoder.InsertIntoTwoEntryCache(pixels, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPAlphaAndOutputKernelsMatchTheScalarReferences()
    {
        // Alpha filtering and unfiltering (every filter, the first row and column, clamps of the gradient), the green
        // extraction and the ARGB to RGBA and RGB rows, at lengths around the vector sizes
        var random = new Random(4053);
        for (var round = 0; round < 600; round++)
        {
            var width = round < 40 ? 1 + round : random.Next(1, 100);
            var height = random.Next(1, 8);
            var values = new byte[width * height];
            random.NextBytes(values);
            if (round % 3 == 1)
            {
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = (byte)(random.Next(2) * 255);
                }
            }

            for (var filter = 0; filter < 4; filter++)
            {
                var expected = values.ToArray();
                var actual = values.ToArray();
                WebPAlphaDecoder.UnfilterScalar(expected, width, height, filter);
                WebPAlphaDecoder.Unfilter(actual, width, height, filter);
                Assert.Equal(expected, actual);

                var expectedFiltered = new byte[width];
                var actualFiltered = new byte[width];
                for (var y = 0; y < height; y++)
                {
                    var x0 = random.Next(0, width);
                    var x1 = random.Next(x0 + 1, width + 1);
                    WebPAlphaEncoder.FilterRowScalar(values, width, y, x0, x1, filter, expectedFiltered);
                    WebPAlphaEncoder.FilterRow(values, width, y, x0, x1, filter, actualFiltered);
                    Assert.Equal(expectedFiltered.AsSpan(0, x1 - x0).ToArray(), actualFiltered.AsSpan(0, x1 - x0).ToArray());
                }
            }

            var pixels = new uint[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                pixels[i] = (uint)random.Next() ^ ((uint)random.Next() << 16);
            }

            var green = new byte[pixels.Length];
            WebPAlphaDecoder.ExtractGreen(pixels, green);
            Assert.Equal(pixels.Select(pixel => (byte)(pixel >> 8)).ToArray(), green);
            foreach (var opaque in new[] { false, true })
            {
                var expectedRgba = new byte[pixels.Length * 4];
                var actualRgba = new byte[pixels.Length * 4];
                WebPDecoder.ArgbToRgbaScalar(pixels, expectedRgba, opaque);
                WebPDecoder.ArgbToRgba(pixels, actualRgba, opaque);
                Assert.Equal(expectedRgba, actualRgba);
            }

            var expectedRgb = new byte[pixels.Length * 3];
            var actualRgb = new byte[pixels.Length * 3];
            WebPDecoder.ArgbToRgbScalar(pixels, expectedRgb);
            WebPDecoder.ArgbToRgb(pixels, actualRgb);
            Assert.Equal(expectedRgb, actualRgb);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLosslessPredictionCostsMatchTheScalarReferences()
    {
        // Every predictor mode on images of every small width (first row and column, the last column whose top-right pixel
        // is the first one of the row) and on 64x64 tiles, with random, extreme and nearly flat pixels (clamps, select ties)
        var random = new Random(4052);
        for (var round = 0; round < 300; round++)
        {
            var width = round < 70 ? 1 + round : random.Next(1, 150);
            var height = random.Next(1, round < 70 ? 6 : 70);
            var pixels = new uint[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                pixels[i] = (round % 4) switch
                {
                    0 => (uint)random.Next() ^ ((uint)random.Next() << 16),
                    1 => random.Next(2) == 0 ? 0u : 0xFFFFFFFFu,
                    2 => 0x80808080u + (uint)random.Next(-2, 3),
                    _ => (uint)(random.Next(0x100) * 0x01010101) ^ (uint)random.Next(0, 4),
                };
            }

            var expected = new uint[width];
            var actual = new uint[width];
            for (var mode = 0; mode < 16; mode++)
            {
                for (var y = 0; y < height; y++)
                {
                    var x0 = random.Next(0, width);
                    var x1 = random.Next(x0 + 1, width + 1);
                    Vp8LEncoder.PredictionResidualsScalar(pixels, width, y, x0, x1, mode, expected);
                    Vp8LEncoder.PredictionResiduals(pixels, width, y, x0, x1, mode, actual);
                    Assert.Equal(expected.AsSpan(0, x1 - x0).ToArray(), actual.AsSpan(0, x1 - x0).ToArray());
                }

                if (mode < 14)
                {
                    var tilesX = (width + 63) >> 6;
                    var tilesY = (height + 63) >> 6;
                    var histogram = new int[4 * 256];
                    for (var ty = 0; ty < tilesY; ty++)
                    {
                        for (var tx = 0; tx < tilesX; tx++)
                        {
                            Assert.Equal(Vp8LEncoder.TileCostScalar(pixels, width, height, tx, ty, 6, mode, default), Vp8LEncoder.TileCost(pixels, width, height, tx, ty, 6, mode, default));
                            Assert.Equal(Vp8LEncoder.TileCostScalar(pixels, width, height, tx, ty, 6, mode, histogram), Vp8LEncoder.TileCost(pixels, width, height, tx, ty, 6, mode, histogram));
                        }
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLosslessAlphabetEstimatesMatchTheScalarReference()
    {
        // The output depends on the last bit of the estimates: they must be equal, not close
        var random = new Random(91);
        foreach (var size in (ReadOnlySpan<int>)[1, 3, 40, 63, 64, 65, 256, 280, 296, 1304])
        {
            for (var round = 0; round < 40; round++)
            {
                var first = CreateCounts(size, round);
                var second = CreateCounts(size, random.Next(40));
                var merged = first.Zip(second, (a, b) => a + b).ToArray();
                Assert.Equal(EstimateReference(first), Vp8LEncoder.EstimateAlphabetBits(first));

                var firstMasks = new ulong[Vp8LEncoder.GetMaskLength(size)];
                var secondMasks = new ulong[firstMasks.Length];
                var total = Vp8LEncoder.MeasureAlphabet(first, firstMasks) + Vp8LEncoder.MeasureAlphabet(second, secondMasks);
                Assert.Equal(merged.Sum(count => (long)count), total);

                var expected = EstimateReference(merged);
                Assert.Equal(expected, Vp8LEncoder.EstimateMeasuredAlphabetBits(first, second, firstMasks, secondMasks, total, double.PositiveInfinity));
                Assert.Equal(expected, Vp8LEncoder.EstimateMeasuredAlphabetBits(first, second, firstMasks, secondMasks, total, expected + 1));

                // Above the limit: a value between the limit and the estimate
                var limit = expected / 2;
                var limited = Vp8LEncoder.EstimateMeasuredAlphabetBits(first, second, firstMasks, secondMasks, total, limit);
                Assert.InRange(limited, limit, expected);
            }
        }

        uint[] CreateCounts(int size, int round)
        {
            var counts = new uint[size];
            for (var i = 0; i < size; i++)
            {
                // Empty, one or two symbols, sparse, dense, and counts above the table of logarithms
                counts[i] = (round % 5) switch
                {
                    0 => 0,
                    1 => i == round % size || i == round * 7 % size ? (uint)round : 0,
                    2 => random.Next(20) == 0 ? (uint)random.Next(1, 50) : 0,
                    3 => (uint)random.Next(4),
                    _ => random.Next(3) == 0 ? (uint)random.Next(1, 20_000) : 0,
                };
            }

            return counts;
        }

        static double EstimateReference(uint[] counts)
        {
            var total = counts.Sum(count => (long)count);
            var used = counts.Count(count => count != 0);
            var last = Array.FindLastIndex(counts, count => count != 0);
            if (used <= 1)
                return used == 0 || last < 2 ? 4 : 11;

            if (used == 2 && last < 256)
                return 19 + total;

            var gaps = counts.Where((count, i) => count == 0 && (i == 0 || counts[i - 1] != 0)).Count();
            var bits = 40.0 + (3.0 * used) + (7.0 * gaps);
            foreach (var count in counts)
            {
                if (count != 0)
                {
                    bits += Math.Max(count * (Math.Log2(total) - Math.Log2(count)), count);
                }
            }

            return bits;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void WebPLosslessRelaxedLengthsMatchTheScalarReference()
    {
        var random = new Random(17);
        for (var round = 0; round < 2000; round++)
        {
            // A ring of 64 entries: the lengths often wrap around its end
            var position = random.Next(200);
            var from = random.Next(3, 33);
            var to = random.Next(from, 34);
            var code = random.Next(1, 1 << 20);
            var start = random.NextDouble() * 20;
            var costs = Enumerable.Range(0, 34).Select(_ => random.Next(8) / 2f).ToArray();
            var expectedRing = Enumerable.Range(0, 64).Select(_ => random.Next(3) == 0 ? double.PositiveInfinity : random.Next(4) == 0 ? start + 1 : random.NextDouble() * 25).ToArray();
            var expectedArrivals = Enumerable.Range(0, 240).Select(i => (uint)i).ToArray();
            var ring = expectedRing.ToArray();
            var arrivals = expectedArrivals.ToArray();
            for (var length = from; length < to; length++)
            {
                if (start + costs[length] < expectedRing[(position + length) % 64])
                {
                    expectedRing[(position + length) % 64] = start + costs[length];
                    expectedArrivals[position + length] = ((uint)(length - 1) << 20) | (uint)(code - 1);
                }
            }

            Vp8LEncoder.RelaxLengths(ring, arrivals, position, from, to, start, costs, code);
            Assert.Equal(expectedRing, ring);
            Assert.Equal(expectedArrivals, arrivals);
        }
    }

    /// <summary>Sets the alpha of every pixel to the maximum; returns <see langword="false"/> for a format without alpha.</summary>
    private static bool MakeOpaque(PixelFormat format, byte[] bytes)
    {
        if (!PixelFormats.HasAlpha(format))
            return false;

        var size = PixelFormats.GetBytesPerPixel(format);
        var alphaBytes = PixelFormats.GetBitsPerComponent(format) / 8;
        for (var i = 0; i < bytes.Length; i += size)
        {
            bytes.AsSpan(i + size - alphaBytes, alphaBytes).Fill(0xFF);
        }

        return true;
    }

    private static Image ImportBytes(PixelFormat format, byte[] bytes, int width, int height) => format switch
    {
        PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(bytes, width, height),
        PixelFormat.Bgra32 => Image.ImportPixelBytes<Bgra32>(bytes, width, height),
        PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(bytes, width, height),
        PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(bytes, width, height),
        PixelFormat.Rgba64 => Image.ImportPixelBytes<Rgba64>(bytes, width, height),
        PixelFormat.Gray16 => Image.ImportPixelBytes<Gray16>(bytes, width, height),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorLookupTablesMatchTheScalarReference()
    {
        // 8-bit and 16-bit entries, simplex and multilinear interpolation, one to four inputs and one to four outputs: the
        // corners, the faces and the inside of the cells, and values outside [0, 1]
        var random = new Random(20261114);
        for (var inputs = 1; inputs <= 4; inputs++)
        {
            for (var outputs = 1; outputs <= 4; outputs++)
            {
                foreach (var bytesPerEntry in new[] { 1, 2 })
                {
                    foreach (var multilinear in new[] { false, true })
                    {
                        var grid = new int[inputs];
                        var entries = outputs;
                        for (var i = 0; i < inputs; i++)
                        {
                            grid[i] = random.Next(2, 6);
                            entries *= grid[i];
                        }

                        var data = new byte[entries * bytesPerEntry];
                        random.NextBytes(data);
                        var stage = new IccClutStage(data, grid, outputs, bytesPerEntry, multilinear);
                        var expected = new double[IccPipeline.MaxChannels];
                        var actual = new double[IccPipeline.MaxChannels];
                        for (var color = 0; color < 300; color++)
                        {
                            for (var i = 0; i < inputs; i++)
                            {
                                expected[i] = random.Next(5) switch
                                {
                                    0 => random.Next(grid[i]) / (double)(grid[i] - 1),
                                    1 => random.Next(3) - 1,
                                    _ => random.NextDouble(),
                                };
                            }

                            expected.CopyTo(actual, 0);
                            stage.ApplyScalar(expected);
                            stage.Apply(actual);
                            Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Select(BitConverter.DoubleToInt64Bits));
                        }
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorLookupTableBatchesMatchTheColorByColorConversion()
    {
        // A batch of colors stored by component gets, bit for bit, the values of Apply for each color, whether the entries
        // are read in place or decoded (a multilinear table of 4 inputs and 3 outputs interpolates a whole batch at once):
        // every batch size, the corners, the faces and the inside of the cells, and values outside [0, 1]
        var random = new Random(20261209);
        for (var inputs = 3; inputs <= 4; inputs++)
        {
            for (var outputs = 1; outputs <= 4; outputs++)
            {
                foreach (var bytesPerEntry in new[] { 1, 2 })
                {
                    foreach (var decoded in new[] { false, true })
                    {
                        var grid = new int[inputs];
                        var entries = outputs;
                        for (var i = 0; i < inputs; i++)
                        {
                            grid[i] = random.Next(2, 10);
                            entries *= grid[i];
                        }

                        var data = new byte[entries * bytesPerEntry];
                        random.NextBytes(data);
                        var stage = new IccClutStage(data, grid, outputs, bytesPerEntry, multilinear: true);
                        var scope = new AllocationScope(new ImageResourceLimits());
                        if (decoded)
                        {
                            stage.Reserve(int.MaxValue, scope);
                            Assert.True(scope.LiveBytes > 0);
                        }

                        AssertBatches(stage, random, channel => random.Next(5) switch
                        {
                            0 when channel < inputs => random.Next(grid[channel]) / (double)(grid[channel] - 1),
                            1 => random.Next(3) - 1,
                            2 => double.NaN,
                            _ => random.NextDouble(),
                        });
                        stage.Release();
                        Assert.Equal(0, scope.LiveBytes);
                    }
                }
            }
        }

        // The conversions of the test profiles, through tables read in place and decoded
        (Metadata.IccProfile Source, Metadata.IccProfile Destination)[] pairs =
        [
            (IccTestProfiles.CmykLabLut16(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.CmykLabLutAToB(), IccTestProfiles.CmykLabLut16()),
            (IccTestProfiles.CmykToRgbDeviceLinkLutAToB(), null!),
            (IccTestProfiles.RgbLabLut8(), Metadata.IccProfile.Srgb),
            (Metadata.IccProfile.Cgats001CompatibleCmyk, Metadata.IccProfile.Srgb),
        ];

        foreach (var (source, destination) in pairs)
        {
            var unbound = destination is null
                ? IccPipeline.Create([source], Metadata.IccRenderingIntent.Perceptual, blackPointCompensation: false, GamutMapping.Clip)
                : IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: true);
            var scope = new AllocationScope(new ImageResourceLimits());
            var bound = unbound.BindLookupTables(scope);
            bound.ReserveLookupTables(int.MaxValue);
            Assert.True(scope.LiveBytes > 0);
            foreach (var pipeline in new[] { unbound, bound })
            {
                var stage = new PipelineStage(pipeline);
                AssertBatches(stage, random, _ => random.Next(4) switch
                {
                    0 => 0,
                    1 => 1,
                    2 => random.Next(256) / 255.0,
                    _ => random.NextDouble(),
                });
            }

            bound.ReleaseLookupTables();
            Assert.Equal(0, scope.LiveBytes);
        }

        static void AssertBatches(IccStage stage, Random random, Func<int, double> nextValue)
        {
            var components = new double[IccPipeline.MaxChannels * IccPipeline.BatchSize];
            var expected = new double[IccPipeline.MaxChannels * IccPipeline.BatchSize];
            var values = new double[IccPipeline.MaxChannels];
            foreach (var count in new[] { 1, 2, 3, 5, 17, 31, 63, IccPipeline.BatchSize })
            {
                for (var repeat = 0; repeat < 4; repeat++)
                {
                    // The colors beyond count must not change
                    for (var i = 0; i < components.Length; i++)
                    {
                        components[i] = nextValue(i / IccPipeline.BatchSize);
                    }

                    components.CopyTo(expected, 0);
                    for (var color = 0; color < count; color++)
                    {
                        for (var channel = 0; channel < IccPipeline.MaxChannels; channel++)
                        {
                            values[channel] = expected[(channel * IccPipeline.BatchSize) + color];
                        }

                        stage.Apply(values);
                        for (var channel = 0; channel < IccPipeline.MaxChannels; channel++)
                        {
                            expected[(channel * IccPipeline.BatchSize) + color] = values[channel];
                        }
                    }

                    stage.ApplyBatch(components, count);
                    Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), components.Select(BitConverter.DoubleToInt64Bits));
                }
            }
        }
    }

    /// <summary>The stages of a pipeline as one stage: <see cref="IccPipeline.Apply"/> for each color, and <see cref="IccPipeline.ApplyBatch"/>.</summary>
    private sealed class PipelineStage(IccPipeline pipeline) : IccStage
    {
        public override void Apply(Span<double> values) => pipeline.Apply(values);

        public override void ApplyBatch(Span<double> components, int count) => pipeline.ApplyBatch(components, count, 0, pipeline.StageCount);
    }

    [Fact]
    public void ColorConversionInputTablesMatchTheScalarReferenceExhaustively()
    {
        // The first stage of an 8-bit conversion is read from 256-entry tables: every sample value of every channel, with
        // and without copied alpha and in both channel orders, gives exactly the samples of the stage-by-stage reference
        var displayP3 = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        (Metadata.IccProfile Source, Metadata.IccProfile Destination)[] pairs =
        [
            (Metadata.IccProfile.Srgb, displayP3),
            (displayP3, Metadata.IccProfile.Srgb),
            (IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Curve(0, 4096, 16384, 36864, 65535)), Metadata.IccProfile.Srgb),
            (IccTestProfiles.Gray(IccTestProfiles.Gamma(563)), Metadata.IccProfile.SrgbGray),
            (IccTestProfiles.GrayPaper(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.RgbLabLut8(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.RgbLabLutAToB(), IccTestProfiles.RgbXyzLut16()),
            (IccTestProfiles.CmykLabLut16(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.CmykLabLutAToB(), IccTestProfiles.CmykLabLut16()),
        ];

        foreach (var (source, destination) in pairs)
        {
            foreach (var compensation in new[] { false, true })
            {
                var pipeline = IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.RelativeColorimetric, compensation);
                Assert.NotNull(pipeline.ByteInputTables);
                var sourceChannels = pipeline.SourceChannelCount;
                var destinationChannels = pipeline.DestinationChannelCount;
                foreach (var (extra, reverse) in new[] { (0, false), (1, false), (1, true) })
                {
                    if (reverse && (sourceChannels != 3 || destinationChannels != 3))
                        continue;

                    // Each channel takes every value while the others follow a different sequence
                    var samples = new byte[256 * sourceChannels * (sourceChannels + extra)];
                    var position = 0;
                    for (var channel = 0; channel < sourceChannels; channel++)
                    {
                        for (var value = 0; value < 256; value++)
                        {
                            for (var other = 0; other < sourceChannels + extra; other++)
                            {
                                samples[position++] = other == channel ? (byte)value : (byte)((value * (37 + (60 * other))) + (91 * channel));
                            }
                        }
                    }

                    var colors = samples.Length / (sourceChannels + extra);
                    var expected = new byte[colors * (destinationChannels + extra)];
                    var actual = new byte[expected.Length];
                    ColorConversionKernels.ConvertScalar<byte, IccByteSample>(pipeline, samples, expected, sourceChannels + extra, destinationChannels + extra, reverse);
                    ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, samples, actual, sourceChannels + extra, destinationChannels + extra, reverse);
                    Assert.Equal(expected, actual);
                }
            }
        }

        // Identical profiles have no stage and no table: the samples are copied
        Assert.Null(IccPipeline.Create(displayP3, displayP3, Metadata.IccRenderingIntent.Perceptual, blackPointCompensation: true).ByteInputTables);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DecodedLookupTablesMatchTheScalarReference()
    {
        // Once enough colors are converted, the entries of a lookup table are divided once, and a CMYK table interpolates
        // all its vertices (vertices of weight zero included): the samples of the stage-by-stage reference, at every precision
        (Metadata.IccProfile Source, Metadata.IccProfile Destination)[] pairs =
        [
            (IccTestProfiles.CmykLabLut16(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.CmykLabLutAToB(), IccTestProfiles.CmykLabLut16()),
            (IccTestProfiles.RgbLabLut8(), Metadata.IccProfile.Srgb),
            (Metadata.IccProfile.Cgats001CompatibleCmyk, Metadata.IccProfile.Srgb),
        ];

        var random = new Random(1115);
        foreach (var (source, destination) in pairs)
        {
            var pipeline = IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: true);
            var scope = new AllocationScope(new ImageResourceLimits());
            pipeline = pipeline.BindLookupTables(scope);
            pipeline.ReserveLookupTables(int.MaxValue);
            Assert.True(scope.LiveBytes > 0);
            var sourceChannels = pipeline.SourceChannelCount;
            var destinationChannels = pipeline.DestinationChannelCount;
            const int Colors = 4000;

            // Samples on the faces of the cells (0, the maximum, and a quarter of the range) and anywhere else
            var bytes = new byte[Colors * sourceChannels];
            var words = new ushort[bytes.Length];
            var floats = new float[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                var kind = random.Next(4);
                bytes[i] = kind switch { 0 => 0, 1 => 255, 2 => 64, _ => (byte)random.Next(256) };
                words[i] = kind switch { 0 => 0, 1 => 65535, 2 => 16384, _ => (ushort)random.Next(65536) };
                floats[i] = kind switch { 0 => 0, 1 => 1, 2 => 0.25f, _ => random.NextSingle() };
            }

            AssertConversion<byte, IccByteSample>(pipeline, bytes, sourceChannels, destinationChannels);
            AssertConversion<ushort, IccUInt16Sample>(pipeline, words, sourceChannels, destinationChannels);
            AssertConversion<float, IccSingleSample>(pipeline, floats, sourceChannels, destinationChannels);
            pipeline.ReleaseLookupTables();
            Assert.Equal(0, scope.LiveBytes);
        }

        static void AssertConversion<T, TSample>(IccPipeline pipeline, T[] samples, int sourceChannels, int destinationChannels)
            where T : unmanaged
            where TSample : struct, IIccSample<T>
        {
            var count = samples.Length / sourceChannels;
            var expected = new T[count * destinationChannels];
            var actual = new T[expected.Length];
            ColorConversionKernels.ConvertScalar<T, TSample>(pipeline, samples, expected, sourceChannels, destinationChannels);
            ColorConversionKernels.Convert<T, TSample>(pipeline, samples, actual, sourceChannels, destinationChannels);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void DecodedLookupTablesAreChargedToTheBoundScope()
    {
        // The decoded entries of a lookup table are charged to the scope of the pipeline bound to it, until it is released;
        // the pipeline it was bound from (which may be shared) is unchanged, and a pipeline that is not bound, or whose scope
        // refuses the charge (once: it is not asked again), reads the entries in place with the same results
        var source = IccTestProfiles.CmykLabLut16();
        var samples = new byte[4000 * 4];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(i * 37);
        }

        var unbound = IccPipeline.Create(source, Metadata.IccProfile.Srgb, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: true);
        var expected = new byte[4000 * 3];
        ColorConversionKernels.ConvertScalar<byte, IccByteSample>(unbound, samples, expected, 4, 3);
        var actual = new byte[expected.Length];
        ColorConversionKernels.Convert<byte, IccByteSample>(unbound, samples, actual, 4, 3);
        Assert.Equal(expected, actual);

        var scope = new AllocationScope(new ImageResourceLimits());
        var otherScope = new AllocationScope(new ImageResourceLimits());
        var bound = unbound.BindLookupTables(scope);
        var otherBound = unbound.BindLookupTables(otherScope);
        Assert.NotSame(unbound, bound);
        actual.AsSpan().Clear();
        ColorConversionKernels.Convert<byte, IccByteSample>(bound, samples, actual, 4, 3);
        Assert.Equal(expected, actual);
        Assert.True(scope.LiveBytes > 0);
        Assert.Equal(scope.LiveBytes, scope.GetLiveBytes(AllocationKind.Temporary));
        Assert.Equal(0, otherScope.LiveBytes);
        actual.AsSpan().Clear();
        ColorConversionKernels.Convert<byte, IccByteSample>(otherBound, samples, actual, 4, 3);
        Assert.Equal(expected, actual);
        Assert.Equal(scope.LiveBytes, otherScope.LiveBytes);
        bound.ReleaseLookupTables();
        Assert.Equal(0, scope.LiveBytes);
        Assert.True(otherScope.LiveBytes > 0);
        otherBound.ReleaseLookupTables();
        Assert.Equal(0, otherScope.LiveBytes);
        unbound.ReleaseLookupTables();
        actual.AsSpan().Clear();
        ColorConversionKernels.Convert<byte, IccByteSample>(unbound, samples, actual, 4, 3);
        Assert.Equal(expected, actual);

        var smallScope = new AllocationScope(new ImageResourceLimits { MaxLiveAllocationBytes = 64 });
        var refused = unbound.BindLookupTables(smallScope);
        actual.AsSpan().Clear();
        ColorConversionKernels.Convert<byte, IccByteSample>(refused, samples, actual, 4, 3);
        ColorConversionKernels.Convert<byte, IccByteSample>(refused, samples, actual, 4, 3);
        Assert.Equal(expected, actual);
        Assert.Equal(0, smallScope.LiveBytes);
        Assert.Equal(1, smallScope.GetDiagnostics().RejectedRequests);
        refused.ReleaseLookupTables();
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorConversionCacheMatchesTheScalarReference()
    {
        // The 8-bit conversions that interpolate a lookup table remember the colors of a call: rows of repeated colors (runs,
        // a few alternating colors, colors that share cache slots) give the samples of the stage-by-stage reference
        (Metadata.IccProfile Source, Metadata.IccProfile Destination)[] pairs =
        [
            (IccTestProfiles.RgbLabLut8(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.RgbLabLutAToB(), IccTestProfiles.RgbXyzLut16()),
            (IccTestProfiles.CmykLabLut16(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.CmykLabLutAToB(), IccTestProfiles.CmykLabLut16()),
            (Metadata.IccProfile.Cgats001CompatibleCmyk, Metadata.IccProfile.SrgbGray),
        ];

        var random = new Random(4242);
        foreach (var (source, destination) in pairs)
        {
            var pipeline = IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
            Assert.True(pipeline.HasLookupTable);
            var sourceChannels = pipeline.SourceChannelCount;
            var destinationChannels = pipeline.DestinationChannelCount;
            foreach (var (extra, reverse) in new[] { (0, false), (1, false), (1, true) })
            {
                if (reverse && (sourceChannels != 3 || destinationChannels != 3))
                    continue;

                var palette = new byte[600][];
                for (var i = 0; i < palette.Length; i++)
                {
                    palette[i] = new byte[sourceChannels + extra];
                    random.NextBytes(palette[i]);
                }

                var colors = 3000;
                var samples = new byte[colors * (sourceChannels + extra)];
                for (var i = 0; i < colors; i++)
                {
                    // Runs of one color, then a few alternating colors, then many colors (more than the cache holds)
                    var color = i < 1000 ? palette[i / 50] : i < 2000 ? palette[600 - 1 - (i % 3)] : palette[random.Next(palette.Length)];
                    color.CopyTo(samples, i * (sourceChannels + extra));
                }

                var expected = new byte[colors * (destinationChannels + extra)];
                var actual = new byte[expected.Length];
                ColorConversionKernels.ConvertScalar<byte, IccByteSample>(pipeline, samples, expected, sourceChannels + extra, destinationChannels + extra, reverse);
                ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, samples, actual, sourceChannels + extra, destinationChannels + extra, reverse);
                Assert.Equal(expected, actual);

                // In place, when the strides are equal
                if (sourceChannels == destinationChannels)
                {
                    ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, samples, samples, sourceChannels + extra, destinationChannels + extra, reverse);
                    Assert.Equal(expected, samples);
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorConversionOutputTablesMatchTheScalarReference()
    {
        // The 8-bit samples of the last stage (one inverse tone curve per destination channel) come from threshold tables
        // once a pipeline has converted enough colors: parametric, gamma and sampled inverse curves, gray destinations,
        // with and without a lookup table, give the samples of the stage-by-stage reference. A decreasing curve has no
        // table; identity curves and the output curves of a lookup table are evaluated
        var displayP3 = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        (Metadata.IccProfile Source, Metadata.IccProfile Destination, bool? HasTables)[] pairs =
        [
            (Metadata.IccProfile.Srgb, displayP3, true),
            (displayP3, Metadata.IccProfile.Srgb, true),
            (BuiltInIccProfiles.LinearSrgb, Metadata.IccProfile.Srgb, true),
            (Metadata.IccProfile.Srgb, IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Gamma(563)), true),
            (Metadata.IccProfile.Srgb, IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Curve(0, 4096, 16384, 36864, 65535)), true),
            (Metadata.IccProfile.Srgb, IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Parametric(4, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045, 0.005, 0.005), IccTestProfiles.Parametric(1, 1.8, 1.1, -0.1), IccTestProfiles.Parametric(2, 2.2, 0.9, 0.1, 0.05)), true),
            (Metadata.IccProfile.Srgb, IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Curve(65535, 30000, 0)), false),
            (Metadata.IccProfile.Srgb, Metadata.IccProfile.SrgbGray, true),
            (IccTestProfiles.GrayPaper(), IccTestProfiles.Gray(IccTestProfiles.Gamma(563)), true),
            (IccTestProfiles.RgbLabLut8(), Metadata.IccProfile.Srgb, true),
            (IccTestProfiles.CmykLabLut16(), displayP3, true),
            (Metadata.IccProfile.Srgb, BuiltInIccProfiles.LinearSrgb, null),
            (Metadata.IccProfile.Srgb, IccTestProfiles.RgbXyzLut16(), null),
            (Metadata.IccProfile.Srgb, IccTestProfiles.CmykLabLut16(), null),
        ];

        var random = new Random(31415);
        foreach (var (source, destination, hasTables) in pairs)
        {
            var pipeline = IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
            var curves = pipeline.OutputCurves;
            Assert.Equal(hasTables is not null, curves is not null);
            Assert.NotNull(pipeline.ByteInputTables);

            // The tables are built once the colors of the calls reach the threshold
            Assert.Null(pipeline.GetByteOutputTables(IccPipeline.ByteOutputTablesThreshold - 1));
            var tables = pipeline.GetByteOutputTables(1);
            Assert.Equal(hasTables is true, tables is not null);
            Assert.Same(tables, pipeline.GetByteOutputTables(1));
            if (ReferenceEquals(destination, Metadata.IccProfile.Srgb))
            {
                // The conversions to the built-in sRGB profile share their tables
                var other = IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.Perceptual, blackPointCompensation: false);
                Assert.Same(tables, other.GetByteOutputTables(IccPipeline.ByteOutputTablesThreshold));
            }

            for (var channel = 0; tables is not null && channel < tables.Length; channel++)
            {
                var curve = curves![channel];
                foreach (var value in GetQuantizationInputs(tables[channel]))
                {
                    Assert.Equal(IccByteSample.Store(curve.Evaluate(value)), tables[channel].Quantize(value));
                }
            }

            var sourceChannels = pipeline.SourceChannelCount;
            var destinationChannels = pipeline.DestinationChannelCount;
            foreach (var (extra, reverse) in new[] { (0, false), (1, false), (1, true) })
            {
                if (reverse && (sourceChannels != 3 || destinationChannels != 3))
                    continue;

                // Each channel takes every value, then random colors
                var stride = sourceChannels + extra;
                var colors = (256 * sourceChannels) + 20_000;
                var samples = new byte[colors * stride];
                random.NextBytes(samples);
                for (var channel = 0; channel < sourceChannels; channel++)
                {
                    for (var value = 0; value < 256; value++)
                    {
                        samples[(((channel * 256) + value) * stride) + channel] = (byte)value;
                    }
                }

                var expected = new byte[colors * (destinationChannels + extra)];
                var actual = new byte[expected.Length];
                ColorConversionKernels.ConvertScalar<byte, IccByteSample>(pipeline, samples, expected, stride, destinationChannels + extra, reverse);
                ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, samples, actual, stride, destinationChannels + extra, reverse);
                Assert.Equal(expected, actual);

                // In place, when the strides are equal
                if (sourceChannels == destinationChannels)
                {
                    ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, samples, samples, stride, stride, reverse);
                    Assert.Equal(expected, samples);
                }
            }
        }
    }

    private static IEnumerable<IccPipeline> GetBatchTestPipelines()
    {
        var displayP3 = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        (Metadata.IccProfile Source, Metadata.IccProfile Destination)[] pairs =
        [
            (Metadata.IccProfile.Srgb, displayP3),
            (displayP3, Metadata.IccProfile.Srgb),
            (BuiltInIccProfiles.LinearSrgb, Metadata.IccProfile.Srgb),
            (Metadata.IccProfile.Srgb, BuiltInIccProfiles.LinearSrgb),
            (IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Curve(0, 4096, 16384, 36864, 65535)), Metadata.IccProfile.Srgb),
            (Metadata.IccProfile.Srgb, IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Parametric(4, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045, 0.005, 0.005), IccTestProfiles.Parametric(1, 1.8, 1.1, -0.1), IccTestProfiles.Parametric(2, 2.2, 0.9, 0.1, 0.05))),
            (Metadata.IccProfile.Srgb, IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.Curve(65535, 30000, 0))),
            (Metadata.IccProfile.Srgb, Metadata.IccProfile.SrgbGray),
            (IccTestProfiles.Gray(IccTestProfiles.Gamma(563)), Metadata.IccProfile.SrgbGray),
            (IccTestProfiles.GrayPaper(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.RgbLabLut8(), Metadata.IccProfile.Srgb),
            (IccTestProfiles.RgbLabLutAToB(), IccTestProfiles.RgbXyzLut16()),
            (IccTestProfiles.CmykLabLut16(), displayP3),
            (Metadata.IccProfile.Srgb, IccTestProfiles.CmykLabLut16()),
        ];

        foreach (var (source, destination) in pairs)
        {
            yield return IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
            yield return IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.Perceptual, blackPointCompensation: true);
            yield return IccPipeline.Create(source, destination, Metadata.IccRenderingIntent.AbsoluteColorimetric, blackPointCompensation: false);
        }

        // CICP sources (a decoding stage first, tone mapping) and destinations (an encoding stage last)
        yield return IccPipeline.Create(new CicpColorSpace(9, CicpTransfer.Srgb, IsGray: false), Metadata.IccProfile.Srgb, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
        yield return IccPipeline.Create(new CicpColorSpace(1, CicpTransfer.Linear, IsGray: true), Metadata.IccProfile.SrgbGray, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: true);
        var pq = new CicpColorSpace(9, CicpTransfer.Pq, IsGray: false);
        yield return IccPipeline.Create(pq, displayP3, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false, new HdrToneMapStage(pq, HdrToneMappingOperator.Bt2390, 1000, 203));
        yield return IccPipeline.Create(displayP3, new CicpColorSpace(9, CicpTransfer.Srgb, IsGray: false), Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorConversionBatchesMatchTheScalarReference()
    {
        // Colors are converted 64 at a time stored by component: 8-bit, 16-bit (with and without the input tables) and
        // floating-point samples, for whole batches and partial ones, with copied samples, in both channel orders and in
        // place, give the samples of the stage-by-stage reference
        var random = new Random(2718);
        var scope = new AllocationScope(new ImageResourceLimits());
        foreach (var pipeline in GetBatchTestPipelines())
        {
            var sourceChannels = pipeline.SourceChannelCount;
            var destinationChannels = pipeline.DestinationChannelCount;
            using var tables = IccUInt16InputTables.Create(pipeline, IccUInt16InputTables.Threshold, scope);
            Assert.Equal(pipeline.HasInputCurves, tables is not null);
            foreach (var colors in new[] { 1, 63, 64, 65, 200 })
            {
                foreach (var (extra, reverse) in new[] { (0, false), (1, false), (1, true) })
                {
                    if (reverse && (sourceChannels != 3 || destinationChannels != 3))
                        continue;

                    var sourceStride = sourceChannels + extra;
                    var destinationStride = destinationChannels + extra;
                    var bytes = new byte[colors * sourceStride];
                    random.NextBytes(bytes);
                    var words = new ushort[bytes.Length];
                    var floats = new float[bytes.Length];
                    for (var i = 0; i < words.Length; i++)
                    {
                        words[i] = (ushort)random.Next(65536);
                        floats[i] = (i % 7) switch
                        {
                            0 => float.NaN,
                            1 => -0.25f,
                            2 => 1.5f,
                            _ => random.NextSingle(),
                        };
                    }

                    // Edge samples
                    bytes[0] = 0;
                    bytes[^1] = byte.MaxValue;
                    words[0] = 0;
                    words[^1] = ushort.MaxValue;

                    AssertBatches<byte, IccByteSample>(pipeline, bytes, sourceStride, destinationStride, reverse, uint16Tables: null);
                    AssertBatches<ushort, IccUInt16Sample>(pipeline, words, sourceStride, destinationStride, reverse, uint16Tables: null);
                    AssertBatches<ushort, IccUInt16Sample>(pipeline, words, sourceStride, destinationStride, reverse, tables);
                    AssertBatches<float, IccSingleSample>(pipeline, floats, sourceStride, destinationStride, reverse, uint16Tables: null);
                }
            }
        }

        Assert.Equal(0, scope.LiveBytes);

        static void AssertBatches<T, TSample>(IccPipeline pipeline, T[] samples, int sourceStride, int destinationStride, bool reverse, IccUInt16InputTables? uint16Tables)
            where T : unmanaged
            where TSample : struct, IIccSample<T>
        {
            var colors = samples.Length / sourceStride;
            var expected = new T[colors * destinationStride];
            var actual = new T[expected.Length];
            ColorConversionKernels.ConvertScalar<T, TSample>(pipeline, samples, expected, sourceStride, destinationStride, reverse);
            ColorConversionKernels.Convert<T, TSample>(pipeline, samples, actual, sourceStride, destinationStride, reverse, uint16Tables);
            Assert.Equal(expected, actual);

            // In place: with equal strides, and with a destination stride smaller than the source one (the decoders that
            // drop the black channel of CMYK samples convert in place)
            if (sourceStride >= destinationStride)
            {
                var copy = (T[])samples.Clone();
                ColorConversionKernels.Convert<T, TSample>(pipeline, copy, copy.AsSpan(0, expected.Length), sourceStride, destinationStride, reverse, uint16Tables);
                Assert.Equal(expected, copy.AsSpan(0, expected.Length).ToArray());
            }
        }
    }

    [Fact]
    public void ColorConversionUInt16InputTablesMatchTheScalarReferenceExhaustively()
    {
        // The first stage of a 16-bit conversion is read from 65,536-entry tables: every sample value of every channel gives
        // exactly the samples of the stage-by-stage reference; channels of the same curve share their table
        var scope = new AllocationScope(new ImageResourceLimits());
        foreach (var pipeline in GetBatchTestPipelines())
        {
            using (var small = IccUInt16InputTables.Create(pipeline, IccUInt16InputTables.Threshold - 1, scope))
            {
                Assert.Null(small);
            }

            using var tables = IccUInt16InputTables.Create(pipeline, IccUInt16InputTables.Threshold, scope);
            if (tables is null)
                continue;

            var sourceChannels = pipeline.SourceChannelCount;
            var destinationChannels = pipeline.DestinationChannelCount;
            for (var channel = 0; channel < sourceChannels; channel++)
            {
                var table = tables.GetTable(channel);
                for (var sample = 0; sample <= ushort.MaxValue; sample++)
                {
                    Assert.Equal(pipeline.EvaluateInputCurve(channel, IccUInt16Sample.Load((ushort)sample)), table[sample]);
                }
            }

            // Each channel takes every value while the others follow a different sequence
            var samples = new ushort[65536 * sourceChannels * sourceChannels];
            var position = 0;
            for (var channel = 0; channel < sourceChannels; channel++)
            {
                for (var value = 0; value < 65536; value++)
                {
                    for (var other = 0; other < sourceChannels; other++)
                    {
                        samples[position++] = other == channel ? (ushort)value : (ushort)((value * (37 + (60 * other))) + (91 * channel));
                    }
                }
            }

            var expected = new ushort[(samples.Length / sourceChannels) * destinationChannels];
            var actual = new ushort[expected.Length];
            ColorConversionKernels.ConvertScalar<ushort, IccUInt16Sample>(pipeline, samples, expected, sourceChannels, destinationChannels);
            ColorConversionKernels.Convert<ushort, IccUInt16Sample>(pipeline, samples, actual, sourceChannels, destinationChannels, uint16Tables: tables);
            Assert.Equal(expected, actual);
        }

        Assert.Equal(0, scope.LiveBytes);

        // sRGB has one curve for its three channels: one table
        var srgb = IccPipeline.Create(Metadata.IccProfile.Srgb, BuiltInIccProfiles.LinearSrgb, Metadata.IccRenderingIntent.RelativeColorimetric, blackPointCompensation: false);
        Assert.True(srgb.HaveSameInputCurve(0, 2));
        using (IccUInt16InputTables.Create(srgb, IccUInt16InputTables.Threshold, scope))
        {
            Assert.Equal(scope.GetChargedSize(65536 * sizeof(double)), scope.LiveBytes);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorProfileConversionOfLargeUInt16ImagesMatchesTheScalarReference()
    {
        // From IccUInt16InputTables.Threshold colors, ConvertColorProfile reads the first stage of 16-bit pixels from tables
        // rented for the conversion: the pixels are those of the stage-by-stage reference, alpha included
        const int Width = 400;
        const int Height = 400;
        var bytes = new byte[Width * Height * 8];
        new Random(5772).NextBytes(bytes);
        var displayP3 = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        var pipeline = IccColorTransform.Create(Metadata.IccProfile.Srgb, displayP3).Pipeline;
        var expected = new ushort[bytes.Length / 2];
        ColorConversionKernels.ConvertScalar<ushort, IccUInt16Sample>(pipeline, unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(bytes.AsSpan())), expected, 4, 4);

        using var image = Image.ImportPixelBytes<Rgba64>(bytes, Width, Height);
        image.Metadata.IccProfile = Metadata.IccProfile.Srgb;
        image.ConvertColorProfile(displayP3);
        var actual = new byte[bytes.Length];
        image.Frames[0].CopyPixelBytesTo(actual);
        Assert.Equal(unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan())).ToArray(), actual);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ColorStageBatchesMatchTheStagesColorByColor()
    {
        // Every stage applied to colors stored by component gives what it gives to each color, including values outside
        // [0, 1], infinities and values that are not a number, for whole and partial vectors
        Span<double> special = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, 0, 1, -1e-300, 1e300, double.Epsilon, 0.5];
        var random = new Random(1618);
        IccStage[] stages =
        [
            new IccMatrixStage([0.4124, 0.3576, 0.1805, 0.2126, 0.7152, 0.0722, 0.0193, 0.1192, 0.9505], [0.01, -0.02, 0.03]),
            IccMatrixStage.CreateScale(1.5, 0.25, -2),
            new IccCurvesStage([IccCurve.FromGamma(2.2), IccCurve.FromTable([0, 0.2, 1]), IccCurve.Identity, IccCurve.FromGamma(0.5)]),
            new IccClipStage(3),
            new IccGrayExpandStage(0.9642, 1, 0.8249),
            new IccGrayReduceStage(1, 0.01),
            new CicpDecodeStage(CicpTransfer.Srgb, 3),
            new CicpEncodeStage(CicpTransfer.Pq, 3),
            IccLabToXyzStage.Instance,
        ];

        Span<double> components = stackalloc double[IccPipeline.MaxChannels * IccPipeline.BatchSize];
        Span<double> values = stackalloc double[IccPipeline.MaxChannels];
        foreach (var stage in stages)
        {
            foreach (var count in new[] { 1, 3, 4, 5, 63, 64 })
            {
                for (var i = 0; i < components.Length; i++)
                {
                    components[i] = random.Next(4) == 0 ? special[random.Next(special.Length)] : (random.NextDouble() * 3) - 1;
                }

                var original = components.ToArray();
                stage.ApplyBatch(components, count);
                for (var i = 0; i < IccPipeline.BatchSize; i++)
                {
                    for (var channel = 0; channel < IccPipeline.MaxChannels; channel++)
                    {
                        values[channel] = original[(channel * IccPipeline.BatchSize) + i];
                    }

                    // Colors past the count are left unchanged
                    if (i < count)
                    {
                        stage.Apply(values);
                    }

                    for (var channel = 0; channel < IccPipeline.MaxChannels; channel++)
                    {
                        Assert.Equal(BitConverter.DoubleToInt64Bits(values[channel]), BitConverter.DoubleToInt64Bits(components[(channel * IccPipeline.BatchSize) + i]));
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000HighThroughputQuadRowsMatchTheScalarReference()
    {
        var random = new Random(20261115);
        foreach (var (width, height) in new[] { (1, 1), (2, 1), (3, 2), (4, 3), (5, 5), (7, 2), (8, 4), (9, 3), (16, 16), (31, 7), (64, 64), (1024, 3), (1023, 4), (4, 1024) })
        {
            // Sign-magnitude coefficients of every size, often zero, the largest magnitude, or 1 above the lowest plane
            var samples = new int[width * height];
            for (var i = 0; i < samples.Length; i++)
            {
                var magnitude = random.Next(6) switch
                {
                    0 => 0,
                    1 => int.MaxValue,
                    2 => random.Next(4),
                    _ => random.Next() >> random.Next(31),
                };
                samples[i] = magnitude | (random.Next(2) == 0 ? int.MinValue : 0);
            }

            var quadsWide = (width + 1) / 2;
            foreach (var plane in new[] { 0, 1, 2, 5, 15, 16, 17, 29, 30 })
            {
                for (var quadY = 0; quadY < (height + 1) / 2; quadY++)
                {
                    var expectedValues = new uint[4 * quadsWide];
                    var expectedExponents = new int[4 * quadsWide];
                    var expectedPatterns = new byte[quadsWide];
                    for (var quadX = 0; quadX < quadsWide; quadX++)
                    {
                        expectedPatterns[quadX] = (byte)Jpeg2000HtBlockEncoder.ReadQuad(samples, width, height, plane, quadX, quadY, expectedValues.AsSpan(4 * quadX, 4), expectedExponents.AsSpan(4 * quadX, 4));
                    }

                    var actualValues = new uint[4 * quadsWide];
                    var actualExponents = new int[4 * quadsWide];
                    var actualPatterns = new byte[quadsWide];
                    Jpeg2000HtBlockEncoder.ReadQuadRow(samples, width, height, plane, quadY, actualValues, actualExponents, actualPatterns);
                    Assert.Equal(expectedValues, actualValues);
                    Assert.Equal(expectedExponents, actualExponents);
                    Assert.Equal(expectedPatterns, actualPatterns);
                }
            }
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(5, 3)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000WaveletTransformsMatchTheScalarReferenceBitForBit(int originX, int originY)
    {
        // The vector paths filter the two halves of a row and strips of columns; the reference filters interleaved
        // signals, one sample at a time. Sizes around the vector sizes and the width of a strip, both parities of the
        // first sample (which change at each level with an odd origin), levels with a single row or column
        const int Levels = 3;
        int[] sizes = [1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 33, 63, 64, 65, 67, 129, 200];
        var random = new Random((originX * 100) + originY);
        var resolutions = new Jpeg2000ResolutionGeometry[Levels + 1];
        foreach (var width in sizes)
        {
            foreach (var height in sizes)
            {
                for (var r = 0; r <= Levels; r++)
                {
                    var shift = Levels - r;
                    resolutions[r] = new Jpeg2000ResolutionGeometry
                    {
                        X0 = Jpeg2000TileGeometry.CeilingShift(originX, shift),
                        Y0 = Jpeg2000TileGeometry.CeilingShift(originY, shift),
                        X1 = Jpeg2000TileGeometry.CeilingShift(originX + width, shift),
                        Y1 = Jpeg2000TileGeometry.CeilingShift(originY + height, shift),
                    };
                }

                // Small samples, samples of 16 bits, and values whose sums wrap around
                var magnitude = random.Next(3) switch { 0 => 256, 1 => 1 << 16, _ => int.MaxValue };
                var samples = new int[width * height];
                var coefficients = new float[samples.Length];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = random.Next(-magnitude, magnitude);
                    coefficients[i] = NextSingle(random);
                }

                var scratchLength = (int)Jpeg2000Dwt.GetScratchLength(width, height);
                var label = $"{width}x{height}";
                CheckIntegers(samples, scratchLength, (plane, scratch) => Jpeg2000Dwt.ForwardReversibleScalar(plane, width, resolutions, scratch), (plane, scratch) => Jpeg2000Dwt.ForwardReversible(plane, width, resolutions, scratch), label);
                CheckIntegers(samples, scratchLength, (plane, scratch) => Jpeg2000Dwt.InverseReversibleScalar(plane, width, resolutions, scratch), (plane, scratch) => Jpeg2000Dwt.InverseReversible(plane, width, resolutions, scratch), label);
                CheckSingles(coefficients, scratchLength, (plane, scratch) => Jpeg2000Dwt.ForwardIrreversibleScalar(plane, width, resolutions, scratch), (plane, scratch) => Jpeg2000Dwt.ForwardIrreversible(plane, width, resolutions, scratch), label);
                CheckSingles(coefficients, scratchLength, (plane, scratch) => Jpeg2000Dwt.InverseIrreversibleScalar(plane, width, resolutions, scratch), (plane, scratch) => Jpeg2000Dwt.InverseIrreversible(plane, width, resolutions, scratch), label);
            }
        }

        static void CheckIntegers(int[] source, int scratchLength, Action<int[], int[]> reference, Action<int[], int[]> transform, string label)
        {
            var expected = (int[])source.Clone();
            var actual = (int[])source.Clone();
            reference(expected, new int[scratchLength]);
            transform(actual, new int[scratchLength]);
            Assert.True(expected.AsSpan().SequenceEqual(actual), label);
        }

        static void CheckSingles(float[] source, int scratchLength, Action<float[], float[]> reference, Action<float[], float[]> transform, string label)
        {
            var expected = (float[])source.Clone();
            var actual = (float[])source.Clone();
            reference(expected, new float[scratchLength]);
            transform(actual, new float[scratchLength]);
            Assert.True(ToBits(expected).AsSpan().SequenceEqual(ToBits(actual)), label);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000ComponentTransformsMatchTheScalarReferenceBitForBit()
    {
        var random = new Random(2000);
        int[] lengths = [0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 33, 64, 100, 257];
        foreach (var length in lengths)
        {
            for (var round = 0; round < 6; round++)
            {
                var magnitude = round switch { 0 => 256, 1 => 1 << 16, 2 => 1 << 24, _ => int.MaxValue };
                var integers = new int[3][];
                var singles = new float[3][];
                for (var component = 0; component < 3; component++)
                {
                    integers[component] = new int[length];
                    singles[component] = new float[length];
                    for (var i = 0; i < length; i++)
                    {
                        integers[component][i] = random.Next(-magnitude, magnitude);
                        singles[component][i] = NextSingle(random);
                    }
                }

                var expectedIntegers = Clone(integers);
                var actualIntegers = Clone(integers);
                Jpeg2000ColorTransform.InverseReversibleScalar(expectedIntegers[0], expectedIntegers[1], expectedIntegers[2]);
                Jpeg2000ColorTransform.InverseReversible(actualIntegers[0], actualIntegers[1], actualIntegers[2]);
                var expectedSingles = Clone(singles);
                var actualSingles = Clone(singles);
                Jpeg2000ColorTransform.InverseIrreversibleScalar(expectedSingles[0], expectedSingles[1], expectedSingles[2]);
                Jpeg2000ColorTransform.InverseIrreversible(actualSingles[0], actualSingles[1], actualSingles[2]);
                for (var component = 0; component < 3; component++)
                {
                    Assert.Equal(expectedIntegers[component], actualIntegers[component]);
                    Assert.Equal(ToBits(expectedSingles[component]), ToBits(actualSingles[component]));

                    var expectedForward = new int[length];
                    var actualForward = new int[length];
                    Jpeg2000ColorTransform.ForwardReversibleScalar(integers[0], integers[1], integers[2], component, expectedForward);
                    Jpeg2000ColorTransform.ForwardReversible(integers[0], integers[1], integers[2], component, actualForward);
                    Assert.Equal(expectedForward, actualForward);

                    var expectedForwardSingles = new float[length];
                    var actualForwardSingles = new float[length];
                    Jpeg2000ColorTransform.ForwardIrreversibleScalar(integers[0], integers[1], integers[2], component, expectedForwardSingles);
                    Jpeg2000ColorTransform.ForwardIrreversible(integers[0], integers[1], integers[2], component, actualForwardSingles);
                    Assert.Equal(ToBits(expectedForwardSingles), ToBits(actualForwardSingles));
                }

                foreach (var precision in (int[])[1, 2, 8, 12, 16])
                {
                    var expectedShift = (int[])integers[0].Clone();
                    var actualShift = (int[])integers[0].Clone();
                    Jpeg2000ColorTransform.ShiftLevelScalar(expectedShift, precision);
                    Jpeg2000ColorTransform.ShiftLevel(actualShift, precision);
                    Assert.Equal(expectedShift, actualShift);

                    // Values around the two ends of the range, ties, both zeros, and what finite coefficients never
                    // produce: infinities and values that are not numbers
                    var values = (float[])singles[0].Clone();
                    var half = 1 << (precision - 1);
                    for (var i = 0; i < length; i++)
                    {
                        values[i] = random.Next(8) switch
                        {
                            0 => random.Next(-half - 2, half + 2) + 0.5f,
                            1 => random.Next(-half - 2, half + 2),
                            2 => (float)((random.NextDouble() * 2.2 * half) - (1.1 * half)),
                            3 => ((float[])[0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MaxValue, float.MinValue, float.Epsilon])[random.Next(8)],
                            _ => values[i],
                        };
                    }

                    var expectedRounded = new int[length];
                    var actualRounded = new int[length];
                    Jpeg2000ColorTransform.ShiftLevelScalar(values, expectedRounded, precision);
                    Jpeg2000ColorTransform.ShiftLevel(values, actualRounded, precision);
                    Assert.Equal(expectedRounded, actualRounded);

                    // The decoder writes the samples over the coefficients
                    var shared = (float[])values.Clone();
                    Jpeg2000ColorTransform.ShiftLevel(shared, unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<float, int>(shared.AsSpan())), precision);
                    Assert.Equal(expectedRounded, Array.ConvertAll(shared, BitConverter.SingleToInt32Bits));
                }
            }
        }

        static T[][] Clone<T>(T[][] source) => Array.ConvertAll(source, values => (T[])values.Clone());
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000HighThroughputPredictorsMatchTheScalarReference()
    {
        var random = new Random(814);
        for (var quadsWide = 1; quadsWide <= Jpeg2000HtBlockDecoder.QuadRowLength; quadsWide += quadsWide < 40 ? 1 : 59)
        {
            var exponents = new byte[Jpeg2000HtBlockDecoder.ExponentRowLength];
            for (var i = 0; i < exponents.Length; i++)
            {
                exponents[i] = (byte)(random.Next(3) == 0 ? 0 : random.Next(34));
            }

            var expected = new byte[Jpeg2000HtBlockDecoder.QuadRowLength];
            var actual = new byte[Jpeg2000HtBlockDecoder.QuadRowLength];
            Jpeg2000HtBlockDecoder.ComputePredictorsScalar(exponents, expected, quadsWide);
            Jpeg2000HtBlockDecoder.ComputePredictors(exponents, actual, quadsWide);
            Assert.Equal(expected[..quadsWide], actual[..quadsWide]);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000CodeBlockStoresMatchTheScalarReferenceBitForBit()
    {
        // Coefficients of the block decoders (the sign in the most significant bit), small and large, both signs with a
        // zero magnitude, every shift of the region of interest and step sizes from tiny to huge
        var random = new Random(15444);
        int[] lengths = [0, 1, 3, 4, 5, 7, 8, 9, 16, 17, 64, 1024];
        int[] specials = [0, 1, 2, 3, int.MaxValue, int.MinValue, int.MinValue | 1, int.MinValue | 3, 1 << 30, int.MinValue | (1 << 30)];
        float[] steps = [0.5f, 1f, 0.0078125f, 3.3e-5f, 1.7e20f, 2.5e38f, float.Epsilon];
        foreach (var length in lengths)
        {
            foreach (var regionShift in (int[])[0, 1, 2, 5, 15, 29, 30, 31, 37])
            {
                var source = new int[length];
                for (var i = 0; i < length; i++)
                {
                    source[i] = random.Next(4) switch
                    {
                        0 => specials[random.Next(specials.Length)],
                        1 => random.Next(1 << 12) | (random.Next(2) << 31),
                        _ => random.Next(int.MinValue, int.MaxValue),
                    };
                }

                var expected = new int[length];
                var actual = new int[length];
                Jpeg2000TileDecoder.StoreReversibleScalar(source, expected, regionShift);
                Jpeg2000TileDecoder.StoreReversible(source, actual, regionShift);
                Assert.Equal(expected, actual);

                foreach (var step in steps)
                {
                    var expectedSingles = new float[length];
                    var actualSingles = new float[length];
                    Jpeg2000TileDecoder.StoreIrreversibleScalar(source, expectedSingles, regionShift, step);
                    Jpeg2000TileDecoder.StoreIrreversible(source, actualSingles, regionShift, step);
                    Assert.Equal(ToBits(expectedSingles), ToBits(actualSingles));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000EncoderQuantizationMatchesTheScalarReferenceBitForBit()
    {
        // Coefficients of every magnitude and both zeros, quotients that do not fit in 31 bits, infinities and values that
        // are not numbers; step sizes from tiny to large
        var random = new Random(15446);
        float[] specials = [0f, -0f, 1f, -1f, 0.5f, -0.5f, 2147483520f, -2147483520f, 2147483648f, -3e9f, float.MaxValue, float.MinValue, float.PositiveInfinity, float.NegativeInfinity, float.NaN, float.Epsilon, -float.Epsilon];
        float[] steps = [1f, 0.5f, 0.013f, 1.7f, 1e-30f, 1e30f, 3.3e-3f];
        foreach (var length in (int[])[0, 1, 3, 4, 5, 7, 8, 9, 16, 17, 64, 1024])
        {
            var integers = new int[length];
            var singles = new float[length];
            for (var i = 0; i < length; i++)
            {
                integers[i] = random.Next(3) == 0 ? ((int[])[0, 1, -1, int.MinValue, int.MaxValue, int.MinValue + 1])[random.Next(6)] : random.Next(int.MinValue, int.MaxValue);
                singles[i] = random.Next(4) == 0 ? specials[random.Next(specials.Length)] : NextSingle(random);
            }

            var expected = new int[length];
            var actual = new int[length];
            Jpeg2000EncoderCodec.ToSignMagnitudeScalar(integers, expected);
            Jpeg2000EncoderCodec.ToSignMagnitude(integers, actual);
            Assert.Equal(expected, actual);

            foreach (var step in steps)
            {
                Jpeg2000EncoderCodec.QuantizeScalar(singles, expected, step);
                Jpeg2000EncoderCodec.Quantize(singles, actual, step);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Jpeg2000RowPackingMatchesTheScalarReferenceBitForBit()
    {
        // Samples of 8 bits and samples whose high bits the packing drops; rows of the length of a vector and around it,
        // and rows whose last vector would write past the end of an RGB row
        var random = new Random(15445);
        foreach (var width in (int[])[0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 33, 100, 1021])
        {
            var channels = new int[4][];
            for (var k = 0; k < 4; k++)
            {
                channels[k] = new int[width];
                for (var x = 0; x < width; x++)
                {
                    channels[k][x] = random.Next(3) == 0 ? random.Next(int.MinValue, int.MaxValue) : random.Next(256);
                }
            }

            var expected = new byte[4 * width];
            var actual = new byte[4 * width];
            Jpeg2000RowWriter.PackGray8Scalar(channels[0], expected);
            Jpeg2000RowWriter.PackGray8(channels[0], actual);
            Assert.Equal(expected, actual);

            Array.Fill(expected, (byte)0x5A);
            Array.Fill(actual, (byte)0x5A);
            Jpeg2000RowWriter.PackRgb24Scalar(channels[0], channels[1], channels[2], expected.AsSpan(0, 3 * width));
            Jpeg2000RowWriter.PackRgb24(channels[0], channels[1], channels[2], actual.AsSpan(0, 3 * width));
            Assert.Equal(expected, actual);

            Jpeg2000RowWriter.PackRgba32Scalar(channels[0], channels[1], channels[2], channels[3], expected);
            Jpeg2000RowWriter.PackRgba32(channels[0], channels[1], channels[2], channels[3], actual);
            Assert.Equal(expected, actual);

            Jpeg2000RowWriter.PackRgba32Scalar(channels[0], channels[1], channels[2], default, expected);
            Jpeg2000RowWriter.PackRgba32(channels[0], channels[1], channels[2], default, actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ToneSampleRowsMatchTheScalarReferences()
    {
        var random = new Random(91);
        foreach (var format in DrawingTestSupport.IntegerPixelFormats)
        {
            var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
            var max = ToneSamples.GetLevelCount(format) - 1;
            foreach (var width in new[] { 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 31, 33, 67 })
            {
                // Stored pixels, a few of them fully transparent
                var pixels = new byte[width * bytesPerPixel];
                random.NextBytes(pixels);
                if (format is PixelFormat.Rgba32 or PixelFormat.Bgra32)
                {
                    for (var x = 0; x < width; x += 3)
                    {
                        pixels[(4 * x) + 3] = 0;
                    }
                }

                var expected = new ushort[4 * width];
                var actual = new ushort[4 * width];
                ToneSamples.ReadScalar(format, pixels, expected);
                ToneSamples.Read(format, pixels, actual);
                Assert.Equal(expected, actual);

                var expectedLuma = new ushort[width];
                var actualLuma = new ushort[width];
                ToneSamples.ComputeLumaScalar(expected, expectedLuma);
                ToneSamples.ComputeLuma(expected, actualLuma);
                Assert.Equal(expectedLuma, actualLuma);

                // The samples written by the scalar tail are at the offset of their pixel, the others are left unchanged
                Array.Clear(actualLuma);
                var lumaSamples = new ushort[4 * width];
                Array.Fill(lumaSamples, (ushort)0xA5A5);
                ToneSamples.ReadLuma(format, pixels, lumaSamples, actualLuma);
                Assert.Equal(expectedLuma, actualLuma);
                for (var x = 0; x < width; x++)
                {
                    var pixelSamples = lumaSamples.AsSpan(4 * x, 4);
                    if (!pixelSamples.SequenceEqual(expected.AsSpan(4 * x, 4)))
                    {
                        Assert.Equal([0xA5A5, 0xA5A5, 0xA5A5, 0xA5A5], pixelSamples.ToArray());
                    }
                }

                // Colors written back over the stored pixels, whose alpha is kept
                var colors = new ushort[4 * width];
                for (var i = 0; i < colors.Length; i++)
                {
                    colors[i] = (ushort)random.Next(max + 1);
                }

                var expectedPixels = pixels.ToArray();
                var actualPixels = pixels.ToArray();
                ToneSamples.WriteColorsScalar(format, colors, expectedPixels);
                ToneSamples.WriteColors(format, colors, actualPixels);
                Assert.Equal(expectedPixels, actualPixels);

                if (max == 255 && PixelFormats.HasAlpha(format))
                {
                    var expectedMarks = expected.ToArray();
                    var actualMarks = expected.ToArray();
                    ToneSamples.MarkTransparentScalar(expectedMarks, default);
                    ToneSamples.MarkTransparent(actualMarks, default);
                    Assert.Equal(expectedMarks, actualMarks);

                    var expectedLumaMarks = expectedLuma.ToArray();
                    var actualLumaMarks = expectedLuma.ToArray();
                    ToneSamples.MarkTransparentScalar(expected.ToArray(), expectedLumaMarks);
                    ToneSamples.MarkTransparent(expected.ToArray(), actualLumaMarks);
                    Assert.Equal(expectedLumaMarks, actualLumaMarks);
                    if (format is PixelFormat.Rgba32 or PixelFormat.Bgra32)
                    {
                        actualLumaMarks = expectedLuma.ToArray();
                        ToneSamples.MarkTransparent32(pixels, actualLumaMarks);
                        Assert.Equal(expectedLumaMarks, actualLumaMarks);
                    }
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ToneShiftsMatchTheScalarReferences()
    {
        var random = new Random(92);
        foreach (var width in new[] { 1, 3, 4, 5, 8, 9, 17, 64, 67 })
        {
            // A change of luma added to the three colors of 8-bit samples; the alpha is not changed
            var changes = new short[width];
            var increases = new uint[width];
            var decreases = new uint[width];
            for (var x = 0; x < width; x++)
            {
                changes[x] = (short)random.Next(-255, 256);
                increases[x] = (uint)Math.Max((int)changes[x], 0) * 0x010101u;
                decreases[x] = (uint)Math.Max(-changes[x], 0) * 0x010101u;
            }

            var samples = new ushort[4 * width];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (ushort)random.Next(256);
            }

            var expected = samples.ToArray();
            var actual = samples.ToArray();
            ToneCurveMapper.ShiftBytesScalar(expected, changes);
            ToneCurveMapper.ShiftBytes(actual, changes);
            Assert.Equal(expected, actual);

            // The same changes on stored pixels, as saturated additions and subtractions
            var pixels = new byte[4 * width];
            random.NextBytes(pixels);
            var expectedPixels = pixels.ToArray();
            var actualPixels = pixels.ToArray();
            ToneSamples.ShiftColors32Scalar(expectedPixels, increases, decreases);
            ToneSamples.ShiftColors32(actualPixels, increases, decreases);
            Assert.Equal(expectedPixels, actualPixels);
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    Assert.Equal(Math.Clamp(pixels[(4 * x) + c] + changes[x], 0, 255), expectedPixels[(4 * x) + c]);
                }

                Assert.Equal(pixels[(4 * x) + 3], expectedPixels[(4 * x) + 3]);
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ThresholdMasksMatchTheComparisonWithTheLevel()
    {
        var random = new Random(93);
        foreach (var max in new uint[] { 255, 65535 })
        {
            foreach (var level in new[] { double.NaN, double.NegativeInfinity, -0.5, -0.0, 0, 0.5, 1, 127.5, 128, max - 1.0, max - 0.5, max, max + 1.0, double.PositiveInfinity })
            {
                var luma = new ushort[37];
                for (var i = 0; i < luma.Length; i++)
                {
                    luma[i] = (ushort)random.Next((int)max + 1);
                }

                luma[0] = 0;
                luma[1] = (ushort)max;
                var mask = luma.ToArray();
                Thresholder.CompareLuma(mask, Thresholder.GetLowestLumaAbove(level, max));
                for (var i = 0; i < luma.Length; i++)
                {
                    Assert.Equal(luma[i] > level ? ushort.MaxValue : (ushort)0, mask[i]);
                }
            }
        }
    }

    public static TheoryData<PixelFormat, ThresholdMethod> AdaptiveThresholdCases()
    {
        var data = new TheoryData<PixelFormat, ThresholdMethod>();
        foreach (var format in new[] { PixelFormat.Gray8, PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Gray16, PixelFormat.Rgba64 })
        {
            foreach (var method in new[] { ThresholdMethod.Sauvola, ThresholdMethod.Mean, ThresholdMethod.Bradley })
            {
                data.Add(format, method);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AdaptiveThresholdCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void AdaptiveThresholdsMatchTheScalarReference(PixelFormat format, ThresholdMethod method)
    {
        // Random pixels, and pixels of a few levels: their uniform windows put lumas exactly at the threshold of Sauvola
        // (black ones), where the threshold computed with reciprocals leaves the comparison to the exact one. A tiny dynamic
        // range makes the reciprocal infinite.
        var random = new Random(((int)format * 10) + (int)method);
        (int Width, int Height)[] sizes = [(37, 23), (64, 5), (5, 64), (1, 9), (101, 77)];
        (int WindowSize, double K, double R)[] windows = [(3, 0.2, 0.5), (5, 0, 0.5), (15, 1, 0.25), (31, 0.5, 1), (41, 0.2, 1e-300)];
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        foreach (var (width, height) in sizes)
        {
            foreach (var fewLevels in new[] { false, true })
            {
                var bytes = new byte[width * height * bytesPerPixel];
                random.NextBytes(bytes);
                if (fewLevels)
                {
                    for (var i = 0; i < bytes.Length; i++)
                    {
                        bytes[i] = bytes[i] switch
                        {
                            < 128 => 0,
                            < 192 => 100,
                            _ => 255,
                        };
                    }
                }

                MakeOpaque(format, bytes);
                foreach (var (windowSize, k, r) in windows)
                {
                    foreach (var edgeMode in new[] { ConvolutionEdgeMode.Clamp, ConvolutionEdgeMode.Mirror, ConvolutionEdgeMode.Wrap, ConvolutionEdgeMode.Zero })
                    {
                        var options = new ThresholdOptions { Method = method, WindowSize = windowSize, EdgeMode = edgeMode, SauvolaK = k, SauvolaR = r };
                        Assert.Equal(Threshold(bytes, width, height, options, forceScalar: true), Threshold(bytes, width, height, options, forceScalar: false));
                    }
                }
            }
        }

        byte[] Threshold(byte[] source, int width, int height, ThresholdOptions options, bool forceScalar)
        {
            using var image = ImportBytes(format, source, width, height);
            Resampler.TestForceScalar = forceScalar;
            try
            {
                image.Threshold(options);
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }

            var result = new byte[source.Length];
            image.Frames[0].CopyPixelBytesTo(result);
            return result;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void OilPaintMostFrequentLevelIsTheFirstLargestCount()
    {
        var random = new Random(94);
        for (var length = 1; length <= 40; length++)
        {
            for (var round = 0; round < 20; round++)
            {
                var counts = new int[length];
                for (var i = 0; i < length; i++)
                {
                    counts[i] = random.Next(4);
                }

                var largest = counts.Max();
                Assert.Equal(Array.IndexOf(counts, largest), EffectKernels.GetMostFrequentLevel(counts));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FlattenOf16BitPixelsMatchesTheScalarFormula()
    {
        var random = new Random(95);
        var background = new Rgba64(0x1234, 0xABCD, 0xFFFF, ushort.MaxValue);
        var pixels = new Rgba64[67];
        for (var i = 0; i < pixels.Length; i++)
        {
            var alpha = random.Next(4) switch
            {
                0 => 0,
                1 => ushort.MaxValue,
                _ => random.Next(65536),
            };

            pixels[i] = new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)alpha);
        }

        var actual = pixels.ToArray();
        var done = EffectKernels.Flatten64Vector(actual, background);
        for (var i = 0; i < done; i++)
        {
            var pixel = pixels[i];
            uint a = pixel.A;
            var expected = new Rgba64(
                (ushort)PixelConverter.Flatten(pixel.R, background.R, a, ushort.MaxValue),
                (ushort)PixelConverter.Flatten(pixel.G, background.G, a, ushort.MaxValue),
                (ushort)PixelConverter.Flatten(pixel.B, background.B, a, ushort.MaxValue));
            Assert.Equal(expected, actual[i]);
        }

        Assert.Equal(pixels[done..], actual[done..]);
    }

    [Theory]
    [MemberData(nameof(DrawingTestSupport.IntegerFormats), MemberType = typeof(DrawingTestSupport))]
    public void ToneOperationsMatchTheScalarPaths(PixelFormat format)
    {
        var random = new Random(96);
        using var source = DrawingTestSupport.CreateRandom(format, 67, 23, random.Next);
        foreach (var channel in Enum.GetValues<HistogramChannel>())
        {
            var expected = RunScalar(() => source.ComputeHistogram(channel, TestContext.Current.CancellationToken));
            var actual = source.ComputeHistogram(channel, TestContext.Current.CancellationToken);
            Assert.Equal(expected.TotalCount, actual.TotalCount);
            for (var level = 0; level < ToneSamples.GetLevelCount(format); level++)
            {
                Assert.Equal(expected[level], actual[level]);
            }
        }

        var upper = format == PixelFormat.A8 ? new Rgba64(0, 0, 0, ushort.MaxValue) : new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue);
        var lower = format == PixelFormat.A8 ? default : new Rgba64(0, 0, 0, ushort.MaxValue);
        var operations = new List<(string Name, Action<Image> Apply)>
        {
            ("equalize", image => image.Equalize(cancellationToken: TestContext.Current.CancellationToken)),
            ("equalize per channel", image => image.Equalize(new HistogramEqualizationOptions { ColorMode = HistogramColorMode.PerChannel }, TestContext.Current.CancellationToken)),
            ("adaptive equalize", image => image.Equalize(new HistogramEqualizationOptions { Mode = HistogramEqualizationMode.Adaptive, TileCountX = 3, TileCountY = 2 }, TestContext.Current.CancellationToken)),
            ("adaptive equalize per channel", image => image.Equalize(new HistogramEqualizationOptions { Mode = HistogramEqualizationMode.Adaptive, ColorMode = HistogramColorMode.PerChannel, TileCountX = 3, TileCountY = 2 }, TestContext.Current.CancellationToken)),
            ("auto levels", image => image.AutoLevels(cancellationToken: TestContext.Current.CancellationToken)),
            ("auto levels per channel", image => image.AutoLevels(new AutoLevelsOptions { ColorMode = HistogramColorMode.PerChannel }, TestContext.Current.CancellationToken)),
            ("replace color", image => image.ReplaceColor(new Rgba64(0x8080, 0x8080, 0x8080, 0x8080), new Rgba64(1, 2, 3, ushort.MaxValue), 0.4, TestContext.Current.CancellationToken)),
            ("replace exact color", image => image.ReplaceColor(new Rgba64(0, 0, 0, 0), new Rgba64(0x0101, 0x0202, 0x0303, ushort.MaxValue), 0, TestContext.Current.CancellationToken)),
            ("vignette", image => image.Vignette(new Rgba64(0x2000, 0x4000, 0x6000, 0xE000), 30, 9, cancellationToken: TestContext.Current.CancellationToken)),
            ("glow", image => image.Glow(new Rgba64(0x2000, 0x4000, 0x6000, 0xE000), 25, 25, new Rectangle(-5, 3, 60, 17), TestContext.Current.CancellationToken)),
            ("repeated radial gradient", image => image.Draw(canvas => canvas.FillRectangle(new RadialGradientBrush(new PointD(20.25, 9.5), 7, 4, [new(0, new Rgba64(0, 0, 0, ushort.MaxValue)), new(1, new Rgba64(0xFFFF, 0x8000, 0, 0x8000))]) { SpreadMode = GradientSpreadMode.Reflect }, new RectangleD(0, 0, 67, 23)), TestContext.Current.CancellationToken)),
        };

        if (format is PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Rgba64)
        {
            operations.Add(("flatten", image => image.Flatten(new Rgba64(0x1234, 0xABCD, 0x7F7F, ushort.MaxValue), TestContext.Current.CancellationToken)));
        }

        foreach (var method in new[] { ThresholdMethod.Fixed, ThresholdMethod.Otsu })
        {
            operations.Add((method.ToString(), image => image.Threshold(new ThresholdOptions { Method = method, Level = 0.4, UpperColor = upper, LowerColor = lower }, TestContext.Current.CancellationToken)));
        }

        foreach (var edgeMode in Enum.GetValues<ConvolutionEdgeMode>())
        {
            operations.Add(("mean " + edgeMode, image => image.Threshold(new ThresholdOptions { Method = ThresholdMethod.Mean, WindowSize = 7, Offset = 0.01, EdgeMode = edgeMode, UpperColor = upper, LowerColor = lower }, TestContext.Current.CancellationToken)));
            operations.Add(("sauvola " + edgeMode, image => image.Threshold(new ThresholdOptions { Method = ThresholdMethod.Sauvola, WindowSize = 31, EdgeMode = edgeMode, UpperColor = upper, LowerColor = lower }, TestContext.Current.CancellationToken)));
        }

        foreach (var (name, apply) in operations)
        {
            using var expected = source.Clone();
            using var actual = source.Clone();
            RunScalar(() =>
            {
                apply(expected);
                return 0;
            });
            apply(actual);
            Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]), message: name);
        }

        static T RunScalar<T>(Func<T> action)
        {
            Resampler.TestForceScalar = true;
            try
            {
                return action();
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }
        }
    }

    [Fact]
    public void CoverageRasterizerIndexOfNonZeroMatchesIndexOfAnyExcept()
    {
        // The zeros between the boundaries of a row, tested 8 entries at a time: a value before, inside or after a group
        // of 8, -0 (whose bits are not zero), and no value at all
        foreach (var length in new[] { 0, 1, 7, 8, 9, 15, 16, 17, 63, 64, 65, 200 })
        {
            Assert.Equal(-1, CoverageRasterizer.IndexOfNonZero(new ulong[length]));
            for (var position = 0; position < length; position++)
            {
                foreach (var value in new[] { 1UL, (ulong)BitConverter.DoubleToInt64Bits(-0.0), ulong.MaxValue })
                {
                    var values = new ulong[length];
                    values[position] = value;
                    if (position + 3 < length)
                    {
                        values[position + 3] = 1;
                    }

                    Assert.Equal(values.AsSpan().IndexOfAnyExcept(0UL), CoverageRasterizer.IndexOfNonZero(values));
                }
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void MorphologyMatchesScalar()
    {
        var random = new Random(42);
        foreach (var (width, height) in new[] { (1, 1), (3, 2), (5, 7), (17, 4), (33, 9) })
        {
            foreach (var radius in new[] { 1, 2, 3, 8, 40 })
            {
                foreach (var isDilate in new[] { true, false })
                {
                    foreach (var horizontal in new[] { true, false })
                    {
                        var input = new float[4 * width * height];
                        for (var i = 0; i < input.Length; i++)
                        {
                            // Equal values and zeros of either sign test the ties of the comparisons
                            input[i] = random.Next(4) == 0 ? input[Math.Max(0, i - 4)] : NextSingle(random);
                        }

                        var expected = (float[])input.Clone();
                        var actual = (float[])input.Clone();
                        var padded = (horizontal ? width : height) + (2 * radius);
                        MorphologyPrimitive.ApplyAxisScalar(expected, width, height, radius, isDilate, horizontal, new float[12 * padded]);
                        MorphologyPrimitive.ApplyAxis(actual, width, height, radius, isDilate, horizontal, 0, horizontal ? height : width, new Vector128<float>[3 * padded], CancellationToken.None);
                        Assert.Equal(ToBits(expected), ToBits(actual));
                    }
                }
            }
        }
    }

    private static int[] ToBits(float[] values) => Array.ConvertAll(values, BitConverter.SingleToInt32Bits);

    /// <summary>A finite single-precision number: an integer, a fraction, a large or a tiny magnitude, or a zero of either sign.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static float NextSingle(Random random) => random.Next(8) switch
    {
        0 => random.Next(-32768, 32768),
        1 => random.Next(-4096, 4096) + 0.5f,
        2 => (float)((random.NextDouble() - 0.5) * 1e20),
        3 => (float)((random.NextDouble() - 0.5) * 1e-30),
        4 => random.Next(2) == 0 ? 0f : -0f,
        _ => (float)((random.NextDouble() - 0.5) * 65536),
    };
}
