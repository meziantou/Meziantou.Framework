using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// A quadrilateral in the default user space of a page, such as the box of a run of rotated text (see
/// <see cref="PdfTextMatch.Quadrilaterals"/>). The corners are named in the frame of the text: the left side is where the
/// text starts, the bottom side is on the side of the descent of the font.
/// </summary>
/// <param name="BottomLeft">The corner at the start of the text, on the side of the descent.</param>
/// <param name="BottomRight">The corner at the end of the text, on the side of the descent.</param>
/// <param name="TopRight">The corner at the end of the text, on the side of the ascent.</param>
/// <param name="TopLeft">The corner at the start of the text, on the side of the ascent.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PdfQuadrilateral(PdfPoint BottomLeft, PdfPoint BottomRight, PdfPoint TopRight, PdfPoint TopLeft)
{
    /// <summary>Gets the smallest rectangle that contains the four corners.</summary>
    public PdfRectangle Bounds
    {
        get
        {
            var left = Math.Min(Math.Min(BottomLeft.X, BottomRight.X), Math.Min(TopRight.X, TopLeft.X));
            var right = Math.Max(Math.Max(BottomLeft.X, BottomRight.X), Math.Max(TopRight.X, TopLeft.X));
            var bottom = Math.Min(Math.Min(BottomLeft.Y, BottomRight.Y), Math.Min(TopRight.Y, TopLeft.Y));
            var top = Math.Max(Math.Max(BottomLeft.Y, BottomRight.Y), Math.Max(TopRight.Y, TopLeft.Y));
            return new PdfRectangle(left, bottom, right, top);
        }
    }
}
