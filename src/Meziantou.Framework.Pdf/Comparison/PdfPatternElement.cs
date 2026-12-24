namespace Meziantou.Framework.Pdf;

/// <summary>A pattern that paints a path.</summary>
/// <param name="Digest">A digest of what the pattern shows.</param>
/// <param name="Matrix">The matrix from the space of the pattern to default user space.</param>
internal sealed record PdfPatternElement(string Digest, PdfMatrix Matrix)
{
    /// <inheritdoc/>
    public override string ToString() => $"pattern {Matrix}";
}
