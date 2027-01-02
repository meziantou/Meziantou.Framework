using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>Where elements are drawn: a content stream, and the space of the elements in it.</summary>
/// <param name="Builder">The builder of the content stream.</param>
/// <param name="Matrix">The matrix from the space of the elements to the one of the content stream, which the matrices of the patterns are relative to.</param>
/// <param name="Region">The visible rectangle, in the space of the content stream.</param>
/// <param name="PageMatrix">The matrix from the space of the elements to the page, or null when the elements are not at one place of the page (the content of a brush).</param>
internal sealed record XpsTarget(PdfContentBuilder Builder, PdfMatrix Matrix, XpsRect Region, PdfMatrix? PageMatrix)
{
    /// <summary>Gets the target of the elements whose space has a transformation, or null when they are not visible: the matrix has no inverse, or its numbers are too large.</summary>
    public XpsTarget? Transform(PdfMatrix transform)
    {
        if (transform == PdfMatrix.Identity)
            return this;

        var matrix = transform * Matrix;
        return IsUsable(matrix) ? this with { Matrix = matrix, PageMatrix = transform * PageMatrix } : null;
    }

    /// <summary>Gets the visible rectangle in the space of the elements.</summary>
    public XpsRect GetVisibleBounds() => Matrix.TryInvert(out var inverse) ? Region.Transform(inverse) : default;

    /// <summary>Gets a value indicating whether a matrix can be inverted, without numbers that lose their precision.</summary>
    public static bool IsUsable(PdfMatrix matrix)
        => IsInRange(matrix.A) && IsInRange(matrix.B) && IsInRange(matrix.C) && IsInRange(matrix.D) && IsInRange(matrix.E) && IsInRange(matrix.F)
            && Math.Abs((matrix.A * matrix.D) - (matrix.B * matrix.C)) > 1e-12 && matrix.TryInvert(out _);

    private static bool IsInRange(double value) => Math.Abs(value) <= 1e9;
}
