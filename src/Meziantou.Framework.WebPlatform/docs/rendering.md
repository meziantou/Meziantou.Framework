# Rendering

The library computes the layout of the documents (see [layout.md](layout.md)) and paints them, but it never draws pixels
by itself: the core library has no graphics dependency (it stays trimming- and AOT-compatible). The painting produces a
backend-agnostic **display list**, and a **rendering backend**, plugged into the browsing contexts like a
[script engine](scripting.md), rasterizes it, decodes the images and draws the canvases.

```csharp
using Meziantou.Framework.Imaging;             // Image<Rgba32>
using Meziantou.Framework.WebPlatform.Imaging; // the Meziantou.Framework.WebPlatform.Imaging package

using var context = new BrowsingContext(new BrowsingContextOptions
{
    Viewport = new ViewportOptions { Width = 1280, Height = 720, DevicePixelRatio = 2 },
    DocumentLoader = DocumentLoader.Create(), // the style sheets, the fonts and the images of the page
    RenderingBackend = new ImagingRenderingBackend(),
});

context.Navigate("https://example.com/");
await context.EventLoop.RunUntilIdleAsync();

// The viewport (2560x1440 pixels), as PNG bytes or as an image of Meziantou.Framework.Imaging
await File.WriteAllBytesAsync("page.png", context.TakeScreenshotAsPng());
using Image<Rgba32> image = context.TakeScreenshot();

// The border box of an element (the rectangle of getBoundingClientRect()), at another scale
using var element = context.Document.QuerySelector("h1")!.TakeScreenshot(new ScreenshotOptions { DevicePixelRatio = 1 });
```

Without a backend (the default, `BrowsingContextOptions.RenderingBackend` is null):

- nothing is rasterized: the layout and the geometry APIs (CSSOM View, the hit testing, the observers) work as usual;
- the APIs that need pixels behave as in a user agent that does not support them: `canvas.getContext('2d')` and
  `offscreenCanvas.getContext('2d')` return null (`Path2D`, `toDataURL()` and `toBlob()`, which serialize the bitmap as
  PNG, still work);
- the images are not decoded (only the natural size is read from their header), and their encoded bytes are not kept (except
  the ones of the SVG images, whose documents are painted by the library): `img.decode()` resolves once the image is
  available, `createImageBitmap()` rejects the images and the blobs with an `InvalidStateError` (the bitmaps of the
  `ImageData`, `ImageBitmap` and `canvas` sources are created as usual);
