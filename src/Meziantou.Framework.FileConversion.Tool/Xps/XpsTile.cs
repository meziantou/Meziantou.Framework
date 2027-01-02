using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The tile of an <c>ImageBrush</c> or of a <c>VisualBrush</c>: the part of its content in the view box, scaled to the viewport.</summary>
/// <param name="Image">The image, or null.</param>
/// <param name="Visual">The drawing, or null.</param>
/// <param name="Viewbox">The part of the content that the tile shows.</param>
/// <param name="Viewport">The first tile, in the space of the brush.</param>
/// <param name="ViewboxToViewport">The matrix from the space of the content to the one of the brush.</param>
/// <param name="Transform">The matrix from the space of the brush to the one of the element.</param>
internal sealed record XpsTile(XpsImage? Image, PdfForm? Visual, XpsRect Viewbox, XpsRect Viewport, PdfMatrix ViewboxToViewport, PdfMatrix Transform)
{
    public bool Repeats { get; init; }

    /// <summary>Gets a value indicating whether every other column is mirrored.</summary>
    public bool FlipsX { get; init; }

    /// <summary>Gets a value indicating whether every other row is mirrored.</summary>
    public bool FlipsY { get; init; }

    /// <summary>Gets the rectangle of the content. The one of a drawing is the view box, which its form is clipped to.</summary>
    public XpsRect Content => Image is null ? Viewbox : XpsRect.FromSize(0, 0, Image.Width, Image.Height);

    /// <summary>Draws the content, in its space.</summary>
    public void Draw(PdfContentBuilder builder)
    {
        if (Image is not null)
        {
            // The first row of a PDF image is at its top when the y axis is upward
            builder.DrawImage(Image.Image, 0, Image.Height, Image.Width, -Image.Height);
        }
        else if (Visual is not null)
        {
            builder.DrawForm(Visual);
        }
    }
}
