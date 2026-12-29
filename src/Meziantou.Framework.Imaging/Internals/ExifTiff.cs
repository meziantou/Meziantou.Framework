using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Minimal, bounds-checked reader and patcher for TIFF-structured EXIF data (starting at the TIFF header, without the JPEG
/// <c>Exif\0\0</c> prefix). It implements the metadata contract of the library:
/// <list type="bullet">
/// <item>decoders read the orientation tag into the typed <see cref="ImageMetadata.Orientation"/> (never applied to pixels);</item>
/// <item>serialization rewrites the orientation tag from the authoritative typed value, reconciles existing pixel-dimension
/// tags and an existing resolution with the image, and synthesizes a minimal block when an orientation must be stored and no EXIF exists;</item>
/// <item>geometry edits remove the thumbnail (IFD1), zeroing its bytes so stale content is never re-emitted.</item>
/// </list>
/// </summary>
/// <remarks>
/// Patching is done in place (or by appending a rebuilt IFD0) so that every other offset in the data — including offsets
/// private to maker notes — stays valid. Only IFD0, the IFD chain (IFD1...), the Exif, GPS and Interoperability IFDs are
/// traversed; every offset and count is bounds-checked and IFD cycles are rejected.
/// </remarks>
internal static class ExifTiff
{
    public const ushort ImageWidthTag = 0x0100;
    public const ushort ImageLengthTag = 0x0101;
    public const ushort StripOffsetsTag = 0x0111;
    public const ushort OrientationTag = 0x0112;
    public const ushort StripByteCountsTag = 0x0117;
    public const ushort XResolutionTag = 0x011A;
    public const ushort YResolutionTag = 0x011B;
    public const ushort ResolutionUnitTag = 0x0128;
    public const ushort JpegInterchangeFormatTag = 0x0201;
    public const ushort JpegInterchangeFormatLengthTag = 0x0202;
    public const ushort ExifIfdPointerTag = 0x8769;
    public const ushort GpsIfdPointerTag = 0x8825;
    public const ushort PixelXDimensionTag = 0xA002;
    public const ushort PixelYDimensionTag = 0xA003;
    public const ushort InteroperabilityIfdPointerTag = 0xA005;

    public const ushort TypeShort = 3;
    public const ushort TypeLong = 4;
    public const ushort TypeRational = 5;

    private const ushort UnitInch = 2;
    private const ushort UnitCentimeter = 3;

    private const int HeaderSize = 8;
    private const int EntrySize = 12;
    private const int MaxChainedIfds = 16;

    /// <summary>The most strips of an image whose bytes are removed one by one: beyond, the span of all of them is removed.</summary>
    private const int MaxStripRanges = 4096;

    /// <summary>Determines whether the data is structurally valid TIFF-structured EXIF.</summary>
    /// <param name="data">The data.</param>
    /// <returns><see langword="true"/> if the data can be parsed.</returns>
    public static bool IsValid(ReadOnlySpan<byte> data) => ExifStructure.TryParse(data, out _, out _);

    /// <summary>Reads the orientation tag of IFD0.</summary>
    /// <param name="data">The EXIF data.</param>
    /// <returns>
    /// The orientation, or <see langword="null"/> when the TIFF header or IFD0 is malformed, the tag is absent, or its value
    /// is not 1 to 8 (decoders then keep <see cref="ExifOrientation.TopLeft"/>).
    /// </returns>
    public static ExifOrientation? ReadOrientation(ReadOnlySpan<byte> data)
    {
        // The tag is in IFD0: the directories it links to (the thumbnail, the Exif, GPS and Interoperability IFDs) are not
        // read, so that a thumbnail pointer or a GPS tag that a writer damaged does not lose the orientation
        if (!ExifStructure.TryParse(data, out var structure, out _, firstDirectoryOnly: true))
            return null;

        var entry = ExifStructure.Find(structure.Ifd0, OrientationTag);
        if (entry is null || entry.Value.Count != 1 || !structure.TryReadUnsigned(data, entry.Value, out var value))
            return null;

        return value is >= 1 and <= 8 ? (ExifOrientation)value : null;
    }

    /// <summary>Determines whether IFD0 has an orientation tag, whatever its value.</summary>
    /// <param name="data">The EXIF data.</param>
    /// <returns><see langword="true"/> if the data is valid and IFD0 contains tag 0x0112.</returns>
    public static bool HasOrientationTag(ReadOnlySpan<byte> data)
        => ExifStructure.TryParse(data, out var structure, out _) && ExifStructure.Find(structure.Ifd0, OrientationTag) is not null;

    /// <summary>Reads the <c>PixelXDimension</c>/<c>PixelYDimension</c> tags of the Exif IFD.</summary>
    /// <param name="data">The EXIF data.</param>
    /// <returns>The dimensions; each is <see langword="null"/> when absent or unreadable.</returns>
    public static (uint? Width, uint? Height) ReadPixelDimensions(ReadOnlySpan<byte> data)
    {
        if (!ExifStructure.TryParse(data, out var structure, out _) || structure.ExifIfd is null)
            return (null, null);

        return (Read(structure, data, PixelXDimensionTag), Read(structure, data, PixelYDimensionTag));

        static uint? Read(ExifStructure structure, ReadOnlySpan<byte> data, ushort tag)
        {
            var entry = ExifStructure.Find(structure.ExifIfd!, tag);
            return entry is { Count: 1 } && structure.TryReadUnsigned(data, entry.Value, out var value) ? value : null;
        }
    }

    /// <summary>Determines whether the data contains a thumbnail directory (IFD1).</summary>
    /// <param name="data">The EXIF data.</param>
    /// <returns><see langword="true"/> if IFD0 links to another IFD.</returns>
    public static bool HasThumbnail(ReadOnlySpan<byte> data) => ExifStructure.TryParse(data, out var structure, out _) && structure.Ifd1 is not null;

    /// <summary>Creates a minimal little-endian EXIF block containing only the orientation tag.</summary>
    /// <param name="orientation">The orientation.</param>
    /// <returns>The TIFF-structured data (26 bytes).</returns>
    public static byte[] CreateMinimal(ExifOrientation orientation)
    {
        var result = new byte[HeaderSize + 2 + EntrySize + 4];
        "II*\0"u8.CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), OrientationTag);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(12), TypeShort);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(14), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(18), (ushort)orientation);

        // Next IFD offset (bytes 22-25) stays 0
        return result;
    }

    /// <summary>Rewrites EXIF data for serialization or after a geometry change.</summary>
    /// <param name="data">The source EXIF data. It is not modified.</param>
    /// <param name="orientation">The authoritative orientation to store, or <see langword="null"/> to keep the stored tag unchanged.</param>
    /// <param name="pixelSize">The image dimensions to store in existing dimension tags, or <see langword="null"/> to keep them.</param>
    /// <param name="removeThumbnail"><see langword="true"/> to unlink IFD1 and zero its thumbnail bytes.</param>
    /// <param name="format">The format reported if the data is malformed.</param>
    /// <param name="resolution">The resolution to store when IFD0 has one, or <see langword="null"/> to keep the stored one.</param>
    /// <returns>The rewritten data (a new array).</returns>
    /// <exception cref="InvalidImageContentException">The data is not valid TIFF-structured EXIF, or its first directory has no room for the orientation or the resolution.</exception>
    public static byte[] Rewrite(ReadOnlySpan<byte> data, ExifOrientation? orientation, Size? pixelSize, bool removeThumbnail, ImageFormat format = ImageFormat.Unknown, ImageResolution? resolution = null)
    {
        if (!ExifStructure.TryParse(data, out var structure, out var error))
            throw new InvalidImageContentException("The EXIF profile is malformed: " + error, format);

        return RewriteCore(data, structure, orientation, pixelSize, removeThumbnail, format, resolution);
    }

    /// <summary>Rewrites EXIF data after a geometry change, parsing it once: its dimension tags are updated and its thumbnail is removed.</summary>
    /// <param name="data">The source EXIF data. It is not modified.</param>
    /// <param name="pixelSize">The image dimensions to store in existing dimension tags.</param>
    /// <param name="normalizeOrientation"><see langword="true"/> to rewrite an existing orientation tag to <see cref="ExifOrientation.TopLeft"/>.</param>
    /// <returns>The rewritten data (a new array), or <see langword="null"/> when the data is malformed.</returns>
    public static byte[]? RewriteGeometry(ReadOnlySpan<byte> data, Size pixelSize, bool normalizeOrientation)
    {
        if (!ExifStructure.TryParse(data, out var structure, out _))
            return null;

        ExifOrientation? orientation = normalizeOrientation && ExifStructure.Find(structure.Ifd0, OrientationTag) is not null ? ExifOrientation.TopLeft : null;
        return RewriteCore(data, structure, orientation, pixelSize, removeThumbnail: true, ImageFormat.Unknown, resolution: null);
    }

    private static byte[] RewriteCore(ReadOnlySpan<byte> data, ExifStructure structure, ExifOrientation? orientation, Size? pixelSize, bool removeThumbnail, ImageFormat format, ImageResolution? resolution)
    {
        var result = data.ToArray();
        var length = result.Length;
        var span = result.AsSpan();

        if (pixelSize is { } size)
        {
            PatchDimension(span, structure, structure.Ifd0, ImageWidthTag, size.Width);
            PatchDimension(span, structure, structure.Ifd0, ImageLengthTag, size.Height);
            if (structure.ExifIfd is not null)
            {
                PatchDimension(span, structure, structure.ExifIfd, PixelXDimensionTag, size.Width);
                PatchDimension(span, structure, structure.ExifIfd, PixelYDimensionTag, size.Height);
            }
        }

        if (removeThumbnail && structure.Ifd1 is not null)
        {
            length = RemoveThumbnail(span, structure, length);
        }

        if (length != result.Length)
        {
            result = result.AsSpan(0, length).ToArray();
        }

        var missing = new List<NewEntry>();
        if (resolution is not null)
        {
            result = SetResolution(result, structure, missing, resolution);
        }

        if (orientation is { } value)
        {
            // Without the tag, the orientation is TopLeft: a directory that is full needs no tag to say so
            var isImplied = value == ExifOrientation.TopLeft && structure.Ifd0.Entries.Count == ushort.MaxValue && ExifStructure.Find(structure.Ifd0, OrientationTag) is null;
            if (!isImplied)
            {
                SetEntry(result, structure, missing, new NewEntry(OrientationTag, TypeShort, (uint)value));
            }
        }

        return missing.Count > 0 ? AppendIfd0(result, structure, missing, format) : result;
    }

    /// <summary>
    /// Makes the resolution of IFD0 agree with the one of the image. A directory without resolution stays without one, and a
    /// value that is the resolution of the image to the precision of the formats that count the pixels per meter is kept.
    /// </summary>
    private static byte[] SetResolution(byte[] data, ExifStructure structure, List<NewEntry> missing, ImageResolution resolution)
    {
        if (ExifStructure.Find(structure.Ifd0, XResolutionTag) is null && ExifStructure.Find(structure.Ifd0, YResolutionTag) is null)
            return data;

        if (IsSameResolution(ReadResolution(data, structure), resolution) || ToRational(resolution.HorizontalDpi) is not { } horizontal || ToRational(resolution.VerticalDpi) is not { } vertical)
            return data;

        // The current values are left alone, since other entries can share their bytes
        var offset = (data.Length + 1) & ~1;
        var result = new byte[offset + 16];
        data.CopyTo(result, 0);
        structure.WriteUInt32(result, offset, horizontal.Numerator);
        structure.WriteUInt32(result, offset + 4, horizontal.Denominator);
        structure.WriteUInt32(result, offset + 8, vertical.Numerator);
        structure.WriteUInt32(result, offset + 12, vertical.Denominator);
        SetEntry(result, structure, missing, new NewEntry(XResolutionTag, TypeRational, (uint)offset));
        SetEntry(result, structure, missing, new NewEntry(YResolutionTag, TypeRational, (uint)offset + 8));
        SetEntry(result, structure, missing, new NewEntry(ResolutionUnitTag, TypeShort, UnitInch));
        return result;
    }

    /// <summary>Reads the resolution of IFD0 (<c>XResolution</c>, <c>YResolution</c> and <c>ResolutionUnit</c>).</summary>
    /// <param name="data">The EXIF data.</param>
    /// <returns>The resolution, or <see langword="null"/> when the data is malformed, a density is absent or zero, or the unit is not the inch or the centimeter.</returns>
    public static ImageResolution? ReadResolution(ReadOnlySpan<byte> data)
        => ExifStructure.TryParse(data, out var structure, out _) ? ReadResolution(data, structure) : null;

    /// <summary>Determines whether EXIF data gives a resolution, to the precision of the formats that count the pixels per meter.</summary>
    /// <param name="data">The EXIF data.</param>
    /// <param name="resolution">The resolution.</param>
    /// <returns><see langword="true"/> if IFD0 stores the resolution.</returns>
    public static bool HasResolution(ReadOnlySpan<byte> data, ImageResolution resolution) => IsSameResolution(ReadResolution(data), resolution);

    private static ImageResolution? ReadResolution(ReadOnlySpan<byte> data, ExifStructure structure)
    {
        // The inch is the default unit (TIFF 6.0 and Exif 3.0, ResolutionUnit)
        uint unit = UnitInch;
        if (ExifStructure.Find(structure.Ifd0, ResolutionUnitTag) is { } unitEntry && (unitEntry.Count != 1 || !structure.TryReadUnsigned(data, unitEntry, out unit)))
            return null;

        if (unit is not (UnitInch or UnitCentimeter) || ReadDensity(data, structure, XResolutionTag) is not { } horizontal || ReadDensity(data, structure, YResolutionTag) is not { } vertical)
            return null;

        var scale = unit == UnitCentimeter ? ResolutionConversion.CentimetersPerInch : 1;
        return new ImageResolution(horizontal * scale, vertical * scale);

        static double? ReadDensity(ReadOnlySpan<byte> data, ExifStructure structure, ushort tag)
        {
            if (ExifStructure.Find(structure.Ifd0, tag) is not { Type: TypeRational, Count: 1 } entry)
                return null;

            var numerator = structure.ReadUInt32(data, entry.ValueOffset);
            var denominator = structure.ReadUInt32(data, entry.ValueOffset + 4);
            return numerator == 0 || denominator == 0 ? null : numerator / (double)denominator;
        }
    }

    private static bool IsSameResolution(ImageResolution? left, ImageResolution right)
    {
        return left is not null && IsSameDensity(left.HorizontalDpi, right.HorizontalDpi) && IsSameDensity(left.VerticalDpi, right.VerticalDpi);

        // Half a pixel per meter is what rounding to a whole number of them can change. A fraction of 32-bit integers has less
        // precision than that for the densities that are out of the range of any device
        static bool IsSameDensity(double left, double right) => Math.Abs(left - right) <= Math.Max(Math.Min(0.5001 * ResolutionConversion.MetersPerInch, right / 1000), right * 1e-8);
    }

    /// <summary>Gets a density as a RATIONAL value, or <see langword="null"/> when it is out of its range.</summary>
    private static (uint Numerator, uint Denominator)? ToRational(double dpi)
    {
        if (Math.Floor(dpi) == dpi && dpi <= uint.MaxValue)
            return ((uint)dpi, 1);

        foreach (var denominator in (ReadOnlySpan<uint>)[ResolutionConversion.TiffResolutionDenominator, 1000, 100, 10, 1])
        {
            var numerator = Math.Round(dpi * denominator, MidpointRounding.AwayFromZero);
            if (numerator is >= 1000 and <= uint.MaxValue)
                return ((uint)numerator, denominator);
        }

        var inverse = Math.Round(1 / dpi * 1000, MidpointRounding.AwayFromZero);
        return inverse is >= 1 and <= uint.MaxValue ? (1000, (uint)inverse) : null;
    }

    private static void PatchDimension(Span<byte> data, ExifStructure structure, IfdInfo ifd, ushort tag, int value)
    {
        var found = ExifStructure.Find(ifd, tag);
        if (found is not { } entry)
            return;

        var type = value <= ushort.MaxValue && entry.Type == TypeShort ? TypeShort : TypeLong;
        structure.WriteUInt16(data, entry.EntryOffset + 2, type);
        structure.WriteUInt32(data, entry.EntryOffset + 4, 1);
        data.Slice(entry.EntryOffset + 8, 4).Clear();
        if (type == TypeShort)
        {
            structure.WriteUInt16(data, entry.EntryOffset + 8, (ushort)value);
        }
        else
        {
            structure.WriteUInt32(data, entry.EntryOffset + 8, (uint)value);
        }
    }

    private static int RemoveThumbnail(Span<byte> data, ExifStructure structure, int length)
    {
        var ifd1 = structure.Ifd1;
        var ranges = new List<(int Start, int End)>();

        // IFD1 and every IFD chained after it (the previews some cameras add): their images, their out-of-line values, then
        // the IFD itself
        for (var current = ifd1; current is not null; current = current.Next)
        {
            AddImageRanges(data, structure, current, ranges, length);
            foreach (var entry in current.Entries)
            {
                if (entry.ValueByteCount > 4)
                {
                    AddRange(ranges, (uint)entry.ValueOffset, (uint)entry.ValueByteCount, length);
                }
            }

            AddRange(ranges, (uint)current.Offset, (uint)(2 + (current.Entries.Count * EntrySize) + 4), length);
        }

        // The offsets come from the file: the bytes that IFD0 or the Exif/GPS/Interop directories also use are kept
        ranges = ExifStructure.Merge(ranges);
        foreach (var (start, end) in Subtract(ranges, structure.LiveRanges))
        {
            data[start..end].Clear();
        }

        // Unlink IFD1
        structure.WriteUInt32(data, structure.Ifd0.Offset + 2 + (structure.Ifd0.Entries.Count * EntrySize), 0);

        // Drop zeroed bytes at the end of the data (the usual layout stores the thumbnail last)
        for (var i = ranges.Count - 1; i >= 0; i--)
        {
            if (ranges[i].End >= length && ranges[i].Start < length)
            {
                length = Math.Max(ranges[i].Start, HeaderSize);
            }
        }

        // Never cut into live structures: IFD0 and the Exif/GPS/Interop directories must remain inside the data
        return Math.Max(length, structure.LiveEnd);
    }

    /// <summary>Gets the parts of ranges that are in none of the ranges to keep. Both lists are merged: sorted, without two ranges that touch each other.</summary>
    internal static List<(int Start, int End)> Subtract(IReadOnlyList<(int Start, int End)> ranges, IReadOnlyList<(int Start, int End)> kept)
    {
        var result = new List<(int Start, int End)>();
        var index = 0;
        foreach (var (start, end) in ranges)
        {
            var position = start;
            for (; index < kept.Count && kept[index].Start < end; index++)
            {
                if (kept[index].Start > position)
                {
                    result.Add((position, kept[index].Start));
                }

                position = Math.Max(position, kept[index].End);

                // This one can also cover the start of the next range
                if (position >= end)
                    break;
            }

            if (position < end)
            {
                result.Add((position, end));
            }
        }

        return result;
    }

    /// <summary>
    /// Adds the bytes of the image of an IFD: a JPEG interchange format, or the strips of an uncompressed image. Beyond
    /// <see cref="MaxStripRanges"/> strips, the bytes from the first strip to the end of the last one are added at once. An
    /// image without a usable length can hold any byte after its start: the bytes up to the end of the data are added, and the
    /// caller keeps those the other directories use.
    /// </summary>
    private static void AddImageRanges(Span<byte> data, ExifStructure structure, IfdInfo ifd, List<(int Start, int End)> ranges, int length)
    {
        if (ExifStructure.Find(ifd, JpegInterchangeFormatTag) is { Count: 1 } jpegOffset && structure.TryReadUnsigned(data, jpegOffset, out var start))
        {
            uint size = 0;
            if (ExifStructure.Find(ifd, JpegInterchangeFormatLengthTag) is { Count: 1 } jpegLength)
            {
                _ = structure.TryReadUnsigned(data, jpegLength, out size);
            }

            AddRange(ranges, start, size is 0 ? uint.MaxValue : size, length);
        }

        var stripOffsets = ExifStructure.Find(ifd, StripOffsetsTag);
        var stripCounts = ExifStructure.Find(ifd, StripByteCountsTag);
        // The strips are BYTE, SHORT or LONG values: their count is then bounded by the data, which holds them. An entry of
        // another type has no value to read, whatever its count (up to 4 billion)
        if (stripOffsets is not { Type: 1 or TypeShort or TypeLong } offsetsEntry)
            return;

        var sizes = stripCounts is { Type: 1 or TypeShort or TypeLong } countsEntry && countsEntry.Count == offsetsEntry.Count ? countsEntry : (IfdEntry?)null;
        var first = ulong.MaxValue;
        ulong end = 0;
        var stripCount = (int)offsetsEntry.Count;
        for (var i = 0; i < stripCount; i++)
        {
            uint stripSize = uint.MaxValue;
            if (!structure.TryReadUnsigned(data, offsetsEntry, out var stripStart, i) || (sizes is { } sizesEntry && !structure.TryReadUnsigned(data, sizesEntry, out stripSize, i)))
                continue;

            // An offset that cannot be the one of an image does not start the bytes to remove
            if (stripStart < HeaderSize)
                continue;

            if (sizes is not null && stripCount <= MaxStripRanges)
            {
                AddRange(ranges, stripStart, stripSize, length);
            }
            else if (stripSize > 0)
            {
                first = Math.Min(first, stripStart);
                end = Math.Max(end, (ulong)stripStart + stripSize);
            }
        }

        if (first < end)
        {
            AddRange(ranges, (uint)Math.Min(first, uint.MaxValue), (uint)Math.Min(end - first, uint.MaxValue), length);
        }
    }

    private static void AddRange(List<(int Start, int End)> ranges, uint start, uint size, int length)
    {
        if (start < HeaderSize || start >= length || size == 0)
            return;

        ExifStructure.AddRange(ranges, (int)start, (int)Math.Min((ulong)start + size, (ulong)length));
    }

    /// <summary>Sets the value of a tag of IFD0: in its entry, or in <paramref name="missing"/> when IFD0 has none.</summary>
    private static void SetEntry(Span<byte> data, ExifStructure structure, List<NewEntry> missing, NewEntry value)
    {
        if (ExifStructure.Find(structure.Ifd0, value.Tag) is { } entry)
        {
            WriteEntry(data, structure, entry.EntryOffset, value);
        }
        else
        {
            missing.Add(value);
        }
    }

    /// <summary>Writes an entry of one value. The entry is 12 bytes whatever its original type.</summary>
    private static void WriteEntry(Span<byte> data, ExifStructure structure, int position, NewEntry entry)
    {
        data.Slice(position, EntrySize).Clear();
        structure.WriteUInt16(data, position, entry.Tag);
        structure.WriteUInt16(data, position + 2, entry.Type);
        structure.WriteUInt32(data, position + 4, 1);
        if (entry.Type == TypeShort)
        {
            structure.WriteUInt16(data, position + 8, (ushort)entry.Value);
        }
        else
        {
            structure.WriteUInt32(data, position + 8, entry.Value);
        }
    }

    /// <summary>Appends a copy of IFD0 with more entries. The original one stays in the data, unused.</summary>
    private static byte[] AppendIfd0(ReadOnlySpan<byte> data, ExifStructure structure, List<NewEntry> added, ImageFormat format)
    {
        var ifd0 = structure.Ifd0;
        var newOffset = (data.Length + 1) & ~1; // IFD offsets are word-aligned
        var entryCount = ifd0.Entries.Count + added.Count;
        if (entryCount > ushort.MaxValue)
            throw new InvalidImageContentException(string.Create(CultureInfo.InvariantCulture, $"The EXIF profile cannot store the metadata of the image: its first directory has {ifd0.Entries.Count} entries, and a directory has at most 65,535."), format);

        var result = new byte[newOffset + 2 + (entryCount * EntrySize) + 4];
        data.CopyTo(result);
        var span = result.AsSpan();

        structure.WriteUInt32(span, 4, (uint)newOffset);
        structure.WriteUInt16(span, newOffset, (ushort)entryCount);
        var position = newOffset + 2;
        added.Sort(static (left, right) => left.Tag.CompareTo(right.Tag));
        var next = 0;
        foreach (var entry in ifd0.Entries)
        {
            for (; next < added.Count && entry.Tag > added[next].Tag; next++)
            {
                WriteEntry(span, structure, position, added[next]);
                position += EntrySize;
            }

            // Values stored out of line keep their offsets; inline values are copied with the entry
            data.Slice(entry.EntryOffset, EntrySize).CopyTo(span[position..]);
            position += EntrySize;
        }

        for (; next < added.Count; next++)
        {
            WriteEntry(span, structure, position, added[next]);
            position += EntrySize;
        }

        // Keep the link to IFD1 as stored in the (possibly patched) original IFD0
        var nextOffsetPosition = ifd0.Offset + 2 + (ifd0.Entries.Count * EntrySize);
        data.Slice(nextOffsetPosition, 4).CopyTo(span[position..]);
        return result;
    }

    /// <summary>An entry of one value to store in IFD0.</summary>
    /// <param name="Tag">The tag.</param>
    /// <param name="Type">The type of the value.</param>
    /// <param name="Value">The value, or its offset when it does not fit the entry.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct NewEntry(ushort Tag, ushort Type, uint Value);

    internal static int GetTypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1, // BYTE, ASCII, SBYTE, UNDEFINED
        3 or 8 => 2, // SHORT, SSHORT
        4 or 9 or 11 or 13 => 4, // LONG, SLONG, FLOAT, IFD
        5 or 10 or 12 => 8, // RATIONAL, SRATIONAL, DOUBLE
        _ => 0, // Unknown types are skipped by readers (TIFF 6.0)
    };

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct IfdEntry(ushort Tag, ushort Type, uint Count, int EntryOffset, int ValueOffset)
    {
        public long ValueByteCount => (long)GetTypeSize(Type) * Count;
    }

    internal sealed class IfdInfo(int offset, List<IfdEntry> entries)
    {
        public int Offset { get; } = offset;

        public List<IfdEntry> Entries { get; } = entries;

        public IfdInfo? Next { get; set; }

        public int End => Offset + 2 + (Entries.Count * EntrySize) + 4;
    }

    internal sealed class ExifStructure
    {
        private ExifStructure(bool bigEndian, IfdInfo ifd0)
        {
            BigEndian = bigEndian;
            Ifd0 = ifd0;
        }

        public bool BigEndian { get; }

        public IfdInfo Ifd0 { get; }

        public IfdInfo? Ifd1 => Ifd0.Next;

        public IfdInfo? ExifIfd { get; private set; }

        public IfdInfo? GpsIfd { get; private set; }

        public IfdInfo? InteroperabilityIfd { get; private set; }

        /// <summary>Gets the end of the last byte used by IFD0 and the Exif/GPS/Interop directories, including their out-of-line values.</summary>
        public int LiveEnd => LiveRanges[^1].End;

        /// <summary>
        /// Gets the bytes used by IFD0 and the Exif/GPS/Interop directories, including their out-of-line values: sorted ranges
        /// that neither overlap nor touch. They are computed when they are first read: only the removal of a thumbnail needs them.
        /// </summary>
        public IReadOnlyList<(int Start, int End)> LiveRanges => field ??= GetLiveRanges();

        /// <summary>Parses the directories of EXIF data.</summary>
        /// <param name="data">The EXIF data, from the TIFF header.</param>
        /// <param name="structure">The directories.</param>
        /// <param name="error">The reason the data is invalid.</param>
        /// <param name="firstDirectoryOnly"><see langword="true"/> to read IFD0 only, without the directories it links to (IFD1, Exif, GPS, Interoperability).</param>
        /// <returns><see langword="true"/> if the directories are valid.</returns>
        public static bool TryParse(ReadOnlySpan<byte> data, [NotNullWhen(true)] out ExifStructure? structure, [NotNullWhen(false)] out string? error, bool firstDirectoryOnly = false)
        {
            structure = null;
            if (data.Length < HeaderSize)
            {
                error = "the data is shorter than a TIFF header.";
                return false;
            }

            bool bigEndian;
            if (data[0] == 'I' && data[1] == 'I' && data[2] == 0x2A && data[3] == 0)
            {
                bigEndian = false;
            }
            else if (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 0x2A)
            {
                bigEndian = true;
            }
            else
            {
                error = "the TIFF header is missing (expected 'II*\\0' or 'MM\\0*'; EXIF data must not include the 'Exif\\0\\0' prefix).";
                return false;
            }

            var visited = new HashSet<int>();
            var ifd0Offset = ReadUInt32(data, 4, bigEndian);
            if (!TryReadIfd(data, ifd0Offset, bigEndian, visited, out var ifd0, out error))
                return false;

            var result = new ExifStructure(bigEndian, ifd0);
            if (!firstDirectoryOnly && !TryReadLinkedDirectories(data, result, bigEndian, visited, out error))
                return false;

            structure = result;
            error = null;
            return true;
        }

        private static bool TryReadLinkedDirectories(ReadOnlySpan<byte> data, ExifStructure result, bool bigEndian, HashSet<int> visited, [NotNullWhen(false)] out string? error)
        {
            var ifd0 = result.Ifd0;

            // IFD chain (IFD1 is the thumbnail directory)
            var current = ifd0;
            for (var i = 0; i < MaxChainedIfds; i++)
            {
                var next = ReadUInt32(data, current.Offset + 2 + (current.Entries.Count * EntrySize), bigEndian);
                if (next == 0)
                    break;

                if (!TryReadIfd(data, next, bigEndian, visited, out var nextIfd, out error))
                    return false;

                current.Next = nextIfd;
                current = nextIfd;
                if (i == MaxChainedIfds - 1)
                {
                    error = "the IFD chain is too long.";
                    return false;
                }
            }

            if (!result.TryReadSubIfd(data, ifd0, ExifIfdPointerTag, visited, out var exifIfd, out error))
                return false;

            result.ExifIfd = exifIfd;
            if (!result.TryReadSubIfd(data, ifd0, GpsIfdPointerTag, visited, out var gpsIfd, out error))
                return false;

            result.GpsIfd = gpsIfd;
            if (exifIfd is not null)
            {
                if (!result.TryReadSubIfd(data, exifIfd, InteroperabilityIfdPointerTag, visited, out var interopIfd, out error))
                    return false;

                result.InteroperabilityIfd = interopIfd;
            }

            error = null;
            return true;
        }

        private List<(int Start, int End)> GetLiveRanges()
        {
            var ranges = new List<(int Start, int End)>();
            foreach (var live in (ReadOnlySpan<IfdInfo?>)[Ifd0, ExifIfd, GpsIfd, InteroperabilityIfd])
            {
                if (live is null)
                    continue;

                AddRange(ranges, live.Offset, live.End);
                foreach (var entry in live.Entries)
                {
                    if (entry.ValueByteCount > 4)
                    {
                        AddRange(ranges, entry.ValueOffset, (int)(entry.ValueOffset + entry.ValueByteCount));
                    }
                }
            }

            return Merge(ranges);
        }

        /// <summary>
        /// Adds a range to a list that <see cref="Merge"/> then sorts and merges. A range that starts inside the last one, or
        /// where it ends, extends it: writers store the values of a directory one after the other, so the list stays short.
        /// </summary>
        internal static void AddRange(List<(int Start, int End)> ranges, int start, int end)
        {
            if (ranges.Count > 0 && ranges[^1] is var last && start >= last.Start && start <= last.End)
            {
                ranges[^1] = (last.Start, Math.Max(last.End, end));
            }
            else
            {
                ranges.Add((start, end));
            }
        }

        internal static List<(int Start, int End)> Merge(List<(int Start, int End)> ranges)
        {
            ranges.Sort();
            var result = new List<(int Start, int End)>(ranges.Count);
            foreach (var range in ranges)
            {
                if (result.Count > 0 && range.Start <= result[^1].End)
                {
                    result[^1] = (result[^1].Start, Math.Max(result[^1].End, range.End));
                }
                else
                {
                    result.Add(range);
                }
            }

            return result;
        }

        public static IfdEntry? Find(IfdInfo ifd, ushort tag)
        {
            foreach (var entry in ifd.Entries)
            {
                if (entry.Tag == tag)
                    return entry;
            }

            return null;
        }

        /// <summary>Reads element <paramref name="index"/> of a BYTE, SHORT or LONG entry.</summary>
        public bool TryReadUnsigned(ReadOnlySpan<byte> data, IfdEntry entry, out uint value, int index = 0)
        {
            value = 0;
            if (index < 0 || index >= entry.Count)
                return false;

            var size = GetTypeSize(entry.Type);
            var position = (long)entry.ValueOffset + ((long)index * size);
            switch (entry.Type)
            {
                case 1:
                    value = data[(int)position];
                    return true;
                case TypeShort:
                    value = BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[(int)position..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[(int)position..]);
                    return true;
                case TypeLong:
                    value = ReadUInt32(data, (int)position, BigEndian);
                    return true;
                default:
                    return false;
            }
        }

        public void WriteUInt16(Span<byte> data, int offset, ushort value)
        {
            if (BigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(data[offset..], value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], value);
            }
        }

        public void WriteUInt32(Span<byte> data, int offset, uint value)
        {
            if (BigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(data[offset..], value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
            }
        }

        private bool TryReadSubIfd(ReadOnlySpan<byte> data, IfdInfo parent, ushort pointerTag, HashSet<int> visited, out IfdInfo? ifd, [NotNullWhen(false)] out string? error)
        {
            ifd = null;
            error = null;
            if (Find(parent, pointerTag) is not { } pointer)
                return true;

            if (pointer.Count != 1 || (pointer.Type is not (TypeLong or 13)) || !TryReadUnsigned(data, pointer with { Type = TypeLong }, out var offset))
            {
                error = string.Create(CultureInfo.InvariantCulture, $"the IFD pointer tag 0x{pointerTag:X4} is invalid.");
                return false;
            }

            if (!TryReadIfd(data, offset, BigEndian, visited, out var result, out error))
                return false;

            ifd = result;
            return true;
        }

        private static bool TryReadIfd(ReadOnlySpan<byte> data, uint offset, bool bigEndian, HashSet<int> visited, [NotNullWhen(true)] out IfdInfo? ifd, [NotNullWhen(false)] out string? error)
        {
            ifd = null;
            if (offset < HeaderSize || offset > (uint)(data.Length - 2))
            {
                error = string.Create(CultureInfo.InvariantCulture, $"the IFD offset {offset} is outside the data.");
                return false;
            }

            var start = (int)offset;
            if (!visited.Add(start))
            {
                error = string.Create(CultureInfo.InvariantCulture, $"the IFD at offset {offset} is referenced more than once (cycle).");
                return false;
            }

            var count = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[start..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[start..]);
            var end = (long)start + 2 + ((long)count * EntrySize) + 4;
            if (end > data.Length)
            {
                error = string.Create(CultureInfo.InvariantCulture, $"the IFD at offset {offset} ({count} entries) exceeds the data.");
                return false;
            }

            var entries = new List<IfdEntry>(count);
            for (var i = 0; i < count; i++)
            {
                var entryOffset = start + 2 + (i * EntrySize);
                var tag = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[entryOffset..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[entryOffset..]);
                var type = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[(entryOffset + 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[(entryOffset + 2)..]);
                var valueCount = ReadUInt32(data, entryOffset + 4, bigEndian);
                var byteCount = (long)GetTypeSize(type) * valueCount;
                var valueOffset = entryOffset + 8;
                if (byteCount > 4)
                {
                    var outOfLine = ReadUInt32(data, entryOffset + 8, bigEndian);
                    if (outOfLine < HeaderSize || outOfLine + byteCount > data.Length)
                    {
                        error = string.Create(CultureInfo.InvariantCulture, $"the value of tag 0x{tag:X4} ({byteCount} bytes at offset {outOfLine}) is outside the data.");
                        return false;
                    }

                    valueOffset = (int)outOfLine;
                }

                entries.Add(new IfdEntry(tag, type, valueCount, entryOffset, valueOffset));
            }

            ifd = new IfdInfo(start, entries);
            error = null;
            return true;
        }

        public uint ReadUInt32(ReadOnlySpan<byte> data, int offset) => ReadUInt32(data, offset, BigEndian);

        private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset, bool bigEndian)
            => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}
