namespace Meziantou.Framework.Pdf;

/// <summary>What a color operator that names a resource stands for: two colors are the same when their sources are equal, whatever the names of their resources.</summary>
/// <param name="Operator">The operator with its operands, without the name of the resource.</param>
/// <param name="Digest">A SHA-256 digest of the color space and of the pattern, in hexadecimal.</param>
internal sealed record PdfPathColorSource(string Operator, string Digest);
