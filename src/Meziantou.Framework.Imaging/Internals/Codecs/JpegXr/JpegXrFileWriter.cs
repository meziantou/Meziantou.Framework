using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Builds the container of a JPEG XR file (ITU-T T.832 annex A), up to the first codestream: the header, the image file
/// directory, and the EXIF directories, whose tags have the same place as in a TIFF file.
/// </summary>
/// <remarks>
/// The codestreams follow these bytes, the color one first. The EXIF data is taken apart, because its offsets are then
/// relative to the file: the tags of its first directory that describe the image (<see cref="JpegXrFormat.IsDescriptiveTag"/>)
/// go to the one of the file, and the EXIF and GPS directories are copied. <see cref="DngExifExtractor"/> does the opposite.
/// The thumbnail and the interoperability directory are left out.
/// </remarks>
internal static class JpegXrFileWriter
{
    private const ushort InteroperabilityIfdTag = 40965;
    private const ushort ExifVersionTag = 0x9000;

    /// <summary>Determines whether the first directory of EXIF data has tags that a JPEG XR file cannot hold, because T.832 reserves them.</summary>
    public static bool HasReservedTags(ReadOnlySpan<byte> exif)
        => ExifTiff.ExifStructure.TryParse(exif, out var structure, out _) && structure.Ifd0.Entries.Exists(entry => JpegXrFormat.IsReservedTag(entry.Tag));

