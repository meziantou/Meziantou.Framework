using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.SnapshotTesting.Imaging;

/// <summary>Provides extension methods for <see cref="SnapshotComparerCollection"/> to compare image snapshots by their pixels.</summary>
public static class SnapshotComparerCollectionImageComparerExtensions
{
    // Every file extension of a format Meziantou.Framework.Imaging decodes
    private static readonly SnapshotType[] ImageTypes = [.. ImageFormatInfo.All.SelectMany(format => format.FileExtensions).Select(extension => SnapshotType.Create(extension)).Distinct()];

    extension(SnapshotComparerCollection comparers)
    {
        /// <summary>
        /// Registers the <see cref="ImageComparer"/> for the snapshots of every format <c>Meziantou.Framework.Imaging</c>
        /// decodes: PNG and APNG, JPEG, GIF, WebP, BMP, TIFF, ICO, CUR, ANI, QOI, TGA, PNM (PBM, PGM, PPM and PAM), AVIF,
        /// HEIC, JPEG XL, JPEG 2000, OpenEXR, Radiance HDR, PSD, DNG, DDS, DPX, Cineon and KTX 2.0, under each of their file extensions. The PNG comparer also compares the frames that
        /// <c>AddGifSerializer</c> and <c>AddIcoSerializer</c> write.
        /// </summary>
        /// <param name="settings">Optional image comparison settings. When <see langword="null"/>, exact pixel comparison is used.</param>
        public void AddImageComparer(ImageComparisonSettings? settings = null)
        {
            ArgumentNullException.ThrowIfNull(comparers);

            var comparer = settings is null ? ImageComparer.Instance : new ImageComparer(settings);
            foreach (var type in ImageTypes)
            {
                comparers.Set(type, comparer);
            }
        }
    }
}
