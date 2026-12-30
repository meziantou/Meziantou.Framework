---
title: Redaction
description: Remove text, graphics, image pixels, annotations and form values from areas of a page, or every occurrence of a text in a document, so that they cannot be read back from the saved file.
---

Drawing a black rectangle over a text hides it on the screen, but the text is still in the file: it can be selected, copied, extracted and found by a search of the bytes. [PdfPage.Redact](cref:Meziantou.Framework.Pdf.PdfPage.Redact) removes what the page shows in areas, then paints the areas over.

## Redact an area

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_Redact;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new PdfDocument();
var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
var page = document.Pages.Add(PdfSize.A4);
page.CreateContentBuilder()
    .DrawText("Name: John Smith", font, 12, 72, 720);

// Removes the content under the rectangle and paints it black; the document can then only be saved as a whole
var result = page.Redact([new PdfRectangle(108, 715, 200, 732)]);
var redacted = PdfDocument.Open(document.ToByteArray());

Assert.Equal("Name:", redacted.Pages[0].ExtractText().Trim());
```
<!-- endref -->

The areas are rectangles in the default user space of the page: points (1/72 inch) from the lower-left corner of the media box, the coordinates of [ExtractTextLayout](cref:Meziantou.Framework.Pdf.PdfPage.ExtractTextLayout) and of [GetImages](cref:Meziantou.Framework.Pdf.PdfPage.GetImages).

## Redact text

[PdfDocument.RedactText](cref:Meziantou.Framework.Pdf.PdfDocument.RedactText) and [PdfPage.RedactText](cref:Meziantou.Framework.Pdf.PdfPage.RedactText) find a string or a regular expression in the text ([Search a document](../05-ReadingAndModifying/03-ExtractingText.md#search-a-document)) and redact the glyphs of each match:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_RedactText;format=md-fenced-code-block;dedent=true -->
```csharp
// Removes every occurrence of the name from the pages, whatever its case
var result = document.RedactText("John Smith", new PdfTextSearchOptions { IgnoreCase = true });
var redacted = PdfDocument.Open(document.ToByteArray());

Assert.Equal(2, result.MatchCount);
Assert.Equal("Contact: , project lead", redacted.Pages[0].ExtractText());
```
<!-- endref -->

To redact a part of the matches, such as a group of a regular expression, give the matches to redact to [RedactText](cref:Meziantou.Framework.Pdf.PdfDocument.RedactText):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_RedactTextGroup;format=md-fenced-code-block;dedent=true -->
```csharp
// Removes the numbers and keeps the labels: the redaction takes the groups of the matches
var pattern = new Regex(@"(?:Phone|Fax): (?<number>[0-9-]+)", RegexOptions.None, TimeSpan.FromSeconds(1));
var numbers = document.FindText(pattern).Select(match => match.GetGroup("number")!).ToList();
document.RedactText(numbers);
```
<!-- endref -->

- The areas are the boxes of the parts of the matches on each line, made smaller where they touch the box of another glyph, so that the glyphs around a match stay, the lines above and below included. The areas of text that is neither horizontal nor vertical are the boxes of its glyphs: they are rectangles, so they can reach the glyphs next to the match, which are removed too.
- A glyph whose outline reaches into an area, such as the overhang of an italic letter, is removed, as is a glyph whose text cannot be extracted. The annotations that touch the areas are removed as by [Redact](cref:Meziantou.Framework.Pdf.PdfPage.Redact).
- The paths, the shadings and the pixels of the images are redacted in the whole boxes of the matches, not only in the smaller areas: on a scanned page, the word that is visible is in the image. When the lines of the text layer overlap, the image of a neighbor line can lose the part that is in the box of a match.
- The areas that are painted are as wide as the text removed: see [What the result can tell](#what-the-result-can-tell).
- The pages of the document are searched and redacted one after the other. When a page throws, the pages before it stay redacted.
- [PdfTextRedactionResult](cref:Meziantou.Framework.Pdf.PdfTextRedactionResult) gives the matches, and what was removed from each page in [PageResults](cref:Meziantou.Framework.Pdf.PdfTextRedactionResult.PageResults).

## Redact words found in the text

The text layout gives the box of each word, line and glyph: redact the boxes of the words to remove.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_RedactWords;format=md-fenced-code-block;dedent=true -->
```csharp
// The boxes of the words to remove, found in the text of the page
var areas = page.ExtractTextLayout().Lines
    .SelectMany(line => line.Words)
    .Where(word => word.Text.All(char.IsAsciiDigit))
    .Select(word => word.Bounds);
