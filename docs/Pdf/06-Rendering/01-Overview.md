---
title: Rendering
description: Render the pages of a document to images for previews and thumbnails, choose the resolution and the background, and bound the work of hostile pages.
---

[PdfRenderer](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderer) draws a page to an image of `Meziantou.Framework.Imaging`, which can then be saved to PNG, JPEG, WebP and the other formats it writes, resized or drawn on. The types are in the [Meziantou.Framework.Pdf.Rendering](cref:Meziantou.Framework.Pdf.Rendering) namespace.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfRendererTests.cs;region=PdfRendering_RenderPage;format=md-fenced-code-block;dedent=true -->
```csharp
var page = document.Pages[0];

// 144 dpi: two pixels per point
using var image = PdfRenderer.RenderPage(page, new PdfRenderOptions { Dpi = 144 });
using var png = new MemoryStream();
image.Save(png, new Imaging.Formats.PngEncoder());
```
<!-- endref -->

`PdfRenderer.RenderPage(page, options)` and the extension method `page.Render(options)` are the same; an overload takes a `CancellationToken`, and another draws on an image of the application (see [Regions, sizes and targets](03-RegionsSizesAndTargets.md)). The image is the crop box of the page, turned by its [Rotation](cref:Meziantou.Framework.Pdf.PdfPage.Rotation), as viewers show it, in sRGB. It is an [Image\<Rgba32\>](cref:Meziantou.Framework.Imaging.Image{TPixel}): dispose of it.

## Render thumbnails

Choose the resolution from the size you want:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfRendererTests.cs;region=PdfRendering_RenderThumbnails;format=md-fenced-code-block;dedent=true -->
```csharp
public static void RenderThumbnails(string pdfPath, string outputDirectory)
{
    var document = PdfDocument.Open(pdfPath);
    for (var i = 0; i < document.Pages.Count; i++)
    {
        // The width of the page as it is shown: a rotation of 90 or 270 degrees exchanges its sides
        var page = document.Pages[i];
        var width = page.Rotation is 90 or 270 ? page.CropBox.Height : page.CropBox.Width;

        // 72 dpi is one pixel per point: the resolution that gives images 200 pixels wide
        var options = new PdfRenderOptions
        {
            Dpi = 72 * 200 / width,
            UseSystemFonts = false, // the same pixels on every machine
        };

        using var image = page.Render(options);
        image.Save(Path.Combine(outputDirectory, $"page-{i + 1}.png"));
    }
}
```
<!-- endref -->

![A thumbnail 200 pixels wide of the welcome card: a blue band with the word Welcome, a line of text and a blue rule](images/RenderThumbnails.png)

## Render many pages of a document

[PdfRenderSession](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderSession) renders the pages of one document with caches they share: the fonts, images, color spaces and functions a page reads are kept for the next pages, so that a logo or a font used on every page is decoded once. `PdfRenderer.RenderPage` reads them again for each page.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfRendererTests.cs;region=PdfRendering_RenderSession;format=md-fenced-code-block;dedent=true -->
```csharp
// The pages share the fonts, images and color spaces the session reads
using var session = new PdfRenderSession(document, new PdfRenderOptions { Dpi = 144 });
foreach (var page in document.Pages)
{
    using var image = session.RenderPage(page);
    Assert.Equal(400, image.Width);
}
```
<!-- endref -->

The work of each page is counted alone against [MaxOperations](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.MaxOperations). When the caches hold more than about 256 MB, they drop the images that were painted the longest ago, even in the middle of a page: a page that paints them again decodes them again. The caches are emptied when the session is disposed of: dispose of it once the pages are rendered. A session renders one page at a time, from one thread. It finds the cached objects by the objects of the document, so a change made to the document after a page is rendered may not be seen by the next pages: create a new session after changing the document.

## Render text faster

By default, each glyph is filled where it is, as a shape. For thumbnails, previews and the pages of many documents, set [GlyphRendering](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.GlyphRendering) to [PdfGlyphRendering.Cached](cref:Meziantou.Framework.Pdf.Rendering.PdfGlyphRendering.Cached): each glyph is copied from a coverage mask computed once for each glyph, size, rotation and position in a pixel, which draws the pages of text much faster.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfRendererTests.cs;region=PdfRendering_CachedGlyphs;format=md-fenced-code-block;dedent=true -->
```csharp
// Thumbnails of many pages: the glyphs are copied from masks the session keeps from one page to the next
var options = new PdfRenderOptions { Dpi = 36, GlyphRendering = PdfGlyphRendering.Cached };
using var session = new PdfRenderSession(document, options);
foreach (var page in document.Pages)
{
    using var thumbnail = session.RenderPage(page);
    Assert.Equal(100, thumbnail.Width);
}
```
<!-- endref -->

- The origin of each glyph moves to the nearest quarter of a pixel (the nearest pixel without [TextAntialiasing](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.TextAntialiasing)): the glyphs are up to an eighth of a pixel from where the default draws them, and the pixels of their edges differ. Keep the default when you compare the images with images you recorded.
- A [PdfRenderSession](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderSession) keeps the masks from one page to the next, up to 16 MiB: the pages that repeat a font and a size reuse them.
- The fill of the glyphs is cached. The glyphs of Type 3 fonts, the strokes of the text rendering modes and the text used as a clip are drawn as by default, so a glyph filled then stroked can be an eighth of a pixel from its stroke.

## Options

