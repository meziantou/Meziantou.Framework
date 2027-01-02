using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>An image of an XPS document, and its size in units of 1/96 inch, which its resolution gives.</summary>
internal sealed record XpsImage(PdfImage Image, double Width, double Height);
