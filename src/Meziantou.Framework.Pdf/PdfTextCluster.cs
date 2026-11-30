using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf;

/// <summary>A part of a text and where it is, for <see cref="PdfContentBuilder.DrawInvisibleText"/>: a character with its marks, an emoji sequence, or a word.</summary>
/// <param name="Text">The text.</param>
/// <param name="X">The horizontal position of its start, in text space units.</param>
/// <param name="Y">The vertical position of its baseline, in text space units.</param>
/// <param name="Width">Its width, in text space units.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PdfTextCluster(string Text, double X, double Y, double Width);