page.Redact(areas);
```
<!-- endref -->

## Mark regions to redact

A reviewer can mark the regions to remove first, and the redactions are applied later. A redaction annotation ([AddRedaction](cref:Meziantou.Framework.Pdf.PdfAnnotationCollection.AddRedaction)) outlines its regions in red, and the content stays until [ApplyRedactions](cref:Meziantou.Framework.Pdf.PdfDocument.ApplyRedactions) removes it:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfNavigationTests.cs;region=Pdf_RedactionAnnotations;format=md-fenced-code-block;dedent=true -->
```csharp
// A reviewer marks the regions to remove; the content stays until the redactions are applied
page.Annotations.AddRedaction([new PdfRectangle(105, 45, 160, 65)], overlayText: "REDACTED");
var applied = document.ApplyRedactions();
```
<!-- endref -->

- The content of the regions of each redaction annotation is removed as [Redact](cref:Meziantou.Framework.Pdf.PdfPage.Redact) removes it, and the redaction annotations are removed.
- Each region is painted with the [InteriorColor](cref:Meziantou.Framework.Pdf.PdfRedactAnnotation.InteriorColor) of its annotation, or [FillColor](cref:Meziantou.Framework.Pdf.PdfRedactionOptions.FillColor) when it has none, and its [OverlayText](cref:Meziantou.Framework.Pdf.PdfRedactAnnotation.OverlayText) is drawn in it, in Helvetica, black or white on a dark color. The overlay text is content of the page: the text extraction reads it. A region whose width or height is too large to be a finite number is not painted.
- The redaction annotations of a file, added by a viewer, are applied the same way.

## What is removed

The content of the page is rewritten, and so is the content of the forms it paints:

- **Text**: the glyphs whose box touches an area, or that paint in it (their outline, and its stroke when the text is stroked, can go beyond their box), the invisible ones included (the text layer of a scanned page). The other glyphs stay in place, even on the same line. A Type 3 glyph whose bounds cannot be established is removed.
- **Text without widths**: a font that is not a standard font and gives no widths (an invalid font, which the viewers still show) does not tell where its glyphs are: each viewer places them with the widths of the font it uses instead. Such a text can be anywhere from its start to the end of the line, so an area that touches this part of the line removes the text, and what the content shows after it on the line, whatever its font.
- **Shadings**: a gradient painted by the `sh` operator fills the clipping region. It is removed when the region lies inside an area, and clipped so that nothing of it is painted in the areas when it touches one. The region is bounded by the rectangle of its clipping paths. [RedactedShadingCount](cref:Meziantou.Framework.Pdf.PdfRedactionResult.RedactedShadingCount) counts them.
- **Paths**: the subpaths that lie inside an area are removed. A path that crosses an area is kept, clipped so that nothing of it is painted in the area. A path that an operator interrupts before it is painted (a malformed content, which some viewers paint with the next path) is removed with the next path when they could paint in an area.
- **Images**: the pixels under an area are erased (transparent). The image is replaced by a copy without them, stored in sRGB, as JPEG when it was JPEG; an image without pixels left is removed.
- **Content that is almost flattened to a line**: the transformation matrix of a content can flatten it so much that the place of the areas in it cannot be computed. A shading, a path or an image that touches an area is then removed as a whole. [RemovedPathCount](cref:Meziantou.Framework.Pdf.PdfRedactionResult.RemovedPathCount) counts these paths.
- **Forms**: a form XObject that loses content is replaced on this page by a redacted copy. The other pages that paint the form are not changed. A form whose `/BBox` touches no area shows nothing in the areas, but the text and the images it clips can be extracted: the glyphs whose box touches an area, and the pixels under it, are removed from it too.
- **Annotations**: the annotations whose rectangle touches an area, with their pop-ups. A form field whose widgets are all removed is removed with its value, its default value and its scripts, and it leaves the calculation order of the form. The XFA form of the document is removed as a whole when an area touches a widget, as its data holds the values of the fields too: the viewers then show the fields that are kept. Set [RemoveAnnotations](cref:Meziantou.Framework.Pdf.PdfRedactionOptions.RemoveAnnotations) to `false` to keep them.
- **Replacement texts**: the `/ActualText`, `/Alt` and `/E` entries of the marked-content sequences that lose content, which could tell what was removed, the files associated with them, and the private entries of their property lists.
- **What nothing shows**: in a content that changes, the property lists of the marked-content points (`DP`), the operands of the operators that do not exist and the strings that no operator uses. The forms and the images that the page has in its resources and does not paint are removed too, unless an annotation has an appearance without resources, which can use those of the page.
- **Thumbnail and private data**: the thumbnail of the page (`/Thumb`), its metadata, its associated files (`/AF`), and the private data of the application that made it (`/PieceInfo`), which can be an editable copy of the page. The redacted copy of a form only keeps the entries that paint it: it has no name, private data, metadata, associated files, OPI information or reference to a page of another file. The private data of the document is removed too.

- **References of the structure tree**: an element of a tagged document can have an image or a form as its content. Once no page paints the original anymore, the element gets the redacted copy, or loses the reference when nothing is left. The titles, the alternate descriptions and the replacement texts of the elements themselves are not changed: check them when they can tell what was removed.

[PdfRedactionResult](cref:Meziantou.Framework.Pdf.PdfRedactionResult) counts what was removed. The areas are painted black; set [FillColor](cref:Meziantou.Framework.Pdf.PdfRedactionOptions.FillColor) to another color, or to `null` to paint nothing.

## What the result can tell

- The glyphs kept stay in place. The position of the text kept **after** an area on the same line therefore shows the width of what was removed, and so does the painted area when it is tight to the text, as those of `RedactText` are. With the font known, a width can be enough to choose between a few names or amounts. When this matters, redact an area that is larger than the text, up to the end of its line. Nothing is written about the glyphs removed at the end of a line.
- A text that clips what is painted after it (a picture shown through letters) still clips when it loses its glyphs: nothing that was hidden is shown.

## Save the redacted document

Save the document in full ([Save](cref:Meziantou.Framework.Pdf.PdfDocument.Save), [ToByteArray](cref:Meziantou.Framework.Pdf.PdfDocument.ToByteArray)): it only writes the objects the document uses, so the removed content is not in the file, unless something else of the document uses it ([Shared resources](#shared-resources)). An incremental update keeps the bytes of the original file, which contain the removed content: [SaveIncremental](cref:Meziantou.Framework.Pdf.PdfDocument.SaveIncremental) throws `InvalidOperationException` once a page is redacted. The signatures of the document are not valid anymore.

## Shared resources

A form, an image or a content stream can be used several times: painted twice on a page, on several pages, or by an annotation. The redaction replaces it by a copy where an area touches it, and the other uses keep the original with **all its content**: the saved file still contains what was removed, and it can be extracted. [FindRetainedResources](cref:Meziantou.Framework.Pdf.PdfRedactionResult.FindRetainedResources) lists the originals the document still uses:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_RedactRetainedResources;format=md-fenced-code-block;dedent=true -->
```csharp
var result = document.Pages[0].Redact([area]);

