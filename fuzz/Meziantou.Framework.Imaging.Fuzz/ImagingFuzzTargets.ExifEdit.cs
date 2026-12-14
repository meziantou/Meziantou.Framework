using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The removal of the thumbnail of an EXIF block, which every edit of the pixels does: a TIFF structure. The result is valid
/// and has no thumbnail, IFD 0 and the Exif, GPS and interoperability directories keep every byte of their entries and of
/// their values, and removing the thumbnail again changes nothing.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] ExifEditTokens =>
    [
        "II*\0", "MM\0*", "\u0008\0\0\0", "\0\0\0\u0008", "\u0012\u0001", "\u0001\u0012", "\u0001\u0002", "\u0002\u0002", "\u0011\u0001", "\u0017\u0001", "\u0003\0", "\u0004\0", "\u0001\0\0\0",
    ];

    [FuzzTarget("imaging-exif-edit")]
    [FuzzSeedSource(nameof(GetExifEditSeeds))]
    [FuzzDictionary(nameof(ExifEditTokens))]
    internal static void ExifEditTarget(ReadOnlySpan<byte> data)
    {
        if (!ExifTiff.ExifStructure.TryParse(data, out var structure, out _))
            return;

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

        yield return ("minimal", ExifTiff.CreateMinimal(Metadata.ExifOrientation.RightTop));
    }
}
