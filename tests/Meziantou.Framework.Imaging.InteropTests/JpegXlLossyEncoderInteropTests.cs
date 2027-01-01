using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.ExternalTools;
using Meziantou.Framework.Imaging.TestHarness.JpegXl;
using Meziantou.Framework.Imaging.TestHarness.Pixels;

namespace Meziantou.Framework.Imaging.InteropTests;

/// <summary>
/// Lossy and progressive JPEG XL encoder output read by libjxl's <c>djxl</c> and by jxl-oxide, which share no code:
/// <list type="bullet">
/// <item><description>the reference decoders read a lossy file like each other and like the library, within the tolerances of the decoder tests: a file that only the library can read is not a JPEG XL file;</description></item>
/// <item><description>the quality is measured on what djxl decodes, against the source samples, and the alpha channel is exact;</description></item>
/// <item><description>a progressive file holds the pixels of the file written in one pass, and a progressive lossless file holds the source samples.</description></item>
/// </list>
/// </summary>
public sealed class JpegXlLossyEncoderInteropTests
{
    /// <summary>
    /// The floors are measured on the output of djxl 0.12.0, minus a margin of 1 dB: an encoder change that loses more than
    /// that is a regression of the quality scale, which is part of the contract of <see cref="JpegXlEncoder.Quality"/>.
    /// The pattern of waves has what suits each transform the encoder chooses from: with it, the efforts 3, 7 and 8 each
    /// write other transforms than the effort below, up to 64x64 samples, which the reference decoders read like the library.
    /// From the effort 3 and below the distance 1.75 (above the quality 85) each block has its own quantization factor,
    /// coarser in texture. The floors of the qualities 75 to 95 were lowered by 0.06 to 0.6 dB when the encoder was tuned
    /// on SSIMULACRA 2 and Butteraugli (no Gabor-like filter, a flat field from the distance 1.75): a quality writes 8 to 15 %
    /// smaller files there, and the size at equal PSNR went down by 3 % on photographs.
    /// The patterns are hard on purpose (texture, wrapping gradients, noise), so a low floor is a property of the pattern:
    /// on the two that were compared (photo-rgb16 and large-rgb8), cjxl at its effort 3 and a similar file size is within
    /// 1.5 dB of the library.
    /// </summary>
    [Theory]
    [InlineData("photo-rgb8", 30, 5, false, 29.3)]
    [InlineData("photo-rgb8", 75, 5, false, 31.4)]
    [InlineData("photo-rgb8", 90, 5, false, 34.2)]
    [InlineData("photo-rgb8", 100, 5, false, 40.2)]
    [InlineData("photo-rgb8", 75, 0, false, 29.9)]
    [InlineData("photo-rgb8", 75, 9, false, 31.9)]
    [InlineData("photo-rgb8", 75, 5, true, 31.4)]
    [InlineData("photo-rgba8", 75, 5, false, 31.4)]
    [InlineData("photo-rgba8", 50, 5, true, 30.6)]
    [InlineData("photo-gray8", 75, 5, false, 39.7)]
    [InlineData("photo-gray8", 90, 5, true, 41.1)]
    [InlineData("photo-rgb16", 75, 5, false, 31.4)]
    [InlineData("photo-rgba16", 90, 5, true, 34.3)]
    [InlineData("photo-gray16", 75, 5, false, 39.7)]
    [InlineData("photo-small-rgb16", 75, 5, false, 30.1)]
    [InlineData("photo-small-rgb16", 75, 5, true, 30.1)]
    [InlineData("photo-wide-rgb16", 75, 5, true, 34.0)]
    [InlineData("large-rgb8", 75, 5, false, 16.7)]
    [InlineData("large-rgba8", 60, 5, true, 15.9)]
    [InlineData("text-rgb8", 75, 5, false, 23.5)]
    [InlineData("noise-rgba8", 90, 5, false, 16.8)]
    [InlineData("waves-rgb8", 50, 2, false, 43.9)]
    [InlineData("waves-rgb8", 50, 3, false, 44.1)]
    [InlineData("waves-rgb8", 50, 7, false, 45.1)]
    [InlineData("waves-rgb8", 50, 9, false, 44.9)]
    [InlineData("waves-rgb8", 75, 5, true, 47.0)]
    [InlineData("waves-rgb8", 75, 7, false, 47.0)]
    [InlineData("waves-rgb8", 75, 9, true, 46.9)]
    [InlineData("waves-rgb8", 90, 8, false, 49.4)]
    [InlineData("waves-rgb8", 95, 9, false, 52.9)]
    [InlineData("photo-rgb8", 75, 7, false, 31.8)]
    [InlineData("photo-rgba16", 60, 9, false, 31.8)]
    [InlineData("large-rgb8", 75, 9, true, 16.7)]
    public async Task LossyOutputDecodesLikeTheReferenceDecoders(string patternName, int quality, int effort, bool progressive, double minimumPsnr)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(LossyOutputDecodesLikeTheReferenceDecoders));
        var name = $"{patternName}-q{quality}-e{effort}{(progressive ? "-progressive" : "")}";
        var path = directory / (name + ".jxl");
        bool storesAlpha;
        using (var source = CreateImage(pattern, rowOffset: 0))
        {
            storesAlpha = source.PixelFormat is PixelFormat.Rgba32 or PixelFormat.Rgba64;
            await source.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Effort = effort, Progressive = progressive }, XunitCancellationToken);
        }

        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.Equal((pattern.Width, pattern.Height, pattern.MaxValue == 255 ? 8 : 16, pattern.Channels >= 3 ? 3 : 1, storesAlpha), (info.Width, info.Height, info.BitsPerSample, info.ColorChannelCount, info.HasAlpha));
        Assert.True(info.IsXybEncoded);
        Assert.False(info.IsAnimation);

        using var decoded = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(path, JpegXlReferenceComparison.DjxlTolerance, JpegXlReferenceComparison.OxideTolerance, name);

        // The quality, on what the reference decoder shows
        var reference = await jxl.DecodeFramesAsync(path, XunitCancellationToken);
        var psnr = GetPsnr(pattern, reference, frame: 0, rowOffset: 0, out var worstAlpha);
        Assert.True(psnr >= minimumPsnr, $"{name}: djxl {jxl.Version} decodes the file at {psnr:F2} dB of the source, less than {minimumPsnr:F1} dB.");
        Assert.True(worstAlpha < 1e-6, $"{name}: the alpha channel is not exact in djxl {jxl.Version} (distance {worstAlpha}).");
    }

    /// <summary>
    /// The alpha channel of a lossy file is coded by a constant leaf, by a learned tree in the global data or in the groups,
    /// with a palette or with copies, or by a tree per group: both reference decoders read the source samples from each.
    /// </summary>
    [Theory]
    [InlineData("opaque", false, 5)]
    [InlineData("translucent", false, 1)]
    [InlineData("translucent", true, 5)]
    [InlineData("disc", false, 3)]
    [InlineData("disc", true, 5)]
    [InlineData("disc", false, 9)]
    [InlineData("binary", false, 5)]
    [InlineData("binary", true, 7)]
    [InlineData("gradient", false, 5)]
    [InlineData("gradient", true, 8)]
    [InlineData("tiles", false, 5)]
    [InlineData("tiles", true, 4)]
    [InlineData("noise", false, 5)]
    [InlineData("noise", true, 6)]
    public async Task TheAlphaChannelOfALossyFileIsExactInTheReferenceDecoders(string kind, bool is16Bits, int effort)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var oxide = await RequiredTools.JxlOxideAsync();
        var directory = InteropSettings.GetArtifactsDirectory(nameof(TheAlphaChannelOfALossyFileIsExactInTheReferenceDecoders));
        foreach (var (width, height, progressive) in new[] { (1, 1, false), (40, 40, false), (200, 256, true), (300, 270, false), (300, 270, true) })
        {
            var name = $"{kind}-{(is16Bits ? 16 : 8)}-{width}x{height}-e{effort}{(progressive ? "-progressive" : "")}";
            var alpha = new ushort[width * height];
            var pixels = new Rgba64[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                var x = i % width;
                var y = i / width;
                var value = kind switch
                {
                    "opaque" => 65535,
                    "translucent" => 0x4343,
                    "disc" => (int)(65535 * Math.Clamp((width / 3.0) - Math.Sqrt(((x - (width / 2)) * (x - (width / 2))) + ((y - (height / 2)) * (y - (height / 2)))), 0, 20) / 20),
                    "binary" => (x / 9 * (y / 7)) % 3 == 0 ? 65535 : 0,
                    "gradient" => x * 65535 / width,
                    "tiles" => (x % 32) * (y % 32) * 60,
                    _ => (int)((((uint)((x * 374761393) + (y * 668265263)) * 2654435761u) >> 13) & 0xFFFF),
                };
                alpha[i] = is16Bits ? (ushort)value : (ushort)((value >> 8) * 257);
                pixels[i] = new Rgba64((ushort)(x * 200), (ushort)(y * 200), 30000, alpha[i]);
            }

            var path = directory / (name + ".jxl");
            using (var wide = Image.ImportPixelData<Rgba64>(pixels, width, height))
            using (var source = is16Bits ? (Image)wide.Clone() : wide.CloneAs<Rgba32>())
            {
                await source.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Effort = effort, Progressive = progressive }, XunitCancellationToken);
            }

            foreach (var (decoder, frames) in new[] { (nameof(jxl), await jxl.DecodeFramesAsync(path, XunitCancellationToken)), (nameof(oxide), await oxide.DecodeFramesAsync(path, XunitCancellationToken)) })
            {
                Assert.Equal((1, width, height, 4), (frames.FrameCount, frames.Width, frames.Height, frames.ChannelCount));
                for (var i = 0; i < alpha.Length; i++)
                {
                    var actual = frames.GetSample(0, i % width, i / width, 3);
                    if (Math.Abs(actual - (alpha[i] / 65535.0)) >= 1e-6)
                    {
                        Assert.Fail($"{name}: the alpha sample {i} is {actual} in {decoder}, not {alpha[i] / 65535.0}.");
                    }
                }
            }
        }
    }

    /// <summary>
    /// The shapes on plain backgrounds are stored once, in a hidden frame, and added to the frame: both reference decoders
    /// show each at its place, as the library does, and the alpha channel is exact. The floors are measured on what the
    /// library decodes, minus a margin of 1 dB or more.
    /// </summary>
    [Theory]
    [InlineData(PixelFormat.Rgb24, 20, 5, false, 27)]
    [InlineData(PixelFormat.Rgb24, 50, 0, false, 30)]
    [InlineData(PixelFormat.Rgb24, 50, 5, true, 30)]
    [InlineData(PixelFormat.Rgb24, 90, 7, false, 36)]
    [InlineData(PixelFormat.Rgba32, 75, 5, false, 33)]
    [InlineData(PixelFormat.Rgba64, 75, 9, true, 33)]
    [InlineData(PixelFormat.Gray8, 75, 5, false, 33)]
    public async Task RepeatedShapesDecodeLikeTheReferenceDecoders(PixelFormat format, int quality, int effort, bool progressive, double minimumPsnr)
    {
        const int Width = 560;
        const int Height = 300;
        var pixels = new Rgba32[Width * Height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var (x, y) = (i % Width, i / Width);
            var alpha = (byte)(y > 220 ? 128 : 255);
            var background = y < 50 ? (30, 70, 120) : x < 130 ? (240, 242, 245) : (255, 255, 255);

            // 24 shapes of 7x10 pixels, in two colors, on lines
            var shape = (uint)(((x / 9) * 7919) + ((y / 16) * 104729)) * 2654435761u >> 27;
            var coverage = 0;
            if (shape < 24 && x % 9 < 7 && y % 16 < 10 && x < (Width / 9 * 9) && y < (Height / 16 * 16))
            {
                coverage = (((uint)((x % 9) + (y % 16 * 7) + (shape * 70)) * 2654435761u) >> 29) switch { < 3 => 255, 3 => 130, _ => 0 };
            }

            var ink = y < 50 ? (255, 255, 255) : y / 16 % 5 == 0 ? (190, 30, 40) : (34, 34, 34);
            pixels[i] = new Rgba32(Mix(background.Item1, ink.Item1), Mix(background.Item2, ink.Item2), Mix(background.Item3, ink.Item3), alpha);

            byte Mix(int from, int to) => (byte)(((from * (255 - coverage)) + (to * coverage) + 127) / 255);
        }

        var name = $"{format}-q{quality}-e{effort}{(progressive ? "-progressive" : "")}";
        var path = InteropSettings.GetArtifactsDirectory(nameof(RepeatedShapesDecodeLikeTheReferenceDecoders)) / (name + ".jxl");
        using var rgba = Image.ImportPixelData<Rgba32>(pixels, Width, Height);
        var flatten = new PixelConversionOptions { BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) };
        using Image source = format switch
        {
            PixelFormat.Rgb24 => rgba.CloneAs<Rgb24>(flatten),
            PixelFormat.Gray8 => rgba.CloneAs<Gray8>(flatten),
            PixelFormat.Rgba64 => rgba.CloneAs<Rgba64>(),
            _ => rgba.Clone(),
        };
        await source.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Effort = effort, Progressive = progressive }, XunitCancellationToken);
        Assert.Equal([2, 0], ReferenceJpegXl.Parse(await File.ReadAllBytesAsync(path, XunitCancellationToken)).Frames!.Select(frame => frame.Type));

        // The tolerances of the two reference decoders in the tests above
        using var decoded = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(path, 0.0008, 0.0004, name);
        using var expected = source.CloneAs<Rgba64>();
        using var actual = decoded.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
        var expectedPixels = new Rgba64[Width * Height];
        var actualPixels = new Rgba64[Width * Height];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        actual.Frames[0].CopyPixelDataTo(actualPixels);
        double squares = 0;
        for (var i = 0; i < expectedPixels.Length; i++)
        {
            double red = expectedPixels[i].R - actualPixels[i].R;
            double green = expectedPixels[i].G - actualPixels[i].G;
            double blue = expectedPixels[i].B - actualPixels[i].B;
            squares += (red * red) + (green * green) + (blue * blue);
            Assert.Equal(expectedPixels[i].A, actualPixels[i].A);
        }

        var psnr = 10 * Math.Log10(65535.0 * 65535.0 * Width * Height * 3 / squares);
        Assert.True(psnr >= minimumPsnr, $"{name}: {psnr:F2} dB, less than {minimumPsnr:F1} dB.");
    }

    /// <summary>
    /// A lossy image labeled with an sRGB profile keeps that profile, byte for byte, and its samples mean the same colors
    /// for the reference decoders. djxl returns the samples of an image stored in XYB with an ICC profile in linear sRGB (a
    /// PNG output is labeled "sRGB Linear"), even when the profile is sRGB: they are compared as sRGB with
    /// <c>--color_space</c>, then as linear sRGB without it. djxl cannot convert to sRGB when the profile has no media white
    /// point (<c>wtpt</c>), which version 4 requires. jxl-oxide converts the samples to the profile. The D65 case has the
    /// media white point of the display, without an adaptation tag, as macOS writes in screenshots and wallpapers, which
    /// version 4 does not allow: djxl and the library read its colorants as adapted to D50, but jxl-oxide adapts them again
    /// from D65 for such a synthetic profile (up to 80 levels of 255), so it is only compared with djxl.
    /// </summary>
    [Theory]
    [InlineData("photo-rgb8", "srgb", false)]
    [InlineData("photo-rgb16", "srgb", false)]
    [InlineData("photo-rgb8", "srgb-d65-white", true)]
    [InlineData("photo-gray8", "gray", false)]
    public async Task ALossyImageWithAnSrgbProfileDecodesLikeTheReferenceDecoders(string patternName, string profileName, bool skipOxide)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var curve = IccProfileBuilder.SrgbCurve();
        var profile = profileName switch
        {
            "srgb" => CreateSrgbProfile(D50White),
            "srgb-d65-white" => CreateSrgbProfile(IccProfileBuilder.Xyz(0.95045, 1, 1.08905)),
            "gray" => IccProfileBuilder.BuildBytes("GRAY", "XYZ ", [("wtpt", D50White), ("kTRC", curve)]),
            _ => throw new ArgumentOutOfRangeException(nameof(profileName)),
        };

        var name = $"{patternName}-{profileName}";
        var path = InteropSettings.GetArtifactsDirectory(nameof(ALossyImageWithAnSrgbProfileDecodesLikeTheReferenceDecoders)) / (name + ".jxl");
        using (var source = CreateImage(pattern, rowOffset: 0))
        {
            source.Metadata.IccProfile = new IccProfile(new MetadataBlob(profile));
            await source.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 }, XunitCancellationToken);
        }

        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.True(info.IsXybEncoded);
        Assert.Equal(profile.Length, info.IccProfileLength);
        Assert.Equal(profile, await jxl.GetOriginalIccProfileAsync(path, XunitCancellationToken));

        var colorSpace = pattern.Channels >= 3 ? "RGB_D65_SRG_Rel_SRG" : "Gra_D65_Rel_SRG";
        using var decoded = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(path, JpegXlReferenceComparison.DjxlTolerance, JpegXlReferenceComparison.Skip, name, colorSpace);
        Assert.Equal(profile, decoded.Metadata.IccProfile?.Data.ToArray());
        var srgb = await jxl.DecodeFramesAsync(path, colorSpace, XunitCancellationToken);
        if (!skipOxide)
        {
            AssertInGamutSamplesMatchOxide(decoded, srgb, await (await RequiredTools.JxlOxideAsync()).DecodeFramesAsync(path, XunitCancellationToken), name);
        }

        // The default output of djxl: the same colors, in linear sRGB
        var linear = await jxl.DecodeFramesAsync(path, XunitCancellationToken);
        var worst = 0.0;
        for (var y = 0; y < linear.Height; y++)
        {
            for (var x = 0; x < linear.Width; x++)
            {
                for (var c = 0; c < linear.ChannelCount; c++)
                {
                    double expected = Math.Clamp(srgb.GetSample(0, x, y, c), 0f, 1f);
                    expected = expected <= 0.04045 ? expected / 12.92 : Math.Pow((expected + 0.055) / 1.055, 2.4);
                    worst = Math.Max(worst, Math.Abs(Math.Clamp(linear.GetSample(0, x, y, c), 0f, 1f) - expected));
                }
            }
        }

        Assert.True(worst <= 0.002, $"{name}: the default output of djxl {jxl.Version} is not the linear sRGB of its sRGB output (distance {worst:F5}).");
    }

    /// <summary>A better quality is a larger file that is closer to the source, as the reference decoder shows it.</summary>
    [Theory]
    [InlineData("photo-rgb8")]
    [InlineData("photo-gray16")]
    [InlineData("text-rgb8")]
    public async Task ABetterQualityIsCloserToTheSourceInTheReferenceDecoder(string patternName)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(ABetterQualityIsCloserToTheSourceInTheReferenceDecoder));
        using var source = CreateImage(pattern, rowOffset: 0);
        var previousPsnr = 0.0;
        var previousLength = 0L;
        foreach (var quality in new[] { 10, 30, 50, 70, 85, 95, 100 })
        {
            var path = directory / $"{patternName}-q{quality}.jxl";
            await source.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality }, XunitCancellationToken);
            var psnr = GetPsnr(pattern, await jxl.DecodeFramesAsync(path, XunitCancellationToken), frame: 0, rowOffset: 0, out _);
            var length = new FileInfo(path).Length;
            Assert.True(psnr > previousPsnr, $"{patternName}: quality {quality} gives {psnr:F2} dB, not more than the quality below ({previousPsnr:F2} dB).");
            Assert.True(length > previousLength, $"{patternName}: quality {quality} gives {length} bytes, not more than the quality below ({previousLength} bytes).");
            previousPsnr = psnr;
            previousLength = length;
        }
    }

    /// <summary>
    /// A progressive lossy file distributes the coefficients of the single-pass file over passes: both reference decoders
    /// return the same samples for the two files, bit for bit.
    /// </summary>
    [Theory]
    [InlineData("photo-rgb8", 75)]
    [InlineData("photo-rgba16", 90)]
    [InlineData("photo-gray8", 40)]
    [InlineData("photo-wide-rgb16", 75)]
    public async Task AProgressiveLossyFileHoldsThePixelsOfTheSinglePassFile(string patternName, int quality)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var oxide = await RequiredTools.JxlOxideAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(AProgressiveLossyFileHoldsThePixelsOfTheSinglePassFile));
        var singlePath = directory / $"{patternName}-q{quality}-single.jxl";
        var progressivePath = directory / $"{patternName}-q{quality}-progressive.jxl";
        using (var source = CreateImage(pattern, rowOffset: 0))
        {
            await source.SaveAsync(singlePath, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality }, XunitCancellationToken);
            await source.SaveAsync(progressivePath, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Progressive = true }, XunitCancellationToken);
        }

        Assert.NotEqual(await File.ReadAllBytesAsync(singlePath, XunitCancellationToken), await File.ReadAllBytesAsync(progressivePath, XunitCancellationToken));
        AssertSameSamples(await jxl.DecodeFramesAsync(singlePath, XunitCancellationToken), await jxl.DecodeFramesAsync(progressivePath, XunitCancellationToken), $"{patternName}: djxl {jxl.Version}");
        AssertSameSamples(await oxide.DecodeFramesAsync(singlePath, XunitCancellationToken), await oxide.DecodeFramesAsync(progressivePath, XunitCancellationToken), $"{patternName}: jxl-oxide {oxide.Version}");
    }

    /// <summary>
    /// A progressive lossless file (the samples are squeezed into a pyramid of resolutions) holds exactly the source
    /// samples, for both reference decoders, at every effort.
    /// </summary>
    [Theory]
    [InlineData("smooth-rgb8", 0)]
    [InlineData("smooth-rgb8", 7)]
    [InlineData("smooth-gray8", 3)]
    [InlineData("smooth-gray16", 5)]
    [InlineData("smooth-rgba16", 9)]
    [InlineData("noise-rgba8", 5)]
    [InlineData("palette-rgb8", 5)]
    [InlineData("large-rgb8", 2)]
    [InlineData("large-rgba8", 5)]
    [InlineData("photo-rgba16", 5)]
    [InlineData("photo-wide-rgb16", 1)]
    public async Task AProgressiveLosslessFileDecodesExactlyInTheReferenceDecoders(string patternName, int effort)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var oxide = await RequiredTools.JxlOxideAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(AProgressiveLosslessFileDecodesExactlyInTheReferenceDecoders));
        var path = directory / $"{patternName}-e{effort}.jxl";
        using (var source = CreateImage(pattern, rowOffset: 0))
        {
            await source.SaveAsync(path, new JpegXlEncoder { Progressive = true, Effort = effort }, XunitCancellationToken);
        }

        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.False(info.IsXybEncoded);
        Assert.Equal((pattern.Width, pattern.Height, pattern.MaxValue == 255 ? 8 : 16), (info.Width, info.Height, info.BitsPerSample));

        var context = $"{patternName} (effort {effort})";
        AssertExactSamples(pattern, await jxl.DecodeFramesAsync(path, XunitCancellationToken), $"{context}: djxl {jxl.Version}");
        AssertExactSamples(pattern, await oxide.DecodeFramesAsync(path, XunitCancellationToken), $"{context}: jxl-oxide {oxide.Version}");
    }

    /// <summary>
    /// A progressive lossless image of one column, whose first squeeze leaves empty chroma channels longer than a group: they
    /// end the channels of the global section, as libjxl does since 0.12 (Apple ImageIO follows an older rule, and rejects
    /// the files of <c>cjxl</c> too).
    /// </summary>
    [Theory]
    [InlineData(1, 256)]
    [InlineData(1, 257)]
    [InlineData(1, 300)]
    [InlineData(1, 512)]
    [InlineData(1, 513)]
    [InlineData(1, 514)]
    [InlineData(300, 1)]
    public async Task AProgressiveLosslessLineDecodesExactlyInTheReferenceDecoders(int width, int height)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var oxide = await RequiredTools.JxlOxideAsync();
        var pixels = new Rgb24[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgb24((byte)((i * 37) + 11), (byte)(i * 5), (byte)(i * i / 1024));
        }

        var path = InteropSettings.GetArtifactsDirectory(nameof(AProgressiveLosslessLineDecodesExactlyInTheReferenceDecoders)) / $"{width}x{height}.jxl";
        using (var source = Image.ImportPixelData<Rgb24>(pixels, width, height))
        {
            await source.SaveAsync(path, new JpegXlEncoder { Progressive = true }, XunitCancellationToken);
        }

        foreach (var frames in new[] { await jxl.DecodeFramesAsync(path, XunitCancellationToken), await oxide.DecodeFramesAsync(path, XunitCancellationToken) })
        {
            Assert.Equal((1, height, width, 3), (frames.FrameCount, frames.Height, frames.Width, frames.ChannelCount));
            Assert.Equal(pixels.SelectMany(pixel => new int[] { pixel.R, pixel.G, pixel.B }), frames.ToIntegerSamples(0, 255, out _));
        }
    }

    /// <summary>
    /// Lossy layers (<see cref="JpegXlLayeredImage"/>), one of which is blended at an offset and extends beyond the canvas,
    /// with an exact alpha channel: the reference decoders compose them into the image the library decodes.
    /// </summary>
    [Theory]
    [InlineData("photo-rgba8", false)]
    [InlineData("photo-rgb8", true)]
    [InlineData("photo-gray16", false)]
    public async Task LossyLayersDecodeLikeTheReferenceDecoders(string patternName, bool progressive)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var name = $"{patternName}-layers{(progressive ? "-progressive" : "")}";
        var path = InteropSettings.GetArtifactsDirectory(nameof(LossyLayersDecodeLikeTheReferenceDecoders)) / (name + ".jxl");
        var offset = new Point(pattern.Width / 3, pattern.Height / 4);
        using (var document = new JpegXlLayeredImage(pattern.Width, pattern.Height))
        {
            using var background = CreateImage(pattern, rowOffset: 0);
            using var overlay = CreateImage(pattern, rowOffset: 37);
            document.AddLayer(background, name: "Photo");
            document.AddLayer(overlay, offset, JpegXlBlendMode.Blend, "Overlay");
            document.Save(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 80, Progressive = progressive });
        }

        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.True(info.IsXybEncoded);
        Assert.Equal([(true, 0, 0, "Photo"), (true, offset.X, offset.Y, "Overlay")], info.Frames.Select(frame => (frame.IsLayer, frame.X, frame.Y, frame.Name)));
        using var decoded = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(path, JpegXlReferenceComparison.DjxlTolerance, JpegXlReferenceComparison.OxideTolerance, name);
        Assert.Single(decoded.Frames);
    }

    /// <summary>
    /// A lossy animation written as the regions that change (<see cref="JpegXlEncoder.OptimizeFrames"/>): the reference
    /// decoders show the frames the library shows, the pixels around each region being the ones of the previous frames.
    /// </summary>
    [Theory]
    [InlineData("photo-rgba8", false)]
    [InlineData("photo-rgb16", true)]
    public async Task LossyOptimizedAnimationsDecodeLikeTheReferenceDecoders(string patternName, bool progressive)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var name = $"{patternName}-optimized{(progressive ? "-progressive" : "")}";
        var path = InteropSettings.GetArtifactsDirectory(nameof(LossyOptimizedAnimationsDecodeLikeTheReferenceDecoders)) / (name + ".jxl");
        using (var animation = CreateImage(pattern, rowOffset: 0))
        {
            // Each frame copies a rectangle of the pattern with rotated rows over the previous one
            var format = animation.PixelFormat;
            var layout = ImageSnapshots.GetLayout(format);
            var bytes = ImageSnapshots.CaptureFrame(animation.Frames[0]).Span.ToArray();
            for (var i = 1; i < 4; i++)
            {
                using var shifted = CreateImage(pattern, rowOffset: i * 37);
                var source = ImageSnapshots.CaptureFrame(shifted.Frames[0]).Span.ToArray();
                var (x0, y0, width, height) = (i * pattern.Width / 5, i * pattern.Height / 6, pattern.Width / 4, pattern.Height / 5);
                for (var y = y0; y < y0 + height; y++)
                {
                    var start = ((y * pattern.Width) + x0) * layout.BytesPerPixel;
                    source.AsSpan(start, width * layout.BytesPerPixel).CopyTo(bytes.AsSpan(start));
                }

                using var frame = EncoderSources.CreateImage(RawPixelBuffer.Create(pattern.Width, pattern.Height, layout, bytes), format);
                animation.AppendFrame(frame.Frames[0]);
            }

            foreach (var frame in animation.Frames)
            {
                frame.Metadata.Duration = new FrameDuration(1, 10);
            }

            await animation.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 80, Progressive = progressive, OptimizeFrames = true }, XunitCancellationToken);
        }

        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.True(info.IsAnimation);
        Assert.Equal([true, false, false, false], info.Frames.Select(frame => frame.IsFullSize));
        using var decoded = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(path, JpegXlReferenceComparison.DjxlTolerance, JpegXlReferenceComparison.OxideTolerance, name);
        Assert.Equal(4, decoded.Frames.Count);
    }

    /// <summary>Every frame of a lossy animation is a full frame: the reference decoders show the frames the library shows, with their durations.</summary>
    [Theory]
    [InlineData("photo-rgba8", false, 32.0)]
    [InlineData("photo-rgb8", true, 32.0)]
    [InlineData("photo-gray16", false, 39.5)]
    public async Task LossyAnimationsDecodeLikeTheReferenceDecoders(string patternName, bool progressive, double minimumPsnr)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var path = InteropSettings.GetArtifactsDirectory(nameof(LossyAnimationsDecodeLikeTheReferenceDecoders)) / $"{patternName}{(progressive ? "-progressive" : "")}.jxl";
        int[] milliseconds = [100, 40, 250];
        using (var animation = CreateImage(pattern, rowOffset: 0))
        {
            for (var i = 1; i < milliseconds.Length; i++)
            {
                using var frame = CreateImage(pattern, rowOffset: i * 37);
                animation.AppendFrame(frame.Frames[0]);
            }

            for (var i = 0; i < milliseconds.Length; i++)
            {
                animation.Frames[i].Metadata.Duration = new FrameDuration(milliseconds[i], 1000);
            }

            animation.Animation = new AnimationMetadata { TotalPlays = 3 };
            await animation.SaveAsync(path, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 80, Progressive = progressive }, XunitCancellationToken);
        }

        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.True(info.IsAnimation);
        Assert.True(info.IsXybEncoded);
        Assert.Equal(3, info.LoopCount);
        Assert.Equal(milliseconds.Select(value => (double)value), info.Frames.Select(frame => frame.DurationMilliseconds ?? -1));

        using var decoded = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(path, JpegXlReferenceComparison.DjxlTolerance, JpegXlReferenceComparison.OxideTolerance, patternName);
        Assert.Equal(milliseconds.Length, decoded.Frames.Count);

        // Every frame is the frame that was written, not a copy of the first one
        var reference = await jxl.DecodeFramesAsync(path, XunitCancellationToken);
        for (var i = 0; i < milliseconds.Length; i++)
        {
            var psnr = GetPsnr(pattern, reference, i, rowOffset: i * 37, out _);
            Assert.True(psnr >= minimumPsnr, $"{patternName}: frame {i} is at {psnr:F2} dB of its source in djxl {jxl.Version}, less than {minimumPsnr:F1} dB.");
        }
    }

    private static byte[] D50White => IccProfileBuilder.Xyz(0.9642, 1, 0.8249);

    /// <summary>
    /// Compares the colors of the library with jxl-oxide on the pixels in the gamut of the profile, as djxl decodes them
    /// without clamping. When it converts to an ICC profile, jxl-oxide maps the colors outside the gamut into it, where
    /// djxl and the library clip each channel, and moves the colors close to its boundary by up to 0.0015 (libjxl 0.12.0,
    /// jxl-oxide 0.12.6): the largest distance allows for that, and the mean distance stays within the usual tolerance and
    /// the mean rounding of the library's samples.
    /// </summary>
    private static void AssertInGamutSamplesMatchOxide(Image decoded, NpyFrames djxl, NpyFrames oxide, string context)
    {
        Assert.Equal((djxl.Width, djxl.Height, djxl.ChannelCount), (oxide.Width, oxide.Height, oxide.ChannelCount));
        using var typed = decoded.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
        var pixels = new Rgba64[decoded.Width * decoded.Height];
        typed.Frames[0].CopyPixelDataTo(pixels);
        var is8Bit = decoded.PixelFormat is PixelFormat.Gray8 or PixelFormat.Rgb24 or PixelFormat.Rgba32 or PixelFormat.Bgra32;
        var rounding = (0.5 / (is8Bit ? byte.MaxValue : ushort.MaxValue)) + 1e-7;
        var colorChannels = djxl.ChannelCount >= 3 ? 3 : 1;
        var outOfGamut = 0;
        var worst = 0.0;
        var sum = 0.0;
        var count = 0;
        for (var y = 0; y < djxl.Height; y++)
        {
            for (var x = 0; x < djxl.Width; x++)
            {
                var isInGamut = true;
                for (var c = 0; c < colorChannels; c++)
                {
                    isInGamut &= djxl.GetSample(0, x, y, c) is >= 0 and <= 1;
                }

                if (!isInGamut)
                {
                    outOfGamut++;
                    continue;
                }

                var pixel = pixels[(y * djxl.Width) + x];
                for (var c = 0; c < colorChannels; c++)
                {
                    var actual = c switch
                    {
                        0 => pixel.R,
                        1 => pixel.G,
                        _ => pixel.B,
                    };

                    var difference = Math.Abs((actual / 65535.0) - Math.Clamp(oxide.GetSample(0, x, y, c), 0f, 1f));
                    worst = Math.Max(worst, difference);
                    sum += difference;
                    count++;
                }
            }
        }

        Assert.True(outOfGamut <= djxl.Width * djxl.Height / 50, $"{context}: {outOfGamut} pixels are out of gamut in djxl, more than 2% of the image.");
        Assert.True(worst <= 0.002 + rounding, $"{context}: the library and jxl-oxide differ by {worst:F5} on the pixels in gamut.");
        Assert.True(sum / count <= JpegXlReferenceComparison.OxideTolerance + (rounding / 2), $"{context}: the library and jxl-oxide differ by {sum / count:F6} on average on the pixels in gamut.");
    }

    /// <summary>An sRGB display profile of version 4 with the given media white point and no adaptation tag.</summary>
    private static byte[] CreateSrgbProfile(byte[] whitePoint)
    {
        var curve = IccProfileBuilder.SrgbCurve();
        return IccProfileBuilder.BuildBytes(
            "RGB ",
            "XYZ ",
            [
                ("wtpt", whitePoint),
                ("rXYZ", IccProfileBuilder.Xyz(IccProfileBuilder.SrgbColorants[0][0], IccProfileBuilder.SrgbColorants[0][1], IccProfileBuilder.SrgbColorants[0][2])),
                ("gXYZ", IccProfileBuilder.Xyz(IccProfileBuilder.SrgbColorants[1][0], IccProfileBuilder.SrgbColorants[1][1], IccProfileBuilder.SrgbColorants[1][2])),
                ("bXYZ", IccProfileBuilder.Xyz(IccProfileBuilder.SrgbColorants[2][0], IccProfileBuilder.SrgbColorants[2][1], IccProfileBuilder.SrgbColorants[2][2])),
                ("rTRC", curve),
                ("gTRC", curve),
                ("bTRC", curve),
            ]);
    }

    /// <summary>Computes the peak signal-to-noise ratio of the color channels of a decoded frame against the samples of the pattern.</summary>
    private static double GetPsnr(JpegXlPattern pattern, NpyFrames reference, int frame, int rowOffset, out double worstAlpha)
    {
        Assert.Equal((pattern.Width, pattern.Height), (reference.Width, reference.Height));
        var colorChannels = pattern.Channels >= 3 ? 3 : 1;
        Assert.True(reference.ChannelCount >= colorChannels);
        var sum = 0.0;
        worstAlpha = 0;
        for (var y = 0; y < pattern.Height; y++)
        {
            var row = (y + rowOffset) % pattern.Height * pattern.Width * pattern.Channels;
            for (var x = 0; x < pattern.Width; x++)
            {
                for (var c = 0; c < colorChannels; c++)
                {
                    var difference = Math.Clamp(reference.GetSample(frame, x, y, c), 0f, 1f) - ((double)pattern.Samples[row + (x * pattern.Channels) + c] / pattern.MaxValue);
                    sum += difference * difference;
                }

                if (reference.ChannelCount > colorChannels)
                {
                    // An image that is stored with an alpha channel it did not have is opaque
                    var expected = pattern.HasAlpha ? (double)pattern.Samples[row + (x * pattern.Channels) + colorChannels] / pattern.MaxValue : 1.0;
                    worstAlpha = Math.Max(worstAlpha, Math.Abs(reference.GetSample(frame, x, y, colorChannels) - expected));
                }
            }
        }

        var mse = sum / ((double)pattern.Width * pattern.Height * colorChannels);
        return mse == 0 ? double.PositiveInfinity : -10 * Math.Log10(mse);
    }

    private static void AssertSameSamples(NpyFrames expected, NpyFrames actual, string context)
    {
        Assert.Equal((expected.FrameCount, expected.Width, expected.Height, expected.ChannelCount), (actual.FrameCount, actual.Width, actual.Height, actual.ChannelCount));
        for (var frame = 0; frame < expected.FrameCount; frame++)
        {
            for (var y = 0; y < expected.Height; y++)
            {
                for (var x = 0; x < expected.Width; x++)
                {
                    for (var c = 0; c < expected.ChannelCount; c++)
                    {
                        if (BitConverter.SingleToInt32Bits(expected.GetSample(frame, x, y, c)) != BitConverter.SingleToInt32Bits(actual.GetSample(frame, x, y, c)))
                        {
                            Assert.Fail($"{context}: the progressive file differs at ({x}, {y}), channel {c}: {actual.GetSample(frame, x, y, c):R} instead of {expected.GetSample(frame, x, y, c):R}.");
                        }
                    }
                }
            }
        }
    }

    private static void AssertExactSamples(JpegXlPattern pattern, NpyFrames reference, string context)
    {
        Assert.Equal((1, pattern.Width, pattern.Height), (reference.FrameCount, reference.Width, reference.Height));
        var samples = reference.ToIntegerSamples(0, pattern.MaxValue, out var distance);
        Assert.True(distance < 0.01, $"{context} returned samples that are not integers at this depth (distance {distance}).");
        var colorChannels = pattern.Channels >= 3 ? 3 : 1;
        for (var y = 0; y < pattern.Height; y++)
        {
            for (var x = 0; x < pattern.Width; x++)
            {
                var source = ((y * pattern.Width) + x) * pattern.Channels;
                var actual = ((y * pattern.Width) + x) * reference.ChannelCount;
                for (var c = 0; c < reference.ChannelCount; c++)
                {
                    // An image that is stored with an alpha channel it did not have is opaque
                    var expected = c < pattern.Channels ? pattern.Samples[source + c] : pattern.MaxValue;
                    if (samples[actual + c] != expected)
                    {
                        Assert.Fail($"{context} decodes {samples[actual + c]} instead of {expected} at ({x}, {y}), channel {c} of {reference.ChannelCount} ({colorChannels} of color).");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Creates an image from a pattern of 8 or 16 bits, its rows rotated by an offset so that frames differ. The library has
    /// no 16-bit format without alpha: such a pattern is stored opaque.
    /// </summary>
    private static Image CreateImage(JpegXlPattern pattern, int rowOffset)
    {
        var rowLength = pattern.Width * pattern.Channels;
        if (pattern.MaxValue == 255)
        {
            var bytes = new byte[pattern.Samples.Length];
            for (var y = 0; y < pattern.Height; y++)
            {
                var source = (y + rowOffset) % pattern.Height * rowLength;
                for (var i = 0; i < rowLength; i++)
                {
                    bytes[(y * rowLength) + i] = (byte)pattern.Samples[source + i];
                }
            }

            return pattern.Channels switch
            {
                1 => Image.ImportPixelBytes<Gray8>(bytes, pattern.Width, pattern.Height),
                3 => Image.ImportPixelBytes<Rgb24>(bytes, pattern.Width, pattern.Height),
                4 => Image.ImportPixelBytes<Rgba32>(bytes, pattern.Width, pattern.Height),
                _ => throw new ArgumentException("The pattern has no pixel format.", nameof(pattern)),
            };
        }

        Assert.Equal(65535, pattern.MaxValue);
        var storedChannels = pattern.Channels == 1 ? 1 : 4;
        var samples = new ushort[pattern.Width * pattern.Height * storedChannels];
        for (var y = 0; y < pattern.Height; y++)
        {
            var source = (y + rowOffset) % pattern.Height * rowLength;
            for (var x = 0; x < pattern.Width; x++)
            {
                for (var c = 0; c < storedChannels; c++)
                {
                    samples[(((y * pattern.Width) + x) * storedChannels) + c] = c < pattern.Channels ? (ushort)pattern.Samples[source + (x * pattern.Channels) + c] : ushort.MaxValue;
                }
            }
        }

        // The samples of the 16-bit formats are stored in the endianness of the machine, as the array is
        var data = new byte[samples.Length * sizeof(ushort)];
        Buffer.BlockCopy(samples, 0, data, 0, data.Length);
        return pattern.Channels switch
        {
            1 => Image.ImportPixelBytes<Gray16>(data, pattern.Width, pattern.Height),
            3 or 4 => Image.ImportPixelBytes<Rgba64>(data, pattern.Width, pattern.Height),
            _ => throw new ArgumentException("The pattern has no pixel format.", nameof(pattern)),
        };
    }
}
