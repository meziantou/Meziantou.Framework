namespace Meziantou.Framework.Pdf;

/// <summary>Why the replacement of text left a match as it is.</summary>
public enum PdfTextReplaceFailureKind
{
    /// <summary>A glyph of the match was not found in the text operators of the content: a replacement text (<c>/ActualText</c>), or text the content does not show with a text operator.</summary>
    GlyphsNotFound,

    /// <summary>The font of the match cannot show a character of the replacement, and no <see cref="PdfTextReplaceOptions.FallbackFont"/> can either.</summary>
    CannotEncode,

    /// <summary>The match is written vertically.</summary>
    VerticalText,

    /// <summary>The text of the match has a font size or a horizontal scaling of 0: the position of the replacement cannot be computed.</summary>
    DegenerateText,
}
