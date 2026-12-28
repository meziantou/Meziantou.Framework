---
title: Extracting text
description: Get the text of the pages of a document, search a document for a word or a regular expression and highlight the matches, find where the words are, extract ruled tables, read right-to-left text in order, and know what the extraction can and cannot do.
---

[PdfPage.ExtractText](cref:Meziantou.Framework.Pdf.PdfPage.ExtractText) returns the text of a page, with a line break between the lines:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ReadDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var pageCount = document.Pages.Count;
var text = document.Pages[0].ExtractText();
```
<!-- endref -->

## Search a document

[PdfDocument.FindText](cref:Meziantou.Framework.Pdf.PdfDocument.FindText) and [PdfPage.FindText](cref:Meziantou.Framework.Pdf.PdfPage.FindText) find the occurrences of a string or the matches of a regular expression, with their glyphs and where they are:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_SearchText;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(path);

// The numbers of the pages whose text contains a word, whatever its case
var options = new PdfTextSearchOptions { IgnoreCase = true, WholeWord = true };
var pages = document.FindText("revenue", options)
    .Select(match => match.PageIndex + 1)
    .Distinct()
    .ToList();
```
<!-- endref -->

The pages are read as the matches are enumerated: stop the enumeration (`First`, `Take`, `Any`) to stop reading a large document. Each [PdfTextMatch](cref:Meziantou.Framework.Pdf.PdfTextMatch) gives its page, its [Text](cref:Meziantou.Framework.Pdf.PdfTextMatch.Text), its [Glyphs](cref:Meziantou.Framework.Pdf.PdfTextMatch.Glyphs) and its boxes.

### What the search matches

