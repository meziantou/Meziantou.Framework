using Meziantou.Framework.FileConversionTool.Layout;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Inputs;

/// <summary>The PDF document a page comes from: a PDF input, or a document that the web platform printed. A PDF output copies its outline, and what its links go to.</summary>
internal sealed class PdfPageSource(PdfDocument document)
{
    public PdfDocument Document { get; } = document;

    /// <summary>Gets the places the links of the other documents can go to, by fragment.</summary>
    public IReadOnlyDictionary<string, PdfDestination>? Anchors { get; init; }

    /// <summary>Gets the links between the documents of the input, or null when the document has none (a PDF input).</summary>
    public DocumentLinks? Links { get; init; }
}
