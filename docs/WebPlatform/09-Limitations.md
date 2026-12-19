---
title: Limitations
description: What the engine does not do, and where it differs from a browser.
---

The library implements most of the web platform, but it is not a complete browser. The main differences are listed
below; the [WPT coverage](10-WptCoverage/01-Overview.md) gives the reason why each web-platform-test that does not pass
fails.

## Display and input

- **No window.** The pages are rendered into images: your application takes the screenshots and plays the user with
  [BrowsingContext.Input](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Input) (see [User input](05-LoadingPages/06-UserInput.md)). The pinch zoom cannot zoom out below the initial
  scale of the page, and the scroll methods of the window (`scrollTo()`...) do not scroll the zoomed visual viewport. The
  delegated ink trails (`navigator.ink`) of the documents of the `iframe` elements are not drawn in the screenshots of the
  top-level document, and the scroll performance timing (`PerformanceScrollTiming`) does not report the scrolls of the
  scripts nor the scrolls of the zoomed visual viewport.
- **CSS values.** A value with more than 1,000 repetitions of a component of its grammar (e.g. more than 1,000 tracks
  listed in `grid-template-columns`, or 1,000 families in `font-family`) is invalid: the parser backtracks through the
  repetitions, and a fixed limit keeps the time it takes small and the same on every platform.
- **CSS math values.** Converting a math value of the CSS Typed OM (`CSSMathSum`, `CSSMathNegate`...) to a string
  throws a `RangeError` when the text is longer than 16,777,216 characters. A script can use the same value several
  times in a math value (e.g. a sum of a value with itself, repeated), so the text can be exponentially longer than
  the number of values the script created. Converting a math value to units (`to()`, `toSum()`) throws a `RangeError`
  when it needs more than 1,048,576 values and terms: a product multiplies the numbers of terms of its values (e.g.
  `calc((1px + 1em) * (1px + 1em))` has 4 terms), so a product of sums, repeated, has an exponential number of terms.
- **Pattern attribute.** The regular expression of a `pattern` attribute matches in linear time when it has no
  construct that needs backtracking (`.`, negated character classes, `\b`, lookarounds, backreferences...). Otherwise a match that takes more than 1 second fails, and the matches of all
  the inputs of a document share a budget of 2 seconds: once it is spent, the values that need such a match do not
  match the pattern (`patternMismatch`). An input matches its value again only when the value or the pattern changes.
- **URL patterns.** A component of a URL pattern (`URLPattern`) rejects a URL that does not match in linear time, unless
  one of its regexp groups has a construct that needs backtracking (lookarounds, backreferences...). The other URLs are
  matched with backtracking, which also gives the groups (`exec()`): a match that takes more than 1 second fails, and
  the URL does not match the pattern.
- **Nesting limits.** A regular expression of a `pattern` attribute or of a URL pattern (`URLPattern`) whose groups or
  character classes are nested more than 256 levels deep is invalid, and the tags of the text of a WebVTT cue that are
  nested more than 256 levels deep are ignored: the parsers are recursive, and a limit keeps them from overflowing the
  stack. A multi-column container nested in more than 4 fragmentation contexts (the columns of other multi-column
  containers, and the pages when printing) is not fragmented by them: its columns are laid out as if it was not nested,
  and it is monolithic for the outer columns. Each fragmentation context lays out the containers nested in it again to
  fragment them, so the time of the layout grows exponentially with the depth. A block container nested in 8 or more
  block containers that trim the margins at their block-end edge (`margin-trim: block-end`, or a block-end margin that
  an ancestor trims) does not trim the margins of its own children at that edge: each of these containers can lay out
  its children twice to find these margins, so the time of the layout grows exponentially with the depth. A `munder`,
  `mover` or `munderover` element whose children are all stretchy operators along the inline axis, nested in 8 or more
  such elements, does not stretch its children to the widest of them: each of these elements lays out its children
  twice to find this width, so the time of the layout grows exponentially with the depth. As in Chromium, an IndexedDB
  key whose arrays are nested more than 2000 levels deep is not a valid key (a `DataError`); Firefox allows 64 levels.
- **Deeply nested trees.** The recursions of the rendering (the layout and the painting of nested boxes...) continue on
  a new thread with a 16 MB stack when the stack of the current thread is nearly exhausted, and the current thread
  waits. A recursion chains at most 32 of these threads, which bounds its stack to 512 MB: a deeper recursion throws an
  `InsufficientExecutionStackException`. The layout of a tree nested 10,000 levels deep uses about half of this limit.
