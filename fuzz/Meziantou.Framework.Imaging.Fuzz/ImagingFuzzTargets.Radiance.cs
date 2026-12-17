using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A Radiance HDR file must only throw the exceptions the library documents for invalid input. An identification and a
/// load must agree (the same size, the same rejections), a sequential reader must give the pixels of the load, and the
/// decoded pixels, which are always colors RGBE can store, must encode without error to a file that the decoder reads
/// back and the encoder writes again byte for byte (a decoded mantissa is the middle of its interval, which the encoder
/// truncates back into it). The color description of the file (linear sRGB, a CICP description or the profile of its
/// primaries) must be stored by a strict save, of Radiance HDR and of OpenEXR, and read back as the same description.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The tokens of the information header and of the resolution string, and the markers of the run-length encodings.
    private static byte[][] RadianceTokens =>
    FuzzDictionary.Binary([
        "#?RADIANCE\n", "#?RGBE\n", "\n", "\n\n", "FORMAT=", "32-bit_rle_rgbe", "32-bit_rle_xyze", "EXPOSURE=", "COLORCORR=", "PRIMARIES=",
        "PIXASPECT=", "GAMMA=", "VIEW=", "SOFTWARE=", "-Y ", "+Y ", "-X ", "+X ", " ", "\t", "1", "8", "0.5", "1e-3", "inf", "nan", "-1",
        "0.640 0.330 0.290 0.600 0.150 0.060 0.333 0.333", "\x02\x02\x00\x08", "\x02\x02\x7f\xff", "\x01\x01\x01\x08", "\x80", "\x81", "\xff",
    ]);

    // Small images: a file that declares a large one fails at the limits instead of allocating
    private static readonly ImageConfiguration RadianceConfiguration = new()
    {
        Limits = new ImageResourceLimits { MaxEncodedBytes = 4 * 1024 * 1024, MaxFramePixels = 1 << 20, MaxMetadataBytes = 1 << 20 },
    };

    [FuzzTarget("imaging-radiance")]
    [FuzzSeedSource(nameof(GetRadianceSeeds))]
    [FuzzDictionary(nameof(RadianceTokens))]
    internal static void RadianceTarget(ReadOnlySpan<byte> data)
    {
        // The properties of every decoder (DecoderChecks), then those of the format
        DecoderChecks.Check(data, [ImageFormat.Radiance]);
        var input = data.ToArray();
        var identified = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = RadianceConfiguration, Mode = ImageIdentifyMode.FullScan }));
        Image<RgbaFloat>? image = null;
        var loaded = Catch(() => image = Image.Load<RgbaFloat>(input, new ImageDecodeOptions { Configuration = RadianceConfiguration }));
        try
        {
            if (identified.Info is not { Format: ImageFormat.Radiance } info)
                return;

            // A load rejects what a full scan rejects; it rejects XYZE samples, which an identification reports
            if (image is null)
            {
                FuzzAssert.True(loaded.Exception is UnsupportedImageFeatureException { Feature: "XYZE samples" } && info.Metadata.RadianceHeader?.IsXyz == true, "A load fails where a full scan succeeds: " + loaded.Exception?.Message);
                return;
            }

            FuzzAssert.Equal(info.Size, image.Size, "The identified size");
            FuzzAssert.True(identified.Exception is null, "The full scan failed: " + identified.Exception?.Message);

            using (var reader = Image.OpenReader<RgbaFloat>(new MemoryStream(input), new ImageReaderOptions { Configuration = RadianceConfiguration }))
            using (var frame = reader.ReadFrame())
            {
                FuzzAssert.True(frame is not null && GetBytes(frame).AsSpan().SequenceEqual(GetBytes(image)), "The reader gives other pixels than the load");
            }

            foreach (var compression in Enum.GetValues<RadianceCompression>())
            {
                var encoder = new RadianceEncoder { Compression = compression };
                var first = Save(image, encoder);
                using var decoded = Image.Load<RgbaFloat>(first);
                FuzzAssert.Equal(image.Size, decoded.Size, "The size of the encoded image");
                CheckColorDescription(image.Metadata, decoded.Metadata);
                var second = Save(decoded, encoder);
                FuzzAssert.True(first.AsSpan().SequenceEqual(second), "A decoded image does not encode to the same bytes again");
            }

            using var pixel = new Image<RgbaFloat>(1, 1);
            pixel.Metadata.TransferFunction = image.Metadata.TransferFunction;
            pixel.Metadata.Cicp = image.Metadata.Cicp;
            pixel.Metadata.IccProfile = image.Metadata.IccProfile;
            using var exr = Image.Load(Save(pixel, new OpenExrEncoder()));
            CheckColorDescription(image.Metadata, exr.Metadata);
        }
        finally
        {
            image?.Dispose();
        }

        static void CheckColorDescription(ImageMetadata expected, ImageMetadata actual)
        {
            FuzzAssert.Equal(expected.Cicp, actual.Cicp, "The CICP description");
            FuzzAssert.True(Equals(expected.IccProfile?.Data, actual.IccProfile?.Data), "The ICC profile differs");
            if (expected.IccProfile is null)
            {
                FuzzAssert.Equal(expected.TransferFunction, actual.TransferFunction, "The transfer function");
            }
        }
    }

    private static (ImageInfo? Info, Exception? Exception) Catch(Func<ImageInfo> action)
    {
        try
        {
            return (action(), null);
        }
        catch (Exception exception) when (IsDocumented(exception))
        {
            return (null, exception);
        }
    }

    private static (ImageInfo? Info, Exception? Exception) Catch(Action action)
    {
        try
        {
            action();
            return (null, null);
        }
        catch (Exception exception) when (IsDocumented(exception))
        {
            return (null, exception);
        }
    }

    private static bool IsDocumented(Exception exception) => exception is UnknownImageFormatException or InvalidImageContentException or UnsupportedImageFeatureException or ImageResourceLimitException;

    private static byte[] Save(Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] GetBytes(Image image)
    {
        var bytes = new byte[image.Width * image.Height * 16];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return bytes;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRadianceSeeds()
    {
        var assembly = typeof(ImagingFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/radiance/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            yield return (name["Seeds/radiance/".Length..^".hdr".Length], buffer.ToArray());
        }

        // The standard primaries, the line "ra_xyze -r" writes for them, and primaries whose values are not short decimals
        yield return ("primaries-standard", CreatePrimaries("0.640 0.330 0.290 0.600 0.150 0.060 0.333 0.333"));
        yield return ("primaries-ra-xyze", CreatePrimaries("0.6400 0.3300 0.2900 0.6000 0.1500 0.0600 0.3333 0.3333"));
        yield return ("primaries-ap0", CreatePrimaries("7.347e-1 .2653 0 1 0.0001 -0.077 0.321681234567 0.33767"));

        // Windows line ends: the carriage returns are part of the line ends
        yield return ("crlf", [.. "#?RGBE\r\nFORMAT=32-bit_rle_rgbe\r\nEXPOSURE=2\r\n\r\n-Y 1 +X 2\r\n"u8, 128, 64, 32, 129, 13, 10, 13, 130]);

        static byte[] CreatePrimaries(string primaries) => [.. Encoding.ASCII.GetBytes($"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\nPRIMARIES={primaries}\n\n-Y 1 +X 1\n"), 128, 64, 32, 129];
    }
}
