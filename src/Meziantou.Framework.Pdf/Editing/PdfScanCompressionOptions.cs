namespace Meziantou.Framework.Pdf;

/// <summary>The options of <see cref="PdfPage.CompressScannedImages(PdfScanCompressionOptions?)"/>.</summary>
public sealed class PdfScanCompressionOptions
{
    /// <summary>Gets the default options.</summary>
    public static PdfScanCompressionOptions Default { get; } = new();

    /// <summary>
    /// Gets or sets the part of the page an image must cover to be a scanned page, from 0 to 1: its bounding box over the
    /// crop box of the page. The default is 0.8.
    /// </summary>
    public double MinPageCoverage
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1);
            field = value;
        }
    } = 0.8;

    /// <summary>
    /// Gets or sets the resolution of the background (the paper, the pictures), in pixels per inch: lower than that of the
    /// scan, it is what makes the file smaller. The default is 100. The background is never larger than the scan.
    /// </summary>
    public double BackgroundResolution
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 100;

    /// <summary>
    /// Gets or sets the resolution of the foreground, the colors of the text, in pixels per inch. The default is 50: the
    /// shapes of the text come from the mask, at the resolution of the scan.
    /// </summary>
    public double ForegroundResolution
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 50;

    /// <summary>Gets or sets the quality of the JPEG compression of the background and the foreground, from 1 to 100. The default is 50.</summary>
    public int JpegQuality
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            field = value;
        }
    } = 50;
}
