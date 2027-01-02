using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>A rectangle. In the space of an XPS page, the y axis is downward.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct XpsRect(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public static XpsRect FromSize(double x, double y, double width, double height) => new(x, y, x + width, y + height);

    public XpsRect Union(XpsRect other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    /// <summary>Gets the part that is in both rectangles, or null when there is none. The part can have a width or a height of 0.</summary>
    public XpsRect? Intersect(XpsRect other)
    {
        var result = new XpsRect(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
        return result.Width >= 0 && result.Height >= 0 ? result : null;
    }

    public XpsRect Inflate(double value) => new(Left - value, Top - value, Right + value, Bottom + value);

    public bool Contains(XpsRect other, double tolerance) => other.Left >= Left - tolerance && other.Top >= Top - tolerance && other.Right <= Right + tolerance && other.Bottom <= Bottom + tolerance;

    /// <summary>Gets the smallest rectangle that contains the transformed rectangle.</summary>
    public XpsRect Transform(PdfMatrix matrix)
    {
        var (x0, y0) = matrix.Transform(Left, Top);
        var (x1, y1) = matrix.Transform(Right, Top);
        var (x2, y2) = matrix.Transform(Left, Bottom);
        var (x3, y3) = matrix.Transform(Right, Bottom);
        return new XpsRect(
            Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)),
            Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)),
            Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)),
            Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)));
    }

    public PdfRectangle ToPdfRectangle() => new(Left, Top, Right, Bottom);
}
