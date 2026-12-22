---
title: Subsetting
description: Keep only the glyphs a document uses, to embed a smaller font program in a PDF file or another document.
---

A document that embeds a font, such as a PDF file, only needs the glyphs it draws. [FontSubsetter](cref:Meziantou.Framework.Fonts.FontSubsetter) makes a font program with these glyphs only:

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/FontTests.cs;region=Fonts_Subset;format=md-fenced-code-block;dedent=true -->
```csharp
static byte[] Subset(FontFace face, string text)
{
    // The glyphs the document uses; the closure adds the glyph 0 and the components of composite glyphs
    var glyphs = new HashSet<int>();
    foreach (var rune in text.EnumerateRunes())
    {
        glyphs.Add(face.MapCodePoint(rune.Value));
    }

    // A font program to embed in a document that refers to the glyphs by their identifiers, such as a PDF file:
    // the identifiers are kept, the other glyphs are empty, and there is no character map
    return face.Outlines is FontOutlineKind.TrueType
        ? FontSubsetter.SubsetTrueType(face, glyphs, keepHinting: false)
        : throw new NotSupportedException("SubsetCff gives the CFF table of a font with CFF outlines");
}
```
<!-- endref -->

- The glyph identifiers are kept: the glyphs that are not kept are empty, so that what refers to a glyph by its identifier, such as a PDF content stream or a shaped text, is unchanged.
- [GetClosure](cref:Meziantou.Framework.Fonts.FontSubsetter.GetClosure) gives the glyphs a subset keeps: the requested glyphs, the glyph 0 (`.notdef`) and the components of the composite glyphs. Identifiers that are not glyphs of the face are ignored.

| Method | Outlines | Result |
| --- | --- | --- |
| [SubsetTrueType](cref:Meziantou.Framework.Fonts.FontSubsetter.SubsetTrueType) | TrueType ([FontOutlineKind.TrueType](cref:Meziantou.Framework.Fonts.FontOutlineKind.TrueType)) | A font file with the `glyf` and `loca` tables rebuilt, the metrics tables (`head`, `hhea`, `hmtx`, `maxp`), `OS/2` and `name`, a `post` table without glyph names, and the instructions when `keepHinting` is set (otherwise the instructions of the simple and the composite glyphs are removed too) |
| [SubsetCff](cref:Meziantou.Framework.Fonts.FontSubsetter.SubsetCff) | CFF2 ([FontOutlineKind.Cff2](cref:Meziantou.Framework.Fonts.FontOutlineKind.Cff2)) | The same kind of `CFF` table, with charstrings written from the outlines: they have no subroutine and no hint |
| [SubsetCff](cref:Meziantou.Framework.Fonts.FontSubsetter.SubsetCff) | CFF ([FontOutlineKind.Cff](cref:Meziantou.Framework.Fonts.FontOutlineKind.Cff)) | A CID-keyed `CFF` table whose CIDs are the glyph identifiers: the charstrings of the glyphs that are not kept end at once, and the subroutines are kept whole. The hints are kept: the stem hints and the hint masks of the charstrings, and the alignment zones and the stem widths of the private DICTs. A glyph made of a base character and an accent by the deprecated form of `endchar` (`seac`), which finds them by their codes in the standard encoding, is written with the outlines of both and without hints: a CID-keyed font has no standard encoding. The font matrices are kept, and a font that has none gets the one of its units per em when they are not 1000 |

The result is a font program to embed, not a font to install: it has no character map and no layout tables. A method called with a face whose outlines are of the other kind throws an `ArgumentException`. [SubsetCff](cref:Meziantou.Framework.Fonts.FontSubsetter.SubsetCff) throws a [FontResourceLimitException](cref:Meziantou.Framework.Fonts.FontResourceLimitException) when the charstrings of the subset are larger than [MaxFontBytes](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxFontBytes), or when decoding the glyphs takes more than [MaxGlyphComplexity](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxGlyphComplexity) plus 64 operations per byte of the font.

## Subset an instance of a variable font

The subset of an instance of a [variable font](05-VariableFonts.md) is a static font: the glyphs, the advances and the metrics of the lines are those of the instance, and no table varies them. Formats that have no variable fonts, such as PDF, can embed it.

- The points of TrueType outlines are rounded to font units, and the composite glyphs become simple glyphs. The instructions are never kept, even when `keepHinting` is set.
- For TrueType outlines, the metrics that the `MVAR` table varies are written in `hhea`, `OS/2` and `post`. The weight class, the width class and the italic angle are those of the `wght`, `wdth` and `slnt` axes.
- A glyph that is malformed, too large for the format, or more complex than [MaxGlyphComplexity](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxGlyphComplexity), is empty. All the glyphs together may spend [MaxGlyphComplexity](cref:Meziantou.Framework.Fonts.FontResourceLimits.MaxGlyphComplexity) plus 64 operations per byte of the font: beyond, the subset throws a `FontResourceLimitException`.
- The default instance of a font with TrueType outlines is subset like a static font.