// The form is painted a second time, outside the area: its content is still in the saved file
var retained = result.FindRetainedResources();
```
<!-- endref -->

To remove the content from the whole file, redact every place that shows it: the list is then empty. The method reads the whole document, so call it once all the pages are redacted. It does not look for copies of the content in other objects. [ApplyRedactions](cref:Meziantou.Framework.Pdf.PdfDocument.ApplyRedactions) keeps the shared resources the same way.

## What is not removed

- The content of the tiling patterns, the definitions of the shadings, the soft masks, the glyphs of Type 3 fonts, and the appearances of the annotations that are kept.
- The value of a form field that has another widget, or another child, outside the areas: the field is kept with its value. Redact all its widgets, on every page.
- The text of the document outside the pages: its metadata, its bookmarks, its attached files and their names, the alternate descriptions of its structure elements.
- The scripts and the other actions of the page (`/AA`), the titles of its article threads (`/B`), and the entries of the page that the PDF specification does not define.
- The paths of the forms whose `/BBox` touches no area: they are clipped out of the areas, but stay in the file.
- The images of these forms that cannot be decoded, and the forms that cannot be decoded or that are nested more than 32 levels deep.
- The parts of the paths that cross an area: their coordinates stay in the file, clipped out of the area.

When a content stream the areas touch, or an image under an area that no `/BBox` clips out of the areas, cannot be decoded, the method throws, and the page is not changed. An image larger than the limits of the image configuration (a side of more than 32768 pixels by default) throws `PdfResourceLimitException`. So does a damaged image of more than 16,777,216 pixels whose data holds less than a quarter of them, even in a form whose `/BBox` clips it out of the areas.
