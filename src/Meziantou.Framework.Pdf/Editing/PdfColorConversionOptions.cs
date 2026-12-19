namespace Meziantou.Framework.Pdf;

/// <summary>The options of <see cref="PdfDocument.ConvertColors(PdfDeviceColorSpace, PdfColorConversionOptions?)"/>.</summary>
public sealed class PdfColorConversionOptions
{
    /// <summary>Gets the default options.</summary>
    public static PdfColorConversionOptions Default { get; } = new();

    /// <summary>
    /// Gets or sets a value indicating whether the spot colors (<c>Separation</c> and <c>DeviceN</c> color spaces, 8.6.6.4)
    /// stay as they are, so that a printer still gets their inks. When <see langword="false"/>, they are converted with
    /// their alternate color space. The default is <see langword="true"/>. The <c>All</c> and <c>None</c> colorants, which
    /// mark registration marks and invisible content, always stay.
    /// </summary>
    public bool PreserveSpotColors { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether black stays a black of the black ink alone when converting to
    /// <see cref="PdfDeviceColorSpace.Cmyk"/>: a gray of <c>DeviceGray</c> becomes the same amount of black ink, and the
    /// colors that are black in RGB become 100% black ink, rather than a mix of the four inks that a CMYK profile gives.
    /// Text then prints sharp, without registration problems. The default is <see langword="true"/>.
    /// </summary>
    public bool PreserveBlack { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the images are converted. The default is <see langword="true"/>.</summary>
    public bool ConvertImages { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the shadings (smooth shades and shading patterns) are converted. The default is <see langword="true"/>.</summary>
    public bool ConvertShadings { get; set; } = true;

    /// <summary>
    /// Gets or sets the quality of the JPEG images, from 1 to 100: an image compressed with JPEG is compressed again with
    /// JPEG after its conversion. The default is 90, which keeps the losses of a second compression low.
    /// </summary>
    public int JpegQuality
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            field = value;
        }
    } = 90;
}