| Option | Default | Effect |
| --- | --- | --- |
| [Dpi](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Dpi) | 72 | The resolution: 72 renders one pixel per point, 144 two |
| [Width](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Width), [Height](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Height) | `null` | The size of the image instead of the resolution: see [Regions, sizes and targets](03-RegionsSizesAndTargets.md) |
| [Region](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Region) | `null` | The part of the page rendered, instead of its crop box |
| [Background](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Background) | White | The color painted before the content; `null` for a transparent background |
| [RenderAnnotations](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.RenderAnnotations) | `true` | Draws the appearances of the annotations, such as stamps and form fields |
| [Intent](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Intent) | View | Viewing, printing or exporting: selects the annotations and the layers drawn (see [Layers, annotations and printing](04-LayersAndAnnotations.md)) |
| [OptionalContentConfiguration](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.OptionalContentConfiguration), [OptionalContentGroupStates](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.OptionalContentGroupStates) | `null` | The configuration of the layers, and the layers turned on or off |
| [PathAntialiasing](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.PathAntialiasing), [TextAntialiasing](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.TextAntialiasing) | `true` | Antialiased edges, or hard edges |
| [GlyphRendering](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.GlyphRendering) | Exact | Fills each glyph where it is, or copies it from a cached mask, faster: see above |
| [UseHalftones](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.UseHalftones) | `false` | Applies the halftones of the document, as a printer would: see [Halftones](05-Halftones.md) |
| [FontResolver](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.FontResolver), [UseSystemFonts](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.UseSystemFonts) | none, `true` | The fonts that replace the fonts the document does not embed: see [Fonts that are not embedded](02-FontsThatAreNotEmbedded.md) |
| [MaxOperations](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.MaxOperations) | 50,000,000 | The work a page may do: see below |
| [Configuration](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Configuration) | `null` | The configuration of the image: its limits and allocation scope (see [Resource limits](../../Imaging/05-LoadingAndSaving/07-ResourceLimits.md)) |

[PdfRenderOptions](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions) is immutable: create the options once and render many pages with them.

## What is drawn

- **Graphics**: paths (a filled rectangle without width or height is one pixel thick), line styles, dashes, clipping by paths and text, the optional content (layers) of a configuration, and the appearances of the annotations, generated for the annotations that have none.
- **Text**: embedded TrueType, CFF, OpenType and Type 1 fonts, Type 3 fonts, the text rendering modes, and the fonts that are not embedded, replaced by other fonts.
- **Colors**: the device color spaces, ICC profiles, `CalRGB`, `CalGray`, `Lab`, `Indexed`, `Separation` and `DeviceN`; CMYK colors are converted with a CMYK profile.
- **Images**: every filter (JPEG, CMYK JPEG included, JPEG 2000, CCITT fax, JBIG2), 1 to 16 bits per component, the masks and soft masks, and the inline images (the abbreviated keys win over the full ones). An image larger than its place on the page is reduced by averaging its pixels, so that its thin lines stay visible. The color space, the decode array and the color key mask of an image apply to the samples of a JPEG file as they apply to samples that are not compressed: a CMYK JPEG file whose inks are stored inverted needs `/Decode [1 0 1 0 1 0 1 0]`, which [PdfImage.FromJpeg](cref:Meziantou.Framework.Pdf.PdfImage.FromJpeg) writes for the files of Adobe applications.
- **Shadings and patterns**: the functions, the seven types of shadings, and the colored and uncolored tiling patterns.
- **Transparency**: opacity, the blend modes, the transparency groups (isolated and knockout), the soft masks, the transfer functions (applied to the values of the sRGB components), the alpha that is shape in knockout groups, and the text knockout. The fill of a path or of a text that is also stroked is not seen through a translucent stroke. Overprint is not simulated: the page is composited in sRGB, for a screen.
- **Halftones**: ignored by default, as viewers do; applied on request (see [Halftones](05-Halftones.md)).

## Damaged and hostile pages

A damaged content is drawn as viewers draw it: an operator whose operands or resources are invalid is skipped, and a font, an image (or its mask) or a shading that cannot be read is not drawn. The rest of the page is drawn. A JPEG file that lacks its end marker is drawn, as its pixels are complete.

The work of a page is bounded: [MaxOperations](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.MaxOperations) limits the operators, glyphs and pixels it processes (a content can paint forms and patterns many times), the dashes of the lines, the pixels that the JBIG2 images decode, the steps of the functions that compute colors, and the work of combining deeply nested clipping paths. The shadings, the nesting of forms and the clips have limits of their own. An image of more than 100 million pixels is not drawn, unless it is a JPEG or JPEG 2000 image of up to 2^30 pixels, or a mask of up to 400 million pixels: these are read at a lower resolution. When [Configuration](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.Configuration) is set, its limits apply to the full size of the JPEG and JPEG 2000 images instead. The pixels a painting changes count according to the time they take: an opaque fill the least, a transparent one more, and the `Hue`, `Saturation`, `Color` and `Luminosity` blend modes, the tiling patterns and the soft masks the most. A page rendered at a high resolution therefore does more work: raise the limit when you render trusted documents of many large images or transparent shapes at 600 dpi or more. A page beyond a limit, or too large at the resolution, throws [PdfResourceLimitException](cref:Meziantou.Framework.Pdf.PdfResourceLimitException). For the files of untrusted users, also bound the read: see [Errors and limits](../05-ReadingAndModifying/06-ErrorsAndLimits.md).

## In this section

- [Fonts that are not embedded](02-FontsThatAreNotEmbedded.md): the fonts that replace them, and how to choose them.
- [Regions, sizes and targets](03-RegionsSizesAndTargets.md): part of a page, a size in pixels, an image of the application, the antialiasing, and the cancellation.
- [Layers, annotations and printing](04-LayersAndAnnotations.md): the layers, the annotations, and the rendering for printing.
- [Halftones](05-Halftones.md): the halftone screens of the document, applied as a printer would.
- [Print production](06-PrintProduction.md): simulate overprinting, render the plates of the colorants, and report the page boxes and output intents.
