namespace Meziantou.Framework.Pdf.Layout;

internal sealed record DrawingBlock(double Width, double Height, Action<PdfFlowDrawingContext> Draw, string? AlternateDescription) : FlowBlock;
