namespace Meziantou.Framework.Pdf;

/// <summary>What <see cref="PdfDocument.ConvertColors(PdfDeviceColorSpace, PdfColorConversionOptions?)"/> changed, and the colors it left as they are.</summary>
public sealed class PdfColorConversionResult
{
    internal PdfColorConversionResult(int contentStreamCount, int imageCount, int shadingCount, int annotationCount, IReadOnlyList<string> keptColors)
    {
        ContentStreamCount = contentStreamCount;
        ImageCount = imageCount;
        ShadingCount = shadingCount;
        AnnotationCount = annotationCount;
        KeptColors = keptColors;
    }

    /// <summary>Gets the number of content streams whose colors changed: of the pages, forms, patterns, glyphs of Type 3 fonts and annotation appearances.</summary>
    public int ContentStreamCount { get; }

    /// <summary>Gets the number of images converted.</summary>
    public int ImageCount { get; }

    /// <summary>Gets the number of shadings converted.</summary>
    public int ShadingCount { get; }

    /// <summary>Gets the number of annotations whose colors (<c>/C</c>, <c>/IC</c>, and the border and background of a widget) changed.</summary>
    public int AnnotationCount { get; }

    /// <summary>Gets the descriptions of the colors left as they are, such as "Kept the spot color /PANTONE 185 C", once each.</summary>
    public IReadOnlyList<string> KeptColors { get; }
}
