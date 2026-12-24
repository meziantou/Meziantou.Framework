using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Rendering.Graphics;

/// <summary>A soft mask of the graphics state (ISO 32000-2, 11.6.5.2).</summary>
/// <param name="dictionary">The soft mask dictionary.</param>
/// <param name="matrix">The matrix that was current when the mask was set.</param>
/// <param name="contentResources">The resources of the content that set the mask, for a group without resources.</param>
internal sealed class SoftMask(PdfDictionary dictionary, PdfMatrix matrix, PdfDictionary? contentResources)
{
    public PdfDictionary Dictionary { get; } = dictionary;

    public PdfMatrix Matrix { get; } = matrix;

    public PdfDictionary? ContentResources { get; } = contentResources;

    /// <summary>Gets a value indicating whether the mask is the luminosity of its group, rather than its alpha.</summary>
    public bool IsLuminosity { get; } = dictionary.GetName(PdfNames.S)?.Value != "Alpha";

    public MaskMode Mode => IsLuminosity ? MaskMode.Luminance : MaskMode.Alpha;

    /// <summary>Gets the group of the mask, or <see langword="null"/> when it has none.</summary>
    public PdfStream? Group => Dictionary.GetResolved(PdfNames.G) as PdfStream;
}
