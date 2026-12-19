namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>Compresses the scanned pages of every page as mixed raster content (see <see cref="PdfPage.CompressScannedImages(PdfScanCompressionOptions?)"/>).</summary>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfScanCompressionOptions.Default"/>.</param>
    /// <returns>The number of images replaced.</returns>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    public int CompressScannedImages(PdfScanCompressionOptions? options = null)
    {
        var count = 0;
        foreach (var page in Pages)
        {
            count += page.CompressScannedImages(options);
        }

        return count;
    }
}
