# Meziantou.Framework.Imaging

A fully managed image library: PNG/APNG, GIF, JPEG, WebP, QOI, BMP, TGA, Netpbm, TIFF, ICO/CUR, ANI, AVIF (with its
own AV1 decoder and encoder), HEIC (with its own HEVC decoder and encoder), JPEG XL (lossless and lossy,
progressive), JPEG 2000, JPEG XR, OpenEXR, Radiance HDR, DPX and Kodak Cineon decoding and encoding, PSD decoding (the
composite image) and encoding (flat documents), DNG decoding and encoding (linear raw data), DDS and KTX 2.0 decoding
and encoding (BC1 to BC7, ETC2, EAC, ASTC), lossless JPEG recompression
(`JpegXlTranscoder`), animation-aware processing,
vector drawing, font files (TrueType, OpenType, WOFF, WOFF2, PostScript Type 1), ICC color conversion, and bounded-memory streaming
readers and writers.

These instructions complete the repository-level `AGENTS.md`. The user guide is [readme.md](readme.md): it states what
the library guarantees to its callers (support matrix, limitations, defaults). The pages of the documentation site,
[docs/Imaging](../../docs/Imaging) (rules in [docs/AGENTS.md](../../docs/AGENTS.md)), explain how to use it. Keep the
code, the XML documentation, `readme.md` and the documentation pages consistent in the same change; a change of the
rendering also changes the images of the pages (`DocumentationImageTests`).

## Hard constraints

- Target frameworks are exactly `net10.0;net11.0` for the library and every test, sample and benchmark project. Do not
  add older targets or compatibility shims.
- Fully managed, no native dependency, and two package dependencies of this repository: `Meziantou.Framework.Unicode`,
  the Unicode algorithms text layout needs (properties, normalization, scripts, segmentation, bidi), which is itself
  fully managed and independent of ICU, and `Meziantou.Framework.Fonts`, the font reader and the shaper (see its
  [AGENTS.md](../Meziantou.Framework.Fonts/AGENTS.md)), whose public API the library uses with an exact version.
  Nothing else (`ApiSurfaceTests`). The library is trimmable and NativeAOT-compatible
  (`IsTrimmable`, `IsAotCompatible`): no reflection-based code.
- Write implementations from the format specifications first. The specification stays the reference: where a library
  and the specification disagree, follow the specification (or document the divergence and why).