- the display list is still painted for the [paint timing](#paint-timing);
- the snapshots of the [view transitions](view-transitions.md) are display lists, drawn in the display list of the document.

## Screenshots

The `Meziantou.Framework.WebPlatform.Imaging` package adds extension methods (`ImagingScreenshotExtensions`):

| Method | Result |
| --- | --- |
| `BrowsingContext.TakeScreenshot(options)` | The viewport of the active document of the browsing context, as an `Image<Rgba32>` of [Meziantou.Framework.Imaging](https://www.nuget.org/packages/Meziantou.Framework.Imaging) (owned by the caller) |
| `Document.TakeScreenshot(options)` | The viewport of a document (the area of its `iframe` for a nested document: transparent where the document paints nothing) |
| `Element.TakeScreenshot(options)` | The border box of an element in its viewport (`getBoundingClientRect()`, transforms included), rounded outwards to device pixels, with what is painted over it; the parts outside of the viewport are painted too |
| `TakeScreenshotAsPng(options)` | The same screenshots, encoded as PNG |
| `TakeScreenshotAsJpeg(options)` | The same screenshots, encoded as JPEG (composited over white, quality `ScreenshotOptions.Quality`, 80 by default as in Chromium, chroma subsampled 4:2:0) |

The `ScreenshotOptions` are the ones of the screenshots of Playwright:

| Option | Playwright | Effect |
| --- | --- | --- |
| `DevicePixelRatio` | `scale: 'css'` (1) | The number of pixels per CSS px (see below) |
| `OmitBackground` | `omitBackground` | The canvas of a top-level document is transparent instead of its canvas color (white, or the dark color of a dark color scheme): the backgrounds of the document (the root element, the body propagated to the canvas) are still painted, the rest is transparent (e.g. a transparent SVG document). The printed pages have no white paper. Ignored by the JPEG screenshots |
| `FullPage` | `fullPage` | The whole scrolling area of the viewport from the origin of the document (`scrollWidth` x `scrollHeight`, at least the viewport), without the scrollbars of the viewport. The layout does not change (`vh` and the media queries still see the viewport); a fixed element is painted once, where it is at the current scroll position |
| `Clip` | `clip` | An area in CSS px, relative to the viewport (to the document with `FullPage`), clipped to it; an area empty once clipped throws an `ArgumentException` |
| `Quality` | `quality` | The quality of the JPEG screenshots (0 to 100) |

The screenshots are compared with the ones of Playwright by `ChromiumDiff --render` (see
[fuzzing.md](fuzzing.md#comparing-the-exports-with-playwright)).

- The size of a screenshot is the size of the area in CSS px multiplied by the device pixel ratio:
  `ViewportOptions.DevicePixelRatio` by default, or `ScreenshotOptions.DevicePixelRatio` (which scales the painting
  without changing the layout: the media queries still see the ratio of the viewport). The screenshot of a viewport
  includes its [scrollbars](#scrollbars) (or their empty gutters). The pixels are sRGB, 8 bits per component, not
  premultiplied (`Rgba32`); the canvas of a top-level document is drawn over its canvas color (white, unless
  `OmitBackground`).
- A screenshot paints the current state of the document: the layout is computed when it is out of date, as by the geometry
  APIs (call it from the thread of the event loop, after the resources are loaded, e.g. after `RunUntilIdleAsync()`). The
  display list is cached by the document: two screenshots without change in between paint it once.
- The rasterizer culls what the bitmap cannot show (`DisplayListRasterizer.Culling.cs`): a rectangle, a rounded rectangle,
  a ring or a glyph run whose bounds, spread by the reach of its stroke and its blur (and, for the glyphs, by the larger of
  4 ems and the `head` box of the font), are outside of the bitmap is skipped, and so is the scope of a rounded or path clip
  outside of it. The glyphs of a run of 64 glyphs or more that is partly in the bitmap are skipped one by one, when it has no
  blur. Nothing is culled under a 3D transform, in a layer with filters or backdrop filters, in the nested
  rasterizers (patterns, filter images), for the operators that change the pixels where the drawing is transparent (copy,
  clear, ...), nor for the fonts with color or bitmap glyphs. The pixels are the same as without culling (the unit test
  `Viewport_DrawingsOutsideOfTheViewportAreCulledWithoutChangingThePixels` and the `webplatform-raster-culling` fuzz
  target compare them).
- The screenshots use the `ImagingRenderingBackend` of the browsing context. Without one, a temporary backend with the
  default options rasterizes the screenshot, but the images are not drawn (a document keeps the encoded bytes of its images
  only when its browsing context has a backend).
- A document that is not the active document of a browsing context (e.g. parsed by `HtmlDocumentParser`) and an element
  without box (or with an empty box) throw an `InvalidOperationException`.

`samples/Meziantou.Framework.WebPlatform.ScreenshotSample` takes a screenshot of a URL
(`dotnet run --project samples/Meziantou.Framework.WebPlatform.ScreenshotSample -- https://example.com/ page.png`).

The screenshots are tested by the [reftests of the web-platform-tests](web-platform-tests.md#reftests): most of the
~28,000 reftests of the fetched directories pass (see [the WPT coverage](../../../docs/WebPlatform/10-WptCoverage/01-Overview.md#reftests)); the coverage pages give the reason of each other one (the
layout and painting features that are not implemented, and the bugs).

## Printing

`ImagingPrintExtensions` prints a document into pages ([CSS Paged Media](https://drafts.csswg.org/css-page-3/), see
[Paged media](layout.md#paged-media-csslayoutpaged-layoutenginepagedcs) for the pagination):

| Method | Result |
| --- | --- |
| `BrowsingContext.RenderPages(printOptions, options)`, `Document.RenderPages(printOptions, options)` | One `Image<Rgba32>` per page (owned by the caller), of the size of its page box (transposed when the page is rotated by `page-orientation`) |
| `RenderPagesAsPng(printOptions, options)` | The same pages, encoded as PNG |

- `PrintOptions` (core library, `Dom` namespace) gives the size of the pages of `size: auto` (`PageWidth`, `PageHeight`, in
  CSS px; US Letter by default) and their margins when no `@page` rule sets them (`MarginTop`... 0.5in by default). The
  `size` of the `@page` rules (lengths, page size keywords, orientation) gives the size of each page, and the `width` and
  `height` of the page context the size of its page box (see [Paged media](layout.md#paged-media-csslayoutpaged-layoutenginepagedcs)):
  the pages of a document may have different sizes. `page-orientation: rotate-left | rotate-right` rotates the printed page a
  quarter turn (counter-clockwise or clockwise) after it is laid out. `ScreenshotOptions.DevicePixelRatio` scales the images (the device pixel ratio of the
  viewport by default).
- Each page is painted on white paper, as in the browsers: the background of the page box (the `@page` rules) over the
  whole page (its margins included, whatever `background-clip`; its images are positioned in the page box, by
  `background-origin`), its borders and outline, the page-margin boxes whose
  `z-index` is negative, then the document in the page area (clipped to the padding box of the page box; it is painted at
  the position of the page area, which may be fractional, and snapped to the device pixels of the page, so a box at the
  same position in the page covers the same pixels whatever the page margins): its canvas background, positioned in the root element stitched across the pages
  (`box-decoration-break: slice`), covers the padding box of the page box, as in Blink; then the other page-margin boxes.
  Each page-margin box is painted atomically (as a stacking context), in the order of its `z-index`, then from the top-left
  corner clockwise.
- The printing does not change the screen: the document is styled and laid out by other engines while it is printed
  (`Document.BeginPrint`, an internal `PrintSession`): the screen is not laid out again afterwards, no transition starts and
  no event is fired (`beforeprint`, `afterprint` and `window.print()` are not implemented: `print()` does nothing). The
  images (also the ones of the page contexts and of the page-margin boxes) and the font faces used only by the print styles
  are fetched by the printing but are not drawn when they were not loaded before the pages are painted
  (print again once they are). The nested documents (`iframe`) are painted as on the screen.
- `ImagingPrintExtensions` renders the pages as images; `PdfPrintExtensions` (`Meziantou.Framework.WebPlatform.PdfRendering`)
  writes them into a PDF document (see [PDF output](#pdf-output)).
- `ScreenshotOptions.OmitBackground` paints the pages over a transparent sheet instead of white paper.

The other `PrintOptions` are the ones of the PDF of Playwright (`page.pdf()`):

| Option | Playwright | Effect |
| --- | --- | --- |
| `PageWidth`, `PageHeight` | `format`, `width`, `height` | The size of the pages of `size: auto` (US Letter by default, as in Playwright) |
| `MarginTop`... | `margin` | The margins of the pages when no `@page` rule sets them (0.5in by default; **0 by default in Playwright**) |
| `Landscape` | `landscape` | The width and the height of the pages of `size: auto` are swapped |
| `Scale` | `scale` | From 0.1 to 2: the content is laid out in the page area divided by the scale and painted scaled; the page margins and the page-margin boxes are not scaled (as in Chromium) |
| `PrintBackground` | `printBackground` | **True by default (false in Playwright).** When false, as in the browsers, the backgrounds of the boxes whose `print-color-adjust` is `economy` (the initial value) are painted white, without their images, and their nearly white text is darkened; `print-color-adjust: exact` keeps the backgrounds |
| `PreferCssPageSize` | `preferCSSPageSize` | **True by default (false in Playwright).** When false, the pages are printed on the paper of `PageWidth` x `PageHeight` (in the orientation of the page box): a page box of another size (the `size` of `@page`) is centered on it, scaled down when it does not fit, as in Chromium |
| `PageRanges` | `pageRanges` | The pages to print (`1-5, 8, -3, 11-`): once each, in order, with their numbers; the numbers beyond the last page are ignored, an invalid syntax throws an `ArgumentException` and ranges that select no page an `InvalidOperationException`. The links of a PDF to the pages that are not printed are removed |
| `MaxPages` | | The maximum number of pages of the document (no limit by default, but at most about 10,000 pages are printed): a longer document throws an `InvalidOperationException` before its pages are painted |
| `DisplayHeaderFooter`, `HeaderTemplate`, `FooterTemplate` | `displayHeaderFooter`, `headerTemplate`, `footerTemplate` | The HTML templates printed in the top and bottom margins of each page, as in Chromium: each template is a document of its own (no script; only its `data:` resources), as wide as the page, 20px from its edge, whose root font size is 0 (set the size of the text), whose backgrounds are not printed (unless `print-color-adjust: exact`); the content of the elements of class `date`, `title`, `url`, `pageNumber` and `totalPages` is the date (`M/d/yyyy`), the title and the URL of the document, the number of the page and the number of pages |

The defaults that differ keep the previous behavior of the library; set `MarginTop`, `MarginRight`, `MarginBottom` and
`MarginLeft` to 0, `PrintBackground` and `PreferCssPageSize` to false to print as the defaults of `page.pdf()`. The PDF are
compared with the ones of Playwright by `ChromiumDiff --render` (see [fuzzing.md](fuzzing.md#comparing-the-exports-with-playwright)).

## Device emulation

The options of the devices of Playwright (`playwright.devices`, the options of `browser.newContext()`) are the ones of the
viewport and of the browsing context:

| Option | Playwright | Effect |
| --- | --- | --- |
| `ViewportOptions.Width`, `Height` | `viewport` | The size of the viewport in CSS px |
| `ViewportOptions.DevicePixelRatio` | `deviceScaleFactor` | The device pixel ratio (the `resolution` media feature; the size of the screenshots) |
| `ViewportOptions.ScreenWidth`, `ScreenHeight` | `screen` | The size of the screen (`device-width`, `device-height`, `screen.width`); the viewport by default |
| `ViewportOptions.HasTouch` | `hasTouch` | `pointer`/`any-pointer: coarse`, `hover`/`any-hover: none`, `navigator.maxTouchPoints` 1 |
| `ViewportOptions.MaxTouchPoints` | — | `navigator.maxTouchPoints` (when it is positive) |
| `ViewportOptions.IsMobile` | `isMobile` | The `viewport` meta element sets the layout viewport and the scale of the top-level document (see below), overlay scrollbars, mobile client hints |
| `BrowsingContextOptions.UserAgent` | `userAgent` | `navigator.userAgent`, the user agent of the reports, the `User-Agent` header of the requests |
| `ViewportOptions.PreferredColorScheme` | `colorScheme` | `prefers-color-scheme` |
| `ViewportOptions.MediaType` | `page.emulateMedia({ media })` | `screen` or `print` (the `resolution` of the print media is 300dpi, as in Chromium) |

`DeviceDescriptor` describes a device with the names of Playwright and creates its `ViewportOptions` (`CreateViewport`); the
library has no list of devices: copy the values of a descriptor of Playwright.

On a mobile device (`IsMobile`), as in the mobile emulation of Chromium, the last `<meta name="viewport">` element of the
top-level document ([CSS Viewport](https://drafts.csswg.org/css-viewport/)) sets its layout viewport: the initial containing
block, the viewport units, the width media queries and `innerWidth` follow it, while the screen (`device-width`) stays the
viewport of the options. Its width is the `width` of the meta element (`device-width` or a length; at least the width of
the device divided by `initial-scale`), the width of the device divided by `initial-scale`, or 980px without both; its height
keeps the aspect ratio of the device unless `height` is set (`initial-scale` is first clamped by `minimum-scale` and
`maximum-scale`). The page is scaled by `initial-scale`, or to fit the width of its contents in the width of the device, within
`minimum-scale` and `maximum-scale` (5 by default). A page with `user-scalable=no` is still clamped by them, and it is not
scaled down to fit contents wider than its layout viewport, as in the browsers: `visualViewport.scale` is the scale and the screenshots show the visual viewport (the viewport of the device) at the device pixel ratio multiplied by
the scale. The text autosizing of Chromium (which enlarges the text of the pages that are scaled down) is not implemented,
and there is no pinch zoom: the visual viewport is at the origin of the layout viewport.

## PDF output

`PdfPrintExtensions.PrintToPdf` (package `Meziantou.Framework.WebPlatform.PdfRendering`) prints a document (a
`PrintSession`, as `ImagingPrintExtensions`) and writes each printed page into a page of a `Meziantou.Framework.Pdf`
document. The package is not a `RenderingBackend`: it reads the display lists of the pages, and uses the backend of the
browsing context for the images (their bytes are only kept when the browsing context has a backend) and the surfaces of
that backend (`RenderingBackend.CreateSurface`, an `ImagingRenderingBackend` when the browsing context has none) for what
PDF cannot draw. It uses the internals of the core library, and depends on its exact version; it uses the public API of
the Imaging backend only.

- The page size is the size of the printed page (CSS px, 0.75 point each). The first operator of each page maps the CSS px
  of the display list (y down) to the default user space of the page (points, y up), so the items are written with their
  own coordinates.
- The state items map to the graphics state: a save is `q`, its restore `Q`, a transform `cm`, a clip a path and `W n`. A
  layer is a transparency group (an isolated form XObject drawn with the opacity and the blend mode of the layer in its
  `ExtGState`) when it has an opacity or a blend mode, or when its items blend; it is a `q`/`Q` pair otherwise.
- The colors are DeviceRGB, their alphas `ca`/`CA`, the blend modes of `mix-blend-mode` the 15 blend modes of PDF. The
  linear and radial gradients are shading patterns whose function interpolates their stops; the colors of their transparent
  stops are the colors next to them (PDF interpolates the colors and the alphas separately, CSS premultiplied), the stops of
  a repeating linear gradient are repeated over the shape, and the alphas of stops that differ are a luminosity soft mask.
  The functions of the same stops are written once in the document (`GradientFunctionCache`): the shadings of the shapes refer
  to them, and so do the functions that repeat them, one for each number of periods.
  The image patterns, the background tiles and the SVG patterns and images (`DisplayListShader`) are tiling patterns whose
  tile is written with the same writer (vector graphics).
- A glyph run is shown with `PdfContentBuilder.ShowGlyphs`: the glyph ids of the font file of the layout at the positions
  the layout computed (the text is not shaped again), with the text of the run (its `ToUnicode` CMap entries, or a
  replacement text for the ligatures and the right-to-left runs). The font is embedded as a subset (`PdfFont.FromFace` of
  the face of the layout). The synthesized bold is a fill and stroke, the synthesized oblique a shear of the text matrix.
  The glyphs of the instances of variable fonts and of the fonts PDF cannot embed are filled as paths, with the text as
  their replacement text.
- An image is embedded once per URL: a JPEG image without EXIF orientation as it is (`DCTDecode`), the other images
  decoded by the backend of the browsing context (their alpha a soft mask).
- What PDF cannot draw is rasterized by a surface of the backend, at `PdfPrintOptions.RasterizationScale` pixels per
  CSS px, in the bounds of the items (or of the clip), and drawn as an image at their place: the blurred paints
  (`BlurSigma`, the shadows), the layers with filters or backdrop filters, composited with a Porter-Duff operator or containing such items
  (the masks), the rest of the scope of a 3D transform, the conic gradients, the filtered shaders, the cropped, padded or
  mirrored image patterns, the repeating radial gradients, and the runs of color glyphs. A backdrop filter sees a
  transparent backdrop.
- The pages are measured before they are written: each item gives the area of its node on its page. The structure tree
  (when `PdfPrintOptions.Tagged`) is built from the elements in the order of the document: the headings, paragraphs,
  lists (`LI` with an `LBody`), tables (the scope and the spans of the cells), figures (`img`, `svg`, `canvas`, with their
  alternate text), `math` (`Formula`), `ruby` (`RB` and `RT`), quotations, code, links and sections are structure elements;
  the other elements belong to their parent. The `role` attribute is mapped as the elements (`Accessibility.GetRole`). The
  parts of a table or a list are only valid in it: elsewhere (a presentational table, an orphan `role=cell`), they are
  blocks. The empty cells are structure elements, so that the rows keep their columns. The glyphs and images are the content of the structure element of their node, and every drawing
  of a figure; the backgrounds, borders and decorations are artifacts, as the drawings without node (the paper, the
  page-margin boxes), the decorative images (`alt=""`), the content of `aria-hidden` elements, the emphasis marks, and the copies of the content repeated in the pages (the
  header and the footer of a table, the fixed boxes: `Fragment.IsRepeated`). The content of
  a transparency group is marked in its form XObject. The image of a rasterized scope is the content of its first figure,
  else an artifact, and the texts of the scope are invisible texts with their own structure elements.
- The glyphs that only decorate a text (its shadows, its stroke when it is also filled, its emphasis marks:
  `DrawGlyphsItem.IsDecoration`) are artifacts. The stretched symbols of the math layout have no text in the layout: their
  items have the character (`AlternateText`), and those made of several glyphs are filled as paths with an invisible text.
- The generated content whose `content` property has an alternative text (`DisplayItem.GeneratedContent` is its
  pseudo-element) is a `Span`, or a `Figure` for an image, with this alternate text, or an artifact when it is empty.
- The links of hidden content (`aria-hidden`) keep their annotations, as in the browsers. PDF/UA requires each link
  annotation to be in a `Link`: they have one, at their place, without content.
- The language of a structure element is set when it is not the one of its parent in the tree; an element that has no
  other meaning is a `Span` when it has a text in another language.
- The items of an SVG image (the scope of a `SaveItem` with a source) belong to the element that shows the image: they are
  its content when it is a figure, else a background.
- The spans of the cells are clamped to the group of rows and to the columns in which a cell starts, and the short rows
  are completed with an empty `TD`, as PDF/UA requires rows with the same number of columns.
  The content of a table, of a row or of a list that is not in a cell or in an item is in an anonymous one.
- The content of the pages is in painting order, and the structure tree in document order: once the pages are written,
  the content and the children of each structure element are sorted by the position of their node in the flat tree and
  the offset of the text (the text and images of `::after` at the end of its element, an ellipsis after the text it
  truncates). The texts of an element painted one after the other are separate
  marked-content sequences when a content painted later, such as a positioned element, is between them.
- The links are one link annotation per line of each `a` element (HTML or SVG) with an `href` (a URI, or a destination in the PDF
  document for a fragment of the document), in the `Link` structure element; the headings are the outline, nested by
  level, whose destinations are where they are first painted.
- The nested documents (`iframe`, `object`, `embed`) are painted as on the screen. Their elements are in the structure
  tree, under a `Div` for their container, and the links that are scrolled out of the container have no annotation. Their
  headings are not in the outline.

## Rendering backends

`Rendering.RenderingBackend` is a public abstract class whose services are internal: the backends are the packages of this
repository, which use `InternalsVisibleTo` (as the script engine packages use the internal hosting primitives) and depend on
the exact version of the core library. The type cannot be derived from outside of them: the display list changes with the
painting features. A backend can be shared by several browsing contexts and must be thread-safe (the workers use it on
their own threads).

| Package | Backend |
| --- | --- |
| `Meziantou.Framework.WebPlatform.Imaging` | `ImagingRenderingBackend`: the drawing API, the fonts and the codecs of [Meziantou.Framework.Imaging](https://www.nuget.org/packages/Meziantou.Framework.Imaging) |

The services of a backend (`Rendering/RenderingBackend.cs`):

- `CreateSurface(width, height, options)` → `RenderingSurface`: a bitmap in device pixels (with or without alpha, sRGB or
  Display P3) that rasterizes display lists (`Draw`), is cleared (`Clear`), reads and writes its pixels in the format of
  `ImageData` (RGBA, not premultiplied: `ReadPixels`/`WritePixels`) and makes immutable snapshots (`CreateSnapshot`). It is
  used for the bitmaps of the 2D canvases (see [Canvas](#canvas)) and for the snapshots of the old state of the
  [view transitions](view-transitions.md#names-and-captures) (the display list of the captured element, rasterized once).
- `CreateImageDecoder(bytes, mimeType)` → `RenderingImageDecoder`: opens a raster image (the format is sniffed; null when
  the backend cannot read it): its size, its frames (`FrameCount`, `GetFrameDuration`, `RepetitionCount`) and
  `DecodeFrame(index, orientation, convertToSrgb)` → `RenderingImage`, the whole canvas of the image at a frame of its
  animation with the EXIF orientation given by the library (`ImageMetadata.GetExifOrientation`) and its colors converted
  to sRGB (or the encoded values for `colorSpaceConversion: "none"`). `DecodeImage(bytes, mimeType, applyOrientation)` is
  its first frame. The SVG images are not decoded by the backend: they are painted by their document (see
  [SVG images](#svg-images)). A `RenderingImage` reads its pixels in a color space (`ReadPixels(destination, pixelFormat,
  colorSpace)`), and gives the component format and the color space that keep its colors (`PixelFormat`, `ColorSpace`):
  the half floats of sRGB of a decoded image whose colors are outside of the gamut of sRGB (see below).
- `CreateImage(width, height, rgba, pixelFormat, colorSpace)` → `RenderingImage`: an image of pixels in the format of
  `ImageData`, sRGB or Display P3 (the bitmaps of `ImageBitmap`).
- `EncodeImage(width, height, rgba, mimeType, quality, colorSpace)`: the JPEG and WebP files of the canvases, tagged with
  the profile of Display P3 for a Display P3 bitmap.
- `EncodeImage(width, height, rgba, mimeType, quality)` → the bytes of a JPEG or WebP file (`toDataURL()`, `toBlob()`,
  `convertToBlob()`); the library encodes the PNG files itself (`Rendering/PngEncoder.cs`), so a type the backend does not
  encode is serialized as PNG. The Imaging backend composites the JPEG images over opaque black and encodes a WebP image
  of quality 1 losslessly, as Chrome.
- `EncodeHdrImage(width, height, halves, mimeType, quality, colorSpace)` → the bytes of a high dynamic range JPEG or WebP
  file of a bitmap that has components above 1, or null (the bitmap is then encoded by `EncodeImage`).
- `RenderingImage.GetHdrRendition()` → the high dynamic range rendition of a decoded image (sRGB half floats, 1 is the white of
  the standard dynamic range), or null: the other members of the image give its standard dynamic range pixels. The
  bitmap of an `ImageBitmap` keeps both (`BitmapPixels.HdrRendition`), which are cropped and resized together.

### Imaging backend

`Meziantou.Framework.WebPlatform.Imaging` (`src/Meziantou.Framework.WebPlatform.Imaging`) draws the display lists with the
drawing API of [Meziantou.Framework.Imaging](https://www.nuget.org/packages/Meziantou.Framework.Imaging) (`DrawingCanvas`),
which also draws the glyphs and decodes and encodes the images: it is its only dependency (the core package does not
reference it). There is no native library: the package is trimming- and AOT-compatible (`IsAotCompatible`; the screenshot
sample is published with Native AOT on CI), and the same document gives the same pixels on every platform.

- **Pixels**: the screenshots and the surfaces that are not canvases (the snapshots of the view transitions, the SVG images
  drawn as images) are images of 16 bits per component (`Rgba64`, straight alpha), and so are the layers they draw: the
  opacity groups, the blend modes and the filters are not rounded to 8 bits between the operations. The pixels are rounded
  to 8 bits once (the blurred shadows are also rounded to premultiplied 8-bit components, as in the browsers), when they are read (`ReadPixels`, the screenshots: `PixelConversions.ToByte`), to the nearest level with
  a bias of 1/256 of a level, so that a coverage of a half rounded on a layer then on the canvas gives the same level as on
  the canvas directly. The bitmap of a canvas (`RenderingSurfaceOptions.IsCanvasBitmap`) has 8 bits per component by default,
  or half-float components when `colorType: "float16"` is requested. The elements of `drawElementImage()` and the images with
  their drop shadow (`filter`, the layers, the shadow of `drawImage()`), with `source-over` and a global alpha of 1, are
  composited with the precision of the page (`RenderingSurface.DrawWithPagePrecision`): they have the colors of the same
  element or filter in the page. The first one converts the bitmap to 16 bits per component (up to 16 megapixels), until the
  canvas is resized (`CanvasBitmap.UsePagePrecision`): the drawings that precede it are rounded to 8 bits, and from then on only
  the pixels that are read, displayed or drawn into another canvas are rounded (an alpha halfway between two levels is rounded
  down, so that an opacity of 0.5 gives the same color on a white page), so the pixels do not depend on when they are read. The bitmap of a canvas whose
  content is drawable (`content=drawable`) when its context is created has this precision from the start
  (`RenderingSurfaceOptions.KeepsPagePrecision`) and is displayed with it: the elements are drawn over the other drawings as they are in the page. The drawing of a paint worklet
  (`DisplayListShader.IsCanvasRecording`) uses a pattern whose tile has
  8-bit samples (`PatternTilePrecision.EightBit`). The colors of the display lists are converted to the color space of the surface (sRGB or
  Display P3) and clipped to its gamut, and a color whose alpha rounds to 0 in 8 bits is transparent.
- **Display lists** (`DisplayListRasterizer`): the state operations of a display list are a stack (save, restore), the ones of
  a `DrawingCanvas` are callbacks: a transform (2D, or 3D with `Transform3D`, combined in three dimensions), a clip (a
  rectangle or a path, antialiased or not) or a layer starts a scope of the canvas whose callback draws the rest of the
  items, up to the restore that ends it (a callback that the drawing API runs twice, the window of a far shadow, draws the
  same items again). The coordinates are brought into the range of the drawing API (16,777,216 pixels; the drawing API
  cuts what a transform sends beyond it), and the curves are flattened into chords within 1/64 device pixel
  (`DrawingCanvas.Flattening`): the shapes that a test and its reference draw as different curves differ less on their
  antialiased edges than with the default of 1/16 pixel. Each group (`SaveLayerItem`) is a layer, composited with its opacity, its operator and
  its blend mode; the opacity applies to the layer before it is composited (`LayerOpacity.Group`: with an operator that is
  not source-over, `plus-lighter` or a mask, it is not a coverage). A group without filter is a layer of
  its bounds when they are known.
- **Filters**: the CSS filter functions and the SVG filters ([Filter Effects](https://drafts.fxtf.org/filter-effects/)) are
  filters of the drawing API (`BlurFilter`, `DropShadowFilter`, `ColorMatrixFilter`, `FilterChain`, and `FilterGraph` with
  its primitives, their subregions, `color-interpolation-filters` and the filter region); a luminance mask is a color matrix
  and a composite `in`. The drawing API filters what is drawn beyond the edges of the canvas within the reach of the filter
  (a blur reads it, a shadow moves it onto the canvas; a shadow cast from farther is computed on a window of its own). The
  backdrop of a backdrop
  filter is the pixels under the border box (`BackdropLayer`), clipped to the rounded border box; the filters of the
  element apply to it after the backdrop filters.
- **Paints**: the colors, the gradients (linear, radial between two circles, conic: the brushes of the drawing API; the
  gradients interpolated without premultiplied alpha, those of the canvases and of SVG, are sampled by more stops; the stops
  are converted once per array of stops, `GradientStopCache`, and the paints that share the array share them), the
  images (`ImageBrush`, with the spread of each axis and the source rectangle of a border image slice) and the patterns
  (`PatternBrush`: the tiles of the backgrounds, the display lists of the SVG images and patterns, the `filter()` images; a
  tile is drawn where the canvas shows it). The operators and the blend modes are those of
  [Compositing and Blending](https://drafts.fxtf.org/compositing-1/) (`lighter` and `plus-lighter` are `CompositeMode.Plus`).
  The blur of a paint (the shadows of the boxes) is a blur filter of its shape. The radii of a rounded rectangle that do not
  fit in it are reduced as the ones of `border-radius`.
- **Images**: a pixel of a scaled down image is the average of the pixels of the image it covers (`ImageSampling.Box`, as
  the box-filtered mipmaps of the browsers), and an enlarged image is interpolated bilinearly; `image-rendering: pixelated`
  takes the nearest pixel, and the high quality of the canvases is bicubic when
  the image is enlarged. The part of the source rectangle of `drawImage()` outside of the image is not drawn (the
  destination is reduced in proportion), and the samples stay in the source rectangle.
- **Strokes**: the pens of the drawing API (joins, caps, miter limit, dashes); a line drawn with a paint that is not a stroke
  is a hairline. A rectangle stroked without width or without height is the stroke of a line with its joins, and nothing is
  drawn for one that has neither (`strokeRect()`). A path whose dash pattern gives more than 1 million dashes along its
  length is stroked without dashes, as in Chromium (Skia gives up dashing beyond that count).
- **Text**: the backend does no layout and no shaping. A glyph run is drawn by id at the positions of the layout
  (`FillGlyphs`, `StrokeGlyphs`), with a font of Meziantou.Framework.Imaging made from the face the layout measured the text
  with (the two libraries share the font reader of Meziantou.Framework.Fonts, so a font file is read once), per face and
  instance of the variation axes (`FontCache`), and the coverages of the glyphs are cached per backend (`GlyphCache`). On
  the pixel grid, the origin of a glyph is rounded to a quarter of a device pixel along the line and to a whole pixel across
  it, as the glyph caches of the browsers do; the positions of the glyphs of the CSS text are first rounded to 1/4096 px
  (`Painter.QuantizeGlyphOrigin`), so that the same position computed through a computed value (whose lengths have 6
  decimals, e.g. a relative offset set by a script) is rounded to the same quarter. The synthetic bold thickens the
  outline (1/24 of the font size up to 9px, 1/32 from 36px), the synthetic oblique is a shear of the glyphs (the painting
  draws the upright glyphs of vertical text with a vertical skew transform around the center of their column instead, `DisplayFont.SyntheticObliqueAngle` 0), and a
  combined upright text is compressed with the horizontal scale of the run. The glyphs of `COLR` version 0 reach the backend
  as the glyph runs of their layers (see [Color glyphs](#color-glyphs)); the other color glyphs (`COLR` version 1, `sbix`,
  `CBDT`) are drawn by Meziantou.Framework.Imaging with their colors (the first palette of the font), faded by the alpha of
  the color of the text. The glyphs of the Ahem font (`DisplayFont.IsAliased`) are not antialiased and are drawn at
  whole device pixels: see [Pixel snapping](#pixel-snapping).
- **Image decoding** (`ImagingImageDecoder`): the format is sniffed; PNG (including the animated PNG), JPEG (including the
  CMYK images, converted to sRGB with their CMYK profile), GIF, WebP (including the animated WebP), AVIF (including the
  image sequences), JPEG XL (including the animations; not the CMYK, premultiplied alpha and floating-point images, which
  the codec does not decode), BMP (including the run-length encoded ones), ICO and CUR are decoded (the other formats of
  Meziantou.Framework.Imaging, e.g. HEIC, are rejected: the browsers do not all decode them). Only the header and the
  structure of the frames are read when an image is opened (the frames of an AVIF sequence or of a JPEG XL animation are
  read once for their durations); the frames are decoded on demand by a forward-only reader (an earlier frame restarts
  it), composited by the library. The colors are converted to sRGB with the embedded ICC profile, or with the CICP color
  description of an image without profile (e.g. a JPEG XL or AVIF image in Display P3, or a PNG image with a `cICP`
  chunk; the PQ and HLG samples are tone mapped with the curve of Report ITU-R BT.2390, from the peak given by the light
  levels of the image), the samples of 16 bits before they are reduced (as in the browsers, the gamma and the
  chromaticities of a PNG image without ICC profile are ignored; the black point of a CMYK profile is not compensated).
  The pixels of the pages are clipped to sRGB. A still image whose colors are outside of the gamut of sRGB (a matrix-based
  ICC profile whose primaries or secondaries are outside of sRGB, e.g. Display P3 or Adobe RGB, a `cICP` description of
  Display P3, or a CMYK image) is decoded a second time, the first time a bitmap of a wider gamut or of half floats draws
  or reads it (a Display P3 or `float16` canvas, `createImageBitmap()`): to sRGB half floats without clipping, or to
  Display P3 with 16 bits per component for a CMYK image, whose profile has lookup tables. The other wide-gamut
  descriptions (the ICC profiles with lookup tables, the `cICP` descriptions of other primaries) stay clipped to sRGB. A still
  image that has PQ or HLG samples (a CICP description, or the `cicp` tag of its ICC profile, which then replaces the profile)
  or a gain map (JPEG, AVIF) also has a high dynamic range rendition (`HdrImages`), decoded the first time a bitmap of half
  floats draws it or `createImageBitmap()` reads it: sRGB half floats without clipping, where 1 is 203 cd/m² (the white of the
  base image for a gain map; the HLG samples are rendered for a display of 1000 cd/m²). The EXIF orientation given by the core library is
  applied (the orientation of the codestream of a JPEG XL image, whose EXIF metadata is ignored), and the loop count is
  read by the core library (`ImageMetadata.GetAnimationRepetitionCount`; the number of plays of an AVIF sequence or of a
  JPEG XL animation). An invalid animated PNG is
  displayed as its default image, and the chunks of a PNG image whose type is not made of letters or whose checksum is
  wrong are ignored. An incomplete PNG, baseline JPEG or BMP image is decoded up to its last decoded row (the other rows
  are transparent); the incomplete images of the other formats are not decoded (a limitation of
  Meziantou.Framework.Imaging).
- **Image encoding** (`ImagingImageEncoder`): JPEG (quality 0.92 by default, 4:2:0, over opaque black) and WebP (quality
  0.8 by default, lossless at 1); the PNG screenshots are encoded by the core library. The high dynamic range images are a JPEG
  image clipped to the standard dynamic range with the gain map of the highlights (4:4:4, one gain per component), and a
  WebP image of PQ samples whose ICC profile has a `cicp` tag.
- **Options** (`ImagingRenderingBackendOptions`): `AntiAlias` (true), which does not apply to the glyphs of Ahem, and
  `MaxDegreeOfParallelism` (1; -1 is one per processor), the threads of the large drawings. Create the bitmaps to draw on with
  `ImagingRenderingBackend.CreateDrawingConfiguration`: it adds the buffers of the threads to the memory limit, so that the
  number of threads never decides whether a drawing fits, or the bands it is drawn in.
- **Tests**: `tests/Meziantou.Framework.WebPlatform.Imaging.Tests` tests the surfaces, the drawing of the display list items
  and the codecs on small bitmaps, and compares screenshots of simple documents (Ahem text, colored boxes, borders,
  transforms, images) with the expected PNG files of its `Screenshots` directory, with a tolerance per channel and a number
  of differing pixels. A missing expected file is created; `SCREENSHOT_UPDATE_EXPECTATIONS=1` replaces them, and the
  screenshots that differ are saved in the `screenshots-actual` directory of the test output.

## Images

The images (`img`, the CSS images, the poster frames) are fetched and their header is read by the library (the natural
size, the EXIF orientation of the JPEG images and of the `eXIf` chunk or the EXIF raw profile of the PNG images before
their image data, and their EXIF resolution: the natural size of an image whose density is corrected, see
[Images](browsing-context.md#images), is not the size of its decoded pixels, so the rasterizer scales the source
rectangles and the image shaders, which are in natural pixels, to the decoded pixels). With a backend:

- the decoder of the backend opens a raster image when it is loaded: an image it cannot read (an unsupported format such as
  HEIC, a corrupted header) is broken (`error` event, `complete`, `naturalWidth` 0), as in a user agent that does not
  support it; an image whose data is corrupted after a valid header is available, but its pixels cannot be decoded;
- the pixels are decoded when they are painted, by `img.decode()` (which rejects with an `EncodingError` when they cannot
  be decoded) and by `createImageBitmap()`. `decoding="sync|async"` has no effect (the decoding is synchronous);
- the animated images (GIF, APNG, WebP) are played from the time they became available, on the clock of the event loop
  (the virtual clock of a `FakeTimeProvider` in the tests): the display list shows the frame of the time it is painted and is
  painted again after the next frame (a screenshot shows the current frame). The images of the same URL in the list of
  available images share their animation, as in the browsers (`image-animation: normal`). The other values of
  `image-animation` (https://drafts.csswg.org/css-image-animation-1/) are implemented by `Rendering/ImageAnimationTimelines.cs`:
  the style engine records the changes of the value of each element (and its `display: none`, which resets its animations)
  on the clock of the event loop when its style is computed, and the painter replays them for each image of the element from
  the time the image became available (`running`: a timeline of the element, continuing from the displayed frame; `paused`:
  the frame displayed when the value changed, the first one when the image was not playing; `stopped`: the first frame). The
  background propagated from the body element follows the value of the root element. `:animated-image` matches the `img`
  elements, the image buttons and the `video` elements showing their poster frame whose image has several frames
  (`ImageMetadata.IsAnimated`, read from the encoded bytes: GIF, APNG, animated WebP, AVIF image sequences).

The bitmaps (`Html/Canvas/`) are pixels in the format of `ImageData` (RGBA bytes or half floats, not premultiplied, sRGB
or Display P3: `BitmapPixels.ColorSpace`), processed by the library:

- `ImageData` (both constructors, the `rgba-unorm8` and `rgba-float16` formats, the color spaces, serializable); its `data`
  is the array given to the constructor, or an array created once and shared with the .NET code (`ImageData.Data`).
- `createImageBitmap()` (`GlobalScope.CreateImageBitmap`, also in the workers): from an `img` (its default image, with its
  EXIF orientation; an SVG image is rendered at the size of the bitmap: see below), an SVG `image` element (as an `img`),
  a `canvas` (its bitmap), a `Blob`
  (sniffed and decoded by the backend), an `ImageData` or an `ImageBitmap`; the source rectangle (the parts outside of the
  source are transparent black), `resizeWidth`/`resizeHeight` with `resizeQuality` (the nearest pixel for `pixelated`, a
  bilinear interpolation of the premultiplied colors otherwise, the average of the covered pixels when reducing with
  `medium` and `high`), `imageOrientation: "flipY"`, `premultiplyAlpha: "premultiply"` (the precision of the premultiplied
  colors) and `colorSpaceConversion: "none"`. The promise is resolved in a task. An SVG image is rendered by its document
  (`SvgImage.Rasterize`) at the output size (its natural size scaled by the resize options and the source rectangle; an
  image without natural dimensions needs `resizeWidth` and `resizeHeight`), so the resize options scale the vector image
  and not its pixels. The bitmap of a `video` is the frame its media player gives (`MediaPlayer.GetVideoFrame()`, see
  [Media elements](browsing-context.md#media-elements)); a video without frame is an `InvalidStateError`. The bitmap of a `VideoFrame` is its rendered pixels (rotated and flipped, at its display size); a closed frame is an `InvalidStateError`. The bitmap keeps
  the color space of a canvas or of an `ImageData` (the linear color spaces are converted to sRGB or Display P3), and the
  colors of a decoded image outside of the gamut of sRGB (in half floats).
- `ImageBitmap` (`close()`, serializable and transferable when it is origin-clean) and `ImageBitmapRenderingContext`
  (`canvas.getContext("bitmaprenderer")`, `transferFromImageBitmap()`): the canvas paints its output bitmap (over black
  with `alpha: false`). The 2D contexts are described in [Canvas](#canvas).
- The image decoding of WebCodecs (https://w3c.github.io/webcodecs/#image-decoding, `WebCodecs/`): `ImageDecoder` decodes
  the frames of an image with `RenderingBackend.CreateImageDecoder` (the decoders of the `img` elements), in tasks of the
  event loop of its global object, in the order of the `decode()` calls. Its data is a buffer (copied) or a
  `ReadableStream` of the scripts (`JsReadableStream`: the chunks are read through the realm, `IJsReadableStreamSource`):
  the backend decoder is opened again when a chunk arrives, its frame count is the one of the tracks (the GIF and WebP
  frames are counted when their data is complete), and a request waits for its frame
  (`RenderingImageDecoder.IsLastFrameIncomplete` tells an incomplete frame). An image has one track; the frames are
  `VideoFrame`s of RGBA pixels (`BitmapPixels`) whose rotation and flip are the EXIF orientation of the image and whose
  timestamps are the sums of the durations of the previous frames. `VideoFrame` implements the members the decoded frames
  need (`copyTo()` and `allocationSize()` in the RGB formats, `clone()`, `close()`, the rectangles and the color space);
  its constructors, the YUV formats and the audio and video codecs are not implemented.

## Canvas

The 2D contexts of the canvases (`Html/Canvas/`): `CanvasRenderingContext2D` (`canvas.getContext("2d")`) and
`OffscreenCanvasRenderingContext2D` (`offscreenCanvas.getContext("2d")`, also in the workers) share
`CanvasRenderingContext2DBase`, which implements all the members of the `CanvasRenderingContext2D` interface of the HTML
Standard. The library implements the drawing state, the paths, the styles, the text layout and the drawing model; the
backend only rasterizes. Without a backend (or with `WebPlatformFeatures.CanvasEnabled` false), there is no 2D context.
The `PaintRenderingContext2D` of the paint worklets is a subset of the same class whose bitmap only records its drawing
operations (see [Paint worklet images](#paint-worklet-images)).

- **Bitmap** (`CanvasBitmap`): a `RenderingSurface` of the size of the canvas (with or without alpha, sRGB or Display P3,
  `willReadFrequently`) and its origin-clean flag. The drawing operations are recorded in a display list, which is
  rasterized on the surface when the pixels are needed (`getImageData()`, drawn into another canvas or into the page,
  serialized), so a sequence of operations is rasterized at once. Setting the `width` or the `height` of the canvas (even to
  its value) and `reset()` replace the bitmap and reset the drawing state and the origin-clean flag.
- **Drawing model** (https://html.spec.whatwg.org/multipage/canvas.html#drawing-model): an operation is a group of the display
  list: the clip region (the paths of `clip()`, in the coordinates of the canvas), the shadow (a layer filtered by a
  shadow-only drop shadow, in the coordinates of the canvas: its offset and its blur are not transformed; the image of
  `drawImage()` (or the layer of `endLayer()`) and its shadow are one layer filtered by a drop shadow with `source-over` and no filter on a canvas of 8-bit components, as Chromium draws them: the
  image over its shadow is rounded to premultiplied 8-bit components, then composited once; on a `float16` canvas, the
  shadow is composited, then the image, which keeps its precision), the shape in a
  layer composited with `globalCompositeOperation` (the operators that are not `source-over` composite the whole clip
  region) and filtered by `filter` (the CSS filter functions, and the SVG filter elements of the document of the canvas element
  referenced by `url()`, applied in the coordinates of the bitmap: an `OffscreenCanvas` ignores them; the drawings of a canvas
  that is not origin-clean are a [tainted](https://drafts.fxtf.org/filter-effects/#tainted-filter-primitives) source graphic, and a filter that uses
  `currentcolor`, which could reveal a visited link, makes the canvas not origin-clean),
  and the shape itself
  in the coordinates of the current transformation matrix. `globalAlpha` multiplies the alpha of the paint. As in the
  browsers, nothing is drawn with a non-invertible transformation matrix.
- **Paths** (`CanvasPath`): the current default path is stored in the coordinates of the canvas (its points are transformed
  when they are added), a `Path2D` in the coordinates where it is drawn. The arcs, the ellipses and the corners of
  `roundRect()` are cubic Bézier curves (of at most 45deg, as the corners of the boxes, so that a circle has the same pixels); the angles of `arc()` and `ellipse()` are normalized as Blink does (an end angle 2π
  after the start angle is a full ellipse); `arcTo()`, `rect()` and `roundRect()` follow the steps of the specification; the
  zero-length segments are pruned before a stroke. A `Path2D` is also created from SVG path data. `isPointInPath()` and
  `isPointInStroke()` use the SVG geometry (`SvgShapeGeometry`: the fill rules, the line widths, caps, joins and dashes).
- **Styles**: the colors are CSS colors (`currentcolor` is the color of the connected canvas element, else black),
  serialized as `#rrggbb` or `rgba()` for the legacy sRGB colors and as their CSS serialization otherwise; the gradients
  interpolate unpremultiplied (degenerate gradients paint nothing); the patterns are a snapshot of their image, with their
  repetition and `setTransform()`; `imageSmoothingEnabled` and `imageSmoothingQuality` select the sampling of the images (as in the browsers, a pixel whose center falls exactly between two pixels of the
  image takes the one before it when the images are not smoothed).
- **Text**: `font` is parsed as the CSS `font` shorthand and computed by the style engine (a style of the canvas element
  inheriting from its computed font when it is connected, else from `10px sans-serif`; the variables and the
  element-dependent functions are invalid), and serialized with its size in px and without line height. The text is shaped
  by the managed text shaping with the fonts of the document (its web fonts are loaded when they are needed; a worker has
  the font faces of its font source, `self.fonts`, then the bundled fonts), in the visual order of the bidi algorithm (`direction`, or the direction of the canvas element),
  with `letterSpacing`, `wordSpacing` (resolved against the font), `fontKerning`, `fontStretch`, `textRendering` (the
  ligatures of `optimizeSpeed`), `fontVariantCaps` (the small-capital features of the font, or the synthesized small capitals) and
  `lang` (the language of the OpenType shaping; `inherit` is the language of the canvas element, for an `OffscreenCanvas`
  the language of its placeholder canvas element when its control was transferred, else of the document element of its window). The alignment, the baselines (the `BASE` table of the font, else 80% of the ascent
  for the hanging baseline and the descent for the ideographic one; the em square is the ascent and the descent scaled to the font size), `maxWidth` (a
  horizontal compression of the glyphs) and the metrics of `measureText()` (the advance width, the bounds of the glyph
  outlines, the font and em boxes, the baselines) follow the specification.
- **Images** (`drawImage()`, `createPattern()`): the `img` elements (their default image, with their EXIF orientation unless
  `image-orientation: none`; an image whose source changed is not fully decodable until it is loaded), the canvases and
  the `OffscreenCanvas`es (a snapshot of their bitmap; a canvas without context is transparent black), the placeholder
  canvases (the last frame of their `OffscreenCanvas`), the `ImageBitmap`s and the SVG `image` elements (as the `img`
  elements; a broken image throws). An SVG image is drawn as vectors: the display list of its document laid out at its
  concrete object size (its natural size, or the size of the canvas as the default object size) mapped from the source
  rectangle to the destination rectangle, whose colors are the ones of the canvas (CSS gamut mapped to Display P3 on a
  Display P3 canvas, kept outside of sRGB on a `float16` canvas, see [Display list](#display-list)); a pattern rasterizes it at that size. A `video` draws the frame of its media player
  (`MediaPlayer.GetVideoFrame()`) at the natural size of the video, and nothing while its ready state is `HAVE_NOTHING` or
  `HAVE_METADATA` or when the player gives no frame. A `VideoFrame` (of an `ImageDecoder`) draws its pixels rotated and flipped, at its display size; a closed frame throws an `InvalidStateError`. An image of another origin (also through a redirect) taints the canvas:
  `getImageData()`, `toDataURL()`, `toBlob()` and `convertToBlob()` then throw a `SecurityError`.
- **Pixels**: `getImageData()`, `putImageData()` (not composited, not clipped, not transformed) and `createImageData()`,
  with the conversion between the color space of the canvas and the one of the image data (`srgb`, `display-p3` and their
  linear variants) and the `rgba-float16` format. Float16 canvases store half-float components, with format-aware pixel
  transfers that preserve negative colors, highlights and subnormal samples; color-space conversion does not quantize through bytes.
- **Serialization**: `toDataURL()`, `toBlob()` and `OffscreenCanvas.convertToBlob()` serialize the bitmap in its color
  space as PNG (encoded by the library, with 16-bit integer samples for float16 bitmaps, and a `cICP` chunk for a Display P3
  bitmap), JPEG or WebP (encoded by the backend, with their quality, and the ICC profile of Display P3 for a Display P3
  bitmap); another type is PNG. A float16 bitmap whose tone mapping is `extended` and that has a visible component above 1 is
  serialized in high dynamic range: PQ samples of 16 bits with the `cICP` and `cLLI` chunks for PNG (`HdrPixels`: white at 203
  cd/m², BT.2020 primaries, or the Display P3 ones for a Display P3 bitmap), or `RenderingBackend.EncodeHdrImage` for JPEG and WebP.
- **OffscreenCanvas**: its 2D or `bitmaprenderer` context, `transferToImageBitmap()`, `convertToBlob()`, its transfer to a
  worker (a canvas with a context cannot be transferred), and `canvas.transferControlToOffscreen()`: the canvas element
  becomes its placeholder (its `getContext()` and the setters of its `width` and `height` throw an `InvalidStateError`). The
  `OffscreenCanvas` commits its frame at the end of the task that drew it: the frame is given to the placeholder in a task
  of the event loop of the placeholder (its `width` and `height` attributes take the size of the frame), which paints it and
  draws it into the other canvases. The natural size of the placeholder is the size of the bitmap of its `OffscreenCanvas`
  (its size when its control was transferred, then the size of the committed frames): setting its `width` and `height`
  content attributes changes neither its size nor its aspect ratio. The direction of the texts of a transferred `OffscreenCanvas` is the direction of its
  placeholder element when its control was transferred.
- **Painting**: `Painter.PaintCanvas` draws the snapshot of the bitmap (`CanvasBitmap.GetSnapshot()`, cached until the
  bitmap changes) in the box of the canvas with `object-fit` and `image-rendering`; each drawing operation repaints the
  document.
- `drawFocusIfNeeded()` strokes the path with a 2px ring when the element is focused and is a descendant of the canvas.
- **Layers** (`beginLayer()`, `endLayer()`, a proposal that the HTML Standard does not define yet, whatwg/html#9537): the
  stack of the drawing states holds the layers; a layer resets the global alpha, the compositing operator, the shadows, the
  filter and the clip region of the state (not the transformation matrix), and its drawings are recorded in a display list of
  their own (`CanvasRenderingContext2DBase.Builder`). `endLayer()` draws this list through the drawing model with the
  restored state, as one isolated group (`SaveLayerItem`), the filter of the layer applied in the coordinates of its
  transformation matrix; a layer opened with a non-invertible matrix is not drawn. The shadow of a layer is drawn from an
  image of the layer (rasterized by the backend, as the texture of a layer in the browsers), so that a layer is not added
  twice to its parent (the display list would double at each nested layer with a shadow). The image holds the drawings that
  the filters of the layer and of the state can move into the area the shadow moves onto the canvas; when that area is not
  known (an SVG filter) or too large, the image is the filtered layer. The pixels cannot be read while a layer is
  open (`InvalidStateError`), the page paints the bitmap without the open layers, and a paint callback ends its open layers.
  The filter of a layer is a CSS filter: the `CanvasFilter` objects are ignored.
- Not implemented: `CanvasFilter` objects, the presentation of the `toneMapping` (the pages are painted in sRGB), HDR gradient colors and intermediate layers and effects,
  the text clusters of `TextMetrics`, HTML-in-canvas (`drawElementImage()`). The WebGL and WebGPU contexts draw with the
  software implementations of the library, on the CPU.

## Display list

A `DisplayList` (`Rendering/DisplayList.cs`) is an immutable sequence of operations in CSS px:

- state: `save`, `save-layer` (an offscreen group composited with an opacity, a blend mode and filters: blur, drop shadow,
  color matrix, luminance to alpha, the graph of the primitives of an SVG filter (`Rendering/FilterPrimitives.cs`); a layer can
  start with its backdrop filtered and clipped to a rounded rectangle: `backdrop-filter`), `restore`, `transform` (2D affine
  or 3D 4x4), `clip-rect`, `clip-rounded-rect`, `clip-path` (antialiased, or `aliased`: the pixels whose center is in the
  path);
- drawing: `draw-paint` (fills the clip), `draw-rect`, `draw-rounded-rect`, `draw-ring` (the area between two rounded
  rectangles: a border), `draw-path` (subpaths of lines and Bézier curves with a fill rule), `draw-line`, `draw-glyphs`,
  `draw-image`.

The rounded rectangles of the display list have elliptical corners. A corner is drawn as two cubic Bézier curves of 45deg,
within 4.2e-6 of the radius from the ellipse: as the arcs of the browsers, its shape does not change when the box is
rotated (one curve of 90deg would be up to 2.7e-4 of the radius outside of the ellipse, enough to move the antialiased
edge of a large rotated circle). The other arcs that are drawn (the SVG arcs, circles and ellipses, the arcs of
`path()` and `shape()`, the rounded corners of `polygon()`) are cubic curves of at most 45deg too, so that a shape and
the same shape drawn another way match; the normalized path data of `getPathData({ normalize: true })` keeps the arcs of
at most 90deg of the browsers. The boxes whose corners are shaped by `corner-shape`
([CSS Borders 4](https://drafts.csswg.org/css-borders-4/#corner-shape-rendering)) are painted with paths: the
`clip-rounded-rect`, `draw-rounded-rect` and `draw-ring` operations of such a box are replaced by `clip-path` and
`draw-path` operations when they are added to the list (`DisplayListBuilder.Add`), so the backends do not know the corner
shapes. The path is the border contour path of the specification for the edge that is painted (`CornerContour`): the
rectangle of the edge (the border edge, the padding edge, the edge of a shadow or of an outline, the overflow clip edge...)
from which the area of each corner is clipped out. The curve of a corner is offset from the curve of the border edge by the
insets of its two sides, moved along the normals of the curve: a superellipse (`squircle`, `superellipse(K)` with K > 0 or
K ≤ -1; `scoop` is concave), the quarter of an ellipse tangent to the two tangents (-1 < K < 0), a straight line (`bevel`)
or the two sides of the corner area (`notch`); the curves are flattened into polygons. The curve of a superellipse is
"implementation-approximated": as in Blink, it is two cubic Bézier curves that meet at the half corner, whose control points
are fitted to the superellipse (so the shapes match the paths that the tests draw for them), and the parameters whose
curvature (2^|K|) is 1000 or more are drawn as a `square` or a `notch` corner. A `round` corner is the usual quarter
of an ellipse and a `square` corner has no radius, so a box with only these shapes is a rounded rectangle. When the corner
areas of an edge overlap (two scoops of 50% with a border, a notch deeper than half of the box), their union is clipped out:
the edge is the intersection of the clips of the outside of each corner area, and the area outside of an edge (the inside
of a ring, the area a shadow is clipped to) is a path filled with the non-zero rule. The outsets use the outset-adjusted
border radius (shadows, `overflow-clip-margin`, the margin box of `clip-path`), except the outline, which stays at the
distance of `outline-offset` from the curves.

The borders shaped by `border-shape` ([CSS Borders 4](https://drafts.csswg.org/css-borders-4/#border-shape)) are painted
with the same operations (`BorderShapeGeometry`, see [the layout](layout.md#painting-csslayoutpainting)): the stroke of a
shape is a stroked `draw-path` (a `draw-ring` for the rounded rectangle of an `inset()`, a `rect()` or an `xywh()` with circular corners), the area between two
shapes is the outside of the inner shape clipped to the outer one (a `draw-ring` between two rounded rectangles), and the
edges of the border that the shadows, the outline and the clips follow are paths computed by the library
(`PathOperations`: the area of a stroke, the union and the difference of two areas as a path of trapezoids), or rounded
rectangles when the shape is one.

A `DisplayPaint` is a color (sRGB, not premultiplied) or a shader (linear, radial and conic gradients, image
patterns, the drawing of a display list (an SVG image, the tile of an SVG pattern), and the tiled patterns of any shader with
a spacing between the tiles: the background layers and the border images), filled or stroked (width, caps, joins, miter limit, dashes), with a blend mode (the Porter-Duff operators of the
canvas and the blend modes of CSS) and an optional blur of the coverage (the shadows). Each drawing operation knows the node
it paints (`Source`), for the dumps and the paint timing.

The CSS colors are converted to the gamut of the surface they are painted on when they become display colors: sRGB for the
documents, whose components outside of the gamut are clipped as the browsers do (`DisplayColor.FromCssPainted`, the sampled
colors of the CSS gradients), sRGB or Display P3 for the colors of a canvas (`DisplayColor.FromCss`, whose components are then
extended sRGB), which are [CSS gamut mapped](https://drafts.csswg.org/css-color-4/#css-gamut-mapping). A document painted for a
canvas (an SVG image drawn by `drawImage()`, the drawable elements of HTML-in-canvas) is painted again for the gamut of the
canvas (`DisplayColor.PaintForGamut`, for the colors and the stops of the CSS gradients): the SVG images cache a display list
per gamut, and the display list painted for another gamut than sRGB is not the cached display list of the document. The stops
of the gradients have 16-bit components in the drawing API: a gradient painted on a `float16` canvas is clipped to sRGB. The library uses the Ray Trace
algorithm (`CssColorConversion.GamutMap`): the OkLCh chroma is reduced at constant lightness and hue, and a lightness of at
least 100% is white and of at most 0% black. The documents are not gamut mapped, although the specification requires it: the
references of the tests (e.g. `xyz-d50-004`, `color-mix-non-srgb-001`) are written for the clipping of the browsers. The legacy sRGB colors (`rgb()`, `hsl()` and
`hwb()`) are 8-bit colors whose components are clamped (`hsl(120, 200%, 50%)` is lime), as their serialization and as in
the browsers. The images are not gamut mapped: their colors outside of the gamut of the bitmap are clipped, as in the browsers.

The glyphs are drawn by id at the positions computed by the managed text shaping, with the font file the layout measured
(`DisplayFont`: the sfnt bytes of `FontFile.Data` after the WOFF/WOFF2 decoding, the face index, the size, the values of
the variation axes, the synthetic bold and oblique): the backend does no layout and no shaping, so the painting uses exactly
the metrics of the layout. Vertical and rotated texts are runs drawn in a rotated coordinate system.

`DisplayList.Dump()` returns a text representation (one operation per line, indented by the saves), used by the unit tests:

```
draw-paint fill #ffffff
save
  save
    save
      draw-rect (0, 0, 54x24) fill #ff0000  [div#a]
      draw-ring (0, 0, 54x24) - (2, 2, 50x20) fill #0000ff  [div#a]
      draw-glyphs "ab" Ahem 10px at (2, 10) glyphs=2 fill #000000  [#text]
    restore
  restore
restore
```

## Painting

The painting of a document (`Css/Layout/Painting/`, see [layout.md](layout.md#painting-csslayoutpainting)) is lazy: the
display list of the viewport is built when something asks for it (a screenshot), and built again only when the layout
(the styles, including the paint-only properties, the DOM, the loaded images) or a scroll position changed. It follows the
painting order of [CSS 2 Appendix E](https://drafts.csswg.org/css2/#elaborate-stacking-contexts): the stacking contexts
by `z-index`, the blocks, the floats, the inline content, the positioned boxes (in tree order), with the outlines of a
stacking context or of a positioned box after its in-flow content and before the positioned boxes that follow (as in Blink and
WebKit; Firefox paints them at the end of the stacking context, the last step of Appendix E), then the top layer, then the view transition layer (the `::view-transition` pseudo-element tree of
an animating [view transition](view-transitions.md), whose images are the snapshots of the old state rasterized by the
backend and the live paintings of the new state; the captured elements are not painted in the document meanwhile). The
pseudo-element tree of a [scoped view transition](view-transitions.md#scoped-view-transitions) is a stacking context
painted right after the stacking context of its root element, in a group that has the clips of the ancestors and the
transform of the root element, without its effects nor its overflow clip; while the rendering of the root element is
suppressed, the display list of its old state is drawn in such a group in place of its stacking context. A stacking context is a group of the display list with its transform (with the
`perspective` of its parent) and its effects, in the order of [Filter Effects](https://drafts.fxtf.org/filter-effects/#placement):
its filters (the CSS filter functions and the SVG filters of `url()`), its clip (`clip`, `clip-path`), its masks, then its
opacity and its blend mode (`mix-blend-mode`, `isolation`; the stacking contexts that contain a blending stacking context, or
an SVG root whose content blends, are isolated groups); the overflow clips follow the containing block chain of each box. The fragments of an inline box split
over several lines are one group when its only effects are the ones that composite it (`opacity`, `mix-blend-mode`,
`isolation`: the parts of two fragments that overlap are not composited twice) and its filters (applied to the group as a
whole, the bounding box of the SVG filters is the one of all the fragments); its backdrop filters, clip paths and masks
are applied per fragment, and the floats of an inline box that establishes a stacking context are painted in it. An SVG
image that contains blended groups is an isolated group. The 3D rendering contexts
(`transform-style: preserve-3d`) are painted as planes with their accumulated 3D transforms, sorted from the farthest (the
planes that intersect are split, as the compositors of the browsers do), without the planes that show their back face with
`backface-visibility: hidden`.
The canvas is drawn over the `Canvas` color of the color scheme of the root element for a top-level document (white, or
dark with `color-scheme: dark`; the `Canvas` color of the palette in [forced colors mode](#forced-colors-mode)).

Painted: the canvas background (root or body), the backgrounds (the colors and the layers of images and gradients with
their sizes, positions, repetitions, origins, clips including `text` and `border-area`, `fixed` and `local` attachments and
blend modes; the gradients with their interpolation color spaces, missing components and transition hints; `image-set()`
with the resolution of its option and `cross-fade()`; the backgrounds of the table rows,
row groups, columns and column groups in their cells (positioned in the row, the row group, the column or the column group and
painted in the whole border box of the cell, also the part of a cell that spans other rows or columns): with the table, or with the row or the row group itself when it is a
layer of the painting order, i.e. positioned or a stacking context, so that its background is above what is painted before
it, as in the browsers), the borders (all the styles, the dashes of the browsers, the border
images), the collapsed borders of the tables (painted with the backgrounds of the blocks, after the backgrounds and the borders of the
block-level descendants of the table, so they cover the borders of the blocks of the cells and the collapsed borders of the nested tables: [csswg-drafts#11570](https://github.com/w3c/csswg-drafts/issues/11570);
a grid line inside of a spanning cell that is the edge of no cell does not interrupt the borders of that cell), the box shadows, the outlines, the gap decorations (the column and row rules of the grid, flex and multi-column containers), the texts (horizontal,
right-to-left, vertical, upright and combined upright, with their shadows, decorations with ink skipping, emphasis marks,
strokes, selection and custom highlights, and the color glyphs: see [Color glyphs](#color-glyphs)), the images
(`object-fit`, `object-position`, `object-view-box`,
`image-rendering`, `image-orientation`, the frames of the animated images; the raster and the SVG images; the images of
the `embed` and `object` elements, and their SVG documents in the rectangle of `object-fit`), the bitmaps of the `bitmaprenderer` canvases, the bitmaps of the 2D
canvases and of the placeholders of the `OffscreenCanvas`es, the images of the generated content and of the list markers,
the video posters and the frames of the videos (the frame the media player of the element gives, `MediaPlayer.GetVideoFrame()`:
the library decodes no video; a `video` paints its poster while it represents it, i.e. until it has video data or while it
is paused at its start, else the frame, in the rectangle of `object-fit`, and nothing without a media backend), the cues
of the text tracks over the videos (see [WebVTT cues](#webvtt-cues)), the documents of the iframes, frames, objects and embeds, a simple native appearance of the form controls
with their values (the value, the placeholder and the selection of the text fields and of the `textarea` elements are the
lines of their inner editor, laid out by the inline layout and scrolled by the control; the rows of the list boxes, the
parts of the slider-like controls with primitive appearance and the button of the file upload controls are boxes too, see
[layout.md](layout.md#replaced-elements-csslayoutreplaced)), the MathML rules and stretched glyphs, and the SVG content: the shapes (fills, strokes with their dashes,
`pathLength` and `vector-effect: non-scaling-stroke`, `paint-order`, `shape-rendering`), the paint servers (linear and
radial gradients, patterns, `context-fill` and `context-stroke`, with the attributes inherited through `href`), the markers,
the texts (with their decorations, `text-shadow`, `textPath`, rotations, the glyphs stretched by
`lengthAdjust="spacingAndGlyphs"`, the bidirectional reordering, the lines of the texts wrapped by `inline-size`, the
selection and the highlights), the `image` elements, the `use` elements (their shadow trees are painted with the styles
of the element instances; the elements of external documents are painted from their resource document), the nested
viewports with their clip, the outlines, the conditional processing (`switch`, `requiredExtensions`, `systemLanguage`) and
the `foreignObject` contents, isolated groups for the blend modes (see [docs/layout.md](layout.md#svg-painting)).

The effects: the 2D and 3D transforms (`perspective`, `perspective-origin`, `transform-style: preserve-3d`,
`backface-visibility`), `opacity`, `mix-blend-mode`, `isolation`, `background-blend-mode`, `filter` (the filter functions
and the SVG filter elements: `feFlood`, `feGaussianBlur`, `feOffset`, `feDropShadow`, `feColorMatrix`,
`feComponentTransfer`, `feComposite`, `feBlend`, `feMerge`, `feMorphology`, `feTurbulence`, `feTile`, `feConvolveMatrix`,
`feDisplacementMap`, `feDiffuseLighting`, `feSpecularLighting`, in sRGB or linearRGB), `backdrop-filter`, the `filter()` image
function, `clip`, `clip-path` (the basic shapes `inset()`, `rect()`, `xywh()`, `circle()`, `ellipse()`, `polygon()` (with
`round <length>`: each vertex is a circular arc tangent to its edges, whose radius is reduced to fit in the half of each
edge), `path()`,
`shape()`, the geometry boxes and the `clipPath` elements), the masks (`mask-image` with images, gradients and `mask`
elements, `mask-mode`, `mask-repeat`, `mask-position`, `mask-size`, `mask-origin`, `mask-clip`, `mask-composite`,
`mask-border`, `mask-type`), also on the SVG elements, and the effects of the root element on the background of the canvas.
`will-change` creates the stacking contexts and the containing blocks of the properties it names
(as the animations that are current or in effect do for the properties they target), and `background-attachment: fixed`
behaves as `scroll` in a box that is transformed or names a transform property in `will-change`, and such a box drops the
fractional part of its position in the layout: its clip paths are on the same pixels as its backgrounds.
The boxes are transformed by their offset path too (`offset-path`, `offset-distance`, `offset-rotate`, `offset-anchor`,
`offset-position`: see [layout.md](layout.md)), and the checkboxes and radio buttons that are not checked have the `Field`
color of their color scheme.

Not painted yet: the `BackgroundImage` inputs of the SVG filters; the emphasis marks of vertical text and `element()`;
the wrapping of the SVG texts in the shapes of `shape-inside`. The SVG content is painted
with the animated values of the [SVG animations](animations.md#svg-animations-smil) (SMIL) at the time of the frame. The
timeline of the SVG animations of an SVG image begins when the image is available, and follows `image-animation`, as the
one of the animated raster images; its CSS animations are not played. An SVG image drawn on a canvas or used by a filter
does not advance its timeline.

### Color glyphs

The color glyphs of a font (the layers of its `COLR` table, version 0, see [layout.md](layout.md#color-fonts)) are
resolved by the painting, not by the rendering backend: a glyph run that has color glyphs is split
(`FontPalette.SplitColorGlyphs`) into glyph runs of the same font, in the order of the glyphs. A color glyph is replaced
with the glyphs of its layers at its position, from the bottom layer to the top one, each one in a glyph run painted with
the color of its entry in the palette of the element (`font-palette`, `@font-palette-values`), or with the paint of the
text for the layers in the color of the text; the consecutive glyphs that have the same paint are one glyph run, and the
first glyph run has the text of the run (for the dumps and the paint timing). So a backend only draws ordinary glyph runs
with a solid color (the base glyph of a color glyph is never drawn), and must not draw the color glyphs of a font by
itself.

- The fill of the text (`-webkit-text-fill-color`, the color of a highlight, the `fill` of an SVG text, the fill style of a
  canvas) paints the layers with the colors of the palette, multiplied by the alpha of the fill (a transparent text has no
  color glyph, as in the browsers).
- A shadow (`text-shadow`) and the mask of `background-clip: text` paint the layers with their own paint: the silhouette of
  the glyph (layers that overlap are composited one over the other with a translucent shadow color).
- A stroke (`-webkit-text-stroke`, the `stroke` of an SVG text, `strokeText()`) does not draw the color glyphs, as in the
  browsers.

The color glyphs are painted in the text fragments (with their emphasis marks), the MathML stretched glyphs, the SVG texts and the texts of the 2D
canvases (with the default palette of the font: a canvas has no `font-palette`). They are not painted in the texts drawn by
the native appearance of the form controls. The paint graphs of `COLR` version 1 and
the bitmap and SVG color glyphs are not resolved by the painting: their glyphs are drawn as the other glyphs are (the
Imaging backend draws the `COLR` version 1 and the bitmap glyphs with their colors, and the SVG glyphs as their outlines).

### Caret

The text insertion caret ([CSS UI 4 §6](https://drafts.csswg.org/css-ui-4/#insertion-caret), `PaintedCaret`,
`Painter.Caret.cs`) is painted in the document that contains the focused area of the top-level browsing context, when it has
the system focus (`BrowsingContext.HasSystemFocus`):

- **Where**: in the value of the focused text control (a `textarea` or a text field that can be edited: as in Chrome, a
  read-only control has no caret) whose selection is collapsed; else at the focus of the collapsed selection of the
  document when it is in editable content and has the focus. Chrome and Firefox move the focus to the editing host of a
  selection set by a script, and display the caret while the focused element is in the editable content of the selection;
  the library does not move the focus (the Selection API does not specify it; WPT `selection/contenteditable/collapse.html`)
  but displays the caret as they do (`Selection.HasEditingFocus`): from the time the selection is set, or its editing host
  is focused, until the focused area of the document changes to something else (`blur()` hides the caret). A selection
  that is a range is highlighted (`::selection`): it has no caret.
- **Geometry** (the one of Blink): the position along the line is the edge of the character, atomic inline or line break
  the caret is attached to (the caret positions of `Selection.modify()`: bidirectional text, vertical writing modes, the
  affinity at the end of a wrapped line), and the caret is as tall as the fragment of that content (the ascent and descent
  of the font of a text). A block container without line box (an empty editing host, which is as tall as a line, see
  [layout.md](layout.md)) has the caret of its first line: at the position given by `direction`, `text-align` and
  `text-indent`, as tall as its font, centered in the height of a line. The caret is kept in the padding box of its block
  container (or in its line when it overflows the container): a caret at the end of a line that fills its container is
  not clipped.
- **`caret-shape`**: `bar` (and `auto`) is a bar of 1 CSS px at the insertion point; `block` covers the character after
  the insertion point (its typographic character unit), `underscore` is a line of 1 CSS px under it (the
  [line-under](https://drafts.csswg.org/css-writing-modes-4/#line-under) side); at the end of a line, before an atomic
  inline or in an empty line, they are 1ch long, after the insertion point.
- **`caret-color`**: the first color is the color of the caret (`auto` is `currentcolor`), the second one the color of the
  character under a block caret (`auto`, the default: the color of the text). The specification lets the user agents
  "adjust the color of the caret to ensure good visibility and contrast": as in Chrome, an `auto` block caret over a
  character that keeps its color is half transparent.
- **Painting order**: the caret is painted with the inline content of its block container (in its stacking context, with
  its clips and its transforms), after the texts of its line. A block caret that covers a character is an overlay of its
  text fragment, painted as the background of a highlight: under the glyphs, which are painted once, in the second color
  of `caret-color` when it has one.
- **`caret-animation`** and the options of the host: `ViewportOptions.CaretVisible` (true by default) paints the caret or
  not; `ViewportOptions.CaretBlinkInterval` is the time during which a blinking caret (`caret-animation: auto`) is
  displayed, then hidden. The default is zero: the caret does not blink, so that a screenshot does not depend on the time
  it is taken at (the test configurations of the browsers disable the blinking too; set 500 ms for the blinking of the
  browsers). The blinking is a state of the document toggled by a timer of the event loop
  (`BrowsingContextOptions.TimeProvider`), never a function of the time of the painting: it starts when the caret is
  painted, starts again (caret displayed) when the caret moves or the focus changes, and stops, the caret being displayed,
  when the document was not painted during a phase (no timer is left behind a document that is no longer painted).
  `caret-animation: manual` never blinks.

A change of the selection, of the selection of a text control, of the focused area or of the system focus paints the
document again (`LayoutEngine.OnCaretChanged`). Not done: the caret of the selection of a document that is not focused
(caret browsing), the slanted caret of the italic texts, the caret of the SVG texts.

### Scrollbars

The classic scrollbars ([CSS Overflow 3 §3](https://drafts.csswg.org/css-overflow-3/#scrollbar-layout),
[CSS Scrollbars 1](https://drafts.csswg.org/css-scrollbars-1/); `ScrollbarGeometry`, `Painter.Scrollbars.cs`) are painted
in the gutters that the layout reserves for them (see [layout.md](layout.md)), and react to the pointer (see
[User input](browsing-context.md#user-input)).

- **Look**: the same on every platform, without native theme. A scrollbar is a track as long as the scrollport, without
  buttons, and a rectangular thumb inset by 2px from the long edges of the track; the scroll corner (where the two
  scrollbars meet) has the color of the track. The thumb is as long as the track multiplied by the ratio of the scrollport
  to the scrolling area (at least 16px), and its position follows the scroll position; a box that cannot be scrolled in an
  axis (`overflow: scroll` without overflow) has a track without thumb. A gutter of `scrollbar-gutter: stable` without
  scrollbar is empty.
- **`scrollbar-color`**: the color of the thumb, then of the track (`transparent` paints nothing: the background of the
  box shows). `auto`: a thumb `#C1C1C1` on a track `#F1F1F1`; `#686868` on `#2C2C2C` when the used color scheme of the box
  is dark. **`scrollbar-width`**: `auto` is `ViewportOptions.ScrollbarThickness` (15px by default), `thin` 11px, `none` no
  scrollbar (the box still scrolls). In forced colors mode `scrollbar-color` computes to `auto`.
- **`::-webkit-scrollbar`** and the other non-standard scrollbar pseudo-elements (`::-webkit-scrollbar-thumb`,
  `::-webkit-scrollbar-track`, `::-webkit-scrollbar-corner`...) are not supported: their rules are ignored. CSS Scrollbars 1
  only says that `scrollbar-color` and `scrollbar-width`, when they are not `auto`, win over them; the standard properties
  are the way to style the scrollbars (a page that hides its scrollbars with `::-webkit-scrollbar { display: none }` only
  keeps them).
- **Where**: the scrollbars of a scroll container are painted with its box, over its background and its borders (its
  contents are clipped to its padding box, which excludes the gutters); the vertical one on the right (on the left in a
  horizontal writing mode with `direction: rtl`), the horizontal one at the bottom. The scrollbars of a `textarea` and of
  the contents of a `fieldset` are painted the same way. The scrollbars of the viewport are painted over the document,
  with the style of the root element (also for the documents of the nested browsing contexts, unless the `scrolling`
  attribute of their `iframe` or `frame` is `no`).
- **The viewport**: the display list of a document (and a screenshot) is its whole viewport, with the gutters of its
  scrollbars: `ViewportOptions.Width` x `Height`, where the scrollport is at its place (after a gutter on the left or at
  the top, e.g. `scrollbar-gutter: stable both-edges`); the canvas (its background) extends under the gutters and the
  document is clipped to the scrollport. The coordinates of the display list are the client coordinates of the document
  (`getBoundingClientRect()`, the positions of `BrowsingContext.Input`).
- **`ViewportOptions.ScrollbarsVisible`** (true by default): when it is false, the scrollbars take their space but are
  neither painted nor interactive (their gutters show the background of the box, or the canvas). With a
  `ScrollbarThickness` of 0 (overlay scrollbars) there is no gutter and nothing is painted.

Not done: the buttons, the hover and pressed states, the overlay scrollbars that appear while scrolling, the painting of the
resizer of `resize` (it is interactive, see [the user input](browsing-context.md#user-input)); the scrollbars of a nested
document are scaled by the zoom of its container (the browsers keep their thickness).

### Forced colors mode

In [forced colors mode](computed-style.md#forced-colors-mode) (`ViewportOptions.ForcedColors`), the painting uses the used
values of the colors, which are forced to the system colors of the palette for the elements whose `forced-color-adjust` is
`auto`: the text, the backgrounds (with the alpha of the original color), the borders, the outlines, the text decorations
and emphasis marks, the column and row rules, the SVG paints of the content that opts in, and the highlights. The shadows
and the gradients of `background-image` are removed by the computed values; a `url()` background image is kept.

- **Canvas**: the canvas is drawn over the `Canvas` color of the palette. The `forced-color-adjust` of the root element is
  propagated to the viewport, not the one of the body element: the background color propagated from the root or the body
  element is forced when the colors of the root element are.
- **Backplates**: the user agent "may also enforce a backplate underneath text [...] to ensure adequate contrast for
  readability", e.g. over a background image. As in Chromium, each block container whose `forced-color-adjust` is `auto`
  and that is visible paints an opaque rectangle behind the text of its lines: the bounding box of the text fragments of
  each paragraph (the text of its inline boxes too, whatever their `forced-color-adjust`, but not the atomic inlines; two
  consecutive forced line breaks (`br`) end a paragraph, and so does the end of a column), above the backgrounds of the
  blocks and below the floats and the inline content. Its color is the system color the background of the block container
  is forced to (`Canvas`, `ButtonFace` in a button...). The value and the placeholder of a text control are the text of
  anonymous boxes of the control (see [layout.md](layout.md#replaced-elements-csslayoutreplaced)): their backplates have the color of the
  background of the control (`Field`).
- As in Chromium, the inline boxes whose colors are forced do not paint their background images, which would cover the
  backplate (the atomic inlines and the blocks do).
- The colors of the native appearance of the form controls (the frames, the tracks, the check marks) are not forced.

### Visited links

With a history of visited links (`BrowsingContextOptions.VisitedLinks`, none by default), the painting uses the colors of
the visited style of the elements that are in a visited link, with the alpha of the colors of their computed style: see
[Visited links](computed-style.md#visited-links). The layout and the display list items are the same as for an unvisited
link; only their colors differ.

### SVG images

An SVG image (an `img` element, a CSS image such as a background, a border image or a mask, or an SVG `image` element whose
resource is `image/svg+xml`) is not decoded by the backend: its document is parsed once into an isolated document without
browsing context (no script runs; only the `data:` URLs of its own images are loaded), laid out in a viewport of the size the
image is drawn at (the concrete object size), with the `prefers-color-scheme` of the used color scheme of the element that uses
it, and painted by the same painting into a display list that is drawn into the display list of the page (or used as a
picture shader for the tiled backgrounds). As in the browsers, an image with a natural width and height but without
`viewBox` is scaled to the size it is drawn at. The fragment of the URL of the image selects a view of the document
(`svgView(viewBox(...);preserveAspectRatio(...);transform(...))`, the id of a `view` element, or a spatial media fragment
`xywh=x,y,w,h`): it overrides the `viewBox` and the `preserveAspectRatio` of the root element. The image of a replaced element is laid out at its size before the
[pixel snapping](#pixel-snapping) and scaled to the snapped rectangle, so that an image whose size has the ratio of its
`viewBox` fills its rectangle; the strokes of `vector-effect: non-scaling-stroke` of the image are multiplied by the zoom of
the element that draws it. The document of an iframe, frame, object or embed element is scaled by the effective zoom of the
element (its viewport is the content box divided by the zoom).

### Paint worklet images

The `paint()` images of the [CSS Painting API](https://drafts.css-houdini.org/css-paint-api-1/) are drawn by the classes
that the modules of the paint worklet register (`CSS.paintWorklet.addModule()`, see [Worklets](scripting.md#worklets)):

```js
registerPaint('checkerboard', class {
  static get inputProperties() { return ['--size']; }      // the properties the image depends on
  static get inputArguments() { return ['<color>']; }       // the syntax of the arguments of paint(checkerboard, red)
  static get contextOptions() { return { alpha: true }; }
  paint(ctx, size, properties, args) { /* ctx is a PaintRenderingContext2D */ }
});
```

- **`paint( <ident> [, <declaration-value>? ]? )`** is an `<image>`: it is valid in every property that takes an image
  (`background-image`, `border-image-source`, `mask-image`, `list-style-image`, `content`, `shape-outside`, the registered
  custom properties...). Its computed value is the function as specified (its name is not a color, and its arguments
  are only matched against the `inputArguments` of the class when the image is drawn). It has no natural dimensions: a
  list marker is drawn at 1em x 1em, an image of `content` at the default object size. The specification treats it as an
  invalid image in `cursor`; here the grammar of `cursor` only takes URLs, so the declaration is invalid.
- **Registration** (`PaintWorkletGlobalScope.RegisterPaint`): the algorithm of the specification (the validation of the
  name, of the `<syntax>` of the input arguments, of the constructor and of its `paint` function; the input properties
  are filtered to the supported properties and the custom properties). The document keeps a document paint definition
  per name, registered by a task: a paint that the global scopes register with different input properties, argument
  syntaxes or context options is invalid (an error is logged to `ConsoleMessage`).
- **Drawing** ([draw a paint image](https://drafts.css-houdini.org/css-paint-api-1/#draw-a-paint-image)): when the display
  list is painted, the paint callback is invoked synchronously for the concrete object size of the image (e.g. the size
  of a background tile), in one of the two global scopes (the same one for 8 paints in a row), with a
  `PaintRenderingContext2D`, a `PaintSize` in CSS pixels (the size divided by the zoom of the element), a
  `StylePropertyMapReadOnly` of the computed values of the input properties (a snapshot; a registered custom property is
  reified with its syntax, a custom property without value is an empty `CSSUnparsedValue`, as in Chromium) and the
  arguments as `CSSStyleValue` objects (computed with their syntax). The instance of the class is constructed once per
  global scope. The microtasks of the callback run before the image is taken (an `async` paint function can draw after
  an `await` that settles without a task).
- **`PaintRenderingContext2D`** is the 2D context of the canvases (`CanvasRenderingContext2DBase`) without the text, the
  pixel manipulation and the user interface members. Its output bitmap has no pixels: the drawing operations are recorded
  in a display list, used as a picture shader where the image is drawn (scaled by the zoom), so the image is rasterized
  at the resolution of the device. A context without alpha (`contextOptions.alpha` false) is opaque black where nothing
  is drawn. `drawImage()` accepts a `CSSImageValue` of the style map (the image of a URL fetched for the styles of the
  document). As Chromium (the only implementation), and unlike the IDL of the specifications, `Path2D` is exposed in the
  paint worklets and the context has the `filter` attribute.
- **Caching and invalidation**: the recorded image of a paint is cached by name, size, device pixel ratio, values of the
  input properties and arguments (256 images per document): the callback is invoked again only when one of them changes
  (e.g. at each frame of an animation of a registered input property). The registration of a paint lays out and paints
  the document again when it has `paint()` images.
- **Invalid images**: a paint that is not registered (yet) or invalid, arguments that do not match the registered syntaxes,
  an exception of the constructor (the class is then never constructed again) or of the paint function (reported to
  `UnhandledScriptError`), a document without script engine or without rendering backend, and
  `WebPlatformFeatures.PaintWorkletEnabled` false: nothing is painted for the image (the next layer or the background
  color shows).

Not implemented: the paint callback is not invoked for the images that are not painted (there is no speculative paint),
and the `filter` lengths of the context that are relative to a font or to the viewport are resolved with the default font
of the canvases (`10px`) and the viewport of an empty document (Chromium uses a 16px font and a viewport of size zero).

### WebVTT cues

The cues of the text tracks of a `video` element (see [Text tracks and WebVTT](browsing-context.md#text-tracks-and-webvtt))
are rendered over the video as the [rendering rules of WebVTT](https://w3c.github.io/webvtt/#rendering) specify, by the
layout engine of the library:

- **The boxes**: the active cues of the tracks whose mode is `showing` and whose kind is subtitles or captions are
  rendered (never over an `audio` element). The tree of WebVTT node objects of a cue is the document tree of its boxes:
  the root of a cue is a block container whose children are wrapped in an anonymous inline box, the WebVTT cue background
  box; an internal node object (`<b>`, `<i>`, `<u>`, `<c>`, `<v>`, `<lang>`, `<ruby>`, `<rt>`) is an inline box (a ruby
  container, a ruby annotation). The text is laid out by the inline layout (line breaking, bidi, ruby, vertical writing
  modes, `text-combine-upright`).
- **The styles**: the properties of [Applying CSS properties to WebVTT Node Objects](https://w3c.github.io/webvtt/#applying-css-properties)
  are the user agent styles of the boxes (`unicode-bidi: plaintext`, `overflow-wrap: break-word`, `text-wrap: balance`,
  `white-space: pre-line`, `font: 5vh sans-serif` and white text where vh is the height of the video, the
  `rgba(0, 0, 0, 0.8)` background of the cue background box and of the ruby annotations, the italic, bold and underline
  objects, the [default classes](https://w3c.github.io/webvtt/#default-classes) such as `.yellow` and `.bg_blue`). The
  inherited properties are inherited from the video element. The `::cue`, `::cue(selector)` and `::cue-region`
  pseudo-elements of the video element apply the properties that the specification allows (see
  [selectors.md](selectors.md#cue-pseudo-elements)); the rules of the `STYLE` blocks of the WebVTT file apply to the cues
  of their track, after the rules of the document in the order of appearance, and their URLs must be `data:` URLs. The
  images of the backgrounds are fetched when the cues are rendered.
- **The positions** ([processing cue settings](https://w3c.github.io/webvtt/#processing-cue-settings)): the video viewport
  is the content box of the element. The size of a cue box in the axis of its writing direction and its position come
  from the `size`, `position` and `align` settings of the cue (percentages of the video viewport). A cue that snaps to
  lines is placed at its line, counted in line boxes from the start of the viewport or from its end for a negative line
  (`auto` is the last line: the bottom of the video), then moved line by line until it does not overlap the cues that
  are already placed and is within the viewport (in the other direction when it reaches the edge; a cue that fits
  nowhere is not displayed). A cue that does not snap to lines is placed at its percentage, aligned by its line
  alignment, and moved to the closest position where it does not overlap. A cue keeps its position while it is
  displayed (the text track cue display state): the cues that are displayed later are placed around it.
- **The regions**: a cue of a region (`VttCue.Region`, a region with an identifier) is rendered in the box of the region:
  a flex container of the width of the region, at most `lines` lines of 6vh tall, whose anchor is at its viewport anchor,
  with the background of the regions; its cues are stacked and the last ones are visible. The transition of the
  `scroll: up` regions is not animated.
- **Painting**: the boxes are painted over the frame (or the poster) of the video, each as a stacking context, clipped to
  the content box of the video as its other contents (`overflow: clip`), as in the browsers. They are not hit: the
  events target the video element.
- **Updates**: the rules run when the active cues, the mode of a track or a property of a displayed cue changes, at the
  next layout; a document that is rendered (it has a rendering backend, or its layout was computed) updates its layout
  at the rendering opportunity that follows, so that the positions are the ones of the time of the change. The
  `:past` and `:future` pseudo-classes follow the current playback position.

### Pixel snapping

As in the browsers, the painting is aligned to the device pixels while the layout keeps fractional positions (the CSSOM
View returns them):

- the rectangles painted for the boxes (the backgrounds, the borders, the shadows, the outlines, the overflow clips, the
  images, the decorations) have their edges rounded to the nearest device pixel of the viewport (`ViewportOptions.DevicePixelRatio`,
  in the coordinates of the nearest transformed stacking context); a side that is not empty keeps one device pixel;
- a background image that is not repeated is drawn as the image of a replaced box: its rectangle, computed from the
  positioning area of the layout, is snapped to the device pixels (an image that covers no pixel is not painted), so the
  same image positioned by `object-position` and by `background-position` paints the same pixels;
- the baselines of the texts are snapped in the block axis (the glyphs keep their subpixel positions along the line);
- the glyphs of the Ahem font (the font of the tests: its glyphs are rectangles of the em box) are not antialiased, and
  their origins are rounded to the device pixels: a pixel is painted when its center is in the glyph, so a glyph paints
  the same pixels as a box of its size at its position, whatever the font size (the ascent of a 16px Ahem glyph is 12.8px
  and its descent 3.2px: 13 and 3 rows of pixels, the rounded metrics of the layout). The browsers do the same in their
  tests: WebKit never antialiases the font whose family name is Ahem, Gecko has a preference for it
  (`gfx.font_rendering.ahem_antialias_none`), the web tests of Chromium disable the antialiasing of every font, and the
  hinting of FreeType moves the edges of the glyphs to the pixels on Linux;
- the ascent, the descent and the line gap of the fonts are rounded to whole pixels (as Blink, except for the tiny fonts),
  and the half-leading above the text is floored: `line-height: normal` and the baselines of the integer font sizes are on
  whole pixels (e.g. 18px instead of 18.4px for the 16px default font);
- the glyph outlines of the other fonts are not hinted: the edges of a glyph that do not fall on a pixel are antialiased,
  where the browsers on Linux snap them with the FreeType hinting; the coverage of their antialiased edges is corrected as
  the glyph masks of Skia for a dark text (`GlyphRunOptions.Contrast` 1, `Gamma` 1.15, the values closest to Chromium on
  paragraphs of black, gray, green and white text), whatever the color: the text is heavier;
- the two lines of a `double` side and the two halves of a `groove` or `ridge` side are whole numbers of device pixels
  (when the width of the side is one), as the lines of Blink: each line of a `double` side is `floor((width + 1) / 3)` wide
  (3 + 4 + 3 for 10px, 2 + 1 + 2 for 5px), and the half at the top or at the left of a `groove` or `ridge` side is the
  larger one (3 + 2 for 5px), whatever the side. The thirds and the halves of a width that is not a whole number of device
  pixels (a transformed or zoomed box) stay fractional.

The same shape painted in two ways paints the same pixels (the reftests compare, for instance, a rule with a border):

- **the dotted and dashed lines** are drawn from their left or top end, whatever the side of the box (the dashes are
  symmetric: the line starts and ends with a whole dash, but a rasterizer does not draw the round caps of the dots the
  same way in the two directions); a side without diagonal (its adjacent sides have no width) is clipped by the rectangle
  of the side, not by a path;
- **the rules** (`column-rule`, the gap decorations, the collapsed borders of the tables) are painted as the only side of
  a border: the same operations, in the same clip;
- **the glyphs of a run** are painted from the line-left end of the line, as the text fragments of a line are: the
  glyphs of a right-to-left run are in the reverse of their logical order. The antialiased edges of two glyphs that
  overlap (the joined letters of Arabic) are composited one after the other, and the rounding of the result depends on
  the order, so a text paints the same pixels whether it is one run or several ones (the same word in several inline
  boxes).

The edges that are shared by two shapes are painted so that the backdrop does not show through them:

- **the joins of the sides of a border** (`BorderPainter`, as the miters of Blink): each side is painted in its trapezoid,
  up to the diagonal between the outer and the inner corner (extended to the chord of the curve of a rounded padding edge). The diagonal between two sides of the same color is not
  antialiased (each pixel is painted by one side: no seam); between two opaque colors, the side painted first covers the
  whole corner and the other one is painted over it up to its antialiased diagonal (the pixels of the diagonal are a mix of
  the two colors only); otherwise (a translucent or missing side, the two shades of a 3D style) both diagonals are
  antialiased. The border of a box with shaped corners (`corner-shape`) is the area between its outer and its inner contour,
  which is not limited to the trapezoids of the sides (the inner contour of a concave corner is in the padding box): the
  painted sides of one solid color are one ring, and the sides of different colors or styles are painted between the lines
  of the diagonals of their two corners, up to the line where the diagonals of the opposite side cross them;
- **the highlighted glyphs** (`::selection`, `::highlight()`): the glyphs of a text are painted once, in the color of the
  topmost highlight that sets a color for the characters it covers and in the color of the text for the other ones (glyphs
  painted twice would have darker antialiased edges). The glyphs whose advance is in a highlighted part are painted whole,
  without clip (their ink can be outside of their advance); only a glyph that is partially highlighted (a ligature) is
  clipped at the edges of the part, snapped to the device pixels.

A screenshot with another `ScreenshotOptions.DevicePixelRatio` keeps the snapping of the viewport ratio.

## Paint timing

[Paint Timing](https://w3c.github.io/paint-timing/) (`first-paint` and `first-contentful-paint`, `PerformancePaintTiming`),
[Largest Contentful Paint](https://w3c.github.io/largest-contentful-paint/) (`LargestContentfulPaint`),
[Element Timing](https://w3c.github.io/element-timing/) (`PerformanceElementTiming`, the `elementtiming` attribute) and
[Container Timing](https://w3c.github.io/container-timing/) (`PerformanceContainerTiming`, the `containertiming` and
`containertimingignore` attributes) report the paints of a document to the performance timeline of its window
(`Dom/Document.PaintTiming.cs`, `Dom/Document.ContainerTiming.cs`, `Dom/Performance/PaintTiming.cs`,
`Dom/Performance/ContainerTiming.cs`):

- **The paint is the display list**: "the user agent paints" when the rendering update paints the document into its display
  list, whether or not a rendering backend rasterizes it (without a backend, the display list is the "virtual paint" of the
  page; the images are drawn without their pixels). `ContentfulPaintScanner` finds the paints in the display list: each
  drawing operation is the paint of its `DisplayItem.Source` (the operations of the nested documents and the default
  background of the canvas are ignored); an operation in a group whose opacity is 0, or whose bounds (with the transforms)
  are empty or do not intersect the scrolling area of the document, is not paintable (the painting already omits the hidden
  boxes and the back faces). A glyph run of a non-empty text (also a transparent one: the painting emits the glyphs of a
  transparent text for this purpose, which the backends skip), an image (`DrawImageItem`, an image shader, an SVG image
  drawn for an element in a save whose `Source` is the element) and the graphics of an SVG element are contentful.
- **Lazy**: the paints of a document are only computed once a script of its window observes the `paint`,
  `largest-contentful-paint`, `element`, `container`, `soft-navigation` or `interaction-contentful-paint` entries (or an HTML element of the document gets a `containertiming`
  attribute, so that the paints of the container roots are buffered before they are observed), a user interaction
  starts a soft navigation detection (see below), or a script reads the `paint` entries of the timeline (`getEntries()`,
  `getEntriesByType("paint")`, `getEntriesByName()`): the document is painted by every rendering update from then on
  (`DomEventLoop` "mark paint timing" at the end of the rendering update, before "report the layout shift"; a rendering update
  whose display list did not change marks nothing), and the layout and image changes schedule rendering updates. A page whose
  scripts never read the paint timing is never laid out nor painted for it; the content painted before the tracking starts is
  considered painted by the next rendering update (the image loads are recorded before, as pending image records). A document
  is painted before the user can interact with it: the first trusted key, mouse or pointer press or click of a scripted
  document whose paints are not computed yet paints it first (its first paint and its largest contentful paint are reported
  before the input stops the largest contentful paint).
- **First paint / first contentful paint**: the first rendering update that paints something other than the default
  background, and the first one that paints a paintable contentful element (a first contentful paint is also a first paint;
  the bitmap of a canvas with a context is an image of the canvas element, which is not a candidate of the largest
  contentful paint).
  There is no presentation time (`presentationTime` is null): the entries are flushed at once, and their times
  (`startTime`, `paintTime`, `renderTime`) are the end of the rendering update.
- **Largest contentful paint**: the images (the pending image records of the elements whose image is painted and visible
  in the viewport: `img`, SVG `image`, video posters, CSS images of the elements and of their pseudo-elements) and the
  texts (the elements that own the text nodes painted for the first time: the element of their containing block, or the
  originating element of a generated text) of the rendering update are candidates; the effective visual size is the visible
  area of the painted image (its width and height rounded up) reduced by its upscaling, floored to a whole number (a 1x1 image displayed large is not a
  candidate), and the low-content images (less than 0.004 byte per pixel of the effective size) are ignored. As in the
  browsers: the reporting stops after a trusted key, mouse or pointer press or a click (the scrolls of the user and
  the scripted scrolls do not stop it); the 3px rule of "compute a new largest contentful paint candidate" only
  applies to the same element; the texts painted again after a web font is loaded are candidates again; an image loaded while
  its element was not in the document is considered loaded when it is first painted; an element whose box is created again
  (e.g. after `display: none`) paints its image again.
- **Element timing**: the images and the texts of the elements with an `elementtiming` attribute, with their
  `intersectionRect` (the intersection rect of the element for an image element, the visible painted image for a CSS
  image, the border boxes of the owned text nodes in the viewport for a text). Each element reports its text once.
- **Container timing**: the same image and text paints (with the same intersection rects) are added to the painted region
  of the container roots (the HTML elements with a `containertiming` attribute) of the element: the element itself and its
  ancestors, up to the first element with a `containertimingignore` attribute (a container root with this attribute receives
  the paints of its subtree but does not propagate them). A root whose region grew during the rendering update reports one
  `container` entry: `size` is the area of the union of the painted rectangles (the overlaps are counted once),
  `intersectionRect` its bounding rectangle, `firstRenderTime` the time of its first paint, and `lastPaintedElement`, as in
  the browsers, the element with the largest intersection rect among those that painted new content (not the last one
  painted), which can be an SVG `image` element. A paint covered by the region reports nothing; the record of a root is reset when
  the root or one of its ancestors is removed or moved (even when it is inserted again in the same task), and when its attribute
  is removed or its identifier changes; the reporting stops after an input, as the largest contentful paint, except for the roots
  created after this input, which are reported until the next one. The region is a list of disjoint bands
  (`ContainerTimingRegion`): the cost of a paint does not depend on the number of the previous paints. The buffer keeps 150 entries.
  These attributes are the ones of the browsers: the specification replaced `intersectionRect`, `firstRenderTime` and
  `lastPaintedElement` ([WEBPLATEXP0038](experimental-apis.md#WEBPLATEXP0038)) with the entries of the paints, which are not
  implemented.
- **Soft navigations** ([Soft Navigations](https://wicg.github.io/soft-navigations/), `Dom/Document.SoftNavigations.cs`,
  `Dom/Performance/SoftNavigations.cs`): each interaction of the user (an event with an Event Timing `interactionId`: a
  click, a key press) has an interaction context, which is current while its events are dispatched and is propagated, like an
  AsyncContext variable, to the work they schedule: the tasks and the timers, the microtasks and the promise reactions
  (`await`), the animation frame and idle callbacks, the tasks of `scheduler.postTask()` and `scheduler.yield()`, and the
  asynchronous operations of the library started from them (e.g. the fetch of a script or of a style sheet they insert: its
  `load` event and its execution run in the context; the .NET continuations carry it in an `AsyncLocal`). The nodes that the
  context inserts, whose `class`, `style` or resource attribute (`src`, `srcset`, `poster`, `href`, `data`) it changes, or whose
  data it changes (a text node) are marked; the rendering update propagates the marks to their descendants and to the
  elements that own their texts, whose next paint is attributed to the interaction. A new largest image or text of an
  interaction (the largest contentful paint algorithm, without the input and 3px rules) is an `InteractionContentfulPaint`
  entry (`interaction-contentful-paint`, with the `LargestContentfulPaint` of the candidate, which is not reported to the
  `largest-contentful-paint` observers). An interaction that changes the URL of the document (`history.pushState()`,
  `replaceState()`, a fragment navigation, a traversal, a navigation intercepted by the Navigation API) and paints content is a
  soft navigation: a `PerformanceSoftNavigation` entry (`soft-navigation`, whose name is the first URL, available from
  `getEntriesByType()`) is queued when both happened, and the entries queued from then on (the element timings of the same
  rendering update included) have a new `navigationId`. Only the last interaction that changed the URL can be a soft
  navigation. As in the browsers, a later input does not stop the attribution of the paints of an interaction (the
  specification stops it); a scroll does. The buffers hold 50 soft navigations and 150 interaction contentful paints. Not done:
  the `navigate`, `popstate` and `hashchange` events of the user interface of a browser are not interactions (the library has
  none), and the text of the form controls is not a contentful paint (typing in a text field paints no interaction contentful
  paint).
- `WebPlatformFeatures.PaintTimingEnabled`, `LargestContentfulPaintEnabled`, `ElementTimingEnabled`,
  `ContainerTimingEnabled` and `SoftNavigationsEnabled` hide the interfaces and the entry types. The paint timing of a [render-blocked](browsing-context.md#render-blocking) document is
  not marked: its first paint waits for the pending parser-blocking scripts, style sheets and `blocking=render`
  elements. Not done: the paints of the video frames, the first frame of an
  animated image before it is completely loaded, and `object` images. The Event Timing entries
  are described in [Performance timeline](browsing-context.md#performance-timeline).
