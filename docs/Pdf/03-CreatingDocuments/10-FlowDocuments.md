---
title: Flow documents
slug: flowdocuments
description: "Build a document from headings, paragraphs, lists, images, drawings and tables: the library breaks the text into lines and the blocks into pages, and tags the document for accessibility."
---

## Build a document from blocks

The content builder draws at positions you compute. [PdfFlowDocument](cref:Meziantou.Framework.Pdf.PdfFlowDocument) computes them: you add blocks in reading order, and [Build](cref:Meziantou.Framework.Pdf.PdfFlowDocument.Build) breaks their text into lines and the blocks into pages:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfFlowDocumentTests.cs;region=Pdf_FlowDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var flow = new PdfFlowDocument(new PdfFlowOptions
{
    Title = "Quarterly report",
    Language = "en-US",
    Footer = (page, count) => $"Page {page} of {count}",
});
flow.TableOfContents()
    .Heading(1, "Summary")
    .Paragraph(text => text
        .Text("Sales grew by ")
        .Text("12%", new PdfTextStyle { Font = PdfFont.GetStandardFont(PdfStandardFont.HelveticaBold) })
        .Text(". See ")
        .Link("the website", new Uri("https://example.com")))
    .List(["North: +8%", "South: +15%"])
    .Heading(1, "Details")
    .Table(table => table
        .Columns(2, 1)
        .HeaderRow("Region", "Sales")
        .Row("North", "1,200")
        .Row("South", "1,500"));

var document = flow.Build();
```
<!-- endref -->

`Build` returns a [PdfDocument](cref:Meziantou.Framework.Pdf.PdfDocument): change it like any other document, then save it.

## Blocks

| Method | Block |
| --- | --- |
| [Heading](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Heading) | A heading of level 1 to 6, in the heading font, kept with the start of the block that follows it |
| [Paragraph](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Paragraph) | A paragraph of text, or of runs of text in several fonts, sizes and colors, with links ([PdfInlineBuilder](cref:Meziantou.Framework.Pdf.PdfInlineBuilder)) |
| [List](cref:Meziantou.Framework.Pdf.PdfFlowContainer.List) | A bulleted or numbered list, whose items hold texts or blocks (nested lists) |
| [Image](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Image) | An image with its alternate description, scaled down to fit the column and the page |
| [Drawing](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Drawing) | A drawing of the content builder, such as a chart, with its alternate description, scaled down to fit the column and the page |
| [Table](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Table) | A table: header rows repeated on each page, cells that span columns and rows and hold blocks |
| [Rule](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Rule), [Spacer](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Spacer) | A horizontal line, an empty space |
| [PageBreak](cref:Meziantou.Framework.Pdf.PdfFlowDocument.PageBreak) | The next block starts a new page |
| [Columns](cref:Meziantou.Framework.Pdf.PdfFlowDocument.Columns) | Blocks laid out in columns, which continue on the next pages |
| [TableOfContents](cref:Meziantou.Framework.Pdf.PdfFlowDocument.TableOfContents) | The headings of levels 1 to 3, with their page numbers and links to them |

- [PdfParagraphStyle](cref:Meziantou.Framework.Pdf.PdfParagraphStyle) sets the alignment (left, center, right, justified), the spaces before and after, the indentation and the text style of a paragraph; [PdfTextStyle](cref:Meziantou.Framework.Pdf.PdfTextStyle) the font, size and color of a run.
- The text is broken at the break opportunities of the Unicode line breaking algorithm, and a word longer than the line between its characters. A line feed, or another mandatory break (carriage return, form feed, U+2028...), breaks the line. A soft hyphen (U+00AD) is drawn only when the line ends there, as a hyphen. The words are hyphenated when [Hyphenate](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Hyphenate) is set: see [Hyphenation](#hyphenation).
- A paragraph whose first strong character is right to left (Hebrew, Arabic) is aligned to the right, and an embedded font shapes its text. The words of the lines are ordered by the Unicode Bidirectional Algorithm in the whole paragraph, whatever its runs, fonts and alignment. In a paragraph that has both directions, the text with brackets has a replacement text (`/ActualText`), so that a reader does not extract a bracket as its mirror.
- A heading is on the page of the headings that follow it and of the start of the next block: three lines of text, an image, a drawing, the first item of a list, or the header rows and the first row of a table.
- A table row moves to the next page or column, with the rows its cells span, when it does not fit the rest of the current one. A row taller than a page or a column is split between pages and columns, as browsers do: the content of its cells continues in the next column, below the header rows on a new page, and each part of a cell is drawn with its borders, background and padding. The header rows are not left without a row at the bottom of a page.
- The table of contents needs the pages of the headings: `Build` lays the document out again until they are stable.

## Align the columns of a table

[ColumnAlignments](cref:Meziantou.Framework.Pdf.PdfFlowTableBuilder.ColumnAlignments) sets the alignment of the text of each column, header rows included, such as amounts on the right:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfFlowDocumentTests.cs;region=PdfFlowDocument_TableAlignment;format=md-fenced-code-block;dedent=true -->
```csharp
var flow = new PdfFlowDocument(new PdfFlowOptions { Title = "Invoice", Language = "en-US" });
flow.Table(table => table
    .Columns(3, 1)
    .ColumnAlignments(PdfTextAlignment.Left, PdfTextAlignment.Right) // also for the header row
    .HeaderRow("Description", "Amount")
    .Row("Consulting, 3 days", "2,400.00")
    .Row("Training", "950.00")
    .Row(row => row
        .Cell("Total", PdfTextAlignment.Right) // instead of the alignment of the column
        .Cell("3,350.00")));

