using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>What a brush paints with: a color or a pattern, an opacity, and a mask when the opacity varies.</summary>
internal sealed class XpsPaint
{
    public PdfColor Color { get; init; }

    /// <summary>Gets the pattern, or null for a color.</summary>
    public PdfPattern? Pattern { get; init; }

    public double Alpha { get; init; } = 1;

    public PdfSoftMask? Mask { get; init; }

    public void SetFill(PdfContentBuilder builder)
    {
        if (Pattern is null)
        {
            builder.SetFillColor(Color);
        }
        else
        {
            builder.SetFillPattern(Pattern);
        }
    }

    public void SetStroke(PdfContentBuilder builder)
    {
        if (Pattern is null)
        {
            builder.SetStrokeColor(Color);
        }
        else
        {
            builder.SetStrokePattern(Pattern);
        }
    }
}
