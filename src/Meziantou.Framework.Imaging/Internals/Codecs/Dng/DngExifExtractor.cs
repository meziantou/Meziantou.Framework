using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Builds the EXIF profile of a DNG file, or of a JPEG XR file, whose directories have the same layout: the EXIF and GPS IFDs
/// that IFD 0 points to (DNG prefers that location to the TIFF-EP tags of IFD 0, chapter 2) and the tags of IFD 0 that EXIF
/// keeps there (make, model, orientation, software, date, artist, copyright, description; more of them in a JPEG XR file),
/// copied into a little-endian TIFF structure of their own, as the EXIF data of other formats is.
/// </summary>
/// <remarks>
/// The values are copied with their type and count, in little-endian order. The directories the EXIF IFD points to (the
/// interoperability IFD, a maker note's offsets) are not followed: their pointers are left out, and a maker note keeps its
/// bytes. An EXIF or a GPS IFD that cannot be read is left out, and a DNG file has no EXIF profile when neither is left.
/// </remarks>
internal static class DngExifExtractor
{
    private const ushort InteroperabilityIfdTag = 40965;
    private const ushort GpsIfdTag = JpegXrFormat.TagGps;

    private static readonly ushort[] Ifd0Tags = [TiffFormat.ImageDescriptionTag, DngFormat.MakeTag, DngFormat.ModelTag, TiffFormat.OrientationTag, TiffFormat.SoftwareTag, 306, 315, 33432];

    /// <summary>Extracts the EXIF profile of a DNG file, or returns <see langword="null"/>.</summary>
    /// <param name="ifd0">The first directory of the file.</param>
    /// <param name="maxBytes">The largest profile that is built.</param>
    public static byte[]? TryExtract(TiffDirectory ifd0, long maxBytes)
        => TryExtract(ifd0, tag => Array.IndexOf(Ifd0Tags, tag) >= 0, requiresChild: true, maxBytes, out _);

    /// <summary>
    /// Extracts the EXIF profile of a JPEG XR file, or returns <see langword="null"/>. The tags of the first directory are
    /// enough: T.832 defines them without the EXIF data.
    /// </summary>
    /// <param name="ifd0">The first directory of the file.</param>
    /// <param name="maxBytes">The largest profile that is built.</param>
    /// <param name="excessiveLength">Receives the length of data that is too large for a profile, or 0.</param>
    public static byte[]? TryExtractJpegXr(TiffDirectory ifd0, long maxBytes, out long excessiveLength)
        => TryExtract(ifd0, JpegXrFormat.IsDescriptiveTag, requiresChild: false, maxBytes, out excessiveLength);

