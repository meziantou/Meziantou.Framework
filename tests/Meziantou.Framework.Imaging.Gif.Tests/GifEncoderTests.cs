using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Gif;
using Meziantou.Framework.Imaging.TestHarness.Pixels;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// GIF encoding through the public save and writer APIs. Output is validated with the independent harness reader
/// (<see cref="ReferenceGif"/>: strict block structure, its own LZW decoder and compositor) through
/// <see cref="GifOutputVerifier"/> (structure, full-canvas frames, disposal, transparency, timing, plays, comments, exact
/// pixels for exactly representable palettes, measured error otherwise), and the encoded delay/loop fields with the
/// independent container walker (<see cref="EncodedFieldInspector"/>). The library decoder is a supplementary round trip only;
/// FFmpeg and Apple ImageIO decode the same kinds of output in the interoperability tests.
/// </summary>
public sealed class GifEncoderTests
{
    private static readonly PixelFormat[] AllFormats = [PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Rgba64, PixelFormat.Gray8, PixelFormat.Gray16];

    public static TheoryData<PixelFormat, bool, bool> FormatCases()
    {
        var data = new TheoryData<PixelFormat, bool, bool>();
        foreach (var format in AllFormats)
        {
            data.Add(format, false, false);
            data.Add(format, true, false);
            data.Add(format, false, true);
            data.Add(format, true, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FormatCases))]
    public void ExactlyRepresentableAnimationsDecodeExactly(PixelFormat format, bool interlaced, bool dithering)
    {
        // Every frame has at most 255 colors (plus transparency for alpha formats): no quantization, so the displayed frames
        // must be reproduced exactly, including regions that become transparent after an opaque frame
        var encoder = new GifEncoder { Interlaced = interlaced, Quantization = new QuantizeOptions { Dithering = dithering ? DitheringMode.FloydSteinberg : DitheringMode.None } };
        foreach (var (width, height) in new[] { (1, 1), (7, 5), (8, 8), (13, 11), (3, 17), (40, 2) })
        {
            AssertExact(format, width, height, encoder);
        }

        static void AssertExact(PixelFormat format, int width, int height, GifEncoder encoder)
        {
            using var image = CreateAnimation(format, width, height, frameCount: 4, colorsPerFrame: 200, seed: width + (31 * height));
            var gif = Encode(image, encoder);
            var verification = GifOutputVerifier.Verify(gif, image, encoder, context: $"{format} {width}x{height}");
            Assert.All(verification.Errors, error => Assert.Null(error));
            AssertRoundTripsThroughLibraryDecoder(gif, verification);
        }
    }

    [Fact]
    public void PixelsBecomingTransparentNeverShowPreviousContent()
    {
        // Opaque, then partially transparent, then fully opaque, then fully transparent, then transparent where the previous
        // frame was opaque and opaque where it was transparent: each displayed frame is exactly its own pixels
        using var image = new Image<Rgba32>(9, 7);
        Fill(image.Frames[0], (x, y) => new Rgba32((byte)(x * 20), (byte)(y * 30), 200, 255));
        Fill(image.AppendFrame(), (x, y) => x < 4 ? default : new Rgba32(10, 20, 30, 255));
        Fill(image.AppendFrame(), (x, y) => new Rgba32(250, (byte)(x + y), 0, 255));
        Fill(image.AppendFrame(), (x, y) => new Rgba32(1, 2, 3, 0));
        Fill(image.AppendFrame(), (x, y) => ((x + y) & 1) == 0 ? new Rgba32(9, 9, 9, 255) : new Rgba32(255, 255, 255, 10));
        Fill(image.AppendFrame(), (x, y) => ((x + y) & 1) == 1 ? new Rgba32(9, 9, 9, 255) : new Rgba32(255, 255, 255, 10));
        foreach (var interlaced in new[] { false, true })
        {
            var encoder = new GifEncoder { Interlaced = interlaced };
            var gif = Encode(image, encoder);
            var verification = GifOutputVerifier.Verify(gif, image, encoder);
            Assert.Equal([false, true, false, true, true, true], verification.Reference.Images.Select(item => item.Control!.HasTransparency));
            Assert.All(verification.Reference.Images, item => Assert.Equal(2, item.Control!.DisposalMethod));
            AssertRoundTripsThroughLibraryDecoder(gif, verification);
        }
    }

    [Fact]
    public void EachFrameGetsItsOwnLocalPalette()
    {
        // Two frames of 200 disjoint colors each (400 in total): both exact, with different local color tables
        using var image = CreateAnimation(PixelFormat.Rgba32, 40, 20, frameCount: 2, colorsPerFrame: 200, seed: 3, transparent: false);
        var gif = Encode(image, new GifEncoder());
        var verification = GifOutputVerifier.Verify(gif, image, new GifEncoder());
        Assert.All(verification.Errors, error => Assert.Null(error));
        var tables = verification.Reference.Images.Select(item => item.LocalColorTable!.Value.ToArray()).ToList();
        Assert.HasCount(256 * 3, tables[0]);
        Assert.NotEqual(tables[0], tables[1]);
        var colors = verification.Intents.SelectMany(Colors).ToHashSet();
        Assert.HasCountGreaterThan(256, colors);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(255)]
    [InlineData(256)]
    public void MaxColorsBoundsThePaletteAndKeepsExactPalettesThatFit(int maxColors)
    {
        var encoder = new GifEncoder { Quantization = new QuantizeOptions { MaxColors = maxColors } };

        // Exactly maxColors opaque colors: exact; one more: quantized to maxColors entries. With transparency the transparent
        // entry takes a slot: maxColors - 1 colors are exact, maxColors are quantized
        Check(maxColors, transparent: false, exact: true);
        Check(maxColors + 1, transparent: false, exact: false);
        Check(maxColors - 1, transparent: true, exact: true);
        Check(maxColors, transparent: true, exact: false);

        void Check(int colors, bool transparent, bool exact)
        {
            using var image = Distinct(colors, transparent);
            var verification = GifOutputVerifier.Verify(Encode(image, encoder), image, encoder, context: $"{colors} colors, transparency {transparent}");
            Assert.Equal(exact, verification.Errors[0] is null);
            Assert.Equal(transparent, verification.Reference.Images[0].Control?.HasTransparency ?? false);
            Assert.HasCountLessThanOrEqual(maxColors, verification.Reference.Images[0].Indices.ToArray().Distinct());
        }
    }

