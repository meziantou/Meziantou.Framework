using Meziantou.Framework.Barcodes;
using Meziantou.Framework.Imaging.Barcodes.Internal;

namespace Meziantou.Framework.Imaging.Barcodes;

/// <summary>
/// Provides methods to read the QR codes of an image: standard QR codes, Micro QR codes and rMQR codes.
/// </summary>
public static class QRCodeImageReader
{
    /// <summary>Reads the QR codes of an image.</summary>
    /// <param name="image">The image. For an animated image, its first frame is read.</param>
    /// <param name="options">The reading options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    /// <returns>The QR codes found, each once; empty when there is none.</returns>
    /// <remarks>
    /// <para>
    /// The reader reads generated, printed and scanned images, and photographs. It finds the finder patterns of the
    /// symbols, which can be rotated, mirrored, scaled, blurred, unevenly lit or in perspective: the corners of the finder
    /// patterns, the alignment patterns, the timing patterns of a Micro QR code, and the timing pattern and the finder
    /// sub-pattern of an rMQR code give the perspective of a symbol photographed at an angle. On a
    /// bottle, a bent page or a wrinkled label, it finds each module from the timing patterns and the modules around it. A
    /// standard QR code is also read when one of its finder patterns is hidden. It samples the modules and decodes them with
    /// <see cref="QRCodeDecoder"/>. A transparent background reads as white.
    /// </para>
    /// <para>
    /// A symbol needs its quiet zone and modules of about 1.5 pixels or more (2 pixels for a Micro QR code). The pixels are classified as dark or light with a
    /// local threshold (from the blocks of 8x8 pixels around them, which follows shadows and gradients), then with the
    /// Otsu threshold of the image and a Sauvola threshold when no symbol is found, or when the patterns of a symbol are
    /// found but not its data. The image is then smoothed, and reduced by half, to remove its noise, and sharpened when it is out of focus. An image of up to 1.7 million pixels that shows finder patterns with small modules, but no
    /// symbol that could be read, is then enlarged 3 times and searched again.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Imaging.Barcodes.Tests/ImageRendererTests.cs" ref:region="ImagingBarcodes_ReadQRCodes" ref:dedent="true">
    /// using var image = QRCode.Create("https://www.meziantou.net").ToImage(); // or Image.Load("photo.png")
    ///
    /// var results = image.ReadQRCodes();
    ///
    /// var result = Assert.Single(results);
    /// Assert.Equal("https://www.meziantou.net", result.Text);
    ///
    /// // The corners of the symbol in the image: top-left, top-right, bottom-right, bottom-left
    /// var topLeft = result.Corners[0];
    /// Assert.True(topLeft.DistanceTo(new PointD(40, 40)) &lt; 1); // after the quiet zone of 4 modules of 10 pixels
    /// </code>
    /// </example>
    public static IReadOnlyList<QRCodeImageResult> ReadQRCodes(this Image image, QRCodeReadingOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        options ??= new QRCodeReadingOptions();
        var types = options.Types;
        bool IsIncluded(QRCodeType type) => types is null || types.Contains(type);

        return SymbolReader.Read<QRCodeImageResult>(
            image,
            options.TryInverted,
            averagePixels: true,
            options.MaximumResults,
            (binary, results) => QRCodeLocator.Locate(binary, IsIncluded, results, options.MaximumResults, cancellationToken),
            (result, factor) => result.Scale(factor),
            cancellationToken);
    }
}