    private static byte[]? TryExtract(TiffDirectory ifd0, Func<ushort, bool> isIfd0Tag, bool requiresChild, long maxBytes, out long excessiveLength)
    {
        excessiveLength = 0;
        var children = new List<(ushort PointerTag, List<Entry> Entries)>();
        foreach (var tag in (ReadOnlySpan<ushort>)[TiffFormat.ExifIfdPointerTag, GpsIfdTag])
        {
            if (TryCopyChild(ifd0, tag, maxBytes, ref excessiveLength) is { } entries)
            {
                children.Add((tag, entries));
            }
        }

        if (children.Count == 0 && requiresChild)
            return null;

        try
        {
            if (Copy(ifd0, ifd0.Fields.ToArray().Where(field => isIfd0Tag(field.Tag)), maxBytes, ref excessiveLength) is not { } first)
                return null;

            if (first.Count == 0 && children.Count == 0)
                return null;

            // IFD 0 (with the pointers to the other directories), then these directories, each followed by its out-of-line values
            var length = 8 + GetLength(first, pointers: children.Count);
            var offsets = new long[children.Count];
            for (var i = 0; i < offsets.Length; i++)
            {
                offsets[i] = length;
                length += GetLength(children[i].Entries, pointers: 0);
            }

            if (length > maxBytes)
            {
                excessiveLength = length;
                return null;
            }

            var result = new byte[length];
            "II*\0"u8.CopyTo(result);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 8);
            for (var i = 0; i < offsets.Length; i++)
            {
                first.Add(new Entry(children[i].PointerTag, TiffFieldType.Long, 1, LittleEndian((uint)offsets[i])));
                WriteDirectory(result, (int)offsets[i], [.. children[i].Entries.OrderBy(entry => entry.Tag)]);
            }

            WriteDirectory(result, 8, [.. first.OrderBy(entry => entry.Tag)]);
            return result;
        }
        catch (InvalidImageContentException)
        {
            return null;
        }
    }

    /// <summary>Copies the directory that a tag of IFD 0 points to, or returns <see langword="null"/> when there is none that can be read.</summary>
    private static List<Entry>? TryCopyChild(TiffDirectory ifd0, ushort pointerTag, long maxBytes, ref long excessiveLength)
    {
        if (!ifd0.TryGetUnsigned(pointerTag, out var offset))
            return null;

        try
        {
            using var directory = TiffDirectory.Read(ifd0.Source, ifd0.Header, offset);
            return Copy(directory, directory.Fields.ToArray().Where(field => field.Tag is not (InteroperabilityIfdTag or GpsIfdTag or TiffFormat.ExifIfdPointerTag)), maxBytes, ref excessiveLength);
        }
        catch (InvalidImageContentException)
        {
            return null;
        }
    }

    private static long GetLength(List<Entry> entries, int pointers)
        => 2 + ((entries.Count + pointers) * 12L) + 4 + entries.Sum(entry => (long)Padded(entry.Values.Length));

    private static byte[] LittleEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static int Padded(int length) => length <= 4 ? 0 : (length + 1) & ~1;

    private static List<Entry>? Copy(TiffDirectory directory, IEnumerable<TiffField> fields, long maxBytes, ref long excessiveLength)
    {
        var entries = new List<Entry>();
        var total = 0L;
        foreach (var field in fields)
        {
            var size = TiffFieldTypes.GetSize(field.Type);
            if (size == 0 || field.Type is TiffFieldType.Long8 or TiffFieldType.SLong8 or TiffFieldType.Ifd8 or TiffFieldType.Ifd || field.Count > uint.MaxValue)
                continue;

            var length = TiffDirectory.GetValueLength(field);
            total += length;
            if (total > maxBytes)
            {
                excessiveLength = total;
                return null;
            }

            using var buffer = directory.ReadValues(field);
            var values = buffer.Span.ToArray();
            if (directory.Header.IsBigEndian)
            {
                // Each element of the numeric types, and both halves of a rational, in little-endian order
                var element = field.Type is TiffFieldType.Rational or TiffFieldType.SRational ? 4 : size;
                if (element > 1)
                {
                    for (var i = 0; i + element <= values.Length; i += element)
                    {
                        values.AsSpan(i, element).Reverse();
                    }
                }
            }

            entries.Add(new Entry(field.Tag, field.Type, (uint)field.Count, values));
        }

        return entries;
    }

    private static void WriteDirectory(byte[] data, int offset, List<Entry> entries)
    {
        var span = data.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)entries.Count);
        var valueOffset = offset + 2 + (entries.Count * 12) + 4;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var position = offset + 2 + (i * 12);
            BinaryPrimitives.WriteUInt16LittleEndian(span[position..], entry.Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(position + 2)..], (ushort)entry.Type);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(position + 4)..], entry.Count);
            if (entry.Values.Length <= 4)
            {
                entry.Values.CopyTo(span[(position + 8)..]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span[(position + 8)..], (uint)valueOffset);
                entry.Values.CopyTo(span[valueOffset..]);
                valueOffset += Padded(entry.Values.Length);
            }
        }

        // The next directory: none
        BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 2 + (entries.Count * 12))..], 0);
    }

    private sealed record Entry(ushort Tag, TiffFieldType Type, uint Count, byte[] Values);
}
