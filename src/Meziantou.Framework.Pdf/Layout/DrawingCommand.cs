namespace Meziantou.Framework.Pdf.Layout;

internal sealed record DrawingCommand(StructNode? Node, PdfRectangle Rectangle, double Scale, Action<PdfFlowDrawingContext> Draw) : DrawCommand(Node)
{
    public override DrawCommand Translate(double dx, double dy) => this with { Rectangle = FillCommand.Offset(Rectangle, dx, dy) };
}
