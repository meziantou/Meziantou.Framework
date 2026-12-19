namespace Meziantou.Framework.Pdf;

/// <summary>Where the text that follows a replaced text goes when the replacement is wider or narrower than the text it replaces.</summary>
public enum PdfTextReplacementFit
{
    /// <summary>The text that follows stays where it is: a wider replacement can overlap it, a narrower one leaves a gap.</summary>
    KeepPosition,

    /// <summary>
    /// The text that follows stays where it is, and a replacement wider than the text it replaces is compressed
    /// horizontally to its width (the horizontal scaling, down to half the width).
    /// </summary>
    Compress,

    /// <summary>The glyphs that follow in the same text operator move by the difference of the widths; the other text stays where it is.</summary>
    MoveFollowingText,
}
