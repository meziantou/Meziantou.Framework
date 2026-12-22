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

    private static long ReadIfd0Offset(byte[] data, bool bigEndian) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
}