    [Fact]
    public void QuantizationAndDitheringAreDeterministicAndBounded()
    {
        using var image = Photo(64, 48, seed: 5);
        foreach (var dithering in new[] { DitheringMode.None, DitheringMode.FloydSteinberg })
        {
            foreach (var interlaced in new[] { false, true })
            {
                var encoder = new GifEncoder { Interlaced = interlaced, Quantization = new QuantizeOptions { Dithering = dithering } };
                var gif = Encode(image, encoder);
                Assert.Equal(gif, Encode(image, encoder));

                // A writer to a non-seekable stream produces the same bytes as an eager save
                using var stream = new TestOutputStream();
                using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(image.Width, image.Height) { Encoder = encoder, ExpectedFrameCount = 1 }))
                {
                    writer.WriteFrame(((Image<Rgba32>)image).Frames[0]);
                    writer.Complete();
                }

                Assert.Equal(gif, stream.ToArray());
                var error = GifOutputVerifier.Verify(gif, image, encoder).Errors[0]!;
                Assert.True(error.Psnr > (dithering == DitheringMode.None ? 30 : 28) && error.MaxChannelBias < 1, $"{dithering}: {error.Describe()}");
            }
        }

        // Interlacing changes only the row order of the datastream: the same indices are decoded
        var plain = ReferenceGif.Parse(Encode(image, new GifEncoder { Quantization = new QuantizeOptions { Dithering = DitheringMode.FloydSteinberg } }));
        var interlacedGif = ReferenceGif.Parse(Encode(image, new GifEncoder { Interlaced = true, Quantization = new QuantizeOptions { Dithering = DitheringMode.FloydSteinberg } }));
        Assert.Equal(plain.Images[0].Indices.ToArray(), interlacedGif.Images[0].Indices.ToArray());
        Assert.True(interlacedGif.Images[0].Interlaced);
    }

    [Theory]
    [InlineData(false, DitheringMode.None)]
    [InlineData(true, DitheringMode.None)]
    [InlineData(false, DitheringMode.FloydSteinberg)]
    [InlineData(true, DitheringMode.FloydSteinberg)]
    [InlineData(false, DitheringMode.Bayer4x4)]
    public void LossyToleranceBoundsTheErrorItAddsToEachPixel(bool interlaced, DitheringMode dithering)
    {
        // A photo with a transparent rectangle: the transparent pixels stay transparent, and each opaque pixel is at most the
        // tolerance farther from its source color than the entry the color reduction gave it
        using var image = Photo(96, 64, seed: 9);
        image.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 20; y < 30; y++)
            {
                pixels.GetRowSpan(y)[10..40].Clear();
            }
        });

        var quantization = new QuantizeOptions { Dithering = dithering };
        var lossless = Encode(image, new GifEncoder { Interlaced = interlaced, Quantization = quantization });
        var reference = ReferenceGif.Parse(lossless).DecodeDisplayedFrames()[0];
        var source = ImageSnapshots.CaptureFrame(image.Frames[0]);
        var previousLength = lossless.Length;
        foreach (var tolerance in new[] { 30, 300, GifEncoder.MaxLossyTolerance })
        {
            var encoder = new GifEncoder { Interlaced = interlaced, Quantization = quantization, LossyTolerance = tolerance };
            var gif = Encode(image, encoder);
            Assert.Equal(gif, Encode(image, encoder));
            Assert.HasCountLessThan(previousLength, gif);
            previousLength = gif.Length;

            var lossy = ReferenceGif.Parse(gif).DecodeDisplayedFrames()[0];
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    Assert.Equal(reference.GetSample(x, y, 3), lossy.GetSample(x, y, 3));
                    if (reference.GetSample(x, y, 3) != 0)
                    {
                        var added = SquaredDistance(source, lossy, x, y) - SquaredDistance(source, reference, x, y);
                        Assert.True(added <= tolerance, $"tolerance {tolerance}: pixel ({x}, {y}) is {added} farther");
                    }
                }
            }

            // The library decoder reads the same pixels
            using var decoded = Image.Load<Rgba32>(gif);
            Assert.Equal(lossy.Span.ToArray(), ImageSnapshots.CaptureFrame(decoded.Frames[0]).Span.ToArray());
        }
    }

    [Fact]
    public void LossyToleranceKeepsExactPalettesAndIsValidated()
    {
        // A frame whose colors fit its palette is reproduced exactly whatever the tolerance
        using var exact = Distinct(100, transparent: true);
        Assert.Equal(Encode(exact, new GifEncoder()), Encode(exact, new GifEncoder { LossyTolerance = GifEncoder.MaxLossyTolerance }));

        // A writer to a non-seekable stream produces the same bytes as an eager save
        using var image = Photo(48, 40, seed: 3);
        var encoder = new GifEncoder { LossyTolerance = 100 };
        using var stream = new TestOutputStream();
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(image.Width, image.Height) { Encoder = encoder, ExpectedFrameCount = 1 }))
        {
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
        }

        Assert.Equal(Encode(image, encoder), stream.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new GifEncoder { LossyTolerance = -1 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new GifEncoder { LossyTolerance = GifEncoder.MaxLossyTolerance + 1 });
    }

    [Fact]
    public void LossyToleranceKeepsTheDisplayedFramesOfOptimizedAnimations()
    {
        // Animated frames with regions: each displayed frame keeps its transparency and its bound
        using var animation = Photo(40, 32, seed: 4);
        animation.AppendFrame();
        animation.AppendFrame();
        animation.Frames[1].ProcessPixelRows(pixels =>
        {
            for (var y = 5; y < 15; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 8; x < 30; x++)
                {
                    row[x] = new Rgba32((byte)(x * 7), (byte)(y * 9), 40, 255);
                }
            }
        });
        animation.Frames[2].ProcessPixelRows(pixels => pixels.GetRowSpan(3)[2..20].Clear());

        foreach (var optimize in new[] { false, true })
        {
            var lossless = ReferenceGif.Parse(Encode(animation, new GifEncoder { OptimizeFrames = optimize })).DecodeDisplayedFrames();
            var lossy = ReferenceGif.Parse(Encode(animation, new GifEncoder { OptimizeFrames = optimize, LossyTolerance = 200 })).DecodeDisplayedFrames();
            Assert.HasCount(3, lossy);
            for (var i = 0; i < 3; i++)
            {
                var source = ImageSnapshots.CaptureFrame(animation.Frames[i]);
                for (var y = 0; y < animation.Height; y++)
                {
                    for (var x = 0; x < animation.Width; x++)
                    {
                        Assert.Equal(lossless[i].GetSample(x, y, 3), lossy[i].GetSample(x, y, 3));
                        if (lossless[i].GetSample(x, y, 3) != 0)
                        {
                            Assert.True(SquaredDistance(source, lossy[i], x, y) <= SquaredDistance(source, lossless[i], x, y) + 200, $"frame {i}, pixel ({x}, {y})");
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void FloydSteinbergDitheringPreservesTheLocalAverageColor()
    {
        // A smooth gradient reduced to 4 colors: without dithering, bands; with error diffusion, the average over 8x8 blocks
        // stays close to the source
        using var image = new Image<Rgba32>(64, 64);
        Fill(image.Frames[0], (x, y) => new Rgba32((byte)(x * 4), (byte)(y * 4), 128, 255));
        var none = BlockError(image, new GifEncoder { Quantization = new QuantizeOptions { MaxColors = 4 } });
        var dithered = BlockError(image, new GifEncoder { Quantization = new QuantizeOptions { MaxColors = 4, Dithering = DitheringMode.FloydSteinberg } });
        Assert.True(dithered < none * 0.7, $"block error {dithered:F2} with dithering, {none:F2} without");

        // Exact palettes are never dithered (the error is zero everywhere)
        using var exact = Distinct(100, transparent: true);
        Assert.Equal(Encode(exact, new GifEncoder()), Encode(exact, new GifEncoder { Quantization = new QuantizeOptions { Dithering = DitheringMode.FloydSteinberg } }));
    }

    [Theory]
    [InlineData(DitheringMode.FloydSteinberg)]
    [InlineData(DitheringMode.Atkinson)]
    [InlineData(DitheringMode.Burkes)]
    [InlineData(DitheringMode.JarvisJudiceNinke)]
    [InlineData(DitheringMode.Sierra)]
    [InlineData(DitheringMode.SierraTwoRow)]
    [InlineData(DitheringMode.SierraLite)]
    [InlineData(DitheringMode.Stucki)]
    [InlineData(DitheringMode.Bayer2x2)]
    [InlineData(DitheringMode.Bayer4x4)]
    [InlineData(DitheringMode.Bayer8x8)]
    public void EveryDitheringModeHidesTheBandsAndIgnoresTheRowOrder(DitheringMode dithering)
    {
        using var image = new Image<Rgba32>(64, 64);
        Fill(image.Frames[0], (x, y) => new Rgba32((byte)(x * 4), (byte)(y * 4), 128, 255));
        var none = BlockError(image, new GifEncoder { Quantization = new QuantizeOptions { MaxColors = 4 } });
        var dithered = BlockError(image, new GifEncoder { Quantization = new QuantizeOptions { MaxColors = 4, Dithering = dithering } });
        Assert.True(dithered < none, $"{dithering}: block error {dithered:F2} with dithering, {none:F2} without");

        // Interlacing changes the order of the rows in the file, not the indexes the dithering gives them
        var plain = ReferenceGif.Parse(Encode(image, new GifEncoder { Quantization = new QuantizeOptions { MaxColors = 4, Dithering = dithering } }));
        var interlaced = ReferenceGif.Parse(Encode(image, new GifEncoder { Interlaced = true, Quantization = new QuantizeOptions { MaxColors = 4, Dithering = dithering } }));
        Assert.Equal(plain.Images[0].Indices.ToArray(), interlaced.Images[0].Indices.ToArray());
    }

    [Fact]
    public void AFixedPaletteIsTheColorTableOfEveryFrame()
    {
        using var image = Photo(40, 30, seed: 3);
        using (var second = new Image<Rgba32>(40, 30))
        {
            Fill(second.Frames[0], (x, y) => x < 5 ? default : new Rgba32((byte)(x * 6), (byte)(y * 8), 40));
            image.AppendFrame(second.Frames[0]);
        }
        ImagePalette palette;
        using (var builder = new PaletteBuilder())
        {
            builder.Add(image, TestContext.Current.CancellationToken);
            palette = builder.Build(32);
        }

        var gif = ReferenceGif.Parse(Encode(image, new GifEncoder { Quantization = new QuantizeOptions { Palette = palette, Dithering = DitheringMode.FloydSteinberg } }));

        // The opaque entries, sorted by color, then the transparent entry of the frame that has transparent pixels
        var opaque = palette.Colors.ToArray().Where(color => color.A == 255).Select(color => (color.R << 16) | (color.G << 8) | color.B).Order().ToArray();
        Assert.HasCount(31, opaque);
        foreach (var (frame, transparent) in gif.Images.Zip([false, true]))
        {
            var table = frame.LocalColorTable!.Value.ToArray();
            for (var i = 0; i < opaque.Length; i++)
            {
                Assert.Equal(opaque[i], (table[3 * i] << 16) | (table[(3 * i) + 1] << 8) | table[(3 * i) + 2]);
            }

            Assert.Equal(transparent, frame.Control?.HasTransparency ?? false);
            Assert.HasCountLessThanOrEqual(32, frame.Indices.ToArray().Distinct());
        }
    }

    [Fact]
    public void AFixedPaletteGetsTheAlphaReductionOfThePixels()
    {
        using var image = Photo(16, 8, seed: 4);
        var palette = new ImagePalette([new Rgba32(0, 0, 0), new Rgba32(255, 255, 255, 200), new Rgba32(255, 0, 0, 50)]);

        // Threshold: the entry below the threshold is dropped, the others keep their color
        var threshold = ReferenceGif.Parse(Encode(image, new GifEncoder { Quantization = new QuantizeOptions { Palette = palette } }));
        Assert.Equal([0, 0, 0, 255, 255, 255], threshold.Images[0].LocalColorTable!.Value.ToArray());

        // Flatten: every entry is composited over the background
        var background = new Rgba64(0, 0, 65535);
        var flatten = ReferenceGif.Parse(Encode(image, new GifEncoder { AlphaMode = GifAlphaMode.Flatten, BackgroundColor = background, Quantization = new QuantizeOptions { Palette = palette } }));
        Assert.Equal([0, 0, 0, 50, 0, 205, 200, 200, 255], flatten.Images[0].LocalColorTable!.Value.ToArray()[..9]);

        // No entry left, or no room left for the transparent entry
        Assert.Throws<ArgumentException>(() => Encode(image, new GifEncoder { Quantization = new QuantizeOptions { Palette = new ImagePalette([new Rgba32(1, 2, 3, 10)]) } }));
        var full = new ImagePalette(Enumerable.Range(0, 256).Select(i => new Rgba32((byte)i, (byte)i, 0)));
        Assert.Throws<ArgumentException>(() => Encode(image, new GifEncoder { Quantization = new QuantizeOptions { Palette = full } }));
        using var opaque = image.CloneAs<Rgb24>();
        Assert.HasCount(1, ReferenceGif.Parse(Encode(opaque, new GifEncoder { Quantization = new QuantizeOptions { Palette = full } })).Images);
    }

    [Fact]
    public void ObsoletePropertiesSetTheQuantization()
    {
#pragma warning disable CS0618 // The obsolete properties forward to Quantization
        var encoder = new GifEncoder { Quantization = new QuantizeOptions { DitherStrength = 0.5 }, MaxColors = 16, Dithering = GifDithering.FloydSteinberg };
        Assert.Equal(16, encoder.MaxColors);
        Assert.Equal(GifDithering.FloydSteinberg, encoder.Dithering);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GifEncoder { Dithering = (GifDithering)2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GifEncoder { MaxColors = 1 });
#pragma warning restore CS0618
        Assert.Equal(16, encoder.Quantization.MaxColors);
        Assert.Equal(DitheringMode.FloydSteinberg, encoder.Quantization.Dithering);
        Assert.Equal(0.5, encoder.Quantization.DitherStrength);
    }

    [Fact]
    public void AlphaThresholdSelectsTheTransparentPixels()
    {
        using var image = new Image<Rgba32>(5, 1);
        byte[] alphas = [0, 1, 127, 128, 255];
        Fill(image.Frames[0], (x, _) => new Rgba32(10, 20, 30, alphas[x]));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255 }, DecodeAlpha(Encode(image, new GifEncoder())));
        Assert.Equal(new byte[] { 0, 255, 255, 255, 255 }, DecodeAlpha(Encode(image, new GifEncoder { AlphaThreshold = 1 })));
        Assert.Equal(new byte[] { 255, 255, 255, 255, 255 }, DecodeAlpha(Encode(image, new GifEncoder { AlphaThreshold = 0 })));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 255 }, DecodeAlpha(Encode(image, new GifEncoder { AlphaThreshold = 255 })));

        // 16-bit alpha is compared after the nearest reduction to 8 bits: 0x7FFF is 127, 0x8000 is 128
        using var wide = new Image<Rgba64>(3, 1);
        ushort[] wideAlphas = [0x7FFF, 0x8000, 0x8080];
        wide.Frames[0].ProcessPixelRows(pixels =>
        {
            var row = pixels.GetRowSpan(0);
            for (var x = 0; x < 3; x++)
            {
                row[x] = new Rgba64(0x1234, 0x5678, 0x9ABC, wideAlphas[x]);
            }
        });
        var gif = Encode(wide, new GifEncoder());
        Assert.Equal(new byte[] { 0, 255, 255 }, DecodeAlpha(gif));
        GifOutputVerifier.Verify(gif, wide, new GifEncoder());
    }

    [Fact]
    public void FlattenCompositesOverTheBackgroundAndRequiresIt()
    {
        var background = new Rgba64(0x2000, 0x8000, 0xFFFF);
        foreach (var format in AllFormats)
        {
            AssertFlattened(format, background);
        }

        // Without a background, Flatten fails before any output (even for opaque pixels)
        using var opaque = Distinct(3, transparent: false);
        var missing = new GifEncoder { AlphaMode = GifAlphaMode.Flatten };
        Assert.Throws<ArgumentException>(() => opaque.Save(new ThrowingStream(), missing));
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(new ThrowingStream(), new ImageWriterOptions(2, 2) { Encoder = missing }));
        Assert.Throws<ArgumentException>(() => new GifEncoder { BackgroundColor = new Rgba64(1, 2, 3, 4) });

        static void AssertFlattened(PixelFormat format, Rgba64 background)
        {
            // The second frame of the generated animation has a transparent region (alpha formats)
            using var image = CreateAnimation(format, 6, 4, frameCount: 2, colorsPerFrame: 20, seed: 9);
            image.RemoveFrame(0);
            image.Animation = null;
            image.Frames[0].Metadata.Duration = FrameDuration.Zero;
            var encoder = new GifEncoder { AlphaMode = GifAlphaMode.Flatten, BackgroundColor = background };
            var gif = Encode(image, encoder);
            var verification = GifOutputVerifier.Verify(gif, image, encoder, context: format.ToString());
            Assert.Null(verification.Reference.Images[0].Control); // opaque still image, no delay: no Graphic Control Extension

            // The flattened colors are those of the shared converter
            using var flattened = image.CloneAs<Rgb24>(new PixelConversionOptions { BackgroundColor = background });
            using var decoded = Image.Load<Rgb24>(gif);
            Assert.Equal(StreamImages.GetBytes(flattened.Frames[0]), StreamImages.GetBytes(decoded.Frames[0]));
        }
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 100, 1)]
    [InlineData(1, 10, 10)]
    [InlineData(13, 4, 325)]
    [InlineData(65535, 100, 65535)]
    public void ExactDurationsAreWrittenAsHundredths(long numerator, long denominator, int hundredths)
    {
        using var image = CreateAnimation(PixelFormat.Rgba32, 3, 2, frameCount: 2, colorsPerFrame: 4, seed: 1);
        image.Frames[1].Metadata.Duration = new FrameDuration(numerator, denominator);
        foreach (var rounding in new[] { FrameDurationRounding.RequireExact, FrameDurationRounding.RoundToNearest })
        {
            var encoder = new GifEncoder { DurationRounding = rounding };
            var gif = Encode(image, encoder);
            GifOutputVerifier.Verify(gif, image, encoder);
            Assert.Equal(hundredths, EncodedFieldInspector.Inspect("gif", gif).FrameDelays[1]!.Hundredths);
            using var decoded = Image.Load(gif);
            Assert.Equal(new FrameDuration(numerator, denominator), decoded.Frames[1].Metadata.Duration);
        }
    }

    [Theory]
    [InlineData(1, 3, 33)]
    [InlineData(2, 3, 67)]
    [InlineData(1, 200, 1)] // half a hundredth: ties up
    [InlineData(1, 201, 0)]
    [InlineData(1, 1000, 0)]
    [InlineData(655_354, 1000, 65535)]
    public void InexactDurationsRoundToTheNearestHundredthByDefault(long numerator, long denominator, int hundredths)
    {
        using var image = CreateAnimation(PixelFormat.Rgba32, 3, 2, frameCount: 2, colorsPerFrame: 4, seed: 1);
        image.Frames[0].Metadata.Duration = new FrameDuration(numerator, denominator);
        var gif = Encode(image, new GifEncoder());
        Assert.Equal(hundredths, EncodedFieldInspector.Inspect("gif", gif).FrameDelays[0]!.Hundredths);
        Assert.Equal(hundredths, GifOutputVerifier.GetNearestDelay(new FrameDuration(numerator, denominator)));
        GifOutputVerifier.Verify(gif, image, new GifEncoder());

        // RequireExact rejects them before any output
        Assert.Equal("GIF frame duration precision", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new GifEncoder { DurationRounding = FrameDurationRounding.RequireExact })).Feature);
    }

    [Theory]
    [InlineData(655_355, 1000)] // rounds to 65,536 hundredths
    [InlineData(656, 1)]
    [InlineData(long.MaxValue, 1)]
    public void OutOfRangeDurationsThrowInsteadOfClamping(long numerator, long denominator)
    {
        using var image = CreateAnimation(PixelFormat.Rgba32, 3, 2, frameCount: 2, colorsPerFrame: 4, seed: 1);
        image.Frames[1].Metadata.Duration = new FrameDuration(numerator, denominator);
        foreach (var rounding in new[] { FrameDurationRounding.RequireExact, FrameDurationRounding.RoundToNearest })
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new GifEncoder { DurationRounding = rounding }));
            Assert.Equal(numerator * 100 % denominator == 0 || rounding == FrameDurationRounding.RoundToNearest ? "GIF frame duration range" : "GIF frame duration precision", exception.Feature);
        }
    }

    [Fact]
    public void UnrepresentableDurationsKeepTheWriterUsable()
    {
        using var frames = CreateAnimation(PixelFormat.Rgba32, 4, 3, frameCount: 2, colorsPerFrame: 8, seed: 2);
        using var stream = new TestOutputStream();
        using var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(4, 3) { Encoder = new GifEncoder { DurationRounding = FrameDurationRounding.RequireExact } });
        var frame = ((Image<Rgba32>)frames).Frames[0];
        frame.Metadata.Duration = new FrameDuration(1, 3);
        Assert.Throws<UnsupportedImageFeatureException>(() => writer.WriteFrame(frame));
        Assert.Equal(0, stream.BytesWritten);
        frame.Metadata.Duration = new FrameDuration(1, 4);
        writer.WriteFrame(frame);
        writer.WriteFrame(((Image<Rgba32>)frames).Frames[1]);
        writer.Complete();
        Assert.Equal([25, (int)GifOutputVerifier.GetNearestDelay(frames.Frames[1].Metadata.Duration)], EncodedFieldInspector.Inspect("gif", stream.ToArray()).FrameDelays.Select(delay => delay!.Hundredths!.Value));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(1, null)]
    [InlineData(2, 1)]
    [InlineData(10, 9)]
    [InlineData(65_536, 65_535)]
    public void TotalPlaysMapToTheNetscapeLoopCount(int? totalPlays, int? loopCount)
    {
        using var image = CreateAnimation(PixelFormat.Rgba32, 3, 2, frameCount: 2, colorsPerFrame: 4, seed: 1);
        image.Animation = new AnimationMetadata { TotalPlays = totalPlays };
        var gif = Encode(image, new GifEncoder());
        Assert.Equal(loopCount, EncodedFieldInspector.Inspect("gif", gif).LoopValue);
        GifOutputVerifier.Verify(gif, image, new GifEncoder());
        using var decoded = Image.Load(gif);
        Assert.Equal(totalPlays, decoded.Animation!.TotalPlays);

        // More than 65,536 plays cannot be represented (never clamped)
        image.Animation.TotalPlays = 65_537;
        Assert.Equal("GIF play count", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new GifEncoder())).Feature);
    }

    [Fact]
    public void StillImagesAndSingleFrameAnimationsAreDistinguished()
    {
        // A still image: no loop extension, disposal 0, a Graphic Control Extension only for transparency or a delay
        using var still = Distinct(5, transparent: false);
        var gif = Encode(still, new GifEncoder());
        var reference = GifOutputVerifier.Verify(gif, still, new GifEncoder()).Reference;
        Assert.Equal(["Image"], reference.Blocks);
        using (var decoded = Image.Load(gif))
        {
            Assert.False(decoded.IsAnimated);
        }

        still.Frames[0].Metadata.Duration = new FrameDuration(1, 2);
        reference = GifOutputVerifier.Verify(Encode(still, new GifEncoder()), still, new GifEncoder()).Reference;
        Assert.Equal(["GCE", "Image"], reference.Blocks);
        Assert.Equal(0, reference.Images[0].Control!.DisposalMethod);

        // A one-frame animation keeps its (infinite) loop extension and is decoded as an animation
        still.Animation = new AnimationMetadata();
        gif = Encode(still, new GifEncoder());
        reference = GifOutputVerifier.Verify(gif, still, new GifEncoder()).Reference;
        Assert.Equal(["Loop", "GCE", "Image"], reference.Blocks);
        using (var decoded = Image.Load(gif))
        {
            Assert.True(decoded.IsAnimated);
            Assert.Null(decoded.Animation!.TotalPlays);
        }

        // An unknown-count writer is an animation (it may receive several frames): default infinite loop
        using var stream = new TestOutputStream();
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(still.Width, still.Height) { Encoder = new GifEncoder() }))
        {
            writer.WriteFrame(((Image<Rgba32>)still).Frames[0]);
            writer.Complete();
        }

        Assert.Equal(0, EncodedFieldInspector.Inspect("gif", stream.ToArray()).LoopValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheUserInputFlagIsWrittenInTheGraphicControlExtension(bool optimizeFrames)
    {
        using var image = CreateAnimation(PixelFormat.Rgb24, 4, 3, frameCount: 4, colorsPerFrame: 3, seed: 5);
        var plain = Encode(image, new GifEncoder { OptimizeFrames = optimizeFrames });
        image.Frames[0].Metadata.WaitsForUserInput = true;
        image.Frames[3].Metadata.WaitsForUserInput = true;
        bool[] expected = [true, false, false, true];
        foreach (var handling in Enum.GetValues<MetadataHandling>())
        {
            // The flag is the timing of the frame, like its duration: it is not optional metadata
            var gif = Encode(image, new GifEncoder { OptimizeFrames = optimizeFrames, MetadataHandling = handling });
            Assert.Equal(expected, GetPackedFields(gif).Select(packed => (packed & 0b10) != 0));
            using var decoded = Image.Load(gif);
            Assert.Equal(expected, decoded.Frames.Select(frame => frame.Metadata.WaitsForUserInput));
            Assert.Equal(image.Frames.Select(frame => frame.Metadata.Duration), decoded.Frames.Select(frame => frame.Metadata.Duration));
        }

        // Without the flag, the file is the one of an image that never had it
        image.Frames[0].Metadata.WaitsForUserInput = false;
        image.Frames[3].Metadata.WaitsForUserInput = false;
        Assert.Equal(plain, Encode(image, new GifEncoder { OptimizeFrames = optimizeFrames }));
        Assert.All(GetPackedFields(plain), packed => Assert.Equal(0, packed & 0b10));

        static List<byte> GetPackedFields(byte[] gif)
        {
            var result = new List<byte>();
            byte[] introducer = [0x21, 0xF9, 4];
            for (var i = gif.AsSpan().IndexOf(introducer); i >= 0;)
            {
                result.Add(gif[i + 3]);
                var next = gif.AsSpan(i + 8).IndexOf(introducer);
                i = next < 0 ? -1 : i + 8 + next;
            }

            return result;
        }
    }

    [Fact]
    public void AStillImageKeepsTheUserInputFlagAndTheOtherFormatsIgnoreIt()
    {
        using var image = new Image<Rgb24>(1, 1, new Rgb24(255, 0, 0));
        Assert.DoesNotContain("GCE", ReferenceGif.Parse(Encode(image, new GifEncoder())).Blocks);
        image.Frames[0].Metadata.WaitsForUserInput = true;
        using (var decoded = Image.Load(Encode(image, new GifEncoder())))
        {
            Assert.True(decoded.Frames[0].Metadata.WaitsForUserInput);
        }

        // Web browsers show the frames of a GIF file at their durations whatever the flag: the same animation in another
        // format is the one that is displayed
        using var animation = CreateAnimation(PixelFormat.Rgb24, 2, 2, frameCount: 2, colorsPerFrame: 2, seed: 5);
        animation.Frames[0].Metadata.WaitsForUserInput = true;
        using var stream = new MemoryStream();
        animation.Save(stream, new WebPEncoder());
        using var webp = Image.Load(stream.ToArray());
        Assert.Equal([false, false], webp.Frames.Select(frame => frame.Metadata.WaitsForUserInput));
        Assert.Equal(animation.Frames.Select(frame => frame.Metadata.Duration), webp.Frames.Select(frame => frame.Metadata.Duration));
    }

    [Fact]
    public void CommentsAnIccProfileAndAnXmpPacketAreTheOnlyMetadataAndFollowThePolicy()
    {
        using var image = CreateAnimation(PixelFormat.Rgba32, 3, 2, frameCount: 2, colorsPerFrame: 4, seed: 1);
        var longComment = new string('é', 600); // Latin-1, several sub-blocks
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "first"));
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, ""));
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, longComment));
        var gif = Encode(image, new GifEncoder());
        var reference = GifOutputVerifier.Verify(gif, image, new GifEncoder()).Reference;
        Assert.Equal(["first", "", longComment], reference.Comments);
        Assert.Equal(["Loop", "Comment", "Comment", "Comment", "GCE", "Image", "GCE", "Image"], reference.Blocks);
        using (var decoded = Image.Load(gif))
        {
            Assert.Equal(["first", "", longComment], decoded.Metadata.TextEntries.Select(entry => entry.Value));
        }

        // Comments that would not read back (not Latin-1, keywords other than Comment) and every other kind of metadata
        // follow MetadataHandling: Strict throws before any output, DiscardUnsupported drops them, Strip writes nothing
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "snow ☃"));
        Assert.Equal("Metadata: text entry 'Comment'", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new GifEncoder())).Feature);
        image.Metadata.Resolution = new ImageResolution(72, 72);
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new GifEncoder()));
        Assert.Equal(["first", "", longComment], ReferenceGif.Parse(Encode(image, new GifEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported })).Comments);
        Assert.Empty(ReferenceGif.Parse(Encode(image, new GifEncoder { MetadataHandling = MetadataHandling.Strip })).Comments);
    }

    [Fact]
    public void ThePixelAspectRatioByteIsWrittenForTheRatiosItExpresses()
    {
        using var image = new Image<Rgb24>(2, 1);
        Assert.Equal(0, Encode(image, new GifEncoder())[12]);
        foreach (var (horizontal, vertical, value) in new (uint, uint, byte)[]
        {
            // value = 64 * width / height - 15
            (1, 4, 1), (16, 64, 1), (17, 64, 2), (1, 1, 49), (3, 3, 49), (17, 16, 53), (2, 1, 113), (4, 1, 241), (135, 32, 255), (0x80000000, 0x40000000, 113),
        })
        {
            image.Metadata.PixelAspectRatio = new PixelAspectRatio(horizontal, vertical);
            var gif = Encode(image, new GifEncoder());
            Assert.Equal(value, gif[12]);
            using var decoded = Image.Load(gif);
            Assert.Equal(image.Metadata.PixelAspectRatio.Ratio, decoded.Metadata.PixelAspectRatio?.Ratio);
            Assert.Equal(0, Encode(image, new GifEncoder { MetadataHandling = MetadataHandling.Strip })[12]);
        }

        // Below 1/4, above 270/64, and between two multiples of 1/64
        foreach (var (horizontal, vertical) in new (uint, uint)[] { (15, 64), (271, 64), (5, 1), (4, 3), (1, 3), (113, 128), (uint.MaxValue, 1), (1, uint.MaxValue) })
        {
            image.Metadata.PixelAspectRatio = new PixelAspectRatio(horizontal, vertical);
            Assert.StartsWith("Metadata: pixel aspect ratio", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new GifEncoder())).Feature, StringComparison.Ordinal);
            Assert.Equal(0, Encode(image, new GifEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported })[12]);
        }
    }

    [Fact]
    public void EveryPixelAspectRatioByteRoundTrips()
    {
        using var image = new Image<Rgb24>(1, 1);
        var gif = Encode(image, new GifEncoder());
        for (var value = 0; value <= 255; value++)
        {
            gif[12] = (byte)value;
            using var decoded = Image.Load(gif);
            Assert.Equal(value == 0 ? null : (value + 15) / 64.0, decoded.Metadata.PixelAspectRatio?.Ratio);
            Assert.Equal(value, Encode(decoded, new GifEncoder())[12]);
        }
    }

    [Fact]
    public void AnIccProfileAndAnXmpPacketAreWrittenAsApplicationExtensions()
    {
        using var image = CreateAnimation(PixelFormat.Rgba32, 3, 2, frameCount: 1, colorsPerFrame: 4, seed: 2);
        var profile = IccTestProfiles.Rgb(IccTestProfiles.SrgbColorants, IccTestProfiles.SrgbCurve());
        var padding = new string('x', 700);
        var packet = Encoding.UTF8.GetBytes($"<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\" a=\"{padding}\"/><?xpacket end=\"w\"?>");
        image.Metadata.IccProfile = profile;
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(packet));
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "c"));
        var gif = Encode(image, new GifEncoder());

        // Before the first image: ICCRGBG1012 with the profile in data sub-blocks, then XMP DataXMP with the packet as it is
        // and the 257-byte magic trailer of the XMP specification (part 3), so that a reader that walks the bytes as data
        // sub-blocks reaches the block terminator
        Assert.Equal(["Loop", "Application", "Application", "Comment", "GCE", "Image"], ReferenceGif.Parse(gif).Blocks);
        byte[] iccHeader = [0x21, 0xFF, 0x0B, .. "ICCRGBG1012"u8];
        byte[] xmpHeader = [0x21, 0xFF, 0x0B, .. "XMP DataXMP"u8];
        var icc = gif.AsSpan().IndexOf(iccHeader);
        var xmp = gif.AsSpan().IndexOf(xmpHeader);
        Assert.True(icc > 0 && xmp > icc);
        var joined = new List<byte>();
        var position = icc + 14;
        while (gif[position] != 0)
        {
            joined.AddRange(gif.AsSpan(position + 1, gif[position]));
            position += 1 + gif[position];
        }

        Assert.Equal(profile.Data.ToArray(), joined);
        Assert.Equal(xmp, position + 1);
        var stored = gif.AsSpan(xmp + 14, packet.Length + 258).ToArray();
        Assert.Equal(packet, stored[..packet.Length]);
        Assert.Equal([0x01, .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i)), 0x00], stored[packet.Length..]);

        using var decoded = Image.Load(gif);
        Assert.Equal(profile.Data.ToArray(), decoded.Metadata.IccProfile!.Data.ToArray());
        Assert.Equal(packet, decoded.Metadata.XmpProfile!.Data.ToArray());
        Assert.Equal(["c"], decoded.Metadata.TextEntries.Select(entry => entry.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownFrameCountsStreamWithMemoryIndependentOfTheFrameCount(bool asynchronous)
    {
        const int Width = 96;
        const int Height = 64;
        var peaks = new List<long>();
        using var frames = CreateAnimation(PixelFormat.Rgba32, Width, Height, frameCount: 3, colorsPerFrame: 255, seed: 4);
        Fill(((Image<Rgba32>)frames).Frames[2], (x, y) => new Rgba32((byte)(x * 2), (byte)(y * 3), (byte)((x * y) & 0xFF), (x & 7) == 0 ? (byte)0 : (byte)255)); // quantized
        foreach (var count in new[] { 2, 30 })
        {
            using var stream = new TestOutputStream { ForbidSynchronousWrites = asynchronous, ForbidAsynchronousWrites = !asynchronous };
            var options = new ImageWriterOptions(Width, Height) { Encoder = new GifEncoder { Interlaced = true, Quantization = new QuantizeOptions { Dithering = DitheringMode.FloydSteinberg } } };
            using (var writer = Image.CreateWriter<Rgba32>(stream, options))
            {
                var previous = 0L;
                for (var i = 0; i < count; i++)
                {
                    var frame = ((Image<Rgba32>)frames).Frames[i % 3];
                    if (asynchronous)
                    {
                        await writer.WriteFrameAsync(frame, XunitCancellationToken);
                    }
                    else
                    {
                        writer.WriteFrame(frame);
                    }

                    // Each frame reaches the destination when its call returns
                    Assert.True(stream.BytesWritten - previous > 100, $"frame {i}: {stream.BytesWritten - previous} bytes written");
                    previous = stream.BytesWritten;
                }

                if (asynchronous)
                {
                    await writer.CompleteAsync(XunitCancellationToken);
                }
                else
                {
                    writer.Complete();
                }

                peaks.Add(writer.Core.Scope.GetDiagnostics().PeakLiveBytes);
                Assert.Equal(0, writer.Core.Scope.LiveBytes);
            }

            var reference = ReferenceGif.Parse(stream.ToArray());
            Assert.Equal(count, reference.Images.Count);
            var displayed = reference.DecodeDisplayedFrames();
            for (var i = 0; i < count; i++)
            {
                var intent = GifOutputVerifier.ToIntent(frames.Frames[i % 3], new GifEncoder());
                if (i % 3 != 2)
                {
                    Assert.True(PixelBufferComparer.Matches(intent, displayed[i], ComparisonPolicy.Exact), $"frame {i}");
                }
            }
        }

        // The working memory (rows, histogram, string table, index plane) never depends on the number of frames
        Assert.Equal(peaks[0], peaks[1]);
        Assert.True(peaks[1] < 4L * 1024 * 1024, $"Peak writer memory {peaks[1]} bytes.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(40)]
    [InlineData(800)]
    [InlineData(5_000)]
    [InlineData(9_000)]
    public async Task FailingStreamsFaultTheWriterAndReleaseItsState(long failAt)
    {
        using var image = Photo(64, 64, seed: 12);
        image.AppendFrame(image.Frames[0]);
        image.AppendFrame(image.Frames[0]);
        Assert.HasCountGreaterThan(9_000, Encode(image, new GifEncoder()));
        foreach (var asynchronous in new[] { false, true })
        {
            using var stream = new TestOutputStream { FailAtPosition = failAt };
            var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(64, 64) { Encoder = new GifEncoder() });
            try
            {
                if (asynchronous)
                {
                    await Assert.ThrowsAsync<InjectedIOException>(async () =>
                    {
                        foreach (var frame in ((Image<Rgba32>)image).Frames)
                        {
                            await writer.WriteFrameAsync(frame, XunitCancellationToken);
                        }

                        await writer.CompleteAsync(XunitCancellationToken);
                    });
                }
                else
                {
                    Assert.Throws<InjectedIOException>(() =>
                    {
                        foreach (var frame in ((Image<Rgba32>)image).Frames)
                        {
                            writer.WriteFrame(frame);
                        }

                        writer.Complete();
                    });
                }

                Assert.Equal(0, writer.Core.Scope.LiveBytes);
                Assert.Throws<InvalidOperationException>(() => writer.WriteFrame(((Image<Rgba32>)image).Frames[0])); // faulted
                Assert.True(stream.BytesWritten <= failAt);
            }
            finally
            {
                writer.Dispose();
            }

            Assert.False(stream.IsDisposed);
        }
    }

    [Fact]
    public async Task CancellationDuringALaterFrameFaultsTheWriter()
    {
        using var image = Photo(512, 384, seed: 13);
        image.AppendFrame(image.Frames[0]);
        int firstFrameLength;
        using (var first = image.CloneFrame(0))
        {
            firstFrameLength = Encode(first, new GifEncoder()).Length;
        }

        using var source = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        using var stream = new TestOutputStream { CancellationSource = source, CancelAtPosition = firstFrameLength + 1_000 };
        await using var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(512, 384) { Encoder = new GifEncoder() });
        await writer.WriteFrameAsync(((Image<Rgba32>)image).Frames[0], source.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteFrameAsync(((Image<Rgba32>)image).Frames[1], source.Token).AsTask());
        Assert.Equal(0, writer.Core.Scope.LiveBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CompleteAsync(XunitCancellationToken).AsTask());
    }

    [Fact]
    public async Task FailedPathSavesPreserveTheDestinationAndPublishNothing()
    {
        var directory = TestFiles.CreateDirectory();
        try
        {
            var path = directory / "out.gif";
            await File.WriteAllBytesAsync(path, "previous"u8.ToArray(), XunitCancellationToken);
            using var image = CreateAnimation(PixelFormat.Rgba32, 8, 8, frameCount: 3, colorsPerFrame: 30, seed: 14);

            // Late failure: frames 0-1 were written to the temporary file, then frame 2 cannot be leased
            image.Frames[2].ProcessPixelBytes(_ => Assert.Throws<InvalidOperationException>(() => image.Save(path)));

            // Early failures: unrepresentable duration, pre-canceled token, missing flatten background
            image.Frames[1].Metadata.Duration = new FrameDuration(700, 1);
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(path));
            image.Frames[1].Metadata.Duration = new FrameDuration(1, 100);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.SaveAsync(path, cancellationToken: new CancellationToken(canceled: true)));
            Assert.Throws<ArgumentException>(() => image.Save(path, new GifEncoder { AlphaMode = GifAlphaMode.Flatten }));
            Assert.Equal("previous"u8.ToArray(), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            Assert.Equal(["out.gif"], Directory.GetFileSystemEntries(directory).Select(Path.GetFileName));

            // An uncompleted writer publishes nothing either
            using (var writer = Image.CreateWriter<Rgba32>(path, new ImageWriterOptions(8, 8)))
            {
                writer.WriteFrame(((Image<Rgba32>)image).Frames[0]);
                writer.WriteFrame(((Image<Rgba32>)image).Frames[1]);
            }

            Assert.Equal("previous"u8.ToArray(), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            Assert.Equal(["out.gif"], Directory.GetFileSystemEntries(directory).Select(Path.GetFileName));

            await image.SaveAsync(path, cancellationToken: XunitCancellationToken);
            GifOutputVerifier.Verify(await File.ReadAllBytesAsync(path, XunitCancellationToken), image, new GifEncoder());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EditedDecodedAnimationsSaveTheIntendedDisplayedFrames()
    {
        // A decoded GIF re-encoded after edits: its own frame structure never leaks into the output
        using var source = CreateAnimation(PixelFormat.Rgba32, 10, 6, frameCount: 4, colorsPerFrame: 40, seed: 15);
        using var decoded = Image.Load(Encode(source, new GifEncoder()));
        decoded.MoveFrame(3, 0);
        decoded.RemoveFrame(2);
        Fill(((Image<Rgba32>)decoded).Frames[1], (x, y) => x > 5 ? default : new Rgba32(1, 2, 3, 255));
        decoded.Resize(new ResizeOptions(7, 9) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.NearestNeighbor }, XunitCancellationToken);
        var gif = Encode(decoded, new GifEncoder());
        var verification = GifOutputVerifier.Verify(gif, decoded, new GifEncoder());
        Assert.All(verification.Errors, error => Assert.Null(error));
    }

    [Theory]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    [InlineData(2, 1)]
    [InlineData(2, 70_000)]
    [InlineData(4, 70_000)]
    [InlineData(16, 100_000)]
    [InlineData(256, 100_000)]
    [InlineData(256, 3)]
    public void LzwDatastreamsDecodeWithBothDecoders(int entries, int length)
    {
        // Random and highly repetitive index sequences: code size growth, full tables and clear codes
        var random = new Random(entries + length);
        foreach (var repetitive in new[] { false, true })
        {
            var indices = new byte[length];
            for (var i = 0; i < length; i++)
            {
                indices[i] = (byte)(repetitive ? (i / 37) % entries : random.Next(entries));
            }

            var codeSize = GifLzwEncoder.GetMinimumCodeSize(entries);
            var scope = new AllocationScope(new ImageResourceLimits());
            byte[] blocks;
            using (var output = new ImageOutputBuffer(scope))
            using (var encoder = new GifLzwEncoder(scope))
            {
                encoder.Reset(codeSize);
                for (var offset = 0; offset < length; offset += 1000)
                {
                    encoder.Write(indices.AsSpan(offset, Math.Min(1000, length - offset)), output);
                }

                encoder.Finish(output);
                blocks = output.WrittenMemory.ToArray();
            }

            // The sub-blocks: at most 255 bytes each, then the terminator
            var data = new List<byte>();
            var position = 0;
            while (blocks[position] != 0)
            {
                data.AddRange(blocks.AsSpan(position + 1, blocks[position]).ToArray());
                position += 1 + blocks[position];
            }

            Assert.Equal(blocks.Length - 1, position);

            // The library decoder
            using (var decoder = new GifLzwDecoder(scope))
            {
                decoder.Reset(codeSize);
                ReadOnlySpan<byte> input = data.ToArray();
                var decoded = new byte[length];
                var count = decoder.Decode(ref input, decoded);
                Assert.Equal(length, count);
                Assert.Equal(indices, decoded);
                decoder.ReadTrailer(ref input);
                Assert.True(decoder.IsEnded);
            }

            Assert.Equal(0, scope.LiveBytes);
        }
    }

    [Fact]
    public void InterlacedRowOrderFollowsTheFourPasses()
    {
        for (var height = 1; height <= 20; height++)
        {
            var expected = new[] { (0, 8), (4, 8), (2, 4), (1, 2) }.SelectMany(pass => Enumerable.Range(0, height).Where(y => y >= pass.Item1 && (y - pass.Item1) % pass.Item2 == 0)).ToArray();
            Assert.Equal(expected, Enumerable.Range(0, height).Select(index => GifEncoderCodec.GetInterlacedRow(index, height)));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void QuantizerPalettesAreSortedBoundedAndExactWhenTheyFit()
    {
        var scope = new AllocationScope(new ImageResourceLimits());
        using var quantizer = new PaletteQuantizer(scope);
        var random = new Random(7);
        var keys = Enumerable.Range(0, 5000).Select(_ => random.Next(1 << 24)).ToArray();
        foreach (var target in new[] { 1, 2, 17, 255, 256 })
        {
            quantizer.Begin(256);
            quantizer.Add(keys);
            quantizer.BuildPalette(target);
            Assert.False(quantizer.IsExact);
            Assert.InRange(quantizer.PaletteCount, 1, target);
            Assert.Equal(quantizer.Palette.ToArray().Order(), quantizer.Palette.ToArray());
            Assert.HasCount(quantizer.Palette.Length, quantizer.Palette.ToArray().Distinct());
        }

        quantizer.Begin(256);
        quantizer.Add(keys.AsSpan(0, 200));
        quantizer.Add([PaletteQuantizer.TransparentKey]);
        quantizer.BuildPalette(255);
        Assert.True(quantizer.IsExact && quantizer.HasTransparency);
        Assert.Equal(keys.Take(200).Distinct().Order(), quantizer.Palette.ToArray());
        foreach (var key in keys.Take(200))
        {
            Assert.Equal(key, quantizer.Palette[quantizer.Map(key)]);
        }

        // Too many exactly known colors for the requested palette (the transparent slot): median cut on the exact colors
        quantizer.Begin(256);
        quantizer.Add(keys.AsSpan(0, 256));
        quantizer.BuildPalette(255);
        Assert.False(quantizer.IsExact);
        Assert.InRange(quantizer.PaletteCount, 200, 255);
    }

    public static TheoryData<string, bool> OptimizedFrameCases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in DeltaFrameAnimations.Names)
        {
            data.Add(name, false);
            data.Add(name, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OptimizedFrameCases))]
    public void OptimizedFramesReproduceEveryDisplayedFrame(string name, bool interlaced)
    {
        using var image = DeltaFrameAnimations.Create(name);
        var encoder = new GifEncoder { OptimizeFrames = true, Interlaced = interlaced };
        var gif = Encode(image, encoder);
        var verification = GifOutputVerifier.Verify(gif, image, encoder, context: name);
        Assert.All(verification.Errors, error => Assert.Null(error));
        Assert.Equal(3, verification.Reference.TotalPlays);
        AssertRoundTripsThroughLibraryDecoder(gif, verification);

        // The same displayed frames as the full-frame output, in fewer bytes
        var full = Encode(image, new GifEncoder { Interlaced = interlaced });
        var fullFrames = ReferenceGif.Parse(full).DecodeDisplayedFrames();
        for (var i = 0; i < fullFrames.Count; i++)
        {
            Assert.True(PixelBufferComparer.Matches(fullFrames[i], verification.Displayed[i], ComparisonPolicy.Exact), $"{name} frame {i}");
        }

        Assert.InRange(gif.Length, 1, full.Length);
    }

    [Fact]
    public void OptimizedFramesStoreTheRegionThatChanges()
    {
        // A sprite moves over a background that does not change: each frame covers the old and the new place of the sprite
        using var image = DeltaFrameAnimations.Create("sprite-opaque");
        var reference = ReferenceGif.Parse(Encode(image, new GifEncoder { OptimizeFrames = true }));
        Assert.True(reference.Images[0].CoversCanvas(image.Width, image.Height));
        for (var i = 1; i < reference.Images.Count; i++)
        {
            var region = reference.Images[i];
            Assert.Equal((3 * i, 4 + i, 9, 6), (region.Left, region.Top, region.Width, region.Height));
            Assert.Equal(1, reference.Images[i - 1].Control!.DisposalMethod);
            Assert.Equal((ushort)(5 * (i + 1)), region.Control!.DelayHundredths);
        }
    }

    [Fact]
    public void OptimizedFramesClearASpriteOnATransparentCanvas()
    {
        using var image = DeltaFrameAnimations.Create("sprite-transparent");
        var reference = ReferenceGif.Parse(Encode(image, new GifEncoder { OptimizeFrames = true }));
        for (var i = 1; i < reference.Images.Count; i++)
        {
            // "Restore to background" clears the previous sprite: the frame is only its own sprite
            var region = reference.Images[i];
            Assert.Equal((3 + (3 * i), 5 + i, 6, 5), (region.Left, region.Top, region.Width, region.Height));
            Assert.Equal(2, reference.Images[i - 1].Control!.DisposalMethod);
        }
    }

    [Fact]
    public void OptimizedFramesRestoreTheCanvasUnderABlinkingRegion()
    {
        using var image = DeltaFrameAnimations.Create("blink");
        var reference = ReferenceGif.Parse(Encode(image, new GifEncoder { OptimizeFrames = true }));
        for (var i = 1; i < reference.Images.Count; i++)
        {
            var region = reference.Images[i];
            if (i % 2 == 1)
            {
                // The square appears, then "restore to previous" removes it
                Assert.Equal((10, 5, 4, 4), (region.Left, region.Top, region.Width, region.Height));
                if (i < reference.Images.Count - 1)
                {
                    Assert.Equal(3, region.Control!.DisposalMethod);
                }
            }
            else
            {
                Assert.Equal((0, 0, 1, 1), (region.Left, region.Top, region.Width, region.Height));
            }
        }
    }

    [Fact]
    public void OptimizedFramesWriteUnchangedFramesAsOneTransparentPixel()
    {
        using var image = DeltaFrameAnimations.Create("unchanged");
        var reference = ReferenceGif.Parse(Encode(image, new GifEncoder { OptimizeFrames = true }));
        Assert.Equal(image.Frames.Count, reference.Images.Count);
        foreach (var i in new[] { 2, 4 })
        {
            var region = reference.Images[i];
            Assert.Equal((0, 0, 1, 1), (region.Left, region.Top, region.Width, region.Height));
            Assert.True(region.Control!.HasTransparency);
            Assert.Equal(region.Control.TransparentIndex, region.Indices.Span[0]);

            // The frame keeps its own duration: it is not merged into the previous one
            Assert.Equal((ushort)(5 * (i + 1)), region.Control.DelayHundredths);
        }
    }

    [Fact]
    public void OptimizedFramesGrowThePreviousRegionToClearPixelsThatBecomeTransparent()
    {
        // Frame 1 changes one pixel; frame 2 makes another pixel transparent, which a GIF frame cannot draw: the region of
        // frame 1 grows to cover it, and its disposal clears it
        using var image = new Image<Rgba32>(10, 10);
        image.AppendFrame();
        image.AppendFrame();
        for (var i = 0; i < 3; i++)
        {
            var index = i;
            Fill(image.Frames[i], (x, y) => (index, x, y) switch
            {
                (>= 1, 2, 2) => new Rgba32(0, 0, 255, 255),
                (2, 8, 8) => default,
                _ => new Rgba32(255, 255, (byte)(x * 10), 255),
            });
        }

        image.Animation = new AnimationMetadata();
        var encoder = new GifEncoder { OptimizeFrames = true };
        var gif = Encode(image, encoder);
        var verification = GifOutputVerifier.Verify(gif, image, encoder);
        Assert.All(verification.Errors, error => Assert.Null(error));
        var images = verification.Reference.Images;
        Assert.Equal((2, 2, 7, 7, 2), (images[1].Left, images[1].Top, images[1].Width, images[1].Height, images[1].Control!.DisposalMethod));
        Assert.Equal((2, 2, 7, 7), (images[2].Left, images[2].Top, images[2].Width, images[2].Height));
        AssertRoundTripsThroughLibraryDecoder(gif, verification);
    }

    [Fact]
    public void OptimizedFramesWriteUnchangedPixelsInTheirColorsWhenThePaletteIsFull()
    {
        // 256 colors in the region: a transparent entry for the unchanged pixels would be a 257th entry and reduce the colors
        using var image = DeltaFrameAnimations.Create("full-palette");
        var encoder = new GifEncoder { OptimizeFrames = true };
        var verification = GifOutputVerifier.Verify(Encode(image, encoder), image, encoder);
        Assert.All(verification.Errors, error => Assert.Null(error));
        var last = verification.Reference.Images[2];
        Assert.True(last.CoversCanvas(32, 16));
        Assert.False(last.Control!.HasTransparency);
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(255, true)]
    [InlineData(256, false)]
    [InlineData(256, true)]
    public void OptimizedFramesAcceptAFixedPaletteOf256Colors(int colors, bool flatten)
    {
        // The region of the second frame holds a pixel that does not change: with 256 opaque entries there is no room for the
        // transparent entry, and it is written in its color
        var palette = new ImagePalette(Enumerable.Range(0, colors).Select(i => new Rgba32((byte)i, (byte)(255 - i), 9)));
        using var source = new Image<Rgba32>(8, 8);
        source.AppendFrame();
        Fill(source.Frames[0], (x, y) => palette.Colors[(y * 8) + x]);
        Fill(source.Frames[1], (x, y) => x is >= 2 and < 5 && y is >= 2 and < 5 && (x, y) != (3, 3) ? palette.Colors[200 + x + y] : palette.Colors[(y * 8) + x]);
        using Image image = flatten ? source.Clone() : source.CloneAs<Rgb24>();
        var encoder = new GifEncoder
        {
            OptimizeFrames = true,
            AlphaMode = flatten ? GifAlphaMode.Flatten : GifAlphaMode.Threshold,
            BackgroundColor = flatten ? new Rgba64(0, 0, 0) : null,
            Quantization = new QuantizeOptions { Palette = palette },
        };
        var data = Encode(image, encoder);
        var second = ReferenceGif.Parse(data).Images[1];
        Assert.Equal((2, 2, 3, 3), (second.Left, second.Top, second.Width, second.Height));
        Assert.Equal(colors == 255, second.Control?.HasTransparency ?? false);
        using var decoded = Image.Load<Rgba32>(data);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(DeltaFrameAnimations.GetPixels(source.Frames[i]), DeltaFrameAnimations.GetPixels(decoded.Frames[i]));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptimizedFramesStreamWithUnknownFrameCounts(bool asynchronous)
    {
        // Each frame is written when the next one chooses its disposal, the last one at completion
        using var image = DeltaFrameAnimations.Create("transitions");
        var encoder = new GifEncoder { OptimizeFrames = true };
        using var stream = new TestOutputStream { ForbidSynchronousWrites = asynchronous, ForbidAsynchronousWrites = !asynchronous };
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(image.Width, image.Height) { Encoder = encoder, Animation = image.Animation }))
        {
            foreach (var frame in image.Frames)
            {
                if (asynchronous)
                {
                    await writer.WriteFrameAsync(frame, XunitCancellationToken);
                }
                else
                {
                    writer.WriteFrame(frame);
                }
            }

            if (asynchronous)
            {
                await writer.CompleteAsync(XunitCancellationToken);
            }
            else
            {
                writer.Complete();
            }

            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        var verification = GifOutputVerifier.Verify(stream.ToArray(), image, encoder);
        Assert.All(verification.Errors, error => Assert.Null(error));
        Assert.Equal(Encode(image, encoder), stream.ToArray());
    }

    [Fact]
    public void OptimizedFramesKeepTheReducedColorsOfUnchangedPixels()
    {
        // Thousands of colors: frame 1 changes a small region, the pixels around it keep the colors frame 0 was reduced to
        using var image = Photo(48, 40, seed: 3);
        image.AppendFrame(image.Frames[0]).ProcessPixelRows(rows =>
        {
            for (var y = 5; y < 15; y++)
            {
                rows.GetRowSpan(y)[10..20].Fill(new Rgba32(255, 0, 0, 255));
            }
        });

        image.Animation = new AnimationMetadata();
        var encoder = new GifEncoder { OptimizeFrames = true };
        var verification = GifOutputVerifier.Verify(Encode(image, encoder), image, encoder);
        var region = verification.Reference.Images[1];
        Assert.Equal((10, 5, 10, 10), (region.Left, region.Top, region.Width, region.Height));
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var inside = x is >= 10 and < 20 && y is >= 5 and < 15;
                for (var c = 0; c < 4; c++)
                {
                    Assert.Equal(inside ? (c is 0 or 3 ? 255 : 0) : verification.Displayed[0].GetSample(x, y, c), verification.Displayed[1].GetSample(x, y, c));
                }
            }
        }

        AssertQualityWithin(verification, minimumPsnr: 30);
    }

    [Fact]
    public void OptimizeFramesDoesNotChangeStillImages()
    {
        using var image = DeltaFrameAnimations.Create("palettes");
        while (image.Frames.Count > 1)
        {
            image.RemoveFrame(1);
        }

        image.Animation = null;
        Assert.Equal(Encode(image, new GifEncoder()), Encode(image, new GifEncoder { OptimizeFrames = true }));
    }

    private static void AssertQualityWithin(GifVerification verification, double minimumPsnr)
    {
        foreach (var error in verification.Errors)
        {
            Assert.True(error is null || error.Psnr >= minimumPsnr, error?.Describe());
        }
    }

    private static byte[] Encode(Image image, GifEncoder encoder)
    {
        using var stream = new TestOutputStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static void AssertRoundTripsThroughLibraryDecoder(byte[] gif, GifVerification verification)
    {
        // Supplementary only: the library decoder must show the same displayed frames as the reference reader
        using var decoded = Image.Load<Rgba32>(gif);
        Assert.Equal(verification.Displayed.Count, decoded.Frames.Count);
        for (var i = 0; i < decoded.Frames.Count; i++)
        {
            var result = PixelBufferComparer.Compare(verification.Displayed[i], ImageSnapshots.CaptureFrame(decoded.Frames[i]), ComparisonPolicy.Exact, $"library decoder, frame {i}");
            Assert.True(result.IsMatch, result.Describe());
        }
    }

    private static byte[] DecodeAlpha(byte[] gif)
    {
        var frame = ReferenceGif.Parse(gif).DecodeDisplayedFrames()[0];
        return [.. Enumerable.Range(0, frame.Width).Select(x => (byte)frame.GetSample(x, 0, 3))];
    }

    private static IEnumerable<int> Colors(RawPixelBuffer rgba)
    {
        for (var i = 0; i < rgba.Span.Length; i += 4)
        {
            if (rgba.Span[i + 3] != 0)
                yield return (rgba.Span[i] << 16) | (rgba.Span[i + 1] << 8) | rgba.Span[i + 2];
        }
    }

    private static double BlockError(Image<Rgba32> image, GifEncoder encoder)
    {
        var decoded = ReferenceGif.Parse(Encode(image, encoder)).DecodeDisplayedFrames()[0];
        var source = ImageSnapshots.CaptureFrame(image.Frames[0]);
        var total = 0d;
        for (var by = 0; by < image.Height; by += 8)
        {
            for (var bx = 0; bx < image.Width; bx += 8)
            {
                for (var c = 0; c < 3; c++)
                {
                    var difference = 0d;
                    for (var y = by; y < by + 8; y++)
                    {
                        for (var x = bx; x < bx + 8; x++)
                        {
                            difference += decoded.GetSample(x, y, c) - source.GetSample(x, y, c);
                        }
                    }

                    total += Math.Abs(difference / 64);
                }
            }
        }

        return total / (image.Width / 8 * (image.Height / 8) * 3);
    }

    private static int SquaredDistance(RawPixelBuffer a, RawPixelBuffer b, int x, int y)
    {
        var total = 0;
        for (var c = 0; c < 3; c++)
        {
            var difference = a.GetSample(x, y, c) - b.GetSample(x, y, c);
            total += difference * difference;
        }

        return total;
    }

    private static void Fill(ImageFrame<Rgba32> frame, Func<int, int, Rgba32> color)
    {
        frame.ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = color(x, y);
                }
            }
        });
    }

    /// <summary>An image with exactly <paramref name="count"/> distinct opaque colors (and transparent pixels when requested).</summary>
    private static Image<Rgba32> Distinct(int count, bool transparent)
    {
        var width = 17;
        var height = (count + (transparent ? 1 : 0) + width - 1) / width;
        var image = new Image<Rgba32>(width, Math.Max(1, height));
        Fill(image.Frames[0], (x, y) =>
        {
            var index = (y * width) + x;
            if (transparent && index == count)
                return default;

            index %= count;
            return new Rgba32((byte)(index * 37), (byte)(index * 11 / 3), (byte)(255 - index), 255);
        });

        return image;
    }

    /// <summary>A photo-like opaque image with many colors (smooth gradients plus seeded noise).</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Image<Rgba32> Photo(int width, int height, int seed)
    {
        var random = new Random(seed);
        var image = new Image<Rgba32>(width, height);
        Fill(image.Frames[0], (x, y) =>
        {
            var r = (128 + (100 * Math.Sin((x + seed) / 7d))) + random.Next(-6, 7);
            var g = (255d * y / height) + random.Next(-6, 7);
            var b = (128 + (90 * Math.Cos((x + y) / 11d))) + random.Next(-6, 7);
            return new Rgba32((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), 255);
        });

        return image;
    }

    /// <summary>
    /// A seeded animation in a pixel format: each frame uses at most <paramref name="colorsPerFrame"/> colors drawn from its
    /// own set (8-bit values, widened exactly for 16-bit formats), and for alpha formats a moving transparent rectangle (alpha
    /// 0 or a value below the default threshold, hidden colors varying) when <paramref name="transparent"/> is set; durations
    /// in hundredths, infinite play.
    /// </summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Image CreateAnimation(PixelFormat format, int width, int height, int frameCount, int colorsPerFrame, int seed, bool transparent = true)
    {
        var random = new Random(seed);
        using var wide = new Image<Rgba64>(width, height);
        for (var i = 1; i < frameCount; i++)
        {
            wide.AppendFrame();
        }

        var hasAlpha = PixelFormats.HasAlpha(format) && transparent;
        for (var i = 0; i < frameCount; i++)
        {
            var palette = Enumerable.Range(0, colorsPerFrame).Select(_ => (R: random.Next(256), G: random.Next(256), B: random.Next(256))).ToArray();
            var (x0, y0) = (random.Next(width), random.Next(height));
            var (x1, y1) = (x0 + random.Next(1, width + 1), y0 + random.Next(1, height + 1));
            var frame = wide.Frames[i];
            frame.Metadata.Duration = new FrameDuration(random.Next(0, 200), 100);
            frame.ProcessPixelRows(pixels =>
            {
                for (var y = 0; y < pixels.Height; y++)
                {
                    var row = pixels.GetRowSpan(y);
                    for (var x = 0; x < row.Length; x++)
                    {
                        var (r, g, b) = palette[random.Next(palette.Length)];
                        var clear = hasAlpha && i % 2 == 1 && x >= x0 && x < x1 && y >= y0 && y < y1;
                        var alpha = clear ? (random.Next(2) == 0 ? 0 : 100) : 255;
                        row[x] = new Rgba64((ushort)(r * 257), (ushort)(g * 257), (ushort)(b * 257), (ushort)(alpha * 257));
                    }
                }
            });
        }

        wide.Animation = new AnimationMetadata();
        return format switch
        {
            PixelFormat.Rgba32 => wide.CloneAs<Rgba32>(),
            PixelFormat.Bgra32 => wide.CloneAs<Bgra32>(),
            PixelFormat.Rgb24 => wide.CloneAs<Rgb24>(),
            PixelFormat.Rgba64 => wide.Clone(),
            PixelFormat.Gray8 => wide.CloneAs<Gray8>(),
            _ => wide.CloneAs<Gray16>(),
        };
    }

    [Theory]
    [InlineData(65536, 1)]
    [InlineData(1, 65536)]
    public void CanvasesLargerThanTheLogicalScreenAreRejected(int width, int height)
    {
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 70_000, MaxHeight = 70_000 } };
        using var image = new Image<Rgb24>(width, height, configuration);
        using var stream = new MemoryStream();
        Assert.Equal("Canvas size", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new GifEncoder())).Feature);
        Assert.Equal("Canvas size", Assert.Throws<UnsupportedImageFeatureException>(() => Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(width, height) { Encoder = new GifEncoder(), Configuration = configuration })).Feature);
        Assert.Equal(0, stream.Length);

        // The largest canvas that the logical screen descriptor can describe: its width and its height, after the signature
        (width, height) = (Math.Min(width, 65535), Math.Min(height, 65535));
        using var largest = new Image<Rgb24>(width, height, configuration);
        largest.Save(stream, new GifEncoder());
        Assert.Equal([(byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)], stream.ToArray()[6..10]);
    }
}
