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
    /// longer writes it, and an incremental save keeps it in the earlier revision of the file. An image that is painted
    /// several times is compressed once. When it is in an optional content group (<c>/OC</c>), the new images are shown
    /// and hidden with the group. When it is the content of an element of the structure tree, the new images are too.
    /// </para>
    /// </remarks>
    /// <exception cref="PdfException">The content of the page cannot be read.</exception>
    public int CompressScannedImages(PdfScanCompressionOptions? options = null)
    {
        var taggedImages = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var count = CompressScannedImages(new ScanLayerCache(options ?? PdfScanCompressionOptions.Default), taggedImages);
        Document.RemoveUnpaintedImages(taggedImages);
        return count;
    }

    /// <summary>Compresses the scans of the page, and adds those that are the content of a structure element to <paramref name="taggedImages"/> (see <see cref="ImageEditor.TaggedImages"/>).</summary>
    internal int CompressScannedImages(ScanLayerCache cache, HashSet<PdfStream> taggedImages)
    {
        var crop = CropBox;
        var replacements = new List<(PdfImageOccurrence Occurrence, PdfImage[] Layers)>();
        foreach (var occurrence in GetImages())
        {
            if (IsScan(occurrence, crop, cache.Options.MinPageCoverage) && cache.GetLayers(occurrence) is { } layers)
            {
                replacements.Add((occurrence, layers));
            }
        }

        if (replacements.Count == 0)
            return 0;

        // One edit for all the images: it changes the operators, which say where the images are
        var editor = new ImageEditor(Document, replacements);
        editor.EditPage(this);
        taggedImages.UnionWith(editor.TaggedImages);
        return editor.Count;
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
