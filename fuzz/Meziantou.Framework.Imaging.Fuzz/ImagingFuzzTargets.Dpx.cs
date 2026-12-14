using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A DPX or Cineon file must only throw the exceptions the library documents for invalid input. An identification and a
/// load must agree (the same size and pixel format, the same rejections, but for the 64-bit components single precision
/// does not hold, which only the pixels reveal), a sequential reader must give the pixels of the load, and the decoded
/// pixels must encode without error to a DPX file of the default depths that the decoder reads back exactly, and that
/// encodes again to the same bytes, with the same linear label and color description for a DPX file. A Cineon file of a
/// depth the encoder writes must encode to a Cineon file of the same pixels and header.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The magic numbers and versions, the codes of the descriptors, bit depths, packings and encodings of the image element
    // structure, and the packing codes of Cineon.
    private static byte[][] DpxTokens =>
    FuzzDictionary.Binary([
        "SDPX", "XPDS", "\x80\x2a\x5f\xd7", "\xd7\x5f\x2a\x80", "V1.0", "V2.0", "V4.5", "\xff\xff\xff\xff", "\0\0\0\0",
        "\x01", "\x02", "\x03", "\x04", "\x06", "\x32", "\x33", "\x34", "\x64", "\x65", "\x66", "\x67",
        "\x08", "\x0a", "\x0c", "\x10", "\x20", "\x40", "\0\x01", "\0\x02", "\x05", "\x85", "\x06",
        "\0\0\x06\x80", "\0\0\x04\0", "\0\0\x08\0", "\0\0\x20\0",
    ]);

    // Small images: a file that declares a large one fails at the limits instead of allocating
    private static readonly ImageConfiguration DpxConfiguration = new()
    {
        Limits = new ImageResourceLimits { MaxEncodedBytes = 4 * 1024 * 1024, MaxFramePixels = 1 << 20, MaxMetadataBytes = 1 << 20 },
    };

    [FuzzTarget("imaging-dpx", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetDpxSeeds))]
    [FuzzDictionary(nameof(DpxTokens))]
    internal static void DpxTarget(ReadOnlySpan<byte> data) => FilmScanTarget(data, ImageFormat.Dpx);

    [FuzzTarget("imaging-cineon")]
    [FuzzSeedSource(nameof(GetCineonSeeds))]
    [FuzzDictionary(nameof(DpxTokens))]
    internal static void CineonTarget(ReadOnlySpan<byte> data) => FilmScanTarget(data, ImageFormat.Cineon);

    private static void FilmScanTarget(ReadOnlySpan<byte> data, ImageFormat format)
    {
        var input = data.ToArray();
        var identified = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = DpxConfiguration, Mode = ImageIdentifyMode.FullScan }));
        Image? image = null;
        var loaded = Catch(() => image = Image.Load(input, new ImageDecodeOptions { Configuration = DpxConfiguration }));
        try
        {
            if (identified.Info is not { } info || info.Format != format)
                return;

            FuzzAssert.True(identified.Exception is null, "The full scan failed: " + identified.Exception?.Message);
            if (image is null)
            {
                FuzzAssert.True(loaded.Exception is UnsupportedImageFeatureException { Feature: "64-bit floating-point components that single precision does not hold" }, "A load fails where a full scan succeeds: " + loaded.Exception?.Message);
                return;
            }

            FuzzAssert.Equal(info.Size, image.Size, "The identified size");
            FuzzAssert.Equal(info.PixelFormat, image.PixelFormat, "The identified pixel format");

            var isFloat = PixelFormats.IsFloatingPoint(image.PixelFormat);
            using (var reader = isFloat
                ? (IDisposable)Image.OpenReader<RgbaFloat>(new MemoryStream(input), new ImageReaderOptions { Configuration = DpxConfiguration })
                : Image.OpenReader<Rgba64>(new MemoryStream(input), new ImageReaderOptions { Configuration = DpxConfiguration }))
            {
                using var frame = reader switch
                {
                    ImageReader<RgbaFloat> floats => (Image?)floats.ReadFrame(),
                    ImageReader<Rgba64> integers => integers.ReadFrame(),
                    _ => null,
                };
                FuzzAssert.True(frame is not null && GetPixels(frame, isFloat).AsSpan().SequenceEqual(GetPixels(image, isFloat)), "The reader gives other pixels than the load");
            }

            // The default depths of the encoder hold every decoded pixel format without loss
            var encoder = new DpxEncoder { MetadataHandling = MetadataHandling.Strip };
            var first = Save(image, encoder);
            using var decoded = Image.Load(first);
            FuzzAssert.Equal(image.Size, decoded.Size, "The size of the encoded image");
            FuzzAssert.True(GetPixels(decoded, isFloat).AsSpan().SequenceEqual(GetPixels(image, isFloat)), "The encoded image decodes to other pixels");
            FuzzAssert.True(first.AsSpan().SequenceEqual(Save(decoded, encoder)), "A decoded image does not encode to the same bytes again");

            // The encoder stores every label the decoder gives
            if (format == ImageFormat.Dpx)
            {
                var labeled = Image.Identify(Save(image, new DpxEncoder())).Metadata;
                FuzzAssert.Equal(image.Metadata.TransferFunction, labeled.TransferFunction, "The transfer function of the encoded image");
                FuzzAssert.True(Equals(image.Metadata.Cicp, labeled.Cicp), "The encoded image has another color description");
            }
            else if (image.Metadata.CineonHeader is { BitsPerSample: 8 or 10 or 16 } header)
            {
                CheckCineonRoundTrip(image, header);
            }
        }
        finally
        {
            image?.Dispose();
        }
    }

    /// <summary>Checks that a decoded Cineon file saved at its own depth keeps its pixels and its header.</summary>
    private static void CheckCineonRoundTrip(Image image, CineonHeader header)
    {
        // A single red, green or blue channel is not gray
        FuzzAssert.True(header.ChannelDesignators is not [>= 1 and <= 6], "A single color channel was decoded as gray");

        // Nothing the decoder gives is metadata the format cannot store
        var encoder = new CineonEncoder { BitDepth = header.BitsPerSample, AllowBitDepthReduction = true };
        var encoded = Save(image, encoder);
        using var decoded = Image.Load(encoded);
        FuzzAssert.True(GetPixels(decoded, isFloat: false).AsSpan().SequenceEqual(GetPixels(image, isFloat: false)), "The Cineon file of a Cineon file has other pixels");
        FuzzAssert.Equal(image.Metadata.Orientation, decoded.Metadata.Orientation, "The orientation of the Cineon file");
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(decoded, encoder)), "A decoded Cineon image does not encode to the same bytes again");

        // The channels are written red, green, blue: a stable sort of both headers by designator compares the same channels
        var written = decoded.Metadata.CineonHeader!;
        FuzzAssert.True(GetChannels(header).SequenceEqual(GetChannels(written)), "The Cineon file has other designators or channel ranges");
        FuzzAssert.True(GetFields(header).SequenceEqual(GetFields(written)), "The Cineon file has another header");

        static IEnumerable<(ushort Designator, float? MinimumData, float? MinimumQuantity, float? MaximumData, float? MaximumQuantity)> GetChannels(CineonHeader header)
            => Enumerable.Range(0, header.ChannelDesignators.Count)
                .Select(c => (header.ChannelDesignators[c], header.MinimumDataValues[c], header.MinimumQuantities[c], header.MaximumDataValues[c], header.MaximumQuantities[c]))
                .OrderBy(channel => channel.Item1);

        static IEnumerable<object?> GetFields(CineonHeader header) =>
        [
            header.BitsPerSample, header.IsNegative, header.Label, header.FileName, header.CreationDate, header.CreationTime,
            header.XOffset, header.YOffset, header.SourceFileName, header.SourceCreationDate, header.SourceCreationTime,
            header.InputDevice, header.InputDeviceModel, header.InputDeviceSerialNumber, header.XDevicePitch, header.YDevicePitch,
            header.Gamma, header.FilmFormat, header.FramePosition, header.FrameRate, header.FrameAttribute, header.SlateInformation,
        ];
    }

    /// <summary>Gets the pixels of an image as 16-bit RGBA samples, or as floats for floating-point images.</summary>
    private static byte[] GetPixels(Image image, bool isFloat)
    {
        if (isFloat)
        {
            using var floats = image.CloneAs<RgbaFloat>();
            return GetBytes(floats);
        }

        using var integers = image.CloneAs<Rgba64>();
        var bytes = new byte[image.Width * image.Height * 8];
        integers.Frames[0].CopyPixelBytesTo(bytes);
        return bytes;
    }

    // The integer depths and packings of the DPX row target whose components are scaled to 16-bit samples, the descriptors
    // without a YCbCr conversion, and the packings and channel orders of the Cineon rows
    private static readonly (int Bits, DpxPacking Packing)[] DpxRowDepths =
    [
        (10, DpxPacking.FilledMethodA), (10, DpxPacking.FilledMethodB), (10, DpxPacking.Packed),
        (12, DpxPacking.FilledMethodA), (12, DpxPacking.FilledMethodB), (12, DpxPacking.Packed), (16, DpxPacking.FilledMethodA),
    ];

    private static readonly DpxDescriptor[] DpxRowDescriptors = [DpxDescriptor.Luma, DpxDescriptor.Alpha, DpxDescriptor.Rgb, DpxDescriptor.Rgba, DpxDescriptor.Abgr];

    private static readonly byte[] CineonRowPackings = [5, 6, 0x85, 0x86, 3, 4, 1, 2];

    private static readonly int[][] CineonRowChannelOrders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

    /// <summary>
    /// The row readers of DPX and Cineon on a line from the fuzzer: a byte of layout (the byte order, the format, the DPX
    /// descriptor or the Cineon channels, packing and channel order), a byte of depth, a byte of width (1 to 64), then the
    /// bytes of the stored line, repeated when the input is shorter. The components of a 10-bit filled DPX line are the
    /// ones of a component-at-a-time reading of its words; every component or sample is at most the largest value of its
    /// depth (the scale tables are indexed by them); and the samples of a row are the stored values scaled by
    /// <c>(v × max' + max / 2) / max</c>, in the layout of the row.
    /// </summary>
    [FuzzTarget("imaging-film-scan-rows")]
    [FuzzSeedSource(nameof(GetFilmScanRowSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FilmScanRowTarget(byte layout, byte depth, byte widthByte, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte % 64);
        var bigEndian = (layout & 0x80) != 0;
        if ((layout & 0x40) != 0)
        {
            CheckCineonRow(data, layout, bits: 1 + (depth % 16), width, bigEndian);
            return;
        }

        var (bits, packing) = FuzzReader.Pick(DpxRowDepths, depth);
        var descriptor = FuzzReader.Pick(DpxRowDescriptors, (byte)(layout & 0x3F));
        var reader = new DpxRowReader(bigEndian, descriptor, bits, packing, width, yCbCr: null);
        var stored = RepeatRowBytes(data, (int)reader.StoredLineLength);
        var components = new uint[reader.ComponentsPerLine];
        reader.ReadComponents(stored, components);
        var max = (1u << bits) - 1;
        if (bits == 10 && packing != DpxPacking.Packed)
        {
            var top = packing == DpxPacking.FilledMethodB ? 20 : 22;
            var bottom = packing == DpxPacking.FilledMethodB ? 0 : 2;
            var single = DpxFormat.IsSingleComponent(descriptor);
            for (var i = 0; i < components.Length; i++)
            {
                var offset = i / 3 * 4;
                var word = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(stored.AsSpan(offset)) : BinaryPrimitives.ReadUInt32LittleEndian(stored.AsSpan(offset));
                var shift = single ? bottom + (10 * (i % 3)) : top - (10 * (i % 3));
                FuzzAssert.Equal((word >> shift) & 0x3FF, components[i], "A 10-bit filled component");
            }
        }

        foreach (var component in components)
        {
            FuzzAssert.True(component <= max, "A component exceeds the largest value of its depth");
        }

        var channels = descriptor == DpxDescriptor.Luma ? 1 : 4;
        var row = new byte[width * channels * 2];
        reader.ReadRow(stored, row, new uint[components.Length]);
        for (var x = 0; x < width; x++)
        {
            for (var c = 0; c < channels; c++)
            {
                uint expected = descriptor switch
                {
                    DpxDescriptor.Luma => DpxRowReader.Scale(components[x], max),
                    DpxDescriptor.Alpha => c == 3 ? DpxRowReader.Scale(components[x], max) : 0u,
                    DpxDescriptor.Rgb => c == 3 ? ushort.MaxValue : DpxRowReader.Scale(components[(x * 3) + c], max),
                    DpxDescriptor.Rgba => DpxRowReader.Scale(components[(x * 4) + c], max),
                    _ => DpxRowReader.Scale(components[(x * 4) + 3 - c], max),
                };

                FuzzAssert.Equal(expected, (uint)BitConverter.ToUInt16(row, ((x * channels) + c) * 2), "A scaled DPX sample");
            }
        }
    }

    /// <summary>Checks a Cineon row of one channel (even layouts) or three (odd ones).</summary>
    private static void CheckCineonRow(ReadOnlySpan<byte> data, byte layout, int bits, int width, bool bigEndian)
    {
        var channels = (layout & 1) == 0 ? 1 : 3;
        var packing = FuzzReader.Pick(CineonRowPackings, (byte)(layout >> 1));
        if (!CineonRowReader.IsSupported(packing, bits))
            return;

        int[] channelOrder = channels == 1 ? [0] : FuzzReader.Pick(CineonRowChannelOrders, (byte)(layout >> 4));
        var reader = new CineonRowReader(bigEndian, channels, bits, width, packing, CineonRowReader.HasPixelCells(channels, bits, packing), channelOrder);
        var stored = RepeatRowBytes(data, (int)reader.StoredLineLength);
        var samples = new uint[reader.SamplesPerLine];
        reader.ReadSamples(stored, samples);
        var max = (1u << bits) - 1;
        foreach (var sample in samples)
        {
            FuzzAssert.True(sample <= max, "A sample exceeds the largest value of its depth");
        }

        var outputMax = bits <= 8 ? 255UL : 65535UL;
        var sampleBytes = bits <= 8 ? 1 : 2;
        var pixelSamples = channels == 1 ? 1 : bits <= 8 ? 3 : 4;
        var row = new byte[width * pixelSamples * sampleBytes];
        reader.ReadRow(stored, row, new uint[samples.Length]);
        for (var x = 0; x < width; x++)
        {
            for (var c = 0; c < pixelSamples; c++)
            {
                var sample = channels == 1 ? samples[x] : samples[(x * 3) + channelOrder[c % 3]];
                var expected = c == 3 ? 65535u : (uint)(((sample * outputMax) + (max / 2)) / max);
                var index = (x * pixelSamples) + c;
                var actual = sampleBytes == 1 ? row[index] : BitConverter.ToUInt16(row, index * 2);
                FuzzAssert.Equal(expected, (uint)actual, "A scaled Cineon sample");
            }
        }
    }

    private static byte[] RepeatRowBytes(ReadOnlySpan<byte> data, int length)
    {
        var bytes = new byte[length];
        if (!data.IsEmpty)
        {
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = data[i % data.Length];
            }
        }

        return bytes;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFilmScanRowSeeds()
    {
        // Every DPX depth and descriptor in both byte orders, and every Cineon packing for one and three channels, on widths
        // that leave the last 10-bit word full or with one or two components
        byte[] line = [.. Enumerable.Range(0, 97).Select(i => (byte)((i * 73) + 19))];
        for (var d = 0; d < DpxRowDepths.Length; d++)
        {
            for (var descriptor = 0; descriptor < DpxRowDescriptors.Length; descriptor++)
            {
                var layout = (byte)(descriptor | (d % 2 == 0 ? 0x80 : 0));
                yield return (string.Create(CultureInfo.InvariantCulture, $"dpx-{DpxRowDepths[d].Bits}-{DpxRowDepths[d].Packing}-{DpxRowDescriptors[descriptor]}"), [layout, (byte)d, (byte)(4 + descriptor), .. line]);
            }
        }

        foreach (var bits in new[] { 1, 4, 8, 10, 12, 16 })
        {
            for (var packing = 0; packing < CineonRowPackings.Length; packing++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"cineon-{bits}-{CineonRowPackings[packing]}-gray"), [(byte)(0x40 | (packing << 1)), (byte)(bits - 1), 6, .. line]);
                yield return (string.Create(CultureInfo.InvariantCulture, $"cineon-{bits}-{CineonRowPackings[packing]}-rgb"), [(byte)(0xC1 | (packing << 1) | ((bits % 6) << 4)), (byte)(bits - 1), 5, .. line]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDpxSeeds() => GetEmbeddedSeeds("Seeds/dpx/");

    private static IEnumerable<(string Name, byte[] Data)> GetCineonSeeds()
    {
        foreach (var seed in GetEmbeddedSeeds("Seeds/cineon/"))
        {
            yield return seed;
        }

        // Pixels in the cells of the packing: four 8-bit pixels in 32-bit cells, two 16-bit ones in two cells each
        yield return ("cells-8", CreateCineonCells(bits: 8, width: 4, dataLength: 16));
        yield return ("cells-16", CreateCineonCells(bits: 16, width: 2, dataLength: 16));

        // A user-defined section after the generic one, undefined ranges, and a text that starts with 0xFF
        using var image = new Image<Rgb24>(3, 1, new Rgb24(1, 2, 3));
        image.Metadata.CineonHeader = new CineonHeader { Label = "\u00FFlabel", FilmFormat = "ACADEMY", MinimumDataValues = [null, 1, 2], MaximumQuantities = [null, 1.5f, 2], BitsPerSample = 10 };
        var data = Save(image, new CineonEncoder());
        yield return ("undefined-ranges", data);
        var user = (byte[])data.Clone();
        (user[14], user[18]) = (0, 4);
        yield return ("user-section", user);

        // One channel: gray, then the red printing density, which is rejected
        using var gray = new Image<Gray8>(2, 1, new Gray8(10));
        var grayData = Save(gray, new CineonEncoder());
        yield return ("one-channel", grayData);
        var red = (byte[])grayData.Clone();
        red[197] = 1;
        yield return ("one-red-channel", red);
    }

    /// <summary>Creates a big-endian file of one line of three channels with packing 5, from the stream of samples the encoder writes.</summary>
    private static byte[] CreateCineonCells(int bits, int width, int dataLength)
    {
        using var image = new Image<Rgb24>(width, 1, new Rgb24(10, 20, 30));
        var data = new byte[2048 + dataLength];
        Save(image, new CineonEncoder { BitDepth = bits }).AsSpan(0, 2048).CopyTo(data);
        data[681] = 5;
        data.AsSpan(684, 4).Clear();
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)data.Length);
        for (var i = 2048; i < data.Length; i++)
        {
            data[i] = (byte)i;
        }

        return data;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEmbeddedSeeds(string prefix)
    {
        var assembly = typeof(ImagingFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            yield return (Path.GetFileNameWithoutExtension(name[prefix.Length..]), buffer.ToArray());
        }
    }
}
