namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>The marks that are written in Markdown. The values are ordered from the outermost to the innermost, for marks that cover the same text.</summary>
[Flags]
internal enum InlineMarks
{
    None = 0,
    Link = 1 << 0,
    Emphasis = 1 << 1,
    Strong = 1 << 2,
    Strike = 1 << 3,
    Subscript = 1 << 4,
    Superscript = 1 << 5,

    /// <summary>The text is written in a code span, which holds no other mark.</summary>
    Code = 1 << 6,
}