- **Nested line-clamp containers.** A line-clamp container (`line-clamp`, `-webkit-line-clamp`) is laid out several
  times to find its clamp point, and each of these layouts lays out the line-clamp containers nested in it. The engine
  usually reuses the layouts of the nested containers, but not in the layouts that do not use the results of the
  previous ones (e.g. in a document with anchor-positioned boxes, or when printing). Once the nested containers were
  laid out again 10,000 times in a layout, the next nested containers are not clamped: their content after the clamp
  point is shown. The limit only matters for line-clamp containers nested many levels deep.
- **Nested scroll containers.** With classic scrollbars, a scroll container whose content overflows is laid out again
  with the scrollbars it needs, and this layout lays out the scroll containers nested in it again. A nested scroll
  container starts with the scrollbars of its previous layout, so it is usually laid out once by each of these layouts.
  Once the nested scroll containers were laid out again 10,000 times in a layout to change their scrollbars, the next
  ones keep the scrollbars of their first layout: their content may overflow without a scrollbar, or a scrollbar
  that they do not need takes space. The limit only matters for scroll containers nested many levels deep.
- **Nested exclusion boxes.** A containing block whose exclusion boxes (`wrap-flow`) moved during its layout is laid
  out again with their new exclusion areas, at most twice, and this layout lays out the containing blocks nested in it
  again. Once the nested containing blocks were laid out again 10,000 times in a layout because their exclusion areas
  changed, the next ones keep their first layout: their content wraps around the exclusion areas of their previous
  layout. The limit only matters for containing blocks of exclusion boxes nested many levels deep.
- **Nested position options.** An anchor-positioned box tries at most 64 position options (its base styles and the
  first 63 entries of `position-try-fallbacks` that apply), and each option it tries lays out its subtree again, with
  the anchor-positioned boxes nested in it, which try their own options. Once the nested boxes with position options
  were laid out 10,000 times in a layout, the next ones keep their current option (the last successful one, or their
  base styles) even when it overflows. The limit only matters for boxes with position options nested in each other.
- **Grid lanes track sizing.** To size the tracks of a grid lanes container, each item with an automatic position is
  placed at every track it could start at. These positions, each counted as many times as the item spans tracks (and,
  for a nested subgrid, as many times as the items it contains at any depth), are limited to 262,144 per container.
  Beyond the limit, each item is placed at a single position, the next one in turn, as when the items are spread over
  the tracks. The limit only matters for containers with thousands of tracks and items.
- **Grid lanes dense packing.** With dense packing (`grid-lanes-pack: dense`), each item is placed in the highest space
  left open by the previous items in which it fits. The search of these spaces tests the tracks of each position the
  item could start at, and the spaces of these tracks: this work is limited to 16,777,216 tracks and spaces per
  placement of the items of a container. Beyond the limit, the next items are placed as without dense packing. The
  limit only matters for containers with thousands of tracks and spanning items.
- **Repeated content in pages and columns.** A monolithic box or a line taller than a page is copied in each next page it
  continues in, and the header and the footer of a table are copied in each page or column where the table continues. The
  copies of a fragmentation context (the pages of a document, the columns of a multi-column container) are limited to
  1,000,000 fragments (boxes, lines and texts) in all. Beyond the limit, the monolithic content does not continue in the next
  pages, and the header and the footer are not repeated there. The limit only matters for content with thousands of boxes
  repeated on hundreds of pages.
- **Grid and multi-column gap decorations.** Each gap between the rows of a grid crosses each gap between its columns,
  so the size of the geometry of the gap decorations (`column-rule`, `row-rule`, `rule`) grows with the number of cells
  of the grid. The gap decorations of a grid container with more than 1,000,000 cells (not counting the collapsed
  tracks) are not painted. The same limit applies to a multi-column container, whose cells are its columns (those of
  its widest row) times its rows of columns and column spanners. The limit only matters for grids with thousands of
  rows and columns, and for multi-column containers with thousands of overflow columns and spanners.
- **Scroll snapping with many snap areas.** A snap area larger than the snapport can be snapped to the positions where it
  covers the snapport between the other snap areas, and a relative scroll does not pass over a snap area that it would
  skip. Both compare each snap area with all the others: in a scroll container with more than 1,024 snap areas, the
  scrolls snap to the aligned positions of the snap areas only. The limit only matters for scroll containers with
  thousands of snap areas.
- **View transition snapshots.** With a rendering backend, the image of each element captured by a view transition (the
  old state) is rasterized in a bitmap of at most 4,096 device pixels per side. The bitmaps of a transition are limited
  to 67,108,864 device pixels in all (four bitmaps of the largest size): beyond, the images of the next elements are not
  rasterized, and their content is painted again from their display list, as without a backend. The limit only
  matters for transitions of many large elements.
