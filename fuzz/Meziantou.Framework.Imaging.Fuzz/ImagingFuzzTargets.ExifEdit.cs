using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The removal of the thumbnail of an EXIF block, which every edit of the pixels does: a TIFF structure. The result is valid
/// and has no thumbnail, IFD 0 and the Exif, GPS and interoperability directories keep every byte of their entries and of
/// their values, and removing the thumbnail again changes nothing. The orientation, the dimensions and the resolution that a
/// save stores in a block are read back, the other entries keep their values, and storing them again changes nothing.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] ExifEditTokens =>
    [
        "II*\0", "MM\0*", "\u0008\0\0\0", "\0\0\0\u0008", "\u0012\u0001", "\u0001\u0012", "\u0001\u0002", "\u0002\u0002", "\u0011\u0001", "\u0017\u0001", "\u0003\0", "\u0004\0", "\u0005\0", "\u001A\u0001", "\u001B\u0001", "\u0028\u0001", "\u0001\0\0\0",
    ];

    [FuzzTarget("imaging-exif-edit")]
    [FuzzSeedSource(nameof(GetExifEditSeeds))]
    [FuzzDictionary(nameof(ExifEditTokens))]
    internal static void ExifEditTarget(ReadOnlySpan<byte> data)
    {
        if (!ExifTiff.ExifStructure.TryParse(data, out var structure, out _))
            return;

        CheckExifSave(data, structure);
        CheckExifRemoval(data);
        CheckRangeSubtraction(data);
        var resized = ExifTiff.Rewrite(data, ExifTiff.HasOrientationTag(data) ? ExifOrientation.TopLeft : null, new Size(640, 70000), removeThumbnail: true);
        FuzzAssert.True(resized.AsSpan().SequenceEqual(ExifTiff.RewriteGeometry(data, new Size(640, 70000), normalizeOrientation: true)), "A resize does not rewrite the block as a save does");
        var result = ExifTiff.Rewrite(data, orientation: null, pixelSize: null, removeThumbnail: true);
        if (structure.Ifd1 is null)
        {
            FuzzAssert.True(data.SequenceEqual(result), "A block without thumbnail is changed");
            return;
        }

        // The link of IFD 0 to the thumbnail is the only live data that changes
        var expected = data.ToArray();
        var link = structure.Ifd0.End - 4;
        expected.AsSpan(link, 4).Clear();
        foreach (var (start, end) in structure.LiveRanges)
        {
            FuzzAssert.True(expected.AsSpan(start, end - start).SequenceEqual(result.AsSpan(start, end - start)), $"The live bytes {start} to {end} changed");
        }

        // The link may be a byte of another structure, whose meaning then changes with it
        if (ExifTiff.IsValid(result))
        {
            FuzzAssert.False(ExifTiff.HasThumbnail(result), "The thumbnail is still there");
            FuzzAssert.True(result.AsSpan().SequenceEqual(ExifTiff.Rewrite(result, orientation: null, pixelSize: null, removeThumbnail: true)), "A second removal changes the block");
        }
    }

    /// <summary>The bytes of the ranges of a thumbnail that no other structure uses are found in one walk, as they are one by one.</summary>
    private static void CheckRangeSubtraction(ReadOnlySpan<byte> data)
    {
        var lists = new List<(int Start, int End)>[] { [], [] };
        var expected = new int[][] { new int[300], new int[300] };
        for (var i = 0; i + 1 < Math.Min(data.Length, 64); i += 2)
        {
            var list = (data[i + 1] >> 7) & 1;
            var end = data[i] + 1 + (data[i + 1] % 40);
            lists[list].Add((data[i], end));
            for (int position = data[i]; position < end; position++)
            {
                expected[list][position] = 1;
            }
        }

        var actual = new int[300];
        foreach (var (start, end) in ExifTiff.Subtract(ExifTiff.ExifStructure.Merge(lists[0]), ExifTiff.ExifStructure.Merge(lists[1])))
        {
            FuzzAssert.True(start < end, "An empty range");
            for (var position = start; position < end; position++)
            {
                actual[position]++;
            }
        }

        for (var position = 0; position < actual.Length; position++)
        {
            FuzzAssert.Equal(expected[0][position] - (expected[0][position] & expected[1][position]), actual[position], $"The number of times the byte {position} is cleared");
        }
    }

    private static void CheckExifSave(ReadOnlySpan<byte> data, ExifTiff.ExifStructure structure)
    {
        var orientation = (ExifOrientation)((data[^1] % 8) + 1);
        var resolution = new ImageResolution((data[^1] * 1.37) + 0.5, 300);
        var result = ExifTiff.Rewrite(data, orientation, new Size(640, 70000), removeThumbnail: false, ImageFormat.Unknown, resolution);

        // The entries of a block whose structures share bytes change with the ones that are written
        if (HasSharedBytes(structure))
            return;

        FuzzAssert.True(ExifTiff.ExifStructure.TryParse(result, out var written, out var error), $"The saved block is not valid: {error}");
        FuzzAssert.Equal<ExifOrientation?>(orientation, ExifTiff.ReadOrientation(result), "The orientation");
        FuzzAssert.Equal(ExifTiff.HasThumbnail(data), ExifTiff.HasThumbnail(result), "The thumbnail");
        var hasResolution = ExifTiff.ExifStructure.Find(structure.Ifd0, ExifTiff.XResolutionTag) is not null || ExifTiff.ExifStructure.Find(structure.Ifd0, ExifTiff.YResolutionTag) is not null;
        FuzzAssert.Equal(hasResolution, ExifTiff.HasResolution(result, resolution), "The resolution");
        FuzzAssert.True(result.AsSpan().SequenceEqual(ExifTiff.Rewrite(result, orientation, new Size(640, 70000), removeThumbnail: false, ImageFormat.Unknown, resolution)), "A second save changes the block");

        foreach (var entry in structure.Ifd0.Entries)
        {
            if (entry.Tag is ExifTiff.OrientationTag or ExifTiff.XResolutionTag or ExifTiff.YResolutionTag or ExifTiff.ResolutionUnitTag or ExifTiff.ImageWidthTag or ExifTiff.ImageLengthTag)
                continue;

            var value = data.Slice(entry.ValueOffset, (int)entry.ValueByteCount);
            var isKept = false;
            foreach (var other in written.Ifd0.Entries)
            {
                isKept |= other.Tag == entry.Tag && other.Type == entry.Type && other.Count == entry.Count && value.SequenceEqual(result.AsSpan(other.ValueOffset, (int)other.ValueByteCount));
            }

            FuzzAssert.True(isKept, $"The entry 0x{entry.Tag:X4} changed");
        }
    }

    /// <summary>
    /// The resolution that an image only has from its EXIF data does not prevent a strict save, with the data or once it is
    /// removed: the formats that have a field for it store it, and the others drop it.
    /// </summary>
    private static void CheckExifRemoval(ReadOnlySpan<byte> data)
    {
        var builder = new DecodedMetadataBuilder(new InputResourceTracker(ImageResourceLimits.Default), ImageFormat.WebP);
        if (!builder.TryAdoptExif(data))
            return;

        var metadata = builder.Metadata.Clone();
        FuzzAssert.Equal(ExifTiff.ReadResolution(data), metadata.Resolution, "The resolution of the image");
        try
        {
            _ = MetadataWritePlan.Create(metadata, ImageFormat.WebP, MetadataHandling.Strict, new Size(640, 70000));
        }
        catch (InvalidImageContentException)
        {
            // A first directory of 65,535 entries has no room for the orientation
        }

        metadata.ExifProfile = null;
        metadata.Orientation = ExifOrientation.TopLeft;
        foreach (var format in (ReadOnlySpan<ImageFormat>)[ImageFormat.WebP, ImageFormat.Gif, ImageFormat.Png, ImageFormat.Jpeg])
        {
            var plan = MetadataWritePlan.Create(metadata, format, MetadataHandling.Strict, new Size(640, 70000));
            FuzzAssert.True(plan.Exif is null && (plan.Resolution is null || ReferenceEquals(plan.Resolution, metadata.Resolution)), "The metadata of an image whose EXIF data is removed");
        }
    }

    private static bool HasSharedBytes(ExifTiff.ExifStructure structure)
    {
        var ranges = new List<(long Start, long End)>();
        foreach (var directory in (ReadOnlySpan<ExifTiff.IfdInfo?>)[structure.Ifd0, structure.ExifIfd, structure.GpsIfd, structure.InteroperabilityIfd])
        {
            Add(directory);
        }

        for (var directory = structure.Ifd1; directory is not null; directory = directory.Next)
        {
            Add(directory);
        }

        ranges.Sort();
        for (var i = 1; i < ranges.Count; i++)
        {
            if (ranges[i].Start < ranges[i - 1].End)
                return true;
        }

        return false;

        void Add(ExifTiff.IfdInfo? directory)
        {
            if (directory is null)
                return;

            ranges.Add((directory.Offset, directory.End));
            ranges.AddRange(directory.Entries.Where(static entry => entry.ValueByteCount > 4).Select(static entry => ((long)entry.ValueOffset, entry.ValueOffset + entry.ValueByteCount)));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetExifEditSeeds()
    {
        // IFD 0: Make (9 bytes at 38), Orientation and a link to IFD 1 at 48, whose thumbnail (20 bytes) is at 78
        byte[] block =
        [
            .. "II*\0"u8, 8, 0, 0, 0,
            2, 0,
            0x0F, 0x01, 2, 0, 9, 0, 0, 0, 38, 0, 0, 0,
            0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0,
            48, 0, 0, 0,
            .. "CanonEOS\0\0"u8,
            2, 0,
            0x01, 0x02, 4, 0, 1, 0, 0, 0, 78, 0, 0, 0,
            0x02, 0x02, 4, 0, 1, 0, 0, 0, 20, 0, 0, 0,
            0, 0, 0, 0,
            .. "THUMBNAIL-THUMBNAIL!"u8,
        ];
        yield return ("thumbnail", block);

        // The thumbnail is where the value of Make is, then where IFD 0 is
        foreach (var offset in new byte[] { 38, 8, 20, 48 })
        {
            var overlapping = (byte[])block.Clone();
            overlapping[58] = offset;
            yield return ($"thumbnail-at-{offset}", overlapping);
        }

        // XResolution and YResolution (300 and 72) and ResolutionUnit, without orientation
        yield return ("resolution",
        [
            .. "MM\0*"u8, 0, 0, 0, 8,
            0, 3,
            0x01, 0x1A, 0, 5, 0, 0, 0, 1, 0, 0, 0, 50,
            0x01, 0x1B, 0, 5, 0, 0, 0, 1, 0, 0, 0, 58,
            0x01, 0x28, 0, 3, 0, 0, 0, 1, 0, 2, 0, 0,
            0, 0, 0, 0,
            0, 0, 1, 44, 0, 0, 0, 1,
            0, 0, 0, 72, 0, 0, 0, 1,
        ]);

        yield return ("minimal", ExifTiff.CreateMinimal(Metadata.ExifOrientation.RightTop));
    }
}