- The source of another library (image, codec, font, color management, rasterizer, ...) may be read, and its code
  ported, only when its license is compatible with the MIT license of this repository: a permissive license such as
  MIT, BSD-2-Clause, BSD-3-Clause, Apache-2.0, ISC, Zlib, the libpng or IJG licenses, BSL-1.0, CC0-1.0, Unlicense, or
  public domain. Check the license of the exact version you read (the `LICENSE` file of that tag or commit, and the
  header of the file: some projects mix licenses), not the project's reputation.
  - Never read the source of code under a copyleft license (GPL, LGPL, AGPL, MPL, EPL, CDDL, ...), a non-commercial
    or "research only" license, a proprietary license, or no license at all (for example a GitHub repository without
    a `LICENSE` file).
    Those libraries are test oracles only: their output is compared with ours, their source is never read to write
    ours. When the license is unclear, ask the user before reading.
  - Port, do not paste: the result follows the rules of this library (managed, no native dependency, bounded memory,
    untrusted input, the style of the repository), which win where they differ from the original.
  - Every port or adaptation (code, tables, constants, heuristics, tuned settings) is listed in `THIRD-PARTY-NOTICES.md`
    in the same change: project, source URL, license URL, the version or commit read, what was taken and into which
    files, and the copyright notice and license text (and, for Apache-2.0, the content of the project's `NOTICE` file).
    Add a comment naming the original file at the top of the ported code.
  - Reading a compatible source to understand an ambiguous part of a specification, without porting anything, needs no
    notice; cite the clause of the specification in the code as usual.
  The OpenEXR compressions (`Internals/Codecs/Exr/ExrCompression.md`, a prose description of OpenEXR 3.5.2,
  BSD-3-Clause) and the settings of the lossy JPEG XL encoder taken from jixel (BSD-3-Clause, see "Lossy JPEG XL
  quality tools") were written under the earlier, stricter rule; both may now be extended from the source directly.
- The extension points are `CustomImageCodec`/`CustomImageEncoder` (formats registered in `ImageConfiguration.Codecs`),
  `IPixelRowOperation<TPixel>`/`IPixelNeighborhoodOperation<TPixel>` (custom filters), `IImageProcessor<TPixel>` (custom
  processors that replace every frame through the geometry transaction; the built-in seam carving and inpainting use
  the same transaction with their own `IGeometryFiller`, which converts only the pixels they compute: the others are copied,
  not converted, and no working copy of a frame is needed),
  `Image.WrapMemory` (caller-owned
  pixel memory), `ImageBufferPool` (the retention of the pool), `ImageBufferAllocator` (`ImageConfiguration.BufferAllocator`,
  the arrays of the scopes of a configuration, see Memory) and `ICustomPixel<TSelf>` (a pixel type of the caller that
  converts rows from and to a built-in storage format: import, copy and row editing only). The pixel formats stay a
  closed set that every kernel, converter and codec switches over: a custom pixel type never reaches them, and
  `Image<TPixel>` takes the built-in types only. Implementation types are
  `internal` and live under `Internals/`.
- Public namespaces: `Meziantou.Framework.Imaging`, `.Metadata`, `.Formats` (encoder settings), `.Drawing` (brushes,
  pens, paths, the canvas) and `.Typography` (fonts). The base types of the model (`Image`, `ImageFrame`, `ImageFrameCollection`, `ImageEncoder`,
  `AutoCropAnalysis`, `Brush`, `GradientBrush`) cannot be derived outside the library; `CustomImageEncoder` is the one
  public subclass of `ImageEncoder` with a protected constructor.
- Every public member has XML documentation (`DisableDocumentationWarnings` is `false`).
- `Meziantou.Framework.FullPath` is used by the tests, benchmarks and tools, never by the library.

## Behavior rules

- **Never lose information silently.** Losing alpha, precision, animation, a poster, metadata or a color profile needs an
  explicit setting; otherwise throw `UnsupportedImageFeatureException`. Color profiles are preserved and labeled, never
  applied implicitly: only `ConvertColorProfile`, `IccColorTransform` and a load with `CmykConversionOptions` convert
  colors, and the pixels and their profile always change together. A CICP color description is a label too: only
  `ConvertColorProfile` converts from it, and high dynamic range samples only with explicit `ToneMapping` options.
- **An image holds full displayed frames**, not encoded deltas; decoders composite, encoders write what they are given.
  Timing is exact (`FrameDuration` is a rational number); a duration or play count the output format cannot represent is
  an error unless a rounding policy is set.
- **Errors are distinct and never a clean end of input:**

  | Situation | Exception |
  | --- | --- |
  | Signature not recognized | `UnknownImageFormatException` |
  | Recognized format, malformed, inconsistent or truncated data | `InvalidImageContentException` |
  | Valid but unsupported feature, or an operation that would lose information | `UnsupportedImageFeatureException` |
  | Configured limit exceeded | `ImageResourceLimitException` |
  | Unsupported `TPixel` | `NotSupportedException`, before any I/O or allocation |
  | Invalid argument / invalid state / use after dispose | `ArgumentException` family / `InvalidOperationException` / `ObjectDisposedException` |
  | I/O failure, cancellation | `IOException` and `OperationCanceledException`, propagated unchanged |

- **Lenient decoding is opt-in and listed.** `ImageConfiguration.DecodingStrictness` defaults to `Strict`, and the
  structure parsers and decoders read it through `ImageCodecContext.IsLenient`. A repair is accepted only when the
  reference decoders of the format (and the browsers, for web formats) agree on its result, measured on a fixture, never
  assumed. It is deterministic, keeps every resource limit and its accounting unchanged, and never invents pixels: a
  deviation whose repair would guess samples stays an `InvalidImageContentException` in both modes. Each repair has a
  row in the "Lenient decoding" table of `readme.md` and a note on the page of its format, and a test that loads the
  fixture in both modes (strict rejects it, lenient gives the reference result). Identify, eager loads, readers and
  collections share the parsers, so they accept the same files.
  Measured 2026-12 on malformed PNG and GIF files with libpng 1.6, FFmpeg 9.1, ImageMagick 7.1, Apple ImageIO, Chromium
  and Firefox, and rejected in both modes because they do not agree: a PNG file without `IEND` (libpng and ImageMagick
  fail; `ReadFrameRefinementInto` shows the image), a wrong CRC of `tRNS` or `eXIf` (FFmpeg applies them), of `iCCP` or
  `cICP` (ImageIO applies them) or of the animation chunks, an oversized zlib datastream that is truncated (libpng) or
  corrupted (FFmpeg), and a GIF literal code above 255 (Firefox and FFmpeg keep its low byte, the others reject the
  image).
- **Validate before doing anything.** Argument and pixel-type validation happens before any I/O or allocation; keep the
  existing validation order when changing a member.
- **Resource limits** (`ImageResourceLimits`) are enforced incrementally, before allocating or consuming. They are
  inclusive and always positive (no zero-as-unlimited). A limit failure is never turned into a truncation error or a
  success. Test each limit at the boundary and one over.
- **Repeated work is budgeted.** The limits bound the pixels and the bytes, not how often a few bytes ask to process
  them again (scans, transforms, layers, a tile listed many times). `InputResourceTracker.Work` (`WorkBudget`) is the
  shared bound of the decoders: about 1 ns of one core per unit, 2^28 units per input, 256 more per pixel charged to the
  tracker, plus what a codec adds for its encoded bytes. In order of preference: process a repeated item once, use an
  algorithm of the right complexity, then charge what is left, before doing it and in aggregate (per scan, per channel),
  never the ordinary decoding of the samples. Charge counts read from the file, never a time or a number of workers, so
  that an input is accepted or rejected everywhere alike, and measure the margin on the fixtures. An embedded
  datastream and the workers share the budget of their input: a new `InputResourceTracker(limits)` for a part of an input
  would give it a new one. It throws with `ImageResourceLimitKind.Unknown`: a public limit was not needed. Check the
  cancellation token in every loop whose length comes from the file.
- **Atomicity.** Geometry-changing operations (crop, auto-crop, resize, rotate, skew, transform, auto-orient) are transactional across all frames and
  the poster. Pixel-only edits (flip, grayscale, convolve, draw) may be partially applied on failure but leave the image
  valid and disposable. A failed operation releases every resource it acquired.
- **Ownership.** Images are owned and disposed by their creator. Frames are borrowed views: they are not disposable and
  throw `ObjectDisposedException` once removed, replaced or disposed with their image. Eager loads never retain or close
  the caller's stream.
- **Thread safety.** Immutable types and static methods are thread-safe. An image, a reader or a writer supports one
  operation at a time.

## Compact pixel formats

`La16`/`La32` (gray with alpha), `Rgb48` (16-bit RGB) and `A8` (alpha mask, read as black) came after most kernels.

- Never write a `switch` over `PixelFormat` or a `typeof(TPixel)` chain whose `default` branch silently means one
  format: list the formats, and throw for the others. `PixelFormats.GetBitsPerComponent(format) == 16` includes `La32`
  and `Rgb48`; `PixelFormats.HasAlpha` includes `A8`; `PixelFormats.HasColor` is false for `A8` only.
- `PixelConverter.ConvertVector` skips them (scalar reference only); `Read`/`Write` are the reference for them too.
- Decoders produce their rows in `PixelFormatWidening.GetWidenedFormat` of the default format (RGBA), and the frame
  sink converts them: keep the decoder layouts unchanged when a default changes.
- Encoders: `ImageEncoder.StoresPixelFormat` says which of them a codec receives as they are (PNG, TIFF, `Rgb48` for Netpbm); the writers
  widen the others losslessly (`ImageWriterCore`, `ImageCollectionWriterCore`).
- Processing: `Rgb48` has kernels of its own. The filtering kernels and the `Pixelate`/`OilPaint`/`Flatten` effects run
  `La16`, `La32` and `A8` through `ProcessingBridge` (an `Rgba32`/`Rgba64` copy of the frame, `Image.KernelPixelFormat`
  for the plans and scratch sizes; `Flatten` rejects `A8`, which cannot hold the flattened colors), and so do the
  morphological filters (`MorphologyFilter`; `TopHat` and `BlackHat` reject `A8`, whose alpha they keep), and the
  kernels of `WorkingFrameCopy` (bilateral, guided, radial blur; the guided filter of a gray format guides by the gray
  level, `GuidedFilterer`'s `grayGuide`, so that `La16` gives the result of `Gray8`). The tone
  curves and lookup tables (`ColorLookup`) read every integer format natively through `ToneSamples`, and drawing
  composites them through `DrawingKernels.CompositeBridged`, their paints holding the gray level in the three colors. A
  new per-frame operation must handle them natively, go through the bridge, or reject them before any allocation.

## Interoperability pixel formats

`Argb32`, `Abgr32` (byte orders of other APIs), `Bgr565` and `Rgba1010102` (packed components of 5/6/5 and 10/10/10/2
bits) exist to exchange buffers with GPU and display APIs. The library has no kernel for them: everything works on their
working format, `ProcessingBridge.GetKernelFormat` (`Rgba32` for the two byte orders, `Rgb24` for `Bgr565`, `Rgba64`
for `Rgba1010102`), and stores the result back with the conversion rules.

- Conversions: the packed formats are read as 16-bit samples, each component the nearest 16-bit value of its fraction
  (`PixelConverter.Expand`), and written to the nearest component (`PixelConverter.Reduce`), from the samples of the
  source precision; `PixelConverter.Is16Bit` includes them, `IsPacked` tells them. A packed component goes back to
  itself through 16 bits (and through 8 bits for 5 and 6 bits), and their conversions to and from the floating-point
  formats use the fraction of each component (`ReadPackedComponents`), not its 16-bit expansion.
- `PixelFormats.GetBitsPerComponent` gives the largest component (6, 10): never use it to mean "byte" or "`ushort`"
  samples for a raw format; use the kernel format (`Image.KernelPixelFormat`) or the pixel type.
- Every lease-based kernel (filters, effects, grayscale, ICC conversion) bridges them in `ImageFrame<TPixel>`;
  `DrawingKernels.IsBridgedToColorFormat` covers the paints (`ConvertColor`, `ConvertColors`, `ReadDrawingColors`),
  `Composite` and the color matrix: the paints are those of the working format, never rounded to the components first,
  so a composite rounds once, when it is stored. An interoperability image drawn on another one is read like any source
  (`ReadRgba64`: a packed component as its nearest 16-bit sample). Tone
  operations read them natively at the precision of the working format (`ToneSamples`), auto-crop and `ReplaceColor`
  through `PixelConverter.Read`. Layers, projections and canvas pattern tiles of `Argb32`, `Abgr32` and `Bgr565` frames
  are 8-bit (`DrawingKernels.HasNarrowWorkingImages`).
- Encoders never receive them: `PixelFormatWidening` widens them losslessly for every encoder (`StoresPixelFormat`
  lists the formats an encoder stores; do not write it as "every format but ..."). `PdfImage.FromImage` widens them too.

## Floating-point pixels

`RgbaFloat` and `RgbaHalf` are built-in formats like the others (not a custom pixel type): linear light, 1 is the
reference white, values outside [0, 1] are meaningful (highlights, negative out-of-gamut colors), alpha is a coverage.

- `PixelFormats.GetBitsPerComponent` is 16 for `RgbaHalf` too: never use `== 16` (or 8 bytes per pixel) to mean
  "`ushort` samples"; test `PixelFormats.IsFloatingPoint` or the pixel type.
- Conversions are in `PixelConverter.Float.cs`, in double precision on fractions of one. The default policy
  (`FloatSampleConversion.Strict`, `floats: null`) rejects every sample that is not a number or that the destination
  cannot store: internal code that reads floating-point pixels as `Rgba64` (`ReadRgba64`, `ReadDrawingColors`, filters)
  therefore throws on HDR samples instead of clipping them. Keep it so: a path that cannot carry values outside [0, 1]
  rejects them. Integer to `RgbaFloat` and back must stay exact for every sample. Without tone mapping, the blocks of
  pixels that every policy keeps as they are (samples in [0, 1] to `Rgba32` or `Rgba64`, finite floats that round to
  finite halves to `RgbaHalf`) are validated and converted in vectors with the same results; `ConvertRowScalar` stays
  scalar and is their reference.
- Conversions validate every frame and the poster before allocating (`Image.PrepareConversion`), which also gives the
  tone mapping its peak (`PixelConversionPlan.RequiresPeak`, the largest finite color of all the frames).
- Codecs only see floating-point pixels when their encoder says it stores them (`ImageEncoder.StoresFloatingPointSamples`:
  OpenEXR, Radiance HDR, PSD, DNG and JPEG XR always, TIFF with `TiffPixelLayout.Auto` and no JPEG compression, DPX, DDS and
  KTX 2.0 according to their settings): otherwise `ImageWriterCore` rejects them at
  creation unless `ImageEncoder.FloatingPointConversion` is set, and reduces each frame to an `Rgba64` copy charged to the
  writer (`EncodedPixelFormat`); `ImageCollectionWriterCore` does the same for collection entries, owned or loaded. TIFF floating-point pages are linear light unless an ICC profile describes
  them: `MetadataWritePlan` gives them the linear label (`FormatCapabilities.TiffFloatingPoint`) and rejects sRGB-labeled
  floats without profile, which would be relabeled.
- `MetadataWritePlan` decides on one description of the samples: the ICC profile that is written, else the CICP description,
  whose unspecified code points (2) are completed by BT.709 and by the transfer function label, else the label. The label
  `Linear` is linear sRGB: only BT.709 (or unspecified) primaries make a linear CICP description equivalent to it, and a
  plan that stores a description does not declare the label too (`TransferFunction` is then `Srgb`). The fuzz target
  `imaging-color-label` checks that a strict plan keeps the color space, for every format.
- `GrayFloat`, `GrayHalf`, `LaFloat` and `LaHalf` are the floating-point gray formats (`PixelConverter.IsFloatGray`).
  Their conversions are in `PixelConverter.Float.cs` too: a color becomes its luma in double precision without
  clipping, but a gray color keeps its level (`PixelConverter.GetGrayLevel`), and an integer gray sample is the same
  fraction as in the color format of the precision, so that gray goes back and forth exactly. They widen to `RgbaFloat`
  or `RgbaHalf` (`PixelFormatWidening`, which is also the layout their decoders write: keep the decoder rows RGBA), the
  processing kernels run them through `ProcessingBridge` in that format, the tone operations (`ToneSamples`,
  `ColorLookup.ApplyFloatGray`) read them natively, and drawing composites them in `FloatDrawingKernels` (the gray
  level of the result; the colors over black for `GrayFloat` and `GrayHalf`, which have no alpha). The encoders that do
  not store floats reduce them to `Gray16` or `La32` (`PixelFormatWidening.GetReducedFloatingPointFormat`).
  `OpenExrEncoder` and `DpxEncoder` store them (`StoresPixelFormat`); TIFF gets the widened format and writes one or two
  samples when the pixels are gray. DDS loads its single-channel floating-point textures (R16_FLOAT, R32_FLOAT, signed
  BC4) as `GrayHalf` or `GrayFloat`; its corpus is generated on Windows, so the expected formats of those fixtures were
  changed in `DdsCorpus` and in the manifest together (the references stay `rgbaf32le`).
- Drawing (`FloatDrawingKernels`): paints keep 16-bit samples (`DrawingKernels.GetPaintMax`), are composited in double
  precision over the stored values without clipping the colors, and color matrices are applied in place. Layers,
  patterns, groups and filter surfaces stay `Rgba64`, so what goes through them must be in [0, 1].

## Memory

- Every library-controlled buffer (pixels, decoder and compositor state, input buffers, scratch, encoder state) is rented
  from the `IBufferPool` of its `AllocationScope` and charged at its actual rented capacity to it, which is bounded by
  `MaxLiveAllocationBytes`. Never allocate a large buffer outside a scope; charge before renting. The pool is `SlabPool`
  (`SlabPool.Shared`), or `AllocatorBufferPool` when the configuration has an `ImageBufferAllocator`
  (`AllocationScope.Create` takes `ImageConfiguration.BufferPool`): the capacity it charges is the
  `GetBufferLength` the allocator declares, and an array of another length is returned to it and rejected, so that the
  charged bytes stay the bytes in use. Every scope of an operation must come from `AllocationScope.Create` with the
  configuration of the image, or the allocator of the caller is bypassed.
- Pixel storage is made of row-aligned slabs: rows are contiguous, the whole image is not. All size arithmetic is checked
  (`CheckedSizes`). Newly visible pixels are cleared; padding and scratch data are never exposed.
- Pixel access goes through exclusive scoped leases (`ProcessPixelRows`, `ProcessPixelBytes`, `CopyPixel*To`). Cross-image
  operations acquire leases in a stable order (`PixelLeaseSet`) and handle aliasing. Leases are released in `finally`.
- Geometry changes go through `PixelStorageTransaction`: replacements are budgeted while the originals are live and are
  only swapped on commit.
- Sequential readers and writers keep live storage independent of the frame count.
- A wrapped frame (`Image.WrapMemory`) has an external `PixelStorage` (`IsExternal`): one slab of caller memory at a
  caller stride, not charged and not cleared, whose release calls the caller's callback. Pixel-only operations write it
  in place; `ReplaceGeometry` replaces it with pooled storage and releases it. Code that reaches rows goes through
  `GetRowSpanCore`, never through the slab arrays, so that external storage keeps working.
- `SlabPool` retention is bounded per size class and in total bytes (`SlabPool.MaxRetainedBytes`, which
  `ImageBufferPool.MaxRetainedBytes` sets on the shared pool at run time; lowering it releases buffers). When the total bound is reached, a returned buffer
  releases the buffers of the size classes that were not used recently (`SlabPoolOptions.StaleAfterOperations`), so that
  a change of image sizes or codecs does not leave the pool full of buffers nobody rents; the size classes in use are
  never released for one another.

## Codec infrastructure

All entry points (`Identify`, `Load`, readers; span, stream and path; sync and async) share one pipeline in
`Internals/IO` and `Internals/Codecs`:

- Identifiers and decoders are synchronous push-model parsers (`ImageParser<TResult>`): they consume what they can and
  return `Complete`, `NeedMoreData(n)`, or `NeedMoreDataOrEnd(n)` when the end of the input satisfies the request too. The
  driver (`ImageInputPump`) performs the I/O, so the same parser serves the sync and async APIs and CPU work never runs in
  `Task.Run`. Parsers check cancellation between rows and frames.
- Streams are read forward only and never rewound, and no byte past `MaxEncodedBytes` reaches a parser.
  `MaxEncodedBytes` equal to the input length is always enough, and spans and streams fail identically at the same
  boundary, with the same `Requested`.
- A span knows where it ends; a stream only says so when it is read past its end. A parser that needs the end of the
  input (a trailer located from the last bytes, an optional terminator, a container buffered whole) must ask with
  `NeedMoreDataOrEnd`, never with `NeedMoreData`: at the limit, the driver then reads one discarded byte
  (`ImageInputBuffer.ProbeEndOfInput`) to tell an input that ends there from a longer one. It is the only read past the
  limit; do not add another.
- Each format has a structure parser (container rules, written once and walked as header, full scan or decode), a pixel
  decoder that observes it, and an encoder codec. Decoders hand rows to a `DecodedFrameSink` in a lossless source layout;
  the sink converts to the requested pixel format and charges frames before allocating them.
- Custom codecs (`CustomImageCodec`) go through `CustomImageCodecAdapter`, a random-access codec that buffers the whole
  input and calls the public codec once; `ImageCodecRegistry.For(configuration)` puts them before the built-in codecs.
  Their format is `ImageFormat.Custom` and `ImageInfo.CustomFormatInfo` names them. Sequential readers reject them;
  `Image.Save`/`ImageFrame.Save` route `CustomImageEncoder` around `ImageWriterCore`, which rejects it
  (`ImageOutputCapabilities`). A switch over `ImageFormat` must keep handling `Custom` (or reject it explicitly).
- A new format always adds an `ImageFormat` member, its name in `ImageFormatNames`, an `ImageCodec` in
  `ImageCodecRegistry`, its switch in `ImageDecoderSwitches` and in `Meziantou.Framework.Imaging.targets`, a default pixel format in `DefaultPixelFormats`, and a row in the support matrix and a section in
  the format reference of `readme.md`. A format that is also written adds an encoder codec, a
  public `ImageEncoder` in `Formats/` that returns it (`ImageEncoder.Codec`) and its extensions in `ImageEncoder.FromPath`. A format that is only read (DDS,
  KTX 2.0) makes `ImageEncoder.FromPath` reject its extensions with a message that says so, and `ImageEncoder.Create` reject
  its `ImageFormat` member.
- **Trimming.** An application that uses a few formats must not keep the codecs of the others. Never add a table of the encoder
  codecs, nor refer to a decoder from shared code without `if (ImageDecoderSwitches.X)`: the trimmer only understands a condition that
  reads the switch directly. `DisabledImageCodec` takes the place of a disabled decoder in the registry, so that detection does not
  depend on the switches. `Meziantou.Framework.Imaging.AotTests` checks that the unused codecs are not in the native executable.
- **No `System.Xml` in the code that every load or save reaches.** The XML reader and the HTTP client it refers to add 4 MB to a native
  executable (`AotTests` checks that they are not there). `XmpPacketReconciler` reads the packets with `XmlScanner`, which accepts and rejects the
  same documents as `XmlReader`: the `imaging-xml-scanner` fuzz target compares the two, and the edits with the ones of the former implementation
  (`XmlReaderXmpPacketReconciler`, in the fuzz project). `GainMapMetadataReader` and `GainMapMetadataWriter` use it too, and the
  `imaging-gain-map-xmp` target compares them with their former implementation (`XmlDocumentGainMapMetadata`). Only text still uses `System.Xml`:
  the SVG glyphs, and the fontconfig files that list the installed fonts on Linux.
- **PNG effort 9** (`PngEncoder.Effort`; `PngOptimizedEncoderSession`, a session of its own): the search never goes through the
  default session, which compresses once. Candidates are compressed to a byte counter
  (`PngImageDataEncoder.StartSource` with `count: true`), in bands, and the winner is compressed again for real. Only the
  datastream of the optimal encoder is kept (`PngOptimalData`, at most 16 MB), because it is slow. Every still image keeps the layout of the pixel format among the candidates and the level of the default
  encoder among the trials, so it is never larger than the default output (the conformance suite asserts it for the
  corpus, animations included). `PngPixelLayout.Narrowest` goes through the same session for still images only (an
  animation keeps the default session): it skips every trial, takes the candidate with the smallest unfiltered data
  (`GetSmallestUnfiltered`), and compresses once with the filter strategy and the effort of the encoder. Its analysis does
  not record the opaque colors (no color key, no 2 MiB set), which lets `PngLayoutAnalysis` stop reading rows once nothing
  can change. Keep these findings:
  - **Rendered pages** (`PngEncoder.ScreenContent`, internal, set by the screenshots of `WebPlatform.Imaging`) go through the
    same session, for still images with 8-bit samples. Measured 2026-12 on 16 pages, Arm64 and x64: the files are 1 to 80%
    smaller than RGBA with the adaptive filter at the effort 1, for 1.03 to 1.27 times the time of the whole
    conversion. What decided the design:
    - The adaptive heuristic makes text larger (the same glyph gets other bytes on each row), but a repeated row must be
      written as zeros (`Up`): a copy of the row costs a match per 258 bytes. Gradients, shadows and photographs need the
      heuristic. `PngRowContent` tells them apart by the share of small differences (about 10% of the changed bytes for
      text, more than 90% for gradients).
    - RGB is not always smaller than RGBA: the deflater hashes 4 bytes, so it finds the pixels of text again in RGBA (an
      article is 5 to 10% larger in RGB), while cards and short pages are smaller in RGB. Nothing cheap predicts it, so a
      sample of at most 64 rows is compressed with both.
    - For text, the zlib level 4 instead of 3 saves 4% more and makes the conversion of a long article 1.35 times slower; for
      photographs, a level above 2 saves nothing.
  - **Photographs** (`PngImageDataEncoder.ChooseStrategy`, `PngOptimizedEncoderSession.GetContent`). Measured 2027-01 on 27
    photographs and 160 drawings, screenshots and synthetic images:
    - The short matches that zlib finds in noise cost more than literals. On noisy photographs, `HuffmanOnly` is 2 to 14%
      smaller than the level 6, 4 times faster, and the level 9 is larger than the level 6. On smooth ones (upscaled, or
      decoded from a lossy format with a lot of compression), it is up to 30% larger: a sample of an eighth of the image
      decides at the efforts 1 to 8. Few long bands miss the noisy parts: see the remarks of `SampleRatio` before changing it.
    - The entropy of each row chooses better filters than the sum of magnitudes (0.1 to 2% smaller, whatever the
      compression), but costs more than zlib at the fast levels: the time that `HuffmanOnly` saves pays for it.
    - Effort 9: the order of the filter strategies is the same at the level 4 as at the level 9 for photographs, and not
      for drawings (the best one at the level 9 can be 8% behind at the level 6), which keep a trial of each one.
      `Filtered` at the level 8 is as small as at the level 9 in half the time.
    - The level 4 ranks the filter strategies, `Filtered` at the level 7 (noisy) or the level 9 compares the best two when they
      are within 2%, and only the best one goes to the optimal encoder. Under 32 KB of data, the level 4 ranks badly: every
      strategy is compressed at the level 9, as for drawings.
  - **Optimal encoder.** The last compression uses the Deflate encoder of `Meziantou.Framework.Compression`, whose files are
    linked (`Internals\Shared`, another namespace, no dependency; 38 KB of IL). Its output must stay the same for the zip and 7z
    archives: what PNG needs is an option of `DeflateEncoderSettings`. Measured 2027-01 on 48 images, against zlib alone:
    photographs 4.2% smaller, drawings 5.5%, icons with alpha 8.2%, for 1.3 to 2 times the time.
    - `TryLiterals`: on noisy data, prices that start from the matches keep the matches that cost more than literals (a local
      minimum). The parse also starts from the prices of the literals, and the smaller estimate is kept: up to 5% on a noisy photograph.
    - No other zlib setting is tried when the optimal data is 1% smaller, except under 4 KB, where each byte counts and another level
      can be smaller. The smallest one is always written.
    - `DeflateMath.Log2` replaces `Math.Log2`, whose last bit depends on the platform: the files are the same on Arm64 and x64.
    - A depth of 128 instead of 400 takes 20% less time and makes drawings 0.9% larger.
    - The encoder is charged to the scope (`OptimalDeflateEncoder.GetMaxMemory`, 17 MB) and is skipped when it does not fit in the
      allocation limit: a file that could be written still can.
  - A lower zlib level is sometimes smaller than 9 (zlib-ng uses other match strategies): the last stage
    tries the levels 2, 6 and 9 for drawings, and the other strategies. The efforts 1 to 8 are the levels 2 to 9 (`PngZlib.GetLevel`).
  - zlib-ng computes Adler-32 with scalar code on Arm64 (about 1 cycle per byte, 10x the vectorized `Adler32`). The
    zlib datastreams of the PNG codec are raw deflate between a header and a trailer written and read by the library
    (`PngZlibStream`, `PngZlibInflater`); the encoder output stays byte-identical to a `ZLibStream` of the same strategy
    (`ZlibDatastreamIsTheOneOfZLibStream`, fuzz target `imaging-png-zlib`). The decoder inflates with the managed
    `DeflateInflater` (see "Performance work").
  - FFmpeg 9 misplaces the packed samples (1, 2 and 4 bits) of an APNG frame region that does not start at column 0, even
    on a byte boundary; full-canvas frames are fine. Animations therefore use 8-bit samples at least.
  - FFmpeg's conversion of 8-bit PNG output to `rgba64le` is not exact (errors of a few units): the interoperability
    tests ask FFmpeg for the native layout of the file (`PngEncoderInteropTests.GetNativeRawFormat`) and widen it
    themselves.
  - The harness reader decodes every color type and bit depth to 16-bit RGBA and composites APNG frames
    (`ReferencePng.Canonical.cs`), rejecting any OVER pixel whose result depends on the rounding of a decoder; verify
    the output of the effort 9 with `OptimizedPngOutputVerifier`, never with `ApngOutputVerifier` (full-canvas frames only).
- **Animation frame regions** (`OptimizeFrames` of `GifEncoder`, `PngEncoder` and `WebPEncoder`; `AnimationFrameDelta`,
  the encoder side of `AnimationCompositor`). One helper keeps the displayed frame (and the canvas it was drawn on, for
  `RestorePrevious` and for GIF), compares each frame with the canvases each disposal of the previous frame leaves, and
  chooses the smallest region; each format declares what it can write (`AnimationDeltaRules`). Opt-in: the default
  output of the three encoders keeps its full-canvas frames and its bytes. The effort 9 of `PngEncoder` has its own
  comparison (it compresses the candidates) and ignores the setting. Keep these findings:
  - The displayed frames, their number and their durations never change: an unchanged frame is a 1x1 region, never merged
    into the previous one. The first frame (and the APNG poster) covers the canvas.
  - OVER is only used where it is exact. WebP blending rounds translucent pixels in libwebp (`anim_dump`): only opaque
    changed pixels are blended, the others replace the canvas ("do not blend"). APNG also blends a translucent pixel on a
    fully transparent canvas pixel (`TranslucentOverTransparent`), as the PNG effort 9 does.
  - A GIF image cannot make a pixel transparent: the previous frame is written only once the next one is planned (from
    the canvases, which hold alpha-reduced pixels before color reduction), so that its region can grow to cover the
    pixels that become transparent (`EnlargePreviousRegion`). APNG keeps the compressed chunks of a frame in a private
    buffer and writes its `fcTL` when the next frame chose its disposal; WebP patches the disposal bit of the previous
    `ANMF` (a patch of the output, like the RIFF size: applied to a seekable destination, or to the whole output that the
    writer keeps in memory for a non-seekable stream).
  - Apple ImageIO restores a GIF frame to background with the opaque background color, not transparent pixels, when the
    image drawn next has no transparent entry: a frame that has transparent pixels always gets the transparent entry
    (`GifOutputVerifier` checks it), even when its region has none.
  - The regions of indexed APNG output have 8-bit indexes (FFmpeg misplaces packed pixels of a region, see above).
  - The independent checks: `GifOutputVerifier` (regions and disposals with `OptimizeFrames`), `OptimizedPngOutputVerifier`,
    `ReferenceWebP.ComposeDisplayedFrames` (lossless, rejects translucent blended pixels), and FFmpeg, libwebp and Apple
    ImageIO in the interop tests (`DeltaFrameAnimations` holds the shared scenarios).
- **Apple CgBI PNG** (`PngStructureParser.IsAppleCgbi`, `PngSampleFormat.ExpandCgbiBgra`). No specification describes
  it: Xcode's `pngcrush -iphone` writes it and Apple ImageIO (`sips`) is the reference. Its raw deflate datastream goes
  through the inflater of the other files (`PngZlibInflater`) without the zlib header and trailer, so that extra and
  missing bytes are found the same way. The colors are un-premultiplied to
  `round(c * 255 / a)`, which equals ImageIO for all 32,896 valid pairs (measured on sips-316). The test files are
  literals in `PngDecoderTests` (pngcrush output and the pixels sips decodes), not corpus fixtures. ImageIO is lenient
  where the library is not: it accepts a `CgBI` chunk after `IHDR` and clamps a color above its alpha.
- **Color reduction** (`PaletteQuantizer`, `PaletteRowMapper`, `FrameQuantization`): one quantizer serves `Quantize`,
  `PaletteBuilder`, GIF, indexed BMP and indexed PNG (`PngColorReduction`, which reduces each image into an 8-bit RGBA
  copy in `ImageWriterCore` so that the PNG sessions stay exact-only). Keep it so:
  - Every decision is integer arithmetic (the median-cut split criterion and the ordered-dither spacing are IEEE doubles):
    `QuantizeTests.Quantize_IsDeterministic` pins the output hashes, and CI runs them on every platform. A change of the
    algorithm re-pins them on purpose, never to make a platform pass.
  - Opaque keys keep their 24-bit form and the opaque path its exact arithmetic: a quantizer of opaque colors (GIF, BMP)
    must not pay for translucent colors (`translucent: false` keeps the 1.3 MiB state). Opaque and translucent colors are
    never in the same median-cut box or k-means cluster (except for a single requested color), and an opaque pixel only
    maps to an opaque entry.
  - The fast mapping (`Map`, the 5-bit cells) is only for opaque colors over the opaque entries; it must give exactly the
    result of `FindNearestScalar` (`VectorizedKernelTests`).
  - Quality is measured against pngquant 3.0.3 (`apk add pngquant` in an `alpine` container) with `ImageSimilarity`
    (SSIMULACRA 2, Butteraugli 3-norm, PSNR) on real photographs; the readme table (Processing, Color reduction) holds the
    figures, so measure again and update it when the palette or the dithering changes.
- **HEIF container** (`Internals/Codecs/Heif`), shared by AVIF and HEIC: there is one implementation of the container
  rules. The walker (`HeifStructureParser`) resolves the image (`HeifImagePlan`, from the `meta` box) or the image
  sequence (`HeifMovieBox`, from the `moov` box) before any data is read, then captures the items or samples as their
  bytes go by.
  - Everything that depends on the codec goes through the `HeifCodecBinding` of the format (`AvifBinding`,
    `HeicBinding`): the brands, the types of the coded items and of the sample entries, the configuration record, the
    header of the bitstream, the pixel decoder, and the errors (`binding.Invalid`, `binding.Unsupported`), which carry
    the `ImageFormat` and the name of the format. Never test for a codec in the shared code, and never write "AVIF" or
    "AV1" in one of its messages: use `binding.Name` and `binding.CodecName`.
  - A container feature is implemented once, and a format reads it when its binding declares it
    (`HeifCodecBinding.ContainerFeatures`): premultiplied alpha, derived images, edit lists that select parts of the
    media, fragments and the matrix coefficients 10 to 14 are read by AVIF and still rejected by HEIC, whose corpus
    holds their rejections. Turn a flag on for a format together with its fixtures (the rejection moves to a valid
    fixture with independent pixels) and its readme rows; the image that is built from other images also needs the
    decoder of the format to render it (`AvifDecoder.Derived.cs`).
  - The format of a file is only known after its file type box. The codec that detected the file gives the first
    candidate; the brands give the formats the file declares, and a file that declares both has the format of the
    codec of its primary item, or of its color track. A generic major brand (`mif1`, `msf1`, `miaf`) is claimed by
    `AvifCodec`; `ImageCodec.GetDetectedFormat` refines what `Image.DetectFormat` reports when the prefix holds the
    whole file type box. The pixel decoder is created by `HeifDecoder` once the format is resolved.
  - Items, properties and references are shared: a few bytes can make thousands of tiles or images use the same long
    property or the same coded item. `HeifMetaBox` indexes the references by item, keeps what was read of a property and
    the grids and nodes that were resolved, and counts the uses (`CountImageUses`); never loop over `References` or read
    a property again for each use. The walker inspects each coded item once (`GetBitstreamFormat`), and `HeifGridTiles`
    copies a tile whose item is already in the planes instead of decoding it again. What must be decoded again (a row of
    tiles that was already written, an image of a tree that was not kept) is charged to the `WorkBudget` by
    `HeifDecodeObserver.ChargeDecoding`.
  - The workers of `HeifGridTiles` use a part of the budget of the input (`WorkBudget.CreatePart`), committed in
    turn, in the order of the tiles: the same files are rejected whatever the number of workers.
  - The sample table of a track takes no byte per sample when every sample has the same size: the captures of the samples
    are charged to the allocation scope before they are created, and the samples located beyond the frame limit (the ones
    that an edit list hides) to the `WorkBudget`.
  - A sequence gives its samples to the decoder in decoding order (`OnSequenceSample`) and asks for its images in
    presentation order (`TryWriteSequenceFrame`): a codec that reorders its images needs later samples first.
  - The rules of a format that the other one does not have are tested in its own project (`AvifDecoderTests`,
    `HeicDecoderTests`), on files assembled by `HeifFileBuilder`; the shared rules are tested once, with AVIF files.
- **AVIF and AV1** (`Internals/Codecs/Avif`). The AV1 decoder (`Av1/`) follows the AV1 Bitstream & Decoding Process
  Specification section by section and keeps its names: a comment names the section a method implements. Its constant tables
  (`Av1/Tables/*.g.cs`) are generated from the published specification by
  `tools/Meziantou.Framework.Imaging.Av1TableExtractor` (the specification text is not committed; the tool pins its commit
  and the hash of each file): never edit them by hand. Every plane the decoder produces must stay bit-exact with the
  reference decoders: there is no tolerance in AV1 decoding. `Av1Decoder.Tools` reports the coding tools a bitstream used;
  it is a diagnostic for the tests and never changes the decoding.
  Scalability only changes which frames are output, never how they are decoded: the units outside the operating point
  are dropped, and a temporal unit with several spatial layers outputs the frame of its highest layer (what a player
  shows, and what `lsel`-less layered AVIF images present). `OutputAllLayers` is for conformance tests only.
  An `iden` item is resolved by `HeifImagePlan` into the transformations of the coded image it presents (no pixel
  moves; the alpha plane of a derived image must be presented as its colors). An image that is built from other
  images (an `iovl` item, a grid of derived images) is an `HeifImageNode` tree, rendered by `AvifDecoder.Derived.cs`
  to straight RGBA surfaces: only that path moves or composites pixels, the direct path (a coded image or a grid of
  coded images, through identity derivations) must stay as it is. Nothing converts colors there: every color
  description of the tree is the same one or the file is rejected, and the structure parser validates the
  descriptors and the fill colors before the first pixel is decoded. The edit list of a track that selects
  parts of the media is an `HeifEditTimeline` (exact intersections in units of the two time scales; the images that
  are left out are decoded and charged as hidden pixels, and every sample is located then). A fragmented sequence
  (`mvex`) is read by `HeifMovieFragment`: each `moof` box appends samples to `HeifTrack`, whose tables only hold the
  samples that are still to be read, and the walk ends with the input (`ParseStatus.NeedMoreDataOrEnd` at a box
  boundary). The independent readers are `ReferenceHeif.GetIdentityChain`, `Track.GetPresentation` and its own `moof`
  reader; Apple ImageIO judges identity derivations and the opaque results of built images, and FFmpeg the fragments
  it can demux. The reference of a built image is the generator's own renderer (`AvifCorpus.ContainerDerived.cs`,
  exact rational source-over on the planes of the reference decoders).
- **AV1 encoder** (`Internals/Codecs/Avif/Av1/Encoding`, and the `Write` and `Encode` parts of `Av1TileCoder`). The
  specification only describes decoding: the encoder is written from it, never from another encoder.
  - The encoder shares the state and the processes of the decoder (`Av1FrameCodingState`, the prediction, the
    reconstruction, the in-loop filters) and never duplicates them: the frame it keeps is the frame a decoder outputs.
    A syntax element is written by a `Write` method that sits on the same context derivation as its `Read` method in
    `Av1TileCoder`; extract the derivation when a `Read` method computes it inline.
  - A change of a decoder kernel can change the encoder without changing a decoded pixel: the encoder reads back some
    buffers of `Av1TileScratch` (the subsampled luma samples of `Cfl` for the search of the chroma from luma alphas).
    After such a change, compare the bytes of encoded files as well as the decoded pixels.
  - The headers are written (`Av1HeaderWriter`), then parsed back by the parsers of the decoder: the encoder never
    derives a header variable itself.
  - The search encodes its candidates for real, records its decisions (`Av1EncoderWorkspace`) and replays the records to
    the symbol encoder. A candidate that changes a context that the search does not save, or a decision that is not in
    the record of its block, is a stream that decodes to something else: `Av1EncoderRoundTripTests` (the decoder of the
    library must output the reconstruction of the encoder) and `AvifEncoderInteropTests` (dav1d and libaom must output
    the same planes) are the tests to run after any change.
  - A frame with loop restoration (efforts 0 to 2, lossy) writes its tiles after its filters: its syntax elements wait in
    `Av1SymbolTape`, in units of 16 bits. A new kind of syntax element needs a code there, and a test in
    `Av1SymbolEncoderTests`.
  - Every decision is made with integers (rates, distortions, the forward transforms): the output must not depend on
    the platform. The forward transforms are the transposes of the inverse kernels of the decoder: their steps in the
    reverse order, with the same integer rotations. `Av1ForwardTransformTests` bounds them against the exact product of
    the bases that the inverse kernels give, and the encoder reconstructs its blocks with the inverse transform of the
    decoder only.
  - The palettes of the block being coded live where the decoder has them (the scratch of the tile), and those of the
    blocks above and to the left are contexts: a candidate with a palette changes them, so they are in the context
    snapshots of a frame that has palettes, and the palettes of a block are in its record.
  - A lossless key frame of screen content, or a lossy still picture of it from effort 5, allows intra block copy
    (`Av1TileCoder.BlockCopy.cs`): the blocks of 8x8 source samples that a block may copy are in a hash table of the workspace, filled superblock by superblock with
    the delay that `IsMvValid` requires, and a candidate is always validated by `IsMvValid`, which is the function
    of the decoder. A copy is an inter block of an intra frame: it is searched, recorded and replayed by the code of
    the inter blocks. A lossy frame copies similar blocks too, found from a table of 4x4 source blocks, and codes the
    residual. A frame that copies blocks has no in-loop filter, so the blocks of its photographs show at low quality:
    below effort 9, a picture has copies only when half of it is screen content (`ScreenContent.Most`), and a finer
    quantizer, which keeps the quality that the setting had before the copies.
  - A lossless still picture has tools of its own (`Av1EncoderDecisions.SetLosslessStillPicture`): a single table of 4x4
    cells for the blocks of every size, copies of similar blocks, chroma palettes of more than 8 pairs, strips, and the
    split of the blocks that palettes predict. The alpha plane of a lossy image is lossless too, but does not have them
    (`LossyImageAlpha`), and neither has an image sequence: a change to these tools must keep the bytes of both.
  - The search of a lossless still picture gives up a candidate that costs more than the best one. The cost of a lossless
    block only grows, except for the flags of its transform blocks, which a skipped block does not pay for: a block without
    coefficients must not be given up on its luma cost (it made a dark photograph 7% larger).
  - *Tried and left out* for lossless screenshots: palettes of the most frequent values of a block rather than of the groups
    with the smallest error (larger files), similar copies compared by an estimate of their bits rather than by their
    difference, the angle deltas of the chroma modes and the palettes of every number of colors (no gain for their time).
  - Every frame has superblocks of 64x64 samples: the delay of the copies is counted in superblocks, so larger ones leave
    few blocks to copy, and with the survey of the effort 9 they made no photograph smaller. The tiles of a grid must share
    their sequence header: it cannot depend on the content of a frame.
  - A frame with loop restoration (lossy, efforts 0 to 2, and still pictures at effort 9) or with CDEF strengths per
    block (lossy still pictures at effort 9, `Av1CdefSearch`) writes its tiles last: the units of the loop restoration
    and the indexes of the strengths are coded with the superblocks and chosen after the whole frame is filtered. The
    syntax elements go to the tape of
    the workspace (`SymbolSink.Tape`, which adapts the distributions like the range encoder) and `ReplayTape` writes
    them with the units and the indexes. Whatever the block syntax does when it produces the stream
    (`SymbolSink.Range`), it must do
    for the tape too: `Av1EncoderRoundTripTests.SyntaxElementsWrittenAfterTheFrameAreTheSameBytes` compares both. The
    filters are proposed by least squares (`Av1RestorationSearch`) and judged with the filter of the decoder, on the
    stripes that `Av1PostFilter.TryGetRestorationStripe` builds for both.
  - A tool is enabled at the efforts where the `avif-quality` report (`benchmarks/Meziantou.Framework.Imaging.Benchmarks`) shows that it
    makes its inputs smaller at equal quality, and stays out otherwise: the Limitations row of the readme lists the
    tools that were measured and left out, with their figures. Measure before and after with the report (it takes a
    filter on the names of its inputs), and add an input when the tool needs content that the report does not have.
  - The efforts 5 to 8 search a lossy still picture twice (`Av1EncoderDecisions.RefinesBlocks`): `SearchPartition` chooses
    the partitions of a superblock with few candidates, then `RefineSuperblock` searches the blocks that were kept again,
    with the limits of `_refinedDecisions`. With the same limits for both, the bytes are the ones of one search. Widen the
    second search first: the first one codes a dozen blocks for each one it keeps. Judge a change at equal quality
    (PSNR and MS-SSIM), on photographs and on pages of text, and check that a quality setting keeps its quality.
  - The effort 9 searches a superblock twice too, the other way around (`Av1EncoderDecisions.SetFullSearch`): the survey
    (`SurveySuperblock`) only keeps the costs of a block as a whole, in two rectangles and split in four, and the full
    search leaves out the partitions that cost `SurveyMargin` percent more than the best one. Measure each limit of the
    full search alone, on time and on size: many have the same effect, and do not add up.
  - The full search of the effort 9 compares the luma modes without the optimization of the levels
    (`ComparesRoundedLevels`), except in a block that may have a palette: there, the palette would win too often, and a
    screenshot lost 3% at equal RGB PSNR.
  - A limit that gives up the search of a block also changes what the block reports (`_isPredictedExactly`, which stops the
    partitions). The efforts 5 to 8 must keep their bytes when only the effort 9 changes: compare the files of whole
    screenshots, with palettes and copied blocks, since crops of 256x256 samples did not show such a difference.
  - `Av1PaletteStatistics` holds the values of the block being searched and the groups of its palettes of every size: a call
    of `FindLumaPalette` or `FindChromaPalette` for 8 colors fills it, and the calls for fewer colors read it.
  - The effort 9 has tools of its own for a lossy still picture (`Av1EncoderDecisions.Create`): compare it with libaom,
    used as an output oracle only, on photographs at several qualities, at equal SSIMULACRA 2 and at equal PSNR. A
    change that makes the files smaller at one quality setting can only be a lower quality.
  - The effort 9 weighs the error of each 8x8 block by the variance of its source (`Av1DistortionWeights`): judge it with
    SSIM as well as PSNR, and on flat art (comics, screens) as well as photographs.
  - At effort 9, `AvifColorRefiner` replaces the samples that `HeifRgbConverter` wrote for a picture with subsampled chroma,
    luma included, from the pixels that the session gives to `HeifPictureEncoder.SetSourceRow`. It does what
    `HeifYuvConverter` does: a change to the interpolation or to the matrices of the decoder must be made in both. It
    assumes a decoder that interpolates the chroma: one that repeats the samples measures it wrong. Measure it on the
    JPEG file itself, not on a PNG crop of its decoded pixels, whose chroma grid may be shifted. The 8x8 blocks whose
    refined colors are still far from the source (a PSNR below 36 dB: thin text and shapes of saturated colors) keep the
    samples of the conversion. Refining them made such files 1.2 to 1.9 times larger than at effort 8 at quality 90.
  - What the prediction from luma reads (`_maxLumaW`, `_maxLumaH`) is state of the last luma search: a search that
    tries several transform sizes must restore the one of the best size, which differs at the edges of the frame.
  - The optimization of the levels (`Av1TileCoder.LevelOptimization.cs`, from effort 6, or 5 for a still picture) costs a candidate with its own
    model of the coefficient syntax: the rate of each coded position and of the positions whose contexts read its level.
    In Debug builds an assertion compares the change of the model with the change of the rate of `WriteCoeffs`: a change
    to the coefficient syntax or to its contexts must be made in both, and the round-trip tests catch a mismatch. Each
    position keeps how much its rate changes when its contexts do (`LevelModel.UpdateDrops`): whatever changes its level,
    its sums or the end of block must update them.
  - The search costs the levels with the tables of `Av1CoefficientCosts`, computed from the distributions when the first
    block of a transform size and a plane type of a superblock is costed. They are invalidated at the start of each
    superblock: the distributions only change when the superblock is written, after its search. A search that adapts
    them must invalidate the tables too.
  - A frame of a sequence that is not a key frame is an inter frame whose only reference is the previous frame
    (`LAST_FRAME`; every slot is refreshed by every frame). An inter block is written from the motion vector stack that
    `FindMvStack` builds, like a decoder: the stack reads which blocks of the frame are written, so the search marks
    the blocks of a region as not written (`RefFrameNotWritten`) whenever it restores the region. The motion search
    only proposes a motion vector: the block is then encoded like any candidate.
  - The container writer (`HeifFileWriter`) shares no code with `HeifFileBuilder`, the builder of the test harness.
- **HEIC and HEVC** (`Internals/Codecs/Heic`). `HeicBinding` is the HEIC side of the HEIF container: the `hvcC`
  configuration record (`HeicConfigurationRecord`) holds the parameter sets, which `HeicDecoder` gives to the HEVC
  decoder before the data of an item or of a sample (NAL units preceded by their length).
  - The HEVC decoder (`Hevc/`) follows Rec. ITU-T H.265 clause by clause and keeps its names: a comment names the clause
    a method implements. The specification is a PDF, so its constant tables (`Hevc/Tables`) are transcribed by hand,
    each with its edition and table number, and what the specification defines by a procedure (scans, derived arrays)
    is computed. Every plane must stay bit-exact with the reference decoders, in every chroma format at 8 to 16 bits:
    there is no tolerance in HEVC decoding. `HevcDecoder.Tools` reports the coding tools a bitstream used; it is a
    diagnostic for the tests and never changes the decoding.
  - No concealment: a missing reference picture, an incomplete picture, a slice that does not start where the previous
    one ended or a value outside its range is `InvalidImageContentException`; the screen content, multilayer and
    extended-precision extensions, inter pictures of more than 12 bits (only the intra profiles allow 13 to 16 bits,
    and the fractional sample interpolation keeps 16-bit intermediate samples) and separate color planes are
    `UnsupportedImageFeatureException`. Only the base layer is decoded.
  - A picture may have a slice for each of its coding tree blocks: `HevcPictureState.AddSlice` keeps of a decoded slice
    only what the in-loop filters and the motion storage read, shares the reference picture lists that do not change, and
    charges what it keeps to the allocation scope until the picture ends. What only the decoding of a slice reads goes in
    `HevcSliceSegmentHeader.ReleaseDecodingData`.
  - The decoder is given access units in decoding order and outputs pictures in output order (clause C.5.2): the
    container feeds the samples of a track until the decoder outputs the next image, and the composition offsets of the
    track give the durations of the images in that order. The caller releases each picture it is given.
  - What a file does not say is what H.265 infers: without `colr` box and without video signal description in the
    bitstream, the samples of a color image use the limited range (clause E.3.1), as libheif and Apple ImageIO read
    them, and not the full range that MIAF gives to an image without color information; an alpha plane is in full range
    unless its bitstream states the limited range (`HeifBitstreamFormat.IsRangeSignaled`). The chroma samples of a
    4:2:0 picture are at the left of their luma samples (`chroma_sample_loc_type` 0) unless the bitstream says
    otherwise, and those of a 4:2:2 picture at the position of the luma samples of even columns.
  - The pictures of a stream can be larger than the image, since the conformance window of a picture with subsampled
    chroma counts in chroma samples: the `clap` property of an item, or the `clap` box of the sample entry of a track,
    then selects the image. The writer codes pictures of even sizes and writes that box for an image of an odd size.
- **HEVC encoder** (`Internals/Codecs/Heic/Hevc/Encoding`, and the `Write` and `Encode` parts of `HevcSliceCoder`). It
  follows the rules of the AV1 encoder: written from the specification only, it shares the state and the processes of
  the decoder (prediction, reconstruction, deblocking, sample adaptive offset), its parameter sets and slice headers are
  written (`HevcHeaderWriter`) then parsed back by the parsers of the decoder, and every decision is made with integers.
  - A candidate is encoded for real. The winner of a coding unit is written once, in syntax order, through
    `HevcBinSink` in cost mode, which records it, gives its exact rate and leaves the picture state as a decoder has
    it; the records are then replayed to the arithmetic encoder, for each coding tree unit, or for the whole picture
    after deblocking when the sample adaptive offset is on (its syntax precedes the coding tree unit it applies to).
    `HevcEncoderRoundTripTests` (the decoder of the library must output the reconstruction of the encoder) and
    `HevcEncoderInteropTests` (FFmpeg, libde265 and HM must output the same planes) are the tests to run after any
    change. FFmpeg 9.0.2 is exempt for 12-bit streams whose slice QP is 50 or 51, which it decodes to other
    pictures with no error while libde265 and HM agree (HM also verifies the picture hash): the case fails the day
    FFmpeg agrees.
  - The levels of a lossy block are chosen by `HevcSliceCoder.ChooseLevels` (the error of each level against its bits,
    with the context variables at the start of the block), then `HevcQuantizer.HideSigns`, which counts the bits too.
    The intra modes are sorted by the difference with the source, then by a quick cost (one transform block, rounded
    levels), and only the best ones get the transform tree and the chosen levels: the counts are in
    `HevcEncoderDecisions`. Lossless output has its own counts and no quick cost: changing the lossy ones must leave its
    bytes as they are. Transform skip is tried against the transform with the sums of the magnitudes of both sets of
    coefficients, which have the same scale.
  - Measured on ten pictures (screenshots, photos, drawings) at equal PSNR and equal MS-SSIM, and dropped because they gave
    less than 0.3% or made files larger: other values of `LambdaFactor` (100 to 210), other deblocking offsets, sorting the
    modes by a Hadamard transform, and chroma quantization offsets (they only move bits between luma and chroma).
  - Each coding tree block of a lossy still picture has its own quantization parameter from effort 3
    (`HevcAdaptiveQuantizer`): smooth blocks are finer, textures are one step coarser at most. It is tuned for MS-SSIM and
    for the eye, and costs PSNR: -5.9% of size at equal MS-SSIM and +1.5% at equal PSNR on twelve photos that it was not
    tuned on, no change for screenshots and drawings. More than one coarser step gives a better MS-SSIM but visibly
    fades the colors of textures, whose chroma quantizer follows. The variance of the blocks costs more PSNR than the
    sum of the Hadamard coefficients for the same gain. A coding tree unit is one quantization group, predicted from the
    last coding unit of the previous one: the search gives the parameter to every coding unit, then the records are
    replayed without writing them, so that the coding units before the first residual have the parameter that a decoder
    derives when the picture is deblocked. Each tile of a grid adapts to its own content.
  - The streams only use tools of version 1 of the specification, whatever their profile: lossless output is the plain
    `cu_transquant_bypass_flag`, because the reference decoders do not all read the lossless tools of the range
    extensions the same way. A stream declares the narrowest profile that holds it (`HevcProfile`), which selects the
    brand of the file (`HeicBinding.WriteFileTypeBrands`, from the color images only).
  - A sequence is IDR pictures and P pictures that refer to the previous picture, in output order: the encoder writes no
    composition offsets. The parameter sets are in the configuration record (`hvc1`), never in the samples.
  - The level is the lowest one of the Main tier, then of the High tier, that holds the size of the pictures and the
    size of the largest coded picture (`HevcLevels`: the coded picture buffer of clause A.4.1, and the minimum
    compression ratio of clause A.4.2 for the video profiles, at any picture rate of the level). It is only known once
    the pictures are coded: the session records each coded picture (`HeifStreamDescription.RecordCodedPicture`), and
    `HeicStreamDescription` rewrites the video and sequence parameter sets of its configuration record when the level
    rises. The items of the first image of a sequence get the configuration of the tracks when the sequence completes
    (the size of an `hvcC` box does not depend on the level).
  - `HeifRgbConverter` computes subsampled chroma where the codec puts it: at the luma samples of even columns for HEVC
    (`HeifCodecBinding.HasCositedChromaColumns`), between two columns for AV1. The video usability information always
    states the range, the color description and the chroma sample location.
- **JPEG XL** (`Internals/Codecs/JpegXl`). The structure parser reads the container and gives the codestream to
  `JpegXlCodestreamWalker` in whatever slices arrive; the image header and each frame header are parsed speculatively
  and retried with more bytes, a frame is decoded once its sections are complete. The constant tables
  (`JpegXl/Tables/*.cs`) are transcribed by hand, since there is no public specification text to extract them from:
  every table must be reached by a test that compares the decoder with the reference decoders. Lossless (Modular)
  decoding and the encoder are exact. VarDCT is defined in floating point, so lossy decoding is compared with a
  tolerance, measured against both djxl and jxl-oxide, which must also agree with each other: never loosen a tolerance
  to hide a file that is read in two ways. The conformance corpus of the JPEG XL project (`libjxl/conformance`, at the
  commit of `InteropTests/JpegXlConformance/corpus.json`, fetched from the mirror by `eng/imaging/fetch-tests.cs` or
  downloaded by the tests, never committed) checks every
  case (`JpegXlConformanceTests`): decoded within its own tolerance plus the rounding of the output depth, or rejected
  with the `UnsupportedImageFeatureException` that `readme.md` documents. A feature that makes a rejected case decode
  moves it from `UnsupportedCases` to `DecodedCases`. The integer path (`JpegXlDecoder.WriteFrame`) is only taken by
  frames that are shown as they are stored; everything else goes through `JpegXlFrameRenderer`, in floating point,
  where 1 is the largest integer sample. The render order is the one of libjxl: restoration filters, patches, splines, upsampling,
  noise, color transform, blending. The sRGB curve of the XYB output computes its power with two polynomials
  (`JpegXlColorTransform.PowerFiveTwelfths`, 3e-7 relative, against 1.1e-7 for `MathF.Pow`), in the vector paths and
  their scalar reference alike: it was 27 % of the instructions of a lossy decoding. The other transfer functions (BT.709,
  PQ, HLG, gamma) still call `MathF.Pow` per sample: no workload reaches them.
- **Where the references disagree on JPEG XL** (checked with djxl and cjxl 0.12 and 0.13, jxl-oxide 0.12.6 and Apple ImageIO).
  The library follows libjxl from 0.12:
  - The weighted predictor of a delta palette predicts every sample, the colors of the palette included, so its errors are
    those of the whole channel. ImageIO only predicts the deltas (`AWeightedDeltaPaletteRecordsTheErrorsOfEverySample`).
  - The channels of the global section stop at the first one larger than a group, tested before an empty channel is
    skipped. It shows on images one pixel wide, whose squeezed chroma has empty channels: ImageIO refuses such files,
    those of cjxl included (`ASqueezedColumnWithEmptyChannelsIsDecoded`).
  - The index of a palette without colors is clamped to 0 (`AOneChannelPaletteWithoutColorsIsReadLikeLibjxl`).
  - djxl writes a grayscale XYB image with a white point other than D65 in another color space unless
    `--color_space=Gra_DCI_Rel_SRG` (or the like) asks for the one of the file; jxl-oxide gives it directly.
- **Memory of a JPEG XL frame.** What is proportional to the frame, beyond its samples:
  - A lossy frame that is only shown does not keep its samples (12 bytes per pixel): `JpegXlRowDecoder` keeps a few rows of
    groups (`JpegXlRowPlanes`: two with one worker, and up to the groups that the workers decode at the same time) and
    filters, converts and stores the rows as soon as the groups they depend on are decoded. The band of a row of groups ends
    above its last rows by the reach of the filters, so it reads this row of groups and the one above, never the one
    below. `JpegXlFrameDecoder.CanWriteRows` and `JpegXlDecoder.OnFrame` list what still needs the whole frame: extra
    channels (alpha), noise, splines, upsampling, subsampled channels, blending, references, layers and refinements.
    The patches are blended with each band of rows when its samples are converted (`JpegXlPatchDictionary.RowPatches`).
    The decode at 1/8 adds them too, as means of 8x8 samples, when all of them are added (`ApplyToLfImage`).
    A frame that would not save more than the memory of a group keeps its samples too: the image is allocated while the
    groups are decoded, and the smallest live-allocation limit that decodes a file must not increase.
  - The noise (`JpegXlNoise`) is synthesized and filtered a row of groups at a time, with the rows its 5x5 filter reads
    around it, instead of three planes of the size of the frame; the squares and bands of 16 rows run on the workers.
  - The coefficients of a lossy frame (`JpegXlQuantizedCoefficients`) take 16 bits, and 32 bits for a group that needs them
    (no public setting was found that does). Those of a recompressed JPEG file are read from the store of the JPEG decoder.
  - Progressive lossless output squeezes each group in a window with a margin of 16 samples (`JpegXlWindowedSqueeze`):
    the residuals of a sample only depend on its neighborhood (`TheSqueezesOfAGroupAreThoseOfTheImage`). It is 2 to 10 %
    slower on one worker than squeezing the whole frame, for a fifth of the memory. The coarse channels are kept whole.
- **Speed of the JPEG XL decoder.** What keeps the samples bit-identical while work is skipped:
  - A tree of the weighted predictor on the properties 2, 3 and 9 to 15 is read from masks (`JpegXlMaTreeGroupTable`): two
    words per property whatever the number of leaves, up to 64 groups of 64 leaves. `DecodeFlatRun` decodes a flat
    area, where every error of the predictor is zero: its samples have one leaf, and only their tokens are read.
  - The transform of a line of coefficients that are all +0 is the line itself (the factors are positive), so the first pass
    of a large inverse DCT stops at the last coded line (`DequantizeCodedArea`). This does not hold for a -0.
  - The edge-preserving filter computes the differences and the distances of the runs of filtered blocks only
    (`GetFilteredRuns`), and Gaborish reads the planes instead of a ring when another filter writes them.
  - Measured and dropped: selecting the ANS alias entry without a branch (the load then depends on the previous one: 3 to
    18 % slower on lossless files, no gain on lossy ones), and converting the colors in the last filter (no gain).
- **Repeated work of the JPEG XL decoder.** A few bytes of a codestream can ask for work that has no relation with its
  pixels. What is left after the work is done once is charged to `WorkBudget` (`JpegXlWorkMeter` gives a first set for
  free, so that a normal file charges almost nothing: at most 0.4 % of the allowance over the fixtures and libjxl files):
  - A tree is copied for a channel only when it has at most 4 nodes per sample of the channel; otherwise the shared
    tree is walked. Successive decisions on one property are searched (`JpegXlMaTreeSearch`), and the decisions of a tree
    higher than 32 are counted and charged beyond 32 per sample. The format allows a height of 2,048: do not reject one.
  - The transforms are charged beyond 32 units per sample, and check the cancellation token. The coefficient orders of a
    pass are read when the pass is, but computed when a block uses them.
  - A spline without thickness or color is not walked; the others are charged per step and per sample of their spots. The limit
    on their area is the one of the format, which is far too large to bound the time.
  - Each frame after the first one is charged a fixed cost, since hidden frames are not counted by `MaxFrames`, and a hidden
    layer is blended in the reference frame that it replaces instead of a copy of the canvas.
- **JPEG XL encoder** (`JpegXlEncoderCodec`, `Internals/Codecs/JpegXl/Encoding`). The headers are written, then parsed
  back by the readers of the decoder: the geometry of a frame is never derived twice. The lossy encoder
  (`JpegXlVarDctEncoder`) mirrors `JpegXlVarDctDecoder`: its forward DCT undoes the halving steps of the inverse DCT
  of the decoder in the opposite order, and its LF matrices and its color matrix are measured on, or inverted from,
  what the decoder computes (`JpegXlForwardTransform`, `JpegXlForwardColor`); a coefficient is written with the
  context derivation the decoder reads it with (`JpegXlCoefficientContexts`). The vector paths of the encoder
  (quantization, the terms of the adaptive quantization) do the operations of the scalar code in the same order, and the
  sums stay scalar, so they leave the files unchanged; the conversion to XYB uses its own cube root
  (`JpegXlForwardColor.CubeRoot`, three Newton steps, within 3e-7 of `MathF.Cbrt`), the same in the scalar and the vector
  code, so the files do not depend on the vector width. The forward DCT was a product by bases
  measured on the decoder, O(N^2) per line: the halving one gives the same coefficients within 3e-8 and the same files
  but for a few bytes, with 2.4 to 3.2 times fewer instructions for the 64x64 and 8x8 transforms. The blocks of a VarDCT
  frame do not predict each other, so the encoder does not reconstruct what it writes; its decisions use float32 in a
  fixed order. `JpegXlEntropyCodeBuilder` clusters the contexts of the streams that share a code. Every Modular
  sub-stream coded group by group, of a lossless frame below the effort 3 or of a lossy one (alpha channel, LF
  image and block fields below the effort 3), goes through `JpegXlEntropyEncoder`, which writes the smaller of prefix
  codes and ANS at every effort (`JpegXlEntropyCoding.Smallest`, decided from the token counts): a prefix code spends
  one bit per sample at least, which made a constant channel larger than the colors, and the description of an ANS
  distribution is longer than a small group. The effort only selects what is searched; `jxl-quality` shows the sizes
  per effort. A change of the encoder is checked by the interop tests (djxl and jxl-oxide must read the file like the
  decoder of the library does).
- **JPEG XL layers and optimized frames** (`JpegXlLayeredImage`, `JpegXlLayeredIO`, `JpegXlFrameLayout`,
  `JpegXlEncoder.OptimizeFrames`). A frame is compressed from a rectangle of its source (a layer: the whole image of the
  layer; an optimized frame: the bounding box of the bytes that differ from the previous frame, copied to an image of
  its own for VarDCT) and written with its layout: crop, one blend mode for the colors and the alpha channel (alpha
  weights from extra channel 0, no clamping), source slot, `save_as_reference` and name. `JpegXlHeaderWriter` writes
  the fields the reader of the decoder reads, under the same conditions (`source` only when the mode is not replace or
  the frame does not cover the image, `save_before_ct` only for a frame that can be referenced and replaces the whole
  image). Layers: every layer but the last is saved to slot 0 once blended and every layer is blended with slot 0;
  optimized animations save each frame to slot 1 and blend the next one over it with replace, which is exact for every
  pixel format. The layers of a file are read by `JpegXlDecoder` in layer mode: the renderer hands over each regular
  frame after its color transform, before blending (`layerCapture`), and the decoder checks that the chain of slots is
  the one of a list of layers (`ValidateLayer`); anything else is `UnsupportedImageFeatureException`, never a guess.
  `JpegXlLayeredIO.PrepareLayers` checks everything before any output (one frame and no poster per layer, one pixel
  format, the colors, the frame metadata policy, the conversion of every layer); a layer the encoder does not store as
  it is is converted while it is encoded, in the scope of the save, one copy at a time. A loaded layer is charged as a
  frame of its own size before it is decoded, and its sink does not charge it again.
  djxl and jxl-oxide compose the layers exactly like the library for 8-bit samples; for 16-bit samples the three
  decoders blend in single precision in their own order and differ by about 0.01 of a unit before rounding, so the
  interop test accepts either rounding of a sample within 0.01 of a half. A 16-bit output sample is rounded from the
  double product (`JpegXlDecoder.ToInteger`): the single-precision product, which keeps 1/512 of a unit, rounded 11 of
  12 such samples the other way than both references.
  A lossy image labeled with an sRGB ICC profile keeps the profile, byte for byte, where cjxl replaces it with the
  enumerated sRGB encoding. The reference decoders read such a file differently from an enumerated one, and comparing
  their raw output with the library is wrong on both sides
  (`ALossyImageWithAnSrgbProfileDecodesLikeTheReferenceDecoders`):
  - djxl 0.12.0 returns the samples in linear sRGB (its PNG output is labeled "sRGB Linear") for every XYB image with an
    ICC profile, even an sRGB one: decode with `--color_space=RGB_D65_SRG_Rel_SRG` (`Gra_D65_Rel_SRG` for gray) to
    compare. It cannot convert at all when the profile has no `wtpt` tag ("Failed to set color space").
  - jxl-oxide 0.12.6 converts to the profile and maps the colors outside its gamut into it, where djxl and the library
    clip each channel. It also moves colors close to the boundary by up to 0.0015, and P3 files by much more (up to
    7,105/65535 on the macOS wallpaper thumbnails). It reads the colorants of a synthetic version 4 profile with a D65
    `wtpt` and no `chad` as adapted from D65, unlike djxl, the library and its own handling of Apple's real profiles.
    Compare the pixels in gamut only.
  - An XYB image with another matrix-based or monochrome profile (XYZ connection space, no `BToA` table) is rendered
    to it (`JpegXlIccOutput`): linear sRGB adapted to the illuminant of the connection space with Bradford, then the
    inverse colorants and tone curves of `IccProfileModel.TryGetMatrixShaperFromConnectionSpace`, the code of the color
    conversions of the library. djxl returns such files in linear sRGB: `AnXybImageIsRenderedToTheColorSpaceOfItsProfile`
    converts the samples of the library back through the profile (`IccMatrixShaperConversion`, independent of the
    library) and compares the colors inside the gamut of the profile; the conformance corpus has three such files.
- **Lossless JPEG XL tools** (`JpegXlLosslessFrameEncoder`, from the effort 3; below it, `JpegXlModularEncoder` codes each
  group with a leaf per channel, as the progressive output still does; `JpegXlAlphaEncoder` codes the alpha channel of a
  lossy frame with the same class, see below). One tree
  and one entropy code for the whole frame are in `LfGlobal` and every group uses them, so the distributions are
  written once; the transform (palette or color transform) is declared in the global data, the
  palette channel is coded there (the tree splits on the sub-bitstream first). The tree is learned per channel from rows
  sampled in every group (`JpegXlTreeLearner`: properties quantized to ranges at sample quantiles plus -1 and 0, the leaf
  that saves the most bits split first, each leaf with the predictor that suits it); `JpegXlTreeCoder` computes the
  properties and residuals with the helpers of `JpegXlModularDecoder`, so the encoder cannot drift from the decoder.
  `JpegXlModularEntropyCode` clusters the contexts (up to 256), gives each cluster the hybrid integer configuration that
  codes its values in the fewest bits (counted as fine tokens, from which the token of every candidate configuration
  follows), and keeps the smaller of prefix codes and ANS. `JpegXlLz77Parser` finds copies with a hash chain and the left
  and above distances, priced with the token costs of a first count without copies; the code with copies is kept only
  when its estimated size is smaller. The frame is parsed only when a trial says the copies may win
  (`IsLz77Worthwhile`: one group in 8, two candidates per value, both codes built and their sizes extrapolated to the
  frame); the copies found when the groups are counted are kept (`Lz77Copy`, unless a stream has more than one per 16
  values) and written without a second parse. The analysis runs on the workers too: the color transforms are compared and
  the rows sampled by group (each group knows the place of its samples; a group without a sampled row is not loaded), and
  the trees learned by channel, which made 6000x4000 pixels 17 % faster at the effort 5 with 8 workers and twice as fast
  at the effort 7. The palette is still searched on one thread, since it stops at the first color too many. The samples
  are computed twice (counted, then written) instead of being kept, so the memory is the samples of the tree and one group per worker: keeping the contexts and residuals (8 bytes
  per sample, or 1 byte for the leaf of a sample) would save one of the two passes of `JpegXlTreeCoder.Collect`, about
  a fifth of the time at the effort 5. Decisions that were measured (2026-10-30, 12
  images: photographs, screenshots rendered by WebPlatform, charts, text, repeated tiles; cjxl 0.12.0 at the same effort,
  one thread):
  - Size against cjxl (geometric mean): effort 3 0.77, 5 0.67, 7 0.69, 9 0.79 (before: 1.07, 1.61, 1.70, 1.94).
    Photographs are within 3 % of cjxl at every effort; screenshots and graphics are 2 to 80 % smaller, mostly from
    LZ77 (-27 to -57 % on screenshots at the effort 7) and the palette. CPU time was 2.2 times the one of cjxl at the
    efforts 3 and 5, 2.9 times at 7 and the same at 9, before the trial of copies (2026-11-03), which made the effort 5
    3 times faster on photographs and the efforts 8 and 9 5 to 7 times faster: on a 2048x1536 photograph the effort 5
    takes about the CPU time of the effort 7 of the reference encoder, for a 0.2 % smaller file. The scratch harness (a project referencing the library that
    encodes PNG inputs at each effort, checks the round trip, runs `cjxl -d 0 -e N --num_threads=0` under
    `/usr/bin/time`, and decodes every output with djxl and jxl-oxide) is not committed: rerun it before changing a
    constant of `JpegXlLosslessFrameEncoder.Settings`.
  - *Palette*: up to 64 colors always; above, the palette unless the trial (a tree of 32 leaves learned on 32K samples
    of each transform) estimates it 25 % larger (`PaletteTrialMargin`). The trial underestimates the palette: palettes
    estimated 16 % larger wrote 0 to 28 % smaller screenshots; a photograph (14,535 colors) and smooth gradient tiles
    (3,801 colors) were 2.3 and 3 times larger with one. The indexes do not get the weighted predictor (it made them larger).
  - *LZ77 trial*: the extrapolated ratio of the sizes with and without copies was 1.009 to 1.013 on photographs (1.03
    to 1.09 when the whole frame is parsed), 0.65 on a screenshot (0.62) and 0.98 on rendered code (0.94 to 0.99). A frame
    of one group is always parsed.
  - *Predictors and properties* (2026-11-03, photographs, a screenshot, rendered code and text, glyphs): the predictor 13
    made photographs 1.6 to 2 % larger at the efforts 5 and 6 (the leaves chose it on their samples), and is left out
    there; at the efforts 7 to 9 removing it was mixed (-1.5 to +1.2 %). The position properties (2 and 3) made screenshots
    5 to 10 % larger and are left out at the effort 7 (still searched at 8 and 9). The effort 3 considers a palette of up
    to 2048 colors, as the effort 4 (1024 before: a screenshot with more colors was 33 % larger and twice as slow).
  - *Samples*: 16K, 32K, 64K per channel at efforts 3 to 5; doubling them gains 0.3 to 1 %, for the time of the learning.
    More leaves than 128 per channel made screenshots up to 4 % larger: the cost of a split (`SplitCost`) does not count
    the distribution a new context may need.
  - *Small frames*: a frame of one group is also coded with a leaf per channel, which wins below a few thousand samples
    (the tree, the transform and the distributions cost a few dozen bytes).
  - *Interoperability*: when the global data code no channel (several groups, no palette) and the code uses ANS,
    jxl-oxide 0.12.6 reads the state of the ANS coder there and libjxl does not: the encoder writes an empty stream (the
    initial state) after the global header, which both read. Only frames of several groups show it
    (`LearnedTreesDecodeExactlyInLibJxlAndJxlOxide`); the corpus fixtures are a single group.
- **Alpha channel of a lossy JPEG XL frame** (`JpegXlAlphaEncoder`). It is lossless, and was most of the file of a logo: 17
  of the 21 KB of a 512x384 one at the quality 50. A constant channel (opaque image) is a global tree of one leaf whose
  offset is the value, which takes no bit per sample, at every effort. From the effort 3, the channel goes through
  `JpegXlLosslessFrameEncoder` (no color channel, stream indexes of the last pass), with settings of its own
  (`Settings.GetAlpha`): lighter than the ones of a lossless frame, since the time counts against the one of the VarDCT
  frame. What was measured (2026-12-31, generated logos, gradients, masks, sprites, text and noise):
  - The learned tree makes noise 2 % larger: the channel falls back to a leaf per group when the size estimated by the
    learner is above 95 % of the samples as they are; from the effort 8, the settings of the effort 3 look for noise
    first, which made its encoding 5 times faster. A part below 512 bytes is also coded with a leaf, the smaller is kept:
    with a palette, that part must hold indexes too, since the global data declare the transform of every group (two of
    three decoders hide raw samples beyond the palette by clamping them, so a comparison of decoders is not enough).
  - Copies only win when many values repeat the one at the left or above, so the LZ77 trial runs only then.
  - Most of the time was spent in flat areas: `JpegXlTreeCoder.Collect` copies the context and the residual along them,
    and the values of a channel of up to 1M samples are kept between the count and the writing instead of computed twice.
  - Size and time (Mac, one thread, a 512x384 logo with a shadow at the quality 50, against a tree of one leaf per group):
    21,260 to 12,082 bytes for 8.4 to 11.0 ms at the effort 5, 19,243 to 10,926 bytes for 15 to 38 ms at the effort 9.
  - Not done: the colors under fully transparent pixels are coded as they are. Smoothing them made logos without a shadow
    46 to 61 % smaller, but it changes what a user reads back, so it needs an option.
- **Lossy JPEG XL quality tools** (`JpegXlVarDctEncoder`). Each one is kept or left out on measurements, not on what
  other encoders do: file size at equal PSNR, SSIM, MS-SSIM, XPSNR and VMAF (FFmpeg and the `vmaf` tool on djxl output)
  over photographs of several sizes, with cjxl at its efforts 3 and 7 as the yardstick. Since 2026-11 the frame settings
  are tuned on SSIMULACRA 2 and Butteraugli (`ImageSimilarity`, on djxl output), checked with PSNR, over five 1024x1024
  photographs at 13 qualities, with jixel and cjxl as yardsticks: file size at equal SSIMULACRA 2 went down by 14.5 %,
  at equal Butteraugli by 3 % and at equal PSNR by 2 % at every effort; the encoder then matches jixel at its `Fastest`
  speed and is 9 % smaller than cjxl at its effort 7 (SSIMULACRA 2). A quality writes 8 to 15 % smaller files from 75 to
  95, a little further from the source (SSIMULACRA 2 at most 0.8 lower), and closer to it below 70. Measure again before
  changing a constant, on real photographs: the synthetic patterns of the tests are noise and say nothing.
  - *Patches* (`JpegXlPatchEncoder`, 2027-01), at every effort: the shapes on plain backgrounds (letters, icons, lines)
    are differences with their background, stored once in a hidden Modular frame in XYB (slot 3) and added to the frame,
    which the VarDCT encoder compresses with the shapes erased. Screenshots of text and charts are 40 to 95 % smaller at
    the same quality, with a higher MS-SSIM, and decode as fast. Photographs leave after the first pass (`IsMostlyPlain`)
    or without a background, and keep the same bytes. What decided it:
    - The shapes are compared after the quantization of their differences, not before: this makes the letters equal.
    - A cell of the atlas is an index, whose color is the mean of the differences it stands for. A shape of one color
      keeps it exactly, and a faint difference is never 0: otherwise table borders and grid lines disappear.
    - The color fringes of the letters drawn with subpixels cancel out along a row (`ChromaBalance`). Dropping the faint
      ones saves 15 to 35 %; doubling their step too saved more, but gave a purple tint to black text.
    - A small plain region whose color is not the one of a large region is part of a shape (the inside of large
      letters), and a plain region inside a shape has its own shapes (a button in a card).
    - A minimum background smaller than 8192 pixels makes icons of less than 64x64 pixels larger: the two frame headers
      and the tree of the atlas cost more than they save.
    - The bounds (area of the patches, count, sparsity) are below the limits of the decoder, for any image.
  - *Transform selection* (`ChooseSquare`, `GetTransformCost`): squares of 16, 32 and 64 samples and their halves
    against their quarters, on the luma, by `bits + weight * squared error`. The squared error of the samples is exact
    (every DCT of the format has basis functions of the same energy); the bits are a model fitted on frames coded with
    one transform, to a few percent. What names a transform in the block list is part of the cost (about four bits):
    without it the selection loses on small images. The transforms above 16x16 add about 0.1 % on photographs (more on
    smooth graphics) and can double the encoding time, hence their effort.
  - *The transforms of one block other than its DCT are not written* (the DCTs of 4x4, 4x8 and 8x4 samples, the 2x2
    transform, the identity, AFV). They were tried, after the quantization field: their forward transform is the
    inverse of the 64x64 matrix measured on the decoder, the error of the samples comes from the same matrix, and djxl
    reads the files. With the cost of the other transforms they are chosen where they make the file larger, since the
    cost only measures the luma and its bit estimate was fitted on DCTs; a number of bits added to their cost (8 to
    128) removes the loss without giving a gain. File size at equal quality, effort 5, on five photographs (PSNR-Y,
    SSIM, XPSNR, MS-SSIM, VMAF), with 48 bits added: 4x4 +2.4 %, +11.5 %, +5.6 %, +22 %, +25 %; identity +4.7 %, +8.9 %,
    +6.1 %, +15 %, +8.6 %; 2x2 +0.1 %, +5.3 %, +2.0 %, +11 %, +8.2 %; AFV +2.1 %, +6.4 %, +3.7 %, +11 %, +6.5 %. The two
    halves of a block (4x8 and 8x4), with 64 bits added, are the only ones near a gain: -0.4 %, +0.3 %, +0.1 %, +1.1 %,
    +0.4 % on the photographs, and -1.7 %, -2.0 %, -1.5 %, -1.0 %, -0.3 % on two screenshots of text and three graphics
    (the 2x2 transform is 7 % smaller on text for PSNR and SSIM, and larger for MS-SSIM and VMAF). Not kept: they do
    not reduce the size of photographs, and what is added to their cost keeps them out of the blocks they suit best (one
    edge in the middle of a block is cheap for the 8x8 DCT too). A cost that measures the three channels is what to
    try before trying them again.
  - *The LF image and the block metadata* (`WriteLfGroup`, `JpegXlModularEncoder.EncodeWithLearnedTree`): from the
    effort 3, each LF group codes them as two Modular sub-bitstreams that hold their own tree, learned per channel by
    `JpegXlTreeLearner` with the limits of the lossless effort 3 (32 leaves, 16 ranges per property, a split cost of 48
    bits, 32 clusters, no search of the configurations), at every effort. Measured on 2026-11-05 (main at 6cb2acfcd),
    five 1024x1024 photographs and ten 356x356 ones, 13 qualities, efforts 3, 5 and 7, djxl output (the same pixels: the
    coding is lossless): file size at equal SSIMULACRA 2 -4.2 % and -1.4 %, at equal Butteraugli -3.1 % and -1.2 %
    (-7.1 % at quality 30 and -1.7 % at 90 on the large ones; after the 2026-11 tuning, effort 5: -3.7 % and -1.3 % at
    equal SSIMULACRA 2, -2.8 % and -1.1 % at equal Butteraugli), for about 15 % more encoding time on the large ones and
    25 % on the small ones (thread CPU time): a sub-bitstream has fixed costs (learning, clustering, the description of
    the distributions). Before it, `cjxl -d 0 -e 9` coded the same LF values 12 % smaller than we did; now we are 1 %
    smaller.
    - The LF image (Y, X, B, quantized LF values): the neighbors and gradients (6, 7, 9 to 12) and the values and
      gradient residuals of the previous channels (16 to 23, only offered to a channel that has them), with the gradient
      and left predictors (the zero and top ones were chosen by under 5 % of the leaves, for the same size), from 4,096
      samples per channel (evenly spaced rows). At quality 50 on the large images it went from 92.5 KB to 80.7 KB
      (-12.8 %). The previous channels are the joint gain: without them it was 4 % larger, with one 2 %. Every
      sample instead of 4,096 was 0.9 % smaller for 3 times the learning time; the settings of the lossless efforts 5 and
      9 (split cost 48) 0.9 % and 2.7 % smaller for 5 and over 30 times the learning time; a split cost below 48 overfits
      (the tree and the distributions cost more than they save on a small image). From the effort 7, as in the other
      Modular images, the weighted predictor and its error (property 15) are offered: 0.7 % smaller on photographs for
      4 % more time (every sample at that effort was another 1 % for 9 %: not kept). The weighted predictor alone gained
      0.2 % before the tree.
    - On the synthetic image of `EachTierOfTheEffortChoosesOtherTransformsAndIsCloserToTheSource`, the effort 7 was
      smaller than the effort 3 at quality 75 only because the old LF coding took the weighted predictor from the effort
      7 (77 bytes): its transforms cost 35 bytes more than they saved, most of it in the block list. With the trees it
      is 1 % larger, and the test allows 3 %.
    - The block metadata (chroma from luma factors of the tiles, the block list, the sharpness): the row (2), which
      tells the transforms (first row of the block list) from the quantization factors (second row), the column (3),
      the position in the list, and the neighbors (4, 5, 7 to 10, 14), with the gradient, zero and left predictors, from
      every sample: sampling rows misses the second row of the list (the metadata were then 20 % larger). A constant
      channel (the sharpness) is one leaf without learning. 10.8 KB to 8.7 KB on the large images at quality 50 (-19 %),
      -7 % on the small ones.
    - Below the effort 3, the old coding stays: one leaf per channel with a searched predictor, and the block list with
      a context and a predictor per row (`firstRowChannel`), which made the list 15 % smaller on a photograph.
    - The fixed costs of `JpegXlTreeLearner` were cut for these small images, without changing any tree (the lossless
      files of five photographs at the efforts 3 to 9 kept their hashes): `Quantize` only covers the values that occur
      and rents its tables, the split counting derives the ranges of a leaf from the counts of its ranges, and the
      sweep only visits the tokens a range holds. Lossless encoding got 5 to 18 % faster (the most at the effort 9).
    - Not tried: a global tree in `LfGlobal` shared by the LF groups and the metadata, which only differs on images
      with several LF groups (over 2048 pixels on a side).
  - *No Gabor-like filter*: the encoder sharpened the frame with three terms of the inverse of the smoothing of the
    decoder, from the distance 1. It made the files 5 to 8 % smaller at equal PSNR, SSIM and XPSNR, but 8 % larger at
    equal SSIMULACRA 2 (1.5 % smaller at equal Butteraugli, and PSNR no better on the photographs of the 2026-11
    measurement): it was removed.
  - *Zero thresholds* (`GetZeroThresholds`, `ApplyZeroThresholds`): a coefficient of magnitude one is zeroed below a
    threshold that grows with its quarter of the frequencies (0.58 to 0.7 steps for the luma, 0.75 for the high
    frequencies of B, more for X outside the distances 0.75 to 1.5), lower for the larger transforms and down to one half
    for the luma at the finest steps; the transform selection costs the luma with them. About 0.5 % at equal quality.
  - *Edge-preserving filter* (`GetEpfIterations`, `GetEpfFirstPassSigmaScale`, `GetEpfSharpness`): one iteration from
    the distance 0.7, two from 1.5, three from 2.5 with a first iteration four times as strong (3.6 instead of 0.9); the
    sharpness of every block is 7 below the distance 1.4, then 6, 5 from 1.75, 4 from 3.5 (it was 4 everywhere). Together
    with the LF step of X: 4 % at equal SSIMULACRA 2.
  - *LF step of X* (`LfStepFactorX`): twice the default step, written in `LfGlobal`: the default one is far finer than
    the steps of the coefficients of X around it. 1.5 % at equal SSIMULACRA 2.
  - *Tried and left out* (2026-11, SSIMULACRA 2): the flatter B row of the 8x8 table that jixel writes (+1.2 to 2 %), the
    16x16 decision of jixel (error in quantization steps over the three channels, its rate model, biases and margins:
    +4 %), coarser LF steps (+3 %), finer X and B scales (`XqmScale`, `BqmScale`: within 0.3 %), a refinement of the clusters of
    the coefficient contexts (-0.5 % for 12 % more time), the weighted predictor for the LF image without a tree (-0.2 %).
  - *Adaptive quantization* (`JpegXlAdaptiveQuantization`, `ComputeQuantField`, `GetFieldStrength`): a quantization
    factor per block, which moves bits from texture to flat areas and to the neighborhood of edges. It is blended with
    the factor of the frame, with a weight of 0.27 up to the distance 1, 0.06 at 1.4 and none from 1.75, where the pass
    is skipped: on SSIMULACRA 2 and Butteraugli the full field made the files 2.5 to 4 % larger. Before 2026-11 it was
    applied in full at every distance, although none of the five metrics below rewarded that redistribution. Measured on the ten images,
    effort 5, file size at equal quality against one factor for the frame: PSNR-Y +4.7 %, SSIM 0.0 %, XPSNR +4.7 %,
    MS-SSIM +0.1 %, VMAF +3.9 %; against cjxl at its default effort the encoder stays smaller (-5.3 %, -4.6 %, -4.8 %,
    -5.5 %, -0.5 %). Three simpler fields (a factor that follows the activity of the block: 8x8 blocks, 16x16 cells and
    64x64 tiles; relative to the mean of the frame; with a floor that protects edges) were 2 to 25 % larger on the five
    metrics and visibly softer on textures: do not go back to one. The field is written from the effort 3: its pass
    costs 0.43 billion instructions for 1024x768 samples, 27 % of an encoding at the effort 5 and 41 % of one at the
    effort 0; below, every block has the factor of the frame. How the encoder uses it:
    - the field is computed before the transforms are chosen (a first pass over the frame, which converts it to XYB a
      second time rather than keeping its planes), so the scale of the frame comes from the field of the 8x8 blocks, not
      from the factors of the transforms;
    - a candidate transform is costed with the factor it would have, and its error is counted in the steps the field
      gives its blocks, so that two choices for the same blocks are compared on the same error;
    - `FieldScale` gives a quality the mean file size it had with one factor (0.91 at quality 20 to 1.10 at quality 92
      on the ten images); the LF image keeps its own quantization, and the scale of the frame leaves it a factor of 10
      at least;
    - the field is computed from the image once: the encoder does not decode the frame to measure it and refine
      the field.
- **WebP lossy encoder** (`Vp8Encoder`). Retuned 2026-12 against FFmpeg 9.1 (libwebp, `-compression_level 6`) by the mean
  size at equal PSNR / SSIM / SSIMULACRA 2 (7 qualities, 6 images for the tuning and 8 others to check it): from 0 / +10 /
  +8 % to -5 / -2 / -2 % (-4 / -2 / -1 % on the 8 others), at the time of level 6 for effort 9 and of the default level for effort 5. What decided it:
  - Segments (`ChooseSegments`): the measure is the one of libwebp (the spread of the histogram of the DCT coefficients).
    They are nearly all of the gain on SSIM and SSIMULACRA 2, for 3 points of PSNR; an earlier version based on the
    variance of the macroblock was not worth its cost. Strength 0.45: more loses PSNR for nothing on the other metrics.
  - Trellis (`QuantizeTrellis`, from effort 6): -5 points on PSNR. Its weight is a fifth of the one that makes the rate
    term of a plain quantizer (a larger one loses on every metric), and a tenth of that for chroma: a chroma sample covers 4
    pixels, so its errors count about 4 times more in RGB. The same reason lowers the chroma quantizer index by 4.
  - Only the chosen modes go through the trellis: on every mode, it costs a third more time for 0.6 point of PSNR.
  - Costs under the statistics of the macroblocks done so far gain 0.3 point over the default probabilities, and a second
    pass over the frame nothing more.
  - The scalar and vector paths must give the same bytes, including the modes that the bounds skip: the trellis lowers the
    cost of a block after the choice, so `EncodeSubBlocks` applies the bounds of `EncodeSubBlocksVector`.
  - Memory: the pixels of a still image are released as soon as its planes are filled, before the macroblocks are
    allocated, the loop filter is tried on windows of rows instead of a copy of the planes, and `WebPSharpYuv` runs its
    passes as a wavefront on a few rows. Its results are bit-identical to those of whole-plane passes in single
    precision (`RefineReference` in the tests): a later pass reads only what the earlier ones will not write again.
- **Lossy JPEG encoder** (`JpegEncodingTables`, `JpegForwardDct.AcRoundingBias`). Tuned 2026-12 against the `mjpeg`
  encoder of FFmpeg 9.1 on photographs of 0.1 to 2.4 megapixels (four to fit, four held out), by the mean size ratio at
  equal PSNR of the luma, SSIM, SSIMULACRA 2 and Butteraugli 3-norm. With the tables of Annex K, rounding to nearest
  and the typical Huffman tables, 4:2:0 files were 20 to 31 % larger than those of FFmpeg; they are now within 2 %
  (up to 6 % smaller for Butteraugli), and 4:4:4 files are 4 to 13 % smaller. What decided the design:
  - the tables: about two thirds of the gain. Those of Annex K grow too fast with the frequency. Both tables are a
    function of the radial frequency with three parameters, so that eight images cannot overfit them. PSNR prefers
    flatter tables, SSIMULACRA 2 steeper ones; the retained shape is the one where no metric loses against FFmpeg by
    more than about 2 %. The DC step is finer than the trend of the AC ones: it costs little, helps SSIMULACRA 2 at the
    low qualities and limits banding;
  - the AC rounding: 0.4 instead of 0.5 (2 to 3 %); 0.35 loses on SSIMULACRA 2. FFmpeg uses 0.375;
  - computed Huffman tables: 5 to 7 %, more on small images, for a fifth of the encoding time;
  - the scale of the tables keeps the meaning of `Quality`: from the quality 30, the mean SSIMULACRA 2 score is within
    1.5 points of the one of the Annex K tables, for files 2 to 31 % smaller with 4:2:0. Below, the files are about half
    the size, with a higher SSIMULACRA 2 score but 1 dB less of PSNR.
  When timing FFmpeg, pass `-c:v mjpeg`: the `null` muxer does not encode to JPEG by default.
- **WebP lossless encoder** (`Vp8LEncoder` and its partial files). What each effort does is in `Vp8LEncoderTools`
  (one table for the main image, one for the alpha plane of a lossy frame, which keeps its earlier tools: lossy output
  must not change with a lossless tuning). The transforms of a frame are chosen by measurement (`RankConfigurations`:
  candidates are encoded at effort 3 into `LsbBitWriter.CreateCounter`, and `GetNextCandidate` chooses each one from the
  sizes of those before; from effort 8 the best one of another kind of transform is encoded fully too when it is less
  than 3 % larger), the predictor modes and color transform multipliers by
  the cost of their residuals under the statistics of the tiles chosen before (`Vp8LEncoder.TransformSearch.cs`), the backward references of flat images by a cost model from
  effort 4 and those of other images from effort 5 (`Vp8LEncoder.CostModel.cs`), and an entropy image splits the prefix
  codes from effort 3 (`Vp8LEncoder.EntropyImage.cs`). `cwebp -lossless -exact -z <effort> -metadata none` (in the
  prebuilt tools, not used by the tests) is the yardstick, and `cwebp -v` prints the transforms it chose. Retuned
  2026-11 on 12 images (three photographs of 0.2 to 3 megapixels, a 1600x1600 text screenshot, UI screenshots, emoji and
  glyph renders with alpha, gradients): at effort 5, photographs -4 to -13 % (from 1.7 % smaller to 0.6 % larger than
  `cwebp -lossless`) in a third of the CPU time, the other images from -7 % to +1.4 %; from effort 1, every effort makes
  the photographs smaller than before (effort 0: from -10 % to +0.7 %). What decided the design:
  - Photographs: the transforms make the size. Subtract green only when it makes the gradient residuals of red and blue
    cheaper (`IsSubtractGreenCheaper`: -9 % on the small photograph at every effort, -10 % on the large one below effort
    3, where there is no color transform, 0.1 % above; it costs up to 4 % on some graphics below effort 3), the 14
    predictor modes by their cost on tiles of 8 pixels (0.2 to 2 % smaller
    than tiles of 16), the color transform on tiles of 16 (its least-squares candidates: 0.1 to 0.3 % smaller than the
    entropy search of each multiplier, and several times faster).
  - Photographs: a greedy hash chain search makes them 4 to 17 % larger (short matches replace cheaper literals), and the
    parse with a cost model does not make them smaller even with its literal prices seeded by an all-literal parse (it
    gains 1 % on a small photograph). Images where fewer than half the pixels repeat a neighbor (`IsFlat`) only try the
    left and top neighbors below effort 5, without building hash chains. A parse with a cost model is kept by the
    estimated size of its prefix codes, not by the entropy of its symbols, which kept parses that were larger.
  - Screenshots and flat graphics are 30 % smaller without the predictor (subtract green alone): their repetitions are
    exact and backward references find them. Their size comes from the parse with a cost model (text, against effort 3:
    -10 % at effort 4 with 16 chain entries, -20 % at effort 5 with 64, -26 % at effort 8).
  - A color table loses to the predictor (on the colors or on the indexes) on smooth ramps of up to 256 colors, by 2 to
    4 times; with 16 colors or fewer the bundled indexes win below effort 7.
  - Predictor tiles of 4 pixels win or lose 0.6 % against 8 depending on the image, and graphics can want 32: several sizes
    are ranked.
  - The second parse is most of the CPU time of flat images: committing long references (`CommitLength`) and not
    searching the hash chains while a match of 16 pixels is known removed 40 % of it for 0.4 % of size.
  - Ranking without the second parse can misrank text images, where the cost model gains more with a color table: from
    effort 8 the two best candidates are encoded fully. Rank on a sample (bands of 64 rows, a quarter of a large image):
    whole-image ranking gained 0.3 %.
  Retuned 2026-12 against FFmpeg 9.1 (libwebp, level 6, quality 100) on 6 photographs and graphics, 8 others to check, and
  11 flat images: effort 9 from +2.1 / +2.6 / +3.4 % to -2.0 / -1.6 / 0 %, effort 5 about 1 % smaller than that setting on
  photographs. What decided it, the largest first:
  - Entropy tiles of 8 pixels: -1.4 to -1.8 %. A dense histogram per tile needed so much memory that a budget had forced
    tiles of 32 on every image; `TileSymbols` only stores the symbols a tile uses.
  - Subtract green is ranked, with the color transform, instead of decided from the residuals without it
    (`IsSubtractGreenCheaper`, still used below effort 3): -2 to -5 % on three images.
  - A smooth photograph repeats its neighbors, so `IsFlat` takes it for a graphic: its parse is compared with the one of
    the neighbors only (`TryParseNeighbors`): -8 % on two images. The color cache is chosen with the cost of its codes.
  - Parses with the costs of the group of each tile (`ParseWithGroupCosts`): -0.1 to -0.7 %. A round with the costs of the
    whole image before them makes photographs larger, unless they repeat themselves (`IsRepetitive`).
  - Not worth it: references of 2 pixels, a second pass of the predictor search, color transform tiles of 8 pixels, more than
    125 initial groups, encoding every candidate fully (0.02 %).
  Made faster in 2027-01 with the same output (60 images at 6 efforts, x64: text screenshot 46 to 20 ms at effort 5 and 704
  to 140 ms at effort 9, logo 52 to 29 ms and 617 to 242 ms, photograph 71 to 65 ms and 335 to 320 ms). What decided it:
  - The matches of the hash chains do not depend on the costs: one search serves the 2 to 5 parses (`FindChainMatches`).
  - Merging the groups of the entropy image only reads the used symbols (`GroupEstimates`: a mask per alphabet), and stops
    when a merge cannot save bits. The estimates are sums of doubles in the order of the alphabet: another order, or a
    vector sum, changes the output.
  - A tile whose residuals all have the cheapest value needs no other predictor mode (most tiles of a screenshot).
  Retuned in 2027-01 on 115 images (44 drawings, screenshots, photographs) and synthetic ones, compared with the version
  before. Effort 5: drawings 2.2 % smaller on average (at most 7.8 %) in about the same time, screenshots 2.2 %, photographs
  0.3 %. Effort 9: in less than half the time, and 0.1 to 1.1 % smaller. What decided it:
  - Effort 6 and above skipped the parse with the costs of the whole image when several rounds with the costs of the
    groups followed: a logo was 3 % larger at effort 7 than at effort 5. An image that repeats itself needs it first.
  - An image of repeated tiles or icons that is not flat (`IsRepeated`) never tried the pixels without a predictor: -7 to
    -31 % on a page of gradients and on icons.
  - The code lengths and the subresolution images are a tenth of a small drawing: the code lengths are written in the
    smallest of four forms, on counts smoothed when that is smaller (`BuildCompactLengths`), the modes and multipliers are
    chosen with their cost in their image, and these images get a parse with a cost model. Below effort 3, the code
    lengths took 14 % of the time for 0.2 %. Alpha planes do not use any of it: lossy output did not change.
  - The parse follows each match from its cheapest start (`MatchStart`) instead of relaxing the ends of the length
    prefixes from every pixel. That made committing at 256 to 2,048 pixels instead of 128 affordable, and never committing
    (effort 9 before) took twice the time for 0.1 to 0.5 %.
  - Ranking: the size of the symbols is computed from the histograms, hash chains of 4 entries order the candidates as well
    as 16, and the parse of the neighbors does not help. A sample of 65,536 pixels made a chart 18 to 22 % larger: flat
    images need 131,072. Fewer predictor modes while ranking misrank (up to 3 %). Without the entropy image, the estimates
    favor subtract green by 0.5 % and tiles of 4 pixels by 0.75 % on photographs.
  - Two full encodings of the same kind of transform took twice the time for nothing.
  - Still open: the initial 125 groups of effort 9 make some small drawings up to 2 % larger than 64 (the estimates of the
    groups are too low), but the average is smaller. A small image can want tiles that the search does not reach (2 %).
  Measure CPU time per thread (`clock_gettime(CLOCK_THREAD_CPUTIME_ID)`), not wall time: other sessions load this
  machine and wall times varied 3x between identical runs.
- **Progressive reading.** `ImageReader.ReadFrameRefinementInto` is the only way to see a frame before it is complete.
  The walker stops at the lengths the decoder asks for (the end of the sections of a stage); an intermediate rendering
  decodes the sections again from the buffered payload (`JpegXlFrameDecoder.DecodePartial`), never changes the state of
  the decoder (no reference frame is saved), and counts as hidden pixels. The frame itself always goes through the
  same code as an eager load: the last rendering is the frame of `Image.Load`, byte for byte. A truncated input gives
  its complete stages, then fails: truncation is never a clean end.
- **JPEG recompression** (`JpegXlTranscoder`; `JpegXlJpegRecompressor`, `JpegXlJpegReconstructor`,
  `JpegXlJpegReconstructionData`, and `JpegBitstreamReader`, `JpegBitstreamWriter`, `JpegBitstreamModel` in
  `Internals/Codecs/Jpeg`). It works on files, never on an `Image`. The color transform of the frame is the color model
  the decoder gives to the JPEG file (JFIF, then Adobe, then the identifiers, as libjpeg-turbo and cjxl decide), while
  the kind of the components in the `jbrd` box only says what their identifiers are: the two are independent. `JpegBitstreamReader` is strict where the decoder is
  tolerant: it accepts nothing `JpegBitstreamWriter` does not write back byte for byte, and the recompressor checks
  both the rewritten JPEG file and the file its own output rebuilds before it returns. The layout of the `jbrd` box and
  the integer chroma from luma rule were established against files written by cjxl, since the standard is not
  available: a change there needs the interop tests (djxl and jxl-oxide rebuild the files of the library, the library
  rebuilds the files of cjxl). The library reading back what it writes proves nothing about the layout: the two lists
  of a scan (reset points, extra zero runs) were once written list by list instead of scan by scan, which only djxl
  refused, and only for a file of several scans that has them; cjxl and the JPEG encoders of the corpus never write
  such a file, `JpegTestImage` does (`FilesWithRedundantSymbolsGoThroughBothChains`). The reconstruction data may
  follow the codestream, which no encoder writes (cjxl puts them between two `jxlp` boxes, after the image header);
  jxl-oxide rebuilds such a file and djxl does not. `JpegXlJpegReconstructor` keeps a frame that could be the one of
  a JPEG file as it is coded (`IsJpegFrame`) until the end of the container, and `JpegXlReconstructionProbe` reads
  such a container to its end; any other frame without data before it ends the parsing at once, and a bare
  codestream at its header. What `JpegBitstreamReader` accepts was widened the same way, on files made for it
  (`JpegTestVariants`), each kept only once djxl rebuilt the file of the library and the library the file of cjxl:
  bytes after the last block of a scan are data between markers; a component takes the quantization table its slot
  holds when its own first scan starts, so tables may be defined, or defined again, between scans; a table that no
  component uses is described as a copy of the table before it in the file, whatever its slot (the only form cjxl
  writes and djxl rebuilds), and any other unused table is refused. cjxl refuses a slot that is used again for other
  values between two scans, which the library writes and djxl rebuilds. The JPEG entropy coding shares `JpegBitWriter` and `JpegHuffmanEncoder` with the JPEG
  encoder: there is still one JPEG implementation of each direction of pixels, and one of coefficients. What a file may
  repeat for every block (reset points, extra zero runs, padding bits) is in `JpegBitstreamList<T>`, rented from the scope
  of the operation, so the model and the scans are disposed; `JpegBitstreamReader` stops at the counts the `jbrd` box can
  hold (`JpegBitstreamScan.MaxListLength`, `JpegBitstreamModel.MaxMarkerCount` and `MaxHuffmanTableCount`) instead of
  reading the rest of a file that cannot be described. The scans are repeated work, as in the decoder: the reader and the
  writer each add the pixels of the frame to the `WorkBudget` and charge `JpegBitstreamModel.GetRepeatedWork`, the writer
  for all its scans before the first one. The writer finds the blocks without coefficients in the band of an AC scan from
  a mask of 8 bytes per block, which makes such a scan about 10 times faster; the blocks that have some go through the
  same choices as before, and the bytes must stay the same.
- **Lossless JPEG** (`JpegLosslessScanDecoder`, T.81 Annex H, SOF3). It is the sequential decoder with a data unit of
  one sample instead of a block (`JpegFrameComponent.DataUnitSize`): the same scan structure, restart handling, planes,
  band ring and row writers, so an MCU row is `Vmax` lines. A scan decoder keeps the differences of an MCU row and
  reconstructs its lines when the row is complete, from the last line of the previous row
  (`JpegFrameComponent.Differences`); the samples are predicted from one another before the point transform is
  undone, and the planes hold them after. The samples that do not have 8 bits (lossless frames have 2 to 16) go
  through `JpegDeepRowWriter`, whose arithmetic must hold 16-bit samples. A sample that does not fit in the precision
  of its frame is an error, not a wrap: a conforming encoder never codes one. Reference decoders: libjpeg-turbo for
  the files `cjpeg -lossless` writes (it refuses to convert the colors of a lossless YCbCr file, and reads three
  components that no segment describes as RGB, like FFmpeg and the browsers when their factors are 1x1), FFmpeg for the YCbCr
  files its `ljpeg` encoder writes (with its BGR pixel formats it writes a frame of 9-bit samples that are not the
  pixels: such a file is read as what its frame header says, or rejected when a sample does not fit), and FFmpeg
  9.0.2 misreads the category 16.
  Apple ImageIO does not read lossless files reliably. The process with arithmetic coding (SOF11) has no writer at
  hand (the encoder of the ISO reference codec fails on lossless frames): the test-side encoder writes it, and the ISO
  reference decoder reads it back (InteropTests); that decoder predicts the first sample with `2^(P - 1)` whatever the
  point transform, so it is no oracle for a point transform.
- **Hierarchical JPEG** (`JpegDecoder.EndHierarchicalFrame`): frames are decoded into full planes and reconstructed in
  integers (T.81 J.1); the ISO reference software, the only writer at hand (`jpeg -y N`, Huffman needs `-h`), keeps four
  fractional bits and unclamped values between frames, so its decoding differs by a few units, and its lossless
  hierarchical files (`-y 0 -c`) are not restored exactly. The lossless-only structure is tested exactly with frames of
  the test-side lossless encoder (`JpegLosslessTestOptions.Differential`).
- **JPEG-LS** (`JpegLsScanDecoder`): the T.87 conformance streams (CharLS at the commit of
  `InteropTests/JpegLsConformance/corpus.json`, fetched like the JPEG XL corpus) are the
  oracle. FFmpeg 9.0.2 misreads the sample-interleaved mode (ILV 2) and ignores the HP transforms of separate scans; the
  ISO reference decoder misreads near-lossless and 16-bit streams that CharLS, FFmpeg and the library agree on. The HP
  transform is a property of the frame, validated once at the first scan: an APP8 `mrfx` segment that changes it later is
  rejected, not ignored, since the samples would be wrong either way. A SOF55 frame after a DHP segment is rejected (T.87
  defines no hierarchical image, and `EndJpegLsScan` writes the rows itself).
- Repeated scans: every progressive scan but the first DC scan of a component charges `Tracker.Work` with
  `JpegScanDecoder.WorkUnitsPerBlock` (96) for each block it visits, before it is decoded. An empty block costs about 10 ns
  only, but at that weight the 256 units of a pixel would pay for more scans than T.81 allows (896 per component), so nothing
  would be bounded. The allowance follows the blocks of the frame, not the pixels of a `Region` or of a reduced image
  (`OnHeaderComplete` adds the difference). A datastream embedded in a TIFF page adds 32 units per pixel only (a normal
  progression): the pixels of the page are the allowance, whatever the number of blocks that share a datastream. The full
  scan identification decodes no entropy-coded data and charges nothing.
- **Scaled JPEG decoding** (`ImageDecodeRequest.ScaleDenominator`/`TargetSize`, `JpegFrameComponent.SetGeometry`,
  `JpegIdct.TransformReduced`). A codec opts in with `ImageCodec.SupportsScaledDecoding`; the drivers reject an exact scale
  for the others before decoding (`ImageDecodeRequest.For`), and a decoder picks its denominator with
  `GetScaleDenominator`. A JPEG block gives the means of the samples of its full inverse DCT (a box filter from all 64
  coefficients, not the transform of the lowest frequencies, which rings and was 10 dB further from djpeg); a subsampled
  component is reduced by `s / gcd(s, ratio)` only, per direction, and upsampled by what remains. The full-scale path
  must not move: a component that is not reduced goes through the unchanged 8x8 code, and the full decodes of the
  fixtures and of photos were hashed against `main` (identical). The test contract is `JpegTestImage.GetExpectedPixels(s)`
  (the mean of the exact samples, two-sided ambiguity check: reduced samples are often exact halves); djpeg
  `-scale 1/n` agrees within 3 units except on 4:2:2, where djpeg upsamples its chrominance and the library is closer to
  the box filter of the full decode. The entropy decoding bounds the gain in time (about half of a full decode of a
  4:2:0 photo at 1/8).
- **JPEG 2000** (`Internals/Codecs/Jpeg2000`). Written from Rec. ITU-T T.800 (Part 1) and T.814 (Part 15, the
  high-throughput block coder, `Jpeg2000/Ht`); OpenJPEG, OpenJPH and FFmpeg are test oracles only. The structure parser
  reads the boxes of a file and gives the codestream to `Jpeg2000CodestreamWalker`, which asks for whole marker
  segments and streams the tile-part bodies into the buffer of their tile; a tile is decoded when its last tile-part
  arrives (`Jpeg2000TileDecoder`: geometry, every packet, the planes, the code-blocks, the inverse transformations),
  then released. A header identification stops at the first SOT marker, and the EOC marker is required: truncation is
  never a clean end.
  - `Jpeg2000PacketReader` bounds the packets by the data of the tile: every step of its loops that reads no packet is a
    visit (a precinct, a progression change), and a tile that makes more than 64 per byte and precinct ends there, as if
    its data ended. Levels without precinct are left out once per tile, and the precincts are sorted once per order. The
    packets of a real file never get close: a packet header skips the nodes of the inclusion tree that it leaves
    undecided, not the code-blocks one by one. What a tile cannot see goes to the `WorkBudget` of the input (the
    progression changes looked at again by each tile, the nodes met again in a header). TIFF and OpenEXR (HTJ2K) decode
    their codestreams with this reader and their own budget.
  - A block decoder returns a coefficient as its sign and twice its magnitude, with the bit-planes that are not coded
    replaced by half of their range (`Jpeg2000Tier1Decoder` and `Jpeg2000HtBlockDecoder` share this contract). The
    reversible path halves it, the irreversible path multiplies it by half of the step size: missing coding passes are
    ordinary content, not an error.
  - The reversible path (5-3, RCT, region of interest, palette, depth scaling) is integer arithmetic and exact. The
    irreversible path (9-7, ICT) is `float` with a fixed order of operations and no fused multiply-add; it is compared
    with OpenJPEG under a tolerance pinned to the measurement, like JPEG XL.
  - The wavelet and component transformations have `Vector<T>` paths (`Jpeg2000Dwt`, `Jpeg2000ColorTransform`). A
    lifting step is one operation on every sample of one parity: it is applied to the two halves of a row while they
    are separated, and to strips of `ColumnStrip` columns copied to the scratch of the tile. The filters on interleaved
    signals (`LiftReversible`, `LiftIrreversible` and their forward versions) stay the reference, and each vector path
    equals its `...Scalar` version bit for bit, in both directions (`VectorizedKernelTests`).
  - The MQ decoder keeps the LPS sub-interval at the bottom of the interval, as T.800 Annex C does; software decoders
    often use the opposite convention, and mixing the two decodes zeros. `Jpeg2000MqCoderTests` holds the test
    sequence of T.88.
  - The coding passes are decoded by `Jpeg2000Tier1MqDecoder`, not by `Jpeg2000MqDecoder`, which follows the flow charts
    (the JBIG2 decoder of Meziantou.Framework.Pdf uses it, and it is the reference of the tests). Both take the same
    decisions on any bytes. The segment is cut beforehand into words without stuffed bits, so that a pass has no call: with one, the
    JIT compiler spills the registers of the decoder in every iteration. A stuffed bit that is set is a carry that Annex C only adds
    once the bits before it are consumed: adding it with the bytes read ahead changes the decisions of a damaged segment
    (not those of a segment a coder wrote), hence the cut of the words there. `Prepare` bounds the words a stripe reads.
  - The JIT compiler does not emit conditional selects in loops, and the decisions of this coder are unpredictable: the
    selections are computed with sign masks. `DecodeEquiprobable` does not even branch on "no renormalization": it runs more
    instructions than `Decode` and takes 5% to 10% fewer cycles for every context but the run-length one (Apple M5 Pro).
    Writing the neighbors in the adjacent stripe without a branch on the row (`SetSignificant`) gained nothing.
  - `Jpeg2000HtBlockDecoder.DecodeQuadRowSamples` reads the four samples of a quad without a branch on its significance
    pattern, when they are in the code-block and their bits fit in the window; the loop below it decodes every other quad
    and reports the errors.
  - The CxtVLC tables of T.814 Annex C (`Jpeg2000HtVlcTables`) are generated from the text of the Recommendation; the
    lookup is built when the type is first used and fails if a context is not a complete prefix code. The decoder
    follows the bit-stream procedures of clause 7 bit by bit, with their names.
  - Where the Recommendation leaves a choice, the reference decoders decide, and where they disagree with it, the
    Recommendation does: Zppt restarts in each tile-part header (OpenJPEG counts it per tile, FFmpeg only reads a PPT
    marker segment in the first tile-part), an HT cleanup magnitude may use every bit-plane (FFmpeg refuses it), a
    codestream of three components whose last two are sub-sampled alike is sYCC (both decoders read it so). The
    fixtures record each disagreement with its reason.
  - The encoder (`Jpeg2000EncoderCodec`) codes tiles one at a time and writes the packets in any of the five
    progression orders (`RentPacketOrder`; `Jpeg2000PacketPosition` orders the position progressions for the decoder and
    the encoder alike); a lossy output codes the opacity reversibly through COC and QCC marker segments. Precincts
    (`PrecinctSizes`, given from the highest level down) only change the COD and COC marker segments: the partition of
    the tile, shared with the decoder (`Jpeg2000TileGeometry`), cuts the code-blocks to them (B-17, B-18) and gives each
    precinct its packets. A tile-part starts at each packet whose divided dimension changes (`StartsTilePart`); the
    number of tile-parts of every tile is counted in the constructor, so that more than 255 is an `ArgumentException`
    before anything is written, and so that the TLM marker segments, written with the head, have their size. A PLT
    piece is kept between the SOT and SOD markers of each tile-part and filled once its packets are written. The rate
    control counts the tile-part headers and a bound of the PLT segments (`LayerBudget`). FFmpeg 9.0.2 reads at most 32
    tile-parts per tile ("error during processing marker segment ff90"), fewer than the 255 T.800 allows. Its
    quantization steps come from the gains of the synthesis kernel of the library, measured, not from published tables
    (the 9-7 and 5-3 norms are measured up to 10 levels and extrapolated above).
  - Quality layers and targets (J.14, `AllocateLayers`): the block coder records, for each pass, the exact length of
    the truncated segment that decodes it (`Jpeg2000MqEncoder.GetTruncationLength`, from the state of the MQ coder at
    the end of the pass; `EachCodingPassIsDecodedFromItsTruncatedSegment` checks it against the block decoder) and the
    reduction of the squared error, weighted by the squared synthesis norms of the sub-band and of the inverse component
    transformation (and the squared step of a lossy sub-band). A layer is the hull points whose slope is at least a
    threshold, found by bisection on the sorted slopes, each trial writing the packet headers of the layer from the
    state the previous layers left (`TilePackets` saves and restores it), so sizes are exact. A layer also leaves the
    bytes of the empty packets of the next layers (`FitsNextLayers`; the packets of every tile are counted, since a tile
    can meet more precincts than the first one), which small precincts make larger than the
    difference between two targets (`TheLayersOfSmallPrecinctsFitTheirTargets`). Without a target the
    passes are not recorded and the output is byte-identical to the single-layer encoder; a target every pass fits in
    keeps every pass. At equal size the PSNR is the one of `opj_compress -r` within 0.05 dB on photographs.
  - The HTJ2K encoder (`Jpeg2000HtBlockEncoder`, `BlockCoder = HighThroughput`) is the reverse of the HT block decoder:
    the HT cleanup pass written stream by stream with the bit-stuffing each reading procedure of T.814 clause 7
    expects, and the codeword of each quad chosen among the rows of Annex C that its exponent bound allows (the shortest
    codeword plus MagSgn bits); the HT SigProp and HT MagRef passes (`EncodeRefinement`, the scans of 7.4 and 7.5 with
    the contexts that are not vertically causal) in one HT refinement segment, the SigProp bytes first, so that the
    segment of the SigProp pass alone is its start. It codes the quantization indices of the standard coder, so a lossy
    HT output decodes to the samples of the standard output. P_blk is `Mb - 1 - p` for a cleanup pass that ends at the
    bit-plane p (T.814, 7.6), and `Assemble` keeps one bit-plane above the largest magnitude, because FFmpeg refuses an
    exponent bound that uses every bit-plane. Without a target, a code-block is one cleanup pass down to the bit-plane 0
    (the default output did not change). With a target, every HT set is coded, numbered as the passes of the standard
    coder (`3 * set + 1` for the cleanup pass of a set, plus its refinement passes: `GetPassTotal`,
    `GetHighThroughputSegments`), and `ComputeHighThroughputHull` orders the points by length, since they are not
    truncations of each other. No placeholder pass is written (the zero bit-plane tag tree gives the bit-plane of the
    cleanup pass), and a code-block is in one layer with its whole HT set: OpenJPEG refuses placeholder passes and HT
    refinement passes in a later packet than their cleanup pass. With several layers, `AllocateLayers` first chooses the
    HT set of every code-block for the target of the last layer (less a byte per packet of the other layers), then the
    layers share out the code-blocks at the slopes of their sets (`_highThroughputSets`; the zero bit-plane tag trees
    then hold the sets, so that every layer gives them alike). `EachHtSetOfTheEncoderDecodesToItsBitPlanes` checks every
    candidate against the decoder, `HighThroughputOutputIsReadAlikeByOpenJpegOpenJphAndFFmpeg` and
    `HighThroughputRefinementPassesPrecinctsAndLayersAreReadAlikeByTheReferenceDecoders` against the three reference
    decoders (OpenJPH 0.32.0 reads one layer only). FFmpeg's probe takes a JPH file for an ISO base media file: the
    harness names its `j2k_pipe` demuxer for `.jph` and `.jhc`. The refinement candidates were measured on 2026-11-15
    (crops of a photograph and 1/f noise images, 0.25 to 4 bits per pixel): they gain 0.0 to 0.4 dB of PSNR over the
    cleanup candidates alone (HT then 0.1 to 0.4 dB below the standard coder); the timings of that machine were too
    noisy to measure their cost, which an earlier attempt measured at 1.6 to 1.9 times the coding time with a target.
  - The lossy quality is calibrated on `JpegEncoder` (`Jpeg2000QuantizationDesign`): the base step of the luminance is
    `0.47 * s^(3/4)` levels, `s` being the scale of the JPEG quality, and the two chrominances have twice that step (a
    QCC marker segment each). The constants were fitted on photographs of several sizes, so that a quality has the SSIM
    of the JPEG file of the same quality: of the five metrics measured (PSNR, SSIM, XPSNR, MS-SSIM, VMAF, from FFmpeg
    and the `vmaf` tool), SSIM asks for the step in the middle. At the same quality, PSNR and XPSNR are then up to 2 dB
    above JPEG, MS-SSIM about 1 dB below, VMAF 1 to 3 points below up to the quality 50 and the same from 80, and the
    file was about two thirds of the JPEG one (half of it at the quality 20). That calibration was made against the Annex K
    tables; the tables that `JpegEncoder` has since 2026-12-12 moved it little: on 8 photographs, the mean SSIM is 0.003 to
    0.02 above JPEG from the quality 20 to 95 (0.04 at 10), in 78% to 90% of its size. The ratio of the chrominances is what the default 4:2:0 sub-sampling of the JPEG encoder
    costs them; it does not grow with the quality as that cost does. The power is computed from square roots, so that
    the output is the same on every platform. Measure again before changing a constant or the quantizer, on real
    photographs: `TheQualityFollowsTheScaleOfTheJpegEncoder` only keeps the two scales together on a synthetic image.
  - One worker rebuilds a whole tile row by row (`Jpeg2000TileRows`, `Jpeg2000TileDecoder.DecodeTo`) when its rows take less
    memory than its planes, which is every large tile: the planes of a 12-megapixel image are 143 MB that every stage read
    again from memory. A level pulls its rows from the level below and from its sub-bands, whose code-blocks are decoded one
    row of code-blocks at a time, and the vertical lifting runs a few rows behind the horizontal one. Several workers,
    regions, tile-components with `MissingLevels`, sub-sampled components in an image of several tiles, TIFF and OpenEXR
    use whole planes. The code-blocks are then not decoded in their order: when a tile fails, `DecodeEveryBlock` decodes
    them again in their order to throw the same error as the planes. `Jpeg2000TileRows.TestIgnoreMemory` makes the
    conformance tests and the `imaging-jpeg2000` fuzz target decode small files by rows, and compare them with the planes.
  - The hot loops (`Jpeg2000Dwt`, `Jpeg2000ColorTransform`, `Jpeg2000RowWriter`, `Jpeg2000Tier1Decoder`) have
    `AggressiveOptimization`: one call runs over a whole image, and a process with one processor waits for seconds before
    it optimizes them (the first seven decodes of a 12-megapixel file took five times the time of the next ones). It
    turns off the dynamic PGO, so measure before adding it: the HT block decoder lost 5 to 11 % once warm on x64, and does
    not have it.
  - A TIFF strip or tile compressed with JPEG 2000 is decoded by the same code through `Jpeg2000SampleDecoder` and a
    `Jpeg2000SampleReceiver`: the page says what the components are.
  - Scaled and region decoding (`Jpeg2000Decoder`): `Jpeg2000TileGeometry.Create(..., reduction)` keeps the full partition
    (the packets and the position progressions need it) but gives each tile-component the bounds and the levels
    (`DecodedLevels`) of the highest resolution level that is decoded, so the plane, the strides and the inverse
    transformation are those of that level; the code-blocks of the discarded levels are not decoded. The largest reduction
    comes from the main header; a tile-component with fewer levels (`MissingLevels`) is decoded whole, then reduced by the
    forward transformation (`Jpeg2000TileDecoder.ReduceMissingLevels`), which gives a lossless tile the samples of the
    levels it lacks. The largest reduction also keeps a sample to the image and to each component, and is 1 for a palette.
    A tile holds the sub-sampled samples whose position is in it, and the first column or row of the next tile can be
    pixels that they cover: `Jpeg2000TileEdges` keeps the last samples of the tiles that precede such an edge, and the row
    writer writes these pixels once every tile is decoded (OpenJPEG assembles whole components before it converts them, to
    the same pixels). A component without any sample is neutral. A region is the output
    window, an area of the reference grid at the decoded resolution: the tiles that have no pixel of it are skipped
    (`OnTile`), and `Jpeg2000RegionPlan` computes, from the top level down, the samples `Jpeg2000RowWriter` reads, the area
    each level is rebuilt on (what the level above needs, widened by the number of lifting steps of the filter, 2 or 4,
    so that the error of the symmetric extension at an inner edge never reaches what is kept) and the coefficients of each
    sub-band those areas need. The code-blocks that do not reach them are not decoded. A tile-component whose areas and
    coefficients hold fewer samples than its plane is rebuilt on them (`BandCoefficients`, then one level at a time
    through the kernels of `Jpeg2000Dwt`, given the bounds of the area); the others are transformed whole. Both are cut to
    `SampleArea`, the samples the row writer reads, and are bit-exact with a full decode: the kernels compute every sample
    the same way whatever the length of the signal. `ARegionHasTheSamplesOfAFullDecode` checks them,
    `ScaledDecodesAndRegionsAllocateWhatTheyProduce` the memory, and `ScaledDecodesAndRegionsAreTheOnesOfOpenJpeg` compares
    with `opj_decompress -r` and `-d` (OpenJPEG rejects a region that has no sample at the reduced resolution). On
    2026-10-31, all the decodes of 127 files (the corpus and files of the library with 0 to 10 levels), at every scale,
    with 21 regions each and 1 or 16 workers, were the ones of the previous implementation, which transformed whole tiles.
- **Region decoding** (`ImageDecodeRequest.Region`, `ImageCodec.SupportsRegionDecoding`, `ImageDecodeRequest.GetRegion`).
  The contract of every format: the image holds the part of the area that is in the image, with the pixels of a full
  decode there (`ARegionHasThePixelsOfTheFullDecodeInThatArea` of each codec compares every frame of several areas with a
  crop of the full decode, 1 and 16 workers), an area outside the image is an `UnsupportedImageFeatureException`, and
  what a region skips is not validated (`OnlyThe...ThatARegion...AreRead/Decoded`). TIFF (`TiffBlockWindow`): only the
  strips or tiles of the window are read, by one worker or by `TiffBlockWorkers` (a batch is the next blocks of the
  window), the band of tiles starts at the first column of tiles of the window, and `TiffRowExpander` expands rows of the
  width of the area from the byte that holds its first pixel (8 pixels of packed samples are whole bytes); without a
  region the path is the full decode. HEIF (`HeifGridWindow`, `HeifDecodeObserver.GetOutputArea`): the region is applied to
  the clean aperture, and a grid decodes the tiles that the area meets widened by 2 pixels (the chroma upsampling reads
  one chroma sample on each side), into planes that hold these tiles only; the converter is given the size of what they
  cover, so its edge replication only touches pixels outside the area. The alpha plane shares the window only when it is
  a grid of the same layout. Images that are not grids, derived images and sequences are decoded whole, and only the area
  is converted. The HEIC path by rows of tiles (`DecodeGridByTileRows`) is not used for a region. JPEG (`JpegDecoder._window`, in
  pixels of the scaled frame: floor/ceil of the area divided by the scale): the sink has the size of the window, the band
  writers (`JpegBandWriter`) write only its rows and slice the upsampled component rows to its columns (the color
  conversions are per pixel), and `JpegFrameComponent.SetTransformWindow` restricts the inverse DCT (inline in the scan
  decoders and in `JpegReconstruction.TransformMcuRow`) to the MCU rows of its bands and one more on each side, and to the
  block columns its upsampling reads (one plane sample of margin). The planes outside keep stale samples, which only reach
  columns that are cut away. A sequential scan ends after the MCU rows the window needs (`JpegScanDecoder.EndAfterRows`):
  its remaining data and restart markers are skipped. Lossless, JPEG-LS and hierarchical frames only use the writer
  window. Mutating the margins fails `ARegionHasThePixelsOfTheDecodeOfTheWholeImage`.
- **JPEG XL scaled decoding** (`JpegXlDecoder`, `JpegXlFrameDecoder.DecodeLfImage`, `JpegXlFrameRenderer.RenderLfImage`):
  only 1/8, from the LF image (`JpegXlVarDctDecoder.DetachLf` after `FinishLf`), for a still image without extra channels
  whose first frame is the only, displayed, full-image VarDCT 4:4:4 frame without patches/splines/noise/upsampling/LF frame
  and without blending. The sink is created in `OnFrame` (not `OnHeaderComplete`) while that is undecided; readers decode
  at full resolution. The fuzz oracle checks that a 1x1 `TargetSize` decode succeeds whenever the full one does.
- **TIFF pyramids** (`TiffResolutionLevels`): `TiffCodec.SupportsScaledDecoding` is true, and a scaled request of
  `Image.Load` looks for the reduced-resolution images of the first page (its `SubIFDs`, then the following directories of
  the chain while they are reduced-resolution images, at most 32 each), resolves them, keeps those whose size is a
  power-of-two reduction of the page (floor or ceil per dimension) with the same pixel format, color model and alpha, and
  decodes the chosen one with the metadata of the page (`TiffPageDecoder.Decode(..., metadata)`). Directories that fail to
  read or resolve are skipped. Collection entries still go through `ForFullResolution`. The test builder writes SubIFDs from
  `TiffPageSpec.SubPages`; the directories of the levels that are not decoded are released before the decoding; the fuzz oracle checks `CheckTiffTargetSize` on the pyramid seeds.
- **TIFF** (`Internals/Codecs/Tiff`). `TiffPage` resolves and validates a directory without reading a pixel, so every
  rejection also comes from `Identify`, except the ones of the compressed data. The entries of a `TiffDirectory` and the
  tables of the blocks of its page (`ReadTable`) are charged to the scope until the directory is disposed: whoever reads a
  directory disposes it when nothing retains it or its page anymore (the collection reader when it is disposed, a
  `DngDocument` with all of its directories, a `DngRawImage` with its document). What else a page retains goes through
  `TiffDirectory.Retain` or `ChargeRetained`: every page of a document can point at the same JPEG header or tables, so a
  collection keeps one copy per place of the file (`TiffSharedValues`). `TiffBlockReader` turns a strip or a
  tile into rows of samples (fill order, compression, predictor, YCbCr data units) and `TiffRowExpander` turns the rows
  into pixels (packed samples, palette, inks). The decompressed size of a block is always known first: a decompressor
  fills a buffer of that size, it never grows one, and it never repairs data. LZW, PackBits and the CCITT compressions
  are written from TIFF 6.0 and ITU-T T.4 and T.6; the code words of `TiffCcittCodes` are transcribed from the
  recommendations, and the tests compare strips with code words spelled out from the same tables. A JPEG strip is
  decoded by `JpegDecoder` given a `JpegSampleReceiver` and written by the session of `JpegEncoderCodec`: there is no
  second JPEG implementation, and the page says what the components are. `BitsPerSample` is the precision of the
  datastreams of a JPEG page (8 bits, 12 bits, or 8 to 16 bits when they are lossless): the decoder of a datastream
  tells its precision (`JpegSampleReceiver.OnFrame`) and hands over its samples of more than 8 bits scaled to 16 bits
  (`OnDeepRow`), so a decoded block holds samples of `TiffPage.DecodedBitsPerSample` bits, in the byte order of the
  file like the other 16-bit samples. The layouts of `TiffEncoder` store a page
  exactly or reject it before writing anything of it (`TiffDocumentWriter.PreparePage`): no setting makes them lossy.
  Signed samples become unsigned in the block reader (`TiffBlockReader.ToUnsigned` flips the sign bit: the documented
  offset of half of the range), so nothing after it knows about them. Floating-point samples stay in the byte order of
  the file through the block reader (the floating-point predictor, `UndoFloatingPointDifferencing`, rebuilds them so)
  and become `RgbaHalf` or `RgbaFloat` in `TiffRowExpander`.
  `Predictor` is read only for LZW and Deflate, which it is a part of; the tag means nothing with another compression. A
  collection keeps a page whose resolution throws `UnsupportedImageFeatureException` as an entry
  (`ImageCollectionEntry.UnsupportedFeature`), unless no page is supported. The planes are interleaved by
  `TiffPlaneInterleaver` and YCbCr rows converted by `TiffYCbCrConverter`, whose vectorized kernels (`TiffYCbCrKernels`)
  give the values of `ConvertScalar`, the documented definition, for every input. The predictor of TIFF Technical Note 3 orders the bytes most
  significant first whatever the byte order of the file; on a little-endian computer, `tiffcp -B` of libtiff 4.7.0
  writes big-endian pages that libtiff and GDAL read back with the bytes of each sample swapped, so a big-endian oracle
  file comes from GDAL, which reads and writes them consistently.
  A page of separate planes (`TiffPage.IsPlanar`) has blocks of one sample per pixel (`BlockSamplesPerPixel`), each
  predicted on its own; the decoder reads the blocks of the planes of one place together (`TiffPage.GetBlockIndex`, also
  the order of `TiffBlockWorkers`) and interleaves them into chunky rows (`TiffPageDecoder.Interleave`), so the expander
  never sees planes. Planar YCbCr data goes through the same path once
  the chroma planes are replicated to the size of the luma one (`TiffBlockReader.Upsample`); only JPEG-compressed planes are
  rejected. The writer serializes blocks
  (`TiffDocumentWriter.FillBlock`): the rows of a strip, or a tile cut from a band of the rows of its row of tiles and
  padded with zero samples; the predictors (`ApplyPredictor`) then work on each row of the block. With
  `TiffEncoder.SeparatePlanes`, the blocks are those of the first plane, then of the next ones (`PageState.Planes`), each
  cut from the chunky rows (`ExtractPlane`) and predicted with one sample per pixel; a page of one sample is written as
  chunky, because ImageMagick 7.1.2 ignores `WhiteIsZero` and the color map of a one-sample page in separate planes. The
  directory of an uncompressed page precedes its blocks (`WriteDirectoryFirst`: their lengths are known) and the header
  already points to it, so a one-page uncompressed document needs no patch and goes to non-seekable streams
  (`ImageOutputCapabilities`, `ImageCollectionWriterCore.Validate`); every other page is patched. The directories
  are padded to even offsets (TIFF 6.0, section 2: "must begin on a word boundary"), and to multiples of 8 in a BigTIFF,
  whose out-of-line values all start at multiples of 8 ("All values must begin at an 8-byte-aligned address"; libtiff 4.7.2
  only aligns them on words): `AlignDirectory` and `GetValuesStart`. Default settings must keep writing the same bytes.
- **OpenEXR** (`Internals/Codecs/Exr`). The structure parser reads the header (validated whole by `ExrHeader.Complete`,
  so that `Identify` reports every rejection), the offset table, then the chunks in the order of their offsets: the input
  is read forward only, and a chunk must start at its offset, carry its own coordinates and end before the next one.
  `ExrDecoder` decompresses each chunk of the full-resolution image (`ExrChunkDecompressor`) and writes its samples in
  place in the rows of the frame (a tile covers part of a row), only the lines and columns inside the image window
  (`ExrHeader.ImageWindow`: the display window, or the data window with `OpenExrWindowMode.DataWindow`). With a layer
  (`OpenExrDecodingOptions.Layer`), `ExrHeader.ResolveRoles` gives the other channels the role `Ignored`: they are
  decompressed with the chunk and skipped, line by line, since a scan-line channel that is ignored may be sub-sampled.
  These passes are charged to the `WorkBudget` beyond 128 units per pixel (`ChargeIgnoredChannels`: nothing unless a chunk
  is narrower than a sixteenth of the number of ignored channels). The header charges 64 bytes per attribute and channel
  and 512 per part to `MaxMetadataBytes` on top of the values, since empty ones cost memory too. The limits only apply to
  the selected level, so `ExrHeader.SelectLevel` checks first that the full-resolution window fits in integers.
  The options live on `ImageConfiguration` so that `Identify`, loads, readers and collections report the same image; a
  layer never falls back to another one. When the frame is not in the source layout, it decodes
  into a staging image and converts it at the end (`Image.PrepareConversion`: a tone mapping needs the peak of the whole
  image). The compressions cite the sections of `ExrCompression.md`; they are bit-exact with OpenEXR, PXR24 and B44
  included (their loss happens when the file is written). The B44 table of pLinear channels is computed from
  `Math.Log` in single precision and pinned by a hash (`ExrCompressionTests`). The encoder writes scan lines or tiles, and
  patches the offset table once the chunks are written (seekable destination) unless the chunks are not compressed. Its
  chunks are numbered in file order (`ExrEncoderCodec.GetChunk`: levels in table order, rows of chunks from the top, or
  from the bottom for `DECREASING_Y`; a scan-line image is one level of one column), and the offset table is always in
  table order. The levels below the full resolution are generated before their first chunk (`PrepareLevel`, an area
  average of the samples the file stores for the previous level, in double precision, rounded to the sample type) into four buffers rented with the session:
  a level stays while the levels generated from it are written. The lossy encoders are written from the same
  description: PXR24 (`ExrPxr24.Encode`, section 6), B44 (`ExrB44.Encode`, section 7, the pLinear table E pinned by a
  hash), and DWA (`ExrDwaEncoder`, section 8.14: the default rules, an orthonormal forward DCT in double precision, the
  simple quantization of step 7, Huffman AC symbols but deflate for DWAA tiles as OpenEXR does). Every lossy output is
  decoded by OpenEXR to the samples the library decodes (`ExrInteropTests`), since both decoders are exact.
  The common layouts (one HALF channel per color, a HALF alpha or none, no sub-sampled channel) are written to the
  pixels and read from them by `ExrLineKernels` in vectors (exact half conversions; the division by alpha and the
  product by the stored alpha give the bits of the scalar double-precision forms). Opaque half samples requested as
  `RgbaFloat` are converted straight from the planes of the chunk (`ExrLineKernels.WriteOpaqueFloatPixels`); a block with a
  sample that is not finite goes through the half pixels and `PixelConverter`, which decide the bits of the NaN values.
  `ExrPredictor.Decode` sums and interleaves the two halves in one pass: the sum of the first half gives the last even byte,
  which the odd bytes start from, and the input is left with unspecified bytes. When the data window covers the image and no
  color is missing (`ExrDecoder.WritesEveryPixel`), the frame and the staging image are not zeroed: a new way to skip samples
  must keep that condition true (`PixelsDoNotDependOnTheContentOfThePooledBuffers` decodes into dirty buffers). The first
  level of `ExrWavelet` has vector paths, and the PIZ Huffman decoder reads the codes of its lookup table from a 64-bit bit
  buffer (`DecodeTableCodes`). Each vector path keeps its scalar reference (`VectorizedKernelTests`).
  A multi-part file is decoded from the part `OpenExrDecodingOptions.Part` names: the parser reads every header (the
  other parts are checked by `ExrHeader.CompleteOtherPart`, for their chunk counts), skips the offset tables of the other
  parts, and their chunks as bytes between two chunks of the part; a chunk starts with its part number. Deep data
  (section 1.6 of `ExrCompression.md`) are decoded one chunk at a time on the calling thread (no workers: their sizes are
  only known from the chunk) and flattened by `ExrDeepPixels` as OpenEXR flattens one source (section 1.7: stored order,
  single precision, until alpha reaches 1). DWAA and DWAB (`ExrDwa`, section 8) reuse the PIZ Huffman decoder and are
  bit-exact with the scalar build of OpenEXR (the reference tools are built that way); their perceptual table is pinned by
  a hash. ZSTD (`ExrZstd`, section 13) wraps a fully managed Zstandard decoder written from RFC 8878
  (`Internals/Compression/ZstdDecoder`, with the XXH64 checksum). Meziantou.Framework.Geo.GeoParquet compiles these two
  files too, before .NET 11 (`MEZIANTOU_FRAMEWORK_IMAGING` picks the namespace): keep them free of Imaging types. HTJ2K256 and HTJ2K32 (section 14) are decoded by `ExrHtj2k`, a
  `Jpeg2000DecodeObserver` of embedded codestreams (`allowNonLinearity`: the Part 2 capability bit is accepted when NLT is
  its only extension) that applies the type 3 NLT (binary complement) to 16-bit signed components and writes the chunk
  layout; its codestream has a component per channel of the part, ignored ones included, so the bound on the components of an
  image does not apply (`Jpeg2000FeaturePolicy.EnsureSupported`), and the tiles of a codestream of several tiles are charged to
  the `WorkBudget` (OpenEXR writes one). FLOAT and UINT channels are rejected with the header (32-bit components need a 64-bit block decoder path), and
  LJ2K too (irreversible colors and OpenJPH's type 4 NLT table, not bit-exact).
  `MetadataWritePlan` treats OpenEXR as linear light only (`FormatCapabilities.LinearOnly`): an sRGB label is metadata
  the format cannot store. Chromaticities without a CICP code point are labeled with a profile of `LinearColorProfile`,
  gray for a luminance image (RGB when color pixels are requested): its description holds the values, and the encoder
  stores them again (`MetadataWritePlan.Chromaticities`) when the profile is, byte for byte, the one they give. An encoder
  that gets gray floating-point pixels as color ones gets the RGB profile of the same chromaticities.
- **Radiance HDR** (`Internals/Codecs/Radiance`). Written from the Radiance file format documentation ("Picture File
  Format") and "Real Pixels" (Graphics Gems II). The structure parser reads the header lines (every byte charged to
  `MaxMetadataBytes` as it arrives, so a line without line feed reaches the limit), the resolution string and the
  scanlines, each flat, old or new run-length encoded, into one scanline buffer; the decoder places a scanline where
  its orientation puts it (a row or a column, from either end), in the frame or in a staging image when a conversion is
  requested. A mantissa is read as the middle of its interval, `(m + 0.5) × 2^(e - 136)` (the reference routines of
  Radiance; FFmpeg and Apple ImageIO read `m × 2^(e - 136)`, and the corpus and interop tests require exactly that
  difference), exact in single precision. The encoder truncates each color into its interval exactly
  (`RadianceFormat.FromColor`, a scaling by a power of two), so a decoded image encodes back to the same bytes (the
  fuzz target checks it). Header variables are metadata: one that cannot be read is skipped, never an error.
  XYZE is identified and rejected by a load, since converting XYZ to RGB would be an implicit color conversion.
  `MetadataWritePlan` treats it as linear light only, like OpenEXR, with the same profiles of `LinearColorProfile`. A file
  without `PRIMARIES` is labeled linear sRGB, not with the standard primaries of the format, which only its own tools use:
  FFmpeg and OpenImageIO write sRGB primaries without the variable, and OpenImageIO, ImageMagick and Apple ImageIO read
  them so. Explicit standard primaries (`ra_xyze -r` writes them) are a profile.
- **PSD** (`Internals/Codecs/Psd`). Written from the Adobe Photoshop File Formats Specification. Only the composite image (the image data section, written with "Maximize Compatibility") is decoded; the layer
  section is skipped, and a version info resource (1057) without real merged data is `UnsupportedImageFeatureException`
  (`No composite image`) from a load. `PsdStructureParser` walks the header, the color mode data (the color table of an
  indexed image; the duotone specification is skipped), the image resources (1005, 1039, 1047, 1057, 1058, 1060 read,
  their bytes charged to `MaxMetadataBytes` first; the others skipped), the layer and mask information up to the layer
  count, then the image data, raw, PackBits (strict: a row gives exactly its bytes from exactly its stored count) or ZIP
  (one zlib datastream of every channel through `PngZlibInflater`, strict on the length and the checksum, with the
  prediction of the depth; no reader but `psd-tools` reads it, ImageMagick and FFmpeg reject it).
  Version 2 (PSB) has 8-byte section lengths, 4-byte row counts and 8-byte lengths for the tagged blocks of
  `PsdFormat.HasLargeLength`. The header walk stops at the layer count; a full scan decompresses every row. A negative layer count, in the layer info
  or in the `Lr16`/`Lr32`/`Layr` block after the global layer mask info (16 and 32-bit documents), makes the first channel
  after the color channels the alpha of the composite ("merged alpha"), and so does an `Mtrn`, `Mt16` or `Mt32` block
  ("Saving Merged Transparency") before that count, whatever the count, as ImageMagick, psd-tools and Apple ImageIO read it
  (the blocks after the layer count are not read, by ImageMagick neither); the other extra channels (selections, spot
  colors) are skipped. The tagged blocks are padded to 4 bytes, which their length does not count and the specification
  does not say: `PsdStructureParser` skips the padding when the next block does not start right after the data. The channels are stored one after the other, so `PsdDecoder` gathers them into a staging image of
  the stored samples (about one extra copy of the image, charged to the allocation scope) and converts the rows at the
  end. With alpha, the colors are stored matted over white: the decoder un-mattes them,
  `round((s × max − w × (max − α)) / α)` clipped to [0, max] (the stored samples where α is 0, as ImageMagick keeps them; floats `(s − (1 − α)) / α`, not clipped),
  `w` being the largest sample (no ink for the inverted CMYK samples), 128 for a* and b*. CMYK is loaded as inks
  (`Cmyk32`/`Cmyk64`) or through `CmykConversion`, Lab (8 bits) only through `CieLabConversion`, as for TIFF.
  Multichannel, 32-bit CMYK, 16 and 32-bit Lab and 32-bit duotone are rejected from the header, `Identify` included.
  `PsdEncoderCodec` writes flat documents (gray, RGB, CMYK inverted; 8, 16, 32 bits; raw or PackBits through
  `TiffPackBits`, PSB on request or above 30,000 pixels). An image with transparency is written with a layer: the negative layer
  count is the flag of the merged alpha that every reader knows, so one layer holds the image (in `Lr16`/`Lr32` for 16/32 bits, as
  Photoshop), the composite matted over white, the layer exact. `ValidateFrame` compresses every row of every plane once
  to know the lengths the row tables and the layer record give first (no seekable destination, no copy of the image).
  Oracles: `psd-tools dump` (composite and layer samples) and ImageMagick (composite and layer; it does not un-matte gray
  composites).
- **DNG** (`Internals/Codecs/Dng`). Written from the DNG specification 1.7.1.0, never from LibRaw, dcraw, rawspeed or
  the DNG SDK. DNG shares the signature of TIFF, so it has no codec of its own: `TiffCodec` reads the first directory and
  hands a file with `DNGVersion` to `DngDecoder` (results of `ImageFormat.Dng`; `GetDetectedFormat` tells DNG when the
  prefix holds that directory). The TIFF reader is reused, never duplicated: `TiffPage.ResolveDngRaw` resolves the raw
  IFD (CFA and LinearRaw, packed 9 to 15-bit samples, the X2/X4 predictors, tiles of any size, compressions 34892 and
  52546), `TiffBlockReader` decompresses its blocks, and a lossless JPEG block whose frame has another shape or two
  components is read as a sequence of samples (`JpegSampleReceiver.ReceivesStoredSamples`: unscaled, never color
  converted). JPEG XL tiles go through `JpegXlCodec` with `ImageCodecContext.ForEmbeddedDatastream` (the scope of the
  file, a tracker of their own). `DngPipeline` creates the stages (stored values, linear values, demosaicing), single precision computed in
  double, as a chain of `DngRowSource`: a stage computes bands of rows (`DngPlanes` windows) from the first one to the last
  one when the next stage asks for them, and keeps the rows the next one still needs, so an image is rendered with 16 bytes
  per pixel (its `RgbaFloat` pixels) and a few bands. An opcode that computes a sample from itself is a pass over the
  bands (`DngOpcodePass`), so it must loop over the rows that are held only, and a warp is a stage whose source rows come from
  interval arithmetic (`GetSourceRows`); FixBadPixels and several warps in a list hold the whole image (`DngOpcodeList.AddTo`).
  A tone mapping needs the peak first: stage 2 (CFA) or 3 (linear raw data) is held and the end of the pipeline runs twice.
  Never hold a whole stage otherwise: `MaxLiveAllocationBytes` leaves room for 24 megapixels only that way. The camera
  values are clipped to the neutral of the white balance before the color matrix, as the DNG SDK does (after the demosaicing
  and opcode list 3; with four colors, the neutral is computed from the white that `AsShotNeutral` selects). To compare a
  color computation with `dng_validate`, use flat patches or its stage 3 (`-3`), which no demosaicing difference hides; `DngOpcodeList` and `DngColorProfile` document the choices the
  specification leaves open, and `ReferenceDng` of the test harness mirrors them: the corpus compares the two exactly,
  so a change of a stage changes both, and the generator (`DngCorpus.cs`) is rerun. An opcode costs a few bytes and may
  process the whole image: the samples each one touches, weighted by their cost, are charged to the `WorkBudget`
  beyond two passes of the image per kind of opcode and list, which no camera reaches. The opcodes work on the whole raw
  image, so the pixels outside the frame are credited to the budget too (`DngDecoder`, `DngRawImage`). A directory or a tag value is never
  charged twice (`TiffDirectory.CachesValues`): reads of a seekable stream are charged to the encoded-byte limit one by
  one, and a tag read again is read without a charge, into a buffer of the scope (no copy is kept). The canvas limits apply to the stored raw image, which the default crop makes smaller. Oracles: `dng_validate`
  of the DNG SDK (stages 1 and 2 exact; its rendering, with the identity `ProfileToneCurve` and `DefaultBlackRender` 1
  of the scenes, within a tolerance, the demosaicing differing) and LibRaw `unprocessed_raw` (stored samples).
  `DngEncoderCodec` writes linear raw data only: `DngRawImage` gives no camera profile, so a CFA mosaic cannot be written
  back faithfully. The camera space is linear BT.709 (`ColorMatrix1` and `ForwardMatrix1` from `DngColorProfile`'s own
  matrices, so the decoder renders the image back), sRGB samples are stored as they are with a `LinearizationTable`,
  floats above 1 get an integer `WhiteLevel` and the matching `BaselineExposure`, and lossless JPEG tiles go through
  `JpegEncoderCodec` (one tile image, never larger than the image: LibRaw misreads wider tiles). The directory follows the
  data (seekable destination). Oracles: `dng_validate` (no warning, stages 1 and 2, its rendering within 0.003 of sRGB)
  and LibRaw `dcraw_emu -4 -o 0` (linear values; no float DNG, a gain of its own on monochrome data).
- **ICO and CUR** (`Internals/Codecs/Ico`). Entries may share a payload: the chunks before the image data of a PNG
  payload are walked once per offset (`IcoPngChunkProbe`), in blocks of 512 bytes. Overlapping payloads that start at
  different offsets are walked again, so each block is charged to the `WorkBudget`.
- **DDS** (`Internals/Codecs/Dds`, read only). `DdsHeader` validates the headers and computes the size and the offset of
  every surface (never from `dwPitchOrLinearSize`, which strict mode only checks against them); `DdsPixelLayout` resolves
  the pixel format to the lossless representation it decodes to; `DdsRowDecoder` turns a stored row (of pixels or of
  4x4 blocks) into rows of `DdsPixelLayout.SourcePixelFormat`. A load and a full identification read the headers and the
  first surface only; `DdsCollectionReader` lists every surface (`ImageCollectionKind.TextureSurfaces`) and decodes one
  by giving the parser the headers followed by that surface. The block decoders (`Internals/Codecs/BlockCompression`:
  `BlockDecoder`, `BptcTables`) are independent of the container: DDS and KTX 2.0 (`Ktx2BcnBlocks`) use them. They
  follow the Khronos Data Format Specification 1.3.1; the BPTC tables were extracted from its text by a script and checked against each other
  (the bit layouts of the BC6H modes against Tables 123 and 124). The decoders of BC7, BC6H and UASTC read the fields of a
  block as runs of bits and interpolate a texel or a row per vector; the tests compare them, in every mode, with decoders
  written bit by bit. BC7 and BC6H are exact; BC1 to BC5 are rounded once
  from the real numbers of the specification (8 bits, halves up; multiples of 1/127 for the signed formats, as
  DirectXTex rounds them). Writing: see "Texture encoders" below.
- **Texture encoders** (`DdsEncoder`, `Ktx2Encoder`; `Internals/Codecs/Textures`, `DdsTextureWriter`,
  `Ktx2TextureWriter`; block encoders in `Internals/Codecs/BlockCompression`: `S3tcBlockEncoder`, `Bc7BlockEncoder`,
  `Bc6HBlockEncoder`, `Etc2BlockEncoder`/`EacBlockEncoder`, `AstcBlockEncoder`). Written from the specifications (the
  same sections as the decoders), never from DirectXTex, bc7enc, etcpak, astcenc or basisu. Decisions to keep:
  - The block encoders are deterministic (CI pins the SHA-256 of their output per format and level): integer decisions,
    scalar IEEE arithmetic, no `Math.Pow`/`Exp`/`Log`, no width-dependent vector reductions, deterministic ties. Every
    candidate is scored by decoding it as the decoder of the library does. Two levels (`TextureCompressionQuality`):
    keep `Fast` a single good attempt and `Thorough` bounded (seconds for 1024x1024, not minutes).
  - The containers encode every surface into buffers charged to the scope before writing (DDS and KTX 2.0 give the
    sizes of every level first, KTX stores the levels from the smallest); `TextureSurfaceEncoder` encodes one row of
    blocks per step, generating each mip level from the previous one (`TextureMipmaps`: exact-area box, alpha-weighted,
    linear light for sRGB integer samples, with the rational sRGB function of `LinearRgbLoader` and a search for the
    inverse, so no libm). Edge blocks repeat the last row and column.
  - The default limits must allow an 8192x8192 `Rgba32` texture with its mipmaps, so nothing is copied without need:
    `TexturePixels` reads the rows of the frame when its format is a working format (halves stay halves:
    `TexturePrecision.Half`), and a generated level whose working samples are the texels of the format gives its buffer to
    the encoder. `TextureMipmaps.DownsampleEvenSize` (2x2 texels, vectorized) does the additions of `DownsampleAreas` in
    the same order, so their results are the same bits; `DownsampleAreas`, `SearchByte` and `SearchWord` are the references
    of the tests.
  - With several workers, a block-compressed surface of 65,536 texels or more is encoded one level per step, by rows of
    blocks (`RowBands.RunParallelInItemOrder`); the uncompressed formats stay sequential (they are copies).
  - Losses need settings, checked before anything is written (`TextureValidation`): `AllowBitDepthReduction` when the
    pixels have more bits than the format (halves keep 11 bits of integers), `AllowChannelReduction` for the channels the
    format lacks, and values outside the range of a floating-point or signed format are rejected, never clamped. The
    block encoders themselves clamp anything (NaN, infinities) so that the fuzz target can feed them any bytes.
  - KTX 2.0 picks `_SRGB` or `_UNORM` from the transfer function of the image; DDS exposes the DXGI formats (`_SRGB`
    explicit). The DFD bounds are those of KTX-Software 4.4 (`ktx create --raw` dumps: unsigned 0..2^n-1 or all ones,
    signed 0x80000000..0x7FFFFFFF, floats -1.0..1.0, BC6H UF 0..1.0); `bytesPlane0` stays the block size under
    supercompression. One-channel KTX formats get `KTXswizzle` `rrr1`.
  - Oracles (`TextureEncoderInteropTests`): `ktx validate --warnings-as-errors` for every KTX format, `ktx extract` and
    `astcenc -dh` for ASTC, Apple ImageIO for ETC2/EAC (it ignores `KTXswizzle`), `oiiotool --dumpdata` for DDS. OpenImageIO
    3.2 reads neither R16G16B16A16, R32G32B32A32_FLOAT (in either header) nor the BC4S/BC5S FourCCs or DXGI codes, and
    prints 8-bit codes (R16 reduced to 8 bits); those formats are checked against the decoder only.
- **DPX and Cineon** (`Internals/Codecs/Dpx`, `Internals/Codecs/Cineon`, `RawRowDecoder`). Written from SMPTE ST 268:2014
  (a free PDF of SMPTE's document library) and the Cineon 4.5 draft. Both are a fixed header then raw lines: the
  structure parsers read the header (DPX: 1,664 bytes, then the industry-specific headers when the data start after byte
  2,048; Cineon: 1,024 bytes, then the motion-picture section), skip to the data and read one stored line at a time;
  `DpxRowReader`/`CineonRowReader` unpack it into the source layout, and `RawRowDecoder` hands it to the sink (floats
  through a staging image converted at the end, so that truncation is reported before a conversion rejects a sample).
  The standard leaves the layout of components in words ambiguous (its figures put datum 0 in the low bits, Table 1 says
  blue comes first, every writer stores red first): the rules are what FFmpeg, ImageMagick and OpenImageIO agree on, and
  each one is a fixture cross-checked with the three tools (see the generator below). Keep these findings:
  - Lines start on a 32-bit word at every depth (Table 3C); OpenImageIO pads no 8/12/16-bit line, ImageMagick no 12/16-bit
    one, FFmpeg pads them all. 10-bit filled words put the first component at the top for multi-component elements and at
    the bottom for single-component ones; packed 10/12-bit and 1-bit data are LSB-first bit streams (ImageMagick reads
    1-bit MSB-first, against the standard). No tool reads run-length encoding: it is rejected, not implemented.
  - Samples load as stored, scaled with `(v × 65535 + max / 2) / max` (OpenImageIO uses bit replication, which differs by
    one at most: the generator recovers its codes with a shift). The transfer is a label: only linear (2) and the
    BT.709/BT.601 pairs of Tables 5A/5B map to `ColorTransferFunction.Linear` or a CICP description (linear BT.601 to
    both, as FFmpeg reads it: linear, bt470bg or smpte170m primaries); printing density is never converted (no
    log-to-linear helper exists).
  - Cineon 8/16-bit samples are streams whatever the cell (ImageMagick, OpenImageIO and Blender read them so), but lines
    end on a cell boundary (ImageMagick writes it for 8 bits only, and no tool reads it for 16 bits; OpenImageIO does not
    skip it). Note 1 of the draft says one pixel per cell: `CineonStructureParser.UsesPixelCells` reads such a file when
    the declared total size is exactly that of the cells and not of the stream. The total size of ImageMagick is
    4 × width × height + 8,192 or + the data offset, whatever the depth: its files (designators 0, 0, 0) are always streams.
  - Every tool ignores the Cineon designators but OpenImageIO, which names the channels with them. ImageMagick writes 0, 0,
    0 (a bug) and Blender 0, 1, 2 for RGB, GraphicsMagick 1, 2, 3: only the sets of the universal metric that contradict
    the order red, green, blue are rejected. One channel is gray, except the colors of the universal metric (1 to 6), which are rejected (#5723).
  - The Cineon motion-picture section exists when its declared length says so (Blender writes 0). Inconsistent lengths only
    mean that it is not read: the image data have their own offset.
  - Only the first DPX image element is decoded. The encoder writes one element at offset 8,192, 10/12 bits filled with
    method A, and ignores `DpxHeader`.
  - `CineonEncoderCodec` writes big-endian packing 5 (10-bit RGB one pixel per left-justified word, gray three per word
    from the top) and 8/16 bits as streams padded to a word: packing 5 for gray, whose cells are full, and packing 0 with
    the end-of-line padding for RGB (0x85 describes the same bytes, but Blender rejects it). It copies `CineonHeader`
    (carried by `MetadataWritePlan.CineonHeader`), scaling the code values of the ranges with the samples. ImageMagick reads gray 10-bit words from the bottom and converts Cineon from log
    unless the colorspace is set (`sRGB`, `Gray` for one channel); FFmpeg has no Cineon decoder (its `.cin` is Delphine
    CIN). Encoders that store separate components share `ComponentRowReader`.
- **JPEG XR** (`Internals/Codecs/JpegXr`). Written from ITU-T T.832 (06/2019) and ported in part from jxrlib (BSD
  2-Clause; the ported files name their source). The container is a TIFF directory (`TiffDirectory`, magic `0x01BC`), so the codec
  needs random access. `JpegXrCodestreamDecoder` keeps a window of macroblock rows, except that the frequency order needs
  every band of a tile; `JpegXrMacroblockDecoder` and `JpegXrMacroblockEncoder` share the adaptive models
  (`JpegXrTileContext`), and `JpegXrTransform` has each step of the transform next to its exact inverse.
  - The references are `JxrDecApp` (lossless and lossy, exact) and WIC on Windows (exact, except the chroma interpolation,
    which the standard leaves to the decoder). Known defects of jxrlib, which the library does not copy: one unit of rounding
    for a lossy alpha plane in the codestream, half-precision overflows that wrap, a crash on 5-5-5 and 5-6-5 files without chroma,
    a length of the alpha codestream that is the position of its end (the only length past the end of the file that is accepted), and a wrong
    number of samples in the TIFF output of CMYK files.
  - `Quality` uses the quantizers of `JpegXrQualityTable`, calibrated against `JpegEncoder` on photographs with
    `ImageSimilarity`: the scale of `JxrEncApp` is another one.
  - Entropy decoding dominates: `ReadRefinement` (the flexbits, a third of a lossless decoding) has no branch on the
    signs, which are random. Only the color transform, the scaling and the packing of the rows have vector paths.
  - WIC needs the IMAGE_WIDTH and IMAGE_HEIGHT tags, which the library does not read.
  - The samples of a quantized half or single-precision plane are limited to the largest finite number (T.832 and jxrlib give
    NaN or infinity next to it); a lossless plane keeps every bit pattern (`JpegXrPlaneHeader.IsLossless`).
  - `JpegXrFormat.IsDescriptiveTag` is the single list of the EXIF tags that the first directory holds, for the reader and the writer.
- **KTX 2.0** (`Internals/Codecs/Ktx2`). Written from the KTX File Format Specification 2.0 (revision 4), the
  Khronos Data Format Specification 1.4 (sections 5, 21 to 23 and 25) and Appendices C and D of the KTX specification
  (BasisLZ), never from KTX-Software, astcenc or basisu. A random-access container, like TIFF and ICO
  (`RequiresRandomAccess`): `Ktx2Texture.Read` validates the whole structure (sections located by the index and checked
  against each other, the levels from the smallest one, the data format descriptor against the samples of
  `Ktx2VkFormats`, the key/value data) before any texel is read; `Ktx2CollectionReader` gives the subresources
  (`ImageCollectionKind.TextureSurfaces`, ordered layer, face, level, slice) and `Image.Load` the first one, or the layers of a
  `KTXanimData` animation. The block decoders are per format (`Etc2BlockDecoder`, `AstcBlockDecoder`,
  `UastcBlockDecoder`, `Etc1SIndices`); BC1 to BC7 reuse the `BlockDecoder` of DDS through `Ktx2BcnBlocks`, which only
  lays the texels out by the rules of KTX (BC4 red, BC5 red and green, `BC1_RGB` opaque). Decisions to keep:
  - The channels a format lacks are 0 and alpha 1, then `KTXswizzle` applies (section 5.4): an `R8` texture is red, a
    luminance texture is gray only with `rrr1`. `Ktx2Output` folds the green channel that UASTC RRRG and ETC1S RRR+GGG
    store in alpha into the mapping.
  - ASTC UNORM decodes to halves (decode_float16, the default of KTX section 5.7), to 8 bits with `KTXastcDecodeMode`
    `unorm8`; sRGB to 8 bits; SFLOAT to halves. The error color (illegal blocks, HDR data in an LDR format) and the
    reserved UASTC mode are `InvalidImageContentException`.
  - UASTC with the sRGB transfer function expands its endpoints with 0x80 (section 25.7.2.8). KTX-Software and basisu
    always use the linear expansion (basisu says so in its log): they differ by 1. The exact oracle is basisu's
    lossless transcoding to ASTC 4x4, decoded as ASTC sRGB by `ktx extract`.
  - ETC1S blocks are ETC1 blocks (section 21.1): their texels are computed from the codebooks directly, the selector
    value indexing the modifiers in the order -b, -a, +a, +b. P-frames of a video need the indices of the previous
    frame: a collection entry decodes the frames before it without pixels (charged as hidden pixels).
  - The entries of a collection share a level stream, the codebooks and the frames before a P-frame, so
    `Ktx2CollectionCache` keeps them until the collection is disposed (decoding N entries would otherwise inflate N times
    N images). It keeps every level, not the last one, since the order of the entries alternates the levels. It gives copies
    under a lock and charges a decode as if nothing was kept, so that neither the lifetime of a buffer nor a limit depends
    on the other decodes. The frames are kept at an interval that doubles when they take too much memory: any order of the
    entries stays bounded. What must be repeated is charged to a `WorkBudget` of the collection.
  - `Image.Load` inflates the whole base level for its first image, to check the length and the checksum of the stream.
  - Premultiplied alpha is rejected, never un-premultiplied. The color model 167 that basisu 2 writes for UASTC HDR
    (not in the specification) is `UnsupportedImageFeatureException`.
- `ZLibStream` reports truncation as a clean end: check that the expected number of bytes was produced.
- The PNG, OpenEXR (ZIP, ZIPS, PXR24, DWA) and TIFF (Deflate) decoders inflate with the managed `DeflateInflater`
  (see "Performance work"); the other zlib data (PNG metadata chunks, KTX 2.0, the encoders) still goes through
  `System.IO.Compression`.

## Color management

`IccColorTransform` (sample buffers), `ConvertColorProfile` (images), the decoding of CMYK samples
(`CmykConversionOptions`) and the conversions between CMYK and other pixels (`PixelConversionOptions.CmykConversion`,
`CmykColorConversion`) are the only code that applies an ICC profile; everything is under `Internals/Color`, except
`Internals/CmykColorConversion.cs`, which drives the pipelines.

- A decoder that meets CMYK samples (four-component JPEG, separated TIFF) converts its rows with the pipeline of an
  `IccColorTransform` when the request carries `CmykConversionOptions` and asks for another format than CMYK, and labels
  the image with the destination profile. Otherwise its rows are `Cmyk32`/`Cmyk64` ink amounts (0 is no ink) labeled with
  the CMYK profile, given to the sink, which converts them only with `PixelConversionOptions.CmykConversion`; an untyped
  load without `CmykConversionOptions` and a request for another format without either option throw
  `UnsupportedImageFeatureException` before allocating. An embedded profile that cannot be used is an error, never
  replaced by the assumed one.
- `Cmyk32` and `Cmyk64` are storage formats: `PixelConverter` only changes their precision and rejects every conversion
  with another format, which only `PixelConversionPlan` does (`CmykColorConversion`: an ICC pipeline when a CMYK profile
  is known, else the device formulas of `Cmyk`, through 8- or 16-bit RGB rows). The processing extensions reject them
  (`ThrowIfCmyk`, except the operations that move pixels: crop, flip, quarter turns, auto-orientation; `Image.Warp`
  rejects them after it has found that a transformation is not an exact permutation), and so does
  drawing (`DrawingSession.Begin`). Only the JPEG (`JpegCmykEncoderSession`, Adobe inverted samples) and TIFF
  (separated samples) encoders store them (`ImageEncoder.StoresCmykPixels`); the writers reject them for the others. A
  new operation or encoder must handle them or reject them before any allocation.
- `IccProfile.Cgats001CompatibleCmyk` is third-party data (CC0-1.0): `Internals/Color/BuiltInCmykProfile.g.cs` is
  transcribed from the corpus by the `icc-builtin` command of the corpus generator. Never edit it by hand.

- Written from ICC.1:2001-04 (version 2 profiles), ICC.1:2022 (version 4 profiles), ICC.2:2023 (version 5, iccMAX) and
  Adobe's published black point compensation algorithm; cite the clause in the code. Code from another color management system may be ported only
  under the license rule of "Hard constraints" (Little CMS is MIT; Argyll CMS is AGPL and stays an oracle).
- A profile is untrusted input. Validate every size against the tag before reading (64-bit arithmetic for table
  sizes), read color lookup tables in place (`ReadOnlyMemory<byte>`, no copy) so that a transform only copies
  one-dimensional curves, and allocate nothing per conversion (`PerformanceContractTests`). The one copy of a table is its decoded entries
  (`IccClutStage.Reserve`), made only for a pipeline bound to the scope of its owner (`IccPipeline.BindLookupTables`, a
  decoder or an image operation: a copy with lookup tables of its own, since a pipeline may be shared), charged before it is allocated and released with the owner
  (`ReleaseLookupTables`); when the scope refuses it, the entries stay read in place. A malformed profile is `InvalidImageContentException`; a valid profile that is not
  supported or cannot be a destination is `UnsupportedImageFeatureException`. Nothing else may escape
  (the `imaging-icc-transform` fuzz target).
- A conversion is a list of `IccStage` evaluated in `double`, one color at a time (`ColorConversionKernels.ConvertScalar`
  is the numerical reference). Both profiles meet in CIEXYZ relative to D50. A faster kernel must be bit-identical and
  proven so in `VectorizedKernelTests`. `ColorConversionKernels.Convert` converts 64 colors at a time stored by
  component (`IccStage.ApplyBatch`): the stages of matrix-based conversions loop over the colors (the matrix in vectors,
  each lane with the products and sums of the scalar stage, in the same order, without fused multiply-add), a decoded
  multilinear CMYK table (4 inputs, 3 outputs) checks its state once per batch and interpolates each color from its
  components in place (`IccClutStage.InterpolateMultilinear4`, shared with `Apply`), the others apply their scalar stage
  to each color (`ColorLookupTableBatchesMatchTheColorByColorConversion`).
- The source of `ConvertColorProfile` may be the CICP color description of an image without profile, or the `cicp`
  tag of an ICC profile of PQ or HLG samples (`IccProfile.Cicp`, whose curves only approximate the functions)
  (`CicpColorSpace`, `IccPipeline.Create(CicpColorSpace, ...)`): a `CicpDecodeStage` (the functions of
  `CicpTransfer`, Rec. ITU-T H.273 table 3), the matrix of the primaries (`CicpPrimaries`, table 2) adapted to D50 with
  the linear Bradford transform, then the destination half of the ICC pipeline. Descriptions equivalent to sRGB keep
  the built-in profiles, bit for bit. PQ and HLG samples go through `HdrToneMapStage` first (BT.2100 display light,
  then a curve of `HdrToneMappingOperator` on the largest component), and are rejected without `ToneMapping` options.
  The decimal references are `ReferenceCicpColorSpace`, `ReferenceCicpTransfer` and `ReferenceHdrToneMap`; the curves
  also have literals computed outside the library, and FFmpeg's `tonemap` filter agrees with three of them
  (`ToneMappingCurvesAreThoseOfFFmpeg`). `ResizeWorkingSpace.LinearSrgb` and `ConvolutionWorkingSpace.LinearSrgb` use
  the transfer function of the description (`Image.GetLinearLightTransfer`), whatever its primaries.
- The interpolation of color lookup tables (simplex along the main diagonal for gray, RGB and CIEXYZ inputs,
  multilinear for CIELAB and CMYK inputs), the generalized inverse of tone curves and the black point estimates are
  part of the documented numerical contract: change them only with `readme.md` and the tests.
- Tests have three independent sources: literals computed outside the library (`IccColorTransformTests`), the decimal
  reference of the harness (`ReferenceIccTransform`, `ColorConversionReferenceTests`), and colors converted by LittleCMS
  (`colorTransforms` of the corpus, `ColorConversionGoldenTests`). The reference shares the reading of the
  specification with the library: only the LittleCMS vectors and the literals catch an error of interpretation, so a
  new tag type or encoding needs one of them. Synthetic profiles are built by `Common/IccProfileBuilder.cs` of the
  corpus generator (no dependency on the library), shared with the tests through `IccTestProfiles`: add a profile
  there, then a conversion to `IccCorpus.cs`. The fixtures README lists what LittleCMS cannot judge (CMYK
  interpolation between grid points, three black point compensation cases).
- Pixels and their profile change together: `ConvertColorProfile` is transactional. No other operation converts colors.
- Device link and abstract profiles only exist in a sequence (`IccColorTransform.Create(IReadOnlyList<IccProfile>)`,
  `IccPipeline.Create(IReadOnlyList<IccProfile>, ...)`); `IccProfileModel.Create` refuses them elsewhere. The sequence
  follows the convention of other color management systems: a device profile entered with device values goes to the
  connection space, one entered from the connection space goes to its device values, so a proof lists the printer
  twice. A sequence of two device profiles must stay `IccPipeline.Create(IccProfile, IccProfile, ...)` exactly. The
  LittleCMS literals of `IccColorTransformTests` come from `cmsCreateMultiprofileTransform` (no optimization) on the
  synthetic profiles of `IccProfileBuilder`; LittleCMS computes black point compensation and absolute colorimetry per
  pair of profiles, so compare it only on sequences whose device profiles have a black black.
- `GamutMapping.ReduceChroma` is the gamut mapping of CSS Color 4 (section 13.2), as an `IccGamutMapStage` inserted
  right before the conversion of a destination from the connection space (`IccProfileModel.CreateGamutMapping`):
  exact gamut for matrix-based and CICP destinations, round trip through the colorimetric tables for table-based ones.
  `Clip` adds no stage, so the default conversions are unchanged bit for bit. The HDR clipping policy is separate
  (`HdrToneMapStage`).
- Named color profiles (`IccNamedColorReader`: the `ncl2` tag of versions 2 and 4, the `nmcl` tag array of version 5)
  are never a source or a destination of `IccColorTransform`: `IccNamedColorCollection` reads them and
  `IccNamedColorTransform` converts their colors through `IccPipeline.CreateFromNamedColors`, a sequence that starts in
  the connection space (`IccProfileModel.CreateNamedColorSource` only gives the media white point), without black point
  compensation (LittleCMS ignores it too). The CIEXYZ coordinates of `ncl2` are u1Fixed15 numbers (Table 66): LittleCMS
  2.19 and iccDEV 2.4.2.5 both scale them otherwise, so only the hand-computed values of `IccColorTransformTests` judge
  them. Version 5 colors are read at full tint, with floating-point PCS values only.
- iccMAX: `IccProfileModel` accepts version 5 profiles with a CIEXYZ or CIELAB connection space and rejects a spectral
  connection space, custom connection conditions (`c2sp`, `s2cp`) and the iccMAX-only classes as
  `UnsupportedImageFeatureException`. `TryFindLookupTable` follows ICC.2:2023 section 8.14.2 for version 5 (the `A2B3`
  and `B2A3` tags are ICC-absolute: the model converts them to and from media-relative colorimetry, so the pipeline keeps
  its rescaling of the absolute intent) and keeps the ICC.1 order for versions 2 and 4; `DToBx`/`BToDx` are ignored in
  every version. A `multiProcessElementsType` tag (`IccMpeParser`, one `IccMpeStage` per tag) has a connection space that
  is not encoded (CIEXYZ with Y = 1, CIELAB in its units). The elements (`IccMpeElement` and its subclasses) evaluate in
  `double`, except the calculator (`IccMpeCalculator`), whose operands are float32Number values: each result is rounded
  to single precision, as iccDEV computes. The calculator is compiled once: the stack depth after each operation is
  static (streams that may not run must not change it, else `UnsupportedImageFeatureException`), which sizes the scratch
  memory of the stage (stack-allocated up to 256 values, rented above) and bounds the work (`IccMpeParseContext.MaxCost`
  units per color, 16 levels of nested calculators). `IccMpeElement.Cost` weighs the operations by their time (8 or 16
  units for a transcendental function, rows x columns + rows³ for `solv`, which also writes its values when it does not
  solve the system), where `OperationCount` counts them, only for the limits a calculator declares (`clmt`).
  `IccPipeline.EnsureWithinBudget` bounds the cost times the pixels of an image by an allowance that follows the pixels
  (2,048 units per pixel, twice the costliest fixture, plus 2^32 so that a small image may use any profile): every
  conversion of an image calls it before its first row. Two values that are not numbers are equal for `eq` (section
  11.2.1.1, as in iccDEV); `solv` solves square systems only. A value that is not a number at the end of a tag is 0.
- The iccMAX references are colors converted by iccApplyNamedCmm of iccDEV (the reference implementation, from the
  pinned Meziantou.Prebuilt release) on profiles written as XML (`Common/IccMaxProfileXml.cs` of the corpus generator)
  and built by iccFromXml (`IccCorpus.IccMax.cs`). iccDEV applies a black point scaling to the version 4 perceptual
  intent, as LittleCMS does: compare the perceptual intent between iccMAX profiles only. Its `solv` fails on every
  system, so the corpus calculator does not use it.
- `IccColorTransformOptions.ClipFloatingPointSamples = false` evaluates `IccStage.ApplyUnbounded` instead of `Apply` for
  the floating-point samples of `IccColorTransform`: tone curves extended beyond [0, 1] (`IccCurve.EvaluateUnbounded`,
  `IccInverseCurve.EvaluateUnbounded`), matrices as they are, clipping stages skipped. A stage that has a range (a lookup
  table, a gamut mapping) keeps `SupportsUnbounded = false`, which makes `Create` refuse the option; a new stage without
  range overrides both members.

## Auxiliary images and gain maps

`AuxiliaryImageCollection` lists the images a file stores next to its primary image (`Internals/GainMaps`): HEIF
thumbnails, auxiliary images and `tmap` gain maps (`HeifAuxiliaryScanner`), the images of a JPEG Multi-Picture Format
index (`JpegAuxiliaryScanner`). A HEIF item is decoded by the decoder of the file with `ImageDecodeRequest.HeifItemId`,
which makes `HeifStructureParser` present that item instead of the primary item or the sequence. Ordinary decoding never
reads these images.

- The gain map formula and the `hdrgm` XMP properties come from the public Adobe "Gain map" and Android Ultra HDR
  specifications; the binary layout of ISO 21496-1 (the standard itself is not public) was checked field by field
  against the files of libultrahdr and libavif (their source, Apache-2.0 and BSD-2-Clause, may be read under the
  license rule of "Hard constraints"). A newer minimum version or unknown flags
  make the metadata unknown; malformed metadata is kept as the error of `DecodeHdr`, and the primary image always decodes.
- The gain is stored as log2(HDR / SDR) whichever rendition is the base one: `GainMapRenderer.Render` negates the weight when
  the headroom of the base rendition is the larger one, like `avifGetGainMapWeight` of libavif and Skia (libultrahdr 1.4
  refuses an HDR base image, so it is no oracle for that direction). Do not swap or negate the parameters in the readers.
- `GainMapRenderer` computes rows of components with `Vector<double>`, and its result does not depend on the workers.
- The color space of the alternate rendition (`UseBaseColorSpace` false) is the `colr` of the `tmap` item, CICP first, then
  the ICC profile, or the ICC profile of the gain map image of a JPEG file. Only its primaries are used.
- Oracles (`tools/Meziantou.Framework.Imaging.GainMapFixtures`, a Docker image): libultrahdr 1.4.0 `ultrahdr_app -m 1`
  decodes Ultra HDR files to linear half floats in the gamut of the HDR intent (from the ICC profile of the gain map
  image, not the base image); libavif 1.3.0 `avifgainmaputil printmetadata` prints the red values for all three channels
  (read the `tmap` item instead), and `avifgainmaputil tonemap` is not an oracle (its output differs from the formula by
  several percent): the AVIF references are the formula evaluated with numpy on the planes libavif decodes. Both tools
  upsample a smaller gain map with their own filter, which Ultra HDR leaves to the reader: compare with a tolerance.
- Writing (`JpegEncoder.GainMap`, `AvifEncoder.GainMap`) never touches the sessions of the formats:
  `GainMapEncoderSession` buffers the file of the primary image, the gain map image is saved with a copy of the
  settings (`ImageEncoder.CloneForGainMapImage`: no gain map, 4:4:4, no AVIF grid), and an assembler rewrites the two
  files (`JpegGainMapAssembler`: XMP merged, ISO 21496-1 APP2 segments, the `MPF` index of libultrahdr 1.4;
  `AvifGainMapAssembler`: the boxes of `HeifFileWriter` with a hidden gain map item, a `tmap` item, a `dimg`
  reference, an `altr` group and the `tmap` brand, as libavif 1.3 writes them). The size of the `tmap` item is a trap:
  libavif and CrabbyAvif refuse the whole file unless its first `ispe` is the stored size of the primary item, and ImageIO
  ignores the gain map unless the last one is the size after `clap` and `irot`, so the item has both when they differ.
  libavif also wants the same `clap`, `irot` and `imir` on the gain map item. Check a change of the layout with the three
  readers (`avifdec --info`, `CGImageSourceCopyAuxiliaryDataInfoAtIndex`, a browser). The JPEG gain map is 4:4:4 because a
  4:2:0 gain map (or base image) makes libultrahdr and this library disagree by several percent: their chroma upsampling
  differs, and the gain multiplies the difference. Check new output with `ultrahdr_app -m 1` and
  `avifgainmaputil printmetadata` in the fixtures image.

## Drawing

`ImageFrame.Draw` / `Image.Draw` open a `DrawingSession` (leases, scratch, the validity of the `DrawingCanvas`); everything
is under `Internals/Drawing`. A draw call goes through: path or shortcut -> `PathFlattener` (curves to chords) ->
`FillSink` or `Stroker` -> `EdgeBuilder` (clipped edges) -> `CoverageRasterizer` (one row of coverage at a time) ->
`GradientEvaluator` for gradients -> `DrawingKernels` (compositing on each frame).

- Written from first principles. Code from another rasterizer or stroker may be ported only under the license rule of
  "Hard constraints" (check the exact license: FreeType is dual FTL (usable) or GPL-2.0, AGG 2.4 is permissive but 2.5 is GPL).
  The managed rasterizer of Meziantou.Framework.WebPlatform (same author, no notice needed), whose semantics
  (validated on the web-platform-tests) are the reference of what a browser engine needs: its code may be ported where
  it fits the rules of this library, which win where they differ (exact areas, no functions of the platform in the
  geometry, 16-bit precision).
- The numerical contract is documented in `readme.md` ("Rendering") and in the XML documentation of
  `CoverageRasterizer`, `DrawingKernels` and `GradientEvaluator`: change it only with them and the tests.
  - Coverage is the exact area of the pixel inside the shape (the union of overlapping contours), in 1/65536 steps,
    ties upward. The rasterizer is a sweep line with lazily recorded boundaries; its row scratch is sized up front from
    the largest number of edges on one row. Two vertical edges of opposite directions on whole columns and between the
    same whole rows (a rectangle of whole pixels: `FillRectangle`, `Fill` and `Clear` of the canvas) are not swept:
    every row is the same run of full coverage (`TryGetWholePixelRectangle`), which `IsFullyCovered` hands to the
    kernels so that they do not search it (`DrawingSource.IsFullyCovered`). When the paint gives every pixel of such a
    run the same samples whatever they were (`DrawingKernels.IsUniformOverFullCoverage`: an opaque color, or a color
    with `CompositeMode.Source`, through `TryCompositeFullRuns`), `DrawingSession.TryPaintUniformRectangle` composites
    the first row and copies its pixel to the other rows (`ReplicateUniformRun`), checking the cancellation every
    `RowsPerCancellationCheck` rows as the sweep does. The same paints never go to the parallel workers when the rows
    come as coverages (`IsWrittenFasterThanCopied`): copying the coverages to a batch costs what writing the pixels costs.
    The `imaging-whole-pixel-rectangle` fuzz target compares it with the sweep of the same rectangle.
    When every edge is vertical, on a whole column, between whole rows (the modules of a barcode, a grid of cells), each
    pixel is entirely inside or entirely outside: the rows are computed at the centers of the pixels, as without
    antialiasing (`IsWholePixelGrid`, `ProcessAliasedRow`), and a row where no edge starts or ends is the previous row.
    A QR code drawn to an image took 38 % fewer cycles, a Code 128 barcode 66 % fewer. `SweepsWholePixelGrids` brings
    back the sweep, which `DrawingReferenceTests.WholePixelGridsAreSweptLikeOtherShapes` and the fuzz target
    `imaging-whole-pixel-grid` compare with.
  - From `MinMergedEdgeCount` edges, `Begin` merges the edges that have the same ends into one edge whose `Direction`
    is the sum of theirs, and drops those that sum to zero (`MergeCoincidentEdges`, a hash table in the `Order`
    scratch). A path that passes many times at the same place (the same circle drawn 45 times with a wide pen) put as
    many copies of each edge on a row, and each crossing of two edges became as many times as many crossings of their
    copies: a fuzz input of a 48x48 canvas made 12.7 million swaps (2.2 s); merged, 73,000. A `Direction` is then not
    always +1 or -1: the rectangle of whole pixels requires it. `DrawingReferenceTests.CopiesOfAContourAreSweptAsOneContour`
    checks that the copies paint what one contour paints.
  - The glyphs of a line of text share their baseline and their x-height: the events of one height are spread over the
    whole sweep line, and the walk that follows them spans it. The walk passes quickly over the edges whose winding
    number did not change, and computes again only the crossings of the pairs of neighbors that are new or that
    already cross (`NeighborChanged`): a pair that did not cross still does not, whatever the height. That halved the
    instructions of a paragraph and the coverages are the same bit for bit: `WalksEveryEdge` brings back the
    exhaustive walk, which the `imaging-sweep-walk` fuzz target and
    `DrawingReferenceTests.TheSweepOfAParagraphIsTheSweepThatWalksEveryEdge` compare with. Once the changes of a
    height span 32 positions, they are recorded (`RecordChange`, the ones before as one range) and marked in a bitmap
    of the positions (`ChangedPositions`), and the walk jumps from an edge whose winding number did not change to the
    next change (`WalkBetweenChanges`): -20 % instructions on a page of text. Recording every change cost 1.5 % on
    short lines (100 labels). The spans of the sweep are taken once per row (`SweepSpans`), not at each access, and
    the edges of the sweep line are copies in the scratch of their slots (`SlotEdges`), which stay in the cache.
  - The events of a row are sorted as packed integers (`TrySortPacked`: unique, so any sort gives the same order); up to
    `MaxVectorSortLength` of them go through a bitonic network of AVX-512 vectors (`SortVector512`), which makes the
    same comparisons whatever the values: a comparison sort of the ~90 events of a row of text mispredicted about every
    other comparison (0.92 ms of a 6.2 ms paragraph, 0.27 ms with the network; the rows of more than 256 events
    were a third of it). The binary search of `Insert` stays
    branchy: a branchless one with the same probes was slower, the probes are bound by their latency. The window of
    `PositionHint` is not what `Remove` costs (a window of 128 positions changed nothing). `Insert` and `Remove` shift
    the sweep line by a loop up to 16 positions (`ShiftRight`, `ShiftLeft`): a copy of overlapping spans goes to the
    native memmove, ~6 ns a call whatever its length (-3.4 % on a page of PDF text at 72 dpi).
  - The sweep carries its state (the order of the sweep line, the slots, the pending crossings, which crossings were
    found late) from one row to the next: a band of rows cannot be swept apart and give the same sums. What a row
    gives is the ordered list of the pieces of boundary that `AddBoundary` accumulates, a pure function of the piece and
    the difference row. With several workers (`DrawingSession.Parallel.cs`), `RecordPieces` makes the sweep log those
    pieces (at most `MaxPiecesPerRow` per row; past that the row is accumulated by the sweep from its first piece), and
    the workers replay them in order (`ReplayPieces`: the same `Accumulate` and `FlushRow` as the sweep), so the
    coverages are the same bit for bit while the work in proportion to the width runs in parallel. Opaque solid fills
    go to the workers this way too; only the coverage runs (whole-pixel rectangles, aliased shapes, overflowing rows)
    are copied to the batches. `TestDisablePieces` hands coverages only, `PieceLimit` lowers the limit for the tests,
    and the `imaging-sweep-walk` and `imaging-sweep-pieces` fuzz targets compare both paths.
  - Compositing is exact integer source-over (`ulong`), the generalization of `AnimationCompositor.BlendOver8/16` to a
    fractional source alpha. Colors are converted to the pixel format first (`PixelConverter` rules). A floating-point frame is
    composited by `FloatDrawingKernels` instead (the same formulas in double precision, not rounded to a grid).
  - An opaque single paint put behind 8-bit pixels with alpha (`DestinationOver`, the paper behind a page of the PDF
    renderer) goes through `TryCompositeOpaqueBehind`: a pixel covered entirely keeps its samples when it is opaque and
    gets the paint when it is transparent, which is what the formulas give; the others go through the formulas. The
    table of `TryCompositeWithTable` serves one alpha, and a page of text changes alpha every few pixels: the formulas
    of the opaque pixels were 9 % of the rendering of the page. Checking four pixels at a time gained nothing.
  - The vector kernels of source-over on 8-bit pixels (`CompositeOver8`, `...Avx2`, `...Avx512`) take a whole row: they
    skip the blocks without coverage, write an opaque single paint to the blocks covered entirely (`FillFullBlocks`;
    `TryCompositeFullRuns` is not used for it), and composite the last pixels of a run as its last whole block, whose
    pixels composited already get no coverage (which leaves a pixel as it is in every path), not through the narrower
    kernels down to the scalar one. A row of a thin stroke was ~16 calls of four kernels each. Their blending loop is a
    method of its own without any call (`BlendBlocks8*`): with calls in the loop, the vectors live across them were
    spilled, and the code dynamic PGO produced for the same loop ran 5x slower or not depending on its layout (a
    `Stopwatch` added in the loop made it fast again). That loop also passes the blocks without coverage and ends the
    run, so that the row of a glyph mask is one call (the kernel itself is inlined, and its other blocks are in
    `...Rest`): a second call per run, or a run copied to a padded block, cost the glyph masks of a paragraph 5-17%. A
    run shorter than a block still goes to the narrower kernel.
  - The other operators of `CompositeMode` (a property of the brush, so that the canvas has no state) have one kernel
    for all of them, from the two factors of the operator; source-over keeps its own, unchanged. A paint without
    opacity is skipped only with the operators it changes nothing with (`IsTransparentPaintInert`): with the others it
    erases. `ReferenceCompositor` has the same operators from their definition, in rational numbers.
  - A `BlendMode` (a property of the brush, like the operator) replaces the color of the paint pixel by pixel before
    the kernels above (`CompositeBlended`): the functions are in `BlendFunctions`, shared with the paints of color
    glyphs (`ColorSurface`), in double precision without any function of the platform. The kernels do not know the
    order of the samples: the caller says when blue comes first, which only the modes that take a whole color need.
    Color pixels are blended on vectors, gray ones by `CompositeBlendedScalar`, the reference: `CompositeBlendedVector`
    copies a chunk of 256 pixels as four 16-bit samples whatever the format (chunks of 64 pixels made Multiply 1.6 times
    slower: three calls each).
    - 8-bit samples over opaque pixels: `BlendSamples`, in blocks of 16, 8 or 4 pixels (`ISampleLanes`), with the formulas
      of `SampleBlendFunctions`: 16-bit integers for Multiply, Screen, Overlay, Darken, Lighten, HardLight, Difference and
      Exclusion, single precision for the others. The formulas of BlendFunctions cannot be computed in single precision
      (some samples change by one). These are others: Hue, Saturation, Color and Luminosity are fractions of whole numbers
      below 2^24, with one rounded division per component, exact by the proof in the remarks of the class; ColorDodge,
      ColorBurn and SoftLight are checked for the 65,536 pairs of samples. Change them only with both. SoftLight has one
      pair 3e-6 below a half (215 over 180) and one 8e-6 above (89 over 52): no single rounding constant suits both.
    - The other pixels: `BlendColors`, in blocks of 4 pixels, one vector of doubles per component (2 pixels per
      `Vector128`, 4 per `Vector256`), with the operations of the scalar code in the same order.
    `VectorizedKernelTests` runs the kernels of every width on every processor (software fallback), and the
    `imaging-blended-paint` fuzz target compares the kernels with the reference.
  - The rows of a rectangle of whole pixels share the coverages of the rasterizer: with several workers, nothing is swept
    nor copied to them (`PaintRectangleInParallel`; the calling thread copied four bytes per pixel before, which bounded
    the gain of the other threads). Blended, such a rectangle has several workers from 32,768 pixels
    (`TryPaintSmallRectangleInParallel`), whose scratch is optional: a draw call that fits the memory limit with one
    thread must fit it with several. Time these with a second of warm-up: a new blend mode runs unoptimized code for
    longer than half a second.
  - Groups (`DrawingSession.Groups.cs`, `DrawingCanvas.Group`/`KnockoutElement`) are bounded layers of 16-bit planes:
    one per frame drawn on, plus the group alone for a non-isolated group (its alpha is the alpha of the group, since
    the alpha of source-over does not depend on the blend mode). The backdrop removal of non-isolated groups and the
    composite of the elements of knockout groups (ISO 32000-2, 11.4.8) run when the group or the element ends, in
    double precision on the stored samples; nothing in the rasterizer or the kernels knows about groups.
  - Gradients interpolate premultiplied values of the converted stops, evaluated per pixel at its center. The vector
    path (`EvaluateStopsVector`) computes a group of lanes on both sides of one stop as both segments and a selection,
    each lane with the segment the scalar search finds for it (its local function must stay inlined: as a call, its
    vectors went through memory and the gradient was twice as slow). The four divisions per group are most of what
    is left; a reciprocal would need a proof that no rounded sample changes. With a
    `GradientColorSpace` other than `Encoded`, the stops stay 16-bit sRGB colors, are mixed in linear light or in
    Oklab (`SrgbTransfer`, `Math.Cbrt`: the one place of the drawing code that uses functions of the platform), and
    the 16-bit result is converted like a brush color; the color of a stop is always written as it is.
  - `GradientBrush.Dither` (off by default) replaces the rounding offset by the threshold of the 8x8 Bayer matrix at
    the pixel of the frame, only on frames of 8 bits per component (`GetPaintMax` is 255); in the other color spaces
    the 16-bit colors are moved by less than half an 8-bit step before their conversion. A dithered gradient never
    takes the row-color shortcuts of `GradientEvaluator`.
- `PaintProfile` is the one way a color profile reaches a drawing: the colors the caller gives go through
  `PaintColorConverter` (the pipeline of `Image.CreatePaintPipeline`, whose destination is the profile of the image,
  or its CICP color space through `IccPipeline.Create(IccProfile, CicpColorSpace, ...)`) before `ConvertDrawingColor`.
  What is samples of an image already is never converted (drawn images, layers, tiles, color glyphs). Linear light
  with an ICC profile that is not sRGB uses the tone curves of the profile (`LinearLightCurves`, tables charged to
  the scope, carried by `DrawingSource.Curves`). The session that draws the tile of a pattern has another image:
  it takes the color space, the curves and the pipeline of the session it comes from (`_colorImage`), never those
  of the tile. So does the callback of an `ImagePrimitive` (`DrawOnFilterImage`), and the colors of the filters go
  through `FilterProcessor.GetColor`: never read the color of a filter as fractions of its samples elsewhere.
- A color matrix (`ColorMatrixKernel`) is applied to stored samples at their precision, with additions and
  multiplications only; a pixel that is covered entirely is stored as computed (`Write`), so that
  `CreateGrayscale()` is `Grayscale()` bit for bit, and only a pixel on the edge of a clip goes through the
  `Source` operator.
- Only `+ - * /` and `Math.Sqrt` in the geometry (no trigonometry, no fused multiply-add), and every order that
  influences a sum is total (events and crossings are sorted with a tie-break): results must not depend on the
  platform, the framework version or a sorting algorithm.
- A path is transformed exactly (`VectorPath.Transform`): the control points of its curves, and an ellipse as its
  center and two conjugate half-diameters (`PathCommand.EllipseAxes`), flattened like the circle it is the image of.
  Never replace an ellipse by Bézier curves. `AffineTransform` gets its sines and cosines from `DeterministicAngle`.
  The renderers transform every path they paint: the result shares the commands of the path (paths are immutable)
  unless an ellipse changes its form, and the coordinates are written to an array of their final length. A path of
  segments and Bézier curves only (the outlines of glyphs) is transformed in one pass over its points, which gives its
  bounds and checks its coordinates as it goes (`TransformPoints`, the operations of `ComputeBounds` in the same
  order): a rectangle 94 ns to 19 ns, a glyph 971 ns to 203 ns. The `imaging-path-transform` target checks each
  element and point against the matrix, and the bounds against `ComputeBounds`.
- An arc is stored as pieces of at most a quarter turn (`ArcPiece`, `ArcGeometry`): the ellipse, the unit vectors of
  both ends and the exact end point. Only the ends of the pieces come from angles (`DeterministicAngle`); the points
  inside a piece come from bisection, as for round joins. The end point is given, never computed: a shape made of arcs
  and segments (a rounded rectangle) has no gap and no segment of a few units of the last place, which a stroke would
  turn into a spike. The shapes with arcs are written once over `IPathReceiver`, for the builder and for the sinks.
- The queries of a path (`Contains`, `GetLength`, `TryGetPointAtDistance`, `Widen`) flatten it with `PathFlattener`
  into a sink, as drawing does, so that they answer for what is drawn; `GetTightBounds` (`PathBounds`) is computed from
  the curves, and contains their chords. `Widen` runs the `Stroker` into a path builder: the same pieces in the same
  order as a draw call, so filling the result is stroking, bit for bit (`FillingAWidenedPathIsStrokingThePath`).
  `StrokeContains` runs the same `Stroker` into a `WindingSink` (no path is built): its `NearChordFilter` passes on
  only the runs of chords within the reach of the pen from the point, each with one chord of context on both sides (a
  join that can contain the point is at a vertex whose two chords are near), and the arcs of joins and caps whose
  triangle misses the point become chords. Change the stroker with `AStrokeOfARandomPathContainsWhatItsWidenedPathContains`
  green. `VectorPathMeasure` keeps the chords `DistanceSink` and `ClosestPointSink` walk, and gives their answers bit
  for bit (same operations, same order; groups of chords are skipped by a bound with a margin, never by a tie).
- `EnumerateSegments` is the only public view of the elements of a path: it gives what the builder takes, never the
  internal form (an `ArcPiece` becomes the arc of SVG, through `ArcGeometry.GetAxes`; an ellipse becomes two arcs).
  `Reverse` (`PathReverser`) works on the elements, exactly; `Trim` (`TrimSink`) works on the chords, like the other
  queries, and its result is a polyline.
- `Combine` and `Simplify` (`PathCombiner`) work on the chords of the paths, moved to a grid of 1/1024 of a pixel,
  with exact integer arithmetic (`Int128` products): cut the segments where they meet until they only share ends,
  merge equal segments into edges with a count per path, sweep the rows of vertices for the winding numbers on both
  sides of each edge, then follow the edges whose sides differ. Never decide anything there with a floating-point
  comparison. An end within 1.5 unit of a segment cuts it (`AddCutWhenNear`): the pieces of a stroke share sides that
  the grid moves apart, and would leave cracks in the outline; that cut must shorten the segment, or three close
  vertices cut each other without end (the pass and growth limits are only a safety net). `Sweep` compares the segments
  that overlap along x, and goes on along y (`SweepFromTop`) when it has compared many pairs and fewer overlap that way:
  the order of the pairs must never change the outline (the `imaging-path-combine` fuzz target compares outlines of
  whole pixels with sets of pixels). The result is canonical
  (contours from their top-left vertex, in the order of their first edge): tests compare path data.
- `Offset` (`PathOffsetter`) is two runs of the combiner around a stroke: the outline of the area, the stroke of that
  outline by a pen twice as wide as the distance, and their union or their difference. The outline is what is
  stroked, never the path: a contour inside the area is no part of its boundary, and its stroke would cut a band in
  a shape that shrinks. The outline has lost the `smooth` flags of the flattening, so the vertices a curve was cut
  at are found again by their position on the grid (`VertexCollector`) and joined round, or a small circle that
  grows a lot becomes the polygon of its chords with a miter at each vertex. `RoundCorners` (`PathCornerRounder`)
  works on the elements, exactly, and only between two straight segments: the point two corners share on a segment
  (its middle) is computed once, since two points a few units of the last place apart would be a segment the stroker
  turns into a spike. `TryGetClosestPoint` (`ClosestPointSink`) walks the chords like the other queries.
- `SvgPathData` reads and writes the path data of SVG. Reading goes through the builder (an arc is `ArcTo`), writing
  through `EnumerateSegments`; numbers are parsed and formatted by the runtime with the invariant culture (correctly
  rounded on every platform). The reader rejects the whole text on an error, with its position.
- A stroke is a union of convex pieces with one orientation (`Stroker`): overlaps are harmless because the coverage is
  the area of the union. The 1/16 pixel flattening tolerance is public (`canvas.Flattening` makes it finer: it is
  `PathSink.Tolerance`, set by the session on every sink it hands a flattener, and inherited by the sessions of
  layers, planes and tiles); the positions of the chord vertices are not. A chord next to a smooth vertex is not a
  rectangle: it is swept by the perpendicular to the curve (the bisector of the chord normals, and at a curve end the
  end chord turned back by half the next turn), split into two triangles where the perpendiculars cross within the
  pen (a pen wider than the arc, the WPT `2d.path.arc.*` cases), plus the half rectangle on the outer side; a body is
  made when the vertex at its end is known, the first chord of a contour when the contour ends. `ReferenceStroke`
  models the same definition: change both together. `Offset` and the emboldening of glyphs (`Configure(width, join,
  miterLimit)`) keep the rectangles: they need the Minkowski band, and the folded lobes meet at points that the grid of
  `PathCombiner` parts into slivers.
- On a canvas, the stroker merges its pieces without changing their union, which is most of the cost of a narrow stroke
  (each piece crossed its neighbors in the sweep): the sides of a body across the ends of its chord are cut at those
  ends, so that the halves a body shares with the join, the cap or the body next to it are exact reverses and cancel
  (`EdgeBuilder.CancelOpposites`, among the edges of the few pieces before, only while nothing else added edges in
  between), and the round join at a vertex of a curve is left out when both bodies around it contain it (a single turn
  and an arc that is not cut, `CanDeferSmoothJoin`). The orientation of a body is still decided on its points without
  the cut points: the body of a chord where a curve turns back crosses itself, its shoelace sum is almost zero, and
  its sign must stay what it was. A widened path (`Widen`) and `StrokeContains` keep every piece as it is.
  The `imaging-stroke` fuzz target compares the pixels with the pieces kept apart
  (`Stroker.KeepsPiecesApartOnCurrentThread`); they must be the same. The pieces kept apart are still cut where they
  meet (`SplitsSides`): a side and the half of it the next piece shares are otherwise crossed at points a few units of
  the last place apart, and a pixel whose center is on both is in neither.
- Dashes are cut before the stroker (`Dasher`), which strokes each dash as an open contour. The first dash of a contour
  is held back until the contour ends, because the last dash of a closed contour continues with it. On a canvas, only
  the parts of a segment whose dashes can change a pixel are cut (the canvas seen along the segment, plus the reach of
  a cap, and a short length next to an end whose join or cap can show), the pattern is advanced by the length of the
  others, and nothing is cut once the stroke covers the canvas: the cost of a dashed stroke must stay what the canvas
  shows of it, whatever the length of the path and the width of the pen
  (`WhatIsOutsideTheCanvasIsNotCutIntoDashesAndThePatternGoesOn`, `AWidePenIsNotCutIntoTheDashesTheCanvasDoesNotShow`).
  `Widen` has no canvas and cuts everything.
- A brush that is not a single color is a `PaintEvaluator`: it gives a row of colors in the pixel format of the frame
  (`GradientEvaluator`, `PathGradientEvaluator`, `ImageEvaluator`). An elliptic radial gradient is the circular one,
  the y of each position brought back to its circle before the formulas of the circles (`CircleFocalPoint` is the
  focal point there): a circular gradient (`RadiusY == Radius`) must keep its bits. `PathGradientEvaluator` uses the
  rounding of `GradientEvaluator`, and tests the triangles of the fan in their order (the first one that contains a
  position wins), only those whose bounds hold the row when there is no transformation. The hatches of `PatternBrush`
  are an ordinary tile drawn by a callback (one path of whole-pixel rectangles per color): they go through the pattern
  machinery, not through an evaluator of their own. An image is read through the lease of its frame, taken when a shape is painted
  and released in `finally` (`Begin` / `End`): never keep it between two draw calls. `ImageEvaluator` interpolates
  16-bit colors read with the pixel conversion (`ReadRgba64`), then converts them like any brush color; when the rows
  of the canvas stay rows of the image, it converts each row of the image once; otherwise it converts the pixels it reads
  one by one by segments of a row, kept for the lease (a direct table, or a hashed one of 8,192 segments for a large
  region; the pixels are read one by one when the scope has no room for it). An image moved by whole pixels reads one
  period of its wrap mode run by run and copies it over the rest of the run. `DrawImage` is a fill of the rectangle
  with that evaluator: no brush is allocated. `ImageSampling.Smooth` is the bilinear paths themselves when the image
  is not reduced; when it is, `ReduceRows` and `ReducePixels` add the same terms in the same order (rows, then
  columns), so that the row-by-row path and the pixel-by-pixel one give the same bits: keep them in step.
  `ReduceRows` computes the columns of the pixels of a run and their weights once, not once per row of the image.
  A rectangle of an image (`SetDomain`) takes the same paths: every position goes through `LimitColumn` and `LimitRow`
  (`GetColumnPosition`, `GetRowPosition`), projective ones too, so a new path must use them.
- A clip is a stack of levels in the session (`DrawingSession.Clipping.cs`): bounds in whole pixels and, unless the clip
  is a rectangle of whole pixels, a mask of coverages rasterized once, when the clip starts, by the same rasterizer.
  Draw calls multiply their coverage by the mask row by row (`ApplyClip`), into a row of the session: they rent nothing.
  Every path that composites pixels (`PaintRows`, the color glyphs) must go through `ApplyClip`.
- A pattern whose tile image would be far larger than what the clip shows draws a window of the pattern instead
  (`TryGetPatternWindow`), at the same pixel scale, running the callback once per visible tile: keep it bit for bit
  with the whole tile image (`ATileLargerThanWhatTheCanvasShowsIsDrawnWhereTheCanvasShowsIt`).
- A layer (`DrawingSession.Layers.cs`) replaces what the draw calls paint (`_frames`, `_storages`: never assume they
  are the frames of the image) by an internal image created from the scope of the image, one per depth, kept until
  the session ends. Starting a layer pushes a clip of whole pixels with the bounds of the clip under it (its mask is
  applied when the layer is drawn); ending it is `DrawImage` of that image at the origin, with the operator and the
  opacity of the layer. A layer whose callback throws is not drawn. Anything that composites must use the current
  `_frames` and go through `ApplyClip`, so that it works in a layer without knowing it.
- The blurs, the shadows, the color matrices and the filter primitives of a session share their passes between workers
  (`EffectWorkers.Run`, `FilterProcessor.ForRows`): chunks of whole lines (rows, or strips of 8 columns for the vertical
  passes of `FilterProcessor`), taken by the workers in any order, for passes over at least 131,072 pixels, with at most
  one worker per 32,768 pixels: with less, the workers of a sequence of short passes wait for one another for longer
  than they compute when the cores are busy (a color matrix, which is one pass, keeps the 65,536 pixels of `RowBands`).
  A running sum starts again on each line, so a chunk never changes the order of its additions: never split a line. What
  a pass reads must not be what it writes, unless a line only reads itself. Prepare on the calling thread what the
  primitives share (`context.GetInput`, `GetColor`, `ChargeConvolution`), and rent there the scratch of every worker
  (`EnsureEffectScratch`, `FilterProcessor.Reserve`). With one worker, `Run` calls the callback without a closure: keep
  the callbacks static, with a state. The callback of an `ImagePrimitive` runs on the calling thread.
- A `FilterSurface` rented with `clear: false` holds the pixels of another image: every pixel must be written before it
  is read. The result of a primitive is not cleared in its subregion unless `WritesEveryPixel` is `false`.
  `ParallelEffectsGiveThePixelsOfOneWorker` draws on dirty buffers: add every new effect and primitive to its scenes.
- A shadow (`DrawingSession.Shadows.cs`) is a layer whose alpha is blurred, moved and painted before the layer is
  drawn: the layer covers a margin around the bounds of the clip (the reach of the blur and of the offset), and the
  blur reads beyond it as its edge pixels (a shape that leaves the canvas keeps its shadow along the edge). The
  weights are those of `GaussianKernel`, shared with `GaussianBlur`: computed without `Math.Exp`, whose argument is
  infinite for the smallest accepted deviations (the weights of the neighbors are then 0). A shadow and a blur
  read only the rows and the columns of the layer their passes reach; a row that is transparent there adds nothing
  and is skipped, which is exact because compositing a zero coverage, or a transparent paint with `Source` over a
  transparent pixel, changes nothing.
- A filter whose reach goes beyond the canvas draws on a bounded layer larger than the canvas (`TryGetFilterExtent`,
  `PushBoundedLevel`): `_canvasBounds` is the canvas in the coordinates of such a session (filling the canvas fills
  only it), the edge modes other than transparent still apply at the canvas, and `FilterProcessor.Extent` is what the
  transparent mode reads. A filter graph clears its source outside its region. A `DropShadowFilter` whose margin that
  layer cannot hold is cast from a window of its own (`PushFarShadow`): the bounds of the clip moved back by the whole
  part of the offset, with the reach of the blur, which the callback draws on in a second pass
  (`NextFilterPass`, called by `DrawingCanvas.Filter`); the shadow is composited from it (`CompositeShadow` with a
  shift). Its cost must stay what the clip shows and the blur, never the length of the offset.
- Filters (`Filter` and its derived types, `DrawingSession.FilterEffects.cs`) run on `FilterSurface`s: premultiplied
  single-precision colors of a rectangle of the canvas, read through `ReadRgba64` and written back to a layer with the
  rounding of the blurs. `FilterProcessor` holds the edges (the canvas, or the rectangle of a backdrop, always mirrored)
  and the scales of the lengths; every neighborhood operation reads through `TryMap`. A backdrop layer has one frame per
  frame that is drawn on (`LayerLevel.Begin` with a frame count), each started with its own filtered backdrop, and is
  drawn frame by frame. `Filter(ColorMatrix)` and `BlurBackdrop` keep their own exact arithmetic: they are not filters.
- The linear light of a filter graph (`FilterGraphContext.Convert` and `GetColor`) goes through
  `DeterministicSrgbTransfer`, not `Math.Pow`: a polynomial of degree 5 per segment of the significand, from tables
  built with roots found by Newton's method (`+ - * /` only). Rounded to a float, it gives the values of `SrgbTransfer`
  on every float from 0 to 1 (measured on macOS Arm64); its bound against the decimal reference and a hash of its bits
  are tested (`CicpColorSpaceTests`). Change it only with a sweep against an exact reference (integer roots of big
  integers).
- A filter that leaves transparent what is beyond its reach (`Filter.GetLocalSteps`: blurs with transparent edges,
  shadows, color matrices that add no alpha, before any reach) applies to what is within twice its reach of what is
  drawn on its layer (`GetLocalFilterArea`: the dirty rectangle, or the drawn bounds the session of a bounded layer
  tracks), and only those pixels of the layer are drawn. Twice: the running sums of a blur leave values of a few units
  of the last place after what they sum, which the next sum reads; they are written as transparent pixels, and the
  pixels within the reach are the bits of the whole layer (`AFilterThatKeepsTransparentPixelsAppliesOnlyWhere...`).
  A color matrix after a blur is excluded: the straight color of such a value is anything. The locality of a graph is
  the one of its result (`FilterPrimitive.GetLocality`, from the ones of its inputs): a primitive that gives a color to
  transparent pixels (a flood, a noise, an image, a tile, a light) is `Everywhere`, until one that is transparent where
  its other input is brings it back to the drawing. A new primitive is `Everywhere` until its locality is proved:
  `AnEffectOfASmallDrawingIsTheOneOfTheWholeCanvas` and the `imaging-drawing-effect` fuzz target compare the pixels.
- An operator that changes pixels where a layer is transparent (`DestinationIn`, `SourceIn`, `Clear`...: masks, inner
  shadows) is limited to the drawn pixels of the layer under it (`GetDrawnBounds`), which are the only ones it can
  change; directly on the canvas, it still visits every pixel of the clip.
- The surfaces of a filter graph (`FilterGraphContext.Bounds`) are the filtered surface when a primitive reads the
  drawing or its alpha, and otherwise only the pixels its subregions cover, so that a small subregion of a large canvas
  stays in the buffer pool. On a layer (`FilterGraph.ApplyToLayer`), the filtered surface of such a graph is that
  rectangle too: the layer is not read, the rectangle is written back and the rest of the layer is cleared. A primitive
  must therefore read an input as transparent beyond its surface, and take the edges of the filtered surface (those of
  the lighting kernels) from `SurfaceBounds`, not from an input. A primitive whose result depends on where the surfaces
  start (the running sums of a box blur with an edge mode that is not transparent) says so with
  `DependsOnSurfaceOrigin`, which keeps the left and top of the filtered surface.
- A layer opacity of `LayerOpacity.Group` is the `alphaFactor` of `Paint` (the opacity of a brush) when the layer is
  drawn, with a full coverage; with source-over it stays a coverage, so that both modes draw the same pixels.
- The tile of a `PatternBrush` is an `Rgba32` image on every canvas with `PatternTilePrecision.EightBit`: the cached
  tile image is replaced when its pixel format is not the one the brush needs. On a wider canvas, it is painted from a
  second, `Rgba64` image of the colors of its premultiplied 8-bit samples (`_patternPremultipliedImage`), refreshed
  each time the tile is drawn.
- Coordinates are checked once transformed, where the canvas sees them, and a vertex beyond 16777216 in magnitude is not
  rejected: `TransformSink` starts cutting the contours of a fill by that square from it (`RangeClipSink`, streaming
  Sutherland-Hodgman, resumed on the contour in progress), and the `Stroker` cuts each piece that leaves it (for a pen
  that does not scale, from the first vertex of its path that leaves it: `ClipToRange`, since its dashes and joins need
  the whole path). A contour or a piece that stays in the square must reach the edges with the same calls and
  vertices: the pixels of the drawings that did not throw before must not change. Only non-finite values throw.
- The transformation of the canvas (`DrawingSession.Transforms.cs`) is applied where a shape becomes edges, not where
  it is described: `BeginFill` wraps the fill sink in a `TransformSink`, the `Stroker` transforms the vertices of its
  pieces (`SetOutput`: the path is stroked in the coordinates of the drawing, so the pen is transformed with it; a pen
  whose `ScalesWithTransform` is off gets a `TransformSink` before its dasher and its markers instead, and strokes in
  pixels as it does without transformation), and
  the evaluators of the brushes get the transformation of the brush followed by the one of the canvas (`ToCanvas`).
  The flatteners read `PathSink.Scale` of the sink they emit to, and cut curves that much finer; it is 1 without
  transformation, where nothing may change (every product by it is exact). What is given in pixels must use
  `BeginDeviceFill`: the frame, a layer that ends, the outlines of a color glyph (whose placement is composed with
  the transformation instead, because its paints are evaluated in pixels). The whole-frame test of the stroker is off
  under an affine transformation; the dasher cuts the dashes the canvas shows through the four half-planes of the
  drawing whose image is on the canvas (`Dasher.Configure` with a `ProjectiveView`).
- A projective transformation of the canvas (`ProjectiveTransform`, `Transform3D`: the WebPlatform rasterizer of the
  same author is the reference of its semantics) is not affine anywhere in the session: `_hasTransform` is false and
  `_isProjective` true, so every use of the transformation must test both. One that is affine up to a positive `W`
  takes the affine paths, bit for bit. Shapes go through `ProjectiveSink` (each contour, or each piece of a stroke,
  cut by four half-planes in the coordinates of the drawing, then divided by `W`: never reject, never clamp a vertex
  that is not on the border), curves are cut adaptively for the factor `ProjectiveView.GetScale` bounds on what is
  seen of each part (`PathFlattener.Projected*`, the arcs of the stroker): a uniform cut of a large curve at the
  largest factor near the viewer made millions of chords. Inside a curve, a stroke measures the factor where its
  outline lands (`GetCurveScale`: the part moved by half the width along its normals, from the cone of its tangents),
  not on all the pen reaches: a wide pen reaches the horizon from every part of a small curve, which were all cut at
  `MaxScale`. Markers and the round caps of dashes keep the reach (`Pen.TryGetCurveOutline`). What has a size in the drawing that is not a shape (the
  blur and the offset of a shadow, a blur, color glyphs) is drawn by a session on an image of the plane
  (`DrawingSession.Projections.cs`), then drawn in perspective; the end of a plane whose horizon is on the canvas is cut
  (`CutNearHorizon`) so that the image keeps its resolution; a plane seen from its edge (`IsFlat`) draws nothing,
  since its pieces on one line would cross each other everywhere. Transformations of space nest in 4x4
  (`_transform3D`), so that z is kept.
- Under an affine transformation that enlarges, a curve that would get more than `MaxUniformSegmentCount` chords is cut
  adaptively too (`PathSink.LargeCurveView`): a fill for what the canvas sees of it, a stroke for where its outline lands
  (`SetLargeCurves`), or for all the pen reaches with round dashes and markers. When what is seen depends on the length
  of the rest of the curve (dashes, markers), its parts are never longer than 1/65,536 of an ellipse
  (`KeepsLargeCurveLengths`), and the parts of a curve whose whole stroke is seen are limited (`MaxLargeCurveParts`).
  Smaller curves are cut as they always were, bit for bit.
- Every rental of a draw call happens before its first pixel write (edges, then the sweep and gradient scratch in
  `Render`). Draw calls allocate nothing once the scratch of the session has grown (`PerformanceContractTests`).
- The cost of a shape follows its edges and their crossings. Keep the events of the sweep logarithmic: no pass over
  every edge of a row per event.
- Tests have three independent sources: hand-computed literals (`Drawing*Tests`), the exact rational references of the
  harness (`TestHarness/Drawing`: `ReferenceCoverage`, `ReferenceCompositor`, `ReferenceGradient`, and the
  `ReferenceStroke` membership predicate; `Conformance/DrawingReferenceTests`), and invariants over random drawings
  (the `imaging-drawing` fuzz target). The references never reuse the flattening or stroking of the library: curves are checked
  against the true curve, strokes against the predicate, and the pieces the library emits are then filled exactly.

## Fonts

The font reader and the shaper are in `Meziantou.Framework.Fonts`, shared with `Meziantou.Framework.WebPlatform`: its
[AGENTS.md](../Meziantou.Framework.Fonts/AGENTS.md) has their rules. `Font` and `FontCollection` (`Typography/`) are
thin public types over its `FontFace`.

- **The font code depends on nothing of the library.** It uses only its own types: `FontEnvironment` (the
  `FontResourceLimits` and a `FontAllocator` for the temporary buffers; `ImageFontEnvironment` adapts an
  `ImageConfiguration` and its allocation scopes, `ImageFontEnvironment.GetConfiguration` gets it back),
  `BitmapGlyphFormat` and the internal `FontException` types (`InvalidFontException`, `UnsupportedFontFeatureException`,
  `UnknownFontFormatException`, `FontResourceLimitException`), raised by `FontErrors`. Decoding the image of a bitmap
  glyph needs the codecs: it is `BitmapGlyphDecoder`, in `Internals/Drawing`.
- **Installed fonts** (`InstalledFontFiles`). `Font.Load(SystemFontDescriptor)` and `Font.LoadInstalled` read a file
  once while one of its fonts is in use: the cache holds each file weakly, keyed by path and options (by reference),
  and each `Font` it makes keeps its file entry alive (`Font.Owner`, carried by `WithVariations`), so a face loaded
  twice is the same font. `ApplyStyle` sets `wght`, `ital` (or `slnt` at -14) of a variable face. Installed fonts are
  never used implicitly: output without `LoadInstalled` or `WithInstalledFallback` stays machine-independent.
- **A font is not an image.** No `ImageFormat` member, no codec: at the public boundary (`FontFiles`, `Font`,
  `TextLayout`, the text members of `DrawingCanvas`), `FontExceptionTranslation` turns the exceptions of the font code
  into the four content exceptions with `ImageFormat.Unknown`, as for ICC profiles. An unsupported feature is named
  `"Font: <feature>"`. A new public member that reads a font translates them too.
- **PostScript Type 1 fonts** are converted to OpenType fonts with CFF outlines by `Meziantou.Framework.Fonts` when
  they are loaded (`FontLoader.Load` detects them, `FontLoader.LoadType1` takes the metrics of an AFM file): the rest
  of the library only sees a CFF font. `Font.LoadType1` is the public entry for the AFM file. The oracle of their
  outlines is FreeType, through MuPDF: `Type1FontInteropTests` embeds the sample font (`FontType1Writer.Sample`) in a
  PDF file and compares the paths of `mutool draw -F svg -O text=path` with `TextLayout.ToPath`.

## Text

`TextLayoutEngine` (`Internals/Text/Layout`) turns a text, its spans and `TextLayoutOptions` into the content of a
`TextLayout`: lines, glyphs, positions and decorations. `DrawingSession.FillText` and `StrokeText` draw a layout through
`GlyphPathSink` into the sinks of the drawing pipeline.

- **A layout is the only thing that is measured and drawn.** There is no separate measuring code: `Width`, `Height`,
  `Lines` and `InkBounds` come from the positions that are drawn. A layout is immutable and thread-safe, holds exact
  managed arrays (like `VectorPath`) and no pooled storage; so are `TextStyle`, `TextLayoutOptions`, `RichText` and
  `FontStack`.
- **The positions of the text come from the positions that are drawn.** `Finish` records, for each line, its clusters
  from the left (`TextHitBox`: the characters of the cluster, and the span of the pen over its glyphs, after alignment
  and justification), with the direction of the item they come from. `HitTest`, `GetCaretRectangle` and
  `GetSelectionRectangles` only read these: the layout does not keep the text. A cluster holds the characters up to
  the next cluster of its line in the order of the text; the grapheme boundaries of a cluster of several characters
  (a ligature) are kept, and share its width. What a line adds (a hyphen, an ellipsis) has no character: its glyphs have
  the cluster `PlacedGlyph.AddedCluster`, which has no hit box, no letter spacing and no room of justification.
- **What a line adds** (`GetAddedText`) is shaped with the font of the text it follows when that font has it, or else with
  the first font of the stack that does. A hyphen has the bidirectional level of its word; an ellipsis has the one of a
  neutral at the end of the paragraph, so that it ends the line on the side the paragraph ends.
- **A line fits within a tolerance** (`GetFitTolerance`: a millionth of a pixel and a billionth of the width): a width
  that was measured, or multiplied and divided by a scale, is not the sum of the advances to the last bit. Compare a
  width with a limit through it. `Line.ContentWidth` leaves out the spaces that end a line: they never make a line
  too wide, and hang beyond the box.
- **Validate at layout, not at draw.** Creating a layout decodes each distinct glyph once, so the errors of the font
  data surface there; drawing a layout then only fails on a limit of the image or on cancellation. Do not add a failure
  mode to `FillText` that `TextLayout.Create` could have reported. The outlines decoded then are recorded
  (`RecordedOutlines`: the calls of the font to its sink, in font units) and replayed by every draw and by `ToPath`:
  a glyph is never decoded again for a layout.
- **The Unicode algorithms are those of `Meziantou.Framework.Unicode`**: line breaking (UAX #14), bidirectional levels
  and reordering (UAX #9), script runs (UAX #24), grapheme clusters and words (UAX #29), hyphenation. Do not
  reimplement or approximate one here; a missing piece belongs in that package, with its conformance tests.
- **The font of a cluster** (`SelectFont`): the first font of the stack that has every character of the grapheme
  cluster. An emoji is first looked for in the fonts of its presentation (`GetPresentation`: UTS #51; the fonts with
  color glyphs for the emoji presentation, the others for the text presentation), then in the order of the stack: the
  presentation is a preference, never a reason to draw a missing glyph. `SelectFont` returns a `Font`, which may be
  outside the stack: with `FontStack.WithInstalledFallback`, a cluster no font of the stack has is looked for by
  `InstalledFontFallback` (preferred families, color emoji families, the per-script families of
  `InstalledFontFallbackFamilies` with the current platform first, then every covering family, same style first, in
  the order of the collection), before the fonts that only have its first character. The families of a Han ideograph
  depend on the language of the style (`TextStyle.HanForms`, from its OpenType language tags): anything the fallback
  keeps that depends on that choice is keyed by it. The fallback caches the font of each cluster (per `HanForms`) and
  of each face, so a layout loads each font once and adjacent clusters share a font (one item). A result found while the
  file of a face could not be read (`SystemFontDescriptor.TryCovers`, or its loading) is kept for a second only.
  Tests use `SystemFontCollection.Create` on a temporary directory (`TemporaryFontDirectory`) and fonts whose advance
  says which one was chosen; only the smoke test in `FontTests` uses `Default`.
- **The steps of a paragraph**: levels, items (one level, script, font and shaping style each), shaping, lines, display
  order. An item is cut where shaping could differ, never where only the paint differs. A line break inside an item
  cuts it, and both parts are shaped again: no ligature or kerning pair spans two lines. The advance of each character
  (`Paragraph.Advances`) is what line breaking measures; it is refreshed whenever an item is shaped. Of the text
  after a line, only the start is shaped again (`ShapeStart`: two line widths, cut after a space, or at the first place
  a line can end at when none of the next 32 is after a space), and the rest is a pending item that keeps its advances:
  shaping the whole rest after each line made a layout quadratic. A cut that is not after a space can change the glyphs
  around it: the second half of the start keeps the advances of the longer text (`Item.HasAdvancesOfLongerText`), and is
  shaped again by the line that gets there. A line is still shaped as a whole: `BuildLine` merges the parts of a run that
  such a cut separated. Nothing a line does may read the rest of the paragraph: `FindBreak` stops once no later
  character can fit (`IsFull`, from the lowest sums of the advances that follow when some are negative), and jumps over
  the soft hyphens that follow. `TextLayoutTests.TheWorkOfALayoutGrowsWithTheLengthOfItsText` counts the characters read.
- **Shaped glyphs are kept where shaping them again gives them** (`Item.Shaping`, `CutGlyphs`, `MergeGlyphs`). An item
  whose glyphs are those shaping its characters alone gives keeps them when it is cut before the first glyph of a
  cluster the shaper did not mark unsafe to break (`GlyphInfo.IsUnsafeToBreak`): each part gets its glyphs, and
  `Shape` does not shape it again. Two parts of the same shaping, next to each other, are merged back without shaping.
  Anything else (a cut inside a cluster or before a marked glyph, a ruby base, what a line adds, a combined text)
  is shaped again, as before. A paragraph whose breaks are all safe is shaped once. The layout must stay the one
  shaping each part again gives: `TextLayoutEngine.Create(..., reusesShapedGlyphs: false)` gives it, and
  `TextLayoutTests` and the `imaging-text-layout` fuzz target compare the two. A difference is a missing mark of the shaper (see
  `TextShaperTests.ShapingTheTwoPartsOfATextCut...`), to fix there, not here.
- **Measuring a line** goes through `LinePen`: the width so far, and the aligned tabulation stop
  (`TextLayoutOptions.TabStops`) whose advance depends on the text after it, up to the next tabulation or the white
  space that hangs. `FindBreak`, `FindOptimalBreaks`, `Trim` and `BuildLine` all measure with it, so a wrapped line
  is as wide as it is drawn. Without stops, its arithmetic is the one of the uniform stops, operation for operation.
- **Optimal line breaking** (`TextLineBreakStrategy.Optimal`, `FindOptimalBreaks`) is a dynamic program over the
  break opportunities of the rest of a paragraph, from the advances it has before its lines are shaped again; each
  line it plans is checked with the current advances before it is built, and a line that no longer fits plans the
  rest again (a bounded number of times, then greedy). Its work is bounded too: it counts the characters it measures
  (`MaxOptimalWorkPerCharacter` per character of the rest of the paragraph, plus `MinOptimalWork`) and returns no plan
  beyond them, and the rest of the paragraph is broken greedily: without it, a paragraph whose lines hold many break
  opportunities (a wide layout) was quadratic. Greedy breaking stays the default and is not changed by it. The cost
  model is documented on `TextLineBreakStrategy.Optimal` and in `docs/Imaging/08-Text/04-TextLayout.md`: change
  both with it. `imaging-line-breaking` (a fuzz target) checks it against greedy breaking.
- **Justification between characters** (`TextLayoutOptions.Justification`) classifies each glyph in `BuildLine`
  (`JustificationClass`, only when it is used) and marks the opportunities in `Finish`
  (`MarkJustificationOpportunities`), in display order: the room goes after the last glyph of a cluster and its marks,
  so it never moves the glyphs of the cluster. `InterWord` keeps the marking of the spaces of `BuildLine` unchanged.
- **Lines follow each other in the text and cover it** (`TextLine.Start` and `Length`), whatever cut them: a width, a
  line break, a trimming. `IsTruncated` is the only way text is left out. The `imaging-text-layout` fuzz target checks it on random
  texts and options.
- **Transform, then flatten.** The control points of an outline are transformed to pixels with `Affine2D` (one fixed
  order of operations), then flattened by the unchanged `PathFlattener` with the tolerance of every other curve.
  Without hinting, no snapping and no rounding of advances: a run is positioned in whole font units, then scaled once.
  `TextLayout.ToPath` uses the same transform, and filling or stroking that path must stay bit-identical to
  `FillText` and `StrokeText` of a layout of one paint (`DrawingTextTests.DrawingALayoutIsDrawingItsPath`).
- **Hinting** (`TextLayoutOptions.Hinting`, `TextGlyphHinter`, `GlyphHinter` of the font code). `None` must keep the
  exact output of an unhinted layout: every hinting path is behind `_hinter is not null`. A hinted layout (horizontal
  only) decodes each distinct glyph once through a `GlyphHinter` per font and size, in the engine, and gives the
  outlines to the layout (`HintedOutlines`), which records them instead of decoding the glyphs: they are in font
  units, so the transforms of the glyphs do not change. With `Full`, `Shape` takes the hinted advance plus the
  rounded adjustment of the positioning, and `Finish` rounds the start of each line and the origin of each glyph;
  both modes round the baseline of each glyph. Measured equals drawn because the rounded positions are the ones
  recorded. The hinters rent from the allocators of the fonts and are disposed by `TextLayoutEngine.Create`.
- **Synthesis** (`TextStyle.Synthesis`, `GlyphRun.Shear` and `EmboldenWidth`). An oblique is a shear in the transform
  of the glyph (`Affine2D.ForGlyph` with a shear; `Then` on a path): exact, and everywhere the outline goes (fill,
  stroke, path, bounds). A bold is the fill of the glyph united with a stroke of its outline: `Emit` sends the outline
  a second time to the `Stroker` of the session, which shares the edges of the fill and whose pieces have the
  orientation glyphs are given. The fill sink is ended before the pieces are added (it truncates what it added last
  when a contour stays on the left of the frame). The bold is not in `ToPath` nor in `StrokeText`; the advances and
  the offsets it changes are made in `TextLayoutEngine.Embolden`, and `InkBounds` adds the reach of a miter.
- **One shape per paint, one orientation per glyph.** The glyphs and decorations of one paint are rasterized in one
  sweep, so overlaps are painted once. TrueType and CFF outlines turn in opposite directions: `Emit` reverses the
  edges of a glyph whose signed area is negative (`EdgeBuilder.NegateDirections`), otherwise overlapping glyphs of two
  conventions would cancel under the nonzero rule; decorations are emitted in the same orientation. A layout of several
  parts (paints, backgrounds, pens of the styles, color glyphs) is drawn twice by `DrawingSession.FillTextParts`: a
  first time with `_isPreparing`, where `Render` rents everything and paints nothing, then for real, which keeps
  "every rental happens before the first pixel write". Add a part to `DrawTextParts`, never a second prepare path.
- **What a style adds around its glyphs.** A background (`TextStyle.BackgroundBrush`) is a `DecorationRectangle` per
  line and per style, as tall as the primary font of the style, painted before every glyph of the layout; the pen
  of a style (`TextStyle.Outline`) is an index in `GlyphRun.Outline`, and `Emit` with that index sends its glyphs
  only, to a stroke, after every fill. Neither is an outline of the text (`ToPath`, `StrokeText`).
- **A placeholder is a tabulation with a size**: one item of one character (U+FFFC, which the Unicode algorithms
  already treat as an object: a line can end on both sides of it), no glyph, an advance, and a line that is as tall
  as it needs. Its rectangle is recorded by `Finish` where the glyphs are placed. The layout holds no image: a
  layout is immutable and outlives any image.
- **A fitted text is laid out at a scale** (`TextLayout.CreateToFit`): the engine multiplies every length of the
  styles by `_scale` (`GetSize`), and takes its box as arguments instead of the options. Read a size through
  `GetSize`, never `style.Size`, or a fitted text mixes two sizes.
- **A vertical layout is a horizontal layout, turned at the very end** (`TextLayoutOptions.WritingMode`,
  `VerticalLayoutData`). The engine works in the coordinates of a line for every writing mode: `u` along the line
  from its top and `v` across the lines, from the side the ascent of text on its side points to. Itemizing, line
  breaking, alignment, justification, trimming, decorations and hit boxes do not know about the writing mode; the
  engine only swaps the two limits of the box (`_maxWidth` is the inline limit) and, in `Finish`, turns each line:
  the point `(u, v)` of a line is drawn at `(lineRight - (v - line.Y), u)`. Do not add a second code path for vertical
  lines in a step of the engine: express it in the coordinates of the line.
  - What is drawn at a point is stored turned (`Positions`, `Decorations`, `Backgrounds`, `Placeholders`, `Lines`,
    `Width`, `Height`). What works along a line keeps the coordinates of the line in `TextLayoutData.Vertical`: the
    lines, the positions, the decorations and the backgrounds that a text on a path follows, and the lines that the
    hit boxes are relative to. `HitTest`, `GetCaretRectangle` and `GetSelectionRectangles` work on those and map
    their result per line (`GetLineRectangle`).
  - **Upright or on its side** is decided per grapheme cluster in `Itemize` (`IsUpright`: UAX #50 through
    `UnicodeProperties.GetVerticalOrientation`; a `Tr` character is upright when the `vert` feature of the font
    changes its glyph, which is probed once per glyph and cached). The orientation is part of an item: an upright
    item is shaped vertically (`TextShaper.Shape(..., isVertical: true)`), an item on its side horizontally. An
    upright cluster at an odd bidirectional level gets the next even level, so that upright text always reads from
    the top; `TextOrientation.Upright` clears every level.
  - **A sideways run only differs by the transformation of its glyphs** (`GlyphRun.IsSideways`,
    `Affine2D.ForSidewaysGlyph`, always through `GlyphRun.GetTransform`): its advances, offsets, kerning and shear
    are those of horizontal text. An upright glyph uses the transformation of a horizontal glyph, at the position
    its vertical origin gives.
  - **The baseline.** With `Mixed` and `Upright`, the line has a central baseline (`_hasCentralBaseline`): it is
    symmetric around it, upright glyphs are centered on it by their vertical origins, and an item on its side is
    shifted by `(ascent - descent) / 2` (`PlacedGlyph.BaselineShift`). With `Sideways`, the line keeps the
    alphabetic baseline and the metrics of a horizontal line: the layout is exactly the horizontal one turned a
    quarter of a turn clockwise, which is what `AVerticalLineOfTextOnItsSideIsAHorizontalLineTurned` asserts for
    the pixels, the lines, the carets, the selections and the hit tests. Keep that property: it is the cheapest
    test of everything that is turned.
- **Text on a path** (`TextLayout.EmitOnPath`, `PathMeasure`). The path is flattened by `PathFlattener` into chords;
  `PathMeasure` keeps each chord with its unit direction and the distance of its start. A glyph is placed rigidly at the
  anchor of its cluster (`TextLayoutData.Anchors`: the middle of the advance of the cluster, so a base and its marks,
  or the glyphs of a ligature, turn together) with the rotation `(dx, dy, -dy, dx)` of the chord under the anchor: only
  `+ - * /` and `Math.Sqrt`, never a trigonometric function. The text is on the left of the direction; `Side.Right` is
  the reversed path, not a mirror. A single closed contour wraps; several contours are concatenated; beyond the ends
  the first and last chords continue (`Extend`) or the cluster is dropped (`Clip`). Decorations are cut into one
  quadrilateral per chord, and more than one turn around a closed path is one turn (the work is bounded by the number
  of chords, not by the length of the text). The literals are whole-pixel rectangles on axis-aligned paths and a 3-4-5
  slope (`DrawingTextTests`).
- **Color glyphs** (`ColrTable`, `ColorGlyph`, `ColorSurface`, `DrawingSession.ColorGlyphs.cs`). The graph of paints
  of a glyph is walked once, when a layout is created (`TextLayout.Measure`), and written as a flat display list with
  the transformations resolved: fills of an outline or of the clip, clips (an outline, a box), layers and their
  composition. The walk validates everything the glyph refers to, charges `GlyphBudget` per paint, and leaves out a
  paint that refers to a glyph or a layer that is being painted. Drawing runs the list on a `ColorSurface`: layers of
  premultiplied single precision colors and clip masks over the box of the glyph on the canvas, filled row by row
  from the unchanged `CoverageRasterizer`, then composited onto the frames as a paint with a color per pixel.
  - **The surface a glyph paints is charged before it is drawn**, by the walk (`ColrTable.Builder`) and by
    `SvgGlyphRenderer.ChargePaintedSurface`: a few hundred bytes nest layers that cover the glyph a million times. It is
    counted in squares of an em, not in pixels, so that a glyph that loads at a size loads at every size; the first 32
    squares are free, and the default budget holds 154. The glyphs of the emoji fonts of the corpus paint 15.2 at most
    (Noto, median 4). A layer of an SVG glyph covers what is drawn on it, not the whole glyph.
  - `FillText` prepares every color glyph (`paint: false`: the surface of the largest one, the sweep of every
    outline) before any shape of the call is painted, then paints them after the shapes of the brushes.
  - Angles go through `DeterministicAngle` (series and square roots, in half turns), never `Math.Sin`, `Cos` or
    `Atan2`: the rule against trigonometric functions in drawing holds for the paints.
  - The degenerate cases are those of the specification, not of a renderer: equal sweep angles or stops at one
    offset give two colors when the color line pads and nothing when it repeats or reflects.
  - A bitmap glyph (`SbixTable`, `CblcTable`, `BitmapGlyphDecoder`) is a display list of one op, `FillImage`, whose paint is
    the image: decoded with the PNG decoder of the library under the limits of the font, scaled down once at layout
    time (`Resize`) when the strike is larger than the text, sampled bilinearly at draw time. The key of a color glyph
    in a layout is (font, glyph, palette) for paints and (font, glyph, size) for images. `FontFace.IsColorGlyph` is
    about `COLR` only: use `TryGetBitmapGlyph` for images.
  - Tests: literals on `FontSamples.ColorBoxes`, `ColorTransforms`, `ColorGradients` and `ColorClips` (rectangles on
    whole pixels, gradient values at pixel centers; `ColorFontTests`), and the images `hb-raster` draws for the fonts
    of the corpus (`Conformance/ColorFontConformanceTests`: two rasterizers do not give the same edge pixels, so
    the comparison is statistical). The glyphs the reference renderer does not draw as the specification says are
    listed in `FontCorpus.CharactersWithoutReference` with the reason, and are covered by literals. `hb-raster`
    needs `--font-ppem` to choose the strike of a bitmap font (without it, the largest), and draws an image one pixel
    higher than an outline (`FontRender.ImageShift`): a line of a bitmap font has no outline glyph for that reason.
    The literals of the bitmap glyphs are on `FontSamples.BitmapBoxes` (both table families, every index and image
    format).
  - An SVG glyph (`SvgGlyphRenderer`, `SvgGlyphDocument`, `SvgValues`) is drawn with the canvas of the library into an
    image of the pixels it covers at the size of the text (at most 4096 pixels a side, scaled beyond), which becomes a
    `FillImage` display list like a bitmap glyph: its key in a layout is (font, glyph, palette, size). `COLR` wins over
    `SVG `, which wins over the bitmaps; a document that cannot be read (not well-formed, no element for the glyph, a
    malformed compressed document, a value the canvas refuses) gives no glyph, and the next form is drawn. The XML is
    read without DTD processing nor resolver, every element, attribute, use and character of path data is charged to
    the `GlyphBudget`, and nothing is drawn beyond an em around the box of the font. Tests: literals on
    `FontSamples.SvgBoxes` and on documents compared with the same shapes drawn on the canvas (`ColorFontTests`), and
    the `imaging-svg-glyphs` fuzz target.
- **The layout overloads allocate nothing** once the scratch of the session has grown (`PerformanceContractTests`). The
  overload that takes a string creates a layout and is the documented exception.
- Tests: literals on the boxes font (rectangles on whole pixels at 16 pixels per em, compared with `FillRectangle`;
  `DrawingTextTests`, `TextLayoutTests`), layout against path on the fonts of the corpus, the `imaging-font` fuzz target, which
  lays out and draws with every mutated font, and `imaging-text-layout`. A defect the fuzzers find becomes a literal test.

### Shaping

`TextShaper` turns the characters of a run (one font, script, language and direction) into glyphs and positions in a
`GlyphBuffer`. It is in `Meziantou.Framework.Fonts`: see its [AGENTS.md](../Meziantou.Framework.Fonts/AGENTS.md).


## Performance work

- Remove unnecessary decodes, conversions and copies before micro-optimizing. Profile first and keep the evidence.
- Inflating was 70% to 99% of the decoding of PNG, OpenEXR ZIP/ZIPS and TIFF Deflate files with the zlib-ng of
  `System.IO.Compression` (which runs its generic C loop, `inflate_fast_c`, on Arm64). `DeflateInflater` replaces it
  there (libdeflate's tables and fast loop, `InflateBenchmarks`): it accepts exactly what zlib accepts (the rules of
  `inflate_table`, at most 286 and 30 codes, no distance before the start; `imaging-inflate-agreement` compares it with
  zlib-ng on arbitrary input). OpenEXR and TIFF take its result only for a complete datastream that fills the
  destination (and, for OpenEXR, occupies the whole chunk), which zlib accepts with the same bytes; every other chunk or
  block goes through zlib as before, so the errors and the blocks zlib accepts that are longer than their rows do not
  change. The PNG decoder streams its pieces through `PngZlibInflater`, which keeps the bytes of a step a piece holds
  in part (`DeflateInflater.Decode` restores the bit position and asks for more data), decodes at most 32 KiB ahead
  and never past the image data (and nothing after the passes of a reduced Adam7 image). Its tables (12 KiB) are cached
  per thread (`DeflateInflater.Rent`). End to end it is faster than zlib-ng on Arm64, and faster or tied on x64. Time it
  with a duration (`profile <method> 3`): `<n>x` has no warmup, so short operations may end before tier 1.
- In `DeflateInflater`, the time of a literal is the latency of a table lookup: the fast loop reads the next entry before it
  refills the bit buffer, and a block whose short codes are mostly literals (the filtered rows of a photo) gets a second
  main table (8 KiB, cached with the others) with two literals per entry, after 1 KiB of input. Building it earlier, or for
  every block, slows down the short blocks and the matches. The header of the block is most of the time of a stream of a
  few hundred bytes: the symbols without a code are skipped by groups of 8.
- Scalar kernels are the numerical reference. A vectorized kernel keeps its scalar version (`...Scalar`) and needs a
  test proving identical results (`VectorizedKernelTests`). No fused multiply-add in the DCTs. The resampler and the
  convolver add every tap with a fused multiply-add in the scalar loops (`Math.FusedMultiplyAdd`) and the vector loops
  alike, the vector loops only when the processor has the instruction (`Resampler.IsFmaAccelerated`): the software
  fallback of `Vector128.FusedMultiplyAdd` is exact but computed one element at a time. 8-bit resizes without
  translucent pixels in `Encoded` space take the integer path (`FixedPointResampler`): it is not correctly rounded (about
  0.2% of the samples one unit off, near a boundary; a plan whose error could reach one unit, a large reduction, keeps the
  double path: `FixedPointResampler.GetLargestError`), so the reference comparisons accept either neighbor within
  `ReferenceFilterResult.FixedPointTieWindow` for them; `Resampler.TestDisableFixedPoint` keeps the double path in a test.
  With translucent pixels, 8-bit resizes in `Encoded` space whose weights are small multiples of a power of two (a box or a
  bilinear filter that doubles or halves the image) take the `float` path (`DyadicResampler`): the sums are exact, and the
  quotients are far enough from the ties to be rounded as in the double path, so it gives the same samples. The proof
  is in the remarks of the class, and `DyadicResizeRoundsEveryQuotientNextToATieAsTheDoublePrecisionPath` checks every tie:
  a change of its limits (7 fractional bits for both axes together, no negative weight) needs both again.
- Divisions and square roots of `double` are no faster per element in `Vector128` than in scalar code on Arm64 (Apple
  M series): vectorizing a formula bound by them gains nothing. The threshold of Sauvola (`Thresholder.CompareSauvola`)
  is computed with the reciprocals of its divisions instead: a luma more than 10^-12 of the magnitude of the formula away
  from that threshold is decided by it, and the others by the exact formula, so the masks are bit-identical
  (`AdaptiveThresholdsMatchTheScalarReference`, and the brute-force formula of the `Threshold` fuzz target). It needs
  the numerator of the variance exact in `double`, so `area^2 * max^2` below 2^52; otherwise the exact formula runs. Measured on the 883 images of the barcode samples (Gray8, windows of 15 to 201): 7.7 to 5.3 G instructions,
  1.5 to 0.9 G cycles, with the row update in one pass and the luma of gray pixels copied.
- An AV1 kernel whose taps may be outside the frame (the edges of CDEF) copies the block to a window and marks the missing
  samples with 0x8000: the difference with a sample is always large enough for the constrain function to return 0, so
  the kernel of the interior blocks filters the window without a mask.
- A kernel that only has an `AdvSimd` path runs its scalar reference on x64. The AV1 vector kernels use `Av1Simd` for
  what `Vector128` does not express: each operation has an `AdvSimd` and an SSE branch, so the x64 branch only runs on
  x64 (the Windows and Linux CI legs, or an x64 machine). The inverse transform kernels are written once over
  `ILanes`: with AVX2, blocks at least 8 wide run the column pass 8 columns at a time in `Vector256`. A block whose coefficients are small
  (`FitsShortLanes`: a bound of the sum of the dequantized magnitudes, true for more than 95% of the 8-bit blocks) runs
  them in 16-bit lanes (`ShortLanes`) whatever its bit depth: no clamp can apply, so the result is the same. A change of a
  kernel or of the rounding needs the bound checked again (`Av1ShortLanesTransformsMatchTheScalarReferenceUpToTheirLargestMagnitudes`
  and the `imaging-av1-transform` fuzz target). Lossless blocks
  (4x4 Walsh-Hadamard) have their own kernel (`TransformLosslessVector`). The encoder search does not call it: it copies
  the source, which is what a lossless transform block is reconstructed as
  (`TheReconstructionOfALosslessBlockIsItsSource`). Measured on 256x192 and 128x128 stills (instructions, efforts 0 to 7), the
  context snapshots of the search are at most 2% of a lossless encode and 5% of a lossy one, the pixel snapshots at most
  1.5%: not worth undo logs.
- `Vector256` (AVX2) and `Vector512` (AVX-512) paths never run on Arm64. Test them on an x64 machine three ways: by
  default, with `DOTNET_EnableAVX512=0` (`DOTNET_EnableAVX512F=0` leaves `Vector512` accelerated on .NET 11) and with
  `DOTNET_EnableAVX2=0` (it turns off AVX2, FMA and `Vector256` together; `DOTNET_EnableAVX=0` changes nothing), and check
  with a deliberately broken path that each setting runs the path it is meant to. `VectorizedKernelFallbackTests` runs
  `VectorizedKernelTests` again in a child process with each of these settings and `DOTNET_EnableHWIntrinsic=0` on x64
  (the CI legs included), so a kernel tested there has its narrower paths and its scalar fallback tested too.
- `PngFilters` (`Internals/Codecs/Png/PngFilters.cs`) is also compiled into Meziantou.Framework.Pdf, in its namespace
  (`MEZIANTOU_FRAMEWORK_PDF`), which reverses the PNG predictors of `FlateDecode` and `LZWDecode` with it: a change to it
  changes both, and the tests of Pdf (`PdfFilterTests`, `PdfVectorizedFallbackTests`) compare it with the scalar reference of
  the predictors.
- A function that encodes a value with `Math.Pow` and rounds it to an 8-bit sample is replaced by its thresholds
  (`QuantizationThresholds`, built lazily from the scalar function and compared with it around every threshold): the
  linear-light `Store` of `WorkingSamples` and the linear-light compositing of drawing use it, and so do the 8-bit ICC
  conversions whose last stage is the inverse tone curves of a matrix-based destination
  (`IccPipeline.GetByteOutputTables`, one table per channel and per pipeline, built once the pipeline has converted
  `ByteOutputTablesThreshold` colors so that small images never pay for them; identity curves are cheaper than a table
  and are evaluated). A function that is not monotone at the scale of the last bits of its input (PQ, a decreasing tone
  curve) gets no table and keeps the scalar path. 16-bit samples get no thresholds: 65,535 of them cost far more
  evaluations than the 256 of 8 bits (a bisection and a check around each one), more than most images. Their inputs
  are covered instead: a 16-bit conversion of at least `IccUInt16InputTables.Threshold` colors (`ConvertColorProfile`
  counts every frame, `IccColorTransform` a call) reads its first stage (one curve per source channel) from a
  65,536-entry table per distinct curve, built with the same evaluation of every sample value, so it is exact, and
  rented from the scope of the conversion (a scope of the default limits for `IccColorTransform`). The last stage of a
  16-bit conversion is still evaluated: its inputs are the doubles that come out of a matrix, not 65,536 values.
- Half of the decoding of a lossy WebP is the token loop (`Vp8Decoder.DecodeBlocks`), bound by the latency from one boolean
  to the next and by the mispredicted branches. `Vp8BoolDecoder` holds the range as `R << 24`, so that its update is a
  multiply-add, a count of leading zeros and shifts; each outcome of a boolean leads to its own code (no merged result
  tested again), the refill has no unpredictable branch, and the state must stay in registers: no call in the loop, and
  check the disassembly for spills after a change. A path must not consume more than the 33 bits a refill guarantees (the
  remarks of the method list the longest ones).
- VP8 reconstruction and loop filtering on Arm64 keep the pixels of a macroblock in vectors
  (`Vp8Reconstruction.ReconstructSubBlocks`, `Vp8LoopFilter.AdvSimd.cs`) instead of reading back, with a wider load, what
  the previous block or edge stored. The 16-bit inverse DCT is exact for coefficients below 2048 only.
- The decoding of a GIF is its LZW loop, then the palette. `GifLzwDecoder.DecodeStrings` decodes the usual codes without a
  branch that depends on the pixels: a code is read at its bit position (no refill), a literal is a string like the others,
  and strings of up to 8 indices are two unconditional stores. Everything else (clear and end codes, errors, the ends of the
  input and of a row) stops the loop before the code and goes through `DecodeCode`, one code at a time; the
  `imaging-gif-lzw` target compares both with a literal decoder of the specification. No call in the loop: a copy through
  `Span.CopyTo` made it 40% slower on every image, since the state left the registers. The state must stay in its size
  class of the pool (40 KiB): chunks of 8 indices would charge more memory to the operation.
- Default parallelism is one worker (`ImageConfiguration.MaxDegreeOfParallelism`; -1 is one per processor, so the code
  reads `EffectiveMaxDegreeOfParallelism`, never the public property). Only `Resize`, the transformations,
  `Convolve`, the blurs (`GaussianBlur`, `BoxBlur`, `MedianBlur`, and `PercentileFilter`, which shares the median's
  plan), `Sharpen`, `DetectEdges`, `BilateralFilter` and `RadialBlur` (every pixel computed alone from a
  `WorkingFrameCopy`), the `Pixelate`, `OilPaint` and
  `Flatten` effects (`EffectScratch`), the blurs, the shadows and the filters of a drawing session (`EffectWorkers`), `CloneAs` from or to a floating-point format (the integer conversions cost about a copy), the `ImageSimilarity` metrics (SSIM, PSNR, SSIMULACRA 2, Butteraugli, at every
  `SimilarityPrecision`) and the
  codec work listed below are parallel, and their result must not depend on the worker count (`ParallelConvolutionTests`,
  `ImageSimilarityTests.Metrics_DoNotDependOnTheWorkerCount`: a frame needs 65,536 pixels to get several workers). Split
  rows with `RowBands`: a worker writes only its own rows, and reads the rows of its neighbors from copies taken before any
  row is rewritten (halos). A floating-point sum is never split by worker: sum bands of `RowBands.SumBandRows` rows, a
  constant, and add the band sums in band order (`RowBands.Sum`), so one worker and sixteen add in the same order. Integer
  sums are exact and can be split any way. When the rows a worker reads can fail (samples without an 8-bit value), use
  `RowBands.RunParallelInBandOrder`, which throws the error of the first failing band, as one worker would. Rent the
  scratch of every worker on the calling thread, before any pixel changes. The HEIC
  and AVIF decoders decode the tiles of a grid of at least 65,536 samples concurrently (`HeifGridTiles.Decode`,
  `HeifGridWorkers`). There are no batches: a worker that finishes a tile takes the next thing to do, since waiting for the
  slowest tile of each batch left a third of the time of 15 workers unused. The structure parser and the
  `InputResourceTracker` are not thread-safe: only the turn uses them, which one worker at a time takes, whichever is free,
  to prepare and to consume the tiles in their order (each worker charges its hidden pixels to a tracker of its own,
  merged in tile order). Keep the turn off the calling thread alone: while it decoded a slow tile, the finished ones waited
  for it. One tile per worker is decoded ahead; more of them only cost memory. The turn shares its long operations with
  the other workers (`HeifGridWorkers.RunInItemOrder`, never `RowBands`, whose threads would add up to the ones that decode).
  A HEIC grid without alpha plane has no planes: the rows are converted from the pictures of the tiles
  (`HeicTileRowImage`), since copying them to a buffer first took as long as their conversion. The pixels and the errors are
  those of one worker (the error of the first tile that fails, a cancellation first; `HeicDecodingTests`,
  `AvifDecoderTests`), and so is the smallest live-allocation limit that decodes a file: when the workers exceed the limit,
  the tiles decoded ahead are released, and the rest is decoded one tile at a time. A still HEIC or AVIF image that is not
  derived is not zeroed first (`BeginFrame(..., isFullyWritten: true)`): every row is written, or the decoding fails. The HEIC
  and AVIF encoders code the tiles of such a grid (`HeicEncoder.GridTileSize`, `AvifEncoder.GridTileSize`) the same way
  (`HeifEncoderSession.EncodeTiles`): each worker has encoders of its own, created with the session and charged to its
  scope, and the coded tiles are appended in tile order, so the file is byte-identical to one worker's
  (`HeicEncoderTests`, `AvifEncoderTests`). A worker codes its next tile with the same encoders after a `Reset`, which
  must code it as a new encoder would (`HevcEncoder.Reset`, `Av1Encoder.Reset`). The AV1 post-processing filters
  (`Av1PostFilter.Apply`) of a frame of at least 65,536 pixels run by bands of whole groups of 16 luma rows
  (`Av1PostFilter.GetBandRow`), one stage after the other: the loop filter one pass at a time (an edge reads at most half
  the transform block on each side, so the edges of different rows of a pass never share a sample), CDEF from copies of
  the 2 unfiltered rows on each side of every band edge (`Av1Cdef.SaveBandEdge`), the upscaling by rows and the loop
  restoration by stripes (a stripe reads only its own rows and the saved deblocked boundaries). Each worker rents its own
  rows and scratch. The tiles of a grid that several workers decode filter their frames on their own worker
  (`AvifDecoder.DecodeImage`), so the threads never multiply; a single item, or a grid decoded by one worker, gets the
  configured count. `Av1PostFilter.TestIgnoreMinimumSize` makes `Av1DecoderConformanceTests` decode every vector by 2, 3
  and 16 workers against the reference digests. Measured on 3840x2160 single-frame files (Release, net11.0, M5 Pro, one
  worker): the loop filter and CDEF are 25% of the decoding time of our default-effort output and 39% at quality 40,
  which decode 1.27x and 1.45x faster with 8 workers (the bound is ~1.5x). The HEVC in-loop filters
  run by bands of rows too (`HevcDeblockingFilter.Apply`, `HevcSampleAdaptiveOffset.Apply`), whatever the substreams of
  the picture. The operations that cost little per pixel (these filters, the conversion of the rows by `HeifFrameWriter`,
  the zeroing of an image) get fewer workers on a small image
  (`RowBands.GetLightWorkerCount`: starting a worker costs more than converting a few thousand pixels) and several bands
  per worker (`RowBands.GetBandCount`), so that they do not wait for a worker on a slow or shared processor. Run them with
  `RowBands.RunParallelInItemOrder`, which does not wait for the workers that the thread pool has not started: with
  `Parallel.For`, zeroing an image took seconds when the threads of the pool were blocked. The memory
  they add for their workers must not fail a file that one worker decodes: catch the `ImageResourceLimitException` of
  that rental and run on the calling thread. The JPEG XL encoder and
  decoder code the groups of a frame of at least 65,536 pixels concurrently (`JpegXlGroupWorkers`): a worker is a copy of
  `JpegXlVarDctEncoder` or `JpegXlVarDctDecoder` that shares the arrays of the frame, writes them only in the rectangle of
  its group, and owns its working memory; what is computed on first use (matrices, orders, ranks) is computed before the
  workers start; a group section is written in a writer of its own and appended in order (sections start at a byte
  boundary); the counts of the entropy code are added up from one code per worker. The bytes, the pixels and the error
  (the one of the first failing group) never depend on the worker count (`FilesWrittenByWorkersAreTheFilesOfOneWorker`,
  `FramesDecodedByWorkersHaveThePixelsOfOneWorker`). The restoration filters of the decoder run by row bands
  (`JpegXlRestorationFilters`), each with its own pipeline: they filter in place, so the rows a band reads around it (the
  sum of the reaches of the filters, 7 rows at most) are copied before any band starts, and each filter of a band also
  produces the rows around it that the next filters read (`RestorationFiltersMatchTheFiltersAppliedToTheWholeFrame`
  splits frames down to bands of one row). The LF groups of the decoder are decoded by `JpegXlGroupWorkers` too, each with
  a bit reader of its own. The rows are computed and stored by bands (`DecodedFrameSink.WriteRows`, which any decoder with
  random access to its samples can use), and the conversion of a frame from XYB is deferred to that step
  (`JpegXlImageBuffer.PendingRowTransform`) when nothing else reads the converted samples: a row is converted while it is in
  the cache. When the rows are stored while the groups are decoded (`JpegXlRowDecoder`), the workers take the parts of the
  bands that are ready first (32 rows: with 64 or whole bands, the last parts leave workers idle), then the groups in their
  order; the first group that fails gives the error (`RowsStoredWhileTheGroupsAreDecodedAreTheOnesOfTheWholeFrame`,
  `DamagedRowsOfGroupsFailWithTheSameErrorWhateverTheNumberOfWorkers`). A sink clears the image that it allocates, unless
  the decoder writes every pixel or fails (`BeginFrame(..., isFullyWritten: true)`): touching the pages of a large image for
  the first time on the calling thread took longer than the workers needed to write them. The planes of the frames that
  keep their samples are not pooled: an experiment that kept them (143 MB for 12 megapixels) saved 1.5 to 3 ms of 27 with
  12 workers and was slower with one. The codecs below (issue #3752) follow the same contract: the input parser
  and the `InputResourceTracker` stay on the calling thread, every worker's state is rented on the calling thread before
  the work starts, and the bytes, the pixels and the error (the first failing unit in order, a cancellation first) are
  those of one worker. A codec called by an already-parallel caller (a JPEG or JPEG 2000 block of a TIFF, a tile of a
  HEIC or AVIF grid decoded alongside others) uses one worker, so the threads never multiply.
  - JPEG (`JpegReconstruction`, `JpegEncoderCodec.TransformRows`): batches of 4 MCU rows per worker. The entropy-coded
    data is decoded and coded on the calling thread, in order. The decoder keeps the quantized coefficients of a batch
    (a ring that `JpegSequentialScanDecoder` fills with `deferTransforms` for a streamed Huffman frame, or the whole
    coefficients of a progressive frame at EOI), runs the inverse DCT by row ranges, then writes the bands that have
    their lower context row, each worker with its own `JpegBandWriter`, into planes that hold the batch and the two rows
    before it. A truncated frame first reconstructs its decoded rows, so it shows the rows of one worker. The encoder
    converts, downsamples and transforms a batch, counts the AC symbols for the computed Huffman tables, stores the
    coefficients and codes them in order. Arithmetic-coded
    sequential frames, lossless frames and datastreams handed to a `JpegSampleReceiver` (TIFF) use one worker. Restart
    intervals are not decoded in parallel: entropy decoding is 35-50% of the decoding time, and keeping the error of one
    worker would need a pause hook in the push parser. The gain is small (about 1.3-1.5x with 8 workers on 2048x1536
    baseline) and sensitive to machine load, since the batches are short (`FramesDecodedByWorkersHaveThePixelsOfTheContract`,
    `FramesReconstructedByWorkersHaveThePixelsOfTheContract`, `FilesWrittenByWorkersAreTheFilesOfOneWorker`).
  - TIFF (`TiffBlockWorkers`): LZW, Deflate and CCITT strips and tiles, by batches of one block per worker. The calling
    thread reads and charges the input (`TiffBlockReader.Fetch`) and writes the rows in order; each worker decompresses,
    undoes the predictors and converts YCbCr units in a `TiffBlockReader.Workspace` rented whole after everything else of
    the decode, so the worker count is capped by the live bytes left (`GetWorkerBytes`) and a limit fails as it does for
    one worker. Uncompressed and PackBits blocks (a copy) and JPEG and JPEG 2000 blocks stay on the calling thread. The
    encoder compresses LZW and Deflate strips into outputs pre-grown to a proven bound (`TiffLzwEncoder.GetMaxEncodedLength`,
    9/8 for Deflate) and appends them one per `EncodeStrip` call, so the bytes and the flushes are those of one worker
    (`BlocksDecodedByWorkersHaveThePixelsOfOneWorker`, `StripsCompressedByWorkersAreTheFileOfOneWorker`). Its batches hold
    up to `BlocksPerWorker` (4) strips per worker, as many as the live bytes left allow, split evenly over the page, and
    each worker takes the next strip of the batch (`RowBands.RunParallelInItemOrder`): with one strip per worker, waiting
    for the slowest strip of each batch and a last batch of a few strips cost a 1080p Deflate page 25% on 24 threads.
  - OpenEXR (`ExrDecoder`, `ExrEncoderCodec`): a chunk is compressed on its own and covers pixels no other chunk covers
    (one offset per index, and a chunk carries its coordinates). The chunks are copied to a batch (at least 2 chunks and
    1 MiB per worker) that the workers decode, each with its own `ExrChunkDecompressor`. The data of a batch are in
    segments of 4 MiB (or of the largest chunk), rented as they are needed: the pool keeps no buffer above 8 MiB, and one
    of 24 MiB per file made a small file slower with 24 workers than with 4. A conversion that cannot fail and needs nothing
    of the whole image (HALF channels to `RgbaFloat`) is applied to each chunk (`ExrDecoder.CanConvertChunks`): the staging
    image cost as much as the decompression with several workers. The others keep it, and convert it by bands
    (`DecodedFrameSink.WriteRows`). The frame or the workers that exceed the live-allocation limit fall back to the
    staging image or to fewer workers. The structure parser has the
    batch decoded before it asks for more input or throws (`ExrStructureParser.NeedChunkBytes`, the catch in `Parse`), so a
    pending chunk never outlives a `Parse` call; its requests read the next batch ahead, so a stream gives it whole. The
    encoder checks the samples by row bands (`RunParallelInBandOrder`) and compresses batches of chunks into slots as
    large as the one-worker buffer, written in order; a batch never crosses a level of a tiled image, whose generation
    precedes it (`ChunksDecodedByWorkersHaveThePixelsOfOneWorker`,
    `WorkersReportTheErrorOfTheFirstChunkOfTheFileThatFails`, `FilesWrittenByWorkersAreTheFilesOfOneWorker`).
  - JPEG 2000 (`Jpeg2000Workers`): the packets are read in order on the calling thread; then each worker takes the next
    code-block of a tile with block decoders of its own (Tier-1, HT and its SigProp flags, the buffer that joins
    segments), sized to the largest code-block of the tile. A code-block reads only its own segments and writes only its
    own area. The wavelet transformations are split by bands of rows and of 64-column strips, one pass after the other
    (`Jpeg2000Dwt` overloads with a scratch per worker), and the component transformation and level shift by ranges of
    samples. The encoder codes the code-blocks by batches (worker w of n codes blocks w, w+n, ...) into buffers of its
    own, appended in order before `Assemble`. Tiles are still decoded one after the other, and `Jpeg2000SampleDecoder`
    (TIFF) uses one worker. `Jpeg2000Workers.TestIgnoreMinimumSize` makes `Jpeg2000DecoderConformanceTests` decode every
    fixture with 2, 3 and 16 workers.
  - AV1 (`Av1TileWorkers`): the tiles of a tile group. A tile starts from the frame context, clears the above context of
    its columns (per worker: `Av1TileScratch.PrepareAboveContext`, since the clear reaches 32 entries past the tile and
    the tiles of a column share it), treats blocks outside it as unavailable, and writes the frame only where its blocks
    are; the worker of `context_update_tile_id` saves its own distributions, and the coding diagnostics (`Av1Tools`) are
    merged after each run. The tile sizes are read on the calling thread first. The encoder codes the tiles of a frame
    that has several (the layout is the minimum, so frames wider than 4096 pixels, unless `AvifEncoder.AutoTiling` asks for
    `Av1Encoder.GetAutoTileLayout`; never a function of the worker count) with an `Av1EncoderWorkspace` per worker that
    shares the source planes, and appends them in order; intrabc frames use one worker. The size-based layout (4x2 tiles
    for 3840x2160, like libavif's autotiling) costs +0.3% (effort 5) to +0.6% (effort 0) at equal PSNR even with one
    worker, so it is an opt-in. `Av1TileWorkers.TestReverseOrder` runs the tiles from the
    last one so that the tests check independence whatever the scheduling (`DecodedPlanesDoNotDependOnTheNumberOfWorkers`,
    `TilesDecodedByWorkersFailWithTheErrorOfTheFirstFailingTile`, `TilesEncodedByWorkersAreTheTilesOfOneWorker`).
  - HEVC (`HevcSliceCoder.Substreams.cs`, `HevcSubstreamWorkers`): the substreams of a slice segment that start at an
    entry point (its tiles, and its rows of the wavefront). A substream starts with initialized or synchronized contexts
    and SliceQpY, and reads no block of another tile; a row of the wavefront waits until the row above has decoded the
    next column (or its tile's last), and starts from the contexts that row stored after its second coding tree block.
    `HevcSubstreamJob` has a monitor per substream, and publishing a block wakes the row below only when that row waits for
    this block: with one monitor for the picture, every block woke every waiting row, and 24 workers were slower than 12.
    The entry points and the errors are then checked in substream order, as the sequential decoding does. When a slice
    segment ends before its last entry point (kvazaar), the blocks decoded past its end are reset to their
    `BeginPicture` state (`HevcPictureState.ClearCodingTreeBlocks`). Slices or slice segments that each hold one tile or
    row stay sequential; the in-loop filters run by bands of rows after them. The encoder writes no tiles. `HeicPictureEncoder` turns on
    `HevcEncoderSettings.Wavefront` (one substream and entry point per CTB row) for a still picture of at least
    `RowBands.MinPixelsForParallelism` samples with 2+ CTB rows and columns, so that our own files decode in parallel;
    never for grid tiles (`HeifPictureSettings.GridTile`: the tiles are already decoded one per worker) nor for the
    pictures of a sequence. On a 3840x2160 photo at effort 5 and equal PSNR it costs +0.63% at quality 30, +0.10% at 50 and
    nothing from 75 up (-0.02% at 75, +0.002% at 90, -0.06% lossless); a near-flat synthetic image whose file is 28 KB
    pays +1.9% at quality 50 (one entry point per row weighs more in a tiny file). There is no public opt-out (the user's call).
    `HeicPictureEncoder.TestWavefront` forces it on every picture, for the test that decodes a grid of wavefront tiles.
    `HevcDecoder.TestIgnoreMinimumSize` makes `HevcDecoderConformanceTests` decode the tile and
    wavefront vectors by 2, 3 and 16 workers.

  - The block-compressed formats of `DdsEncoder` and `Ktx2Encoder` are encoded by rows of blocks (`TextureSurfaceEncoder`):
    BC7 `Thorough` is 5.7x faster with 8 workers, ASTC 6x6 `Thorough` with mipmaps 6.9x.

  Other decoding, encoding and drawing stay sequential.
- HEVC entropy decoding (`HevcCabacEngine`, `HevcSliceCoder.Residual.cs`) is bound by latency: a bin that has the context of
  the bin before it waits for the store of that context, then for two loads.
  - Keep the bins of a sub-block in `NoInlining` methods that call nothing while they decode, on a local copy of the engine,
    or the JIT spills its registers. They read ahead of the data (`BeginReadAhead`), and `EndReadAhead` reports a
    truncation, before any other error of the bins.
  - A run of bins of one context keeps its `Transitions` item in a register. This is slower for 4x4 blocks, whose
    successive coefficients have different contexts.
  - Bypass bins are the quotient of one division, 40 at a time.
  - The 16-bit kernels depend on the bit depth: `HevcDeblockingFilter.MaxSegmentBitDepth` (a sum of 12 samples) and
    `HevcInverseTransform.MaxAddBitDepth` (saturated residuals). Deeper pictures use the scalar or 32-bit path.
- JPEG decoding.
  - `JpegSingleIdct` computes the inverse DCT in single precision, and only keeps a block when the bound of its rounding
    error proves that every sample is the one of the double-precision transform; `JpegIdct` computes the other blocks. A
    change to one of them changes the proof: the bound is derived in the comments of the type.
  - The refinement scans of progressive frames gather the correction bits of a block in one integer and apply them at its
    end. A block without a nonzero coefficient needs no walk over the zero ones (most blocks of smooth images): keep that
    path apart, the general one is up to 30% slower there.
- Texture blocks (`BlockDecoder`, `AstcBlockDecoder.Ldr.cs`, `Etc2BlockDecoder`) are decoded straight into the rows of the
  image, four texels per vector, with the palette or the endpoints in vector lanes. Their tests hold or call the scalar version.
  `AstcBlockDecoder.TryDecodeLdr` declines the blocks it does not decode (HDR, void extents, illegal encodings), which
  `DecodeScalar` handles with the errors. Meziantou.Framework.WebPlatform compiles these files too
  (`SoftwareTexels`): build it and run its WebGPU tests after a change.
- Static row callbacks allocate nothing per row (`PerformanceContractTests`).
- This repository builds with the updated memory-safety rules: wrap `MemoryMarshal`, `Unsafe` and `Vector*.LoadUnsafe` /
  `StoreUnsafe` calls in `unsafe(...)`, or in an `unsafe { }` block for a statement.
- Benchmarks (BenchmarkDotNet, `benchmarks/Meziantou.Framework.Imaging.Benchmarks`) are compared on the same machine only:

  ```shell
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- --inProcess --filter "*PngBenchmarks*"
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- service --seconds 10
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- webp-quality 512 3
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- jxl-quality 512 3
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- profile PngBenchmarks.SaveLarge8 20
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- profile PngBenchmarks.SaveLarge8 50x
  dotnet run -c Release --project benchmarks/Meziantou.Framework.Imaging.Benchmarks -f net10.0 -- profile TextBenchmarks.LayoutTibetan 200x
  dotnet run eng/compare-benchmarks.cs -- <baseline>/results <current>/results
  ```

  `Workloads/` has no BenchmarkDotNet dependency: the conformance tests compile it to validate the workload outputs.

  `profile` prints the mean, the minimum and the median time of an iteration, the managed bytes allocated per iteration and
  what the shared buffer pool did. `<n>x` runs a fixed number of iterations instead of a duration: on a busy machine,
  compare two builds with a process counter that does not depend on the load (`/usr/bin/time -l dotnet
  Meziantou.Framework.Imaging.Benchmarks.dll profile <Class.Method> <n>x` reports the retired instructions and the cycles on macOS; subtract a
  `1x` run to remove the setup) rather than with wall-clock times.
- The stack sampler of `dotnet-trace` blames the method that holds the next safe point, and it also samples the setup of
  the benchmark class: confirm a hot spot by timing the stage (temporary `Stopwatch` counters) before optimizing it.

## Projects

| Path | Content |
| --- | --- |
| `src/Meziantou.Framework.Imaging` | The library and the package README (`readme.md`) |
| `tests/Meziantou.Framework.Imaging.Tests` | Tests that are not about one codec: image model, pixels, memory, metadata, readers and writers with test codecs, format detection, defaults, API surface, the corpus and harness self-tests, the documentation examples |
| `tests/Meziantou.Framework.Imaging.Processing.Tests` | Processing, resampling, convolution, automatic cropping, drawing and color conversion, with their golden and reference suites |
| `tests/Meziantou.Framework.Imaging.<Codec>.Tests` | One project per codec (`Png` with APNG, `Gif`, `Jpeg`, `JpegXl` with the transcoder, `Jpeg2000`, `WebP`, `Qoi`, `Bmp`, `Tga`, `Pnm`, `Tiff`, `Ico` with CUR and ANI, `Av1`, `Avif`, `AvifEncoder`, `Hevc`, `Heic`, `HeicEncoder`, `Exr`, `Radiance`, `Psd`, `Dng`, `Dds` with the block decoders, `Dpx` with Cineon, `Ktx2`): its unit tests (no fixture file), its conformance tests under `Conformance/`, and the generic suites for its fixtures and its encoder |
| `tests/Meziantou.Framework.Imaging.Tests.Shared` | Sources compiled into every project above (no project file): `Helpers/`, the generic suites over the corpus (`Suites/`) and `Imaging.Tests.Shared.props` |
| `tests/Meziantou.Framework.Imaging.InteropTests` | Files produced by the encoders are decoded by pinned external tools |
| `tests/Meziantou.Framework.Imaging.TestHarness` | Shared, test-framework-agnostic support: corpus manifest, raw-buffer comparison, independent reference readers, tool helpers |
| `tests/Meziantou.Framework.Imaging.AotSmoke` | Console app exercising every format; published with NativeAOT |
| `tests/Meziantou.Framework.Imaging.AotTests` | Console app that enables a few decoders only: checks the disabled ones, and that the unused codecs are trimmed |
| `tests/Meziantou.Framework.Imaging.Fixtures` | Golden corpus, manifest, provenance and licenses ([README](../../tests/Meziantou.Framework.Imaging.Fixtures/README.md)) |
| `fuzz/Meziantou.Framework.Imaging.Fuzz` | Coverage-guided fuzz targets seeded with the corpus, with their structure-aware mutators and the committed regressions (`Regressions/`) |
| `tools/Meziantou.Framework.Imaging.CorpusGenerator` | The reviewed recipe of every fixture; never run by the tests |
| `tools/Meziantou.Framework.Imaging.Av1TableExtractor` | Generates the constant tables of the AV1 decoder from the AV1 specification |
| `samples/Meziantou.Framework.Imaging.Samples` | Usage examples: the source of every C# block of the documentation |
| `benchmarks/Meziantou.Framework.Imaging.Benchmarks` | BenchmarkDotNet workloads |

## Tests

```shell
for project in tests/Meziantou.Framework.Imaging*.Tests; do dotnet test --project "$project"; done
dotnet test --project tests/Meziantou.Framework.Imaging.Png.Tests/Meziantou.Framework.Imaging.Png.Tests.csproj --framework net11.0
dotnet publish tests/Meziantou.Framework.Imaging.AotSmoke -c Release -f net11.0 --use-current-runtime -o artifacts/aot
```

- **One test project per codec.** The unit and conformance tests are split so that CI runs them in several jobs
  (`$ImagingProjects` in `.github/workflows/ci.yml`); none of them needs an external tool or network access. The suites
  that run every fixture through the decoders (identification, loading, sequential reading, truncation, limits, accounting,
  fault injection) and every encoder through the save fault injection live once in `Tests.Shared/Suites` and are compiled
  into each codec project, which declares its part in its project file: `ImagingTestFixtureFormats` (manifest formats) and
  `ImagingTestEncoders` (`CorpusScope` filters the cases). The sources of the encoder suites are never filtered: an encoder
  is tested with the fixtures of every format. `CorpusScopeTests` fails when a format or an encoder belongs to no project
  or to two.
- **Adding a codec**: create `tests/Meziantou.Framework.Imaging.<Codec>.Tests` from an existing codec project, set its two
  scope properties, add its `InternalsVisibleTo` to the library, add the encoder name to `CorpusScope.AllEncoderNames` and
  to `FaultInjectionTests.LoadForEncoder`, add the project with a weight to `$ImagingProjects` in `ci.yml`, and run
  `dotnet run ./eng/update-all.cs`. A helper used by several projects goes to `Tests.Shared/Helpers`; a test class never
  calls a member of a test class of another project.
- **Expected values come from independent sources**: hand-computed values, specifications, independent decoders or the
  reference readers of the test harness. Never produce a decoder expectation with our encoder or compositor, and never
  use the code under test as its own oracle.
- Lossless comparisons are exact, 16-bit low bits included. Lossy comparisons use an independent decoding of the same
  input with a narrow, justified, per-fixture tolerance. Alpha and structure are always exact.
- Unit, conformance and fuzz tests must not need an external tool or network access.
- **Generated tables of the text code.** `OpenTypeLanguageTable.g.cs` (`language-tags`) and
  `ArabicPresentationForms.g.cs` (`arabic-forms`) are written by commands of the corpus generator from sources that
  are not committed and are pinned by a hash: run the command without `--write` to check that a table is what its
  sources give, after downloading them from the addresses the command names.
- **DNG and JPEG XR fixtures are random-access inputs.** The DNG ones are the first format of the corpus that a sequential `ImageReader`
  rejects: `FixtureTraits.IsReadByRandomAccessOnly` removes the reader cases of the shared suites for them, a DNG file
  with a preview may end with bytes a load never reads (`FixtureTraits.HasPreview`), and its header identification
  reads the whole input (the first directory follows the samples).
- **KTX 2.0 has no corpus** (a random-access container: the corpus suites read every fixture sequentially).
  `tests/Meziantou.Framework.Imaging.Ktx2.Tests/Files` holds files written by KTX-Software, astcenc and basisu, with the
  SHA-256 of the reference image of every subresource in `files.json`; the `ktx2` command of the corpus generator
  (`Ktx2Corpus.cs`, macOS only) writes them and asserts the cross-checks. The references: uncompressed patterns (and
  `ktx extract --raw`), the references of the DDS fixtures for BCn (the generator wraps their blocks with `ktx create
  --raw`), Apple ImageIO for ETC2 and EAC (it ignores the punchthrough bit and reads signed EAC as
  unsigned: those are covered by the spec examples of `Ktx2DecoderTests`), `ktx extract` and astcenc (`-ds`, `-dh` to
  a KTX 1 file of halves: its EXR output is premultiplied, and an RGB file when every alpha is 1) for ASTC, `ktx
  extract --transcode rgba8` and `basisu -unpack` for ETC1S and linear UASTC. `Ktx2DecoderTests` builds the other
  files with `TestHarness/Ktx2/Ktx2FileBuilder`. The fuzz target `imaging-ktx2` is seeded with `Files/`.
- **TIFF has no corpus.** The decoder tests assemble files (`TiffFileBuilder`) whose compressed strips never come from
  the library: the reference encoders of the tests (`TiffReferenceCodecs`, the floating-point predictor included), the
  examples of the specifications, fax strips written by libtiff and kept as literals, whole signed and floating-point
  files written by GDAL 3.13.0 and `tiffcp` of libtiff 4.7.0 (the `ghcr.io/osgeo/gdal:ubuntu-small-3.13.0` image with
  `libtiff-tools`) and kept as literals, and JPEG datastreams of `JpegTestImage` and `JpegLosslessTestImage`
  (libtiff writes pages of 12-bit JPEG samples, `tiffcp -c jpeg` on a 12-bit page, which make a local oracle: it loses
  the last sample of a row of odd width, so use even widths). The encoder tests compare
  small strips with the bytes the specifications give, and the interop tests decode every compression and layout with
  FFmpeg or Apple ImageIO (the JPEG pages, which FFmpeg does not read), and the pages FFmpeg writes with the library.
  FFmpeg 9.0.2 reads only the floating-point RGB and RGBA pages of little-endian classic files (no gray, no big-endian
  floats, no BigTIFF): every floating-point layout, byte order and offset size of the encoder was checked with GDAL and
  libtiff in the same Docker image when it was written; check them again there after changing the writer. `tiffcp -p
  separate` of libtiff 4.7.2 only separates 8-bit samples (and leaves a broken file otherwise): the 16-bit and
  floating-point planar fixtures come from GDAL (`gdal_translate -co INTERLEAVE=BAND`). The separate planes the encoder
  writes are decoded by `oiiotool --dumpdata` (OpenImageIO 3.2.2, libtiff 4.7.2) and `magick` (ImageMagick 7.1.2-35) of
  Meziantou.Prebuilt, which has no libtiff command-line tools: OpenImageIO reads CMYK pages a scanline at a time, which
  libtiff refuses inside a compressed strip of separate planes (one row per strip then), and ImageMagick reads the alpha
  plane of a gray page with alpha as its gray samples (no oracle for those). Apple ImageIO fails on some
  PackBits tiles, libtiff's own included (a tile as wide as the page): it is no oracle for them.
- **CMYK JPEG fixtures.** A four-component JPEG file is an `unsupported` fixture (identified, rejected by a load
  without conversion) that declares one conversion and its pixels (`inkConversion`). The reference has two independent
  stages: the samples decoded by `djpeg` from files the generator regroups scan by scan, then the decimal reference of
  the harness for the colors, with LittleCMS and Apple ColorSync as cross-checks.
  `JpegDecoderConformanceTests` pins each tolerance to the measured disagreement (`LibraryInkMeasurements`).
- **Arithmetic-coded JPEG fixtures.** `cjpeg -arithmetic` writes them and `djpeg` is the reference, but libjpeg-turbo
  is the only arithmetic decoder at hand: FFmpeg has none and Apple ImageIO does not use one of its own. The
  cross-check is FFmpeg on the file `jpegtran` rewrites with Huffman codes (the same coefficients), so the fixtures with
  chroma subsampling have even dimensions. The unit tests decode the streams of the test-side arithmetic encoder
  (`JpegTestArithmeticCoder`), itself checked against `djpeg` when it was written.
- **Lossless JPEG fixtures.** A file `cjpeg -lossless` writes expects the pattern given to `cjpeg`: `djpeg` and FFmpeg
  must both decode exactly that, and a recipe declares the files FFmpeg misreads with the reason (the generator fails
  when a declared disagreement disappears). The YCbCr files come from FFmpeg's `ljpeg` encoder and expect the planes
  FFmpeg decodes, upsampled and converted by the generator with the rules the DCT fixtures compare with `djpeg`
  (`CommonCorpus.JpegUpsample`, `JpegYCbCrToRgb`): change these with the row writers, never one without the other.
  The unit tests decode the streams of the test-side encoder (`JpegLosslessTestImage`), written one sample at a time
  from Annex H. After a change to the lossless decoder, also compare it with `djpeg` on generated files of every
  precision, predictor, point transform and restart interval (a scratch loop over `cjpeg -precision P -lossless
  psv,Pt -restart N`): the corpus only holds a few of them.
- **12-bit JPEG fixtures.** `cjpeg -precision 12` writes them and `djpeg` gives their 12-bit samples, which the
  generator scales to 16 bits like the library; the errors are on the 8-bit scale, so three units of a 12-bit sample
  count as one. FFmpeg and Apple ImageIO upsample their chroma very differently and neither reads 12-bit RGB samples as
  RGB: they bound the tolerance, the measured disagreement with `djpeg` sets it (`LibraryJpegMeasurements`).
- **AV1 vectors.** `tests/Meziantou.Framework.Imaging.Fixtures/av1` holds raw AV1 streams with, in the manifest, the
  SHA-256 of every plane of every output frame. A digest is recorded only when two independent decoders (dav1d and
  libaom, through the pinned ffmpeg) agree byte for byte. `Av1DecoderConformanceTests` compares the planes of the
  library with them, and `Av1ToolCoverageTests` checks that the vectors reach every coding tool. The tools that no
  encoder of the pinned build produces (an interpolation filter per direction, a bilinear filter, predicted segment
  ids, the reference, skip and global motion features of a segment) come from hand-authored streams:
  `Av1HandAuthoredStream` in the generator writes inter frames bit by bit, from the specification, after a libaom key
  frame. They are recorded like any vector, with the digests both decoders agree on.
- **Third-party AV1 conformance streams** (the Argon suite, the libaom test vectors) have no license that allows
  committing them. They are run as a campaign after a change to the AV1 decoder: download them, point
  `MEZIANTOU_FRAMEWORK_IMAGING_AV1_DIFF_STREAMS` at the directory and run `Av1DifferentialInteropTests`, which compares
  the library with dav1d and libaom on every stream (Annex B streams are converted). No stream may fail. A stream does
  not count when a reference decoder rejects it, or when its sample format or color description changes (FFmpeg then
  converts the frames, which are no longer the samples of the stream); for those, compare with the `dav1d` command-line
  tool directly (`--alllayers 1`, its default, against `Av1Decoder.OutputAllLayers`: the reference digests of the Argon
  suite hold every shown frame of every layer, where a player and this test only take the highest layer of a temporal
  unit).
- **HEVC vectors.** `tests/Meziantou.Framework.Imaging.Fixtures/hevc` holds raw HEVC byte streams (Annex B) with, in
  the `hevcVectors` section of the manifest, the SHA-256 of every plane of every output picture, cropped to the
  conformance window and in output order. A digest is recorded only when at least two of three independent decoders
  (the `hevc` decoder of FFmpeg, libde265 `dec265`, HM `TAppDecoder`) agree byte for byte; the entry names them and
  records, for the third one, that it is left out and why (`decoders.excluded`). A recipe declares the disagreement it
  expects: any other one fails the generation. Every picture also carries a decoded picture hash SEI message (MD5, CRC
  or checksum), which the manifest repeats per frame: a test checks a decoded picture with nothing but the stream.
  Decoders that agree with each other and not with the hashes are not a reference (x265 does not always write the hash
  of what it codes). The feature tags come from `trace_headers`, never from the encoder options, and their vocabulary is
  closed (`FixtureManifestValidator.AllowedHevcFeatureKeys`). `HevcDecoderConformanceTests` compares the planes and the
  hashes of the library with them, the vectors tagged `hevc.unsupported` must be rejected, and `HevcToolCoverageTests`
  checks that the vectors reach every coding tool except the ones no encoder of the pinned release writes (long-term
  reference pictures, a modified reference picture list): those are reached by streams whose headers the unit tests
  rewrite (`HevcTestStreamRewriter`), which the reference decoders confirmed.
- **The reference decoders tolerate what the specification forbids.** A vector on which three decoders agree is not
  proof that the stream is valid: kvazaar wrote scaling lists with coefficients equal to 0, which clause 7.4.5 forbids
  and every reference decoder accepts, and x265 writes slices that are not complete, which FFmpeg and libde265 conceal
  the same way. The library rejects both (`InvalidImageContentException`); when the library and the references
  disagree on a stream, read the stream against the specification before changing the decoder.
- **Known behaviours of the HEVC oracles**, beyond the ones the fixtures README lists: libde265 1.1.3 applies SAO across
  slices that disable in-loop filtering across their boundaries, and `dec265 -c` only compares the hash of the last
  picture of a stream (use HM, or FFmpeg `-err_detect crccheck` for an MD5); FFmpeg differs with implicit RDPCM in
  transquant-bypass blocks and with `high_precision_offsets_enabled_flag`; HM aborts on tiles narrower than 256 samples
  and on 16x16 coding tree blocks at some levels; `ffprobe` needs `-flags unaligned` to report a left crop exactly;
  `trace_headers` prints nothing for end of sequence and end of bitstream units.
- **Third-party HEVC conformance streams** (the JCT-VC suite of ITU-T H.265.1) have no license that allows committing
  them. They are run as a campaign after a change to the HEVC decoder: point
  `MEZIANTOU_FRAMEWORK_IMAGING_HEVC_DIFF_STREAMS` at their directory and run `HevcDifferentialInteropTests`, which
  compares the library with the reference decoders on every stream and on seeded random streams of the three encoders
  (`MEZIANTOU_FRAMEWORK_IMAGING_HEVC_DIFF_SEED`, `MEZIANTOU_FRAMEWORK_IMAGING_HEVC_DIFF_CASES`).
- Interop tests download ffmpeg (with x265 and kvazaar), libwebp, libavif, libjxl (`cjxl`, `djxl`, `jxlinfo`,
  `jxl_from_tree`), jxl-oxide, libde265 (`dec265`), libheif (`heif-enc`, `heif-dec`, `heif-info`), HM (`TAppEncoder`,
  `TAppDecoder`), OpenJPEG (`opj_compress`, `opj_decompress`, `opj_dump`), OpenJPH (`ojph_compress`, `ojph_expand`) and `opencv-oracle` (OpenCV, the oracle of the line, corner, homography, inpainting and deskew comparisons of `OpenCvProcessingInteropTests`) from the release pinned by the `Meziantou.Prebuilt` package (same version in the test harness and the corpus generator). A download failure, an unexpected version or a missing
  capability fails the test; it is never skipped. The Apple ImageIO cases need `swift` and only run on macOS.
- Interop tests start every tool through `ProcessRunner` (test harness), never through `System.Diagnostics.Process`
  directly: on macOS, `Process` forks before .NET 11, which makes the thousands of tool runs of a test process wait on
  each other (the net10.0 run took five times longer than the net11.0 one), so the net10.0 build of `ProcessRunner`
  uses `posix_spawn` there.
- When implementing or changing a member, add unit tests, conformance tests with independent references, and interop
  tests for encoders.
- **Fixtures.** Every file of the corpus is listed in `manifest.json` with its hash, provenance and license; the manifest
  is validated before any comparison. Do not edit fixtures or the manifest by hand: change the generator and regenerate.
  Regeneration is an explicit, reviewed operation:

  ```shell
  dotnet run --project tools/Meziantou.Framework.Imaging.CorpusGenerator -- <generator>            # regenerate and diff
  dotnet run --project tools/Meziantou.Framework.Imaging.CorpusGenerator -- <generator> --write    # replace the fixtures
  dotnet run --project tools/Meziantou.Framework.Imaging.CorpusGenerator -- verify                 # re-decode with the pinned tools
  ```

  The `icc` generator (color profiles and LittleCMS vectors) also needs `--icc-profiles <directory>`: see the fixtures
  README.
- **JPEG XL fixtures** (`jxl` generator, `JxlCorpus.cs` and `JxlCorpus.Fixtures.cs`). A lossless fixture expects the
  pattern given to `cjxl`, or the values its `jxl_from_tree` tree sets; djxl and jxl-oxide must both give exactly that. A
  lossy fixture expects what djxl decodes, cross-checked with jxl-oxide, under a tolerance derived from the measured error
  of the library (`LibraryJxlMeasurements`): after a change of the lossy decoder, run
  `JpegXlDecoderConformanceTests.ToleranceIsTheMeasuredDisagreementWithTheReference`, copy the lines it prints into the
  table and regenerate. An invalid fixture is only added when both reference decoders reject it. The fields of the files
  (boxes, image header, frame headers, feature tags, hidden pixels) are read by `TestHarness/JpegXl/ReferenceJpegXl`,
  which is linked into the generator and has no dependency on the library; it does not read what is entropy coded (the
  ICC profile of a codestream, a permuted table of contents), so the ICC fixtures use profiles of the corpus and the
  conformance tests look them up by their hash.

- **Radiance HDR fixtures** (`hdr` generator, `RadianceCorpus.cs`). Files assembled by `TestHarness/Radiance/RadianceFileBuilder`
  from RGBE patterns expect the pattern, read by the middle-of-interval rule, and `ReferenceRadiance` must give the
  pattern back from the file; the files of FFmpeg's encoder expect what `ReferenceRadiance` reads. FFmpeg ignores the
  orientation of the resolution string and misreads columns, and Apple ImageIO rejects the other orientations, the old
  run-length encoding and a header without `FORMAT`: the generator and `RadianceInteropTests` record these limits. `pvalue`
  (Radiance, the reference implementation) is the exact cross-check of every valid fixture (it gives the scanlines in
  file order) and rejects the invalid ones except those `RadianceCorpus.ToleratedByRadiance` lists. `RadianceInteropTests`
  also writes files with `pvalue -r` in the eight orientations, and rewrites them with `pflip` and `protate` (without
  `-c`, the picture stays the same): `TestHarness/ExternalTools/RadianceTool` wraps the tools.

- **PSD fixtures** (`psd` generator, `PsdCorpus.cs`). Files written by `psd-tools write` 1.26.1 (every color mode,
  depth and compression, merged alpha, layers in the layer info or in the `Lr16`/`Lr32` blocks, PSB) and ImageMagick
  7.1.2-35 (RGB, grayscale and bitmap documents, with a layer or flat, PSB), both from Meziantou.Prebuilt 3.15.0, and
  files assembled by `TestHarness/Psd/PsdFileBuilder` (the image resources, the unsupported and malformed files). A
  fixture expects its pattern, hand-computed into RGBA (a bitmap 1 is black, an index its color, the colors of a
  composite with alpha un-matted), and `TestHarness/Psd/ReferencePsd`, an independent strict reader, must give it back
  from the file. `psd-tools dump` checks the stored samples, ImageMagick (which un-mattes the same way, in floating
  point) and FFmpeg (which does not un-matte) cross-check the decoded composite, and their differences are recorded
  with their measured errors. `PsdInteropTests` decodes files `magick` and `psd-tools write` write (`TestHarness/ExternalTools/PsdTools`), and compares the fixtures with `oiiotool`.

- **JPEG XR fixtures** (`jxr` generator, `JxrCorpus.cs`, any OS). Files of `JxrEncApp`, whose reference is the pattern
  (lossless) or the output of `JxrDecApp` (lossy). WIC only runs on Windows: when a fixture changes, decode it there
  (`BitmapDecoder` with `PreservePixelFormat` and `IgnoreColorProfile`) and update `WicSamples`.
- **DDS fixtures** (`dds` generator, `DdsCorpus.cs`). The generator runs on Windows only (`texconv` and `texassemble` of
  DirectXTex are Windows-only): sync the repository to a Windows machine, run it there with `--write`, and copy back
  `manifest.json`, `dds/`, `invalid/dds/` and `limit/dds/`. The uncompressed references are hand-computed by
  `TestHarness/Dds/ReferenceDds`, BC1 to BC5 by `ReferenceS3tc` (exact rationals), BC6H and BC7 are what `texconv`
  decodes, cross-checked with `oiiotool --dumpdata` (the raw samples: OpenImageIO's image outputs treat DDS alpha as
  premultiplied). Compare with `texconv` through 32-bit floats (its 8-bit conversion replicates the bits of 5-bit and
  6-bit channels), pass `-tu` for typeless formats, and expect the DirectXTex deviations the generator records (BC1
  midpoints, signed BC5 within 1 ulp, swapped 10:10:10:2 legacy masks, 3:3:2 and luminance-alpha layouts). A fixture of
  several surfaces lists them in `ddsSurfaces` and has the feature `dds.trailingSurfaces`
  (`FixtureTraits.HasUnreadTrailingBytes`: a load reads the first surface only).

- **DPX and Cineon fixtures** (`dpx` generator, `DpxCorpus.cs`). Files assembled by `TestHarness/Dpx/DpxFileBuilder` and
  `CineonFileBuilder` from patterns of code values expect the pattern scaled to the pixel format (Cb, Y, Cr converted by
  the generator's own formula); files of FFmpeg, ImageMagick and OpenImageIO expect the code values the builders' packing
  rules read back (they must repack to the same bytes). Every valid fixture declares what each tool gives (`Expectations`:
  exact, a documented difference or a rejection, with a note); `DPX_CORPUS_DISCOVER=1` lists every mismatch at once when
  a tool or a fixture changes. `DpxInteropTests` reads the encoder output with the three tools (`TestHarness/ExternalTools/DpxTool`).

- **JPEG 2000 fixtures** (`jp2` generator, `Jp2Corpus.cs` and its partial files). A fixture of the reversible
  transformations expects the pattern given to `opj_compress` or `ojph_compress`; a fixture of the irreversible ones
  expects what `opj_decompress` decodes, cross-checked with the native decoder of FFmpeg (and `ojph_expand` for the
  high-throughput block coder), under a tolerance derived from the measured error of the library
  (`LibraryJp2Measurements`, printed by `Jpeg2000DecoderConformanceTests`). A decoder that does not read a fixture as
  the Recommendation says is recorded with the reason and excluded; the generator fails when it starts to agree, so a
  tool upgrade is noticed. What no pinned tool writes is made by the generator without decoding anything: files
  assembled with `Jp2FileBuilder`, codestreams whose marker segments and packets are moved (`Jp2Corpus.Editor.cs`: PPM,
  PPT, interleaved tile-parts, COC/QCC), and the coding passes of the high-throughput block coder that `ojph_compress`
  does not write (`Jp2Corpus.HighThroughput.cs`: HT SigProp and HT MagRef passes, placeholder passes, layers), whose
  expected pixels are the coefficients the generator codes. The fields of the files are read by
  `TestHarness/Jpeg2000/ReferenceJpeg2000`.

  The coverage tables of the fixtures README are checked against the manifest (`FixtureCoverageMatrixTests`): update them
  when fixtures or feature tags change.
- **Fuzzing.** `fuzz/Meziantou.Framework.Imaging.Fuzz` holds coverage-guided targets (see `fuzz/README.md`); the
  weekly campaign of `.github/workflows/fuzz-coverage-guided.yml` runs them, and every CI build replays their seeds and
  regressions. A failure is committed to `Regressions/<type>.<method>/` of its target; a file of the HEIF family is
  committed as it was found, since removing bytes breaks the offsets of its container.
  - The decoder targets (`imaging-png`, `imaging-heic`, ...) share `DecoderChecks`: identification against loads, the
    reader, the collection, the options, interrupted decoding, a lossless re-encoding of the decoded image, the
    processing operations, and an audit of the buffer pool (`PoolAudit`: leaks, writes after return, live scopes).
  - The AV1 and HEVC vectors are fuzzed as raw streams (`imaging-av1-stream`, `imaging-hevc-stream`) that the targets
    wrap into a container (`FuzzHeifContainer`): their mutators (`Av1StreamMutator`, `HevcStreamMutator`) change units
    and NAL units, and `HeifFileMutator` changes the NAL units and the tables of a whole file in place, so that the
    mutations reach the parameter sets, the slice headers and the slice data and not only the container.
  - The checks require that an identification and a load agree: a file is described by the parameter sets that its
    pictures use. `Image.DetectFormat` is the exception inside the HEIF family, since it only sees the brands.
- Failed golden comparisons write expected/actual/difference previews to `MEZIANTOU_FRAMEWORK_IMAGING_TEST_ARTIFACTS`
  (default: `TestArtifacts` next to the test assembly). Interop outputs go to
  `MEZIANTOU_FRAMEWORK_IMAGING_INTEROP_ARTIFACTS`.

## Documentation

- Every C# block of `readme.md` is generated by Meziantou.FileReferencer (see the repository's `AGENTS.md`) from a
  `#region Imaging_<Scenario>` of `samples/Meziantou.Framework.Imaging.Samples`. Put the code in a region of
  `Examples.cs` (an example that runs: add its test to `DocumentationExampleTests`), reference it from the readme with
  the `ref:` and `endref` comments, and run `dotnet run ./eng/update-all.cs -- --step snippets` to fill the block.
  The `using` directives are not part of the blocks: the Quick start section lists the namespaces.
  `DocumentationSnippetTests` fails when a C# block is not generated from the samples, FileReferencer's `--check`
  (`update-all`) when a block differs from its region, and `DocumentationExampleTests` runs the examples of
  `Examples.cs`.
- Update the support matrix and the limitations of `readme.md` when a format, a setting or a default changes
  (`DefaultsTests` pins the defaults).

## Public API and versioning

- Every public API change is intentional. The build regenerates `ref/Meziantou.Framework.Imaging.cs`: commit it and review
  its diff. `ApiSurfaceTests` pins the shape of the API (namespaces, sealed and immutable settings, exception
  constructors, dependencies, target frameworks).
- Semantic versioning. Part of the contract: the public API, the behavior documented in `readme.md` and the XML
  documentation, decoded pixels (exact for lossless formats, within the documented tolerance for lossy ones), timing and
  play counts, and error categories. Not part of the contract: the exact encoded bytes, exception messages, internal
  types and performance numbers.
- Enums can gain members in minor versions (new formats add `ImageFormat` members).