- A match can span several words and lines: a line break is a space, and so is each run of white space of the page and of the string. "brown fox" finds "brown" at the end of a line and "fox" at the start of the next one. A match does not span two pages.
- A word cut by a hyphen at the end of a line is joined: "example" finds "exam-" followed by "ple" on the next line, and the match includes the hyphen. A line that ends with a hyphen (`-`, U+2010 or a soft hyphen) after a letter is joined to a next line that starts with a letter, so a compound word cut at its hyphen ("self-" and "contained") is searched as "selfcontained". Set [JoinHyphenatedWords](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.JoinHyphenatedWords) to `false` to keep the hyphen and the line break.
- The Latin ligatures are searched as their letters ([ExpandLigatures](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.ExpandLigatures)): "office" finds a word shown with the glyph `ﬃ`.
- The lines follow each other in the order of the content, or in the reading order of the layout with [ReadingOrder](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.ReadingOrder) ([Read the columns in order](#read-the-columns-in-order)): set it when a phrase continues in the next line of a column.

| [PdfTextSearchOptions](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions) | Effect |
| --- | --- |
| [IgnoreCase](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.IgnoreCase) | The case is ignored, with the simple case mapping of Unicode, which does not depend on the culture: "ß" does not match "SS" |
| [WholeWord](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.WholeWord) | A match starts and ends at the boundaries of words: "cat" does not match "concatenate" |
| [IgnoreDiacritics](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.IgnoreDiacritics) | The accents and the other nonspacing marks are ignored: "resume" matches "résumé" |
| [JoinHyphenatedWords](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.JoinHyphenatedWords) | The words cut by a hyphen at the end of a line are joined (the default) |
| [ExpandLigatures](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.ExpandLigatures) | The ligatures are searched as their letters (the default) |
| [ReadingOrder](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.ReadingOrder) | The order of the lines |

The comparisons do not use the globalization libraries of the system: the search gives the same results in the invariant globalization mode.

### Search with a regular expression

A regular expression runs on the same text, where the white space is one space. Its own options apply, not [IgnoreCase](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.IgnoreCase) and [WholeWord](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.WholeWord): use `RegexOptions.IgnoreCase` and `\b`. [RegexMatch](cref:Meziantou.Framework.Pdf.PdfTextMatch.RegexMatch) gives the values of the groups, and [GetGroup](cref:Meziantou.Framework.Pdf.PdfTextMatch.GetGroup) a group as a match of its own, with its glyphs and boxes:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_FindTextWithRegex;format=md-fenced-code-block;dedent=true -->
```csharp
var pattern = new Regex(@"INV-(?<year>\d{4})-(?<number>\d+)", RegexOptions.None, TimeSpan.FromSeconds(1));
var numbers = new List<(string Value, IReadOnlyList<PdfRectangle> Bounds)>();
foreach (var match in document.FindText(pattern))
{
    // The value of a group, and its glyphs and boxes
    var group = match.GetGroup("number")!;
    numbers.Add((match.RegexMatch!.Groups["number"].Value, group.Bounds));
}
```
<!-- endref -->

Give the regular expressions of untrusted users a timeout: the search throws `RegexMatchTimeoutException` when it expires.

### Highlight the matches

[Bounds](cref:Meziantou.Framework.Pdf.PdfTextMatch.Bounds) has a rectangle for the part of the match on each line, the box of its glyphs without the spaces at its ends. Give them to [AddTextMarkup](cref:Meziantou.Framework.Pdf.PdfAnnotationCollection.AddTextMarkup) to highlight the match:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_HighlightText;format=md-fenced-code-block;dedent=true -->
```csharp
// Highlights the matches: one rectangle per line of each match
foreach (var match in document.FindText("the third quarter"))
{
    match.Page.Annotations.AddTextMarkup(PdfTextMarkupKind.Highlight, match.Bounds);
}
```
<!-- endref -->

The rectangles are in the default user space of the page, as the boxes of the text layout. The rectangle of rotated text is larger than the text: [Quadrilaterals](cref:Meziantou.Framework.Pdf.PdfTextMatch.Quadrilaterals) has the box of each part along the direction of the writing, from the start of its first glyph to the end of its last one, and from the lowest descent to the highest ascent of its fonts. To remove the matches from the document, see [Redact text](../07-Security/05-Redaction.md#redact-text).

## Find where the text is

[PdfPage.ExtractTextLayout](cref:Meziantou.Framework.Pdf.PdfPage.ExtractTextLayout) returns the same text with its position: the [lines](cref:Meziantou.Framework.Pdf.PdfTextLine), their [words](cref:Meziantou.Framework.Pdf.PdfTextWord) and their [glyphs](cref:Meziantou.Framework.Pdf.PdfTextGlyph), each with its bounding box. Use it to highlight the results of a search, to redact a word or to group the cells of a table:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_FindTextPositions;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var layout = document.Pages[0].ExtractTextLayout();

// The boxes of a word, in the coordinates of the page (points, from its bottom left corner)
var boxes = new List<PdfRectangle>();
foreach (var line in layout.Lines)
{
    foreach (var word in line.Words)
    {
        if (word.Text.Equals("grew", StringComparison.OrdinalIgnoreCase))
        {
            boxes.Add(word.Bounds);
        }
    }
}
```
<!-- endref -->

- The coordinates are in the default user space of the page: points, from the origin of its media box, with the y axis upward, before the rotation of the page ([PdfPage.Rotation](cref:Meziantou.Framework.Pdf.PdfPage.Rotation)).
- A glyph has its origin on the baseline, the point where the next glyph goes, its font size in user space, the name of its font and the angle of the writing direction (0 for horizontal text, -90 for text written vertically). The font size of a Type 3 font whose glyphs are not drawn at the size of the font, such as a bitmap font shown with a font size of 1, is the height of its glyphs.
- The box of a glyph goes from its origin to the next one, and from the descent to the ascent of its font. Text that is rotated or written vertically gets the smallest rectangle that contains its box.
- The box of a line or a word contains the boxes of its glyphs. The words are the glyphs between two spaces.

## Read the columns in order

By default, the lines are in the order of the content. A page with several columns whose lines are painted from left to right across the gutter gives the lines of the columns mixed together. With [PdfTextReadingOrder.Layout](cref:Meziantou.Framework.Pdf.PdfTextReadingOrder.Layout), the extraction finds the blocks of the page from its blank spaces and reads the columns one after the other. Each [block](cref:Meziantou.Framework.Pdf.PdfTextBlock) is a paragraph or a part of a column, a convenient unit to index or to give to a language model:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ExtractTextInReadingOrder;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var options = new PdfTextExtractionOptions { ReadingOrder = PdfTextReadingOrder.Layout };
var layout = document.Pages[0].ExtractTextLayout(options);

// The blocks of the page (columns, paragraphs) in reading order, for example to index them separately
var chunks = new List<string>();
foreach (var block in layout.Blocks)
{
    chunks.Add(block.Text);
}
```
<!-- endref -->

[ExtractText](cref:Meziantou.Framework.Pdf.PdfPage.ExtractText) takes the same options and returns the lines in the same order.

- The page is cut recursively (an XY-cut): at the vertical blank spaces that cross it from top to bottom, at least as wide as the font size of the body of the page (the gutters, read from left to right), or else at the horizontal blank spaces that cross it from left to right, at least half the font size high (read from top to bottom). A title or a footer that crosses the gutter is read before or after the columns.
- A line of the content is split at its gaps wider than its font size, then joined again when no gutter separates the pieces: the spaces of a justified line do not split it.
- The positions are those of the page as it is displayed, after its rotation.
- The lines of a block are sorted by their baselines, from top to bottom; a block that has text written vertically or rotated keeps the order of the content.
- The columns are read from left to right, also for the right-to-left scripts. The cells of a table are blocks, read column by column when blank spaces separate the columns.

## Extract a ruled table

[PdfTableExtractor](cref:Meziantou.Framework.Pdf.PdfTableExtractor) rebuilds a table drawn with rules (lines or thin rectangles) in a region of a page: the rules make the grid, and the words fill its cells:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfTextExtractionTests.cs;region=Pdf_ExtractTable;format=md-fenced-code-block;dedent=true -->
```csharp
var read = PdfDocument.Open(file);
var result = PdfTableExtractor.Extract(read.Pages[0], new PdfRectangle(40, 300, 420, 790));
if (result.Succeeded)
{
    var amount = result.Table[1, 2];
}
```
<!-- endref -->

- [Rows](cref:Meziantou.Framework.Pdf.PdfExtractedTable.Rows) lists the rows from the top, each with the text of its cells from the left; the lines of a cell are separated by line feeds. [ColumnBoundaries](cref:Meziantou.Framework.Pdf.PdfExtractedTable.ColumnBoundaries) and [RowBoundaries](cref:Meziantou.Framework.Pdf.PdfExtractedTable.RowBoundaries) give the positions of the rules.
- The region must contain the whole grid, its outer border included. Rules closer than [Tolerance](cref:Meziantou.Framework.Pdf.PdfTableExtractionOptions.Tolerance) are the same line, and filled rectangles thinner than [MaxRuleThickness](cref:Meziantou.Framework.Pdf.PdfTableExtractionOptions.MaxRuleThickness) are rules. A curve is not a rule: a rule can stop before the end of its row or column by twice the tolerance, as the sides of a border with rounded corners do.
- When a table cannot be rebuilt correctly, there is no table: [Failure](cref:Meziantou.Framework.Pdf.PdfTableExtractionResult.Failure) tells why, and [Message](cref:Meziantou.Framework.Pdf.PdfTableExtractionResult.Message) where.

| [PdfTableExtractionFailureKind](cref:Meziantou.Framework.Pdf.PdfTableExtractionFailureKind) | Reason |
| --- | --- |
| [NoGrid](cref:Meziantou.Framework.Pdf.PdfTableExtractionFailureKind.NoGrid) | Fewer than two horizontal or two vertical rules, such as a table laid out with spaces, or rules that do not cover the outer border |
| [MergedCells](cref:Meziantou.Framework.Pdf.PdfTableExtractionFailureKind.MergedCells) | A cell spans several rows or columns: a rule between two cells is missing |
| [NonHorizontalText](cref:Meziantou.Framework.Pdf.PdfTableExtractionFailureKind.NonHorizontalText) | Text of the region is rotated or written vertically |
| [ImageOnly](cref:Meziantou.Framework.Pdf.PdfTableExtractionFailureKind.ImageOnly) | The region has images but no text, such as a scanned table |

## Search text written with ligatures

A font can show "fi" with one glyph whose character is the ligature `ﬁ` (U+FB01): the extracted word does not contain the letters "fi". [PdfTextExtractionOptions.ExpandLigatures](cref:Meziantou.Framework.Pdf.PdfTextExtractionOptions.ExpandLigatures) replaces the Latin ligatures (U+FB00 to U+FB06) by their letters:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ExpandLigatures;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var options = new PdfTextExtractionOptions { ExpandLigatures = true };
var text = document.Pages[0].ExtractText(options);
```
<!-- endref -->

By default, the text is exactly what the fonts give. [FindText](cref:Meziantou.Framework.Pdf.PdfPage.FindText) expands the ligatures by default ([Search a document](#search-a-document)).

## Right-to-left text

The text of the right-to-left scripts, such as Hebrew and Arabic, is extracted in the order it is read, whatever the order in which the document draws it. Documents draw these lines in one of two ways: in the order of the text, each glyph or word to the left of the previous one, or in the order of the display, from left to right. A line that has right-to-left characters is sorted from left to right, then put back in the order of the text by the Unicode Bidirectional Algorithm (UAX #9):

- The words and the glyphs of the [text layout](cref:Meziantou.Framework.Pdf.PdfTextLayout) are in the order of the text too.
- The numbers and the left-to-right words in a right-to-left line keep their order, and the brackets of right-to-left text get their mirrored character: `(` and `)` are swapped, as when the text is displayed. A replacement text (`/ActualText`) is not mirrored: it is the text in logical order, not a glyph.
- The nonspacing marks (the points of Hebrew, the harakat of Arabic) follow the letter they are painted over, whatever the order in which the document draws them. A mark at the edge of two letters is the mark of the one before it in the order of the text.
- The direction of a line is the direction of most of its strong characters. A line without right-to-left characters keeps the order of the content.

## How the text is extracted

- The glyphs are read in the order of the content, and turned back into characters with the encoding of their font, its `ToUnicode` map or the names of its glyphs. The documents the library writes have what the extraction needs, embedded fonts included.
- The Chinese, Japanese and Korean fonts that use a predefined encoding (such as `90ms-RKSJ-H`, `GBK-EUC-H`, `UniJIS-UCS2-H` or `KSCms-UHC-H`) give their text without a `ToUnicode` map: the codes are split with the code space of the encoding and decoded with its character set (Shift-JIS, EUC, GBK, GB 18030, Big Five, UHC or Unicode).
- The Chinese, Japanese and Korean fonts of the character collections of Adobe (`Japan1`, `GB1`, `CNS1`, `Korea1`, `KR`) whose codes are the character identifiers of the collection (`Identity-H`, `Identity-V` or an embedded encoding) give their text without a `ToUnicode` map, with the characters that the Unicode encodings of these collections give to the glyphs. A glyph of the vertical writing mode, such as a bracket, gives the character of the horizontal one.
- The text written vertically follows the vertical metrics of its font (`/W2` and `/DW2`).
- The glyphs are joined into lines by their positions. A gap between two glyphs of a line becomes a space (0.15 of the font size, less for a condensed text), and a new line becomes a line break, even when the document draws each word separately. The character and word spacing are not gaps. A line that has right-to-left text is put in the order of the text ([Right-to-left text](#right-to-left-text)).
- A replacement text (`/ActualText`) replaces the glyphs it covers, such as a ligature or a right-to-left run. Its box goes from the start of its first glyph to where its glyphs end: the `TJ` adjustments that move the pen back over a glyph shorten that glyph, so a glyph whose advance is cancelled, such as the glyph a font shapes for a variation selector, does not widen it.
- The text of the forms the page paints is included.

## Limits

- By default, the lines are in the order of the content: a document that draws the text in another order than it is read gives it in that order. Only the glyphs of a right-to-left line are reordered. The reading order of the layout ([Read the columns in order](#read-the-columns-in-order)) follows the blank spaces of the page: columns that no blank space separates, such as text that flows around an image, are not detected, and the columns of vertical writing are not ordered.
- A text drawn as paths or as an image (a scanned page) has no characters to extract.
- A glyph whose position or size is not a finite number (a font size or a matrix so large that the coordinates overflow) is not on the page: it is not extracted.
- A font without encoding information, such as some embedded fonts of old documents, can give wrong characters.
- The predefined encodings of the CNS 11643 and GB/T 12345 character sets (`CNS-EUC-H`, `GBT-EUC-H`, ...) and the characters of the Hong Kong extensions of Big Five have no text without a `ToUnicode` map. In the character collections of Adobe, the variants of a glyph that no Unicode encoding of the collection selects (about 6,600 of the 23,060 glyphs of `Japan1`, 2,700 glyphs of the Korean collections, and a few hundred of the others) have no text without a `ToUnicode` map either: the glyphs are left out of the text, and [FindText](cref:Meziantou.Framework.Pdf.PdfPage.FindText) and [RedactText](cref:Meziantou.Framework.Pdf.PdfPage.RedactText) do not find them. The widths of the glyphs of a font with a predefined encoding other than `Identity-H` and `Identity-V` are its default width: the positions of its glyphs, and the spaces found from them, can be off.
- The boxes of the glyphs use the ascent and descent of the font, not the outline of each glyph.
- A font that is not a standard font and gives no widths (an invalid font) has estimated widths, those of Helvetica, Times or Courier: the boxes of its glyphs, and the position of what follows them on the line, are not exact.
- A page whose content runs too many operators, such as forms that paint forms many times, throws [PdfResourceLimitException](cref:Meziantou.Framework.Pdf.PdfResourceLimitException) instead of running for a long time.
