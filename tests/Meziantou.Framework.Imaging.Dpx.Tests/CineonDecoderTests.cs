using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Dpx;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Kodak Cineon decoding of files assembled by <see cref="CineonFileBuilder"/> (Image File Format Proposal for Digital
/// Pictures, draft 4.5): the cells of every packing in both byte orders, the channel designators, the header fields, the
/// orientation and the errors. The expected samples are the code values scaled by <c>(v × max' + max / 2) / max</c>.
/// </summary>
public sealed class CineonDecoderTests
{
    [Theory]
    [InlineData((byte)5, true)]
    [InlineData((byte)5, false)]
    [InlineData((byte)6, true)]
    [InlineData((byte)0x85, false)]
    public void TenBitRgbSamplesAreScaledToSixteenBits(byte packing, bool bigEndian)
    {
        uint[] samples = [0, 1023, 1, 1022, 511, 3, 95, 685, 512, 7, 8, 9];
        var data = new CineonFileBuilder { Width = 2, Height = 2, BitsPerSample = 10, Packing = packing, BigEndian = bigEndian, Samples = samples }.Build();
        using var image = Image.Load(data);
        Assert.Equal(PixelFormat.Rgb48, image.PixelFormat);
        using var pixels = image.CloneAs<Rgba64>();
        for (var i = 0; i < 4; i++)
        {
            var pixel = pixels.Frames[0][i % 2, i / 2];
            Assert.Equal(new Rgba64(Scale(samples[i * 3], 10), Scale(samples[(i * 3) + 1], 10), Scale(samples[(i * 3) + 2], 10), 65535), pixel);
        }

        Assert.Equal(ImageFormat.Cineon, Image.DetectFormat(data));
        Assert.Equal(bigEndian, image.Metadata.CineonHeader!.IsBigEndian);
        Assert.Equal(packing, image.Metadata.CineonHeader.Packing);
    }

    [Fact]
    public void TheCommonLayoutIsOnePixelPerLeftJustifiedWord()
    {
        // R, G, B from the most significant bit of a big-endian 32-bit word, two padding bits at the bottom
        var data = new CineonFileBuilder { Width = 1, Height = 1, BitsPerSample = 10, RawData = new byte[] { 0x00, 0x40, 0x10, 0x0C } }.Build();
        using var image = Image.Load<Rgba64>(data);
        Assert.Equal(new Rgba64(Scale(1, 10), Scale(1, 10), Scale(3, 10), 65535), image.Frames[0][0, 0]);
    }

    [Fact]
    public void GrayImagesShareTheirCells()
    {
        // One channel: three 10-bit samples per left-justified 32-bit cell, the line ends on a cell
        uint[] samples = [100, 200, 300, 400, 500];
        var data = new CineonFileBuilder { Width = 5, Height = 1, BitsPerSample = 10, Designators = [0], Samples = samples }.Build();
        Assert.HasCount(2048 + 8, data);
        using var image = Image.Load(data);
        Assert.Equal(PixelFormat.Gray16, image.PixelFormat);
        var frame = image.CloneAs<Gray16>().Frames[0];
        Assert.Equal(samples.Select(sample => Scale(sample, 10)).ToArray(), Enumerable.Range(0, 5).Select(x => frame[x, 0].Value).ToArray());
    }

    [Fact]
    public void EightBitSamplesAreAStreamWhoseLinesEndOnACell()
    {
        uint[] samples = [.. Enumerable.Range(0, 30).Select(i => (uint)(i * 8))];
        var data = new CineonFileBuilder { Width = 5, Height = 2, BitsPerSample = 8, Samples = samples }.Build();
        Assert.HasCount(2048 + 32, data);
        using var image = Image.Load<Rgb24>(data);
        Assert.Equal(new Rgb24(120, 128, 136), image.Frames[0][0, 1]);
    }

    [Fact]
    public void ChannelsArePlacedByTheirDesignators()
    {
        var data = new CineonFileBuilder { Width = 1, Height = 1, BitsPerSample = 8, Designators = [3, 2, 1], Samples = [10, 20, 30] }.Build();
        using var image = Image.Load<Rgb24>(data);
        Assert.Equal(new Rgb24(30, 20, 10), image.Frames[0][0, 0]);
        Assert.Equal([3, 2, 1], image.Metadata.CineonHeader!.ChannelDesignators.Select(value => (int)value).ToArray());

    }

    [Theory]
    [InlineData(new ushort[] { 2, 3, 1 }, 30, 10, 20)]
    [InlineData(new ushort[] { 6, 4, 5 }, 20, 30, 10)]
    [InlineData(new ushort[] { 0, 0, 0 }, 10, 20, 30)] // Written by ImageMagick
    [InlineData(new ushort[] { 0, 1, 2 }, 10, 20, 30)] // Written by Blender
    [InlineData(new ushort[] { 0x101, 0x102, 0x103 }, 10, 20, 30)] // Vendor-specific metric
    [InlineData(new ushort[] { 0x103, 0x102, 0x101 }, 10, 20, 30)]
    [InlineData(new ushort[] { 7, 8, 9 }, 10, 20, 30)] // Reserved
    [InlineData(new ushort[] { 0xFFFF, 0xFFFF, 0xFFFF }, 10, 20, 30)] // Undefined
    [InlineData(new ushort[] { 1, 5, 3 }, 10, 20, 30)]
    public void DesignatorsThatDoNotContradictRgbAreRead(ushort[] designators, byte r, byte g, byte b)
    {
        var data = new CineonFileBuilder { Width = 1, Height = 1, BitsPerSample = 8, Designators = designators, Samples = [10, 20, 30] }.Build();
        using var image = Image.Load<Rgb24>(data);
        Assert.Equal(new Rgb24(r, g, b), image.Frames[0][0, 0]);
        Assert.Equal(designators, image.Metadata.CineonHeader!.ChannelDesignators);
    }

    [Theory]
    [InlineData((ushort)0)]
    [InlineData((ushort)7)]
    [InlineData((ushort)0x105)]
    [InlineData((ushort)0xFFFF)]
    public void ASingleChannelIsGrayUnlessItIsAColor(ushort designator)
    {
        // As ImageMagick, OpenImageIO and GraphicsMagick read it, and as a DPX element of one component
        var data = new CineonFileBuilder { Width = 1, Height = 1, BitsPerSample = 8, Designators = [designator], Samples = [10] }.Build();
        using var image = Image.Load<Gray8>(data);
        Assert.Equal(10, image.Frames[0][0, 0].Value);
        Assert.Equal([designator], image.Metadata.CineonHeader!.ChannelDesignators);
    }

    [Theory]
    [InlineData((ushort)1)]
    [InlineData((ushort)2)]
    [InlineData((ushort)3)]
    [InlineData((ushort)4)]
    [InlineData((ushort)5)]
    [InlineData((ushort)6)]
    public void ASingleColorChannelIsRejected(ushort designator)
    {
        var data = new CineonFileBuilder { Width = 1, Height = 1, BitsPerSample = 8, Designators = [designator], Samples = [10] }.Build();
        Assert.Equal("Channel designators", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data).Dispose()).Feature);
        Assert.Equal("Channel designators", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data)).Feature);
    }

    [Theory]
    [InlineData(8, 5, true, "0B162100 2C374200 4D586300")] // R G B in the most significant bits of a longword
    [InlineData(8, 6, true, "000B1621 002C3742 004D5863")] // Right-justified
    [InlineData(8, 5, false, "0021160B 0042372C 0063584D")] // Little-endian longwords
    [InlineData(8, 6, false, "21160B00 42372C00 63584D00")]
    [InlineData(8, 3, true, "0B162100 2C374200 4D586300")] // R G in a word, B alone in the next one
    [InlineData(8, 4, true, "0B160021 2C370042 4D580063")]
    [InlineData(8, 3, false, "160B0021 372C0042 584D0063")]
    [InlineData(16, 5, true, "000B001600210000 002C003700420000 004D005800630000")] // R G in a longword, B alone in the next one
    [InlineData(16, 6, true, "000B001600000021 002C003700000042 004D005800000063")]
    [InlineData(16, 5, false, "16000B0000002100 37002C0000004200 58004D0000006300")]
    public void PixelsInTheCellsOfThePackingAreRead(int bits, byte packing, bool bigEndian, string line)
    {
        // Draft 4.5, note 1: at most one pixel per cell, so the next pixel starts a new cell
        // The fourth pixel is black: lines of three 8-bit pixels would have the size of a stream, which is read as one
        byte[] bytes = [.. Convert.FromHexString(line.Replace(" ", "", StringComparison.Ordinal)), .. new byte[bits / 2]];
        foreach (var padding in new[] { 0, 3 })
        {
            byte[] lines = [.. bytes, .. new byte[padding], .. bytes];
            foreach (var data in new byte[][] { lines, [.. lines, .. new byte[padding]] })
            {
                var file = new CineonFileBuilder { Width = 4, Height = 2, BitsPerSample = bits, Packing = packing, BigEndian = bigEndian, RawData = data, EndOfLinePadding = (uint)padding }.Build();
                using var image = Image.Load(file);
                using var pixels = image.CloneAs<Rgb48>();
                var frame = pixels.Frames[0];
                var scale = bits == 8 ? 257 : 1;
                for (var y = 0; y < 2; y++)
                {
                    Assert.Equal(new Rgb48((ushort)(11 * scale), (ushort)(22 * scale), (ushort)(33 * scale)), frame[0, y]);
                    Assert.Equal(new Rgb48((ushort)(44 * scale), (ushort)(55 * scale), (ushort)(66 * scale)), frame[1, y]);
                    Assert.Equal(new Rgb48((ushort)(77 * scale), (ushort)(88 * scale), (ushort)(99 * scale)), frame[2, y]);
                    Assert.Equal(new Rgb48(0, 0, 0), frame[3, y]);
                }
            }
        }
    }

    [Theory]
    [InlineData(8, 5, true, "0B16212C37420000", null)]
    [InlineData(8, 5, false, "0B16212C37420000", null)]
    [InlineData(8, 0x85, true, "0B16212C37420000", null)]
    [InlineData(8, 0, true, "0B16212C3742", null)]
    [InlineData(8, 5, true, "0B16212C37420000", uint.MaxValue)] // The total size is undefined
    [InlineData(8, 5, true, "0B16212C37420000", 0u)]
    [InlineData(8, 5, true, "0B16212C37420000", 2048u + 5000u)]
    [InlineData(16, 5, true, "000B00160021002C00370042", null)]
    [InlineData(16, 5, false, "0B00160021002C0037004200", null)]
    public void StreamsOfSamplesAreRead(int bits, byte packing, bool bigEndian, string line, uint? totalSize)
    {
        // What ImageMagick, Blender and the versions of the library that write packing 5 store, and OpenImageIO reads
        var bytes = Convert.FromHexString(line);
        var builder = new CineonFileBuilder { Width = 2, Height = 2, BitsPerSample = bits, Packing = packing, BigEndian = bigEndian, RawData = (byte[])[.. bytes, .. bytes] };
        if (totalSize is { } value)
        {
            builder.Words[20] = value;
        }

        using var image = Image.Load(builder.Build());
        using var pixels = image.CloneAs<Rgb48>();
        var frame = pixels.Frames[0];
        var scale = bits == 8 ? 257 : 1;
        for (var y = 0; y < 2; y++)
        {
            Assert.Equal(new Rgb48((ushort)(11 * scale), (ushort)(22 * scale), (ushort)(33 * scale)), frame[0, y]);
            Assert.Equal(new Rgb48((ushort)(44 * scale), (ushort)(55 * scale), (ushort)(66 * scale)), frame[1, y]);
        }
    }

    [Theory]
    [InlineData(2048u + (4 * 2 * 2))]
    [InlineData(8192u + (4 * 2 * 2))]
    public void FilesOfImageMagickAreStreamsWhateverTheirTotalSize(uint totalSize)
    {
        // Its total size is four bytes per pixel and the header (8,192 bytes in the older versions): the size of the cells of
        // 8-bit pixels. Its designators are black and white
        var builder = new CineonFileBuilder { Width = 2, Height = 2, BitsPerSample = 8, Designators = [0, 0, 0], RawData = Convert.FromHexString("0B16212C374200000B16212C37420000") };
        builder.Words[20] = totalSize;
        using var image = Image.Load<Rgb24>(builder.Build());
        Assert.Equal(new Rgb24(44, 55, 66), image.Frames[0][1, 0]);
        Assert.Equal(new Rgb24(11, 22, 33), image.Frames[0][0, 1]);
    }

    [Theory]
    [InlineData(1024u, 1024u, 0u, 2048, true)]
    [InlineData(1024u, 2048u, 0u, 4096, true)]
    [InlineData(0u, 1024u, 0u, 2048, true)]
    [InlineData(uint.MaxValue, 1024u, uint.MaxValue, 2048, true)]
    [InlineData(1024u, 1024u, 1024u, 3072, true)]
    [InlineData(1024u, 0u, 1024u, 2048, false)] // The user-defined section follows the generic one
    [InlineData(1024u, 0u, 3072u, 4096, false)]
    [InlineData(1024u, uint.MaxValue, 1024u, 2048, false)]
    [InlineData(1024u, 1000u, 24u, 2048, false)] // Truncated
    [InlineData(2048u, 1024u, 0u, 4096, false)] // After another generic section
    [InlineData(512u, 1024u, 512u, 2048, false)]
    public void TheMotionPictureSectionIsReadWhenTheHeaderDeclaresIt(uint genericLength, uint industryLength, uint userLength, int dataOffset, bool hasFilm)
    {
        var builder = new CineonFileBuilder { Width = 1, Height = 1, Samples = [1023, 0, 1023], DataOffset = dataOffset };
        builder.Text[(1036, 32)] = "USER-DATA";
        builder.Words[1068] = 1001;
        builder.Words[8] = genericLength;
        builder.Words[12] = industryLength;
        builder.Words[16] = userLength;
        using var image = Image.Load<Rgba32>(builder.Build());
        Assert.Equal(new Rgba32(255, 0, 255, 255), image.Frames[0][0, 0]);
        Assert.Equal(hasFilm ? "USER-DATA" : null, image.Metadata.CineonHeader!.FilmFormat);
        Assert.Equal(hasFilm ? 1001u : null, image.Metadata.CineonHeader.FramePosition);

        // The bytes of the user-defined section do not become the motion-picture section of another file
        using var stream = new MemoryStream();
        image.Save(stream, new Formats.CineonEncoder());
        Assert.Equal(hasFilm ? "USER-DATA" : null, Image.Identify(stream.ToArray()).Metadata.CineonHeader!.FilmFormat);
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(1500)]
    public void AMotionPictureSectionThatDoesNotFitBeforeTheImageIsNotRead(int dataOffset)
    {
        var builder = new CineonFileBuilder { Width = 1, Height = 1, Samples = [1023, 0, 1023], DataOffset = dataOffset };
        builder.Words[12] = 1024;
        using var image = Image.Load<Rgba32>(builder.Build());
        Assert.Equal(new Rgba32(255, 0, 255, 255), image.Frames[0][0, 0]);
        Assert.Null(image.Metadata.CineonHeader!.FilmFormat);
    }

    [Theory]
    [InlineData(0, ExifOrientation.TopLeft)]
    [InlineData(1, ExifOrientation.BottomLeft)]
    [InlineData(2, ExifOrientation.TopRight)]
    [InlineData(3, ExifOrientation.BottomRight)]
    [InlineData(4, ExifOrientation.LeftTop)]
    [InlineData(5, ExifOrientation.RightTop)]
    [InlineData(6, ExifOrientation.LeftBottom)]
    [InlineData(7, ExifOrientation.RightBottom)]
    public void OrientationIsReportedNotApplied(byte code, ExifOrientation expected)
    {
        var data = new CineonFileBuilder { Width = 2, Height = 1, BitsPerSample = 8, Designators = [0], Orientation = code, Samples = [10, 20] }.Build();
        using var image = Image.Load<Gray8>(data);
        Assert.Equal(expected, image.Metadata.Orientation);
        Assert.Equal(10, image.Frames[0][0, 0].Value);
    }

    [Fact]
    public void HeaderFieldsAreReported()
    {
        var builder = new CineonFileBuilder { Width = 1, Height = 1, BitsPerSample = 10, Samples = [1, 2, 3], Sense = 1 };
        builder.Text[(32, 100)] = "frame.cin";
        builder.Text[(1036, 32)] = "ACADEMY";
        builder.ByteFields[1024] = 12;
        builder.ByteFields[1025] = 34;
        builder.ByteFields[1026] = 5;
        builder.Words[1028] = 678901;
        builder.Words[1032] = 2345;
        builder.Words[1068] = 1001;
        var header = Image.Identify(builder.Build()).Metadata.CineonHeader!;
        Assert.Equal("V4.5", header.Version);
        Assert.Equal("frame.cin", header.FileName);
        Assert.Equal("ACADEMY", header.FilmFormat);
        Assert.Equal("1234056789012345", header.FilmEdgeCode);
        Assert.Equal(1001u, header.FramePosition);
        Assert.True(header.IsNegative);
        Assert.Equal(10, header.BitsPerSample);
        Assert.Equal(2.048f, header.MaximumQuantities[0]);
        Assert.Equal([0.3127f, 0.329f, 0.64f, 0.33f, 0.3f, 0.6f, 0.15f, 0.06f], header.Chromaticities!.ToArray());
        Assert.Null(header.Gamma);
    }

    [Fact]
    public void TextsOfOnlyUndefinedBytesAreUndefined()
    {
        var builder = new CineonFileBuilder { Width = 1, Height = 1, Samples = [1, 2, 3] };
        builder.Text[(844, 64)] = new string('\u00FF', 64);
        builder.Text[(908, 32)] = "\u00FF";
        builder.Text[(940, 32)] = "\u00FF1";
        builder.Text[(1036, 32)] = new string('\u00FF', 32);
        var header = Image.Identify(builder.Build()).Metadata.CineonHeader!;
        Assert.Null(header.Label);
        Assert.Null(header.InputDevice);
        Assert.Null(header.InputDeviceModel);
        Assert.Equal("\u00FF1", header.InputDeviceSerialNumber);
        Assert.Null(header.FilmFormat);
    }

    public static TheoryData<string, Type, string?> Rejections() => new()
    {
        { "two-channels", typeof(UnsupportedImageFeatureException), "Images of 2 channels" },
        { "black-and-white-channel", typeof(UnsupportedImageFeatureException), "Channel designators" },
        { "two-red-channels", typeof(UnsupportedImageFeatureException), "Channel designators" },
        { "incomplete-set", typeof(UnsupportedImageFeatureException), "Channel designators" },
        { "line-interleave", typeof(UnsupportedImageFeatureException), "Data interleave 1" },
        { "signed", typeof(UnsupportedImageFeatureException), "Signed samples" },
        { "sizes", typeof(UnsupportedImageFeatureException), "Channels of different sizes or depths" },
        { "depths", typeof(UnsupportedImageFeatureException), "Channels of different sizes or depths" },
        { "bit-fields", typeof(UnsupportedImageFeatureException), "Packing 0" },
        { "no-channel", typeof(InvalidImageContentException), null },
        { "orientation-8", typeof(InvalidImageContentException), null },
        { "small-cells", typeof(InvalidImageContentException), null },
        { "data-offset", typeof(InvalidImageContentException), null },
    };

    [Theory]
    [MemberData(nameof(Rejections))]
    public void InvalidAndUnsupportedFilesAreRejectedByTheHeader(string name, Type exception, string? feature)
    {
        var builder = new CineonFileBuilder { Width = 2, Height = 1, BitsPerSample = 10, Samples = [1, 2, 3, 4, 5, 6] };
        Action<CineonFileBuilder> edit = name switch
        {
            "two-channels" => b => (b.Designators, b.Samples) = ([0, 0], [1, 2, 3, 4]),
            "black-and-white-channel" => b => b.Designators = [1, 2, 0],
            "two-red-channels" => b => b.Designators = [1, 1, 2],
            "incomplete-set" => b => b.Designators = [2, 1, 6],
            "line-interleave" => b => b.Interleave = 1,
            "signed" => b => b.Sign = 1,
            "sizes" => b => b.OtherChannelWidth = 3,
            "depths" => b => b.OtherChannelBits = 12,
            "bit-fields" => b => (b.Packing, b.RawData) = (0, new byte[8]),
            "no-channel" => b => b.ChannelCount = 0,
            "orientation-8" => b => b.Orientation = 8,
            "small-cells" => b => (b.Packing, b.RawData) = (1, new byte[8]),
            _ => b => b.Words[4] = 1000,
        };
        edit(builder);
        var data = builder.Build();
        var error = Record(() => Image.Load(data).Dispose());
        Assert.Equal(exception, error?.GetType());
        Assert.Equal(exception, Record(() => Image.Identify(data))?.GetType());
        if (feature is not null)
        {
            Assert.Equal(feature, ((UnsupportedImageFeatureException)error!).Feature);
        }

        Assert.Equal(ImageFormat.Cineon, error switch { InvalidImageContentException invalid => invalid.Format, UnsupportedImageFeatureException unsupported => unsupported.Format, _ => ImageFormat.Unknown });
    }

    [Fact]
    public void CineonFilesAreSavedByTheirExtension()
    {
        Assert.IsType<Formats.CineonEncoder>(Formats.ImageEncoder.Create(ImageFormat.Cineon));
        Assert.IsType<Formats.CineonEncoder>(Formats.ImageEncoder.FromFileExtension(".cin"));
        using var image = new Image<Rgb24>(1, 1, new Rgb24(1, 2, 3));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cin");
        try
        {
            image.Save(path);
            using var decoded = Image.Load<Rgb24>(path);
            Assert.Equal(ImageFormat.Cineon, decoded.Metadata.SourceFormat);
            Assert.Equal(new Rgb24(1, 2, 3), decoded.Frames[0][0, 0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void EightBitScaleTableAgreesWithTheFormula(int bits)
    {
        var max = (1u << bits) - 1;
        var table = SampleScaleTables.GetTo8Bit(bits);
        Assert.HasCount((int)max + 1, table);
        for (var value = 0u; value <= max; value++)
        {
            Assert.Equal((ushort)(((value * 255UL) + (max / 2)) / max), table[value]);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    [InlineData(9, true)]
    [InlineData(10, false)]
    [InlineData(10, true)]
    [InlineData(12, false)]
    [InlineData(15, true)]
    [InlineData(16, false)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SamplesOfARowAreScaledWithTheFormula(int bits, bool bigEndian)
    {
        var random = new Random(bits);
        var max = (1u << bits) - 1;
        var outputMax = bits <= 8 ? 255u : 65535u;
        int[] channelOrder = [2, 0, 1];
        foreach (var channels in new[] { 1, 3 })
        {
            foreach (var width in new[] { 1, 2, 3, 7, 64 })
            {
                var reader = new CineonRowReader(bigEndian, channels, bits, width, packing: 5, usesPixelCells: false, channelOrder);
                var stored = new byte[reader.StoredLineLength];
                random.NextBytes(stored);
                var samples = new uint[reader.SamplesPerLine];
                reader.ReadSamples(stored, samples);
                var sampleBytes = bits <= 8 ? 1 : 2;
                var pixelSamples = channels == 1 ? 1 : bits <= 8 ? 3 : 4;
                var row = new byte[width * pixelSamples * sampleBytes];
                reader.ReadRow(stored, row, new uint[reader.SamplesPerLine]);

                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < pixelSamples; c++)
                    {
                        var sample = channels == 1 ? samples[x] : samples[(x * 3) + channelOrder[c % 3]];
                        var expected = c == 3 ? 65535u : (uint)(((sample * (ulong)outputMax) + (max / 2)) / max);
                        var index = (x * pixelSamples) + c;
                        var actual = sampleBytes == 1 ? row[index] : BitConverter.ToUInt16(row, index * 2);
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    private static ushort Scale(uint value, int bits)
    {
        var max = (1UL << bits) - 1;
        return (ushort)(((value * 65535UL) + (max / 2)) / max);
    }

    private static Exception? Record(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}