var document = flow.Build();
```
<!-- endref -->

- A cell can have its own alignment ([Cell](cref:Meziantou.Framework.Pdf.PdfFlowRowBuilder.Cell)), which overrides the one of its column. The [Alignment](cref:Meziantou.Framework.Pdf.PdfParagraphStyle.Alignment) of the style of a paragraph overrides both.
- A cell that spans several columns has the alignment of the first one.
- A column whose alignment is `null`, or that has none, starts its text at the left, or at the right when the text is right to left.
- The alignment applies to the paragraphs, the headings and the lists of the cells. The images and the drawings stay at the left, and a nested table has its own alignments.
- A table with more alignments than columns is refused with an `ArgumentException`.

## Drawings and charts

[Drawing](cref:Meziantou.Framework.Pdf.PdfFlowContainer.Drawing) reserves a box of the flow and draws it when the page is written, with the content builder of the page:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfFlowDocumentTests.cs;region=PdfFlowDocument_Drawing;format=md-fenced-code-block;dedent=true -->
```csharp
var flow = new PdfFlowDocument(new PdfFlowOptions { Title = "Progress", Language = "en-US" });
flow.Paragraph("The project is 60% complete:")
    .Drawing(width: 300, height: 20, context =>
    {
        // The box of the drawing on the page, scaled down when it is wider than the column
        var box = context.Bounds;
        context.Content
            .SetFillColor(PdfColor.FromRgb(0.85, 0.85, 0.85)).Rectangle(box).Fill()
            .SetFillColor(PdfColor.FromRgb(0.2, 0.6, 0.2)).Rectangle(box.Left, box.Bottom, box.Width * 0.6, box.Height).Fill();
    }, alternateDescription: "A progress bar at 60%");

var document = flow.Build();
```
<!-- endref -->

- [PdfFlowDrawingContext](cref:Meziantou.Framework.Pdf.PdfFlowDrawingContext) gives the page, its content builder, the box of the drawing on the page and its scale. A drawing wider than its column, or taller than a page, is scaled down: its box is smaller than its size, and the callback draws in it. The graphics state is saved before the callback and restored after it.
- The callback is called when the document is built, once for each place of the drawing: a drawing in the header rows of a table is drawn on each page where they are repeated.
- The drawing is a `Figure` of the structure tree, with its alternate description; without one, it is an artifact. [StructureElement](cref:Meziantou.Framework.Pdf.PdfFlowDrawingContext.StructureElement) is the figure, to tag what the callback draws.
- A drawing, or an image, does not break across pages: it moves to the next column or page that has room for it when it does not fit the rest of the current one.

The charts and the diagrams of `Meziantou.Framework.Pdf.VectorGraphics` flow with the `Scene` extension method, which draws their vector content in the box:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.VectorGraphics.Tests/ScenePdfRendererTests.cs;region=PdfFlowDocument_Chart;format=md-fenced-code-block;dedent=true -->
```csharp
var plot = new Plot { Title = "Sales by region", Description = "North sold 12 units, South 7.", Width = 400, Height = 300 };
plot.Add(new BarMark<(string Region, double Amount)>([("North", 12), ("South", 7)], x: sale => sale.Region, y: sale => sale.Amount));

var flow = new PdfFlowDocument(new PdfFlowOptions { Title = "Report", Language = "en-US" });
flow.Heading(1, "Sales")
    .Paragraph("The sales of the quarter, by region:")
    .Scene(plot) // a figure of the flow, scaled down to the width of the page
    .Paragraph("North sold more than South.");