- **Overlapping text track cues.** The boxes of a cue are moved until they do not overlap the boxes of the cues already
  displayed over the video, line by line or to the closest free position. This search compares the boxes of the cues
  with each other: it is limited to 20,000,000 comparisons and steps per layout of the cues of a video. Beyond the
  limit, the boxes of the next cues stay at the position given by their settings, and may overlap the other cues. The
  limit only matters for videos with hundreds of cues displayed at the same time.
- **Layout.** The layout engine is internal: it runs when a web API reads the geometry, and its results are read through
  the web APIs only (CSSOM View, the computed styles, the observers; see [Layout and geometry](05-LoadingPages/05-LayoutAndGeometry.md)).
  It does not implement:
  - the layout of the content at the top of a page whose inline size differs from the previous page when it cannot be laid
    out again in that inline size (a line box or a monolithic box sliced by the break that is not laid out the same way, a
    multi-column container with anchored absolutely positioned boxes, with an absolutely positioned box at its static
    position broken by the end of the previous page, or with a multi-column container broken in its columns, a grid whose
    number of columns depends on its width and whose items are not placed in their order, a table row, a flex line or a
    grid row whose items cannot continue side by side): the rest of it keeps the layout of the previous page, and the
    content after it is laid out in the new inline size (the whole page keeps the inline size of the previous page when
    that content does not end on the page, or when other content continues beside its end);
  - the spelling changes at a hyphenation break that need a dictionary (the triple consonants of the Swedish and Norwegian
    compound words);
  - the hyphenation dictionaries under copyleft licenses (cs, hu, hy, lv);
  - the scrolling of a `::scroll-marker-group` that is a scroll container;
  - the values of `shape-inside` of CSS Shapes 2 (`display`, `outside-shape`, an image, a shape box): only the shapes of
    SVG 2 (basic shapes and references to SVG shape elements) wrap the SVG texts;
  - in the shaping of the complex scripts, the Myanmar Zawgyi encoding and the Arabic fallback shaping of the
    Windows-1256 fonts.
- **SVG `use` elements.** The `use` elements have no shadow tree of element instances: the referenced content is rendered
  and hit tested in place, and the events of its instances are dispatched to the `use` element. A click of the user on
  the instance of a hyperlink (an `a` element of the referenced content) follows the referenced hyperlink, whose source
  element is the `use` element; the `ShadowAnimation` interface and the `:hover` of the instances are not supported.
- **Painting.** The core library paints the documents into a display list; a [rendering backend](07-Rendering/01-Overview.md)
  produces the pixels. Without a backend, nothing is painted, the images are not decoded and `canvas.getContext("2d")`
  returns `null`. The Imaging backend draws the color glyphs (`COLR` versions 0 and 1, `SVG `, `sbix` and `CBDT`) with
  their colors, the canvas layers (`beginLayer()`) and the `CanvasFilter` objects.

  Float16 canvas storage and transfers are supported, but gradients and intermediate effects use normalized 16-bit colors
  (see [Canvas](07-Rendering/05-Canvas.md)). As in Blink, the painted boxes and the baselines are snapped to the device
  pixels and the font metrics are rounded to whole pixels; the layout keeps its fractional geometry.

## Images and media

- **Images are decoded by the rendering backend.** Without a backend, only the natural dimensions of the images are read
  from their header: `decode()` resolves once the image is available, and `createImageBitmap()` rejects the images and the
  blobs. The Imaging backend decodes PNG (including animated PNG), JPEG (including CMYK), GIF, WebP, AVIF, JPEG XL, BMP and
  ICO images, with their EXIF orientation and resolution and their color profile (for a PNG image without color profile, the
  one that its `gAMA` and `cHRM` chunks describe). A truncated JPEG XL image shows its complete sections. The pages are sRGB: the colors of an
  image outside of the gamut of sRGB are clipped, and only the Display P3 and half-float canvases keep them (the images
  whose color profile has lookup tables and the `cICP` descriptions other than Display P3 are clipped to sRGB there too).
- **Audio and video are decoded by a backend.** The media elements run on a media backend
  ([BrowsingContextOptions.MediaBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaBackend)); without it, they have no media.
  [MetadataMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend) reads the duration, the
  dimensions and the tracks of the files and plays them, but a video paints only its poster frame and the audio is
  silent. [DecodingMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.DecodingMediaBackend) decodes them with the
  codecs of a codec backend (see [Audio and video](05-LoadingPages/12-AudioAndVideo.md)). The Media Source Extensions
  parse the segments with the backend but do not decode the frames. The media controls are not implemented, and
  Encrypted Media Extensions only implement the Clear Key key system, for the media data of the Media Source Extensions.
