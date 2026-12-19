using Meziantou.Framework.Pdf.Editing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfPage
{
    // A smaller image is not a scanned page
    private const int MinScanPixels = 100 * 100;

    private static readonly PdfName SMaskInData = PdfName.Create("SMaskInData");

    /// <summary>
    /// Compresses the scanned pages of the page as mixed raster content (MRC): each image that covers most of the page is
    /// replaced by a mask of its text at its resolution, compressed without loss (CCITT Group 4), and two images at a low
    /// resolution compressed with JPEG: the colors of the text, painted through the mask, over the paper and the pictures.
    /// The text stays sharp, and the file is often several times smaller than with the scan in one image.
    /// </summary>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfScanCompressionOptions.Default"/>.</param>
    /// <returns>The number of images replaced.</returns>
    /// <remarks>
    /// <para>
    /// An image is a scanned page when it is not inline, has no mask, has 8 bits per component (or is compressed with JPEG
    /// or JPEG 2000), and its bounding box covers at least <see cref="PdfScanCompressionOptions.MinPageCoverage"/> of the
    /// crop box. It is replaced only when it has text and when the three images are smaller than its data. The text is
    /// found by an adaptive threshold (Sauvola's method): the pixels darker than their neighborhood; the specks and the
    /// dark areas that fill a large box (the pictures) stay in the background.
    /// </para>
    /// <para>
    /// The text of the page (the invisible text that recognition adds) does not change. The image the page painted stays in
    /// the document when other placements paint it; otherwise <see cref="PdfDocument.Save(Stream, PdfSaveOptions?)"/> no
    /// longer writes it, and an incremental save keeps it in the earlier revision of the file.
    /// </para>
    /// </remarks>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public int CompressScannedImages(PdfScanCompressionOptions? options = null)
    {
        options ??= PdfScanCompressionOptions.Default;
        var crop = CropBox;
        var count = 0;
        foreach (var occurrence in GetImages())
        {
            if (!IsScan(occurrence, crop, options.MinPageCoverage))
                continue;

            using var decoded = occurrence.Decode();
            if (decoded is null)
                continue;

            // The resolution of the scan, from the size of its pixels on the page
            var matrix = occurrence.Matrix;
            var widthPoints = Math.Sqrt((matrix.A * matrix.A) + (matrix.B * matrix.B));
            var heightPoints = Math.Sqrt((matrix.C * matrix.C) + (matrix.D * matrix.D));
            if (!(widthPoints > 0) || !(heightPoints > 0))
                continue;

            var resolution = Math.Max(decoded.Width / widthPoints, decoded.Height / heightPoints) * 72;
            if (ScanCompressor.Split(decoded, resolution, options) is not { } layers || layers.Size >= occurrence.EncodedData.Length)
                continue;

            var editor = new ImageEditor(occurrence, [layers.Background, layers.Foreground]);
            editor.EditPage(this);
            if (editor.Count > 0)
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsScan(PdfImageOccurrence occurrence, PdfRectangle crop, double minCoverage)
    {
        var dictionary = occurrence.Dictionary;
        // An image with a mask, or a JPEG 2000 image with its own transparency (/SMaskInData), is not opaque: the layers are opaque
        if (occurrence.IsInline || occurrence.Width * (long)occurrence.Height < MinScanPixels || dictionary.GetBoolean(PdfNames.ImageMask) || dictionary[PdfNames.SMask] is not null || dictionary[PdfNames.Mask] is not null || dictionary.GetInteger(SMaskInData, 0) != 0)
            return false;

        var filters = occurrence.Filters;
        var compressed = filters.Count > 0 && (filters[^1] == PdfNames.DCTDecode || filters[^1] == PdfNames.JPXDecode);
        if (!compressed && occurrence.BitsPerComponent != 8)
            return false;

        var bounds = occurrence.Bounds;
        var width = Math.Min(bounds.Right, crop.Right) - Math.Max(bounds.Left, crop.Left);
        var height = Math.Min(bounds.Top, crop.Top) - Math.Max(bounds.Bottom, crop.Bottom);
        var area = crop.Width * crop.Height;
        return width > 0 && height > 0 && area > 0 && width * height >= minCoverage * area;
    }
}