var document = flow.Build();
```
<!-- endref -->

## Hyphenation

A word that does not fit at the end of a line is hyphenated when [Hyphenate](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Hyphenate) is set, with the bundled dictionary of the [Language](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Language) of the document:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfFlowDocumentTests.cs;region=PdfFlowDocument_Hyphenation;format=md-fenced-code-block;dedent=true -->
```csharp
var flow = new PdfFlowDocument(new PdfFlowOptions
{
    PageSize = new PdfSize(200, 400),
    MarginLeft = 20,
    MarginRight = 20,
    Language = "en-US",

    // The words that do not fit at the end of a line are hyphenated with the bundled dictionary of the language
    Hyphenate = true,
});
flow.Paragraph("Hyphenation of the internationalization documentation is straightforward.")
    .Paragraph("A paragraph that is never hyphenated", new PdfParagraphStyle { Hyphenate = false });

var document = flow.Build();
```
<!-- endref -->

- The dictionaries of 46 languages come with the package, see [Hyphenate words](03-Text.md#hyphenate-words). A document whose language has no dictionary is not hyphenated: [register the language](../../Unicode/10-Hyphenation.md#register-your-own-language), or set [Hyphenator](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Hyphenator) to use another one.
- [PdfParagraphStyle](cref:Meziantou.Framework.Pdf.PdfParagraphStyle) turns the hyphenation on or off for a paragraph ([Hyphenate](cref:Meziantou.Framework.Pdf.PdfParagraphStyle.Hyphenate)), or gives it the hyphenator of another language ([Hyphenator](cref:Meziantou.Framework.Pdf.PdfParagraphStyle.Hyphenator)). The headings are not hyphenated.
- A word is broken at the last hyphenation point where the line, ended by a hyphen, fits; a word longer than the line is broken at its hyphenation points before its characters. The hyphen is the hyphen-minus of the font of the word.

## Fonts and emojis

[FallbackFonts](cref:Meziantou.Framework.Pdf.PdfFlowOptions.FallbackFonts) gives the fonts of the characters the fonts of the text do not have, such as an emoji font:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfFlowDocumentTests.cs;region=PdfFlowDocument_FallbackFonts;format=md-fenced-code-block;dedent=true -->
```csharp
var flow = new PdfFlowDocument(new PdfFlowOptions
{
    Font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans" / "NotoSans-Regular.subset.ttf"),

    // The characters the font does not have, such as the emojis, are shown with the color font
    FallbackFonts = [PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-color-emoji" / "Noto-COLRv1.subset.ttf")],
});
flow.Paragraph("Office AVATAR \U0001F600 \U0001F44D\U0001F3FD");

var document = flow.Build();
```
<!-- endref -->

Each grapheme cluster is shown with the first font that has its glyphs, and measured with it, in the blocks, the table of contents, the headers and the footers. A run of text has its own list ([PdfTextStyle.FallbackFonts](cref:Meziantou.Framework.Pdf.PdfTextStyle.FallbackFonts)). The color glyphs of the fonts are drawn with their colors: see [Color and emoji fonts](04-Fonts.md#color-and-emoji-fonts).

## Pages and styles

[PdfFlowOptions](cref:Meziantou.Framework.Pdf.PdfFlowOptions) sets the size of the pages and their margins, the font, size, line height and color of the text, the heading font, and the space after the blocks. [Header](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Header) and [Footer](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Footer) give the text of the header and of the footer of each page from its number and the number of pages; they are drawn centered in the margins.

The headings are added to the outline (the bookmarks) unless [CreateOutline](cref:Meziantou.Framework.Pdf.PdfFlowOptions.CreateOutline) is `false`.

## Accessible documents

The document is tagged unless [Tagged](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Tagged) is `false`: its structure tree has a `Document` element with the headings (`H1` to `H6`), the paragraphs (`P`), the lists (`L`, `LI`, `Lbl`, `LBody`), the figures with their alternate descriptions, the tables (`Table`, `THead`, `TBody`, `TR`, `TH` with their scope, `TD`, with their spans), the links and the table of contents (`TOC`, `TOCI`). The borders, rules, headers and footers are artifacts, as well as the repeated header rows of a table: their links are on the first page of the table only.

For a PDF/UA document, embed the fonts ([Font](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Font)), set the [Title](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Title) and the [Language](cref:Meziantou.Framework.Pdf.PdfFlowOptions.Language), and set [PdfUAConformance](cref:Meziantou.Framework.Pdf.PdfDocument.PdfUAConformance) on the document `Build` returns: see [Tagged PDF and PDF/UA](../08-AccessibilityAndArchiving/02-TaggedPdfAndPdfUA.md). The attributes of the structure elements are written with [SetAttribute](cref:Meziantou.Framework.Pdf.PdfStructureElement.SetAttribute), and read with [GetAttribute](cref:Meziantou.Framework.Pdf.PdfStructureElement.GetAttribute).
