using Meziantou.Framework.Barcodes;
using Meziantou.Framework.Imaging.Barcodes.Internal;

namespace Meziantou.Framework.Imaging.Barcodes;

/// <summary>
/// Provides methods to read the Data Matrix, PDF417 and Aztec symbols of an image.
/// </summary>
public static class Barcode2DImageReader
{
    /// <summary>Reads the Data Matrix, PDF417 and Aztec symbols of an image.</summary>
    /// <param name="image">The image. For an animated image, its first frame is read.</param>
    /// <param name="options">The reading options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    /// <returns>The symbols found, each once; empty when there is none.</returns>
    /// <remarks>
    /// <para>
    /// The reader reads generated, printed and scanned images, and photographs. It finds the solid sides of the finder
    /// pattern of a Data Matrix symbol, the bullseye of an Aztec symbol and the start and stop patterns of the rows of a
    /// PDF417 symbol, samples their modules and decodes them with <see cref="Barcode2DDecoder"/>. The symbols can be
    /// rotated, mirrored, blurred, unevenly lit or in perspective: the edges of a Data Matrix symbol, the corners of the
    /// bullseye of an Aztec symbol, and the start and stop patterns of a PDF417 symbol, which must both be in the image, give
    /// the perspective. A transparent background reads as white.
    /// </para>
    /// <para>
    /// A symbol needs its quiet zone and modules of about 2 pixels or more (1.5 pixels for a PDF417 symbol). The pixels are classified as dark or light with a
    /// local threshold (from the blocks of 8x8 pixels around them, which follows shadows and gradients), then with the
    /// Otsu threshold of the image and a Sauvola threshold when no symbol is found, or when the finder pattern of a Data
    /// Matrix or Aztec symbol is found but not its data. An image of up to 1.7 million pixels that shows a symbol with small
    /// modules, but none that could be read, is then enlarged 3 times and searched again.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Imaging.Barcodes.Tests/ImageRendererTests.cs" ref:region="ImagingBarcodes_ReadBarcodes2D" ref:dedent="true">
    /// using var image = Barcode2D.CreateDataMatrix("https://www.meziantou.net").ToImage(); // or Image.Load("label.png")
    ///
    /// var results = image.ReadBarcodes2D();
    ///
    /// var result = Assert.Single(results);
    /// Assert.Equal((Barcode2DType.DataMatrix, "https://www.meziantou.net"), (result.Result.Type, result.Text));
    /// </code>
    /// </example>
    public static IReadOnlyList<Barcode2DImageResult> ReadBarcodes2D(this Image image, Barcode2DReadingOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        options ??= new Barcode2DReadingOptions();
        var types = options.Types;
        bool IsIncluded(Barcode2DType type) => types is null || types.Contains(type);

        return SymbolReader.Read<Barcode2DImageResult>(
            image,
            options.TryInverted,
            averagePixels: false,
            options.MaximumResults,
            (binary, results) => Barcode2DLocator.Locate(binary, IsIncluded, results, options.MaximumResults, cancellationToken),
            (result, factor) => result.Scale(factor),
            cancellationToken);
    }
}
