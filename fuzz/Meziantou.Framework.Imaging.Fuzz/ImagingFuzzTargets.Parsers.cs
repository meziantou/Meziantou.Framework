using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The parsers that the decoder targets do not reach: the auxiliary images of a file
/// (<see cref="AuxiliaryImageCollection"/>: thumbnails, depth maps, gain maps and mattes of HEIC and AVIF files, the images
/// of a JPEG Multi-Picture Format file, the preview and the resolution levels of an OpenEXR file, the previews and masks of a
/// DNG file), and the color lookup tables of <c>.cube</c> files (<see cref="CubeLut"/>).
/// </summary>
public static partial class ImagingFuzzTargets
{
    private const int MaxDecodedAuxiliaryImages = 4;

    private static readonly ImageConfiguration AuxiliaryConfiguration = new()
    {
        Limits = new ImageResourceLimits
        {
            MaxWidth = 4096,
            MaxHeight = 4096,
            MaxFramePixels = 1 << 18,
            MaxFrames = 32,
            MaxTotalPixels = 1 << 21,
            MaxEncodedBytes = 1 << 20,
            MaxMetadataBytes = 1 << 20,
            MaxLiveAllocationBytes = 96L << 20,
        },
    };

    // A table of at most 4 MiB: up to 69 points per axis in three dimensions, every size in one dimension
    private static readonly ImageConfiguration CubeLutConfiguration = new()
    {
        Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 4L << 20 },
    };

    private static byte[][] AuxiliaryImageTokens =>
    [
        .. HeifDecoderTokens,
        .. FuzzDictionary.Binary(
            "tmap", "altr", "grpl", "urn:com:apple:photo:2020:aux:hdrgainmap", "urn:mpeg:hevc:2015:auxid:2", "urn:mpeg:mpegB:cicp:systems:auxiliary:depth", "ÿØ",
            "ÿÙ", "ÿá", "ÿâ", "MPF\0", "II*\0", "MM\0*", "\u0000°", "\u0001°", "\u0002°", "http://ns.adobe.com/xap/1.0/\0",
            "http://ns.adobe.com/hdr-gain-map/1.0/", "hdrgm:Version=\"1.0\"", "hdrgm:GainMapMax", "hdrgm:HDRCapacityMax", "urn:iso:std:iso:ts:21496:-1",
            "v/1\u0001", "preview\0preview\0", "tiles\0tiledesc\0\u0009\0\0\0", "\u0001\0\0\0", "\u0002\0\0\0", "\0\0\0\0"),
    ];

    private static string[] CubeLutTokens =>
    [
        "TITLE \"", "\"", "LUT_3D_SIZE ", "LUT_1D_SIZE ", "DOMAIN_MIN ", "DOMAIN_MAX ", "LUT_3D_INPUT_RANGE ", "LUT_1D_INPUT_RANGE ", "#", "\n", "\r\n",
        " ", "\t", "0 0 0\n", "1 1 1\n", "0.5", "-1", "+", "1e308", "-1e308", "1e39", "1E-45", "NaN", "Infinity", "2", "17", "33", "65", "256", "65536",
        char.ConvertFromUtf32(0xFEFF),
    ];

    /// <summary>
    /// The auxiliary images of a file: only documented exceptions; the same images from a span and from a stream read in short
    /// reads; no image for the formats that store none; a resolution level and only it has a level; each decoded image has the
    /// size it describes, and its untyped and <see cref="Rgba64"/> decodes succeed together; the gain map that an HDR decode
    /// applies is one of the images, and an HDR decode has the size of the primary image; a small photo and its gain map,
    /// written as an AVIF file with an orientation and a clean aperture, are read back.
    /// </summary>
    [FuzzTarget("imaging-auxiliary-images", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetAuxiliaryImageSeeds))]
    [FuzzDictionary(nameof(AuxiliaryImageTokens))]
    internal static void AuxiliaryImagesTarget(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        var fromSpan = LoadAuxiliaryImages(() => AuxiliaryImageCollection.Load(input, AuxiliaryConfiguration));
        using (var stream = new DecoderChecks.ShortReadStream(input, maxBytesPerRead: 1 + (input.Length % 7), seekable: (input.Length & 1) == 0))
        {
            var fromStream = LoadAuxiliaryImages(() => AuxiliaryImageCollection.Load(stream, AuxiliaryConfiguration));
            FuzzAssert.True(Describe(fromSpan) == Describe(fromStream) || fromSpan.Exception is ImageResourceLimitException || fromStream.Exception is ImageResourceLimitException, $"The auxiliary images loaded from a span are {Describe(fromSpan)}, from a stream {Describe(fromStream)}");
        }

        if (fromSpan.Collection is not { } collection)
            return;

        var detected = Image.DetectFormat(input);
        FuzzAssert.True(collection.Format == detected || (collection.Format is ImageFormat.Avif or ImageFormat.Heic && detected is ImageFormat.Avif or ImageFormat.Heic), $"The auxiliary images of a {detected} file report the format {collection.Format}");
        FuzzAssert.True(collection.Count == 0 || detected is ImageFormat.Avif or ImageFormat.Heic or ImageFormat.Jpeg or ImageFormat.OpenExr or ImageFormat.Dng, $"A {detected} file has {collection.Count} auxiliary image(s)");
        foreach (var image in collection)
        {
            FuzzAssert.True((image.Level is not null) == (image.Kind is AuxiliaryImageKind.ResolutionLevel), $"The image {image} has the level {image.Level}");
            FuzzAssert.True(image.GainMapMetadata is null || image.Kind is AuxiliaryImageKind.GainMap, $"The image {image} has the parameters of a gain map");
        }

        for (var i = 0; i < Math.Min(collection.Count, MaxDecodedAuxiliaryImages); i++)
        {
            var image = collection[i];
            Image? decoded = null;
            var untyped = CatchImageException(() => decoded = image.Decode());
            using (decoded)
            {
                FuzzAssert.True(decoded is null || decoded.Size == image.Size, $"The image {image} decodes as {decoded?.Size}");
            }

            Image? typed = null;
            var rgba64 = CatchImageException(() => typed = image.Decode<Rgba64>());
            typed?.Dispose();
            FuzzAssert.True((untyped is null) == (rgba64 is null) || untyped is ImageResourceLimitException || rgba64 is ImageResourceLimitException || rgba64 is UnsupportedImageFeatureException { Feature: "Not-a-number samples" or "Out-of-range samples" }, $"The image {image} decodes ({untyped?.GetType().Name ?? "succeeds"}) but not as Rgba64 ({rgba64?.GetType().Name ?? "succeeds"}), or the reverse");
        }

        if (collection.GainMapImage is not { } gainMap)
            return;

        FuzzAssert.True(gainMap.Kind is AuxiliaryImageKind.GainMap && collection.Contains(gainMap), $"The gain map {gainMap} is not a gain map of the collection");
        Image<RgbaFloat>? hdr = null;
        var headroom = (input[^1] & 15) / 2.0;
        if (CatchImageException(() => hdr = collection.DecodeHdr(headroom)) is null)
        {
            using (hdr)
            {
                // The primary image decodes as with a load
                using var primary = Image.Load(input, new ImageDecodeOptions { Configuration = AuxiliaryConfiguration });
                FuzzAssert.Equal(primary.Size, hdr!.Size, "The size of the HDR decode and of the primary image");
                CheckWrittenGainMap(primary, gainMap, input[^1]);
            }
        }
    }

    // Writes a small photo and its gain map as an AVIF file, with the orientation of the photo and a clean aperture: the gain
    // map that is read has the part of the samples that the aperture shows, and the HDR decode the size of the aperture
    private static void CheckWrittenGainMap(Image primary, AuxiliaryImage auxiliaryImage, byte options)
    {
        const int MaxSide = 64;
        if (primary.Width > MaxSide || primary.Height > MaxSide || auxiliaryImage.Size.Width > MaxSide || auxiliaryImage.Size.Height > MaxSide)
            return;

        // The samples of a gain map are gray or RGB, and opaque
        var conversion = new PixelConversionOptions { BackgroundColor = new Rgba64(0, 0, 0, ushort.MaxValue), DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip };
        using var photo = primary.CloneAs<Rgba32>(conversion);

        // The orientation is the only metadata that is written: MetadataHandling.Strip would drop it with the others
        using var still = new Image<Rgba32>(photo.Width, photo.Height, AuxiliaryConfiguration);
        still.Metadata.Orientation = photo.Metadata.Orientation;
        var pixels = new Rgba32[photo.Width * photo.Height];
        photo.Frames[0].CopyPixelDataTo(pixels);
        still.Frames[0].ProcessPixelRows(pixels, static (rows, source) =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                source.AsSpan(y * rows.Width, rows.Width).CopyTo(rows.GetRowSpan(y));
            }
        });
        using var decodedGainMap = auxiliaryImage.Decode();
        using var gainMap = decodedGainMap.CloneAs<Rgb24>(conversion);
        Rectangle? aperture = (options & 16) != 0 ? new Rectangle(still.Width / 4, still.Height / 4, Math.Max(1, still.Width / 2), Math.Max(1, still.Height / 2)) : null;
        var encoder = new AvifEncoder { Effort = 0, CleanAperture = aperture, GainMap = new GainMap(gainMap, auxiliaryImage.GainMapMetadata!) };
        using var output = new MemoryStream();
        if (CatchImageException(() => still.Save(output, encoder)) is { } exception)
        {
            FuzzAssert.True(exception is UnsupportedImageFeatureException or ImageResourceLimitException, $"The photo and its gain map are not written: {exception.Message}");
            return;
        }

        var written = AuxiliaryImageCollection.Load(output.ToArray(), AuxiliaryConfiguration);
        var expectedSize = aperture?.Size ?? still.Size;
        var size = written.GainMapImage?.Size;
        FuzzAssert.True(size is { } gainMapSize && (long)gainMapSize.Width * still.Width == (long)expectedSize.Width * gainMap.Width && (long)gainMapSize.Height * still.Height == (long)expectedSize.Height * gainMap.Height, $"The gain map of {gainMap.Size} of an image of {still.Size} with the aperture {aperture} is read as {size}");
        FuzzAssert.True(written.GainMapImage!.GainMapMetadata is not null, "The parameters of the gain map that was written are not read");
        using var writtenImage = Image.Load(output.ToArray(), new ImageDecodeOptions { Configuration = AuxiliaryConfiguration });
        FuzzAssert.True(writtenImage.Size == expectedSize && writtenImage.Metadata.Orientation == still.Metadata.Orientation, $"The photo of {still.Size} with the orientation {still.Metadata.Orientation} is read as {writtenImage.Size} with the orientation {writtenImage.Metadata.Orientation}");
    }

    private static (AuxiliaryImageCollection? Collection, ImageException? Exception) LoadAuxiliaryImages(Func<AuxiliaryImageCollection> load)
    {
        try
        {
            return (load(), null);
        }
        catch (ImageException exception)
        {
            return (null, exception);
        }
    }

    private static string Describe((AuxiliaryImageCollection? Collection, ImageException? Exception) result)
        => result.Collection is { } collection
            ? $"{collection.Format} [{string.Join("; ", collection.Select(image => $"{image} level={image.Level} gain-map={image.GainMapMetadata is not null}"))}]"
            : result.Exception!.GetType().Name;

    private static ImageException? CatchImageException(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (ImageException exception)
        {
            return exception;
        }
    }

    /// <summary>
    /// The text of a <c>.cube</c> file: only <see cref="FormatException"/>, and <see cref="ImageResourceLimitException"/> for a
    /// table larger than the limit; a text and its UTF-8 bytes, from a seekable stream or not, give the same table or the same
    /// exception; a table applies to every pixel format, and both interpolations give the same colors on the points of the
    /// lattice.
    /// </summary>
    [FuzzTarget("imaging-cube-lut")]
    [FuzzSeedSource(nameof(GetCubeLutSeeds))]
    [FuzzDictionary(nameof(CubeLutTokens))]
    internal static void CubeLutTarget(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
        var parsed = ParseCubeLut(() => CubeLut.Parse(text, CubeLutConfiguration));

        // A stream reads the text from its UTF-8 bytes (the decoder replaces the unpaired surrogates, and removes a byte order
        // mark that a text keeps). Only the line of an error can differ: a stream whose length is not known reads the lines of
        // a table that its text is too short for
        if (!text.Any(char.IsSurrogate) && text is not [(char)0xFEFF, ..])
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            foreach (var seekable in (bool[])[true, false])
            {
                using var stream = new DecoderChecks.ShortReadStream(bytes, maxBytesPerRead: seekable ? 0 : 1 + (bytes.Length % 5), seekable);
                var loaded = ParseCubeLut(() => CubeLut.Load(stream, CubeLutConfiguration));
                FuzzAssert.True(loaded.Exception?.GetType() == parsed.Exception?.GetType() && (parsed.Lut is null || (loaded.Lut is { } other && other.Title == parsed.Lut.Title && other.Size == parsed.Lut.Size && other.IsThreeDimensional == parsed.Lut.IsThreeDimensional)), $"The table loaded from a {(seekable ? "seekable" : "non-seekable")} stream ({loaded.Exception?.Message ?? "a table"}) differs from the parsed one ({parsed.Exception?.Message ?? "a table"})");
            }
        }

        if (parsed.Lut is not { } lut)
            return;

        // The largest sizes of the specification
        FuzzAssert.True(lut.Size >= 2 && lut.Size <= (lut.IsThreeDimensional ? 256 : 65536), $"The table has the size {lut.Size}");

        // The corners of the domain of the table, in both interpolations. Only the colors whose samples reach an end of the
        // lattice are points of the lattice: the corners of [0, 1] are inside the cells for another domain (DOMAIN_MAX 2
        // maps 1 to the middle of the axis), where the interpolations differ, and a bound of the domain may not be a float
        using var corners = Image.ImportPixelBytes<RgbaFloat>(GetCornerBytes(lut), 4, 2);
        using var trilinear = corners.Clone();
        var onLattice = new bool[8];
        for (var corner = 0; corner < 8; corner++)
        {
            var pixel = corners.Frames[0][corner % 4, corner / 4];
            onLattice[corner] = IsLatticeEnd(pixel.R, 0) && IsLatticeEnd(pixel.G, 1) && IsLatticeEnd(pixel.B, 2);
        }

        corners.ApplyLut(lut, LutInterpolation.Tetrahedral);
        trilinear.ApplyLut(lut, LutInterpolation.Trilinear);
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var (a, b) = (corners.Frames[0][x, y], trilinear.Frames[0][x, y]);
                if (onLattice[x + (4 * y)] && IsModerate(a) && IsModerate(b))
                {
                    FuzzAssert.True(a.Equals(b), $"The interpolations give {a} and {b} on the corner ({x}, {y}) of the lattice");
                }
            }
        }

        // Every pixel format, which converts the samples to its own range
        foreach (var format in Formats)
        {
            var bytes = new byte[3 * PixelFormats.GetBytesPerPixel(format)];
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)((i * 89) + data.Length);
            }

            using var image = ImportPixelBytes(format, bytes);
            image.ApplyLut(lut, (data.Length & 1) == 0 ? LutInterpolation.Tetrahedral : LutInterpolation.Trilinear);
            FuzzAssert.True(image.Size == new Size(3, 1) && image.PixelFormat == format, $"The table changes the {format} image to {image.Size} {image.PixelFormat}");
        }

        static bool IsModerate(RgbaFloat color) => Math.Abs(color.R) < 1e30 && Math.Abs(color.G) < 1e30 && Math.Abs(color.B) < 1e30;

        // The fraction of the domain that the lookup computes is 0 or 1 once clamped
        bool IsLatticeEnd(float sample, int channel) => Math.Clamp(StableMath.GetFraction(sample, lut.DomainMin[channel], lut.DomainMax[channel]), 0, 1) is 0 or 1;
    }

    private static (CubeLut? Lut, Exception? Exception) ParseCubeLut(Func<CubeLut> parse)
    {
        try
        {
            return (parse(), null);
        }
        catch (Exception exception) when (exception is FormatException or ImageResourceLimitException)
        {
            return (null, exception);
        }
    }

    /// <summary>The eight colors whose samples are the bounds of the domain of the table, opaque.</summary>
    private static byte[] GetCornerBytes(CubeLut lut)
    {
        var bytes = new byte[8 * 4 * sizeof(float)];
        for (var corner = 0; corner < 8; corner++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var value = channel == 3 ? 1f : (float)(((corner >> channel) & 1) != 0 ? lut.DomainMax[channel] : lut.DomainMin[channel]);
                BitConverter.TryWriteBytes(bytes.AsSpan(((corner * 4) + channel) * sizeof(float)), value);
            }
        }

        return bytes;
    }

    private static Image ImportPixelBytes(PixelFormat format, byte[] bytes) => format switch
    {
        PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(bytes, 3, 1),
        PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(bytes, 3, 1),
        PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(bytes, 3, 1),
        PixelFormat.Gray16 => Image.ImportPixelBytes<Gray16>(bytes, 3, 1),
        PixelFormat.Rgba64 => Image.ImportPixelBytes<Rgba64>(bytes, 3, 1),
        PixelFormat.La16 => Image.ImportPixelBytes<La16>(bytes, 3, 1),
        PixelFormat.RgbaFloat => Image.ImportPixelBytes<RgbaFloat>(bytes, 3, 1),
        PixelFormat.RgbaHalf => Image.ImportPixelBytes<RgbaHalf>(bytes, 3, 1),
        PixelFormat.Bgr565 => Image.ImportPixelBytes<Bgr565>(bytes, 3, 1),
        PixelFormat.A8 => Image.ImportPixelBytes<A8>(bytes, 3, 1),
        PixelFormat.Bgra32 => Image.ImportPixelBytes<Bgra32>(bytes, 3, 1),
        PixelFormat.Rgb48 => Image.ImportPixelBytes<Rgb48>(bytes, 3, 1),
        _ => throw new InvalidOperationException("The format is not listed."),
    };

    private static IEnumerable<(string Name, byte[] Data)> GetAuxiliaryImageSeeds() =>
    [
        .. GetEmbeddedSeeds("Seeds/gainmaps/"), .. GetEmbeddedSeeds("Seeds/decoders/avif/"), .. GetEmbeddedSeeds("Seeds/decoders/heic/"), .. GetEmbeddedSeeds("Seeds/decoders/jpeg/"),
        .. GetEmbeddedSeeds("Seeds/decoders/exr/"), .. GetEmbeddedSeeds("Seeds/dng/"), .. GetOpenExrDecoderSeeds(),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetCubeLutSeeds()
    {
        static (string Name, byte[] Data) Text(string name, string text) => (name, FuzzText.Encode(text));

        yield return Text("negative-1d", "TITLE \"Negative\"\nLUT_1D_SIZE 2\n1 1 1\n0 0 0\n");
        yield return Text("negative-3d", "TITLE \"Negative\"\nLUT_3D_SIZE 2\n1 1 1\n0 1 1\n1 0 1\n0 0 1\n1 1 0\n0 1 0\n1 0 0\n0 0 0\n");
        yield return Text("identity-3", "# identity\nLUT_3D_SIZE 3\n" + string.Concat(Enumerable.Range(0, 27).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i % 3 / 2.0:0.0} {i / 3 % 3 / 2.0:0.0} {i / 9 / 2.0:0.0}\n"))));
        yield return Text("domain", "LUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 2 1.5 1.25\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
        yield return Text("input-range", "LUT_1D_INPUT_RANGE 0.2 0.6\nLUT_1D_SIZE 2\n0 0 0\n1 1 1\n");
        yield return Text("3d-input-range", "LUT_3D_INPUT_RANGE -1 1\nLUT_3D_SIZE 2\n2 -0.5 0.25\n2 -0.5 0.25\n2 -0.5 0.25\n2 -0.5 0.25\n2 -0.5 0.25\n2 -0.5 0.25\n2 -0.5 0.25\n2 -0.5 0.25\n");
        yield return Text("huge-domain", "LUT_3D_SIZE 2\nDOMAIN_MIN -1e308 -1e308 -1e308\nDOMAIN_MAX 1e308 1e308 1e308\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
        yield return Text("white-space", "# header\n\n  LUT_1D_SIZE\t2  \r\n# data\n 0 0 0 \n\n+1.0E0 1 .5\n");
        yield return Text("byte-order-mark", char.ConvertFromUtf32(0xFEFF) + "LUT_1D_SIZE 2\n0 0 0\n1 1 1\n");
        yield return Text("1d-4", "LUT_1D_SIZE 4\n0 0 0\n0.1 0.2 0.3\n0.6 0.5 0.4\n1 1 1\n");
        yield return Text("late-title", "LUT_1D_SIZE 2\n0 0 0\nTITLE \"late\"\n");
        yield return Text("too-many-lines", "LUT_1D_SIZE 2\n0 0 0\n1 1 1\n1 1 1\n");
        yield return Text("not-finite", "LUT_1D_SIZE 2\n0 0 1e39\n1 1 1\n");
        yield return Text("both-sizes", "LUT_3D_SIZE 2\nLUT_1D_SIZE 2\n");

        // A size that the text cannot hold (rejected before the table of 192 MiB is allocated), and a table over the limit
        yield return Text("too-short-for-its-size", "LUT_3D_SIZE 256\n0 0 0\n1 1 1\n");
        yield return Text("over-the-limit", "LUT_3D_SIZE 70\n0 0 0\n");
    }
}