- **The library has no audio or video codec of its own.** WebCodecs (`AudioDecoder`, `VideoDecoder`, `AudioEncoder`,
  `VideoEncoder`), `MediaRecorder` and the `decodeAudioData()` of the formats other than WAVE and FLAC use the codecs of a
  backend that your application provides
  ([BrowsingContextOptions.MediaCodecs](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaCodecs), see
  [Audio and video codecs](05-LoadingPages/10-AudioAndVideoCodecs.md)); without it, `configure()` fails with a
  `NotSupportedError`. `Meziantou.Framework.WebPlatform.SystemCodecs` decodes with the codecs of the operating system
  (see [Operating system codecs](05-LoadingPages/14-OperatingSystemCodecs.md)), and has no encoder. `MediaRecorder`
  records WebM streams of VP8 and Opus only.

## Network and security

- **Nothing is fetched** without a [document loader](05-LoadingPages/02-NetworkRequests.md), and no script runs without a
  [script engine](06-Scripting/01-Overview.md): the scripts are not fetched and the event handler attributes have no
  effect. A document parsed with [HtmlDocumentParser](cref:Meziantou.Framework.WebPlatform.HtmlDocumentParser) has no browsing context: no window, no computed style and no
  event loop, so the mutation observer callbacks are not invoked.
- **Storage Access API.** The third-party cookies are not blocked unless you
  [block them](05-LoadingPages/03-CookiesAndStorage.md#third-party-cookies-and-storage-access), and the Storage Access
  API only gives access to the cookies: `requestStorageAccess(types)` and its `StorageAccessHandle` (the unpartitioned
  local storage, IndexedDB, caches... of a third-party frame) are not supported.
- **Reporting API.** The `deprecation` and `intervention` reports are only generated for the features listed in
  [Network requests](05-LoadingPages/02-NetworkRequests.md#responses) (the synchronous `XMLHttpRequest` requests of a
  window, `preventDefault()` in the listeners that are passive by default), and there is no Crash Reporting API.
- **Web Cryptography.** The Ed25519 and Ed448 algorithms are implemented by the library (the base class library does not
  provide them): their signing is not constant-time (the arithmetic of the scalars uses `BigInteger`), so its duration
  can leak information about the private key to a script that measures it.
- **Signature-based Subresource Integrity** does not support the `signature` attribute of the inline scripts of
  earlier drafts, nor the `'ed25519-…'` sources of Content Security Policy.
- **Compression dictionaries**: the `dcb` streams whose dictionary and data exceed the window of the stream are not
  decoded, and the requests of `<link rel="compression-dictionary">` have the empty destination (not
  `compression-dictionary`).

## Scripting

- The bytes of a shared `WebAssembly.Memory` are allocated for its maximum size, up to 2 GiB minus one page: a shared
  memory cannot grow beyond. A `memory.atomic.wait32` instruction is not interrupted by the limits of the script engine.
- JavaScript Promise Integration (`WebAssembly.Suspending`, `WebAssembly.promising()`) is not supported.
- The time spent on the styles and the layout is not measured: the long animation frames report a `styleDuration`, a
  `layoutDuration` and forced style and layout durations of 0, and no `presentationTime`.
- The scripts run in your process: read [Running untrusted pages](06-Scripting/04-RunningUntrustedPages.md) before you
  load pages you do not control.

## Running in a browser (WebAssembly)

The library can run in a browser application (Blazor WebAssembly...) to parse, query, modify, sanitize and serialize
documents. The members that need what a browser application does not have are marked with
`[UnsupportedOSPlatform("browser")]`, so the platform compatibility analyzer (CA1416) reports their use:

- The HTTP loader ([DocumentLoader.Create](cref:Meziantou.Framework.WebPlatform.Dom.DocumentLoader.Create)):
  it configures a `SocketsHttpHandler`. A loader of your own can return the resources.
- The scripts (the constructor of [ScriptEngine](cref:Meziantou.Framework.WebPlatform.Scripting.ScriptEngine)): the
  workers need threads, and Web Cryptography and Web Authentication use the native cryptography of the platform.

The other features degrade: the responses compressed with a dictionary (`dcb`) are network errors, and the layout of a
tree nested too deep for the stack of the thread throws an `InsufficientExecutionStackException` instead of continuing on a new thread.

## Experimental APIs

The members that implement proposals that no specification defines yet (such as [ContainerQueryList.OnChange](cref:Meziantou.Framework.WebPlatform.Css.Om.ContainerQueryList.OnChange)) have the
`[Experimental]` attribute: using them reports an error with a diagnostic per feature (`WEBPLATEXP0003`...), which you
suppress to use them (`<NoWarn>$(NoWarn);WEBPLATEXP0005</NoWarn>`). They may change or be removed when the proposal
changes.
