namespace Meziantou.Framework.Pdf;

/// <summary>An image a page paints: where, its size in pixels, and a digest of what it shows.</summary>
/// <param name="Bounds">The bounding box of the image on the page, in default user space.</param>
/// <param name="Width">The width of the image, in pixels.</param>
/// <param name="Height">The height of the image, in pixels.</param>
/// <param name="Digest">The SHA-256 digest of the samples of the image, whatever their lossless compression (of the file of a JPEG or JPEG 2000 image), and of the entries of its dictionary that change what it shows, in hexadecimal.</param>
public sealed record PdfImageElement(PdfRectangle Bounds, int Width, int Height, string Digest)
{
    /// <summary>Gets the matrix from the unit square of the image to the default user space. By default, the image fills <see cref="Bounds"/> without a rotation or a reflection.</summary>
    public PdfMatrix Matrix { get; init; } = new(Bounds.Width, 0, 0, Bounds.Height, Bounds.Left, Bounds.Bottom);

    /// <inheritdoc/>
    public override string ToString() => $"image {Width}x{Height} {Digest[..Math.Min(8, Digest.Length)]} {Bounds}";
}
