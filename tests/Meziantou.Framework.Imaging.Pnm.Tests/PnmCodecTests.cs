using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Pnm;
using Meziantou.Framework.Imaging.TestHarness.Streams;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Netpbm decoding and encoding through the public APIs, on files assembled byte by byte with literal expected
/// samples: the plain and binary forms of PBM, PGM and PPM, PAM headers and tuple types, comments and the single
/// white-space byte that ends a header, <c>MAXVAL</c> normalization, 16-bit precision, concatenated images, bounded header
/// parsing, truncation, limits, bounded streaming memory, and the encoder's variant selection, alpha policy and portable
/// bitmap output.
/// </summary>
public sealed class PnmCodecTests
{
    [Fact]
    public void SettingsHaveDocumentedDefaults()
    {
        var encoder = new PnmEncoder();
        Assert.Equal(ImageFormat.Pnm, encoder.Format);
        Assert.Equal(PnmEncoding.Binary, encoder.Encoding);
        Assert.Equal(PnmPixelLayout.Auto, encoder.PixelLayout);
        Assert.Null(encoder.BackgroundColor);
        Assert.Equal(PnmColorInterpretation.Srgb, encoder.ColorInterpretation);
        Assert.Same(PnmDecodingOptions.Default, ImageConfiguration.Default.PnmDecoding);
        Assert.Equal(PnmColorInterpretation.Srgb, PnmDecodingOptions.Default.ColorInterpretation);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PnmDecodingOptions { ColorInterpretation = (PnmColorInterpretation)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PnmEncoder { ColorInterpretation = (PnmColorInterpretation)3 });
        Assert.Throws<ArgumentNullException>(() => new ImageConfiguration { PnmDecoding = null! });
        Assert.Equal(MetadataHandling.Strict, encoder.MetadataHandling);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PnmEncoder { Encoding = (PnmEncoding)5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PnmEncoder { PixelLayout = (PnmPixelLayout)5 });
        Assert.Throws<ArgumentException>(() => new PnmEncoder { BackgroundColor = new Rgba64(0, 0, 0, 7) });
    }

    [Fact]
    public void ASetPortableBitmapBitIsBlack()
    {
        // Binary PBM: the row is padded to a whole byte and the padding bits are ignored
        var binary = Bytes("P4\n# a comment\n5 2\n", [0b0110_1111, 0b1001_0000]);
        Rgba32[] expected =
        [
            new(255, 255, 255), new(0, 0, 0), new(0, 0, 0), new(255, 255, 255), new(0, 0, 0),
            new(0, 0, 0), new(255, 255, 255), new(255, 255, 255), new(0, 0, 0), new(255, 255, 255),
        ];

        Assert.Equal(expected, Decode(binary));
        Assert.Equal(1, Image.Identify(binary).BitsPerComponent);

        // The plain form has the same pixels: every non-blank character is one sample
        Assert.Equal(expected, Decode(Bytes("P1\n5 2\n01101\n#comment\n1 0 0 1 0\n", [])));
    }

    [Fact]
    public void MaxValueNormalizationIsTheExactRatio()
    {
        // MAXVAL 15: round(value * 255 / 15)
        var data = Bytes("P2\n4 1\n15\n0 7 8 15\n", []);
        Assert.Equal([new(0, 0, 0), new(119, 119, 119), new(136, 136, 136), new(255, 255, 255)], Decode(data));
        Assert.Equal(4, Image.Identify(data).BitsPerComponent);

        // Above 255 the samples are 16-bit: round(value * 65535 / 1000)
        var wide = Bytes("P3\n2 1\n1000\n0 500 1000 1000 0 250\n", []);
        var info = Image.Identify(wide);
        Assert.Equal(PixelFormat.Rgb48, info.PixelFormat);
        Assert.Equal(16, info.BitsPerComponent);
        using var image = Image.Load<Rgba64>(wide);
        var pixels = new Rgba64[2];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.Equal(new Rgba64(0, 32768, 65535, 65535), pixels[0]);
        Assert.Equal(new Rgba64(65535, 0, 16384, 65535), pixels[1]);

        // A sample above MAXVAL is malformed, never clamped
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P2\n2 1\n15\n3 16\n", [])));
    }

    [Fact]
    public void SixteenBitBinarySamplesAreBigEndianAndLossless()
    {
        var data = Bytes("P5\n2 1\n65535\n", [0x12, 0x34, 0xFF, 0xFE]);
        Assert.Equal(PixelFormat.Gray16, Image.Identify(data).PixelFormat);
        using var image = Image.Load<Gray16>(data);
        var pixels = new Gray16[2];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.Equal(0x1234, pixels[0].Value);
        Assert.Equal(0xFFFE, pixels[1].Value);
    }

    [Fact]
    public void ExactlyOneWhiteSpaceByteEndsABinaryHeader()
    {
        // The byte after MAXVAL ends the header; the next byte is the first sample, even when it is white space
        Assert.Equal([new(32, 32, 32), new(1, 1, 1)], Decode(Bytes("P5\n2 1\n255\n", [32, 1])));

        // A comment that ends MAXVAL does not include the line feed that ends the comment: that one ends the header
        Assert.Equal([new(32, 32, 32), new(1, 1, 1)], Decode(Bytes("P5\n2 1\n255#comment\n", [32, 1])));

        // White space ends the header, so what looks like a comment after it is the raster ('#' is 35)
        Assert.Equal([new(35, 35, 35), new(99, 99, 99)], Decode(Bytes("P5\n2 1\n255 #c\n", [32, 1])));
    }

    public static TheoryData<InputVariant> ReaderVariants => [.. InputVariants.ReaderVariants];

    /// <summary>
    /// Headers whose tokens are ended by a comment, with the pixels Netpbm 11.10.5, ImageMagick 7.1.2 and FFmpeg 6.1.2 decode:
    /// the line feed or carriage return that ends the comment delimits the token (the raster starts after it).
    /// </summary>
    private static (byte[] Data, int Width, Rgba32[] Pixels)[] HeaderTokensEndedByComments()
    {
        byte[] gray = [10, 20, 30, 40, 50, 60, 70, 80];
        var grayPixels = gray.Select(value => new Rgba32(value, value, value)).ToArray();
        var bk = new Rgba32(0, 0, 0);
        var wh = new Rgba32(255, 255, 255);
        return
        [
            (Bytes("P5\n4#c\n2\n255\n", gray), 4, grayPixels),
            (Bytes("P5\n4 2#c\n255\n", gray), 4, grayPixels),
            (Bytes("P5\n4 2\n255#c\n", gray), 4, grayPixels),
            (Bytes("P5\n4 2\n255#c\r", gray), 4, grayPixels),
            (Bytes("P5\n4 2\n255#c\r\n", gray), 4, [new(10, 10, 10), .. grayPixels[..^1]]), // the line feed is the first sample
            (Bytes("P2\n4#c\n2\n255\n10 20 30 40\n50 60 70 80\n", []), 4, grayPixels),
            (Bytes("P6\n2#c\n1\n255#x\n", [1, 2, 3, 4, 5, 6]), 2, [new(1, 2, 3), new(4, 5, 6)]),
            (Bytes("P4\n8#c\n2\n", [0xA5, 0x5A]), 8, [bk, wh, bk, wh, wh, bk, wh, bk, wh, bk, wh, bk, bk, wh, bk, wh]),

            // Not the digits 1 and 6 of one width: 1x6, whose raster starts with the bytes "1\n"
            (Bytes("P4\n1#c\n6 1\n", [0x80, 0x00, 0x80, 0x00]), 1, [wh, wh, bk, wh, bk, wh]),
        ];
    }

    public static TheoryData<DecodingStrictness> Strictnesses => [.. Enum.GetValues<DecodingStrictness>()];

