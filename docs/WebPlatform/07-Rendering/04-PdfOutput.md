---
title: PDF output
description: Print a document to a PDF with selectable text, embedded fonts and images, links, bookmarks, metadata and a structure tree.
---

The `Meziantou.Framework.WebPlatform.PdfRendering` package prints a document to PDF with
<NuGetReference Id="Meziantou.Framework.Pdf" />. The document is laid out for printing,
as for [Printing pages](03-PrintingPages.md), and each page becomes a PDF page of vector graphics and text:

<InstallNuGetPackage Id="Meziantou.Framework.WebPlatform.PdfRendering" />

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.PdfRendering.Tests/PdfPrintTests.cs;region=PdfPrintExtensions_PrintToPdf;format=md-fenced-code-block;dedent=true -->
```csharp
// The rendering backend keeps and decodes the images, and rasterizes what PDF cannot draw
using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <html lang="en">
    <title>Monthly report</title>
    <style>@page { size: A4; margin: 2cm }</style>
    <h1>Monthly report</h1>
    <p>See the <a href="https://example.com/details">details</a>.</p>
    """);
context.EventLoop.RunUntilIdle();

// A tagged PDF document (PDF/UA-1): text, links, bookmarks and the structure of the document
var pdf = context.PrintToPdf(options: new PdfPrintOptions { PdfUAConformance = PdfUAConformance.PdfUA1 });
var bytes = pdf.ToByteArray();
```
<!-- endref -->

[PrintToPdf](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintExtensions.PrintToPdf) returns a [PdfDocument](cref:Meziantou.Framework.Pdf.PdfDocument), or writes the PDF to a stream. It takes the [PrintOptions](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions) of the printing (the size of the pages, the margins, the header and the footer) and the [PdfPrintOptions](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions) of the PDF:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.PdfRendering.Tests/PdfPrintTests.cs;region=WebPlatformPdf_PrintOptions;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
context.Navigate("https://example.com/invoices/42", _ => """
    <!DOCTYPE html>
    <title>Invoice 42</title>
    <h1>Invoice 42</h1>
    <p>Thank you for your order.</p>
    """);
context.EventLoop.RunUntilIdle();

