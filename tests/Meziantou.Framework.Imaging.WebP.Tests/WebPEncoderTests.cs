using System.Diagnostics.CodeAnalysis;
using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using Meziantou.Framework.Imaging.TestHarness.WebP;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// WebP encoding through the public save and writer APIs. Output is validated with the independent
/// harness reader (<see cref="ReferenceWebP"/>: strict container rules, its own VP8L and ALPH decoder) and the raw fields
/// with <see cref="EncodedFieldInspector"/>; the library decoder is a supplementary round trip. libwebp and FFmpeg decode
/// the same kinds of output in the interoperability tests.
/// </summary>
public sealed class WebPEncoderTests
{
    [Fact]
    public void SettingsHaveDocumentedDefaultsAndRanges()
    {
        var encoder = new WebPEncoder();
        Assert.Equal(ImageFormat.WebP, encoder.Format);
        Assert.Equal(WebPCompression.Lossless, encoder.Compression);
        Assert.Equal(75, encoder.Quality);
        Assert.Equal(5, encoder.Effort);
        Assert.Equal(100, encoder.AlphaQuality);
        Assert.Equal(100, encoder.NearLossless);
        Assert.False(encoder.ClearTransparentColors);
        Assert.False(encoder.AllowBitDepthReduction);
        Assert.False(encoder.DitherBitDepthReduction);
        Assert.False(encoder.SharpYuv);
        Assert.False(encoder.OptimizeFrames);
        Assert.Equal(FrameDurationRounding.RoundToNearest, encoder.DurationRounding);
        Assert.Equal(MetadataHandling.Strict, encoder.MetadataHandling);

        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { Quality = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { Quality = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { Effort = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { Effort = 10 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { AlphaQuality = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { AlphaQuality = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { NearLossless = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebPEncoder { NearLossless = 101 });
        _ = new WebPEncoder { Quality = 0, Effort = 0, AlphaQuality = 0, NearLossless = 0 };
        _ = new WebPEncoder { Quality = 100, Effort = 9, AlphaQuality = 100, NearLossless = 100 };
    }

    [Fact]
    public void PathSavesInferWebPFromTheExtension()
    {
        var directory = FullPath.FromFileSystemInfo(Directory.CreateTempSubdirectory("meziantou-webp-"));
        try
        {
            using var image = CreateImage(5, 3, seed: 1, transparent: false);
            var path = directory / "image.webp";
            image.Save(path);
            var reader = ReferenceWebP.Parse(File.ReadAllBytes(path));
            Assert.True(Assert.Single(reader.Frames).IsLossless);
            Assert.Equal(ImageFormat.WebP, Image.Identify(path).Format);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LosslessOutputPreservesHiddenColorsUnlessClearingIsRequested(bool clear)
    {
        using var image = CreateImage(7, 5, seed: 2, transparent: true);
        var source = GetBytes(image);
        var data = Encode(image, new WebPEncoder { ClearTransparentColors = clear });
        var reader = ReferenceWebP.Parse(data);
        Assert.False(reader.IsExtended);
        Assert.True(reader.GetLosslessAlphaHint(0));
        var decoded = reader.DecodeFrame(0).Span.ToArray();
        for (var i = 0; i < source.Length; i += 4)
        {
            var expected = source.AsSpan(i, 4).ToArray();
            if (clear && expected[3] == 0)
            {
                expected = [0, 0, 0, 0];
            }

            Assert.Equal(expected, decoded.AsSpan(i, 4).ToArray());
        }

        Assert.Contains(source.Chunk(4), pixel => pixel[3] == 0 && (pixel[0] | pixel[1] | pixel[2]) != 0);
    }

    [Fact]
    public void OpaqueImagesClearTheAlphaHint()
    {
        using var image = CreateImage(4, 4, seed: 3, transparent: false);
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder()));
        Assert.False(reader.GetLosslessAlphaHint(0));
        using var decoded = Image.Load(Encode(image, new WebPEncoder()));
        Assert.Equal(PixelFormat.Rgb24, decoded.PixelFormat);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(100)]
    public void LossyOutputStoresAlphaLosslessly(int quality)
    {
        using var image = CreateImage(19, 11, seed: 4, transparent: true);
        var source = GetBytes(image);
        var data = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = quality });
        var reader = ReferenceWebP.Parse(data);
        Assert.True(reader.IsExtended);
        Assert.True(reader.HasAlphaFlag);
        var frame = Assert.Single(reader.Frames);
        Assert.False(frame.IsLossless);
        Assert.NotNull(frame.Alpha);
        Assert.Equal(source.Where((_, index) => index % 4 == 3).ToArray(), reader.DecodeAlpha(0));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(9)]
    public void LossyAlphaOfSoftMasksIsExactAtEveryEffort(int effort)
    {
        // Every alpha filter is tried from effort 3: each must decode to the source values
        using var image = CreateSoftMask(96, 64);
        var source = GetBytes(image);
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Effort = effort }));
        Assert.Equal(source.Where((_, index) => index % 4 == 3).ToArray(), reader.DecodeAlpha(0));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(50, 12)]
    public void AlphaQualityReducesTheAlphaLevels(int alphaQuality, int maxLevels)
    {
        using var image = CreateSoftMask(96, 64);
        var source = GetBytes(image).Where((_, index) => index % 4 == 3).ToArray();
        var exact = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy });
        var reduced = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, AlphaQuality = alphaQuality });
        var alpha = ReferenceWebP.Parse(reduced).DecodeAlpha(0);
        Assert.HasCountLessThanOrEqual(maxLevels, alpha.Distinct());
        Assert.HasCountGreaterThan(maxLevels, source.Distinct());
        Assert.HasCountLessThan(exact.Length, reduced);
        for (var i = 0; i < source.Length; i++)
        {
            // Fully transparent and fully opaque pixels stay exact
            if (source[i] is 0 or 255)
            {
                Assert.Equal(source[i], alpha[i]);
            }
        }
    }

    [Fact]
    public void ReducedAlphaIsKeptOnlyWhenSmaller()
    {
        // 176 levels break the ramps of this mask more than they save: the exact alpha is kept
        using var image = CreateSoftMask(96, 64);
        var source = GetBytes(image).Where((_, index) => index % 4 == 3).ToArray();
        var exact = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy });
        var data = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, AlphaQuality = 90 });
        Assert.Equal(exact, data);
        Assert.Equal(source, ReferenceWebP.Parse(data).DecodeAlpha(0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(99)]
    public void NearLosslessBoundsTheColorError(int level)
    {
        using var image = CreateImage(64, 48, seed: 6, transparent: true);
        var source = GetBytes(image);
        var exact = Encode(image, new WebPEncoder());
        var data = Encode(image, new WebPEncoder { NearLossless = level });
        Assert.HasCountLessThan(exact.Length, data);
        var decoded = ReferenceWebP.Parse(data).DecodeFrame(0).Span.ToArray();
        var maxError = WebPNearLossless.GetMaxError(level);
        Assert.Equal(1 << (WebPNearLossless.GetBits(level) - 1), maxError);
        var largest = 0;
        for (var i = 0; i < source.Length; i++)
        {
            var error = Math.Abs(source[i] - decoded[i]);
            var pixel = i / 4;
            var border = pixel % 64 is 0 or 63 || pixel / 64 is 0 or 47;
            if (i % 4 == 3 || border)
            {
                Assert.Equal(0, error);
            }

            largest = Math.Max(largest, error);
        }

        Assert.True(largest <= maxError && largest > 0, $"largest error {largest}, bound {maxError}");
    }

    [Fact]
    public void NearLosslessKeepsSmoothAreas()
    {
        // Neighbors differ by at most 1: smooth even for the finest step
        var pixels = new Rgba32[200 * 40];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgba32((byte)(i % 200), (byte)(i / 200 * 2 / 3), (byte)((i % 200 / 2) + (i / 200)), 255);
        }

        using var image = Image.ImportPixelData<Rgba32>(pixels, 200, 40);
        Assert.Equal(GetBytes(image), ReferenceWebP.Parse(Encode(image, new WebPEncoder { NearLossless = 0 })).DecodeFrame(0).Span.ToArray());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(15, 0)]
    [InlineData(17, 32)]
    [InlineData(31, 32)]
    [InlineData(48, 64)]
    [InlineData(16, 0)]
    [InlineData(250, 255)]
    [InlineData(255, 255)]
    public void NearLosslessRoundsToTheNearestEvenMultiple(int value, int expected)
    {
        Assert.Equal(expected, WebPNearLossless.Round((byte)value, bits: 5));
    }

    [Fact]
    public void HiddenAreasCostAlmostNothingInLossyOutput()
    {
        // The same visible pixels, with stripes or a flat color under the transparent right half
        const int Width = 128;
        const int Height = 96;
        var striped = new Rgba32[Width * Height];
        var flat = new Rgba32[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var visible = new Rgba32((byte)(x * 2), (byte)(y * 2), 90, 255);
                var hidden = x >= Width / 2;
                striped[(y * Width) + x] = hidden ? new Rgba32((byte)((x + y) % 7 * 36), (byte)(x * 3 % 256), (byte)(y * 5 % 256), 0) : visible;
                flat[(y * Width) + x] = hidden ? new Rgba32(128, 128, 128, 0) : visible;
            }
        }

        using var stripedImage = Image.ImportPixelData<Rgba32>(striped, Width, Height);
        using var flatImage = Image.ImportPixelData<Rgba32>(flat, Width, Height);
        var encoder = new WebPEncoder { Compression = WebPCompression.Lossy };
        var stripedSize = Encode(stripedImage, encoder).Length;
        var flatSize = Encode(flatImage, encoder).Length;
        // Hidden stripes used to cost 5 times the flat color, and 1.3 times with one value per run of a block row
        Assert.True(stripedSize <= flatSize * 1.15, $"{stripedSize} bytes with hidden stripes, {flatSize} with a hidden flat color");
    }

    [Fact]
    public void QualityTradesSizeForFidelity()
    {
        using var image = CreateGradient(48, 32);
        var source = GetBytes(image);
        var previousSize = 0;
        var previousError = double.MaxValue;
        foreach (var quality in new[] { 10, 50, 90 })
        {
            var data = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = quality });
            using var decoded = Image.Load<Rgba32>(data);
            var error = MeanAbsoluteError(source, GetBytes(decoded));
            Assert.HasCountGreaterThan(previousSize, data);
            Assert.True(error < previousError, $"quality {quality}: mean error {error}");
            previousSize = data.Length;
            previousError = error;
        }

        Assert.True(previousError < 3, $"quality 90: mean error {previousError}");
    }

    [Fact]
    public void EffortNeverChangesLosslessPixels()
    {
        using var image = CreateGradient(37, 23);
        var source = GetBytes(image);
        for (var effort = 0; effort <= 9; effort++)
        {
            var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { Effort = effort }));
            var decoded = reader.DecodeFrame(0).Span.ToArray();
            for (var i = 0; i < source.Length; i++)
            {
                Assert.Equal(i % 4 == 3 ? (byte)255 : source[i], decoded[i]);
            }
        }
    }

    [Fact]
    public void SixteenBitInputRequiresExplicitReduction()
    {
        using var image = Image.ImportPixelData<Rgba64>([new Rgba64(0x1234, 0x8000, 0xFFFF, 0x7FFF), new Rgba64(0, 0x00FF, 0x0080, 0xFFFF)], 2, 1);
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new WebPEncoder()));
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { AllowBitDepthReduction = true }));

        // (v * 255 + 32767) / 65535: nearest 8-bit value
        Assert.Equal(new byte[] { 0x12, 0x80, 0xFF, 0x7F, 0x00, 0x01, 0x00, 0xFF }, reader.DecodeFrame(0).Span.ToArray());
    }

    [Fact]
    public void DitheredReductionKeepsTheAverageLevelOfGradients()
    {
        // A 16-bit ramp that spans 4 levels of 8 bits over 256 columns: nearest rounding makes 4 bands, dithering keeps the
        // average of each column close to its 16-bit value, and every sample within one 8-bit step of it
        const int Width = 256;
        const int Height = 32;
        var pixels = new Rgba64[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var value = (ushort)(30000 + (x * 4));
                pixels[(y * Width) + x] = new Rgba64(value, (ushort)(value + 500), (ushort)(65535 - value), 65535);
            }
        }

        using var image = Image.ImportPixelData<Rgba64>(pixels, Width, Height);
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new WebPEncoder { DitherBitDepthReduction = true }));
        var nearest = ReferenceWebP.Parse(Encode(image, new WebPEncoder { AllowBitDepthReduction = true })).DecodeFrame(0).Span.ToArray();
        var dithered = ReferenceWebP.Parse(Encode(image, new WebPEncoder { AllowBitDepthReduction = true, DitherBitDepthReduction = true })).DecodeFrame(0).Span.ToArray();
        double nearestError = 0, ditheredError = 0;
        for (var x = 0; x < Width; x++)
        {
            for (var c = 0; c < 3; c++)
            {
                double nearestSum = 0, ditheredSum = 0;
                var source = c switch { 0 => pixels[x].R, 1 => pixels[x].G, _ => pixels[x].B };
                for (var y = 0; y < Height; y++)
                {
                    var offset = (((y * Width) + x) * 4) + c;
                    Assert.InRange(Math.Abs((dithered[offset] * 257) - source), 0, 257);
                    nearestSum += nearest[offset];
                    ditheredSum += dithered[offset];
                }

                nearestError += Math.Abs((nearestSum / Height) - (source / 257.0));
                ditheredError += Math.Abs((ditheredSum / Height) - (source / 257.0));
            }

            Assert.Equal(255, dithered[(x * 4) + 3]);
        }

        Assert.True(ditheredError < nearestError / 4, $"Mean column error: {ditheredError / (Width * 3)} dithered, {nearestError / (Width * 3)} nearest.");
    }

    [Fact]
    public void DitheringKeepsGrayAlphaAndEightBitSources()
    {
        var gray = new La32[64];
        for (var i = 0; i < gray.Length; i++)
        {
            gray[i] = new La32((ushort)(1000 + (i * 997)), (ushort)(i % 4 == 0 ? 0 : 40000 + i));
        }

        using var image = Image.ImportPixelData<La32>(gray, 16, 4);
        var encoder = new WebPEncoder { AllowBitDepthReduction = true, DitherBitDepthReduction = true };
        var nearest = ReferenceWebP.Parse(Encode(image, new WebPEncoder { AllowBitDepthReduction = true })).DecodeFrame(0).Span.ToArray();
        var dithered = ReferenceWebP.Parse(Encode(image, encoder)).DecodeFrame(0).Span.ToArray();
        for (var i = 0; i < gray.Length; i++)
        {
            // Gray stays gray, alpha is the nearest value, and fully transparent pixels keep their nearest colors
            Assert.Equal(dithered[i * 4], dithered[(i * 4) + 1]);
            Assert.Equal(dithered[i * 4], dithered[(i * 4) + 2]);
            Assert.Equal(nearest[(i * 4) + 3], dithered[(i * 4) + 3]);
            if (nearest[(i * 4) + 3] == 0)
            {
                Assert.Equal(nearest[i * 4], dithered[i * 4]);
            }
        }

        using var eightBit = CreateGradient(37, 23);
        Assert.Equal(Encode(eightBit, new WebPEncoder()), Encode(eightBit, encoder));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(90)]
    public void SharpYuvReducesTheErrorOfColoredEdges(int quality)
    {
        using var image = CreateColoredStripes(96, 64, transparent: false);
        using var plain = Image.Load<Rgba32>(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = quality }));
        using var sharp = Image.Load<Rgba32>(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = quality, SharpYuv = true }));
        var plainPsnr = ImageSimilarity.ComputePsnr(image.Frames[0], plain.Frames[0]);
        var sharpPsnr = ImageSimilarity.ComputePsnr(image.Frames[0], sharp.Frames[0]);
        Assert.True(sharpPsnr > plainPsnr + 0.5, $"PSNR {sharpPsnr:F2} dB with SharpYuv, {plainPsnr:F2} dB without.");
    }

    [Fact]
    public void SharpYuvCorrectsColoredEdgesNextToTransparentBlocks()
    {
        // Stripes on the left, fully transparent 8x8 blocks on the right: the hidden blocks are flattened before the
        // refinement, so the visible pixels next to them are corrected against the chroma that is encoded
        using var stripes = CreateColoredStripes(64, 32, transparent: false);
        var pixels = GetBytes(stripes);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if ((i / 4) % 64 >= 27)
            {
                pixels[i + 3] = 0;
            }
        }

        using var image = Image.ImportPixelBytes<Rgba32>(pixels, 64, 32);
        using var plain = Image.Load<Rgba32>(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = 90 }));
        using var sharp = Image.Load<Rgba32>(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = 90, SharpYuv = true }));
        var plainBytes = GetBytes(plain);
        var sharpBytes = GetBytes(sharp);
        long plainError = 0, sharpError = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.Equal(pixels[i + 3], sharpBytes[i + 3]);
            if (pixels[i + 3] == 0)
                continue;

            for (var c = 0; c < 3; c++)
            {
                plainError += (pixels[i + c] - plainBytes[i + c]) * (pixels[i + c] - plainBytes[i + c]);
                sharpError += (pixels[i + c] - sharpBytes[i + c]) * (pixels[i + c] - sharpBytes[i + c]);
            }
        }

        Assert.True(sharpError < plainError * 0.9, $"Squared error of the visible pixels: {sharpError} with SharpYuv, {plainError} without.");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(5, 2)]
    [InlineData(16, 5)]
    [InlineData(17, 13)]
    [InlineData(31, 4)]
    [InlineData(32, 33)]
    [InlineData(1, 40)]
    [InlineData(75, 46)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SharpYuvRefinesThePlanesLikeTheReference(int width, int height)
    {
        // Opaque pixels, pixels of any alpha, and transparent areas
        var random = new Random((width * 100) + height);
        for (var kind = 0; kind < 3; kind++)
        {
            var rgba = new byte[width * height * 4];
            random.NextBytes(rgba);
            for (var i = 0; i < width * height; i++)
            {
                var alpha = kind switch
                {
                    0 => (byte)255,
                    1 => random.Next(3) == 0 ? (byte)0 : rgba[(i * 4) + 3],
                    _ => (((i % width) / 5) + ((i / width) / 3)) % 2 == 0 ? (byte)0 : (byte)255,
                };
                rgba[(i * 4) + 3] = alpha;
            }

            // The strides leave samples that must not change
            var lumaStride = width + 3;
            var chromaWidth = (width + 1) / 2;
            var chromaHeight = (height + 1) / 2;
            var chromaStride = chromaWidth + 2;
            var luma = new byte[lumaStride * height];
            var cb = new byte[chromaStride * chromaHeight];
            var cr = new byte[chromaStride * chromaHeight];
            random.NextBytes(luma);
            random.NextBytes(cb);
            random.NextBytes(cr);
            var (expectedLuma, expectedCb, expectedCr) = ((byte[])luma.Clone(), (byte[])cb.Clone(), (byte[])cr.Clone());
            RefineReference(rgba, width, height, expectedLuma, lumaStride, expectedCb, expectedCr, chromaStride);

            var scope = new AllocationScope(ImageResourceLimits.Default);
            WebPSharpYuv.Refine(scope, rgba, width, height, luma, lumaStride, cb, cr, chromaStride, CancellationToken.None);
            Assert.Equal(expectedLuma, luma);
            Assert.Equal(expectedCb, cb);
            Assert.Equal(expectedCr, cr);
            Assert.Equal(0, scope.LiveBytes);
        }
    }

    /// <summary>The refinement of <see cref="WebPSharpYuv"/> on whole planes, one pixel at a time.</summary>
    private static void RefineReference(byte[] rgba, int width, int height, byte[] luma, int lumaStride, byte[] cb, byte[] cr, int chromaStride)
    {
        const float Scale = 1 / 65536f;
        var chromaWidth = (width + 1) / 2;
        var chromaHeight = (height + 1) / 2;
        var y = new float[width * height];
        var chroma = new[] { new float[chromaWidth * chromaHeight], new float[chromaWidth * chromaHeight] };
        for (var i = 0; i < y.Length; i++)
        {
            y[i] = luma[(i / width * lumaStride) + (i % width)];
        }

        for (var i = 0; i < chroma[0].Length; i++)
        {
            chroma[0][i] = cb[(i / chromaWidth * chromaStride) + (i % chromaWidth)];
            chroma[1][i] = cr[(i / chromaWidth * chromaStride) + (i % chromaWidth)];
        }

        for (var pass = 0; pass < WebPSharpYuv.Passes; pass++)
        {
            var sums = new[] { new float[chroma[0].Length], new float[chroma[0].Length] };
            var weights = new float[chroma[0].Length];
            var isVisible = new bool[chroma[0].Length];
            for (var i = 0; i < y.Length; i++)
            {
                var alpha = rgba[(i * 4) + 3];
                if (alpha == 0)
                    continue;

                var (red, green, blue) = GetError(i, out var samples);
                var errors = (Cb: (-9714 * Scale * red) + (-19070 * Scale * green) + (28784 * Scale * blue), Cr: (28784 * Scale * red) + (-24103 * Scale * green) + (-4681 * Scale * blue));
                isVisible[samples[0]] = true;
                for (var j = 0; j < 4; j++)
                {
                    var weight = (float)(alpha * (j switch { 0 => 9, 3 => 1, _ => 3 }));
                    sums[0][samples[j]] += weight * errors.Cb;
                    sums[1][samples[j]] += weight * errors.Cr;
                    weights[samples[j]] += weight;
                }
            }

            for (var i = 0; i < weights.Length; i++)
            {
                if (isVisible[i])
                {
                    chroma[0][i] = Math.Clamp(chroma[0][i] + (sums[0][i] / weights[i]), 0, 255);
                    chroma[1][i] = Math.Clamp(chroma[1][i] + (sums[1][i] / weights[i]), 0, 255);
                }
            }

            for (var i = 0; i < y.Length; i++)
            {
                if (rgba[(i * 4) + 3] != 0)
                {
                    var (red, green, blue) = GetError(i, out _);
                    y[i] = Math.Clamp(y[i] + (16829 * Scale * red) + (33039 * Scale * green) + (6416 * Scale * blue), 0, 255);
                }
            }
        }

        for (var i = 0; i < y.Length; i++)
        {
            luma[(i / width * lumaStride) + (i % width)] = (byte)MathF.Floor(y[i] + 0.5f);
        }

        for (var i = 0; i < chroma[0].Length; i++)
        {
            cb[(i / chromaWidth * chromaStride) + (i % chromaWidth)] = (byte)MathF.Floor(chroma[0][i] + 0.5f);
            cr[(i / chromaWidth * chromaStride) + (i % chromaWidth)] = (byte)MathF.Floor(chroma[1][i] + 0.5f);
        }

        // The source minus the pixel that the decoder reconstructs, and the chroma samples it is upsampled from (weights 9, 3, 3 and 1)
        (float Red, float Green, float Blue) GetError(int pixel, out int[] samples)
        {
            var (row, column) = (pixel / width, pixel % width);
            var farRow = Math.Clamp((row / 2) + (row % 2 == 0 ? -1 : 1), 0, chromaHeight - 1) * chromaWidth;
            var farColumn = Math.Clamp((column / 2) + (column % 2 == 0 ? -1 : 1), 0, chromaWidth - 1);
            var nearRow = row / 2 * chromaWidth;
            samples = [nearRow + (column / 2), nearRow + farColumn, farRow + (column / 2), farRow + farColumn];
            var u = Upsample(chroma[0], samples) - 128;
            var v = Upsample(chroma[1], samples) - 128;
            var c = WebPYuvConverter.LumaScale * Scale * (y[pixel] - 16);
            return (
                rgba[pixel * 4] - Math.Clamp(c + (WebPYuvConverter.RedFromCr * Scale * v), 0, 255),
                rgba[(pixel * 4) + 1] - Math.Clamp(c - (WebPYuvConverter.GreenFromCb * Scale * u) - (WebPYuvConverter.GreenFromCr * Scale * v), 0, 255),
                rgba[(pixel * 4) + 2] - Math.Clamp(c + (WebPYuvConverter.BlueFromCb * Scale * u), 0, 255));
        }

        static float Upsample(float[] plane, int[] samples) => ((9 * plane[samples[0]]) + (3 * plane[samples[1]]) + (3 * plane[samples[2]]) + plane[samples[3]]) / 16;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LossyOutputDoesNotHoldThePixelsWhileItCompresses(bool sharpYuv)
    {
        // The pixels and the source planes (5.5 bytes per pixel), then the planes and the quantized levels (6.2), each rounded
        // up by the pool. Holding the pixels until the end takes 10 bytes per pixel, and 11.6 with another copy of the planes
        // for the loop filter
        const int Size = 2048;
        var texture = CreateTexture(Size, Size);
        var encoder = new WebPEncoder { Compression = WebPCompression.Lossy, SharpYuv = sharpYuv };
        using var image = Image.ImportPixelBytes<Rgba32>(texture, Size, Size);
        var expected = Encode(image, encoder);
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 8L * Size * Size } };
        using var limited = Image.WrapMemory<Rgba32>(texture, Size, Size, configuration: configuration);
        Assert.Equal(expected, Encode(limited, encoder));
    }

    [Fact]
    public void SharpYuvKeepsAlphaAndIsIgnoredByLosslessOutput()
    {
        using var image = CreateColoredStripes(40, 24, transparent: true);
        var source = GetBytes(image);
        var data = Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, SharpYuv = true });
        using var decoded = Image.Load<Rgba32>(data);
        var bytes = GetBytes(decoded);
        for (var i = 3; i < source.Length; i += 4)
        {
            Assert.Equal(source[i], bytes[i]);
        }

        Assert.Equal(Encode(image, new WebPEncoder()), Encode(image, new WebPEncoder { SharpYuv = true }));
    }

    [Fact]
    public void GrayInputIsWrittenAsRgb()
    {
        using var image = Image.ImportPixelData<Gray8>([new Gray8(0), new Gray8(77), new Gray8(255)], 3, 1);
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder()));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 77, 77, 77, 255, 255, 255, 255, 255 }, reader.DecodeFrame(0).Span.ToArray());
    }

    [Fact]
    public void MetadataIsWrittenInTheExtendedLayout()
    {
        using var image = CreateImage(4, 3, seed: 5, transparent: false);
        var icc = IccTestBlobs.Create("RGB ", 200);
        image.Metadata.IccProfile = new IccProfile(new MetadataBlob(icc));
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8));
        image.Metadata.Orientation = ExifOrientation.RightTop;
        var data = Encode(image, new WebPEncoder());
        var reader = ReferenceWebP.Parse(data);
        Assert.True(reader.IsExtended);
        Assert.Equal(["VP8X", "ICCP", "VP8L", "EXIF", "XMP "], reader.Chunks.Select(chunk => chunk.FourCC));
        Assert.False(reader.HasAlphaFlag);
        Assert.Equal(icc, reader.Icc!.Value.ToArray());

        var fields = EncodedFieldInspector.Inspect("webp", data);
        Assert.NotNull(fields.Exif);
        Assert.True(fields.Exif.Value.Span.StartsWith("II*\0"u8) || fields.Exif.Value.Span.StartsWith("MM\0*"u8), "The EXIF chunk starts with the TIFF header (no Exif\\0\\0 prefix).");

        var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal(ExifOrientation.RightTop, info.Metadata.Orientation);
        Assert.Equal(icc, info.Metadata.IccProfile!.Data.ToArray());
        Assert.NotNull(info.Metadata.XmpProfile);
    }

    [Fact]
    public void UnrepresentableMetadataFollowsTheHandlingPolicy()
    {
        using var image = CreateImage(2, 2, seed: 6, transparent: false);
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "lorem ipsum"));
        image.Metadata.Resolution = new ImageResolution(300, 300);
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new WebPEncoder()));

        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported }));
        Assert.False(reader.IsExtended);
    }

    [Fact]
    public void AnimationsAreFullCanvasFramesWithPatchedSizes()
    {
        using var image = CreateImage(6, 4, seed: 7, transparent: false);
        using var second = CreateImage(6, 4, seed: 8, transparent: true);
        image.AppendFrame(second.Frames[0]);
        image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
        image.Frames[1].Metadata.Duration = new FrameDuration(7, 1000);
        image.Animation = new AnimationMetadata { TotalPlays = 3 };

        var data = Encode(image, new WebPEncoder());
        Assert.Equal(data.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)));
        var reader = ReferenceWebP.Parse(data);
        Assert.Equal(3, reader.Animation!.LoopCount);
        Assert.True(reader.HasAlphaFlag); // patched: only the second frame has transparency
        Assert.Equal([100, 7], reader.Frames.Select(frame => frame.DurationMilliseconds));
        Assert.All(reader.Frames, frame => Assert.Equal((0, 0, 6, 4, false, false), (frame.X, frame.Y, frame.Width, frame.Height, frame.AlphaBlend, frame.DisposeToBackground)));
        Assert.Equal(GetBytes(image, 1), reader.DecodeFrame(1).Span.ToArray());

        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(2, decoded.Frames.Count);
        Assert.Equal(3, decoded.Animation!.TotalPlays);
        Assert.Equal(new FrameDuration(7, 1000), decoded.Frames[1].Metadata.Duration);
    }

    [Fact]
    public void OpaqueAnimationsClearTheAlphaFlag()
    {
        using var image = CreateImage(3, 3, seed: 9, transparent: false);
        using var second = CreateImage(3, 3, seed: 10, transparent: false);
        image.AppendFrame(second.Frames[0]);
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy }));
        Assert.False(reader.HasAlphaFlag);
        Assert.Equal(0, reader.Animation!.LoopCount); // no animation settings: infinite
        Assert.All(reader.Frames, frame => Assert.Null(frame.Alpha));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(1, 1)]
    [InlineData(65535, 65535)]
    public void TotalPlaysMapToTheLoopCount(int? totalPlays, int loopCount)
    {
        using var image = CreateAnimation(2);
        image.Animation = new AnimationMetadata { TotalPlays = totalPlays };
        Assert.Equal(loopCount, ReferenceWebP.Parse(Encode(image, new WebPEncoder())).Animation!.LoopCount);
    }

    [Fact]
    public void UnrepresentablePlayCountsFailBeforeAnyOutput()
    {
        using var image = CreateAnimation(2);
        image.Animation = new AnimationMetadata { TotalPlays = 65536 };
        using var stream = new TestOutputStream { Seekable = true, AllowPatching = true };
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new WebPEncoder()));
        Assert.Equal(0, stream.BytesWritten);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 3, 333)]
    [InlineData(2, 3, 667)]
    [InlineData(1, 2000, 1)] // 0.5 ms: ties round up
    [InlineData(16777215, 1000, 16777215)]
    public void DurationsAreRoundedToTheNearestMillisecond(long numerator, long denominator, int milliseconds)
    {
        using var image = CreateAnimation(2);
        image.Frames[1].Metadata.Duration = new FrameDuration(numerator, denominator);
        Assert.Equal(milliseconds, ReferenceWebP.Parse(Encode(image, new WebPEncoder())).Frames[1].DurationMilliseconds);
    }

    [Fact]
    public void InexactDurationsFailWhenExactnessIsRequired()
    {
        using var image = CreateAnimation(2);
        image.Frames[1].Metadata.Duration = new FrameDuration(1, 3);
        using var stream = new TestOutputStream { Seekable = true, AllowPatching = true };
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new WebPEncoder { DurationRounding = FrameDurationRounding.RequireExact }));
        Assert.Equal(0, stream.BytesWritten);
    }

    [Fact]
    public void DurationsBeyondTheFieldFail()
    {
        using var image = CreateAnimation(2);
        image.Frames[1].Metadata.Duration = new FrameDuration(16777216, 1000);
        using var stream = new TestOutputStream { Seekable = true, AllowPatching = true };
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new WebPEncoder()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnimationsToNonSeekableOutputAreWrittenAtCompletion(bool optimizeFrames)
    {
        using var image = CreateAnimation(3);
        var encoder = new WebPEncoder { OptimizeFrames = optimizeFrames };
        var seekable = Encode(image, encoder);

        using var stream = new TestOutputStream();
        image.Save(stream, encoder);
        Assert.Equal(seekable, stream.ToArray());

        using var asyncStream = new TestOutputStream { ForbidSynchronousWrites = true };
        await image.SaveAsync(asyncStream, encoder, XunitCancellationToken);
        Assert.Equal(seekable, asyncStream.ToArray());

        // A writer with an unknown frame count holds the whole file, with its sizes patched, until completion
        using var writerOutput = new TestOutputStream();
        await using (var writer = Image.CreateWriter<Rgba32>(writerOutput, new ImageWriterOptions(image.Width, image.Height) { Encoder = encoder }))
        {
            foreach (var frame in image.Frames)
            {
                await writer.WriteFrameAsync((ImageFrame<Rgba32>)frame, XunitCancellationToken);
                Assert.Equal(0, writerOutput.BytesWritten);
            }

            await writer.CompleteAsync(XunitCancellationToken);
        }

        Assert.Equal(seekable, writerOutput.ToArray());
        Assert.Equal(3, ReferenceWebP.Parse(writerOutput.ToArray()).Frames.Count);
    }

    [Fact]
    public void AbortedAnimationsWriteNothingToNonSeekableOutput()
    {
        using var image = CreateAnimation(2);
        using var stream = new TestOutputStream();
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(image.Width, image.Height) { Encoder = new WebPEncoder() }))
        {
            writer.WriteFrame((ImageFrame<Rgba32>)image.Frames[0]);
        }

        Assert.Equal(0, stream.BytesWritten);
    }

    [Fact]
    public void OtherOutputsStillRejectNonSeekableStreams()
    {
        using var stream = new TestOutputStream();
        var exception = Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(2, 2) { Encoder = new AniEncoder() }));
        Assert.Equal("stream", exception.ParamName);
        Assert.Equal(0, stream.BytesWritten);
    }

    [Fact]
    public void StillImagesStreamToNonSeekableOutput()
    {
        using var image = CreateImage(9, 7, seed: 11, transparent: true);
        var seekable = Encode(image, new WebPEncoder());
        using var stream = new TestOutputStream();
        image.Save(stream, new WebPEncoder());
        Assert.Equal(seekable, stream.ToArray());

        // A writer that declares one frame and no animation settings is a still image
        using var writerOutput = new TestOutputStream();
        using (var writer = Image.CreateWriter<Rgba32>(writerOutput, new ImageWriterOptions(9, 7) { Encoder = new WebPEncoder(), ExpectedFrameCount = 1 }))
        {
            writer.WriteFrame((ImageFrame<Rgba32>)image.Frames[0]);
            writer.Complete();
        }

        Assert.Equal(seekable, writerOutput.ToArray());
    }

    [Fact]
    public async Task WritersStreamFramesAndPatchTheHeaderAtCompletion()
    {
        using var frames = CreateAnimation(3);
        var stream = new TestOutputStream { Seekable = true, AllowPatching = true };
        await using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(frames.Width, frames.Height) { Encoder = new WebPEncoder(), Animation = new AnimationMetadata { TotalPlays = 2 } }))
        {
            var written = new List<long>();
            foreach (var frame in frames.Frames)
            {
                await writer.WriteFrameAsync((ImageFrame<Rgba32>)frame, XunitCancellationToken);
                written.Add(stream.BytesWritten);
            }

            Assert.True(written[0] > 0 && written[1] > written[0] && written[2] > written[1], "Frames are written as they arrive.");
            await writer.CompleteAsync(XunitCancellationToken);
        }

        var reader = ReferenceWebP.Parse(stream.ToArray());
        Assert.Equal(3, reader.Frames.Count);
        Assert.Equal(2, reader.Animation!.LoopCount);
    }

    [Fact]
    public void LossyDimensionsAreLimitedTo16383()
    {
        using var image = Image.ImportPixelData<Rgba32>(new Rgba32[16384], 16384, 1);
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new WebPEncoder { Compression = WebPCompression.Lossy }));
        ReferenceWebP.Parse(Encode(image, new WebPEncoder { Effort = 0 })); // lossless allows 16384
    }

    [Fact]
    public async Task CanceledSavesThrowAndWriteNothing()
    {
        using var image = CreateGradient(64, 64);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var stream = new TestOutputStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.SaveAsync(stream, new WebPEncoder(), cancellation.Token));
        Assert.Equal(0, stream.BytesWritten);
    }

    [Fact]
    public void EncodingIsDeterministic()
    {
        using var image = CreateGradient(33, 17);
        foreach (var encoder in new[] { new WebPEncoder(), new WebPEncoder { Compression = WebPCompression.Lossy, Effort = 9 }, new WebPEncoder { Compression = WebPCompression.Lossy, SharpYuv = true } })
        {
            Assert.Equal(Encode(image, encoder), Encode(image, encoder));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void BooleanEncoderMatchesTheBitByBitEncoder()
    {
        // Runs of extreme probabilities make long carry chains (0xFF bytes) and shift the range by up to 7 bits at once
        var random = new Random(6386);
        for (var round = 0; round < 200; round++)
        {
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var encoder = new Vp8BoolEncoder(scope);
            var reference = new List<byte>();
            uint range = 255, bottom = 0;
            var bitCount = 24;
            var count = random.Next(1, 5000);
            for (var i = 0; i < count; i++)
            {
                var probability = (round % 3) switch
                {
                    0 => random.Next(1, 256),
                    1 => random.Next(2) == 0 ? 1 : 255,
                    _ => random.Next(250, 256),
                };
                var value = (round % 3) switch
                {
                    1 => random.Next(8) != 0,
                    _ => random.Next(256) >= probability,
                };
                encoder.WriteBool(probability, value);

                var split = 1 + (((range - 1) * (uint)probability) >> 8);
                if (value)
                {
                    bottom += split;
                    range -= split;
                }
                else
                {
                    range = split;
                }

                while (range < 128)
                {
                    range <<= 1;
                    if ((bottom & (1u << 31)) != 0)
                    {
                        var index = reference.Count - 1;
                        while (index >= 0 && reference[index] == byte.MaxValue)
                        {
                            reference[index--] = 0;
                        }

                        if (index >= 0)
                        {
                            reference[index]++;
                        }
                    }

                    bottom <<= 1;
                    if (--bitCount == 0)
                    {
                        reference.Add((byte)(bottom >> 24));
                        bottom &= (1u << 24) - 1;
                        bitCount = 8;
                    }
                }
            }

            Assert.Equal(reference.Count, encoder.Length);
            Assert.Equal([.. reference], encoder.WrittenMemory.ToArray());
        }
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(1, 0, 1)]
    [InlineData(0, 2, 2)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TrellisFindsTheLevelsOfLeastCost(int first, int type, int context)
    {
        // Every choice of levels up to 4 in the first 4 positions, the other coefficients being zero
        const int Step = 20;
        const double Lambda = 0.08 * Step * Step / 256;
        var costs = new ushort[Vp8Encoder.LevelCostCount];
        Vp8Encoder.ComputeLevelCosts(Vp8Tables.DefaultTokenProbabilities, costs);
        var random = new Random(42);
        var coefficients = new int[16];
        var levels = new short[16];
        var candidate = new short[16];
        for (var iteration = 0; iteration < 200; iteration++)
        {
            for (var i = first; i < first + 4; i++)
            {
                coefficients[Vp8Tables.Zigzag[i]] = random.Next(-70, 71);
            }

            Vp8Encoder.QuantizeTrellis(costs, coefficients, levels, Step, Step, first, type, context, Lambda);
            var best = double.MaxValue;
            for (var choice = 0; choice < 5 * 5 * 5 * 5; choice++)
            {
                var value = choice;
                for (var i = first; i < first + 4; i++)
                {
                    var position = Vp8Tables.Zigzag[i];
                    candidate[position] = (short)(value % 5 * Math.Sign(coefficients[position]));
                    value /= 5;
                }

                best = Math.Min(best, Cost(candidate));
            }

            Assert.True(Cost(levels) <= best + 0.01, $"iteration {iteration}: {Cost(levels)} instead of {best}");
        }

        double Cost(short[] values)
        {
            var distortion = 0;
            for (var i = 0; i < 16; i++)
            {
                var error = coefficients[i] - (values[i] * Step);
                distortion += error * error;
            }

            return distortion + (Lambda * Vp8Encoder.GetTokenCost(costs, values, first, type, context));
        }
    }

    [Fact]
    public void LossySmoothAreasAreFinerThanTexturedAreas()
    {
        // The left half is a gradient, the right half a texture
        const int Width = 256;
        const int Height = 128;
        var rgba = CreateTexture(Width, Height);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width / 2; x++)
            {
                rgba.AsSpan(((y * Width) + x) * 4, 3).Fill((byte)(60 + (x / 2) + (y / 4)));
            }
        }

        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var adaptive = Vp8Encoder.Encode(scope, rgba, Width, Height, quality: 60, effort: 5, CancellationToken.None);
        using var uniform = Vp8Encoder.Encode(scope, rgba, Width, Height, quality: 60, effort: 0, CancellationToken.None);
        var adaptiveError = SmoothError(DecodeVp8(adaptive.WrittenMemory.ToArray(), Width, Height));
        var uniformError = SmoothError(DecodeVp8(uniform.WrittenMemory.ToArray(), Width, Height));
        Assert.True(adaptiveError < uniformError, $"{adaptiveError} with segments, {uniformError} with one quantizer");

        long SmoothError(byte[] decoded)
        {
            long sum = 0;
            for (var y = 0; y < Height; y++)
            {
                // Without the macroblocks next to the texture
                for (var x = 0; x < (Width / 2) - 16; x++)
                {
                    var difference = decoded[(((y * Width) + x) * 4) + 1] - rgba[(((y * Width) + x) * 4) + 1];
                    sum += difference * difference;
                }
            }

            return sum;
        }
    }

    [Fact]
    public void LossyTrellisSpendsLessForTheSameError()
    {
        // The errors of the three components: the trellis moves bits from the luma to the chroma
        const int Width = 256;
        const int Height = 256;
        var rgba = CreateTexture(Width, Height);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        var plain = new[] { 40, 60, 80 }.Select(quality => Measure(quality, effort: 5)).ToArray();
        var trellis = Measure(quality: 60, effort: 6);

        // The size of the plain quantization at the error of the trellis, from the two qualities around it
        var (low, high) = trellis.Psnr < plain[1].Psnr ? (plain[0], plain[1]) : (plain[1], plain[2]);
        var position = (trellis.Psnr - low.Psnr) / (high.Psnr - low.Psnr);
        var expected = low.Size * Math.Pow((double)high.Size / low.Size, position);
        Assert.True(trellis.Size < expected, $"{trellis.Size} bytes at {trellis.Psnr:0.00} dB instead of {expected:0}");

        (int Size, double Psnr) Measure(int quality, int effort)
        {
            using var payload = Vp8Encoder.Encode(scope, rgba, Width, Height, quality, effort, CancellationToken.None);
            var decoded = DecodeVp8(payload.WrittenMemory.ToArray(), Width, Height);
            long sum = 0;
            for (var i = 0; i < rgba.Length; i++)
            {
                sum += (rgba[i] - decoded[i]) * (rgba[i] - decoded[i]);
            }

            return (payload.WrittenMemory.Length, 10 * Math.Log10(255.0 * 255.0 * 3 * Width * Height / sum));
        }
    }

    [Fact]
    public void ModeBudgetFitsEveryLossySize()
    {
        Assert.True(Vp8Encoder.TryGetModeBitBudget(Macroblocks(4096, 4096), Vp8Encoder.MaxFirstPartitionSize, out var budget, out var skipFlag));
        Assert.True(skipFlag);
        Assert.True(budget > Macroblocks(4096, 4096) * 30, $"budget: {budget} bits");

        // The largest frames leave the skip flag out to afford the cheapest modes
        Assert.True(Vp8Encoder.TryGetModeBitBudget(Macroblocks(16_383, 16_383), Vp8Encoder.MaxFirstPartitionSize, out _, out skipFlag));
        Assert.False(skipFlag);
    }

    [Fact]
    public void FirstPartitionOverflowDegradesGradually()
    {
        // 1,024 macroblocks whose free modes need a first partition of about 4.5 KB; the limits are scaled down from 512 KiB
        const int Width = 512;
        const int Height = 512;
        var rgba = CreateTexture(Width, Height);
        var free = EncodeVp8(rgba, Width, Height, Vp8Encoder.MaxFirstPartitionSize);
        var freePsnr = LumaPsnr(rgba, DecodeVp8(free, Width, Height));

        // The smallest limit: the cheapest modes everywhere, without the skip flag
        var smallest = GetSmallestFirstPartitionLimit(Macroblocks(Width, Height));
        Assert.True(Vp8Encoder.TryGetModeBitBudget(Macroblocks(Width, Height), smallest, out _, out var skipFlag));
        Assert.False(skipFlag);
        Assert.True(GetFirstPartitionSize(free) > smallest);
        var cheapest = EncodeVp8(rgba, Width, Height, smallest);
        Assert.True(GetFirstPartitionSize(cheapest) <= smallest);
        var cheapestPsnr = LumaPsnr(rgba, DecodeVp8(cheapest, Width, Height));

        // In between, 4x4 prediction is kept where it saves most: the frame is smaller than with the cheapest modes, at the
        // same quality. The frame without limit also codes the segments of its macroblocks, which the limits here have no room for
        var limit = (smallest + GetFirstPartitionSize(free)) / 2;
        Assert.True(Vp8Encoder.TryGetModeBitBudget(Macroblocks(Width, Height), limit, out _, out skipFlag));
        Assert.True(skipFlag);
        var constrained = EncodeVp8(rgba, Width, Height, limit);
        Assert.True(GetFirstPartitionSize(constrained) <= limit);
        Assert.True(GetFirstPartitionSize(constrained) > GetFirstPartitionSize(cheapest));
        var constrainedPsnr = LumaPsnr(rgba, DecodeVp8(constrained, Width, Height));
        var summary = $"{free.Length} bytes at {freePsnr:0.00} dB without limit, {constrained.Length} bytes at {constrainedPsnr:0.00} dB with a {limit}-byte limit, {cheapest.Length} bytes at {cheapestPsnr:0.00} dB with the cheapest modes";
        Assert.True(constrained.Length < cheapest.Length && Math.Abs(constrained.Length - free.Length) < free.Length * 0.02, summary);
        Assert.True(Math.Abs(constrainedPsnr - freePsnr) < 0.25 && Math.Abs(cheapestPsnr - freePsnr) < 0.25, summary);

        // Below the smallest limit, the error names the first partition
        var scope = new AllocationScope(ImageResourceLimits.Default);
        var error = Assert.Throws<UnsupportedImageFeatureException>(() => Vp8Encoder.Encode(scope, rgba, Width, Height, quality: 75, effort: 3, smallest - 1, CancellationToken.None));
        Assert.Contains("first partition", error.Message, StringComparison.Ordinal);
        Console.WriteLine(summary);
    }

    [Theory]
    [InlineData(0, "FAFAA6B7877F5532BC46828CED340095F662F6308D514E269EC7ECE5ADD9D7FF")]
    [InlineData(5, "0E7F103A6DBC1A837C0189510D2C7952C7BA13BC9F3C859EB38A7C5C905472D4")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LossyLevelsOfLargeImagesAreRentedInPooledChunks(int effort, string expectedHash)
    {
        // 12,288 macroblocks: their levels (800 bytes each) do not fit in one buffer that the pool retains
        const int Width = 2048;
        const int Height = 1536;
        var random = new Random(6376);
        var rgba = new byte[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var x = i / 4 % Width;
            var y = i / 4 / Width;
            rgba[i] = (byte)((x * 180 / Width) + random.Next(64));
            rgba[i + 1] = (byte)((y * 180 / Height) + random.Next(64));
            rgba[i + 2] = (byte)(((x + y) / 24) + random.Next(64));
            rgba[i + 3] = 255;
        }

        var pool = new RecordingBufferPool();
        var scope = new AllocationScope(ImageResourceLimits.Default, pool);
        byte[] encoded;
        using (var payload = Vp8Encoder.Encode(scope, rgba, Width, Height, quality: 75, effort, CancellationToken.None))
        {
            encoded = payload.WrittenMemory.ToArray();
        }

        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(encoded)));
        var psnr = LumaPsnr(rgba, DecodeVp8(encoded, Width, Height));
        Assert.True(psnr > 30, $"luma PSNR {psnr:F2} dB");
        Assert.True(pool.LargestCapacity <= SlabPoolOptions.DefaultMaxPooledLength, $"largest buffer: {pool.LargestCapacity} bytes");
        Assert.Equal(0, pool.LiveBuffers);
        Assert.Equal(0, scope.LiveBytes);
    }

    [Fact]
    public void LosslessTokenReserveFitsTheLargestImage()
    {
        // At most 2 bytes per pixel: the parse of a 16,384 x 16,384 image fits in one buffer
        Assert.Equal(536_871_936L, Vp8LEncoder.GetTokenCapacity(16_384 * 16_384) * sizeof(uint));
        Assert.True(Vp8LEncoder.GetTokenCapacity(16_384 * 16_384) * sizeof(uint) <= Array.MaxLength);
    }

    [Theory]
    [InlineData(2, 8, 64, 1)]
    [InlineData(3, 8, 64, 7)]
    [InlineData(3, 10, 512, 64)]
    [InlineData(5, 8, 32, 33)]
    [InlineData(40, 12, 128, 100)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessTripleLinksFindTheMatchesOfTheHashChains(int colors, int hashBits, int depth, int width)
    {
        // Few colors and a small table: long chains, hash collisions, pairs whose third pixel differs. The matches of 3
        // pixels or more found through the triple links are those of the hash chain search, for every minimum length
        const int Count = 20_000;
        var random = new Random(colors * 7919 + hashBits);
        var pixels = new uint[Count];
        for (var i = 0; i < Count; i++)
        {
            pixels[i] = i > 64 && random.Next(4) == 0 ? pixels[i - 1 - random.Next(64)] : (uint)random.Next(colors) * 0x01010101u;
        }

        var head = new uint[1 << hashBits];
        var chains = new uint[Count];
        head.AsSpan().Fill(uint.MaxValue);
        for (var i = 0; i < Count; i++)
        {
            if (i + 1 >= Count)
            {
                chains[i] = uint.MaxValue;
                continue;
            }

            var hash = (int)(((pixels[i] * 0x9E3779B1u) ^ (pixels[i + 1] * 0x85EBCA77u)) >> (32 - hashBits));
            chains[i] = head[hash];
            head[hash] = (uint)i;
        }

        var links = new uint[Count];
        Vp8LEncoder.LinkTriples(pixels, hashBits, new uint[1 << hashBits], links, depth);
        for (var position = 0; position < Count - 3; position++)
        {
            var maxLength = Math.Min(4096, Count - position);
            foreach (var minimum in (ReadOnlySpan<int>)[0, 1, 2, 3, 6])
            {
                var expected = SearchHashChain(pixels, chains, position, width, maxLength, depth, minimum);
                if (expected.Length < 3)
                {
                    expected = (0, 0);
                }

                Assert.Equal(expected, Vp8LEncoder.SearchChain(pixels, links, position, width, maxLength, depth, minimum));
            }
        }

        // The longest match of the first entries of the hash chain of a position that is longer than the minimum
        static (int Distance, int Length) SearchHashChain(uint[] pixels, uint[] chains, int position, int width, int maxLength, int depth, int minimum)
        {
            var bestLength = minimum;
            var bestDistance = 0;
            var candidate = chains[position];
            while (candidate != uint.MaxValue && depth-- > 0 && bestLength < maxLength)
            {
                var distance = position - (int)candidate;
                if (distance != 1 && distance != width)
                {
                    var length = pixels.AsSpan((int)candidate, maxLength).CommonPrefixLength(pixels.AsSpan(position, maxLength));
                    if (length > bestLength)
                    {
                        bestLength = length;
                        bestDistance = distance;
                    }
                }

                candidate = chains[(int)candidate];
            }

            return bestDistance == 0 ? (0, 0) : (bestDistance, bestLength);
        }
    }

    [Theory]
    [InlineData("noise", 1100, 1000, 0)] // more than 2^20 consecutive literals
    [InlineData("noise", 16_384, 3, 5)]
    [InlineData("noise", 257, 129, 9)]
    [InlineData("short-repeats", 509, 67, 0)]
    [InlineData("short-repeats", 509, 67, 3)]
    [InlineData("short-repeats", 509, 67, 9)]
    [InlineData("long-repeats", 300, 200, 5)]
    [InlineData("long-repeats", 300, 200, 9)]
    [InlineData("runs", 5000, 7, 5)] // references longer than 4,096 pixels and taken whole by the second parse
    [InlineData("runs", 5000, 7, 9)]
    [InlineData("single-pixel", 1, 1, 5)]
    [InlineData("single-pixel", 1, 1, 9)]
    public void LosslessTokensRoundTrip(string pattern, int width, int height, int effort)
    {
        var source = CreateArgb(pattern, width, height);
        var argb = source.ToArray();
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var writer = new LsbBitWriter(scope);
        Vp8LEncoder.Encode(scope, writer, argb, width, height, effort, CancellationToken.None);
        writer.Finish();

        var decoded = ReferenceVp8L.Decode(writer.WrittenSpan);
        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
        Assert.True(source.AsSpan().SequenceEqual(decoded.Argb));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LsbBitWriterRejectsWritesAfterDispose(bool counting)
    {
        // A write of a few bits only adds pending bits, and a counting writer never rents: every write still fails
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var writer = counting ? LsbBitWriter.CreateCounter(scope) : new LsbBitWriter(scope);
        writer.WriteBits(1, 3);
        writer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => writer.WriteBits(1, 1));
        Assert.Throws<ObjectDisposedException>(() => writer.WriteBits(0, 0));
        Assert.Throws<ObjectDisposedException>(() => writer.WriteBits(uint.MaxValue, 32));
        Assert.Throws<ObjectDisposedException>(() => writer.Finish());
        Assert.Throws<ObjectDisposedException>(() => writer.WriteAlignedBytes([1, 2]));
        Assert.Throws<ObjectDisposedException>(() => { _ = writer.WrittenSpan; });
        Assert.Throws<ObjectDisposedException>(() => { _ = writer.WrittenMemory; });
        Assert.Equal(0L, scope.LiveBytes);
    }

    [Fact]
    public void LosslessWorkingMemoryIsBounded()
    {
        // Noise is mostly literals, the largest parse, and does not compress. The input stays with the caller: the working
        // memory is the hash chains (4 bytes per pixel), the tokens (at most 2) and the symbols of the tiles of the entropy
        // image, which noise makes the largest (3 bytes per distinct symbol of a tile: 11 per pixel, about 6 for a photograph)
        // with fixed tables of about 1 MiB, then the output (about 4), whose buffer doubles as it grows (12 while it is copied)
        const int Width = 512;
        const int Height = 512;
        var argb = CreateArgb("noise", Width, Height);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var writer = new LsbBitWriter(scope);
        Vp8LEncoder.Encode(scope, writer, argb, Width, Height, effort: 5, CancellationToken.None);
        writer.Finish();

        var peak = scope.GetDiagnostics().PeakLiveBytes;
        Assert.True(peak <= 22L * Width * Height, $"peak live bytes: {peak}");
    }

    [Fact]
    public void LosslessWorkingMemoryIsBoundedAtTheHighestEffort()
    {
        // Effort 9 adds parses (the arrivals, 4 bytes per pixel, not held with the symbols of the tiles) and more candidates
        // to rank (a copy of the image and the state of one encoding into a counting writer): the peak is nearly that of effort 5
        const int Width = 512;
        const int Height = 512;
        foreach (var pattern in new[] { "noise", "long-repeats", "mixed" })
        {
            var argb = CreateArgb(pattern, Width, Height);
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var writer = new LsbBitWriter(scope);
            Vp8LEncoder.Encode(scope, writer, argb, Width, Height, effort: 9, CancellationToken.None);
            writer.Finish();

            var peak = scope.GetDiagnostics().PeakLiveBytes;
            Assert.True(peak <= 24L * Width * Height, $"{pattern}: peak live bytes: {peak}");
        }
    }

    [Theory]
    [InlineData("ramp", "Palette", 0, 3)]
    [InlineData("ramp", "PredictedPalette", 2, 5)]
    [InlineData("ramp", "PredictedPalette", 6, 9)]
    [InlineData("graphics", "Palette", 0, 5)]
    [InlineData("graphics", "PredictedPalette", 4, 5)] // 16 colors or fewer: the predictor applies to the bundled indexes
    [InlineData("graphics", "SubtractGreen", 0, 3)]
    [InlineData("gradient", "Spatial", 2, 5)]
    [InlineData("gradient", "Spatial", 3, 9)]
    [InlineData("gradient", "Spatial", 6, 0)]
    [InlineData("gradient", "SubtractGreen", 0, 9)]
    [InlineData("mixed", "Spatial", 5, 5)]
    [InlineData("mixed", "SubtractGreen", 0, 7)]
    public void LosslessConfigurationsRoundTrip(string pattern, string mode, int bits, int effort)
    {
        const int Width = 157;
        const int Height = 131;
        var source = CreateArgb(pattern, Width, Height);
        var argb = source.ToArray();
        var configuration = new Vp8LConfiguration(Enum.Parse<Vp8LTransformMode>(mode), bits, EntropyPredictors: effort >= 6);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var writer = new LsbBitWriter(scope);
        Vp8LEncoder.Encode(scope, writer, argb, Width, Height, effort, CancellationToken.None, configuration);
        writer.Finish();

        var decoded = ReferenceVp8L.Decode(writer.WrittenSpan);
        Assert.True(source.AsSpan().SequenceEqual(decoded.Argb));

        // Transforms: 0 predictor, 1 color, 2 subtract green (before the predictor only when it makes the residuals cheaper),
        // 3 color indexing
        var structure = ReferenceVp8L.Describe(writer.WrittenSpan);
        int[] spatial = effort >= 3 ? [0, 1] : [0];
        int[] expected = configuration.Mode switch
        {
            Vp8LTransformMode.Palette => [3],
            Vp8LTransformMode.PredictedPalette => [3, 0],
            Vp8LTransformMode.Spatial => Vp8LEncoder.IsSubtractGreenCheaper(source, Width) ? [2, .. spatial] : spatial,
            _ => [2],
        };

        Assert.Equal(expected, structure.Transforms);
        Assert.Equal(expected.Contains(0) ? bits : 0, structure.PredictorBits);
    }

    [Fact]
    public void LosslessEntropyImageSplitsRegionsWithDifferentStatistics()
    {
        // Noise on the left, flat graphics on the right: from effort 3, the two halves get prefix codes of their own
        const int Width = 256;
        const int Height = 192;
        var source = CreateArgb("mixed", Width, Height);
        var sizes = new long[2];
        foreach (var effort in new[] { 2, 3 })
        {
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var writer = new LsbBitWriter(scope);
            Vp8LEncoder.Encode(scope, writer, source.ToArray(), Width, Height, effort, CancellationToken.None, new Vp8LConfiguration(Vp8LTransformMode.SubtractGreen, 0, EntropyPredictors: false));
            writer.Finish();

            Assert.True(source.AsSpan().SequenceEqual(ReferenceVp8L.Decode(writer.WrittenSpan).Argb));
            var structure = ReferenceVp8L.Describe(writer.WrittenSpan);
            if (effort == 2)
            {
                Assert.Equal(1, structure.GroupCount);
            }
            else
            {
                Assert.True(structure.GroupCount > 1, $"groups: {structure.GroupCount}");
                Assert.True(structure.PrefixBits is >= 2 and <= 9, $"prefix bits: {structure.PrefixBits}");
            }

            sizes[effort - 2] = writer.WrittenSpan.Length;
        }

        Assert.True(sizes[1] < sizes[0], $"one group: {sizes[0]} bytes, entropy image: {sizes[1]} bytes");
    }

    [Theory]
    [InlineData(512, 512, 3, "E25F85A39A9ADF2FC6307D7CA3C72278AF79E413333F4330AED3116C415E9F4D")]
    [InlineData(512, 512, 5, "201C78FDB42C585E74DB161AEA7778428D6F4A9676EBEE944F46DCEA25B58E49")]
    [InlineData(512, 512, 7, "12D9ABD05B11C6506FBFBB540FB54F1497FD6F276139EDA9F5086B227E678B10")]
    [InlineData(512, 512, 9, "5236AFFA4FC89ADA24A5C30A462696A01807F4EAAB6E96516BCDD106B213219D")]
    [InlineData(1000, 333, 5, "38D7072996E1B36B82F88982817C76569F511B1D8A93F799A922BA64B78546C2")]
    [InlineData(1000, 333, 9, "C76EAC029F171999E56F9C34590EA991536E1B50B1F31CABCCA4AEB1FF9D1E62")]
    [InlineData(96, 64, 5, "316D38683646E80564A3C3FB5EE2554852AE224A02412B634BCCE07368DA67AD")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessTuningDoesNotChangeTheAlphaPlanes(int width, int height, int effort, string expectedHash)
    {
        // The alpha plane of a lossy frame keeps the choices it was tuned with. Areas of constant values, ramps, soft noise and
        // texture get different prefix code groups, and the constant components occur more than 255 times in the tiles
        var random = new Random(6459);
        var argb = new uint[width * height];
        for (var i = 0; i < argb.Length; i++)
        {
            var x = i % width;
            var y = i / width;
            var area = (((x / 48) * 5) + ((y / 40) * 3)) % 4;
            var alpha = area switch
            {
                0 => 255,
                1 => (x + y) & 0xFF,
                2 => 100 + random.Next(40),
                _ => (x * y / 7) & 0x7F,
            };
            argb[i] = 0xFF000000u | ((uint)alpha << 8);
        }

        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var writer = new LsbBitWriter(scope);
        Vp8LEncoder.EncodeImageStream(scope, writer, argb, width, height, effort, CancellationToken.None);
        writer.Finish();

        Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(writer.WrittenSpan)));
    }

    [Fact]
    public void LosslessEntropyImageUsesSmallTiles()
    {
        // Squares of 8 pixels of noise or of two colors, in no regular order: only tiles of 8 pixels separate them
        const int Width = 256;
        const int Height = 256;
        var noise = CreateArgb("noise", Width, Height);
        var source = new uint[Width * Height];
        for (var i = 0; i < source.Length; i++)
        {
            var square = (uint)((i % Width / 8) + (i / Width / 8 * 57)) * 0x9E3779B1u;
            source[i] = (square >> 31) == 0 ? 0xFF000000u | noise[i] : 0xFF000000u | ((noise[i] & 1) * 0x00FFFFFFu);
        }

        foreach (var effort in new[] { 5, 9 })
        {
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var writer = new LsbBitWriter(scope);
            Vp8LEncoder.Encode(scope, writer, source.ToArray(), Width, Height, effort, CancellationToken.None, new Vp8LConfiguration(Vp8LTransformMode.SubtractGreen, 0, EntropyPredictors: false, Flat: false));
            writer.Finish();

            Assert.True(source.AsSpan().SequenceEqual(ReferenceVp8L.Decode(writer.WrittenSpan).Argb));
            var structure = ReferenceVp8L.Describe(writer.WrittenSpan);
            Assert.Equal(3, structure.PrefixBits);
            Assert.True(structure.GroupCount > 1, $"groups: {structure.GroupCount}");
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessSmoothPhotographsAreNotParsedAsGraphics()
    {
        // A dark gradient with a little noise: most pixels repeat a neighbor, but the residuals of the predictor are cheaper as
        // literals than as the short references a search finds. Classified as flat or not, the parses are compared
        const int Width = 256;
        const int Height = 256;
        var random = new Random(3);
        var source = new uint[Width * Height];
        for (var i = 0; i < source.Length; i++)
        {
            var level = (uint)((i / Width / 8) + (random.Next(8) == 0 ? 1 : 0));
            source[i] = 0xFF000000u | (level * 0x010101u);
        }

        var flat = EncodeSize(flat: true);
        var photograph = EncodeSize(flat: false);
        Assert.True(flat <= photograph * 1.01, $"flat: {flat} bits, photograph: {photograph} bits");

        long EncodeSize(bool flat)
        {
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var counter = LsbBitWriter.CreateCounter(scope);
            Vp8LEncoder.Encode(scope, counter, source.ToArray(), Width, Height, effort: 5, CancellationToken.None, new Vp8LConfiguration(Vp8LTransformMode.Spatial, 4, EntropyPredictors: false, flat));
            return counter.BitCount;
        }
    }

    [Theory]
    [InlineData("alpha-ramp", "Palette")] // 256 colors along a smooth ramp: predicting the indexes or the colors wins
    [InlineData("blocks", "Spatial")] // flat blocks of 300 colors: the pixels as they are win
    public void LosslessRankingAvoidsTheFixedChoiceWhenItIsLarger(string pattern, string fixedMode)
    {
        const int Width = 256;
        const int Height = 128;
        var source = CreateArgb(pattern, Width, Height);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        var ranked = Vp8LEncoder.RankConfigurations(scope, source, Width, Height, effort: 5, CancellationToken.None);
        Assert.NotEqual(Enum.Parse<Vp8LTransformMode>(fixedMode), ranked[0].Mode);

        var chosen = EncodeSize(ranked[0]);
        var fixedChoice = EncodeSize(new Vp8LConfiguration(Enum.Parse<Vp8LTransformMode>(fixedMode), 5, EntropyPredictors: false));
        Assert.True(chosen < fixedChoice, $"{ranked[0]}: {chosen} bits, {fixedMode}: {fixedChoice} bits");

        long EncodeSize(Vp8LConfiguration configuration)
        {
            using var counter = LsbBitWriter.CreateCounter(scope);
            Vp8LEncoder.Encode(scope, counter, source.ToArray(), Width, Height, effort: 5, CancellationToken.None, configuration);
            return counter.BitCount;
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessSubtractGreenOnlyWhenItMakesTheResidualsCheaper()
    {
        const int Width = 96;
        const int Height = 64;
        var random = new Random(42);
        var gray = new uint[Width * Height];
        var independent = new uint[Width * Height];
        for (var i = 0; i < gray.Length; i++)
        {
            // Gray: red and blue follow green exactly; independent: smooth red and blue ramps, noise in green
            var level = (uint)(((i % Width) + (i / Width)) * 2 + random.Next(16)) & 0xFF;
            gray[i] = 0xFF000000u | (level * 0x010101u);
            independent[i] = 0xFF000000u | ((uint)(i % Width) << 16) | ((uint)random.Next(256) << 8) | (uint)(i / Width);
        }

        Assert.True(Vp8LEncoder.IsSubtractGreenCheaper(gray, Width));
        Assert.False(Vp8LEncoder.IsSubtractGreenCheaper(independent, Width));
        Assert.True(Vp8LEncoder.IsSubtractGreenCheaper(gray.AsSpan(0, Width), Width)); // a single row: nothing to measure

        // The spatial mode is forced, as a color table can be chosen for the gray image. The decision is the one of the efforts
        // below 3: from effort 3, the sizes with and without subtract green are compared instead
        foreach (var (pixels, subtractGreen) in new[] { (gray, true), (independent, false) })
        {
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var writer = new LsbBitWriter(scope);
            Vp8LEncoder.Encode(scope, writer, pixels.ToArray(), Width, Height, effort: 2, CancellationToken.None, new Vp8LConfiguration(Vp8LTransformMode.Spatial, 4, EntropyPredictors: false, Flat: false));
            writer.Finish();

            Assert.True(pixels.AsSpan().SequenceEqual(ReferenceVp8L.Decode(writer.WrittenSpan).Argb));
            Assert.Equal(subtractGreen, ReferenceVp8L.Describe(writer.WrittenSpan).Transforms.Contains(2));
        }
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessPhotographsSearchFarReferencesFromEffort5(int effort, bool farReferences)
    {
        // Rows of noise (not flat: no pixel repeats a neighbor), each a copy of the row 64 rows above it, too far to take the
        // image for repeated tiles: below effort 5, the parse of an image that is not flat only tries the left and top
        // neighbors, then the hash chains find the copies
        const int Width = 160;
        const int Height = 384;
        var random = new Random(7);
        var argb = new uint[Width * Height];
        for (var i = 0; i < argb.Length; i++)
        {
            argb[i] = i < 64 * Width ? 0xFF000000u | (uint)random.Next(1 << 24) : argb[i - (64 * Width)];
        }

        var scope = new AllocationScope(ImageResourceLimits.Default);
        var ranked = Vp8LEncoder.RankConfigurations(scope, argb, Width, Height, effort, CancellationToken.None);
        Assert.False(ranked[0].Flat);

        using var counter = LsbBitWriter.CreateCounter(scope);
        Vp8LEncoder.Encode(scope, counter, argb.ToArray(), Width, Height, effort, CancellationToken.None, ranked[0]);

        // The 64 rows of noise cost about 24 bits per pixel; the copies almost nothing
        var bitsPerPixel = (double)counter.BitCount / argb.Length;
        Assert.Equal(farReferences, bitsPerPixel < 6);
    }

    [Theory]
    [InlineData(1, 3000, 64, 128)]
    [InlineData(40, 3000, 64, 128)]
    [InlineData(40, 3000, 512, int.MaxValue)]
    [InlineData(100, 20_000, 64, 128)]
    [InlineData(100, 20_000, 64, 2048)]
    [InlineData(100, 20_000, 32, int.MaxValue)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessChainMatchesAreTheOnesOfASearchAtEveryPixel(int width, int count, int depth, int commitLength)
    {
        // Runs longer than the longest match (4,096 pixels), copies and noise: the lengths known from the previous pixel must
        // be the ones of a comparison of the pixels
        var random = new Random(count + depth);
        var pixels = new uint[count];
        for (var i = 0; i < count;)
        {
            var run = Math.Min(count - i, random.Next(12) == 0 ? random.Next(200, 9000) : random.Next(1, 40));
            var distance = random.Next(3) switch { 0 => 1, 1 => width, _ => random.Next(1, 500) };
            for (var end = i + run; i < end; i++)
            {
                pixels[i] = i < distance || (run < 200 && random.Next(25) == 0) ? (uint)random.Next(6) : pixels[i - distance];
            }
        }

        const int HashBits = 10;
        var links = new uint[count];
        Vp8LEncoder.LinkTriples(pixels, HashBits, new uint[1 << HashBits], links, depth);
        var actual = new uint[count];
        Vp8LEncoder.FindChainMatches(pixels, width, links, depth, commitLength, actual, CancellationToken.None);

        var expected = new uint[count];
        var chain = (Distance: 0, Length: 0);
        for (var position = 0; position <= count - 3; position++)
        {
            var neighbors = Math.Max(GetLength(position, 1), width > 1 ? GetLength(position, width) : 0);
            if (chain.Length > 16)
            {
                chain.Length = GetLength(position, chain.Distance);
            }
            else if (neighbors >= 16)
            {
                chain.Length = 0;
            }
            else
            {
                chain = Vp8LEncoder.SearchChain(pixels, links, position, width, Math.Min(4096, count - position), depth, neighbors);
            }

            if (chain.Length >= 3)
            {
                expected[position] = ((uint)(chain.Length - 1) << 20) | (uint)(chain.Distance - 1);
            }

            var longest = Math.Max(neighbors, chain.Length);
            if (longest >= commitLength)
            {
                position += longest - 1;
                chain.Length = Math.Max(0, chain.Length - (longest - 1));
            }
        }

        Assert.Contains(expected, match => match != 0);
        Assert.Equal(expected, actual);

        int GetLength(int position, int distance)
        {
            var maxLength = Math.Min(4096, count - position);
            return distance > position ? 0 : pixels.AsSpan(position - distance, maxLength).CommonPrefixLength(pixels.AsSpan(position, maxLength));
        }
    }

    [Fact]
    public void LosslessRankingMeasuresTheCandidatesThatCanWin()
    {
        var plain = new Vp8LConfiguration(Vp8LTransformMode.SubtractGreen, 0, EntropyPredictors: false);
        Vp8LConfiguration[] candidates = [Tiles(2, true), Tiles(2, false), Tiles(3, true), Tiles(3, false), Tiles(4, true), Tiles(4, false), Tiles(5, true), Tiles(5, false), plain];

        // The predictor is more than 8 % larger than the pixels: its other candidates are left out
        Assert.Equal([plain, Tiles(3, true)], Rank(closePercent: 0, (plain, 1000), (Tiles(3, true), 1081)));
        Assert.Equal([plain, Tiles(3, true), Tiles(3, false), Tiles(4, true), Tiles(2, true)], Rank(closePercent: 0, (plain, 1000), (Tiles(3, true), 1080), (Tiles(3, false), 1090), (Tiles(4, true), 1085), (Tiles(2, true), 1085)));

        // The first tiles choose subtract green for the others, and the tiles get larger while the output is smaller
        Assert.Equal([plain, Tiles(3, true), Tiles(3, false), Tiles(4, false), Tiles(5, false)], Rank(closePercent: 0, (plain, 1000), (Tiles(3, true), 810), (Tiles(3, false), 800), (Tiles(4, false), 790), (Tiles(5, false), 795)));

        // unless they are close: the largest tiles and the other choice of subtract green on the best tiles are measured
        Assert.Equal([plain, Tiles(3, true), Tiles(3, false), Tiles(4, false), Tiles(5, false), Tiles(2, false), Tiles(5, true)], Rank(closePercent: 2, (plain, 1000), (Tiles(3, true), 810), (Tiles(3, false), 800), (Tiles(4, false), 801), (Tiles(5, false), 790), (Tiles(2, false), 805), (Tiles(5, true), 780)));
        Assert.Equal([plain, Tiles(3, true), Tiles(3, false), Tiles(4, false), Tiles(2, false)], Rank(closePercent: 2, (plain, 1000), (Tiles(3, true), 900), (Tiles(3, false), 800), (Tiles(4, false), 850), (Tiles(2, false), 790)));

        static Vp8LConfiguration Tiles(int bits, bool subtractGreen) => new(Vp8LTransformMode.Spatial, bits, EntropyPredictors: false, SubtractGreen: subtractGreen);

        Vp8LConfiguration[] Rank(int closePercent, params (Vp8LConfiguration Configuration, long Size)[] known)
        {
            var sizes = new long[candidates.Length];
            sizes.AsSpan().Fill(long.MaxValue);
            var order = new List<Vp8LConfiguration>();
            for (var i = Vp8LEncoder.GetNextCandidate(candidates, sizes, closePercent); i >= 0; i = Vp8LEncoder.GetNextCandidate(candidates, sizes, closePercent))
            {
                order.Add(candidates[i]);
                sizes[i] = known.Single(item => item.Configuration == candidates[i]).Size;
            }

            return [.. order];
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessRepeatedTilesAreParsedAsGraphics()
    {
        // Tiles of noise: no pixel repeats a neighbor, and the pixels as they are win
        const int Width = 256;
        const int Height = 128;
        var random = new Random(11);
        var tile = Enumerable.Range(0, 32 * 32).Select(_ => 0xFF000000u | (uint)random.Next(1 << 24)).ToArray();
        var tiles = Enumerable.Range(0, Width * Height).Select(i => tile[(i / Width % 32 * 32) + (i % Width % 32)]).ToArray();
        var noise = Enumerable.Range(0, Width * Height).Select(_ => 0xFF000000u | (uint)random.Next(1 << 24)).ToArray();
        Assert.True(Vp8LEncoder.IsRepeated(tiles));
        Assert.False(Vp8LEncoder.IsRepeated(noise));
        Assert.False(Vp8LEncoder.IsRepeated([0xFF000000u, 0xFF000001u]));

        var scope = new AllocationScope(ImageResourceLimits.Default);
        var best = Vp8LEncoder.RankConfigurations(scope, tiles, Width, Height, effort: 5, CancellationToken.None)[0];
        Assert.Equal(new Vp8LConfiguration(Vp8LTransformMode.SubtractGreen, 0, EntropyPredictors: false, Flat: true), best);
        using var writer = new LsbBitWriter(scope);
        Vp8LEncoder.Encode(scope, writer, tiles.ToArray(), Width, Height, effort: 5, CancellationToken.None, best);
        writer.Finish();
        Assert.True(writer.WrittenSpan.Length < tile.Length * 3 * 1.3, $"{writer.WrittenSpan.Length} bytes");
        Assert.True(tiles.AsSpan().SequenceEqual(ReferenceVp8L.Decode(writer.WrittenSpan).Argb));
    }

    [Fact]
    public void LosslessSmoothedCountsKeepTheUsedSymbols()
    {
        uint[] close = [10, 11, 9, 10, 12, 0, 0, 0];
        Vp8LEncoder.SmoothCounts(close);
        Assert.Equal([10u, 10u, 10u, 10u, 10u, 0u, 0u, 0u], close);

        // Runs of equal counts are already cheap, and counts that are far apart keep their own codes
        uint[] runs = [5, 5, 5, 5, 5, 5, 5, 0, 0, 0, 0, 0, 900, 1, 300];
        var copy = runs.ToArray();
        Vp8LEncoder.SmoothCounts(copy);
        Assert.Equal(runs, copy);

        uint[] zeros = [0, 0, 0];
        Vp8LEncoder.SmoothCounts(zeros);
        Assert.Equal([0u, 0u, 0u], zeros);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(5000)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LosslessDrawingsAreNotLargerAtHigherEfforts(int colorCount)
    {
        // Shapes with soft edges that repeat, over a background: what every tool of the efforts works on
        const int Width = 181;
        const int Height = 127;
        var random = new Random(colorCount);
        var colors = Enumerable.Range(0, colorCount).Select(i => ((uint)random.Next(200, 256) << 24) | (uint)random.Next(1 << 24)).ToArray();
        var argb = new uint[Width * Height];
        for (var i = 0; i < argb.Length; i++)
        {
            var (y, x) = Math.DivRem(i, Width);
            var distance = Math.Sqrt(Math.Pow((x % 45) - 22, 2) + Math.Pow((y % 40) - 20, 2));
            var level = Math.Clamp((18 - distance) / 3, 0, 1);
            argb[i] = colors[(int)((level * (colorCount - 1) * (1 + (x / 45 % 3))) / 3)];
        }

        var smallest = int.MaxValue;
        for (var effort = 0; effort <= 9; effort++)
        {
            var scope = new AllocationScope(ImageResourceLimits.Default);
            using var writer = new LsbBitWriter(scope);
            Vp8LEncoder.Encode(scope, writer, argb.ToArray(), Width, Height, effort, CancellationToken.None);
            writer.Finish();
            Assert.True(argb.AsSpan().SequenceEqual(ReferenceVp8L.Decode(writer.WrittenSpan).Argb), $"Effort {effort}");
            if (effort >= 5)
            {
                Assert.True(writer.WrittenSpan.Length <= (smallest * 1.02) + 8, $"Effort {effort}: {writer.WrittenSpan.Length} bytes instead of {smallest}");
                smallest = Math.Min(smallest, writer.WrittenSpan.Length);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(9)]
    public void LosslessSinglePixelHasNoColorTable(int effort)
    {
        using var image = Image.ImportPixelBytes<Rgba32>([10, 20, 30, 255], 1, 1);
        using var stream = new MemoryStream();
        image.Save(stream, new WebPEncoder { Effort = effort });
        Assert.Equal(32, stream.Length);

        using var decoded = Image.Load<Rgba32>(stream.ToArray());
        Assert.Equal(new Rgba32(10, 20, 30, 255), decoded.Frames[0][0, 0]);
    }

    [Fact]
    public void LosslessCandidatesFollowTheEffortAndTheImage()
    {
        // Below effort 3: one fixed choice
        Assert.Equal([new Vp8LConfiguration(Vp8LTransformMode.Palette, 0, false)], Vp8LEncoder.GetCandidates(2, 200, flat: true));
        Assert.Equal([new Vp8LConfiguration(Vp8LTransformMode.Spatial, 6, false)], Vp8LEncoder.GetCandidates(0, 257, flat: true));

        // 16 colors or fewer: bundled color indexing below effort 7
        Assert.Equal([new Vp8LConfiguration(Vp8LTransformMode.Palette, 0, false)], Vp8LEncoder.GetCandidates(5, 16, flat: true));
        Assert.Contains(Vp8LEncoder.GetCandidates(7, 16, flat: true), c => c.Mode == Vp8LTransformMode.Spatial);

        // The pixels as they are only for flat images
        Assert.DoesNotContain(Vp8LEncoder.GetCandidates(5, 257, flat: false), c => c.Mode == Vp8LTransformMode.SubtractGreen);
        Assert.Contains(Vp8LEncoder.GetCandidates(5, 257, flat: true), c => c.Mode == Vp8LTransformMode.SubtractGreen);

        // Predictor tiles of 64, 32 and 16 pixels below effort 3, then several sizes, each with and without subtract green
        Assert.Equal([new Vp8LConfiguration(Vp8LTransformMode.Spatial, 5, false, Flat: false)], Vp8LEncoder.GetCandidates(1, 257, flat: false));
        Assert.Equal([new Vp8LConfiguration(Vp8LTransformMode.Spatial, 4, false, Flat: false)], Vp8LEncoder.GetCandidates(2, 257, flat: false));
        Assert.Equal([(3, true), (3, false)], GetSpatialCandidates(3));
        Assert.Equal([(2, true), (2, false), (3, true), (3, false), (4, true), (4, false), (5, true), (5, false)], GetSpatialCandidates(5));
        Assert.Equal(Vp8LEncoder.GetCandidates(5, 257, flat: false), Vp8LEncoder.GetCandidates(9, 257, flat: false));

        // The alpha plane of a lossy frame keeps its candidates: at effort 9, four tile sizes, each with both predictor criteria
        var spatial = Vp8LEncoder.GetCandidates(9, 257, flat: false, alphaPlane: true);
        Assert.HasCount(8, spatial);
        Assert.All(spatial, c => Assert.Equal(Vp8LTransformMode.Spatial, c.Mode));
        Assert.Equal([new Vp8LConfiguration(Vp8LTransformMode.Spatial, 5, true, Flat: false)], Vp8LEncoder.GetCandidates(6, 257, flat: false, alphaPlane: true));

        static (int Bits, bool? SubtractGreen)[] GetSpatialCandidates(int effort)
            => [.. Vp8LEncoder.GetCandidates(effort, 257, flat: false).Select(c => (c.TransformBits, c.SubtractGreen))];
    }

    [Fact]
    public void CountingBitWriterMeasuresTheStreamWithoutStoringIt()
    {
        const int Width = 120;
        const int Height = 90;
        var source = CreateArgb("mixed", Width, Height);
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var writer = new LsbBitWriter(scope);
        using var counter = LsbBitWriter.CreateCounter(scope);
        Vp8LEncoder.Encode(scope, writer, source.ToArray(), Width, Height, effort: 5, CancellationToken.None);
        Vp8LEncoder.Encode(scope, counter, source.ToArray(), Width, Height, effort: 5, CancellationToken.None);
        Assert.Equal(writer.BitCount, counter.BitCount);

        writer.Finish();
        counter.Finish();
        Assert.Equal(writer.Length, counter.Length);
        Assert.True(counter.WrittenSpan.IsEmpty);
    }

    public static TheoryData<string, int> OptimizedFrameCases()
    {
        var data = new TheoryData<string, int>();
        foreach (var name in DeltaFrameAnimations.Names)
        {
            data.Add(name, 0);
            data.Add(name, 5);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OptimizedFrameCases))]
    public void OptimizedFramesReproduceEveryDisplayedFrame(string name, int effort)
    {
        using var image = DeltaFrameAnimations.Create(name);
        var data = Encode(image, new WebPEncoder { OptimizeFrames = true, Effort = effort });
        var reader = ReferenceWebP.Parse(data);
        Assert.Equal(3, reader.Animation!.LoopCount);
        Assert.Equal(image.Frames.Count, reader.Frames.Count);
        Assert.Equal((0, 0, image.Width, image.Height, false), (reader.Frames[0].X, reader.Frames[0].Y, reader.Frames[0].Width, reader.Frames[0].Height, reader.Frames[0].AlphaBlend));
        var displayed = reader.ComposeDisplayedFrames();
        using var decoded = Image.Load<Rgba32>(data);
        for (var i = 0; i < image.Frames.Count; i++)
        {
            Assert.Equal(50 * (i + 1), reader.Frames[i].DurationMilliseconds);
            var expected = DeltaFrameAnimations.GetPixels(image.Frames[i]);
            Assert.Equal(expected, displayed[i].Span.ToArray());
            Assert.Equal(expected, DeltaFrameAnimations.GetPixels(decoded.Frames[i]));
        }
    }

    [Fact]
    public void OptimizedFramesBlendTheRegionThatChanges()
    {
        // A sprite moves over a background that does not change: the old and the new place of the sprite, blended over the
        // canvas (the background inside the region is transparent), at even coordinates
        using var image = DeltaFrameAnimations.Create("sprite-opaque");
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { OptimizeFrames = true }));
        for (var i = 1; i < reader.Frames.Count; i++)
        {
            var frame = reader.Frames[i];
            var left = (3 * i) & ~1;
            var top = (4 + i) & ~1;
            Assert.Equal((left, top, (3 * i) + 9 - left, 10 + i - top, true, false), (frame.X, frame.Y, frame.Width, frame.Height, frame.AlphaBlend, reader.Frames[i - 1].DisposeToBackground));
        }
    }

    [Fact]
    public void OptimizedFramesDisposeASpriteOnATransparentCanvas()
    {
        using var image = DeltaFrameAnimations.Create("sprite-transparent");
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { OptimizeFrames = true }));
        for (var i = 1; i < reader.Frames.Count; i++)
        {
            // "Dispose to the background color" clears the previous sprite: the region is the new sprite, at even coordinates
            var frame = reader.Frames[i];
            Assert.True(reader.Frames[i - 1].DisposeToBackground);
            Assert.Equal(((3 + (3 * i)) & ~1, (5 + i) & ~1), (frame.X, frame.Y));
            Assert.Equal((3 + (3 * i) + 6, 5 + i + 5), (frame.X + frame.Width, frame.Y + frame.Height));
        }

        Assert.False(reader.Frames[^1].DisposeToBackground);
    }

    [Theory]
    [InlineData(WebPCompression.Lossless)]
    [InlineData(WebPCompression.Lossy)]
    public void OptimizedFramesWithTransparentPixelsOutsideTheRegionsAreFlagged(WebPCompression compression)
    {
        // An opaque frame, then an opaque sprite on a transparent canvas: no region has a transparent pixel, but the displayed
        // frames do, and some decoders ignore the transparency of a file whose VP8X chunk does not have the alpha flag
        using var image = new Image<Rgba32>(32, 32);
        for (var i = 0; i < 3; i++)
        {
            var frame = i == 0 ? image.Frames[0] : image.AppendFrame();
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    var isOpaque = i == 0 || (x >= 8 * i && x < (8 * i) + 8 && y is >= 8 and < 16);
                    frame[x, y] = isOpaque ? new Rgba32(200, 100, 50, 255) : default;
                }
            }
        }

        var data = Encode(image, new WebPEncoder { OptimizeFrames = true, Compression = compression });
        Assert.Equal("VP8X"u8.ToArray(), data[12..16]);
        Assert.Equal(0x12, data[20]);
        Assert.True(Image.Identify(data).MayHaveTransparency);
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(default, decoded.Frames[1][0, 0]);
    }

    [Fact]
    public void OptimizedFramesReplaceTheCanvasWhereBlendingIsNotExact()
    {
        // Translucent pixels: the blending of decoders rounds, so the regions replace the canvas
        using var image = DeltaFrameAnimations.Create("translucent");
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { OptimizeFrames = true }));
        Assert.All(reader.Frames, frame => Assert.False(frame.AlphaBlend));
        Assert.All(reader.Frames.Skip(1), frame => Assert.True(frame.Width < image.Width));
    }

    [Fact]
    public void OptimizedFramesWriteUnchangedFramesAsOneTransparentPixel()
    {
        using var image = DeltaFrameAnimations.Create("unchanged");
        var reader = ReferenceWebP.Parse(Encode(image, new WebPEncoder { OptimizeFrames = true }));
        foreach (var i in new[] { 2, 4 })
        {
            var frame = reader.Frames[i];
            Assert.Equal((0, 0, 1, 1, true), (frame.X, frame.Y, frame.Width, frame.Height, frame.AlphaBlend));
            Assert.Equal([0, 0, 0, 0], reader.DecodeFrame(i).Span.ToArray());
            Assert.Equal(50 * (i + 1), frame.DurationMilliseconds);
        }
    }

    [Theory]
    [InlineData("sprite-opaque")]
    [InlineData("blink")]
    [InlineData("transitions")]
    public void LossyOptimizedFramesKeepTheAlphaExactAndTheColorsClose(string name)
    {
        using var image = DeltaFrameAnimations.Create(name);
        var encoder = new WebPEncoder { Compression = WebPCompression.Lossy, Quality = 90, OptimizeFrames = true };
        var data = Encode(image, encoder);
        var reader = ReferenceWebP.Parse(data);
        Assert.All(reader.Frames, frame => Assert.False(frame.IsLossless));
        using var decoded = Image.Load<Rgba32>(data);
        using var full = Image.Load<Rgba32>(Encode(image, new WebPEncoder { Compression = WebPCompression.Lossy, Quality = 90 }));
        for (var i = 0; i < image.Frames.Count; i++)
        {
            var expected = DeltaFrameAnimations.GetPixels(image.Frames[i]);
            var actual = DeltaFrameAnimations.GetPixels(decoded.Frames[i]);
            for (var p = 3; p < expected.Length; p += 4)
            {
                Assert.Equal(expected[p], actual[p]);
            }

            // A pixel that does not change keeps the decoded color of an earlier frame: the quality stays close to the one of
            // full frames
            var psnr = VisibleLumaPsnr(expected, actual);
            var fullPsnr = VisibleLumaPsnr(expected, DeltaFrameAnimations.GetPixels(full.Frames[i]));
            Assert.True(psnr >= Math.Min(fullPsnr, 40) - 2, $"{name} frame {i}: luma PSNR {psnr:F2} dB, {fullPsnr:F2} dB with full frames");
        }
    }

    [Fact]
    public async Task OptimizedFramesStreamFromAWriter()
    {
        using var image = DeltaFrameAnimations.Create("transitions");
        var encoder = new WebPEncoder { OptimizeFrames = true };
        var stream = new TestOutputStream { Seekable = true, AllowPatching = true };
        await using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(image.Width, image.Height) { Encoder = encoder, Animation = image.Animation }))
        {
            foreach (var frame in image.Frames)
            {
                await writer.WriteFrameAsync(frame, XunitCancellationToken);
            }

            await writer.CompleteAsync(XunitCancellationToken);
        }

        Assert.Equal(Encode(image, encoder), stream.ToArray());
    }

    [Fact]
    public void OptimizeFramesDoesNotChangeStillImages()
    {
        using var image = CreateImage(9, 7, seed: 3, transparent: true);
        Assert.Equal(Encode(image, new WebPEncoder()), Encode(image, new WebPEncoder { OptimizeFrames = true }));
    }

    /// <summary>The PSNR of the BT.601 luma of the pixels that are not fully transparent.</summary>
    private static double VisibleLumaPsnr(byte[] expected, byte[] actual)
    {
        double squares = 0;
        var count = 0;
        for (var i = 0; i < expected.Length; i += 4)
        {
            if (expected[i + 3] == 0)
                continue;

            var difference = (0.299 * (expected[i] - actual[i])) + (0.587 * (expected[i + 1] - actual[i + 1])) + (0.114 * (expected[i + 2] - actual[i + 2]));
            squares += difference * difference;
            count++;
        }

        return squares == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 * count / squares);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static uint[] CreateArgb(string pattern, int width, int height)
    {
        var random = new Random(width ^ (height << 16));
        var argb = new uint[width * height];
        uint[] colors = [0xFFFAFAFA, 0xFF1E1E1E, 0xFFDC2828, 0xFF2878DC, 0xFFFAC81E, 0xFF3CAA50];
        var tile = new uint[300];
        for (var i = 0; i < tile.Length; i++)
        {
            tile[i] = 0xFF000000u | (uint)random.Next(1 << 24);
        }

        for (var i = 0; i < argb.Length; i++)
        {
            var x = i % width;
            var y = i / width;
            argb[i] = pattern switch
            {
                "noise" or "single-pixel" => (uint)random.Next() | ((uint)random.Next(2) << 31),

                // Runs of 3 or 4 repeated colors between new ones: alternating literals and short backward references
                "short-repeats" => i % 7 < 3 ? (uint)random.Next() : argb[i - 3 - (i % 7 == 6 ? 1 : 0)],
                "long-repeats" => i < width || i % 97 == 0 ? (uint)random.Next() : argb[i - width],
                "runs" => (uint)(i / 6000) * 0x01030507u,

                // 120 colors along a ramp that shifts every 3 rows
                "ramp" => 0xFF000000u | ((uint)(((x + (y / 3)) / 6) % 120) * 0x020103u),

                // 6 flat colors: blocks, lines and glyph-like dots
                "graphics" => colors[(x / 16) + (y / 12) % 5 == 1 ? 2 + (x / 16 % 4) : y % 24 < 12 && x % 9 < 6 && (x / 9 + y / 24) % 3 != 0 ? 1 : 0],
                "gradient" => 0xFF000000u | ((uint)(x * 255 / (width - 1)) << 16) | ((uint)(y * 255 / (height - 1)) << 8) | (uint)((x + y) & 0xFF),
                "mixed" => x < width / 2 ? 0xFF000000u | (uint)random.Next(1 << 24) : colors[(x / 9 + y / 24) % 3 == 0 ? 1 : 0],
                "alpha-ramp" => 0x001E78DCu | ((uint)(x * 255 / (width - 1)) << 24),
                "blocks" => tile[(((x / 16) * 7) + ((y / 16) * 13)) % 300],
                _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
            };
        }

        return argb;
    }

    private static int Macroblocks(int width, int height) => ((width + 15) / 16) * ((height + 15) / 16);

    /// <summary>The smallest first partition in which the cheapest modes of every macroblock fit.</summary>
    private static int GetSmallestFirstPartitionLimit(int macroblocks)
    {
        var limit = 1;
        while (!Vp8Encoder.TryGetModeBitBudget(macroblocks, limit, out _, out _))
        {
            limit++;
        }

        return limit;
    }

    private static byte[] EncodeVp8(byte[] rgba, int width, int height, int maxFirstPartitionSize)
    {
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var payload = Vp8Encoder.Encode(scope, rgba, width, height, quality: 75, effort: 3, maxFirstPartitionSize, CancellationToken.None);
        return payload.WrittenMemory.ToArray();
    }

    /// <summary>The first-partition size of the frame tag (RFC 6386 section 9.1).</summary>
    private static int GetFirstPartitionSize(byte[] vp8) => (vp8[0] | (vp8[1] << 8) | (vp8[2] << 16)) >> 5;

    private static byte[] DecodeVp8(byte[] vp8, int width, int height)
    {
        var padded = vp8.Length + (vp8.Length & 1);
        var file = new byte[20 + padded];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(file.Length - 8));
        "WEBPVP8 "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)vp8.Length);
        vp8.CopyTo(file, 20);
        using var image = Image.Load<Rgba32>(file);
        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        return GetBytes(image);
    }

    private static double LumaPsnr(byte[] expected, byte[] actual)
    {
        double squares = 0;
        for (var i = 0; i < expected.Length; i += 4)
        {
            var difference = (0.299 * (expected[i] - actual[i])) + (0.587 * (expected[i + 1] - actual[i + 1])) + (0.114 * (expected[i + 2] - actual[i + 2]));
            squares += difference * difference;
        }

        return 10 * Math.Log10(255.0 * 255.0 * (expected.Length / 4) / squares);
    }

    /// <summary>Oriented stripes of varying angle and period, with soft circles: detail that 4x4 prediction codes well.</summary>
    private static byte[] CreateTexture(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var angle = (x / 64 * 0.7) + (y / 64 * 1.3);
                var stripes = Math.Sin(((x * Math.Cos(angle)) + (y * Math.Sin(angle))) * (0.3 + ((x + y) % 5 * 0.1)));
                var circles = Math.Cos(Math.Sqrt(((x - 200) * (x - 200)) + ((y - 150) * (y - 150))) * 0.15);
                var i = ((y * width) + x) * 4;
                rgba[i] = (byte)(128 + (90 * stripes));
                rgba[i + 1] = (byte)(128 + (60 * circles) + (30 * stripes));
                rgba[i + 2] = (byte)(128 - (70 * stripes * circles));
                rgba[i + 3] = 255;
            }
        }

        return rgba;
    }

    private static byte[] Encode(Image image, WebPEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] GetBytes(Image image, int frame = 0)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.Frames[frame].CopyPixelBytesTo(bytes);
        return bytes;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Image<Rgba32> CreateImage(int width, int height, int seed, bool transparent)
    {
        ReadOnlySpan<byte> alphas = [0, 255, 128, 1, 254];
        var random = new Random(seed);
        var pixels = new Rgba32[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var alpha = transparent ? alphas[i % alphas.Length] : (byte)255;
            pixels[i] = new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), alpha);
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }

    private static Image<Rgba32> CreateGradient(int width, int height)
    {
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = new Rgba32((byte)(x * 255 / (width - 1)), (byte)(255 - (y * 255 / (height - 1))), (byte)((x + y) * 3), 255);
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }

    /// <summary>Saturated stripes of 1 to 4 pixels over colored backgrounds, like colored text and chart lines.</summary>
    private static Image<Rgba32> CreateColoredStripes(int width, int height, bool transparent)
    {
        Rgba32[] colors = [new(255, 0, 0, 255), new(0, 0, 255, 255), new(0, 255, 0, 255), new(255, 255, 0, 255), new(255, 0, 255, 255), new(0, 255, 255, 255), new(255, 255, 255, 255), new(0, 0, 0, 255)];
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var band = y / 8;
                var background = colors[(band + 3) % colors.Length];
                var pixel = ((x + band) % (3 + (band % 4))) < 2 ? colors[(x / (1 + (band % 4))) % colors.Length] : background;
                if (transparent && (x + y) % 7 == 0)
                {
                    pixel = new Rgba32(pixel.R, pixel.G, pixel.B, (byte)((x * 37) % 256));
                }

                pixels[(y * width) + x] = pixel;
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }

    /// <summary>An opaque disc fading to transparency (alpha ramps) over a gradient.</summary>
    private static Image<Rgba32> CreateSoftMask(int width, int height)
    {
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var distance = Math.Sqrt(Math.Pow(x - (width / 2.0), 2) + Math.Pow(y - (height / 2.0), 2));
                var alpha = (byte)Math.Clamp((28 - distance) * 13, 0, 255);
                pixels[(y * width) + x] = new Rgba32((byte)(x * 2), (byte)(y * 3), 128, alpha);
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }

    private static Image<Rgba32> CreateAnimation(int frameCount)
    {
        var image = CreateImage(4, 4, seed: 100, transparent: false);
        for (var i = 1; i < frameCount; i++)
        {
            using var frame = CreateImage(4, 4, seed: 100 + i, transparent: false);
            image.AppendFrame(frame.Frames[0]);
        }

        return image;
    }

    private static double MeanAbsoluteError(byte[] expected, byte[] actual)
    {
        double sum = 0;
        var count = 0;
        for (var i = 0; i < expected.Length; i++)
        {
            if (i % 4 == 3)
                continue;

            sum += Math.Abs(expected[i] - actual[i]);
            count++;
        }

        return sum / count;
    }

    /// <summary>Records the largest buffer rented and the number of buffers not returned yet.</summary>
    private sealed class RecordingBufferPool : IBufferPool
    {
        private readonly SlabPool _pool = new(new SlabPoolOptions());

        public int LargestCapacity { get; private set; }

        public int LiveBuffers { get; private set; }

        public long GetRentCapacity(long length) => _pool.GetRentCapacity(length);

        public byte[] Rent(int length, bool clear)
        {
            var buffer = _pool.Rent(length, clear);
            LargestCapacity = Math.Max(LargestCapacity, buffer.Length);
            LiveBuffers++;
            return buffer;
        }

        public bool Return(byte[] buffer)
        {
            LiveBuffers--;
            return _pool.Return(buffer);
        }
    }
}
