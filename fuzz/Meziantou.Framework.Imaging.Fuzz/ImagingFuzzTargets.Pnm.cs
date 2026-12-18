using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A Netpbm file must only throw the exceptions the library documents for invalid input. An identification and a load must
/// agree, whatever the strictness; a color interpretation must change the label of the image and never its pixels, and the
/// encoder must write an image under its own interpretation and reject it under the two others; the pages of a collection
/// must start with the image of the load, and the text that follows a plain image must not change them.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] PnmTokens =>
    [
        "P1", "P2", "P3", "P4", "P5", "P6", "P7", "#", "\n", "\r", " ", "\t", "\v", "\f", " \t ", "255", "65535", "1", "#c\n", "255#c\n",
        "WIDTH ", "HEIGHT ", "DEPTH ", "MAXVAL ", "TUPLTYPE ", "ENDHDR\n", "BLACKANDWHITE", "GRAYSCALE", "RGB", "_ALPHA",
    ];

    // Small images: a file that declares a large one fails at the limits instead of allocating
    private static readonly ImageConfiguration[] PnmConfigurations = [.. Enum.GetValues<PnmColorInterpretation>().Select(interpretation => new ImageConfiguration
    {
        Limits = new ImageResourceLimits { MaxEncodedBytes = 4 * 1024 * 1024, MaxFramePixels = 1 << 18, MaxFrames = 64 },
        PnmDecoding = new PnmDecodingOptions { ColorInterpretation = interpretation },
    })];

    [FuzzTarget("imaging-pnm", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetPnmSeeds))]
    [FuzzDictionary(nameof(PnmTokens))]
    internal static void PnmTarget(ReadOnlySpan<byte> data)
    {
        // The properties of every decoder (DecoderChecks), then those of the format
        DecoderChecks.Check(data, [ImageFormat.Pnm]);
        var input = data.ToArray();
        if (Image.DetectFormat(input) != ImageFormat.Pnm)
            return;

        byte[]? expected = null;
        foreach (var interpretation in Enum.GetValues<PnmColorInterpretation>())
        {
            var configuration = PnmConfigurations[(int)interpretation];
            var lenient = new ImageConfiguration { Limits = configuration.Limits, PnmDecoding = configuration.PnmDecoding, DecodingStrictness = DecodingStrictness.Lenient };
            var identified = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = lenient, Mode = ImageIdentifyMode.FullScan }));
            Image? image = null;
            var loaded = Catch(() => image = Image.Load(input, new ImageDecodeOptions { Configuration = configuration }));
            using var owner = image;
            if (image is null)
            {
                // The raster of a binary image is only read by a load: a sample can be larger than MAXVAL
                FuzzAssert.True(loaded.Exception is InvalidImageContentException || identified.Exception?.GetType() == loaded.Exception?.GetType(), "A load fails where a full scan succeeds: " + loaded.Exception?.Message);
                FuzzAssert.True(expected is null, "The interpretation changes what a load accepts");
                return;
            }

            FuzzAssert.True(identified.Info is { } info && info.Size == image.Size && info.PixelFormat == image.PixelFormat, "The identification and the load differ");
            CheckPnmDescription(identified.Info.Metadata, image);
            var isBitmap = identified.Info.BitsPerComponent == 1 && image.Metadata.Cicp is null && image.Metadata.TransferFunction == Metadata.ColorTransferFunction.Srgb;
            FuzzAssert.True(isBitmap || (image.Metadata.Cicp is not null) == (interpretation is PnmColorInterpretation.Bt709), "The CICP description is not the one of the interpretation");
            FuzzAssert.True(isBitmap || (image.Metadata.TransferFunction == Metadata.ColorTransferFunction.Linear) == (interpretation is PnmColorInterpretation.Linear), "The transfer function is not the one of the interpretation");

            var pixels = GetPixels(image, isFloat: false);
            expected ??= pixels;
            FuzzAssert.True(expected.AsSpan().SequenceEqual(pixels), "The interpretation changes the pixels");
            CheckPnmEncoder(image, isBitmap ? PnmColorInterpretation.Srgb : interpretation, pixels);
            CheckPnmCollection(input, configuration, image, pixels);
        }
    }

    private static void CheckPnmDescription(Metadata.ImageMetadata expected, Image image)
        => FuzzAssert.True(Equals(expected.Cicp, image.Metadata.Cicp) && expected.TransferFunction == image.Metadata.TransferFunction, "The color descriptions differ");

    private static void CheckPnmEncoder(Image image, PnmColorInterpretation interpretation, byte[] pixels)
    {
        foreach (var declared in Enum.GetValues<PnmColorInterpretation>())
        {
            byte[] output;
            try
            {
                output = Save(image, new PnmEncoder { ColorInterpretation = declared });
            }
            catch (UnsupportedImageFeatureException) when (declared != interpretation)
            {
                continue;
            }

            FuzzAssert.True(declared == interpretation, "The encoder writes another color description than the one it declares");
            using var decoded = Image.Load(output, new ImageDecodeOptions { Configuration = PnmConfigurations[(int)declared] });
            CheckPnmDescription(image.Metadata, decoded);
            FuzzAssert.True(pixels.AsSpan().SequenceEqual(GetPixels(decoded, isFloat: false)), "The encoded image decodes to other pixels");
        }
    }

    private static void CheckPnmCollection(byte[] input, ImageConfiguration configuration, Image image, byte[] pixels)
    {
        using var collection = LoadPnmCollection(input, configuration);
        if (collection is null)
            return;

        using (var first = collection[0].Decode())
        {
            CheckPnmDescription(collection[0].Metadata, first);
            CheckPnmDescription(image.Metadata, first);
            FuzzAssert.True(pixels.AsSpan().SequenceEqual(GetPixels(first, isFloat: false)), "The first page is not the image of the load");
        }

        // Every magic number of a collection of one plain image is the one it starts with, or is in the text
        if (collection.Count != 1 || input[1] is not ((byte)'1' or (byte)'2' or (byte)'3'))
            return;

        foreach (var text in (string[])["\n#text", "\n# P5 \n", "\ntext\nP5 \n", "\nP5.", "\n\n \t#\r\n0 1 P1 "])
        {
            using var followed = LoadPnmCollection([.. input, .. Encoding.ASCII.GetBytes(text)], configuration);
            FuzzAssert.True(followed?.Count == 1, "Text after a plain image changes the collection");
        }
    }

    private static ImageCollection? LoadPnmCollection(byte[] input, ImageConfiguration configuration)
    {
        try
        {
            return ImageCollection.Load(input, configuration);
        }
        catch (ImageException)
        {
            return null;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPnmSeeds() =>
    [
        .. GetEmbeddedSeeds("Seeds/pnm/"),
        new("comments", (byte[])[.. "P5#a\n2#b\r1#c\n255#d\n"u8, 10, 20]),
        new("crlf-comment", (byte[])[.. "P5\n2 1\n255#d\r\n"u8, 20]),
        new("pam-white-space", (byte[])[.. "P7\n \t WIDTH\t \t2 \t\n\t \nHEIGHT 1\nDEPTH 1\nMAXVAL 255\nTUPLTYPE \t GRAYSCALE\t \nENDHDR \t\n"u8, 10, 20]),
        new("pam-tuple-type-lines", (byte[])[.. "P7\nWIDTH 1\nHEIGHT 1\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB\nTUPLTYPE _ALPHA\nENDHDR\n"u8, 1, 2, 3, 4]),
        new("pam-without-tuple-type",(byte[])[.. "P7\nWIDTH 1\nHEIGHT 1\nDEPTH 3\nMAXVAL 255\nENDHDR\n"u8, 1, 2, 3]),
        new("pam-black-and-white-alpha", (byte[])[.. "P7\nWIDTH 2\nHEIGHT 1\nDEPTH 2\nMAXVAL 1\nTUPLTYPE BLACKANDWHITE_ALPHA\nENDHDR\n"u8, 0, 1, 1, 0]),
        new("plain-pbm-comment", (byte[])[.. "P1\n1 1\n0 #comment\n"u8]),
        new("plain-pbm-adjacent-comment", (byte[])[.. "P1\n1 1\n0#comment\n"u8]),
        new("plain-pgm-text", (byte[])[.. "P2\n2 1\n15\n1 15#comment\n\nany text\n"u8]),
        new("plain-ppm-end-of-input", (byte[])[.. "P3\n1 1\n1\n0 1 0"u8]),
        new("plain-concatenation", (byte[])[.. "P1\n2 1\n0 1 #comment\nP2\n2 1\n15\n1 15\nP5.\n"u8]),
        new("concatenation", (byte[])[.. "P5\n1 1\n255\n"u8, 10, .. "\n\nP6 1 1 255\n"u8, 1, 2, 3]),
    ];
}