using var stream = new MemoryStream(); // or a FileStream
context.PrintToPdf(stream, new PrintOptions
{
    PageWidth = 794,    // A4 at 96 dpi, in CSS px, for the pages without @page size
    PageHeight = 1123,
    MarginTop = 48,
    MarginBottom = 48,
    DisplayHeaderFooter = true,
    FooterTemplate = """<div style="width: 100%; font-size: 10px; text-align: center"><span class="pageNumber"></span> / <span class="totalPages"></span></div>""",
});
```
<!-- endref -->

Pass a `CancellationToken` to stop the printing of a page that takes too long, for example `context.PrintToPdf(printOptions, options, cancellationToken)`: it throws an `OperationCanceledException`, and the document can be printed again. [PrintOptions.MaxPages](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.MaxPages) refuses the documents that have too many pages.

## What the PDF contains

- **Text** that can be selected, searched and extracted: the glyphs of the fonts the layout used, embedded as subsets, at the positions the layout computed. Each instance of a variable font (such as the bold of the bundled sans-serif font) is embedded as a static font. The text that is drawn as paths has an invisible text at its place, so it can be selected, searched and extracted too: the fonts whose license does not allow embedding, the color glyphs made of layers, the tall brackets and radicals of MathML, and the runs with a character the font does not have. The text of a transparent color has one as well.
- **Images**, embedded once each: the elements that show the same resource share its image, and each `canvas` has its own. A JPEG image is embedded as it is, and so is the data of a PNG image without transparency that is well compressed and whose colors are not converted; the other images are compressed without loss. The browsing context needs a [RenderingBackend](cref:Meziantou.Framework.WebPlatform.Rendering.RenderingBackend) ([ImagingRenderingBackend](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingRenderingBackend)) to keep the bytes of the images. [MaxPixelsPerImage](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingRenderingBackendOptions.MaxPixelsPerImage) and [MaxImageBytesPerPage](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingRenderingBackendOptions.MaxImageBytesPerPage) limit their memory, the second one for all the images of the PDF document together, except the JPEG images embedded as they are: an image over a limit, or that there is not enough memory to decode, is not drawn, and the rest of the document is printed (see [Limits of the images](02-Screenshots.md#limits-of-the-images)). The pixels of the images stay in memory until the document is written, so the printing can use more memory than the limit.
- **Gradients**: the linear and radial gradients are vector graphics. The colors of a gradient are written once, whatever the number of shapes that it paints.
- **Links**: the `a` elements, of HTML and of SVG, are link annotations; a link to a fragment of the document goes to its place in the PDF (the element that has this `id`, or the `a` element that has this `name`), or to the content after it when it is an empty anchor (`<a id="notes"></a>`). The description of a link is its accessible name: its `aria-label`, its text or the alternate text of its image. A link in `aria-hidden` content, or around an `aria-hidden` icon, can be followed too. A description longer than 4,096 characters is truncated.
- **Bookmarks**: the headings are the outline of the document.
- **Metadata**: the title, the language, the author, the description and the keywords of the document.
- **Structure**: the PDF is tagged. Its structure tree is made from the elements (headings, paragraphs, lists, tables, figures with their alternate text, links), and the decorations are artifacts. Screen readers read it in the order of the HTML document, even when CSS shows the content in another order (`order`, `position`, `float`): write the elements in the order they should be read. The content of a shadow tree is read in its place, with the content of its slots. A table has at most 10,000 columns, as in the layout: the cells after the last one are in it.
- **Roles**: the `role` attribute is used like the HTML elements: `heading` (with `aria-level`), `list`, `table`, `img`, `navigation`, and so on. The cells of a `<table role="presentation">` are blocks, not cells. A part that is not in the element it needs, such as a `listitem` without a `list`, is a block too. A content that is directly in a table, a row or a list, such as a heading in a `role="table"`, is in a cell or an item added for it.
- **Tables**: the spans of the cells stop at the edges of the table, and the short rows end with an empty cell, so that the rows have the same number of columns.
- **Nested documents**: the content of an `iframe` is in the structure, at the place of the `iframe`. Its `title` attribute is the title of the group. `aria-hidden="true"` on the `iframe` makes its content an artifact.
- **Languages**: the `lang` attribute of the elements, inline ones included, so that each text is read in its language.
- **Generated content**: the text of `::before`, `::after` and `::marker` is read at its place. An alternative text replaces it: `content: "⚠" / "Warning"` is read "Warning", and `content: "★" / ""` is an artifact.
- **Repeated content**: the headers and the footers of the pages (the margin boxes of `@page`, such as a page number) are artifacts. The shadows and the stroke of a text are artifacts: the text is read once. The header and the footer of a table, and the `position: fixed` elements, are painted on each page and read once.
- **Size**: the structure is a part of the size of the file, which grows with the number of elements: in a long table, each cell has a structure element, and the structure can be more than half of the file. Set `Tagged` to `false` only when nobody has to read the document with a screen reader, and the size matters more.

## PDF options

| [PdfPrintOptions](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions) | Default | Effect |
| --- | --- | --- |
| [Tagged](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.Tagged) | true | Writes the structure tree |
| [IncludeLinks](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.IncludeLinks) | true | Writes the link annotations |
| [IncludeOutlines](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.IncludeOutlines) | true | Writes the bookmarks |
| [AnchorCallback](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.AnchorCallback) | none | Gets the place in the PDF of each element that has an `id`, to link to it from another PDF document |
| [PdfUAConformance](cref:Meziantou.Framework.Pdf.PdfUAConformance) | none | Writes a PDF/UA-1 document (accessible PDF) |
| [PdfAConformance](cref:Meziantou.Framework.Pdf.PdfAConformance) | none | Writes a PDF/A document (archiving) |
| [Title](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.Title) | the `title` element | The title of the PDF |
| [IgnoreFontEmbeddingRestrictions](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.IgnoreFontEmbeddingRestrictions) | false | Embeds the fonts whose embedding permissions do not allow it: you are responsible for having the right to |
| [RasterizationScale](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.RasterizationScale) | 2 | The pixels per CSS pixel of what PDF cannot draw |

## What is drawn as an image

PDF cannot draw everything that CSS can: the blurred shadows, the filters, the masks, the compositing operators other than the default one (source-over), the 3D transforms, the conic gradients and some color glyphs are drawn as images, at [RasterizationScale](cref:Meziantou.Framework.WebPlatform.PdfRendering.PdfPrintOptions.RasterizationScale) pixels per CSS pixel, in place. Such an image has the size of what is painted, not the size of the page. Their text is an invisible text at the same place, with its structure elements: it can be selected, searched, extracted and read. What is drawn again at the same place with the same appearance, such as the shadow of a `position: fixed` box on each page, is embedded once.

The color glyphs, such as the emojis, are glyphs of an embedded font: each one is written once, whatever its size and the number of times it is shown, and stays sharp when the page is zoomed. These ones are images:

- The glyphs of the `SVG ` table of a font, and the ones PDF only approximates, such as the sweep gradients and the gradients that repeat.
- The glyphs of a text with a translucent color, a gradient or a blend mode, and those of a shadow. The `opacity` property has no such limit.
- The glyphs of a right-to-left text, and the ones that show different texts in the document, such as an emoji with and without its variation selector.
- The glyphs of a font whose license does not allow embedding.

The other gradients are vector graphics. CSS interpolates their colors premultiplied by their alpha, which PDF cannot do: color stops are added between two colors with different alphas, so that the colors are the ones of the screenshots.

The image of a blurred `box-shadow` that is not rotated or skewed has one color, and the alpha of each pixel.

## Telemetry

Each call to `PrintToPdf` creates a `webplatform.print` activity, with the number of pages, and records its duration. The layout of the pages is one of its children. See [Telemetry](../11-Telemetry.md).
