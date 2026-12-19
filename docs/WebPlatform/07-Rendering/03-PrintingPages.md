---
title: Printing pages
description: Lay a document out for printing with its @page rules, page breaks and page-margin boxes, and get one image per page.
---

Printing lays a document out with the `print` media type and cuts it into pages, as the print preview of a browser does:
the `@page` rules set the size and the margins of the pages, the page breaks start new pages, and the page-margin boxes
(`@top-center`, `@bottom-center`...) print headers and footers. [RenderPages](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingPrintExtensions.RenderPages) returns one image per page:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Imaging.Tests/DocumentationImageTests.cs;region=WebPlatformImaging_PrintPages;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
context.Navigate("https://example.com/", _ => """
    <!DOCTYPE html>
    <style>
      @page {
        size: 320px 200px;
        margin: 24px 24px 36px;
        @bottom-center { content: "Page " counter(page) " of " counter(pages); font: 11px sans-serif; color: #64748b }
      }
      body { margin: 0; font: 13px/1.4 sans-serif }
      h2 { margin: 0 0 8px; font-size: 18px; color: #1d4ed8 }
      .chapter { break-before: page }
    </style>
    <h2>Introduction</h2>
    <p>Each chapter starts on a new page, and the bottom margin of every page shows its number.</p>
    <div class="chapter">
      <h2>Results</h2>
      <p>The pages are laid out with the print media type.</p>
    </div>
    """);
context.EventLoop.RunUntilIdle();

