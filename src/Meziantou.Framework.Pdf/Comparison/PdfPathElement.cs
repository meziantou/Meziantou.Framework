namespace Meziantou.Framework.Pdf;

/// <summary>A path a page paints: its bounding box in default user space, how it is painted, and the color operators in effect.</summary>
/// <param name="Bounds">The bounding box of the points of the path (the control points of its curves included), in default user space.</param>
/// <param name="Paint">How the path is painted.</param>
/// <param name="FillColor">The operator that set the fill color, such as <c>1 0 0 rg</c>, or <see langword="null"/> for the initial color.</param>
/// <param name="StrokeColor">The operator that set the stroke color, such as <c>0 G</c>, or <see langword="null"/> for the initial color.</param>
public sealed record PdfPathElement(PdfRectangle Bounds, PdfPathPaint Paint, string? FillColor, string? StrokeColor)
{
    /// <summary>
    /// Gets a SHA-256 digest of the color space that the operator <c>cs</c> selected and of the pattern of the fill color, in
    /// hexadecimal, or <see langword="null"/> for a color of the operators <c>g</c>, <c>rg</c> and <c>k</c>. The operator that
    /// set the color, <c>1 scn</c>, does not tell the color space, and gives the pattern by its name in the resources.
    /// </summary>
    public string? FillDigest => FillSource?.Digest;

    /// <summary>Gets a SHA-256 digest of the color space and of the pattern of the stroke color, in hexadecimal, or <see langword="null"/>: see <see cref="FillDigest"/>.</summary>
    public string? StrokeDigest => StrokeSource?.Digest;

    internal PdfPathColorSource? FillSource { get; init; }

    internal PdfPathColorSource? StrokeSource { get; init; }

    /// <inheritdoc/>
    public override string ToString() => Paint switch
    {
        PdfPathPaint.Fill => $"fill {Format(FillColor ?? "0 g", FillDigest)} {Bounds}",
        PdfPathPaint.Stroke => $"stroke {Format(StrokeColor ?? "0 G", StrokeDigest)} {Bounds}",
        _ => $"fill {Format(FillColor ?? "0 g", FillDigest)} stroke {Format(StrokeColor ?? "0 G", StrokeDigest)} {Bounds}",
    };

    private static string Format(string color, string? digest) => digest is null ? color : $"{color} ({digest[..8]})";
}