    /// <summary>Builds the bytes that precede the codestreams.</summary>
    /// <param name="size">The size of the image.</param>
    /// <param name="pixelFormat">The identifier of the pixel format (<see cref="JpegXrPixelFormat"/>).</param>
    /// <param name="metadata">The metadata to write.</param>
    /// <param name="imageLength">The number of bytes of the codestream of the image.</param>
    /// <param name="alphaLength">The number of bytes of the codestream of the alpha channel, or 0 without one.</param>
    public static byte[] CreateHeader(Size size, byte pixelFormat, MetadataWritePlan metadata, long imageLength, long alphaLength)
    {
        var entries = new List<Entry>
        {
            new(JpegXrFormat.TagPixelFormat, TiffFieldType.Byte, 16, JpegXrPixelFormat.GetBytes(pixelFormat)),
            CreateLong(JpegXrFormat.TagSpatialTransform, (uint)GetTransform(metadata.Orientation)),
            CreateLong(JpegXrFormat.TagImageWidth, (uint)size.Width),
            CreateLong(JpegXrFormat.TagImageHeight, (uint)size.Height),
        };

        // The resolution of the EXIF data is not copied: the fields of the file replace it
        if ((metadata.Resolution ?? (metadata.Exif is { } data ? ExifTiff.ReadResolution(data) : null)) is { } resolution && (float)resolution.HorizontalDpi is > 0 and < float.PositiveInfinity && (float)resolution.VerticalDpi is > 0 and < float.PositiveInfinity)
        {
            entries.Add(CreateSingle(JpegXrFormat.TagWidthResolution, (float)resolution.HorizontalDpi));
            entries.Add(CreateSingle(JpegXrFormat.TagHeightResolution, (float)resolution.VerticalDpi));
        }

        if (metadata.IccProfile is { } icc)
        {
            entries.Add(new Entry(JpegXrFormat.TagIccProfile, TiffFieldType.Undefined, (uint)icc.Data.Length, icc.Data.ToArray()));
        }

        if (metadata.XmpProfile is { } xmp)
        {
            entries.Add(new Entry(JpegXrFormat.TagXmp, TiffFieldType.Byte, (uint)xmp.Data.Length, xmp.Data.ToArray()));
        }

        var children = new List<(Entry Pointer, List<Entry> Entries)>();
        if (metadata.Exif is { } exif && ExifTiff.ExifStructure.TryParse(exif, out var structure, out _))
        {
            // A few values can share their bytes, but data made to grow when it is copied is rejected
            var remainingLength = exif.Length * 2L;
            entries.AddRange(Copy(exif, structure.BigEndian, structure.Ifd0, JpegXrFormat.IsDescriptiveTag, ref remainingLength));

            // Readers find the EXIF data by its directory, which then exists even when the data has none: the version is its
            // only mandatory tag
            AddChild(JpegXrFormat.TagExif, structure.ExifIfd is { } exifIfd ? Copy(exif, structure.BigEndian, exifIfd, IsValueTag, ref remainingLength) : [new Entry(ExifVersionTag, TiffFieldType.Undefined, 4, "0232"u8.ToArray())]);
            if (structure.GpsIfd is { } gpsIfd)
            {
                AddChild(JpegXrFormat.TagGps, Copy(exif, structure.BigEndian, gpsIfd, IsValueTag, ref remainingLength));
            }
        }

        var imageOffset = CreateLong(JpegXrFormat.TagImageOffset, 0);
        entries.Add(imageOffset);
        entries.Add(CreateLong(JpegXrFormat.TagImageByteCount, ToUInt32(imageLength)));
        var alphaOffset = CreateLong(JpegXrFormat.TagAlphaOffset, 0);
        if (alphaLength > 0)
        {
            entries.Add(alphaOffset);
            entries.Add(CreateLong(JpegXrFormat.TagAlphaByteCount, ToUInt32(alphaLength)));
        }

        // The directories, each followed by its values, then the codestreams
        var length = JpegXrFormat.HeaderLength + GetLength(entries);
        foreach (var child in children)
        {
            SetValue(child.Pointer, length);
            length += GetLength(child.Entries);
        }

        SetValue(imageOffset, length);
        SetValue(alphaOffset, length + imageLength);
        _ = ToUInt32(length + imageLength + alphaLength);
        var result = new byte[checked((int)length)];
        "II"u8.CopyTo(result);
        result[2] = 0xBC;
        result[3] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), JpegXrFormat.HeaderLength);
        var offset = WriteDirectory(result, JpegXrFormat.HeaderLength, entries);
        foreach (var child in children)
        {
            offset = WriteDirectory(result, offset, child.Entries);
        }

        return result;

        void AddChild(ushort tag, List<Entry> values)
        {
            var pointer = CreateLong(tag, 0);
            entries.Add(pointer);
            children.Add((pointer, values));
        }

        static bool IsValueTag(ushort tag) => tag is not (JpegXrFormat.TagExif or JpegXrFormat.TagGps or InteroperabilityIfdTag);
    }

    /// <summary>Gets the spatial transformation of an EXIF orientation: the inverse of <see cref="JpegXrDocument.GetOrientation"/>.</summary>
    public static int GetTransform(ExifOrientation orientation)
    {
        for (var transform = 1; transform < 8; transform++)
        {
            if (JpegXrDocument.GetOrientation(transform) == orientation)
                return transform;
        }

        return 0;
    }

    /// <summary>Copies the entries of a directory in little-endian order.</summary>
    /// <param name="data">The EXIF data.</param>
    /// <param name="isBigEndian">Whether the EXIF data is big-endian.</param>
    /// <param name="directory">The directory.</param>
    /// <param name="isCopied">Chooses the tags to copy, without the pointers to other directories.</param>
    /// <param name="remainingLength">The number of bytes of values that can still be copied.</param>
    /// <exception cref="InvalidImageContentException">The values are longer than <paramref name="remainingLength"/>.</exception>
    private static List<Entry> Copy(ReadOnlySpan<byte> data, bool isBigEndian, ExifTiff.IfdInfo directory, Func<ushort, bool> isCopied, ref long remainingLength)
    {
        var result = new List<Entry>();
        var tags = new HashSet<ushort>();
        foreach (var entry in directory.Entries)
        {
            var size = ExifTiff.GetTypeSize(entry.Type);
            if (size == 0 || !isCopied(entry.Tag) || !tags.Add(entry.Tag))
                continue;

            remainingLength -= entry.ValueByteCount;
            if (remainingLength < 0)
                throw JpegXrFormat.Invalid("The EXIF profile is malformed: its values overlap.");

            var values = data.Slice(entry.ValueOffset, (int)entry.ValueByteCount).ToArray();
            if (isBigEndian)
            {
                // Both halves of a rational are numbers of 4 bytes
                var element = (TiffFieldType)entry.Type is TiffFieldType.Rational or TiffFieldType.SRational ? 4 : size;
                for (var i = 0; element > 1 && i < values.Length; i += element)
                {
                    values.AsSpan(i, element).Reverse();
                }
            }

            result.Add(new Entry(entry.Tag, (TiffFieldType)entry.Type, entry.Count, values));
        }

        return result;
    }

    private static Entry CreateLong(ushort tag, uint value)
    {
        var values = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(values, value);
        return new Entry(tag, TiffFieldType.Long, 1, values);
    }

    private static Entry CreateSingle(ushort tag, float value)
    {
        var values = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(values, value);
        return new Entry(tag, TiffFieldType.Float, 1, values);
    }

    private static void SetValue(Entry entry, long value) => BinaryPrimitives.WriteUInt32LittleEndian(entry.Values, ToUInt32(value));

    private static uint ToUInt32(long value)
        => value <= uint.MaxValue ? (uint)value : throw JpegXrFormat.Unsupported("The image is too large for a JPEG XR file, whose offsets have 32 bits.", "JPEG XR files larger than 4 GB");

    private static int GetPaddedLength(int length) => length <= 4 ? 0 : (length + 1) & ~1;

    private static long GetLength(List<Entry> entries) => 2 + (entries.Count * 12L) + 4 + entries.Sum(entry => (long)GetPaddedLength(entry.Values.Length));

    private static int WriteDirectory(byte[] data, int offset, List<Entry> entries)
    {
        entries.Sort((x, y) => x.Tag.CompareTo(y.Tag));
        var span = data.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)entries.Count);
        offset += 2;

        // The next directory is none: the 4 bytes after the entries are zero
        var valueOffset = offset + (entries.Count * 12) + 4;
        foreach (var entry in entries)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], entry.Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(offset + 2)..], (ushort)entry.Type);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 4)..], entry.Count);
            if (entry.Values.Length <= 4)
            {
                entry.Values.CopyTo(span[(offset + 8)..]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 8)..], (uint)valueOffset);
                entry.Values.CopyTo(span[valueOffset..]);
                valueOffset += GetPaddedLength(entry.Values.Length);
            }

            offset += 12;
        }

        return valueOffset;
    }

    private sealed record Entry(ushort Tag, TiffFieldType Type, uint Count, byte[] Values);
}