// One image per page: 320x200 pixels each, as set by the @page rule
var pages = context.RenderPages();
```
<!-- endref -->

![The first page, titled Introduction, with the footer Page 1 of 2](images/PrintedPage1.png)
![The second page, titled Results, with the footer Page 2 of 2](images/PrintedPage2.png)

- [RenderPages](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingPrintExtensions.RenderPages) returns [Image\<Rgba32\>](cref:Meziantou.Framework.Imaging.Image{TPixel}) images that you own and dispose; [RenderPagesAsPng](cref:Meziantou.Framework.WebPlatform.Imaging.ImagingPrintExtensions.RenderPagesAsPng) returns PNG files.
- Each page is painted on white paper ([ScreenshotOptions.OmitBackground](cref:Meziantou.Framework.WebPlatform.Imaging.ScreenshotOptions.OmitBackground) makes it transparent), at the device pixel
  ratio of the viewport or of [ScreenshotOptions.DevicePixelRatio](cref:Meziantou.Framework.WebPlatform.Imaging.ScreenshotOptions.DevicePixelRatio).
- As in the browsers, the `beforeprint` event is fired at the window before the document is printed, and `afterprint`
  after it (also at the windows of the iframes): a listener can prepare the page for printing, such as expanding the
  collapsed sections. Its changes apply to the print, and stay in the page afterwards.
- Printing itself does not change the page on screen: the document is styled and laid out again for the print, and no
  other event is fired.
- An image or a web font used only by the print styles is fetched by the printing, but drawn only once it is loaded:
  run the event loop, then print again.
- The pages may have different sizes and margins (`@page :first`, the named pages, `:left` and `:right`): the content of a
  page whose page area has another width is laid out again in it, also when the page starts in the middle of a paragraph
  (its lines continue in the width of the new page), between the rows of a table, between the items of a column flex
  container, between the lines of a flex container that wraps (the items after the break start a new line in the width of
  the new page), or between the rows of a grid. When the number of columns of the grid depends on its width (`auto-fill`,
  `auto-fit`), the items after the break start a new row in the width of the new page; this needs items placed in their
  order (`grid-auto-flow: row`, with `dense` or not, and the items with a definite row before the break; an item with a
  definite column is placed in it). The items after the break do not fill the holes of the rows before it. Otherwise
  (an item with a definite row after the break, `grid-auto-flow: column`, an item that `dense` places before the break),
  the rest of the grid keeps the layout of the previous page (see below).
- This also applies to the content that overflows a root element or a body as tall as the first page, as many stylesheets
  make them (`html, body { height: 100% }`, `height: 100vh`): the content after the first page continues in the pages
  that follow, in their widths, also after a forced break (`break-before: page`) and when the first page is shorter or
  wider than the next ones. A page of another width may also start in the middle of an item of a column flex container,
  such as a body with `display: flex; flex-direction: column`: its lines continue in the width of the new page, also after
  a forced break in the item (a body in a root element that is a column flex container; unlike Chromium, which lays out
  such a body in the width of the first page and shrinks the document when the next pages are narrower). When the
  page starts in the empty rest of a box (a box taller than its content, or a flex item that contains the bottom margin of
  its last child) that has no background, border, outline or shadow, the box after it is laid out in the width of the new
  page; that empty rest is not kept in the page. When the content of that box takes more lines in the new width, its
  lines that the previous page already shows are not shown again: the new page starts after them, but never after the
  start of the box after it (the content that overflows a box of a fixed height may overlap it). The same applies when the page starts after empty blocks that paint
  nothing (an empty `div` between two sections), or after the bottom margin of a block that ends at the end of the
  previous page, which the break truncates: the block after them starts the new page, in its width.
- A page of another width may also start in the middle of a table row, of a flex line or of a grid row: the content of
  each cell or item continues in the width of the new page, from the line or the box where its own break is, and the
  content of all of them starts at the top of the page. As in Chromium, the cells of such a row are not aligned
  (`vertical-align`) in the new page; neither are the flex and grid items (`align-self`): an item centered or aligned at
  the end of the row continues at the top of the page too, and an aligned item that starts after the break starts the new
  page whole, beside the content of the others. A table cell or a grid item that spans the rows after its row continues
  beside them (in a grid whose number of columns depends on its width, the items after the row start the next row, beside
  it), and so does a grid item that spans the rows before the broken row (in a grid whose number of columns does not
  depend on its width). The items of a subgrid of the rows of its grid (`grid-template-rows: subgrid`) are items of these
  rows. The items of a flex line stay in one line, even when they no longer fit in the new width: they shrink, or
  overflow the container. The content of an item may also continue between the rows of a table, of a grid (also a subgrid
  of the columns) or of a column flex container of the item: its rows after the break are moved down with the content of the
  other items. When the break crosses a row of an item (a row of its grid or of its table, a flex line), the items of that
  row continue beside the others, as items of the broken row. The items must stay side by side in the new width; otherwise
  the rest of the row keeps the layout of the previous page (see below).
- A page of another width may also start in the middle of content taller than a page, which the break slices: an image, a
  box with size containment, or a line box (an inline-block taller than the page). The rest of the content continues at
  the top of the new page, and the content after it is laid out in the width of the new page. The content must be laid out
  the same way in the new width (the same size and position, and for a line box the same content), so that its rest
  continues the part printed in the previous page. Otherwise (an image as wide as its container, a centered image, a line
  that would hold more words in the new width), its rest keeps the layout of the previous page, and the content after it
  is still laid out in the width of the new page (see below).
- The same applies to an image, a box with size containment or a line box in a table cell, a flex item or a grid item (or
  an image that is the item): the content of the other cells or items continues beside its rest, from the same height.
  There, the content only needs the same size and content, as it moves with its column; otherwise the rest of the row keeps
  the layout of the previous page.
- Each change of width lays out the document again. After 256 changes, the content of the next pages keeps the width of the
  last page where the document was laid out again, whatever the width of their page area.
- A page may end in the space above the content of a table cell that is centered or aligned at the bottom
  (`vertical-align`): the content moves to the next page, and the rows beside the cell are not cut. A cell that spans
  rows taller than a page does not cut the lines of the other cells either.
- A page of another width may also start in the middle of a multi-column container: its columns in the new page have the
  width of the new page, and continue with the content of the last column of the previous page (a paragraph continues from
  its next line); its last columns are balanced as usual. The new page may also start before or after a column spanner
  (`column-span: all`), or in the columns after it. Rows of columns of a fixed height (`column-height`, with
  `column-wrap: wrap` or not) continue as with pages of the same width: a row broken by the end of the previous page
  continues with the rest of its height. A container with a height or a maximum height continues with the rest
  of it (its content that does not fit overflows in more columns, as usual). The break at the end of the last column may be
  anywhere it may be outside of the columns: between two boxes or two lines, between the rows of a table, a grid or a flex
  container, or inside one of their rows (the content of its cells or items continues side by side, as described above). An
  image or a line taller than a column is not sliced by the columns: it overflows its column. The columns may contain
  multi-column containers and absolutely positioned boxes: the ones whose containing block is in the columns are placed in
  them, the ones placed by `top` or `bottom` follow their offset in their containing block, and the ones at their static
  position (no `top` nor `bottom`) are in the column of that position, as with pages of the same width. The rest of the
  container keeps the layout of the previous page when the container has an anchored absolutely positioned box (CSS Anchor
  Positioning), when an absolutely positioned box at its static position is broken by the end of the previous page (the
  part of it already printed is not known in the new width), or when the break is inside a multi-column container of the
  columns.
- When the content at the top of a page of another width cannot be laid out again in that width (the cases above), the
  rest of it keeps the layout of the previous page: it is printed as it would continue on a page of the previous width,
  and the content after it, on the same page, is laid out in the width of the new page. When that content does not end on
  the page, the whole page keeps the width of the previous page, and the next page is tried. The whole page also keeps
  the width of the previous page when other content continues beside the end of that content (a float or an absolutely
  positioned box that extends below it, lines without height at its end): the content after it would not start after it.
- As in Chromium, the margins at a page break are dropped: the bottom margin of the last block of a page does not need to
  fit on it, and does not add a blank page at the end of the document. This includes the margin of a nested block that
  collapses with the margins of its ancestors, and the bottom margin of the block before a forced break
  (`break-before: page`), also when the page ends inside that margin (a body as tall as the page, `min-height: 100vh`),
  and also between the items of a column flex container (a body with `display: flex; flex-direction: column`).
  It also includes the margin of the last block of a body as tall as the page (`html, body { height: 100% }`) when the
  content overflows the body, also when that margin collapses with the margins of empty paragraphs after the block (unlike
  Chromium, which prints these empty paragraphs on a blank last page). As in Chromium, the page also ends in that margin
  when the body ends with it, after the page: the lines before it stay on the page. After a forced break, the top margin of
  the next block is kept.
- As in Chromium, the items of a column flex container (a body with `display: flex; flex-direction: column`) follow each
  other across the pages: when a page break pushes the lines of an item to the next page, the items after it move down
  with them, also when the container has a fixed height (`height: 100%`) that the items overflow. Unlike Chromium, the
  `orphans` and `widows` of such an item do not push it whole to the next page. An item that holds only empty blocks (a
  `div` around an empty paragraph) contains their bottom margin: when that margin crosses the end of the page, the item
  after it starts the next page, laid out in the width of that page.
- As in Chromium, a forced break after empty blocks (an empty paragraph at the start of the body) starts a new page, also
  with a body as tall as the page (`html, body { height: 100% }`): the first page holds only the empty blocks. When the
  next page has another width, its content is laid out again in that width and fills it, as in any other page. A forced
  break before the first block of the document is ignored.
- As in Gecko, unlike Chromium, a forced break at the start of a page, after empty blocks that follow another forced
  break, starts no new page: the empty blocks and the content after them stay in that page, laid out in its width (also in
  a column flex container), and break only when they do not fit there.
- The header (`thead`) and the footer (`tfoot`) of a table are repeated on each page where the table continues, as in
  Chromium, when they are not taller than a quarter of the page area (the page without its margins). A repeated header
  stays with the rows after it; a taller header is printed once, and the rows after it may start the next page (a row with
  `break-inside: avoid` that does not fit below the header moves to the next page whole).

## Print options

[PrintOptions](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions) has the options of the PDF of Playwright (`page.pdf()`), for the pages that the `@page` rules do not size:

| Option | Default | Effect |
| --- | --- | --- |
| [PageWidth](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PageWidth), [PageHeight](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PageHeight) | US Letter | The size of the pages of `size: auto`, in CSS pixels (A4 is 794x1123) |
| [MarginTop](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.MarginTop), [MarginRight](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.MarginRight), [MarginBottom](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.MarginBottom), [MarginLeft](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.MarginLeft) | 0.5 in | The margins when no `@page` rule sets them |
| [Landscape](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.Landscape) | false | Swaps the width and the height of the pages of `size: auto` |
| [Scale](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.Scale) | 1 | From 0.1 to 2: the scale of the content |
| [PrintBackground](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PrintBackground) | true | Prints the backgrounds; when false, as in a browser, the backgrounds are not printed unless `print-color-adjust: exact` |
| [PreferCssPageSize](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PreferCssPageSize) | true | Uses the `size` of the `@page` rules; when false, the pages are printed on the paper of [PageWidth](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PageWidth) x [PageHeight](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PageHeight) |
| [PageRanges](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PageRanges) | all | The pages to print, such as `1-5, 8, 11-` |
| [DisplayHeaderFooter](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.DisplayHeaderFooter), [HeaderTemplate](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.HeaderTemplate), [FooterTemplate](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.FooterTemplate) | none | HTML printed in the margins of each page, as in Chromium |

The margins, [PrintBackground](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PrintBackground) and [PreferCssPageSize](cref:Meziantou.Framework.WebPlatform.Dom.PrintOptions.PreferCssPageSize) have other defaults than `page.pdf()` of Playwright: set the
margins to 0 and the two others to false to print as Playwright does.

The header and footer templates are small documents of their own, as wide as the page: the elements of class `date`,
`title`, `url`, `pageNumber` and `totalPages` get the date, the title and the URL of the document, the number of the page
and the number of pages. Their scripts do not run.

To get a PDF document instead of images, see [PDF output](04-PdfOutput.md).
