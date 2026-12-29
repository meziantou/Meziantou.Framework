using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>EXIF orientation import, authoritative rewrite, dimension reconciliation and thumbnail removal.</summary>
public sealed class ExifTiffTests
{
    [Fact]
    public void MinimalBlockContainsOnlyTheOrientation()
    {
        foreach (var orientation in Enum.GetValues<ExifOrientation>())
        {
            var data = ExifTiff.CreateMinimal(orientation);
            Assert.HasCount(26, data);
            Assert.True(ExifTiff.IsValid(data));
            Assert.Equal(orientation, ExifTiff.ReadOrientation(data));
            Assert.False(ExifTiff.HasThumbnail(data));
            Assert.Equal((null, null), ExifTiff.ReadPixelDimensions(data));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OrientationIsReadInBothByteOrders(bool bigEndian)
    {
        var data = new TiffBuilder(bigEndian).Ifd0(TiffBuilder.Short(0x0112, 6)).Build();
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(data));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(65535)]
    public void InvalidOrientationValuesAreIgnored(int value)
    {
        // Decoders keep TopLeft: an out-of-range tag is not guessed into a valid orientation
        var data = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, (ushort)value)).Build();
        Assert.True(ExifTiff.IsValid(data));
        Assert.Null(ExifTiff.ReadOrientation(data));
    }

    [Fact]
    public void MissingOrientationIsUnknown()
    {
        var data = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Ascii(0x0131, "software")).Build();
        Assert.Null(ExifTiff.ReadOrientation(data));
    }

    [Fact]
    public void MalformedDataIsRejected()
    {
        var valid = ExifTiff.CreateMinimal(ExifOrientation.TopLeft);
        byte[] prefixed = [.. "Exif\0\0"u8, .. valid];
        Assert.False(ExifTiff.IsValid(prefixed)); // container prefixes are not part of EXIF data
        Assert.False(ExifTiff.IsValid([]));
        Assert.False(ExifTiff.IsValid("II*\0"u8));
        Assert.False(ExifTiff.IsValid(valid.AsSpan(0, 20))); // truncated IFD

        var badOffset = valid.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(badOffset.AsSpan(4), 1000);
        Assert.False(ExifTiff.IsValid(badOffset));

        var outOfBoundsValue = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Ascii(0x0131, "a long software name")).Build();
        BinaryPrimitives.WriteUInt32LittleEndian(outOfBoundsValue.AsSpan(8 + 2 + 8), 5000);
        Assert.False(ExifTiff.IsValid(outOfBoundsValue));

        var cycle = valid.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(cycle.AsSpan(22), 8); // IFD0 links to itself
        Assert.False(ExifTiff.IsValid(cycle));

        Assert.Null(ExifTiff.ReadOrientation(prefixed));
        var exception = Assert.Throws<InvalidImageContentException>(() => ExifTiff.Rewrite(prefixed, ExifOrientation.TopLeft, null, removeThumbnail: false, ImageFormat.Jpeg));
        Assert.Equal(ImageFormat.Jpeg, exception.Format);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RewriteReplacesTheOrientationInPlace(bool bigEndian)
    {
        var source = new TiffBuilder(bigEndian).Ifd0(TiffBuilder.Short(0x0112, 1), TiffBuilder.Ascii(0x0131, "camera firmware")).Build();
        var copy = source.ToArray();
        var result = ExifTiff.Rewrite(source, ExifOrientation.LeftBottom, null, removeThumbnail: false);
        Assert.Equal(copy, source); // the input is never modified
        Assert.HasCount(source.Length, result);
        Assert.Equal(ExifOrientation.LeftBottom, ExifTiff.ReadOrientation(result));
        Assert.Contains("camera firmware", Encoding.ASCII.GetString(result), StringComparison.Ordinal);
    }

    [Fact]
    public void RewriteNormalizesANonShortOrientationEntry()
    {
        var source = new TiffBuilder(bigEndian: true).Ifd0(TiffBuilder.Long(0x0112, 3)).Build();
        var result = ExifTiff.Rewrite(source, ExifOrientation.TopRight, null, removeThumbnail: false);
        Assert.Equal(ExifOrientation.TopRight, ExifTiff.ReadOrientation(result));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RewriteAddsAMissingOrientationWithoutBreakingOffsets(bool bigEndian)
    {
        var source = new TiffBuilder(bigEndian)
            .Ifd0(TiffBuilder.Ascii(0x010F, "maker name"), TiffBuilder.Ascii(0x0131, "software name"))
            .ExifIfd(TiffBuilder.Short(0xA002, 3), TiffBuilder.Short(0xA003, 2))
            .Build();
        var result = ExifTiff.Rewrite(source, ExifOrientation.BottomRight, new Size(3, 2), removeThumbnail: false);
        Assert.True(ExifTiff.IsValid(result));
        Assert.Equal(ExifOrientation.BottomRight, ExifTiff.ReadOrientation(result));
        Assert.Equal((3u, 2u), ExifTiff.ReadPixelDimensions(result));

        // Out-of-line values and the Exif IFD pointer of the rebuilt IFD0 still point to the original data
        var text = Encoding.ASCII.GetString(result);
        Assert.Contains("maker name", text, StringComparison.Ordinal);
        Assert.Contains("software name", text, StringComparison.Ordinal);
        Assert.Equal(source.AsSpan(8).ToArray(), result.AsSpan(8, source.Length - 8).ToArray()); // only the header offset changes
        Assert.Equal(0, ReadIfd0Offset(result, bigEndian) % 2); // word-aligned
    }

    [Fact]
    public void RewriteWithoutOrientationKeepsTheStoredTag()
    {
        var source = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 5)).Build();
        Assert.Equal(source, ExifTiff.Rewrite(source, orientation: null, null, removeThumbnail: false));
    }

    [Fact]
    public void DimensionsAreReconciledAndWidenedWhenNeeded()
    {
        var source = new TiffBuilder(bigEndian: false)
            .Ifd0(TiffBuilder.Short(0x0100, 640), TiffBuilder.Short(0x0101, 480), TiffBuilder.Short(0x0112, 1))
            .ExifIfd(TiffBuilder.Short(0xA002, 640), TiffBuilder.Long(0xA003, 480))
            .Build();
        var result = ExifTiff.Rewrite(source, null, new Size(70_000, 3), removeThumbnail: false);
        Assert.Equal((70_000u, 3u), ExifTiff.ReadPixelDimensions(result)); // SHORT widened to LONG for 70000
        Assert.True(ExifTiff.ExifStructure.TryParse(result, out var structure, out _));
        var width = ExifTiff.ExifStructure.Find(structure.Ifd0, ExifTiff.ImageWidthTag)!.Value;
        var height = ExifTiff.ExifStructure.Find(structure.Ifd0, ExifTiff.ImageLengthTag)!.Value;
        Assert.Equal(ExifTiff.TypeLong, width.Type);
        Assert.Equal(ExifTiff.TypeShort, height.Type);
        Assert.True(structure.TryReadUnsigned(result, width, out var w));
        Assert.True(structure.TryReadUnsigned(result, height, out var h));
        Assert.Equal((70_000u, 3u), (w, h));
    }

    [Fact]
    public void DimensionTagsAreNotInvented()
    {
        var source = ExifTiff.CreateMinimal(ExifOrientation.TopLeft);
        Assert.Equal(source, ExifTiff.Rewrite(source, null, new Size(10, 10), removeThumbnail: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JpegThumbnailIsRemovedAndZeroed(bool bigEndian)
    {
        var thumbnail = "OLD-THUMBNAIL-CONTENT"u8.ToArray();
        var source = new TiffBuilder(bigEndian).Ifd0(TiffBuilder.Short(0x0112, 6)).Thumbnail(thumbnail).Build();
        Assert.True(ExifTiff.HasThumbnail(source));

        var result = ExifTiff.Rewrite(source, null, null, removeThumbnail: true);
        Assert.True(ExifTiff.IsValid(result));
        Assert.False(ExifTiff.HasThumbnail(result));
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(result));
        Assert.DoesNotContain("OLD-THUMBNAIL", Encoding.ASCII.GetString(result), StringComparison.Ordinal);
        Assert.HasCountLessThan(source.Length, result); // the trailing IFD1 and thumbnail are dropped
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovingAThumbnailThatOverlapsLiveDataKeepsThatData(bool bigEndian)
    {
        var source = new TiffBuilder(bigEndian)
            .Ifd0(TiffBuilder.Ascii(0x010F, "CanonEOS"), TiffBuilder.Short(ExifTiff.OrientationTag, 6))
            .ExifIfd(TiffBuilder.Ascii(0x9286, "ASCII comment"))
            .Thumbnail("OLD-THUMBNAIL-CONTENT"u8.ToArray())
            .Build();

        // The offset of the thumbnail becomes 8 bytes in the structures before it, up to the whole block
        var thumbnail = source.AsSpan().IndexOf("OLD-THUMBNAIL"u8);
        var entry = thumbnail - 4 - 24 + 8;
        for (var offset = 8; offset < source.Length; offset++)
        {
            foreach (var length in new[] { 1, 20, source.Length })
            {
                var data = (byte[])source.Clone();
                Write(data.AsSpan(entry), (uint)offset);
                Write(data.AsSpan(entry + 12), (uint)length);
                var result = ExifTiff.Rewrite(data, orientation: null, pixelSize: null, removeThumbnail: true);
                var text = Encoding.ASCII.GetString(result);
                Assert.Contains("CanonEOS\0", text, StringComparison.Ordinal);
                Assert.Contains("ASCII comment\0", text, StringComparison.Ordinal);
                Assert.False(ExifTiff.HasThumbnail(result));
                Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(result));
                Assert.True(ExifTiff.ExifStructure.TryParse(result, out var structure, out _));
                Assert.NotNull(structure.ExifIfd);
            }
        }

        void Write(Span<byte> target, uint value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(target, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(target, value);
            }
        }
    }

    [Fact]
    public void RemovingAThumbnailClearsEachUnusedByteOnce()
    {
        // The values of the first directory do not touch each other, and each value of the thumbnail covers all of them
        const int Count = 1000;
        var live = Enumerable.Range(0, Count).Select(i => (Start: 8 + (i * 8), End: 13 + (i * 8))).ToList();
        var thumbnail = ExifTiff.ExifStructure.Merge([.. Enumerable.Repeat((8, 8 + (Count * 8)), Count)]);
        Assert.Equal(live.Select(range => (range.End, range.Start + 8)), ExifTiff.Subtract(thumbnail, live));

        // Ranges that start or end in, at, or between the ones to keep
        List<(int Start, int End)> kept = [(10, 20), (30, 40), (50, 60)];
        Assert.Equal([(5, 10), (20, 25), (45, 50), (60, 70)], ExifTiff.Subtract([(5, 25), (32, 38), (45, 70)], kept));
        Assert.Equal([(8, 10), (20, 30), (40, 45)], ExifTiff.Subtract([(8, 15), (17, 35), (37, 45), (55, 58)], kept));
        Assert.Equal([(1, 3)], ExifTiff.Subtract([(1, 3), (10, 20), (30, 60)], [(3, 60)]));
        Assert.Equal([(1, 3), (70, 80)], ExifTiff.Subtract([(1, 3), (70, 80)], kept));
    }

    [Fact]
    public void StripsOfAnUnknownTypeAreIgnored()
    {
        // IFD1 has StripOffsets and StripByteCounts of unknown types (0xFFFB, 0x0901), so without values, and a count of
        // 0x88000200, beyond int.MaxValue. IFD 0, at 40, has no entry and links to IFD 1 at 17: it overlaps the end of IFD 1.
        byte[] source =
        [
            .. "II*\0"u8, 40, 0, 0, 0,
            0x02, 0x00, 0x0F, 0x01, 0x02, 0x49, 0x49, 0x2A, 0x00,
            2, 0,
            0x17, 0x01, 0x01, 0x09, 0x00, 0x02, 0x00, 0x88, 0x00, 0x08, 0x00, 0x00,
            0x11, 0x01, 0xFB, 0xFF, 0x00, 0x02, 0x00, 0x88, 0x14, 0x00, 0x00, 0x11,
            0, 0, 0, 0,
        ];
        Assert.True(ExifTiff.HasThumbnail(source));

        var result = ExifTiff.Rewrite(source, orientation: null, pixelSize: null, removeThumbnail: true);
        Assert.False(ExifTiff.HasThumbnail(result));
    }

    [Fact]
    public void StripThumbnailIsZeroedEvenWhenNotAtTheEnd()
    {
        var source = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 1)).StripThumbnail("STRIP-ONE"u8.ToArray(), "STRIP-TWO"u8.ToArray()).Trailer("KEEP-ME"u8.ToArray()).Build();
        var result = ExifTiff.Rewrite(source, ExifOrientation.TopLeft, null, removeThumbnail: true);
        var text = Encoding.ASCII.GetString(result);
        Assert.DoesNotContain("STRIP-", text, StringComparison.Ordinal);
        Assert.Contains("KEEP-ME", text, StringComparison.Ordinal);
        Assert.False(ExifTiff.HasThumbnail(result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5000)]
    public void ThePreviewsOfTheIfdsChainedAfterTheThumbnailAreZeroed(int strips)
    {
        // A camera chains a preview after the thumbnail of IFD1: a JPEG, or strips, more than 4,096 of them removed as
        // the span from the first to the end of the last one. Bytes that follow are kept.
        var data = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 1)).Thumbnail("THUMB-ONE"u8.ToArray()).Build().ToList();
        var ifd1 = data.Count - "THUMB-ONE".Length - (2 + 24 + 4);
        if (data.Count % 2 != 0)
        {
            data.Add(0);
        }

        var ifd2 = data.Count;
        WriteUInt32(ifd1 + 2 + 24, (uint)ifd2);
        AddUInt16(2);
        var values = ifd2 + 30;
        if (strips == 0)
        {
            var preview = "PREVIEW-TWO"u8.ToArray();
            AddEntry(ExifTiff.JpegInterchangeFormatTag, 1, (uint)values);
            AddEntry(ExifTiff.JpegInterchangeFormatLengthTag, 1, (uint)preview.Length);
            AddUInt32(0);
            data.AddRange(preview);
        }
        else
        {
            AddEntry(ExifTiff.StripOffsetsTag, (uint)strips, (uint)values);
            AddEntry(ExifTiff.StripByteCountsTag, (uint)strips, (uint)(values + (4 * strips)));
            AddUInt32(0);
            var first = values + (8 * strips);
            for (var i = 0; i < strips; i++)
            {
                AddUInt32((uint)(first + (2 * i)));
            }

            for (var i = 0; i < strips; i++)
            {
                AddUInt32(2);
            }

            for (var i = 0; i < strips; i++)
            {
                data.AddRange("PV"u8.ToArray());
            }
        }

        data.AddRange("KEEP-ME"u8.ToArray());
        byte[] source = [.. data];
        Assert.True(ExifTiff.HasThumbnail(source));
        var result = ExifTiff.Rewrite(source, null, null, removeThumbnail: true);
        var text = Encoding.ASCII.GetString(result);
        Assert.False(ExifTiff.HasThumbnail(result));
        Assert.DoesNotContain("THUMB-ONE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PREVIEW", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PV", text, StringComparison.Ordinal);
        Assert.Contains("KEEP-ME", text, StringComparison.Ordinal);

        void AddEntry(ushort tag, uint count, uint value)
        {
            AddUInt16(tag);
            AddUInt16(ExifTiff.TypeLong);
            AddUInt32(count);
            AddUInt32(value);
        }

        void AddUInt16(ushort value) => data.AddRange(BitConverter.GetBytes(value));

        void AddUInt32(uint value) => data.AddRange(BitConverter.GetBytes(value));

        void WriteUInt32(int position, uint value)
        {
            var bytes = BitConverter.GetBytes(value);
            for (var i = 0; i < 4; i++)
            {
                data[position + i] = bytes[i];
            }
        }
    }

    [Fact]
    public void ThumbnailRemovalAndMissingOrientationCombine()
    {
        var source = new TiffBuilder(bigEndian: true).Ifd0(TiffBuilder.Ascii(0x0131, "software")).Thumbnail("THUMB"u8.ToArray()).Build();
        var result = ExifTiff.Rewrite(source, ExifOrientation.LeftTop, null, removeThumbnail: true);
        Assert.True(ExifTiff.IsValid(result));
        Assert.Equal(ExifOrientation.LeftTop, ExifTiff.ReadOrientation(result));
        Assert.False(ExifTiff.HasThumbnail(result));
        Assert.DoesNotContain("THUMB", Encoding.ASCII.GetString(result), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ThumbnailsWithoutAUsableLengthAreZeroed(int layout)
    {
        // IFD1 has the offset of its image, but no length (0), a length of 0 (1), or strips without their sizes (2). The
        // values of the IFD0 that follow the image are kept.
        List<byte> data = [.. "II*\0"u8, 8, 0, 0, 0];
        const int Ifd1 = 8 + 2 + 24 + 4;
        const int Image = Ifd1 + 2 + 24 + 4;
        var software = Image + "OLD-IMAGE".Length;
        AddUInt16(2);
        AddEntry(0x0112, 3, 1, 1);
        AddEntry(0x0131, 2, 8, (uint)software);
        AddUInt32(Ifd1);
        AddUInt16(2);
        AddEntry(0x0103, 3, 1, 6);
        if (layout is 1)
        {
            AddEntry(ExifTiff.JpegInterchangeFormatTag, 4, 1, Image);
            data.RemoveRange(Ifd1 + 2, 12);
            AddEntry(ExifTiff.JpegInterchangeFormatLengthTag, 4, 1, 0);
        }
        else
        {
            AddEntry(layout is 0 ? ExifTiff.JpegInterchangeFormatTag : ExifTiff.StripOffsetsTag, 4, 1, Image);
        }

        AddUInt32(0);
        data.AddRange("OLD-IMAGE"u8);
        data.AddRange("KEEP-ME\0"u8);
        data.AddRange("OLD-IMAGE-END"u8);
        var metadata = new ImageMetadata { ExifProfile = new ExifProfile(new MetadataBlob(data.ToArray())) };
        metadata.ReconcileGeometry(new Size(2, 1));

        var result = metadata.ExifProfile!.Data.ToArray();
        Assert.False(ExifTiff.HasThumbnail(result));
        var text = Encoding.ASCII.GetString(result);
        Assert.DoesNotContain("OLD-IMAGE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("-END", text, StringComparison.Ordinal);
        Assert.Contains("KEEP-ME", text, StringComparison.Ordinal);

        void AddUInt16(ushort value) => data.AddRange([(byte)value, (byte)(value >> 8)]);
        void AddUInt32(uint value) => data.AddRange([(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)]);
        void AddEntry(ushort tag, ushort type, uint count, uint value)
        {
            AddUInt16(tag);
            AddUInt16(type);
            AddUInt32(count);
            AddUInt32(value);
        }
    }

    [Theory]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Avif)]
    [InlineData(ImageFormat.Heic)]
    [InlineData(ImageFormat.Jpeg2000)]
    public void LoadingAnAreaRemovesTheThumbnailOfTheWholeImage(ImageFormat format)
    {
        var exif = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 1)).ExifIfd(TiffBuilder.Short(0xA002, 64), TiffBuilder.Short(0xA003, 64)).Thumbnail("OLD-THUMBNAIL"u8.ToArray()).Build();
        using var file = new MemoryStream();
        using (var image = new Image<Rgb24>(64, 64, new Rgb24(200, 100, 50)))
        {
            image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(exif));
            image.Save(file, format switch
            {
                ImageFormat.Jpeg => new JpegEncoder(),
                ImageFormat.Avif => new AvifEncoder(),
                ImageFormat.Heic => new HeicEncoder(),
                _ => new Jpeg2000Encoder(),
            });
        }

        var data = file.ToArray();
        using (var whole = Image.Load(data))
        {
            Assert.True(ExifTiff.HasThumbnail(whole.Metadata.ExifProfile!.Data.Span));
        }

        using var area = Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(8, 8, 16, 24) });
        Check(area);

        using var saved = new MemoryStream();
        area.Save(saved, new JpegEncoder());
        using var reloaded = Image.Load(saved.ToArray());
        Check(reloaded);

        static void Check(Image image)
        {
            Assert.Equal(new Size(16, 24), image.Size);
            var profile = image.Metadata.ExifProfile!.Data.ToArray();
            Assert.False(ExifTiff.HasThumbnail(profile));
            Assert.Equal((16u, 24u), ExifTiff.ReadPixelDimensions(profile));
            Assert.DoesNotContain("OLD-THUMBNAIL", Encoding.ASCII.GetString(profile), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADirectoryWithoutRoomForTheOrientationIsRejected(bool bigEndian)
    {
        // The count of the entries of a directory is a 16-bit number
        var entries = Enumerable.Range(0, ushort.MaxValue).Select(i => TiffBuilder.Short((ushort)(0xB000 + (i / 4)), 1)).ToArray();
        var full = new TiffBuilder(bigEndian).Ifd0(entries).Build();
        Assert.True(ExifTiff.IsValid(full));
        Assert.Throws<InvalidImageContentException>(() => ExifTiff.Rewrite(full, ExifOrientation.RightTop, pixelSize: null, removeThumbnail: false, ImageFormat.Png));

        using var image = new Image<Rgba32>(2, 1);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(full));
        image.Metadata.Orientation = ExifOrientation.RightTop;
        using var stream = new MemoryStream();
        Assert.Throws<InvalidImageContentException>(() => image.Save(stream, new PngEncoder()));
        Assert.Equal(0, stream.Length);

        // No tag is needed for the default orientation: the image is saved with its data
        image.Metadata.Orientation = ExifOrientation.TopLeft;
        image.Save(stream, new PngEncoder());
        using var saved = Image.Load(stream.ToArray());
        Assert.Equal(full, saved.Metadata.ExifProfile!.Data.ToArray());
        Assert.Equal(ExifOrientation.TopLeft, saved.Metadata.Orientation);

        // One entry less leaves room for the tag
        var almostFull = new TiffBuilder(bigEndian).Ifd0(entries[1..]).Build();
        var rewritten = ExifTiff.Rewrite(almostFull, ExifOrientation.RightTop, pixelSize: null, removeThumbnail: false);
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(rewritten));
    }

    [Theory]
    [InlineData(300u, 1u, 150u, 1u, 2, 300, 150)]
    [InlineData(720000u, 10000u, 720000u, 10000u, 2, 72, 72)]
    [InlineData(100u, 1u, 200u, 1u, 3, 254, 508)]
    [InlineData(300u, 1u, 300u, 1u, null, 300, 300)]
    public void TheResolutionOfTheFirstDirectoryIsRead(uint x, uint xDenominator, uint y, uint yDenominator, int? unit, double horizontal, double vertical)
    {
        foreach (var bigEndian in new[] { true, false })
        {
            var builder = new TiffBuilder(bigEndian);
            TiffEntry[] entries = [TiffBuilder.Rational(0x011A, x, xDenominator), TiffBuilder.Rational(0x011B, y, yDenominator)];
            var data = builder.Ifd0(unit is { } value ? [.. entries, TiffBuilder.Short(0x0128, (ushort)value)] : entries).Build();
            var resolution = ExifTiff.ReadResolution(data);
            Assert.NotNull(resolution);
            Assert.Equal(horizontal, resolution.HorizontalDpi, 9);
            Assert.Equal(vertical, resolution.VerticalDpi, 9);
        }
    }

    [Fact]
    public void ValuesThatAreNoResolutionAreIgnored()
    {
        var x = TiffBuilder.Rational(0x011A, 300, 1);
        var y = TiffBuilder.Rational(0x011B, 300, 1);
        TiffEntry[][] directories =
        [
            [],
            [x],
            [y],
            [x, y, TiffBuilder.Short(0x0128, 1)], // no absolute unit
            [x, y, TiffBuilder.Short(0x0128, 9)],
            [x, y, TiffBuilder.Ascii(0x0128, "in")],
            [x, TiffBuilder.Rational(0x011B, 300, 0)],
            [x, TiffBuilder.Rational(0x011B, 0, 1)],
            [x, TiffBuilder.Short(0x011B, 300)],
        ];
        Assert.All(directories, entries => Assert.Null(ExifTiff.ReadResolution(new TiffBuilder(bigEndian: false).Ifd0(entries).Build())));
        Assert.Null(ExifTiff.ReadResolution([1, 2, 3]));
    }

    [Theory]
    [InlineData(300, 300)]
    [InlineData(72, 600)]
    [InlineData(96.5, 1200.25)]
    [InlineData(0.01, 4000000000)]
    [InlineData(5000000.5, 0.0001)]
    public void RewriteStoresTheResolutionInADirectoryThatHasOne(double horizontal, double vertical)
    {
        var resolution = new ImageResolution(horizontal, vertical);
        foreach (var bigEndian in new[] { true, false })
        {
            foreach (var hasOrientation in new[] { true, false })
            {
                TiffEntry[] others = [TiffBuilder.Ascii(0x010F, "Camera"), TiffBuilder.Ascii(0x0131, "Software"), .. hasOrientation ? [TiffBuilder.Short(0x0112, 1)] : Array.Empty<TiffEntry>()];
                TiffEntry[][] layouts =
                [
                    [TiffBuilder.Rational(0x011A, 180, 1), TiffBuilder.Rational(0x011B, 180, 1), TiffBuilder.Short(0x0128, 3)],
                    [TiffBuilder.Rational(0x011A, 180, 1), TiffBuilder.Rational(0x011B, 180, 1)],
                    [TiffBuilder.Rational(0x011B, 0, 0)],
                ];
                foreach (var layout in layouts)
                {
                    var data = new TiffBuilder(bigEndian).Ifd0([.. others, .. layout]).ExifIfd(TiffBuilder.Short(0xA002, 640), TiffBuilder.Short(0xA003, 480)).Thumbnail("THUMB"u8.ToArray()).Build();
                    var rewritten = ExifTiff.Rewrite(data, ExifOrientation.RightTop, pixelSize: null, removeThumbnail: false, resolution: resolution);
                    Assert.True(ExifTiff.HasResolution(rewritten, resolution));
                    Assert.Equal(1, ExifTiff.ReadResolution(rewritten)!.HorizontalDpi / horizontal, 0.001);
                    Assert.Equal(1, ExifTiff.ReadResolution(rewritten)!.VerticalDpi / vertical, 0.001);
                    Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(rewritten));
                    Assert.Equal((640u, 480u), ExifTiff.ReadPixelDimensions(rewritten));
                    Assert.True(ExifTiff.HasThumbnail(rewritten));
                    Assert.Contains("Software", Encoding.Latin1.GetString(rewritten));

                    // The value is stored: writing it again changes nothing
                    Assert.Equal(rewritten, ExifTiff.Rewrite(rewritten, ExifOrientation.RightTop, pixelSize: null, removeThumbnail: false, resolution: resolution));
                }

                // No resolution is added to data that has none
                var without = new TiffBuilder(bigEndian).Ifd0([.. others, TiffBuilder.Short(0x0128, 2)]).Build();
                Assert.Equal(ExifTiff.Rewrite(without, ExifOrientation.TopLeft, pixelSize: null, removeThumbnail: false), ExifTiff.Rewrite(without, ExifOrientation.TopLeft, pixelSize: null, removeThumbnail: false, resolution: resolution));
            }
        }
    }

    [Fact]
    public void AResolutionRoundedByTheContainerDoesNotChangeTheExifData()
    {
        // 72 dpi is 2834.6 pixels per meter: the pHYs chunk stores 2835, which is 72.009 dpi
        var data = new TiffBuilder(bigEndian: true).Ifd0(TiffBuilder.Short(0x0112, 1), TiffBuilder.Rational(0x011A, 72, 1), TiffBuilder.Rational(0x011B, 72, 1)).Build();
        using var image = new Image<Rgba32>(2, 1);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(data));
        image.Metadata.Resolution = new ImageResolution(72, 72);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());
        using var saved = Image.Load(stream.ToArray());
        Assert.NotEqual(72, saved.Metadata.Resolution!.HorizontalDpi);
        using var again = new MemoryStream();
        saved.Save(again, new PngEncoder());
        using var last = Image.Load(again.ToArray());
        Assert.Equal(data, last.Metadata.ExifProfile!.Data.ToArray());
        Assert.Equal(saved.Metadata.Resolution, last.Metadata.Resolution);
    }

    [Theory]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.WebP)]
    [InlineData(ImageFormat.JpegXl)]
    [InlineData(ImageFormat.Jpeg2000)]
    [InlineData(ImageFormat.Psd)]
    public void TheResolutionOfAnImageAndOfItsExifDataAgreeOnceSaved(ImageFormat format)
    {
        var data = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 1), TiffBuilder.Rational(0x011A, 72, 1), TiffBuilder.Rational(0x011B, 72, 1), TiffBuilder.Short(0x0128, 2)).Build();
        using var image = new Image<Rgb24>(16, 8);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(data));
        image.Metadata.Resolution = new ImageResolution(300, 150);
        using var turned = SaveAndLoad(image);
        AssertResolution(turned, 300, 150);

        // A quarter turn swaps the two densities
        turned.Rotate(RotateMode.Rotate90, XunitCancellationToken);
        using var result = SaveAndLoad(turned);
        AssertResolution(result, 150, 300);

        // Without a resolution, the EXIF data is left alone, and it is what the file gives
        result.Metadata.Resolution = null;
        using var unchanged = SaveAndLoad(result);
        AssertResolution(unchanged, 150, 300);

        Image SaveAndLoad(Image source)
        {
            using var stream = new MemoryStream();
            source.Save(stream, ImageEncoder.Create(format));
            return Image.Load(stream.ToArray());
        }

        static void AssertResolution(Image image, double horizontal, double vertical)
        {
            Assert.Equal(horizontal, image.Metadata.Resolution!.HorizontalDpi, 0.02);
            Assert.Equal(vertical, image.Metadata.Resolution.VerticalDpi, 0.02);
            var exif = ExifTiff.ReadResolution(image.Metadata.ExifProfile!.Data.Span);
            Assert.Equal(horizontal, exif!.HorizontalDpi, 0.02);
            Assert.Equal(vertical, exif.VerticalDpi, 0.02);
        }
    }

    [Theory]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.WebP)]
    [InlineData(ImageFormat.JpegXl)]
    public void AResolutionThatOnlyTheExifDataGivesDoesNotPreventItsRemoval(ImageFormat source)
    {
        var data = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 6), TiffBuilder.Rational(0x011A, 72, 1), TiffBuilder.Rational(0x011B, 144, 1), TiffBuilder.Short(0x0128, 2)).Build();
        using var image = new Image<Rgb24>(16, 8);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(data));
        image.Metadata.Orientation = ExifOrientation.RightTop;
        using var loaded = Image.Load(Save(image, source));
        Assert.Equal(new ImageResolution(72, 144), loaded.Metadata.Resolution);

        // The quarter turn swaps the densities, and a copy keeps where they come from
        loaded.AutoOrient(XunitCancellationToken);
        using var copy = loaded.Clone();
        copy.Metadata.ExifProfile = null;
        Assert.Equal(new ImageResolution(144, 72), copy.Metadata.Resolution);
        foreach (var format in new[] { ImageFormat.WebP, ImageFormat.Avif, ImageFormat.Heic, ImageFormat.JpegXl, ImageFormat.Gif, ImageFormat.Qoi, ImageFormat.Tga })
        {
            using var saved = Image.Load(Save(copy, format));
            Assert.Null(saved.Metadata.Resolution);
        }

        // The formats that have a field for the resolution store it
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp })
        {
            using var saved = Image.Load(Save(copy, format));
            Assert.Equal(144, saved.Metadata.Resolution!.HorizontalDpi, 0.02);
            Assert.Equal(72, saved.Metadata.Resolution.VerticalDpi, 0.02);
        }

        // A resolution that the caller sets, or that the container of the file gives, is not dropped
        copy.Metadata.Resolution = new ImageResolution(144, 72);
        Assert.Throws<UnsupportedImageFeatureException>(() => Save(copy, ImageFormat.WebP));
        loaded.Metadata.Resolution = new ImageResolution(300, 300);
        using var withContainerResolution = Image.Load(Save(loaded, ImageFormat.Png));
        withContainerResolution.Metadata.ExifProfile = null;
        Assert.Throws<UnsupportedImageFeatureException>(() => Save(withContainerResolution, ImageFormat.WebP));

        static byte[] Save(Image image, ImageFormat format)
        {
            using var stream = new MemoryStream();
            image.Save(stream, ImageEncoder.Create(format));
            return stream.ToArray();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheContainerHasTheLastWordOnTheResolution(bool exifFirst)
    {
        var exif = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Rational(0x011A, 300, 1), TiffBuilder.Rational(0x011B, 300, 1)).Build();
        var square = new PixelAspectRatio(1, 1);
        var wide = new PixelAspectRatio(2, 1);
        Assert.Equal(new ImageResolution(300, 300), Read(resolution: null, ratio: null).Resolution);
        Assert.Equal(new ImageResolution(96, 96), Read(new ImageResolution(96, 96), ratio: null).Resolution);
        Assert.Equal(new ImageResolution(300, 300), Read(resolution: null, square).Resolution);

        // The shape of pixels that are not square replaces a resolution that says they are
        var metadata = Read(resolution: null, wide);
        Assert.Null(metadata.Resolution);
        Assert.Equal(wide, metadata.PixelAspectRatio);

        ImageMetadata Read(ImageResolution? resolution, PixelAspectRatio? ratio)
        {
            var builder = new DecodedMetadataBuilder(new InputResourceTracker(ImageResourceLimits.Default), ImageFormat.Png);
            if (exifFirst)
            {
                Assert.True(builder.TryAdoptExif(exif));
            }

            builder.TrySetResolution(resolution);
            builder.TrySetPixelAspectRatio(ratio);
            if (!exifFirst)
            {
                Assert.True(builder.TryAdoptExif(exif));
            }

            // The first value of the container is kept
            builder.TrySetResolution(resolution is null ? null : new ImageResolution(10, 10));
            return builder.Metadata;
        }
    }

    [Fact]
    public void ImageMetadataReconcilesGeometry()
    {
        var source = new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Short(0x0112, 8)).ExifIfd(TiffBuilder.Short(0xA002, 4), TiffBuilder.Short(0xA003, 3)).Thumbnail("THUMB"u8.ToArray()).Build();
        var profile = new ExifProfile(new MetadataBlob(source));
        var metadata = new ImageMetadata { ExifProfile = profile, Orientation = ExifOrientation.LeftBottom };
        metadata.ReconcileGeometry(new Size(2, 1));
        Assert.NotSame(profile, metadata.ExifProfile);
        Assert.Equal(source, profile.Data.ToArray()); // the previous profile is immutable
        Assert.Equal((2u, 1u), ExifTiff.ReadPixelDimensions(metadata.ExifProfile!.Data.Span));
        Assert.False(ExifTiff.HasThumbnail(metadata.ExifProfile.Data.Span));
        Assert.Equal(ExifOrientation.LeftBottom, metadata.Orientation);

        // Without EXIF or with malformed EXIF nothing changes
        var empty = new ImageMetadata();
        empty.ReconcileGeometry(new Size(1, 1));
        Assert.Null(empty.ExifProfile);
        var malformed = new ExifProfile(new MetadataBlob([1, 2, 3]));
        var withMalformed = new ImageMetadata { ExifProfile = malformed };
        withMalformed.ReconcileGeometry(new Size(1, 1));
        Assert.Same(malformed, withMalformed.ExifProfile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGeometryChangeRewritesTheDataAsASaveDoes(bool bigEndian)
    {
        var size = new Size(70000, 12);
        var builder = () => new TiffBuilder(bigEndian).ExifIfd(TiffBuilder.Short(0xA002, 4), TiffBuilder.Short(0xA003, 3)).Thumbnail("THUMB"u8.ToArray());
        var oriented = builder().Ifd0(TiffBuilder.Short(0x0112, 8), TiffBuilder.Rational(0x011A, 300, 1)).Build();
        var plain = builder().Ifd0(TiffBuilder.Rational(0x011A, 300, 1)).Build();
        Assert.Equal(ExifTiff.Rewrite(oriented, orientation: null, size, removeThumbnail: true), ExifTiff.RewriteGeometry(oriented, size, normalizeOrientation: false));
        Assert.Equal(ExifTiff.Rewrite(oriented, ExifOrientation.TopLeft, size, removeThumbnail: true), ExifTiff.RewriteGeometry(oriented, size, normalizeOrientation: true));

        // No orientation is added
        Assert.Equal(ExifTiff.Rewrite(plain, orientation: null, size, removeThumbnail: true), ExifTiff.RewriteGeometry(plain, size, normalizeOrientation: true));
        Assert.Null(ExifTiff.RewriteGeometry(plain.AsSpan(0, 12), size, normalizeOrientation: true));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheRangesExtendedWhenTheyAreAddedMergeAsTheRangesAddedOneByOne()
    {
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var added = new List<(int Start, int End)>();
            var extended = new List<(int Start, int End)>();
            var position = 0;
            for (var n = random.Next(40); n > 0; n--)
            {
                // Values that follow each other, overlap or are anywhere
                var start = random.Next(4) == 0 ? random.Next(300) : position;
                position = start + random.Next(1, 12);
                added.Add((start, position));
                ExifTiff.ExifStructure.AddRange(extended, start, position);
                position -= random.Next(3) == 0 ? 1 : 0;
            }

            Assert.HasCountLessThanOrEqual(added.Count, extended);
            Assert.Equal(ExifTiff.ExifStructure.Merge(added), ExifTiff.ExifStructure.Merge(extended));
        }
    }

    private static long ReadIfd0Offset(byte[] data, bool bigEndian) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
}
