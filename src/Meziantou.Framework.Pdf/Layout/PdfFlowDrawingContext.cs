namespace Meziantou.Framework.Pdf;

/// <summary>
/// What a drawing of a flow document (<see cref="PdfFlowContainer.Drawing"/>) draws with: the page, its content builder,
/// and the box the layout gave the drawing.
/// </summary>
public sealed class PdfFlowDrawingContext
{
    internal PdfFlowDrawingContext(PdfPage page, PdfContentBuilder content, PdfRectangle bounds, double scale, PdfStructureElement? structureElement)
    {
        Page = page;
        Content = content;
        Bounds = bounds;
        Scale = scale;
        StructureElement = structureElement;
    }

    /// <summary>Gets the page the drawing is on: add the annotations, such as the links, to it.</summary>
    public PdfPage Page { get; }

    /// <summary>
    /// Gets the content builder of the page. The drawing is in the coordinates of the page (the y axis points up), between a
    /// save and a restore of the graphics state: the colors, the line width and the transformations it sets do not apply to
    /// the content after it. Do not call <see cref="PdfContentBuilder.Complete"/>.
    /// </summary>
    public PdfContentBuilder Content { get; }

    /// <summary>Gets the box of the drawing on the page: its width and height are the size of the drawing times <see cref="Scale"/>.</summary>
    public PdfRectangle Bounds { get; }

    /// <summary>Gets the scale of the drawing: 1, or less when the drawing is scaled down to fit the width of its column or the height of a page.</summary>
    public double Scale { get; }

    /// <summary>
    /// Gets the <c>Figure</c> element of the structure tree whose marked content the drawing is in, or <see langword="null"/>
    /// when the document is not tagged or the drawing has no alternate description (it is then an artifact). Add the
    /// elements of its links to it.
    /// </summary>
    public PdfStructureElement? StructureElement { get; }
}
