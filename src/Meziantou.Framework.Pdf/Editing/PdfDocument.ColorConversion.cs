using Meziantou.Framework.Pdf.Editing;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Converts the colors of the document to a device color space: the colors of the content of the pages, forms, patterns,
    /// glyphs of Type 3 fonts and annotation appearances, the images, the shadings, the blending spaces of the transparency
    /// groups and the colors of the annotations.
    /// </summary>
    /// <param name="target">The color space of the converted colors.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfColorConversionOptions.Default"/>.</param>
    /// <returns>What changed, and the colors left as they are.</returns>
    /// <remarks>
    /// <para>
    /// A color goes to sRGB as <see cref="Rendering.PdfRenderer"/> shows it (the CMYK colors through the CMYK profile of
    /// <c>DeviceCMYK</c>, the calibrated and ICC-based colors through their profiles), then to the target: unchanged for
    /// <see cref="PdfDeviceColorSpace.Rgb"/>, through the sRGB gray profile for <see cref="PdfDeviceColorSpace.Gray"/>, and
    /// through the same CMYK profile for <see cref="PdfDeviceColorSpace.Cmyk"/>. The colors already in the target color
    /// space do not change, so a second conversion to the same target changes nothing. A default color space of the
    /// resources (<c>/DefaultGray</c>, <c>/DefaultRGB</c>, <c>/DefaultCMYK</c>, 8.6.5.6) gives the colors of its device color
    /// space; that of the target is removed, so that the converted colors are not changed by it.
    /// </para>
    /// <para>
    /// An image is decoded and stored again with 8 bits per component: compressed with JPEG when it was, and without loss
    /// otherwise. It keeps its soft mask; a color key mask becomes a soft mask. A shading gets a sampled function of the
    /// target. Some colors stay, as <see cref="PdfColorConversionResult.KeptColors"/> lists: the spot colors (see
    /// <see cref="PdfColorConversionOptions.PreserveSpotColors"/>), the vertex colors of the mesh shadings that have no
    /// function, the images whose soft mask has a matte color, the inline images with a color key mask, the soft masks of
    /// the graphics states, and the default appearance strings (<c>/DA</c>) of the form fields.
    /// </para>
    /// <para>
    /// The output intents stay: a PDF/A or PDF/X document converted to a color space other than that of its output intent no
    /// longer conforms.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="target"/> is not a value of the enumeration.</exception>
    /// <exception cref="PdfException">The content of a page cannot be read.</exception>
    public PdfColorConversionResult ConvertColors(PdfDeviceColorSpace target, PdfColorConversionOptions? options = null)
    {
        if (!Enum.IsDefined(target))
            throw new ArgumentOutOfRangeException(nameof(target));

        using var converter = new ColorConverter(this, target, options ?? PdfColorConversionOptions.Default);
        converter.Convert();
        return new PdfColorConversionResult(converter.ContentStreamCount, converter.ImageCount, converter.ShadingCount, converter.AnnotationCount, converter.KeptColors);
    }
}
