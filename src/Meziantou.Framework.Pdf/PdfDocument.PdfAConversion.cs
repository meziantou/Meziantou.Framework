using Meziantou.Framework.Pdf.Conformance;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Changes an existing document so that it can be saved as PDF/A (levels b, u, and a for a tagged document, of
    /// PDF/A-1, PDF/A-2 and PDF/A-3, and PDF/A-4, PDF/A-4e and PDF/A-4f): removes the encryption, the JavaScript and the
    /// actions the level does not allow, generates the missing appearances of the annotations and the fields, embeds
    /// substitute fonts for the standard fonts that are not embedded, re-encodes the LZW streams, rebuilds the XMP
    /// metadata, and completes the embedded files and the color spaces. For PDF/A-1, which has no transparency, no
    /// optional content and no embedded files, it also removes the embedded files, the optional content when every group
    /// is visible, and the transparency that changes nothing (opaque soft masks, transparency groups without transparent
    /// content). Nothing that the page shows moves.
    /// </summary>
    /// <param name="conformance">The level: <see cref="PdfAConformance.PdfA1B"/>, <see cref="PdfAConformance.PdfA2B"/>, <see cref="PdfAConformance.PdfA2U"/>, <see cref="PdfAConformance.PdfA3B"/>, <see cref="PdfAConformance.PdfA3U"/>, <see cref="PdfAConformance.PdfA4"/>, <see cref="PdfAConformance.PdfA4E"/>, <see cref="PdfAConformance.PdfA4F"/> (which needs an embedded file), or <see cref="PdfAConformance.PdfA1A"/>, <see cref="PdfAConformance.PdfA2A"/> and <see cref="PdfAConformance.PdfA3A"/> for a document that has a structure tree (<see cref="AutoTag(PdfAutoTagOptions?)"/> tags one).</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfAConversionOptions.Default"/>.</param>
    /// <returns>
    /// The changes, and the requirements the conversion could not fix, such as the transparency that shows on a page
    /// for PDF/A-1. When there are none, <see cref="PdfAConformance"/> is set to <paramref name="conformance"/>, so that
    /// <see cref="Save(Stream, PdfSaveOptions?)"/> writes a PDF/A document; otherwise it is not changed.
    /// </returns>
    /// <remarks>
    /// The document is changed by the fixes even when some requirements cannot be met: open the file again to start
    /// over. The library checks the requirements it knows (see <see cref="PdfAConformance"/>); validate the documents
    /// with a validator such as veraPDF.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is <see cref="PdfAConformance.None"/>, or not a value of <see cref="PdfAConformance"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="conformance"/> is a level a, and the document is not tagged.</exception>
    public PdfAConversionResult ConvertToPdfA(PdfAConformance conformance, PdfAConversionOptions? options = null)
    {
        if (PdfALevel.GetPart(conformance) == 0)
            throw new ArgumentOutOfRangeException(nameof(conformance), conformance, "The conformance is not a level of PDF/A");

        if (PdfALevel.IsTagged(conformance) && !StructureTree.Exists)
            throw new InvalidOperationException("The level a of PDF/A needs a tagged document: tag it first (AutoTag)");

        return ConformanceWriter.ConvertToPdfA(this, conformance, options ?? PdfAConversionOptions.Default);
    }
}
