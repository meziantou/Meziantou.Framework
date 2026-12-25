using Meziantou.Framework.Pdf.Editing;
using Meziantou.Framework.Pdf.Structure;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>Compresses the scanned pages of every page as mixed raster content (see <see cref="PdfPage.CompressScannedImages(PdfScanCompressionOptions?)"/>).</summary>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfScanCompressionOptions.Default"/>.</param>
    /// <returns>The number of images replaced.</returns>
    /// <remarks>A scan that several pages paint is compressed once: the pages paint the same new images.</remarks>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    public int CompressScannedImages(PdfScanCompressionOptions? options = null)
    {
        var count = 0;
        var layers = new ScanLayerCache(options ?? PdfScanCompressionOptions.Default);
        var structureContent = new StructureContentBatch(this);
        try
        {
            foreach (var page in Pages)
            {
                count += page.CompressScannedImages(layers, structureContent);
            }
        }
        finally
        {
            // The pages before one that throws are changed
            structureContent.Complete();
        }

        return count;
    }
}