    [Theory]
    [MemberData(nameof(Strictnesses))]
    public void ACommentEndsAHeaderToken(DecodingStrictness strictness)
    {
        var configuration = new ImageConfiguration { DecodingStrictness = strictness };
        foreach (var (data, width, pixels) in HeaderTokensEndedByComments())
        {
            var size = new Size(width, pixels.Length / width);
            Assert.Equal(size, Image.Identify(data, new ImageIdentifyOptions { Configuration = configuration }).Size);
            Assert.Equal(1, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan, Configuration = configuration }).FrameCount);
            using var image = Image.Load<Rgba32>(data, new ImageDecodeOptions { Configuration = configuration });
            Assert.Equal(size, image.Size);
            Assert.Equal(pixels, GetPixels(image.Frames[0]));
        }

        // A comment that splits the digits of MAXVAL ends it too: MAXVAL 25, then the raster starts with "5", above it
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n4 2\n25#c\n5\n", new byte[8]), new ImageDecodeOptions { Configuration = configuration }));

        // A comment that the end of the input ends is not followed by the white space that delimits the raster
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n4 2\n255#c", []), new ImageDecodeOptions { Configuration = configuration }));
    }

    [Theory]
    [MemberData(nameof(ReaderVariants))]
    public async Task ReadersEndAHeaderTokenAtAComment(InputVariant variant)
    {
        foreach (var (data, width, pixels) in HeaderTokensEndedByComments())
        {
            using (var image = await InputVariants.LoadAsync<Rgba32>(variant, data, ImageFormat.Pnm, new ImageDecodeOptions(), XunitCancellationToken))
            {
                Assert.Equal(pixels, GetPixels(image.Frames[0]));
            }

            await InputVariants.ReadAsync<Rgba32, int>(variant, data, ImageFormat.Pnm, new ImageReaderOptions(), async (reader, asynchronous) =>
            {
                Assert.Equal(width, reader.Info.Size.Width);
                using var frame = asynchronous ? await reader.ReadFrameAsync(XunitCancellationToken) : reader.ReadFrame();
                Assert.NotNull(frame);
                Assert.Equal(pixels, GetPixels(frame.Frames[0]));
                Assert.Null(asynchronous ? await reader.ReadFrameAsync(XunitCancellationToken) : reader.ReadFrame());
                return 0;
            }, XunitCancellationToken);
        }
    }

    [Fact]
    public void ACommentThatEndsAHeaderTokenKeepsTheHeaderLimits()
    {
        var data = Bytes("P5\n4#c\n2\n255\n", [10, 20, 30, 40, 50, 60, 70, 80]);
        using (Image.Load(data, Options(new ImageResourceLimits { MaxWidth = 4 })))
        {
        }

        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Options(new ImageResourceLimits { MaxWidth = 3 }))).Kind);

        // The comment counts in the bounded header length as any other comment
        var comment = new string('c', 70_000);
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes($"P5\n1#{comment}\n1\n255\n", [7]), Options(new ImageResourceLimits())));
        Assert.Contains("header is longer", exception.Message, StringComparison.Ordinal);

        static ImageDecodeOptions Options(ImageResourceLimits limits) => new() { Configuration = new ImageConfiguration { Limits = limits } };
    }

    [Fact]
    public void PamHeadersAreValidated()
    {
        var rgba = Bytes("P7\nWIDTH 2\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n", [1, 2, 3, 128, 4, 5, 6, 0]);
        Assert.Equal([new(1, 2, 3, 128), new(4, 5, 6, 0)], Decode(rgba));
        Assert.Equal(ImageColorModel.Rgba, Image.Identify(rgba).ColorModel);

        // GRAYSCALE_ALPHA loads as gray with alpha; as RGBA, the gray sample is replicated, which is lossless
        var graya = Bytes("P7\nWIDTH 2\nHEIGHT 1\nDEPTH 2\nMAXVAL 255\nTUPLTYPE GRAYSCALE_ALPHA\nENDHDR\n", [10, 255, 20, 0]);
        var info = Image.Identify(graya);
        Assert.Equal(PixelFormat.La16, info.PixelFormat);
        Assert.Equal(ImageColorModel.GrayscaleAlpha, info.ColorModel);
        Assert.Equal([new(10, 10, 10, 255), new(20, 20, 20, 0)], Decode(graya));

        // A PAM BLACKANDWHITE sample is an intensity: 0 is black and 1 is white (the opposite of a PBM bit)
        Assert.Equal([new(0, 0, 0), new(255, 255, 255)], Decode(Bytes("P7\nWIDTH 2\nHEIGHT 1\nDEPTH 1\nMAXVAL 1\nTUPLTYPE BLACKANDWHITE\nENDHDR\n", [0, 1])));

        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n", [1, 2, 3])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nENDHDR\n", [1, 2, 3])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nGAMMA 2\nENDHDR\n", [1, 2, 3])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\n", [1, 2, 3])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 1\nMAXVAL 255\nTUPLTYPE BLACKANDWHITE\nENDHDR\n", [1])));

        var unsupported = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE CMYK\nENDHDR\n", [1, 2, 3, 4])));
        Assert.Equal("PAM tuple type", unsupported.Feature);
    }

    [Fact]
    public void EveryPamTupleIsDecoded()
    {
        // BLACKANDWHITE_ALPHA: an intensity and an alpha sample, both 0 or 1
        Assert.Equal([new(0, 0, 0, 255), new(255, 255, 255, 0)], Decode(Bytes("P7\nWIDTH 2\nHEIGHT 1\nDEPTH 2\nMAXVAL 1\nTUPLTYPE BLACKANDWHITE_ALPHA\nENDHDR\n", [0, 1, 1, 0])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 2\nMAXVAL 255\nTUPLTYPE BLACKANDWHITE_ALPHA\nENDHDR\n", [0, 1])));

        // Comments, blank lines, indentation and CRLF line ends between the header lines
        Assert.Equal([new(1, 2, 3)], Decode(Bytes("P7\r\n# comment\r\n\r\n  WIDTH 1\r\nHEIGHT\t1\r\nDEPTH 3\r\nMAXVAL 255\r\nTUPLTYPE RGB\r\nENDHDR\r\n", [1, 2, 3])));
    }

    [Theory]
    [InlineData(1, "GRAYSCALE", PixelFormat.Gray8)]
    [InlineData(2, "GRAYSCALE_ALPHA", PixelFormat.La16)]
    [InlineData(3, "RGB", PixelFormat.Rgb24)]
    [InlineData(4, "RGB_ALPHA", PixelFormat.Rgba32)]
    [InlineData(5, null, PixelFormat.Rgb24)]
    public void ThePamTupleTypeIsNeverGuessedFromTheDepth(int depth, string? tupleType, PixelFormat expected)
    {
        var header = string.Create(CultureInfo.InvariantCulture, $"P7\nWIDTH 1\nHEIGHT 1\nDEPTH {depth}\nMAXVAL 255\n");
        byte[] raster = [10, 20, 30, 40, 50];
        if (tupleType is not null)
        {
            using var image = Image.Load(Bytes(header + "TUPLTYPE " + tupleType + "\nENDHDR\n", raster[..depth]));
            Assert.Equal(expected, image.PixelFormat);
        }

        // Without TUPLTYPE the samples have no meaning, and the decoders do not agree on one: FFmpeg 9.1 and OpenJPEG read no
        // such file, ImageMagick 7.1.2 only depths 3 and 4 (without the alpha), Apple ImageIO depth 2 without the alpha,
        // and libwebp every depth
        var data = Bytes(header + "ENDHDR\n", raster[..depth]);
        foreach (var strictness in Enum.GetValues<DecodingStrictness>())
        {
            var configuration = new ImageConfiguration { DecodingStrictness = strictness };
            Assert.Equal("PAM tuple type", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { Configuration = configuration })).Feature);
            Assert.Equal("PAM tuple type", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data, new ImageIdentifyOptions { Configuration = configuration })).Feature);
            Assert.Equal("PAM tuple type", Assert.Throws<UnsupportedImageFeatureException>(() => ImageCollection.Load(data, configuration)).Feature);
        }
    }

    [Theory]
    [InlineData("WIDTH \t 1", "TUPLTYPE RGB")]
    [InlineData("WIDTH\t \t1", "TUPLTYPE RGB")]
    [InlineData("WIDTH 1 \t ", "TUPLTYPE RGB")]
    [InlineData("WIDTH 1\t \t", "TUPLTYPE RGB")]
    [InlineData(" \t WIDTH 1", "TUPLTYPE RGB")]
    [InlineData("\t \tWIDTH 1", "TUPLTYPE RGB")]
    [InlineData("WIDTH 1\t \t\r", "TUPLTYPE RGB")]
    [InlineData("WIDTH 1", "TUPLTYPE \t RGB")]
    [InlineData("WIDTH 1", "TUPLTYPE\t \tRGB")]
    [InlineData("WIDTH 1", "TUPLTYPE RGB\t \t")]
    [InlineData("WIDTH 1", "TUPLTYPE RGB \t ")]
    [InlineData("WIDTH 1", "\t \tTUPLTYPE RGB")]
    [InlineData("WIDTH 1", "TUPLTYPE RGB\n\t \t")]
    [InlineData("WIDTH 1", "TUPLTYPE RGB\n\t \t# comment")]
    public void SpacesAndTabsMixAroundThePamTokens(string width, string tupleType)
    {
        var data = Bytes($"P7\n{width}\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\n{tupleType}\n\t \tENDHDR \t \n", [1, 2, 3]);
        Assert.Equal([new(1, 2, 3)], Decode(data));
    }

    [Fact]
    public void WhiteSpaceInsideAPamValueIsNotIgnored()
    {
        Assert.Contains("not a decimal number", Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P7\nWIDTH 1 \t 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nTUPLTYPE RGB\nENDHDR\n", new byte[33]))).Message, StringComparison.Ordinal);
        Assert.Equal("PAM tuple type", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nTUPLTYPE RGB \t ALPHA\nENDHDR\n", [1, 2, 3]))).Feature);
    }

    [Fact]
    public void SeveralPamTupleTypeLinesAreJoinedWithASpace()
    {
        // PAM specification, "The Header": the tuple type is the values of the TUPLTYPE lines, separated by one space
        Assert.Equal([new(1, 2, 3)], Decode(Bytes("P7\nWIDTH 1\nHEIGHT 1\nTUPLTYPE RGB\nDEPTH 3\nMAXVAL 255\nENDHDR\n", [1, 2, 3])));
        Assert.Equal("PAM tuple type", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nTUPLTYPE RGB\nTUPLTYPE RGB\nENDHDR\n", [1, 2, 3]))).Feature);
        Assert.Equal("PAM tuple type", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB\nTUPLTYPE _ALPHA\nENDHDR\n", [1, 2, 3, 4]))).Feature);

        var joined = Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE CUSTOM\n# comment\nTUPLTYPE\tKIND\nENDHDR\n", [1, 2, 3, 4]);
        Assert.Contains("'CUSTOM KIND'", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(joined)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MAXVAL\n", "has no value")]
    [InlineData("MAXVAL 0x10\n", "not a decimal number")]
    [InlineData("MAXVAL 2147483648\n", "larger than 2147483647")]
    [InlineData("", "before ENDHDR")]
    public void MalformedPamHeaderLinesAreRejected(string lines, string expectedMessage)
    {
        var data = Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\n" + lines + "ENDHDR\n", [1, 2, 3]);
        Assert.Contains(expectedMessage, Assert.Throws<InvalidImageContentException>(() => Image.Load(data)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APamHeaderLineIsBounded()
    {
        var data = Bytes($"P7\n#{new string('c', 70_000)}\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nENDHDR\n", [1, 2, 3]);
        Assert.Contains("PAM header line is longer", Assert.Throws<InvalidImageContentException>(() => Image.Load(data)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SamplesBelowTheMaximumOfTheirSizeAreScaled()
    {
        // 8-bit RGB and gray-and-alpha samples with MAXVAL 100: round(value * 255 / 100)
        Assert.Equal([new(0, 128, 255)], Decode(Bytes("P6\n1 1\n100\n", [0, 50, 100])));
        Assert.Equal([new(128, 128, 128, 255)], Decode(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 2\nMAXVAL 100\nTUPLTYPE GRAYSCALE_ALPHA\nENDHDR\n", [50, 100])));

        // A binary sample above MAXVAL is malformed, never clamped
        Assert.Contains("greater than MAXVAL (100)", Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n2 1\n100\n", [100, 101]))).Message, StringComparison.Ordinal);

        // 16-bit samples: round(value * 65535 / MAXVAL), from a table up to 4096 and computed above
        Assert.Equal([new Rgba64(32768, 32768, 32768, 65535)], Decode16(Bytes("P5\n1 1\n1000\n", [0x01, 0xF4])));
        Assert.Equal([new Rgba64(32768, 32768, 32768, 65535), new Rgba64(65535, 65535, 65535, 65535)], Decode16(Bytes("P5\n2 1\n40000\n", [0x4E, 0x20, 0x9C, 0x40])));
        Assert.Equal([new Rgba64(32768, 32768, 32768, 65535)], Decode16(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 2\nMAXVAL 1000\nTUPLTYPE GRAYSCALE_ALPHA\nENDHDR\n", [0x01, 0xF4, 0x03, 0xE8])));
        Assert.Equal([new Rgba64(0, 32768, 65535, 16384)], Decode16(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 1000\nTUPLTYPE RGB_ALPHA\nENDHDR\n", [0, 0, 0x01, 0xF4, 0x03, 0xE8, 0x00, 0xFA])));

        // Gray and alpha at MAXVAL 65535 are copied
        Assert.Equal([new Rgba64(0x1234, 0x1234, 0x1234, 0xABCD)], Decode16(Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 2\nMAXVAL 65535\nTUPLTYPE GRAYSCALE_ALPHA\nENDHDR\n", [0x12, 0x34, 0xAB, 0xCD])));
    }

    [Fact]
    public void PlainRastersAcceptOnlyDigitsWhiteSpaceAndComments()
    {
        // A comment may end a sample
        Assert.Equal([new(3, 3, 3), new(255, 255, 255)], Decode(Bytes("P2\n2 1\n255\n3# comment\n255\n", [])));
        Assert.Contains("byte 0x78", Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P2\n2 1\n255\n3 x\n", []))).Message, StringComparison.Ordinal);
        Assert.Contains("larger than 65535", Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P2\n1 1\n65535\n65536\n", []))).Message, StringComparison.Ordinal);
        Assert.Contains("larger than 2147483647", Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n99999999999 1\n255\n", [1]))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IllegalHeaderFieldsAreRejected()
    {
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n0 1\n255\n", [1])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n1 0\n255\n", [1])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n1 1\n0\n", [1])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n1 1\n65536\n", [1, 2])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P5\n1 x\n255\n", [1])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes("P1\n2 1\n0 2\n", [])));
    }

    [Fact]
    public void TheHeaderIsBounded()
    {
        // Adversarial comments cannot make the header walk unbounded
        var comment = new string('c', 70_000);
        var data = Bytes($"P5\n#{comment}\n1 1\n255\n", [7]);
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Contains("header is longer", exception.Message, StringComparison.Ordinal);

        // A shorter comment is accepted
        Assert.Equal([new(7, 7, 7)], Decode(Bytes($"P5\n#{new string('c', 1000)}\n1 1\n255\n", [7])));
    }

    [Fact]
    public void OnlyTheFirstImageOfAConcatenationIsRead()
    {
        // Netpbm files may hold several images; this version reads the first one and never reports an animation
        var first = Bytes("P5\n2 1\n255\n", [10, 20]);
        var second = Bytes("P5\n2 1\n255\n", [30, 40]);
        var data = (byte[])[.. first, .. second];
        var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal(1, info.FrameCount);
        Assert.False(info.IsAnimated);
        Assert.Equal([new(10, 10, 10), new(20, 20, 20)], Decode(data));
    }

    [Fact]
    public void TheImagesOfAConcatenationArePagesOfACollection()
    {
        // Five images of four variants, with white space between two of them: pnmsplit and pamfile -allimages of Netpbm
        // 11 (Alpine 3.20) find these five images and these samples (pamtopam)
        var data = (byte[])[
            .. Bytes("P6\n2 1\n255\n", [1, 2, 3, 250, 251, 252]),
            .. Bytes("P2\n3 1\n65535\n0 1000\n65535\n", []),
            .. Bytes("P1\n3 2\n1 0 1\n0 1 0\n\n\n", []),
            .. Bytes("P7\nWIDTH 1\nHEIGHT 2\nDEPTH 2\nMAXVAL 255\nTUPLTYPE GRAYSCALE_ALPHA\nENDHDR\n", [9, 128, 200, 255]),
            .. Bytes("P5\n1 1\n65535\n", [0x12, 0x34]),
        ];
        using var collection = ImageCollection.Load(data);
        Assert.Equal(ImageCollectionKind.Pages, collection.Kind);
        Assert.Equal(ImageFormat.Pnm, collection.Format);
        Assert.Equal([new Size(2, 1), new Size(3, 1), new Size(3, 2), new Size(1, 2), new Size(1, 1)], collection.Entries.Select(entry => entry.Size));
        Assert.Equal([PixelFormat.Rgb24, PixelFormat.Gray16, PixelFormat.Gray8, PixelFormat.La16, PixelFormat.Gray16], collection.Entries.Select(entry => entry.PixelFormat));
        using (var image = collection[0].Decode<Rgb24>())
        {
            Assert.Equal([new Rgb24(1, 2, 3), new Rgb24(250, 251, 252)], GetPixels(image.Frames[0]));
        }

        using (var image = collection[1].Decode<Gray16>())
        {
            Assert.Equal([new Gray16(0), new Gray16(1000), new Gray16(65535)], GetPixels(image.Frames[0]));
        }

        using (var image = collection[2].Decode<Gray8>())
        {
            Assert.Equal([new Gray8(0), new Gray8(255), new Gray8(0), new Gray8(255), new Gray8(0), new Gray8(255)], GetPixels(image.Frames[0]));
        }

        using (var image = collection[3].Decode<La16>())
        {
            Assert.Equal([new La16(9, 128), new La16(200, 255)], GetPixels(image.Frames[0]));
        }

        using (var image = collection[4].Decode<Gray16>())
        {
            Assert.Equal([new Gray16(0x1234)], GetPixels(image.Frames[0]));
        }

        // A file of one image is a collection of one page; a byte that does not start an image, a truncated raster and
        // more images than MaxFrames are rejected
        using (var single = ImageCollection.Load(Bytes("P5\n2 1\n255\n", [10, 20])))
        {
            Assert.Single(single.Entries);
        }

        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load((byte[])[.. Bytes("P5\n2 1\n255\n", [10, 20]), (byte)'x']));
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load((byte[])[.. Bytes("P5\n2 1\n255\n", [10, 20]), .. Bytes("P5\n2 1\n255\n", [30])]));
        var limited = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFrames = 4 } };
        Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(data, limited));
        using (var exact = ImageCollection.Load(data, new ImageConfiguration { Limits = new ImageResourceLimits { MaxFrames = 5 } }))
        {
            Assert.Equal(5, exact.Entries.Count);
        }

        // Every byte is read once when the collection is located: a limit of encoded bytes equal to the length of the input
        // is enough, one less is not (a plain raster is scanned, so the limit covers it)
        var plain = Bytes("P1\n1 1\n0\n", []);
        using (var exactBytes = ImageCollection.Load(plain, new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = plain.Length } }))
        {
            Assert.Single(exactBytes.Entries);
        }

        Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(plain, new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = plain.Length - 1 } }));

        // A long run of white space between two images
        var spaced = (byte[])[.. Bytes("P5\n2 1\n255\n", [10, 20]), .. Enumerable.Repeat((byte)' ', 200_000), .. Bytes("P5\n1 1\n255\n", [30])];
        using (var collection2 = ImageCollection.Load(spaced, new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = spaced.Length } }))
        {
            Assert.Equal([new Size(2, 1), new Size(1, 1)], collection2.Entries.Select(entry => entry.Size));
            using var second = collection2[1].Decode<Gray8>();
            Assert.Equal([new Gray8(30)], GetPixels(second.Frames[0]));
        }
    }

    [Theory]
    [InlineData("P1\n1 1\n0 #comment\n")]
    [InlineData("P1\n1 1\n0 #comment")]
    [InlineData("P1\n1 1\n0\n#comment\r#comment\n")]
    [InlineData("P1\n1 1\n0\nany text")]
    [InlineData("P1\n1 1\n0\n\n\t any text\nP5\n1 1\n255\n7")] // the text ends the file: a magic number after it is part of the text
    [InlineData("P1\n1 1\n0 1 0 1")] // one sample: the others are text
    [InlineData("P1\n1 1\n0\n#P5\n")]
    [InlineData("P1\n1 1\n0\nP")]
    [InlineData("P1\n1 1\n0\nP5.")]
    [InlineData("P1\n1 1\n0\nP8\n")]
    [InlineData("P1\n1 1\n0#comment\n")]
    [InlineData("P2\n1 1\n255\n255 any text")]
    [InlineData("P2\n1 1\n255\n255\n#comment")]
    [InlineData("P2\n1 1\n255\n255#comment, P5 \n")] // the comment that ends the last sample
    [InlineData("P2\n1 1\n255\n255#comment\nany text")]
    [InlineData("P3\n1 1\n255\n255 255 255\nany text")]
    public void TextAfterAPlainRasterEndsTheCollection(string file)
    {
        // Netpbm PBM specification, "Plain PBM": one image per file, and any junk after the raster if it starts with white space
        var data = Bytes(file, []);
        using var collection = ImageCollection.Load(data, new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = data.Length, MaxFrames = 1 } });
        Assert.Equal(new Size(1, 1), Assert.Single(collection.Entries).Size);
        using var image = collection[0].Decode<Rgba32>();
        Assert.Equal([new Rgba32(255, 255, 255)], GetPixels(image.Frames[0]));
    }

    [Fact]
    public void TextAfterAPlainRasterMayBeLong()
    {
        var text = new string('t', 200_000);
        foreach (var file in (string[])[$"P1\n1 1\n0\n#{text}", $"P1\n1 1\n0\n#{text}\n#{text}\r\n{text}", $"P1\n1 1\n0\n{text}"])
        {
            var data = Bytes(file, []);
            using var collection = ImageCollection.Load(data, new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = data.Length } });
            Assert.Single(collection.Entries);
        }
    }

    [Theory]
    [InlineData("P1\n1 1\n0\nP1\n1 1\n1\n")]
    [InlineData("P1\n1 1\n0P1\n1 1\n1\n")]
    [InlineData("P1\n1 1\n0\n#comment\nP1\n1 1\n1\n")] // as ImageMagick 7.1.2 reads it
    [InlineData("P2\n1 1\n255\n255#comment\nP1\n1 1\n1\n")]
    [InlineData("P3\n1 1\n255\n255 255 255\nP2\n1 1\n255\n0")]
    public void AnImageAfterAPlainRasterIsStillRead(string file)
    {
        using var collection = ImageCollection.Load(Bytes(file, []));
        Assert.Equal(2, collection.Entries.Count);
        using var image = collection[1].Decode<Gray8>();
        Assert.Equal([new Gray8(0)], GetPixels(image.Frames[0]));
    }

    [Fact]
    public void AMalformedImageOfAConcatenationIsRejected()
    {
        // A magic number starts an image, which must be valid and complete
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P1\n1 1\n0\nP5\ngarbage", [])));
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P1\n1 1\n0\nP5\n2 1\n255\n", [1])));
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P1\n1 1\n0\nP5\n", [])));
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P1\n1 1\n0\nP5", [])));

        // Text that white space does not separate from the raster, and text after a binary raster, are no part of the formats
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P1\n1 1\n0text", [])));
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P5\n1 1\n255\n", [.. "0 text"u8])));
        Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(Bytes("P4\n1 1\n", [.. "0\n#comment\n"u8])));
    }

    public static TheoryData<InputVariant> Variants => [.. InputVariants.All];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task APlainRasterEndsAtTheEndOfTheInputWhateverTheInput(InputVariant variant)
    {
        // The last sample of a plain raster is ended by one white-space byte or by the end of the input: a stream only
        // reports its end once it is read past, which must not cost more encoded bytes than the file holds
        string[] files =
        [
            "P1\n2 1\n10", "P1\n2 1\n1 0", "P1\n2 1\n1 0\n",
            "P2\n2 1\n255\n7 200", "P2\n2 1\n255\n7 200 ",
            "P3\n1 1\n255\n1 2 3", "P3\n1 1\n255\n1 2 3\n",
            "P2\n3 1\n65535\n0 1000 65535",
        ];
        foreach (var file in files)
        {
            await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, Bytes(file, []), ImageFormat.Pnm, XunitCancellationToken);
        }

        Assert.Equal([new(255, 255, 255), new(0, 0, 0)], Decode(Bytes("P1\n2 1\n01", [])));
        Assert.Equal([new(7, 7, 7), new(200, 200, 200)], Decode(Bytes("P2\n2 1\n255\n7 200", [])));
    }

    [Fact]
    public void TruncationAtEveryByteIsReported()
    {
        var data = Bytes("P6\n3 2\n255\n", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18]);
        for (var length = 0; length < data.Length; length++)
        {
            var prefix = data.AsSpan(0, length).ToArray();
            var exception = Record.Exception(() => Image.Load(prefix).Dispose());
            Assert.True(exception is InvalidImageContentException or UnknownImageFormatException, $"{length} bytes: {exception?.GetType().Name ?? "no exception"}");
        }
    }

    [Fact]
    public void LimitsAreCheckedOnceTheHeaderIsComplete()
    {
        var data = Bytes("P6\n8 4\n255\n", new byte[8 * 4 * 3]);
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 4 } };
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, new ImageIdentifyOptions { Configuration = configuration })).Kind);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, new ImageDecodeOptions { Configuration = configuration })).Kind);
    }

    [Fact]
    public async Task StreamingKeepsTwoRowsOfDecoderStateAndNeverBuffersTheFile()
    {
        using var source = CreateImage(512, 256, seed: 9);
        using var opaque = source.CloneAs<Rgb24>(new PixelConversionOptions { BackgroundColor = new Rgba64(0, 0, 0) });
        var data = Save(opaque, new PnmEncoder());
        await using var stream = new TestInputStream(data) { Seekable = false, MaxBytesPerRead = 1024 };
        using var image = await Image.LoadAsync<Rgb24>(stream, cancellationToken: XunitCancellationToken);
        var scope = image.Owner.Scope;
        Assert.Equal(0, scope.GetLiveBytes(AllocationKind.DecoderState));
        var state = scope.GetDiagnostics().PeakLiveBytes - scope.GetLiveBytes(AllocationKind.ImagePixels);
        Assert.True(state < 64 * 1024, $"Peak decoder state and input buffer {state} bytes for a {data.Length}-byte input.");
    }

    [Theory]
    [InlineData(PixelFormat.Gray8, 5, 255)]
    [InlineData(PixelFormat.Gray16, 5, 65535)]
    [InlineData(PixelFormat.Rgb24, 6, 255)]
    [InlineData(PixelFormat.Rgb48, 6, 65535)]
    [InlineData(PixelFormat.Rgba32, 7, 255)]
    [InlineData(PixelFormat.Bgra32, 7, 255)]
    [InlineData(PixelFormat.Rgba64, 7, 65535)]
    public void TheVariantFollowsThePixelFormat(PixelFormat format, int expectedMagic, int expectedMaxValue)
    {
        using var source = CreateImage(5, 3, seed: (int)format);
        using var image = ConvertTo(source, format);
        var reference = ReferencePnm.Parse(Save(image, new PnmEncoder()));
        Assert.Equal(expectedMagic, reference.Magic);
        Assert.Equal(expectedMaxValue, reference.MaxValue);
        Assert.Equal(0, reference.TrailingBytes);
    }

    [Theory]
    [InlineData(PnmEncoding.Binary, "P6")]
    [InlineData(PnmEncoding.Plain, "P3")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SixteenBitColorWithoutAlphaIsAPortablePixmap(PnmEncoding encoding, string magic)
    {
        var pixels = new Rgb48[13 * 70];
        var random = new Random(48);
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgb48((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536));
        }

        using var image = Image.ImportPixelData<Rgb48>(pixels, 13, 70);
        var data = Save(image, new PnmEncoder { Encoding = encoding });
        Assert.StartsWith(magic + "\n13 70\n65535\n", Encoding.ASCII.GetString(data), StringComparison.Ordinal);
        using var decoded = Image.Load(data);
        Assert.Equal(PixelFormat.Rgb48, decoded.PixelFormat);
        Assert.Equal(pixels, GetPixels(((Image<Rgb48>)decoded).Frames[0]));

        // The widened pixels have the same samples in the plain form
        if (encoding == PnmEncoding.Plain)
        {
            using var wide = image.CloneAs<Rgba64>();
            Assert.Equal(data, Save(wide, new PnmEncoder { Encoding = encoding, BackgroundColor = new Rgba64(0, 0, 0) }));
        }
    }

    [Fact]
    public void PlainOutputHasNoAlphaAndWrapsItsLines()
    {
        using var source = CreateImage(40, 3, seed: 6);
        Assert.Equal("Alpha removal", Assert.Throws<UnsupportedImageFeatureException>(() => Save(source, new PnmEncoder { Encoding = PnmEncoding.Plain })).Feature);

        var data = Save(source, new PnmEncoder { Encoding = PnmEncoding.Plain, BackgroundColor = new Rgba64(0, 0, 0) });
        var text = Encoding.ASCII.GetString(data);
        Assert.StartsWith("P3\n40 3\n255\n", text, StringComparison.Ordinal);
        var longest = text.Split('\n').Max(line => line.Length);
        Assert.True(longest <= 70, $"The longest plain raster line is {longest} characters.");

        // The plain and binary forms of an opaque image hold the same samples
        using var opaque = source.CloneAs<Rgb24>(new PixelConversionOptions { BackgroundColor = new Rgba64(0, 0, 0) });
        using var plain = Image.Load<Rgb24>(Save(opaque, new PnmEncoder { Encoding = PnmEncoding.Plain }));
        using var binary = Image.Load<Rgb24>(Save(opaque, new PnmEncoder()));
        Assert.Equal(GetPixels(plain.Frames[0]), GetPixels(binary.Frames[0]));
    }

    [Theory]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Gray16)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Rgb48)]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgba64)]
    public void APortableBitmapIsWrittenOnRequestFromEveryPixelFormat(PixelFormat format)
    {
        using var source = CreateBlackAndWhiteImage(11, "01101001101" + "11001101000" + "00010111011");
        using var image = ConvertTo(source, format);

        // One bit per pixel, most significant bit first, a set bit is black, and the padding bits of a row are clear
        Assert.Equal(Bytes("P4\n11 3\n", [0x69, 0xA0, 0xCD, 0x00, 0x17, 0x60]), Save(image, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap }));
        Assert.Equal(Bytes("P1\n11 3\n01101001101\n11001101000\n00010111011\n", []), Save(image, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, Encoding = PnmEncoding.Plain }));

        // Black and white pixels alone never select it: the default layout still follows the pixel format
        Assert.NotEqual(4, ReferencePnm.Parse(Save(image, new PnmEncoder())).Magic);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(16)]
    [InlineData(70)]
    [InlineData(71)]
    [InlineData(140)]
    [InlineData(141)]
    public void BitmapRowsEndOnAByteAndPlainBitmapLinesWithinSeventyCharacters(int width)
    {
        using var image = Image.ImportPixelData<Gray8>(new Gray8[width * 2], width, 2);

        // Every row starts on a new byte: the last byte of a row keeps its unused low bits clear
        var row = Enumerable.Repeat((byte)0xFF, (width + 7) / 8).ToArray();
        row[^1] = (byte)(0xFF << ((8 - (width % 8)) % 8));
        Assert.Equal(Bytes(string.Create(CultureInfo.InvariantCulture, $"P4\n{width} 2\n"), [.. row, .. row]), Save(image, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap }));

        // Every row starts on a new line too, and a row that fills its last line exactly is not followed by an empty one
        var lines = string.Concat(Enumerable.Range(0, width).Chunk(70).Select(line => new string('1', line.Length) + "\n"));
        var plain = Encoding.ASCII.GetString(Save(image, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, Encoding = PnmEncoding.Plain }));
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"P1\n{width} 2\n{lines}{lines}"), plain);
    }

    [Fact]
    public void APortableBitmapRejectsEveryPixelThatIsNotBlackOrWhite()
    {
        // The pixels are compared at their own precision, never as a luma: Rec. 709 rounds (0, 0, 6) to 0 and
        // (255, 255, 249) to 255, and both are colors
        Image[] images =
        [
            Image.ImportPixelData<Rgb24>([new(0, 0, 0), new(0, 0, 6)], 2, 1),
            Image.ImportPixelData<Rgb24>([new(255, 255, 255), new(255, 255, 249)], 2, 1),
            Image.ImportPixelData<Rgb24>([new(255, 0, 0)], 1, 1),
            Image.ImportPixelData<Gray8>([new(255), new(1)], 2, 1),
            Image.ImportPixelData<Gray8>([new(128)], 1, 1),
            Image.ImportPixelData<Gray8>([new(0), new(254)], 2, 1),
            Image.ImportPixelData<Gray16>([new(0), new(1)], 2, 1),
            Image.ImportPixelData<Gray16>([new(65535), new(65534)], 2, 1),
            Image.ImportPixelData<Rgba32>([new(255, 0, 0)], 1, 1),
            Image.ImportPixelData<Bgra32>([new(0, 0, 255)], 1, 1),
            Image.ImportPixelData<Rgba64>([new(65535, 65535, 65534)], 1, 1),
            Image.ImportPixelData<Rgb48>([new(65535, 65535, 65534)], 1, 1),
            Image.ImportPixelData<Rgba64>([new(0, 255, 0)], 1, 1),
        ];

        foreach (var image in images)
        {
            using (image)
            {
                foreach (var encoding in Enum.GetValues<PnmEncoding>())
                {
                    using var stream = new MemoryStream();
                    var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, Encoding = encoding }));
                    Assert.Equal("Bilevel reduction", exception.Feature);
                    Assert.Equal(ImageFormat.Pnm, exception.Format);
                    Assert.Equal(0, stream.Length);
                }
            }
        }
    }

    [Fact]
    public void APortableBitmapHasNoAlphaAndChecksTheCompositedPixels()
    {
        var white = new Rgba64(65535, 65535, 65535);
        var black = new Rgba64(0, 0, 0);
        using var transparent = Image.ImportPixelData<Rgba32>([new(0, 0, 0), new(255, 255, 255, 0)], 2, 1);
        Assert.Equal("Alpha removal", Assert.Throws<UnsupportedImageFeatureException>(() => Save(transparent, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap })).Feature);
        Assert.Equal(Bytes("P4\n2 1\n", [0b1000_0000]), Save(transparent, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, BackgroundColor = white }));
        Assert.Equal(Bytes("P4\n2 1\n", [0b1100_0000]), Save(transparent, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, BackgroundColor = black }));

        // A nearly opaque white pixel is white over white, and a gray level over black
        using var nearlyOpaque = Image.ImportPixelData<Rgba32>([new(255, 255, 255, 254)], 1, 1);
        Assert.Equal(Bytes("P1\n1 1\n0\n", []), Save(nearlyOpaque, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, Encoding = PnmEncoding.Plain, BackgroundColor = white }));
        Assert.Equal("Bilevel reduction", Assert.Throws<UnsupportedImageFeatureException>(() => Save(nearlyOpaque, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, BackgroundColor = black })).Feature);

        using var nearlyOpaqueWide = Image.ImportPixelData<Rgba64>([new(65535, 65535, 65535, 65534), new(0, 0, 0, 0)], 2, 1);
        Assert.Equal("Alpha removal", Assert.Throws<UnsupportedImageFeatureException>(() => Save(nearlyOpaqueWide, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap })).Feature);
        Assert.Equal(Bytes("P4\n2 1\n", [0b0000_0000]), Save(nearlyOpaqueWide, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, BackgroundColor = white }));
        Assert.Equal("Bilevel reduction", Assert.Throws<UnsupportedImageFeatureException>(() => Save(nearlyOpaqueWide, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, BackgroundColor = black })).Feature);

        // The background itself may be any color as long as nothing is composited over it
        using var opaque = Image.ImportPixelData<Rgba64>([new(65535, 65535, 65535), new(0, 0, 0)], 2, 1);
        Assert.Equal(Bytes("P4\n2 1\n", [0b0100_0000]), Save(opaque, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, BackgroundColor = new Rgba64(65535, 0, 0) }));
    }

    [Fact]
    public void ARejectedBitmapFrameWritesNothingAndLeavesTheWriterUsable()
    {
        using var gray = Image.ImportPixelData<Gray8>([new(0), new(128)], 2, 1);
        using var bitmap = Image.ImportPixelData<Gray8>([new(0), new(255)], 2, 1);
        using var stream = new MemoryStream();
        using (var writer = Image.CreateWriter<Gray8>(stream, new ImageWriterOptions(2, 1) { Encoder = new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap }, LeaveOpen = true }))
        {
            Assert.Equal("Bilevel reduction", Assert.Throws<UnsupportedImageFeatureException>(() => writer.WriteFrame(gray.Frames[0])).Feature);
            Assert.Equal(0, stream.Length);
            writer.WriteFrame(bitmap.Frames[0]);
            writer.Complete();
        }

        Assert.Equal(Bytes("P4\n2 1\n", [0b1000_0000]), stream.ToArray());
    }

    [Fact]
    public async Task OnlyThePbmExtensionSelectsThePortableBitmap()
    {
        using var bitmap = Image.ImportPixelData<Gray8>([new(0), new(255)], 2, 1);
        using var gray = Image.ImportPixelData<Gray8>([new(0), new(128)], 2, 1);
        var directory = TestFiles.CreateDirectory();
        try
        {
            var path = directory / "image.PBM";
            bitmap.Save(path);
            Assert.Equal(Bytes("P4\n2 1\n", [0b1000_0000]), await File.ReadAllBytesAsync(path, XunitCancellationToken));

            // A rejected image leaves the existing file as it was, and nothing else behind
            Assert.Equal("Bilevel reduction", Assert.Throws<UnsupportedImageFeatureException>(() => gray.Save(path)).Feature);
            Assert.Equal(Bytes("P4\n2 1\n", [0b1000_0000]), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            Assert.Equal([path], Directory.GetFiles(directory));

            // An explicit encoder never looks at the extension, and the other Netpbm extensions keep the default layout
            await gray.SaveAsync(path, new PnmEncoder(), XunitCancellationToken);
            Assert.Equal(Bytes("P5\n2 1\n255\n", [0, 128]), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            await bitmap.SaveAsync(directory / "image.pgm", cancellationToken: XunitCancellationToken);
            Assert.Equal(Bytes("P5\n2 1\n255\n", [0, 255]), await File.ReadAllBytesAsync(directory / "image.pgm", XunitCancellationToken));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AnimationsAndMetadataAreRejected()
    {
        using var image = CreateImage(3, 2, seed: 5);
        image.AppendFrame();
        Assert.Throws<UnsupportedImageFeatureException>(() => Save(image, new PnmEncoder()));

        using var still = CreateImage(3, 2, seed: 5);
        still.Metadata.Resolution = new ImageResolution(72, 72);
        Assert.Throws<UnsupportedImageFeatureException>(() => Save(still, new PnmEncoder()));
        Assert.NotEmpty(Save(still, new PnmEncoder { MetadataHandling = MetadataHandling.Strip }));
    }

    [Fact]
    public void EncodedFilesRoundTripThroughTheLibrary()
    {
        using var source = CreateImage(17, 9, seed: 2);
        using var decoded = Image.Load<Rgba32>(Save(source, new PnmEncoder()));
        Assert.Equal(GetPixels(source.Frames[0]), GetPixels(decoded.Frames[0]));

        using var wide = source.CloneAs<Rgba64>();
        using var decodedWide = Image.Load<Rgba64>(Save(wide, new PnmEncoder()));
        var expected = new Rgba64[wide.Width * wide.Height];
        wide.Frames[0].CopyPixelDataTo(expected);
        var actual = new Rgba64[wide.Width * wide.Height];
        decodedWide.Frames[0].CopyPixelDataTo(actual);
        Assert.Equal(expected, actual);
    }

    public static TheoryData<PnmColorInterpretation> ColorInterpretations => [.. Enum.GetValues<PnmColorInterpretation>()];

    private static ImageConfiguration GetConfiguration(PnmColorInterpretation interpretation) => new() { PnmDecoding = new PnmDecodingOptions { ColorInterpretation = interpretation } };

    private static void AssertDescription(PnmColorInterpretation expected, ImageMetadata metadata)
    {
        // PGM and PPM specifications: "adjusted by the ITU-R Recommendation BT.709 gamma transfer function", or the "linear"
        // and sRGB variations; the primaries are those of BT.709 for all of them
        Assert.Equal(expected == PnmColorInterpretation.Bt709 ? new CicpColorDescription(1, 1, 0, fullRange: true) : null, metadata.Cicp);
        Assert.Equal(expected == PnmColorInterpretation.Linear ? ColorTransferFunction.Linear : ColorTransferFunction.Srgb, metadata.TransferFunction);
        Assert.Null(metadata.IccProfile);
    }

    [Theory]
    [MemberData(nameof(ColorInterpretations))]
    public void TheColorInterpretationLabelsTheSamplesAndNeverChangesThem(PnmColorInterpretation interpretation)
    {
        var configuration = GetConfiguration(interpretation);
        (byte[] Data, Rgba32[] Pixels, bool IsBitmap)[] cases =
        [
            (Bytes("P2\n1 1\n255\n128\n", []), [new(128, 128, 128)], false),
            (Bytes("P3\n1 1\n255\n128 127 126\n", []), [new(128, 127, 126)], false),
            (Bytes("P5\n1 1\n255\n", [128]), [new(128, 128, 128)], false),
            (Bytes("P6\n1 1\n255\n", [128, 127, 126]), [new(128, 127, 126)], false),
            (Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 1\nMAXVAL 255\nTUPLTYPE GRAYSCALE\nENDHDR\n", [128]), [new(128, 128, 128)], false),
            (Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 2\nMAXVAL 255\nTUPLTYPE GRAYSCALE_ALPHA\nENDHDR\n", [128, 64]), [new(128, 128, 128, 64)], false),
            (Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nTUPLTYPE RGB\nENDHDR\n", [128, 127, 126]), [new(128, 127, 126)], false),
            (Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n", [128, 127, 126, 64]), [new(128, 127, 126, 64)], false),
            (Bytes("P1\n1 1\n0\n", []), [new(255, 255, 255)], true),
            (Bytes("P4\n1 1\n", [0]), [new(255, 255, 255)], true),
            (Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 1\nMAXVAL 1\nTUPLTYPE BLACKANDWHITE\nENDHDR\n", [1]), [new(255, 255, 255)], true),
            (Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 2\nMAXVAL 1\nTUPLTYPE BLACKANDWHITE_ALPHA\nENDHDR\n", [1, 0]), [new(255, 255, 255, 0)], true),
        ];
        foreach (var (data, pixels, isBitmap) in cases)
        {
            var expected = isBitmap ? PnmColorInterpretation.Srgb : interpretation;
            foreach (var mode in Enum.GetValues<ImageIdentifyMode>())
            {
                AssertDescription(expected, Image.Identify(data, new ImageIdentifyOptions { Mode = mode, Configuration = configuration }).Metadata);
            }

            using (var image = Image.Load<Rgba32>(data, new ImageDecodeOptions { Configuration = configuration }))
            {
                AssertDescription(expected, image.Metadata);
                Assert.Equal(pixels, GetPixels(image.Frames[0]));
            }

            using (var collection = ImageCollection.Load(data, configuration))
            {
                AssertDescription(expected, collection[0].Metadata);
                using var page = collection[0].Decode<Rgba32>();
                AssertDescription(expected, page.Metadata);
                Assert.Equal(pixels, GetPixels(page.Frames[0]));
            }

            using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data), new ImageReaderOptions { Configuration = configuration });
            AssertDescription(expected, reader.Info.Metadata);
            using var frame = reader.ReadFrame();
            Assert.NotNull(frame);
            AssertDescription(expected, frame.Metadata);
            Assert.Equal(pixels, GetPixels(frame.Frames[0]));
        }
    }

    [Theory]
    [MemberData(nameof(ColorInterpretations))]
    public void TheEncoderOnlyWritesTheColorDescriptionItDeclares(PnmColorInterpretation interpretation)
    {
        (ColorTransferFunction TransferFunction, CicpColorDescription? Cicp, PnmColorInterpretation? Interpretation)[] descriptions =
        [
            (ColorTransferFunction.Srgb, null, PnmColorInterpretation.Srgb),
            (ColorTransferFunction.Srgb, new(1, 13, 0, fullRange: true), PnmColorInterpretation.Srgb),
            (ColorTransferFunction.Srgb, new(2, 2, 0, fullRange: true), PnmColorInterpretation.Srgb),
            (ColorTransferFunction.Srgb, new(1, 1, 0, fullRange: true), PnmColorInterpretation.Bt709),

            // The matrix and the range are those of the encoded source: the pixels are full-range RGB. Rec. ITU-T H.273
            // table 3: the functions 6, 14 and 15 are "functionally the same" as 1
            (ColorTransferFunction.Srgb, new(1, 1, 1, fullRange: false), PnmColorInterpretation.Bt709),
            (ColorTransferFunction.Srgb, new(1, 6, 0, fullRange: true), PnmColorInterpretation.Bt709),
            (ColorTransferFunction.Srgb, new(1, 14, 0, fullRange: true), PnmColorInterpretation.Bt709),
            (ColorTransferFunction.Srgb, new(1, 15, 0, fullRange: true), PnmColorInterpretation.Bt709),
            (ColorTransferFunction.Linear, null, PnmColorInterpretation.Linear),
            (ColorTransferFunction.Linear, new(1, 8, 0, fullRange: true), PnmColorInterpretation.Linear),
            (ColorTransferFunction.Srgb, new(1, 8, 0, fullRange: true), PnmColorInterpretation.Linear),

            // Other primaries and functions, and descriptions that contradict each other
            (ColorTransferFunction.Srgb, new(9, 1, 0, fullRange: true), null),
            (ColorTransferFunction.Srgb, new(9, 16, 0, fullRange: true), null),
            (ColorTransferFunction.Srgb, new(12, 13, 0, fullRange: true), null),
            (ColorTransferFunction.Linear, new(9, 8, 0, fullRange: true), null),
            (ColorTransferFunction.Linear, new(1, 1, 0, fullRange: true), null),
            (ColorTransferFunction.Linear, new(1, 13, 0, fullRange: true), null),
        ];
        var expected = Bytes("P6\n1 1\n255\n", [128, 127, 126]);
        foreach (var (transferFunction, cicp, description) in descriptions)
        {
            using var image = Image.ImportPixelData<Rgb24>([new(128, 127, 126)], 1, 1);
            image.Metadata.TransferFunction = transferFunction;
            image.Metadata.Cicp = cicp;
            if (description == interpretation)
            {
                Assert.Equal(expected, Save(image, new PnmEncoder { ColorInterpretation = interpretation }));
            }
            else
            {
                var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Save(image, new PnmEncoder { ColorInterpretation = interpretation }));
                Assert.StartsWith("Metadata: ", exception.Feature, StringComparison.Ordinal);
            }

            // The other policies write the same samples: nothing is converted
            Assert.Equal(expected, Save(image, new PnmEncoder { ColorInterpretation = interpretation, MetadataHandling = MetadataHandling.DiscardUnsupported }));
            Assert.Equal(expected, Save(image, new PnmEncoder { ColorInterpretation = interpretation, MetadataHandling = MetadataHandling.Strip }));
        }

        // The profile describes the samples, whatever the other labels say, and the format cannot store it
        using var profiled = Image.ImportPixelData<Rgb24>([new(128, 127, 126)], 1, 1);
        profiled.Metadata.IccProfile = IccProfile.Srgb;
        profiled.Metadata.Cicp = new CicpColorDescription(1, 1, 0, fullRange: true);
        Assert.Throws<UnsupportedImageFeatureException>(() => Save(profiled, new PnmEncoder { ColorInterpretation = interpretation }));

        // A portable bitmap is black and white whatever the interpretation
        using var bitmap = Image.ImportPixelData<Gray8>([new(0), new(255)], 2, 1);
        Assert.Equal(Bytes("P4\n2 1\n", [0x80]), Save(bitmap, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap, ColorInterpretation = interpretation }));
    }

    [Theory]
    [MemberData(nameof(ColorInterpretations))]
    public void AnInterpretationRoundTrips(PnmColorInterpretation interpretation)
    {
        var options = new ImageDecodeOptions { Configuration = GetConfiguration(interpretation) };
        foreach (var data in (byte[][])[Bytes("P5\n2 1\n255\n", [0, 128]), Bytes("P6\n1 1\n255\n", [1, 2, 3]), Bytes("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n", [128, 127, 126, 64])])
        {
            using var image = Image.Load(data, options);
            Assert.Equal(data, Save(image, new PnmEncoder { ColorInterpretation = interpretation }));
            foreach (var other in Enum.GetValues<PnmColorInterpretation>())
            {
                if (other != interpretation)
                {
                    Assert.Throws<UnsupportedImageFeatureException>(() => Save(image, new PnmEncoder { ColorInterpretation = other }));
                }
            }

            // A format that stores the description keeps it, and one that cannot rejects it instead of relabeling the samples
            if (interpretation == PnmColorInterpretation.Bt709)
            {
                using var stream = new MemoryStream();
                image.Save(stream, new PngEncoder());
                Assert.Equal(image.Metadata.Cicp, Image.Identify(stream.ToArray()).Metadata.Cicp);
                Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new MemoryStream(), new BmpEncoder { AllowBitDepthReduction = true }));
            }
        }
    }

    private static byte[] Bytes(string header, byte[] raster) => [.. Encoding.ASCII.GetBytes(header), .. raster];

    private static byte[] Save(Image image, PnmEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static Rgba32[] Decode(byte[] data)
    {
        using var image = Image.Load<Rgba32>(data);
        return GetPixels(image.Frames[0]);
    }

    private static Rgba64[] Decode16(byte[] data)
    {
        using var image = Image.Load<Rgba64>(data);
        return GetPixels(image.Frames[0]);
    }

    private static TPixel[] GetPixels<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged
    {
        var pixels = new TPixel[frame.Width * frame.Height];
        frame.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static Image ConvertTo(Image<Rgba32> source, PixelFormat format)
    {
        var flatten = new PixelConversionOptions { BackgroundColor = new Rgba64(0, 0, 0) };
        return format switch
        {
            PixelFormat.Rgba32 => source.Clone(),
            PixelFormat.Bgra32 => source.CloneAs<Bgra32>(),
            PixelFormat.Rgba64 => source.CloneAs<Rgba64>(),
            PixelFormat.Rgb24 => source.CloneAs<Rgb24>(flatten),
            PixelFormat.Rgb48 => source.CloneAs<Rgb48>(flatten),
            PixelFormat.Gray8 => source.CloneAs<Gray8>(flatten),
            _ => source.CloneAs<Gray16>(flatten),
        };
    }

    /// <summary>Creates an opaque image from the digits of a plain portable bitmap: 1 is black and 0 is white.</summary>
    private static Image<Rgba32> CreateBlackAndWhiteImage(int width, string bits)
    {
        var pixels = bits.Select(bit => bit == '1' ? new Rgba32(0, 0, 0) : new Rgba32(255, 255, 255)).ToArray();
        return Image.ImportPixelData<Rgba32>(pixels, width, pixels.Length / width);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Image<Rgba32> CreateImage(int width, int height, int seed)
    {
        var random = new Random(seed);
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = (((x / 3) + y) % 4) switch
                {
                    0 => new Rgba32(30, 60, 90, 255),
                    1 => new Rgba32((byte)(x * 5), (byte)(y * 7), (byte)(x + y), 255),
                    2 => new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)),
                    _ => new Rgba32((byte)random.Next(256), (byte)x, (byte)y, 0),
                };
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }

    [Theory]
    [InlineData("2147483648 1\n255")]
    [InlineData("2147483649 1\n255")]
    [InlineData("21474836481 1\n255")] // 1 modulo 2^32
    [InlineData("1 21474836481\n255")]
    [InlineData("1 1\n4294967551")] // 255 modulo 2^32
    [InlineData("1 1\n21474836735")]
    public void HeaderTokensThatOverflowAreRejected(string header)
    {
        foreach (var magic in new[] { "P2", "P3", "P5", "P6" })
        {
            Assert.Contains("larger than 2147483647", Assert.Throws<InvalidImageContentException>(() => Image.Load(Bytes(magic + "\n" + header + "\n", [1, 2, 3]))).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheLargestHeaderTokenIsRead()
        => Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Load(Bytes("P5\n2147483647 1\n255\n", [1]))).Kind);
}
