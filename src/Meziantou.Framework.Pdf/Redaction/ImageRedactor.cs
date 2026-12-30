using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Images;

namespace Meziantou.Framework.Pdf.Redaction;

/// <summary>
/// Erases the pixels of an image that the areas of a redaction cover: the image is decoded to sRGB with its alpha, the
/// pixels whose cell touches an area become transparent, and a new image replaces it. Its masks are part of the alpha, so
/// nothing of the original samples or masks is left in the new image.
/// </summary>
internal static class ImageRedactor
{
    // How far from its place an area can be in the image, in pixels
    private const double MaxPixelError = 0.01;

    private static readonly PdfName[] KeptKeys = [PdfName.Create("Interpolate"), PdfName.Create("Intent"), PdfName.Create("OC"), PdfName.Create("StructParent")];

    /// <summary>Erases the pixels of an image under the areas.</summary>
    /// <param name="document">The document the new image is added to.</param>
    /// <param name="decoded">The decoded image, or <see langword="null"/> when the image has no pixels. The method erases its pixels, and disposes of it.</param>
    /// <param name="dictionary">The image dictionary, with the keys of inline images expanded.</param>
    /// <param name="matrix">The matrix from the unit square of the image to the default user space of the page.</param>
    /// <param name="areas">The areas, in default user space.</param>
    /// <returns>The outcome: the image is kept as it is, removed (no pixel is left), or replaced by a new image.</returns>
    public static (ImageRedactionKind Kind, PdfReference? Image) Redact(PdfDocument document, DecodedImage? decoded, PdfDictionary dictionary, PdfMatrix matrix, IReadOnlyList<PdfRectangle> areas)
    {
        if (decoded is null)
            return (ImageRedactionKind.Removed, null);

        // The image was decoded for this redaction: its pixels are erased in place, as a copy would double the memory of a
        // large image, and released now rather than at the end of the page
        using var image = decoded.Image;

        // An image painted in a degenerate parallelogram paints nothing. The pixels under the areas are not known in one that is
        // almost degenerate: none can be kept
        var width = image.Width;
        var height = image.Height;
        if (!matrix.TryInvert(out var inverse) || !IsPrecise(matrix, inverse, width, height, areas))
            return (ImageRedactionKind.Removed, null);

        var erased = false;
        Span<(double X, double Y)> corners = stackalloc (double X, double Y)[4];
        foreach (var area in areas)
        {
            GetPixelCorners(area, inverse, width, height, corners);
            if (!TryGetPixelBounds(corners, width, height, out var left, out var top, out var right, out var bottom))
                continue;

            // An image painted without rotation or skew: the box of the area is the pixels it touches. Otherwise, the
            // area is a parallelogram in the image: the pixels of a row it touches are the ones between the ends of the
            // part of the parallelogram in the row. The work is proportional to the rows, not to the pixels of the box
            var axisAligned = (matrix.B == 0 && matrix.C == 0) || (matrix.A == 0 && matrix.D == 0);
            (double X, double Y) c0 = corners[0], c1 = corners[1], c2 = corners[2], c3 = corners[3];
            image.Frames[0].ProcessPixelRows(rows =>
            {
                ReadOnlySpan<(double X, double Y)> parallelogram = [c0, c1, c2, c3];
                for (var y = top; y < bottom; y++)
                {
                    var (rowLeft, rowRight) = axisAligned ? (left, right) : GetRowPixels(parallelogram, y, left, right);
                    if (rowLeft < rowRight)
                    {
                        rows.GetRowSpan(y)[rowLeft..rowRight].Clear();
                        erased = true;
                    }
                }
            });
        }

        if (!erased)
            return (ImageRedactionKind.Unchanged, null);

        var painted = false;
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height && !painted; y++)
            {
                foreach (var pixel in rows.GetRowSpan(y))
                {
                    if (pixel.A != 0)
                    {
                        painted = true;
                        break;
                    }
                }
            }
        });

        if (!painted)
            return (ImageRedactionKind.Removed, null);

        PdfReference reference;
        if (decoded.IsStencil)
        {
            reference = document.Objects.Add(CreateStencilMask(image));
        }
        else
        {
            // A JPEG image stays a JPEG image: the losses of a second compression are small next to the size of its samples
            var pdfImage = IsJpeg(dictionary) ? PdfImage.FromImageAsJpeg(image) : PdfImage.FromImage(image);
            reference = pdfImage.GetReference(document);
        }

        var stream = (PdfStream)reference.Resolve();
        foreach (var key in KeptKeys)
        {
            if (dictionary[key] is { } value)
            {
                stream.Dictionary[key] = value;
            }
        }

        return (ImageRedactionKind.Replaced, reference);
    }

    /// <summary>
    /// Indicates whether the inverse of the matrix gives the place of the areas in the pixel grid of the image. The products of a
    /// matrix that is almost degenerate cancel each other in its determinant: only their rounding errors are left, and they are
    /// multiplied by coordinates that are huge.
    /// </summary>
    private static bool IsPrecise(PdfMatrix matrix, PdfMatrix inverse, int width, int height, IReadOnlyList<PdfRectangle> areas)
    {
        var x = 0d;
        var y = 0d;
        foreach (var area in areas)
        {
            x = Math.Max(x, Math.Max(Math.Abs(area.Left), Math.Abs(area.Right)));
            y = Math.Max(y, Math.Max(Math.Abs(area.Bottom), Math.Abs(area.Top)));
        }

        var precision = ContentRedactor.CoordinatePrecision * (Math.Abs(matrix.A * matrix.D) + Math.Abs(matrix.B * matrix.C)) / Math.Abs((matrix.A * matrix.D) - (matrix.B * matrix.C));
        var termsX = ((Math.Abs(inverse.A) * x) + (Math.Abs(inverse.C) * y) + Math.Abs(inverse.E)) * width;
        var termsY = ((Math.Abs(inverse.B) * x) + (Math.Abs(inverse.D) * y) + Math.Abs(inverse.F)) * height;

        // Written so that a value that is not a number is not precise
        return Math.Max(termsX, termsY) * precision <= MaxPixelError;
    }

    /// <summary>Gets the corners of an area, in order around it, in the pixel grid of the image: x to the right and y down, one unit per pixel.</summary>
    private static void GetPixelCorners(PdfRectangle area, PdfMatrix inverse, int width, int height, Span<(double X, double Y)> corners)
    {
        // The unit square of the image: (0, 0) is the lower-left corner of the last row (ISO 32000-2, 8.9.4)
        corners[0] = ToPixel(inverse.Transform(area.Left, area.Bottom));
        corners[1] = ToPixel(inverse.Transform(area.Right, area.Bottom));
        corners[2] = ToPixel(inverse.Transform(area.Right, area.Top));
        corners[3] = ToPixel(inverse.Transform(area.Left, area.Top));

        (double X, double Y) ToPixel((double U, double V) point) => (point.U * width, (1 - point.V) * height);
    }

    /// <summary>Gets the pixels whose cell touches an area: the bounding box of the area in the pixel grid of the image.</summary>
    private static bool TryGetPixelBounds(ReadOnlySpan<(double X, double Y)> corners, int width, int height, out int left, out int top, out int right, out int bottom)
    {
        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;
        foreach (var (x, y) in corners)
        {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        // All the pixels are erased when the coordinates of the area are not known
        WidenRoundedRange(ref minX, ref maxX);
        WidenRoundedRange(ref minY, ref maxY);
        left = Clamp(Math.Floor(minX), width, unknown: 0);
        right = Clamp(Math.Ceiling(maxX), width, unknown: width);
        top = Clamp(Math.Floor(minY), height, unknown: 0);
        bottom = Clamp(Math.Ceiling(maxY), height, unknown: height);
        return left < right && top < bottom;

        static int Clamp(double value, int max, int unknown) => double.IsNaN(value) ? unknown : (int)Math.Clamp(value, 0, max);
    }

    /// <summary>
    /// Widens the range of an area in the pixel grid of an image so large that the area is a tiny part of a pixel: its ends can
    /// be rounded to the same edge between two pixels, and the range would have no pixel.
    /// </summary>
    private static void WidenRoundedRange(ref double min, ref double max)
    {
        const double Precision = 1e-9;
        if (max - min < Precision)
        {
            min -= Precision;
            max += Precision;
        }
    }

    /// <summary>
    /// Gets the pixels of a row whose cell touches the parallelogram of an area: the ones between the ends of the part of
    /// the parallelogram between the top and the bottom of the row, its corners in the row and the points where its sides
    /// cross the top and the bottom of the row. The part is convex, so the cells it touches are contiguous.
    /// </summary>
    /// <returns>The first pixel and the end of the pixels, within the box of the area; the whole box when the coordinates are not finite.</returns>
    private static (int Left, int Right) GetRowPixels(ReadOnlySpan<(double X, double Y)> parallelogram, int y, int boxLeft, int boxRight)
    {
        double top = y;
        double bottom = y + 1;
        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        for (var i = 0; i < parallelogram.Length; i++)
        {
            var (x0, y0) = parallelogram[i];
            var (x1, y1) = parallelogram[(i + 1) % parallelogram.Length];
            if (!double.IsFinite(x0) || !double.IsFinite(y0))
                return (boxLeft, boxRight);

            if (y0 >= top && y0 <= bottom)
            {
                Include(x0);
            }

            if ((y0 < top && y1 > top) || (y0 > top && y1 < top))
            {
                Include(Cross(x0, y0, x1, y1, top));
            }

            if ((y0 < bottom && y1 > bottom) || (y0 > bottom && y1 < bottom))
            {
                Include(Cross(x0, y0, x1, y1, bottom));
            }
        }

        // A crossing can be NaN, even from finite corners (Math.Min and Math.Max keep it): the whole row of the box is erased
        if (double.IsNaN(minX) || double.IsNaN(maxX))
            return (boxLeft, boxRight);

        WidenRoundedRange(ref minX, ref maxX);
        var left = (int)Math.Clamp(Math.Floor(minX), boxLeft, boxRight);
        var right = (int)Math.Clamp(Math.Ceiling(maxX), boxLeft, boxRight);
        return (left, right);

        void Include(double x)
        {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
        }

        static double Cross(double x0, double y0, double x1, double y1, double line) => x0 + ((line - y0) * (x1 - x0) / (y1 - y0));
    }

    /// <summary>Creates a stencil mask (8.9.6.2) from the alpha of the image: a sample 0 paints the fill color.</summary>
    private static PdfStream CreateStencilMask(Image<Rgba32> image)
    {
        var width = image.Width;
        var height = image.Height;
        var stride = (width + 7) / 8;
        var data = new byte[(long)stride * height];
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < height; y++)
            {
                var row = rows.GetRowSpan(y);
                var output = data.AsSpan(y * stride, stride);
                for (var x = 0; x < width; x++)
                {
                    if (row[x].A < 128)
                    {
                        output[x >> 3] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
        });

        var dictionary = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Image,
            [PdfNames.Width] = PdfInteger.Get(width),
            [PdfNames.Height] = PdfInteger.Get(height),
            [PdfNames.ImageMask] = PdfBoolean.True,
            [PdfNames.BitsPerComponent] = PdfInteger.Get(1),
        };
        var stream = new PdfStream(dictionary);
        stream.SetData(data, compressible: true);
        return stream;
    }

    private static bool IsJpeg(PdfDictionary dictionary) => dictionary.GetResolved(PdfNames.Filter) switch
    {
        PdfName name => name.Value is "DCTDecode" or "DCT",
        PdfArray { Count: > 0 } array => array.GetResolved(array.Count - 1) is PdfName { Value: "DCTDecode" or "DCT" },
        _ => false,
    };
}
