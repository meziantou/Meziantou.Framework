namespace Meziantou.Framework.Pdf;

/// <summary>The options of <see cref="PdfNormalizer.Normalize(PdfDocument, PdfNormalizationOptions?)"/>.</summary>
public sealed class PdfNormalizationOptions
{
    /// <summary>
    /// Gets a value indicating whether a document that has signatures can be normalized. The default is
    /// <see langword="false"/>: <see cref="PdfNormalizer.Normalize(PdfDocument, PdfNormalizationOptions?)"/> refuses it, as
    /// its signatures would no longer be valid.
    /// </summary>
    public bool AllowSignatureInvalidation { get; init; }
}
