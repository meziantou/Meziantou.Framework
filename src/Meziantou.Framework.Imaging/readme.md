# Meziantou.Framework.Imaging

A fully managed, performance-oriented image library for .NET 10 and .NET 11: PNG, animated PNG (APNG), GIF, JPEG, WebP
(still and animated, lossless and lossy), QOI, BMP, TGA, Netpbm (PBM/PGM/PPM/PAM), TIFF/BigTIFF, ICO/CUR and animated
cursor (ANI), AVIF and HEIC (still and animated, lossless and lossy), JPEG XL (still and animated, lossless and
lossy, progressive), JPEG 2000 (lossless and lossy), OpenEXR and Radiance HDR (high dynamic range, floating-point
samples) and DPX (film scans and video frames) decoding and encoding, PSD/PSB (the composite image of Adobe Photoshop
documents, and flat documents) decoding and encoding, DNG (raw camera images, and linear raw files) decoding and
encoding, DDS texture decoding and encoding (BC1 to BC7), Kodak Cineon decoding and encoding, KTX 2.0 (GPU textures)
decoding and encoding (BCn, ETC2, EAC, ASTC), JPEG XR (lossless and lossy) decoding and encoding, lossless JPEG recompression, animation-aware processing, vector drawing, ICC color
conversion, and bounded-memory streaming.

- Static PNG, animated PNG (APNG), GIF, baseline/progressive/lossless JPEG, WebP (still and animated, lossless and lossy), QOI,
  BMP, TGA, Netpbm (PBM/PGM/PPM/PAM), TIFF/BigTIFF, ICO/CUR and ANI decoding; PNG, APNG, GIF, baseline and progressive
  JPEG, WebP (lossless and lossy, still and animated), QOI, BMP, TGA, Netpbm, TIFF/BigTIFF, ICO/CUR and ANI encoding (unsupported
  modes, such as hierarchical JPEG, embedded JPEG or PNG in BMP, premultiplied-alpha TGA or planar YCbCr TIFF, are rejected
  explicitly; a CMYK JPEG or TIFF keeps its inks as CMYK pixels, or is loaded with an explicit color conversion)
- JPEG XL decoding and encoding, fully managed: lossy (VarDCT) and lossless (Modular) files, alpha, animations and
  layers; lossless output of every pixel format at its own depth, lossy output controlled by a quality, progressive
  output, animations written as the regions that change, still images of layers with the blend modes of the format
  written and read back (`JpegXlLayeredImage`), and progressive reading (the renderings of a frame before it is complete)
- JPEG files recompressed as JPEG XL files without decoding their pixels, about a fifth smaller, and rebuilt byte for
  byte (`JpegXlTranscoder`)
- JPEG 2000 decoding and encoding with a fully managed codec: JP2 files and bare codestreams, the reversible (5-3) and
  irreversible (9-7) wavelet transformations, every coding tool of Rec. ITU-T T.800 | ISO/IEC 15444-1, up to 16 bits,
  opacity, palettes, sYCC; the high-throughput block coder (HTJ2K, Rec. ITU-T T.814 | ISO/IEC 15444-15), decoded and
  encoded; lossless and lossy encoding of every pixel format, with tiles, tile-parts, precincts, quality layers and
  length markers
- OpenEXR decoding and encoding with a fully managed codec: scan-line and tiled files, HALF, FLOAT and UINT samples,
  the NONE, RLE, ZIPS, ZIP, PIZ, PXR24, B44, B44A, DWAA, DWAB, ZSTD, HTJ2K256 and HTJ2K32 compressions, a part of a multi-part file, deep
  data flattened, loaded as `RgbaHalf` or `RgbaFloat` pixels (their gray formats for luminance) without any conversion;
  output of half and float samples as scan lines or tiles (one level, or mipmap and ripmap levels generated from the
  image), lossless (NONE, RLE, ZIPS, ZIP, PIZ) or, when chosen, lossy (PXR24, B44, B44A, DWAA, DWAB)
- Radiance HDR (RGBE) decoding and encoding: flat and run-length encoded scanlines, the eight orientations, the header
  variables reported (exposure, color correction, primaries, view), loaded as `RgbaFloat` pixels; run-length encoded or
  flat output
- PSD and PSB (Adobe Photoshop) decoding of the composite image Photoshop stores next to the layers: bitmap,
  grayscale, duotone, indexed, RGB, CMYK and Lab documents of 1 to 32 bits, raw, RLE and ZIP image data, merged
  alpha (un-matted), resolution, ICC/EXIF/XMP; the layers are not rendered. Encoding of flat documents: gray, RGB and CMYK,
  8, 16 and 32 bits, raw or PackBits, PSD or PSB, one layer holding an image with transparency
- DNG (Adobe Digital Negative) decoding: color filter arrays of any pattern and linear raw data, 8 to 16-bit and
  floating-point samples, uncompressed, Deflate, lossless JPEG, lossy JPEG and JPEG XL; the processing of the
  specification (linearization, black and white levels, opcode lists, camera profiles), a documented bilinear
  demosaicing, rendered to scene-referred linear light; the raw mosaic through `DngRawImage`; previews as auxiliary images.
  Encoding of linear raw data (the rendered image, with the camera profile of linear BT.709): 8 and 16-bit integers or
  32-bit floats, uncompressed, lossless JPEG or Deflate, strips or tiles
- DDS (DirectDraw Surface) decoding: the block-compressed formats BC1 to BC7 (BC6H to half floats), the common
  uncompressed DXGI formats and the legacy bit-mask layouts, and every surface of mipmaps, cube maps, texture arrays and
  volume textures through `ImageCollection`; encoding with managed BC1 to BC7 block compressors (two quality levels,
  deterministic), the uncompressed formats, generated mipmaps, cube maps and texture arrays
- DPX (SMPTE ST 268) decoding and encoding: 1 to 16-bit and floating-point components, RGB, RGBA, ABGR, luma, alpha and
  Cb, Y, Cr (4:4:4 and 4:2:2), every packing in both byte orders, the film and television headers reported (time code,
  edge code, frame rate), the transfer characteristic reported and never applied; 8, 10, 12, 16-bit and floating-point
  output. Kodak Cineon decoding and encoding: 10-bit (and 1 to 16-bit) gray and RGB film scans; 8, 10 and 16-bit output,
  packing 5 for 10 bits, the header of the source copied
- KTX 2.0 (GPU texture) decoding: mip levels, array layers, cube faces and depth slices as `ImageCollection` entries;
  uncompressed formats, BC1 to BC7, ETC2/EAC, ASTC (LDR and HDR) and Basis Universal (ETC1S with BasisLZ, UASTC)
  decoded to RGBA;
  Zstandard and ZLIB supercompression; animations of array textures (`KTXanimData`); encoding of the uncompressed
  formats, BCn, ETC2/EAC and ASTC LDR (every 2D block size) with managed block compressors, generated mip levels, cube
  maps, array textures and ZLIB supercompression
- AVIF decoding and encoding with a fully managed AV1 decoder and a fully managed AV1 encoder: still images and
  animations, lossless and lossy, 8, 10 and 12 bits, alpha; grids and film grain are decoded
- HEIC decoding and encoding with a fully managed HEVC (H.265) decoder and a fully managed HEVC encoder: the photos of
  phones and cameras (grids, rotation, alpha, 10 bits), image sequences with reordered pictures, lossless and lossy
  output, 8 to 12 bits
- `ImageCollection` for the images that are not animation frames: TIFF document pages, icon/cursor representations,
  the images of a Netpbm concatenation and the surfaces of a DDS texture, read one entry at a time (TIFF, ICO/CUR and
  DDS are also written that way)
- `ImageCollection` for the images that are not animation frames: TIFF document pages, icon/cursor representations, the
  images of a Netpbm concatenation and the subresources of a KTX 2.0 texture, read one entry at a time (TIFF, ICO/CUR and
  KTX 2.0 are also written that way)
- Animation-aware model: every frame is a full-canvas displayed image with exact rational timing and, for cursors, a
  hotspot that follows its pixel through geometry operations
- Fourteen integer working pixel formats (`Rgba32`, `Bgra32`, `Rgb24`, `Rgba64`, `Gray8`, `Gray16`, the gray-with-alpha
  `La16` and `La32`, the 16-bit `Rgb48`, the `A8` alpha mask, and `Argb32`, `Abgr32`, `Bgr565` and `Rgba1010102` to
  exchange buffers with GPU and display APIs) with 16-bit precision preserved, six floating-point ones (`RgbaFloat`,
  `RgbaHalf`, and the gray `GrayFloat`, `GrayHalf`, `LaFloat`, `LaHalf`) for scene-referred and high dynamic range data,
  custom pixel types that convert from and to them (`ICustomPixel<TSelf>`), and two CMYK ones (`Cmyk32`, `Cmyk64`) that keep the inks
  of print images
- Crop, auto-crop (background detection), resize (alpha-aware, Contain/Cover/Stretch/Pad/BoxPad), padding and canvas
  extension, rotate (quarter turns or any angle), skew, affine and perspective transformations, four-point perspective correction, homography estimation (least squares and RANSAC), document deskew, auto-orient, flip, grayscale, Gaussian, box, median, motion, zoom and spin blurs, percentile filters, edge-preserving smoothing (bilateral and guided filters), content-aware crop suggestions and resizing (seam carving), inpainting, text watermarks (once, in a corner or tiled), morphology (erosion, dilation, opening, closing, top-hat transforms), unsharp masking, convolution matrices (ready-made sharpen, emboss and edge matrices, a bias for signed results, separable matrices in two passes), edge detection (Sobel, Scharr, Prewitt, Kirsch, Robinson, Laplacians, Canny), Hough line and corner detection (Harris, Shi-Tomasi, FAST), and tone curves (gamma, levels, curves through points, per-channel lookup tables) and `.cube` color lookup tables, applied to all frames
- Antialiased vector drawing on a frame or on every frame: filled and stroked shapes and paths with Bézier curves,
  arcs and curves through points, dashed strokes, strokes on one side of their path and arrow heads, solid colors,
  linear, radial and sweep gradients, images (also in perspective), patterns, clips, masks, layers, shadows, blurs,
  blend modes, compositing operators and transformations of the canvas, with exact pixel coverage; hard edges and
  compositing in linear light on request
- Paths that are read from and written to SVG path data, combined (union, intersection, difference), simplified,
  reversed, cut and measured
- Text drawn from font files with the same rasterizer, measured by the layout that is drawn, with the positions of
  its characters (hit testing, carets, selections)
- Font files read without any system library: TrueType and OpenType (TrueType and CFF outlines), font collections,
  WOFF and WOFF2, PostScript Type 1 fonts (PFB and PFA, with the kerning of their AFM file), with their names, metrics,
  character map and glyph outlines
- ICC color management on request: convert an image to another color profile, or convert sample buffers between two
  profiles or through a sequence of profiles: matrix- and table-based grayscale, RGB and CMYK profiles of versions 2
  and 4, device link and abstract profiles, the four rendering intents, black point compensation and opt-in gamut
  mapping (profiles are never applied implicitly)
- Bounded-memory sequential readers and writers for long animations
- Explicit policies for alpha, precision, metadata and color-profile losses; configurable resource limits

This document is the user guide: it describes what the library guarantees to its callers. Every C# example below is
copied from code that compiles, and most of them also run in the test suite.

## Table of contents

- [Quick start](#quick-start)
- [Design highlights](#design-highlights)
- [Platforms](#platforms)
  - [Trimming and NativeAOT](#trimming-and-nativeaot)
- [Supported formats](#supported-formats)
- [Usage guide](#usage-guide)
  - [Images, frames and animations](#images-frames-and-animations)
  - [Pages and representations](#pages-and-representations)
  - [Ownership, lifetimes and leases](#ownership-lifetimes-and-leases)
  - [Thread safety](#thread-safety)
  - [Failure atomicity](#failure-atomicity)
  - [Pixel formats, precision and alpha](#pixel-formats-precision-and-alpha)
  - [Processing](#processing)
  - [Comparing images](#comparing-images)
  - [Drawing](#drawing)
  - [Fonts](#fonts)
  - [Text](#text)
  - [Metadata, color profiles and orientation](#metadata-color-profiles-and-orientation)
  - [Color management](#color-management)
  - [Color values](#color-values)
  - [Auxiliary images and HDR gain maps](#auxiliary-images-and-hdr-gain-maps)
  - [Loading, identification and limits](#loading-identification-and-limits)
  - [Streaming readers and writers](#streaming-readers-and-writers)
  - [Saving files](#saving-files)
  - [Errors](#errors)
  - [Lenient decoding](#lenient-decoding)
  - [Extension points](#extension-points)
- [Format reference](#format-reference)
  - [PNG and APNG](#png-and-apng)
  - [GIF](#gif)
  - [JPEG](#jpeg)
  - [WebP](#webp)
  - [QOI](#qoi)
  - [BMP](#bmp)
  - [TGA](#tga)
  - [Netpbm: PBM, PGM, PPM and PAM](#netpbm-pbm-pgm-ppm-and-pam)
  - [TIFF and BigTIFF](#tiff-and-bigtiff)
  - [ICO and CUR](#ico-and-cur)
  - [AVIF](#avif)
  - [HEIC](#heic)
  - [ANI](#ani)
  - [JPEG XL](#jpeg-xl)
  - [JPEG 2000](#jpeg-2000)
  - [OpenEXR](#openexr)
  - [Radiance HDR](#radiance-hdr)
  - [PSD](#psd)
  - [DNG](#dng)
  - [DDS](#dds)
  - [DPX](#dpx)
  - [Cineon](#cineon)
  - [KTX 2.0](#ktx-20)
  - [JPEG XR](#jpeg-xr)
- [Limitations](#limitations)

## Quick start

Namespaces: `Meziantou.Framework.Imaging` (images, I/O, processing, configuration), `Meziantou.Framework.Imaging.Formats`
(encoders and their settings), `Meziantou.Framework.Imaging.Metadata`, `Meziantou.Framework.Imaging.Drawing` (brushes,
pens and paths), `Meziantou.Framework.Imaging.Typography` (fonts). The examples of this README omit the `using` directives: the first one only needs
`using Meziantou.Framework.Imaging;`.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/PackageReadmeSnippets.cs;region=Imaging_QuickStart;format=md-fenced-code-block;dedent=true -->
```csharp
using var image = Image.Load("animation.gif");
image.Resize(new ResizeOptions(320, 240));
image.Save("thumbnail.gif");
```
<!-- endref -->

The output format follows the extension, and the timing and play count of the animation are kept. An explicit encoder
chooses the format and its settings (the encoders are in `Meziantou.Framework.Imaging.Formats`); formats that store one
still image require the frame to be exported explicitly:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ReadmeSnippets.cs;region=Imaging_QuickStartWithEncoders;format=md-fenced-code-block;dedent=true -->
```csharp
using var image = Image.Load("animation.gif");          // every displayed frame, exact timing
image.Resize(new ResizeOptions(320, 240));               // all frames, atomically
image.Save("thumbnail.png", new PngEncoder());           // APNG, because the image is animated

image.Frames[0].Save("first.jpg",                         // JPEG stores one frame: export it explicitly
    new JpegEncoder { Quality = 85, BackgroundColor = new Rgba32(255, 255, 255) });
```
<!-- endref -->

## Design highlights

- **Full displayed frames.** An image is one or more full-canvas frames sharing a size and pixel type; encoded delta
  rectangles, blending and disposal are codec internals. APNG poster frames are kept separately.
- **Pages and representations are not frames.** The pages of a TIFF document and the sizes inside an icon live in a
  separate `ImageCollection`, whose entries may differ in size and pixel format and never carry timing or looping.
- **Explicit ownership.** `Image`/`Image<TPixel>` are disposable owners; frames are borrowed views; clones, extracted
  frames and reader results are independent owned images. Eager loads never retain their input.
- **Precision and alpha.** Eighteen working pixel formats (`Rgba32`, `Bgra32`, `Rgb24`, `Rgba64`, `Gray8`, `Gray16`,
  `La16`, `La32`, `Rgb48`, `A8`, `Argb32`, `Abgr32`, `Bgr565`, `Rgba1010102`, the floating-point `RgbaFloat` and
  `RgbaHalf`, and the CMYK `Cmyk32` and `Cmyk64`), 16-bit precision preserved, straight alpha, alpha-aware resampling, and no
  silent alpha/precision/range/metadata/animation loss.
- **Exact timing.** Rational `FrameDuration` preserves GIF, APNG, WebP and ANI delays exactly; `TotalPlays` counts total plays.
- **Atomic geometry.** Crop, auto-crop, resize, pad, extend canvas, rotate, skew, transform and auto-orient apply to every frame (and the
  poster) transactionally.
- **Exact drawing.** Shapes are antialiased with the exact area of each pixel they cover, overlaps included, and
  composited with exact integer arithmetic: the same pixels on every platform. A shape whose edges cross each other
  more than 1,048,576 times plus 64 per edge has its remaining rows sampled instead (see [Limitations](#limitations)).
- **Bounded streaming.** Sequential readers and writers process long animations with memory bounded by one frame.
- **Safety.** Configurable resource limits, distinct exceptions for malformed data, unsupported features, limits,
  cancellation and I/O failures, and atomic file publication.

## Platforms

| Item | Support |
| --- | --- |
| `net10.0`, `net11.0` | Supported targets, built and tested on both runtimes |
| x64, arm64 (Windows, Linux, macOS) | Tested on Linux and Windows x64, macOS arm64, and Linux and Windows arm64 where hosted runners are available |
| Older .NET, .NET Standard, .NET Framework | Not supported (no assets) |
| Dependencies | Two packages of the same repository: `Meziantou.Framework.Unicode` (the Unicode algorithms of text layout, fully managed, no ICU) and `Meziantou.Framework.Fonts` (the font reader and the shaper, shared with `Meziantou.Framework.WebPlatform`); no native dependency |
| Trimming / NativeAOT | Supported: the library is marked trimmable and AOT-compatible (analyzers on every build), and a NativeAOT smoke app (every format, streaming, processing, errors; trim/AOT warnings as errors) is published and run for both frameworks. See [Trimming and NativeAOT](#trimming-and-nativeaot) to keep only the codecs an application uses |

### Trimming and NativeAOT

- **Encoders** are only kept when the application refers to them. Pass an encoder (`new AvifEncoder()`) to `Save`: `Save(path)`
  without an encoder and the `ImageEncoder.Create` and `ImageEncoder.FromFileExtension` methods choose it at run time and keep all of them.
- **Decoders** are all kept by default, as the format is detected from the content. `MeziantouFrameworkImagingDecoders` lists the
  formats to read (names of `ImageFormat` members, or `None`); the other decoders are removed:

```xml
<PropertyGroup>
  <MeziantouFrameworkImagingDecoders>Png;Jpeg;OpenExr</MeziantouFrameworkImagingDecoders>
</PropertyGroup>
```

A file whose decoder is disabled is still recognized (`Image.DetectFormat`), and loading or identifying it throws an
`UnsupportedImageFeatureException`. The property applies to untrimmed applications too. It does not apply to the APIs of a single
format (`JpegXlTranscoder`, `JpegXlLayeredImage`, `DngRawImage`), nor to the data a file holds in another format (JPEG data in a TIFF file).

Loading, processing and saving images does not use the XML reader of .NET. Only text does (SVG glyphs, and the list of the installed fonts on
Linux), and the XML reader keeps the HTTP stack in the output. An application that uses text and does not need HTTP sets
`<XmlResolverIsNetworkingEnabledByDefault>false</XmlResolverIsNetworkingEnabledByDefault>`, which applies to all its XML code.

## Supported formats

Detection is content-based, never by extension. "Not supported" features are recognized and rejected explicitly, never
decoded or encoded approximately; see [Format reference](#format-reference) and [Limitations](#limitations).

| Format | Decoding | Encoding | `Save(path)` extensions |
| --- | --- | --- | --- |
| PNG / APNG | Every color type and bit depth, palettes, Adam7, APNG animations and poster frames, Apple CgBI (iOS-optimized) files | Gray, gray+alpha, RGB and RGBA at 8/16 bits, exact palettes at 1/2/4/8 bits, Adam7, APNG with full-canvas frames and posters, or the regions that change with `PngEncoder.OptimizeFrames`; sub-byte grayscale, and the smallest layout and regions with `PngEncoder.Effort` 9 | `.png` (APNG when animated), `.apng` |
| GIF | GIF87a/89a, animations, interlacing, transparency, comments | GIF89a, deterministic quantization per frame or to a shared palette, optional dithering, optional lossy compression (`GifEncoder.LossyTolerance`), animations with unknown frame counts, full-canvas frames or the regions that change (`GifEncoder.OptimizeFrames`) | `.gif` |
| JPEG | Baseline, extended sequential and progressive, Huffman or arithmetic coded, 8-bit or 12-bit samples; lossless (Huffman coded), 2-bit to 16-bit samples; gray, YCbCr, RGB, and CMYK/YCCK as CMYK pixels or with a color conversion; any integral sampling | Baseline or progressive, 8-bit or 12-bit, Huffman or arithmetic coded, gray or YCbCr, 4:4:4/4:2:2/4:2:0; lossless, 2-bit to 16-bit, gray or RGB; 8-bit baseline Huffman CMYK (Adobe, 4:4:4) | `.jpg`, `.jpeg` |
| WebP | Lossless, lossy, alpha, animations, ICC/EXIF/XMP | Lossless and lossy (optionally with sharp Y'CbCr conversion), alpha, animations of full-canvas frames or of the regions that change (`WebPEncoder.OptimizeFrames`), held in memory for non-seekable streams; 16-bit sources rounded or dithered to 8 bits | `.webp` (lossless by default) |
| QOI | Every chunk form, 3 or 4 channels, colorspace label | Lossless 8-bit RGB/RGBA | `.qoi` |
| BMP | Windows headers up to V5 and OS/2 1.x/2.x headers, 1/4/8/16/24/32-bit, bit fields, RLE4/RLE8/RLE24 | 24-bit or 32-bit with an alpha mask by default; 1/4/8-bit indexed, RLE4/RLE8, 16-bit and top-down on request | `.bmp`, `.dib` |
| TGA | True-color, grayscale and color-mapped, uncompressed or run-length | True-color and grayscale, uncompressed or run-length | `.tga`, `.icb`, `.vda`, `.vst` |
| Netpbm | `P1` to `P7` (PBM, PGM, PPM, PAM), 8 and 16 bits | `P1` to `P7`, lossless (PBM on request, from black and white pixels) | `.pnm`, `.pam`, `.ppm`, `.pgm`, `.pbm` |
| TIFF / BigTIFF | Both byte orders and offset sizes; bilevel, 2/4/8/16-bit gray, gray+alpha, RGB, RGBA, palette, YCbCr, and CMYK (8/16-bit, as CMYK pixels or with a color conversion); signed 8/16-bit and floating-point 16/24/32-bit gray and RGB(A) samples; strips and tiles; Deflate, LZW, PackBits, CCITT (modified Huffman, Group 3, Group 4), JPEG and JPEG 2000; horizontal and floating-point predictors; multi-page documents | Strips or tiles, chunky samples or separate planes; uncompressed, Deflate, LZW, PackBits, CCITT (bilevel) or JPEG; horizontal differencing; gray, RGB, RGBA, CMYK (lossless compressions), bilevel or palette; 32-bit floating-point gray and RGB(A) with the floating-point predictor; classic or BigTIFF; multi-page documents (seekable destination, except for one uncompressed page) | `.tif`, `.tiff` |
| ICO / CUR | PNG and DIB representations, cursor hotspots | PNG or 32-bit DIB representations, cursor hotspots | `.ico`, `.cur` |
| AVIF | Still images and image sequences (animations); 8, 10 and 12 bits; 4:4:4, 4:2:2, 4:2:0 and monochrome; alpha, straight or premultiplied; grids; film grain; clean aperture and orientation; ICC/EXIF/XMP, CICP color descriptions, light levels, mastering display and pixel aspect ratio | Lossless and lossy still images and image sequences (seekable destination); 8, 10 and 12 bits; 4:4:4, 4:2:2, 4:2:0 and monochrome; lossless alpha, straight or premultiplied; grids; clean aperture and orientation; ICC/EXIF/XMP, CICP color descriptions, light levels, mastering display and pixel aspect ratio | `.avif`, `.avifs` (lossless by default) |
| HEIC | Still images and image sequences (animations); the HEVC version 1 and range extensions profiles: 8 to 16 bits (above 12 bits, intra pictures, as the 16-bit profiles define them); 4:4:4, 4:2:2, 4:2:0 and monochrome; intra and inter pictures (P and B, reordered); alpha; grids; ICC/EXIF/XMP and CICP color descriptions | Lossless and lossy still images and image sequences (seekable destination); 8, 10 and 12 bits; 4:4:4, 4:2:2, 4:2:0 and monochrome; lossless alpha; grids; ICC/EXIF/XMP, CICP color descriptions and orientation | `.heic`, `.heif`, `.heics`, `.heifs` (lossless by default) |
| JPEG XL | Bare codestreams and containers; lossy (VarDCT) and lossless (Modular) frames; integer samples up to 24 bits and floating-point samples; alpha, straight or premultiplied; CMYK with a color conversion; animations and layers; patches, splines, noise; recompressed JPEG files; ICC/EXIF/XMP and enumerated color encodings; progressive renderings; the layers of a still image (`JpegXlLayeredImage`) | Lossless (default) or lossy, every pixel format at its own depth, lossless alpha, animations with any frame count (full frames or the regions that change), still images of layers (`JpegXlLayeredImage`), progressive output, ICC/EXIF/XMP, orientation; JPEG files recompressed without loss (`JpegXlTranscoder`) | `.jxl` |
| JPEG 2000 | JP2 files (also JPX and JPH files of one codestream) and bare codestreams; reversible and irreversible wavelet transformations; tiles, layers, every progression order and code-block style, regions of interest; the high-throughput block coder (HTJ2K); 1 to 16 bits; opacity, palettes, sYCC, CMYK with a color conversion; ICC/EXIF/XMP and resolution | Lossless and lossy, every pixel format at its own depth, lossless opacity, a JP2 file or a codestream, the high-throughput block coder (a JPH file), ICC/EXIF/XMP and resolution | `.jp2` (lossless), `.j2k`, `.j2c`, `.jpc` (a codestream), `.jph`, `.jhc` (HTJ2K) |
| OpenEXR | Scan-line and tiled files (any level of mipmaps and ripmaps, `OpenExrDecodingOptions.LevelX` and `LevelY`; the levels and the preview image listed by `AuxiliaryImageCollection`), one part of a multi-part file (`OpenExrDecodingOptions.Part`), deep data flattened (`OpenExrDecodingOptions.DeepData`); HALF, FLOAT and UINT samples; R, G, B, A and Y (luminance) channels, or one layer of a file with other channels (`OpenExrDecodingOptions.Layer`); NONE, RLE, ZIPS, ZIP, PIZ, PXR24, B44, B44A, DWAA, DWAB and ZSTD, HTJ2K256 and HTJ2K32 of HALF channels; data and display windows, an overscan cropped or decoded whole (`OpenExrDecodingOptions.WindowMode`); chromaticities | Single-part scan-line or tiled files (`OpenExrEncoder.Tiling`: tile size, one level or generated mipmap and ripmap levels, rounded down or up; increasing, decreasing or, for tiles, random line order) of half or float samples; lossless NONE, RLE, ZIPS, ZIP (default) or PIZ, or lossy PXR24, B44, B44A, DWAA or DWAB (`DwaCompressionLevel`) when chosen (seekable destination when compressed); chromaticities | `.exr` |
| Radiance HDR | RGBE pictures (`#?RADIANCE` or `#?RGBE`); flat, "old" and "new" run-length encoded scanlines, mixed; the eight orientations of the resolution string; the header variables reported in `Metadata.RadianceHeader` (never applied); the primaries as a color label. XYZE pictures are identified and rejected by a load | RGBE pictures in the standard orientation, new run-length encoding (default) or flat; the primaries | `.hdr`, `.pic` |
| PSD | The composite image of PSD (version 1) and PSB (version 2) files, not the layers; bitmap, grayscale, duotone (as gray), indexed, RGB, CMYK (as CMYK pixels or with a color conversion) and Lab (with a color conversion) documents, 1, 8, 16 and 32-bit samples; raw, RLE (PackBits) and ZIP image data; the merged alpha channel, un-matted; resolution, ICC/EXIF/XMP | Flat documents (version 1, or PSB above 30,000 pixels per side or on request): grayscale, RGB and CMYK (`Cmyk32`/`Cmyk64`), 8, 16 and 32-bit samples, raw or RLE (PackBits) image data; transparency as the merged alpha of one layer holding the image (in an `Lr16`/`Lr32` block for 16 and 32 bits), the composite matted over white; resolution, ICC/EXIF/XMP | `.psd` (PackBits), `.psb` (large document format) |
| DNG | Raw images of DNG 1.0 to 1.7.1 (a TIFF profile, both byte orders, BigTIFF): color filter arrays of rectangular patterns up to 16x16 (Bayer, CMYG, X-Trans kind) and linear raw data of 1 to 4 samples; integer samples of 8 to 16 bits and floating-point ones of 16, 24 and 32 bits; strips and tiles; uncompressed, Deflate (with the predictors of DNG), lossless JPEG, lossy JPEG and JPEG XL; the linearization, black and white levels, active area, default crop, camera profiles of one or two illuminants, baseline exposure and the common opcodes; rendered to `RgbaFloat` linear light (BT.709 primaries), demosaiced bilinearly; the raw mosaic through `DngRawImage`; previews as auxiliary images; EXIF, XMP, orientation (reported) | Linear raw data (`LinearRaw`, DNG 1.4) of the rendered image with the camera profile of linear BT.709 (D65): monochrome or three samples, 8 and 16-bit integers (sRGB samples with a linearization table) or 32-bit floats; uncompressed, lossless JPEG (integers) or Deflate (floats); strips or tiles; orientation and XMP; no transparency, no color filter array; seekable destination | `.dng` (lossless JPEG tiles, Deflate for floats) |
| DDS | Textures with the legacy header or the DX10 header: BC1 (DXT1, 1-bit alpha), BC2 (DXT3), BC3 (DXT5), BC4 and BC5 unsigned and signed, BC6H unsigned and signed (to `RgbaHalf`), BC7; R8G8B8A8 and B8G8R8A8 (UNORM and SRGB), B8G8R8X8, B5G6R5, B5G5R5A1, B4G4R4A4, R10G10B10A2, R16G16B16A16 (UNORM and FLOAT), R32G32B32A32_FLOAT and their formats of fewer channels, R8, R8G8, R16, R16G16, A8, R11G11B10_FLOAT, R9G9B9E5_SHAREDEXP; legacy bit masks and FourCC codes; mipmaps, cube maps (partial ones too), arrays and volume textures through `ImageCollection` | `DdsEncoder`: R8G8B8A8 and B8G8R8A8 (UNORM and SRGB), R8, R8G8, R16, R16G16B16A16 (UNORM and FLOAT), R32G32B32A32_FLOAT (the default: the format that keeps the pixels), BC1 to BC7 (UNORM, SRGB, SNORM, UF16, SF16); legacy or DX10 header; generated mipmaps; cube maps and arrays from an `ImageCollection` | `.dds` |
| DPX | The first image element: R, G, B, A or Y alone, RGB, RGBA, ABGR, Cb, Y, Cr 4:4:4 and 4:2:2 with or without alpha (converted to RGB); 1, 8, 10, 12 and 16-bit integers, 32 and 64-bit floats; filled (methods A and B) and packed components; both byte orders, versions 1.0 and 2.0; the orientation and the pixel aspect ratio; the headers in `Metadata.DpxHeader` (time code, edge code, frame rate, creator); linear and television transfers as labels. Run-length encoded and encrypted elements are rejected | One RGB, RGBA or luma element of 8, 10 or 12 (filled with method A), 16-bit or 32-bit floating-point components, big-endian (default) or little-endian; the orientation, the pixel aspect ratio, the transfer and colorimetric codes | `.dpx` |
| Cineon | Gray and RGB images of 1 to 16-bit samples, pixel interleaved, in every cell packing; both byte orders; the orientation; the header in `Metadata.CineonHeader` | Gray and RGB images, big-endian, pixel interleaved: 10 bits with packing 5 (one RGB pixel or three gray samples per 32-bit word, from the top), or 8 and 16-bit streams whose lines end on a 32-bit word (packing 0 for RGB, 5 for gray); the orientation; the fields of `Metadata.CineonHeader` copied; no transparency | `.cin` (10 bits for 8-bit pixels, 16 bits for 16-bit pixels) |
| KTX 2.0 | Textures of one to three dimensions, arrays, cube maps and mip levels (every subresource an `ImageCollection` entry, `Image.Load` the base level of the first face of the first layer, or the frames of a `KTXanimData` animation); uncompressed 8/16-bit UNORM and sRGB, 16/32-bit float and packed formats (`R5G6B5`, `R4G4B4A4`, `A2B10G10R10`, `B10G11R11`, `E5B9G9R9`); BC1 to BC7 (BC4 and BC5 unsigned and signed, BC6H unsigned and signed); ETC2, EAC (unsigned and signed); ASTC 2D LDR (sRGB, UNORM as halves) and HDR; Basis Universal ETC1S (BasisLZ) and UASTC; Zstandard and ZLIB supercompression; `KTXswizzle` applied, `KTXorientation` reported as the orientation; color labels from the data format descriptor | `Ktx2Encoder`: R8, R8G8, R8G8B8A8, R16, R16G16B16A16 (UNORM, SFLOAT), R32G32B32A32_SFLOAT (the default: the format that keeps the pixels), BC1 to BC7, ETC2 (RGB, A1, RGBA), EAC (R11, RG11, signed), ASTC LDR of every 2D size; `_SRGB` or `_UNORM` from the transfer function; generated mip levels; cube maps and arrays from an `ImageCollection`; ZLIB supercompression | `.ktx2` |
| JPEG XR | Files of ITU-T T.832 and of HD Photo (Windows Media Photo), version 0 and 1 of the container; spatial and frequency order, tiles, the three overlap modes, 4:0:0, 4:2:0, 4:2:2 and 4:4:4 chroma, missing flexbits, high-pass and low-pass bands; black and white, gray, RGB and RGBA of 5 to 16 bits, half, single, fixed-point and RGBE samples (linear light), straight and premultiplied alpha in a plane or a codestream, CMYK (as CMYK pixels or with a color conversion); resolution, orientation, ICC/EXIF/XMP | Lossless or lossy (quality, 4:4:4, 4:2:2 or 4:2:0 chroma, overlap mode, tiles), spatial order: gray, RGB and RGBA of 8 and 16 bits and half precision, CMYK of 8 and 16 bits, single precision with loss only; alpha in its own codestream, never quantized; resolution, orientation, ICC/EXIF/XMP | `.jxr`, `.wdp`, `.hdp` (lossless by default) |
| ANI | Animated cursors: icon and cursor frames (PNG and DIB), rate and sequence tables, hotspots, title and author | One cursor image per frame (PNG or 32-bit DIB), hotspots, identical frames stored once, title and author (seekable destination) | `.ani` |

## Usage guide

### Images, frames and animations

**Full displayed frames, not encoded deltas**. An `Image` holds one or more frames; every frame is
the complete canvas a viewer shows at that point of the animation, with the canvas size and the image's pixel type.
Encoded delta rectangles, offsets, APNG blend/dispose operations and GIF disposal methods are resolved by the decoders (one
compositor shared by eager and sequential decoding) and recomputed by the encoders from the displayed frames. They are not
public state: editing, removing or reordering frames can never leave stale encoded instructions behind.

- `Frames[i].Metadata.Duration` is the frame's exact `FrameDuration`; `Image.Animation` (`TotalPlays`) holds the
  animation-wide settings. Animation settings are structural data, never removed by metadata policies.
- `Frames[i].Metadata.Hotspot` is the cursor hotspot of the frame: the pixel that designates the pointer position, or
  `null` for a frame that is not a cursor image. It is read from CUR and ANI files and written back to them, it is always
  inside its frame (setting it elsewhere throws `ArgumentOutOfRangeException`), and geometry operations move it with its
  pixel (see [Processing](#processing)). Outputs that cannot store it reject it by default (see
  [Metadata, color profiles and orientation](#metadata-color-profiles-and-orientation)).
- `IsAnimated` is true with several frames, a poster frame, or non-null `Animation`. Adding a second frame or a poster
  creates default settings (infinite loop); removing frames down to one keeps them, so the image stays animated until
  `Animation` is set to `null` (allowed only with one frame and no poster).
- Static outputs (static PNG, JPEG) reject animated images with `UnsupportedImageFeatureException` instead of silently
  saving the first frame; save a frame explicitly with `Frames[i].Save` (or `PosterFrame.Save`), or extract it with
  `CloneFrame` to edit it apart from the animation.

**Posters and playback**. APNG can store a default image that is *not* part of the animation:
decoders that do not support APNG show it, APNG players skip it. It is exposed as `PosterFrame`, excluded from
`Frames.Count`, preserved by eager loads and by whole-image operations (geometry, flip, grayscale, convolution), and returned once by
`ImageReader.ReadPosterFrame` before the first displayed frame. An APNG whose default image *is* frame zero has no poster.
Only animated PNG output can store a poster; other outputs reject an image that has one (remove it with
`RemovePosterFrame`).

**Exact timing**. `FrameDuration` is a normalized rational number of seconds: GIF delays (`d/100`),
APNG delays (`num/den`, `den = 0` meaning `/100`) and ANI rates (`j/60`, jiffies) are kept exactly, zero durations
included; no player minimum-delay heuristic is applied. The user input flag of a GIF frame (wait for the user before the
next frame) is `FrameMetadata.WaitsForUserInput`, which only GIF stores and web browsers ignore. `TotalPlays` counts the total number of plays including the first (`null` = infinite): a GIF
NETSCAPE2.0 loop count `L` stores repetitions, so it maps to `L + 1` plays (`L = 0` is infinite, no loop extension is one
play); APNG `num_plays` maps directly (`0` is infinite); an animated cursor has no play count and always loops, so it
decodes to `null` and `AniEncoder` rejects any other value. On export, `FrameDurationRounding` decides what happens when a
duration is not representable: `RequireExact` throws, `RoundToNearest` picks the nearest representable value (APNG
default: `RequireExact`; GIF default: `RoundToNearest`, to the nearest hundredth with ties up; ANI default:
`RoundToNearest`, to the nearest sixtieth with ties up). Values beyond the format's
range are always rejected, never clamped. `+` and `-` (`Add`, `Subtract`) are exact: the sum of 300 frames of `1/30` s
is exactly 10 s, and a result that is negative or whose normalized numerator or denominator exceeds 64 bits throws
`OverflowException` instead of being rounded or clamped. `ToTimeSpan` rounds to the nearest 100 ns tick (ties up) and
throws `OverflowException` above `TimeSpan.MaxValue`; `FromTimeSpan` is exact; `TotalSeconds` and
`TotalMilliseconds` are floating-point approximations for display.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_BuildAnimation;format=md-fenced-code-block;dedent=true -->
```csharp
public static void BuildAnimation(string apngPath, string gifPath)
{
    using var animation = new Image<Rgba32>(64, 64, new Rgba32(255, 0, 0));
    animation.Frames[0].Metadata.Duration = FrameDuration.FromMilliseconds(100);

    var second = animation.AppendFrame(); // creates default animation settings (infinite loop)
    second.Metadata.Duration = new FrameDuration(1, 30); // exactly 1/30 s
    second.ProcessPixelRows(static pixels =>
    {
        for (var y = 0; y < pixels.Height; y++)
        {
            pixels.GetRowSpan(y).Fill(new Rgba32(0, 0, 255));
        }
    });

    animation.Animation!.TotalPlays = 3; // played three times in total

    animation.Save(apngPath, new PngEncoder { AnimationMode = PngAnimationMode.Animated });
    animation.Save(gifPath, new GifEncoder { Quantization = new QuantizeOptions { Dithering = DitheringMode.FloydSteinberg } });
}
```
<!-- endref -->

**Frames that store what changes**. By default the GIF, APNG and WebP encoders write every frame as the whole canvas.
`OptimizeFrames` (`GifEncoder`, `PngEncoder`, `WebPEncoder`) writes the frames after the first one as the bounding box
of the pixels that differ from the canvas they are drawn on, with the disposal of the previous frame (keep, clear to
transparent, or, for GIF and APNG, restore the canvas it was drawn on) and the blending (unchanged pixels transparent,
or replace the canvas) that give the smallest box and reproduce the frame exactly; a frame equal to the previous one is
a 1x1 frame. The displayed frames, their number, their durations and the play count do not change: only lossy steps
differ, since a pixel that does not change keeps the color an earlier frame got (GIF color reduction, lossy WebP). The
encoder keeps copies of the canvas, and GIF and APNG write each frame when the next one is given (its control data holds
the disposal the next frame chose). See [GIF](#gif), [PNG and APNG](#png-and-apng) and [WebP](#webp) for the rules of
each format.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveOptimizedAnimation;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveOptimizedAnimation(string inputPath, string gifPath, string apngPath, string webpPath)
{
    using var animation = Image.Load(inputPath);

    // Each frame after the first one stores the region that differs from the canvas it is drawn on, with the
    // blending and the disposal of the previous frame that reproduce it: the displayed frames, their durations and
    // the play count are the same as with full-canvas frames
    animation.Save(gifPath, new GifEncoder { OptimizeFrames = true });
    animation.Save(apngPath, new PngEncoder { AnimationMode = PngAnimationMode.Animated, OptimizeFrames = true });
    animation.Save(webpPath, new WebPEncoder { OptimizeFrames = true });
}
```
<!-- endref -->

**Animated cursors**. An ANI file is an animation whose frames are cursor images: each frame has
its own hotspot, durations are whole sixtieths of a second, and the animation always loops.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_AnimatedCursor;format=md-fenced-code-block;dedent=true -->
```csharp
public static Point WriteAndReadAnimatedCursor(string animationPath, string cursorPath)
{
    using var animation = Image.Load(animationPath);
    animation.Resize(new ResizeOptions(32, 32) { Mode = ResizeMode.Stretch });
    foreach (var frame in animation.Frames)
    {
        frame.Metadata.Hotspot = new Point(4, 2); // the pixel that designates the pointer position
    }

    // An animated cursor always loops: a finite play count is rejected instead of being dropped
    animation.Animation = new AnimationMetadata();
    animation.Save(cursorPath); // ".ani" selects AniEncoder; durations are rounded to sixtieths of a second

    // A hotspot follows its pixel through geometry operations: (4, 2) at 32x32 is (8, 4) at 64x64
    using var cursor = Image.Load(cursorPath);
    cursor.Resize(new ResizeOptions(64, 64) { Mode = ResizeMode.Stretch, AllowUpscaling = true });
    return cursor.Frames[0].Metadata.Hotspot!.Value;
}
```
<!-- endref -->

### Pages and representations

**Pages and representations are not frames**. A TIFF document and an icon file hold images that
are not an animation: the pages of a document in order, and the alternative sizes and color depths of one drawing. They
live in a separate, disposable `ImageCollection` whose entries may differ in size, pixel format and metadata, and which
never carries a duration, a blend or disposal operation or a loop count. A decoded entry is always a one-frame still
image, and `Image.OpenReader` rejects TIFF, ICO, CUR and KTX 2.0 explicitly, so a consumer that plays frames can never
receive pages, icon sizes or texture levels by accident. The subresources of a KTX 2.0 texture are a collection of the
kind `ImageCollectionKind.TextureSurfaces` (see [KTX 2.0](#ktx-20)).

- Loading (`ImageCollection.Load` from a path, a seekable stream or a span) reads only the container structure, so
  describing every entry of a large document costs a few kilobytes of reads. Each entry exposes its `Size`,
  `PixelFormat`, `ColorModel`, `BitsPerComponent`, `MayHaveTransparency`, `PayloadFormat`, `Hotspot` and `Metadata`;
  nothing is resized or converted implicitly.
- A page of a TIFF document that uses a feature the decoder does not support (a transparency mask, a compression) does not
  prevent the other pages from being read: it is an entry like the others, so the pages keep their index, whose
  `UnsupportedFeature` names the feature. Only its `Size` and `Index` are known (its `PixelFormat` is `Unknown`), its
  `Decode` throws the `UnsupportedImageFeatureException`, and a collection that holds it cannot be saved. A document without a
  supported page, or with a malformed one, is rejected.
- `ImageCollectionEntry.Decode` (or `Decode<TPixel>`) reads and decodes exactly one entry, with its own limits and
  allocation scope, and returns a normal independently owned `Image`. A cursor representation carries its hotspot on
  the frame of that image. The entries of a loaded collection can be decoded from several threads at once: a file or
  in-memory collection reads at an offset, and a stream collection serializes its reads of the stream. Disposing the
  collection during a decode waits for the read in progress, and the decode then completes or throws
  `ObjectDisposedException`. Editing and saving a collection are not thread-safe.
- A loaded collection keeps its input open until it is disposed: a path stays open, a stream must be seekable and is
  seeked freely (its position afterward is unspecified), and a span is copied once. Loading is synchronous by design (a
  random-access decoder issues many small dependent reads); `Image.LoadAsync` and `Image.IdentifyAsync` do work on these
  formats, by buffering the input under `MaxEncodedBytes`.
- Entries are borrowed from their collection and are valid until it is disposed or they are removed. `Add` and `Insert`
  copy the image, so the caller keeps and disposes its own (without an explicit hotspot, the entry takes the hotspot of
  the image's frame); `RemoveAt` and `Move` edit the order, and removed owned
  entries are released.
- `Image.Load` and `Image.Identify` use the first page of a document, or the largest (then deepest) representation of an
  icon, and report the number of entries in `ImageInfo.CollectionEntryCount`. `ImageCollection.SelectBySize` chooses a
  representation explicitly: the smallest one at least as large as the request, else the largest (ties by bit depth, then
  container order). Nothing is resized.
- A Netpbm file may concatenate images of any variant: `ImageCollection.Load` gives them as pages, located when it loads
  (the raster of a binary image is skipped by its length, a plain raster is scanned), with the white space between and
  after them skipped as Netpbm does. A plain image can be followed by text that starts with white space, as the PBM format
  allows: unless the text (after its comments) starts with the magic number of another image, it ends the collection. Any
  other byte after an image is rejected (`InvalidImageContentException`). `Image.Load`,
  `Image.Identify` and `Image.OpenReader` read the first image only and report no entry count; `ImageCollection.Save`
  does not write Netpbm.
- A DDS file gives the surfaces of its texture (`ImageCollectionKind.TextureSurfaces`): every mipmap level of every face
  of a cube map and of every element of an array, and every depth slice of a level of a volume texture, in file order,
  each with its `ImageCollectionEntry.TextureSurface` (array index, face, mip level, depth slice). The headers give
  them all when the collection loads; a surface is read when it is decoded. `Image.Load`, `Image.Identify` and
  `Image.OpenReader` read the top level of the first face or element, and report the number of surfaces in
  `ImageInfo.CollectionEntryCount`. `DdsEncoder` and `Ktx2Encoder` save such a collection, and
  `ImageCollection.Create(ImageCollectionKind.TextureSurfaces)` with `Add(image, new TextureSurface(...))` builds one (see
  [DDS](#dds)).
- `ImageCollection.Save` and `SaveAsync` write pages with `TiffEncoder` and representations with `IcoEncoder`; entries
  are materialized one at a time, and path destinations are published atomically (a failure or a cancellation leaves no
  partial file). `SaveAsync` writes with asynchronous I/O and decodes the entries synchronously between the writes.
- `ImageCollectionEntry.Decode` accepts a `CancellationToken`, checked between the strips, tiles or rows of the entry.
  Loaded entries can be decoded from several threads at once; editing and saving must not overlap any other call.
- An icon or cursor representation stores at most 256 pixels per side. A cursor hotspot
  (`ImageCollectionEntry.Hotspot`) is metadata validated against its own representation, never a pixel offset.
  `Image.Load` of a cursor exposes the hotspot of the representation it decodes as `Frames[0].Metadata.Hotspot`, and
  `Image.Save` with `IcoEncoder { Kind = IconKind.Cursor }` writes it.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_TiffPages;format=md-fenced-code-block;dedent=true -->
```csharp
public static Size WriteAndReadTiffDocument(string inputPath, string documentPath)
{
    using (var pages = ImageCollection.Create(ImageCollectionKind.Pages))
    {
        using var source = Image.Load(inputPath);
        using var first = source.CloneFrame(0); // a page is a still image, never an animation frame
        using var second = first.Clone();
        second.Resize(new ResizeOptions(first.Width / 2, first.Height / 2));

        // Add copies the image: the caller keeps and disposes its own
        pages.Add(first);
        pages.Add(second);
        pages.Save(documentPath, new TiffEncoder { Compression = TiffCompression.Deflate });
    }

    // Loading reads the directory structure only: the pixels of a page are read when that page is decoded
    using var document = ImageCollection.Load(documentPath);
    using var page = document[1].Decode();
    return page.Size; // the second page keeps its own size, never the first one's
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_IcoRepresentations;format=md-fenced-code-block;dedent=true -->
```csharp
public static Point WriteAndReadIcon(string inputPath, string iconPath, string cursorPath)
{
    using var loaded = Image.Load(inputPath);
    using var source = loaded.CloneFrame(0); // a representation is a still image, never an animation frame
    using var representations = ImageCollection.Create(ImageCollectionKind.Representations);
    foreach (var side in (int[])[16, 32, 256])
    {
        using var sized = source.Clone();
        sized.Resize(new ResizeOptions(side, side) { Mode = ResizeMode.Stretch, AllowUpscaling = true });
        representations.Add(sized, hotspot: new Point(side / 2, side / 2));
    }

    // An icon cannot store a hotspot, so the entry hotspots are unsupported metadata there
    representations.Save(iconPath, new IcoEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
    representations.Save(cursorPath, new IcoEncoder { Kind = IconKind.Cursor });

    using var icon = ImageCollection.Load(iconPath);
    using var best = icon.SelectBySize(new Size(24, 24)).Decode(); // the 32x32 representation: nothing is resized
    using var cursor = ImageCollection.Load(cursorPath);
    return cursor.SelectBySize(new Size(16, 16)).Hotspot!.Value;
}
```
<!-- endref -->

### Ownership, lifetimes and leases

**Owned and borrowed objects**.

| Object | Lifetime |
| --- | --- |
| `Image`, `Image<TPixel>` (constructors, `Load`, `Clone`, `CloneAs`, `CloneFrame`, `ClonePosterFrame`, `ImportPixel*`, `WrapMemory`, reader results) | Owned by the caller: dispose it. `Dispose` is idempotent. |
| `ImageFrame`, `ImageFrame<TPixel>`, frame collections | Borrowed views, not disposable. Invalid (`ObjectDisposedException`) once the frame is removed or replaced, or the image is disposed. After a geometry change, a frame reference still designates the same logical frame. |
| `ImageCollection` | Owned by the caller: dispose it. Its entries are borrowed, and the images they decode are owned. |
| Clones, extracted frames, reader results | Independent: they stay valid after the source image or the reader is disposed. |
| Input streams, spans and files of eager `Load`/`Identify` | Never retained: everything needed is copied while loading. |
| Raw pixel imports (`ImportPixelData`, `ImportPixelBytes`) | Always copied; caller memory is never wrapped. |
| Wrapped caller memory (`WrapMemory`: a `Memory<byte>` or a pointer, with a stride) | Not copied: in-place pixel edits write it. Released through the callback of the caller once the image no longer uses it: on dispose, or when a geometry change moves the frame to library memory. An exception of the callback is thrown once the operation is complete: the image is disposed, or the geometry change is applied. Not charged to `MaxLiveAllocationBytes`. |
| `MetadataBlob`, profiles, options, encoders, brushes, pens, paths | Immutable (blobs copy their input, and `MetadataBlob.Memory` is a copy: read `Span` to copy nothing); safe to share. |

**Leases**. Pixels are accessed through exclusive scoped leases: `ProcessPixelRows` (typed rows),
`ProcessPixelBytes` (raw native-endian bytes), the scalar indexer, `CopyPixelDataTo`/`CopyPixelBytesTo` and `Draw` (one
frame, or every frame of the image). Row spans
contain exactly the visible pixels of one row; rows are contiguous but the whole image is not, and no API exposes
whole-image memory. The accessors are `ref struct`s, so a callback cannot be asynchronous or keep a span. While a lease
is active, disposing the image, structural edits and conflicting access throw `InvalidOperationException` (best-effort
detection, not synchronization). Leases are released even when the callback throws. The accesses that can write pixels
(the row and byte callbacks, the setter of the indexer, `ProcessCustomPixelRows`) remove the EXIF thumbnail, which the
edit makes stale, even when the callback only reads them; the getter of the indexer and the copies keep it. The
destination of a copy may overlap the memory of a wrapped image: it gets the pixels the frame had before. Static callbacks and the explicit
state overloads allocate nothing per row.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_TypedRows;format=md-fenced-code-block;dedent=true -->
```csharp
public static void InvertColors(string path)
{
    using var image = Image.Load<Rgba32>(path);
    foreach (var frame in image.Frames)
    {
        frame.ProcessPixelRows(static pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                foreach (ref var pixel in pixels.GetRowSpan(y))
                {
                    pixel = new Rgba32((byte)(255 - pixel.R), (byte)(255 - pixel.G), (byte)(255 - pixel.B), pixel.A);
                }
            }
        });
    }

    image.Save(path);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_TypedRowsState;format=md-fenced-code-block;dedent=true -->
```csharp
public static long ComputeLuminanceSum(Image<Gray16> image)
{
    var total = new StrongBox<long>();
    image.Frames[0].ProcessPixelRows(total, static (pixels, state) =>
    {
        for (var y = 0; y < pixels.Height; y++)
        {
            foreach (var pixel in pixels.GetRowSpan(y))
            {
                state.Value += pixel.Value;
            }
        }
    });

    return total.Value;
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_RawPixels;format=md-fenced-code-block;dedent=true -->
```csharp
public static byte[] RoundTripRawPixels(ReadOnlySpan<byte> rgba, int width, int height)
{
    using var image = Image.ImportPixelBytes<Rgba32>(rgba, width, height);
    image.Crop(new Rectangle(0, 0, width / 2, height));
    var result = new byte[image.Width * image.Height * 4];
    image.Frames[0].CopyPixelBytesTo(result);
    return result;
}
```
<!-- endref -->

**Memory accounting**. Every library-controlled buffer is charged, at its actual rented
capacity, to the allocation scope of its owner (an image, or a reader and the images it returns) and bounded by
`ImageResourceLimits.MaxLiveAllocationBytes`. Images returned by a reader stay charged to the reader's scope until they are
disposed, even after the reader is disposed. The copy of the data an `ImageCollection` or an `AuxiliaryImageCollection`
keeps, and the buffers that read it from a stream, are charged to the collection. The directories of a TIFF or DNG file
and the tables of their strips or tiles are charged for as long as they are kept (24 bytes per entry, 16 bytes per strip
or tile): until the end of a load or an identification, and until an `ImageCollection` is disposed for every page of its
document, which one scope bounds. Scopes are safety bounds per owner, not process-wide memory or CPU caps.

### Thread safety

Static methods (`Load`, `Identify`, `DetectFormat`, ...) are thread-safe, and so are the immutable
types (configuration, limits, options, encoders, `MetadataBlob`, profiles, brushes, pens, paths). Distinct images can be
processed concurrently.
An `Image` and its frames must not be used concurrently while any thread mutates them or holds a lease. Readers and
writers support one operation at a time: overlapping calls throw `InvalidOperationException`. Internal parallelism is off
by default (`ImageConfiguration.MaxDegreeOfParallelism = 1`); -1 uses `Environment.ProcessorCount` workers. With more
workers, only these operations use them, on images of at least 65,536 pixels:

- split into row bands: resizes, transformations, convolutions, blurs, medians and percentile filters, unsharp masks, the
  bilateral filter and the radial blurs, the `Pixelate`, `OilPaint` and `Flatten` effects, the color matrices
  (`ApplyColorMatrix`), the conversions of floating-point pixels (`CloneAs`), and
  the `ImageSimilarity` comparisons (SSIM, PSNR, SSIMULACRA 2, Butteraugli, at every precision), and the HDR rendition
  of a gain map (`GainMapMetadata.Apply`, `AuxiliaryImageCollection.DecodeHdr`);
- decoded and encoded: the MCU rows of JPEG frames (the inverse and forward DCT, the conversions; the entropy coding
  stays sequential), the LZW, Deflate and CCITT strips and tiles of TIFF pages (LZW and Deflate only when encoding), the
  chunks of OpenEXR images, the code-blocks and wavelet transforms of JPEG 2000 tiles, the groups of JPEG XL frames, the
  tiles of AV1 frames (AVIF) that have several (`AvifEncoder.AutoTiling`), and the tiles of HEIC and AVIF grids (`HeicEncoder.GridTileSize`,
  `AvifEncoder.GridTileSize`);
- encoded only: the blocks of the block-compressed formats of DDS and KTX 2.0 textures, by rows of blocks;
- decoded only: the tiles and the rows of the wavefront of HEIC pictures that start at entry points (`HeicEncoder` writes
  such rows for its large still images), and the post-processing filters of AVIF images (by row bands);
- drawn: the shapes, images and layers whose rows may cover at least 131,072 pixels (32,768 for a rectangle
  on whole pixels painted with a blend mode), by batches of rows while the calling thread sweeps the next rows: with antialiasing, the sweep only finds where the boundary of each row is, and
  the workers compute the coverages of the row from it and composite it (texts and clip masks stay sequential, and so do
  the rectangles on whole pixels and the shapes drawn without antialiasing that are painted with an opaque solid color,
  or a solid color with `CompositeMode.Source`, without clip or opacity: they are written as fast as their coverages
  would be handed to the workers);
- drawn by chunks of rows or of columns: the blurs (`Blur`, `BlurBackdrop`), the shadows (`Shadow`, `InnerShadow`) and the
  filters (`Filter`, `FilterBackdrop`, `BackdropLayer`, with every primitive of a `FilterGraph`), when they compute at least
  131,072 pixels (65,536 for a single color matrix). The callback of an `ImagePrimitive` runs on the calling thread.

The results are identical to the sequential ones: the same pixels, the same encoded bytes, and the same error (the one
of the first unit that fails, a cancellation first). A worker writes only its own rows, and the floating-point sums of
the comparisons are made by bands of 64 rows whatever the number of workers, added in order. Each worker rents its own
scratch, charged to `MaxLiveAllocationBytes`, so a limit that fits one worker may not fit several.

### Failure atomicity



- **Geometry is atomic.** `Crop`, `AutoCrop`, `Resize`, `SeamCarve`, `Pad`, `ExtendCanvas`, `Rotate`, `Deskew`, `Skew`,
  `Transform`, `AutoOrient`, `Inpaint` and `ApplyProcessor` apply to every
  frame and the poster in one transaction: replacements are allocated (and charged) while the originals are live, and any failure before the commit
  (limit, allocation failure, cancellation) leaves dimensions, pixels, frame identities and order, cursor hotspots and
  metadata unchanged.
- **Pixel mutations may be partial.** `Flip`, `Grayscale`, `Convolve` (and the blurs and the sharpening), `Equalize`,
  `AutoLevels`, `Draw`, row callbacks and `ReadFrameInto` write in place: a failure or a cancellation can leave some rows
  or frames updated, but the image stays structurally valid and disposable. `Convolve`, `GaussianBlur`, `BoxBlur`,
  `MedianBlur`, `PercentileFilter`, `BilateralFilter`, `GuidedFilter`, `WienerFilter`, `RadialBlur`, `WienerDeconvolve`, the morphological filters, `Sharpen`,
  `Equalize`, `AutoLevels`, `ApplyToneCurve` and `ApplyLut` rent their working memory first: exceeding the allocation limit
  leaves the image unchanged. `Flip`
  moves the hotspot of a frame once that frame is completely mirrored. In a `Draw` callback, the shapes already drawn
  stay; each shape rents its working storage before it changes a pixel, and a canceled shape leaves the same rows
  painted on every frame.
- Failed operations release every resource they acquired; nothing is leaked or returned to a pool while still visible.

### Pixel formats, precision and alpha

**Working formats**. Twenty-two pixel types: `Rgba32`, `Bgra32`, `Rgb24`, `Rgba64`, `Gray8`,
`Gray16`, `La16`, `La32`, `Rgb48`, `A8`, `Argb32`, `Abgr32`, `Bgr565`, `Rgba1010102`, `RgbaFloat`, `RgbaHalf`, `GrayFloat`,
`GrayHalf`, `LaFloat`, `LaHalf`, `Cmyk32` and `Cmyk64` (sequential `Pack = 1` layouts, straight alpha, 16-bit components and packed values in native endianness;
`PixelFormats` describes them, `PixelFormats.IsFloatingPoint` tells the floating-point ones, `PixelFormats.IsCmyk` the
CMYK ones and `PixelFormats.HasColor` the alpha mask). Untyped `Load` picks the smallest format that preserves the source: for example 16-bit PNGs load as `Gray16`/`Rgb48`/`Rgba64`,
gray with alpha (or with a `tRNS` key) as `La16`/`La32`, palettes and color transparency as `Rgba32`, JPEG as `Gray8`/`Rgb24` (`Gray16`/`Rgb48` for samples that do not have 8 bits), GIF as `Rgba32` (`ImageInfo.PixelFormat` tells it before
decoding). Typed `Load<TPixel>` and `CloneAs<TPixel>` convert explicitly between any two formats: 8 to 16 bits is exact
(`v * 257`), 16 to 8 bits rounds to nearest, color to gray uses Rec. 709 luma on the encoded values. A 16-bit path never
goes through 8 bits.

**Compact formats**. `La16` (an 8-bit gray level and alpha, 2 bytes per pixel) and `La32` (16-bit, 4 bytes) hold gray
images with transparency in half the memory of `Rgba32`/`Rgba64`, `Rgb48` (three 16-bit samples, 6 bytes) holds 16-bit
color without alpha in three quarters of the memory of `Rgba64`, and `A8` (1 byte) is an alpha mask: it has no color,
reads as black with its alpha, and a conversion to it keeps the alpha of the source and drops its color (and its ICC
profile, which describes no sample of a mask). Converting gray pixels to RGBA and back, opaque `Rgb48` pixels to `Rgba64`
and back, and alpha masks to any format with alpha and back are exact.

> **Behavior change.** Before these formats existed, gray images with alpha (PNG color type 4 and gray with a `tRNS`
> key, TIFF, Netpbm, TGA, JPEG XL, JPEG 2000, AVIF and HEIC gray with alpha) loaded as `Rgba32`/`Rgba64`, and 16-bit
> (or 10-bit and 12-bit) color without alpha as opaque `Rgba64`. Untyped `Load` and `ImageInfo.PixelFormat` now give
> `La16`/`La32` and `Rgb48`; the pixels are the same. Code that casts an untyped image to `Image<Rgba32>` or
> `Image<Rgba64>` should load with `Load<Rgba32>`/`Load<Rgba64>` instead. A gray ICC profile of such a file is now kept,
> where it could not label the RGBA pixels of before. Animations keep `Rgba32`/`Rgba64`.

Every processing operation and the drawing canvas accept the compact formats, except `Flatten`, `TopHat` and `BlackHat`
on an `A8` mask, which has no color to hold the result (`NotSupportedException`); the tone curves and lookup tables leave
an `A8` mask unchanged. `Rgb48` has kernels of its own; the filtering operations
(resize, transform, convolution, blurs, median, percentile, bilateral, guided, radial blurs, morphology) and the `Pixelate`, `OilPaint` and `Flatten` effects process `La16`,
`La32` and `A8` through a temporary `Rgba32`/`Rgba64` copy of each frame, charged to the image, which gives back the
same gray levels and alpha (a flattened gray with alpha gets the luma of its flattened colors, as its conversion to
`Gray8`/`Gray16` does); drawing composites them the same way, a run of pixels at a time. `PngEncoder` and `TiffEncoder` store `La16`, `La32` and
`Rgb48` as they are (gray with alpha, 16-bit RGB) and an alpha mask as black gray with alpha, and `PnmEncoder` stores `Rgb48` as a 16-bit PPM; the other encoders get a
copy of the frames widened without loss to `Rgba32` or `Rgba64`, charged to the writer, and follow their own rules for
those formats (for example `JpegEncoder` needs a `BackgroundColor` for pixels that are not opaque).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_CompactFormats;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image<A8> ExtractAlphaMask(string inputPath, string maskPath)
{
    // Untyped loads pick the smallest lossless format: La16 for a gray image with alpha (2 bytes per pixel instead of
    // the 4 of Rgba32), Rgb48 for 16-bit color without alpha
    using var image = Image.Load(inputPath);

    // An alpha mask keeps the alpha of the image in 1 byte per pixel; its pixels read as black
    var mask = image.CloneAs<A8>();

    // PNG stores the mask as gray with alpha, which loads back as La16
    mask.Save(maskPath, new PngEncoder());
    return mask;
}
```
<!-- endref -->

**Interoperability formats**. `Argb32` and `Abgr32` store the 8-bit components of `Rgba32` in the byte orders that
some APIs expect (alpha first), `Bgr565` packs an opaque color in 16 bits (5-bit red and blue, 6-bit green, blue in the
low bits: `DXGI_FORMAT_B5G6R5_UNORM`, Android `RGB_565`) and `Rgba1010102` packs 10-bit colors and a 2-bit alpha in 32
bits (red in the low bits: `DXGI_FORMAT_R10G10B10A2_UNORM`, Android `RGBA_1010102`), so that such buffers can be
imported and exported without a copy in another layout. A packed component is the fraction of its largest value:
conversions round it to the nearest sample of the destination and back to the nearest component, so `Bgr565` goes to
any format of 8 bits or more and back exactly, `Rgba1010102` to any 16-bit format and back exactly, and a conversion
to them reduces the precision (`PixelFormats.GetBitsPerComponent` gives their largest component: 6 and 10). Every
processing operation, the drawing canvas and every encoder accept them: the library works on their working format
(`Rgba32` for the byte orders, `Rgb24` for `Bgr565`, `Rgba64` for `Rgba1010102`), in a temporary copy of each frame
charged to the image, and stores the result back, so `Argb32` and `Abgr32` give the results of `Rgba32` and a packed
format those of its working format rounded once to its components (an image of these formats drawn on another one is
read like any other: a packed component as its nearest 16-bit sample). Encoders get a copy widened to that format
without loss.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_InteropFormats;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image<Rgba1010102> ConvertDisplayBuffer(ReadOnlySpan<Bgr565> frameBuffer, int width, int height)
{
    // Bgr565 is the 16-bit layout of display buffers (blue in the low bits): the pixels are copied as they are
    using var image = Image.ImportPixelData<Bgr565>(frameBuffer, width, height);

    // Every operation works on it like on Rgb24 and stores the result back in 5, 6 and 5 bits
    image.Flip(FlipMode.Horizontal);

    // The components convert to the nearest samples of any other format, here 10-bit colors and a 2-bit alpha
    return image.CloneAs<Rgba1010102>();
}
```
<!-- endref -->

**CMYK formats**. `Cmyk32` (four bytes) and `Cmyk64` (four 16-bit samples) hold the amounts of cyan, magenta, yellow
and black inks, 0 for no ink, described by the CMYK ICC profile of the image: the pixels of print workflows, kept as they
are. JPEG files of four components (CMYK and YCCK, the Adobe complements undone), TIFF pages of separated samples
without alpha and CMYK PSD documents without alpha (their inverted samples undone) load as them with
`Load<Cmyk32>`/`Load<Cmyk64>` (12-bit and lossless JPEG files, 16-bit pages and 16-bit documents keep their precision
as `Cmyk64`), and only `JpegEncoder` (baseline, four components without subsampling, Adobe transform 0) and
`TiffEncoder` (separated samples, lossless compressions) write them; the other encoders reject them. Untyped `Load` keeps
its rules (a CMYK file needs `ImageDecodeOptions.CmykConversion`). Inks are not light: a conversion between them and the
other formats converts colors and needs `PixelConversionOptions.CmykConversion` (`CmykPixelConversionOptions`: the ICC
profile of the image or `CmykProfile`, else the device CMYK formulas of `Cmyk`; see
[Color management](#color-management)). `Crop`, `Flip`, `Rotate(RotateMode)`, `AutoOrient`, and the
rotations by an angle and the transformations that are an exact pixel permutation (`Rotate(90.0)`) move CMYK pixels; the
other processing operations and drawing reject them with an `UnsupportedImageFeatureException` (feature `CMYK pixels`).
`Cmyk32` and `Cmyk64` convert to each other like any change of precision.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LoadCmykPixels;format=md-fenced-code-block;dedent=true -->
```csharp
public static void KeepCmykInks(string jpegPath, string tiffPath, string previewPath)
{
    // The ink amounts as they are (0 is no ink), labeled with the CMYK profile of the file
    using var inks = Image.Load<Cmyk32>(jpegPath);

    // Crop, Flip, Rotate by quarter turns and AutoOrient keep CMYK pixels; JPEG and TIFF store them
    inks.Crop(new Rectangle(0, 0, inks.Width / 2, inks.Height));
    inks.Save(tiffPath, new TiffEncoder());

    // Colors of light are an explicit conversion: from the CMYK profile of the image when it has one,
    // otherwise with the device CMYK formulas
    var conversion = new PixelConversionOptions { CmykConversion = new CmykPixelConversionOptions() };
    using var preview = inks.CloneAs<Rgb24>(conversion);
    preview.Save(previewPath);
}
```
<!-- endref -->

**Floating-point formats**. `RgbaFloat` (four `float`, 16 bytes per pixel) and `RgbaHalf` (four `Half`, 8 bytes) hold
linear light where 1 is the reference white of a standard dynamic range: a color component may be above 1 (a highlight)
or negative (outside the gamut of the primaries), and alpha is a coverage from 0 to 1. `GrayFloat` (4 bytes), `GrayHalf`
(2 bytes), `LaFloat` (8 bytes) and `LaHalf` (4 bytes) hold a gray level with the same meaning, with or without alpha. A
color converts to them as its Rec. 709 luma `0.2126 R + 0.7152 G + 0.0722 B` in double precision, not clipped (a gray
color keeps its level exactly), removing alpha flattens onto the background or rejects the pixels that are not opaque, and
they convert to the color formats with their level in the three colors, exactly; to the integer formats they follow the
rules of `RgbaFloat`. A gray file of floating-point samples loads in them rather than in `RgbaFloat`: OpenEXR luminance
files (`GrayHalf`, `GrayFloat`, or `LaFloat` with alpha), the gray floating-point pages of TIFF, gray JPEG XL files,
32-bit grayscale PSD documents, monochrome linear raw DNG files (`GrayFloat`), DPX luma and single-color elements
(`GrayFloat`, `LaFloat` for an alpha element), gray JPEG XR files and the gray floating-point textures of KTX 2.0. `OpenExrEncoder` writes
them as a `Y` channel (and `A`), `TiffEncoder` as one or two floating-point samples, and `DpxEncoder` writes `GrayFloat`
and `GrayHalf` as a floating-point luma element; the other encoders reduce them with `ImageEncoder.FloatingPointConversion`
to `Gray16` or `La32` (widened to `Rgba64` when they do not store those). The processing operations work on a copy in the
color format of their precision (`RgbaFloat` or `RgbaHalf`) and store the gray level of the result, and drawing composites
them like the color formats and stores the gray level (the colors over black for the formats without alpha). A new image of these types
(blank, imported with `ImportPixelData`, `ImportPixelBytes` or `ImportCustomPixelData`, or wrapped with `WrapMemory`) is
labeled `ColorTransferFunction.Linear`; a conversion never converts colors, so `CloneAs` and typed loads keep the label of
their source (an sRGB `Rgba64` image becomes sRGB-encoded floats). OpenEXR and Radiance HDR files, the floating-point
formats of KTX 2.0 (see [KTX 2.0](#ktx-20)), the floating-point pages of TIFF and floating-point DPX elements decode to
them: OpenEXR files load as `RgbaHalf` or `RgbaFloat` in linear light, Radiance HDR and DNG files and DPX elements as
`RgbaFloat` (a DPX element is labeled linear light only when its transfer characteristic says so), and untyped `Load`
of a TIFF page picks
`RgbaHalf` for half-precision samples and `RgbaFloat` for the others, labeled linear light unless an ICC profile
describes them. JPEG XL files of floating-point samples load the same way (`RgbaHalf` when every sample is a
half-precision number), and so do its integer samples of 17 to 24 bits as `RgbaFloat`, labeled with the color encoding
of the file. 32-bit PSD documents load as `RgbaFloat` (gray repeated in the three colors), labeled linear light unless
an ICC profile describes them. `OpenExrEncoder` stores them as they are, and so do `TiffEncoder` and `DpxEncoder` (as
32-bit floats); `RadianceEncoder`
rounds them to RGBE pixels (see [Radiance HDR](#radiance-hdr)); for every other
file, `Load<RgbaFloat>` converts the decoded samples.

| Conversion | Rule |
| --- | --- |
| Integer to `RgbaFloat` | `v / max`, one correctly rounded `float` division: exact, and back to the same integer for every sample |
| Integer to `RgbaHalf` | The nearest `Half` of `v / max`: exact back for 8-bit samples, not for 16-bit ones (11 significant bits) |
| `RgbaHalf` to `RgbaFloat` | Exact, infinities and samples that are not numbers included |
| `RgbaFloat` to `RgbaHalf` | Nearest (ties to even); infinities and samples that are not numbers are kept; a finite sample that rounds beyond ±65,504 (the largest half) is rejected unless `OutOfRangeSamples` is `Clip`, which gives it ±65,504 |
| Floating point to integer | A sample that is not a number is always rejected. The colors are tone mapped when `PixelConversionOptions.ToneMapping` is set; a sample (alpha included) still outside [0, 1] is rejected unless `OutOfRangeSamples` is `Clip`, which clips each one (infinities included). Then alpha is removed as for integer pixels (an alpha of exactly 1 is opaque), gray gets the Rec. 709 luma `0.2126 R + 0.7152 G + 0.0722 B`, and each sample is `floor(v max + 1/2)`, in double precision |

Every check runs on every frame and the poster before anything is allocated. Tone mapping treats the color components as
linear light in units of the white: the curve of `HdrToneMappingOptions.Operator` is applied to the largest of the three
and they are scaled together, which keeps the hue; `TargetWhiteLuminance` is the luminance of a component of 1, and the
peak of the source is `SourcePeakLuminance` over that white, or else the largest finite color component of the image
(at least 1). The label of the image does not change.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_FloatingPoint;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image<Rgba64> ToneMapHighlights(Image<RgbaFloat> hdr, string pngPath)
{
    // Integer pixels cannot store the highlights: compress them with a tone mapping, or clip them
    var toneMapped = hdr.CloneAs<Rgba64>(new PixelConversionOptions
    {
        ToneMapping = new HdrToneMappingOptions { Operator = HdrToneMappingOperator.Reinhard },
    });

    // Encoders store integers too: the encoder says how to reduce the samples
    hdr.Save(pngPath, new PngEncoder
    {
        FloatingPointConversion = new PixelConversionOptions { OutOfRangeSamples = OutOfRangeSampleHandling.Clip },
        MetadataHandling = MetadataHandling.DiscardUnsupported,
    });
    return toneMapped;
}
```
<!-- endref -->

**Colors**. `Colors` has the named colors of CSS as `Rgba32` values (`Colors.CornflowerBlue`, `Colors.Transparent`), and
`Rgba32.ParseHex` / `TryParseHex` read the hexadecimal notations of CSS (`#RGB`, `#RGBA`, `#RRGGBB`, `#RRGGBBAA`, with or
without the `#`), which `ToHexString` writes back. An `Rgba32` converts implicitly to an `Rgba64`.

**No silent loss**. Converting non-opaque pixels to a format without alpha throws
`UnsupportedImageFeatureException` unless an opaque background is given; fully opaque pixels never need one. `IsOpaque`
(on an image, every frame and the poster, or on one frame) reads the pixels and tells whether every alpha is the
largest value of the pixel format (exactly 1 for floating-point alpha), without allocating; a format without alpha is
always opaque. The controls:

| Loss | Control |
| --- | --- |
| Alpha, when converting or loading into a format without alpha | `PixelConversionOptions.BackgroundColor` (flattened at source precision in the encoded color space) |
| Alpha, when encoding JPEG | `JpegEncoder.BackgroundColor` |
| Alpha, when encoding BMP in any layout but 32-bit, plain Netpbm or a portable bitmap | `BmpEncoder.BackgroundColor`, `PnmEncoder.BackgroundColor` |
| Alpha, when encoding Radiance HDR | `RadianceEncoder.BackgroundColor` (linear-light fractions of one) |
| Gray levels and colors, when encoding a portable bitmap (`PnmPixelLayout.Bitmap`, `.pbm`) | None: pixels that are not exactly black or white are rejected, never thresholded or dithered |
| Partial alpha, when encoding GIF (GIF has one transparent index) | `GifEncoder.AlphaMode`: `Threshold` (default, `AlphaThreshold` 128) or `Flatten` with `BackgroundColor` |
| 16-bit precision, when encoding JPEG, WebP, QOI, BMP or TGA | `AllowBitDepthReduction` on the encoder |
| 16-bit precision, when encoding DPX with 8, 10 or 12-bit components (`DpxEncoder.BitDepth`) | `DpxEncoder.AllowBitDepthReduction` |
| 64-bit floating-point DPX components that single precision does not hold, when decoding | None: they are rejected (`UnsupportedImageFeatureException`), never rounded |
| 16-bit precision, when encoding AVIF or HEIC (at most 12 bits) | `BitDepth` (10 or 12) of `AvifEncoder` or `HeicEncoder`, or `AllowBitDepthReduction` (12 bits) |
| 8-bit precision, when encoding 16-bit BMP (`Bgr565`, `Bgr555`: 5 or 6 bits per channel) | `BmpEncoder.AllowBitDepthReduction` |
| 16-bit precision, when loading or converting | Request the narrower type explicitly (`Load<Rgba32>`, `CloneAs<Gray8>`) |
| Floating-point samples outside the range of the destination (outside [0, 1] for integers, beyond ±65,504 for `RgbaHalf`) | `PixelConversionOptions.OutOfRangeSamples` (`Clip`), or `PixelConversionOptions.ToneMapping` for the highlights; samples that are not numbers are always rejected |
| Floating-point samples, when encoding a format that does not store them (all but OpenEXR, Radiance HDR, PSD, DNG, JPEG XR, DPX, TIFF, DDS and KTX 2.0, and the TIFF palette, bilevel and JPEG settings, DPX with integer components, and DDS and KTX 2.0 with an integer texture format) | `ImageEncoder.FloatingPointConversion`: the options of the reduction to `Rgba64`, after which the rules of the encoder apply (`AllowBitDepthReduction` for an 8-bit format) |
| Float and 16-bit precision, when encoding OpenEXR half samples | `OpenExrEncoder.AllowBitDepthReduction` (with `PixelType = Half`); samples beyond ±65,504 are rejected, after the multiplication of the colors by alpha |
| sRGB-encoded samples, an ICC profile (other than the one made for the chromaticities of a file) or a non-linear CICP description, when encoding OpenEXR (it stores linear light only) | `ImageEncoder.MetadataHandling` (the samples are written as they are), or convert the image to linear light first |
| Negative colors, infinities and samples that are not numbers, when encoding Radiance HDR | None: they are rejected (clamp the colors first); the 8-bit mantissas of RGBE are the format itself, like a lossy compression |
| sRGB-encoded samples, an ICC profile (other than the one made for the primaries of a file) or a non-linear CICP description, when encoding Radiance HDR (it stores linear light only) | `ImageEncoder.MetadataHandling` (the samples are written as they are), or convert the image to linear light first |
| Colors beyond 256 per frame, when encoding GIF | Lossy by design: deterministic quantization (`GifEncoder.Quantization`: `MaxColors`, a fixed `Palette`, `Dithering`), and an opt-in error tolerance for smaller files (`GifEncoder.LossyTolerance`) |
| Colors beyond the palette, when encoding indexed BMP (2, 16 or 256 entries, `MaxColors`, or a fixed palette) | `BmpEncoder.AllowColorReduction` (the same deterministic quantization, `BmpEncoder.Quantization`); an image whose colors fit is always stored exactly |
| Colors beyond 256 (or the fixed palette), or 16-bit samples that 8 bits cannot represent, when encoding indexed PNG (`PngPixelLayout.Indexed`) | `PngEncoder.AllowColorReduction` (the same deterministic quantization, `PngEncoder.Quantization`); without it the image is rejected, never quantized, dithered or rounded |
| Colors beyond a palette, on request | `Quantize` (see [Processing](#processing)) |
| A color profile that cannot label the converted pixels | `PixelConversionOptions.DiscardIncompatibleColorProfile` |
| Metadata the output format cannot store | `ImageEncoder.MetadataHandling` (see [Metadata](#metadata-color-profiles-and-orientation)) |

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvertPrecision;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ConvertToGray16(string inputPath, string outputPath)
{
    using var image = Image.Load<Rgba64>(inputPath);
    image.AutoOrient();
    using var gray = image.CloneAs<Gray16>(new PixelConversionOptions
    {
        BackgroundColor = new Rgba64(65535, 65535, 65535),
        DiscardIncompatibleColorProfile = true,
    });
    gray.Save(outputPath, new PngEncoder());
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ExportJpegFrame;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ExportFrameAsJpeg(string animatedPath, int frameIndex, string jpegPath)
{
    using var animation = Image.Load(animatedPath);

    // The frame is saved as a still image, without copying its pixels
    animation.Frames[frameIndex].Save(jpegPath, new JpegEncoder
    {
        Quality = 85,
        BackgroundColor = new Rgba32(255, 255, 255),
        AllowBitDepthReduction = true,
        MetadataHandling = MetadataHandling.DiscardUnsupported,
    });
}
```
<!-- endref -->

### Processing

In-place extension methods (`ImageProcessingExtensions`), applied to every frame and the poster:
`Crop` (an in-canvas rectangle, never clamped), `AutoCrop` (the detected content), `Resize`, `SeamCarve` (a
content-aware resize, see [Content-aware resize](#content-aware-resize)), `Inpaint` (a mask filled from the pixels
around it, see [Inpainting](#inpainting)), `AddWatermark` (a text drawn once or tiled, see [Watermarks](#watermarks)), `Deskew` and `EstimateSkew` (see the perspective correction below),
`DetectLines` and `DetectCorners` (analyses of one frame, see
[Lines and corners](#lines-and-corners)), `Pad` (a border of a given
width on each side), `ExtendCanvas` (a larger canvas, with the image at one of nine anchors), `Rotate` (exact 90/180/270
permutations, or any angle), `Skew` and `Transform` (an affine or a perspective transformation), `Flip`, `AutoOrient` (all eight EXIF orientations), `Grayscale` (Rec. 709 at storage precision, ties upward; keeps the storage format and
alpha, and rejects incompatible ICC profiles; use `CloneAs<Gray8>` to change the storage), `ApplyColorMatrix` (a new
color for each pixel from its own one: brightness, contrast, saturation, a tint, photo presets, a color blindness
preview), `ReplaceColor` (a new color for the pixels of one color; `PixelMask.FromSimilarColors` selects them instead, see
[Selecting pixels by color](#selecting-pixels-by-color)), `Vignette`, `Glow`, `Pixelate`, `OilPaint` and
`Flatten` (see [Effects](#effects)), `Convolve` (a convolution
matrix), `GaussianBlur`, `BoxBlur`, `MedianBlur`, `PercentileFilter`, `Sharpen` (an unsharp mask), `DetectEdges`,
`BilateralFilter`, `GuidedFilter`, `WienerFilter` and `RadialBlur` (see [Edge-preserving smoothing and radial blurs](#edge-preserving-smoothing-and-radial-blurs)), `WienerDeconvolve`
(a known blur undone, see [Deconvolution](#deconvolution)), `Erode`, `Dilate`,
`MorphologicalOpen`, `MorphologicalClose`, `TopHat` and `BlackHat` (see [Morphology](#morphology)), `CorrectPerspective` (a
quadrilateral straightened into the whole image), `ApplyToneCurve`, `ApplyToneCurves` and `ApplyLut` (gamma, levels,
curves, lookup tables, see [Tone curves and color lookup tables](#tone-curves-and-color-lookup-tables)), `Equalize` and `AutoLevels` (histogram
equalization, CLAHE and contrast stretch, see [Histograms, equalization and auto-levels](#histograms-equalization-and-auto-levels)),
`Quantize` (a reduction to a palette, see [Color reduction](#color-reduction)) and `Threshold` (black and white, with a
global or an adaptive threshold, see [Binarization](#binarization)). `Flip`, `Grayscale`, `ApplyColorMatrix`,
`ReplaceColor`, the effects, `Convolve`, the blurs, `PercentileFilter`, `Sharpen`, `DetectEdges`, the edge-preserving
filters, `RadialBlur`, `WienerDeconvolve`, the morphological filters, the tone curves, `ApplyLut`, `Equalize`, `AutoLevels`, `Quantize` and `Threshold` also exist for one frame. Geometry changes preserve 16-bit precision and alpha, and reconcile the EXIF dimensions,
orientation and thumbnail. `ConvertColorProfile` converts the colors to another ICC profile
(see [Color management](#color-management)).

**Floating-point pixels**. `RgbaFloat` and `RgbaHalf` images accept every processing operation. Crops, rotations, flips,
auto-orient and nearest-neighbor resizes and transformations move the stored bits unchanged, NaN payloads included,
except that a nearest-neighbor resize, as the other filters and for every format, writes the pixels whose alpha is zero as
transparent black (a resize to the current size and a nearest-neighbor transformation keep their hidden colors).
Resize, transformations, convolution and blur use the double-precision filters of the integer formats, with the sample values as working values premultiplied by
alpha: colors are rounded to the nearest float or half but never clamped, so highlights above 1 and negative lobes
survive (a half beyond 65,504 becomes infinite); alpha is clamped to [0, 1], and samples that are not numbers spread to
the pixels whose filters read them. In the `LinearSrgb` working spaces, an image labeled as linear light (the label of a
new floating-point image) is filtered as stored; with another label, every sample must be a number in [0, 1], the
domain of its transfer function, or the operation fails before anything changes, and the filtered light is clipped to
[0, 1] before it is encoded again, as for the integer formats (the ringing of a sharp filter beyond the range is lost).
`Grayscale` stores the Rec. 709 luma of
the stored values, unclamped. `ConvertColorProfile` converts the samples without reducing them to 16 bits, and rejects
colors outside [0, 1] or not numbers, since a profile describes only that range. The auto-crop analysis compares the
values as stored and rejects non-finite samples; the typed `BackgroundColor` of its result is exact, the `Rgba64` one is
clipped. Image comparisons round samples in [0, 1] to 8 or 16 bits and reject any other value instead of clipping it,
unless they compare fractions (`SimilarityPrecision.FloatingPoint`), which accept every finite value.

**Cursor hotspots**. A hotspot (`Frames[i].Metadata.Hotspot`) follows the pixel it designates:
`Crop`, `AutoCrop`, `Pad` and `ExtendCanvas` translate it, `Rotate`, `Flip` and `AutoOrient` permute it exactly, and `Resize` moves it to
`floor(x * newWidth / width)` (and likewise vertically, through the kept region for `Cover`, then by the padding for
`Pad` and `BoxPad`), which is how Windows
scales a cursor: a hotspot in the top-left corner stays there. A rotation by any angle, a skew and a transformation move it
to the pixel that contains the image of the center of its pixel. When that pixel is not part of the result (a crop, an
auto-crop, a `Cover` resize or a transformation that removes it), the operation throws `UnsupportedImageFeatureException` and leaves the image unchanged;
set the hotspot to `null` or to a pixel that is kept first. Pixel-only operations keep it.

**Content-aware crop**. `SuggestCrop(aspectWidth, aspectHeight, options)` changes nothing: it returns the rectangle of an
aspect ratio, as large as the image allows (or `CropSuggestionOptions.Scale` times that), that keeps the most content of
every frame and the poster, to pass to `Crop`. Every pixel gets an integer energy, `CropEnergy.Edges` (the default: the
differences of luma and alpha with its right and lower neighbors, which keep the details and cut flat backgrounds) or
`CropEnergy.Saliency` (the frequency-tuned saliency of Achanta et al. in Oklab: how much the slightly blurred color
stands out from the mean color, which keeps a smooth subject), and a summed-area table finds the rectangle with the
largest total. The totals are exact, so the result is deterministic: equal totals go to the rectangle nearest to the
center, then the topmost, then the leftmost, and an image without detail gets the centered crop. Colors are read
premultiplied by alpha (a transparent background has no content); floating-point samples are clamped to [0, 1] and must
be finite. The table takes 8 bytes per pixel, charged to the image; a crop that is the whole canvas needs no table.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SuggestCrop;format=md-fenced-code-block;dedent=true -->
```csharp
public static Rectangle CropToSquare(string inputPath, string outputPath)
{
    using var photo = Image.Load(inputPath);

    // The largest square that keeps the most detail; CropEnergy.Saliency keeps the colors that stand out instead
    var crop = photo.SuggestCrop(1, 1);
    photo.Crop(crop);
    photo.Save(outputPath);
    return crop;
}
```
<!-- endref -->

**Auto-cropping**. `AutoCrop` removes the uniform background around the content of an image, such as the margin of a
product picture or of a scan, and returns whether the image changed. `AnalyzeAutoCrop` does the detection alone: it
returns an `AutoCropAnalysis` (`Success`, `Bounds`, `BackgroundColor`, `WeightX`, `WeightY`) and never changes the image.
On an `Image<TPixel>` the result is an `AutoCropAnalysis<TPixel>`, whose `BackgroundColor` is a `TPixel` as stored in the
image; on an untyped `Image`, `BackgroundColor` is the same color widened to `Rgba64`. An analysis can be applied later,
or to another image of the same size, with `AutoCrop(analysis, options)`.

- **Background.** The most frequent color of the one-pixel outer border, over every frame and the poster. The border is
  accepted when it has fewer than `ColorThreshold` (default 35) distinct colors, or, for noisy and JPEG backgrounds, when
  at least `BucketThreshold` (unset by default; 0.945 is a good start) of its pixels fall in the same of 11 luma buckets
  as the background. Otherwise the detection is retried once with half the threshold, without the outer 5% of the image
  on each side.
- **Content.** The bounding box of the pixels that are not background, over every frame and the poster, so that an
  animation is cropped consistently. A pixel is background when its luma-weighted color difference from the background
  (`0.2126 |dR| + 0.7152 |dG| + 0.0722 |dB|`) is at most `ColorThreshold` and its alpha difference is below it. Thresholds
  are on the 8-bit scale and comparisons are made at the storage precision. Fully transparent pixels are all equal,
  whatever their hidden color. The box must be at least 3x3 pixels.
- **Padding.** `PaddingX` and `PaddingY` keep a margin, in pixels, made of the original pixels. Where the margin reaches
  outside the canvas, `AutoCropPaddingMode.Expand` (default) enlarges the canvas and fills the new area with the
  background color, and `Contain` clamps the margin to the canvas.
- **Weights.** `AnalyzeWeights` also measures on which side of the canvas the content is heavier (from -1 to 1 on each
  axis) and moves the padded rectangle that way by `padding * weight` pixels.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_AutoCrop;format=md-fenced-code-block;dedent=true -->
```csharp
public static bool TrimBackground(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // The detection works on the stored pixels: apply the EXIF orientation first
    image.AutoOrient();

    // Read-only: the background color and the bounding box of everything else, in every frame
    var options = new AutoCropOptions { PaddingX = 8, PaddingY = 8, BucketThreshold = 0.945 };
    var analysis = image.AnalyzeAutoCrop(options);
    if (!analysis.Success)
        return false; // no uniform border, or no content of at least 3x3 pixels

    // Keeps 8 pixels around the content. Where the canvas is too small for the margin, it is enlarged and filled with
    // the background color (AutoCropPaddingMode.Contain clamps the margin instead)
    var changed = image.AutoCrop(analysis, options);
    image.Save(outputPath);
    return changed;
}
```
<!-- endref -->

**Resizing**. `ResizeOptions` sets the target box and `Mode`: `Contain` (default: fit inside,
never padded), `Cover` (fill exactly, cropped around `Anchor`, one of nine positions), `Stretch`, `Pad` (fit inside like
`Contain`, then pad to exactly the target size with `BackgroundColor`, the image placed at `Anchor`: letterboxing) or
`BoxPad` (like `Pad`, but an image that already fits is only placed on the canvas, never enlarged).
`AllowUpscaling = false` keeps `Contain`, `Pad` and `BoxPad` within the original size ("max") and rejects `Cover`/`Stretch`
enlargements; `AllowDownscaling = false` keeps `Contain` at or above the original size ("min") and rejects the reductions
of the other modes. The padding defaults to transparent black: a format without alpha (`Rgb24`, `Gray8`, `Gray16`)
requires an opaque `BackgroundColor` (`UnsupportedImageFeatureException` otherwise), as do `Pad` and `ExtendCanvas`. A
centered image gets the extra pixel of an odd padding on its right or bottom side. The padding never blends into the
image: its edges are clamped as for any resize, and an image that is not resampled is copied unchanged.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Letterbox;format=md-fenced-code-block;dedent=true -->
```csharp
public static void Letterbox(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // Fits inside 320x240, then pads to exactly 320x240 with black bars, the image centered (ResizeOptions.Anchor).
    // The padding is transparent by default, which a pixel format without alpha (an RGB JPEG) cannot store
    image.Resize(new ResizeOptions(320, 240) { Mode = ResizeMode.Pad, BackgroundColor = new Rgba64(0, 0, 0) });

    // A 4-pixel white frame on every side: 328x248
    image.Pad(4, 4, 4, 4, new Rgba64(65535, 65535, 65535));
    image.Save(outputPath);
}
```
<!-- endref -->

Target sizes are computed with exact rational arithmetic, rounded to nearest (ties up), and are at least 1 pixel. Filters, sampled at
pixel centers with clamped edges, normalized weights, and a support widened when downsampling:

| Filter | Kernel | Radius | Interpolating |
| --- | --- | --- | --- |
| `NearestNeighbor` | the pixel containing the center | - | yes |
| `Box` | average of the pixels whose centers lie in the footprint of the output pixel (exact for integer downscales) | 1/2 | yes |
| `Bilinear` | triangle | 1 | yes |
| `Hermite` | cubic B = 0, C = 0 | 1 | yes |
| `Bicubic` (default) | Catmull-Rom, cubic B = 0, C = 1/2 | 2 | yes |
| `MitchellNetravali` | cubic B = C = 1/3 | 2 | no |
| `Robidoux` | Keys cubic, B = 12 / (19 + 9 sqrt(2)) | 2 | no |
| `RobidouxSharp` | Keys cubic, B = 6 / (13 + 7 sqrt(2)) | 2 | no |
| `Spline` | cubic B-spline, B = 1, C = 0 | 2 | no |
| `Lanczos2`, `Lanczos3`, `Lanczos5`, `Lanczos8` | sinc windowed by sinc, with 2, 3, 5 or 8 lobes | 2, 3, 5, 8 | yes |

The cubics are those of Mitchell and Netravali (SIGGRAPH 1988). A non-interpolating filter also smooths an axis that
keeps its size, for example the width of an image whose height only changes. Away from the edges, every filter gave the
same result as ImageMagick 7.1.2 (`-filter Box`, `Triangle`, `Hermite`, `Catrom`, `Mitchell`, `Robidoux`, `RobidouxSharp`,
`Spline`, `Lanczos2`, `Lanczos` and `Lanczos -define filter:lobes=5` or `8`), within one unit of 16-bit samples; at the
edges, ImageMagick renormalizes the weights of the pixels inside the image instead of repeating the edge pixel.

Colors are filtered premultiplied by alpha, so hidden colors of transparent pixels never bleed (zero alpha becomes
transparent black), and 16-bit images are filtered with 16-bit precision. A frame whose pixels read by the filter are all
opaque is filtered as its colors alone and keeps the maximum alpha: premultiplying by a constant alpha would only add
roundings.

- `ResizeWorkingSpace.Encoded` (default) filters the stored sample values directly, like most image tools.
- `ResizeWorkingSpace.LinearSrgb` converts the samples to linear light before filtering and back afterward (more
  physically correct averages, for example for thin bright lines), with the transfer function of the image: sRGB
  (IEC 61966-2-1) for an untagged image and for an ICC profile recognized as sRGB or sGray; any other profile is
  rejected rather than misinterpreted. No ICC transform is applied in either space: convert such an image first with
  `ConvertColorProfile(IccProfile.Srgb)`. An image with a CICP color description and no ICC profile (an AVIF or JPEG XL
  image, for example) is decoded with the function of its transfer characteristics, whatever its primaries, which do
  not change how light adds up: BT.709, gamma 2.2, PQ, HLG and the other functions of Rec. ITU-T H.273. PQ and HLG
  samples are filtered in the light their function decodes to, relative to its nominal peak, and stay PQ or HLG
  samples. Unspecified transfer characteristics are read as sRGB, linear ones are filtered as stored, and reserved
  ones are rejected. The name of the value is historical.

A resize to the current size leaves the image unchanged. Sums are computed in double precision, every term added with a
fused multiply-add (one rounding per term), and samples are correctly rounded, except for 8-bit images filtered in
`Encoded` space whose pixels read are all opaque (or that have no alpha): those are filtered in fixed point, with
weights of 14 fractional bits that add up to exactly 1, 16-bit intermediate rows and 32-bit sums, which is faster.
About 0.2% of their samples are then one unit off the correctly rounded value, when the exact value is near a rounding
boundary (within 0.1 for reductions of a few times); none is off by more: the headroom of the 16-bit rows and the
rounding errors of the weights are checked for every resize, which keeps double precision when they are too large
(reductions of tens of times and more, such as a photo reduced to one pixel). Results do not depend on the worker count or on SIMD support: the
vectorized and parallel kernels are bit-identical to the scalar reference.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ResizeAnimation;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ResizeAnimation(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);
    image.Resize(new ResizeOptions(320, 240) { Mode = ResizeMode.Contain, Filter = ResamplingFilter.Lanczos3 });

    // Same format as the extension; APNG/GIF timing and play count come from the decoded image
    image.Save(outputPath);
}
```
<!-- endref -->

**Transformations**. `Rotate(degrees)` turns the image by any angle around its center, `Skew(degreesX, degreesY)` leans its vertical and
horizontal lines, and `Transform` applies an `AffineTransform` (any combination of translations, scalings, rotations and
skews) or a `ProjectiveTransform` (the image seen in perspective), in stored-pixel coordinates: the image covers
`[0, width] x [0, height]`. `TransformOptions` chooses:

- `CanvasMode`. `Expand` (default) makes the smallest canvas that holds the whole transformed image and centers the image
  in it (a size within 1e-6 of an integer is that integer); `Keep` keeps the size of the image, and `Explicit` takes
  `CanvasSize`. With `Keep` and `Explicit`, `Transform` applies the transformation as given (what lands outside the canvas
  is cut), and `Rotate` and `Skew` put the center of the image at the center of the canvas.
- `Filter`, the kernels of resizing (bicubic Catmull-Rom by default). Every output pixel takes the source at the point
  its center comes from. Where the transformation shrinks the image along one of its axes, the kernel of that axis is
  widened by the same factor, as when resizing; a rotation or a skew widens nothing, and a perspective widens its kernels
  by 16 at most, near its horizon. Colors are filtered premultiplied by alpha in double precision and rounded once to the
  storage precision, with the rules of resizing (16-bit precision, floating-point samples unclamped). Nearest neighbor
  copies the pixel that contains the point, and the box filter averages the pixels whose centers lie in the footprint
  of the point (the pixel that contains it, when nothing shrinks).
- `BackgroundColor` (transparent black by default): the pixels beyond the edges of the image, filtered like the others,
  so that the edges blend into it, and the canvas the image does not cover. A pixel format without alpha (`Rgb24`,
  `Gray8`, `Gray16`) needs an opaque color when the result shows it; an `UnsupportedImageFeatureException` says so.
- `WorkingSpace`, `Encoded` (default) or `LinearSrgb`, as for resizing.

A transformation that moves every pixel onto a pixel of a canvas it fills exactly, such as `Rotate(90)` or a mirror, is
the exact pixel permutation of `Rotate(RotateMode)` and `Flip`, whatever the filter; one that moves nothing leaves the
image unchanged. CMYK images accept these transformations only. The canvas is checked against the resource limits before
anything is allocated, and a transformation that flattens the image, or a perspective with an `Expand` canvas whose
horizon crosses the image, throws an `ArgumentException`. The pixel aspect ratio is kept, except by the quarter turns
that swap the axes. Results do not depend on the worker count.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Straighten;format=md-fenced-code-block;dedent=true -->
```csharp
public static void Straighten(string inputPath, string outputPath, double degrees)
{
    using var image = Image.Load(inputPath);

    // The canvas grows to hold the whole turned image. A JPEG image has no alpha: the corners need an opaque color
    image.Rotate(degrees, new TransformOptions { Filter = ResamplingFilter.Lanczos3, BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) });
    image.Save(outputPath);
}
```
<!-- endref -->

**Perspective correction**. `CorrectPerspective(topLeft, topRight, bottomRight, bottomLeft, size)` does the same in one
call: the four corners of a quadrilateral of the image (a document, a whiteboard or a painting photographed at an angle,
in stored-pixel coordinates, in order around it) become the corners of an upright canvas of `size`, through the inverse
of `ProjectiveTransform.CreateFromQuadrilateral`, sampled as `Transform` samples. Without a size, the canvas is the
longer of the top and bottom edges by the longer of the left and right edges, rounded, as a scanner app gives it. The
filter, background color and working space come from the `TransformOptions` (their canvas settings are not used).

**Homography estimation**. `ProjectiveTransform.EstimateHomography(source, destination)` fits the homography that maps
each source point onto its destination point (at least four pairs, no three of four points on a line) with the
normalized direct linear transformation (Hartley and Zisserman, algorithm 4.2: centered and scaled points, the
eigenvector of the smallest eigenvalue of `AᵀA` by the cyclic Jacobi method), scaled so that `W` is 1 at the centroid of
the source points; degenerate points throw `ArgumentException`. `EstimateHomographyRobust(source, destination, options)`
runs RANSAC (Fischler and Bolles, 1981): `HomographyRansacOptions.Iterations` samples of four pairs (1,000) drawn by a
xorshift generator seeded by `Seed`, scored by their inliers within `Threshold` (3 pixels; ties by the sum of squared
errors, then the earlier sample), refitted on the inliers; the `HomographyEstimate` gives the `Transform`, the
`Inliers`, their count and their root mean square error. Both are deterministic and feed `Transform` (with
`TransformCanvasMode.Explicit`, the canvas has the coordinates of the destination points). OpenCV's `findHomography`
also refines its result to minimize the reprojection error, which the DLT does not: on noisy points its error is
smaller by up to about 0.1%, and RANSAC finds the same inliers. The matrix maps row vectors: OpenCV's is its transpose.

**Deskew**. `ImageFrame.EstimateSkew(options)` returns the angle of the lines of text of a document, in degrees, positive
when they go down to the right, by projection profiles (Postl 1986, Baird 1987): the luma composited over white, split
by the threshold of Otsu into paper and ink (the smaller class, so light text on dark paper works), the ink counted
along the lines of every multiple of 0.5 degree up to `SkewEstimationOptions.MaxAngle` (15) then of `Precision` (0.05)
near the best one, and the angle of the largest sum of squared counts wins (integer scores, ties to the angle nearest to
0; a frame without contrast gives 0). `Image.Deskew(options, transformOptions)` estimates the skew of the first frame and
rotates every frame by its opposite (`Rotate`, by default on a canvas of the same size with an opaque white background),
transactionally, and returns the angle.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ProcessingExamples.cs;region=Imaging_Deskew;format=md-fenced-code-block;dedent=true -->
```csharp
public static double StraightenScan(string inputPath, string outputPath)
{
    using var scan = Image.Load(inputPath);

    // The angle of the lines of text is estimated, and the page rotated back; the corners it uncovers are white
    var skew = scan.Deskew(new SkewEstimationOptions { MaxAngle = 10 });
    scan.Save(outputPath);
    return skew;
}
```
<!-- endref -->

With `TransformCanvasMode.Expand`, the canvas grows to hold the whole rotated page instead of cutting its corners. The
`TransformOptions` replace the default ones, so set the background too (transparent black by default):

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ProcessingExamples.cs;region=Imaging_DeskewExpand;format=md-fenced-code-block;dedent=true -->
```csharp
public static double StraightenScanWithoutCuttingCorners(string inputPath, string outputPath)
{
    using var scan = Image.Load(inputPath);

    // The canvas grows to hold the whole rotated page; the area around the page is white
    var skew = scan.Deskew(transformOptions: new TransformOptions
    {
        CanvasMode = TransformCanvasMode.Expand,
        BackgroundColor = new Rgba64(65535, 65535, 65535),
    });
    scan.Save(outputPath);
    return skew;
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_CorrectPerspective;format=md-fenced-code-block;dedent=true -->
```csharp
public static Size StraightenDocument(string inputPath, string outputPath, PointD topLeft, PointD topRight, PointD bottomRight, PointD bottomLeft)
{
    using var photo = Image.Load(inputPath);

    // The corners of the page in the photo, in order around it, become the corners of the image: the result is as
    // wide as the longer of the top and bottom edges, and as tall as the longer of the left and right edges. A JPEG
    // photo has no alpha: a corner outside the photo shows an opaque background
    photo.CorrectPerspective(topLeft, topRight, bottomRight, bottomLeft, options: new TransformOptions { BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) });
    photo.Save(outputPath);
    return photo.Size;
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_FlattenPage;format=md-fenced-code-block;dedent=true -->
```csharp
public static void FlattenPage(string inputPath, string outputPath, PointD topLeft, PointD topRight, PointD bottomRight, PointD bottomLeft, Size pageSize)
{
    using var image = Image.Load(inputPath);

    // The page seen in perspective, inverted: from the photo to the page
    var page = new RectangleD(0, 0, pageSize.Width, pageSize.Height);
    var pageToPhoto = ProjectiveTransform.CreateFromQuadrilateral(page, topLeft, topRight, bottomRight, bottomLeft);
    if (!pageToPhoto.TryInvert(out var photoToPage))
        throw new ArgumentException("The corners do not delimit a page.", nameof(topLeft));

    // The canvas is the page: what the photo shows around it is cut
    image.Transform(photoToPage, new TransformOptions { CanvasMode = TransformCanvasMode.Explicit, CanvasSize = pageSize, BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) });
    image.Save(outputPath);
}
```
<!-- endref -->

**Convolution matrices**. `Convolve` replaces every sample by the weighted sum of the same sample
of the neighboring pixels: sharpening, blurring, embossing and edge detection are all matrices. A `ConvolutionKernel`
holds its weights row by row; its anchor, the weight of the pixel itself, is the middle one (`(Width / 2, Height / 2)`,
rounded down, for even dimensions, as SVG's `feConvolveMatrix` and OpenCV's `filter2D`), or `ConvolutionOptions.Anchor`.
It is applied *as written* (the top-left weight multiplies the top-left neighbor; it is not flipped) and the weights are
used as given: divide them by their sum, or set `ConvolutionOptions.Divisor` to it, to keep the overall brightness. Ready-made matrices hold the published coefficients:
`SobelX`/`SobelY`, `ScharrX`/`ScharrY` and `PrewittX`/`PrewittY` (horizontal and vertical gradients, the kernels of
OpenCV's `cv2.Sobel` and `cv2.Scharr`), `Laplacian3x3` and `Laplacian5x5` (those of `cv2.Laplacian` with `ksize` 1 and 5),
`LaplacianOfGaussian` (the classic 5x5 approximation, with the sign of the Laplacian), `Emboss` and `Sharpen3x3`.
`ConvolutionOptions` then chooses:

- `EdgeMode`, the pixels read outside the image: `Clamp` (default, the nearest edge pixel), `Mirror` (the image reflected
  about its border), `Wrap` (the image tiled) or `Zero` (nothing: transparent black).
- `PreserveAlpha`. By default the filter is alpha-aware, like resizing: colors are filtered premultiplied by alpha, alpha
  is filtered too, and a pixel whose alpha becomes zero is transparent black, so hidden colors never bleed. A matrix
  whose weights add up to zero (edge detection) therefore turns every pixel transparent: set `PreserveAlpha = true` to
  filter the colors as stored and leave alpha untouched. Pixel formats without alpha are not concerned.
- `WorkingSpace`: `Encoded` (default) or `LinearSrgb`, with the same meaning and the same ICC profile rule as
  `ResizeWorkingSpace`.
- `Bias`, a value added to every color sum, as a fraction of the range of a color (0 by default; 0.5 adds 127.5 to
  8-bit sums, half of the light in `LinearSrgb`, and 0.5 to floating-point samples). It makes the negative sums of a
  gradient or an emboss visible, darker than mid-gray, instead of clamping them to 0. Alpha never gets it; with the
  alpha-aware filter it is added to the colors once they are divided by the filtered alpha.
- `Divisor` (1 by default), which divides every sum before the bias is added, and `Anchor`, the column and the row of
  the weight of the pixel itself: the `divisor`, `bias`, `targetX` and `targetY` of SVG's `feConvolveMatrix`.

Sums are computed in double precision with fused multiply-adds, at the storage precision (16-bit images are filtered
with 16-bit precision), plus the bias, rounded to nearest (ties up) and clamped to the sample range: negative sums become 0. The image
is rewritten in place, with a scratch of a few rows per worker proportional to the matrix height, charged to the
allocation limit; the pixel format, the size, the frames and the metadata are kept (the EXIF thumbnail, now stale, is
removed). As for resizing, results do not depend on the worker count or on SIMD support. The cost grows with the number
of non-zero weights, except for separable matrices. `ConvolutionKernel.CreateSeparable(rowWeights, columnWeights)`
makes the matrix whose weight at `(x, y)` is `columnWeights[y] * rowWeights[x]`, and a matrix given weight by weight is
recognized as one when every weight is exactly such a product (a box, a binomial, Sobel: `IsSeparable` tells). A
separable matrix is applied in two passes, every row filtered by the row weights and the filtered rows combined by the
column weights, in double precision and rounded once, so that the time grows with the sum of its dimensions instead of
their product: a 15x15 box is several times faster as factors than as a matrix.

`GaussianBlur(sigma)` blurs an image or a frame with a bell curve of standard deviation `sigma` (the radius CSS
gives to a blur is twice the deviation): one separable convolution, each row filtered by a row of `2 ceil(3 sigma) + 1`
weights and the filtered rows by the same weights as a column, so that the time grows with the deviation and not with
its square. Nothing is rounded between the two directions: the result is the one of the matrix of the products of the
weights, rounded once. It takes the edge mode and the working space of a convolution, and follows its rules; an opaque
frame is blurred as its colors alone and keeps the maximum alpha, except with the `Zero` edge mode, which reads
transparent pixels beyond the image. The weights `exp(-i^2 / (2 sigma^2))`, divided by their sum, are computed without
any function of the platform.


<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Convolve;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SharpenAndDetectEdges(string inputPath, string sharpenedPath, string edgesPath)
{
    using var image = Image.Load(inputPath);

    // The matrix is applied as written, row by row; weights that add up to 1 keep the overall brightness
    var sharpen = new ConvolutionKernel(3, 3, [0, -1, 0, -1, 5, -1, 0, -1, 0]);
    using (var sharpened = image.Clone())
    {
        sharpened.Convolve(new ConvolutionOptions(sharpen));
        sharpened.Save(sharpenedPath);
    }

    // Weights that add up to 0 would also filter alpha down to 0 (transparent black): keep the alpha instead, and
    // add half of the range so that negative sums show as darker than mid-gray instead of black
    var options = new ConvolutionOptions(ConvolutionKernel.Laplacian3x3) { PreserveAlpha = true, EdgeMode = ConvolutionEdgeMode.Mirror, Bias = 0.5 };
    image.Convolve(options);
    image.Save(edgesPath);
}
```
<!-- endref -->

**Edge detection**. `DetectEdges(detector, grayscale = true, edgeMode = Clamp)` replaces every frame by its edges, bright
where the colors change and black where they are flat. Every color sample becomes the strength of the edge at its
pixel, computed from the same sample of its neighbors with the ready-made matrices: the magnitude `sqrt(gx² + gy²)` of
the horizontal and vertical gradients (`Sobel`, `Scharr`, `Prewitt`), the largest response of the eight directions of a
compass (`Kirsch`, from `[5, 5, 5; -3, 0, -3; -3, -3, -3]` and its rotations, `Robinson`, from the Sobel matrix and its
rotations), or the absolute value of a Laplacian (`Laplacian3x3`, `Laplacian5x5`, `LaplacianOfGaussian`). The sums and
their combination are computed in double precision and rounded once, so 16-bit samples keep their precision; with the
`Clamp` edge mode, the results are those of OpenCV with `BORDER_REPLICATE` (`cv2.magnitude` of two `cv2.Sobel` or
`cv2.Scharr` gradients, the absolute value of `cv2.Laplacian`), rounded. `grayscale` converts every frame to grayscale
first, as `Grayscale` does, which gives white edges on black; without it, every color has its own edges. Colors are
filtered as stored and alpha is kept, as with `PreserveAlpha`. Floating-point samples are not clamped. The edge mode
`Clamp` finds no edge along the border of the image; `Zero` reads black beyond it. `DetectCannyEdges(CannyEdgeOptions)`
finds the edges themselves, lines one pixel wide, white on black: the luminance is blurred (`Sigma`, 1 by default),
its Sobel gradient is thinned by non-maximum suppression, and the gradients above `HighThreshold` (0.2 of the range by
default) are kept with those above `LowThreshold` (0.1) connected to them (hysteresis). Without blur, the edges of an
8-bit grayscale image are those of OpenCV's `cv2.Canny` with `L2gradient=True` and the thresholds times 255.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DetectEdges;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DetectEdges(string inputPath, string edgesPath)
{
    using var image = Image.Load(inputPath);

    // White edges on black, computed on the brightness (grayscale: false keeps the edges of every color); alpha is kept
    image.DetectEdges(EdgeDetector.Sobel);
    image.Save(edgesPath);
}
```
<!-- endref -->

`BoxBlur(radius)` replaces every sample by the mean of the same sample of the `(2 radius + 1)^2` pixels of the square
around it, in a time per pixel that does not depend on the radius while the square fits in the frame: the sums of the
rows, then of the columns, are computed by blocks of `2 radius + 1` values at fixed positions, three additions per sample
and no subtraction (a sample that is not a number or an infinity only reaches the squares that contain it), and divided
once. A larger square also adds the pixels that the edge mode repeats beyond the frame, one by one: each row and each
column costs a time proportional to the radius, not to its square (each row of a frame no taller than the radius is
summed once). It takes the edge mode
and the working space of a convolution and follows its rules, like `GaussianBlur`; the scratch holds about three times
the radius rows of double-precision samples per worker.

`Sharpen(sigma, amount = 1, threshold = 0)` is an unsharp mask: every sample `o` whose Gaussian blur of deviation
`sigma` is `b` (the blur of `GaussianBlur`) becomes `o + amount (o - b)`, which raises the contrast of the details
smaller than the blur, unless `|o - b|` is less than `threshold` times the range of the sample, so that flat areas and
their noise stay as they are. The samples are those of the blur (premultiplied colors and alpha, or linear light),
rounded once and clamped (ringing beyond black and white is clipped, except for the colors of floating-point samples);
an opaque frame keeps its alpha.

**Motion blur**. `ConvolutionKernel.CreateMotionBlur(length, degrees)` is the matrix of a straight segment of `length`
pixels through the center, at `degrees` from the horizontal (clockwise, as `Rotate`), for `Convolve`: each pixel weighs
the length of the segment inside its square, divided by the length, so a horizontal segment of 5 pixels is the row
`[1, 1, 1, 1, 1] / 5` and the brightness is kept. It is centered, so the blurred image does not move.

`MedianBlur(radius)` replaces every sample by the median of the same sample of the square of side `2 radius + 1` around
it: isolated specks disappear and edges stay sharp. Every sample, alpha included, is filtered on its own as stored;
nothing is computed or rounded, and there is no working space (a transfer function keeps the order of the samples).
Floating-point samples are ordered as numbers, `-0` below `+0`, and every sample that is not a number above the
infinities (it comes back with a positive sign). The samples are counted in histograms, and the time per pixel grows
with the radius. For `RgbaFloat` samples, a second histogram counts the samples whose 16 high bits are those of the
median: it is rebuilt from the whole window, a cost that grows with the square of the radius, each time the median
moves to other high bits (for samples between 0.5 and 1, these groups span 1/256). With a radius of 1, the 9
`RgbaFloat` samples of each window are sorted. `PercentileFilter(radius, percentile)` keeps another rank of the same
histograms: the sample of rank `floor(n * percentile / 100)` (from 0, and `n - 1` for 100) of the `n` samples of the
square, the rank of SciPy's `ndimage.percentile_filter`, so 0 is the minimum, 50 the median and 100 the maximum.

The box blur and the median give the samples of `cv2.blur` and `cv2.medianBlur` of OpenCV for the same edges, and the
unsharp mask those of the same formula over `cv2.GaussianBlur` (the tests keep some of them). ImageMagick 7.1 agrees
within a few units: its `-statistic Mean` is one unit off for about half of the samples, and its `-unsharp` samples
the Gaussian in another way, a difference that the amount magnifies (up to 3 units for a deviation of 1 and an amount
of 1).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_BlurAndSharpen;format=md-fenced-code-block;dedent=true -->
```csharp
public static void CleanUpScan(string inputPath, string cleanedPath, string backgroundPath)
{
    using var image = Image.Load(inputPath);

    // The median of every 3x3 square removes isolated specks and keeps edges. The unsharp mask then adds half the
    // difference from a Gaussian blur of deviation 1.5, except where it is under 2% of the range: flat paper stays flat
    image.MedianBlur(1);
    image.Sharpen(1.5, amount: 0.5, threshold: 0.02);
    image.Save(cleanedPath);

    // A box blur costs the same whatever its radius; a separable matrix is applied to the rows, then to the columns
    image.BoxBlur(25, ConvolutionEdgeMode.Mirror);
    image.Convolve(new ConvolutionOptions(ConvolutionKernel.CreateSeparable([0.25, 0.5, 0.25], [0.25, 0.5, 0.25])));
    image.Save(backgroundPath);
}
```
<!-- endref -->

**Replacing a color**. `ReplaceColor(color, replacement, tolerance)` gives `replacement` to every pixel whose color is
`color`, or within `tolerance` of it (a fraction of the range of a sample, from 0 to 1, rounded to 16-bit steps): a
plain background made transparent, a color of a logo changed. Each pixel is read as a 16-bit color (8-bit and 16-bit
samples exactly, a gray level as its three colors, an opaque alpha for a format without alpha), and each of its four
samples, alpha included, must be within the tolerance; `1 / 255` accepts one 8-bit level on each side. The
replacement is converted to the pixel format as a drawn color is. The comparison is made on integers, the same on
every platform, and no color profile is applied.

**Color matrices**. `ApplyColorMatrix` gives each pixel a color computed from its own one, by a `ColorMatrix`: four
rows, for the red, the green, the blue and the alpha of the result, of five coefficients, for the red, the green, the
blue and the alpha of the pixel and for a constant (`R' = m00 R + m01 G + m02 B + m03 A + m04`, with the samples as
fractions of one and straight alpha). This is the matrix of the `feColorMatrix` filter of SVG. The ready-made ones are
the filter functions of CSS, with the matrices of the W3C: `CreateBrightness`, `CreateContrast`, `CreateSaturation`,
`CreateHueRotation`, `CreateGrayscale`, `CreateSepia`, `CreateInvert` and `CreateOpacity`; `CreateTint` gives every
pixel one color and keeps its alpha (an icon drawn in another color), and `CreateDuotone` the color between two inks
that its gray level says. `Then` makes one matrix of two: the colors are computed once, and are not rounded or clamped
in between.

The matrix is applied to the stored sample values, at their precision: a sample of the result is
`floor(m0 R + m1 G + m2 B + m3 A + m4 M + 1/2 + 2^-20)` with `M` the largest sample value, the terms added in that
order in double precision, kept between 0 and `M`. Only multiplications and additions are involved, so the result is
the same on every platform, and `CreateGrayscale()` gives the pixels of `Grayscale`, bit for bit. A pixel format
without alpha has an alpha of `M` and gets the color of the result over black; a grayscale format has its gray level
as red, green and blue and gets the Rec. 709 luma of the result. No color profile is applied. In a drawing,
`canvas.Filter` applies a matrix to what a callback draws and `canvas.FilterBackdrop` to a part of what is already
drawn (see [Drawing](#drawing)).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ColorMatrix;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ApplyColorFilters(string photoPath, string iconPath, string outputPath)
{
    using var photo = Image.Load(photoPath);
    using var icon = Image.Load(iconPath);

    // Matrices are immutable: create them once. Two matrices become one, which is applied once per pixel
    var warm = ColorMatrix.CreateSaturation(0.6).Then(ColorMatrix.CreateSepia(0.4)).Then(ColorMatrix.CreateContrast(1.1));
    var dim = ColorMatrix.CreateBrightness(0.5);
    var accent = ColorMatrix.CreateTint(Colors.Gold);

    // The whole image, every frame of it
    photo.ApplyColorMatrix(warm);

    photo.Draw(canvas =>
    {
        // What is already drawn, inside a clip: the lower third of the photo is darker
        var band = new Rectangle(0, canvas.Height * 2 / 3, canvas.Width, canvas.Height - (canvas.Height * 2 / 3));
        canvas.Clip(band, clipped => clipped.FilterBackdrop(dim));

        // What a callback draws: the icon keeps its shape and its transparency, and gets one color
        canvas.Filter(accent, tinted => tinted.DrawImage(icon.Frames[0], new PointD(8, band.Y + 8)));
    });

    photo.Save(outputPath);
}
```
<!-- endref -->

#### Content-aware resize

`SeamCarve(width, height, options)` resizes every frame and the poster by seam carving (Avidan and Shamir, 2007): it
removes, or duplicates, the connected paths of one pixel per row (vertical seams, for the width) or per column
(horizontal seams, for the height) whose removal brings together the least different pixels, the forward energy of
Rubinstein, Shamir and Avidan (2008) on the Rec. 709 luma premultiplied by alpha and on the alpha, at the storage
precision. The width changes first, then the height. An enlargement duplicates the seams a reduction would remove, at
most half of the current size at a time, each new pixel blended from the seam pixel and its neighbor (premultiplied by
alpha, in single precision); the other pixels keep their stored values. The seams are computed once from the energies of
every frame and the poster, so an animation stays aligned, and a cursor hotspot follows its pixel (the operation fails
when a seam removes it). `SeamCarvingOptions.ProtectedRegion` and `RemovedRegion` are `PixelMask`s of the size of the
image: a seam is compared by the protected pixels minus the pixels to remove it crosses, then by its energy. Costs are
integers and ties go to the straight path, then the left, then the right, and to the leftmost seam, so the result is the
same on every platform. The time is the number of seams times the number of pixels and frames; the working memory
(per pixel, 2 bytes per frame, 4 with transparency, and 2 for the search; more to enlarge, and a copy of a frame when both
sides change) is charged to the image, and the operation is transactional.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ProcessingExamples.cs;region=Imaging_SeamCarve;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ResizeToBanner(string inputPath, string outputPath, Rectangle face)
{
    using var image = Image.Load(inputPath);

    // Half as wide: the seams of least detail are removed, and never through the face while another seam remains
    var protectedRegion = new PixelMask(image.Size);
    protectedRegion.Fill(face);
    image.SeamCarve(image.Width / 2, image.Height, new SeamCarvingOptions { ProtectedRegion = protectedRegion });
    image.Save(outputPath);
}
```
<!-- endref -->

#### Inpainting

`Inpaint(mask, options)` fills the pixels of a `PixelMask` (the size of the image, at least one pixel left out) of every
frame and the poster from the pixels around them, with the fast marching method of Telea (2004): the pixels of the mask
are filled in the order of their distance to its boundary (the eikonal equation on the pixel grid, with a heap ordered
by distance then pixel index), each one the weighted mean of the first-order extrapolations `I(q) + ∇I(q) · (p - q)` of
the known or filled pixels within `InpaintingOptions.Radius` (1 to 64, default 5), weighted by their alignment with
the direction of the front, the inverse square of their distance and their difference of distance to the boundary.
Colors are filled premultiplied by alpha, in double precision, each channel clamped to the range of the pixels it comes
from; the pixels outside the mask keep their stored values. The result is the same on every platform. It suits thin
and small regions (scratches, text, small objects) and blurs the texture of large ones, which it does not reconstruct.
The working memory (49 bytes per pixel of the bounding box of the mask extended by the radius plus one, and the new
frames) is charged to the image, and the operation is transactional. OpenCV's `INPAINT_TELEA` normalizes the gradient term to a unit vector, which the paper does
not: its fills differ, by a level or two even on a linear ramp, which this method reproduces. `PixelMask.FromFrame` reads a mask from the light pixels of a frame (luma times alpha at
least half, alpha for `A8`).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ProcessingExamples.cs;region=Imaging_Inpaint;format=md-fenced-code-block;dedent=true -->
```csharp
public static void RemoveScratches(string photoPath, string maskPath, string outputPath)
{
    using var photo = Image.Load(photoPath);

    // The mask is painted in white on black, at the size of the photo
    PixelMask mask;
    using (var maskImage = Image.Load(maskPath))
    {
        mask = PixelMask.FromFrame(maskImage.Frames[0]);
    }

    // The pixels of the mask are filled from the pixels around them; a larger radius gives smoother fills
    photo.Inpaint(mask, new InpaintingOptions { Radius = 4 });
    photo.Save(outputPath);
}
```
<!-- endref -->

#### Selecting pixels by color

`PixelMask.FromSimilarColors(frame, seed, options)` is the magic wand of image editors: a `PixelMask` of the pixels of a
frame whose 16-bit color is within `ColorSelectionOptions.Tolerance` (0 to 1, default 0) of the color of the seed pixel,
sample by sample and alpha included, the comparison of `ReplaceColor`. With `Contiguous` (the default), only the pixels
connected to the seed through such pixels are selected, by their sides (`PixelConnectivity.Four`, the default) or also
by their corners (`PixelConnectivity.Eight`); otherwise, every such pixel of the frame. The seed is always selected, the
frame is not changed, floating-point samples must be in [0, 1], CMYK frames are rejected, and the result is the same on
every platform. Masks of the same size combine in place (`UnionWith`, `IntersectWith`, `ExceptWith`,
`SymmetricExceptWith`, `Invert`, `Clone`). `PixelMask.ToImage()` gives an `A8` image of the mask (255 for its pixels, 0
for the others), which the drawing layers apply to an image (`CompositeMode.DestinationIn` keeps the selection,
`DestinationOut` erases it, `DrawingCanvas.Mask` draws inside it); blur it to soften the edges. A mask holds one bit per
pixel and a contiguous selection a second mask and the runs it has yet to visit, in memory of their own, not charged to
an image.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ProcessingExamples.cs;region=Imaging_RemoveBackground;format=md-fenced-code-block;dedent=true -->
```csharp
public static void RemoveBackground(string photoPath, string outputPath)
{
    using var photo = Image.Load(photoPath);
    var frame = photo.Frames[0];

    // The magic wand: the pixels connected to a corner whose samples are within 8% of the color of that corner
    var options = new ColorSelectionOptions { Tolerance = 0.08 };
    var background = PixelMask.FromSimilarColors(frame, new Point(0, 0), options);
    background.UnionWith(PixelMask.FromSimilarColors(frame, new Point(photo.Width - 1, photo.Height - 1), options));

    // The selection as an alpha image, blurred to soften its edges
    using var mask = background.ToImage();
    mask.GaussianBlur(1);

    // A copy with alpha, where the mask erases what it covers
    using var cutout = photo.CloneAs<Rgba32>();
    cutout.Draw(canvas => canvas.Layer(1, layer => layer.DrawImage(mask.Frames[0], new PointD(0, 0)), CompositeMode.DestinationOut));
    cutout.Save(outputPath);
}
```
<!-- endref -->

#### Watermarks

`AddWatermark(text, options)` draws a text on every frame and the poster: once, in the center, in a corner or against an
edge (`WatermarkPosition`, at `Margin` pixels from the edges), or repeated across the image (`IsTiled`, in rows offset by
half a copy, drawn once in a `PatternBrush`). `ImageWatermarkOptions` takes the fonts (the library never picks one); by
default the text is gray at 30% opacity, along the diagonal of the image and fitted to 80% of it when centered, and
horizontal and a twentieth of the diagonal of the image tall when placed against an edge. The text is placed by the box of
its turned ink. A character in none of the fonts throws an `ArgumentException` before any pixel changes.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/GuideExamples.cs;region=Imaging_AddTiledWatermark;format=md-fenced-code-block;dedent=true -->
```csharp
public static void AddTiledWatermark(string fontPath, string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);
    var options = new ImageWatermarkOptions(Font.Load(fontPath))
    {
        IsTiled = true,
        FontSize = image.Width / 12.0,
        Rotation = 30,
        Color = new Rgba32(255, 255, 255),
        Opacity = 0.35,
    };

    // Rows of copies cover the image, each one offset by half a copy: the text cannot be cropped out
    image.AddWatermark("CONFIDENTIAL", options);
    image.Save(outputPath);
}
```
<!-- endref -->

#### Lines and corners

`ImageFrame.DetectLines(options)` returns the straight lines of a frame by the Hough transform (Duda and Hart, 1972): the
Canny edges of the frame (`HoughLineOptions.EdgeOptions`) vote, at their pixel index, for the lines `ρ = x cos θ + y sin
θ` at the angles `θ` from 0 to 180 degrees by `AngleStep` within 30 degrees of the sector of their gradient (O'Gorman
and Clowes, 1976; sines and cosines that do not depend on the platform) and the distances rounded to `DistanceStep`; a line is a peak of the votes, with at least `MinVotes` (a quarter of the smaller side by
default; among equal votes, the smaller sum of rounding residuals of the votes wins), the lines are sorted by votes
(ties by residuals, angle, then distance), and of two lines within both `MinAngleSeparation` and `MinDistanceSeparation` (5 degrees and 5 pixels) the
first is kept, up to `MaxLines` (32). A `HoughLine` (`Angle`, `Distance` in the coordinates of the pixel centers,
`Votes`, `Slope`) is infinite. `ImageFrame.DetectCorners(options)` returns the corners of the luma premultiplied by
alpha, by `CornerDetectionMethod.Harris` (`det(M) - k trace(M)²` of the structure tensor of the Sobel gradients in a
Gaussian window of `Sigma`, `HarrisK` 0.04), `ShiTomasi` (its smaller eigenvalue) or `Fast` (FAST-9 of Rosten and
Drummond: 9 contiguous pixels of the circle of 16 brighter or darker than the center by `FastThreshold`); a corner is a
local maximum above `ResponseThreshold` times the strongest response (or a FAST corner), and the strongest are kept at
least `MinDistance` apart, up to `MaxCorners`, sorted by response, then row, then column. Both are deterministic, read
one frame without changing it, and charge their working memory to the image. Compared with OpenCV: the distances of
`HoughLines` are for the pixel indices, `(cos θ + sin θ) / 2` less, and its angles in radians; the Harris response of
`cornerHarris` (aperture 3) is 16 times this one with equal windows, and its box of `blockSize` 3 is closest to a
`Sigma` of 0.8; `FAST` with the threshold `t` tests the same pixels as a `FastThreshold` of `(t + 0.5) / 255`, but
scores them differently, so its non-maximum suppression keeps other pixels of a cluster.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ProcessingExamples.cs;region=Imaging_DetectLines;format=md-fenced-code-block;dedent=true -->
```csharp
public static IReadOnlyList<HoughLine> FindStraightLines(string inputPath)
{
    using var photo = Image.Load(inputPath);

    // The 8 strongest lines of the first frame: x cos(Angle) + y sin(Angle) = Distance, in pixels
    var lines = photo.Frames[0].DetectLines(new HoughLineOptions { MaxLines = 8 });
    foreach (var line in lines)
    {
        Console.WriteLine($"{line.Slope:F1} degrees from horizontal, {line.Votes} edge pixels");
    }

    return lines;
}
```
<!-- endref -->

#### Effects

The effects are of two kinds. The **color effects** are color matrices (`ColorMatrix`, applied by `ApplyColorMatrix`):
each pixel gets a color computed from its own one only, with the arithmetic of **Color matrices** above, and they
combine with `Then` and with the other matrices.

| Color effect (matrix) | What it does | Source of the coefficients |
| --- | --- | --- |
| `ColorMatrix.Polaroid` | The cool, saturated look of an instant photograph | `polaroid()` of the `ColorMatrixFilter` of PixiJS 8.6.6 |
| `ColorMatrix.Kodachrome` | The warm contrast of a Kodachrome slide | `kodachrome()` of the `ColorMatrixFilter` of PixiJS 8.6.6 (constants divided by 255) |
| `ColorMatrix.Lomograph` | The strong, shifted tones of a Lomography camera | `Lomograph` of ImageProcessor |
| `ColorMatrix.BlackWhite` | High-contrast black and white: `1.5 (R + G + B) - 1` | `BlackWhite` of ImageProcessor |
| `ColorMatrix.CreateLightness(amount)` | Adds `amount` (-1 to 1) to every color | The `linear` function of `feComponentTransfer` (SVG), slope 1 |
| `ColorMatrix.CreateColorBlindness(type)` | The colors as seen with protanopia, deuteranopia, tritanopia or the anomalies of the same cones (severity 0.5, or any severity with the second argument) | Table 1 of Machado, Oliveira and Fernandes, IEEE TVCG 15(6), 2009, interpolated between its severities |

The color blindness matrices are defined on linear RGB: they are exact on a linear-light `RgbaFloat` image, and an
approximation on sRGB-encoded samples, which is how most simulators apply them.

The **spatial effects** are operations of their own, which read the neighbors of a pixel or its position:

| Spatial effect | What it does |
| --- | --- |
| `Vignette(color, radiusX, radiusY, rectangle)` | An elliptic radial gradient, transparent at the center of the rectangle (the canvas by default) and `color` on the ellipse of half-axes `radiusX` and `radiusY` and beyond |
| `Glow(color, radiusX, radiusY, rectangle)` | The opposite gradient: `color` at the center, transparent on the ellipse and beyond |
| `Pixelate(size)` | Every block of `size` by `size` pixels from the top-left corner gets the mean of its pixels (smaller blocks on the right and bottom edges) |
| `OilPaint(levels, radius)` | Every pixel gets the mean of the pixels of the square of side `2 radius + 1` around it whose intensity level (the Rec. 709 luma over black, cut into `levels` levels) is the most frequent there |
| `Flatten(backgroundColor)` | Every pixel is composited over an opaque color and becomes opaque; the pixel format is kept |

The vignette and the glow are drawn on the image with `CompositeMode.SourceAtop`: the alpha of every pixel is kept,
and a transparent pixel stays transparent (draw a `RadialGradientBrush` with the canvas to paint those too). Their
arithmetic is the one of the drawings. The means of `Pixelate` and `OilPaint` are alpha-aware: colors are averaged
premultiplied by their alpha, so the hidden color of a transparent pixel takes no part, and they are computed on the
stored samples in double precision and rounded once, as the blurs do (floating-point samples are not clamped). The
oil painting moves its window by one column at a time for the integer formats, whose sums are exact, so its time per
pixel grows with the radius; for `RgbaFloat` and `RgbaHalf` it grows with its square. `Flatten` uses the formulas of a
conversion to a format without alpha with `PixelConversionOptions.BackgroundColor`: a flattened `Rgba32` image converted
to `Rgb24` is that conversion, bit for bit, and a format without alpha is left as it is. `Pixelate`, `OilPaint` and
`Flatten` split the rows of a frame of at least 65,536 pixels between up to `ImageConfiguration.MaxDegreeOfParallelism`
workers, with identical results: a band of the pixelation starts on a row of blocks, and a band of the oil painting is
at least as tall as its window and reads the rows around it from a copy taken before any row changes. With 8 workers,
`OilPaint(levels: 20, radius: 5)` on a 3840x2160 photograph is 5 times faster (350 ms to 70 ms, Apple M5 Pro).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Effects;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ApplyPhotoEffects(string photoPath, string outputDirectory)
{
    using var photo = Image.Load(photoPath);

    // A preset matrix, then the dark corners of an old lens: with the half-diagonal as radius, the corners get the
    // whole color and the center none of it
    using (var lomo = photo.Clone())
    {
        lomo.ApplyColorMatrix(ColorMatrix.Lomograph);
        var halfDiagonal = Math.Sqrt((lomo.Width * lomo.Width) + (lomo.Height * lomo.Height)) / 2;
        lomo.Vignette(Colors.Black, halfDiagonal, halfDiagonal);
        lomo.Save(Path.Combine(outputDirectory, "lomo.png"));
    }

    // Spatial effects: blocks of 8x8 pixels, and brush strokes of 7x7 pixels with 20 levels of intensity
    using (var mosaic = photo.Clone())
    {
        mosaic.Pixelate(8);
        mosaic.Save(Path.Combine(outputDirectory, "mosaic.png"));
    }

    using (var painting = photo.Clone())
    {
        painting.OilPaint(levels: 20, radius: 3);
        painting.Save(Path.Combine(outputDirectory, "painting.png"));
    }

    // The colors as a person without green cones sees them
    using (var preview = photo.Clone())
    {
        preview.ApplyColorMatrix(ColorMatrix.CreateColorBlindness(ColorBlindnessType.Deuteranopia));
        preview.Save(Path.Combine(outputDirectory, "deuteranopia.png"));
    }

    // Transparent pixels composited onto white: every pixel is opaque, and the image keeps its pixel format
    photo.Flatten(Colors.White);
    photo.Save(Path.Combine(outputDirectory, "flattened.png"));
}
```
<!-- endref -->

#### Edge-preserving smoothing and radial blurs

`BilateralFilter(radius, spatialSigma, rangeSigma)`, `GuidedFilter(radius, epsilon)` and
`WienerFilter(radius, noiseVariance)` smooth noise and fine texture
and keep the edges, where a blur would soften them:

- the bilateral filter (Tomasi and Manduchi) replaces every pixel by a mean of the disk of `radius` around it
  (`dx² + dy² ≤ radius²`), each neighbor weighted by `exp(-d² / (2 spatialSigma²))` for its distance and
  `exp(-δ² / (2 rangeSigma²))` for its difference `δ`, the root mean square of the differences of the color samples as
  fractions of their range (with the alpha difference added in quadrature). `rangeSigma = 0.1` smooths differences of
  about 25 levels of 255. On gray images this is OpenCV's `cv2.bilateralFilter(src, 2 radius + 1, rangeSigma × 255,
  spatialSigma)`, sample for sample; for colors, OpenCV adds the absolute differences of the three samples instead of
  their root mean square. The time per pixel grows with the area of the disk (`radius` at most 100);
- the guided filter (He, Sun and Tang, 2010) uses the image as its own guide: in every window of `(2 radius + 1)²` pixels
  each sample is approached by a linear function of the colors (their 3x3 covariance for color images, the gray level
  otherwise), regularized by `epsilon`, a squared fraction of the range (0.01 flattens variations of about 0.1, 25
  levels of 255), and every pixel takes the mean of the functions of its windows. It takes a constant time per pixel
  whatever the radius, and gives OpenCV's `cv2.ximgproc.guidedFilter(image, image, radius, epsilon × 255²)` on 8-bit
  samples with the `Mirror` edge mode (OpenCV reflects). The result can overshoot a little at edges: integer samples are
  clamped, floating-point colors are not.
- the adaptive Wiener filter `WienerFilter(radius, noiseVariance)` (Lim, 1990) moves every sample `x` toward the mean `μ`
  of its window of `(2 radius + 1)²` pixels: it becomes `x - min(ν² / σ², 1) (x - μ)`, where `σ²` is the variance of the
  window and `ν²` that of the noise, a squared fraction of the range (`(4 / 255)²` for a deviation of 4 levels of 255).
  Without `noiseVariance`, the noise of each sample of each frame is estimated as the mean variance of its windows (the
  finite ones). Each sample is filtered alone, every result lies between the sample and its window mean, and a noise of
  0 changes nothing. With the `Zero` edge mode it gives MATLAB's `wiener2(image, [2 radius + 1, 2 radius + 1], noise)`
  and SciPy's `scipy.signal.wiener`, which pad with zeros. It takes a constant time per pixel whatever the radius (at
  most 1000), with a second pass to estimate the noise.

`RadialBlur(options)` blurs along lines through a center (`RadialBlurKind.Zoom`: the streaks of a zoom during the
exposure) or circles around it (`RadialBlurKind.Spin`: a rotation): every pixel becomes the mean of bilinear samples,
evenly spaced at most one pixel apart (up to `MaxSampleCount`, 64 by default), along a segment or an arc centered on the
pixel, whose length is `Amount` times its distance to the center (zoom) or `Amount` degrees (spin). The center, in
stored-pixel coordinates, may be outside the image, and the center pixel keeps its value.

The four filters work like the convolutions: colors premultiplied by alpha, alpha filtered too (the hidden color of a
transparent pixel never spreads), the edge modes of the convolutions, 16-bit precision kept, floating-point samples not
clipped, and `RadialBlurOptions.WorkingSpace` can average linear light. Each frame is copied as single-precision working
samples (4 bytes per sample; the guided filter also keeps up to 64 bytes of coefficients per pixel and `2 radius + 3`
rows of window sums), charged to the image before any pixel changes. The bilateral filter and the radial blur split
frames of at least 65,536 pixels between up to `MaxDegreeOfParallelism` workers, with the same result; the guided and the
adaptive Wiener filters run on the calling thread.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_EdgePreservingSmoothing;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DenoisePhoto(string inputPath, string outputPath)
{
    using var photo = Image.Load(inputPath);

    // The bilateral filter averages the pixels of a disk of radius 4 whose colors differ by less than about 8% of the
    // range (20 levels of 255): noise is smoothed, edges are not
    photo.BilateralFilter(radius: 4, spatialSigma: 2, rangeSigma: 0.08);

    // The guided filter flattens what varies less than √epsilon (here 5%) in windows of 17x17 pixels, in a constant
    // time per pixel whatever the radius
    photo.GuidedFilter(radius: 8, epsilon: 0.0025);
    photo.Save(outputPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_WienerFilter;format=md-fenced-code-block;dedent=true -->
```csharp
public static void RemoveSensorNoise(string inputPath, string outputPath, string scanPath, string cleanScanPath)
{
    // Without a noise variance, the filter estimates it as the mean variance of the 5x5 windows, then smooths the
    // windows that vary no more than the noise and keeps those that vary more: edges and texture
    using (var photo = Image.Load(inputPath))
    {
        photo.WienerFilter(radius: 2);
        photo.Save(outputPath);
    }

    // A known noise: a standard deviation of 4 levels of 255 is a variance of (4 / 255)², as a squared fraction of the range
    using var scan = Image.Load(scanPath);
    scan.WienerFilter(radius: 3, noiseVariance: (4 / 255.0) * (4 / 255.0));
    scan.Save(cleanScanPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_RadialBlur;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ZoomBurst(string inputPath, string outputPath)
{
    using var photo = Image.Load(inputPath);

    // Every pixel is blurred toward the center over 20% of its distance to the center; a spin blur
    // (RadialBlurKind.Spin) turns around the center by an angle instead
    var center = new PointD(photo.Width / 2.0, photo.Height / 2.0);
    photo.RadialBlur(new RadialBlurOptions(RadialBlurKind.Zoom, center, amount: 0.2));
    photo.Save(outputPath);
}
```
<!-- endref -->

#### Deconvolution

`WienerDeconvolve(options)` undoes a known blur: a camera shake (`ConvolutionKernel.CreateMotionBlur`), a soft focus
(`ConvolutionKernel.CreateGaussianBlur`, the matrix of `GaussianBlur`), or any blur a `ConvolutionKernel` describes,
applied as `Convolve` applies it (not flipped, the middle weight on the pixel itself). Every frequency `u` of the frame
(its two-dimensional discrete Fourier transform) is multiplied by `conj(H(u)) / (|H(u)|² + K)`, where `H(u)` is the gain
of the blur and `K` is `WienerDeconvolutionOptions.NoiseToSignalRatio` (at least 1e-12): the frequencies the blur kept
are restored, those it erased stay attenuated instead of amplifying the noise. This is MATLAB's `deconvwnr` with a scalar
noise-to-signal ratio; the mean of the frame is multiplied by `1 / (1 + K)` for a kernel whose weights add up to 1.

- `EdgeMode` says what the blur read beyond the edges. With `Wrap`, the transform covers the frame exactly and the result
  is the exact inverse of a convolution with wrapped edges. With `Clamp` and `Mirror`, the frame is extended by the edge
  mode over the radius of the kernel and its two ends are joined by a linear ramp at least `max(2 radius, 8)` pixels long,
  so that no step rings across the frame; `Zero` extends it with transparent black, for content whose blur lies inside
  the frame. Pixels near the edges are less accurate than inside.
- Colors are deconvolved premultiplied by alpha and alpha too, as for `Convolve`; 16-bit samples keep their precision,
  floating-point samples are not clipped (beyond the single-precision range, they are clamped to it), and a sample that
  is not finite reads as 0 and keeps its value. `WorkingSpace` can deconvolve linear light.
- The transforms are mixed-radix (2, 3, 4 and 5) on a plane rounded up to such a length, or Bluestein's algorithm for
  the exact size of a wrapped frame; the time grows with `N M log(N M)` whatever the size of the kernel. The working copy
  (4 bytes per sample), the plane (16 bytes per pixel of the plane) and, for a kernel that is not separable, its transfer
  (8 bytes per pixel of the plane) are charged to the image before any pixel changes. The arithmetic is scalar and the
  sines and cosines do not come from the platform, so the result is the same everywhere. The frames are deconvolved on
  the calling thread.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Deblur;format=md-fenced-code-block;dedent=true -->
```csharp
public static void Deblur(string shakenPath, string softPath, string outputDirectory)
{
    // The camera moved 12 pixels at 20 degrees while the shutter was open. A noise-to-signal ratio of 0.005 restores
    // what the blur weakened, and leaves what it erased instead of amplifying the noise there
    using (var shaken = Image.Load(shakenPath))
    {
        var trail = ConvolutionKernel.CreateMotionBlur(length: 12, degrees: 20);
        shaken.WienerDeconvolve(new WienerDeconvolutionOptions(trail, noiseToSignalRatio: 0.005));
        shaken.Save(Path.Combine(outputDirectory, "steady.png"));
    }

    // A soft focus is close to a Gaussian blur. The lens blurred light, so the deconvolution works in linear light
    using var soft = Image.Load(softPath);
    var focus = ConvolutionKernel.CreateGaussianBlur(sigma: 1.5);
    soft.WienerDeconvolve(new WienerDeconvolutionOptions(focus, noiseToSignalRatio: 0.002) { WorkingSpace = ConvolutionWorkingSpace.LinearSrgb });
    soft.Save(Path.Combine(outputDirectory, "focused.png"));
}
```
<!-- endref -->

#### Morphology

The morphological filters read the pixels of a `StructuringElement` around each pixel: a rectangle
(`StructuringElement.CreateRectangle(radiusX, radiusY)`, `2 radiusX + 1` by `2 radiusY + 1` pixels) or an ellipse
(`CreateEllipse(radiusX, radiusY)`: the offsets with `(dx / radiusX)^2 + (dy / radiusY)^2 <= 1`, computed exactly in
integers, the disk of scikit-image's `morphology.disk` for equal radii). The element is flat, so every result is one of
the samples:

- `Erode` keeps the minimum of the element (dark areas grow, bright details smaller than the element disappear) and
  `Dilate` the maximum;
- `MorphologicalOpen` erodes then dilates, which removes the bright details smaller than the element and keeps larger
  shapes; `MorphologicalClose` dilates then erodes, which fills the dark ones;
- `TopHat` (white top-hat) replaces the colors by `sample - opening`: the bright details smaller than the element, on
  black, whatever the background; `BlackHat` by `closing - sample`: the dark details (text on a page lit unevenly), as
  bright ones on black. Integer differences are clamped to 0, and alpha is kept (the transform of an opaque alpha would be
  transparent), so an `A8` mask is rejected.

Every sample of a pixel is filtered on its own, alpha included (an erosion also shrinks the opaque area of a mask), with
the edge modes of the convolutions (`Clamp`, the default, gives the result of ignoring the pixels outside the image);
floating-point samples are ordered as `MedianBlur` orders them. The results are those of SciPy's `ndimage.grey_erosion`
and `grey_dilation` with a footprint (modes `nearest`, `reflect`, `wrap`, `constant`), and of OpenCV's `cv2.erode`,
`cv2.dilate` and `cv2.morphologyEx` (`MORPH_OPEN`, `MORPH_CLOSE`, `MORPH_TOPHAT`, `MORPH_BLACKHAT`) with
`BORDER_REPLICATE`. A rectangle is filtered in two passes with the running extrema of van Herk and Gil and Werman, three
comparisons per sample whatever its size (an erosion of a 1920x1080 RGBA frame takes about the same time with a 3x3 and
a 51x51 rectangle); an ellipse is one row segment per row: every row is filtered once per distinct segment width (4 for
a disk of radius 5, 31 for radius 50), and every output sample compares one filtered sample per row, so its time grows
with its height (a disk of radius 5 takes about twice the time of an 11x11 square), up to the height of the image: the
part of an element larger than the image that changes nothing is not computed. The scratch (blocks of
`2 radiusY + 1` rows of 1-, 2- or 4-byte keys, times the number of distinct widths for an ellipse, and a copy of the
frame for the top-hat transforms) is charged
to the image before any pixel changes; the frames are filtered on the calling thread.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Morphology;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ExtractText(string inputPath, string outputPath)
{
    using var page = Image.Load(inputPath);
    page.Grayscale();

    // The closing by a disk wider than the strokes is the paper without its text; the black top-hat transform is
    // their difference, so the text becomes bright on black whatever the lighting of the page
    page.BlackHat(StructuringElement.CreateEllipse(5, 5));

    // The 95th percentile of each 3x3 square, nearly its brightest sample, closes the small gaps of the strokes, and
    // Otsu's threshold makes them white
    page.PercentileFilter(1, 95);
    page.Threshold();
    page.Save(outputPath);
}
```
<!-- endref -->

#### Tone curves and color lookup tables

`ApplyToneCurve(curve)` gives a new value to the red, green and blue samples of every pixel with a `ToneCurve`, and
`ApplyToneCurves(red, green, blue)` with one curve per channel (a curve per channel corrects or creates a color cast). A
curve maps a value `v`, a fraction of the largest sample value, to a new one:

| `ToneCurve` | Value of `v` | Matches |
| --- | --- | --- |
| `CreateGamma(gamma)` | `v^(1 / gamma)`, odd for negative values | ImageMagick's `-gamma` |
| `CreateLevels(inputBlack, inputWhite, gamma, outputBlack, outputWhite)` | `outputBlack + (outputWhite - outputBlack) t^(1 / gamma)`, `t = clamp((v - inputBlack) / (inputWhite - inputBlack), 0, 1)` | The levels of Photoshop and GIMP; ImageMagick's `-level` |
| `CreateFromPoints(points)` | The monotone cubic (PCHIP) through the points, flat beyond the first and the last one | SciPy's `PchipInterpolator`, MATLAB's `pchip` |
| `CreateFromTable(values)` | The values at `i / (n - 1)`, interpolated linearly, flat beyond 0 and 1 | A one-dimensional lookup table |
| `curve.Then(next)` | `next(curve(v))` | |

The monotone cubic never overshoots its points and never inverts the tones between two of them, unlike a natural
spline. The stored (encoded) samples are mapped, as photo editors do, without any color profile. Integer samples go
through a table of their levels (256 or 65,536), rounded to the nearest level (ties upward); a gray pixel stores the
Rec. 709 luma of its mapped color, and an `A8` mask is left unchanged. Floating-point samples are mapped as stored and
never clamped: a gamma keeps the highlights above 1, the levels and the curves through points clip them, and a sample
that is not a number stays one. Alpha is kept.

`ApplyLut(lut, interpolation)` gives every pixel a new color from a `CubeLut`, read with `CubeLut.Parse`, `CubeLut.Load`
(a path or a stream) from the `.cube` files of the Adobe Cube LUT Specification 1.0 that grading tools export:
`LUT_3D_SIZE` (2 to 256 points per axis, red changing fastest) or `LUT_1D_SIZE` (2 to 65,536), `DOMAIN_MIN` and
`DOMAIN_MAX` (and DaVinci Resolve's `LUT_1D_INPUT_RANGE` and `LUT_3D_INPUT_RANGE`), `TITLE` and comments; anything else
throws a `FormatException` that names the line. Inputs are clamped to the domain; a three-dimensional table is
interpolated with `LutInterpolation.Tetrahedral` (the default, exact on the gray diagonal) or `Trilinear`, a
one-dimensional one linearly per channel. The results are within one 16-bit level of FFmpeg's `lut3d` and `lut1d`
filters (which read the table in single precision), and the output of the table is stored without clamping in
floating-point images.

| 1920x1080 RGBA, one worker (Apple M5 Pro, net10.0) | Time |
| --- | --- |
| `ApplyToneCurve`, 8-bit / 16-bit samples | 6 ms / 9 ms |
| `ApplyLut`, 33x33x33 points, tetrahedral / trilinear | 52 ms / 32 ms |

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ToneCurves;format=md-fenced-code-block;dedent=true -->
```csharp
public static void GradePhoto(string inputPath, string cubePath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // Levels clip the darkest and the brightest 4% of the levels and brighten the midtones; a gentle S curve through
    // control points then adds contrast, in the same pass
    var levels = ToneCurve.CreateLevels(inputBlack: 0.04, inputWhite: 0.96, gamma: 1.2);
    var contrast = ToneCurve.CreateFromPoints(new PointD(0, 0), new PointD(0.25, 0.2), new PointD(0.75, 0.82), new PointD(1, 1));
    image.ApplyToneCurve(levels.Then(contrast));

    // A curve per channel warms the colors: more red, less blue
    image.ApplyToneCurves(red: ToneCurve.CreateGamma(1.1), green: ToneCurve.Identity, blue: ToneCurve.CreateGamma(0.9));

    // A look exported by a grading tool as a .cube file, interpolated between the points of its lattice
    var look = CubeLut.Load(cubePath);
    image.ApplyLut(look, LutInterpolation.Tetrahedral);
    image.Save(outputPath);
}
```
<!-- endref -->

#### Histograms, equalization and auto-levels

`ComputeHistogram` counts the pixels of every level of a channel (`HistogramChannel`: the Rec. 709 luminance that
`Grayscale` stores, red, green, blue or alpha), over every frame and the poster or over one frame, without changing the
image. `Equalize` and `AutoLevels` remap the levels from such histograms, in place:

- **Global equalization** (`HistogramEqualizationMode.Global`, the default) is the textbook mapping of the cumulative
  histogram: a level `v` becomes `round((cdf(v) - cdf_min) * max / (N - cdf_min))`. On 8-bit samples it gives the
  pixels of OpenCV's `equalizeHist`.
- **Adaptive equalization** (`HistogramEqualizationMode.Adaptive`, CLAHE) equalizes each tile of a grid
  (`TileCountX` and `TileCountY`, 8 by default) with its histogram clipped at `ClipLimit` times the average bin height
  (2 by default; the excess is spread over every bin, as Zuiderveld does), and blends the mappings of the four nearest
  tiles bilinearly at each pixel center. The histogram is clipped in 256 bins whatever the depth, as MATLAB and
  scikit-image do, so the clip limit of a 16-bit frame acts as on its 8-bit version: a bin of 16-bit samples covers 256
  levels, whose mapping follows the histogram of these levels. On 8-bit frames, the tables are those of OpenCV's
  `createCLAHE` with the same settings; OpenCV interpolates them at the corner of each pixel, which moves its results by a
  few levels. OpenCV clips 16-bit histograms in 65,536 bins, where the limit of the tiles of fewer than 65,536 /
  `ClipLimit` samples is one sample per level, the same for most clip limits.
- **Auto-levels** (`AutoLevels`) stretches the levels between two percentiles of the histogram (`LowPercentile` and
  `HighPercentile`, 0 and 100 by default: the darkest and the brightest levels present) linearly to the whole range.

`HistogramColorMode.Luminance`, the default, remaps the luma and adds its change to the red, green and blue samples,
which keeps the chroma and so the hues (except where a sample is clamped); `PerChannel` remaps each channel from its
own histogram, which also neutralizes a color cast. Every computation is on the stored samples at the storage
precision, with one bin per level (256, or 65,536 for 16-bit formats; 256 bins for the clip of CLAHE), in exact integer
arithmetic except the bilinear blend of CLAHE (IEEE doubles): the results are the same on every platform. Fully
transparent pixels are not counted, but they are remapped. Floating-point samples are binned to 65,536 levels from 0 to 1
(`round(65535 v)`, values outside the range going to the end levels) and a remapped sample is written as its new level
divided by 65,535; a sample whose level does not change keeps its exact value. Each frame is processed alone by default;
`ShareHistogramAcrossFrames` gives every frame of an animation the mapping of their combined histograms, so that it does
not flicker. The tables (of two rows of tiles at a time: up to 6 MiB for 8 x 8 tiles of 16-bit samples remapped per
channel, and less for tiles of at most 2,048 samples, which need no table) are charged to the image.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Histogram;format=md-fenced-code-block;dedent=true -->
```csharp
public static ImageHistogram EnhanceContrast(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // Stretch the luminance between its 0.5th and 99.5th percentiles: a few very dark or very bright pixels do not
    // limit the stretch. The hues are kept.
    image.AutoLevels(new AutoLevelsOptions { LowPercentile = 0.5, HighPercentile = 99.5 });

    // Raise the local contrast: each of 8 x 8 tiles is equalized with a contrast limit, and the tiles are blended
    // without seams. The frames of an animation share their histograms, so that they do not flicker.
    image.Equalize(new HistogramEqualizationOptions
    {
        Mode = HistogramEqualizationMode.Adaptive,
        ClipLimit = 2,
        ShareHistogramAcrossFrames = true,
    });

    image.Save(outputPath);

    // The number of pixels at each luminance level, over every frame
    return image.ComputeHistogram(HistogramChannel.Luminance);
}
```
<!-- endref -->

#### Color reduction

`Quantize` reduces the colors of every frame to a palette, in place, so that each frame has at most
`QuantizeOptions.MaxColors` distinct colors (2 to 256, the transparent entry included), or only the colors of
`QuantizeOptions.Palette`. The pixel format is kept; the colors are read and written as 8-bit samples (a 16-bit or
floating-point sample gets the exact value of an 8-bit one), and every fully transparent pixel becomes transparent
black.

- **Palette.** A frame whose colors fit keeps them exactly. Otherwise the palette is a variance-based median cut of a
  histogram of fixed size (5 bits per channel for the opaque colors, 4 bits per channel and 3 bits of alpha for the
  translucent ones), refined by k-means (up to eight passes on exact integer sums). Alpha is reduced with the colors:
  translucent colors are compared premultiplied by their alpha and get entries of their own, and an opaque pixel always
  gets an opaque entry, so opaque areas never become translucent.
- **Shared palettes.** `PaletteBuilder` computes one `ImagePalette` from several frames or images (the frames of an
  animation, a set of icons), which `QuantizeOptions.Palette` then applies to each of them. A builder whose `Add` failed
  or was canceled after some pixels were counted can only be disposed. A palette can also be listed
  color by color. A gray pixel format uses the gray entries of a fixed palette only, and a format without alpha the
  opaque ones.
- **Dithering.** `QuantizeOptions.Dithering` selects error diffusion (`FloydSteinberg`, `Atkinson`, `Burkes`,
  `JarvisJudiceNinke`, `Sierra`, `SierraTwoRow`, `SierraLite`, `Stucki`; left to right on every row, from the top row
  down, on the opaque pixels) or ordered dithering (`Bayer2x2`, `Bayer4x4`, `Bayer8x8`, spread over the mean distance
  between the palette colors), and `DitherStrength` (0 to 1) scales the error or the pattern. A frame whose colors are
  all palette entries is never dithered.
- **Determinism.** Every decision uses integer arithmetic (the split criterion of the median cut and the spacing of
  the ordered pattern use IEEE doubles, which are the same on every platform): the same pixels and options give the
  same output everywhere.
- **Encoders.** `GifEncoder.Quantization`, `BmpEncoder.Quantization` and `PngEncoder.Quantization` take the same
  options, with the same quantizer; each format first applies its own alpha rules (GIF thresholds or flattens alpha,
  BMP composites it over its background color, an indexed PNG keeps translucent entries).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Quantize;format=md-fenced-code-block;dedent=true -->
```csharp
public static void QuantizePhoto(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // Each frame gets its own palette of at most 64 colors (its exact colors when they fit), and Atkinson error
    // diffusion hides the bands of smooth gradients. The pixel format is kept: the image can be saved in any format.
    image.Quantize(new QuantizeOptions { MaxColors = 64, Dithering = DitheringMode.Atkinson });
    image.Save(outputPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SharedPalette;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveGifWithSharedPalette(string inputPath, string outputPath)
{
    using var animation = Image.Load(inputPath);

    // The palette of the pixels of every frame and of the poster: 255 colors leave room for the transparent entry
    ImagePalette palette;
    using (var builder = new PaletteBuilder())
    {
        builder.Add(animation);
        palette = builder.Build(maxColors: 255);
    }

    // Every frame maps to the same colors, so they do not flicker from one frame to the next
    animation.Save(outputPath, new GifEncoder
    {
        Quantization = new QuantizeOptions { Palette = palette, Dithering = DitheringMode.FloydSteinberg },
    });
}
```
<!-- endref -->

**Quality.** Measured against pngquant 3.0.3 (libimagequant, default speed, `--nofs` without dithering) with the
`ImageSimilarity` ports of SSIMULACRA 2 (higher is better, 100 is identical) and Butteraugli (3-norm, lower is better),
as means over seven photographs and wallpapers of 354×354 to 1024×576 pixels (2026-10-26):

| Colors | Quantizer | Dithering | SSIMULACRA 2 | Butteraugli | PSNR (dB) |
| ---: | --- | --- | ---: | ---: | ---: |
| 256 | `Quantize` | `None` | 77.5 | 1.22 | 40.8 |
| 256 | `Quantize` | `FloydSteinberg` | 77.6 | 1.46 | 37.4 |
| 256 | `Quantize` | `Atkinson` | 82.0 | 1.10 | 40.1 |
| 256 | `Quantize` | `Bayer8x8` | 77.7 | 1.60 | 37.4 |
| 256 | pngquant | none | 80.6 | 1.84 | 36.2 |
| 256 | pngquant | Floyd–Steinberg | 82.0 | 1.78 | 36.0 |
| 64 | `Quantize` | `None` | 56.8 | 2.40 | 36.3 |
| 64 | `Quantize` | `FloydSteinberg` | 58.5 | 2.64 | 32.8 |
| 64 | `Quantize` | `Atkinson` | 66.1 | 2.09 | 35.5 |
| 64 | `Quantize` | `Bayer8x8` | 60.3 | 2.72 | 32.9 |
| 64 | pngquant | none | 63.9 | 2.49 | 33.5 |
| 64 | pngquant | Floyd–Steinberg | 70.5 | 2.31 | 33.1 |
| 16 | `Quantize` | `None` | 10.3 | 5.54 | 30.5 |
| 16 | `Quantize` | `FloydSteinberg` | 20.8 | 5.56 | 27.3 |
| 16 | `Quantize` | `Atkinson` | 29.3 | 4.42 | 29.5 |
| 16 | `Quantize` | `Bayer8x8` | 24.3 | 5.28 | 27.0 |
| 16 | pngquant | none | 20.9 | 5.45 | 29.3 |
| 16 | pngquant | Floyd–Steinberg | 39.3 | 4.50 | 28.7 |

The palette is closer to the pixels (a higher PSNR and, from 64 colors up, a lower Butteraugli distance), while
pngquant, which weighs the colors perceptually and adapts its dithering to the content, scores higher on SSIMULACRA 2,
which penalizes banding most. `Atkinson` is the best choice for photographs: it matches pngquant at 256 colors. With
few colors, the error diffusion of pngquant remains ahead.

#### Binarization

`Threshold` makes every frame black and white, in place: a pixel whose luminance (the Rec. 709 luma that `Grayscale`
stores, at the storage precision) is greater than its threshold becomes `ThresholdOptions.UpperColor` (white by
default), and any other pixel `LowerColor` (black). The pixel format is kept. `ThresholdOptions.Method` chooses the
thresholds:

- **Otsu** (`ThresholdMethod.Otsu`, the default) gives the frame the level that maximizes the variance between the two
  classes of its luminance histogram. `ImageHistogram.GetOtsuThreshold` returns that level for any histogram; on the
  same integer samples it is the level of scikit-image's `threshold_otsu`. `ShareHistogramAcrossFrames` gives every
  frame of an animation the level of their combined histograms.
- **Fixed** (`ThresholdMethod.Fixed`) uses `Level`, a fraction of the sample range (0.5 by default: 128 and above
  become white on 8-bit samples).
- **Mean** (`ThresholdMethod.Mean`) compares each pixel with the mean of the `WindowSize` square around it (15 by
  default) minus `Offset`, as scikit-image's `threshold_local` with `method='mean'` does: it follows uneven lighting.
- **Sauvola** (`ThresholdMethod.Sauvola`), for documents, uses `m * (1 + k * (s / R - 1))`, where `m` and `s` are the
  mean and the standard deviation of the window, `k` is `SauvolaK` (0.2) and `R` is `SauvolaR` (0.5 of the range, the
  127.5 of the paper), the formula of scikit-image's `threshold_sauvola`: a blank background stays blank.
- **Bradley** (`ThresholdMethod.Bradley`) uses `m * (1 - t)`, where `m` is the mean of the window and `t` is `BradleyT`
  (0.15, the 15% of Bradley and Roth): a pixel must be darker than its surroundings by that fraction of their mean, so a
  uniform area stays in the upper class. With `t` = 0 it is `Mean` without offset.

The windows read the pixels outside the frame as `EdgeMode` says (`Mirror` by default, scipy's `reflect`). Their sums
are exact integers and their means and deviations IEEE doubles, so the results are the same on every platform; on the
same samples, they are the masks of scikit-image 0.25.2 with every edge mode. The working memory of the adaptive
methods (2 bytes per pixel of a frame) is charged to the image. Alpha is ignored and every pixel gets one of the two
colors, alpha included, which the pixel format must store exactly (`ArgumentException` otherwise). Floating-point
formats have no discrete levels and are rejected (`UnsupportedImageFeatureException`): convert them to `Rgba64` first.

The result is what a bilevel TIFF page (`TiffPixelLayout.Bilevel`, required by the CCITT compressions) and a portable
bitmap (`PnmPixelLayout.Bitmap`) store, since these encoders never threshold: they accept only exactly black and white
pixels. To dither to black and white instead, `Quantize` with an `ImagePalette` of black and white and a `Dithering`
mode.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Threshold;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveScanAsBilevel(string inputPath, string tiffPath, string pbmPath)
{
    using var page = Image.Load(inputPath);

    // Sauvola's threshold follows uneven lighting: each pixel is compared with the mean and the contrast of the
    // 31 x 31 pixels around it, so the text becomes black and the paper white, even in a shadow. The pixels are now
    // exactly black or white, in the same pixel format.
    page.Threshold(new ThresholdOptions { Method = ThresholdMethod.Sauvola, WindowSize = 31 });

    // A bilevel page with Group 4 compression, the usual format of scanned documents
    page.Save(tiffPath, new TiffEncoder { PixelLayout = TiffPixelLayout.Bilevel, Compression = TiffCompression.CcittGroup4 });

    // A portable bitmap: one bit per pixel
    page.Save(pbmPath, new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap });
}
```
<!-- endref -->

There is no HDR processing or custom processor.

### Comparing images

`ImageSimilarity` measures how similar two frames look, for visual regression tests, deduplication or quality checks.
It never changes the frames.

- `ComputeSsim` returns the mean Structural Similarity Index of two frames of the same size, from -1 to 1 (identical
  pixels). It is computed in every 7x7 window, moved one pixel at a time, with the parameters of scikit-image's
  `structural_similarity(data_range=255, channel_axis=-1)`: for opaque frames, the score is the mean over the three
  color channels of what scikit-image computes. Color channels are premultiplied by alpha, so a fully transparent pixel
  scores the same whatever color it hides. Alpha is scored on its own, and the result is the lower of the two scores. A
  localized difference lowers the score in proportion to its area.
- `ComputePsnr` returns the peak signal-to-noise ratio in decibels, from the mean squared error of the color channels
  premultiplied by alpha (scikit-image's `peak_signal_noise_ratio(data_range=255)` for opaque frames); alpha gives its
  own ratio and the lower one is kept. Identical frames have an infinite ratio.
- `ComputeSsimulacra2` returns the [SSIMULACRA 2](https://github.com/cloudinary/ssimulacra2) score of two frames of at
  least 8x8 pixels, a perceptual metric tuned on subjective scores: 100 for identical pixels, about 90 when the
  difference is not visible, 70 for a high quality, 50 for a medium quality, negative for very different frames. It is a
  port of the `ssimulacra2` tool of libjxl 0.12.0, whose arithmetic it reproduces: the scores agree with the 8 decimals
  the tool prints. Frames that are not fully opaque are composited over a dark and a bright gray, and the lower score is
  kept.
- `ComputeButteraugliDistance` returns the [Butteraugli](https://github.com/google/butteraugli) distance of libjxl
  0.12.0, a psychovisual model with a distance for every pixel, with the parameters of `butteraugli_main` for SDR images
  (80 nits): `MaxDistance` (0 for identical pixels, below about 1 when the difference is not visible) and `PNorm3`, a
  summary of the whole frame. The values are within about 0.01% of the tool. Frames that are not fully opaque are
  composited over black and over white, and every pixel keeps the larger distance; frames smaller than 8x8 are extended
  by repeating their edges. It is the slowest member (about 0.75 s per megapixel) and needs about 120 bytes per pixel.
- `ComputeDifferenceHash` (dHash) and `ComputePerceptualHash` (pHash) return a 64-bit hash of the structure of a
  frame, computed from an exact, area-weighted luminance thumbnail. Every pixel counts, and differences smaller than a
  luminance level never set a bit.
- `ComputeDifferenceHashDistance` and `ComputePerceptualHashDistance` compare two frames of the same size, from 0 to
  `ImageSimilarity.MaxHashDistance` (64). The distance is the number of hash bits that differ, plus the difference
  between the mean luminances (about 4 levels out of 255 per unit), since hashes ignore brightness. Frames that are not
  fully opaque are compared over a black and over a white background, and the larger distance is kept.

Every pixel format is read as 8-bit RGBA, with the conversion of `CloneAs<Rgba32>` (16-bit samples are rounded), so
frames of different pixel formats can be compared. `ComputeSsim` and `ComputePsnr` also take an `ImageSimilarityOptions`
whose `Precision` compares other samples: `SimilarityPrecision.SixteenBit` reads every format as `CloneAs<Rgba64>` does
(16-bit samples kept, peak 65,535, scikit-image's `data_range=65535` on `uint16` arrays; the sums are exact integers, so
the results depend only on the pixels), and `SimilarityPrecision.FloatingPoint` compares fractions in double precision
(`v / 255`, `v / 65535`, the stored floating-point values, which may exceed 1 but must be finite) with the peak
`DataRange` (1 by default) for the colors and 1 for alpha.

`CreateDifferenceMap(expected, actual, options)` draws where two frames differ, as a new opaque `Image<Rgba32>`, from their
samples as fractions (colors premultiplied by alpha): `DifferenceMapKind.Highlight` (the default) composites
`HighlightColor` (ImageMagick's `#f1001ecc`, red at 80%) over the expected pixels whose largest difference exceeds
`Threshold` (0 by default) and `LowlightColor` (white at 80%) over the others, which is what ImageMagick's `compare`
draws (within one unit of its 16-bit compositing); `DifferenceMapKind.Absolute` draws the largest difference of every
pixel as a gray level, and `DifferenceMapKind.Ssim` the dissimilarity `1 - SSIM` of the 7x7 window centered on every
pixel, mirrored at the edges, which is the map of scikit-image's `structural_similarity(full=True)`; both are multiplied
by `Gain` and clamped to white. The map runs on the calling thread. The results depend only on the pixels, not on the hardware; the last
digits of PSNR, SSIMULACRA 2 and Butteraugli can differ between platforms, as they use the logarithm and power functions
of the platform. The members compare frames: compare an animation frame by frame.

SSIM, PSNR, SSIMULACRA 2 and Butteraugli use up to `ImageConfiguration.MaxDegreeOfParallelism` workers (the
configuration of the image of the expected frame) for frames of at least 65,536 pixels, with identical results: their
floating-point sums are made by bands of 64 rows, added in order, whatever the number of workers. With 8 workers on a
3840x2160 photograph (Release, net11.0, Apple M5 Pro), SSIMULACRA 2 is 5.5 times faster (2.0 s to
0.37 s) and Butteraugli 6.7 times faster (6.3 s to 0.94 s).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ImageSimilarity;format=md-fenced-code-block;dedent=true -->
```csharp
public static bool LookTheSame(string expectedPath, string actualPath)
{
    using var expected = Image.Load(expectedPath);
    using var actual = Image.Load(actualPath);
    if (expected.Size != actual.Size || expected.Frames.Count != actual.Frames.Count)
        return false;

    for (var i = 0; i < expected.Frames.Count; i++)
    {
        // 1 for identical pixels; small differences, such as anti-aliasing, keep the score close to 1
        if (ImageSimilarity.ComputeSsim(expected.Frames[i], actual.Frames[i]) < 0.99)
            return false;

        // 0 for the same structure and brightness, up to 64; the pHash is the most tolerant to small changes
        if (ImageSimilarity.ComputePerceptualHashDistance(expected.Frames[i], actual.Frames[i]) > 4)
            return false;

        // Perceptual metrics: 100 for identical pixels, about 90 when the difference is not visible
        if (ImageSimilarity.ComputeSsimulacra2(expected.Frames[i], actual.Frames[i]) < 90)
            return false;

        // 0 for identical pixels, below about 1 when the difference is not visible, even in a small area
        if (ImageSimilarity.ComputeButteraugliDistance(expected.Frames[i], actual.Frames[i]).MaxDistance > 1)
            return false;
    }

    return true;
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DifferenceMap;format=md-fenced-code-block;dedent=true -->
```csharp
public static double CompareRenderings(string expectedPath, string actualPath, string differencesPath)
{
    using var expected = Image.Load(expectedPath);
    using var actual = Image.Load(actualPath);

    // 16-bit samples are compared as they are, not rounded to 8 bits; SimilarityPrecision.FloatingPoint compares high
    // dynamic range samples with ImageSimilarityOptions.DataRange
    var options = new ImageSimilarityOptions { Precision = SimilarityPrecision.SixteenBit };
    var ssim = ImageSimilarity.ComputeSsim(expected.Frames[0], actual.Frames[0], options);

    // The pixels that differ in red over the expected image faded toward white, as ImageMagick's compare draws them
    using var differences = ImageSimilarity.CreateDifferenceMap(expected.Frames[0], actual.Frames[0]);
    differences.Save(differencesPath);
    return ssim;
}
```
<!-- endref -->

### Drawing

`ImageFrame.Draw` hands a `DrawingCanvas` to a callback, for one frame; `Image.Draw` does the same for a whole image and
paints every frame and the poster identically. The callback runs once, while the pixels are leased: the canvas is only
valid inside it, and other pixel access or geometry changes on the same image throw `InvalidOperationException` until it
returns. The drawing types are in the `Meziantou.Framework.Imaging.Drawing` namespace.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawShapes;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawLandscape(string outputPath)
{
    using var image = new Image<Rgba32>(256, 160);

    // Brushes, pens and paths are immutable: create them once and reuse them
    var sky = new LinearGradientBrush(new PointD(0, 0), new PointD(0, 160), [new GradientStop(0, new Rgba32(30, 60, 160)), new GradientStop(1, new Rgba32(200, 220, 255))]);
    var sun = new RadialGradientBrush(new PointD(200, 50), 30, [new GradientStop(0, new Rgba32(255, 255, 200)), new GradientStop(1, new Rgba32(255, 180, 0, 0))]);
    var hill = new VectorPathBuilder()
        .MoveTo(0, 160).LineTo(0, 120)
        .CubicBezierTo(60, 70, 120, 150, 256, 100)
        .LineTo(256, 160).Close()
        .Build();
    var outline = new Pen(new Rgba32(20, 60, 20), 3) { LineJoin = LineJoin.Round };
    var frame = new Pen(new Rgba32(0, 0, 0, 128), 2);

    image.Frames[0].Draw(canvas =>
    {
        canvas.Fill(sky); // the whole canvas
        canvas.FillCircle(sun, new PointD(200, 50), 30); // fades to transparent at its edge
        canvas.Fill(new Rgba32(60, 140, 60), hill); // a color converts to a solid brush
        canvas.Stroke(outline, hill);
        canvas.StrokeRectangle(frame, new RectangleD(1, 1, 254, 158)); // centered on its path: from 0 to 2
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Shapes**. A canvas fills (`Fill`, `FillRectangle`, `FillRoundedRectangle`, `FillEllipse`, `FillCircle`, `FillPie`,
`FillPolygon`, `FillClosedCurve`) and strokes (`Stroke`, `StrokeRectangle`, `StrokeRoundedRectangle`, `StrokeEllipse`,
`StrokeCircle`, `StrokeArc`, `StrokeLine`, `StrokePolyline`, `StrokePolygon`, `StrokeBezier`, `StrokeCurve`,
`StrokeClosedCurve`). Anything else is a `VectorPath`, built once with a `VectorPathBuilder` (`MoveTo`, `LineTo`,
`QuadraticBezierTo`, `CubicBezierTo`, `ArcTo`, `CurveTo`, `Close`, `AddRectangle`, `AddRoundedRectangle`,
`AddEllipse`, `AddCircle`, `AddArc`, `AddPie`, `AddPolygon`, `AddCurve`, `AddClosedCurve`) and drawn as many times as
needed. A path holds any number of contours; an open
contour is closed by a straight segment when it is filled, and gets the caps of the pen when it is stroked. `FillRule`
decides what is inside when contours overlap: `NonZero` (default) fills everything the contours wind around, `EvenOdd`
makes a hole wherever an even number of them overlap.

**Arcs**. `ArcTo` continues a contour with an arc of an ellipse, in two forms: the arc of SVG paths (the radii and the
rotation of the ellipse, the large-arc and direction flags, the end point; radii too small to reach the end point are
enlarged), and the arc around a center (the radii, the angle of its first point and its sweep), which a straight
segment joins to the current point. `AddArc` starts a contour with an arc around a center, `AddPie` adds the closed
slice between an arc and its center, and `AddRoundedRectangle` a rectangle whose corners are quarters of an ellipse
(radii are limited to half the sides). With a `CornerRadii`, each corner is a quarter of a circle of its own radius (a
tab, a speech bubble; zero for a corner that is not rounded): when the radii of the two corners of a side add up to
more than that side, every radius is reduced by the same factor, as CSS does. Angles are in degrees from the positive x axis; a positive angle turns clockwise
on the image, and a sweep beyond 360 degrees is the whole ellipse. An arc is an element of the path like a curve: it
ends exactly on its end point, and it is transformed as an arc.

**Curves through points**. `StrokeCurve` draws the smooth curve that goes through a list of points, the line of a
chart; `StrokeClosedCurve` and `FillClosedCurve` go back from the last point to the first one, and `AddCurve`,
`AddClosedCurve` and `CurveTo` (from the current point of a contour) add the same curves to a path. The curve is a
cubic Bézier curve between each point and the next one, which has at each point the direction of the line between
the points around it. Its `tension` says how far it keeps that direction: 0.5 (the default) is the Catmull-Rom
spline, 0 gives the straight segments between the points, and 1 the roundest curve. From `P1` to `P2`, the control
points are `P1 + tension (P2 - P0) / 3` and `P2 - tension (P3 - P1) / 3`; the first point of an open curve is its own
previous point, and its last point its own next point. A curve can go beyond the points it goes through where they
turn sharply.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawChart;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawChart(string outputPath)
{
    using var image = new Image<Rgba32>(240, 140, Colors.White);
    PointD[] values = [new(30, 100), new(70, 60), new(110, 80), new(150, 30), new(190, 50)];

    // Hatching: a tile of 6 by 6 with a stripe, drawn once, repeated, and turned by the transformation of the brush
    var hatch = new PatternBrush(new Rectangle(0, 0, 6, 6), tile => tile.FillRectangle(Colors.LightSteelBlue, new Rectangle(0, 0, 3, 6)))
    {
        Transform = AffineTransform.CreateRotation(45),
    };
    var axis = new Pen(Colors.DimGray, 2) { EndMarker = LineMarker.Arrow };
    var line = new Pen(Colors.Crimson, 3) { StartMarker = LineMarker.Circle, EndMarker = LineMarker.Circle };
    var border = new Pen(Colors.SteelBlue, 2) { Alignment = PenAlignment.Inside };

    // The area under the curve: the curve through the values, closed by the axis
    var area = new VectorPathBuilder().MoveTo(values[0]).CurveTo(values.AsSpan(1)).LineTo(190, 120).LineTo(30, 120).Close().Build();

    image.Draw(canvas =>
    {
        // The outline is inside the area: it does not go over the axis
        canvas.Fill(hatch, area);
        canvas.Stroke(border, area);

        // The head of each arrow has its tip at the end of the line
        canvas.StrokeLine(axis, new PointD(20, 120), new PointD(225, 120));
        canvas.StrokeLine(axis, new PointD(20, 120), new PointD(20, 12));

        // The curve goes smoothly through every value, with a disk at both ends
        canvas.StrokeCurve(line, values);
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Transforms**. An `AffineTransform` is a combination of translations, scalings, rotations and skews
(`CreateTranslation`, `CreateScale`, `CreateRotation`, `CreateSkew`, combined with `Then` or `*`; the first one is
applied first), and `VectorPath.Transform` returns the path it gives. The result is exact: curves are transformed as
curves and an ellipse stays an ellipse, so a path that is enlarged stays smooth. Angles are in degrees, and a positive
angle turns clockwise on the image (Y grows downward); sines and cosines do not come from the platform, and a rotation
by a multiple of 90 degrees is exact. `TransformBounds(rectangle)` gives the box a transformed rectangle lands in: where
a turned label or image ends up, to size the image that holds it.

`canvas.Transform(transform, callback)` transforms everything a callback draws: shapes, strokes (the pen is
transformed with the path it strokes, so a scaling makes it wider, unless `Pen.ScalesWithTransform` is off: see Pens
below), the gradients and the images of the brushes,
images, texts with the paints of their spans and the glyphs a font draws with its own colors, clips, and the offset
and the blur of a shadow. A drawing is flattened for the size the transformation gives it: curves stay smooth however
they are enlarged, and straight sides are placed exactly where `VectorPath.Transform` places them. Transformations
nest (the inner one applies first), with clips and layers in any order. A drawing that the transformation sends beyond
±16,777,216 (the box of a page of 33 million pixels moved by a few pixels, a shape scaled a million times) is drawn
where the canvas shows it: shapes, strokes, clip paths, rectangles, the destinations of images and glyphs are cut by
that range instead of being rejected.

**Perspective and three dimensions**. A `ProjectiveTransform` keeps straight lines straight, but not parallel lines
parallel: it draws a plane seen in perspective. A point `(x, y)` becomes `(X / W, Y / W)`, with
`X = x M11 + y M21 + M31`, `Y = x M12 + y M22 + M32` and `W = x M13 + y M23 + M33`; an `AffineTransform` converts to
the one whose `W` is 1, and `ProjectiveTransform.CreateFromQuadrilateral` gives the one that maps a rectangle to four
points. A `Transform3D` is a 4x4 matrix as the 3D transforms of CSS: `CreateTranslation`, `CreateScale`,
`CreateRotationX`, `CreateRotationY`, `CreateRotationZ`, `CreateRotation` around an axis, `CreatePerspective` (the
distance from the viewer to the plane), combined with `Then`; the drawing is its plane `z = 0`, and
`ToProjectiveTransform` gives what the matrix does to it.

`canvas.Transform` takes both: everything the callback draws is drawn in perspective, the paints of the brushes
included. What is on the other side of the horizon of the plane (where `W` is not positive: behind the viewer) has no
image: a drawing that crosses the horizon is cut there, and nothing is rejected. Transformations of space started
inside each other are combined in three dimensions, so that a rotation inside a perspective shows the side that comes
closer larger, as the transforms of nested elements of CSS do. The blur and the offset of a shadow, a blur and the
glyphs a font draws with its own colors are drawn in the plane, on an image of it, then that image is drawn in
perspective. When the canvas shows the horizon of the plane, the farthest part of the plane is left out of that image, so
that what is near keeps its resolution: such a drawing has nothing on the few rows of pixels next to the horizon.
`DrawImage` takes a `ProjectiveTransform` too.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Draw3d;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawTiltedCard(string outputPath)
{
    using var image = new Image<Rgba32>(240, 160, Colors.WhiteSmoke);
    var card = new RectangleD(60, 30, 120, 100);
    var face = new LinearGradientBrush(new PointD(60, 0), new PointD(180, 0), [new GradientStop(0, Colors.SteelBlue), new GradientStop(1, Colors.MidnightBlue)]);

    // "perspective: 300px" and "transform: rotateY(40deg)", both around the center of the image: the turn of the
    // card applies first, then the perspective, combined in three dimensions
    var toCenter = Transform3D.CreateTranslation(-120, -80, 0);
    var fromCenter = Transform3D.CreateTranslation(120, 80, 0);
    var perspective = toCenter.Then(Transform3D.CreatePerspective(300)).Then(fromCenter);
    var turn = toCenter.Then(Transform3D.CreateRotationY(40)).Then(fromCenter);

    image.Draw(canvas => canvas.Transform(perspective, viewer => viewer.Transform(turn, plane =>
    {
        // Everything is drawn in the plane of the card: its shadow, its gradient, its border
        plane.Shadow(new Rgba32(0, 0, 0, 90), new PointD(0, 6), 6, shadowed => shadowed.FillRoundedRectangle(face, card, 12));
        plane.StrokeRoundedRectangle(new Pen(Colors.White, 3), card.Inflate(-10, -10), 6);
    })));

    image.Save(outputPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawWatermark;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawWatermark(string fontPath, string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);
    var layout = TextLayout.Create("DRAFT", Font.Load(fontPath), size: image.Width / 6.0);
    var ink = new SolidBrush(new Rgba32(255, 255, 255, 110));
    var center = new PointD(image.Width / 2.0, image.Height / 2.0);

    image.Draw(canvas =>
    {
        // Everything the callback draws is turned around the center of the image: the text is drawn as usual
        canvas.Transform(AffineTransform.CreateRotation(-30, center), turned =>
        {
            for (var row = -1; row <= 1; row++)
            {
                var middle = new PointD(center.X, center.Y + (row * layout.Height * 1.5));
                turned.FillText(ink, layout, layout.GetOrigin(middle, TextHorizontalAnchor.Center, TextVerticalAnchor.Center));
            }
        });
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Clipping**. `canvas.Clip` runs a callback whose drawings only change the inside of a path or of a rectangle: the clip
lasts as long as the callback, and a clip started inside another one keeps what both let through. The edge of a clip
is antialiased like the edge of a shape: each pixel has the area of it that is inside the clip, and the coverage of
whatever is drawn is multiplied by it. A rectangle on whole pixels is exact and free; any other clip keeps one value
per pixel of its bounds, rented when it starts.

**Measuring a path**. A `VectorPath` answers the questions a drawing asks about a shape: `Contains` tells whether a
point is inside (what a fill paints, with either fill rule), `GetLength` gives its length and `TryGetPointAtDistance`
the point at a distance along it with the direction of the path there (to place a marker, an arrow head or a label),
`TryGetClosestPoint` gives the point of the path that is the nearest to a position, with its distance along the path
(what a pointer snaps to, or where a click falls on a line), `Bounds` is the box of its points and control points, and
`GetTightBounds` the box it really reaches. Each of these calls walks the whole path: a `VectorPathMeasure` walks it
once and keeps its chords, then gives the same length, points at a distance and closest points for as many questions
as needed (a marker that moves along the path, a pointer that moves over it), finding a distance by a binary search and
skipping the parts of the path that are far from a position. `StrokeContains(point, pen)` tells whether a pen that
strokes the path paints a point (a click on a line), caps, joins, miter limit, dashes, markers and alignment included,
without creating the path of the stroke: only the parts of the path near the point are stroked. `GetBounds(pen)` is a box that contains what a pen paints, without
computing the stroke: the tight bounds spread by half the width of the pen, its miters and its square caps (on the
side of the path its `Alignment` puts it), so it is larger than the stroke at a corner that is not mitered. `Widen` returns
the path a pen draws when it strokes the path, so that all of these also answer for a stroke: the exact bounds of a stroke
are the tight bounds of the widened path, and what `StrokeContains` answers is what the widened path contains. A widened path
is the pieces the library fills (one per segment, join and cap, overlapping): fill it with the non-zero rule; it is
not a single outline (see `Simplify` below). Lengths and containment are those of the path as it is drawn, with its curves replaced by their
chords.

**Reading and cutting a path**. `EnumerateSegments` gives the elements of a path, without allocating: each
`PathSegment` is what a method of the builder adds (`MoveTo`, `LineTo`, `QuadraticBezierTo`, `CubicBezierTo`, `ArcTo`,
`Close`), so a path can be written in another format or built again from them. An arc comes as the arc of SVG paths, in
pieces of at most a quarter turn, and a whole ellipse as two arcs of half a turn. `Reverse` returns the path followed
from its end (what the dashes of a pen, a text on the path and the points at a distance start from), and
`Trim(start, end)` the part of it between two distances from its start: the stroke of a path that is drawn
progressively, or the arc of a gauge. A part of a path is made of the chords the path is drawn with: transform a path
before cutting it, not after.

**Combining paths**. `Combine` returns the outline of what two paths fill, combined by a `PathCombineMode`: `Union`
(what one of them fills), `Intersect` (what both fill), `Exclude` (what the first one fills and the second one does
not) or `Xor` (what only one fills). Each path fills what the fill rule says, or what its own rule says with the
overload that takes two rules (a star drawn as one contour that crosses itself, with or without its center, combined
with a shape of the other rule). `Simplify` returns the outline of what one path fills: a path that crosses itself,
or whose contours overlap, becomes the boundary of its area, and the pieces of `Widen` become the outline of the
stroke, which can be stroked or combined in turn. The result is closed contours that do not cross each other or
themselves: the outer ones turn clockwise on the image and the holes the other way, so both fill rules paint the same
pixels. It is made of straight segments (the chords the paths are drawn with, their vertices moved to the nearest
1/1024 of a pixel, where every decision is exact): combine paths at the size they are drawn at. The time grows with the
number of segments and of their crossings, and with the square of the number of segments for shapes stacked on each
other (shapes in a row or in a column, such as bars or lines of text, are not): pass a `CancellationToken` for
untrusted paths.

**Growing, shrinking and rounding a shape**. `Offset(distance)` returns the outline of what a path fills, moved
outward by a distance or, when it is negative, inward: a margin around a shape, an outline at a distance of a text,
a shape that fits inside another one. Every side moves by the distance, a hole gets smaller when the shape grows, and
what is narrower than twice the distance disappears when it shrinks. The `LineJoin` is the shape of the corners the
sides move away from (`Miter` by default, with a limit as for a pen; with `Round`, the result is what is within the
distance of the shape), and a curve stays round whatever the join. What moves is the boundary of the area, as
`Simplify` gives it: contours that overlap are moved as the one shape they fill. The result is made as `Combine`
makes it, of straight segments, for the size the path has.

`RoundCorners(radius)` replaces each corner between two straight segments of a path by the arc of the circle of that
radius that touches both: a polygon, a star or an arrow with soft corners. The circle touches each segment before its
middle, or else is the smaller one that touches both at half the length of the shorter one, so a rectangle gets the
corners of `AddRoundedRectangle`. The corners where a curve or an arc starts or ends are kept. The result has arcs:
it stays smooth when it is enlarged.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawSticker;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawSticker(string outputPath)
{
    // A star: a point above the center, at the radius of a tip or of a notch, turned by a tenth of a turn each time
    var center = new PointD(60, 62);
    var points = new PointD[10];
    for (var i = 0; i < points.Length; i++)
    {
        points[i] = AffineTransform.CreateRotation(i * 36, center).Transform(new PointD(center.X, center.Y - (i % 2 == 0 ? 44 : 20)));
    }

    // Its corners become arcs of a circle of radius 4
    var star = new VectorPathBuilder().AddPolygon(points).Build().RoundCorners(4);

    // The outline of the star 6 pixels further out, with round corners: the white border of a sticker
    var border = star.Offset(6, LineJoin.Round);

    // And 5 pixels further in: a line that follows the shape, inside it
    var seam = new Pen(new Rgba32(255, 255, 255, 170), 1.5) { DashPattern = [4, 3] };
    var inner = star.Offset(-5, LineJoin.Round);

    using var image = new Image<Rgba32>(120, 120);
    image.Draw(canvas =>
    {
        canvas.Shadow(new Rgba32(0, 0, 0, 90), new PointD(0, 2), 3, shadowed => shadowed.Fill(Colors.White, border));
        canvas.Fill(Colors.Goldenrod, star);
        canvas.Stroke(seam, inner);
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**SVG path data**. `VectorPath.ParseSvgPathData` reads the `d` attribute of an SVG `path` element, the format icons
come in: every command (`M L H V C S Q T A Z`, absolute and relative) with the grammar of SVG, in the coordinates of
the canvas (Y grows downward, as in SVG). The whole text must be valid: an error is a `FormatException` that gives its
position (or `false` from `TryParseSvgPathData`), where a browser draws what comes before it. `ToSvgPathData` writes a
path the same way, with absolute coordinates and numbers that read back as the same values: lines and curves are read
back exactly, an arc to a few units of the last place.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawIcon;format=md-fenced-code-block;dedent=true -->
```csharp
public static string DrawIcon(string outputPath)
{
    // The path data of an icon of 24 by 24 pixels, as the "d" attribute of an SVG file has it
    var heart = VectorPath.ParseSvgPathData("M12 21.35l-1.45-1.32C5.4 15.36 2 12.28 2 8.5 2 5.42 4.42 3 7.5 3c1.74 0 3.41.81 4.5 2.09C13.09 3.81 14.76 3 16.5 3 19.58 3 22 5.42 22 8.5c0 3.78-3.4 6.86-8.55 11.54L12 21.35z");

    // A path is scaled before it is drawn or cut: its curves stay curves
    var icon = heart.Transform(AffineTransform.CreateScale(4, 4));
    var outline = new Pen(Colors.Crimson, 3) { LineCap = LineCap.Round, LineJoin = LineJoin.Round };

    using var image = new Image<Rgba32>(96, 96, Colors.White);
    image.Draw(canvas =>
    {
        canvas.Fill(Colors.MistyRose, icon);

        // The first three quarters of the outline
        canvas.Stroke(outline, icon.Trim(0, icon.GetLength() * 0.75));
    });

    image.Save(outputPath);
    return icon.ToSvgPathData();
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawRoute;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawRoute(string outputPath)
{
    using var image = new Image<Rgba32>(200, 120, Colors.White);
    var route = new VectorPathBuilder().MoveTo(20, 100).CubicBezierTo(60, 10, 120, 110, 176, 34).Build();

    // An arrow head that points to the right, with its tip at the origin
    var arrowHead = new VectorPathBuilder().AddPolygon([new PointD(0, 0), new PointD(-14, -6), new PointD(-14, 6)]).Build();

    // The end of the route and its direction there. The transformation turns the x axis to that direction, then
    // moves the origin to the end of the route.
    var length = route.GetLength();
    _ = route.TryGetPointAtDistance(length, out var tip, out var direction);
    var head = arrowHead.Transform(new AffineTransform(direction.X, direction.Y, -direction.Y, direction.X, tip.X, tip.Y));

    var line = new Pen(Colors.SteelBlue, 3) { DashPattern = [8, 5], LineCap = LineCap.Round };
    image.Draw(canvas =>
    {
        canvas.Stroke(line, route);
        canvas.Fill(Colors.SteelBlue, head);

        // A milestone at each quarter of the way
        for (var i = 1; i <= 3; i++)
        {
            _ = route.TryGetPointAtDistance(length * i / 4, out var milestone, out _);
            canvas.FillCircle(Colors.Crimson, milestone, 4);
        }
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Coordinates**. Positions are `double` values in pixels (`PointD`, `RectangleD`; the integer `Point` and `Rectangle`
convert implicitly). The origin is the top-left corner, and integer coordinates are pixel boundaries: the pixel
`(x, y)` covers the square from `(x, y)` to `(x + 1, y + 1)`. A rectangle on integer coordinates is filled exactly, and
a one-pixel horizontal line is crisp when it runs through the middle of a row (`y + 0.5`). Shapes are clipped to the
canvas. A coordinate must be finite (`ArgumentException`) and no larger than 16,777,216 in magnitude
(`ArgumentOutOfRangeException`). Once a transformation of the canvas (or the place of a layer) is applied, a drawing
may go beyond that range: as browsers draw what is visible, what goes beyond it is cut by it (the canvas, with a margin
of millions of pixels around it), and only a coordinate that is no longer a finite number is rejected. `PointD` has the usual arithmetic (`+`, `-`, `*`, `/`, `DistanceTo`) and `RectangleD`
the usual helpers (`Center`, `Contains`, `Intersect`, `Union`, `Offset`, `Inflate`).

**Brushes**. A brush is a `SolidBrush`, a gradient, a `PathGradientBrush`, a `MeshGradientBrush`, an `ImageBrush` or a `PatternBrush` (see
Images and Patterns below). The `Opacity` of a brush, as `globalAlpha` of the HTML canvas, multiplies the alpha of its paint at each pixel
(at the precision of the canvas, `floor(a opacity + 1/2 + 2^-20)`), before its operator and its blend mode combine it
with the pixels: a paint at half its opacity that replaces the pixels (`CompositeMode.Source`) leaves them at half
their opacity. A `SolidBrush` paints one
color (an `Rgba32` or `Rgba64` converts implicitly to a brush). A `LinearGradientBrush` (between two points), a
`RadialGradientBrush` (around a center, up to a radius) and a `SweepGradientBrush` (around a center, by the angle) paint
the color of their `GradientStop`s at the center of each pixel; `SpreadMode` gives the colors beyond the stops: `Pad`
(default), `Repeat`, `Reflect`, or `Transparent` (nothing is painted where the parameter is outside the range from 0
to 1: a gradient that ends at its first and its last offsets). Gradients are positioned in canvas coordinates, whatever the shape they fill. Two
stops with the same offset make a hard edge, and stops are interpolated on alpha-premultiplied values, so a transparent
stop does not tint its neighbors.

`ColorSpace` says in which space the colors of two stops are mixed. `Encoded` (the default, as in CSS and SVG) mixes
the stored sample values: half way from red to green is a dark olive, (128, 128, 0). `LinearSrgb` mixes light, as
paints of light do: the yellow (188, 188, 0). `Oklab` mixes in a space made for it, where the lightness and the hue
change evenly: (208, 168, 0), with no dull band between two saturated colors. `Oklch` mixes the lightness, the chroma
and the hue of the same space, the hue along the shorter arc as CSS does for `in oklch`: an orange half way, and from
blue to yellow a teal where `Oklab` goes through a gray; the hue of a gray stop is the hue of the other stop. The stops
are taken as sRGB colors; at a stop, the color is the color of the stop in every space.

`Dither` (off by default) removes the bands a slow gradient shows on an image of 8 bits per component: each pixel is
rounded up or down by the 8x8 Bayer matrix instead of to the nearest sample, so that a few pixels average to the
color between two steps. The pattern is fixed (the same drawing gives the same pixels), a color that 8 bits hold
exactly is kept, and images of 16 bits or of floating-point components, whose steps do not show, are not dithered.

A radial gradient can spread from a `FocalPoint` that is not its center (a highlight on a sphere). With a
`FocalRadius`, it starts on a circle around that point instead of at the point: the gradient between two circles of
SVG 2 (`fr`) and of the HTML canvas (`createRadialGradient`). Inside the first circle, the color is the first stop (or
the gradient goes on, with the other spread modes). The circles can be anywhere: when the first one is not inside
the second one, the circles of the gradient form a cone, a position has the color of the largest parameter whose
circle goes through it (its radius not negative), as the HTML canvas defines, and what is outside the cone is not
painted. Two circles of the same center and the same radius paint the first stop inside and the last one outside
with `Pad`, and nothing with the other spread modes. A
sweep gradient goes around its center clockwise on the image, from `StartAngle` to
`EndAngle` (a full turn from the right of the center by default); its colors change abruptly at its start angle unless
it ends on the color it starts with, and that edge is not antialiased. Every gradient has a `Transform` that places it
on the canvas: the points of the gradient are given before it applies, so a scaling that is not the same on both axes
makes an elliptical radial gradient, and a rotation turns a gradient without recomputing its points. The constructor
of `RadialGradientBrush` with two half-axes (`radiusX`, `radiusY`) writes that ellipse directly: its circles are
stretched along y around the center (`RadiusY`), the focal point stays where it is given, and `Transform` can still
turn the ellipse.

A `PathGradientBrush` paints the colors of the vertices of a polygon (`Points`, `PointColors`) and of a `Center`
(`CenterColor`; the mean of the points by default), mixed across the triangles from the center to each edge (the
Gouraud shading of a fan of triangles): each pixel has the color at its center, interpolated from the three
corners of its triangle on alpha-premultiplied values, and a point has exactly its color. A position takes the color
of the first triangle that contains it, and nothing is painted outside the triangles: when the center sees every
edge (a convex polygon around it, a star), the triangles are the polygon. Each pixel tests the triangles in turn, so
the cost grows with the number of points.

A `MeshGradientBrush` paints a mesh of `MeshGradientPatch`es, surfaces bounded by four cubic Bézier curves with a color
at each corner, mixed bilinearly in the parameters of the surface: Coons patches (`CreateCoons`, from the 12 points of
the boundary, PDF shading type 6 and SVG 2 `meshgradient`) and tensor-product patches (`CreateTensorProduct`, from 16
control points, PDF shading type 7). Each pixel has the color of the parameters of its center; later patches cover
earlier ones, a folded patch shows its largest parameters as PDF specifies, and nothing is painted outside the patches.
The patches are cut into triangles less than a tenth of a pixel away from the surface, found through a grid of buckets.

**Images**. `canvas.DrawImage` draws a frame of another image: at a position (its pixels as they are), stretched to a
rectangle, a region of it stretched to a rectangle (a sprite of a sheet), or placed by an `AffineTransform` (turned,
skewed, mirrored: its edges are antialiased, and a quarter turn or a mirror keeps its pixels exactly), with an optional
opacity. An `ImageBrush`
paints any shape or text with an image: `Transform` places the image on the canvas, `WrapMode` gives the colors around
it (`Transparent` by default, `Pad`, `Repeat` for tiles, `Reflect`), or `WrapModeX` and `WrapModeY` for each direction
(a row of tiles, as `background-repeat: repeat-x` of CSS), `Sampling` chooses how the image is read, and
`Opacity` fades it as the opacity of any brush does. An image drawn on whole pixels without scaling keeps its pixels exactly; its pixels are converted
to the pixel format of the canvas like any brush color, and no color profile is applied.

**Images in perspective**. `DrawImage` with four points draws the image on a quadrilateral, as a plane seen in perspective: a
screenshot on the screen of a photograph, a label on a wall. The four corners of the image go to the four points
(top-left, top-right, bottom-right, bottom-left), straight lines stay straight, and what is further away is smaller.
The points must be the corners of a convex quadrilateral, in order around it (the other way around mirrors the
image); points that are all on a line draw nothing, and a parallelogram is an affine transformation, with the same
pixels. With `ImageSampling.Smooth`, each pixel of the canvas reads what it covers of the image, which changes from
the near side to the far side.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawPerspective;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawOnScreen(string photoPath, string screenshotPath, string outputPath)
{
    using var photo = Image.Load(photoPath);
    using var screenshot = Image.Load(screenshotPath);

    // Where the four corners of the screenshot go on the photo, from its top-left corner, clockwise. The
    // screenshot is larger than the screen: smooth sampling reads every pixel of it that a pixel of the photo covers.
    photo.Draw(canvas => canvas.DrawImage(
        screenshot.Frames[0],
        new PointD(40, 30),
        new PointD(180, 44),
        new PointD(176, 132),
        new PointD(36, 150),
        ImageSampling.Smooth));

    photo.Save(outputPath);
}
```
<!-- endref -->

**Patterns**. A `PatternBrush` paints a drawing that repeats: a callback draws a tile (a rectangle of the coordinates
of the pattern), and the tile is laid side by side in both directions, placed on the canvas by the `Transform` of the
brush. When a shape is painted, the tile is drawn once, on an image of the size it has on the canvas (under the
transformation of the brush, then the one of the canvas), then repeated like the image of an `ImageBrush`: a pattern
that is enlarged stays as sharp as its drawing, and a tile of a whole number of pixels placed on whole pixels keeps
the pixels of its drawing exactly. What the callback draws outside the tile is not painted. The callback must draw
the same thing every time (it runs again when the size of the tile changes, or after another pattern was painted),
and can use any brush but, directly or not, its own pattern. `WrapModeX` and `WrapModeY` say how the tile is laid in
each direction (`Repeat` by default; `Transparent` paints it once in that direction), and `SpacingX` and `SpacingY`
leave a gap after each tile, where nothing is painted: the spacing `background-repeat: space` of CSS computes. A
tile whose image would be much larger than what the canvas shows of it (more than four times the pixels of the bounds
of the clip and 65,536, or beyond the limits of the image) is drawn where the canvas shows it: along each axis where the
canvas shows less than a tile, the callback draws the tiles it shows (two at most, a mirrored one for `Reflect`), each
clipped to its tile, on an image of that part, at the same scale, so that the pixels are those of the whole tile. In
perspective, its image is drawn at the resolution those limits allow instead. The image of the tile has the
precision of the canvas (16-bit samples on a 16-bit canvas); `TilePrecision = PatternTilePrecision.EightBit` draws it
with 8-bit samples on every canvas, as browsers rasterize the drawing of a canvas (a CSS paint worklet) into an 8-bit
bitmap; on a wider canvas, its colors are those of the premultiplied 8-bit samples (`round(c a / 255) / a`).

A `PatternBrush` built from a `HatchStyle` and two colors repeats a tile of 8 by 8 pixels: lines (`Horizontal`,
`Vertical`, `Cross`, `ForwardDiagonal`, `BackwardDiagonal`, `DiagonalCross`) or a fraction of the pixels
(`Percent10` to `Percent90`, the pixels of lowest rank of the 8 by 8 ordered dither matrix, so that each percentage
lights the pixels of the lower ones). The tile starts at the origin of the canvas, so that shapes painted with the
same hatch line up, and on whole pixels each pixel has exactly the color of its pixel of the tile; a transparent
background leaves the pixels under it unchanged.

A callback is also what replays a drawing: keep a `DrawingAction`, and call it inside `canvas.Transform` wherever the
drawing is needed, at any size.

An `ImageSampling` is `Bilinear` (the default: the four pixels around a position, interpolated), `Nearest` (the pixel
that contains the position: an enlarged image keeps its pixels as squares), `Bicubic` (the sixteen pixels around a
position with the cubic filter of Mitchell and Netravali, `B = C = 1/3`, as browsers draw a scaled image with high
quality: the alpha clamped to the range from 0 to 1 and each color, multiplied by the alpha, to the alpha), `Smooth` or
`Box`.
A rectangle of an image that is not made of whole pixels, as the source rectangle of `drawImage` of the HTML canvas,
is drawn by `DrawImage(frame, RectangleD sourceRegion, destination, sampling)`: the position each pixel reads is brought
into it, to `[left + 1/2, right - 1/2]` when the image is interpolated (the middle when it is narrower than a pixel) and
to `[left, right)` for the nearest pixel, so that the pixels around it weigh as little as they can.
With the first three samplings, an image
that is drawn much smaller than it is skips pixels. `Smooth` reads every pixel of the image a pixel of the canvas
covers, with the weights of the interpolation stretched over them, so that a photograph drawn as a thumbnail has no
aliasing; an image that is not reduced is interpolated as with `Bilinear`, bit for bit. `Box` is the same, but a pixel
of the canvas is the average of what it covers of the image (each pixel of the image weighs the part of it inside the
columns and the rows covered), as the box-filtered mipmaps of browsers approximate it: the filter of `Smooth` is twice
as wide, and blends the edges of stripes that a reduction by a whole factor keeps aligned, which `Box` keeps sharp.
A position on the edge between two pixels takes half of each with the interpolation (a quarter of each of four on
their corner: the pixel of a canvas whose center comes from the corner of a black square in a blue image is three
quarters blue), and the pixel after the edge with `Nearest`. `DrawImage` takes the sampling
as an argument. Painting a pixel then costs as many pixels of the image as it covers: `Resize` an image that is drawn
many times, which also has sharper filters. The frame is read while it is drawn: it cannot be one of the frames the canvas draws on, but
it can be another frame of the same image when the drawing is on one frame (`ImageFrame.Draw`).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawCard;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ComposeCard(string photoPath, string outputPath)
{
    using var photo = Image.Load(photoPath);
    using var card = new Image<Rgba32>(320, 120);

    var shade = new LinearGradientBrush(new PointD(0, 0), new PointD(0, 120), [new GradientStop(0, Rgba32.ParseHex("#2B5876")), new GradientStop(1, Rgba32.ParseHex("#4E4376"))]);
    var portrait = new VectorPathBuilder().AddCircle(new PointD(60, 60), 40).Build();
    var ring = new Pen(Colors.White, 3);
    var rule = new Pen(new Rgba32(255, 255, 255, 160), 2) { DashPattern = [6, 4] };
    var gauge = new Pen(Colors.Gold, 6) { LineCap = LineCap.Round };

    card.Frames[0].Draw(canvas =>
    {
        // The pixels outside the rounded corners stay transparent
        canvas.FillRoundedRectangle(shade, new Rectangle(0, 0, 320, 120), 16);

        // The photo is stretched to the square around the circle, and only changes the inside of the circle
        canvas.Clip(portrait, clipped => clipped.DrawImage(photo.Frames[0], new Rectangle(20, 20, 80, 80)));
        canvas.Stroke(ring, portrait);

        // Dashes of 6 pixels and gaps of 4, then three quarters of a circle from its top, clockwise
        canvas.StrokeLine(rule, new PointD(120, 60), new PointD(300, 60));
        canvas.StrokeArc(gauge, new PointD(270, 30), 14, -90, 270);
    });

    card.Save(outputPath);
}
```
<!-- endref -->

**Layers**. `canvas.Layer(opacity, callback)` runs a callback whose drawings are made on a transparent image of the
size of the canvas, which is then drawn on the canvas as a whole. Shapes that overlap, drawn one after the other with a
translucent paint, show through each other; in a layer they are drawn as they are, then the whole is faded. A layer can
also be combined with the canvas by a compositing operator (see below): `CompositeMode.DestinationIn` makes a mask of
any drawing, a text included, and `DestinationOut` an eraser. A layer starts transparent and has the coordinates of
the canvas; layers and clips nest, and a clip that is active when a layer starts applies to the layer as a whole. The
image of a layer comes from the allocation scope of the image (4 bytes per pixel on an 8-bit color canvas, 8 bytes
otherwise) and is kept while the canvas lasts; a layer costs the clearing and the drawing of the pixels the clip can
show, so start a layer inside `Clip` when it covers a small part of a large canvas. `canvas.Layer(bounds, opacity, callback)` makes a
layer that holds the pixels of a rectangle only (the box of the rectangle on the canvas that the clip can show): its
image is rented when it starts and released when it ends, and what the callback draws outside it is not kept. Its
drawings are made by a canvas of their own, with the coordinates of the canvas, and give the pixels of a layer of the
whole canvas: an element of a page with an opacity costs the pixels of its box, however large the page.

The opacity of a layer is a coverage of what its operator makes, as the edge of a shape is: a pixel gets
`o R + (1 - o) D`, where `R` is the layer combined with the canvas `D` by the operator and the blend mode. With
source-over, this is the layer faded, then drawn. With the other operators it is not the group opacity of CSS, which
fades the layer, then combines it: with `CompositeMode.Plus`, opaque white at an opacity of 0.6 over an alpha of 0.6
gives an alpha of 0.84, where CSS gives 1, and a mask (`DestinationIn`) at half its opacity keeps half of what it does
not cover. For the result of CSS (group compositing), pass `LayerOpacity.Group`:
`canvas.Layer(0.6, draw, CompositeMode.Plus, BlendMode.Normal, LayerOpacity.Group)` multiplies the alpha of every pixel
of the layer by the opacity, as the opacity of a brush does, then combines the layer: 1 in the example, and a mask at
half its opacity keeps half of what it covers and nothing else. No other layer is made. `Layer(bounds, ...)` and
`BackdropLayer` take it too; with source-over, both modes draw the same pixels.

**Groups**. `canvas.Group(options, content, mask)` composites its drawings as a whole, as the transparency groups of
PDF (ISO 32000-2, 11.4) do. An isolated group (`GroupOptions.IsIsolated`, the default) starts transparent, as a layer.
A non-isolated group starts with the pixels under it, which its blend modes mix with: green multiplied in a group over
red is black, where an isolated group keeps green; when it ends, the pixels it started with are removed from its result
(the group alone is tracked on a plane of its own), so that they are not composited twice. In a knockout group
(`GroupOptions.IsKnockout`), each element drawn with `KnockoutElement(opacity, content, mask)` on the canvas of the group
is composited with the initial backdrop of the group, and replaces the elements before it in proportion to its shape:
two overlapping translucent squares show the second one only where they overlap. The callback of an element draws it
with an opacity of 1, the opacity and the mask of the element are applied when it ends, and the alpha of what it draws
counts as its shape; outside a knockout group, an element is drawn as if the callback drew with its opacity. The mask
of a group or of an element multiplies its alpha, by its alpha or its luminance (`GroupOptions.MaskMode`); then the
group is drawn with its opacity and blend mode. A group is a bounded layer of 16-bit samples, with one more plane when
it is not isolated, and an element of a knockout group is another; under a projective transformation, a group is drawn
as an isolated layer. A group only holds the pixels of the bounds of the clip that is active when it starts (and of
`GroupOptions.Bounds`): unlike a layer, it does not keep what is drawn around the clip, so a shadow or a blur inside the
group does not see it. Start the clip inside the group, or use a layer, when a shadow comes from outside the clip.

**Shadows**. `canvas.Shadow(color, offset, blur, callback)` draws what the callback draws with its shadow under it: a
drop shadow, or a glow when there is no offset. The drawings are made on a layer; the shadow is the alpha of that layer
(the shape of everything the callback drew, as a whole), blurred by a Gaussian blur of the given standard deviation,
moved by the offset and painted with the color, whose alpha makes the shadow translucent. A drawing that goes beyond
an edge of the canvas is taken to continue there, so that its shadow does not fade along that edge. The cost grows
with the pixels the clip can show and with the blur: draw the shadow of a small shape inside `Clip`, with room for the
shadow.

**Inner shadows**. `canvas.InnerShadow(color, offset, blur, callback)` draws what the callback draws with a shadow
inside it: the shadow cast on the drawing by what is around it, for a shape that looks cut out or pressed in. It is
computed as a shadow is, from what the layer lacks of opacity, and painted on the drawing only: the alpha of the
drawing does not change. A translucent drawing lacks opacity everywhere and is shadowed all over.

**Blurs**. `canvas.Blur(blur, callback)` draws what the callback draws out of focus: the drawings are made on a
layer, which is blurred as a whole (colors and alpha together, a transparent pixel not darkening its neighbors) by a
Gaussian blur of the given standard deviation, then drawn. `canvas.BlurBackdrop(blur)` blurs what is already drawn
instead, where the clip lets a drawing through: inside `Clip`, it is the frosted glass behind a panel, with the
antialiased edge of the clip. Both read what is around the pixels they change, and take a drawing that reaches an
edge of the canvas to continue beyond it.

**Color filters**. `canvas.Filter(matrix, callback)` gives new colors to what the callback draws, as a whole: the
drawings are made on a layer, each pixel of the layer gets the color a `ColorMatrix` makes of its own one (see
[Processing](#processing): gray levels, a tint, brightness, contrast, a negative), then the layer is drawn. A
photograph drawn in gray levels, an icon drawn in the color of a theme and a disabled button are one call each.
`canvas.FilterBackdrop(matrix)` gives new colors to what is already drawn instead, where the clip lets a drawing
through: the page behind a dialog that is dimmed, a region shown in gray levels, with the antialiased edge of the
clip.

**Filters and backdrops**. A `Filter` is what the `filter` and `backdrop-filter` properties of CSS apply: a
`BlurFilter` (a Gaussian blur, with one standard deviation or one per axis, and an `EdgeMode` for what it reads beyond
the edges of the canvas: by default what is drawn there and transparent beyond it, or the edges of the canvas extended,
wrapped or mirrored), a `ColorMatrixFilter` (the
filter functions that change colors), a `DropShadowFilter` (a shadow of the alpha, moved, blurred and colored, under
the drawing, or alone with `ShadowOnly`, as the shadows of the HTML canvas), a `QuantizeFilter` (the colors multiplied
by their alpha, and the alpha, rounded to a number of bits per sample: the result a browser stores in an 8-bit
premultiplied texture), and a `FilterChain` of them, applied one after the other. `canvas.Filter(filter, callback)` draws the callback on a layer that holds what the clip can show and
what the filter moves into it, then filters the layer and draws it. That includes what is drawn beyond the canvas
within the reach of the filter (its blurs, three deviations, and its offsets): a shape out of view casts its shadow on
the canvas, and a shape that goes beyond an edge stays opaque there when it is blurred, as the element of a page that
is scrolled does. The layer is then an image of its own, of the bounds of the clip with, on each side, a margin of what
the filter reads there (a shadow is only read from the side it is cast from; at most
the largest side of the canvas, and while it has at most four times the pixels of the bounds of the clip and 65,536,
within the limits of the image); filling the whole canvas in it fills the canvas, which fades at its edges.
A `DropShadowFilter` whose offset goes further than that margin is cast from a window of its own: the pixels the clip
shows, moved back by the offset, with the reach of the blur around them (also when a `QuantizeFilter` follows it in a
chain of two). The callback then draws twice (on the layer
and on that window; once, on the window, for a shadow alone), and the cost depends on what the clip shows and on the
blur, not on the length of the offset: a shape 1000 pixels beyond an edge of a small canvas casts its shadow on it.
`canvas.BackdropLayer(filter, bounds, opacity,
callback)` starts a layer with what is already drawn behind a rectangle, filtered (its pixels mirrored beyond its edges,
so that a blurred backdrop does not fade there): the callback draws on it, then it is drawn with its opacity, and the
clip around it gives it its shape. The lengths of a filter are lengths of the drawing: a transformation of the canvas
that enlarges the drawing enlarges its blurs and its offsets. `filter.TryGetBounds(bounds, out result)` gives the
rectangle a filter paints in when what it filters stays in a rectangle (a blur spreads by three deviations, a shadow
moves by its offset), to size an image or a layer that keeps the whole shadow; it returns `false` for a filter that can
paint anywhere (a color matrix that adds to the alpha, a blur that reads the edges of the canvas, a `FilterGraph`
without a region).

A `FilterGraph` is the `filter` element of SVG: primitives computed in order, each one reading the drawing
(`FilterInput.SourceGraphic`), its alpha (`FilterInput.SourceAlpha`), the result of the primitive before it (the
default) or of any earlier one (`FilterInput.FromResult(index)`), in its `Subregion` of the drawing and within the
`Region` of the filter: the canvas by default, or a rectangle that can go beyond it, within the reach of the filter. A primitive computes in linear light by default, as `color-interpolation-filters` of SVG, or in
sRGB with `ColorSpace`. The primitives are `FloodPrimitive`, `OffsetPrimitive` (between pixels too), `MergePrimitive`,
`TilePrimitive`, `ColorMatrixPrimitive` (the types `saturate`, `hueRotate` and `luminanceToAlpha` of SVG are the
matrices `ColorMatrix.CreateSaturation`, `ColorMatrix.CreateHueRotation` and `ColorMatrix.LuminanceToAlpha`),
`ComponentTransferPrimitive` (with a `TransferFunction` per component: table, discrete, linear or gamma),
`CompositePrimitive` (the operators of Porter and Duff, `Lighter` and `Arithmetic`), `BlendPrimitive`,
`GaussianBlurPrimitive` (a deviation per axis, and an `EdgeMode` relative to the subregion of its input),
`DropShadowPrimitive`, `MorphologyPrimitive` (erode or dilate), `ConvolveMatrixPrimitive` (a divisor, a bias added to
every component, `PreserveAlpha`, and an edge mode relative to its own subregion, in which an input is transparent
outside its subregion: the bias colors what is around a smaller input, as browsers do), `DisplacementMapPrimitive`, `TurbulencePrimitive` (the
noise of the reference code of SVG, with `StitchTiles`), and `DiffuseLightingPrimitive` and `SpecularLightingPrimitive`
with a `DistantLight`, a `PointLight` or a `SpotLight`, and `ImagePrimitive`, whose result is what a callback draws
(an image, or an element that `feImage` refers to).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawFilterGraph;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawGlowingRing(string outputPath)
{
    using var image = new Image<Rgba32>(160, 160, new Rgba32(16, 20, 40));

    // <feMorphology in="SourceAlpha" operator="dilate" radius="3"/> <feGaussianBlur stdDeviation="6"/>
    // <feFlood flood-color="#33ccff"/> <feComposite operator="in" in2="(the blur)"/>
    // <feMerge> <feMergeNode in="(the glow)"/> <feMergeNode in="SourceGraphic"/> </feMerge>
    var glow = new FilterGraph(
        new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 3, 3) { Input = FilterInput.SourceAlpha },
        new GaussianBlurPrimitive(6),
        new FloodPrimitive(new Rgba32(51, 204, 255)),
        new CompositePrimitive(FilterCompositeOperator.In, FilterInput.FromResult(1)),
        new MergePrimitive(FilterInput.FromResult(3), FilterInput.SourceGraphic));

    image.Draw(canvas => canvas.Filter(glow, ring => ring.StrokeCircle(new Pen(new Rgba32(255, 255, 255), 6), new PointD(80, 80), 40)));
    image.Save(outputPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawFilters;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawFrostedCard(string photoPath, string outputPath)
{
    using var image = Image.Load(photoPath);
    var card = new RectangleD(24, 24, image.Width - 48, 80);
    var shape = new VectorPathBuilder().AddRoundedRectangle(card, 16).Build();

    // backdrop-filter: blur(16px) saturate(1.4), and filter: drop-shadow(0 4px 12px rgb(0 0 0 / 47%))
    var glass = new FilterChain(new BlurFilter(8), new ColorMatrixFilter(ColorMatrix.CreateSaturation(1.4)));
    var lift = new DropShadowFilter(new Rgba32(0, 0, 0, 120), new PointD(0, 4), 6);

    image.Draw(canvas =>
    {
        // The card starts with what is behind it, blurred, inside its rounded corners, then is lightened
        canvas.Clip(shape, clipped => clipped.BackdropLayer(glass, card, 1, panel => panel.Fill(new Rgba32(255, 255, 255, 60))));

        // The badge and its shadow, as a whole
        canvas.Filter(lift, badge => badge.FillCircle(Colors.Gold, new PointD(card.Right - 30, card.Bottom - 30), 14));
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Masks**. `canvas.Mask(mask, content, mode)` keeps what one callback draws only where another one draws: the content
is drawn on a layer, the mask on a layer of its own, and each pixel of the content is kept in proportion to the mask
there. With `MaskMode.Alpha` (the default), the mask is the alpha of its drawings, whatever their colors: a shape, a
text, a gradient to a transparent color. With `MaskMode.Luminance`, as in the masks of SVG, it is the luminance of
their colors multiplied by their alpha: white keeps, black removes, and a gradient from white to black fades.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawBadge;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawBadge(string outputPath)
{
    using var image = new Image<Rgba32>(220, 120, Colors.WhiteSmoke);
    var card = new RectangleD(30, 24, 160, 64);
    var face = new LinearGradientBrush(new PointD(0, 24), new PointD(0, 88), [new GradientStop(0, Rgba32.ParseHex("#4F8EF7")), new GradientStop(1, Rgba32.ParseHex("#2456C8"))]) { ColorSpace = GradientColorSpace.Oklab };
    var shine = new SolidBrush(new Rgba32(255, 255, 255, 90)) { BlendMode = BlendMode.SoftLight };
    var mark = new SolidBrush(Colors.White);

    image.Draw(canvas =>
    {
        // The card and its shadow: black at a third of its opacity, 6 pixels down, blurred
        canvas.Shadow(new Rgba32(0, 0, 0, 85), new PointD(0, 6), 5, shadowed =>
            shadowed.FillRoundedRectangle(face, card, new CornerRadii(18, 18, 4, 18)));

        // A light that lightens the top of the card without hiding it, only where the card is
        canvas.Clip(new VectorPathBuilder().AddRoundedRectangle(card, new CornerRadii(18, 18, 4, 18)).Build(), clipped =>
            clipped.FillEllipse(shine, new PointD(110, 20), 120, 34));

        // Two disks that overlap, faded together: they do not show through each other
        canvas.Layer(0.6, layer =>
        {
            layer.FillCircle(mark, new PointD(96, 56), 16);
            layer.FillCircle(mark, new PointD(118, 56), 16);
        });
    });

    image.Save(outputPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawGlass;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawGlassPanel(string photoPath, string outputPath)
{
    using var image = Image.Load(photoPath);
    var bounds = new RectangleD(16, 16, image.Width - 32, 72);
    var panel = new VectorPathBuilder().AddRoundedRectangle(bounds, 14).Build();
    var track = new RectangleD(bounds.X + 16, bounds.Bottom - 26, bounds.Width - 32, 12);
    var fade = new LinearGradientBrush(new PointD(track.X, 0), new PointD(track.Right, 0), [new GradientStop(0, Colors.White), new GradientStop(1, Colors.Black)]);

    image.Draw(canvas =>
    {
        // Frosted glass: what is behind the panel is blurred, then lightened, inside the panel only
        canvas.Clip(panel, glass =>
        {
            glass.BlurBackdrop(6);
            glass.Fill(new Rgba32(255, 255, 255, 70));
        });

        // A light on the panel, out of focus
        canvas.Blur(5, glow => glow.FillCircle(Colors.Gold, new PointD(bounds.X + 30, bounds.Y + 24), 8));

        // The track of a gauge, pressed into the panel: the shadow of its edge falls inside it, from the top
        canvas.InnerShadow(new Rgba32(0, 0, 0, 150), new PointD(0, 2), 1.5, well =>
        {
            well.FillRoundedRectangle(Colors.WhiteSmoke, track, 6);

            // Its level fades out to the right: it is kept by the luminance of a gradient from white to black
            well.Mask(
                mask => mask.Fill(fade),
                level => level.FillRoundedRectangle(Colors.SeaGreen, track, 6),
                MaskMode.Luminance);
        });
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Operators**. A brush is painted over the pixels (`CompositeMode.SourceOver`) unless its `CompositeMode` says
otherwise. The modes are the compositing operators of Porter and Duff: `Source` replaces the pixels, alpha included (a
transparent color erases), `DestinationOut` erases them where the paint is opaque (an eraser, with any shape and any
gradient), `DestinationOver` paints behind them, `DestinationIn` keeps them where the paint is opaque (a mask),
`SourceIn`, `SourceOut`, `SourceAtop`, `DestinationAtop` and `Xor` combine both, `Clear` erases whatever the paint
is, and `Plus` adds the paint to the pixels, light to light, up to white (`plus-lighter` of CSS, `lighter` of the
HTML canvas). An operator gives the result where a shape covers a pixel entirely; a pixel covered in part is that result for the
part that is covered and what it was for the rest, so a pixel the shape does not touch never changes. `canvas.Clear`
replaces every pixel by a color (`Colors.Transparent` erases the canvas).

**Blend modes**. `Brush.BlendMode` mixes the color of a paint with the color of the pixels before the operator
combines them: `Multiply` darkens (a shadow, a texture, a tint over a photograph), `Screen` lightens (a glow),
`Overlay`, `HardLight` and `SoftLight` do one or the other by the lightness of the pixel or of the paint, `Darken` and
`Lighten` keep the darker or the lighter color, `ColorDodge` and `ColorBurn` brighten or darken the pixel to reflect
the paint, `Difference` and `Exclusion` invert, and `Hue`, `Saturation`, `Color` and `Luminosity` take some of the
three from the paint and the rest from the pixel (`Color` tints a gray image). These are the blend modes of CSS and
of image editors, with the formulas of the W3C. A paint keeps its own color on a transparent pixel, since there is
nothing to mix it with. `canvas.Layer` takes a blend mode too, and mixes a whole drawing with the canvas at once.

**Pens**. A `Pen` is a brush and a width, centered on the path, with a `LineJoin` for the corners (`Miter` by default,
beveled beyond `MiterLimit`; `Round`; `Bevel`) and a `LineCap` for the ends of open contours (`Butt` by default; `Round`;
`Square`). The parts of a stroke that overlap are painted once, also with a translucent paint. A stroke is what the
segment of the width of the pen perpendicular to the path sweeps along it, as the HTML canvas defines it: along a
curve, the ends of the stroke, its caps and the joins with what follows are perpendicular to the curve (not to its
last chord), and a pen wider than the diameter of an arc reaches beyond its center, up to half the width minus the
radius, without painting the rest of the disk around the center.

`Pen.Alignment` puts the stroke on one side of its path: `Inside` what the path fills (an outline that does not make
a shape larger, or go over what is next to it) or `Outside` it (an outline that does not cover the shape: the outline
of a text). Such a stroke is the stroke of a pen twice as wide, of which a clip keeps one side.

`Pen.StartMarker` and `Pen.EndMarker` draw a shape at the ends of the open contours: a `LineMarker`, which is
`Arrow` (the head of an arrow, whose tip is exactly the end of the path), `Circle`, `Square`, `Diamond`, or any
`VectorPath` given in units of the width of the pen, with the end of the contour at its origin and the direction of
the contour along its x axis. A marker is scaled by the width of the pen, turned to the direction of the contour at
that end, and painted with the stroke as one shape; its `Inset` shortens the stroke so that it does not show beyond a
marker that narrows to a point. Closed contours have no marker; with dashes, the markers are at the ends of the
contour.

`Pen.ScalesWithTransform = false` keeps a pen as it is under a transformation of the canvas: the path is transformed,
then stroked, so the width, the dashes and the markers of the pen stay in pixels. A chart, a map or an icon that is
drawn in coordinates of its own, inside `canvas.Transform`, then has lines of the same width at every scale, where
the default pen is enlarged with the drawing (and is wider in one direction when the scaling is not the same along
both axes). A pen of width 0 is a hairline, as in Skia: one pixel of the canvas wide whatever the transformation,
the pen of width 1 that the transformation does not apply to. A dash of length 0 is drawn by its caps alone, turned
to the direction of the path at its point: a dot for round caps, a square for square caps, nothing for butt caps.

**Dashes**. `Pen.DashPattern` cuts a stroke into dashes: a list of lengths in pixels, alternately of a dash and of a
gap, repeated along each contour (`[6, 3]` is dashes of 6 and gaps of 3; a pattern of an odd number of lengths is used
twice, so `[4]` is dashes of 4 and gaps of 4). `DashOffset` is where a contour starts in the pattern. Each dash is
stroked as an open contour: it gets the caps of the pen at both ends and its joins at the vertices it goes through, and
a dash of length zero is drawn by its caps alone (`[0, 5]` with round caps is a dotted line). The last dash of a closed
contour continues with the first one, as one dash, when the contour ends in the middle of a dash. Lengths are measured
along the path as it is drawn, and are not rounded; a pattern must be at least 1/1024 of a pixel long.

**Precision**. On a canvas of 8-bit samples, every draw call rounds its result to 8 bits, and many translucent
drawings on top of each other, nested layers and filters accumulate those roundings. `canvas.HighPrecision(callback)`
draws the callback on a copy of the pixels the clip can show with 16-bit samples and alpha (layers started in it have
16-bit samples too), which starts with the pixels of the canvas and replaces them when the callback returns, as
`CompositeMode.Source` does through the clip: each color is rounded once. It costs 8 bytes per pixel the clip shows,
for each frame, while the callback runs; on a canvas of 16-bit samples, the callback draws on the canvas itself.

**Antialiasing and linear light**. `canvas.Antialiasing(false, callback)` draws with hard edges, as browsers do: a
pixel is painted entirely when its center is inside the shape, and not at all otherwise. An opaque paint then writes its color
and nothing else, which pixel art, masks of whole pixels and images that keep the colors of a palette need.
`canvas.Compositing(CompositingSpace.LinearSrgb, callback)` combines the paints with the pixels in linear light
instead of on the stored sample values: the samples are decoded with the transfer function of the image, combined
and encoded again. The edge of a shape, a translucent paint and a shadow then mix light as light mixes: with sRGB
samples, half of white over black is the gray 188 instead of 128, and a thin light line on a dark background keeps
its weight. The function is sRGB for an untagged image or a profile recognized as sRGB, and the transfer
characteristics of a CICP description otherwise, as for `ResizeWorkingSpace.LinearSrgb`. With another ICC profile,
each channel is decoded and encoded by its tone curve in the profile (Display P3, Adobe RGB and the other
matrix-based profiles, and monochrome ones); a profile that only has lookup tables is rejected. `Blur` and
`BlurBackdrop` then blur light too: red next to green blurs to a yellow, not to a dark olive.

**Colors of a profile**. The color of a paint is sample values of the image, whatever its color space: the red
(255, 0, 0) is the most saturated red an image can hold, which is not the same color on an sRGB image and on a
Display P3 one. `canvas.PaintProfile(profile, callback)` says what the colors of the paints are instead: inside the
callback, a color is a color of an ICC profile (`IccProfile.Srgb` for the colors of CSS, of a design tool or of
`Colors`), and it is converted to the color space of the image, the one of its ICC profile, else of its CICP color
description, else sRGB. The red of sRGB then is (234, 51, 35) on a Display P3 image, and looks the same on both. The
colors that are converted are those the caller gives: solid brushes, the stops of gradients (a gradient that mixes
light or Oklab values mixes the colors as given, then converts each color it obtains), the color of a shadow and of
`Clear`, the brushes of a text, the colors of the filters (a `DropShadowFilter`, a flood, a light, and what the
callback of an `ImagePrimitive` paints). What is samples already is not: images that are drawn (convert them with
`ConvertColorProfile` first), the glyphs a font draws with its own colors, the constants of a color matrix. On a
grayscale image, a color becomes the gray that has its luminance. A color the image cannot hold is clipped,
component by component, and an image of PQ or HLG samples is rejected, since the light of the white of a paint among
them is a choice.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawColorManaged;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawBrandColors(string inputPath, string outputPath)
{
    // A photograph whose ICC profile is not the one of sRGB (Display P3, Adobe RGB): its samples are not sRGB colors
    using var image = Image.Load(inputPath);
    var brand = Rgba32.ParseHex("#E63946");
    var label = new RectangleD(8, 8, 96, 24);
    var outline = new Pen(Colors.White, 2);

    image.Draw(canvas =>
    {
        // The colors of the callback are colors of sRGB: they are converted to the color space of the image, so
        // that the banner has the color its hexadecimal value means, whatever the profile of the photograph
        canvas.PaintProfile(IccProfile.Srgb, managed =>
        {
            managed.FillRoundedRectangle(brand, label, 6);
            managed.StrokeRoundedRectangle(outline, label, 6);
        });
    });

    // The profile of the photograph is kept: the file still says what its samples are
    image.Save(outputPath);
}
```
<!-- endref -->


<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawRendering;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawSprite(string outputPath)
{
    using var image = new Image<Rgba32>(32, 32, Colors.Black);
    var thin = new Pen(Colors.White, 1);

    image.Draw(canvas =>
    {
        // Without antialiasing, every pixel is the paint or what was there: the colors stay those of the palette
        canvas.Antialiasing(enabled: false, sprite =>
        {
            sprite.FillCircle(Colors.Gold, new PointD(16, 18), 9);
            sprite.FillRectangle(Colors.Crimson, new RectangleD(11.5, 14.5, 9, 3));
        });

        // In linear light, the edge of a thin light line on a dark background is not darker than the line
        canvas.Compositing(CompositingSpace.LinearSrgb, light => light.StrokeLine(thin, new PointD(2, 2.3), new PointD(30, 5.7)));
    });

    image.Save(outputPath);
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawOnAnimation;format=md-fenced-code-block;dedent=true -->
```csharp
public static void MarkAnimation(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);
    var marker = new Pen(new Rgba32(255, 255, 0, 200), 4) { LineCap = LineCap.Round };

    // Image.Draw paints every frame and the poster identically; the callback runs once
    image.Draw(marker, static (canvas, pen) =>
    {
        // Coordinates are in pixels, with sub-pixel precision; shapes are clipped to the canvas
        var center = new PointD(canvas.Width / 2.0, canvas.Height / 2.0);
        var radius = Math.Min(canvas.Width, canvas.Height) / 4.0;
        canvas.StrokeCircle(pen, center, radius);
        canvas.StrokeLine(pen, new PointD(center.X - radius, center.Y), new PointD(center.X + radius, center.Y));
    });

    image.Save(outputPath);
}
```
<!-- endref -->

**Rendering**. The result is defined exactly and does not depend on the platform:

- **Coverage.** Each pixel is painted in proportion to the area of it that is inside the shape, rounded to the nearest
  1/65536 (ties upward). The area is exact, including where the contours of a shape overlap or intersect themselves: two
  contours over the same half of a pixel cover half of it, not all of it. A pixel that is not covered is left
  untouched, bit for bit.
- **Curves.** Curves, ellipses, arcs, round joins and round caps are replaced by chords that stay within 1/16 of a pixel of
  them, or of the tolerance `canvas.Flattening(tolerance, callback)` sets for what the callback draws (from 1/1024 to
  1/16): shapes drawn as different curves in a page and in its reference then differ less on their edges, at the cost
  of about 1.4 times the chords each time the tolerance is halved. The queries of a path keep 1/16. A part of a round
  join or cap whose box is outside the canvas may be replaced by a single chord: what is between them is not seen. The
  vertices of the chords are not part of the contract.
- **Strokes.** A segment is a rectangle; a chord next to a vertex of a curve is the area between the perpendiculars to
  the curve at its ends (the bisector of the normals of the chords at a vertex, and at an end of the curve the normal
  of the end chord turned away from the next one by half the angle between them), split into two triangles where they
  cross within the pen, with the half of its rectangle on the outer side of the turns. Round joins fill the outer side
  of the vertices of a curve. The pieces are filled as one shape: their overlaps are covered once. `Offset` and a
  synthetic bold, which need what is within a distance of an outline rather than what a pen sweeps, keep a rectangle
  for every chord and the directions of the chords.
- **Colors.** Brush colors are sample values in the color space of the image: no color profile is applied, unless
  `PaintProfile` gives one. A color of a profile is its 16-bit red, green and blue values converted as
  `IccColorTransform` converts them, from the profile to the ICC profile of the image, or to its CICP color space (the
  connection space, the inverse of the matrix of the primaries adapted to D50 by the linear Bradford transform, then
  the function of the transfer characteristics, which clips), and rounded to 16-bit samples; a grayscale image gets
  the one sample of the conversion as red, green and blue. A color is
  then converted to the pixel format of the frame with the rules of `CloneAs` (Rec. 709 luma on grayscale frames,
  rounding to 8 bits on 8-bit frames); its alpha stays the opacity of the paint, also on frames without alpha.
- **Compositing.** The paint is composited over the pixels (source-over) on the stored sample values, with straight
  alpha and exact integer arithmetic, rounded to nearest with ties upward. A full coverage with an opaque color writes
  that color exactly; frames without alpha stay opaque; a pixel that would stay fully transparent is not written and
  keeps its hidden color. A gradient whose stops have the same color paints exactly what a solid brush paints. A
  gradient that mixes its colors in linear light, in Oklab or in Oklch computes them at 16 bits with the power and cube root
  functions of the platform, as `ResizeWorkingSpace.LinearSrgb` does: a sample within about 1e-12 of a rounding
  boundary can differ by one from a platform to another.
- **Operators.** The other compositing operators use the same exact arithmetic and the same rounding. A pixel whose
  alpha becomes zero becomes transparent black. A frame without alpha stays opaque: its pixels get the color the result
  would have over black, so an eraser darkens them. `Plus` clips its sums to one: the alpha of the result is
  `min(as + ad, 1)`, and each of its colors multiplied by its alpha `min(as sc + ad dc, 1)`.
- **Blend modes.** With the colors as fractions of one, a paint `s` on a pixel `d` of alpha `ad` takes the color
  `(1 - ad) s + ad B(s, d)`, where `B` is the function of the mode in "Compositing and Blending Level 1" of the W3C. It
  is computed in double precision with additions, multiplications, divisions and square roots only, rounded to the
  nearest sample value (ties upward), then composited with the exact arithmetic above. The modes that take a color as
  a whole use the luminosity `0.3 R + 0.59 G + 0.11 B`; a gray level is a color without saturation.
- **Images.** The color an image gives a pixel is the color it has at the position the center of the pixel comes from:
  the four pixels around that position, weighted by their distance to it, interpolated at 16 bits on alpha-premultiplied
  values and rounded to nearest (or the pixel that contains the position, with nearest sampling). At the center of a
  pixel of the image, it is that pixel exactly. With smooth sampling, a pixel of the canvas that covers `sx` columns
  and `sy` rows of the image (the lengths of the rows of the inverse of the transformation, at least 1, at most the
  size of the region) reads the pixels whose centers are less than `sx` and `sy` away from that position, with the
  weights `(1 - dx / sx) (1 - dy / sy)`; the weights of the pixels that are outside a transparent image count for the
  alpha. With box sampling, each pixel of the image has the weight of the length of its part inside `[u - sx / 2, u + sx / 2]`
  times the one inside `[v - sy / 2, v + sy / 2]`, in the same order. The opacity of an image multiplies the coverage,
  as a clip does.
- **Floating-point canvases.** On an `RgbaFloat` or `RgbaHalf` frame, paints keep their 16-bit colors and are combined
  with the stored values in double precision, with the formulas of the operators and of the blend modes on fractions of
  one, without rounding to a grid and without clipping the colors; each result is stored to the nearest value of the
  format, and a full coverage with an opaque paint writes `v / 65535`. `Plus` adds light: its colors are not clipped
  (alpha still is). A color matrix (`Filter`, `FilterBackdrop`, `ApplyColorMatrix`) is applied to the values in place,
  colors unclipped and alpha kept in [0, 1]. Linear light uses the values of an image labeled linear as they are; other
  labels decode only samples in [0, 1], and reject the others (and the tone curves of an ICC profile). What reads the
  pixels of a frame back as 16-bit colors (drawing an image or a layer, patterns, filter graphs, shadows, blurs, groups,
  backdrops) rejects samples outside [0, 1] and works on their 16-bit colors.
- **Layers.** A layer is an image with colors and alpha (`Rgba32` on an `Rgba32`, `Bgra32` or `Rgb24` canvas,
  `Rgba64` otherwise) on which the drawings follow the rules of any frame. When it ends, it is drawn as an image is on
  whole pixels: its pixels are converted to the pixel format of the canvas like brush colors, and its opacity
  multiplies the coverage (of what the operator makes, not the alpha of the layer). With `LayerOpacity.Group` and an
  operator other than source-over, the opacity `o` multiplies the alpha `a` of each converted pixel instead, as the
  opacity of a brush does (`floor(a o + 1/2 + 2^-20)`), and the coverage is the one of the clip. A drawing of opaque colors on whole pixels is the same in a layer as on the canvas;
  elsewhere the alpha of the layer is rounded to its samples before it is drawn, which can change a sample by one.
- **Shadows.** With the alpha of the pixels of the layer as fractions of one, extended beyond the layer by its pixels
  on the edges, the shadow of a pixel is the alpha blurred by the weights of a Gaussian blur (see `GaussianBlur`) at
  the position the offset moves it to, interpolated between the four pixels around it, and rounded to a coverage
  (`floor(65536 s + 1/2)`); the color of the shadow is composited with that coverage as a shape is.
- **Transformations.** Under a transformation of the canvas, a shape is flattened as it is given, by chords that
  stay within 1/16 of a pixel of its curves divided by the largest factor the transformation enlarges a length by,
  then its vertices are transformed: on the canvas the chords stay within 1/16 of a pixel. A stroke is the stroke of
  the path as it is given, transformed the same way; with a pen that does not scale with the transformation, it is
  the stroke of the path flattened that way, its vertices transformed first. A brush is placed by its own transformation, then by the one of
  the canvas. A shape with straight sides is, bit for bit, the transformed path. A dashed stroke is cut into the
  dashes that can change a pixel of the canvas: the part of the drawing the canvas shows is the intersection of four
  half-planes of the drawing, around which the dashes are cut.
- **Range of the coordinates.** A vertex is checked once it is transformed, where it is on the canvas (a layer of a
  rectangle is where the canvas has it). From the first vertex of a fill (a shape, a clip path, the rectangle of an
  image, the outline of a glyph) whose magnitude exceeds 16777216, its contours are cut one side after the other by
  the square `|x| <= 16777216`, `|y| <= 16777216` (Sutherland and Hodgman): the points where a contour crosses a side
  are on it exactly and on the segment up to the rounding of one product and one sum, and the parts outside are
  replaced by segments along the sides, which keeps the winding number of every point of the square. The same cut
  applies to each piece of a stroke that goes beyond the square, and to the pieces of a stroke whose pen does not
  scale once its path does (its dashes and joins are those of the whole path). A drawing that stays in the square is
  drawn as it was, bit for bit. A Bézier curve is cut into at most 2^24 chords. A coordinate that is not a finite
  number once transformed throws `ArgumentOutOfRangeException`; the offset of a shadow is limited to four times the
  range.
- **Projective transformations.** A projective transformation whose `W` is the same positive number everywhere is the
  affine transformation it divides to, bit for bit. Otherwise, each contour of a shape, and each piece of a stroke,
  is cut in the coordinates of the drawing by the four half-planes where `|X| <= 16777216 W` and
  `|Y| <= 16777216 W`, then its vertices are divided by `W`: a polygon is, bit for bit, the polygon of the images of
  its vertices. A Bézier curve is halved until each part needs at most 8 chords, cut at uniform parameters, for a
  bound of the factor the transformation enlarges a length by on the part of the rectangle of its control points
  that is seen (`(|A| + D |c|) / W`, `A` the four coefficients of x and y, `c = (M13, M23)`, `D` the distance from
  the origin to a corner of the canvas, `W` its smallest value there); an arc is halved while its chord is further
  from it than 1/16 of a pixel divided by that bound on the triangle that contains it. The bound is limited to
  65536, and a part that is not seen gets 1/1024. The color of a brush is its color at the point the center of the
  pixel comes from through the inverse of the transformation; where that point is beyond the horizon, the pixel has
  no color. A shadow, a blur and a color glyph are drawn on an image of a rectangle of the plane (the part of it the
  clip shows, with the reach of the effect around it, or the box of the glyph), scaled by the largest singular value
  of the four coefficients of x and y divided by `|M33|` (between 1/1024 and 1024, and smaller when the image would
  have more than 4,194,304 pixels, or more than 16 times the pixels of the bounds of the clip), then that image is drawn as an image is, placed by the transformation of its
  pixels, with smooth sampling and nothing around it; the tile of a pattern has the size that scaling gives it. A
  transformation whose determinant is at most 2^-40 of the product of the lengths of its rows shows the plane from
  its edge, and draws nothing.
- **Clips.** The coverage of a pixel under a clip is the product of the coverage of the shape and of the coverage of
  the clip, rounded to the nearest 1/65536 (ties upward). It is the area of what the shape and the clip have in common
  wherever one of them covers the pixel entirely; on a pixel that both only cover in part, it is the product of the two
  areas.
- **Perspective.** An image on a quadrilateral is placed by the projective transformation that maps the corners of
  the image to the four points: the color of a pixel is the color the image has at the position its center comes
  from, by the rules of any image. With smooth sampling, `sx` and `sy` are the lengths of the derivatives of that
  position at the center of the pixel.
- **Patterns.** With `w` and `h` the width and the height the tile and its spacing have on the canvas, its image has
  `max(1, ceil(w - 1/1024))` columns and as many rows computed from `h`, with colors and alpha (8-bit samples on an
  8-bit color canvas, 16-bit samples otherwise, or 8-bit samples with `PatternTilePrecision.EightBit`). The callback draws on it through a transformation that maps the
  tile and its spacing to the image, clipped to the tile when there is a spacing, and the shape is painted with that
  image, laid by the wrap modes of the brush, with bilinear interpolation.
- **Masks.** A mask is a layer combined with the layer of its content by `DestinationIn`. A luminance mask first
  replaces the alpha `a` of each of its pixels by `round(a Y / M)`, where `Y` is the Rec. 709 luma of the pixel on
  its stored samples (the gray level of `Grayscale`) and `M` the largest sample value.
- **Blurs.** With the pixels read as 16-bit colors, their alpha and each color multiplied by its alpha are blurred by
  the weights of a Gaussian blur (see `GaussianBlur`), rows then columns, the pixels beyond those of the canvas being
  the nearest ones; the result is the alpha `floor(A + 1/2 + 2^-20)` and the colors `floor(65535 P / A + 1/2 + 2^-20)`,
  converted to the pixel format like brush colors. Intermediate values are kept in single precision. The blur of the
  backdrop replaces a pixel in proportion to the coverage of the clip. In linear light, each color is decoded
  before it is multiplied by its alpha, and the colors of the result are `floor(65535 encode(P / A) + 1/2 + 2^-20)`.
- **Color filters.** The matrix is applied to the stored samples of the pixels of the layer, or of the canvas, with
  the arithmetic of `ApplyColorMatrix` (see **Color matrices**): 8-bit samples on a layer of an 8-bit color canvas,
  16-bit samples otherwise. A pixel the clip covers entirely gets the samples of the result; a pixel on the edge of
  the clip is replaced in proportion to the coverage of the clip, as a paint of that color drawn with
  `CompositeMode.Source` replaces it.
- **Filters.** The pixels of a filtered layer, or of a backdrop, are read as 16-bit colors, each multiplied by its
  alpha, as fractions of one in single precision. A blur of a deviation `s` under 2 pixels adds the pixels with the
  weights of `GaussianKernel` in double precision; from 2 pixels, it is three box blurs of `d = floor(3 sqrt(2 pi) s / 4 + 1/2)`
  pixels (centered when `d` is odd; otherwise ending on the pixel, starting on it, then of `d + 1` pixels centered on
  it), as SVG defines it; the rows then the columns, the pixels beyond the canvas (or the rectangle of a backdrop) given by the edge
  mode and those beyond the layer being transparent. The transparent edge mode reads the pixels the layer holds beyond
  the canvas; the drop shadow too. A color matrix is applied to the colors without alpha, clipped to
  the range from 0 to 1. A drop shadow is the alpha at the position the offset moves each pixel from (the four pixels
  around it, interpolated), blurred with transparent edges, multiplied by the color of the shadow, under the pixels
  unless the shadow is alone. A drop shadow cast from beyond the margin of the layer is computed on a window of its
  own: the bounds of the clip moved back by the whole part `D` of the offset on the canvas, with `3s + 2` pixels
  around them (fewer when the window would have more than four times the pixels of the bounds of the clip and 65,536,
  or exceed the limits of the image), where the rest of the offset (from 0 to 1) moves the alpha; the
  shadow of a pixel `p` is the one of `p - D` there, and the pixels are those of a layer that holds everything but for
  the sums of the box blurs, which start elsewhere (below a deviation of 2 pixels, they are the same bit for bit). A
  shadow cast from more than four times the range of the coordinates is transparent. The result is rounded to the samples of the layer: the alpha as
  `floor(M a + 1/2 + 2^-20)` and the colors as `floor(M p / a + 1/2 + 2^-20)`. Under a transformation that scales the
  axes, the lengths of a filter of a layer are multiplied by the scale of their axis and its offsets by the
  transformation; under one that turns, skews or is projective, the layer is drawn and filtered on an image of the plane
  of the drawing, which is then drawn transformed. The lengths of a filter of a backdrop go through the linear part of
  the transformation.
- **Filter graphs.** Every primitive of a `FilterGraph` has a result of the size of the filtered surface, in single
  precision, transparent outside its subregion: the pixels whose center is in the box of the image of its rectangle on
  the canvas, within the region of the filter. A primitive that computes in linear light reads each input converted
  once (each color divided by the alpha, decoded by the transfer function of sRGB, multiplied by the alpha again), and
  its result is encoded the same way when a primitive in sRGB reads it, or at the end; an offset, a tile and a flood
  are not converted. An offset interpolates the four pixels around the position it reads; a
  composite, a merge and a blend work on colors multiplied by their alpha (a blend with the straight colors of
  `BlendMode`); a color matrix and the transfer functions work on straight colors and are clamped to the range from 0
  to 1, and an arithmetic composite is clamped and each of its colors limited to its alpha. Sums are made in double
  precision and kept in single precision; the result is rounded as the result of any filter. A morphology works on
  colors multiplied by their alpha, with radii rounded to whole pixels of the canvas; the weights of a convolution
  matrix are one pixel of the canvas apart; a displacement map takes the nearest pixel, and reads its map without the
  alpha of the colors, in the colors of the primitive, and its input in its own colors. A turbulence is the reference
  code of "Filter Effects Module Level 1" transcribed (additions, multiplications, divisions and square roots only), at
  the point of the drawing of the top left corner of each pixel, at most 32 octaves. A lighting takes the normals of
  the surface from the Sobel kernels of the specification (with those of its edges and corners at the edges of the
  region of the filter), the pixels at the top left corner of their pixel and at the height `surfaceScale A`; that
  height and the one of a light are multiplied by the square root of the product of the scales of the axes; its powers use `Math.Pow`.
  The transfer function of sRGB of the filter graphs uses no function of the platform: its power is a polynomial of
  degree 5 on each of 256 segments of every power of two, within a few units in the last place of double precision of
  the exact function, so the colors of the primitives are the same on every platform.
- **Inner shadows.** The shadow is the one of **Shadows** computed from one minus the alpha of the layer; its color
  is combined with the pixels of the layer by `SourceAtop`, with the coverage of the shadow.
- **Aligned strokes and markers.** A stroke on one side of its path is the stroke of a pen twice as wide under a clip
  made of what the path fills with the non-zero rule, or of what it does not fill: the rules of **Clips** apply. A
  point `(x, y)` of a marker is drawn at `P + w (x d + y n)`, with `P` the end of the contour, `w` the width of the
  pen, `d` the unit vector of the direction of the contour there and `n = (-d.y, d.x)`; the stroke goes from the
  distance `w i0` to the distance `L - w i1` along a contour of length `L`, for the insets `i0` and `i1`.
- **Hard edges.** Without antialiasing, a pixel is covered entirely when its center is inside the shape (with its fill
  rule), and not at all otherwise, before the clip and the opacity of a paint apply. On the row `Y`, the edges whose
  range of heights contains `Y + 1/2`, the top excluded and the bottom included, are crossed at that height, and the
  pixels from `floor(xa + 1/2)` to `floor(xb + 1/2)` excluded are covered between a crossing `xa` where the shape starts
  and one `xb` where it ends: a center on the top or the left side of a shape is outside, one on its bottom or its
  right side inside, as when positions are rounded half up. Clips made without antialiasing follow the same rule.
- **Linear light.** Every color sample of the paint and of the pixel is decoded by the transfer function of the
  image (sRGB when it declares none), or by the tone curve of its channel in an ICC profile that is not the one of
  sRGB (evaluated as a color conversion evaluates it, and inverted the same way), the blend mode and the
  operator are applied with the formulas of the stored values in double precision, and the result is encoded and
  rounded as `floor(M v + 1/2 + 2^-20)`; the alpha is combined as it is. A pixel that would not be written on the
  stored values is not written, and an opaque paint that replaces a pixel entirely writes its color exactly. The
  power function of the platform is used: a sample within about 1e-12 of a rounding boundary can differ by one from a
  platform to another.
- **Metadata.** The first shape that changes a pixel removes the EXIF thumbnail, which no longer matches. Cursor
  hotspots and everything else are kept.

**Cost**. The sweep of a shape runs on the calling thread; with `MaxDegreeOfParallelism` above 1, the coverages of the
rows of a large shape are computed and composited by several workers (see [Thread safety](#thread-safety)), with the
same results. A rectangle on whole pixels (and `Fill`
or `Clear` of the canvas) painted with an opaque solid color, or a solid color with `CompositeMode.Source`, without
clip or opacity, has its first row composited and copied to its other rows: it costs about what writing its pixels
costs. A shape rents working storage from the allocation scope of the image (proportional to
the width and height of the canvas, and to the number of edges of the shape), and each `Draw` call allocates a few small
objects; the shapes themselves allocate nothing once that storage has grown to the largest of them, so reuse brushes,
pens and paths and use the overloads with a state and a static callback. A pattern brush is the exception: drawing
its tile allocates a few objects each time the tile is drawn. So do a shadow, a blur and a glyph a font draws with
its own colors under a projective transformation: each is drawn on an image of the plane of its own, rented when it
starts and released when it ends. The time to draw a shape grows with the number
of its edges and with the number of points where they cross each other, which the exact area depends on. One family of
shapes has millions of crossings: a pen far wider than the bends of a long curve it follows. A dashed stroke has the
edges of every dash the canvas shows: what cannot change a pixel of the canvas is not cut into dashes, whatever the
length of the path and the width of the pen, but a very short pattern on a large canvas is millions of dashes. Pass a `CancellationToken`
when shapes come from untrusted input; it is checked by every shape, every 64 rows, every few thousand crossings and
every few hundred dashes.

### Fonts

`Font` and `FontCollection` (namespace `Meziantou.Framework.Imaging.Typography`) read font files. Nothing comes from the
operating system by itself: a font is a file, a stream or bytes given by the caller, or an installed font the caller
asks for by its family.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LoadFont;format=md-fenced-code-block;dedent=true -->
```csharp
public static string DescribeFont(string path)
{
    // TrueType, OpenType, WOFF and WOFF2 are detected from the content of the file.
    var font = Font.Load(path);
    var metrics = font.GetMetrics(size: 16);
    var hasEuro = font.ContainsGlyph(new Rune('€'));
    return string.Create(
        CultureInfo.InvariantCulture,
        $"{font.FamilyName} {font.SubfamilyName}: {font.GlyphCount} glyphs, ascent {metrics.Ascent:0.##}, descent {metrics.Descent:0.##}, euro sign: {hasEuro}");
}
```
<!-- endref -->

`Font.LoadInstalled("Arial", weight: 700)` loads the installed face of a family that is the closest to a style, with
the font matching of CSS, and returns `null` when the family is not installed: another family is never used instead.
The installed fonts are the ones `SystemFontCollection.Default` of `Meziantou.Framework.Fonts`, a dependency of the
library, finds on Windows, macOS and Linux; `LoadInstalled` also takes another `SystemFontCollection`, such as the
fonts of chosen directories (`SystemFontCollection.Create`), and `Font.Load(face)` loads one of its faces (a
`SystemFontDescriptor`).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LoadInstalledFont;format=md-fenced-code-block;dedent=true -->
```csharp
public static string? DescribeInstalledFont(string familyName)
{
    // The installed face of the family closest to the style: a bold face, or the bold instance of a variable font.
    // Null when the family is not installed: another family is never used instead
    var font = Font.LoadInstalled(familyName, weight: 700);
    if (font is null)
        return null;

    return string.Create(CultureInfo.InvariantCulture, $"{font.FamilyName} {font.SubfamilyName}, weight {font.Weight}");
}
```
<!-- endref -->

- **The instance of the style.** When the face is a variable font, its `wght` axis is set to the weight, and for an
  italic its `ital` axis, or without one its `slnt` axis to an oblique of 14 degrees, each value brought into the range
  of its axis: `LoadInstalled("Inter", 700)` gives a bold instance. A face that is not variable is used as it is.
- **A file is read once** while one of its fonts is in use: the faces of a font collection (`.ttc`) share its bytes,
  and a face loaded again with the same options is the same font. Once none of its fonts is referenced, the file is
  read again the next time.
- **Machines differ.** The fonts of a machine, and so the font `LoadInstalled` returns, are not those of another one.

| | Supported |
| --- | --- |
| Containers | TrueType and OpenType files (`.ttf`, `.otf`), font collections (`.ttc`, `.otc`), WOFF 1.0 and WOFF 2.0 (with the transformed glyph, location and horizontal metrics tables, and collections), PostScript Type 1 fonts (PFB and PFA files, converted to OpenType fonts with CFF outlines when they are loaded; `Font.LoadType1` adds the kerning and the metrics of their AFM file); detected from the content, never from the extension |
| Outlines | TrueType (`glyf`: simple and composite glyphs, scaled, rotated and placed by matching points), CFF version 1 (`CFF `: Type 2 charstrings, subroutines, CID-keyed fonts) and CFF version 2 (`CFF2`); Type 1 charstrings of PostScript Type 1 fonts (eexec and charstring decryption, subroutines, flex, hint replacement, `seac` accented characters); fonts without outlines whose glyphs are bitmaps (`EBDT`, `bdat`, `CBDT`, `sbix`; `bhed` instead of `head`) |
| Variable fonts | The axes and the named instances (`fvar`), the mapping of the axes (`avar` versions 1 and 2), and what an instance varies: TrueType outlines (`gvar`), CFF2 outlines (the `blend` operator), advances (`HVAR`, or the phantom points of the glyphs), metrics (`MVAR`), the positions and anchors of `GPOS` (the variation store of `GDEF`) and the features a font replaces in a part of its variation space (feature variations, `rvrn`) |
| Color glyphs | The layers of version 0 of the `COLR` table and the paints of its version 1 (solid colors, linear, radial and sweep gradients, transformations, clips, clip boxes, the 28 composition modes, and their variations in a variable font), with the palettes of the `CPAL` table; the glyphs of the `SVG ` table (a subset of SVG, see below); glyphs that are images, in the `sbix` table (PNG, JPEG and TIFF) and in the `CBLC` and `CBDT` tables (index subtables of formats 1 to 5; PNG images of formats 17, 18 and 19, pixels of 32 bits of formats 1, 2, 5, 6 and 7, glyphs made of other glyphs of formats 8 and 9) |
| Bitmaps without colors | On request (`FontLoadOptions.UseEmbeddedBitmaps`), or in a font without outlines: the strikes of 1, 2, 4 and 8 bits per pixel of the `EBLC` and `EBDT` tables (`bloc` and `bdat` in Apple fonts; index subtables of formats 1 to 5, images of formats 1, 2, 5, 6 and 7, and glyphs made of other glyphs of formats 8 and 9) |
| Character maps | Unicode subtables of formats 0, 4, 6, 12 and 13, variation sequences (format 14), and the Macintosh Roman subtable for ASCII when a font has no Unicode one |
| Names | The typographic family and subfamily when the font has them, the legacy ones otherwise; Windows and Unicode platform names, then Macintosh Roman |
| Metrics | In font units (`Font.Metrics`) or scaled to a size in pixels (`Font.GetMetrics`): ascent, descent, line gap, cap height, x-height, underline and strikethrough. The ascent, descent and line gap come from the table the font designates (`hhea`, or the typographic values of `OS/2` when the font sets `USE_TYPO_METRICS` or has an empty `hhea`). For vertical lines, the advance height and the vertical origin of each glyph (`vhea`, `vmtx`, `VORG`, and their variation in `VVAR`), or, in a font without them, an advance of the ascent and the descent with the glyph centered in it. The baselines of each script (`BASE`, with the variations of its version 1.1), which place the text that is on its side in a vertical line |

A variable font is one file for a whole family: its axes (`Font.VariationAxes`) say what varies, such as the weight or
the width, and `Font.WithVariations` gives the font of an instance.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_VariableFont;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawWeights(string variableFontPath, string outputPath)
{
    var font = Font.Load(variableFontPath);

    // The axes say what can vary, and in what range
    var weight = font.VariationAxes.First(axis => axis.Tag == "wght");

    using var image = new Image<Rgba32>(220, 200, new Rgba32(255, 255, 255));
    image.Draw(canvas =>
    {
        for (var i = 0; i < 5; i++)
        {
            // An instance is a font: it shares the data of the font it comes from
            var value = weight.Minimum + ((weight.Maximum - weight.Minimum) * i / 4);
            var instance = font.WithVariations(new FontVariationSetting("wght", value));
            canvas.FillText(new Rgba32(0, 0, 0), "Variable", instance, size: 32, new PointD(10, i * 38));
        }
    });

    image.Save(outputPath);
}
```
<!-- endref -->

- **Instances.** A font is loaded at its default instance. `WithVariations` takes the value of some axes, by their tag
  (`wght`, `wdth`, `slnt`, `ital`, `opsz`, or a tag of the font); an axis that is not named is at its default, a value
  outside the range of its axis is brought to its nearest end, and a tag the font does not have is ignored.
  `NamedInstances` lists the instances the font names ("Light", "Bold Condensed"), which `WithVariations` also
  accepts, and `Variations` gives the values of a font. An instance is a `Font`: it shares the bytes of the font it
  comes from, is as immutable, and can be used wherever a font is; `Weight` is the value of its weight axis. A font
  that does not vary has no axis and is its only instance.
- **What an instance is.** The values are normalized and mapped as the OpenType specification describes, and the
  glyphs are varied when they are used: their points are not rounded to font units, so an instance is as smooth as
  the default one. The advances, the metrics and the positions of the layout tables of an instance are whole font
  units. An instance costs a few small arrays when it is created (no glyph is read), and its glyphs cost more to
  decode than those of the default instance; that work counts in `MaxGlyphComplexity`.
- **Color glyphs.** `Font.HasColorGlyphs` says that a font has glyphs with their own colors, such as emoji, and
  `Font.ColorPalettes` gives its palettes. `FillText` draws these glyphs with their colors: each one is drawn on a
  surface of its own, layer after layer, then composited over the image like any other paint. The edges of its shapes
  have the exact coverage of every shape of the drawing API, gradients are evaluated at the center of each pixel, and
  no function of the platform is involved (the angles of sweep gradients and of rotations are computed by the
  library), so the pixels are the same everywhere. The colors of a palette are drawn as the colors of a brush are:
  as sample values, without color management.
  - The brush of the text is the color of the parts of a glyph the font leaves to the text ("foreground"); it can be a
    gradient. `TextStyle.ColorPaletteIndex` selects another palette of the font.
  - The alpha of a solid brush and the opacity of any brush fade the whole glyph, as browsers draw an emoji in a
    translucent color: the glyph is drawn with the color of the text opaque, then its alpha is multiplied. A gradient
    gives its colors to the parts of the glyph that take the color of the text, alpha included, and fades nothing
    else: a gradient of one translucent color draws what font renderers such as HarfBuzz draw with that text color.
  - A color glyph is drawn after the glyphs that are not, in the order of the text. `StrokeText` and
    `TextLayout.ToPath` use the outline the font gives to the glyph itself, which can be empty.
  - A glyph the font gives as an image (`sbix`, `CBDT`) is taken from the smallest strike that is at least as large
    as the size of the text, or from the largest one. Its image is decoded when the layout is created, with the
    decoder of its format (PNG, or in an `sbix` table JPEG or TIFF) and the limits of the library, or by the font
    reader for the pixels that are not encoded and the glyphs made of other glyphs; `Font.DecodeBitmapGlyph` gives
    the image of a glyph at the size of its strike; data that is not
    in the format the font gives for it is an error. The image is scaled down to the size of the text with the default filter of
    `Resize`; an image smaller than the text is enlarged when it is drawn, by bilinear interpolation. At the size of
    its strike, at a whole position, the pixels of the image are the pixels drawn. A glyph that has both paints and
    an image is drawn with its paints; a glyph without image in the strike is drawn with its outline.
  - A glyph the font describes with an SVG document (`SVG `) is drawn at the size of the text into an image, when the
    layout is created. A glyph that also has paints is drawn with its paints; a document that cannot be read (not
    well-formed XML, no element for the glyph, a malformed compressed document) is drawn with the image of the glyph,
    or its outline. The subset of SVG is what color and emoji fonts use: `path`, `rect`, `circle`, `ellipse`, `line`,
    `polyline`, `polygon`, `g`, `use` and `symbol`, the `viewBox` of the root, transformations, fills and strokes
    with their opacity, rules, caps, joins and dashes, the colors of SVG 1.1 and the colors of the palette of the
    style (`var(--colorN, fallback)`), linear and radial gradients, clipping paths in user space, the opacity of an
    element, and PNG or JPEG images in `data:` URLs. `currentColor` is black, whatever the brush of the text. Masks,
    patterns, filters, markers, texts, `style` elements and clipping paths in the box of an element are not drawn.
  - A graph of paints that refers to itself is cut where it would never end. A gradient the font defines without
    length, or whose color line repeats over a length of zero, is not drawn, as the specification says.
  - The surface of a glyph is rented from the allocation scope of the image (16 bytes per pixel of the box of the
    glyph, per layer it composes): a glyph that needs more than the image allows fails with
    `ImageResourceLimitException` before any pixel of the text is drawn.
- **A glyph is drawn from its origin.** The outline of a TrueType glyph is placed by its left side bearing, as a
  TrueType rasterizer does: a font whose side bearings are not the left of its outlines is drawn where its metrics
  say.
- **A font is immutable and thread-safe**, and is not disposable: it keeps the bytes of its file (the expanded font for
  WOFF and WOFF2) in one array for its lifetime and has no cache. The fonts of a collection share that array.
  `Font.Load` on a collection gives its first font; `FontCollection.Load` gives them all, and a file that holds one font
  is a collection of one.
- **Loading validates what every use needs**: the table directory, the required tables (`head`, `hhea`, `maxp`,
  `hmtx`, `cmap`, and `loca` with `glyf`), the structure of the character map and of the CFF table. The data of a glyph
  is validated when the glyph is used.
- **A font is untrusted input.** The bytes read are bounded by `MaxEncodedBytes`, the bytes a font keeps by
  `MaxFontBytes` (256 MiB by default; checked before a WOFF or WOFF2 file is expanded), the fonts of a collection by
  `MaxFontCollectionFaces` (1,024 by default), and the work to produce one
  glyph by `MaxGlyphComplexity` (1,000,000 points, components and charstring operators by default): glyphs made of
  glyphs, or subroutines that call subroutines, can describe an outline that is exponentially larger than the file.
  The limits are those of `FontLoadOptions.Configuration`.
- **Errors** are the exceptions of the library with `ImageFormat.Unknown`: `UnknownImageFormatException` when the data
  is not a font, `InvalidImageContentException` for a malformed font, `UnsupportedImageFeatureException` for the
  features below, `ImageResourceLimitException` for a limit.
- **Axes that depend on each other.** Version 2 of the `avar` table adds to the value of an axis a delta that depends
  on the values of all the axes: a font can keep its bold condensed style at the weight a designer chose for it, or
  drive several axes from one. The deltas are applied after the mapping of each axis (version 1), all from the same
  values, and the result stays in the range of the axis. `Font.Variations` still gives the values that were asked for.
- **Bitmaps without colors.** Some fonts, mostly fonts of Chinese, Japanese and Korean made for screens of low
  resolution, have for a few sizes a drawing of each glyph made pixel by pixel (the `EBLC` and `EBDT` tables). They
  are not used by default: a glyph is drawn from its outline at every size. A font loaded with
  `FontLoadOptions.UseEmbeddedBitmaps` uses them for a text whose size, in pixels per em, is exactly the size of a
  strike of one bit per pixel. Each pixel of a bitmap is then a square of the outline of the glyph: the text is
  filled, stroked, measured and placed on a path like any other, with any brush, and a glyph drawn at a whole
  position has exactly the pixels of its bitmap. At another size, and for a glyph the strike does not have, the
  outline is drawn. The advances stay those of the outlines. A glyph made of other glyphs (image formats 8 and 9)
  has their pixels at their offsets. A strike of 2, 4 or 8 bits per pixel gives the coverage of each pixel: the glyph
  is painted with the brush of the text, any brush, through that coverage (interpolated between the pixels of the
  bitmap), after the outlines of the text. A font without outlines, whose
  glyphs are only bitmaps, is drawn with them at every size, without the option: from the smallest strike that is at
  least as large as the text, or from the largest one, scaled.
- **Not supported**: Type 1 charstrings and the deprecated `seac` form of `endchar` in the CFF table of an OpenType
  font, and the font matrix of a CFF table (the units of the `head` table are used); multiple master, CID-keyed and
  stroked PostScript Type 1 fonts, Type 3 fonts, and the hints of Type 1 fonts; bitmap fonts outside OpenType (BDF,
  PCF, Windows `.fon`). The hints of the fonts are used
  with `TextLayoutOptions.Hinting = Full` (see [Text](#text)). A WOFF or WOFF2 file is expanded in memory; its
  metadata and private blocks are not read. Table checksums are not verified.

### Text

A `TextLayout` is a text laid out: its lines, its glyphs and their positions. It measures the text (`Width`,
`Height`, `Baseline`, `Lines`, `InkBounds`) and is what `DrawingCanvas.FillText` and `StrokeText` draw, so that what is
measured is what is drawn. The text types are in the `Meziantou.Framework.Imaging.Typography` namespace.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawText;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawLabel(string fontPath, string outputPath)
{
    var font = Font.Load(fontPath);

    // A layout holds the glyphs of a text and their positions: it measures the text and is what is drawn
    var layout = TextLayout.Create("Hello, world!\nBonjour", font, size: 32);

    const int Margin = 8;
    using var image = new Image<Rgba32>((int)Math.Ceiling(layout.Width) + (2 * Margin), (int)Math.Ceiling(layout.Height) + (2 * Margin), new Rgba32(255, 255, 255));
    var outline = new Pen(new Rgba32(0, 0, 0), 1) { LineJoin = LineJoin.Round };
    image.Draw(canvas =>
    {
        // The origin is the top-left corner of the layout; its first baseline is layout.Baseline below
        var origin = new PointD(Margin, Margin);
        canvas.FillText(new Rgba32(30, 60, 160), layout, origin);
        canvas.StrokeText(outline, layout, origin);

        // A line under the first line of text, at its baseline
        canvas.StrokeLine(outline, new PointD(Margin, Margin + layout.Baseline + 3), new PointD(Margin + layout.Width, Margin + layout.Baseline + 3));
    });

    image.Save(outputPath);
}
```
<!-- endref -->

`GetOrigin` turns those measures into the origin to draw a layout at: the one that puts a point of its box (a corner,
the middle of a side, its center, or a point of its first baseline) on an anchor, or that aligns its box in a
rectangle. The box is the one of the layout by default, so that texts line up whatever their letters, or what is drawn
(`TextBounds.Ink`), to center a text by its visible shape:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_PlaceText;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawPayButton(string fontPath, string outputPath)
{
    var font = Font.Load(fontPath);
    var label = TextLayout.Create("Pay now", font, size: 20);
    var caption = TextLayout.Create("Total", font, size: 16);
    var amount = TextLayout.Create("42.00", font, size: 24);

    using var image = new Image<Rgba32>(240, 120, new Rgba32(255, 255, 255));
    image.Draw(canvas =>
    {
        // GetOrigin gives the top-left corner to draw a layout at so that a point of its box lands on an anchor.
        // The ink box centers what is drawn, the tail of the y included; the layout box would center the line
        var button = new RectangleD(20, 64, 200, 40);
        canvas.FillRoundedRectangle(new Rgba32(30, 60, 160), button, radius: 8);
        canvas.FillText(new Rgba32(255, 255, 255), label, label.GetOrigin(button, TextHorizontalAnchor.Center, TextVerticalAnchor.Center, TextBounds.Ink));

        // Two sizes on one baseline: the caption from the left, the amount aligned to the right
        var baseline = 44;
        canvas.FillText(new Rgba32(90, 90, 90), caption, caption.GetOrigin(new PointD(20, baseline), TextHorizontalAnchor.Left, TextVerticalAnchor.Baseline));
        canvas.FillText(new Rgba32(0, 0, 0), amount, amount.GetOrigin(new PointD(220, baseline), TextHorizontalAnchor.Right, TextVerticalAnchor.Baseline));
    });

    image.Save(outputPath);
}
```
<!-- endref -->

A text of one font is `TextLayout.Create(text, font, size)`. A `TextStyle` holds everything else about how a text is
set, a `RichText` gives each part of a text its own style, and `TextLayoutOptions` say how the text is wrapped and
aligned:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawParagraph;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawParagraph(string fontPath, string outputPath)
{
    var font = Font.Load(fontPath);
    var regular = new TextStyle(font, 18);
    var emphasis = new TextStyle(font, 18) { Brush = new SolidBrush(new Rgba32(180, 30, 30)), Decorations = TextDecorations.Underline };

    // A span is not a word or a line: the layout wraps the whole text, and shapes the letters of two spans together
    var text = new RichTextBuilder()
        .Append("Text is wrapped where ", regular)
        .Append("Unicode", emphasis)
        .Append(" allows a line to break, and each line is stretched to the width of the paragraph.", regular)
        .Build();
    var layout = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 300, Alignment = TextAlignment.Justify });

    using var image = new Image<Rgba32>(320, (int)Math.Ceiling(layout.Height) + 20, new Rgba32(255, 255, 255));

    // The brush of the call paints the spans that have none
    image.Draw(canvas => canvas.FillText(new Rgba32(0, 0, 0), layout, new PointD(10, 10)));
    image.Save(outputPath);
}
```
<!-- endref -->

A text can be made to fit a box, have a background and a contour on some of its words, and leave room in its lines
for what is not text:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawFittedText;format=md-fenced-code-block;dedent=true -->
```csharp
public static double DrawTitleCard(string fontPath, string iconPath, string outputPath)
{
    var font = Font.Load(fontPath);
    using var icon = Image.Load(iconPath);
    using var image = new Image<Rgba32>(320, 120, Rgba32.ParseHex("#14213D"));

    // The styles: a word on a background, a word with a contour around its letters, and the rest
    var title = new TextStyle(font, 64) { Brush = new SolidBrush(Colors.White) };
    var highlight = new TextStyle(font, 64) { Brush = new SolidBrush(Rgba32.ParseHex("#14213D")), BackgroundBrush = new SolidBrush(Rgba32.ParseHex("#FCA311")) };
    var contour = new TextStyle(font, 64) { Brush = new SolidBrush(Colors.White), Outline = new Pen(Rgba32.ParseHex("#FCA311"), 2) { Alignment = PenAlignment.Outside, LineJoin = LineJoin.Round } };

    // Room for the icon in the line, as tall as a capital letter and standing on the baseline
    var capHeight = font.GetMetrics(64).CapHeight;
    var text = new RichTextBuilder()
        .AppendPlaceholder(capHeight, capHeight, capHeight, title)
        .Append(" Draw ", title)
        .Append("more", highlight)
        .Append(" with ", title)
        .Append("less", contour)
        .Build();

    // The largest size at which the text fits the card, less its margins: every length of the styles has it
    var box = new RectangleD(16, 12, image.Width - 32, image.Height - 24);
    var layout = TextLayout.CreateToFit(text, box.Width, box.Height, new TextLayoutOptions { Alignment = TextAlignment.Center });
    var origin = new PointD(box.X, box.Y + ((box.Height - layout.Height) / 2));

    image.Draw(canvas =>
    {
        canvas.FillText(Colors.White, layout, origin);

        // What the placeholder made room for, where the layout put it
        var place = layout.Placeholders[0];
        canvas.DrawImage(icon.Frames[0], new RectangleD(origin.X + place.X, origin.Y + place.Y, place.Width, place.Height), ImageSampling.Smooth);
    });

    image.Save(outputPath);
    return layout.Scale;
}
```
<!-- endref -->

A text can be set in vertical lines, as Chinese, Japanese and Korean often are: `TextLayoutOptions.WritingMode` turns
the lines, and each character is upright or on its side as its script asks:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawVerticalText;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawVerticalText(string fontPath, string outputPath)
{
    var style = new TextStyle(Font.Load(fontPath), 24);

    // Lines go down and follow each other to the left, and are wrapped at the height of the layout. The ideographs
    // and the kana are upright, with the vertical forms the font has for the brackets and the punctuation; the
    // Latin letters are on their side.
    var layout = TextLayout.Create(
        "「日本語」のテキスト。ABC 東京、日本。",
        style,
        new TextLayoutOptions { WritingMode = TextWritingMode.VerticalRightToLeft, MaxHeight = 160 });

    // The layout is as wide as its columns: the first one is on its right
    using var image = new Image<Rgba32>((int)Math.Ceiling(layout.Width) + 20, 180, new Rgba32(255, 255, 255));
    image.Draw(canvas => canvas.FillText(new Rgba32(0, 0, 0), layout, new PointD(10, 10)));
    image.Save(outputPath);
}
```
<!-- endref -->

A layout can also follow a path: `FillText` and `StrokeText` take a `VectorPath` and `TextPathOptions` instead of an
origin.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawTextOnPath;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawTextOnPath(string fontPath, string outputPath)
{
    var font = Font.Load(fontPath);
    var layout = TextLayout.Create("Text follows the path it is given", font, size: 20);

    // An arch: the text is centered on it, its baseline 4 pixels above the path
    var arch = new VectorPathBuilder().MoveTo(20, 150).CubicBezierTo(100, 10, 300, 10, 380, 150).Build();
    var options = new TextPathOptions { Alignment = TextPathAlignment.Center, BaselineOffset = 4 };

    using var image = new Image<Rgba32>(400, 170, new Rgba32(255, 255, 255));
    image.Draw(canvas =>
    {
        canvas.Stroke(new Pen(new Rgba32(200, 200, 200), 1), arch);
        canvas.FillText(new Rgba32(30, 60, 160), layout, arch, options);
    });

    image.Save(outputPath);
}
```
<!-- endref -->

The fonts of a text are the ones its `FontStack` is given, so that a text is drawn the same way on every machine.
`FontStack.WithInstalledFallback()` also looks for a character none of them has (an emoji, an ideograph, a symbol)
among the installed fonts:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_InstalledFallback;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawWithInstalledFallback(string fontPath, string outputPath)
{
    // Without fallback, a stack only has the fonts it is given, and a text is drawn the same way on every machine.
    // With it, a character none of them has (an ideograph, an emoji) is drawn with an installed font that has it
    var fonts = new FontStack(Font.Load(fontPath)).WithInstalledFallback();
    var layout = TextLayout.Create("Hello, \u4E16\u754C \U0001F600", new TextStyle(fonts, 32));

    using var image = new Image<Rgba32>((int)Math.Ceiling(layout.Width) + 20, (int)Math.Ceiling(layout.Height) + 20, new Rgba32(255, 255, 255));
    image.Draw(canvas => canvas.FillText(new Rgba32(0, 0, 0), layout, new PointD(10, 10)));
    image.Save(outputPath);
}
```
<!-- endref -->

| | Supported |
| --- | --- |
| Text analysis | Paragraphs, grapheme clusters, the places a line can end at (UAX #14), bidirectional text (UAX #9), script runs (UAX #24), soft hyphens and hyphenation patterns given by the caller: the algorithms of `Meziantou.Framework.Unicode` |
| Vertical text | Lines set from the top to the bottom that follow each other to the left or to the right (`TextLayoutOptions.WritingMode`), with each character upright or on its side as the Unicode Standard says (UAX #50) or as `TextLayoutOptions.Orientation` says; the vertical forms (`vert`), the rotated forms (`vrt2`), the forms of turned glyphs (`vrtr`), the advance heights, the vertical origins and the baselines (`BASE`) of the font; a few characters set horizontally in the room of one (tate-chu-yoko) |
| OpenType Layout | The `GDEF` table, every type and format of `GSUB` lookup (1 to 8) and of `GPOS` lookup (1 to 9), feature variations, the `kern` table |
| Apple Advanced Typography | The `morx` table of the fonts made for Apple systems (rearrangement, contextual, ligature, non-contextual and insertion subtables), with the features of its `feat` table; the `kerx` table (formats 0, 1, 2, 4 with `ankr` anchors, and 6); the normal track of the `trak` table at the size of the text |
| Scripts whose fonts do all the work | Latin, Greek, Cyrillic, Armenian, Georgian, Han, Hiragana, Katakana, Bopomofo, Ethiopic, Thaana, Cherokee and the other scripts that need no analysis of the text: the default features of the font are applied |
| Scripts that join | Arabic (with Persian, Urdu and the other languages written with it) and Syriac; in the universal model, N'Ko, Mongolian, Adlam, Mandaic, Manichaean, Psalter Pahlavi, Hanifi Rohingya, Sogdian, Old Uyghur, Chorasmian and Phags-pa |
| Scripts with a model of their own | Hebrew; Thai and Lao; Hangul; Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada and Malayalam; Khmer; Myanmar |
| Scripts of the universal model | The scripts registered for the Universal Shaping Engine: Tibetan, Sinhala, Javanese, Balinese, Sundanese, Batak, Buginese, Cham, Tai Tham, Tai Le, Tai Viet, Lepcha, Limbu, Meetei Mayek, Newa, Kaithi, Sharada, Grantha, Chakma, Brahmi, Kharoshthi, Tifinagh, Duployan, Egyptian Hieroglyphs and the others |
| Drawing | Composited on the encoded sample values unless linear light is asked for; coverages computed on one thread; an image that is reduced is read with four pixels per pixel of the canvas unless smooth or box sampling is asked for, whose filters are the one of the interpolation and the average of what a pixel covers, not mipmaps (`Resize` has sharper ones), and an image or a pattern gives black as the color of the text to the glyphs a font draws with its own colors; a clip multiplies coverages (on a pixel that the shape and the clip both cover in part, that is not the area they have in common); the path of a stroke (`Widen`) is the pieces of the stroke, not a single outline (`Simplify` makes it one); combined and simplified paths are made of segments, on a grid of 1/1024 of a pixel; coordinates are limited to ±16,777,216 (what a transformation sends beyond is cut by that range) |
| Fonts made before OpenType Layout | The marks of a font without positioning table are placed from the shapes of the glyphs; the letters of an Arabic font without substitution table take the presentation forms the font has as characters, with the ligatures of lam and alef; the marks of a Thai font without substitution table take the forms the font has in the private use area |

The glyphs, the clusters and the positions are compared with those of a reference shaper (HarfBuzz) for fonts of
every script that has a model here, and of some eighty scripts of the universal model: the texts of the test corpus,
and several hundred thousand generated sequences of the characters of each font while the models were written. The
scripts added to the universal model by the latest versions of Unicode (Beria Erfe, Garay, Gurung Khema, Kirat Rai,
Ol Onal, Sidetic, Sunuwar, Tai Yo, Todhri, Tolong Siki, Tulu Tigalari and a few others) are shaped from the properties
of their characters and were not compared with a font.

- **Paragraphs and lines.** A paragraph ends at a line break of the text (line feed, carriage return with or without
  a line feed, vertical tab, form feed, U+0085, U+2028, U+2029); a line break at the end starts an empty line. With
  `MaxWidth`, the lines of a paragraph are wrapped where the Unicode line breaking algorithm (UAX #14) allows it;
  `WordBreak` and `LineBreak` select its variants, and `OverflowWrap` lets a word that is wider than the layout be cut
  between two characters. The white space that ends a wrapped line hangs: it does not count in the width of the line.
  Each line takes as much of the text as fits (greedy breaking) unless `LineBreakStrategy` is `Optimal`: the breaks of
  the whole paragraph are then chosen together (total fit, after Knuth and Plass), to minimize the sum of the squares
  of the room left at the end of the lines but the last one (per justification opportunity for justified text), with a
  cost for each hyphenated line. The break opportunities, hyphenation and the handling of a word wider than the line
  are those of greedy breaking; `MaxLines` and `MaxHeight` cut the lines afterwards, and a long paragraph takes about
  twice as long to lay out. The work is bounded (256 measured characters per character of the paragraph, plus a
  million): a paragraph whose lines hold more break opportunities than that allows is broken greedily from there. A line is as tall as its fonts ask (the largest ascent and descent, each with half of the line gap), or as
  `LineHeight` says.
- **Scripts without spaces.** Thai, Lao, Khmer and Burmese are written without spaces between words, and the Unicode
  algorithm leaves their lines to a dictionary. By default, a line of such text can also end before each word the
  dictionary break engines of ICU find with the word lists of ICU (`IcuDictionaryBreakEngine` of
  `Meziantou.Framework.Unicode.Dictionaries`): as the line break iterator of ICU does, the text between two break
  opportunities of the Unicode algorithm is given to the engine of its script, so the breaks are those of ICU (and of
  the browsers). The other scripts written without spaces, such as Tai Tham, are only broken at a space, or anywhere
  with `OverflowWrap`. `TextLayoutOptions.LineBreakDictionary` replaces the word lists of ICU with a
  `LineBreakDictionary` of `Meziantou.Framework.Unicode`, loaded from a list of words: a line can then also end before
  each word the dictionary finds (the text is cut into the fewest words, the characters of no word staying with the
  word before them), never inside a grapheme cluster. One dictionary can hold the words of several languages; a
  dictionary without words only breaks such text at a space.
- **Hyphenation.** A word is broken at a soft hyphen (U+00AD), and the line then ends with a hyphen. With
  `Hyphenation = Automatic`, a word is also broken where the patterns of its style allow it: `TextStyle.Hyphenator` is
  a `Hyphenator` of `Meziantou.Framework.Unicode`, loaded from TeX hyphenation patterns, or a dictionary of
  `Meziantou.Framework.Unicode.Hyphenation`. No pattern is provided with the library. The capitalized words are not
  hyphenated when `Hyphenator.HyphenatesCapitalizedWords` is `false`, as in the English dictionaries.
- **Direction.** Each paragraph is ordered by the Unicode Bidirectional Algorithm (UAX #9): left-to-right and
  right-to-left text can be mixed, mirrored characters are mirrored, and each line is put in display order.
  `Direction` imposes the base direction of the paragraphs; by default it is the one of their first strong character.
  A vertical tab, a form feed and U+2028 end a line, not the direction: the text after them keeps the direction of
  the text before them, which only a line feed, a carriage return, U+0085 or U+2029 resets.
  `Alignment` is relative to it: `Start` is the left of a left-to-right paragraph and the right of a right-to-left one.
- **Vertical text.** With `WritingMode = VerticalRightToLeft`, lines go from the top to the bottom and follow each
  other to the left, as Chinese, Japanese and Korean are set; with `VerticalLeftToRight` they follow each other to the
  right, as Mongolian is. Everything that is said of the width of a horizontal line is then said of the height of a
  vertical one: `MaxHeight` is where lines are wrapped and what they are aligned in, `MaxWidth` is the room the lines
  must fit, `LineHeight` is the width of a line, `Alignment` places a line from its top, and `FirstLineIndent` moves
  the indented lines of a paragraph down. `Width` and `Height` stay the size of the layout on the image.
  - `Orientation` says which characters are upright. By default (`Mixed`), each character is set as the Unicode
    Standard says (the Vertical_Orientation property, UAX #50): ideographs, kana, Hangul syllables, emoji and most
    symbols are upright, one under the other; the letters of the scripts that are written in horizontal lines
    (Latin, Cyrillic, Greek, Arabic, Hebrew, Devanagari) are on their side, turned a quarter of a turn clockwise,
    as a horizontal line read from the top. A character the standard sets upright only with a glyph of its own (a
    bracket, a long vowel mark) is upright when the font has a vertical form for it (`vert`), and on its side
    otherwise. `Upright` sets every character upright, and `Sideways` every character on its side.
  - A style that turns `vrt2` on uses the rotated glyphs of its font: a character the font has a rotated glyph for
    is upright with that glyph, which is already turned, in the place of the vertical forms, and the characters it
    has none for are turned as they are without it.
  - An upright glyph advances by its advance height and is placed by its vertical origin, with the `vhea`, `vmtx`
    and `VORG` tables of the font (and `VVAR` for an instance of a variable font). A font without these tables,
    which is every font that was not made for vertical text, advances by its ascent and its descent, and each glyph
    is centered in that advance and on the line.
  - A line has a central baseline, in the middle of its width: upright glyphs are centered on it, and the text that
    is on its side has the middle of its font on it: the middle of the ideographic em box the `BASE` table of the
    font gives for its script (with the variations of the table in an instance of a variable font), or else the
    middle of its ascent and its descent. The line is as wide as its fonts are tall (ascent, descent and line gap). With `Sideways`, the line is a horizontal line turned a quarter of a turn
    clockwise, with its baseline, its alignment of fonts of several sizes, and its placeholders turned with it.
  - Upright runs are shaped from the top to the bottom with the vertical forms of the font (`vert`) and with the
    features that do not depend on the direction (`ccmp`, `locl`, `rlig`, `mark`, `mkmk`, `abvm`, `blwm`): the
    ligatures, the kerning and the contextual forms a font has for horizontal text are not applied, and Arabic or
    Syriac letters set upright do not join. `TextStyle.Features` asks for the other vertical features of a font
    (`vkrn`, `vpal`, `vhal`, `valt`), as the reference shaper does. The features a style turns on for one direction
    apply to the other one where the font has their counterpart: `kern`, `palt`, `halt`, `chws` and `hkna` are
    applied to upright text as `vkrn`, `vpal`, `vhal`, `vchw` and `vkna`, and the vertical ones to the text that is
    on its side as the horizontal ones. The text that is on its side is shaped as a horizontal line, with the forms
    its font has for glyphs that are turned (`vrtr`). The forms of a vertical line (`vert`, `vrt2`, `vrtr`) are
    looked for in the whole font when the script of a run does not list them. Right-to-left text that is on its side
    reads from the bottom of the line, as the bidirectional algorithm orders it; upright, it reads from the top.
  - A few characters can be set horizontally in the room of one upright character (horizontal-in-vertical,
    tate-chu-yoko): the text of a style whose `IsCombinedUpright` is set, and the runs of digits that are not longer
    than `TextLayoutOptions.CombineUprightDigits` (2, 3 or 4; 0, the default, for none), such as a date or a number
    in a column of Japanese text. Such a text is one unit of its line: it is shaped as a horizontal line of one font,
    centered across the line, and advances by one em down the line, with the middle of its font in the middle of
    that em. When it is wider than one em, it takes the forms its font has for half, a third or a quarter of an em
    (`hwid`, `twid`, `qwid`) for two, three or four characters, then is narrowed to one em. A line never ends inside
    it, and the letter spacing, the word spacing and justification leave it as it is. It is the
    `text-combine-upright` property of CSS; it changes nothing with `Sideways`.
  - An underline is on the left of the line, where it is under the text that is on its side, and an overline on its
    right; the strikethrough of upright text is in the middle of the line. A placeholder takes its height down the
    line and is centered on it.
- **Alignment.** Lines are aligned in `MaxWidth`, or in the width of the widest line without it. `Justify` stretches
  each line to that width, except the last line of a paragraph, and `Justification` says where the room goes:
  `InterWord` (the default) widens U+0020 spaces and U+00A0 no-break spaces; `Auto` also widens U+3000 ideographic
  spaces and adds room between two characters when one of them is of a block script (Han, kana, Bopomofo, Hangul, Yi,
  wide and fullwidth characters) or of a clustered script (Thai, Lao, Khmer, Myanmar, Tai Le, New Tai Lue, Tai Tham,
  Tai Viet) and neither is white space; `InterCharacter` adds room between every two clusters, except between two
  letters of a cursive script (Arabic, Syriac, Mongolian, N'Ko, Phags-pa, Mandaic, Hanifi Rohingya). A mark stays with
  its base. The room is shared equally, not by priority, and a line that has no place to stretch stays start-aligned.
  `FirstLineIndent` indents the first line of each paragraph; a negative value is a hanging indent, which leaves the
  first line at the edge and indents the lines after it.
- **Tabulations.** A tabulation goes to the next stop of `TabStops` (positions in pixels from the start of the text of
  the line, after its indent), which aligns the text after it, up to the next tabulation or the end of the line, at its
  start, its end, its middle or its decimal separator (`TextTabAlignment`); a text too wide for its alignment starts
  where the tabulation is. After the last stop, and without stops, the stops are every `TabSize` spaces. A line is
  measured with its stops when it is wrapped. In a right-to-left paragraph the stops are measured from the right, and
  in a vertical line from the top.
- **Fitting.** `MaxLines` and `MaxHeight` cut the text (the first line is always kept); `Trimming` ends the last line
  with an ellipsis after the last character or the last word that leaves room for it, and also trims a line that is
  wider than `MaxWidth` when lines are not wrapped. The spaces that end a text never cut it: they hang beyond
  `MaxWidth`, whatever the alignment. A text fits in the `Width` it was measured with. The ellipsis ends the line in the
  direction of the paragraph (on its left in a right-to-left one), whatever the direction of the text before it, and is
  drawn with the font of that text, or else with the first font of the stack that has it; so is the hyphen of a
  hyphenated word, which follows the direction of its word. `IsTruncated` says that a part of the text is not in the
  layout.
- **Styles.** A `TextStyle` has a `FontStack` (a font, then the fonts used for the characters the ones before lack; a
  `Font` converts to a stack of one font; an instance of a variable font is a font) and a size, and optionally a brush, OpenType features to turn on or off
  (`new FontFeature("liga", 0)`, `new FontFeature("smcp")`), letter and word spacing, decorations (underline,
  strikethrough, overline, drawn with the metrics of the font), a language, a synthesis and hyphenation patterns.
  Spans that only differ by what is painted are shaped together: letters of two colors still kern and join.
- **Backgrounds and contours.** `TextStyle.BackgroundBrush` paints behind the text of a style: a highlight, the
  background of a label. On each line it is one rectangle, as wide as the advances of the text of the style (the
  white space between its words included, not the one that hangs at the end of a wrapped line) and as tall as the
  primary font of the style, from its ascent to its descent. `TextStyle.Outline` is a pen that strokes the outlines
  of the glyphs of a style: centered on the outline, or around the glyphs with `PenAlignment.Outside`, which leaves
  them as they are filled. `FillText` paints the backgrounds of the whole layout, then its text, then the strokes:
  a background never hides a glyph, and a stroke is over the text. They are not outlines of the text: `StrokeText`
  and `ToPath` leave the backgrounds out, and the pen of `StrokeText` strokes every glyph.
- **Fitting a box.** `TextLayout.CreateToFit(text, style, width, height)` lays out a text at the largest size, up to
  the size of its style, at which it fits a box: a title that fills a card, a label that never overflows its button.
  Every length of the styles is multiplied by one factor, which `TextLayout.Scale` gives (the sizes of every span, the
  spacings, the indent, a fixed line height, the placeholders). Lines are wrapped at the width of the box as the
  options say (the columns of a vertical text at its height), and the text fits when none of it is cut, no line is
  wider than the box and its lines are not taller.
  The factor is the one the box is to the text when its lines stay the same, or else the largest of those found by
  halving the range twelve times, each with a whole layout: creating such a layout costs up to fifteen. A text that
  does not fit at `minimumScale` (0.1 by default) is laid out at it, and cut as the options say.
- **Placeholders.** `RichTextBuilder.AppendPlaceholder(width, height, baseline, style)` leaves room in a line for what
  the text does not draw: an icon, a badge, an image. The placeholder is one character of the text (U+FFFC): it
  moves with the words around it when lines are wrapped and aligned, a line can end before or after it, and its line
  is at least as tall as it needs (`baseline` above the baseline of the line, the rest of `height` below).
  `TextLayout.Placeholders` gives the rectangle of each one, in the order of the text, for the caller to draw in.
- **Ruby.** `RichTextBuilder.AppendRuby(text, style, annotation, annotationStyle)` adds a base, part of the text, with
  an annotation set beside it: the reading of kanji in kana (furigana), a pronunciation. The annotation is laid out on
  its own with its style (usually half the size of the base), in the writing mode and orientation of the layout, and
  centered on the base: above it in a horizontal line, in a column on its right in a vertical line. The line is as tall
  as the base and the annotation that stands on the ascent of its font (half its size around the central baseline of
  a vertical line). A line never ends inside a base, nor is a base hyphenated or cut by `OverflowWrap`. A base
  shorter than its annotation gets the difference as room, half before it and half after it: the annotation never
  overhangs the text around it. The annotation is drawn, filled, stroked and turned into a path with the text, but
  is not part of the positions of the text (`HitTest`, carets, selections) nor of its justification.
- **Fonts of a character.** A character and the marks and selectors that follow it are drawn with the first font of
  the stack that has all of them. An emoji is first looked for in the fonts of its presentation (Unicode Technical
  Standard #51): the fonts that have color glyphs for a character that is an emoji by default (U+1F600), that is
  followed by the emoji presentation selector (U+FE0F), or that starts an emoji sequence (a skin tone, characters
  joined by a zero width joiner); the fonts without color glyphs for a character followed by the text presentation
  selector (U+FE0E). A character that is text by default and has no selector, such as a digit or the copyright
  sign, is looked for in the order of the stack like any character. The presentation is a preference: when no font
  of that kind has the character, the stack is searched in its order, and a color font is not drawn without its
  colors.
- **Installed fonts as fallback.** A stack made with `FontStack.WithInstalledFallback(fonts, options)` looks for a
  character, with its marks and selectors, that none of its fonts has among the installed fonts
  (`SystemFontCollection.Default`, or the collection it is given), in this order: the families of
  `InstalledFontFallbackOptions.PreferredFamilies`; for an emoji presented with colors, the color emoji font of the
  platforms (Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji); the families the platforms usually use for the
  script of the character (Microsoft YaHei, PingFang SC or Noto Sans CJK SC for the Han ideographs, the Noto family
  named after a script, the fonts of symbols), those of the platform the code runs on first; then every family that
  has the character, those whose closest face has the weight and the italic of the primary font first, by family
  name and by file. In a family, the face is the one closest to the style of the primary font, at the instance of that
  style when it is a variable font. The characters of an installed face are read from its file when the fallback
  first needs them (`SystemFontDescriptor.Covers`), within a bounded amount of memory, and a file that cannot be read
  or loaded is skipped. The font found for a character is kept by the stack, which its layouts share: each font is
  loaded once. A stack without fallback never uses an installed font; with fallback, the text depends on the fonts of
  the machine. The families of the Han ideographs (and Bopomofo) depend on `TextStyle.Language`, since their forms
  differ: Japanese (`ja`: Yu Gothic, Hiragino Sans, Noto Sans CJK JP), Korean (`ko`: Malgun Gothic, Apple SD Gothic
  Neo, Noto Sans CJK KR), Traditional Chinese (`zh-Hant`, `zh-TW`, `zh-MO`: Microsoft JhengHei, PingFang TC, Noto Sans
  CJK TC), Hong Kong (`zh-HK`, `yue`: PingFang HK, Noto Sans CJK HK, then Traditional Chinese), and Simplified Chinese
  for `zh`, `zh-Hans`, a text without a language and every other language; the families of Simplified Chinese follow
  those of the language. The font found for a cluster is kept per language. The fonts of the stack itself are used in
  their order whatever the language, and `PreferredFamilies` come first.
- **Synthetic bold and oblique.** `TextStyle.Synthesis` makes a replacement for a bold or an italic font the caller
  does not have, by geometry alone. `Oblique` slants every outline to the right around the baseline, by a quarter
  of the height (about 14 degrees); marks follow their letter, advances do not change and decorations stay straight.
  `Bold` thickens the glyphs of a filled text: each glyph is filled together with a stroke of its outline, 1/24 of
  the size wide, whose corners stay sharp unless they are sharper than 60 degrees, so every edge moves out by 1/48
  of the size; each glyph that takes room takes 1/24 of the size more and is drawn in the middle of it. The bold is a
  way to fill: `StrokeText` and `TextLayout.ToPath` use the outlines of the font, slanted but not thickened, and
  `InkBounds` contains the thickened glyphs. Glyphs a font draws with its own colors are drawn as they are. A bold
  or italic font, or an instance of a variable font, is always a better choice when there is one.
- **Language.** `TextStyle.Language` is the language of the text, as a BCP 47 language tag (`"sr"`, `"tr"`,
  `"zh-Hant"`). A font can draw the same characters differently for different languages (the Cyrillic letters of
  Serbian and Bulgarian, the ideographs of Chinese, Japanese and Korean, the ligatures around the dotless i of
  Turkish), with a language system of its OpenType Layout tables for each one. The language selects that language
  system: the first one the font has among the tags the registry of OpenType gives for the language, or else the
  default language system of the font, as without a language.
  - A tag of the registry is for one or several ISO 639 codes, and a code can have several tags: the tag of fewer
    languages is tried first (`ga` is Irish, then Irish Traditional). A language of a macrolanguage also has the
    tags of the macrolanguage (`arb`, Standard Arabic, is drawn as `ar`), and a deprecated subtag those of the subtag
    that replaces it (`iw` is `he`).
  - The script, the region and the variants of the tag count where the registry has a tag for a written form:
    Chinese (`zh` and `zh-Hans` are simplified, `zh-Hant` and `zh-TW` traditional, `zh-HK` and `zh-MO` the forms of
    Hong Kong and Macao, then traditional; `yue` is `zh-HK` and `lzh` is traditional unless the tag says otherwise;
    `zh-Bopo` and `zh-Latn` are phonetic), polytonic Greek (`el-polyton`), the forms of Syriac (`syr-Syre`,
    `syr-Syrj`, `syr-Syrn`), Khutsuri Georgian (`ka-Geok`), phonetic transcriptions (the variants `fonipa`,
    `fonnapa` and `fonupa`), and the Romanian of Moldova (`ro-MD`).
  - The tag is not checked against the registry of language subtags: a language the registry of OpenType has no tag
    for changes nothing. That is the case of a macrolanguage without tag of its own (`sh`; `no` is taken as Bokmål
    and `qu` as the Quechua of Cusco), of the tags kept from older standards (`i-klingon`) and of private use
    subtags.
  - The language only selects the language system: it does not choose fonts, and does not change where lines
    break.
- **Shaping.** Each run of one script, direction and font is shaped with the OpenType Layout tables of the font:
  - the characters are put in the form the font has glyphs for: a character the font lacks is decomposed into parts
    it has, and a character and its marks use the composed glyph when the font has it, so `é` typed as one character
    or as `e` and a combining accent gives the same result; a variation sequence selects its glyph. The marks of a
    character are put in the order they are drawn in, which for Arabic and Hebrew is not the canonical order of
    Unicode;
  - the `GSUB` table substitutes glyphs (ligatures, contextual and localized forms, composition) and the `GPOS` table
    positions them (kerning, marks on their base or on a component of a ligature, marks on marks, cursive
    connection), with the features a client applies by default to horizontal text: `ccmp`, `locl`, `rlig`, `calt`,
    `clig`, `liga`, `rclt`, the direction features (`ltra`, `ltrm`, `rtla`, `rtlm`), `mark`, `mkmk`, `abvm`, `blwm`,
    `curs`, `dist`, `kern`, and `frac`, `numr`, `dnom` around a fraction slash (`1⁄2`);
  - a font without `GPOS` kerning is kerned by its `kern` table; a mark does not move the pen;
  - a font that has a `morx` table (the fonts made for Apple systems) is shaped with it instead of `GSUB`, and kerned
    with its `kerx` table instead of `GPOS` when it has one; the OpenType features of the style select the settings
    of its `feat` table, and its `trak` table spaces the glyphs for the size of the text;
  - a variation sequence the font has (a character and a variation selector, with a glyph of its own or with the
    glyph of the character) is one character: its selector leaves no glyph;
  - the marks of a font that has no positioning table at all are placed from the shapes of the glyphs, as no
    specification describes and as the reference shaper does: a mark goes where its Unicode combining class says
    (above, below, attached, on a side; for the Hebrew, Arabic, Syriac, Lao and Tibetan classes, where the mark
    goes in its script), centered in the advance of its letter or aligned with an end of it, a sixteenth of the em
    from its ink; the marks of one class stack, and the marks on a ligature are placed on the part of the component
    they follow. A mark below that the font draws lower stays there, and a mark above that the font draws higher
    is brought down by half of the distance. The fonts of the scripts that have a model of their own are not
    concerned, nor those of Thai and Lao;
  - spaces of a fixed width and the non-breaking hyphen that a font lacks are made from its space and its hyphen;
  - the scripts whose letters join, **Arabic** (with Persian, Urdu and the other languages written with it) and
    **Syriac**, are shaped as their fonts are made for: each letter takes the isolated, initial, medial or final form
    its neighbors ask for (`isol`, `init`, `medi`, `fina`, and the forms of the Syriac alaph, `med2`, `fin2`,
    `fin3`), marks and format characters do not interrupt a word, a tatweel or a zero width joiner joins and a zero
    width non-joiner separates, and the features are applied in the stages of the Arabic and Syriac specifications
    (composition, forms, required ligatures such as lam-alef, alternates, then the other ligatures). A zero width
    joiner between two letters keeps them from forming a ligature. The hanging style (nastaliq) is drawn with the
    cursive attachments of its fonts. The Syriac abbreviation mark stretches over the word that follows it (`stch`).
    An Arabic font without substitution for the script, as fonts were made before OpenType Layout, has the forms
    of its letters as characters (the Arabic Presentation Forms blocks): each letter is drawn with the character
    of its form when the font has it, and a lam with the alef that follows it with their ligature;
  - **Hebrew** points and cantillation marks are placed by the font; a font that has no feature to place them (or a
    caller that turns `mark` off) gets the precomposed letters of the Alphabetic Presentation Forms block instead;
  - **Thai** and **Lao**: the sara am is drawn as its two parts, a ring above the consonant and a vowel after it, and
    the ring goes under the tone mark or the vowel that is already above the consonant; the marks below a consonant
    are in the order they are stacked in. A Thai font without substitution for the script, as fonts were made before
    OpenType Layout, has other forms of its marks as characters of the private use area (at the code points of the
    fonts of Windows or of Mac OS): a tone mark without vowel above is drawn with its lower form, a mark above a
    consonant with an ascender (po pla, fo fa, fo fan) with its form on the left, a vowel below do chada or to patak
    with its lower form, and yo ying and tho than lose their descender before a vowel below, when the font has
    these characters;
  - **Hangul**: letters (jamo) that make a syllable the font has are drawn with the glyph of the syllable, and a
    syllable followed by a trailing consonant with the glyph of both; the other blocks (Old Hangul, or a font without
    the syllable) are drawn with their letters, shaped by position (`ljmo`, `vjmo`, `tjmo`). A tone mark of Middle
    Korean is drawn before its syllable, or on a dotted circle when it has none;
  - the **Indic scripts** (Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada, Malayalam) are
    shaped syllable by syllable, as the specifications of Microsoft for these scripts describe: the base consonant
    of a syllable is found from what the font does with its consonants (half forms, forms below and after the
    base); a vowel sign that is drawn before the syllable is moved there, and a two-part vowel sign is drawn with
    its parts; a ra and a halant at the start of a syllable become a reph, placed where the script puts it; the
    features of the font are applied in the order of the specifications (`nukt`, `akhn`, `rphf`, `rkrf`, `pref`,
    `blwf`, `abvf`, `half`, `pstf`, `vatu`, `cjct`, then `init`, `pres`, `abvs`, `blws`, `psts`, `haln`), inside each
    syllable. A zero width joiner after a halant asks for a half form and a zero width non-joiner for a visible
    halant. A vowel sign or a mark without a consonant is drawn on a dotted circle, and so is a vowel sign after a
    vowel letter it would be mistaken for another letter with. A font made for the first version of the
    specifications (the script tags without a digit) is shaped as that version asks. `liga` is not applied to these
    scripts unless the caller asks for it;
  - **Khmer**: a syllable is a consonant, the letters written under it (each with the coeng) and its vowel and signs.
    A vowel drawn before the syllable is moved there, a vowel with two parts is drawn with both, and the subscript
    ro, which is drawn on the left of the syllable, goes to its start. The forms of the subscripts (`pref`, `blwf`,
    `abvf`, `pstf`, `cfar`) are applied together inside each syllable, then the presentation forms (`pres`, `abvs`,
    `blws`, `psts`, `clig`). A vowel or a sign without a consonant is drawn on a dotted circle. `liga` is not
    applied unless the caller asks for it;
  - **Myanmar** (Burmese and the other languages of the script, with the extended blocks): the kinzi, written before
    the consonant it is drawn above, is moved after it; the vowel e and the medial ra are moved to the left of the
    syllable; an anusvara written after a vowel below is put before it. The features of the font are applied in the
    order of the specification (`rphf`, `pref`, `blwf`, `pstf`, then `pres`, `abvs`, `blws`, `psts`), inside each
    syllable. A font that only has the script under the tag of the first version of the specification (`mymr`) is
    not reordered: its features are applied as those of a simple script;
  - the scripts of the **universal shaping model** (Tibetan, Sinhala, Javanese, Balinese, Tai Tham, Cham, Lepcha,
    Newa, Kaithi, Mongolian, N'Ko, Adlam, Duployan and some eighty others, the scripts registered for the
    "Universal Shaping Engine" of Microsoft): the class of each character comes from its Unicode properties, and the
    text is cut into clusters of a base with its stacked or subjoined consonants, its vowels, their modifiers and
    its final consonants, each in the order above, below, after. The features of the font are applied in the order
    of the specification (`locl`, `ccmp`, `nukt`, `akhn`; `rphf`; `pref`; `rkrf`, `abvf`, `blwf`, `half`, `pstf`,
    `vatu`, `cjct`), inside each cluster; then the reph goes after the base and what is drawn before the base (a
    vowel, the glyph `pref` made) to the start of the cluster, or after the last halant that is still there. The
    letters of the scripts that join (Mongolian, N'Ko, Adlam, Mandaic...) take their form (`isol`, `init`, `medi`,
    `fina`) from their neighbors as Arabic letters do, and a free variation selector of Mongolian chooses the form
    of its letter; in the other scripts the form is the place of the cluster among the clusters around it. Then
    come `abvs`, `blws`, `haln`, `pres` and `psts`. A cluster without base is drawn on a dotted circle. An Indic font
    made for this model (the script tags that end with 3) is shaped with it.

  A font that has no feature for the script of a text, only for a default script (`DFLT`, `latn`), was made for no
  model: its features are applied as those of a simple script. A font without substitution table at all is shaped
  with the model of the script.

  Control characters are not drawn and format characters (joiners, variation selectors, the soft hyphen where the line
  is not broken) are invisible. A character no font of the stack has is drawn with the missing glyph of the primary
  font, and `HasMissingGlyphs` says so: nothing throws.
- **Rendering.** The outlines are scaled to the size and placed at fractions of a pixel, then filled or stroked like any
  path: exact coverage, the same compositing, the same flattening tolerance. By default nothing is snapped to the
  pixel grid and the hinting of the font is not applied (see **Hinting** below); the same text gives the same pixels
  on every platform, with or without hinting. The glyphs and the
  decorations of one paint are one shape: where glyphs overlap, the brush is applied once. The brush of `FillText`
  paints the spans that have none; `StrokeText` strokes every outline with its pen. `TextLayout.ToPath` gives the
  outlines as a `VectorPath`; filling or stroking it changes the same pixels to the same values as a layout of one
  paint.
- **Subpixel rendering** (`TextLayoutOptions.SubpixelRendering`, `None` by default). For an LCD screen whose pixels
  are three vertical stripes, `Rgb` or `Bgr` (the order of the stripes from left to right) gives each color of a
  pixel the coverage of its stripe, as ClearType and FreeType do: the glyphs are rasterized at three times the width
  of the image, and the coverage of each third of a pixel is filtered with the default LCD filter of FreeType (8, 77,
  86, 77 and 8 over 256), then each color of an opaque pixel is composited with its own coverage; a pixel that is not
  opaque gets the mean of the three. It applies to a layout filled at a point with antialiasing, with `SolidBrush`
  paints that use `SourceOver` and `Normal` blending, outside a linear compositing space, on `Rgba32`, `Bgra32`,
  `Rgb24`, `Rgba64` and `Rgb48` images, for a text without color glyphs, backgrounds, outlines or synthetic bold;
  the transformation and the clip of the canvas apply. Anything else, and a text along a path or a glyph run, is
  drawn with grayscale antialiasing. The colored fringes show when the image is scaled or seen on another screen.
- **Hinting** (`TextLayoutOptions.Hinting`, `None` by default). Small text (9 to 16 pixels) is blurry when its edges
  fall across pixels; hinting fits the outlines to the pixel grid of the layout:
  - `Light`: the outlines are moved along the vertical axis only, without the instructions of the font. The
    alignment zones of the font (baseline, x-height, cap height, ascenders, descenders, measured on reference letters,
    with the overshoot of the round letters kept from half a pixel) go to whole pixels, horizontal stems become a
    whole number of pixels thick, and the rest of the outline follows; a gap of three quarters of a pixel keeps a
    pixel (the dot of an i). The advances and the horizontal positions do not change. Every outline format.
  - `Full`: the TrueType instructions of the font (`fpgm`, `prep`, `cvt `, the instructions of each glyph) fit the
    outlines along both axes, with the version 40 interpreter of FreeType for black and white pixels
    (`FT_LOAD_TARGET_MONO`) as the reference: on the fonts of the corpus (Droid Sans, Open Sans and Roboto, hinted by
    hand), every point of every glyph at sizes 9 to 16, 20 and 24 is where FreeType puts it. The advances are those of
    the hinted glyphs, whole pixels, plus what the positioning of the text adds, rounded; each glyph starts on a whole
    pixel. An instance of a variable font is hinted with its own points and control values (`gvar` and `cvar`; the
    variable fonts of the corpus match FreeType too, but for 11 points by 1/64 of a pixel). CFF and CFF2 outlines are
    fitted along the vertical axis with their hints: the horizontal stem hints of each glyph, with the hint masks
    that replace them, and the alignment zones of the private DICT (`BlueValues`, `OtherBlues`, `BlueScale`,
    `BlueShift`, `BlueFuzz`); their advances are rounded to whole pixels. TrueType outlines without instructions
    (neither a font program nor a control value program) and a font whose programs break a rule of the specification
    are hinted as with `Light`; a glyph whose instructions break one is drawn unhinted. The programs are untrusted: every instruction is charged to `MaxGlyphComplexity` (a program that
    loops forever is an `ImageResourceLimitException`), the calls are nested at most 64 deep, and the stack, the
    storage, the functions and the twilight zone are sized from `maxp` and charged to `MaxLiveAllocationBytes`.

  The baseline of each hinted glyph is on a whole pixel of the layout, and what the layout measures is what it draws.
  The grid is the pixel grid of the layout: draw it at a whole-pixel origin and without a transform that scales or
  rotates the canvas. In a vertical layout, a glyph is fitted in its own orientation: an upright glyph starts on a
  whole pixel down the column, and a glyph on its side has its baseline on a whole pixel across it; with `Full`, each
  glyph starts on a whole pixel along both axes and the advances down the column are whole pixels (the advance of an
  upright glyph, which the instructions do not hint, is rounded). The contrast across the horizontal edges (the sum of the
  differences between vertically neighboring pixels divided by the coverage, at 10 to 16 pixels, averaged) goes up
  with hinting:

  | Font | None | Light | Full |
  | --- | --- | --- | --- |
  | Droid Sans | 0.730 | 0.807 (+10.6 %) | 0.784 (+7.5 %) |
  | Open Sans | 0.792 | 0.876 (+10.5 %) | 0.864 (+9.1 %) |
  | Roboto | 0.729 | 0.798 (+9.5 %) | 0.778 (+6.8 %) |

  Across the vertical edges, `Full` raises the contrast of Droid Sans by 11.8 %, and changes that of Open Sans and
  Roboto by -3.0 % and +1.9 %: their instructions mostly fit the vertical axis (`TextLayoutTests.HintingMakesSmallTextSharper`
  measures it).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawHintedText;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawSmallLabel(string fontPath, string outputPath)
{
    // The instructions of the font fit the glyphs to the pixel grid: sharper text at small sizes, with advances
    // of whole pixels. TextHinting.Light fits them vertically only, without the instructions, for any font.
    var options = new TextLayoutOptions { Hinting = TextHinting.Full };
    var layout = TextLayout.Create("Settings and preferences", new TextStyle(Font.Load(fontPath), size: 12), options);

    using var image = new Image<Rgba32>((int)layout.Width + 8, (int)Math.Ceiling(layout.Height) + 8, new Rgba32(255, 255, 255));

    // The grid is the pixel grid of the layout: draw it at a whole-pixel origin, without a transform that scales it
    image.Draw(canvas => canvas.FillText(new Rgba32(0, 0, 0), layout, new PointD(4, 4)));
    image.Save(outputPath);
}
```
<!-- endref -->

- **On a path.** The baseline of the first line follows the path, from its start, and the text stands on the left of
  its direction: above a path drawn from left to right. Each character, with its marks, is placed whole where the
  middle of its advance falls on the path and is turned to the direction of the path there; a glyph is never bent. The
  other lines of the layout, the decorations and the offsets of the glyphs keep their distance to the first baseline,
  across the path. `TextPathOptions` move the text along the path (`Alignment`, `StartOffset`) and away from it
  (`BaselineOffset`), put it on the other side (`Side = Right`: the path is followed from its end, as if it were
  reversed) and say what happens beyond the ends of an open path: by default (`Overflow = Extend`) the text continues
  straight, in the direction the path has at that end; with `Clip`, a character whose middle is not on the path is not
  drawn. A path of one closed contour has no end: the text goes around it. The contours of a path follow each other,
  without the gap between them, and a path without any segment draws nothing. A path is measured along the same
  segments that are drawn for it, and the direction is the one of the segment: no trigonometric function is involved,
  so the pixels are the same on every platform. A decoration is cut where the direction of the path changes. On a
  tight curve, neighboring characters overlap or part; give letter spacing to the style when that matters. A
  vertical layout follows a path as it follows its lines: from the top of the line, with the central baseline of the
  first line on the path, so that down a vertical path the text is the one drawn at a point, and along a path that
  goes to the right it is that text turned a quarter of a turn. The lines that follow are on the right of the
  direction of the path, whatever side the lines of the layout go to.
- **Measuring.** `Width` and `Height` are the size of the text, `Lines` gives each line (its part of the text, its
  position, its width, its baseline), and `InkBounds` contains everything that is drawn; `GetInkBounds(pen)` adds the
  reach of a pen that strokes the text. `GetOrigin(anchor, horizontal, vertical)` gives the origin that puts a point
  of the box of the layout, or of its ink, on an anchor, and `GetOrigin(rectangle, horizontal, vertical)` the one that
  aligns it in a rectangle. The anchors are the sides of the image, whatever the direction of the text; a vertical
  layout has no baseline along y. The line of a vertical
  layout is a column: its rectangle is the one it has on the image, its `Baseline` is the distance from its left to
  its central baseline, and the `Baseline` of the layout is the one of its first column, from the left of the layout.
- **Positions of the text.** `HitTest(point)` gives the character at a point of the layout (the point of the canvas
  less the origin the layout is drawn at), or the nearest one, and which half of it the point is on: its `CaretIndex`
  is where a click puts a caret. A hyphen or an ellipsis the layout adds is not a character of the text: a point on it
  gives the nearest character, and no selection covers it. `GetCaretRectangle(index)` is where that caret is drawn, and
  `GetSelectionRectangles(start, length)` the rectangles that highlight a range of the text, line by line. A
  character is a grapheme cluster (a letter with its marks, an emoji sequence), and takes the space of its advance, not
  of its ink; the characters a font draws as one glyph share its width. A right-to-left character starts on its
  right: in a text that mixes directions, a caret jumps where the direction changes, and a range of the text can be
  several rectangles on one line. In a vertical layout, a character is found down its column, a caret lies across
  its column (a rectangle without height), and a selection covers the characters that follow each other down it.
- **Cost.** Creating a layout allocates (its glyphs and positions) and decodes each distinct glyph once, which validates
  the font data the text uses: drawing a layout then only fails on a limit of the image or on cancellation, and
  allocates nothing. The time to create a layout grows with the length of the text and with the number of lookups
  of the font: every lookup of a feature is tried at every glyph, and a font of a complex script can have thousands
  (on a recent laptop, a paragraph of 500 characters takes under a millisecond with a Latin or an Arabic font, and
  ten to twenty times more with a Devanagari or a Tibetan font). `FillText(brush, text, font, size, origin)` creates a layout on each call; create the layout
  yourself to measure a text or to draw it more than once. Layouts, styles, options and rich texts are immutable and
  thread-safe.
- **Limits.** `MaxTextLength` (UTF-16 code units), `MaxTextGlyphs`, `MaxTextLines` and `MaxGlyphComplexity`, from the
  configuration the primary font of the first span was loaded with.

**Glyph runs**. A caller that shapes text itself, a browser engine for example, draws the glyphs it placed with
`canvas.FillGlyphs(brush, font, size, glyphs, options)`: each `PositionedGlyph` is a glyph of the font and its origin
on the baseline, in the coordinates of the drawing. Each glyph is filled on its own, over the ones before it, as
browsers draw a text. Under a transformation that keeps the axes (or swaps them), the origin of a glyph on the canvas
is moved to the nearest quarter of a pixel along the line and to the nearest pixel across it (to the nearest pixel
without antialiasing), and the glyph is painted from its coverage in the pixels around the pixel of its origin; under
a transformation that turns, skews or is projective, and for a glyph larger than 128 by 128 pixels, it is filled as a
shape where it is. `GlyphRunOptions` gives a synthetic bold and oblique (with the width and the shear browsers use when
they differ from those of `FontSynthesis`), the palette of the glyphs a font draws with its own colors (`COLR`,
`sbix`, `CBDT`, which are drawn as a text draws them), and a `GlyphCache`. A cache, owned by the caller and bounded in
bytes, keeps the coverage of a glyph for each font object, size, transformation, position in a pixel, antialiasing and
bold, and the display lists of the glyphs of colors and of images: the pixels are the same with or without it, and a
run whose glyphs are in the cache allocates nothing. `canvas.StrokeGlyphs(pen, font, size, glyphs, options)` strokes
the outlines of a run as one shape, as `StrokeText` does. A variable font draws the glyphs of its instance.
A caller that has the outlines themselves (the glyphs of the fonts of another format, the markers of a chart) fills
them with `canvas.FillGlyphOutline(brush, outline, transform, cache)`: the `VectorPath` is placed by the
transformation, its origin on the canvas moved to the nearest quarter of a pixel along each axis (to the nearest pixel
without antialiasing), and painted from its coverage, which the `GlyphCache` keeps for each path object, linear part
of the transformation, position in a pixel and antialiasing. The pixels are those of `Fill` at the moved origin. An
outline with an ellipse or an arc, one larger than 128 by 128 pixels, and one drawn under a projective transformation
are filled as a shape where they are.

Letter spacing is added after each character, and not after those that draw nothing (a zero width joiner, a soft hyphen
that is not shown) nor after the hyphen or the ellipsis a line adds.

What text layout does not do yet: letter spacing is added between the letters of
every script, including those that join. Justification does not lengthen Arabic words (kashida). The advances of a
bitmap strike are not used. Justification shares its room equally between its opportunities, without the priorities
of some typographic traditions (spaces before characters, punctuation compression of Japanese). Optimal line breaking
has no fitness classes (it does not avoid a loose line next to a tight one) and does not choose the breaks to fit
`MaxLines`. A ruby annotation is only set over its base (above it, or on the right of a vertical line), without
overhang over the text around it and without the spacing rules of Japanese typography (JIS X 4051). In vertical
lines, the punctuation is not compressed
nor hung, the side of an underline is not a choice, a line cannot be read from the bottom, and the marks of a font
that has no positioning table are not placed on upright letters. Along a path, the glyphs are placed and turned,
not bent to the curve, and the rectangles of the placeholders are those of a text drawn at a point. A placeholder is
room, not a drawing: the layout holds no image.

The glyphs and positions are checked against the Annotated OpenType Specification tests of Adobe for every format of
the lookups, and against the OpenType shaper of HarfBuzz for texts set in the fonts of the test corpus; line breaking
and bidirectional ordering are the algorithms of `Meziantou.Framework.Unicode`, which pass the conformance tests of
the Unicode Consortium.

### Metadata, color profiles and orientation

`Image.Metadata` holds the source format, the windows of an OpenEXR file, the headers of a Radiance HDR, DPX or
Cineon file (informational only; the Cineon encoder copies its header) and the properties of a DNG file (informational only), the EXIF orientation, the
resolution, the pixel aspect ratio, ICC/EXIF/XMP profiles (byte-for-byte payloads), the CICP color description, the
content light level, the mastering display color volume and text entries.

- **Color profiles are preserved, never applied implicitly.** A profile labels the pixels; untagged pixels are assumed
  sRGB. Decoders keep it, encoders write it (for example PNG `iCCP`, JPEG APP2), conversions keep it only when it can
  still label the converted pixels (gray profile for gray formats, RGB profile for color formats). Colors are converted
  only on request (see [Color management](#color-management)). A CMYK image (a JPEG file, a TIFF page, a JPEG 2000
  file, a JPEG XL file with a black channel, a PSD document or a JPEG XR file) is rejected by an untyped load unless the load asks for its conversion (`CmykConversionOptions`); JPEG files,
  TIFF pages, PSD documents and JPEG XR files load as they are as `Cmyk32`/`Cmyk64` pixels.
- **Transfer functions are labels too.** `Metadata.TransferFunction` is `Srgb` (the default: sRGB samples, or as described
  by the ICC profile) or `Linear` (linear-light samples, declared by a QOI colorspace of 1 or by a JPEG XL color
  encoding with the sRGB primaries and a linear transfer function). Only `ConvertColorProfile` converts the pixels (and
  resets the label); linear-light resizing filters `Linear` samples directly. A file stores the label as a field (QOI,
  JPEG XL, DPX, KTX 2.0), or because its samples are linear light (OpenEXR, Radiance HDR, floating-point TIFF, PSD,
  JPEG XR and DNG): the other encoders treat `Linear` as metadata they cannot store, so the samples are never silently relabeled as
  sRGB. AVIF, HEIC and PNG have no field for the label, but a linear CICP description that they store says the same. The
  label is the one of linear sRGB samples: it is equivalent to a linear CICP description of BT.709 primaries, and linear
  samples of other primaries (BT.2020, P3) are only written to a format that stores their description.
- **CICP color descriptions are labels too.** `Metadata.Cicp` holds the code points of ITU-T H.273 that an AVIF, HEIC or
  PNG (`cICP`) file declares, or that are equivalent to the enumerated color encoding of a JPEG XL file: color primaries, transfer
  characteristics, matrix coefficients and range. The decoder applies the matrix and the range to produce RGB; the
  primaries and the transfer characteristics are not applied when a file is read or written (the samples of an HDR
  image are returned as they are stored). `ConvertColorProfile` converts the pixels from the color space they
  describe, and linear-light processing decodes the samples with their transfer function. The AVIF and HEIC encoders
  store the description (with the matrix and the range that it used), the PNG encoder stores its primaries and its
  transfer characteristics when no ICC profile is written (a `cICP` chunk takes precedence over `iCCP`, so the PNG
  decoder does not adopt the profile of a file that has both), and the JPEG XL encoder stores it when the
  format can enumerate it (full-range RGB with the sRGB, Display P3, DCI-P3 or BT.2020 primaries). For the other
  encoders, a description that is not equivalent to sRGB is metadata the format cannot store, unless an ICC profile is
  written.
- **Light levels, the mastering display and the shape of the pixels are labels too.** `Metadata.ContentLightLevel`
  (MaxCLL and MaxPALL, in cd/m2) and `Metadata.MasteringDisplay` (the primaries, the white point and the luminance
  range of the display, as the integers of SMPTE ST 2086) describe high dynamic range samples as they were mastered;
  nothing computes them from the pixels. `Metadata.PixelAspectRatio` is the relative width and height of a pixel:
  nothing resamples the pixels to make them square, and an operation that swaps the axes of the image (a quarter turn,
  `AutoOrient()` for the orientations that transpose) swaps its terms, and those of `Metadata.Resolution`. AVIF and HEIC store the three of them; PNG stores the
  light levels (`cLLI`, in whole cd/m2 once read) and the mastering display (`mDCV`, only with the `cICP` chunk it
  completes); JPEG XL stores the MaxCLL of a PQ image as its intensity target, when a half-precision number holds it, MaxPALL is unknown (0) and it is neither 255 nor 10,000 or more; PNG, GIF and DPX store the shape of the pixels: PNG as a `pHYs` chunk without unit when there is no
  resolution (with one, whose densities are stored instead, the ratio must be the one they give), GIF as a multiple of
  1/64 from 1/4 to 270/64. For the other encoders, and for the ratios these formats cannot express, they are metadata the
  format cannot store (a ratio of square pixels excepted).
- **Orientation is reported, never applied by decoders.** `Metadata.Orientation` reports the EXIF orientation;
  `AutoOrient()` transforms the pixels for all eight orientations and resets it to `TopLeft`. On save, the typed
  orientation is authoritative: EXIF orientation and dimension tags are rewritten and thumbnails made stale by geometry
  changes (a load of an area included) and pixel edits (the row callbacks and the setter of the indexer included) are
  removed. The `tiff:Orientation` and the dimensions (`tiff:ImageWidth`, `tiff:ImageLength`, `exif:PixelXDimension`,
  `exif:PixelYDimension`) that an XMP packet has are rewritten too, since some readers use them; the rest of the packet is
  written byte for byte. The previews of maker notes, XMP packets and PNG text chunks are kept.
- **The resolution is authoritative on save too.** `Metadata.Resolution` reports the one of the container, or the one of
  the EXIF data when the container gives none. On save, the resolution that the EXIF data has is rewritten to match it,
  since many readers prefer it. WebP, AVIF, HEIC and JPEG XL store the resolution in EXIF data that already has one;
  without such data, it is metadata that they cannot store. `null` leaves the EXIF data unchanged.
- **An image saved without its gain map does not announce one.** The XMP packet of an Ultra HDR photo lists the images of
  its file (`Container:Directory`) and declares a gain map (`hdrgm`): these properties are removed on save when the list
  has a gain map, and `JpegEncoder.GainMap` writes those of the new gain map.
- **Saving follows `ImageEncoder.MetadataHandling`**: `Strict` (default) throws `UnsupportedImageFeatureException` for
  metadata the format cannot store, `DiscardUnsupported` drops it, `Strip` writes no optional metadata. Animation timing
  is never affected. A malformed caller-supplied EXIF, ICC or XMP payload is rejected at save time.
- **A cursor hotspot is per-frame metadata** (`FrameMetadata.Hotspot`). CUR and ANI always store one per image (the
  top-left corner when the frame has none), whatever the policy. For every other output a frame hotspot is metadata the
  format cannot store: it follows `MetadataHandling` like the rest, so a cursor is never saved as a plain picture
  without an explicit choice.
- Decoded metadata is bounded: payloads, decompressed text included, are charged to `MaxMetadataBytes`.

| Metadata | PNG | GIF | JPEG | WebP | QOI | BMP | TGA | PNM |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| ICC profile | `iCCP` | `ICCRGBG1012` application extension (RGB profiles) | APP2 (up to 255 segments) | `ICCP` (RGB profiles) | not stored | not stored | not stored | not stored |
| EXIF and orientation | `eXIf` | not stored (orientation must be `TopLeft`) | APP1 (at most 65,527 bytes) | `EXIF` | not stored (orientation must be `TopLeft`) | not stored (orientation must be `TopLeft`) | not stored (orientation must be `TopLeft`) | not stored (orientation must be `TopLeft`) |
| XMP | `iTXt` `XML:com.adobe.xmp` | `XMP DataXMP` application extension | APP1, standard XMP only (at most 65,504 bytes, no extended XMP) | `XMP ` | not stored | not stored | not stored | not stored |
| Text | `tEXt`/`zTXt`/`iTXt` (language tags well-formed as RFC 5646 says) | Comment extension (`Comment` entries, Latin-1) | COM (`Comment` entries, Latin-1, at most 65,533 characters) | not stored | not stored | not stored | not stored | not stored |
| CICP color description, light levels, mastering display | `cICP` (without ICC profile), `cLLI`, `mDCV` (with `cICP`) | not stored | not stored | not stored | not stored | not stored | not stored | not stored |
| Pixel aspect ratio | `pHYs` without unit (without resolution) | a byte, in 1/64 from 1/4 to 270/64 | not stored | not stored | not stored | not stored | not stored | not stored |
| Resolution | `pHYs` (pixels per meter) | not stored | JFIF density | not stored | not stored | `biXPelsPerMeter`/`biYPelsPerMeter` | not stored | not stored |
| Linear transfer function | with a linear CICP description | not stored | not stored | not stored | header colorspace 1 | not stored | not stored | not stored |

TIFF stores the resolution, the orientation, an ICC profile and XMP (no EXIF block, no text entries); ICO stores no
metadata, CUR only the hotspot of each representation, and ANI the hotspot of each frame plus one `Title` and one `Author`
text entry (Latin-1). AVIF and HEIC store the ICC profile and the CICP color description (`colr` boxes), EXIF and XMP
(items), the orientation of a still image (`irot` and `imir` properties, never an EXIF block created for it), the
content light level, the mastering display color volume and the pixel aspect ratio (`clli`, `mdcv` and `pasp` boxes);
AVIF also stores the orientation of an image sequence (the matrix of its track headers), which HEIC does not store
yet. Neither format has a text entry or a resolution. JPEG XL stores an ICC profile (in the
codestream), EXIF and XMP (in `Exif` and `xml ` boxes), the orientation (in the image header, not as an EXIF tag), the
linear transfer function and a CICP color description; it stores no resolution and no text entry. A JP2 file stores an
ICC profile (in its color specification box: a grayscale profile or a matrix-based RGB profile, the only ones the
format allows there), the resolution (capture resolution box), EXIF, which carries the orientation, and XMP (UUID
boxes); it stores no text entry, no CICP color description and no linear transfer function, and a JPEG 2000 codestream
written without a file stores no metadata at all. A JPEG XR file stores an ICC profile, EXIF (without its thumbnail),
XMP, the resolution and the orientation, and its floating-point samples are linear light; it stores no text entry and no
CICP color description. Unknown chunks, segments, boxes and extensions are skipped on decode
and not round-tripped.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_EditMetadata;format=md-fenced-code-block;dedent=true -->
```csharp
public static void EditMetadata(string path)
{
    using var image = Image.Load(path);
    image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "Sunset"));
    image.Metadata.Resolution = new ImageResolution(300, 300);
    image.Save(path, new PngEncoder { MetadataHandling = MetadataHandling.Strict });
}
```
<!-- endref -->

### Color management

Color conversion between ICC profiles is always explicit. `image.ConvertColorProfile(profile)` converts every frame and
the poster from the color space of the image to the color space of `profile`, then labels the image with it:

- The source is `Metadata.IccProfile`. Without profile it is the color space of the CICP color description
  (`Metadata.Cicp`): the function of its transfer characteristics, then its color primaries, adapted to the white of
  the ICC connection space with the linear Bradford transform. Unspecified code points are those of sRGB, the matrix
  coefficients and the range play no part (they describe how a file stored the samples), and reserved primaries or
  transfer characteristics are rejected. Without profile and without description, or with a description that is
  equivalent to sRGB, the source is sRGB (`IccProfile.Srgb`), sGray for grayscale pixel formats
  (`IccProfile.SrgbGray`), or their linear-light counterparts when `Metadata.TransferFunction` is `Linear`. A profile
  together with the `Linear` label is ambiguous and rejected.
- After the conversion the profile describes the pixels: a color description that is not equivalent to sRGB, the
  content light level and the mastering display are removed with the colors they described.
- `IccProfile.DisplayP3` is a built-in destination of a wider gamut than sRGB (the DCI-P3 primaries, the D65 white
  point and the sRGB transfer function), built as `IccProfile.Srgb`.
- The pixel format is kept, so the destination must be an RGB profile for color formats and a grayscale profile for
  `Gray8`/`Gray16`. Colors are converted at the storage precision (16-bit formats stay 16-bit); alpha is copied
  unchanged and the color of transparent pixels is converted like any other.
- The operation is transactional, like a geometry change: on failure or cancellation the image keeps its pixels and
  its profile, so pixels are never left with a profile that does not describe them. The old and new buffers are
  budgeted together.
- When both profiles have identical bytes nothing is converted: converting an untagged image to `IccProfile.Srgb` only
  labels it.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvertToSrgb;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ConvertToSrgb(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // Decoders keep the embedded profile as a label; converting the colors is always explicit.
    // An image without profile is already sRGB (sGray for grayscale pixels): nothing is converted then.
    var grayscale = image.PixelFormat is PixelFormat.Gray8 or PixelFormat.Gray16;
    image.ConvertColorProfile(grayscale ? IccProfile.SrgbGray : IccProfile.Srgb);

    // Untagged pixels are read as sRGB: the label can be removed for formats that cannot store a profile
    image.Metadata.IccProfile = null;
    image.Save(outputPath);
}
```
<!-- endref -->

High dynamic range samples (the PQ and HLG transfer characteristics, 16 and 18) are not converted implicitly: an ICC
profile describes a standard dynamic range, and compressing highlights into it changes the look of the image.
`ConvertColorProfile` rejects them unless `IccColorTransformOptions.ToneMapping` says how. They are the samples of an
image whose CICP color description says so and that has no ICC profile, or of an image whose ICC profile has a `cicp`
tag (ICC.1:2022, version 4.4) that says so (`IccProfile.Cicp`): the curves of such a profile only approximate the
functions, and the samples are converted from the color space of the tag.

- PQ samples are the light of a display, up to 10,000 cd/m2. HLG samples are the light of a scene, turned into the
  light of a display by the opto-optical transfer function of Rec. ITU-R BT.2100 for the peak of the source.
- `TargetWhiteLuminance` (203 cd/m2 by default, the reference white of Report ITU-R BT.2408) becomes the white of the
  result. `SourcePeakLuminance` is the brightest light of the source, which the curve maps to that white: when it is
  not set, it is the maximum content light level of the image (PQ), else the maximum luminance of its mastering
  display, else 10,000 cd/m2 (PQ) or 1,000 cd/m2 (HLG).
- `Operator` is the curve: `Bt2390` (the default: the EETF of Report ITU-R BT.2390, which keeps the light below a knee
  and rolls off above), `Clip`, `Reinhard`, `Hable` or `Mobius`. Every curve is applied to the largest component of a
  color and the three components are scaled together, so highlights keep their hue. The result is linear light in
  the primaries of the source, which is then converted to the destination profile like any other color; a source
  whose peak is below the white is neither compressed nor brightened.
- Samples are 8-bit or 16-bit integers from end to end: there is no floating-point pixel format, and the converted
  image is a standard dynamic range one.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvertHdrToSrgb;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ConvertHdrToSrgb(string avifPath, string pngPath)
{
    using var image = Image.Load(avifPath);

    // The image has no ICC profile: its color description (BT.2020 primaries with PQ samples, for
    // example) is what the colors are converted from. PQ and HLG samples are only converted when
    // the options say how the light above the white of the result is compressed.
    var options = new IccColorTransformOptions
    {
        ToneMapping = new HdrToneMappingOptions { Operator = HdrToneMappingOperator.Bt2390 },
    };
    var grayscale = image.PixelFormat is PixelFormat.Gray8 or PixelFormat.Gray16;
    image.ConvertColorProfile(grayscale ? IccProfile.SrgbGray : IccProfile.Srgb, options);

    // The pixels are sRGB ones: the color description and the light levels went with the conversion
    image.Save(pngPath, new PngEncoder { MetadataHandling = MetadataHandling.Strict });
}
```
<!-- endref -->

`IccColorTransform` is the underlying primitive: an immutable, thread-safe conversion between two profiles for
interleaved 8-bit, 16-bit or floating-point samples without alpha (in place when both profiles have the same number of
channels). Integer samples cover the whole range of their type, floating-point samples are in [0, 1], and colors outside
the destination gamut are clipped per channel unless `IccColorTransformOptions.GamutMapping` maps them (see below). A
conversion to a CMYK output profile gives CMYK samples (ink amounts, 0 is no ink), the layout of `Cmyk32` and `Cmyk64`;
for images, `CloneAs<Cmyk32>` with `PixelConversionOptions.CmykConversion` does it (see the CMYK images below). `IccColorTransformOptions.ClipFloatingPointSamples = false`
keeps the floating-point samples outside [0, 1] instead, at the source and at the destination: the light above the white
of high dynamic range colors, and the negative components of colors outside the destination gamut. The tone curves are
then extended (a parametric curve continues its function above 1, a sampled curve the slope of its last interval, and
every curve is mirrored through its value at 0 below it, like the extended transfer functions of CSS Color 4) and the
matrices have no range; only conversions made of tone curves and matrices can do so, and `IccColorTransform.Create`
refuses the option for a conversion through a lookup table or with a gamut mapping (`UnsupportedImageFeatureException`).
The default clips, as before, and `ConvertColorProfile` on an image keeps its own rules (samples outside [0, 1] of a
float image are rejected).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvertSamples;format=md-fenced-code-block;dedent=true -->
```csharp
public static byte[] ConvertSamplesToSrgb(IccProfile sourceProfile, ReadOnlySpan<byte> samples)
{
    // A transform is immutable and thread-safe: create it once for a pair of profiles and reuse it
    var options = new IccColorTransformOptions { Intent = IccRenderingIntent.Perceptual };
    var transform = IccColorTransform.Create(sourceProfile, IccProfile.Srgb, options);

    // Interleaved samples without alpha: 1 (gray), 3 (RGB) or 4 (CMYK) per source color, 3 per sRGB color
    var converted = new byte[samples.Length / transform.SourceChannelCount * transform.DestinationChannelCount];
    transform.Convert(samples, converted);
    return converted;
}
```
<!-- endref -->

Supported profiles are ICC version 2 and version 4 input, display, output and color space profiles for grayscale, RGB
and CMYK data, with a CIEXYZ or CIELAB connection space:

- **Matrix-based profiles**: `rXYZ`/`gXYZ`/`bXYZ` with `rTRC`/`gTRC`/`bTRC`, or `kTRC` for grayscale; sampled, gamma
  and parametric curves.
- **Table-based profiles**: `A2B0`/`A2B1`/`A2B2` and `B2A0`/`B2A1`/`B2A2` tags of type `lut8Type`, `lut16Type`,
  `lutAToBType` or `lutBToAType`. They take precedence over the matrix and curves of the same profile.
  `IccColorTransformOptions.Intent` selects the table: perceptual (0), colorimetric (1) or saturation (2); a profile
  without the table of the intent uses its perceptual table, then its matrix and curves. CMYK samples are ink
  amounts: 0 is no ink.

**CMYK images.** A JPEG file with four components (CMYK or YCCK inks), a TIFF page of separated data
(`PhotometricInterpretation` 5) and a CMYK PSD document keep their inks when they are loaded as `Cmyk32` or `Cmyk64` pixels (see the CMYK
formats above). Loaded as another format, their colors are converted, as are those of a JPEG XL file with a black
channel, and like every color conversion this one is
explicit: set `ImageDecodeOptions.CmykConversion` (or `ImageReaderOptions.CmykConversion`;
the pages of a TIFF document take the options of `ImageCollectionEntry.Decode`). Without it the load throws an
`UnsupportedImageFeatureException`; `Identify` always works and reports `ImageColorModel.Cmyk` or `Ycck` with the
embedded CMYK profile, so a caller can decide first. Other images are not affected by the setting.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LoadCmykJpeg;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image LoadCmykJpeg(string path)
{
    // Default options: converted to sRGB from the CMYK profile of the file, or from
    // IccProfile.Cgats001CompatibleCmyk when it has none. Images that are not CMYK are loaded as usual.
    var conversion = new CmykConversionOptions
    {
        Transform = new IccColorTransformOptions { Intent = IccRenderingIntent.Perceptual },
    };

    // The pixels are RGB, labeled with the destination profile (image.Metadata.IccProfile)
    return Image.Load(path, new ImageDecodeOptions { CmykConversion = conversion });
}
```
<!-- endref -->

- `DestinationProfile` (default `IccProfile.Srgb`) is an RGB profile. The loaded image has `Rgb24` pixels labeled with
  it: the pixels and their profile change together, and the CMYK profile is not kept. A typed load then converts the
  layout as for any RGB image. A TIFF page keeps what JPEG does not have: an unassociated alpha sample is copied
  (`Rgba32`), and 16-bit inks are converted with their precision (`Rgba64`).
- The source is the CMYK profile embedded in the file. A file without one (or with a profile of another color space,
  which cannot describe inks) uses `AssumedSourceProfile`, by default `IccProfile.Cgats001CompatibleCmyk`; set it to
  another CMYK profile, or to `null` to reject such files. An embedded CMYK profile that is malformed or not supported
  is an error: it is never replaced by the assumed profile.
- `Transform` is the rendering intent and the black point compensation, as for `IccColorTransform`.
- `IccProfile.Cgats001CompatibleCmyk` is `CGATS001Compat-v2-micro.icc` of the
  [Compact ICC Profiles](https://github.com/saucecontrol/Compact-ICC-Profiles) collection by Clinton Ingram, released
  to the public domain (CC0-1.0) and stored unmodified: web offset printing on coated paper, from the CGATS TR 001
  characterization data. Its single table of 6 points per ink reproduces the overall appearance of the printing
  condition, not the exact colors of a full-size press profile, and it only converts from CMYK: it can be a source
  with any intent, never a destination.
- JPEG files store ink samples as complements (255 is no ink), as Adobe Photoshop writes them, and decoders read every
  four-component file that way, with or without the Adobe APP14 segment: so does the library. The segment says whether
  the first three components are coded as luma and chroma (transform 2, YCCK) or not (transform 0, or no segment:
  CMYK). TIFF pages store ink amounts (0 is no ink), whatever their compression: a JPEG datastream inside a TIFF page
  is not complemented.
- Every pixel goes through the ICC conversion, which is evaluated exactly, one color at a time: decoding a CMYK image
  is much slower than decoding an RGB image of the same size.

**Converting CMYK pixels.** `PixelConversionOptions.CmykConversion` (a `CmykPixelConversionOptions`) lets `CloneAs` and
the typed loads convert between `Cmyk32`/`Cmyk64` pixels and the other formats; without it such a conversion throws an
`UnsupportedImageFeatureException` (feature `CMYK color conversion`) before anything is allocated.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvertToCmyk;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveForPrint(Image image, IccProfile pressProfile, string path)
{
    // The press profile (a CMYK output profile) describes the inks and labels them; the colors of the image are
    // those of its own profile, or sRGB when it has none. CMYK has no alpha: flatten transparent pixels on white
    var conversion = new PixelConversionOptions
    {
        BackgroundColor = new Rgba64(65535, 65535, 65535),
        CmykConversion = new CmykPixelConversionOptions
        {
            CmykProfile = pressProfile,
            Transform = new IccColorTransformOptions { Intent = IccRenderingIntent.Perceptual },
        },
    };

    using var inks = image.CloneAs<Cmyk32>(conversion);
    inks.Save(path, new JpegEncoder { Quality = 90 });
}
```
<!-- endref -->

- From CMYK: the source is the CMYK profile of the image, else `CmykProfile` (default `null`); the destination is
  `RgbProfile` (default `IccProfile.Srgb`), which labels the converted pixels. Without any CMYK profile, the device CMYK
  formulas of `Cmyk` (CSS Color 5 `device-cmyk()`) convert the inks, and the pixels have no profile. Gray destinations
  get the luma of the colors, and need `DiscardIncompatibleColorProfile` when the colors are labeled with an RGB profile.
- To CMYK: the source is the RGB profile of the image, else `RgbProfile`; the destination is `CmykProfile`, which
  labels the inks, and must have the tables from the connection space (`B2A0`...): `IccProfile.Cgats001CompatibleCmyk`
  cannot be one. Without `CmykProfile`, the device formulas give the inks (the black is what the three colors share),
  without profile. The layout conversion to RGB comes first: transparent pixels need `BackgroundColor`, floating-point
  pixels follow their rules, gray pixels are their gray level in the three colors, and a gray profile is incompatible.
- The ICC pipeline converts 8-bit samples when both formats have 8 bits, 16-bit samples otherwise (8-bit inks or colors
  are widened exactly first, and 16-bit inks rounded to 8 bits after). The device formulas are evaluated in double
  precision on the exact fractions of the samples and rounded once to the destination.
- `Transform` is the rendering intent and the black point compensation.

`IccColorTransformOptions` selects how colors that differ between the two media are rendered:

- `Intent` is the rendering intent. `RelativeColorimetric` (the default) reproduces in-gamut colors relative to the
  white of each medium; `Perceptual` and `Saturation` use the tables the profile creator made for these purposes;
  `AbsoluteColorimetric` uses the colorimetric conversion and then rescales the colors by the media white points of the
  two profiles (`wtpt`; the illuminant for a display profile and for a profile without the tag), so that the white of
  the source medium is reproduced instead of becoming the white of the destination. Matrix-based profiles give the
  same result for the first three intents.
- `GamutMapping` (default `Clip`) says what happens to the colors the destination cannot reproduce. `Clip` clips each
  channel of the destination, which can change the hue and the lightness of a saturated color. `ReduceChroma` reduces
  the chroma of such a color toward the neutral axis, at constant lightness and hue in Oklab, with the algorithm of
  CSS Color Module Level 4 (section 13.2): a binary search on the chroma that stops once the clipped color is within a
  just noticeable difference (0.02 in Oklab) of the reduced one. In-gamut colors are unchanged, and so are the results
  of every conversion that does not ask for it. It applies right before each conversion to the device values of a
  destination: a matrix-based destination whatever the intent (its gamut is the range of its tone curves), and a
  table-based destination with the colorimetric intents (a color is in its gamut when its round trip through the
  colorimetric tables moves it by less than the just noticeable difference; the destination needs a table to the
  connection space). The perceptual and saturation tables map the gamut as their author chose, and a grayscale
  destination has no chroma: they are used as they are. It uses `Math.Cbrt`.
- `BlackPointCompensation` (enabled by default) maps the darkest color of the source to the darkest color of the
  destination by scaling the colors toward white, so that shadow detail is neither clipped nor lifted. It follows the
  algorithm published by Adobe ("Adobe Systems' Implementation of Black Point Compensation", standardized as
  ISO 18619): the black of the source is the color of its device black (for a CMYK output profile, of the inks its
  perceptual table gives for black); the black of a table-based destination is read from the round trip of a
  lightness ramp through the profile. It changes nothing when both blacks are black, as between two display
  profiles, and never applies to the absolute colorimetric intent. The perceptual and saturation tables of a version 4
  profile give black the lightness of the perceptual reference medium (L* = 3.1373), where version 2 tables and
  matrix-based profiles usually give it 0: the compensation maps one to the other, and without it nothing does (black
  becomes a dark gray from a version 4 table to a version 2 or matrix-based profile, and the darkest grays become black
  the other way). The ICC recommends against connecting version 2 and version 4 perceptual tables. LittleCMS
  compensates a version 4 destination for these intents even when asked not to; the library does what the option says.

**Sequences of profiles.** `IccColorTransform.Create(IReadOnlyList<IccProfile>, ...)` converts through several
profiles, in the order the colors go through them, as other color management systems do. Device values that enter a
device profile go to the profile connection space, and colors of the connection space that enter a device profile
become its device values: to go through the device values of a profile in the middle, the profile appears twice. A
device link profile (class `link`) converts the device values of its input color space to those of its output color
space with its `A2B0` table, whatever the intent; an abstract profile (class `abst`) converts colors of the connection
space with its `A2B0` table (CIEXYZ or CIELAB on each side). Where the colors cross the connection space, the
abstract profiles come after the black point compensation of the two device profiles around them (or between the two
rescalings of the absolute colorimetric intent, so they convert ICC-absolute colors), then the gamut mapping of the
destination. A sequence of two device profiles is the conversion between them. A sequence that does not connect (an
abstract profile entered with device values, a device link profile entered from the connection space or with device
values of another color space, a sequence that ends in the connection space) is an `UnsupportedImageFeatureException`.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ColorExamples.cs;region=Imaging_SoftProof;format=md-fenced-code-block;dedent=true -->
```csharp
public static ushort[] SoftProof(IccProfile display, IccProfile printer, ReadOnlySpan<ushort> rgb)
{
    // The printer profile appears twice: the colors enter it from the profile connection space to become inks, then
    // leave it as the colors of these inks. The colors the printer cannot reproduce lose chroma at constant
    // lightness and hue, instead of being clipped channel by channel.
    var proof = IccColorTransform.Create([display, printer, printer, display], new IccColorTransformOptions
    {
        Intent = IccRenderingIntent.RelativeColorimetric,
        GamutMapping = GamutMapping.ReduceChroma,
    });

    // A transform is immutable and thread-safe: create it once and reuse it
    var preview = new ushort[rgb.Length];
    proof.Convert(rgb, preview);
    return preview;
}
```
<!-- endref -->

**Named colors.** A named color profile (class `nmcl`) is a swatch book: a list of named colors with their colorimetry
and, optionally, the device values that reproduce them. `IccNamedColorCollection.Create(profile)` reads them, in the
order of the profile, and finds them by name (ordinal comparison; a repeated name refers to its first color).
`IccNamedColorTransform` converts them, from their media-relative colorimetry in the profile connection space, through
a sequence of profiles that starts with the named color profile (abstract profiles, then a destination, as for
`IccColorTransform`); black point compensation does not apply to them, as in LittleCMS, and the ICC-absolute intent
rescales them from the media white of the named color profile. Version 2 and 4 profiles store them in a
`namedColor2Tag` (ICC.1:2022 section 10.17): a 7-bit ASCII name made of a prefix, a root name and a suffix
(`"PMS "`, `"185"`, `" C"` give `"PMS 185 C"`), CIELAB in the legacy 16-bit encoding of `lut16Type` or CIEXYZ as
u1Fixed15 numbers, and 16-bit device values. Version 5 profiles store them in a `namedColorTag` (ICC.2:2023 section
9.2.104) with UTF-8 names and values for several tints: the collection holds the color at full tint (the vector whose
tint is 1, or the last one without tint values), with floating-point PCS values; integer PCS values, colors without a
full tint, spectral data and the BRDF and normal map members are not read. A named color profile is never a source or
a destination of `IccColorTransform` or `ConvertColorProfile`: it converts names, not samples.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ColorExamples.cs;region=Imaging_NamedColors;format=md-fenced-code-block;dedent=true -->
```csharp
public static (byte[] Rgb, IReadOnlyList<double> Inks) SpotColor(string swatchBookPath, string name)
{
    var swatchBook = new IccProfile(new MetadataBlob(File.ReadAllBytes(swatchBookPath)));
    var colors = IccNamedColorCollection.Create(swatchBook);
    if (!colors.TryGetValue(name, out var color))
        throw new ArgumentException($"The swatch book has no color named '{name}'.", nameof(name));

    // The colorimetry of the color, converted to the device values of the display (relative colorimetric intent)
    var transform = IccNamedColorTransform.Create(swatchBook, IccProfile.Srgb);
    var rgb = new byte[transform.DestinationChannelCount];
    transform.Convert(color, rgb);

    // On the press the profile was made for, its device values (here CMYK inks) reproduce the color exactly
    return (rgb, color.DeviceValues);
}
```
<!-- endref -->

**iccMAX profiles.** Version 5 profiles (ICC.2:2023) convert like version 2 and 4 profiles when their connection space
is CIEXYZ or CIELAB under the standard D50 observer and illuminant: input, display, output, color space, device link
and abstract profiles of gray, RGB and CMYK data. Their `AToBx` and `BToAx` tags may be `lutAToBType` and `lutBToAType`
or `multiProcessElementsType` (clause 11), whose connection space is not encoded (CIEXYZ with Y = 1 for the white,
CIELAB in L\*a\*b\* units). The processing elements are the curve sets (segmented curves with the eight formula types
and sampled segments, single sampled curves, sampled calculator curves), matrices, color lookup tables of float32Number
entries (multilinear interpolation, or tetrahedral when the interpolation hint asks for it), tint arrays, `bACS` and
`eACS` (passed through), and calculators: every operation of Table 102 and of sections 11.2.1.2 to 11.2.1.11 but the
color appearance ones (`tJab`, `fJab`), evaluated in single precision as their float32Number operands, with
sub-elements nested up to 16 levels. The function of a calculator is checked when the profile is read (known
operations, existing channels, no stack underflow, streams of a condition that leave the same number of values), and a
stream that may not run (an `if` without `else`, a `sel` without `dflt`) must leave the stack as it found it. Two
values that are not numbers are equal for `eq`, so that a value can be compared with `NaN ` (section 11.2.1.1), as in
iccDEV; `solv` solves square systems only, and `env` knows the variables `true` and `ndef` only. The tags of the
ICC-absolute colorimetric intent (`A2B3`, `B2A3`) are used as section 8.14.2 orders them: each colorimetric intent
falls back on the tag of the other (rescaled by the media white point), then on the perceptual tag; the perceptual and
saturation intents fall back on the perceptual, then the colorimetric tags. A spectral connection space, custom
profile connection conditions (`c2sp`, `s2cp`), the color encoding space and multiplex profile classes, and the
emission, reflectance, observer, sparse matrix, extended lookup table, tone map and color appearance elements are
`UnsupportedImageFeatureException`; the BRDF, directional and spectral tags of a profile are not read. The `DToBx` and
`BToDx` tags are ignored, in version 4 profiles too (ICC.1:2022 section 8.10.2 lets a CMM do so).

A malformed profile is an `InvalidImageContentException`; a valid profile of another kind (a named color profile, other
data color spaces, a device link or abstract profile outside a sequence, the iccMAX features above), or one that cannot
be a destination (no table from the connection space, a constant tone curve, colorants that do not span a color
space), is an `UnsupportedImageFeatureException`. Table sizes are validated against the profile before anything is read. Color lookup tables are read in place from the
profile; a transform only copies the one-dimensional curves, so its memory is bounded by a small multiple of the
profile size, and converting samples allocates nothing. The first curve of an 8-bit conversion is read from a
256-entry table per channel, with results identical to the evaluation of the curve.

The conversion is evaluated in double precision, one color at a time, from the formulas of the ICC specification:
results are the same on every platform up to the last bit of `Math.Pow` and `Math.Cbrt`, and integer samples are
rounded to nearest with ties upward. A destination tone curve is inverted exactly (the smallest input reaching the
value), so a round trip through a matrix-based profile and back changes a 16-bit sample only where the curve itself is
not invertible. The ICC specification does not define how tables are interpolated between grid points; the library
uses simplex interpolation along the main diagonal of the grid cell (tetrahedral interpolation) when the inputs are
RGB, gray or CIEXYZ, whose neutral axis is that diagonal, and multilinear interpolation when they are CIELAB or CMYK,
where it is not. Color management systems differ here: between the grid points of a coarse CMYK table they can
disagree by several levels, and they may also estimate black points differently.

### Color values

Single colors have value types of their own, immutable `readonly struct`s of `double` components, in the namespace
`Meziantou.Framework.Imaging`: `CieXyz`, `CieLab` and its cylindrical form `CieLch`, `CieLuv`, `Oklab` and `Oklch`, and
the cylindrical forms of RGB values `Hsl`, `Hsv` and `Hwb`, and the device `Cmyk`. They convert from and to `Rgba32` and
`Rgba64`, measure how different two colors look (`ColorDifference`), mix colors (`Oklab.Lerp`, `Oklch.Lerp`), and read
and write the functional notations of CSS Color 4.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ColorValues;format=md-fenced-code-block;dedent=true -->
```csharp
public static (string Lab, double Difference, Rgba32[] Palette, Rgba32 Tint, Rgba32 InDisplayP3) DescribeColors()
{
    // Colors of CSS, as sRGB colors: hexadecimal, rgb(), hsl(), hwb(), lab(), lch(), oklab() and oklch()
    var brand = Rgba32.ParseCss("oklch(62% 0.2 29)");
    var accent = Rgba32.ParseCss("#2A9D8F");

    // CIELAB, relative to D50 as in CSS, and its CSS notation
    var lab = CieLab.FromRgb(brand);
    var labText = lab.ToCssString();

    // How different two colors look: about 1 is a just noticeable difference
    var difference = ColorDifference.DeltaE2000(lab, CieLab.FromRgb(accent));

    // Five colors evenly spaced in Oklch, from one color to the other along the shorter arc of hues
    var from = Oklch.FromRgb(brand);
    var to = Oklch.FromRgb(accent);
    var palette = new Rgba32[5];
    for (var i = 0; i < palette.Length; i++)
    {
        palette[i] = Oklch.Lerp(from, to, i / 4.0).ToRgba32();
    }

    // A lighter tint of the same hue and saturation
    var hsl = Hsl.FromRgb(brand);
    var tint = new Hsl(hsl.H, hsl.S, Math.Min(1, hsl.L + 0.2)).ToRgba32();

    // The same color in the samples of a Display P3 image, which its CICP description gives
    var displayP3 = RgbColorSpace.FromCicp(new CicpColorDescription(12, 13, 0, fullRange: true));
    var inDisplayP3 = lab.ToRgba32(displayP3);
    return (labText, difference, palette, tint, inDisplayP3);
}
```
<!-- endref -->

- **RGB values have a color space.** `FromRgb` and `ToRgba32`/`ToRgba64` take an `RgbColorSpace`: `RgbColorSpace.Srgb`
  (the default), `RgbColorSpace.FromIccProfile(profile)` for an RGB ICC profile (the relative colorimetric intent), or
  `RgbColorSpace.FromCicp(description)` for a CICP color description (PQ and HLG are rejected: their light needs tone
  mapping). Create a space once and reuse it. Alpha is not a color coordinate: it is ignored by `FromRgb`, and the
  colors `ToRgba32`/`ToRgba64` give are opaque. A color outside the gamut of the space is clipped component by
  component (CSS gamut-maps instead). `Hsl`, `Hsv`, `Hwb` and `Cmyk` describe the stored RGB values as they are, of
  whatever color space: they take no space.
- **The white is D50.** `CieXyz` is relative to `CieXyz.D50` in every conversion, as the `lab()` colors of CSS and the
  connection space of ICC profiles are; `CieLab.FromXyz` and `CieLuv.FromXyz` take another white, and `CieXyz.Adapt`
  moves a color from a white to another with the linear Bradford transform. `CieXyz.D50` and `CieXyz.D65` are those of
  CSS Color 4, from the four-figure chromaticities of CIE.
- **The numbers are those of CSS Color 4.** sRGB uses the rational matrix and the transfer function of the CSS sample
  code, the adaptation between D65 and D50 its 64-bit Bradford matrices, and Oklab its matrices recomputed for that D65
  (they differ from the first ones Björn Ottosson published by up to 1.3e-4). The tests compare every conversion with
  the sample code of CSS Color 4 and with colour-science, to 1e-9. An ICC profile converts with its s15Fixed16 numbers,
  so `RgbColorSpace.FromIccProfile(IccProfile.Srgb)` differs from `RgbColorSpace.Srgb` by about 1e-5 in CIEXYZ: the
  connection space of ICC (D50 rounded to 0.9642, 1, 0.8249) is adapted to `CieXyz.D50` with the Bradford transform.
- **Color differences.** `ColorDifference.DeltaE76` is the distance in CIELAB, `DeltaE94` the CIE 1994 formula (graphic
  arts or textiles weights; not symmetric, the reference color weights it), `DeltaE2000` CIEDE2000 with optional
  parametric factors (it passes the test data of Sharma, Wu and Dalal), and `DeltaEOK` the distance in Oklab of CSS.
- **Hues** are in degrees. Conversions give them in [0, 360); a gray has no hue, which is then the angle of its tiny
  components, or 0. `Oklch.Lerp` mixes the hues along the arc a `HueInterpolation` selects (`Shorter` by default, as
  CSS), and takes the hue of the other color when one is gray (a chroma of at most 0.000004).
- **CSS notations.** `Parse` and `TryParse` of `CieLab` (`lab()`), `CieLch` (`lch()`), `Oklab` (`oklab()`), `Oklch`
  (`oklch()`), `Hsl` (`hsl()`, `hsla()`) and `Hwb` (`hwb()`) read the modern syntax (white space between the
  components, `/ alpha`, `none`) and, for `hsl()`, the legacy syntax with commas; the alpha is returned apart.
  Percentages, angles (`deg`, `grad`, `rad`, `turn`) and the clamping of CSS are applied as the specification resolves
  them at parse time, and hues are brought to [0, 360). `ToCssString` writes the modern syntax with the shortest numbers
  that read back the same values. `Rgba32.ParseCss` reads any of them, `rgb()`/`rgba()` and the hexadecimal notation
  too, and converts the color to sRGB. Named colors, `calc()`, relative colors and `color()` are not supported.
- The operations of the value types allocate nothing, except the formatting, which returns a string.

### Auxiliary images and HDR gain maps

Phone photos store more than one image: the thumbnails, depth maps, segmentation mattes and gain maps of HEIC and AVIF
files, the gain map that follows the primary image of an Ultra HDR JPEG file, and the previews, depth maps and
semantic masks of a DNG file (each decoded as a TIFF page). OpenEXR files store a preview image and, when they are
tiled with mipmap or ripmap levels, the lower resolution levels of their image. `Image.Load` and `Image.Identify`
never read them: decoding a photo gives the same image as for a file without them. `AuxiliaryImageCollection.Load`
lists them, from the structure of the file, and decodes each one on request.

- **Listing.** The input is read into memory (up to `MaxEncodedBytes`); only the structure is parsed. An
  `AuxiliaryImage` has a `Kind` (`Thumbnail`, `Depth`, `GainMap`, `Matte`, `ResolutionLevel`, `Other`), the `Level` of a
  resolution level of an OpenEXR file (the indexes `OpenExrDecodingOptions.LevelX` and `LevelY` take), the `AuxiliaryType` of a HEIF
  auxiliary image (the URN of its `auxC` property), its `Size` (for a HEIF item, after its clean aperture and before
  its orientation) and, for a gain map, its `GainMapMetadata`. `Decode` decodes one image with the decoder of the file
  (a depth map, a matte or a gain map is usually grayscale, its samples the coded values). The alpha plane is not
  listed: it is the transparency of the primary image. Another format, or a file without such images, gives an empty
  collection.
- **HEIC and AVIF.** Thumbnails are the items with a `thmb` reference to the primary item; auxiliary images the items
  with an `auxl` reference, classified by their type (`urn:mpeg:hevc:2015:auxid:2` and the MPEG-B depth type are depth
  maps, Apple's `urn:com:apple:photo:2020:aux:hdrgainmap` is a gain map, the other Apple types that name a matte are
  mattes). A gain map is the second input image of a tone map derived item (`tmap`) whose first input is the primary
  item; the item holds the ISO 21496-1 metadata, and its `colr` property the color space of the alternate rendition.
- **JPEG.** The images of the Multi-Picture Format index (an APP2 `MPF` segment) that follow the primary image. An
  image is a gain map when it carries the ISO 21496-1 metadata (an APP2 segment, preferred when both are present, as
  Ultra HDR 1.1 says) or the `hdrgm` XMP properties of Ultra HDR 1.0; a large thumbnail of the index is a thumbnail.
- **Gain map parameters.** `GainMapMetadata` holds the headrooms of the base and alternate renditions and, per channel
  (one, or red, green and blue), the minimum and maximum gains, the gamma and the two offsets, in stops where ISO 21496-1
  uses log2 values. The fractions of ISO 21496-1 and the decimal numbers of XMP become `double` values; a description
  with a high dynamic range base rendition (`BaseRenditionIsHDR`) is expressed with the two renditions swapped. The gain is
  the one of the rendition of the larger headroom over the other one, whichever of them is the base image. Apple's
  own gain maps carry their parameters in maker notes, which are not read: they are listed without parameters unless a
  tone map item gives them (the files of recent Apple devices have both).
- **Rendition.** `AuxiliaryImageCollection.DecodeHdr(hdrHeadroom)`, or `GainMapMetadata.Apply` on decoded images,
  computes the image a display of a given headroom (in stops: log2 of its peak light over the white of SDR) shows:
  `(base + baseOffset) * 2^(gain * weight) - alternateOffset` per channel, in linear light, where the weight goes from 0
  at the headroom of the base rendition to 1 at the headroom of the alternate one, and is negated when the base rendition
  has the larger headroom (the base image is then divided by the gain). The base image is converted to linear
  light with its color description (an RGB ICC profile with the primaries of sRGB, Display P3, DCI-P3 or BT.2020, a CICP
  description with a standard dynamic range transfer, or sRGB); the gain map is sampled bilinearly at the centers of the
  pixels when it is smaller (Ultra HDR leaves the filter to the reader). The result is an `Image<RgbaFloat>` where 1 is
  the white of SDR, nothing clipped, in the primaries of the base image (or of the alternate rendition when the gain
  map applies in its color space, which is the CICP description or the ICC profile of the `tmap` item, or the ICC profile
  of the gain map image of a JPEG file), labeled like an OpenEXR image: `TransferFunction.Linear` for the sRGB primaries, a
  linear CICP description otherwise. High dynamic range base images (PQ, HLG) are not supported. The rows are computed by
  up to `MaxDegreeOfParallelism` workers, with the same result.
- **Optional data.** The description of an image is optional: an image whose description cannot be read is not
  listed (an index that points outside the file, a HEIF item without size), a newer version of the ISO 21496-1 metadata
  is ignored, and malformed parameters leave `GainMapMetadata` null and make `DecodeHdr` throw the
  `InvalidImageContentException`. The primary image decodes in every case.
- **Writing.** `JpegEncoder.GainMap` and `AvifEncoder.GainMap` take a `GainMap`: an image whose samples are the coded
  values of the gain map (as `AuxiliaryImage.Decode` returns them; its color description is the one of the alternate
  rendition) and its `GainMapMetadata`. The gain map image is encoded first, with the settings of the encoder and full
  chroma resolution (4:4:4, since the gain amplifies its errors), then the primary image; both are kept in memory until
  the file is written, so nothing is written when either fails. The parameters are written as fractions of ISO 21496-1
  (the closest fraction of 32-bit numbers; the fractions that were read are written back exactly). A JPEG file is an
  Ultra HDR file (ISO 21496-1 and Ultra HDR 1.0 descriptions, `MPF` index, as libultrahdr 1.4 writes it plus the XMP
  of Ultra HDR 1.0), whose XMP cannot express a gain map in the color space of the alternate rendition (only the
  ISO 21496-1 metadata does). An AVIF file has a tone map derived item, as libavif 1.3 writes it; its gain map gets the
  orientation and the clean aperture of the image, whose stored pixels it covers. Still images only.

The rendition of a gain map was compared with libultrahdr 1.4.0 (`ultrahdr_app`, Ultra HDR JPEG files) and with the
formula evaluated on the planes libavif 1.3.0 decodes (AVIF files written by `avifgainmaputil combine`), and the depth
images with libheif (`heif-dec --with-aux`). The files that the encoders write are read by `ultrahdr_app -m 1` and
`avifgainmaputil printmetadata` (with the fractions of the original files), and the rendition of a fixture written again
matches the reference of the original file.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ColorExamples.cs;region=Imaging_HdrGainMap;format=md-fenced-code-block;dedent=true -->
```csharp
public static IReadOnlyList<AuxiliaryImageKind> SaveHdrRendition(string photoPath, string exrPath)
{
    // Image.Load reads the main image only. The other images of the file are listed here, from its structure, and
    // each one is decoded on request: the gain map of an Ultra HDR JPEG, the thumbnails, depth maps, mattes and
    // gain maps of a HEIC or AVIF photo
    var images = AuxiliaryImageCollection.Load(photoPath);
    var kinds = images.Select(image => image.Kind).ToList();

    // The gain map turns the standard dynamic range photo into its high dynamic range version. The headroom of the
    // display, in stops (log2 of its peak light over the white of SDR), selects how much of the gain applies: the
    // headroom of the alternate rendition gives all of it. The result is linear light, 1 being the white of SDR
    if (images.GainMapImage?.GainMapMetadata is { } metadata)
    {
        using var hdr = images.DecodeHdr(metadata.AlternateHdrHeadroom);

        // OpenEXR stores the floating-point samples, and the primaries as its chromaticities
        hdr.Save(exrPath, new OpenExrEncoder());
    }

    return kinds;
}
```
<!-- endref -->

### Loading, identification and limits

Detection is content-based (never by extension); `Image.DetectFormat` needs at most
`Image.FormatDetectionPrefixLength` (18) bytes, because TGA has no signature and is recognized from a strictly plausible
18-byte header, consulted last (an AVIF or HEIC file whose file type box has a 64-bit size and a generic brand, which no
known writer makes, is `Unknown` until the whole box is given; `Load` reads it). `Load` exists in synchronous and asynchronous, path, stream and span, typed and untyped
forms, with identical results and error categories. `Identify` returns an `ImageInfo` without decoding pixels: `Header`
mode reads up to the first pixel data, `FullScan` walks the whole structure (chunks, blocks, markers, CRCs, rows). Unknown
values stay `null` and are never guessed (a GIF header never yields a frame count).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Identify;format=md-fenced-code-block;dedent=true -->
```csharp
public static string Describe(Stream stream)
{
    var info = Image.Identify(stream, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
    var frames = info.FrameCount?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
    return $"{info.Format} {info.Size} {info.PixelFormat}, frames: {frames}, orientation: {info.Metadata.Orientation}";
}
```
<!-- endref -->

**Reduced resolution.** `ImageDecodeOptions.ScaleDenominator` (a power of two) decodes an image at
`ceil(width / n)` by `ceil(height / n)` pixels from fewer samples, and `TargetSize` lets the decoder pick the largest such
`n` whose size is still at least the target in both dimensions (stored dimensions, before the orientation). JPEG frames of
blocks are decoded at 1/2, 1/4 and 1/8 ([JPEG](#jpeg)), and JPEG 2000 codestreams at every power of two up to
their decomposition levels ([JPEG 2000](#jpeg-2000)). A still lossy JPEG XL image is decoded at 1/8 from the LF image
of its frame ([JPEG XL](#jpeg-xl)). An interlaced PNG image is decoded at 1/2, 1/4 and 1/8 from its first Adam7 passes,
which hold the pixel at the top left of each block; the passes after them are not decompressed nor validated
([PNG and APNG](#png-and-apng)). A TIFF file is decoded from the reduced-resolution image of its first
page at that scale, when it stores one (a pyramid, [TIFF and BigTIFF](#tiff-and-bigtiff)). Every other format, and a lossless JPEG frame, is decoded at full
size for `TargetSize`, and rejects a `ScaleDenominator` above 1 with `UnsupportedImageFeatureException`, before
decoding. The two options cannot be set together. `ImageReaderOptions` has the same options.

**Regions.** `ImageDecodeOptions.Region` decodes an area of the stored image at full resolution (before the
orientation): the image holds the part of the area that is in the image, with the pixels of a full decode there. JPEG
transforms only the blocks the area reads and does not decode a sequential frame below it ([JPEG](#jpeg)), JPEG 2000
skips the tiles and the code-blocks that do not reach it ([JPEG 2000](#jpeg-2000)), TIFF reads and decompresses only the
strips or the tiles it meets ([TIFF and BigTIFF](#tiff-and-bigtiff), also for a page of an `ImageCollection`), and AVIF and
HEIC decode only the tiles of a grid it needs, and an image that is not a grid down to the rows it needs ([AVIF](#avif),
[HEIC](#heic)). The blocks, the rows and the tiles that are not
decoded are not validated. Every other format, and an area that does not meet the image, is rejected with
`UnsupportedImageFeatureException` before decoding. `ImageReaderOptions` has no region.

**Limits versus prefix selection.** `ImageResourceLimits` (canvas width/height, pixels per frame, frames, total pixels,
encoded bytes, metadata bytes, live allocations, and for fonts the bytes of a font and the complexity of a glyph) are
safety bounds: exceeding one throws `ImageResourceLimitException`
(`Kind`, `Limit`, `Requested`) and is never turned into a successful truncation. `FrameLimit` (decode and reader options)
is deliberate prefix selection: decoding stops after that many displayed frames and the rest of the input is neither
examined nor validated. Limits are inclusive and enforced before allocating or consuming. The work that an input asks to
repeat (scans, transforms, layers) is also bounded, in proportion to its pixels and bytes: an input over that bound,
which no setting changes, throws `ImageResourceLimitException` with the kind `Unknown`.

AVIF and HEIC are detected from the brands of their file type box and read forward only: the data of the image are captured as they go
by, so a file whose media data precede its index is buffered up to that index, bounded by `MaxEncodedBytes` and the live
allocation limit.

For forward-only parsing, `MaxEncodedBytes` bounds the prefix examined; the input length is enough for that limit.
When parsing stops early (`Identify` in header mode or `FrameLimit`), the remaining bytes need not fit the limit.
A stream only reports its end by returning no byte, so when the format needs the end of the input (the
TGA trailer, the last sample of a plain Netpbm raster, a GIF without trailer in lenient decoding, a TIFF, an icon or an animated cursor buffered whole, an input shorter than the detection
prefix) and every byte the limit allows was read, one more byte is read and discarded to tell an input that ends there from
a longer one. It is the only byte ever read past the limit, and it is never decoded.

TIFF, ICO, CUR, ANI, DNG, JPEG XR and KTX 2.0 are random-access containers: on a seekable source, only the bytes their structure points at are read
(the stream position afterward is unspecified). Synchronous path and seekable-stream loads charge the cumulative bytes
read to `MaxEncodedBytes`, including repeated reads of the same range: they may succeed with a limit below the input
length, or need more than that length when ranges are read repeatedly. Span, non-seekable and asynchronous loads instead
parse the whole input in memory and charge its length once, so the input length is exactly enough for this limit.

### Streaming readers and writers

Readers and writers process long animations frame by frame with memory bounded by about one frame
of decoder or encoder state, plus the images the caller keeps.

**Streams.** Every stream API starts at the stream's current position and consumes what it reads (no rewinding).
Non-seekable streams are supported for input (bounded prefix replay) and output (no seeking, except for compressed TIFF
and OpenEXR files, DNG files, animated cursors and the image sequences of AVIF and HEIC, which patch a field at the start of
the file and reject such a stream; WebP animations are kept in memory and written at completion). Caller streams are left open: eager APIs never close them, and
readers/writers close them only with `LeaveOpen = false` (for a reader, ownership then transfers even when opening fails).
Path overloads own and close their files. Asynchronous methods use asynchronous I/O and accept a `CancellationToken`;
argument errors are thrown synchronously. The synchronous loads of in-memory data (`Image.Load(data, options,
cancellationToken)`) accept one too: it is checked between the rows, strips, tiles or frames of the decoder.

**Readers** (`Image.OpenReader<TPixel>`):

- `Info` is a header snapshot: format, canvas, frame count when the header declares it (`null` for GIF), animation
  settings and the metadata before the first frame. With `ScaleDenominator` or `TargetSize`, the canvas is the reduced
  size of the frames.
- `ReadPosterFrame` returns the APNG poster (or `null`); it is allowed once, before the first displayed frame. A poster that
  is not read is still validated and counted against `MaxFrames`.
- `ReadFrame` returns an owned single-frame still image (with its duration and image metadata; animation-wide settings are
  in `Info`), or `null` at the clean end of the animation or when `FrameLimit` is reached.
- `ReadFrameInto(destination)` overwrites a caller-owned image instead of allocating one. The destination must have the
  canvas size, exactly one frame, no poster and no animation settings; its duration, hotspot and metadata are refreshed. It returns
  `false` at the clean end (destination unchanged); after a failure the destination may be partially updated but stays
  valid, and it stays charged to its own owner.
- `ReadFrameRefinementInto(destination)` writes the next rendering of the current frame to a caller-owned image and tells
  what it is (`FrameRefinement`: `IsFinal`, `Downsampling`, `CompletedPasses`). A format that stores a frame at increasing
  levels of detail gives intermediate renderings before the frame itself, each a full image at the size of the frame: a
  progressive [JPEG XL](#jpeg-xl) frame, a progressive [JPEG](#jpeg) frame (after each scan, once every component has its
  DC coefficients) and an interlaced [PNG](#png-and-apng) image (the Adam7 passes completed so far, every other pixel
  taking the value of the pixel of its block in them). Any other input gives the frame at once, with `IsFinal` set. After
  a final rendering, the next read starts the next frame; `ReadFrame` and `ReadFrameInto` can be called at any time and
  read the frame itself, and the destination may change between two reads. The number of intermediate renderings and
  their pixels are not part of the contract; the renderings of passes and scans count toward `MaxTotalPixels`.
- An input that ends before the frame is complete is malformed. With `ReadFrameRefinementInto`, the read that reaches its
  end first returns a rendering of what was decoded when the format allows it, as a browser shows a partial download, and
  the next read throws `InvalidImageContentException`: the rows decoded so far of a GIF image (over what the previous
  frames left), of a PNG image that is not interlaced, of a JPEG frame coded in one scan and of a still lossy WebP image
  (the other rows are zero), the passes of an interlaced PNG image, and the coefficients of a progressive JPEG frame
  decoded so far. A PNG file that ends after its image data, in or before the chunks that follow it, gives the whole
  image the same way, not marked as final. The other reads throw at once.
- `null`/`false` always means a clean end. Malformed data, limits, I/O errors and cancellation throw and fault the reader
  (later calls throw `InvalidOperationException`); argument errors leave it usable.
- TIFF, ICO and CUR are rejected explicitly: their entries are pages or representations, not a frame sequence (use
  `ImageCollection`). ANI is rejected too: its steps show stored frames in an order that is only known once the whole
  file is read (use `Image.Load`).

**Writers** (`Image.CreateWriter<TPixel>`): an optional `WritePosterFrame` (animated PNG only, before the first frame),
then `WriteFrame` for each frame, then **`Complete`, which is mandatory**: disposing a writer without a successful
`Complete` aborts the output, it is never finalized implicitly. `Complete` is idempotent. The options (canvas, encoder,
metadata, animation settings) are snapshotted when the writer is created, and the metadata policy is applied before any
output.

| Output | `ExpectedFrameCount` |
| --- | --- |
| PNG (static) | Required, 1 |
| APNG | Required (the count precedes the image data and seeking is never used). With `PngPixelLayout.Indexed`, the palette also precedes the image data: it holds the colors of the first image written (the poster, or the first frame), and every later frame must use them. With `PngEncoder.Effort` 9, the layout comes from the first image written in the same way, and each frame is written when the next one (or the completion) is given |
| GIF | Optional: unknown counts are supported with fixed memory (local palettes, no global prepass) |
| WebP | Optional; an animation (any count other than 1) patches its size at completion: a non-seekable destination receives the whole file, kept in memory, at completion |
| JPEG XL | Optional; any count, without seeking (a frame is written when the next one, or the completion, tells whether it is the last) |
| ANI | Optional; any count, with a seekable destination (the counts and sizes are patched at completion) |
| AVIF, HEIC | Required; an image sequence (any count other than 1) needs a seekable destination (its index is written at completion, in the room that the count reserves) |
| JPEG, JPEG 2000, JPEG XR, QOI, BMP, TGA, Netpbm, TIFF, ICO/CUR | Optional; exactly one frame |

`Complete` checks that at least one frame was written and that the count matches. Errors detected before any work
(state, order, frame size or pixel type, a frame duration the format cannot store) leave the writer usable; a failure once
encoding started faults it.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_StreamingTransform;format=md-fenced-code-block;dedent=true -->
```csharp
public static async Task StreamingResizeAsync(Stream input, Stream output, CancellationToken cancellationToken)
{
    await using var reader = await Image.OpenReaderAsync<Rgba32>(input, cancellationToken: cancellationToken);
    var info = reader.Info;
    var size = new Size(info.Width / 2, info.Height / 2);

    await using var writer = Image.CreateWriter<Rgba32>(output, new ImageWriterOptions(size)
    {
        Encoder = new GifEncoder(),
        Animation = info.Animation, // e.g. preserve the number of plays
        Metadata = info.Metadata,
    });

    while (await reader.ReadFrameAsync(cancellationToken) is { } frame)
    {
        using (frame)
        {
            frame.Resize(new ResizeOptions(size) { Mode = ResizeMode.Stretch }, cancellationToken);
            await writer.WriteFrameAsync(frame.Frames[0], cancellationToken);
        }
    }

    await writer.CompleteAsync(cancellationToken); // mandatory: disposing without Complete aborts the output
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ReadFrameInto;format=md-fenced-code-block;dedent=true -->
```csharp
public static void StreamingWithReusedBuffer(string inputPath, string outputPath)
{
    using var reader = Image.OpenReader<Rgba32>(inputPath);
    var info = reader.Info;
    var frameCount = info.FrameCount ?? throw new InvalidOperationException("PNG output requires a known frame count.");

    using var writer = Image.CreateWriter<Rgba32>(outputPath, new ImageWriterOptions(info.Size)
    {
        Encoder = new PngEncoder { AnimationMode = PngAnimationMode.Animated },
        ExpectedFrameCount = frameCount,
        Animation = info.Animation,
    });

    if (reader.ReadPosterFrame() is { } poster)
    {
        using (poster)
        {
            writer.WritePosterFrame(poster.Frames[0]);
        }
    }

    using var buffer = new Image<Rgba32>(info.Width, info.Height);
    while (reader.ReadFrameInto(buffer))
    {
        buffer.Grayscale();
        writer.WriteFrame(buffer.Frames[0]);
    }

    writer.Complete(); // publishes outputPath atomically
}
```
<!-- endref -->

### Saving files

`Save(stream, encoder)` requires an encoder. `Save(path)` infers it from the extension: `.png`
(APNG when the image is animated), `.apng` (always APNG), `.gif`, `.jpg`/`.jpeg`, `.webp` (lossless by default), `.qoi`,
`.bmp`/`.dib`, `.tga`/`.icb`/`.vda`/`.vst`, `.pnm`/`.pam`/`.ppm`/`.pgm`, `.pbm` (a portable bitmap, from black and white
pixels only), `.tif`/`.tiff`, `.ico`, `.cur`, `.ani`, `.avif`/`.avifs` (lossless by default), `.heic`/`.heif`/`.heics`/`.heifs` (lossless by default), `.jxl` (lossless by default), `.jp2` (a JP2 file,
lossless by default), `.j2k`/`.j2c`/`.jpc` (a JPEG 2000 codestream, lossless by default), `.jph`/`.jhc` (a JPH file or
a codestream of the high-throughput block coder, lossless by default), `.exr` (OpenEXR, ZIP), `.hdr`/`.pic` (Radiance
HDR, run-length encoded), `.dpx` (big-endian DPX at the depth of the pixels), `.psd` (PackBits PSD), `.psb` (PackBits PSB),
`.dng` (linear raw DNG), `.jxr`/`.wdp`/`.hdp` (JPEG XR, lossless by default), `.cin` (Cineon, 10 bits for 8-bit pixels), `.dds` and `.ktx2` (uncompressed, at the depth of
the pixels); anything else throws `ArgumentException`, the `.jpx` and `.jpf` extensions included (these files are read,
not written). An eager save validates the whole image against the output (animation, poster,
durations, alpha, precision, metadata) before writing anything.

`ImageEncoder.FromFileExtension` returns the encoder `Save(path)` selects for an extension (`.png` or `png`), and
`ImageEncoder.Create` the default encoder of an `ImageFormat`. `ImageFormatInfo` describes each format: its name, its
preferred media type (`image/png`; the IANA type when there is one, otherwise the one of the freedesktop.org shared MIME
database, such as `image/x-tga`) with the aliases it recognizes, and its file extensions, the preferred one first.
`ImageFormatInfo.TryGetByFileExtension` and `TryGetByMimeType` (which accepts a `Content-Type` value with parameters) map
them back to one format, never several. Loading never uses this table: formats are detected from content.

`ImageFrame.Save` and `SaveAsync` (to a path or a stream) save one frame, a displayed frame or the poster frame, as a
still image without copying its pixels: the output is the one of `CloneFrame(i).Save` (or `ClonePosterFrame().Save`),
with the metadata of the frame (duration, cursor hotspot) and of its image, and no animation settings or poster. The
same rules apply, before any output: alpha to JPEG needs `BackgroundColor`, 16 bits to an 8-bit output need
`AllowBitDepthReduction`, and metadata the output cannot store follows `MetadataHandling`. A frame that is leased throws
`InvalidOperationException`, and one that was removed or replaced, or whose image is disposed, throws
`ObjectDisposedException`.

OpenEXR, Radiance HDR, PSD, DNG, JPEG XR, DPX, TIFF, DDS and KTX 2.0 store floating-point samples: `OpenExrEncoder` writes `RgbaFloat` and `RgbaHalf` images using the sample
type and alpha conversion described in [OpenEXR](#openexr), and
`TiffEncoder` writes them as 32-bit floats (see [TIFF and BigTIFF](#tiff-and-bigtiff)) with `TiffPixelLayout.Auto` and a
compression that is not `TiffCompression.Jpeg`. The settings of DPX, DDS and KTX 2.0 that select integer samples do not
store them either. Elsewhere an `RgbaFloat` or `RgbaHalf` image, writer or collection entry
is rejected before anything is written, unless `ImageEncoder.FloatingPointConversion` gives the options of its reduction
to `Rgba64` (`CloneAs<Rgba64>` with those options; `Gray16` or `La32` for the gray formats, widened to `Rgba64` for an
encoder that does not store them). The reduced frames are then encoded like any 16-bit frame, and the
label `ColorTransferFunction.Linear` of a new floating-point image follows `MetadataHandling` (only QOI, JPEG XL and the
floating-point pages of TIFF store it). The peak of a tone mapping is the one of every frame of an eager save, and of each frame for a
sequential writer, unless the options give it. The reduced copies are charged to the writer: an eager save holds those of
all of its frames.

Path outputs, eager or through writers, are written to a temporary file in the destination directory and published by a
rename only after a successful `Complete`: on any failure, cancellation or uncompleted writer, an existing destination is
left untouched and only the library's own temporary file is deleted. The new file keeps the permissions of the file it
replaces. A path that is a symbolic link leads to its target: the target is replaced (or created), in its own directory, and
the link stays. No crash durability (`fsync`) is claimed. Stream
outputs are written as they go; after a failure, the bytes already written remain and nothing is finalized.

### Errors

Content errors derive from `ImageException`:

| Exception | Meaning |
| --- | --- |
| `UnknownImageFormatException` | The signature is not recognized. |
| `InvalidImageContentException` (`Format`) | Malformed, inconsistent or truncated data; also a malformed caller-supplied EXIF/ICC/XMP payload at save time. |
| `UnsupportedImageFeatureException` (`Format`, `Feature`) | A valid but unsupported feature (hierarchical JPEG, a CMYK JPEG loaded without `CmykConversion`, GIF plain text unless the decoding is lenient...), or an operation that would lose animation, alpha, precision, metadata, a cursor hotspot, a poster or a profile without an explicit setting, or a duration/play count the output cannot represent. |
| `ImageResourceLimitException` (`Kind`, `Limit`, `Requested`) | A configured limit was exceeded. |

Other failures use the standard exceptions: `ArgumentException` (invalid arguments, mismatched frames),
`NotSupportedException` (an unsupported `TPixel`, before any I/O), `InvalidOperationException` (invalid state, lease
conflicts, overlapping or faulted reader/writer calls), `ObjectDisposedException`, `OperationCanceledException`, and
`IOException` from the stream, propagated unchanged. Malformed data and resource failures are never reported as a clean
end of input.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ErrorHandling;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image? TryLoad(string path, ImageConfiguration configuration)
{
    try
    {
        return Image.Load(path, new ImageDecodeOptions { Configuration = configuration });
    }
    catch (UnknownImageFormatException)
    {
        return null; // not an image
    }
    catch (UnsupportedImageFeatureException ex)
    {
        Console.Error.WriteLine($"Unsupported {ex.Format} feature: {ex.Feature}");
        return null;
    }
    catch (ImageResourceLimitException ex)
    {
        Console.Error.WriteLine($"Limit {ex.Kind} exceeded ({ex.Requested} > {ex.Limit})");
        return null;
    }
    catch (InvalidImageContentException)
    {
        return null; // corrupted or truncated file
    }
}
```
<!-- endref -->

### Lenient decoding

By default (`DecodingStrictness.Strict`), a file that deviates from its specification is an
`InvalidImageContentException`. `ImageConfiguration.DecodingStrictness = DecodingStrictness.Lenient` accepts the
deviations listed below, which the reference decoders and the browsers accept, and repairs them the way they do. It
applies to identification, eager loads, sequential readers and collections alike.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LenientDecoding;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image LoadLeniently(string path)
{
    var configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient };
    return Image.Load(path, new ImageDecodeOptions { Configuration = configuration });
}
```
<!-- endref -->

- The resource limits are the same in both modes: a repair is charged and bounded like the rest of the file.
- A repair never invents pixels: a deviation that could only be repaired by guessing samples is still rejected.
- Only the deviations of the table are accepted; every other malformed file is rejected as in strict mode.

| Format | Deviation | Lenient behavior |
| --- | --- | --- |
| PNG | A grayscale or RGB `tRNS` chunk shorter than its color key (2 or 6 bytes) | The chunk is ignored: the image has no color key, as in libpng, FFmpeg, Apple ImageIO and the browsers. A key that is too long and palette alphas past the palette or before `PLTE` are still rejected (the decoders disagree on them) |
| PNG | An APNG with fewer frames than `acTL` declares, one at least | The animation is the frames present, as the browsers, Apple ImageIO and FFmpeg play it; a header identification still reports the declared count. More frames than declared, or none, are still rejected (the decoders disagree on them) |
| PNG | A `pHYs` chunk that does not have 9 bytes | The chunk is ignored: the image has no resolution, as in libpng, FFmpeg, ImageMagick, Apple ImageIO and the browsers |
| PNG | A `PLTE` chunk in a grayscale image | The chunk is ignored, as the same decoders do. An empty or too long one, and two of them, are still rejected |
| PNG | An ancillary chunk whose CRC is wrong | The chunk is ignored, as the same decoders do. The CRC of the critical chunks, and of the chunks that make some decoders change the image or its colors when they are read (`tRNS`, `eXIf`, `iCCP`, `cICP`, `mDCV`, `cLLI`, `acTL`, `fcTL`, `fdAT`), are still required |
| PNG | Bytes after the zlib datastream of the image data, or a datastream that decompresses to more than the scanlines of the image | The extra data is ignored, as the same decoders do. It is decompressed to its end, which must be there with a matching Adler-32 checksum (libpng rejects a truncated one, FFmpeg a corrupted one), and charged to the work an input may ask for. An image shorter than its scanlines is still rejected |
| PNG | Data in the `IEND` chunk | The data is ignored, as the same decoders do. A file without an `IEND` chunk is still rejected, as by libpng |
| GIF | No trailer (`0x3B`): the input ends after a complete block | The file ends there, as at the trailer, like FFmpeg, ImageMagick, Pillow and Apple ImageIO. An input that ends inside a block or an image is still truncated |
| GIF | `0x00` bytes where a block is expected, followed only by the trailer or the end of the input | Skipped. Followed by another block, they are still rejected: Apple ImageIO and FFmpeg stop there, while ImageMagick and Pillow decode the next images |
| GIF | Plain-text extension | Skipped, without rendering its text and without a frame; a Graphic Control Extension before it applies to the next image (delay, transparent index and disposal), as in FFmpeg, ImageMagick, Pillow and Apple ImageIO |
| JPEG | A restart marker whose number is 3 to 5 after the expected one, in a sequential or lossless scan | Read as the expected marker, and the next one is expected after it, when the data of its interval is complete: the pixels of the file with the right number, as libjpeg-turbo, FFmpeg and Apple ImageIO give. A number one or two away (which these decoders resolve in different ways) and any wrong number in a progressive scan (which ImageIO rejects) are still rejected. JPEG files only: the JPEG strips and tiles of a TIFF page stay strict |
| JPEG | No EOI marker, or only its first byte, after the last scan | The image ends with the input when the frame is complete (every component coded by a scan, and every coefficient coded to its last bit in a progressive frame) and its last scan has all its MCUs: the pixels of the file with its EOI marker, as libjpeg-turbo, FFmpeg and Apple ImageIO give. A full `Identify` accepts the file once the scan headers make the frame complete, since it does not decode the scans. A file cut inside a scan, or after a scan that leaves bits of the frame uncoded, and an arithmetic-coded frame (whose missing bytes read as zeros) still need the marker. JPEG files only |
| JPEG | A sequential Huffman-coded scan of 8-bit samples that refers to the table 0 or 1 without a DHT segment that defines it (the frames of Motion JPEG, saved as they are) | The typical table of T.81 Annex K: the luminance tables are in the slot 0 and the chrominance ones in the slot 1, as libjpeg-turbo, FFmpeg and the browsers do (Apple ImageIO rejects such a file). The tables 2 and 3, and the progressive, lossless, hierarchical and 12-bit frames, still need their DHT segments. JPEG files only |
| JPEG | Bytes that do not start a marker between two segments (a segment length a byte or two short, zero padding) | Skipped up to the next `0xFF` byte, as libjpeg-turbo does (with a warning). Bytes inside the entropy-coded data are not affected |
| TIFF | One `BitsPerSample` value for several samples | The value is the width of every sample |
| TIFF | More `BitsPerSample` or `SampleFormat` values than samples | The values past the number of samples are ignored, even when they differ |
| TIFF | More `StripByteCounts` or `TileByteCounts` values than blocks | The values past the number of blocks are ignored |
| TIFF | A page of one uncompressed strip or tile (not YCbCr) without byte counts, or one strip whose byte count is smaller than its rows | The block is read for the length of its rows (a full tile); a block that runs past the end of the file is still rejected |
| TIFF | An RGB page of unsigned integer samples with a fourth sample and no `ExtraSamples` tag to describe it | The sample is straight (unassociated) alpha, as in libtiff, Pillow and Apple ImageIO. A sample described as unspecified or as premultiplied alpha is still rejected |
| DNG | A required opcode the decoder does not implement (WarpFisheye, TrimBounds, WarpRectilinear2, an ID of a later version) | Skipped, as the optional ones always are: the image is rendered without it |
| DDS | A `dwPitchOrLinearSize` that contradicts the surface (with `DDSD_PITCH`: the length of a row; with `DDSD_LINEARSIZE`: the length of the top surface) | The field is ignored and the surface has the size its format and dimensions give, as DirectXTex (`texconv`) reads it; strict decoding rejects the file. Writers fill the field unreliably, as the DDS programming guide says |
| OpenEXR | An offset table with entries before its own end (zeros, typically: a writer that stopped before patching the table) | The table is rebuilt from the chunks, which must follow it without a gap: scan lines in their line order (increasing for random order), tiles in any order; the valid entries must give the offsets of their chunks, and a missing, repeated or truncated chunk is still rejected |

### Extension points

- **Custom codecs.** A `CustomImageCodec` registered in `ImageConfiguration.Codecs` adds a format to `Image.Load`,
  `Image.Identify` and `Image.DetectFormatInfo` (paths, streams and spans, sync and async). Its files are recognized from
  their first `Image.FormatDetectionPrefixLength` bytes, before the built-in formats, and reported as
  `ImageFormat.Custom` with the codec's `ImageInfo.FormatInfo`. The library reads the whole file within
  `MaxEncodedBytes` and hands it to the codec; the codec creates its image with `CustomImageDecodeContext.CreateImage`,
  which applies the canvas limits and charges the pixels to the load. Typed loads convert the result, the frame limit
  removes the frames beyond it, and the images a failed codec created are disposed. Sequential readers, collections and
  auxiliary images only read the built-in formats.
- **Custom encoders.** A `CustomImageEncoder` (from `CustomImageCodec.CreateEncoder` for the extensions of the format, or
  passed explicitly) writes the whole image in `Image.Save` and `ImageFrame.Save`; path outputs are published
  atomically. Sequential writers reject custom encoders; `MetadataHandling` and `FloatingPointConversion` are read by
  the encoder itself.
- **Custom pixel operations.** `ApplyRowOperation` (`IPixelRowOperation<TPixel>`, in place) and
  `ApplyNeighborhoodOperation` (`IPixelNeighborhoodOperation<TPixel>`, from a copy of the frame) run on every frame and
  the poster, by bands of rows on up to `MaxDegreeOfParallelism` workers. The rows are the pixel type of the image,
  `Rgba64` (integer formats) or `RgbaFloat` (any format), converted without loss; storing them back clips the
  floating-point samples an integer format cannot hold.
- **Custom processors.** `ApplyProcessor` (`IImageProcessor<TPixel>`) replaces every frame and the poster with a frame
  of the size the processor returns, computed from the whole frame before the operation, transactionally like the
  built-in geometry operations: a failure, a limit or a cancellation leaves the image unchanged. The frames are in the
  pixel type of the image, `Rgba64` or `RgbaFloat`, with the conversions of the pixel operations; `TryMapPoint` moves
  the cursor hotspots (see the example below).
- **Wrapped memory.** `Image.WrapMemory` creates an image over a `Memory<byte>` or a pointer, with a stride and a pixel
  format, without copying it (see the ownership table).
- **Buffer pool.** `ImageBufferPool.MaxRetainedBytes` bounds the bytes the process-wide pool keeps for reuse (64 MiB by
  default, 0 disables retention, lowering it releases buffers; raise it, for example to 128 MiB, to reuse the buffers of large
  images); `ImageBufferPool.Trim` releases them all.
- **Buffer allocator.** `ImageConfiguration.BufferAllocator` replaces the pool for the images, readers, writers and
  operations of a configuration with an `ImageBufferAllocator` of the application: `Rent` gives an array of
  `GetBufferLength(length)` bytes (any content: the library clears what it exposes), and `Return` gets it back exactly once.
  The resource limits are charged with the declared length before `Rent` is called, so the allocator is never asked for
  more than they allow; an array of another length is returned and the operation fails with an
  `InvalidOperationException`. The allocator must be thread-safe.
- **Custom pixel types.** A struct that implements `ICustomPixel<TSelf>` names a built-in storage format and converts rows
  from and to it (static members: no reflection, trimmable and AOT-compatible). `Image.ImportCustomPixelData` creates an
  image of the storage format from its pixels, `ImageFrame.CopyCustomPixelDataTo` copies the pixels of a frame of any
  format (converted to the storage format with the rules of `CloneAs` first), and `ImageFrame.ProcessCustomPixelRows`
  edits a frame of the storage format row by row. `Image<TPixel>`, the codecs, the readers and writers and the processing
  operations only take the built-in pixel types.

A custom processor that changes the size of every frame:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/ExtensibilityExamples.cs;region=Imaging_Processor;format=md-fenced-code-block;dedent=true -->
```csharp
public static void UpscalePixelArt(Image image, int factor)
{
    // Every frame and the poster are computed before they replace the old ones: a failure leaves the image unchanged
    image.ApplyProcessor<Rgba64, PixelArtUpscaler>(new PixelArtUpscaler(factor));
}

/// <summary>Repeats every pixel in a square of factor x factor pixels.</summary>
public readonly struct PixelArtUpscaler(int factor) : IImageProcessor<Rgba64>
{
    // Called once, before anything is allocated: the canvas limits apply to the result
    public Size GetOutputSize(Size size) => new(checked(size.Width * factor), checked(size.Height * factor));

    public void Process(int frameIndex, PixelRowSource<Rgba64> source, PixelAccessor<Rgba64> destination, CancellationToken cancellationToken)
    {
        for (var y = 0; y < destination.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceRow = source.GetRow(y / factor);
            var row = destination.GetRowSpan(y);
            for (var x = 0; x < row.Length; x++)
            {
                row[x] = sourceRow[x / factor];
            }
        }
    }

    // The hotspot of a cursor stays on the top-left pixel of its square
    public bool TryMapPoint(Point source, Size sourceSize, Size destinationSize, out Point destination)
    {
        destination = new Point(source.X * factor, source.Y * factor);
        return true;
    }
}
```
<!-- endref -->

## Format reference

Every codec works eagerly (`Load`, `Save`) and sequentially (readers, writers) with the same results, and streams with
bounded memory unless stated otherwise.

### PNG and APNG

**Reduced resolution.** `ScaleDenominator` = 2, 4 or 8, or a `TargetSize`, decodes an interlaced (Adam7) still image
from its first passes only (pass 1 for 1/8, passes 1 to 3 for 1/4, passes 1 to 5 for 1/2): each pixel is the pixel at
the top left of its block, as the full decode has it. The data of the other passes is not decompressed, so it is not
validated, and the Adler-32 checksum is not checked; the chunks after the image data are still read. An image that is
not interlaced and an APNG are decoded at full size for `TargetSize` and rejected for an exact scale; readers give frames
of the reduced size, without renderings of the passes. An icon or cursor representation stored as PNG is decoded at
full size.

`PngEncoder.AnimationMode`: `Auto` writes an APNG for animated images (several frames,
a poster or animation settings), `Animated` and the `.apng` extension always do; the static mode rejects animated images.

`PngEncoder.PixelLayout`: `Auto` (the default) follows the pixel format and never writes a palette. `Indexed` writes
indexed color: a palette of the distinct colors of the file, each with its own alpha, and indexes at the smallest bit depth
that addresses it (1, 2, 4 or 8 bits). It is exact or it fails: an image with more than 256 distinct combinations of color
and alpha (fully transparent pixels keep their color, so they count too), or with 16-bit samples that are not exactly
8-bit values, is rejected before anything is written, unless `PngEncoder.AllowColorReduction` is set. The frames and
the poster of an animation share the palette: `Save` collects the colors of all of them first, while a sequential writer
takes the palette from the first image it is given. The palette order is deterministic (alpha, then red, green and
blue), and an indexed file loads as `Rgba32`.

`PngEncoder.AllowColorReduction` lets `Indexed` reduce the images that do not fit, with the quantizer of
[`Quantize`](#color-reduction) and the options of `PngEncoder.Quantization`: a file has one palette, computed from every
frame and the poster for `Save` (or `QuantizeOptions.Palette`), and from the first image for a sequential writer, whose
later frames are mapped to it. Each image is reduced into an 8-bit RGBA copy charged to the writer. An image that fits is
written exactly as without the setting.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SavePngColorReduction;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SavePalettePng(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // At most 256 colors, each with its own alpha (tRNS), in one palette for every frame. An image whose colors fit
    // is stored exactly; the others are reduced and dithered.
    image.Save(outputPath, new PngEncoder
    {
        PixelLayout = PngPixelLayout.Indexed,
        AllowColorReduction = true,
        Quantization = new QuantizeOptions { Dithering = DitheringMode.Atkinson },
    });
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SavePngIndexed;format=md-fenced-code-block;dedent=true -->
```csharp
public static bool SaveIndexedPng(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);
    try
    {
        // One palette (PLTE, plus tRNS when a color is not opaque) for the colors of every frame, and 1-, 2-, 4- or
        // 8-bit indexes. The pixels are stored exactly, alpha included: nothing is ever reduced.
        image.Save(outputPath, new PngEncoder { PixelLayout = PngPixelLayout.Indexed });
        return true;
    }
    catch (UnsupportedImageFeatureException exception) when (exception.Feature is "Color reduction" or "Bit depth reduction")
    {
        // More than 256 colors, or 16-bit samples that 8 bits cannot represent: the save failed before it wrote
        // anything. The default layout follows the pixel format and stores every image.
        image.Save(outputPath, new PngEncoder());
        return false;
    }
}
```
<!-- endref -->

`PngEncoder.Effort` goes from 0 (fastest, largest output) to 9 (slowest, smallest output), 5 by default. Effort 0 does
not compress, and the efforts 1 to 8 compress once at the zlib levels 2 to 9 (level 1 writes fixed Huffman codes, a
third larger on photographs). Noisy images, as most photographs are, compress better and faster without a search for
matches: a sample of the rows tells whether to skip it. Effort 9 searches the lossless options and writes the smallest
file it finds, several times slower; the pixels (alpha and the color of fully transparent pixels included), the frames, their durations, the
poster and the metadata stay exact:

- **Layout.** The color type and bit depth the pixels need: grayscale at 1, 2, 4, 8 or 16 bits, grayscale with alpha, RGB
  or RGBA at 8 or 16 bits (16-bit samples are written at 8 bits only when both of their bytes are equal), a `tRNS` color
  key when every transparent pixel has one color that no opaque pixel has, or a palette. The candidates are compressed
  and the smallest total wins; `PngPixelLayout.Indexed` restricts them to palettes. An ICC profile keeps its color space
  (an RGB profile never gets a grayscale layout).
- **Filters and zlib.** Every filter strategy (or only the fixed one `Filter` selects) at the zlib level 9, then the
  smallest of them at other levels and with other zlib strategies; for a photograph, a fast level ranks the filter
  strategies and only the best ones are compressed further. The settings of the default encoder are compared too, so a
  still image is never larger than the default output. `Interlaced` is respected. A candidate is stopped as soon as it
  has written as many bytes as the smallest one before it.
- **Animation frames.** Each frame stores the rectangle that differs from the canvas it is drawn on, with `SOURCE` or
  `OVER` blending (only where the result is exact: opaque pixels, or visible pixels on a transparent canvas, the
  unchanged ones transparent) and the disposal of the previous frame (`NONE`, `BACKGROUND` or `PREVIOUS`) that give the
  smallest data. For an animation saved at once, the layout trial compresses the frames as the regions that changed, and
  also tries an unused `tRNS` color key (or a transparent palette entry) that lets opaque frames skip their unchanged
  pixels: it is kept only when it saves more than it costs. The samples and palette indexes of an animation have 8 bits
  at least: some decoders (FFmpeg among them) misplace the packed pixels of a frame region.

A file has one layout, written before its first image: `Save` chooses it from every frame and the poster, a sequential
writer from the first image, and it rejects a later frame that the layout cannot store (`UnsupportedImageFeatureException`
before anything of the frame is written). A sequential writer also writes each frame when it is given the next one (or
when it completes), because a frame's control data holds the disposal chosen for the next one. The file may load with
another pixel format than the one it was written from (`Rgb24` for an opaque `Rgba32` image, `Rgba32` for a color key or
a palette), with the same pixel values.

`PngEncoder.OptimizeFrames` writes the frames of an animation after the first one as the regions that change without
the search of the effort 9 (which ignores the setting): the layout, the filters and the effort are those of the
other settings, and for each frame the region that differs from the canvas, with `SOURCE`, or `OVER` (its unchanged
pixels transparent) when the layout has a transparent value (an alpha channel, or a fully transparent palette entry) and
every pixel that changes is opaque or visible on a transparent canvas pixel, and the disposal of the previous frame
(`NONE`, `BACKGROUND` or `PREVIOUS`) that give the smallest region. The first frame and the poster cover the canvas, a
frame equal to the previous one is a 1x1 region, and palette indexes have 8 bits. The compressed data of a frame is kept
until the next one is given, with two copies of the canvas (4 or 8 bytes per pixel).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SavePngMinimumSize;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveSmallestPng(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // The layout the pixels need (grayscale, a color key, a palette, 8 instead of 16 bits...), the best filters and
    // zlib level, and for an animation the frame regions that changed. The pixels, alpha values, frames, durations and
    // metadata are stored exactly; only the encoding changes, and it takes several times longer.
    image.Save(outputPath, new PngEncoder { Effort = 9 });
}
```
<!-- endref -->

`PngPixelLayout.Narrowest` keeps the filters and the effort of the settings and only chooses the layout, from one pass
over the pixels of a still image: grayscale (1, 2, 4, 8 or 16 bits) when every pixel is gray, no alpha when every pixel is
opaque, 8-bit samples when the 16-bit ones are 8-bit values, or a palette (with `tRNS` for its translucent entries) when
the image has at most 256 colors, whichever has the smallest unfiltered data, `PLTE` and `tRNS` included (a tie keeps the
layout without a palette). The pass stops as soon as nothing can change the choice: more than 256 colors, a pixel that is
not gray, a translucent pixel and a 16-bit sample that is not an 8-bit value (an opaque image of a pixel format with alpha
is read to its last pixel). It never writes a `tRNS` color key, keeps the color space of an ICC profile, and writes an
animation as `Auto` does. It costs about one more pass over the pixels, often less than what the smaller data saves in
compression time; the file is usually, not always, smaller than with `Auto` (on very small images, the `PLTE` chunk can
cost more than the indexes save); the effort 9, which compresses the candidates, usually finds a smaller one. The file
loads with the pixel format of its layout, as at the effort 9.

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Grayscale 1/2/4/8/16-bit | Sub-byte samples scaled exactly to `Gray8`; 16-bit kept in `Gray16`; a `tRNS` key gives `La16`/`La32`; a key of the wrong length is rejected (a short one is ignored by [lenient decoding](#lenient-decoding)) | `Gray8` → gray 8, `Gray16` → gray 16 (all 16 bits kept), `La16`/`La32` → gray with alpha 8/16, `Rgb48` → RGB 16; `PngEncoder.Effort` 9: every bit depth, and a `tRNS` key, for the gray pixels of any pixel format; `PngPixelLayout.Narrowest`: every bit depth for the gray pixels of a still image |
| RGB / RGBA 8/16-bit, gray+alpha | 16-bit precision preserved, gray+alpha expanded to RGBA; an RGB `tRNS` key of the wrong length is rejected (a short one is ignored by [lenient decoding](#lenient-decoding)) | `Rgb24` → RGB 8, `Rgba32`/`Bgra32` → RGBA 8, `Rgba64` → RGBA 16; fixed mapping, no data-dependent reduction; `PngEncoder.Effort` 9 chooses the layout from the pixels instead (RGB 16, gray+alpha 8/16, 8-bit samples of 16-bit pixel formats, RGB with a `tRNS` key), exactly, and `PngPixelLayout.Narrowest` does it for a still image without a `tRNS` key |
| Palette + `tRNS` | 1/2/4/8-bit, partial `tRNS`, out-of-range indices rejected | `PngPixelLayout.Indexed`, from any pixel format: exact palette of at most 256 colors with per-entry alpha (`tRNS` only for the entries that are not opaque), smallest bit depth, one palette per file; reducing colors only with `AllowColorReduction` (`Quantization`), and selected automatically only by `PngEncoder.Effort` 9 (which keeps 8-bit indexes when they compress smaller, and in an animation) and by `PngPixelLayout.Narrowest` (still images, when the indexes are smaller than the samples) |
| Adam7 interlacing | Empty passes, pass rows scattered directly into the frame (no intermediate image); with `ReadFrameRefinementInto`, a rendering of the passes completed by each piece of the data, every other pixel taking the value of the top left pixel of its block in them (the passes are then decoded into an image of the decoder, from which the renderings and the frame are written) | Option; pass rows gathered from the frame storage, empty passes have no scanline |
| Filters | All five; invalid types rejected | Adaptive minimum-sum-of-absolute-differences heuristic (the smallest entropy for noisy photographs), or one fixed type for every scanline; indexed output uses type 0 (None) instead of the heuristic, as the specification recommends; `PngEncoder.Effort` 9 compresses every strategy and keeps the smallest |
| zlib datastream | Truncation, extra data (ignored by [lenient decoding](#lenient-decoding)), Adler-32 and expansion (bounded by the image size) validated; streamed with bounded memory | BCL zlib at the levels 0 and 2 to 9, from `PngEncoder.Effort` (the effort 9 tries several of them, and a slower encoder that gives smaller data), without a search for matches when a sample of the rows shows that it makes the file larger (noisy photographs); `IDAT` chunks of at most 32 KiB, streamed in bounded bands |
| Metadata (`iCCP`, `cICP`, `mDCV`, `cLLI`, `eXIf`, XMP `iTXt`, `tEXt`/`zTXt`/`iTXt`, `pHYs`) | Bounded; metadata after `IDAT` included; a chunk that is read (`iCCP`, `eXIf`, `tEXt`, `zTXt`, `iTXt`) and whose data is larger than what is left of `MaxMetadataBytes` fails with `ImageResourceLimitException` before it is buffered, even when it would decompress to fewer bytes or be skipped as invalid; a `cICP` chunk takes precedence over `iCCP` (the profile is not adopted, nor buffered when it follows `cICP`), one whose matrix coefficients are not 0 is skipped, and narrow-range samples are rejected with `UnsupportedImageFeatureException`; a `pHYs` chunk without unit is the pixel aspect ratio (width to height as the Y density to the X density, as libpng computes it; FFmpeg reads and writes the inverse); the language tag and the translated keyword of an XMP `iTXt` chunk, which the XMP specification does not use, are ignored; a text is read as an entry that can be written again: it ends at its first NUL character, each run of spaces and of characters that a keyword cannot have becomes one space of the keyword (none at its ends), a language tag that is not well-formed is dropped, and a `tEXt` or `zTXt` chunk with the keyword of the XMP packet, or a chunk whose keyword has no printable character, is skipped | Written before `IDAT`; `cICP` (matrix coefficients 0, full range) when no ICC profile is written; typed orientation and canvas reconciled into EXIF; incompatible ICC profiles, invalid text entries (a language tag that is not well-formed included) and a pixel aspect ratio other than the one of the resolution follow `MetadataHandling`; long texts compressed |
| APNG animations | Full-canvas displayed frames from one compositor (SOURCE/OVER blending with an exact rounding contract at 8 and 16 bits, NONE/BACKGROUND/PREVIOUS disposal; BACKGROUND clears to transparent black), every color type and bit depth, Adam7 frame regions, partial rectangles, split `fdAT` chunks, exact rational delays, total plays; control-data errors are never reported as a clean end or a still image; a frame count that differs from `acTL` is rejected (fewer frames are accepted by [lenient decoding](#lenient-decoding)) | Every displayed frame written as a full-canvas `SOURCE` frame (the changed region with `PngEncoder.OptimizeFrames` or `PngEncoder.Effort` 9) with freshly computed control data, so decoded delta/disposal/blend data never survives an edit; exact delays (`RequireExact`, default) or `RoundToNearest` (nearest 16-bit fraction, ties to the longer delay); writers require `ExpectedFrameCount` and stream to non-seekable outputs |
| APNG poster frame | `PosterFrame`, excluded from `Frames.Count`; a default image with an `fcTL` is frame zero | The `IDAT` image without a preceding `fcTL`, written once before frame zero, not counted in `num_frames` |
| APNG delta-rectangle optimization | — | `PngEncoder.Effort` 9: the region that changed, `SOURCE` or exact `OVER` blending, and the disposal of the previous frame, chosen per frame by compressing the candidates |
| Apple CgBI (iOS-optimized PNG, as `xcrun pngcrush -iphone` writes them) | Decoded by default: a `CgBI` chunk before `IHDR` marks 8-bit BGR or premultiplied BGRA samples in a raw deflate datastream (no zlib header or Adler-32), whose end is still validated; the channels are swapped and the colors un-premultiplied to `round(c × 255 / a)`, the values Apple ImageIO gives. Un-premultiplying is lossy for low alpha values: a color with an alpha of `a` was stored with `a + 1` levels, so an alpha of 1 only leaves 0 and 255. `iCCP` and `zTXt` chunks may be raw deflate too. A premultiplied color above its alpha, a truncated datastream, another `CgBI` chunk, or samples that are not 8-bit RGB or RGBA are `InvalidImageContentException`; an animated CgBI file or one with a `tRNS` key is `UnsupportedImageFeatureException`. A `CgBI` chunk after `IHDR` is an unknown critical chunk | Never written |
| Unknown critical chunks | Not supported (`UnsupportedImageFeatureException`) | — |
| Unknown ancillary chunks | Kept in `ImageMetadata.PngChunks` (type, data, and position: before `PLTE`, before the image data, after it), buffered and charged to `MaxMetadataBytes` like the other metadata chunks; the header walk stops at the first `IDAT`, before the chunks that follow it. The chunks of a file without palette are placed before the image data. A chunk with the reserved bit set (lowercase third letter), and the duplicates and misplaced copies of the chunks the library reads, are skipped | Written at their position (`BeforeImageData` after `PLTE` and `tRNS`, `AfterImageData` before `IEND`), the chunks that are safe to copy only (lowercase fourth letter), since the image data is always encoded again (PNG specification, section 14.2); `PngEncoder.WriteUnsafeToCopyChunks` writes the others. `Strip` writes none, and the other encoders ignore them |

### GIF



| Feature | Decoding | Encoding |
| --- | --- | --- |
| GIF87a / GIF89a, LZW | Minimum code sizes 1-11, codes up to 12 bits, clear codes anywhere, full tables without clear; a missing end code after a complete image, data after the end code and any data after the last pixel (more indices, a string running past the image, a reset stream that goes on, as browsers decode it) are ignored; invalid codes, short data, out-of-table indices, literal codes above 255 (minimum code sizes 9 to 11: no index has more than 8 bits, and the decoders do not agree on the pixel) and images without a color table are `InvalidImageContentException` | GIF89a, no global color table, one full-canvas image per frame, LZW with a clear code on a full table, 255-byte sub-blocks |
| Palettes | Global and local, per image; output always `Rgba32` | One local palette per frame of at most `Quantization.MaxColors` entries (2–256, the transparent entry included); exact palette when the frame's colors fit, otherwise the deterministic median cut of [`Quantize`](#color-reduction), or `Quantization.Palette` for every frame (its entries get the alpha rule of the pixels: dropped below the threshold, or flattened); nearest-color mapping. Lossy by design |
| Interlacing | Four passes, any height | `GifEncoder.Interlaced` |
| Transparency and disposal | Full-canvas displayed frames from one compositor (partial rectangles clipped to the screen, the transparent index keeps the canvas); the canvas and disposal 2 are transparent black (the background color index is never painted); disposal 3 restores (first image: clears); undefined 4 is "restore previous", 5–7 "none" | Recomputed from the displayed frames: every frame covers the canvas with disposal 2, so pixels that become transparent never show the previous frame; with `OptimizeFrames`, the region that changes, its unchanged pixels transparent, and the disposal 1, 2 or 3 of the previous frame that gives the smallest region (see below); alpha thresholded (default 128) or flattened onto an explicit background, never partial |
| Dithering | — | `Quantization.Dithering`: every `DitheringMode` (error diffusion and ordered), deterministic integer arithmetic, quantized frames only. `GifEncoder.Dithering` and `GifDithering` are obsolete aliases |
| Loop extension (NETSCAPE2.0, ANIMEXTS1.0) | `L` repetitions → `TotalPlays = L + 1`, `0` → infinite, none → one play; the last extension wins; exact hundredth-second delays | NETSCAPE2.0 with `TotalPlays - 1` repetitions (none for one play, at most 65,536 plays); delays to the nearest hundredth (ties up) or exact (`RequireExact`), beyond 655.35 s rejected, never clamped |
| Pixel aspect ratio (logical screen descriptor) | `(value + 15) / 64` as `Metadata.PixelAspectRatio`, in lowest terms; 0 is no ratio. Nothing is resampled (web browsers and ImageMagick ignore it, FFmpeg keeps it) | The byte that is exactly the ratio; another ratio follows `MetadataHandling` |
| User input flag (Graphic Control Extension) | `FrameMetadata.WaitsForUserInput`; the delay is kept as it is. Web browsers, FFmpeg, ImageMagick and Pillow ignore the flag | Written for the frames that have it, whatever `MetadataHandling`, as it is timing |
| Comment extension | `Comment` text entries, Latin-1 (readers see those before the first image) | `Comment` entries only, Latin-1, any length; EXIF and resolution follow `MetadataHandling` |
| Plain-text extension | Not supported (`UnsupportedImageFeatureException`); skipped without its text in [lenient decoding](#lenient-decoding) | — |
| Trailer and block introducers | A missing trailer and a byte that does not start a block are `InvalidImageContentException`; [lenient decoding](#lenient-decoding) accepts a missing trailer and `0x00` bytes before the end | Always written |
| XMP application extension (`XMP DataXMP`) | The XMP packet (XMP Specification Part 3): the bytes stored as they are, followed by the 257-byte magic trailer, which is required (`InvalidImageContentException` without it); the first one wins, and readers see one that precedes the first image | Written before the first image, after the color table and the loop extension: the packet as it is and the magic trailer; a packet with a NUL character (which would end the data sub-blocks) follows `MetadataHandling` |
| ICC application extension (`ICCRGBG1012`) | The ICC profile, from its data sub-blocks joined (ImageMagick writes it before the first image; exiftool reads it); the first one wins, a profile that is not an RGB one is not adopted, and one after the first image labels the image of an eager load only | Written before the first image, in 255-byte data sub-blocks; an RGB profile only (GIF samples are RGB, also for gray pixels): another one follows `MetadataHandling` |
| Other application extensions | Skipped | — |

`GifEncoder.OptimizeFrames` writes the frames of an animation after the first one as the region of the pixels that differ
from the canvas they are drawn on (compared after the alpha reduction, before the color reduction), its unchanged pixels
as the transparent entry and its palette built from its pixels, with the disposal of the previous frame (1 "do not
dispose", 2 "restore to background" or 3 "restore to previous") that gives the smallest region. A GIF image cannot make a
pixel transparent: the region of the previous frame grows to cover the pixels that become transparent, and its disposal
2 clears them. A frame equal to the previous one is a 1x1 image, a frame with transparent pixels always has the
transparent entry (Apple ImageIO restores to the opaque background color otherwise), and a region whose 256 colors leave
no room for the transparent entry writes its unchanged pixels in their colors. When every frame fits its palette, the
displayed frames are those of full frames; otherwise a pixel that does not change keeps the color the frame that drew it
was reduced to. The encoder keeps two copies of the canvas (4 bytes per pixel each) and writes each frame when the next
one is given, the last one at completion, so unknown frame counts still stream.

### JPEG



| Feature | Decoding | Encoding |
| --- | --- | --- |
| Sequential Huffman | Baseline (SOF0) and extended sequential (SOF1): 8/16-bit DQT, DHT identifiers 0-3, tables redefined between scans, interleaved or non-interleaved scans, double-precision IDCT with documented rounding; streamed with three MCU rows of decoder state (full planes for multi-scan frames) | Baseline (SOF0), the default `JpegEncoder.Process`: one interleaved scan, Annex K typical Huffman tables, Annex K quantization tables scaled by `Quality` 1-100 (default 90), double-precision forward DCT with documented rounding; streamed by MCU rows. `OptimizeHuffmanTables` computes the tables from the image instead, by the procedure of T.81 section K.2 (the tables of libjpeg's `optimize_coding` for the same coefficients): the same coefficients and pixels, 1% to 8% smaller on 3840x2160 photographs at qualities 50 to 95 (more on small images, where the typical tables weigh more), for about 1.5 times the encoding time; the scan is then coded twice from the coefficients of the whole image, kept until it is written and charged to the writer, as for the progressive process |
| Progressive Huffman (SOF2) | DC and AC first and refinement scans, spectral selection, EOB runs, successive approximation, restart intervals, partial progressions, every sampling layout and color model of the sequential decoder; scan parameters validated from the scan headers (also by a full `Identify`). Not row-streamed: the 16-bit coefficients of the whole image (about 2 bytes per sample and component) are kept until the end of the image. `ReadFrameRefinementInto` renders the coefficients decoded so far after each scan, once every component has its DC coefficients (`Downsampling` is 8 until an AC scan) | `JpegEncodingProcess.Progressive`: the quantized coefficients of the baseline output (so the same decoded pixels), in ten scans for a color image and six for a grayscale one: the DC coefficients without their lowest bit, the AC coefficients 1-5 of the luminance without their two lowest bits, the chrominance (Cr, then Cb) without its lowest bit, the AC coefficients 6-63 of the luminance, then the missing bits (luminance bit 1, DC bit 0, chrominance bit 0, luminance bit 0). The Huffman tables of each scan are computed from its own symbols (each scan is coded twice), which the end-of-band runs require and which usually makes the file smaller than the baseline one (`OptimizeHuffmanTables` has no effect). Not streamed by MCU rows: the 16-bit coefficients of the whole image are kept until the last scan and charged to the writer |
| 12-bit samples | Extended sequential and progressive frames with a sample precision of 12 bits (a baseline frame that declares 12 bits is read as an extended sequential one, as common decoders do): DC differences of up to 15 bits and AC coefficients of up to 14 bits, the same inverse DCT, upsampling filters and color conversion at the precision of the samples (level shift and chroma center 2048, range 0-4095), then each sample `s` scaled to 16 bits as `(s * 65535 + 2047) / 4095`, so that 0 and 4095 are exact. `ImageInfo.BitsPerComponent` is 12; grayscale loads as `Gray16`, the other color models as `Rgb48`; CMYK and YCCK inks are scaled, then converted by the 16-bit ICC conversion. Decodes like libjpeg-turbo within three units of a 12-bit sample | `JpegEncoder.BitDepth = 12`: an extended sequential (SOF1) or progressive (SOF2) frame of precision 12, or SOF9/SOF10 with arithmetic coding, from samples reduced to 12 bits with nearest rounding (8-bit pixels scaled exactly; an explicit `BitDepth` is the consent to reduce 16-bit pixels). The quantization tables are those of 8-bit output (as libjpeg writes them), the YCbCr conversion is the same formula with a level shift of 2048, and the forward DCT is the scalar double-precision one with the coefficient ranges of 12-bit samples. The Huffman tables are always computed from the image (T.81 K.2; the typical tables of Annex K do not cover DC differences of 15 bits and AC coefficients of 14 bits), so the coefficients of the whole image are kept until the scan is written. The ISO reference decoder and libjpeg-turbo decode the output; every process and entropy coding gives the same pixels |
| Lossless (SOF3, SOF11) | The lossless process of T.81 Annex H, Huffman coded (SOF3) or arithmetic coded (SOF11, the differences conditioned on the differences on the left and above, T.81 H.1.4.3): samples of any precision from 2 to 16 bits, the seven predictors, the point transform (the output is multiplied back by `2^Pt`, so its low bits are zero), restart intervals, interleaved and non-interleaved scans, subsampled components (the samples that complete an MCU are decoded and removed). Every sample is decoded exactly. 8-bit samples load as `Gray8`/`Rgb24`; any other precision `P` loads as `Gray16`, or `Rgb48`, each sample `s` scaled to 16 bits as `(s * 65535 + (2^P - 1) / 2) / (2^P - 1)`, which keeps every sample distinct, 0 and the largest one exact, and a 16-bit sample unchanged; `ImageInfo.BitsPerComponent` is `P`. The components mean what they mean in the other frames: a JFIF or an Adobe segment says whether three components are YCbCr (converted to RGB, with subsampled chroma upsampled by the same filters) or RGB, which is what lossless encoders write. Without these segments they are RGB when every component has the sampling factors 1x1, as libjpeg-turbo, FFmpeg and the browsers read them, and YCbCr otherwise (FFmpeg writes its lossless YCbCr files without segment, with other factors). A predictor outside 1-7, a point transform that leaves no bit, a restart interval that is not a whole number of MCU rows, a difference category above 16 and a sample that does not fit in its `P - Pt` bits are `InvalidImageContentException`. Streamed with three MCU rows of decoder state, an MCU row being one to four lines. | `JpegEncodingProcess.Lossless`: one interleaved scan of every component (sampling 1x1, one table per component), the predictor of `LosslessPredictor` (1 to 7, default 1), point transform 0, the samples reduced to `BitDepth` (2 to 16; by default the depth of the pixel format, 8 or 16 bits, exact). Color pixel formats are RGB components (identifiers `R`, `G`, `B` and an Adobe APP14 segment with the transform 0, no JFIF APP0), gray formats one component. The Huffman tables are computed from the image, the samples being coded twice from the frame (two lines of samples per component are kept, not the image). `RestartInterval` must be a multiple of the width (whole lines, T.81 H.1.1). The ISO reference decoder returns the samples exactly, and so does libjpeg-turbo for SOF3 (it does not read SOF11) |
| Hierarchical (DHP, EXP, SOF5–7, SOF13–15) | A first frame of any process, then differential frames (DCT-based sequential or progressive, or lossless; Huffman or arithmetic coded) added to the previous frame expanded by 2 horizontally or vertically (T.81 Annex J). Each frame is reconstructed in integers (inverse DCT rounded and clamped, floored means for the expansion, lossless differences added modulo 2^16); the ISO reference decoder keeps four fractional bits between frames, so the pixels differ from its own by a few units, and a lossless frame after a DCT-based frame restores the source only with the encoder's inverse DCT. Frames are not streamed; the frames before the last one count as hidden pixels. A frame that does not code every component of the DHP segment, or a point transform in a differential lossless frame, is `UnsupportedImageFeatureException` | Not supported |
| JPEG-LS (ITU-T T.87, SOF55) | 2 to 16 bits, lossless and near-lossless (NEAR), the three interleave modes, subsampled components, preset coding parameters (LSE type 1), restart intervals, and the HP color transforms 1-3 (APP8 `mrfx`) of three 8-bit components of an interleaved scan; three components are RGB unless an Adobe segment says otherwise. Checked against the conformance streams of T.87, CharLS and FFmpeg files. Mapping tables (palettes), LSE dimensions (type 4), the point transform, the extensions of T.870, an HP transform that changes after the first scan and a JPEG-LS frame in a hierarchical image are `UnsupportedImageFeatureException` | Not supported |
| Arithmetic coding | Sequential (SOF9) and progressive (SOF10) frames, of 8-bit or 12-bit samples and every color model, sampling layout and scan structure of the Huffman-coded frames (they hold the same coefficients, so they decode to the same pixels): DC and AC conditioning tables (DAC: bounds `0 <= L <= U <= 15`, threshold `1 <= Kx <= 63`, the defaults `L = 0`, `U = 1`, `Kx = 5` otherwise), statistics that start again at each restart marker; a scan uses the conditioning defined when it starts, and a DAC segment that defines no table is read (the JPEG reference software writes one before the scans that use no conditioning). Invalid conditioning tables, magnitudes beyond those of the sample precision and runs of zeros past the end of a block or of a band are `InvalidImageContentException`. Entropy-coded data that ends early is not detected: an encoder may omit the final zero bytes of a segment, so the missing bytes read as zeros (T.81 D.2.6) and decode to something, as in other decoders; a file that is cut is still invalid (no EOI marker), also in lenient decoding. The decoder buffers up to 4 KiB per block of an MCU before decoding it, since arithmetic coding has no small bound on the size of a block | `JpegEncoder.EntropyCoding = Arithmetic`: SOF9 (sequential) or SOF10 (progressive, the scans of the Huffman progression), 8-bit or 12-bit, with the default conditioning (no DAC segment; L = 0, U = 1, Kx = 5) and the procedures of libjpeg's encoder; the coefficients are those of Huffman coding, so the output decodes to the same pixels, usually in fewer bytes. Restart intervals reset the statistics. The coefficients of the whole image are kept until the scans are written. Lossless output is SOF11 (see the lossless row) |
| Color models | Grayscale (`Gray8`), JFIF full-range YCbCr and RGB (Adobe transform 0 without a JFIF APP0 segment, which implies YCbCr as in libjpeg-turbo, or `R`,`G`,`B` identifiers; for a lossless frame without these segments, see its row) to `Rgb24`; CMYK and YCCK (four components) to `Rgb24` through the ICC conversion of `CmykConversionOptions`, see [Color management](#color-management) | The layout follows the pixel format, never the data: gray formats → one grayscale component, color formats → JFIF full-range YCbCr (BT.601); JFIF APP0 written except for lossless color output, which is RGB with an Adobe APP14 segment (transform 0). Non-opaque pixels require `BackgroundColor`; `Rgba64`/`Gray16` require `AllowBitDepthReduction`, a lossless output or an explicit `BitDepth` |
| Chroma subsampling | 4:4:4, 4:2:2, 4:2:0, 4:4:0, 4:1:1 and any integral sampling ratio (libjpeg-turbo-compatible triangle filters for factor 2, replication otherwise) | `Auto` (= 4:2:0 for color), 4:4:4, 4:2:2, 4:2:0; box-filter downsampling, canvas padded to whole MCUs by edge replication; ignored for gray formats |
| Restart markers | Sequential and progressive scans, sequence checked ([lenient decoding](#lenient-decoding) reads a garbled number in a sequential or lossless scan) | `RestartInterval` (MCUs, 0 to 65,535; 0, the default, writes none): a DRI segment, then in every scan, baseline or progressive, an RST0-RST7 marker after each interval but the last, the MCUs counted from the start of the scan (one block per MCU in a scan of one component); the DC predictions start again and no end-of-band run crosses a marker. The decoded pixels do not change; one marker per MCU row adds 0.01% to 0.2% to a 3840x2160 photograph |
| Reduced size | `ScaleDenominator` 2, 4 or 8 (decode and reader options), or the largest of them whose size is still at least `TargetSize`: the frames of blocks (sequential, progressive, arithmetic coded, 8 and 12 bits, every color model and sampling layout) give `ceil(width / n)` by `ceil(height / n)` pixels. Each block is transformed into 4x4, 2x2 or 1 sample, each the mean of the samples of the full inverse DCT it replaces (a box filter computed from all the coefficients, in double precision with literal constants), rounded like the full decode. A subsampled component is reduced by `n / gcd(n, Hmax / H)` only (and the same vertically), so the chrominance of a 4:2:0 frame keeps its 8x8 blocks at 1/2 and needs no upsampling; the remaining factor is upsampled by the filters of the full decode. The planes, rows and pixels have the reduced size, so their memory drops with the square of the scale; the entropy-coded data is still decoded whole, and a progressive frame keeps the coefficients of the whole image. Against libjpeg-turbo 3.2.1 `djpeg -scale 1/n`: within 3 units on 4:4:4, 4:2:0 and grayscale photos at every scale (as at full size); 4:2:2 differs by up to 72 units (mean about 1), djpeg upsampling its chrominance, while the library is closer to a box filter of the full decode. `Identify` reports the size of the file; a reader's `Info` reports the reduced size. The metadata is the file's (the EXIF dimensions are rewritten on save). Lossless frames: `UnsupportedImageFeatureException` for `ScaleDenominator`, full size for `TargetSize` | — |
| Region decoding | `ImageDecodeOptions.Region`, alone or with a reduced size: the image holds the pixels of the (scaled) full decode that cover the area, its left and top edges rounded down and its right and bottom edges up. Only the blocks of the MCU rows of the area and of one MCU row on each side, and of the columns the upsampling of the area reads, are transformed; the rows are written and color converted for the columns of the area only. A sequential frame stops decoding after the last MCU row it needs: the rest of the entropy-coded data, restart markers included, is skipped and not validated. The rows above the area are still entropy decoded (the data have no index), and a progressive frame decodes every scan and keeps the coefficients of the whole image. Lossless, JPEG-LS and hierarchical frames are decoded whole, and only the area is written | — |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, a frame of at least 65,536 pixels is reconstructed by up to that many workers: the inverse DCT, the chroma upsampling and the color conversion of batches of MCU rows (4 per worker), from the coefficients that the calling thread decodes in order (a sequential Huffman frame keeps the coefficients of one batch; a progressive frame has those of the whole image at its end). The rows of a frame coded in several sequential scans are written by the workers too. The entropy-coded data (restart intervals included), the arithmetic-coded sequential frames, the lossless frames and the JPEG data of a TIFF page are decoded by one worker. The pixels, the rows shown for a truncated frame and the errors are those of one worker; each worker has its own rows, and a batch its samples and coefficients, charged to `MaxLiveAllocationBytes`. The entropy decoding is 35% (4:2:0) to 50% (grayscale) of the decoding time of a 3840x2160 photo, which bounds the speedup to about 2 to 2.3 times | The color conversion, the forward DCT and the quantization of batches of MCU rows (4 per worker) of a frame of at least 65,536 pixels (`MaxDegreeOfParallelism` of the saved image or of the writer); the entropy coding stays on the calling thread and the bytes are those of one worker. The buffers of every worker, and the coefficients of a baseline batch, are charged to `MaxLiveAllocationBytes` when the encoding starts. Progressive output gains less: the scans are coded twice from the coefficients, by one worker |
| Metadata (EXIF, XMP, ICC, JFIF density, COM) | Bounded; ICC reassembled from APP2 chunks; segments after the scans included | APP1 EXIF (orientation and dimensions reconciled; at most 65,527 bytes), APP1 standard XMP (at most 65,504 bytes), APP2 ICC in up to 255 chunks, JFIF density, COM for `Comment` entries; anything else follows `MetadataHandling` (`Strip` writes only the JFIF segment) |
| Multi-Picture Format, gain maps | The images that follow the primary image (an APP2 `MPF` index) are not presented: `AuxiliaryImageCollection` lists them and reads the gain map of an Ultra HDR file, with its ISO 21496-1 or `hdrgm` XMP parameters (see [Auxiliary images and HDR gain maps](#auxiliary-images-and-hdr-gain-maps)) | `JpegEncoder.GainMap` writes an Ultra HDR file: the gain map image (4:4:4) follows the primary image in an `MPF` index, with the ISO 21496-1 metadata (APP2) and the `hdrgm` XMP properties; the primary image has the version of ISO 21496-1 and the container directory of Ultra HDR in its XMP packet (merged with the packet of the image). See [Auxiliary images and HDR gain maps](#auxiliary-images-and-hdr-gain-maps) |
| Animated images, posters | — | Rejected with `UnsupportedImageFeatureException` before any output; save a frame with `Frames[i].Save` |
| CMYK/YCCK (four components) | Loaded as `Cmyk32` or `Cmyk64` pixels (`Image.Load<Cmyk32>`, Adobe inverted inks undone), or converted to RGB with `CmykConversion`; an untyped load without it is `UnsupportedImageFeatureException` | `Cmyk32` and `Cmyk64` pixels are written as Adobe CMYK (APP14, transform 0), 8-bit baseline Huffman only |
| Sample precisions other than 8 and 12 bits in a frame that is not lossless, non-integral sampling | Not supported (`UnsupportedImageFeatureException`, also from `Identify`) | Not supported |

A progressive file holds the same picture as a baseline one in several scans of increasing precision, so a viewer can
show the whole image before the end of a download:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveProgressiveJpeg;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveProgressiveJpeg(string sourcePath, string jpegPath)
{
    using var image = Image.Load<Rgb24>(sourcePath);
    image.Save(jpegPath, new JpegEncoder
    {
        Quality = 85,
        Process = JpegEncodingProcess.Progressive,
        MetadataHandling = MetadataHandling.DiscardUnsupported,
    });
}
```
<!-- endref -->

The Huffman tables of a baseline file are computed from the image by default, which makes it smaller without changing its
pixels (`OptimizeHuffmanTables = false` encodes row by row with less memory), and restart markers let a decoder
resynchronize after damaged data (here one before each MCU row):

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveOptimizedJpeg;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveOptimizedJpeg(string sourcePath, string jpegPath)
{
    using var image = Image.Load<Rgb24>(sourcePath);
    image.Save(jpegPath, new JpegEncoder
    {
        Quality = 85,
        ChromaSubsampling = JpegChromaSubsampling.Ratio420,
        OptimizeHuffmanTables = true,

        // An MCU of 4:2:0 output covers 16x16 pixels
        RestartInterval = (image.Width + 15) / 16,
    });
}
```
<!-- endref -->

### WebP

`WebPEncoder.Compression` chooses the bitstream for every frame: `Lossless` (the
default) keeps every 8-bit sample, including the colors of fully transparent pixels (`ClearTransparentColors` opts into
transparent black); `Lossy` is VP8 with 4:2:0 chroma, controlled by `Quality` (0-100), and keeps alpha losslessly unless
`AlphaQuality` is below 100. `NearLossless` (below 100) lets lossless output round the colors of edges and texture by a
bounded amount. `Effort` (0-9, default 5) trades encoding time for size and never changes lossless pixels. Gray images
are stored as RGB; 16-bit images need `AllowBitDepthReduction`, which rounds them to the nearest 8-bit values, or with
`DitherBitDepthReduction` diffuses the rounding error (Floyd–Steinberg) so that smooth gradients keep their average level
instead of showing bands. Both bitstreams store 8-bit samples, and lossy VP8 is Y'CbCr 4:2:0 by definition (RFC 6386;
RFC 9649 has no other layout): there is no 4:4:4 lossy WebP and no WebP of more than 8 bits, whatever the encoder.

`SharpYuv` makes lossy output choose its Y'CbCr planes for the decoder: the encoder simulates the bilinear chroma
upsampling and the BT.601 conversion of the decoders (libwebp, browsers, this library) and corrects the chroma and luma
samples in four passes, so that saturated edges and colored text keep sharper luminance. The stream is an ordinary VP8
stream. It is off by default: measured on four photographs at qualities 30 to 100, it gives 3 to 16% smaller files at
equal PSNR, but from 5% smaller to 4% larger ones at equal SSIMULACRA 2 and Butteraugli; on saturated colored stripes,
its quality 30 beats every quality of the plain conversion on all three metrics, for 15 to 126% more bytes at equal
quality setting. Encoding takes about a fifth longer at the default effort, relatively more at the lower ones, with about
440 bytes of working memory per column of the frame, whatever its height.

At effort 2 and above, lossy encoding tries 4x4 luma prediction. The modes are stored in the VP8 first partition, at
most 524,287 bytes. When they do not fit, which only happens for very large detailed images (photographs of about 40
megapixels and more at high quality), the frame is encoded once more with a budget for the mode bits: the macroblocks where 4x4 prediction gains
least switch to cheaper modes, spread over the whole image. The quantizer stays the same, so the decoded quality
decreases gradually with the image size instead of dropping at a threshold, and every size up to 16,383 x 16,383 fits.

The managed encoder makes its own prediction and entropy-coding decisions. From effort 3, lossless output compares
transform choices (color table, prediction of the color indexes, predictor tile sizes, subtraction of green, no
predictor) by encoding some of them quickly without storing them (each one is chosen from the sizes of the first ones), and codes
regions with different statistics with their own prefix codes (a spatial entropy image); from effort 5 it also chooses its backward references by their estimated cost.
Measured against FFmpeg 9.1 (libwebp) on the 14 images described below, effort 9 gives files 2% smaller on average than
its slowest setting (`-compression_level 6 -quality 100`) in about a tenth of the time, and the default effort files 1%
smaller, in about the time of FFmpeg's default or less. On 11 screenshots, charts and text renderings, effort 9 gives
the same size on average. Lossy output gives smooth macroblocks a finer quantizer than textured ones (from effort 1),
tries more prediction modes at efforts 2, 4, 6 and 8, and chooses the coefficients by their rate-distortion cost
(trellis quantization) from effort 6. It uses one token partition. It is not libwebp, and its `Quality` scale is not
`cwebp -q`. Measured against FFmpeg 9.1 (libwebp) at its slowest setting (`-compression_level 6`) on 14 photographs and
graphics, effort 9 takes about the same time, and its files are on average 4% smaller at equal PSNR, 2% smaller at equal
SSIM and 1% smaller at equal SSIMULACRA 2; the default effort takes about the time of FFmpeg's default, for files of the
same size. The same decoded quality needs a higher `Quality` here:

| `cwebp -q` | 10 | 25 | 50 | 75 | 90 | 95 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `Quality` of equal SSIM | 45 | 58 | 73 | 81 | 94 | 97 |

These are averages: the correspondence varies with the content, and no comparison is guaranteed for a given image.
Compare representative images at matched decoded quality for a lossy size comparison.

Hidden colors cost almost nothing in lossy output: the fully transparent areas are filled with one value that the
prediction reproduces. The alpha filter (none, horizontal, vertical or gradient) is the one whose lossless stream is
smallest.

Lossless encoding works on one frame at a time. Its working memory counts against `MaxLiveAllocationBytes`: a copy of
the frame (4 bytes per pixel), the hash chains of the LZ77 parse (4 bytes per pixel, released before the output is
written), the recorded parse (at most 2 bytes per pixel), from effort 5 another parse (4 bytes per pixel), the symbols
of the tiles of the entropy image (about 6 bytes per pixel for a photograph, not held with the second parse), and the
compressed stream, whose buffer doubles as it grows. Comparing the transform choices (effort 3 and above) works on a
copy of the frame, or of a sample of about a quarter of it for frames larger than 65,536 pixels (262,144 from effort 8).
That is about 16 bytes per pixel, more for images that hardly compress. Effort 9 adds a second copy of the frame and
keeps two streams to pick the smaller one. A 16,384 x 16,384 image needs more than the default 512 MiB: raise the limit
to encode images of that size.

Lossy encoding needs less: about 5.5 bytes per pixel while it converts the pixels (the frame, and its Y'CbCr planes),
then about 6.2 (the planes, the quantized coefficients and the modes of the macroblocks), the pixels being released in
between. The default 512 MiB encodes opaque images of about 80 megapixels. A frame with transparent pixels also needs
the memory of the lossless encoder for its alpha plane, before its colors: about 9 bytes per pixel and more for a
detailed plane, which is about 45 megapixels at most by default.

A still image streams to any destination. An animation (several frames, animation settings, or a writer without
`ExpectedFrameCount = 1`) declares its size before its frames, and RFC 9649 has no way to leave it unknown: on a
**seekable** destination, frames are written as they come and the RIFF size and alpha flag are patched at the end; on a
non-seekable stream, the writer keeps the whole file in memory (counted against `MaxLiveAllocationBytes`, at most 2 GiB),
patches it there and writes it at completion, so an aborted output writes nothing. Path outputs are always seekable and
atomic.
Durations are rounded to the nearest millisecond by default (`DurationRounding`), and the loop count holds 1 to 65,535
plays or infinite.

`WebPEncoder.OptimizeFrames` writes the frames of an animation after the first one as the region of the pixels that
differ from the canvas they are drawn on, grown to even coordinates (WebP frame offsets are even), with the disposal of the
previous frame ("do not dispose" or "dispose to the background color", transparent black; patched into the previous frame)
that gives the smallest region. The region is alpha-blended, its unchanged pixels fully
transparent, when every pixel that changes is opaque and some do not change; otherwise it replaces the canvas ("do not
blend"), which reproduces translucent pixels and the colors of transparent pixels (the blending of decoders rounds
translucent pixels). A frame equal to the previous one is a 1x1 frame. Lossless output shows the same frames as full
frames; lossy output (and `NearLossless`) compresses only the region, so a pixel that does not change keeps the decoded
color of the frame that drew it. Every frame has the `Compression` of the encoder. The encoder keeps a copy of the
displayed frame (4 bytes per pixel).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveWebp;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveWebP(string photoPath, string webpPath, string animatedPath, string animatedWebPPath)
{
    using (var photo = Image.Load(photoPath))
    {
        photo.Save(webpPath, new WebPEncoder
        {
            Compression = WebPCompression.Lossy,
            Quality = 80, // 0-100: size versus fidelity
            Effort = 6,   // 0-9: encoding time versus size
            AllowBitDepthReduction = true, // 16-bit sources are written with 8 bits
        });
    }

    // Every sample is kept, including the colors of fully transparent pixels. An animation written to a seekable
    // destination (a path, a FileStream or a MemoryStream) streams its frames and patches the file size at the end.
    using var animation = Image.Load(animatedPath);
    animation.Save(animatedWebPPath, new WebPEncoder { Compression = WebPCompression.Lossless });
}
```
<!-- endref -->

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveWebpOptions;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveWebPWithOptions(string chartPath, string chartWebPPath, string sixteenBitPath, string gradientWebPPath, string animatedPath, Stream responseStream)
{
    using (var chart = Image.Load(chartPath))
    {
        chart.Save(chartWebPPath, new WebPEncoder
        {
            Compression = WebPCompression.Lossy,
            Quality = 85,
            SharpYuv = true, // planes chosen for the chroma upsampling of the decoder: sharper colored edges and text
        });
    }

    using (var gradient = Image.Load(sixteenBitPath))
    {
        gradient.Save(gradientWebPPath, new WebPEncoder
        {
            AllowBitDepthReduction = true,  // WebP stores 8-bit samples only
            DitherBitDepthReduction = true, // error diffusion instead of rounding: no bands in smooth gradients
        });
    }

    // A non-seekable stream (an HTTP response) receives the whole animation at the end: it is kept in memory until then
    using var animation = Image.Load(animatedPath);
    animation.Save(responseStream, new WebPEncoder());
}
```
<!-- endref -->

Decoding: lossless images decode exactly; lossy images decode to the exact VP8 reconstruction (RFC 6386) converted to RGB
with a documented BT.601 contract and centered bilinear chroma upsampling (within one unit of libwebp). Still images
without alpha load as `Rgb24`, others and every animation as `Rgba32`. Animation frames are full-canvas displayed images
(alpha blending with an exact OVER contract, mixed lossy and lossless frames, exact millisecond durations); disposed areas
become transparent black and the `ANIM` background color is never painted. The container walker buffers one image's
payloads at most, skips unknown chunks, and charges the canvas to the limits before any image. ICC (RGB profiles), EXIF
and XMP are read from and written to extended files; text and resolution have no WebP chunk. A metadata chunk whose
payload is larger than what is left of `MaxMetadataBytes` fails with `ImageResourceLimitException` before it is buffered,
even when it would be skipped as invalid; repeated chunks are skipped without being buffered. VP8 interframes and hidden
frames are not supported.

### QOI

QOI is a small lossless format for one 8-bit RGB or RGBA still image. `QoiEncoder`
keeps every 8-bit sample, including the colors of fully transparent pixels; pixel formats with alpha are written with 4
channels, the others with 3 (gray as RGB), and 16-bit images need `AllowBitDepthReduction`. Its output is byte-identical to
the qoi.h reference encoder. QOI stores no metadata: ICC, EXIF, XMP, orientation, resolution and text follow
`MetadataHandling` (rejected by default). The header colorspace is written from `Metadata.TransferFunction` (`Strip`
writes 0) and decoded back into it. Encoding and decoding stream: the decoder keeps one row and consumes the input as it
arrives, the encoder writes bounded bands to any destination.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveQoi;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveQoi(string inputPath, string qoiPath, string linearQoiPath, string pngPath)
{
    using var image = Image.Load(inputPath);
    var frame = image.Frames[0]; // QOI stores one still image
    frame.Save(qoiPath, new QoiEncoder { AllowBitDepthReduction = true });

    // A QOI colorspace of 1 (linear samples) is reported as a label, never applied: other formats cannot store it, so
    // saving the pixels elsewhere requires an explicit decision instead of silently relabeling them as sRGB
    using var linear = Image.Load(linearQoiPath);
    if (linear.Metadata.TransferFunction == ColorTransferFunction.Linear)
    {
        linear.Save(pngPath, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
    }
}
```
<!-- endref -->

Decoding: 3-channel files load as `Rgb24`, 4-channel files as `Rgba32`. The channel count is informative: the chunks of a
3-channel file can encode alpha, which a load as `Rgba32` (or another format with alpha) keeps. An untyped load, or a load
in a format without alpha, rejects the pixels that are not opaque with `UnsupportedImageFeatureException`
(`Alpha removal`), unless `PixelConversionOptions.BackgroundColor` flattens them; `Identify` reports
`MayHaveTransparency` for every file.
Every chunk form is supported, runs may cross rows, and bytes after the end marker are not read. Zero dimensions, other
channel counts or colorspaces, a run past the last pixel, a missing end marker and truncation are
`InvalidImageContentException`; dimensions above 2^31 - 1 or the configured limits are `ImageResourceLimitException`
before any allocation.

### BMP

BMP, TGA and Netpbm are uncompressed (or run-length) formats for desktop interchange
(BMP), asset pipelines (TGA) and tooling fixtures (Netpbm). Each stores one still image, and each encoder makes its
format-specific choices explicit.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveAssetFormats;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveAssetFormats(string inputPath, string bmpPath, string tgaPath, string pnmPath)
{
    using var image = Image.Load(inputPath);
    var frame = image.Frames[0]; // BMP, TGA and Netpbm store one still image

    // BMP: 32-bit with an explicit alpha mask for pixel formats with alpha, 24-bit otherwise. Forcing 24-bit discards
    // alpha, so it needs a background color.
    frame.Save(bmpPath, new BmpEncoder { PixelLayout = BmpPixelLayout.Bgr24, BackgroundColor = new Rgba64(65535, 65535, 65535), AllowBitDepthReduction = true });

    // TGA: run-length packets are lossless and usually smaller on graphic content
    frame.Save(tgaPath, new TgaEncoder { Compression = TgaCompression.RunLength, AllowBitDepthReduction = true });

    // Netpbm: the variant follows the pixel format (PGM, PPM, or PAM when the pixels have alpha), and MAXVAL follows
    // the precision, so 16-bit images keep every bit. A portable bitmap (PBM) is only written on request, with
    // PnmPixelLayout.Bitmap, and only from black and white pixels.
    frame.Save(pnmPath, new PnmEncoder());
}
```
<!-- endref -->

The BMP encoder never picks a lossy layout by itself: `BmpPixelLayout.Auto` is 24-bit or 32-bit. The indexed layouts
(`Indexed1`, `Indexed4`, `Indexed8`) store the colors of the image exactly when its palette can hold them, and reject
the image otherwise unless `AllowColorReduction` is set, which reduces the colors as `BmpEncoder.Quantization` says (the
quantizer of [`Quantize`](#color-reduction), or a fixed palette); `Indexed4` and `Indexed8` can be run-length encoded.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveBmpIndexed;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveIndexedBmp(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);
    var frame = image.Frames[0];

    // 8-bit indexes, run-length encoded (BI_RLE8). The palette holds the colors of the frame exactly when there are at
    // most 256 of them; AllowColorReduction accepts a deterministic palette for the other frames, here with dithering.
    // A BMP palette has no alpha, so non-opaque pixels need a background color.
    frame.Save(outputPath, new BmpEncoder
    {
        PixelLayout = BmpPixelLayout.Indexed8,
        Compression = BmpCompression.RunLength,
        AllowColorReduction = true,
        Quantization = new QuantizeOptions { Dithering = DitheringMode.FloydSteinberg },
        BackgroundColor = new Rgba64(65535, 65535, 65535),
        AllowBitDepthReduction = true,
    });
}
```
<!-- endref -->

| Feature | Decoding | Encoding |
| --- | --- | --- |
| DIB headers | `BITMAPINFOHEADER` and the V2, V3, V4 and V5 headers; the OS/2 1.x `BITMAPCOREHEADER` (12 bytes, 16-bit dimensions, three-byte palette entries, a palette that may end early at `bfOffBits`) and the OS/2 2.x `BITMAPCOREHEADER2` (16 to 64 bytes: the fields a short header leaves out are zero; the lengths 40, 52 and 56 are read as Windows headers). Other lengths and inconsistent headers are `InvalidImageContentException` | `BITMAPINFOHEADER`, or `BITMAPV4HEADER` (`LCS_sRGB`) for 32-bit output, or `BITMAPV5HEADER` (`PROFILE_EMBEDDED`) when an ICC profile is written; OS/2 headers are never written |
| Layouts | 1/2/4/8-bit indexed (2 bits is the four-color layout of Windows CE, which Apple ImageIO reads and FFmpeg, ImageMagick and Pillow reject; partial palettes, indexes outside the palette rejected), 16-bit (5-5-5), 24-bit BGR, 32-bit BGRX | `BmpPixelLayout`: 24-bit `BI_RGB` or 32-bit `BI_BITFIELDS` by default (`Auto`); `Indexed1`, `Indexed4`, `Indexed8` (the palette stores only the colors used, `biClrUsed`); `Bgr565` (`BI_BITFIELDS`) and `Bgr555` (`BI_RGB`), which need `AllowBitDepthReduction` |
| Indexed output | | Exact when the image has at most `min(Quantization.MaxColors, 2^bits)` colors, or only colors of `Quantization.Palette` (whose entries that are not opaque are composited over `BackgroundColor`); otherwise `UnsupportedImageFeatureException` unless `AllowColorReduction`, which builds a deterministic median-cut palette (or takes the fixed one) and maps each pixel to its nearest entry, with the optional `Quantization.Dithering` (from the top row down, whatever the row order). `BmpEncoder.MaxColors`, `BmpEncoder.Dithering` and `BmpDithering` are obsolete aliases. Needs one byte per pixel of working memory |
| Bit fields (`BI_BITFIELDS`, `BI_ALPHABITFIELDS`) | 16 and 32 bits, contiguous masks, expanded with `round(value * 255 / (2^n - 1))`. A layout with a channel wider than 8 bits (10-10-10-2) loads as `Rgb48`, or `Rgba64` with an alpha mask, every channel expanded with `round(value * 65535 / (2^n - 1))`, so the largest value of a channel is its full value (ImageMagick and Apple ImageIO left-justify the samples instead: a 10-bit 1023 is 65472 for them, and a 2-bit alpha of 3 is 0.75); such a layout is not supported in an icon payload, which decodes to `Rgba32` | Explicit BGRA masks for 32-bit output, 5-6-5 masks after the header for `Bgr565`; samples are reduced with `round(value * (2^n - 1) / 255)` |
| Alpha | Only a declared alpha mask is transparency: the fourth byte of a 32-bit `BI_RGB` payload is unspecified padding, so such a file loads as opaque `Rgb24` | `BmpPixelLayout.Auto` writes 32-bit with an explicit alpha mask for pixel formats with alpha; every other layout discards alpha and needs `BackgroundColor` as soon as a pixel is not opaque |
| Rows | Padded to four bytes, bottom-up or top-down; bytes after the last row are not read | Padded to four bytes, bottom-up by default (read from the frame in reverse, no seeking) or top-down (`BmpRowOrder.TopDown`, a negative `biHeight`) |
| Compression | `BI_RLE8`, `BI_RLE4` and the OS/2 2.x `BCA_RLE24`: encoded runs, absolute runs, deltas, end of line and end of bitmap. The pixels a stream skips are palette index 0 (black for RLE24), never transparency. The stream is read strictly: a run past the end of its row, a delta outside the canvas, data after the last row, a missing end-of-bitmap marker, a bit count that does not match and top-down rows are `InvalidImageContentException`; bytes after the end-of-bitmap marker are not read. Embedded JPEG/PNG payloads and OS/2 Huffman 1D are `UnsupportedImageFeatureException` | `BmpCompression.RunLength`: `BI_RLE8` for `Indexed8`, `BI_RLE4` for `Indexed4` (bottom-up only; any other combination is an `ArgumentException`). Lossless; every pixel is stored (no delta), runs never cross a row, and the declared sizes are exact without seeking. It can be larger than uncompressed output |
| Metadata | Resolution (`biXPelsPerMeter`/`biYPelsPerMeter`, and the OS/2 2.x resolution when its unit is metric); the embedded ICC profile of a `BITMAPV5HEADER` (`PROFILE_EMBEDDED`), at `bV5ProfileData` bytes from the header, between the palette and the pixel data or after the pixel data, read by the full scan and the decoding (the header walk stops before it); a profile that overlaps the headers, the palette or the pixel data is `InvalidImageContentException`, one that is not an RGB profile is not adopted. Linked profiles (`PROFILE_LINKED`) and the V4/V5 color-space fields are not read: the endpoints and the gammas of `LCS_CALIBRATED_RGB` are ignored, as Chromium, WebKit, Windows and ImageMagick ignore them, and the samples are read as sRGB | Resolution, and an RGB ICC profile after the pixel data, with a `BITMAPV5HEADER` (perceptual intent); everything else follows `MetadataHandling` |

### TGA

TGA has no signature, so it is recognized from a strictly plausible 18-byte header
and checked last; give `DetectFormat` 18 bytes (`Image.FormatDetectionPrefixLength`).

The TGA 2.0 footer is the last 26 bytes of the file and locates the extension area, so a TGA is read to the end of its
input: a stream is consumed to its end (nothing can follow a TGA on the same stream), and the bytes after the image data
are not kept, only the last ones and at most 2 bits for each of the others, bounded by `MaxEncodedBytes` and
`MaxLiveAllocationBytes`. When the file ends with a footer, the
extension area it locates must lie between the image data and the footer and hold its 495 bytes
(`InvalidImageContentException` otherwise), and its attributes type is read: premultiplied alpha (type 4) for an image
with declared alpha bits is `UnsupportedImageFeatureException`, because pixels are stored with straight alpha and are never
divided by it. No other attributes type changes anything: the image descriptor alone decides the alpha channel, before
the first pixel is read. The developer area is application data and is not interpreted. `Identify` in `Header` mode stops
after the header and never sees the trailer.

A file without a footer is a TGA 1.0 file, whose trailing bytes mean nothing. A file cut anywhere after its image data
is therefore a valid TGA 1.0 file with the same pixels: truncation is only detected before the end of the image data.

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Image types | Uncompressed and run-length true-color, grayscale and color-mapped | True-color and grayscale; color-mapped output is never written |
| Depths | 15/16-bit `A1 R5 G5 B5`, 24-bit BGR, 32-bit BGRA, 8-bit grayscale, 16-bit grayscale (an 8-bit gray sample and an 8-bit attribute, never a 16-bit luminance), 8-bit and 16-bit little-endian indexes with 15/16/24/32-bit map entries | 8-bit grayscale, 24-bit BGR, 32-bit BGRA; 15/16-bit output is never written |
| Color map | Up to 65,535 entries, charged to `MaxLiveAllocationBytes` while decoding; the first-entry offset is honored; an index outside the stored map is `InvalidImageContentException` | Never written |
| Run-length packets | Packets of 1 to 128 pixels, crossing scan lines accepted; a packet past the last pixel is `InvalidImageContentException` | `TgaCompression.RunLength`: runs of two or more identical neighbours, never crossing a scan line |
| Orientation | Both origin bits are resolved to the displayed image | Origin at the bottom left |
| Alpha | The descriptor's alpha-bit count is authoritative: a 32-bit payload with 0 alpha bits has an unspecified fourth byte, which is discarded, and so is the attribute byte of a 16-bit grayscale pixel (the image is `Gray8`); with 8 alpha bits, 16-bit grayscale is gray and alpha, decoded to `La16` (`ImageColorModel.GrayscaleAlpha`); premultiplied alpha (attributes type 4 of the extension area) is rejected | 8 declared alpha bits for pixel formats with alpha, straight alpha, no extension area |
| Identification field, TGA 2.0 trailer | Skipped / the footer and the extension area are validated, the developer area is not interpreted | No identification field, a TGA 2.0 footer with zero offsets; at most 65,535 pixels per side, no metadata |

### Netpbm: PBM, PGM, PPM and PAM

`MAXVAL` up to 255 gives 8-bit samples, above it 16-bit, normalized with
`round(value * targetMax / MAXVAL)`. `Image.Load` reads the first image of a concatenation, and never reports an
animation; `ImageCollection.Load` gives every image of the concatenation as a page (see
[Pages and representations](#pages-and-representations)).

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Magic numbers | `P1` to `P6` (plain and binary PBM, PGM, PPM) and `P7` (PAM) | `P5`/`P6` (binary) or `P2`/`P3` (plain, `PnmEncoding.Plain`), and `P7` for pixel formats with alpha: the variant follows the pixel format. `P4`, or `P1` when plain, only with `PnmPixelLayout.Bitmap`. An encoder never looks at the extension; `Save(path)` without an encoder maps `.pbm` to `PnmPixelLayout.Bitmap` |
| Header | White space and `#` comments between tokens, exactly one white-space byte before a binary raster, `ENDHDR` for PAM; bounded at 65,536 bytes; illegal values are `InvalidImageContentException`. A comment does not include the line feed or carriage return that ends it: a comment right after the digits of a token (`255#comment`) ends the token, and a binary raster starts after that line feed or carriage return | — |
| Tuple types | `BLACKANDWHITE`, `GRAYSCALE`, `RGB` and their `_ALPHA` forms (the values of several `TUPLTYPE` lines are joined with a space, as the PAM specification defines); the others, and a header without `TUPLTYPE` (whose samples have no meaning: `DEPTH` is never used to guess one), are `UnsupportedImageFeatureException` | `RGB_ALPHA` for pixel formats with alpha |
| Samples | 8 or 16 bits (big-endian); a sample above `MAXVAL` is `InvalidImageContentException`; a set PBM bit is black, while a PAM `BLACKANDWHITE` sample is an intensity | `MAXVAL` 255 or 65,535, so the output is always lossless (no bit-depth setting). A portable bitmap is lossless too: one bit per pixel, a set bit is black, and a pixel that is not exactly black or white (once composited over `BackgroundColor`) is `UnsupportedImageFeatureException` (binarize the image first with `Threshold`, see [Binarization](#binarization)); it is read back as `Gray8` with one bit per component |
| Plain rasters | Decimal samples with comments allowed; a prefix of a plain raster can be a complete raster with a smaller last sample, so truncation is not detectable there | Lines within 70 characters; PAM has no plain form, so alpha then needs `BackgroundColor`, as it does for a portable bitmap. A plain portable bitmap has one digit per pixel, without separators |
| Color | The files do not say what their samples measure. `ImageConfiguration.PnmDecoding` does: with `PnmColorInterpretation.Srgb` (the default) the image has no color description, with `Bt709` it has the CICP description (1, 1, 0, full range), and with `Linear` it is labeled `ColorTransferFunction.Linear`. Only the label changes, never the samples. Bitmaps (PBM and `BLACKANDWHITE` tuples) have no label | `PnmEncoder.ColorInterpretation` (`Srgb` by default) is the description the image must have: any other one follows `MetadataHandling`, and the samples are written as they are. A portable bitmap ignores it |
| Metadata | Netpbm stores none | Follows `MetadataHandling` |

The PGM and PPM specifications define BT.709 samples, and name sRGB and linear-light samples as common variants. `Srgb` is
the default because the programs in use read the samples so (ImageMagick and Apple ImageIO do), and because an image
labeled BT.709 cannot be saved in the formats that do not store the label (JPEG, for example) without discarding it.

### TIFF and BigTIFF

Use `ImageCollection` for multi-page documents (see
[Pages and representations](#pages-and-representations)); `Image.Load` reads the first page and `Image.Save` writes one.
By default `TiffEncoder` writes a sample layout that follows the pixel format losslessly (floating-point pixels as 32-bit
floating-point samples), and its bilevel and palette layouts store a page exactly or reject it, which is why it has
neither a background color, nor a bit-depth switch, nor a color reduction. Only `TiffCompression.Jpeg` is lossy. **It needs a seekable destination**, because a directory stores
the offsets of the strips or tiles it describes, except for a document of one uncompressed page
(`TiffCompression.None`): the lengths of its strips are known up front, so its directory is written before them and the
file is written forward only.

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Container | Classic TIFF and BigTIFF (64-bit offsets), both byte orders, IFD chains with checked offsets, cycle and overlap rejection, page count bounded by `MaxFrames` | Classic or BigTIFF (`TiffEncoder.BigTiff`), little- or big-endian (`BigEndian`). The directories and the values that do not fit in them start at even offsets, as TIFF 6.0 requires, and at multiples of 8 in a BigTIFF; the blocks are not aligned |
| Samples | Unsigned integers: grayscale of 1, 2, 4, 8 or 16 bits and RGB of 8 or 16 bits, with an optional alpha sample at 8 and 16 bits → `Gray8`/`Gray16`/`La16`/`La32`/`Rgb24`/`Rgb48`/`Rgba32`/`Rgba64` (grayscale samples of 1, 2 and 4 bits are scaled exactly to `Gray8`) | `TiffPixelLayout.Auto` (the default) follows the pixel format losslessly: gray formats → gray, `La16`/`La32` (and `A8`, as black) → gray with alpha, `Rgb24`/`Rgb48` → RGB 8/16, the other formats with alpha → RGBA; nothing is quantized and alpha is never dropped |
| Signed samples (`SampleFormat` 2) | Grayscale (`BlackIsZero` or `WhiteIsZero`) and RGB of 8 or 16 bits, with an optional alpha sample, loaded as the unsigned samples of the same width that are larger by half of the range: `-2^(n-1)` → 0, 0 → `2^(n-1)`, `2^(n-1) - 1` → `2^n - 1` (a signed 16-bit sample `v` is the `Gray16` value `v + 32768`), exactly, the alpha sample too; the page is then read like an unsigned one (`ImageInfo` does not tell them apart) | Not written |
| Floating-point samples (`SampleFormat` 3) | `BlackIsZero` grayscale and RGB of 16 (half precision), 24 and 32 bits, with an optional alpha sample → `RgbaHalf` (16 bits) or `RgbaFloat` (24 and 32 bits), and `GrayHalf`, `LaHalf`, `GrayFloat` or `LaFloat` for grayscale, every value kept (signed zeros, subnormal numbers, infinities, not-a-number values and their payloads); a page without alpha is opaque. A 24-bit number has 1 sign bit, 7 exponent bits (bias 63) and 16 fraction bits, which a `float` holds exactly. The samples are linear light (`ColorTransferFunction.Linear`) unless an ICC profile describes them; `ImageInfo.BitsPerComponent` is 16, 24 or 32 | `RgbaFloat` and `RgbaHalf` pixels with `TiffPixelLayout.Auto` and any compression but JPEG: 32-bit floats, exactly, in the fewest samples that hold the page (one gray sample when the three colors of every pixel are the same number and no ICC profile is written, no alpha sample when every alpha is exactly 1). The pixels must be labeled linear light (the label of a new floating-point image) or described by an ICC profile: other pixels follow `MetadataHandling`, since a floating-point page without profile is read as linear light |
| Photometric interpretation | `WhiteIsZero`, `BlackIsZero`, `RGB`, palette color, CMYK (separated) and YCbCr | `BlackIsZero` and `RGB`; `WhiteIsZero` for the bilevel layout, palette color for the palette layout, YCbCr for JPEG compression |
| Bilevel | One bit per pixel, most or least significant bit first (`FillOrder` 1 or 2) → `Gray8`, reported with 1 bit per component | `TiffPixelLayout.Bilevel`: every pixel must be opaque and exactly black or exactly white, whatever the pixel format (never thresholded nor dithered: binarize the page first with `Threshold`, see [Binarization](#binarization)) |
| Palette | Indexes of 1, 2, 4 or 8 bits → `Rgb24`. The entries of a `ColorMap` are 16-bit values: they are 8-bit colors when they are all multiples of 257 or all multiples of 256 (the two ways writers store an 8-bit color); otherwise the page is `Rgba64`, with the entries as they are | `TiffPixelLayout.Indexed`: 8-bit indexes into a sorted `ColorMap` of the colors of the page, at most 256 (never reduced); every pixel must be opaque; the colors of a 16-bit pixel format keep their 16 bits |
| CMYK | 8 or 16 bits, with an optional alpha sample: loaded as `Cmyk32` or `Cmyk64` pixels without alpha (`Image.Load<Cmyk32>`), or converted to RGB with `CmykConversion` (see [Color management](#color-management)), which a page with alpha needs; `Identify` reports `ImageColorModel.Cmyk` and the CMYK profile | `Cmyk32` and `Cmyk64` pixels, with the lossless compressions |
| YCbCr | 8 bits, one chroma sample for 1, 2 or 4 pixels in each direction, `YCbCrCoefficients` and `ReferenceBlackWhite` applied → `Rgb24`; 8 to 16 bits with JPEG compression | Only as the samples of JPEG compression |
| L\*a\*b\* | `CIELab` (8 or 16 bits: signed a\* and b\*, in 1/256 units for 16 bits), 8-bit `ICCLab` (a\* and b\* offset by 128) and `ITULab` (8 or 16 bits, uncompressed or lossless, or JPEG-compressed with the samples in the components of the datastream: each sample a linear encoding of the range of its component in the `Decode` tag, by default the ones of ITU-T T.42: 0 to 100 for L\*, about -85 to 85 for a\* and -75 to 125 for b\*, whose zero is exactly the sample 128 and 96 of 8 bits, 32768 and 24576 of 16 bits), with an optional alpha sample; pages of the lightness only have neutral colors (a\* and b\* are 0): loaded only with `CieLabConversion`, by a conversion from the white point of the page (`WhitePoint`, D50 by default) to an RGB profile → `Rgb24`, `Rgba32`, `Rgb48` or `Rgba64`; `Identify` reports `ImageColorModel.CieLab` | Not written |
| Alpha | Only unassociated (straight) extra samples are alpha | Always unassociated |
| Compression | None, Deflate, LZW, PackBits, CCITT modified Huffman, Group 3 (one and two dimensions, with or without fill bits) and Group 4, JPEG (TIFF Technical Note 2, with or without `JPEGTables`: DCT-based datastreams of 8-bit or 12-bit samples, lossless ones of 8-bit to 16-bit samples), old-style JPEG (compression 6, baseline 8-bit samples and extended 12-bit ones), and JPEG 2000 (compression 34712: a codestream or a JP2 file in each strip or tile, samples of 8 or 16 bits, the high-throughput block coder included) | `TiffCompression.None`, `Deflate` (the default), `Lzw`, `PackBits`, `CcittModifiedHuffman`, `CcittGroup3` and `CcittGroup4` (bilevel layout only), `Jpeg` (lossy: `JpegQuality`, `JpegChromaSubsampling`) |
| Predictor | With LZW and Deflate: none, horizontal differencing (integer samples of 8 and 16 bits) and the floating-point predictor of TIFF Technical Note 3 (floating-point samples). The predictor is a part of these two compressions: the `Predictor` tag of a page with another compression is ignored, as libtiff and Apple ImageIO do | The floating-point predictor for floating-point samples compressed with Deflate or LZW; horizontal differencing of the 8- and 16-bit integer samples with `TiffEncoder.Predictor = TiffPredictor.HorizontalDifferencing` (Deflate or LZW, `TiffPixelLayout.Auto`: photographs, gradients and screenshots usually get smaller, noise may not); no predictor otherwise (the default) |
| Layout | Strips and tiles; chunky samples, and separate planes (`PlanarConfiguration` 2) of grayscale with alpha, RGB, RGBA, CMYK and L\*a\*b\* data, and of YCbCr data (not JPEG-compressed; the blocks of the chroma planes of subsampled data hold one sample for each `YCbCrSubSampling` group of the pixels of the luma blocks, replicated over the group), with every compression and predictor of the page (each plane is predicted on its own) | Strips (`TiffEncoder.RowsPerStrip`, or about 64 KiB of samples per strip), or tiles of `TileWidth` x `TileHeight` pixels (multiples of 16; the tiles of the right and bottom edges are padded with zero samples); a JPEG page is one strip; chunky samples, or separate planes (`TiffEncoder.SeparatePlanes`, `PlanarConfiguration` 2: the strips or tiles of each plane in turn, each plane predicted and compressed on its own) with every layout and compression but JPEG; a page of one sample is written as chunky (one plane is the same data either way) |
| Region decoding | `ImageDecodeOptions.Region`: only the strips or the tiles that the area meets are read and decompressed (each one whole, its compressed data included), and the rows of tiles are assembled in a band as wide as the tiles of the area; only the columns of the area are expanded, from the byte that holds its first pixel. The pixels are those of a full decode, cropped; the other blocks are not read, so their errors are not reported. A page of an `ImageCollection` takes the same option. A page without reduced-resolution images is only decoded at full resolution: a `ScaleDenominator` above 1 is rejected, `TargetSize` gives the full resolution | n/a |
| Reduced resolution (pyramids) | `ImageDecodeOptions.TargetSize` and `ScaleDenominator` read a reduced-resolution image of the first page instead of the page: an image of its `SubIFDs` (tag 330), or an image that follows it in the chain of directories (until the first one that is not a reduced-resolution image), marked by `NewSubfileType` bit 0 (or `SubfileType` 2) and not bit 2 (transparency mask), whose size is the size of the page divided by a power of two (each dimension rounded down or up) and whose pixel format, color model and alpha are those of the page. `TargetSize` takes the smallest one that is still at least the target, `ScaleDenominator` the one of that scale (`UnsupportedImageFeatureException` otherwise). The image has the size of the reduced-resolution image and the metadata of the page (the metadata of the reduced-resolution images is neither read nor charged to `MaxMetadataBytes`); a `Region`, in pixels of the page, is divided by the scale (rounded outward). Images whose directory cannot be read or resolved are ignored; a used image whose data are damaged fails like a page. `Identify` reports the size of the page; an `ImageCollection` lists every image and decodes it at full resolution | n/a |
| Metadata | Resolution, orientation (reported, never applied), ICC profile, XMP | The same four, following `MetadataHandling`; EXIF and text entries are not written |
| Memory | One strip or one row of tiles at a time (a JPEG strip is decoded row by row, like a JPEG file); the strips or tiles of the planes of one place of a planar page are decoded one after the other and interleaved into the rows of whole pixels of that strip or row of tiles; one page of a large document reads only the bytes its structure points at | One strip at a time, whatever the size of the page or the number of pages, or one tile and the rows of its row of tiles; a JPEG page costs what a JPEG file costs |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the LZW, Deflate and CCITT strips and tiles of a page of at least 65,536 pixels are decompressed by up to that many workers, one block each at a time, and written in their order: the pixels and the errors are those of one worker (the error of the first block that fails). Each worker holds one block (its rows, its working memory and its compressed bytes when they are copied), charged to `MaxLiveAllocationBytes`; fewer workers are used when the limit cannot hold them, so a limit fails as with one worker. Uncompressed and PackBits blocks cost about what copying them costs and are decoded by one worker, and so are JPEG and JPEG 2000 blocks. With 8 workers, a 3840x2160 RGB page of LZW strips or tiles decodes about 2 times faster on an Apple M5 Pro | LZW and Deflate strips or tiles of such a page are compressed by up to that many workers (the configuration of the saved image), one block each at a time, and appended in order: the file is byte-identical to the one of one worker. Each worker holds a block and its compressed bytes, charged to `MaxLiveAllocationBytes`. With 8 to 16 workers, a 3840x2160 RGB page is compressed 2 to 4 times faster with LZW or Deflate on an Apple M5 Pro |

- **Compressed data is never repaired.** The decompressed size of a strip or a tile is known before it is read: a block
  that produces fewer bytes, an LZW code the table does not hold, a fax code that does not exist, a fax row that is too
  long or too short, and a JPEG datastream whose frame is not the one of its strip are `InvalidImageContentException`,
  never a page completed with white or with garbage. The bytes a block produces beyond its size are not read, and no
  more compressed bytes are read than a block of its size can need (16 times its size, and room for the tables of a
  JPEG datastream), whatever its byte count declares: many blocks that point at the same bytes cost no more than
  their pixels.
- **Malformed directories.** `BitsPerSample` values in another number than the samples, more `SampleFormat` values than
  samples (fewer are accepted when they agree), byte counts in another number than the strips or tiles, missing byte
  counts and an uncompressed block shorter than its rows are `InvalidImageContentException`. The lenient decoding reads some of them the way libtiff, Pillow and
  Apple ImageIO all do (see [Lenient decoding](#lenient-decoding)); the ones they disagree on stay rejected: two
  `BitsPerSample` values for three samples, fewer byte counts than blocks, several strips or tiles without byte counts,
  a short tile, a short strip among several, and compressed blocks without byte counts (their length is not given by
  their rows).
- **CCITT.** A white run is the sample 0, and `PhotometricInterpretation` says what 0 displays as, as for any bilevel
  data. The encoder writes `WhiteIsZero` pages; Group 3 is written in one dimension, with an end-of-line code before
  each row and no fill bits, and Group 4 strips end with the end-of-facsimile-block sequence.
- **JPEG.** A strip or a tile is a JPEG datastream, decoded by the JPEG decoder of the library with everything it
  supports ([JPEG](#jpeg): baseline, extended sequential and progressive frames, Huffman or
  arithmetic coded, lossless frames, any integral sampling) and written by
  its encoder. `BitsPerSample` is the precision of the datastreams: 8 bits, 12 bits, or any number of bits from 8 to 16
  when they are lossless; a datastream of another precision than its page is `InvalidImageContentException`. Samples
  of more than 8 bits are scaled to 16 bits like the ones of a JPEG file, and the page loads as `Gray16` or `Rgb48`
  (`ImageInfo.BitsPerComponent` reports the precision); the `ReferenceBlackWhite` values of a YCbCr page are then the
  full range of its precision (0, 4095, 2048, 4095, 2048, 4095 for 12 bits, which is also the default). The photometric interpretation of the page says what the components are, whatever the datastream would
  mean as a JPEG file: YCbCr components are converted to RGB as in a JFIF file (the page must use the full-range ITU-R
  BT.601 samples of JFIF: other `YCbCrCoefficients` or `ReferenceBlackWhite` values are rejected), and grayscale, RGB and
  CMYK components are the stored samples. The frame of a datastream must be as wide as its strip or tile, hold at
  least the rows of the page it covers and at most the rows of a strip or tile. An encoded JPEG page is exactly what `JpegEncoder` writes with the same quality
  and subsampling and the baseline process, in one strip: at most 65,535 pixels per side, 8-bit samples, no alpha (a pixel that is not opaque is
  rejected).
- **YCbCr without JPEG** (uncompressed, Deflate, LZW or PackBits data units). With the luma coefficients of
  `YCbCrCoefficients` (ITU-R BT.601 by default) and the black and white pairs of `ReferenceBlackWhite`:
  `Y' = (Y - black) * 255 / (white - black)` and `C' = (C - black) * 127 / (white - black)` for each chroma sample, then
  `R = Y' + Cr' * (2 - 2 * LumaRed)`, `B = Y' + Cb' * (2 - 2 * LumaBlue)` and
  `G = (Y' - LumaBlue * B - LumaRed * R) / LumaGreen`, each rounded to the nearest integer (ties upward) and clamped, in
  double precision. `ReferenceBlackWhite` defaults to full range with chroma centered on 128 (0, 255, 128, 255, 128,
  255), the values writers of YCbCr data mean. Subsampled chroma is replicated, not interpolated: the specification
  defines no reconstruction filter. Other readers round the intermediate values differently and can differ by a few
  levels.
- **Old-style JPEG** (`Compression` 6, TIFF 6.0 section 22, which TIFF Technical Note 2 replaced). Its pages are read as
  libtiff reads them: each strip or tile is coded on its own (its DC predictions start from 0) and decoded as a JPEG
  datastream with the height of the block. The header of the datastreams is the beginning of the datastream at
  `JPEGInterchangeFormat`, up to its first start of scan (its frame must be as tall as the page or as a block), or is
  assembled from `JPEGQTables`, `JPEGDCTables`, `JPEGACTables`, `JPEGRestartInterval` and, for YCbCr data, the sampling
  factors of `YCbCrSubSampling`. A page without strip byte counts is the datastream of `JPEGInterchangeFormat`, of
  `JPEGInterchangeFormatLength` bytes. A block that starts with a start-of-image marker is a datastream of its own. The
  JPEG decoder converts YCbCr components as in a JFIF file, whatever `ReferenceBlackWhite` says, as libtiff does. Only
  the baseline process (`JPEGProc` 1) is read, with 8-bit samples or 12-bit ones (decoded scaled to 16 bits, like the
  12-bit samples of `Compression` 7); the frame of a datastream must have the precision of `BitsPerSample`.
- **L\*a\*b\*.** The colors are relative to the `WhitePoint` of the page, D50 when it has none (the default of Adobe's
  TIFF technical notes: TIFF 6.0 gives none), adapted to the D50 white of the ICC profile connection space with the
  linear Bradford transform, then converted to the destination profile of `CieLabConversionOptions` with its rendering
  intent; colors outside its gamut are clipped or mapped. A profile embedded in the page is not used.

16-bit `ICCLab` data, transparency-mask data,
JPEG-compressed YCbCr data in separate planes, the lossless process and samples other than 8 or 12 bits of old-style JPEG,
the reversed fill order of JPEG and JPEG 2000 datastreams, other sample widths (signed samples of 32 bits, 64-bit
floating-point samples), signed or floating-point palette, CMYK and YCbCr data, floating-point `WhiteIsZero` data, signed
or floating-point samples compressed with JPEG or JPEG 2000, horizontal differencing of floating-point samples and the
floating-point predictor of integer samples, samples of different formats in one pixel, more than one extra sample,
premultiplied or unspecified extra samples, alpha next to palette, YCbCr or packed grayscale samples, the uncompressed
mode of the CCITT compressions and the LZW bit order of TIFF 5.0 drafts are recognized and rejected with
`UnsupportedImageFeatureException`.

### ICO and CUR

Use `ImageCollection` to read and write every representation (see
[Pages and representations](#pages-and-representations)); `Image.Load` reads the largest (then deepest) one, with the
hotspot of a cursor on its frame.

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Directory | Checked payload offsets and lengths, header reserved field validated, entry reserved byte ignored (format detection accepts 0 or 255 in the first entry), count bounded by `MaxFrames` | One entry per representation; payloads are encoded in memory first, so no seeking is needed |
| Geometry | The payload is authoritative (a directory byte cannot express more than 256, and 0 means 256); a contradicting non-zero directory dimension is rejected. A PNG payload can be larger than 256 pixels per side next to a 0 byte; a DIB payload has at most 256 | At most 256 pixels per side |
| PNG payloads | Decoded by the PNG codec; an animated PNG payload is rejected | A still PNG without metadata (`IconPayloadFormat.Png`, or `Auto` above 64 pixels per side or for 16-bit pixels) |
| DIB payloads | The icon rules, not the BMP ones: the stored height is doubled (color rows plus the 1-bit AND mask), bottom-up rows, 1/4/8/16/24/32-bit layouts, palettes, bit-field masks; Windows headers and uncompressed rows only (run-length encoding and OS/2 headers are rejected); every DIB-backed representation decodes to `Rgba32` | 32-bit `BI_RGB` with straight alpha and an AND mask (`IconPayloadFormat.Dib`, or `Auto` up to 64 pixels per side); 8-bit samples only, so `Dib` rejects `Rgba64` and `Gray16` pixels instead of narrowing them |
| AND mask and alpha | A 32-bit `BI_RGB` payload stores alpha in its fourth byte, unless that channel is entirely zero, in which case the AND mask decides transparency | The alpha channel carries the transparency and the AND mask is zero, unless every pixel is fully transparent: the mask is then set for every pixel, since the alpha channel is entirely zero |
| Cursor hotspots | Read from a `CUR` entry and validated against its own representation; exposed by `ImageCollectionEntry.Hotspot` and on the frame of the decoded image | `IcoEncoder.Kind = Cursor` writes the hotspot of every entry, or of the frame for `Image.Save` (top-left when there is none); an icon cannot store one and follows `MetadataHandling` |

Animated cursors are a different container: see [ANI](#ani).

### ANI

An animated cursor is an animation: `Image.Load` returns one frame per step, in playback order, each with the duration
of its step and the hotspot of its cursor image, and `Image.Save` writes one step per frame. The container is read by
offset, like the icon files it embeds, so it is neither streamed by `Image.OpenReader` nor an `ImageCollection`.
**`AniEncoder` needs a seekable destination**, because the counts and sizes stored at the start of the file are only
known once the last frame is written.

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Container | RIFF `ACON`: chunks in any order (tables before or after the frames), unknown chunks skipped, word alignment, every size checked against its container, counts bounded by `MaxFrames`; bytes after the RIFF container are ignored | `anih`, the frame list, then `rate` and `seq ` when they are needed; the counts and sizes are patched at completion |
| Steps and sequence | The `seq ` chunk is expanded: a frame shown by several steps is read and decoded once and becomes as many independent frames, each counted against `MaxFrames` and `MaxTotalPixels`; frames that no step shows are not decoded | Frames whose encoded cursor image and hotspot are identical are stored once and replayed through `seq ` |
| Timing | Jiffies (`j/60` s) from `rate`, else the default rate of the header; kept exactly, zero included | `AniEncoder.DurationRounding` (default `RoundToNearest`, ties up); at most 2^32 - 1 jiffies; a `rate` chunk only when the durations differ |
| Play count | Always infinite (`TotalPlays = null`); a file is always an animation, even with a single step | A finite `TotalPlays` is rejected; a still image is written as one step |
| Frames | Icon or cursor files with PNG or DIB payloads (see [ICO and CUR](#ico-and-cur)). The first step fixes the canvas with the largest (then deepest) representation; every other frame shows its deepest representation of that size, and a frame without one is rejected | One representation per frame, written as a cursor file: `IconPayloadFormat.Dib`, `Png`, or `Auto` (a PNG above 64 pixels per side or for 16-bit pixels); at most 256 pixels per side |
| Pixel format | `Rgba32`, or `Rgba64` for the whole animation when a displayed PNG frame has 16-bit samples: nothing is narrowed | Any; 16-bit pixels need a PNG payload (`Dib` is rejected) |
| Hotspots | The hotspot of the displayed cursor representation, per frame (`null` for an icon-typed frame), validated against it | `Frames[i].Metadata.Hotspot`, per frame (top-left when there is none) |
| Metadata | `INFO` list: `INAM` as a `Title` text entry and `IART` as an `Author` one (Latin-1). The ICC profile of the PNG frames, when every decoded frame has the same one (otherwise the load is rejected, unless `PixelConversionOptions.DiscardIncompatibleColorProfile` is set) | One `Title` and one `Author` text entry (Latin-1, no NUL), following `MetadataHandling` |
| Memory | The structure is validated without decoding a pixel; one embedded frame is decoded at a time | One encoded frame at a time, plus 8 bytes per step and a digest per distinct frame |

### AVIF

AVIF is decoded and encoded. The AV1 decoder and the AV1 encoder are fully managed and written from the AV1
specification. The decoder is exact: every plane it decodes equals the output of the reference decoders, film grain
included. The encoder reconstructs its frames with the reconstruction and the filters of the decoder, so a file it
writes decodes to the same samples in every conforming decoder.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LoadAvif;format=md-fenced-code-block;dedent=true -->
```csharp
public static string ConvertAvif(string avifPath, string pngPath)
{
    using var image = Image.Load(avifPath);

    // The color description of the file (primaries, transfer characteristics, matrix and range code points) is a
    // label, as an ICC profile is: the matrix and the range were applied to produce RGB, nothing else was converted.
    var description = $"{image.Width}x{image.Height} {image.PixelFormat}, frames: {image.Frames.Count}, color: {image.Metadata.Cicp}";

    // PNG keeps 16-bit samples, alpha and animations, without loss, and the primaries and the transfer
    // characteristics of the description (cICP chunk), so the samples of an HDR image keep their meaning.
    image.Save(pngPath, new PngEncoder { MetadataHandling = MetadataHandling.Strict });
    return description;
}
```
<!-- endref -->

| Feature | Decoding |
| --- | --- |
| Presentation | A file with the `avis` brand presents its image sequence (the `pict` track): an animation whose frames are full-canvas images. Any other file presents its primary item. Thumbnails, gain maps, depth maps and the other images of the file are not presented: `AuxiliaryImageCollection` lists and decodes them (see [Auxiliary images and HDR gain maps](#auxiliary-images-and-hdr-gain-maps)) |
| Derived images | A grid (`grid`) of AV1 images, and identity derivations (`iden`): an `iden` item is its input image, with its own `clap`, `irot` and `imir` applied after those of the input. Up to eight nested derivations are followed. The pixels are those of the coded image: the transformations of the whole chain select the part of it that is presented and give `Metadata.Orientation`. The color description, the ICC profile and the other descriptive properties are those of the primary item, or else of the image it is derived from. The alpha plane of a derived image is the auxiliary image of that item (not the one of its input), and must be presented as the colors are: readers disagree on an untransformed alpha plane under a transformed derivation, which is rejected |
| Images built from other images | An overlay (`iovl`), a grid whose tiles are derived images, and the identity derivations of those, nested up to eight deep. Each input image is decoded and converted as when it is presented alone, moved by its own `clap`, `irot` and `imir`, then composited: an overlay fills its canvas with its fill color and draws its input images in their order, each at its offset (which may be negative or exceed the canvas), with the source-over operator on straight alpha and exact rounding; a grid places its tiles side by side. The image is always `Rgba32`, or `Rgba64` when a coded image has more than 8 bits (an 8-bit input is then scaled exactly), with straight alpha. The transformations of the primary item apply to the image that is built like those of a coded image: `clap` selects a part of it, `irot` and `imir` are `Metadata.Orientation`. Nothing converts colors while an image is built, so every description of the tree must be the same one: the color primaries and the transfer characteristics of the `colr` boxes (or of the bitstream of a coded image that has none), and the bytes of the ICC profiles. An image without description takes the one of the image it is a part of. The description of the image is the first one in the order of the tree, starting at the primary item; when no box has one, it is the one of the bitstream of the first coded image. The fill color of an overlay is an sRGB color: one that is neither transparent nor black needs an image that is sRGB. The other descriptive properties (`clli`, `mdcv`, `pasp`) and the EXIF and XMP items are those of the primary item. Every coded image counts toward `MaxTotalPixels`, like a frame that is decoded without being shown, and each canvas of the tree is checked against the canvas limits |
| Bitstream | Every AV1 profile: 8, 10 and 12 bits, 4:4:4, 4:2:2, 4:2:0 and monochrome, intra and inter frames, intra block copy, super-resolution, reference scaling, film grain, temporal and spatial layers |
| Layered images | A layered (progressive) image holds a frame per spatial layer, each refining the previous ones. The image is the frame of the highest layer of the operating point, which is the image at its full quality; the lower layers are decoded on the way and never returned. The `a1op` property selects the operating point (the first one otherwise) and the `lsel` property a layer, whose frame is then the image and must have the size that the `ispe` property declares. In an image sequence, every sample gives the frame of its highest layer |
| Pixel formats | 8-bit files load as `Rgb24` (`Rgba32` with alpha, `Gray8` for monochrome without alpha); 10-bit and 12-bit files load as `Rgb48` (`Rgba64` with alpha, `Gray16`/`La32` for monochrome), their samples scaled to 16 bits exactly; monochrome 8-bit files with alpha load as `La16` |
| Color conversion | The matrix coefficients and the range of the `colr` box, or else of the bitstream, convert YCbCr to RGB with integer arithmetic and a documented rounding: identity (RGB, exact), BT.709, FCC, BT.470BG, BT.601, SMPTE 240M, YCgCo, BT.2020 non-constant luminance, SMPTE ST 2085 (Y'D'zD'x) and the chromaticity-derived non-constant luminance coefficients, whose weights are the exact luminance of the color primaries that the file declares (primaries without chromaticities are rejected); unspecified coefficients are BT.601. The BT.2020 and chromaticity-derived constant luminance coefficients and ICtCp (with PQ or HLG) are not a matrix of the samples: they go through the transfer characteristics that the file declares, in double precision, and give the nearest sample to the exact value (a value within about a billionth of a rounding boundary may round either way, depending on the platform). The extents of the chroma of constant luminance are the ones the equations of ITU-T H.273 give, which differ in the fourth decimal from the constants printed in Rec. ITU-R BT.2020. The samples stay encoded with the transfer characteristics of the file. Subsampled chroma is upsampled bilinearly at the sample position that the bitstream declares |
| Alpha | The alpha auxiliary image, or the alpha track of a sequence, of the size of the color image. Premultiplied colors (a `prem` reference from the color image, or from the color track, to its alpha plane) are divided by the alpha of their pixel once they are converted, with an integer division rounded to nearest: pixels always have straight alpha. A color above its alpha is clipped, and nothing is left of the color of a fully transparent pixel, which is black |
| Grids | Grid images, for the color image and its alpha plane. The tiles of a grid with subsampled chroma must have an even size in the subsampled directions (MIAF): a grid of several tiles of an odd size is an `InvalidImageContentException`. The transformations of a grid apply once, to the assembled image, whether or not the tiles repeat them. With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the tiles of a grid of at least 65,536 samples are decoded by up to that many workers (the pixels and the errors are those of one worker; each worker holds the decoder and the frame of its tile, charged to `MaxLiveAllocationBytes`): about 4 times faster with 8 workers for a 3840x2160 photo in tiles of 512x512 on an Apple M5 Pro |
| Region decoding | `ImageDecodeOptions.Region` (an area of the image after its clean aperture, before its orientation): a grid decodes only the tiles that the area meets, widened by 2 pixels on each side for the chroma that its edges upsample, into planes that hold these tiles alone, so the pixels are those of a full decode; the tiles that are not decoded are not validated. The alpha plane uses the same tiles when it is a grid of the same layout; otherwise both images are decoded whole. An image that is not a grid is decoded down to the rows of superblocks that the area needs, plus 64 pixels for the post-processing filters (`Av1Decoder.DecodeWindow`), into planes of these rows only, and the AV1 tiles farther than that margin are skipped, except the tiles above and on the left of the area when the frame uses loop restoration (its units reach right and down) and the columns of tiles of a frame upscaled by super-resolution: the samples of the area are those of a full decode, and the rows and tiles that are not decoded are not validated. An item that is not a single shown intra frame (layers, hidden frames) is decoded again, whole. An image built from other images and each image of a sequence are decoded whole, and only the area is converted and kept |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the post-processing filters of a frame of at least 65,536 pixels (the loop filter, CDEF, the super-resolution upscaling and the loop restoration) run by bands of rows, with the pixels of one worker; each worker needs its own rows, charged to `MaxLiveAllocationBytes`. On an Apple M5 Pro, the loop filter and CDEF are 25% (default quality) to 39% (quality 40) of the decoding time of a 3840x2160 image, which decodes 1.27 to 1.45 times faster with 8 workers. The AV1 tiles of a tile group of such a frame (files written with `avifenc --autotiling` or `--tilecolslog2`, and every frame wider than 4096 pixels) are decoded by up to that many workers too, each with its own state, charged to `MaxLiveAllocationBytes`: the pixels and the errors are those of one worker (the error of the first failing tile). On the same machine, under load, a 3840x2160 lossy frame in 4x2 tiles (the layout of `avifenc --autotiling`) decodes 1.9 times faster with 8 workers than with one, where the same frame in one tile decodes 1.14 times faster. The tiles of a grid that several workers decode filter their frames, and decode their AV1 tiles, on their own worker. The color conversion of such a frame runs by bands of rows too, when its pixels are stored as they are converted. The rest of the decoding (the symbols and the blocks of a frame of one tile, and film grain) runs on the calling thread. The encoder codes a frame in the fewest AV1 tiles that the format allows (one up to 4096 pixels of width): the tiles of a wider frame are coded by up to `MaxDegreeOfParallelism` workers, with the bytes of one worker |
| Transformations | `irot` and `imir` are composed and reported as `Metadata.Orientation`, never applied (`AutoOrient()` applies them); the EXIF orientation tag is ignored, as the format requires. `clap` crops the image when it selects whole samples. The properties apply in the order of their association: a `clap` that follows a rotation or a mirroring selects a part of the image as they present it, and the pixels are still returned as they are coded. `pasp` is reported as `Metadata.PixelAspectRatio`, never applied. An image sequence takes its orientation from the matrix of the track header of its color track, when the matrix turns the images by quarter turns or mirrors them (any other matrix places the track in the presentation of a player and is ignored), and its clean aperture from the `clap` box of its sample entry; its alpha track has the same ones or none |
| Metadata | ICC profile, EXIF, XMP, the CICP color description, the content light level (`clli`), the mastering display color volume (`mdcv`) and the pixel aspect ratio (`pasp`). A still image takes them from its primary item. An image sequence takes its ICC profile, its color description and the `clli`, `mdcv` and `pasp` boxes from the sample entry of its track, and its EXIF and XMP from the `meta` box of the track, or else from the `meta` box of the file when it precedes the `moov` box. The light levels and the mastering display that the bitstream itself carries (AV1 metadata units) and the content color volume (`cclv`) are not read |
| Identification | `Header` mode reads the `meta` box (or the `moov` box of a sequence). When the file has no `colr` box, it reads on to the sequence header of the bitstream that the first frame is decoded with (the last one before the first frame header, as for a load), which gives the color description and tells RGB samples from YCbCr ones, and stops there; if the bitstream precedes that box, it has already gone by and the color model is `Unknown`, never guessed. The EXIF and XMP items, which are data of the file, are returned by a full scan or a load. `FullScan` also walks every item and sample, and checks the sample format of the bitstream against its declaration |
| Animations | Exact frame durations (the sample durations over the time scale of the track); the number of plays comes from the edit list, and a sequence without edit list loops forever. An edit list that selects parts of the media is applied: each edit plays the media from its media time for its duration, an image is shown for the exact time that the edits cover of it (a fraction of a second, whatever the time scales of the movie and of the media), and an image that no edit covers is not a frame of the result. It is still decoded, since the images that follow may refer to it: it counts toward `MaxTotalPixels` like a frame of the bitstream that is not shown, and not toward the frame limit. The usual single edit that starts with the media and reaches its last image shows every image for its whole duration: its own duration, which writers round to the time scale of the movie, is only used for the number of plays. An alpha track has the edit list of its color track, or none. A fragmented sequence (a `moov` box with an `mvex` box, followed by `moof` and `mdat` boxes) is read fragment by fragment: the images of a fragment follow the ones that are known, the tables of a fragment are released once its images are read, and the sequence ends with the file, so a header identification does not report a frame count (`FrameCount` is `null`) and a file that is cut after one of its fragments is a shorter sequence. The data offsets of the runs follow the three base rules of ISO/IEC 14496-12 (an explicit offset, the `moof` box, or the end of the previous track fragment), and the durations and sizes come from the run, the track fragment or the `trex` defaults. `ImageReader` decodes a sequence frame by frame with a memory that does not depend on the number of frames |
| Limits | Every frame of the bitstream is checked against the canvas limits, and the frames that are decoded without being shown (hidden frames, and the lower layers of a layered image) count toward `MaxTotalPixels` |

More than eight nested derivations, an image built from images that do not have the same color description (color primaries, transfer characteristics or ICC profile), an overlay whose fill color shows on an image that is not an sRGB one, an alpha plane that is an auxiliary image of an overlay or of a grid of derived images (the alpha of such an image is the one of its input images), movie fragments that do not follow each other (a `tfdt` time that is not the end of the previous samples), that have composition time offsets, whose samples precede them in the file or that precede the `moov` box, a fragmented sequence whose edit list selects a part of its media, edit lists that do not play the media forward at its rate (empty edits, a media rate other than 1, edits that are out of order or that overlap), an alpha track with another edit list than its color track,
sequences whose images change size, large scale tile streams, reserved matrix coefficients, and matrix
coefficients without the transfer characteristics they are defined with (constant luminance with unspecified or
reserved transfer characteristics, ICtCp with other ones than PQ and HLG) are rejected with
`UnsupportedImageFeatureException`.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveAvif;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveAvif(string photoPath, string avifPath, string losslessPath, string animatedPath, string animatedAvifPath)
{
    using (var photo = Image.Load(photoPath))
    {
        // Lossy: Y'CbCr 4:2:0 by default. The alpha plane, when the image has one, is always stored losslessly.
        photo.Save(avifPath, new AvifEncoder
        {
            Compression = AvifCompression.Lossy,
            Quality = 80, // 0-100: size versus fidelity
            Effort = 6,   // 0-9: encoding time versus size
            AllowBitDepthReduction = true, // 16-bit sources are written with 12 bits
        });

        // The default is lossless: every sample of an 8-bit image is decoded back exactly. AVIF stores at most 12 bits:
        // a 16-bit image needs a bit depth, which is the consent to round its samples.
        photo.Save(losslessPath, new AvifEncoder { BitDepth = 12 });
    }

    // An animation is written as an image sequence, with its exact durations and its play count. It needs a seekable
    // destination (the index of the images is written last): a path, a FileStream or a MemoryStream.
    using var animation = Image.Load(animatedPath);
    animation.Save(animatedAvifPath, new AvifEncoder());
}
```
<!-- endref -->

| Feature | Encoding |
| --- | --- |
| Compression | `AvifCompression.Lossless` (the default) codes the R'G'B' samples without color conversion (identity matrix, 4:4:4, full range), and gray pixel formats as a monochrome image: every coded sample is decoded back exactly. `AvifCompression.Lossy` codes Y'CbCr samples; `Quality` (0 to 100, 75 by default) selects the quantizer and `ChromaSubsampling` the chroma layout: 4:2:0 (the default), 4:2:2 or 4:4:4. Lossless files are large: select the lossy coding for photographs |
| Bit depth | 8-bit pixel formats are written with 8 bits, or with `BitDepth` 10 or 12 (scaled up exactly). AVIF stores at most 12 bits: `Rgba64` and `Gray16` need `BitDepth`, or `AllowBitDepthReduction` (12 bits), and are rounded to nearest. The samples of a 10-bit or 12-bit AVIF image, which load as 16-bit pixels, are coded back unchanged at their depth |
| Color conversion | Lossy output keeps the matrix coefficients and the range of `Metadata.Cicp` when they are ones that the decoder converts (BT.709, FCC, BT.470BG, BT.601, SMPTE 240M, YCgCo, BT.2020 non-constant luminance), and uses BT.601 in full range otherwise (the SMPTE ST 2085, chromaticity-derived, constant luminance and ICtCp coefficients are read, not written). The conversion is integer only and rounds each sample once; a subsampled chroma sample is the mean of the pixels it covers (centered samples) |
| Alpha | An auxiliary image at the bit depth of the color image, always lossless. A still image whose pixels are all opaque has none. `ClearTransparentColors` replaces the color of the fully transparent pixels with black, which makes the file smaller. `PremultiplyAlpha` stores the colors multiplied by the alpha of their pixel (rounded to nearest, then coded like any color) and declares it with a `prem` reference: it is the consent to that rounding, since a reader divides the colors by the alpha, which does not give the original color back for the pixels that are nearly transparent |
| Effort | `Effort` (0 to 9, 5 by default) widens the search: block sizes from 64x64 down to 4x4, rectangular partitions (and the partitions into three and four parts at effort 9, or into four strips from effort 5 for a lossless still image of screen content), the number of intra modes that are tried, angle deltas, recursive filter modes, the prediction of chroma from luma, the number of transform types that are tried, the split of the transform blocks of intra blocks, the number of values that are tried for the in-loop filters and the copy of repeated blocks of screen content (lossless output from effort 1, lossy still images from effort 5), and for the images of a sequence the reach of the motion search, its refinement to a quarter of a sample and the number of predicted motion vectors that are tried. The efforts 0 to 2 of lossy output also choose a Wiener filter for each unit of 256x256 samples of each plane (loop restoration), which recovers a part of what their narrow search leaves: 0.1 to 0.2 dB for 1% of the bytes on the photograph of the `avif-quality` report; from effort 3 the search leaves nothing that the filter recovers there, and it is not used. From effort 6 (effort 5 for a still image), lossy output also lowers the quantized coefficients whose bits cost more than the error they save (rate-distortion optimized quantization): on photographs, graphics and text at qualities 20 to 94, the files are 2 to 3% smaller at equal RGB PSNR and SSIMULACRA 2 (1 to 2% at equal luma PSNR), for 50 to 100% more encoding time. The efforts 5 to 8 search a lossy still image twice: a narrow search chooses the blocks, then a wider one, with more modes, transforms and palettes, codes the blocks that were chosen. At effort 5, compared with the single search of the same effort, 21 photographs are 2% smaller at equal luma PSNR and at equal MS-SSIM for about two thirds of the encoding time, and 11 screenshots and pages are 4 to 50% smaller (25% on average) for 0.5 to 1.3 times the time (2 to 3 times for a small drawing of flat colors, which one search codes in 20 ms); the efforts 6 to 8 are smaller and faster too. The effort 9 searches much more for a lossy still image: a survey of each block of 64x64 samples leaves out the partitions that cost much more than the best one, then a full search of the others tries the angle deltas of luma and chroma, every transform size and type for up to seven of the luma modes that cost the least, blocks without residual, several passes of the optimization of the levels, CDEF strengths for each block of 64x64 samples, and Wiener and self-guided filters for the loop restoration. On 39 photographs, screenshots and drawings at qualities 30 to 90, the files of the effort 8 are 11% larger than its files at equal MS-SSIM: 7% for the photographs, which have the same size at equal luma PSNR, and 19% for the screenshots. It also weighs the errors of each block of 8x8 samples by how much the source varies there, like SSIM does, since an error is less visible in a detailed area than in a flat one; tries the palettes of each number of colors for the images that have palettes (drawings, comics, screens), with the colors of the neighboring blocks and with maps of colors that cost less; and chooses the samples of a picture with subsampled chroma (4:2:0 and 4:2:2) so that a decoder that interpolates it gives back the colors of the source: it decodes the colors from the samples and corrects the samples, four times. The blocks of 8x8 pixels that no samples give back (thin text and shapes of saturated colors, whose colors need `Ratio444`) keep the means of the chroma, whose files are smaller. That finds the planes of an image that comes from a JPEG file with subsampled chroma again: on a comic page and a manga page in JPEG, the files at effort 9 are 9 to 12% smaller than those of libaom (`ffmpeg -c:v libaom-av1 -still-picture 1 -tune 1`, which reads the planes of the JPEG file) at equal SSIM or PSNR. The effort 9 takes 3 to 12 times longer than the effort 8 on these images (6.5 on average). It codes lossless images and image sequences without these tools, which did not make them smaller. The effort never changes the decoded pixels of lossless output. Encoding is single-threaded and far slower than a native encoder: of the order of a megapixel per second at effort 0, and of a seventh of that at the default effort, for a lossy photograph on a recent laptop (the `avif-quality` command of the benchmarks measures sizes, qualities and times) |
| Animations | An image with several frames is written as an image sequence (`avis` brand): every frame is a full image, with its exact duration (the time scale of the track is the least common multiple of the denominators; `DurationRounding` rounds to microseconds when there is none of 32 bits, or when the longest duration needs more than 32 bits with it) and the play count of the animation. A pixel format with alpha has an alpha track. The first image is also the primary item of the file, for the readers that do not play sequences. The destination must be seekable and the frame count known: the `moov` box, which indexes the images, is written at completion in the room reserved before the images. A sequence of images without duration that repeats forever has no edit list: an edit without duration cannot be repeated |
| Screen content | An image that looks like the content of a screen (a tenth of its 16x16 blocks have few colors, far from one another) is coded with palettes: a block whose samples have at most 8 values in a plane is predicted exactly, and a block with a few more values by 8 colors that stand for groups of close values (the mean of each group for lossy output). Text, interface elements and pixel art are several times smaller than without, lossless or not; a photograph is not affected. A lossless image of that kind also copies what repeats (intra block copy, from effort 1): a block of 4x4 samples or more (8x8 in an image sequence) that is identical, in every plane, to a part of the image that is already coded is stored as the position of that part. In a lossless still image, a block of up to 256 samples can also be a copy of a similar part, and stores what differs; a block whose chroma has more than 8 pairs of values gets a palette too, which makes text with antialiased edges smaller; and a block that a palette predicts exactly is still split when its parts cost less with fewer colors. At effort 5, 32 lossless screenshots and pages are 2 to 53% smaller (36% on average) than without these tools for stills, for about 1.2 times the encoding time; a page that is mostly photographs or gradients keeps its size. AV1 only lets a block copy samples that are at least five superblocks of 64 samples before it, so an image of fewer than 16 superblocks (256x256 pixels, for instance) does not look for copies, and the characters of a line of text are copied from lines above rather than from the same line: measured with the `avif-quality` report on 768x576 screens, a page of text is 31% smaller and flat graphics 41% smaller. Looking for the copies takes several times the encoding time of such an image without them. A lossy still image copies blocks from effort 5, where a block can be similar instead of identical and stores what differs. A frame that copies blocks has no in-loop filter, without which the edges of the blocks show in photographs at low quality: below effort 9, an image only copies blocks when at least half of its blocks that are not flat have few colors, so a page that is mostly photographs does not. The screenshots and pages that have copies are 18 to 50% smaller at effort 5, at equal quality, than without the copies and the second search. On a scanned comic page and a scanned black and white page (flat art saved as PNG), the files at effort 9 are 37% and 32% smaller at quality 60 than without the copies and the tools of the Effort row, and 0 to 2% larger than those of libaom (`ffmpeg -c:v libaom-av1 -still-picture 1 -tune 1`) at equal SSIM or PSNR |
| Inter prediction | The first image of a sequence is a key frame. Each other image is predicted from the image that precedes it: a block copies the samples that a motion vector points to (to a quarter of a sample), codes what differs, or is intra coded where that costs less, so the part of an image that does not change costs almost nothing. `KeyFrameInterval` (0 by default: no other key frame) is the number of images from a key frame to the next one; 1 makes every image a key frame. Key frames are the sync samples of both tracks: a reader that seeks decodes from the last one. Lossless output stays lossless |
| Metadata | A `colr` box of type `nclx` is always written: the primaries and the transfer characteristics of `Metadata.Cicp` (unspecified without one) and the matrix and the range that were used. The ICC profile, EXIF and XMP are stored; the orientation of a still image is stored as `irot` and `imir` properties (the pixels are written as they are). The orientation of an image sequence is the matrix of the headers of its tracks, and its clean aperture a `clap` box of their sample entries; the headers keep the size of the coded images, which libavif and FFmpeg take for the size that the aperture applies to. The content light level, the mastering display color volume and the pixel aspect ratio are stored in `clli`, `mdcv` and `pasp` boxes: item properties of the image, and boxes of the sample entries of a sequence (the alpha plane only has the pixel aspect ratio). `CleanAperture` stores a `clap` property on a still image and on its alpha plane: every pixel is coded, and readers show the rectangle (inside the image; on an even column with subsampled chroma, and on an even row with 4:2:0) |
| Grid | `GridTileSize` cuts a still image that is larger than a tile into tiles of that size, each one coded on its own, which a `grid` item assembles (the alpha plane is a grid of the same tiles; an image that one tile holds is coded whole, and an image sequence is never a grid). It bounds what a decoder decodes at once and the memory of the encoder, and it is what the profiles of the format expect of large images. Each side of a tile is between 64 and 65,536 pixels, a grid has at most 256 columns and 256 rows, and with subsampled chroma the widths of the tiles and of the image are even (their heights too for 4:2:0). The tiles of the right column and of the bottom row extend past the image, whose last column and last row they repeat. A tile is coded without its neighbors: lossy output can show the edges of the tiles and is larger than the image coded whole; lossless output is exact. With `ImageConfiguration.MaxDegreeOfParallelism` above 1 (the configuration of the saved image), the tiles of a grid of at least 65,536 samples are coded by up to that many workers, each with encoders of its own charged to `MaxLiveAllocationBytes`, and the file is byte-identical to the one of one worker. With 8 workers on an Apple M5 Pro, a 3840x2160 photo in tiles of 512x512 is coded about 6 times faster in lossy mode (effort 0: 1.1 s to 0.19 s; effort 5: 21.4 s to 3.7 s), and 4 to 6 times faster losslessly (effort 0: 4.9 s to 1.2 s; effort 5: 67 s to 10.6 s) |
| Tiles | A frame is coded in the fewest AV1 tiles that the format allows: one tile up to 4096 pixels of width. `AutoTiling` (off by default) splits it from its size instead, like the `--autotiling` option of libavif: the largest power of two of tiles, up to 8, that leaves 512x512 pixels to each tile, split along the longer side of the tiles first (one tile below 524,288 pixels, 2x2 tiles for 1920x1080, 4x2 tiles for 3840x2160). The layout depends on the size of the frame only (or of a tile of the grid; the alpha plane too), never on `ImageConfiguration.MaxDegreeOfParallelism`, so the file is the same whatever the number of workers. With more than one worker, the tiles of a frame of at least 65,536 pixels are coded by up to that many workers at once, each with buffers of its own charged to `MaxLiveAllocationBytes`, except for a frame of screen content that copies blocks (lossless, or a lossy still image from effort 5), which one worker codes, and the library decodes them the same way. A tile is coded without its neighbors, which costs size even with one worker: on a 3840x2160 photo, 4x2 tiles make the file 0.33% larger at the default effort and 0.59% larger at effort 0 (same PSNR), and 0.04% larger losslessly. With 8 workers on an Apple M5 Pro, that photo is encoded about 6.5 times faster at the default effort and losslessly, about 2 times faster at effort 0, and decoded about 1.9 times faster |
| Memory | A still image is coded in memory before the file is written, so it goes to any stream; a lossless image of screen content adds 4 bytes per pixel for the table of the blocks that can be copied (8 bytes for a lossy one, from effort 5), the choice of the samples of a picture with subsampled chroma at effort 9 uses 14 bytes per pixel (18 for 4:2:2) before the search (it is skipped for a picture that needs a buffer larger than 2 GB, above about 350 megapixels, or 260 for 4:2:2), and lossy output at the efforts 0 to 2 keeps 2 bytes per syntax element of the frame (about as many as its bits: 90 million for a noisy photograph of 24 megapixels at quality 90) until the frame is filtered, since the filters of the loop restoration are chosen last and coded with the blocks; a grid is coded one tile at a time, with the planes and the search state of one tile. An image sequence keeps 24 bytes per frame; its coded frames are written as they are encoded |
| Gain map | `AvifEncoder.GainMap` adds a hidden AV1 item (the gain map image, 4:4:4, never a grid), a tone map derived item (`tmap`, ISO 21496-1 metadata, the `colr` properties of the alternate rendition from the color description of the gain map image) derived from the primary item and the gain map, an `altr` group and the `tmap` brand, as libavif 1.3 writes them. The gain map item has the orientation of the image and its clean aperture, scaled to the size of the gain map: an aperture that does not select whole samples of the gain map is an `UnsupportedImageFeatureException`, and libavif only applies a gain map whose aperture is the one of the image (a gain map of the size of the image). When a quarter turn or an aperture changes the size of the image that is presented, the `tmap` item has two `ispe` properties, the stored size and the presented size: libavif requires the first one and Apple ImageIO the second one. Still images only; the gain map image must be opaque. See [Auxiliary images and HDR gain maps](#auxiliary-images-and-hdr-gain-maps) |
| Limits | At most 65,536 pixels per side (65,535 for an image sequence) and 4 GiB for a still image |

The encoder does not use every coding tool of AV1: see [Limitations](#limitations).

### HEIC

HEIC is decoded and encoded: HEVC (H.265) images in the HEIF container that AVIF also uses, which is the format of the
photos of Apple devices and of many cameras. The HEVC decoder is fully managed and written from Rec. ITU-T H.265. It is
exact: every plane it decodes equals the output of the reference decoders (FFmpeg, libde265 and the HM reference
software), and the picture hashes that a bitstream carries are checked by the tests.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_LoadHeic;format=md-fenced-code-block;dedent=true -->
```csharp
public static string ConvertHeic(string heicPath, string jpegPath)
{
    using var image = Image.Load(heicPath);
    var description = $"{image.Width}x{image.Height} {image.PixelFormat}, orientation: {image.Metadata.Orientation}";

    // A camera stores the image as its sensor reads it, and the rotation to apply as a property of the file: the
    // decoder reports it as the orientation of the image and moves no pixel. AutoOrient applies it, so that the
    // JPEG file needs no orientation.
    image.AutoOrient();

    // The ICC profile of the photo (Display P3 for a recent phone) and its EXIF block are stored in the JPEG file
    image.Save(jpegPath, new JpegEncoder { Quality = 90 });
    return description;
}
```
<!-- endref -->

| Feature | Decoding |
| --- | --- |
| Detection | The brands of the file type box: `heic`, `heix`, `heim`, `heis` (images) and `hevc`, `hevx`, `hevm`, `hevs` (image sequences). A file with a generic major brand (`mif1`, `msf1`, `miaf`) is HEIC or AVIF according to its compatible brands, and a file that has both according to the codec of its primary item, or of the track of its sequence. `Image.DetectFormat`, which sees the first bytes only, answers from the brands that these bytes hold |
| Presentation | A file with a sequence brand presents its image sequence (the `pict` track): an animation whose frames are full-canvas images. Any other file presents its primary item. Thumbnails, gain maps, depth maps and the other images of the file are not presented: `AuxiliaryImageCollection` lists and decodes the thumbnails, auxiliary images and gain maps of the primary item (see [Auxiliary images and HDR gain maps](#auxiliary-images-and-hdr-gain-maps)); the other photos of a burst are not read |
| Bitstream | The profiles of version 1 (Main, Main 10, Main Still Picture) and of the range extensions (Monochrome, 4:2:2 and 4:4:4 profiles, the 16-bit intra profiles): 8 to 16 bits (13 to 16 bits in intra pictures only: no profile predicts such pictures from others), 4:4:4, 4:2:2, 4:2:0 and monochrome; intra pictures and inter pictures (P and B, with two reference lists, weighted prediction, temporal motion vector prediction and long-term reference pictures); tiles, wavefront streams and dependent slice segments (decoded sequentially); scaling lists, PCM and lossless (transform bypass) blocks; the tools of the range extensions (cross-component prediction, residual DPCM, transform skip of large blocks, chroma QP offset lists, persistent Rice adaptation). Only the base layer of a layered stream is decoded |
| Configuration | The parameter sets of the `hvcC` configuration record and the ones of the bitstream (`hev1` tracks). The sample format of the bitstream must be the one that the record declares, and the size of a picture the one of its `ispe` property. The record stores the bit depth minus 8 on three bits, so 16 bits are written as 8: the sequence parameter set of the record tells them apart |
| Pixel formats | 8-bit files load as `Rgb24` (`Rgba32` with alpha, `Gray8` for monochrome without alpha); 9-bit to 16-bit files load as `Rgb48` (`Rgba64` with alpha, `Gray16`/`La32` for monochrome), their samples scaled to 16 bits exactly; monochrome 8-bit files with alpha load as `La16` |
| Color conversion | As for AVIF: the matrix coefficients and the range of the `colr` box, or else of the video usability information of the bitstream, convert YCbCr to RGB with integer arithmetic; unspecified coefficients are BT.601. The SMPTE ST 2085, chromaticity-derived, constant luminance and ICtCp coefficients are converted as for AVIF too, with the color primaries and the transfer characteristics of the file. A bitstream without video signal description uses the limited range, which is what H.265 infers and how libheif and Apple ImageIO read such a file. The chroma samples of a 4:2:0 picture are at the position that the bitstream declares (types 0, 1 and 2 of H.265: at the left of the luma samples by default), and the ones of a 4:2:2 picture at the position of the luma samples of even columns |
| Alpha | The alpha auxiliary image (`urn:mpeg:hevc:2015:auxid:1` or the URN of MPEG-B), or the alpha track of a sequence, of the size of the color image. An alpha plane uses the full range unless its bitstream states the limited range. Premultiplied colors (a `prem` reference from the color image, or from the color track, to its alpha plane, as `heif-enc --premultiplied-alpha` writes it) are divided by the alpha of their pixel once they are converted, as for AVIF |
| Grids | Grid images, for the color image and its alpha plane: the layout of the photos of a phone (tiles of 512x512 samples). The tiles of a grid with subsampled chroma must have an even size in the subsampled directions (MIAF): a grid of several tiles of an odd size is an `InvalidImageContentException`. A grid without alpha plane is converted one row of tiles at a time, so its decoded planes hold one row of tiles, not the whole image. With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the tiles of a grid of at least 65,536 samples are decoded by up to that many workers (the pixels and the errors are those of one worker; each worker holds the decoder and the picture of its tile, charged to `MaxLiveAllocationBytes`): about 5 times faster with 8 workers for a 3840x2160 photo on an Apple M5 Pro |
| Region decoding | As for AVIF: `ImageDecodeOptions.Region` decodes only the tiles of a grid that the area meets (with a margin of 2 pixels for the chroma), with the pixels of a full decode. An image that is not a grid, of one column of HEVC tiles and of I slices, is decoded down to the rows of coding tree blocks that the area needs, plus 16 pixels for the deblocking filter and the sample adaptive offset (`HevcDecoder.DecodeWindow`), into planes of these rows only, by one worker for the substreams; the slice segments below are not decoded nor validated. Another image that is not a grid is decoded whole, and so is an item that holds more than one picture; each image of a sequence is decoded whole, and only the area is converted and kept |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the substreams of a slice segment of a picture of at least 65,536 samples that start at an entry point are decoded by up to that many workers: its tiles, and its rows of coding tree blocks when the stream uses the wavefront (`entropy_coding_sync_enabled_flag`, which x265, and so libheif and FFmpeg, write by default), each row two coding tree blocks behind the row above. The pictures and the errors are those of one worker (the error of the first substream that fails, a cancellation first), and the memory of each worker is charged to `MaxLiveAllocationBytes` before the workers start. A picture whose slice segment has no entry point (the small images, the grid tiles and the image sequences of this library, and the tiles of a camera grid), and the slices or slice segments that each hold one tile or one row, are decoded by one worker; the tiles of a grid that several workers decode are decoded by one worker each. The in-loop filters (deblocking and sample adaptive offset) of such a picture, whatever its substreams, run by bands of rows, and so does the color conversion of an image that is not a grid when its pixels are stored as they are converted (the tiles of a grid are converted on the calling thread as their rows of tiles are decoded); the pixels are those of one worker. On an Apple M5 Pro, a 3840x2160 photo written by libheif with x265 at quality 75 decodes about 4.5 times faster with 8 workers (290 ms to 62 ms), for 8% more CPU time; a 4032x3024 photo written by this library (quality 90, effort 0) decodes in 202 ms with one worker and 33 ms with 8, where it took 47 ms when the in-loop filters and the color conversion ran on the calling thread |
| Transformations | `irot` and `imir` are composed and reported as `Metadata.Orientation`, never applied (`AutoOrient()` applies them); the EXIF orientation tag is ignored, as the format requires. `clap` crops the image when it selects whole samples, as does the `clap` box of the sample entry of a sequence. The properties apply in the order of their association: a `clap` that follows a rotation or a mirroring selects a part of the image as they present it, and the pixels are still returned as they are coded. `pasp` is reported as `Metadata.PixelAspectRatio`, never applied, and the matrix of the track header of a sequence is ignored |
| Metadata | ICC profile, EXIF, XMP, the CICP color description, the content light level (`clli`), the mastering display color volume (`mdcv`) and the pixel aspect ratio (`pasp`), from the same boxes as for AVIF. The light levels and the mastering display that the bitstream itself carries (SEI messages) are not read |
| Identification | `Header` mode reads the `meta` box (or the `moov` box of a sequence), whose configuration record gives the sample format and, when the file has no `colr` box, the color description of the bitstream; when the record holds no sequence parameter set (an `hev1` track), it reads on to the one of the bitstream. `FullScan` also walks every item and sample |
| Animations | Exact frame durations, in presentation order: the images of a sequence are stored in decoding order, and the composition offsets of the track (`ctts`) give the order and the durations of the images that are shown. The number of plays comes from the edit list, and a sequence without edit list loops forever. `ImageReader` decodes a sequence frame by frame with a memory that does not depend on the number of frames: the reference pictures of the stream, and the samples of at most 16 images that are decoded before the image that is shown |
| Limits | Every picture of the bitstream is checked against the canvas limits, at the size that the decoder outputs: the conformance window of a picture, which removes its padding to a whole number of coding blocks (a picture of 1080 rows is coded with 1088), does not count, unless it removes more than that padding. As for AVIF, a clean aperture does not reduce what is checked: the picture is decoded whole |
| Errors | No concealment: a missing reference picture, an incomplete picture or a value outside its range is `InvalidImageContentException` |

The screen content coding, multilayer and 3D extensions, inter pictures of more than 12 bits, luma and chroma samples of
different bit depths, separate color planes, field sequences, extended precision processing, the alignment of the CABAC bypass
bins, and the chroma sample positions of types 3 to 5 are rejected with `UnsupportedImageFeatureException`, as are the container features that the
AVIF decoder rejects.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveHeic;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveHeic(string photoPath, string heicPath, string losslessPath, string animatedPath, string animatedHeicPath)
{
    using (var photo = Image.Load(photoPath))
    {
        // Lossy 4:2:0 with 8 bits is the Main Still Picture profile of HEVC, which every HEIC reader decodes.
        // The alpha plane, when the image has one, is always stored losslessly.
        photo.Save(heicPath, new HeicEncoder
        {
            Compression = HeicCompression.Lossy,
            Quality = 80, // 0-100: size versus fidelity
            Effort = 4,   // 0-9: encoding time versus size
            AllowBitDepthReduction = true, // 16-bit sources are written with 12 bits
        });

        // The default is lossless: every sample of an 8-bit image is decoded back exactly. The R'G'B' samples are
        // coded as they are (4:4:4), which is a profile of the range extensions of HEVC: fewer readers decode it.
        photo.Save(losslessPath, new HeicEncoder { AllowBitDepthReduction = true });
    }

    // An animation is written as an image sequence, with its exact durations and its play count. It needs a seekable
    // destination (the index of the images is written last): a path, a FileStream or a MemoryStream.
    using var animation = Image.Load(animatedPath);
    animation.Save(animatedHeicPath, new HeicEncoder { Compression = HeicCompression.Lossy });
}
```
<!-- endref -->

| Feature | Encoding |
| --- | --- |
| Compression | `HeicCompression.Lossless` (the default) codes the R'G'B' samples without color conversion (identity matrix, 4:4:4, full range), and gray pixel formats as a monochrome image, with the transform and the quantization bypassed: every coded sample is decoded back exactly. `HeicCompression.Lossy` codes Y'CbCr samples; `Quality` (0 to 100, 75 by default) selects the quantizer and `ChromaSubsampling` the chroma layout: 4:2:0 (the default), 4:2:2 or 4:4:4. The quantization parameter of HEVC is linear in the quality (51 at 0, 26 at 50, 13 at 75, 0 at 100), which is not the scale of the AVIF encoder: at the default quality, a photograph is closer to its source and several times larger than the AVIF file of the same quality number (the synthetic photograph of the `heic-quality` command of the benchmarks, which measures sizes, qualities and times, takes 0.3 bit per pixel at quality 50 and 2.5 at quality 75, where the AVIF encoder takes 0.2 and 0.3). Lossless files are large: select the lossy coding for photographs |
| Profiles and readers | The stream declares the narrowest profile that holds it, and the brand of the file follows the profile of the color images. Lossy 4:2:0 output with 8 bits is Main Still Picture (Main for a sequence) in a `heic` file (`hevc` for a sequence), and with 10 bits Main 10 in a `heix` file: the output that the readers of phones, operating systems and browsers open. Everything else is a profile of the range extensions in a `heix` (`hevx`) file: lossless output, 4:4:4 and 4:2:2, 12 bits, gray images. libheif, FFmpeg and Apple ImageIO open them at 8 and 10 bits (the interoperability tests decode every combination with them); Apple ImageIO does not open 12-bit 4:2:2 or 4:4:4 images, and many other readers open none of them |
| Bit depth | 8-bit pixel formats are written with 8 bits, or with `BitDepth` 10 or 12 (scaled up exactly). HEIC stores at most 12 bits: `Rgba64` and `Gray16` need `BitDepth`, or `AllowBitDepthReduction` (12 bits), and are rounded to nearest. The samples of a 10-bit or 12-bit image, which load as 16-bit pixels, are coded back unchanged at their depth |
| Color conversion | Lossy output keeps the matrix coefficients and the range of `Metadata.Cicp` when they are ones that the decoder converts, and uses BT.601 in full range otherwise, as for AVIF. The video usability information of the stream always states the range, the color description and the position of the chroma samples. A chroma sample of 4:2:0 or 4:2:2 planes is at the position of the luma sample of an even column, where HEVC readers expect it: the chroma of that column counts twice and the one of each neighbor once (and the two rows of 4:2:0 samples are averaged) |
| Sizes | The pictures of a stream with subsampled chroma have an even number of columns and of rows that are subsampled. An image of an odd size is coded with one more column or row, which repeats the last one, and the file states the size of the image: a `clap` property for a still image, a `clap` box in the sample entry of a sequence |
| Alpha | An auxiliary image at the bit depth of the color image, monochrome and always lossless. A still image whose pixels are all opaque has none. `ClearTransparentColors` replaces the color of the fully transparent pixels with black, which makes the file smaller |
| Effort | `Effort` (0 to 9, 5 by default) widens the search: coding blocks from 32x32 down to 8x8 (64x64 for the predicted images of a sequence), 4x4 prediction blocks from effort 4, the number of intra modes that are encoded (from effort 4, a quick pass encodes 3 to all 35 of them, and only the best 1 to 5 get a full search), the depth of the transform tree, sign data hiding (from effort 4), transform skip, which makes text and screenshots much smaller (from effort 5), the sample adaptive offset (edge offsets from effort 3, band offsets from effort 5), and for the images of a sequence the reach of the motion search, its refinement to a half then a quarter of a sample, the number of merge candidates, rectangular and asymmetric partitions and temporal motion vector prediction. It never changes the decoded pixels of lossless output. Encoding is single-threaded and far slower than a native encoder: of the order of a megapixel per second at effort 4 for a lossy photograph on a recent laptop, several times more at effort 0 and about six times less at effort 9. Every effort of a lossy image chooses its levels by the error that they leave and the bits that they take |
| Animations | An image with several frames is written as an image sequence (`hevc` or `hevx` brand): every frame is a full image, with its exact duration and the play count of the animation, as for AVIF. A pixel format with alpha has an alpha track. The first image is also the primary item of the file, for the readers that do not play sequences. The destination must be seekable and the frame count known |
| Inter prediction | The first image of a sequence is a key frame (an IDR picture). Each other image is a P picture predicted from the image that precedes it: a block copies the samples that a motion vector points to (to a quarter of a sample), merges with the motion of a neighbor, codes what differs, or is intra coded where that costs less. `KeyFrameInterval` (0 by default: no other key frame) is the number of images from a key frame to the next one; 1 makes every image a key frame. The images are stored in the order they are shown. Lossless output stays lossless |
| Metadata | A `colr` box of type `nclx` is always written; the ICC profile, EXIF and XMP are stored; the orientation of a still image is stored as `irot` and `imir` properties (the pixels are written as they are). An image sequence stores no orientation. The content light level, the mastering display color volume and the pixel aspect ratio are stored in `clli`, `mdcv` and `pasp` boxes, as for AVIF |
| Grid | `GridTileSize` (not set by default) cuts a still image that is larger than a tile into tiles of that size, each one an HEVC still picture of its own, which a `grid` item assembles: the layout of the photos of cameras (tiles of 512x512). The alpha plane is a grid of the same tiles; an image that one tile holds is coded whole, and an image sequence is never a grid. Each side of a tile is between 64 and 65,528 pixels, a grid has at most 256 columns and 256 rows, and with subsampled chroma the widths of the tiles and of the image are even (their heights too for 4:2:0), so that the conformance window of each picture crops its coding blocks to the tile. The tiles of the right column and of the bottom row extend past the image, whose last column and last row they repeat. A tile is coded without its neighbors: lossy output can show the edges of the tiles and is larger than the image coded whole; lossless output is exact. With `ImageConfiguration.MaxDegreeOfParallelism` above 1 (the configuration of the saved image), the tiles of a grid of at least 65,536 samples are coded by up to that many workers, each with encoders of its own charged to `MaxLiveAllocationBytes`, and the file is byte-identical to the one of one worker. With 8 workers on an Apple M5 Pro, a 3840x2160 photo in tiles of 512x512 is coded about 6 times faster in lossy mode (effort 0: 0.53 s to 0.09 s; effort 5: 7.2 s to 1.3 s) and about 6.5 times faster losslessly (effort 0: 1.56 s to 0.23 s; effort 5: 8.8 s to 1.34 s). The tiles cost little on that photo: the files are 0.8% larger in lossy mode (default quality, same PSNR) and 0.2% to 0.3% larger losslessly, and one worker takes 1% to 14% longer than for the image coded whole (lossy effort 5: 6.9 s) |
| Parallel decoding | A still image of at least 65,536 pixels, with at least two rows and two columns of coding tree blocks (32x32), is coded with wavefront parallel processing (`entropy_coding_sync_enabled_flag`, as x265 writes by default): each row of coding tree blocks starts at an entry point, so decoders decode the rows concurrently, this library included with `ImageConfiguration.MaxDegreeOfParallelism` above 1. The tiles of a grid, which decoders already decode concurrently, and the pictures of an image sequence are coded without it. On a 3840x2160 photo at effort 5 and the same PSNR, the file is 0.6% larger at quality 30, 0.1% at quality 50, and no larger from quality 75 up or losslessly; with 8 workers on an Apple M5 Pro it decodes about 3 to 5 times faster (quality 75: 235 ms to 83 ms; lossless: 662 ms to 136 ms) |
| Memory | A still image is coded in memory before the file is written, so it goes to any stream. An image sequence keeps 24 bytes per frame; its coded frames are written as they are encoded |
| Limits | At most 65,528 pixels per side and 4 GiB for a still image. The level of the stream is the lowest one whose picture size holds the image, and level 8.5 (no limit) for a picture that is larger than the ones of level 6.2 |

The encoder does not use every coding tool of HEVC: see [Limitations](#limitations). HEVC is covered by patents in many
countries: check the licensing terms that apply to what you distribute.

### JPEG XL

JPEG XL files are decoded and encoded, lossy or lossless; the decoder and the encoder are fully managed. The lossless
path is exact: a lossless file decodes to the samples that were encoded, and the files the encoder writes decode to the
same samples in libjxl and jxl-oxide. The lossy path (VarDCT) is defined in floating point: the decoded samples are
within a few sixteen-bit units of what those decoders give (they differ from each other by as much), not bit-exact.

A lossy image is stored in the XYB color space, which describes light, not samples: the decoder renders it to the color
encoding of the file, or to the color space of its ICC profile, which the image keeps byte for byte. An sRGB profile is
rendered as sRGB; another matrix-based RGB profile or monochrome profile (with CIEXYZ as connection space) through its
colorants and its tone curves, as the color conversions of the library convert to it, the colors outside its gamut
being clipped. A profile that converts from the connection space with lookup tables, or from CIELAB, is rejected with
`UnsupportedImageFeatureException`.

Interoperability does not imply encoder parity with libjxl: the managed encoder makes its own coding decisions.
There is no general guarantee of comparable file size, encoding speed or perceptual quality, and equal quality/effort
numbers do not establish a matched comparison. Measure representative images at matched decoded quality for lossy output.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveJpegxl;format=md-fenced-code-block;dedent=true -->
```csharp
public static string SaveJpegXl(string inputPath, string jxlPath, string lossyPath, string animatedPath, string animatedJxlPath)
{
    using (var image = Image.Load(inputPath))
    {
        // Lossless by default: every pixel format is stored as it is (no bit depth reduction, no flattening, and the
        // colors of fully transparent pixels are kept). The effort changes the size and the encoding time, never the pixels.
        image.Save(jxlPath, new JpegXlEncoder { Effort = 7 });

        // Lossy on request: the quality sets the quantization, and the alpha channel stays exact. A progressive file
        // can be shown before it is complete.
        image.Save(lossyPath, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90, Progressive = true });
    }

    // Frames are written as they come: the destination does not need to be seekable, whatever the frame count.
    using (var animation = Image.Load(animatedPath))
    {
        animation.Save(animatedJxlPath);
    }

    // Lossy (VarDCT) and lossless (Modular) files are decoded, whatever wrote them.
    var info = Image.Identify(jxlPath);
    return $"{info.Format} {info.Size.Width}x{info.Size.Height} {info.PixelFormat}, {info.BitsPerComponent} bits";
}
```
<!-- endref -->

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Files | A bare codestream, or the container: `jxlc` or `jxlp` boxes (a codestream split anywhere), `Exif`, `xml ` and their Brotli-compressed form (`brob`), boxes of 64-bit size or that extend to the end of the file | A bare codestream; the container when the image has EXIF or XMP, or needs level 10 of the format (16-bit samples, more than 262,144 pixels per side or 268,435,456 pixels, an ICC profile above 4 MiB) |
| Coding | VarDCT (every transform, quantization table and coefficient order, chroma from luma, adaptive LF smoothing (channel by channel when the chroma is subsampled, as libjxl 0.13 writes it), LF frames, progressive passes) and Modular (every predictor, MA trees, RCT, palette and delta palette, squeeze), Gaborish and edge-preserving filters, upsampling by 2, 4 and 8, patches, splines, noise, groups in any order | `Compression`: `Lossless` (the default; Modular, groups of 256x256 samples, a palette or a reversible color transform, a tree of contexts learned from the frame, copies of repeated values) or `Lossy` (VarDCT in the XYB color space: DCTs of 8x8 to 64x64 samples chosen for each area, the default quantization tables scaled by `Quality` and, from the effort 3 and above the quality 80, in part by a factor per block that follows the content (finer where the image is flat and next to an edge, coarser in texture), chroma from luma per tile, and the edge-preserving filter below the quality 94, stronger as the quality goes down; the alpha channel is lossless, coded with the tools of lossless output) |
| Quality | n/a | `Quality` 0 to 100 (default 75) for lossy output: 90 is a quality at which the difference is barely visible, 100 is the finest quantization, still lossy. Ignored by lossless output |
| Pixel formats | 8-bit files load as `Gray8`, `Rgb24` or `Rgba32`; files of up to 16 bits as `Gray16`, `Rgb48` or `Rgba64`; grayscale with alpha as `La16`/`La32`. Depths other than 8 and 16 are scaled exactly. Floating-point samples load as `RgbaHalf` when every sample is a half-precision number, otherwise as `RgbaFloat`, values outside [0, 1] included; integer samples of 17 to 24 bits load as `RgbaFloat`, each sample divided by the largest value, which gives it back exactly (a gray image has its level in the three colors). `ImageInfo.BitsPerComponent` reports the depth of the file | `Gray8`, `Gray16`, `Rgb24`, `Rgba32`, `Bgra32` and `Rgba64`, each at its own depth: nothing is reduced. The alpha channel is lossless in lossy output too |
| Color | Samples stay in the color space the file declares; an XYB (lossy) image is converted to it. sRGB is untagged; linear sRGB sets `TransferFunction.Linear`; the other enumerated encodings with H.273 code points (Display P3, DCI-P3, BT.2020, BT.709, PQ, HLG) set `Metadata.Cicp`; custom primaries, a custom white point or a power function are described by an ICC profile written for them; an embedded ICC profile is kept byte for byte. The intensity target of a PQ image is `Metadata.ContentLightLevel` (MaxCLL, in whole cd/m2), unless it is 255 (the default) or 10,000 (the peak of PQ, which encoders write for an unknown peak). The colors of an image with premultiplied alpha are divided by it, in the color space of the file; a pixel whose alpha is 0 is transparent black for integer samples, and keeps its color for floating-point ones. A grayscale XYB image is converted to its own transfer function and white point too. HDR samples are returned as stored, never tone mapped. A CMYK image (a black extra channel; 1 is no ink, the cyan, magenta and yellow inks in the color channels) is loaded only with `CmykConversion`, its inks rounded to 8 or 16 bits and converted from its CMYK profile (or the assumed one) to the destination profile, alpha copied: it loads as `Rgb24`, `Rgba32`, `Rgb48` or `Rgba64`, and `Identify` reports `ImageColorModel.Cmyk` and the CMYK profile | The ICC profile, byte for byte; otherwise `TransferFunction.Linear` and a `Metadata.Cicp` the format can enumerate as its color encoding; otherwise sRGB. Lossy output converts the samples to XYB, which a decoder converts back: it needs an enumerated encoding (sRGB, linear, BT.709, DCI, with sRGB, Display P3 or BT.2020 primaries) or an sRGB profile |
| Progressive | `ImageReader.ReadFrameRefinementInto` renders a frame from the sections received so far: the LF image (one value per 8x8 block), then each complete pass, then the frame. A Modular frame is rendered early when it is squeezed. The read that reaches the end of a truncated input gives a last rendering of the complete sections: the passes received of each group, the LF image upsampled for the other groups, or the LF frame that precedes the frame of a still image. Every rendering has the size of the frame | `Progressive`: lossy output in three passes (the lowest quarter of the frequencies, the lowest half, the rest), lossless output with the squeeze transform (each resolution in the sections of its pass). The decoded pixels do not change; the file is larger |
| Reduced size | `ImageDecodeOptions.TargetSize` (when 1/8 of the size is still at least the target) and `ScaleDenominator` = 8 decode a still image (no animation, no extra channel) whose only frame is a VarDCT frame of 4:4:4 samples covering the image, without patches, splines, noise, upsampling or LF frame, from the LF image of the frame: `LfGlobal` and the LF groups only (after the adaptive LF smoothing), one pixel per block of 8x8 pixels converted by the color transform of the frame; the HF coefficients, the restoration filters and the groups are not read, and the full-size planes are not allocated. On 13 lossy files of the corpus (libjxl and the encoder), the pixels are within 31 to 76 dB PSNR of the means of the blocks of the full decode (a 3x3 image, one partial block that also covers the padding of the encoder, 17 dB). Another image is decoded at full size for `TargetSize` and rejected for `ScaleDenominator` (as is any scale other than 8); readers decode at full resolution | — |
| JPEG recompression | A JPEG file recompressed by `cjxl` or by `JpegXlTranscoder` is decoded to pixels: YCbCr or RGB, subsampled chroma, the quantization tables of the file. `JpegXlTranscoder.ReconstructJpeg` rebuilds the JPEG file instead | `JpegXlTranscoder.RecompressJpeg` (not `Image.Save`: an image holds pixels) |
| Animations | Exact durations (ticks over the tick rate), play count; frames smaller or larger than the image, the blend modes (replace, add, blend, alpha-weighted add, multiply) and the four reference frames are composed. A frame without duration is a layer of the next one, not a frame of the animation | Full frames, or with `OptimizeFrames` the bounding box of the pixels that change, which replaces them over the previous frame (kept by the decoder in a reference slot); 1000 ticks per second (`DurationRounding`), play count; a frame without duration is rejected |
| Layers | Composed into the image. `JpegXlLayeredImage.Load` reads the layers of a still image instead: each regular frame at its own size and position, before it is blended, with its blend mode and name, when every frame is blended with the layers below it (or an empty slot below the first one), its alpha channel like its colors, without clamping; another file, and an animation, throw `UnsupportedImageFeatureException`. Each layer counts as a frame of its own size toward `MaxFrames` and `MaxTotalPixels`, charged before it is decoded. Lossless layers come back exactly | `JpegXlLayeredImage.Save`: one frame per layer, at its position (negative, or beyond the image) and size, with its blend mode for the colors and the alpha channel (`Replace`, `Add`, `Blend`, `AlphaWeightedAdd`, `Multiply`) and its name; each layer but the last is saved to reference slot 0 once blended, and each layer is blended with slot 0. Every encoder setting applies; the layers share one pixel format and the color metadata of the image: a layer labeled with another profile, CICP description or transfer function is rejected. Floating-point layers are reduced as `Image.Save` does (`GrayFloat` to `Gray16`) |
| Orientation | The orientation of the image header is reported as `Metadata.Orientation`, never applied; the EXIF orientation tag is ignored, as the format requires | Stored in the image header |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the groups of a frame of at least 65,536 pixels (256x256 pixels each) are decoded by up to that many workers, and the restoration filters, the noise and the color conversion of a frame run by row bands; the pixels and the errors are those of one worker. With 8 workers instead of one, a 3840x2160 lossy file decodes about 3.7 times faster and a lossless one about 5.5 times, on an Apple M5 Pro | The groups of a frame of at least 65,536 pixels are encoded by up to that many workers (lossy and lossless output, and `JpegXlTranscoder`); the bytes are those of one worker: with 8 workers instead of one, a 3840x2160 photo encodes about 4 times faster lossy (effort 5) and 6 times lossless, on an Apple M5 Pro |
| Effort | n/a | `Effort` 0 to 9 (default 5). Lossless: 0 to 2 use a fixed color transform and predictor; 3 and above learn a tree of contexts for the frame, each with its own predictor, and use a palette of the colors (screenshots, graphics) or a reversible color transform; 4 and above code each cluster of contexts in its own way; 5 and above copy repeated runs of values (LZ77); higher efforts learn from more samples and properties, try more predictors (the weighted predictor from 7) and search further for copies; at every effort the samples are written with prefix codes or with ANS entropy coding, whichever is smaller; the pixels never depend on it. Lossy: 0 to 2 only use the 8x8 DCT and one quantization factor for the frame; 3 and above give each block its own quantization factor, choose between the 8x8 and the 16x16 DCT for each area, fit the chroma from luma factors of each tile and search how the alpha channel is predicted; 6 and above give the contexts of the coefficients more distributions; 7 and above also try the 16x8 and 8x16 DCTs; 8 and above the DCTs of up to 64x64 samples. It changes decisions, not the file size that `Quality` aims at |
| Limits | Every frame is checked against the frame limits, shown or not; the pixels that are decoded without being shown (reference frames, layers, LF frames, the part of a frame outside the image, intermediate renderings) count toward `MaxTotalPixels`; decoded planes are charged to the memory budget | At most 1,073,741,824 pixels per side. Lossy output, and a recompressed JPEG file, keep about 6 bytes per pixel of the frame (2 per coefficient; a group with a coefficient beyond 16 bits keeps 4). Progressive lossless output squeezes one group per worker at a time and keeps the compressed sections. Lossless output from the effort 3 keeps the samples its tree is learned from (at most 16,384 per channel at the effort 3, 65,536 at the effort 5 and 524,288 at the effort 9, about 30 bytes each) and, for each worker, one group and the counts of the contexts |

A still image can be made of layers, each an image of any size at a position on the canvas, combined with the layers
below it by a blend mode of the format. `JpegXlLayeredImage` writes them (it owns copies of the images of its layers,
which share one pixel format, and its `Metadata` describes their colors) and reads them back from any still JPEG XL file
whose frames are such layers; `Image.Load` gives the image they make. An `ImageCollection` never holds layers: its
entries are not blended. Decoders blend in floating point, so a 16-bit pixel of a blended layer may differ by one unit
between two decoders:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/FormatExamples.cs;region=Imaging_JpegXlLayers;format=md-fenced-code-block;dedent=true -->
```csharp
public static string SaveJpegXlLayers(string photoPath, string logoPath, string layeredPath)
{
    using (var photo = Image.Load<Rgba32>(photoPath))
    using (var logo = Image.Load<Rgba32>(logoPath))
    using (var document = new JpegXlLayeredImage(photo.Width, photo.Height))
    {
        // Each layer is an image of any size at a position on the canvas, combined with the layers below it by a blend
        // mode of the format: Blend draws the logo over the photo, weighted by its alpha. The layers have the same
        // pixel format; the colors of the document describe all of them.
        document.AddLayer(photo, name: "Photo");
        document.AddLayer(logo, new Point(photo.Width - logo.Width - 8, 8), JpegXlBlendMode.Blend, "Logo");
        document.Save(layeredPath, new JpegXlEncoder { Effort = 7 });
    }

    // Image.Load gives the image the layers make, as a viewer shows it; JpegXlLayeredImage.Load gives the layers back,
    // exactly for lossless output, from any still JPEG XL file whose frames are layers
    using var layers = JpegXlLayeredImage.Load(layeredPath);
    return string.Join(", ", layers.Layers.Select(layer => $"{layer.Name} {layer.Image.Width}x{layer.Image.Height} at {layer.Offset.X},{layer.Offset.Y} ({layer.BlendMode})"));
}
```
<!-- endref -->

`ImageReader` decodes an animation frame by frame; its memory does not depend on the number of frames. A frame is
complete once all its bytes are available (the encoded size of a frame is buffered, not the file), and
`ReadFrameRefinementInto` renders it before that:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ProgressiveRead;format=md-fenced-code-block;dedent=true -->
```csharp
public static int ShowWhileReading(Stream input, Action<Image<Rgba32>, FrameRefinement> show)
{
    using var reader = Image.OpenReader<Rgba32>(input);
    using var image = new Image<Rgba32>(reader.Info.Width, reader.Info.Height);
    var renderings = 0;

    // Each call writes a full image: coarse at first (Downsampling 8, then 4, 2), then the frame itself (IsFinal).
    // A file that is not progressive, or another format, gives its frame at once. An input that ends early gives the
    // renderings it has, then throws: truncation is never a clean end.
    while (reader.ReadFrameRefinementInto(image) is { } refinement)
    {
        show(image, refinement);
        renderings++;
        if (refinement.IsFinal)
            break;
    }

    return renderings;
}
```
<!-- endref -->

A JPEG file can be stored in a JPEG XL file without decoding it: the frame holds its quantized coefficients, coded more
efficiently, and the container holds what rebuilds the file. Nothing is lost, in either direction:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_TranscodeJpeg;format=md-fenced-code-block;dedent=true -->
```csharp
public static bool RecompressJpeg(string jpegPath, string jxlPath, string rebuiltPath)
{
    // No pixel is decoded: the JPEG XL file holds the coefficients of the JPEG file. A file that cannot be stored
    // exactly (four components, a sampling factor of 4, arithmetic coding) throws; nothing is approximated.
    JpegXlTranscoder.RecompressJpeg(jpegPath, jxlPath);

    // The file is an image like any other...
    using (var image = Image.Load(jxlPath))
    {
        _ = image.PixelFormat;
    }

    // ...and gives the JPEG file back, byte for byte. A JPEG XL file made from pixels returns false.
    return JpegXlTranscoder.TryReconstructJpeg(jxlPath, rebuiltPath)
        && File.ReadAllBytes(jpegPath).AsSpan().SequenceEqual(File.ReadAllBytes(rebuiltPath));
}
```
<!-- endref -->

`JpegXlTranscoder` also rebuilds the files `cjxl --lossless_jpeg=1` writes, and libjxl and jxl-oxide rebuild the files it
writes. `HasJpegReconstructionData` tells whether a file holds a JPEG file, without decoding it. Since libjxl 0.13, `cjxl`
lets decoders smooth the LF image of a recompressed file (by default when the chroma is not subsampled, with
`--jpeg_reconstruction_lfs=1` otherwise, where each channel is smoothed alone): `Image.Load` decodes these files like
libjxl 0.13 and jxl-oxide, and `JpegXlTranscoder` rebuilds the JPEG file, which the smoothing does not change. The files
`JpegXlTranscoder` writes are not smoothed: their pixels are the ones of the JPEG file.

### JPEG 2000

JPEG 2000 files and codestreams are decoded and encoded, without loss or with loss. The codec is fully managed and
implements Rec. ITU-T T.800 | ISO/IEC 15444-1 and the high-throughput block coder of Rec. ITU-T T.814 | ISO/IEC
15444-15 (HTJ2K), which the decoder reads and the encoder writes (`BlockCoder`). The reversible path (the 5-3 wavelet transformation) is exact: a lossless file decodes
to the samples that were encoded, and the files the encoder writes decode to the same samples in OpenJPEG and FFmpeg.
The irreversible path (the 9-7 wavelet transformation) is defined on real numbers: the decoded samples are within one
8-bit level of what those decoders give (they differ from each other by as much), not bit-exact.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveJpeg2000;format=md-fenced-code-block;dedent=true -->
```csharp
public static string SaveJpeg2000(string inputPath, string jp2Path, string codestreamPath)
{
    using var image = Image.Load(inputPath);

    // Lossless by default: every pixel format is stored as it is, 16-bit samples and the colors of fully
    // transparent pixels included. A JP2 file stores the ICC profile, the resolution, EXIF and XMP.
    image.Save(jp2Path);

    // Lossy: the quality sets the quantization, on the scale of the JPEG encoder; the opacity stays exact.
    // A codestream alone (.j2k, .j2c, .jpc) stores no metadata: a strict save rejects an image that has some.
    image.Save(codestreamPath, new Jpeg2000Encoder
    {
        Compression = Jpeg2000Compression.Lossy,
        Quality = 80,
        Container = Jpeg2000Container.Codestream,
        MetadataHandling = MetadataHandling.DiscardUnsupported,
    });

    // Files, codestreams and the high-throughput block coder (HTJ2K) are decoded, whatever wrote them.
    var info = Image.Identify(jp2Path);
    return $"{info.Format} {info.Size.Width}x{info.Size.Height} {info.PixelFormat}, {info.BitsPerComponent} bits";
}
```
<!-- endref -->

A target size makes the encoder choose the coding passes (rate control), quality layers let a reader stop early, and
tiles bound the memory of the encoder:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Jpeg2000QualityLayers;format=md-fenced-code-block;dedent=true -->
```csharp
public static (long SmallLength, long LayeredLength) SaveJpeg2000Layers(string inputPath, string smallPath, string layeredPath)
{
    using var image = Image.Load(inputPath);

    // A file of at most 40 KB: the rate control keeps the coding passes that reduce the error most for their bytes.
    // Quality only sets the finest quantization, so 100 leaves every choice to the target.
    image.Save(smallPath, new Jpeg2000Encoder
    {
        Compression = Jpeg2000Compression.Lossy,
        Quality = 100,
        QualityLayers = [Jpeg2000QualityLayer.FromSize(40_000)],
    });

    // Three quality layers: a reader that stops after the first 0.25 bit per pixel (the first bytes of the file in the
    // LRCP order) gets a preview, after 1 bit per pixel a good image, and the last layer makes it lossless. Tiles of
    // 256x256 bound the memory of the encoder, and a reader can decode one tile alone.
    image.Save(layeredPath, new Jpeg2000Encoder
    {
        QualityLayers = [Jpeg2000QualityLayer.FromBitsPerPixel(0.25), Jpeg2000QualityLayer.FromBitsPerPixel(1), Jpeg2000QualityLayer.Complete],
        ProgressionOrder = Jpeg2000ProgressionOrder.Lrcp,
        TileWidth = 256,
        TileHeight = 256,
    });

    return (new FileInfo(smallPath).Length, new FileInfo(layeredPath).Length);
}
```
<!-- endref -->

A thumbnail or a viewport decodes less than the whole image:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Jpeg2000ScaledAndRegionDecoding;format=md-fenced-code-block;dedent=true -->
```csharp
public static (Image Thumbnail, Image Preview, Image Viewport) LoadJpeg2000Parts(string path)
{
    // A thumbnail at a quarter of the size: the decoder discards the two highest resolution levels of the wavelet
    // transformation, for about a sixteenth of the work and of the memory
    var thumbnail = Image.Load(path, new ImageDecodeOptions { ScaleDenominator = 4 });

    // The smallest image of at least 200x100 pixels the file allows (at most 1/32 with 5 decomposition levels)
    var preview = Image.Load(path, new ImageDecodeOptions { TargetSize = new Size(200, 100) });

    // A viewport: only the tiles and the code-blocks that reach the area are decoded, to the pixels of a full decode.
    // With ScaleDenominator, the area is divided like the image
    var viewport = Image.Load(path, new ImageDecodeOptions { Region = new Rectangle(300, 200, 400, 300) });
    return (thumbnail, preview, viewport);
}
```
<!-- endref -->

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Files | A bare codestream (`.j2k`, `.j2c`, `.jpc`, `.jhc`), or a file of the JP2 family whose brand or a compatible brand is `jp2 `, `jpx ` or `jph ` and that holds one codestream; boxes of 64-bit length, a last box that extends to the end of the file. The boxes that follow the codestream are read (metadata) and are not needed: a file that ends after its codestream is complete, and zero bytes after the last box are padding, however few they are | A JP2 file (`Container = Jp2`, the default) or a codestream (`Container = Codestream`) |
| Coding | The reversible 5-3 and irreversible 9-7 wavelet transformations, 0 to 32 decomposition levels; the reversible and irreversible component transformations; quantization without step, with derived and with expounded steps; tiles and tile-parts in any legal order, image and tile grid offsets; the five progression orders and progression order changes (POC); layers; precincts; code-blocks of 4 to 1024 samples per side; every style of the coding passes (selective bypass, reset, termination on each pass, vertically causal contexts, predictable termination, segmentation symbols); regions of interest (RGN); SOP and EPH markers; packet headers in the main header (PPM) or in tile-part headers (PPT); PLT, TLM and COM marker segments (not used); coding styles and quantizations per component (COC, QCC) and per tile. The coding passes that a codestream leaves out (a rate, a layer that was cut) are not an error: the missing bits of a coefficient are replaced by the middle of their range | Lossless: the 5-3 transformation and the reversible component transformation, without quantization. Lossy: the 9-7 transformation, the irreversible component transformation and scalar quantization; the opacity is always coded without loss. Tiles (`TileWidth`, `TileHeight`; one by default), coded one at a time; quality layers (`QualityLayers`, one by default) with targets in bytes or bits per pixel, reached by the post-compression rate-distortion optimization of T.800 (J.14): exact truncation points of each code-block, weighted by the norms of the synthesis, on their convex hull; the five progression orders (`ProgressionOrder`, LRCP by default); up to 32 decomposition levels (`DecompositionLevels`, 5 by default, fewer for small tiles); code-blocks of 64x64; precincts (`PrecinctSizes`, from the highest resolution level down; none by default), whose code-blocks are cut to them, in packets of their own in every progression order; tile-parts (`TilePartDivision`: one per tile by default, or one at each change of the resolution level, the layer or the component of the packets, at most 255 per tile); TLM and PLT marker segments (`WriteTilePartLengths`, `WritePacketLengths`), which the rate control counts. No SOP or EPH markers, regions of interest or progression order changes |
| HTJ2K | Code-blocks of the high-throughput block coder: the HT cleanup, HT SigProp and HT MagRef passes, placeholder passes, the vertically causal contexts; in a codestream or in a JPH file | `BlockCoder = HighThroughput` (the `.jph` and `.jhc` extensions): one HT set per code-block (an HT cleanup pass, and with a target the HT SigProp and HT MagRef passes the rate control keeps), declared by the CAP marker segment and the code-block style; a file is a JPH file (brand `jph `). It codes the quantization indices of the standard coder: a lossless output is exact, a lossy one decodes to the samples of the standard coder at the same quality, and OpenJPEG 2.5.4, FFmpeg 9.0.2 and OpenJPH 0.32.0 decode both alike (exactly, or within one 8-bit level for the irreversible path). With a target, every HT set (the HT cleanup pass ending at each bit-plane, with its refinement passes) is coded and the rate-distortion optimization chooses one per code-block, within about 1% of the target, 0.1 to 0.4 dB of PSNR below the standard coder at the same size (the refinement passes gain 0 to 0.4 dB over HT cleanup passes alone). Several layers share out the code-blocks, each whole with the HT set the last layer gives it, without placeholder passes, so that OpenJPEG reads every number of layers (OpenJPH 0.32.0 reads one layer only). On photographs of 1000x562 to 2048x1152 (one worker), a lossless output is coded 4 times and decoded 6 times faster than with the standard coder, for 7% to 8% more bytes; a lossy one 1.2 to 3.7 times and 1.6 to 3.2 times faster, for 7% to 11% more bytes; with a target, every candidate HT set is coded, which takes most of the speed of coding away |
| Pixel formats | Files of at most 8 bits load as `Gray8`, `Rgb24` or `Rgba32`; deeper files as `Gray16`, `Rgb48` or `Rgba64`; grayscale with opacity as `La16`/`La32`. Depths other than 8 and 16 are scaled exactly; `ImageInfo.BitsPerComponent` reports the depth of the file (of its palette for a paletted file) | `Gray8`, `Gray16`, `Rgb24`, `Rgba32`, `Bgra32` and `Rgba64`, each at its own depth: nothing is reduced, the colors of fully transparent pixels are kept |
| Channels | The channel definition box orders the colors and names the opacity; without one, the components are the colors in order and one more component is the opacity. A palette (with or without an opacity column) is expanded. A codestream alone has one to four components: gray, gray and opacity, RGB, RGB and opacity | Gray, gray and opacity, RGB, or RGB and opacity; a channel definition box names the opacity |
| Color | sRGB and grayscale as they are; sYCC components (sub-sampled chrominances included, each used for the pixels it covers, those of the next tile too; the chrominance of a pixel that no sample covers is neutral) are converted to RGB, exactly rounded; a codestream of three components whose last two are sub-sampled alike is read as sYCC; an ICC profile, restricted or not, is kept byte for byte and never applied. CMYK inks (the enumerated color space, or a CMYK ICC profile) are identified, and loaded only with `CmykConversion` | sRGB or grayscale, or the ICC profile when it is one a JP2 file allows: a grayscale profile or a matrix-based RGB profile. Another profile is metadata the format cannot store (`MetadataHandling`) |
| Metadata | The capture resolution box (the default display resolution box when there is none), and the EXIF profile (its orientation is reported, never applied) and the XMP packet of UUID boxes, before or after the codestream | In a JP2 file: the resolution, EXIF (with the orientation) and XMP. A codestream stores none: any metadata follows `MetadataHandling` |
| Quality | n/a | `Quality` 1 to 100 (default 90), for `Compression = Lossy`: it sets the quantization steps of the sub-bands, and it is calibrated on `JpegEncoder.Quality`: on photographs, the same value gives at least about the structural similarity (SSIM) of the JPEG file, in 80% to 90% of its size. The two chrominances are quantized twice as coarsely as the luminance. It is not a rate: without a target, the size follows from the image. With a target (`Jpeg2000QualityLayer.FromSize`, `FromBitsPerPixel`), the output has at most that size (within 1% of it on photographs, a few dozen bytes above the header for a target it cannot reach); each layer leaves room for the packets of the next ones, which have a byte per precinct even without coding pass, and, at `Quality = 100`, the PSNR of OpenJPEG's own rate control at the same size, within 0.05 dB from 0.1 to 4 bits per pixel on a 1000x562 photo |
| TIFF | Strips and tiles compressed with JPEG 2000 (compression 34712), as a codestream or as a JP2 file | Not written |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the code-blocks of a tile of at least 65,536 pixels are decoded by up to that many workers (the packets are still read in their order first), and the inverse wavelet transformation, the component transformation and the level shift are split by rows and strips of columns; each worker has its own block decoders and buffers, charged to `MaxLiveAllocationBytes` before it starts. The pixels and the errors (the one of the first code-block that fails, a cancellation first) are those of one worker. The tiles themselves are decoded one after the other. With one worker, the code-blocks are 74% to 97% of the decoding time of a 3840x2160 photo (59% to 75% with HTJ2K code-blocks), the wavelet transformation most of the rest | An image of at least 65,536 pixels is coded by up to that many workers: the rows of each component, the forward wavelet transformation, and the code-blocks, by batches, each worker coding into its own buffer; the codeword segments are then appended in their order, and the quantization and the packets are chosen as with one worker, so the file is byte-identical to the one of one worker. The code-blocks are 72% (lossy) to 96% (lossless) of the coding time of a 3840x2160 photo with one worker |
| Scaled and region decoding | `ImageDecodeOptions.ScaleDenominator` (or `TargetSize`) discards the highest resolution levels, up to the decomposition levels of the main header: their packets are read, their code-blocks are not decoded, and the image has the size of the lower resolution level, `ceil(x1 / d) - ceil(x0 / d)`. A tile whose header gives it fewer levels is reduced by the forward transformation after its decoding, to the samples of the levels it lacks (exactly for a lossless file). A scale that leaves no sample to the image or to a component is refused, and an image with a palette is only decoded at full size: its samples are indexes. `ImageDecodeOptions.Region` (an area of the stored image at full resolution) skips the tiles it does not meet and, in the others, the code-blocks whose coefficients do not reach it, and the wavelet transformation only rebuilds the samples it needs: each resolution level is rebuilt on what the level above needs, with a margin for the filters (a tile-component for which that is not smaller than its plane is transformed whole). The samples are those of a full decode, and those of `opj_decompress -r` and `-d`. A 2048x1152 photo of one tile, lossless (one worker): full 169 ms and 36.3 MiB, 1/2 49 ms and 11.4 MiB, 1/4 13 ms and 4.4 MiB, 1/8 4 ms and 2.6 MiB; a 512x512 region 44 ms and 10.4 MiB, a 128x128 region 17 ms and 2.5 MiB (the compressed tile, 1.5 MiB, is read whole); with tiles of 512, a 512x512 region 42 ms and 3.4 MiB | n/a |
| Limits | The size and the depth are checked on the main header; a tile is decoded as a whole: its coded bytes, its coefficients (four bytes per sample) and the decoded image are charged to the memory budget, so that a very large image of one tile can exceed the default 512 MiB | At most 16 bits per sample; one frame; at most 65,535 tiles. The encoder holds the plane of one tile (four bytes per sample), the coded bytes of the whole image, and with layers 16 bytes per coding pass of each code-block; with the high-throughput block coder and a target, the HT segments of every candidate HT set of each code-block (a few times the bytes of the complete output) |

`Image.Identify` reads the main header of the codestream: its `Header` mode stops at the first tile-part, and `FullScan`
follows the chain of the tile-parts to the end of the codestream without decoding any packet. A codestream ends with
its EOC marker: a file that is cut is `InvalidImageContentException`, never a shorter image.

### OpenEXR

OpenEXR files hold scene-linear, high dynamic range images of 16-bit (half) or 32-bit floating-point samples, as used in
visual effects and rendering. The codec is fully managed. Its decoder reads the files OpenEXR 3.5 writes bit for bit,
lossy compressions included: what PXR24, B44, B44A, DWAA and DWAB lost was lost when the file was written, and decoding them is
exact for the stored samples. Its encoder uses lossless compression unless a lossy one is chosen, but the
pixel-to-sample conversion is not a general bit-exact round-trip guarantee: OpenEXR stores premultiplied colors, whereas the library holds straight colors.
The encoder multiplies the colors by the alpha it stores (rounded to the sample type) and the decoder divides them by
it; rounding and underflow can change them, except for `RgbaHalf` pixels written as float samples (the product of two
halves is exact in a float), which come back exactly. A stored alpha of 0 keeps its colors without multiplication or division.
A finite color that the multiplication takes beyond the range of the sample type (±65,504 for half samples), or that an
alpha that is not finite would make infinite or not a number, is rejected with `UnsupportedImageFeatureException`
before anything is written: alpha is not limited to [0, 1], so a half color of 60,000 with an alpha of 2 is rejected.
Integer pixels never are: their colors and alpha are within [0, 1]. Integer normalization and half-sample rounding are
separate from compression.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_OpenExr;format=md-fenced-code-block;dedent=true -->
```csharp
public static Image<Rgba32> ConvertOpenExr(string exrPath, string pizPath)
{
    // Half-only files without alpha load as RgbaHalf; other OpenEXR files load as RgbaFloat, in linear light
    using var hdr = Image.Load(exrPath);

    // PIZ compresses the stored samples losslessly, values above 1 included; alpha conversion can round colors
    hdr.Save(pizPath, new OpenExrEncoder { Compression = OpenExrCompression.Piz });

    // Integer pixels cannot hold the highlights: a typed load compresses them with a tone mapping
    return Image.Load<Rgba32>(exrPath, new ImageDecodeOptions
    {
        Conversion = new PixelConversionOptions { ToneMapping = new HdrToneMappingOptions() },
    });
}
```
<!-- endref -->

| Feature | Decoding | Encoding |
| --- | --- | --- |
| Files | Files (version 2) of scan lines or tiles; the chunks may be in any order in the file (decreasing lines, random tiles) and are read forward only. A tiled file with mipmap or ripmap levels gives its full-resolution level, and the other levels are walked and skipped; `OpenExrDecodingOptions.LevelX` and `LevelY` decode another level instead, the image of its data window from the corner of the data window of the file (a level has no display window: `WindowMode` does not apply), and a level the file does not have is rejected (`Missing level`). `AuxiliaryImageCollection` lists the other levels (`AuxiliaryImageKind.ResolutionLevel`, with their `Level` and `Size`) and the preview image of the `preview` attribute (`AuxiliaryImageKind.Thumbnail`: 8-bit RGBA pixels, labeled sRGB, as OpenEXR stores them for display). A multi-part file is rejected by default (`Multi-part file`, with the names of its parts in the message); `OpenExrDecodingOptions.Part` decodes the part of that name, and the offset tables and chunks of the other parts are skipped. Deep data (a list of samples per pixel) are rejected by default (`Deep data`); `OpenExrDecodingOptions.DeepData = Flatten` composites the samples of each pixel in their stored order with the *over* operation, in single precision, until the accumulated alpha reaches 1, as OpenEXR flattens one source (they need `Z` and `A` channels; `Z` and `ZBack` are not decoded as colors), and the image is `RgbaFloat` | A single-part file of scan lines or tiles (`OpenExrEncoder.Tiling`), with the attributes the specification requires. Tiles of any size, clipped at the right and bottom edges; with `MipmapLevels` or `RipmapLevels`, levels generated by the encoder: each the area average of the previous level (mipmaps) or of the level on its left or above it (ripmaps), computed in double precision on the samples the file stores for the parent level (premultiplied, rounded to the sample type) and rounded to the sample type; the levels cannot be given. `LineOrder`: increasing (default) or decreasing; random for tiles only (written in increasing order), an `ArgumentException` for scan lines |
| Compression | NONE, RLE, ZIPS, ZIP, PIZ, PXR24, B44, B44A, DWAA, DWAB and ZSTD (deep data: NONE, RLE, ZIPS and ZSTD), with a fully managed Zstandard decoder; a chunk stored uncompressed whatever the compression of the file. DWAA and DWAB decode bit for bit like the scalar code of OpenEXR (a FLOAT channel coded with the DCT holds half values). HTJ2K256 and HTJ2K32 (OpenEXR 3.4) of HALF channels: each chunk is a JPEG 2000 codestream of the high-throughput block coder, decoded by the JPEG 2000 decoder of the library with the binary complement of its NLT marker segments, lossless; a FLOAT or UINT channel is rejected (`Compression: HTJ2K256 with 32-bit channels`): its 32-bit components need more bit-planes than the block decoder has. LJ2K is rejected: its colors use the irreversible wavelet transformation and a non-linearity of OpenJPH that no standard defines | NONE, RLE, ZIPS, ZIP (the default) or PIZ, lossless; when chosen, PXR24 (float samples rounded to 24 bits, half samples exact), B44 and B44A (half samples, alpha included, in 4×4 blocks; float samples stored as they are) and DWAA and DWAB (colors as DCT blocks at `DwaCompressionLevel`, 45 by default, stored as half values; alpha run-length coded without loss; the `dwaCompressionLevel` attribute is written), which OpenEXR decodes to the samples the library decodes. A chunk that does not shrink is stored uncompressed |
| Samples | HALF, FLOAT and UINT channels: an image of HALF channels without an alpha channel loads as `RgbaHalf`, any other as `RgbaFloat`, and a luminance image (`Y`) as `GrayHalf`, `GrayFloat` or `LaFloat` (the extra precision is used when dividing colors by alpha; a UINT sample must have an exact float value: up to 2^24, or a larger value with at most 24 significant bits). `ImageInfo.BitsPerComponent` is 16 or 32. Infinities and samples that are not numbers are kept, subject to the alpha conversion | By default, `RgbaHalf` and 8-bit pixels as HALF samples, `RgbaFloat` and 16-bit pixels as FLOAT samples; colors are premultiplied by the stored alpha when it is not 0 and rounded to the sample type, so lossless compression does not guarantee exact source pixels; a finite color whose product is beyond the range of the sample type is rejected. `PixelType` chooses the type, and half samples of wider pixels need `AllowBitDepthReduction` (round to nearest, ties to even; beyond ±65,504 rejected) |
| Channels | `R`, `G`, `B` and `A`, any of them (a missing color is 0, a missing alpha is 1), or `Y` (luminance, with or without `A`), which gives the three colors; the channels are not sub-sampled. By default every channel must be one of them; with `OpenExrDecodingOptions.Layer`, the channels of one layer are decoded (`""` for the default layer, `"diffuse"` for `diffuse.R`, `diffuse.G`...) and the others are ignored (`Z`, other layers, other channels of the layer, sub-sampled or not) | `R`, `G`, `B`, and `A` for the pixel formats with alpha; `Y` for gray pixel formats |
| Windows | The display window is the image; the data window is placed in it, and the pixels it does not cover are transparent black. A data window with pixels outside the display window (an overscan) is rejected by default; `OpenExrDecodingOptions.WindowMode` crops it to the display window (`CropToDisplayWindow`) or makes the data window the image (`DataWindow`), and then the data window counts against the size limits too. `Metadata.OpenExrWindows` gives both windows (informational: the encoder ignores it) | Both windows are the image, from (0, 0) |
| Color | Linear light: the `chromaticities` attribute (BT.709 and D65 without it) gives `ColorTransferFunction.Linear` for BT.709, a CICP description with the linear transfer characteristics (8) for BT.2020, DCI-P3 and Display P3, and an ICC profile with linear curves for the others. A luminance image, whose color is the white point, gets a gray profile instead, or `ColorTransferFunction.Linear` when the white point is D65 (loaded as a color pixel format, it gets the RGB profile). Never applied | A `chromaticities` attribute for a linear CICP description of BT.2020, DCI-P3 or Display P3, and for the ICC profile the decoder makes for other chromaticities (or for the primaries of a Radiance HDR file): the values of the source. The samples must be linear light: an image labeled sRGB (the default of integer pixels), with another ICC profile or another CICP description follows `MetadataHandling` |
| Metadata | The windows (`Metadata.OpenExrWindows`); the other attributes are skipped, but counted against `MaxMetadataBytes` | None other than the chromaticities |
| Limits | The header is validated before the offset table: its attributes count as metadata, the display window against the size limits; the offset table and the largest chunk are charged to the memory budget | A seekable destination when the chunks are compressed (the offset table precedes them) |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the chunks of an image whose data window has at least 65,536 pixels are decompressed and converted by up to that many workers, by batches of chunks read ahead from the input (a stream is read a batch at a time); the pixels and the errors are those of one worker (the error of the first chunk of the file that fails). Each worker needs its own chunk buffers, and the batch its stored chunks, charged to `MaxLiveAllocationBytes`. With 8 workers instead of one, a 3840x2160 RGBA half file decodes about 5 times faster (ZIP, PIZ, RLE), on an Apple M5 Pro | The samples of an image of at least 65,536 pixels are checked, and its chunks converted and compressed, by up to that many workers; the bytes are those of one worker. With 8 workers instead of one, a 3840x2160 RGBA half image encodes about 6 to 7 times faster (ZIP, ZIPS, PIZ), on an Apple M5 Pro |

Renderer outputs hold more than an image: depth, the layers of other outputs, an overscan. The decoding options select
what is read, the same way for `Identify`, eager loads, readers and collections:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_OpenExrLayers;format=md-fenced-code-block;dedent=true -->
```csharp
public static (Image Image, Point Origin) LoadRenderLayer(string exrPath, string layer)
{
    // Renderers store RGBA next to depth (Z) and other layers (diffuse.R, diffuse.G, ...), often with an overscan
    // around the display window: the default options reject such a file, since those channels and pixels would be lost
    var configuration = new ImageConfiguration
    {
        OpenExrDecoding = new OpenExrDecodingOptions
        {
            // "" is the default layer (R, G, B, A or Y); "diffuse" selects diffuse.R, diffuse.G, diffuse.B, diffuse.A
            Layer = layer,

            // DataWindow keeps every stored pixel instead
            WindowMode = OpenExrWindowMode.CropToDisplayWindow,
        },
    };

    // Identify, readers and collections take the same configuration, and report the same image
    var image = Image.Load(exrPath, new ImageDecodeOptions { Configuration = configuration });

    // The windows of the file, in its pixel coordinates: the cropped image starts at the display window
    var windows = image.Metadata.OpenExrWindows!;
    return (image, windows.DisplayWindowMin);
}
```
<!-- endref -->

A layer never falls back to another one: a layer without color channel is rejected (`Missing layer`, with the layers
of the file that have colors in the message), and so is a layer whose channels are ambiguous: RGB and luminance
together, a `Y` channel next to an `X` channel (a vector such as `N.X`, `N.Y`, `N.Z`, or CIE XYZ colors: `Ambiguous
layer`), or chroma channels (`RY`, `BY`, which are not decoded: `Luminance-chroma channels`).

`Image.Identify` reads the header: its `Header` mode stops before the offset table, and `FullScan` walks every chunk (its
coordinates and size) without decompressing it. Every chunk is read, so a file that is cut is
`InvalidImageContentException`; a chunk that is not at the offset the table gives, that carries the coordinates of
another chunk, or that overlaps the next one is an error too, and so is an offset table with entries before its own end
(zeros left by a writer that stopped before patching it). The lenient decoding rebuilds such a table from the chunks as
OpenEXR does (see [Lenient decoding](#lenient-decoding)); an entry past the end of the file stays a truncated file,
since the input is read forward without knowing its length. A typed load into an integer pixel format converts the
whole image like `CloneAs` does: samples outside [0, 1] are rejected unless the conversion clips or tone maps them, and
the peak of a tone mapping is the one of the image.

### Radiance HDR

Radiance HDR files (`.hdr`, formerly `.pic`) hold the high dynamic range pictures of the Radiance lighting simulation,
and most HDRI environment maps. Each pixel is four bytes: an 8-bit mantissa per color and an exponent shared by the
three colors (Greg Ward, "Real Pixels", Graphics Gems II), about 1% of precision over 76 orders of magnitude. The codec
is written from the Radiance file format documentation. Files load as `RgbaFloat` pixels in linear light, alpha 1: a
mantissa `m` with the exponent `e` is the color `(m + 0.5) × 2^(e - 136)`, the middle of the interval the writer
truncated the color into, as the reference routines of Radiance read it (and 0 for the exponent 0), which a float holds
exactly. FFmpeg and Apple ImageIO read the bottom of the interval, `m × 2^(e - 136)`: their colors are half a unit of the
last place lower.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Radiance;format=md-fenced-code-block;dedent=true -->
```csharp
public static (Image<Rgba32> Preview, double Exposure) ConvertRadiance(string hdrPath, string flatPath)
{
    // Radiance HDR files load as RgbaFloat, in linear light: the pixels are the values the file stores
    using var hdr = Image.Load<RgbaFloat>(hdrPath);

    // The header is reported, never applied: divide by the exposure to get the radiances before it was adjusted
    var exposure = hdr.Metadata.RadianceHeader?.Exposure ?? 1;

    // Run-length encoded scanlines by default; flat ones on request. Each color is stored with 8 bits of mantissa
    hdr.Save(flatPath, new RadianceEncoder { Compression = RadianceCompression.None });

    // Integer pixels cannot hold the highlights: a typed load compresses them with a tone mapping
    var preview = Image.Load<Rgba32>(hdrPath, new ImageDecodeOptions
    {
        Conversion = new PixelConversionOptions { ToneMapping = new HdrToneMappingOptions() },
    });
    return (preview, exposure);
}
```
<!-- endref -->

| | Reading | Writing |
| --- | --- | --- |
| Header | The identifiers `#?RADIANCE` and `#?RGBE`; lines that end with a line feed, or a carriage return and a line feed (the carriage return is ignored); `FORMAT` (at most once: `32-bit_rle_rgbe`, the default, or `32-bit_rle_xyze`; any other value is `UnsupportedImageFeatureException`); `EXPOSURE`, `COLORCORR` and `PIXASPECT` (their products), `PRIMARIES`, `GAMMA`, `VIEW` (joined) and `SOFTWARE`, reported in `Metadata.RadianceHeader` and never applied; a variable whose value cannot be read (FFmpeg writes `PIXASPECT=inf`) is skipped, like a metadata payload that cannot be read; the commands and other lines are skipped. Every byte of the header counts against `MaxMetadataBytes` | `#?RADIANCE`, `FORMAT=32-bit_rle_rgbe`, `PRIMARIES` |
| Orientation | The eight orientations of the resolution string (`-Y height +X width` is the standard one: rows from the top; rows from the bottom or right to left; columns): the image is always in the standard orientation, and `Metadata.RadianceHeader.ScanOrder` gives the order of the file | The standard orientation |
| Scanlines | Flat (four bytes per pixel); the "old" run-length encoding (a pixel 1, 1, 1, n repeats the previous one n times, the next ones hold the higher bytes of the count); the "new" one (the four components apart, in runs and literals), for scanlines of 8 to 32,767 pixels; each scanline chooses its own | The new run-length encoding (`RadianceCompression.RunLength`, the default; scanlines shorter than 8 or longer than 32,767 pixels are flat) or flat (`RadianceCompression.None`) |
| Colors | RGB; a file without `PRIMARIES` and the primaries of BT.709 are labeled `ColorTransferFunction.Linear` (sRGB primaries: without the variable, the standard primaries of Radiance differ from them by 0.01 in the x of green and by their equal-energy white point, but the other writers store sRGB primaries and the other readers read them so), those of BT.2020 and P3 a linear CICP description, others, including the standard primaries written explicitly, an ICC profile with linear curves. XYZE pictures (CIE XYZ samples) are identified, and rejected by a load with `UnsupportedImageFeatureException` (`XYZE samples`): no pixel format holds them, and converting them to RGB is a color conversion, which is never implicit | From `RgbaFloat` and `RgbaHalf`, and integer pixels as `v / max`; gray pixel formats as three equal colors. Each color is truncated to the interval of its mantissa (the largest color of a pixel keeps 8 significant bits), and a pixel whose largest color is at most 1E-32 is black. A negative color, an infinity or a sample that is not a number is rejected before anything is written |
| Alpha | None: alpha 1 | Pixels that are not fully opaque need `RadianceEncoder.BackgroundColor` (composited in linear light), and are rejected otherwise |
| Metadata | `Metadata.RadianceHeader`; the transfer function and color description from the primaries | Linear light only: the primaries of the label, of a linear CICP description, or of the ICC profile the decoder makes for other primaries (or for OpenEXR chromaticities); the sRGB label, another ICC profile or a non-linear CICP description, EXIF, XMP, an orientation, a resolution and text entries follow `MetadataHandling`; `Metadata.RadianceHeader` is ignored (the exposure of the pixels written is that of the image) |

A file is read forward to its last scanline, and the bytes after it are not read. A scanline whose run-length marker
declares another length, a run or a repetition past its end, a repetition without a previous pixel, a code 0, a size of
0 and truncation are `InvalidImageContentException`; there is no lenient repair (a truncated file would need invented
pixels). A typed load into an integer pixel format converts the whole image like `CloneAs`: highlights are rejected
unless the conversion clips or tone maps them.

### PSD

Adobe Photoshop documents (`.psd`) and large documents (PSB, `.psb`) are read, and written as flat documents by
`PsdEncoder` (see the encoding table below). The codec is written from the Adobe Photoshop File Formats
Specification, and detects files by their signature `8BPS`. It reads the composite image: the
flattened image Photoshop stores next to the layers when "Maximize Compatibility" is on. The layers, their masks,
adjustment layers, effects and blend modes are never rendered. A file saved without a composite (its version
information resource, 1057, says it has no real merged data) is identified, and a load throws
`UnsupportedImageFeatureException` (`No composite image`).

| Feature | Decoding |
| --- | --- |
| Files | Version 1 (PSD, at most 30,000 pixels per side) and version 2 (PSB, at most 300,000 pixels per side, with 8-byte section lengths, 4-byte lengths of the RLE rows and 8-byte lengths of the tagged blocks that have them); one image. `Identify` reads the sections up to the layer count, a full scan decompresses every row |
| Color modes | Bitmap (1 bit, 1 is black) → `Gray8`; grayscale of 8, 16 and 32 bits; duotone of 8 and 16 bits, read as its grayscale samples (the duotone specification of the color mode data is not used); indexed (8-bit indexes into the 768-byte color table) → `Rgb24`, or `Rgba32` when the transparency index resource (1047) makes one index transparent (a resource that is not 2 bytes, or an index above 255, is `InvalidImageContentException`); RGB of 8, 16 and 32 bits; CMYK of 8 and 16 bits; Lab of 8 bits. Multichannel documents, 32-bit CMYK, 16 and 32-bit Lab and 32-bit duotone are `UnsupportedImageFeatureException`, also from `Identify` |
| Pixel formats | The smallest one that holds the samples: `Gray8`, `Gray16`, `La16`, `La32`, `Rgb24`, `Rgb48`, `Rgba32` or `Rgba64`; 32-bit samples → `RgbaFloat` (a gray sample is repeated in the three colors, and an image without alpha is opaque), labeled `ColorTransferFunction.Linear` unless an ICC profile describes them |
| CMYK | The samples are stored inverted (the largest value is no ink). Loaded as `Cmyk32` or `Cmyk64` pixels (`Image.Load<Cmyk32>`), or converted to RGB with `CmykConversion` (see [Color management](#color-management)), which a document with transparency needs; an untyped load without it is `UnsupportedImageFeatureException` (`CMYK samples without color conversion`). `Identify` reports `ImageColorModel.Cmyk` |
| Lab | L\* from 0 to 255 for 0 to 100, a\* and b\* offset by 128, relative to D50: loaded only with `CieLabConversion`, which converts them to its RGB profile → `Rgb24` or `Rgba32`; an embedded profile is not used. `Identify` reports `ImageColorModel.CieLab` |
| Compression | Raw and RLE (PackBits, row by row): a row must give exactly the bytes of a row and use exactly its stored length. ZIP and ZIP with prediction: one zlib datastream of the rows of every channel, which must give exactly their bytes and the right checksum; the prediction is the difference of the samples of a row (8 and 16 bits), or of the bytes of its samples grouped by significance (32 bits), and is `UnsupportedImageFeatureException` for 1-bit samples |
| Alpha | Only when the layer count is negative (in the layer info, or in the `Lr16`, `Lr32` or `Layr` block that follows the global layer mask info, where Photoshop writes the layers of 16 and 32-bit documents), or when an `Mtrn`, `Mt16` or `Mt32` block ("Saving Merged Transparency") precedes that count: the first channel after the color channels is then the alpha of the composite. The other extra channels (saved selections, spot colors, and an extra channel without that flag) are not part of the composite and are skipped. Photoshop stores the colors of a composite with alpha blended over white: they are un-matted, `round((s × max − w × (max − α)) / α)` clipped to [0, max], the stored samples where α is 0 (the colors are undefined there, and ImageMagick keeps them too), `w` being white (the largest sample, which is no ink for CMYK; 128 for a\* and b\*); floating-point colors are `(s − (1 − α)) / α`, not clipped. ImageMagick un-mattes the same way |
| Metadata | Resolution (1005, pixels per inch whatever unit Photoshop shows); ICC profile (1039) when its color space is the one of the samples (gray for bitmap, grayscale and duotone documents, RGB for RGB and indexed ones, CMYK for CMYK ones; none for Lab); EXIF (1058, orientation reported); XMP (1060). Their bytes count against `MaxMetadataBytes` before they are read. Not read: IPTC (1028), the thumbnail (1033, 1036), which is not an auxiliary image, and the other resources |
| Memory | The channels are stored one after the other, so they are gathered in a staging image of the stored samples, about one more copy of the image, charged to `MaxLiveAllocationBytes`; the width, the height and the canvas are checked against the limits from the header |

Eager loads, `Identify` and sequential readers (one frame) share one parser. There is no scaled or region decoding,
and no lenient repair: a truncated file, an image resource or a tagged block past the end of its section, an RLE row
of another length and an unknown compression are `InvalidImageContentException`. A typed load converts the decoded
image like `CloneAs`.

`PsdEncoder` writes a flat document whose composite image is the image:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_PsdSave;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SavePsd(Image image, string psdPath, string psbPath)
{
    // A flat document whose composite is the image; an image with transparency also gets one layer that holds it.
    // PackBits rows by default; the ICC profile, EXIF, XMP and the resolution are written as image resources
    image.Save(psdPath, new PsdEncoder { Compression = PsdCompression.RunLength });

    // The large document format: selected by the extension or by LargeDocument, and always above 30,000 pixels per side
    image.Save(psbPath);
}
```
<!-- endref -->

| | Encoding |
| --- | --- |
| Files | Version 1 (PSD), or version 2 (PSB) when a side is longer than 30,000 pixels or `LargeDocument` is set (`.psb`); at most 300,000 pixels per side |
| Color modes | Grayscale for the gray pixel formats, CMYK for `Cmyk32` and `Cmyk64` (stored inverted), RGB for the others; 8-bit formats → 8 bits, 16-bit formats → 16 bits, `RgbaFloat` and `RgbaHalf` → 32 bits (linear light: labeled `ColorTransferFunction.Linear` or with an ICC profile, `UnsupportedImageFeatureException` otherwise, following `MetadataHandling`) |
| Image data | Raw, or RLE (PackBits, the default) after a table of the length of every row; a PSD row compressed to more than 65,535 bytes is `UnsupportedImageFeatureException` (use `PsdCompression.None` or a PSB file) |
| Transparency | An image with a pixel that is not fully opaque gets the merged alpha channel and one layer (`Layer 0`, the canvas, normal blending), whose negative layer count flags the channel: in the layer info for 8 bits, in an `Lr16` or `Lr32` block after an empty layer info and global layer mask for 16 and 32 bits, as Photoshop writes them. The composite colors are matted over white, `round((c × α + max × (max − α)) / max)`, as Photoshop stores them (so a partly transparent pixel of 8 or 16 bits comes back rounded); the layer holds them as they are. An opaque image has no layer and no alpha channel |
| Metadata | Resolution (1005), ICC profile (1039), EXIF (1058, which carries an orientation), XMP (1060), and the version information (1057, a real composite); text entries and the other metadata follow `MetadataHandling` |
| Memory | The table of the compressed lengths (4 bytes per row of each channel) is computed before anything is written: every row is compressed twice. The pixels are not copied |

ImageMagick and `psd-tools` read the files (composite and layer); ImageMagick does not un-matte the gray composites with
alpha, whose stored samples it gives.

### DNG

DNG (Adobe Digital Negative, `.dng`) stores the raw samples of a camera sensor in a TIFF profile, with what a reader
needs to turn them into colors: the levels of the sensor, the color filter array, a camera profile and corrections. The
decoder is written from the DNG specification 1.7.1.0 and reuses the TIFF reader of the library for the directories, the
strips and tiles, Deflate and the predictors, lossless JPEG (through the JPEG decoder) and JPEG XL (through the JPEG XL
decoder). A DNG file is recognized by the `DNGVersion` tag of its first directory: `Image.DetectFormat` reports
`ImageFormat.Dng` when the prefix holds that directory (`ImageFormat.Tiff` otherwise), and `Identify` and `Load` always
tell. `Load` renders the raw image to `RgbaFloat` pixels of scene-referred linear light, the primaries of BT.709 and the
D65 white point (`ColorTransferFunction.Linear`), the size of the default crop; `ImageMetadata.DngProperties` holds the
version, the camera and the baseline exposure. `DngEncoder` writes linear raw data (see the encoding table below).
`ImageCollection` rejects DNG (a single raw image); a sequential `ImageReader` rejects it like a TIFF file.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Dng;format=md-fenced-code-block;dedent=true -->
```csharp
public static (Image<RgbaFloat> Rendering, Image<Rgba32> Display, string? Camera, float FirstLinearValue) ReadDng(string dngPath)
{
    // DNG files render to RgbaFloat: scene-referred linear light (BT.709 primaries), the size of the default crop
    var rendering = Image.Load<RgbaFloat>(dngPath);
    var camera = rendering.Metadata.DngProperties?.UniqueCameraModel;

    // The raw image before the demosaicing: the stored samples, the levels, the pattern and the linear values
    using var raw = DngRawImage.Load(dngPath);
    var row = new float[raw.ActiveArea.Width * raw.SamplesPerPixel];
    raw.CopyLinearRow(0, row);

    // The highlights are above 1: a display version tone maps them into 8-bit sRGB
    var display = Image.Load<Rgba32>(dngPath, new ImageDecodeOptions
    {
        Conversion = new PixelConversionOptions { ToneMapping = new HdrToneMappingOptions() },
    });
    return (rendering, display, camera, row[0]);
}
```
<!-- endref -->

The rendering follows the processing model of the specification, each stage in single precision computed in double
precision:

1. The stored samples (stage 1), and opcode list 1.
2. The linear values of the active area (stage 2): the linearization table, then `(value - black) / (white - maxBlack)`,
   the black level of a pixel being its entry of the repeating `BlackLevel` pattern (whose origin is the top-left corner
   of the active area) plus `BlackLevelDeltaH` of its column and `BlackLevelDeltaV` of its row; clipped to [0, 1]. Then
   opcode list 2. Without a `WhiteLevel` tag, the white level is the largest value of the bits of a sample (2^bits - 1, or 1
   for floats), also with a linearization table.
3. The demosaicing (stage 3): the color of a pixel is its sample; another color is the mean of the samples of that color
   in the smallest square window centered on the pixel (3x3, 5x5, ...) that holds at least one of them inside the active
   area. For a Bayer pattern this is the bilinear interpolation. Linear raw data is its own stage 3. Then opcode list 3.
4. The default crop, then each camera value is clipped to the camera neutral of the white balance (whose largest component
   is 1), then the camera to XYZ (D50) transform of chapter 6 of the specification, adapted to linear BT.709
   (D65) with Bradford, times 2 to the power of `BaselineExposure` plus `BaselineExposureOffset`.

The clipping of step 4, which the DNG SDK also does, keeps the clipped highlights neutral: every plane of a sensor saturates
at the same level, so without it a clipped white is magenta. With four colors, `AsShotNeutral` may be a camera value that no
color gives: it selects the white, and the neutral is the camera value of that white, as in the DNG SDK. The highlights are at most the white of the scene times the
exposure of step 4.

An image is rendered by bands of rows: `Load` holds its `RgbaFloat` pixels (16 bytes per pixel, so about 33 megapixels with the
default `MaxLiveAllocationBytes` of 512 MiB) and a few bands, or the pixels of another format when they are asked for
(`Image.Load<Rgba32>`: 4 bytes per pixel). A tone mapping also holds the linear samples (4 bytes per pixel for a color filter
array, 12 for linear raw data of three samples), and so do the opcodes that repair bad pixels and a list of several warps.
`DngRawImage` holds two values of 4 bytes per stored sample.

The demosaicing of the DNG SDK and of LibRaw are their own: no reader gives the pixels of another one. `DngRawImage`
gives what precedes the demosaicing, which does not depend on the reader: the stored samples (`CopyStoredRow`), the
linear values (`CopyLinearRow`), the pattern, the levels and the areas. Its stages 1 and 2 are those of `dng_validate`
(the DNG SDK) to within its 16-bit rounding, and the rendering differs from the one of `dng_validate` (with an identity
tone curve) by up to 12 levels of 8-bit sRGB, 0.3 on average, on the test scenes.

| | Reading |
| --- | --- |
| Structure | The SubIFD tree of the first directory (at most 64 directories, no cycle); the raw image is its first directory of `NewSubFileType` 0; a `DNGBackwardVersion` newer than 1.7.1 is `UnsupportedImageFeatureException` |
| Samples | `CFA` (one sample per pixel, any rectangular `CFAPattern` up to 16x16 and `CFAPlaneColor` of 1 to 4 colors) and `LinearRaw` (1 to 4 samples); integers of 8 to 16 bits (packed most significant bit first, whatever the byte order of the file) and floats of 16, 24 and 32 bits; strips and tiles of any size; `RowInterleaveFactor` and `ColumnInterleaveFactor` |
| Compression | None; Deflate (8) with no predictor, horizontal differencing (2) or the floating-point predictor (3), and their X2 and X4 variants (34892 to 34895); lossless JPEG (7), whose frames may have another shape and two components ("only the total sample counts need to match"); lossy JPEG (34892) of 8-bit linear raw data; JPEG XL (52546) |
| Levels | `LinearizationTable`, `BlackLevelRepeatDim`, `BlackLevel`, `BlackLevelDeltaH`, `BlackLevelDeltaV`, `WhiteLevel` (2^bits - 1 by default) |
| Geometry | `ActiveArea`; `DefaultCropOrigin` and `DefaultCropSize` (fractions rounded to whole pixels); `DefaultScale` other than 1 is rejected; the orientation is reported (`Metadata.Orientation`), never applied |
| Color | `ColorMatrix1/2`, `ForwardMatrix1/2` (used when both calibrations have one), `CameraCalibration1/2` (when `CameraCalibrationSignature` equals `ProfileCalibrationSignature`), `AnalogBalance`, `ReductionMatrix` not needed (the pseudo-inverse serves 4 colors); the white balance of `AsShotNeutral` (found by the iteration of chapter 6) or `AsShotWhiteXY` (D50 without either); two calibrations interpolated in inverse correlated color temperature (Robertson's method; the nominal temperatures of the EXIF light sources); without forward matrices, the Bradford adaptation from the white to D50, the neutral mapped to Y = 1; a monochrome image without color matrix is gray |
| Opcodes | WarpRectilinear (bilinear resampling), FixVignetteRadial, FixBadPixelsConstant and FixBadPixelsList (the mean of the good pixels of the same color two pixels away in the four directions, and for green the four diagonal neighbors), MapTable, MapPolynomial, GainMap (sampled at the center of each pixel), DeltaPerRow, DeltaPerColumn, ScalePerRow and ScalePerColumn; list 1 works on the stored values divided by 65,535 and rounds back; the warps and the vignette use the continuous coordinates of the image, as the DNG SDK does; the others are skipped when optional, and rejected otherwise |
| Metadata | `DngProperties` (`DNGVersion`, `DNGBackwardVersion`, `UniqueCameraModel`, `LocalizedCameraModel`, `Make`, `Model`, `CameraSerialNumber`, `ProfileName`, `BaselineExposure`); the XMP packet of the first directory; an EXIF profile assembled from the EXIF and GPS IFDs and the make, model, software, date, artist, copyright and description of the first directory; the ICC profiles of the file describe its previews, not the rendering |
| Previews | `AuxiliaryImageCollection` lists the previews (`Thumbnail`), alternate previews, transparency masks, depth maps (`Depth`), the enhanced image and the semantic masks (`Matte`), each decoded as a TIFF page |

Differences with the DNG SDK, measured with `dng_validate` 1.7.1 on the test scenes: it repairs bad pixels with an
interpolation of its own (the specification leaves it to the reader), it leaves the samples unchanged with DeltaPerRow
and DeltaPerColumn in opcode list 2 (the specification adds the deltas, as the library does), and its BlackLevelDeltaH
and BlackLevelDeltaV give linear values within 2 units of 1/65535. Region decoding renders the whole image and crops it;
a scaled decode is at full resolution (an exact scale is rejected).

`DngEncoder` writes the image as linear raw data, the rendered image a raw converter opens:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DngSave;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveDng(Image image, string dngPath)
{
    // Linear raw data whose camera color space is linear BT.709: the samples are stored as they are, with a table that
    // maps sRGB samples to linear values. Lossless JPEG tiles (Deflate for floating-point samples)
    image.Save(dngPath, new DngEncoder { Compression = DngCompression.LosslessJpeg, TileSize = 256 });
}
```
<!-- endref -->

| | Encoding |
| --- | --- |
| Structure | A little-endian TIFF file whose first directory is the raw image (`NewSubFileType` 0, `LinearRaw`, no preview), `DNGVersion` 1.4.0.0 (`DNGBackwardVersion` 1.1.0.0, 1.4.0.0 for floats), `UniqueCameraModel`, `Make`, `Model` and `Software` `Meziantou.Framework.Imaging`; the directory follows the image data, so the destination must be seekable |
| Samples | Monochrome (one sample) for the gray pixel formats, three samples otherwise; 8 and 16-bit integers as they are, `RgbaFloat` and `RgbaHalf` as 32-bit floats. An image labeled linear stores its linear values (white level the largest sample); an sRGB image stores its samples with a `LinearizationTable` of the sRGB transfer function (16-bit linear values, the precision of DNG), so `DngRawImage.CopyStoredRow` gives them back exactly. Floats must be finite and not negative; above 1, the white level is the smallest integer at least as large as the largest sample and `BaselineExposure` its base-2 logarithm |
| Compression | Lossless JPEG (the lossless process of the JPEG encoder, one component per sample) for integers, Deflate for floats (the defaults), or none; strips of about 64 KiB, or tiles (256 pixels for lossless JPEG, never larger than the image: LibRaw misreads the lossless JPEG tiles that are wider than the image) |
| Camera profile | The camera color space is linear BT.709 RGB: `ColorMatrix1` (XYZ to linear BT.709) and `ForwardMatrix1` (the inverse of the transform of the decoder) for `CalibrationIlluminant1` D65, `AsShotNeutral` 1, 1, 1, an identity `ProfileToneCurve` and `DefaultBlackRender` 1, so that a reader renders the colors of the image; the matrices are rationals of 6 decimals. `Image.Load` renders it back within 1E-5 |
| Metadata | The orientation (`Orientation` tag) and XMP; an ICC profile, EXIF, a resolution, text entries and a CICP description other than sRGB follow `MetadataHandling`; `DngProperties` is ignored |
| Not written | Transparency (an image with a pixel that is not fully opaque is `UnsupportedImageFeatureException`), CMYK, color filter arrays: `DngRawImage` gives no camera profile, so its mosaic cannot be written back faithfully |

`dng_validate` (DNG SDK 1.7.1) validates every combination of the tests without warning, its stages 1 and 2 are the stored
samples and linear values the library gives, and its rendering differs from the image by at most 0.0024 of sRGB. LibRaw
renders the integer files to the same linear values; it reads no floating-point DNG, and renders monochrome linear raw
data with a gain of its own.

### DDS

DDS (DirectDraw Surface) files hold the textures of Direct3D and of most game engines. The decoder is written from the
DDS reference of Microsoft Learn (`DDS_HEADER`, `DDS_PIXELFORMAT`, `DDS_HEADER_DXT10`), and its block decoders from the
Khronos Data Format Specification 1.3.1 (sections 18 to 20: S3TC, RGTC and BPTC) and the Direct3D 11 functional
specification; `DdsEncoder` writes it, with block compressors of its own (see "Writing DDS" below). `Image.Load` gives the top level of the first face or element (the first depth slice of
a volume texture); `ImageCollection.Load` gives every surface:

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DdsTexture;format=md-fenced-code-block;dedent=true -->
```csharp
public static IReadOnlyList<string> ExportCubeFaces(string ddsPath, string outputDirectory)
{
    // Image.Load gives the top level of the first face; a collection reaches every surface, decoded on demand
    using var texture = ImageCollection.Load(ddsPath);
    var written = new List<string>();
    foreach (var entry in texture.Entries)
    {
        // Each entry says where it is in the texture: keep the full-size level of every face
        if (entry.TextureSurface is not { MipLevel: 0, Face: { } face } surface)
            continue;

        var path = Path.Combine(outputDirectory, $"{surface.ArrayIndex}-{face}.png");
        using var image = entry.Decode();
        image.Save(path);
        written.Add(path);
    }

    return written;
}
```
<!-- endref -->

| Feature | Decoding |
| --- | --- |
| Header | The magic `DDS `, `DDS_HEADER` (`dwSize` 124) and `DDS_PIXELFORMAT` (`dwSize` 32), and `DDS_HEADER_DXT10` when the FourCC is `DX10`. The flags the programming guide says readers should not rely on (`DDSD_CAPS`, `DDSD_PIXELFORMAT`, `DDSD_MIPMAPCOUNT`, `DDSCAPS_TEXTURE`, `DDSCAPS_COMPLEX`) are not checked: `dwMipMapCount` gives the number of levels whatever its flag (0 is one level), and more levels than the size has are rejected |
| Block-compressed formats | BC1 (`DXT1`, DXGI 70 to 72; the three-color mode gives transparent black), BC2 (`DXT3`, 73 to 75), BC3 (`DXT5`, 76 to 78), BC4 (`ATI1`, `BC4U`, `BC4S`, 79 to 81), BC5 (`ATI2`, `BC5U`, `BC5S`, 82 to 84), BC6H (95, 96) and BC7 (97 to 99; the eight modes, and the reserved low byte 0, which decodes to 0). The texels of a block outside a surface whose size is not a multiple of 4 are not part of the image |
| Uncompressed formats | The DXGI formats R32G32B32A32_FLOAT, R32G32B32_FLOAT, R16G16B16A16_FLOAT and UNORM, R32G32_FLOAT, R10G10B10A2_UNORM, R11G11B10_FLOAT, R8G8B8A8_UNORM, SRGB and TYPELESS, R16G16_FLOAT and UNORM, R32_FLOAT, R8G8_UNORM, R16_FLOAT, R16_UNORM, R8_UNORM, A8_UNORM, R9G9B9E5_SHAREDEXP, B5G6R5_UNORM, B5G5R5A1_UNORM, B8G8R8A8 and B8G8R8X8 (UNORM, SRGB, TYPELESS) and B4G4R4A4_UNORM; the legacy bit masks of 8, 16, 24 and 32-bit pixels (`DDPF_RGB` with or without `DDPF_ALPHAPIXELS`, `DDPF_LUMINANCE`, `DDPF_ALPHA`), each mask a contiguous run of bits inside the pixel, read as written; the FourCC codes 36 (A16B16G16R16) and 111 to 116 (the floating-point formats of Direct3D 9) |
| Pixels | The lossless form of what the format stores: 8-bit samples (masks of up to 8 bits expanded to `round(v × 255 / max)`), 16-bit samples when a channel is wider (`round(v × 65535 / max)`), `RgbaHalf` for the half floats, BC6H, R11G11B10_FLOAT and R9G9B9E5_SHAREDEXP (every value of these formats is a half), `RgbaFloat` for the single-precision floats and the signed BC4 and BC5 formats (values in [-1, 1]). One channel (red, luminance) is gray, two channels are red and green with a blue of 0, A8 is an alpha mask, and a format without alpha is opaque |
| Precision of the blocks | BC7 (integer interpolation) and BC6H (half-float bit patterns) are exact. The specification defines BC1 to BC5 as real numbers: they are rounded once to the precision of the format, 8 bits for the unsigned ones (halves up) and multiples of 1/127 for the signed ones. DirectXTex gives the same values except for the midpoints of the three-color mode of BC1 that are exactly halfway between two 8-bit values, which its single-precision arithmetic rounds either way |
| Structure | Mipmaps; cube maps (`DDSCAPS2_CUBEMAP` with the faces it stores, or `DDS_RESOURCE_MISC_TEXTURECUBE` and an array of cube maps); texture arrays; volume textures (`DDSCAPS2_VOLUME` or `DDS_DIMENSION_TEXTURE3D`, `dwDepth` slices, halved with each level); 1D textures. The entries of the collection are the surfaces in file order (`ImageCollectionKind.TextureSurfaces`, `ImageCollectionEntry.TextureSurface`) |
| Sizes | The size of a surface is computed, never read: rows of `max(1, (width + 3) / 4)` blocks, or of `(width × bits + 7) / 8` bytes. `dwPitchOrLinearSize` must agree with it when its flag is set, and is ignored by [lenient decoding](#lenient-decoding) |
| Alpha | The alpha mode of the DX10 header: unknown, straight and custom keep the stored alpha; opaque ignores it (every pixel is opaque, and `MayHaveTransparency` is `false`); premultiplied (and `DXT2`, `DXT4`) is `UnsupportedImageFeatureException` |
| Colors | The `_SRGB` formats are labeled with the CICP description of sRGB (primaries 1, transfer characteristics 13), the floating-point formats `ColorTransferFunction.Linear`; the other formats are untagged. Nothing is converted |
| Limits | Each surface is a frame of the limits of its decode (`MaxWidth`, `MaxHeight`, `MaxFramePixels`); the surfaces of a collection count against `MaxFrames`, and a header whose data could not fit in a file is rejected before anything is allocated |

A load reads the headers and the first surface: the surfaces after it are not read, so a file whose later surfaces are
cut still loads, and its collection is `InvalidImageContentException` (it checks that the file holds every surface). A
full identification reads the first surface too. Unknown FourCC codes and DXGI formats, the video, palette, depth,
stencil, integer and signed normalized formats, and the typeless formats without a single reading are
`UnsupportedImageFeatureException`, from `Identify` too.

#### Writing DDS

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DdsEncode;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveDdsTextures(string albedoPath, IReadOnlyList<string> skyFacePaths, string outputDirectory)
{
    // A color texture: BC7 with sRGB colors, and the full chain of mipmaps averaged in linear light
    using (var albedo = Image.Load(albedoPath))
    {
        albedo.Save(Path.Combine(outputDirectory, "albedo.dds"), new DdsEncoder
        {
            TextureFormat = DdsTextureFormat.Bc7UnormSrgb,
            GenerateMipmaps = true,
        });
    }

    // A cube map: the six faces (+X, -X, +Y, -Y, +Z, -Z) are the entries of a collection of texture surfaces
    using var sky = ImageCollection.Create(ImageCollectionKind.TextureSurfaces);
    for (var i = 0; i < 6; i++)
    {
        using var face = Image.Load(skyFacePaths[i]);
        sky.Add(face, new TextureSurface(face: (CubeMapFace)i));
    }

    sky.Save(Path.Combine(outputDirectory, "sky.dds"), new DdsEncoder { TextureFormat = DdsTextureFormat.Bc1UnormSrgb, GenerateMipmaps = true });
}
```
<!-- endref -->

| Feature | Encoding (`DdsEncoder`) |
| --- | --- |
| Formats | `TextureFormat`: R8G8B8A8 and B8G8R8A8 (UNORM and SRGB), R8, R8G8, R16, R16G16B16A16 (UNORM and FLOAT), R32G32B32A32_FLOAT, BC1, BC2, BC3, BC7 (UNORM and SRGB), BC4, BC5 (UNORM and SNORM), BC6H (UF16 and SF16). `null` (the default) is the uncompressed format that keeps the pixels: R8G8B8A8_UNORM, R8_UNORM or R16_UNORM for gray, R16G16B16A16_UNORM for 16-bit pixels, the FLOAT formats for floating-point pixels |
| Header | `HeaderVersion`: the legacy header (FourCC `DXT1`, `DXT3`, `DXT5`, `BC4U`, `BC4S`, `ATI2`, `BC5S`, the codes 36, 113, 116, bit masks) when it can describe the texture, otherwise `DDS_HEADER_DXT10` (the `_SRGB` formats, BC6H, BC7, arrays); `Legacy` rejects the others, `Dx10` always writes the extension (alpha mode unknown) |
| Structure | One surface (`Image.Save`), or cube maps, texture arrays and arrays of cube maps from an `ImageCollection` of `TextureSurfaces` (all six faces, the same levels for every face and element, each level of the size of the chain). `GenerateMipmaps` writes the full chain to 1x1: each level averages the texels it covers (box filter, exact areas for odd sizes), weighted by alpha, in linear light for sRGB-encoded integer samples (a rational approximation of the sRGB function evaluated with fused multiply-adds, the inverse by a search over the codes: the same on every platform). No volume textures |
| Block compressors | Written from the specifications: BC1 to BC5 (principal axis and least squares; thorough: cluster fit and endpoint search; solid colors from tables, within 1 of the color), BC7 (fast: mode 6, modes 4 and 5 for varying alpha, the best two-subset partition of modes 1, 3 and 7 for blocks the first fit badly; thorough: the eight modes, rotations, index selections, ranked partitions, P-bit and endpoint search; constant alpha kept exactly), BC6H (fast: the one-subset modes; thorough: the ten two-subset modes on the best partitions; error measured on the half bit patterns). `Quality` selects `Fast` or `Thorough` (the default). The output is deterministic |
| Losses | Pixels of more bits than the format need `AllowBitDepthReduction`; channels the format lacks (alpha, color of a one-channel format, blue of a two-channel format) need `AllowChannelReduction`; values a floating-point or signed format cannot store (above 65,504 or negative for BC6H, outside [-1, 1] for the SNORM formats) are rejected |
| Colors | The `_SRGB` formats declare sRGB samples; the floating-point and signed formats linear light (an image labeled otherwise follows `MetadataHandling`); the UNORM formats are untagged, so an image labeled linear follows `MetadataHandling`. No other metadata |
| Memory | The encoded levels of every surface, plus the pixels of at most two levels of one surface while mipmaps are generated, are charged to `MaxLiveAllocationBytes`. The rows of the image are read in place when its pixel format has the samples of the texture format, and converted to a copy otherwise. An 8192x8192 `Rgba32` image is saved uncompressed with its mipmaps within the default limits |
| Parallelism | With `ImageConfiguration.MaxDegreeOfParallelism` above 1, the rows of blocks of a block-compressed surface of at least 65,536 pixels, and of its mipmaps, are encoded by up to that many workers; the file is that of one worker. With 8 workers instead of one, 512x512 images are encoded about 6 times faster in BC1, BC7, ETC2 and ASTC 4x4 at the `Thorough` level, on an Apple M5 Pro |

### DPX

DPX files (`.dpx`, SMPTE ST 268, "File Format for Digital Moving-Picture Exchange") hold the frames of film scans and of
video in post-production and visual effects. The codec is written from SMPTE ST 268:2014 (DPX 2.0) and reads the files
of 268M-2003 (DPX 1.0) too, whose layout is the same. The magic number (`SDPX` or `XPDS`) gives the byte order of every
field and of the image data. The first image element is decoded; the others are counted in
`Metadata.DpxHeader.ImageElementCount` and not read (an element is not a page of a collection: elements share one
picture, such as an alpha element after a color one).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Dpx;format=md-fenced-code-block;dedent=true -->
```csharp
public static (string? TimeCode, DpxTransferCharacteristic Transfer) ConvertDpx(string dpxPath, string outputPath)
{
    // 10-bit components load as Rgb48: each code value v is the 16-bit sample round(v × 65535 / 1023)
    using var scan = Image.Load(dpxPath);

    // The headers are reported: the time code, the film edge code, the frame rate, and how the code values encode
    // light (printing densities are logarithmic: they are never converted implicitly)
    var header = scan.Metadata.DpxHeader!;

    // 10-bit components filled to 32-bit words with method A, big-endian; the orientation and the linear or BT.709
    // labels are written too
    scan.Save(outputPath, new DpxEncoder { BitDepth = 10, AllowBitDepthReduction = true });
    return (header.TimeCode, header.Transfer);
}
```
<!-- endref -->

| | Reading | Writing |
| --- | --- | --- |
| Descriptors | R, G, B, Y (`Gray8`, `Gray16`), A (`La16`, `La32`: black with alpha), RGB (`Rgb24`, `Rgb48`), RGBA and ABGR (`Rgba32`, `Rgba64`), Cb, Y, Cr 4:4:4 and 4:2:2 with or without alpha (converted to RGB), floating point as `RgbaFloat`. Other descriptors (depth, composite video, color difference alone, user defined) are `UnsupportedImageFeatureException` | Y for gray pixel formats, RGB for opaque images, RGBA otherwise |
| Components | 1, 8, 10, 12 and 16-bit integers scaled to the samples of the pixel format (`round(v × 65535 / max)` for 10 and 12 bits, 0 and 255 for 1 bit); 32-bit floats; 64-bit floats when single precision holds them exactly | 8, 10, 12, 16-bit integers (`round(v × (2^n - 1) / max)`), 32-bit floats; `BitDepth` (8-bit pixels: 8, 16-bit pixels: 16, floats: 32 by default) |
| Packing | Every line starts on a 32-bit word. 1 bit: from the least significant bit of each word (Table 3B, note 1); 8 bits: bytes; 16 bits: 16-bit words; 12 bits filled: one per 16-bit word, method A (padding bits at the bottom) or B (at the top); 10 bits filled: three per 32-bit word, method A or B, the first component of a word at its top for a multi-component element and at its bottom for a single-component one (figure C.3); 10 and 12 bits packed: from the least significant bit of each word | 10 bits filled with method A, 12 bits in 16-bit words with method A; big-endian (default) or little-endian (`DpxEncoder.ByteOrder`) |
| Cb, Y, Cr | The BT.709 matrix for the colorimetric specifications SMPTE ST 274 and BT.709, the BT.601 one otherwise; full range when the reference code values are 0 and `2^n - 1`, the nominal range of BT.601 otherwise; the chroma of a 4:2:2 element at the even columns, the odd ones the mean of their neighbors | Not written |
| Transfer | `Metadata.DpxHeader.Transfer` and `Colorimetric`; the linear transfer (2) is labeled `ColorTransferFunction.Linear`, with the CICP description (5, 8) or (6, 8) for the BT.601 colorimetries of 625 and 525 lines, the BT.709 and BT.601 transfers with their colorimetry as a CICP description; printing density and the other transfers have no label: the code values are never converted to linear light | Linear light as transfer 2 (BT.709 primaries, or BT.601 for the CICP descriptions (5, 8) and (6, 8)), the CICP descriptions of BT.709 and BT.601 as their codes, other images as user defined (0) with the BT.709 primaries; other descriptions follow `MetadataHandling` |
| Orientation | The eight orientation codes, reported as `Metadata.Orientation` and never applied | `Metadata.Orientation` |
| Headers | `Metadata.DpxHeader`: version, byte order, element count, descriptor, depth, packing, transfer, colorimetry, reference code values and quantities, file name, creation time, creator, project, copyright, source and input device; with the industry-specific headers (data after byte 2,048), the film edge code, format, frame position, sequence length, held count, frame rate, shutter angle, frame identification, slate, the SMPTE time code (`hh:mm:ss:ff`), user bits, interlace, field number, video signal standard, frame rate and gamma of the television header. The pixel aspect ratio is `Metadata.PixelAspectRatio` | The generic and industry-specific headers, the data at the 8 KiB offset the standard recommends; `Meziantou.Framework.Imaging` as creator, the other fields undefined; `Metadata.DpxHeader` is ignored |

The data of the first element start at its offset (or at the offset of field 2 when it is undefined), after the generic
headers; the user-defined data before it and the end-of-line padding are skipped, and the bytes after the last line
are not read. Run-length encoded and encrypted elements, signed components, reserved packings and encodings, and 1-bit
or floating-point Cb, Y, Cr components are `UnsupportedImageFeatureException`; an orientation code above 7, a number of
elements outside 1 to 8, an empty image, a bit depth outside Table 3A, a 4:2:2 element of an odd width, data that start
inside the generic headers and truncation are `InvalidImageContentException`. There is no lenient repair.

What the reference decoders do differently (each is a fixture of the corpus, cross-checked with FFmpeg, ImageMagick and
OpenImageIO): Table 1 of the standard says that the first datum of an RGB element is blue, but every writer stores red
first, and the library reads red first; OpenImageIO pads no line of 8, 12 or 16-bit components to a 32-bit word, and
ImageMagick none of 12 and 16-bit ones, so their files of odd widths decode to shifted lines; ImageMagick reads and
writes 1-bit components from the most significant bit; no reference decoder reads run-length encoded elements.

### Cineon

Kodak Cineon files (`.cin`, "Image File Format Proposal for Digital Pictures", draft 4.5) hold film scans, almost
always three channels of 10-bit printing densities. They are read, and written by `CineonEncoder`.

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Cineon;format=md-fenced-code-block;dedent=true -->
```csharp
public static int ConvertCineonToDpx(string cinPath, string dpxPath)
{
    // The 10-bit printing densities of a Cineon file load as Rgb48, as stored
    using var scan = Image.Load(cinPath);
    var bits = scan.Metadata.CineonHeader!.BitsPerSample;
    scan.Save(dpxPath, new DpxEncoder { BitDepth = bits == 10 ? 10 : null, AllowBitDepthReduction = true });
    return bits;
}
```
<!-- endref -->

| | Reading |
| --- | --- |
| Channels | One (`Gray8`, `Gray16`) or three (`Rgb24`, `Rgb48`) of the same size and depth, pixel interleaved; three channels are placed by their designators when they are the red, green and blue of one metric, in the order of the file otherwise (vendor-specific, reserved and undefined designators, and the sets `0, 0, 0` and `0, 1, 2` that ImageMagick and Blender write for RGB); designators that say that this order is not red, green and blue are `UnsupportedImageFeatureException`. One channel is gray, unless its designator is a red, green or blue of the universal metric (1 to 6), which is `UnsupportedImageFeatureException` |
| Samples | 1 to 16 bits, scaled to the samples of the pixel format; cells of 8, 16 or 32 bits (packing 1 to 6), left or right justified, one pixel per cell or, with the high bit of the packing, shared by consecutive pixels; every line starts on a new cell. 8 and 16-bit samples are a stream of bytes and of 16-bit words whose lines end on a cell boundary, as ImageMagick, OpenImageIO and Blender read them whatever the packing, unless the total file size and the data offset of the header give exactly the size of one pixel per cell, as the format says, and not the one of a stream (the designators `0, 0, 0` of ImageMagick, whose total size is unrelated, always mean a stream) |
| Orientation | The eight orientation codes, reported as `Metadata.Orientation` and never applied |
| Header | `Metadata.CineonHeader`: version, byte order, designators, depth, minimum and maximum code values and quantities, chromaticities, packing, image sense, label, file name and dates, offsets, source, device and pitch, gamma; with the motion-picture section (when the header declares at least its 1,024 bytes as the length of the industry section, after the generic one), the KEYKODE edge code, format, frame position and rate, frame attribute, slate |

The image data start at the offset of field 1.2, after the generic section. Images of 2 or 4 to 8 channels, line or
channel interleaving, channels of different sizes or depths, signed samples, samples of more than 16 bits and bit fields
(packing 0) of samples other than 8 and 16 bits are `UnsupportedImageFeatureException`. Printing densities are never
converted to linear light, and a negative image is not inverted (`CineonHeader.IsNegative`).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_CineonSave;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveCineon(string cinPath, string outputPath)
{
    // The header of a loaded Cineon file (the film, the scanner, the designators and ranges of the channels) is copied
    using var scan = Image.Load(cinPath);

    // 10-bit code values by default for 8-bit pixels, packed one RGB pixel per 32-bit word (packing 5): 16-bit pixels are
    // written with 16 bits unless the reduction is allowed
    scan.Save(outputPath, new CineonEncoder { BitDepth = 10, AllowBitDepthReduction = true });
}
```
<!-- endref -->

| | Encoding |
| --- | --- |
| Layout | Big-endian, the generic and motion-picture sections (2,048 bytes), then the image data: pixel interleaved, unsigned. 10 bits: packing 5 (32-bit cells, left justified), one RGB pixel per word (red in the 10 most significant bits), three gray samples per word; 8 and 16 bits: a stream of bytes or of 16-bit words, each line ending on a 32-bit word, packing 0 with the end-of-line padding for RGB and 5 for gray |
| Samples | One channel for the gray pixel formats, three otherwise; 10 bits for 8-bit pixels (their values come back exactly), 16 bits for 16-bit ones; `BitDepth` 8, 10 or 16 (`round(v × (2^n − 1) / max)`), fewer bits than 16-bit pixels with `AllowBitDepthReduction`. No transparency (an image with a pixel that is not fully opaque is `UnsupportedImageFeatureException`), no CMYK; floating-point pixels follow `FloatingPointConversion` |
| Header | The fields of `Metadata.CineonHeader` (label, file and source names and dates, offsets, device, pitch, gamma, chromaticities, image sense, edge code, film format, frame position, rate and attribute, slate); the designators and the minimum and maximum code values and quantities of the channels when their number matches (undefined ones stay undefined, and the code values of another depth are scaled, `v × (2^n − 1) / (2^m − 1)`), the printing densities of the universal metric (black and white for one channel), 0 to 2^n − 1 and 0 to 2.048 otherwise. A text longer than its field, not Latin-1 or of 0xFF characters only (an undefined field) is `UnsupportedImageFeatureException`; code values that cannot be scaled and designators that are not red, green and blue (or that are one of these colors, for one channel) follow `MetadataHandling`. The orientation is written as its code; the other metadata follows `MetadataHandling` |

OpenImageIO and ImageMagick read the code values of every depth (ImageMagick once the colorspace is set to sRGB, or Gray
for one channel, since it converts from log otherwise); ImageMagick reads the three 10-bit gray samples of a word from
its least significant bits. FFmpeg has no Kodak Cineon decoder.

### KTX 2.0

KTX 2.0 files (`.ktx2`, Khronos Texture) hold GPU textures: images of one to three dimensions, arrays of them, cube
maps and their mip levels, in one of the `VkFormat` formats of Vulkan, block-compressed or not, and optionally
supercompressed. The codec is written from the KTX File Format Specification 2.0 (revision 4), the Khronos Data
Format Specification 1.4 (the data format descriptor and the BCn, ETC2, EAC, ASTC and UASTC block formats) and the BasisLZ
appendices of the KTX specification. `Ktx2Encoder` writes it (see "Writing KTX 2.0" below).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Ktx2;format=md-fenced-code-block;dedent=true -->
```csharp
public static IReadOnlyList<string> ExportKtx2Levels(string ktx2Path, string outputDirectory)
{
    // Image.Load decodes the base level of the first face of the first layer (or the frames of an animation)
    using (var texture = Image.Load(ktx2Path))
    {
        texture.Save(Path.Combine(outputDirectory, "base.png"));
    }

    // Every level, layer, face and depth slice is an entry of a collection, decoded on demand
    var files = new List<string>();
    using var collection = ImageCollection.Load(ktx2Path);
    foreach (var entry in collection.Entries)
    {
        if (entry.TextureSurface is { ArrayIndex: 0, Face: null or CubeMapFace.PositiveX, DepthSlice: 0, MipLevel: var level })
        {
            using var image = entry.Decode();
            var path = Path.Combine(outputDirectory, $"level-{level}.png");
            image.Save(path);
            files.Add(path);
        }
    }

    return files;
}
```
<!-- endref -->

A texture is a random-access container, like TIFF: `ImageCollection.Load` gives every subresource as an entry of the
kind `ImageCollectionKind.TextureSurfaces`, in the order layer, face, level, depth slice, each with its
`ImageCollectionEntry.TextureSurface` (mip level, array element, `CubeMapFace` of a cube map or `null`, depth slice).
`Image.Load` and `Image.Identify` give the first entry, the base level of the first face of the first layer, and
report the number of entries in `ImageInfo.CollectionEntryCount`; an array texture with `KTXanimData` loads as an
animation of its layers (base level), with the duration and the loop count of the key. `Image.OpenReader` rejects KTX
2.0, and the asynchronous entry points buffer the file under `MaxEncodedBytes`.

| | Decoding |
| --- | --- |
| Structure | The header, the index and the level index; one-dimensional (height 1), two-dimensional and three-dimensional textures, arrays, cube maps and cube map arrays; the levels from the smallest one, `levelCount` 0 as the base level only; every section checked against the length of the file and the others |
| Data format descriptor | The basic descriptor block must describe the `vkFormat`: color model, texel block size, bytes of the plane (or 0 in a supercompressed file, as earlier revisions wrote), and the channel, offset, length and qualifiers of each sample (their bounds are not compared); the transfer function of an `_SRGB` format must be sRGB; other descriptor blocks are skipped |
| Supercompression | None, Zstandard (frames, skippable frames skipped, checksums verified), ZLIB (the Adler-32 checksum verified) and BasisLZ (the global codebooks and the slices of each image, P-frames of animations); a level must inflate to exactly the length its images have |
| Uncompressed formats | `R8` to `R8G8B8A8` and `B8G8R8(A8)` UNORM and sRGB, `A8B8G8R8_PACK32`, `R16` to `R16G16B16A16` UNORM and SFLOAT, `R32` to `R32G32B32A32` SFLOAT, `A2R10G10B10` and `A2B10G10R10`, the 16-bit packed formats (`R5G6B5`, `B5G6R5`, `R4G4B4A4`, `B4G4R4A4`, `R5G5B5A1`, `B5G5R5A1`, `A1R5G5B5`), `B10G11R11_UFLOAT` and `E5B9G9R9_UFLOAT`. A packed component of 1 to 6 bits becomes the nearest 8-bit value of its fraction, one of 10 bits the nearest 16-bit value; the 11-bit, 10-bit and shared-exponent floats are exact halves |
| BCn | `BC1_RGB` (opaque: the transparent texel of the three-color mode is black), `BC1_RGBA`, `BC2` and `BC3`, UNORM and sRGB, and `BC7` UNORM and sRGB as 8-bit samples; `BC4` (red) and `BC5` (red and green) UNORM as 8-bit samples, SNORM as `RgbaFloat` values in [-1, 1]; `BC6H` UFLOAT and SFLOAT as `RgbaHalf`. The blocks are decoded by the decoders of DDS (Khronos Data Format Specification, sections 18 to 20) |
| ETC2 and EAC | `ETC2_R8G8B8`, `R8G8B8A1` (punchthrough alpha) and `R8G8B8A8`, UNORM and sRGB, as 8-bit samples; `EAC_R11` and `EAC_R11G11` as 16-bit samples (the 11-bit values extended by bit replication, as the specification does), their signed variants as `RgbaFloat` (the value divided by 1023, from -1 to 1) |
| ASTC | Two-dimensional blocks of every size from 4x4 to 12x12: sRGB formats as 8-bit samples (the sRGB operation mode); UNORM formats as `RgbaHalf` (decode_float16, the default of KTX section 5.7), or 8-bit samples when `KTXastcDecodeMode` is `unorm8` (decode_unorm8); SFLOAT (HDR) formats as `RgbaHalf`. An illegal block, an HDR endpoint mode or an HDR void extent in an LDR format (the error color of the specification) is `InvalidImageContentException` |
| Basis Universal | ETC1S slices of BasisLZ (their alpha slice, or the second component of RRR and GGG) and UASTC blocks, decoded directly to 8-bit RGBA (not transcoded to a GPU format); a UASTC texture with the sRGB transfer function expands its endpoints with 0x80, as an ASTC sRGB decoder does (section 25.7.2.8) |
| Channels | The channels a format lacks are 0, and alpha 1 (section 5.4), as a GPU samples them: an `R8` texture is red, a luminance texture says so with the swizzle `rrr1`. `KTXswizzle` is applied; the image is gray when its three colors are the same channel, and has alpha unless alpha is the constant 1. `ImageInfo.ColorModel` and `MayHaveTransparency` describe the texture: a color texture without alpha, such as `R32G32B32_SFLOAT` or BC6H, is `Rgb` and opaque, although it decodes to `RgbaHalf` or `RgbaFloat` |
| Color | The transfer function and the primaries of the descriptor: BT.709 (or unspecified) primaries with the sRGB or the linear transfer function are the `ColorTransferFunction.Srgb` or `Linear` label (an unspecified transfer function is untagged, assumed sRGB); other primaries and transfer functions are a CICP description (`Metadata.Cicp`) when H.273 enumerates them, and `UnsupportedImageFeatureException` otherwise. Floating-point and signed samples are linear light |
| Metadata | `Metadata.Ktx2Header`: the format, the sizes and counts, the color model, primaries and transfer function of the descriptor, and the key/value data (`KTXwriter`, `KTXwriterScParams`, `KTXastcDecodeMode` and any other key, as stored); `KTXorientation` is reported as `Metadata.Orientation` (`ru` is `BottomLeft`, `ld` `TopRight`, `lu` `BottomRight`), applied only by `AutoOrient`; `KTXcubemapIncomplete` faces are the layers they are stored as |

The key/value data and the data format descriptor are charged to `MaxMetadataBytes`; the size of the base level is
checked against `MaxWidth`, `MaxHeight` and `MaxFramePixels` before anything else is read, and each subresource when
it is decoded; `ImageCollection.Load` checks the number of subresources against `MaxFrames`. A supercompressed level
is inflated into a buffer of its uncompressed length, charged to `MaxLiveAllocationBytes`, and must produce exactly
that length: the expansion of a supercompressed level is bounded by the size of its images. Malformed structures,
descriptors that do not describe the format, duplicate keys, malformed `KTXorientation`, `KTXswizzle`,
`KTXanimData` or `KTXcubemapIncomplete` values and truncation are `InvalidImageContentException`; there is no lenient
repair.

UNORM textures are labeled linear (`ColorTransferFunction.Linear`), which most formats cannot store: saving one to PNG
or JPEG follows `ImageEncoder.MetadataHandling`, which rejects it by default. Relabel the image (normal maps and other
data are not colors) or convert it with `ConvertColorProfile` first.

#### Writing KTX 2.0

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Ktx2Encode;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SaveKtx2Texture(string inputPath, string outputPath)
{
    // ASTC 6x6 blocks (3.56 bits per texel); an image labeled sRGB (the default) gives ASTC_6x6_SRGB_BLOCK
    using var image = Image.Load(inputPath);
    image.Save(outputPath, new Ktx2Encoder
    {
        TextureFormat = Ktx2TextureFormat.Astc6x6,
        Quality = TextureCompressionQuality.Fast,
        GenerateMipmaps = true,
        Supercompression = Ktx2Supercompression.Zlib,
    });
}
```
<!-- endref -->

| Feature | Encoding (`Ktx2Encoder`) |
| --- | --- |
| Formats | `TextureFormat`: R8, R8G8, R8G8B8A8, R16, R16G16B16A16, R16G16B16A16_SFLOAT, R32G32B32A32_SFLOAT, BC1 (RGB, RGBA), BC2, BC3, BC4 and BC5 (UNORM, SNORM), BC6H (UFLOAT, SFLOAT), BC7, ETC2 (RGB, RGB A1, RGBA), EAC (R11, R11G11, UNORM and SNORM), ASTC LDR of the fourteen 2D block sizes. `null` (the default) is the uncompressed format that keeps the pixels. The `_SRGB` variant is written for an image labeled sRGB, `_UNORM` with the linear transfer function for an image labeled linear |
| Data format descriptor | The samples of the decoder's table, with the bounds of KTX-Software (0 and the largest value of unsigned samples, the extremes of signed ones, -1.0 and 1.0 for floats); the transfer function of the image (sRGB or linear; formats without an `_SRGB` variant carry it here) and the primaries of its CICP description when KTX has them (BT.709, BT.601, BT.2020, Display P3) |
| Key/value data | `KTXorientation` for the orientations without a transposition, `KTXswizzle` `rrr1` for the one-channel formats (read back as gray), `KTXwriter` |
| Structure | One level (`Image.Save`), or cube maps, array textures and arrays of cube maps from an `ImageCollection` of `TextureSurfaces`; `GenerateMipmaps` as for DDS. The levels are stored from the smallest, aligned to `lcm(block size, 4)`. `Supercompression` `Zlib` compresses each level (scheme 3). No 3D textures, Zstandard or Basis Universal |
| Block compressors | BCn as for DDS. ETC2 (fast: the individual and differential modes of ETC1 with both flips, and the planar mode; thorough: wider base color searches and the T and H modes); punchthrough alpha exact; EAC (the 16 tables, multipliers and bases around the range of the block; solid values exact). ASTC LDR: void-extent blocks for solid blocks, the LDR direct endpoint modes, weight grids and quantization levels that fit the block, ranked partitions and dual planes at the thorough level; never an HDR mode or an illegal block |
| Losses | As for DDS: `AllowBitDepthReduction` (16-bit pixels in the 8-bit formats, BCn, ETC2, ASTC, or the 11 bits of EAC), `AllowChannelReduction`, and the values of the floating-point and signed formats checked |
| Memory and parallelism | As for DDS; `Supercompression` also keeps the compressed levels in memory |

### JPEG XR

JPEG XR (ITU-T T.832 | ISO/IEC 29199-2; `.jxr`, and `.wdp` or `.hdp` under its former names, Windows Media Photo and HD
Photo) is the format of the HDR screenshots of Windows. The codec is fully managed: it follows the standard, with parts
ported from jxrlib, the reference implementation of Microsoft (see `THIRD-PARTY-NOTICES.md`).

<!-- ref:../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_JpegXr;format=md-fenced-code-block;dedent=true -->
```csharp
public static string ConvertJpegXr(string screenshotPath, string pngPath, string losslessPath, string lossyPath)
{
    // An HDR screenshot of Windows holds half-precision, linear-light pixels: a tone mapping brings its highlights
    // in the range of integer pixels, which are then encoded as sRGB for the PNG file
    using (var display = Image.Load<Rgba64>(screenshotPath, new ImageDecodeOptions
    {
        Conversion = new PixelConversionOptions { ToneMapping = new HdrToneMappingOptions() },
    }))
    {
        display.ConvertColorProfile(IccProfile.Srgb);
        display.Save(pngPath);
    }

    // Lossless by default: the pixels are stored with the precision they have
    using var image = Image.Load(screenshotPath);
    image.Save(losslessPath);

    // Lossy: the quality is on the scale of the JPEG encoder; the opacity stays exact
    image.Save(lossyPath, new JpegXrEncoder { Compression = JpegXrCompression.Lossy, Quality = 80 });

    var info = Image.Identify(losslessPath);
    return $"{info.Format} {info.Size.Width}x{info.Size.Height} {info.PixelFormat}";
}
```
<!-- endref -->

| Pixel format of the file | Loaded as |
| --- | --- |
| BlackWhite, 8bppGray | `Gray8` |
| 16bppGray | `Gray16` |
| 24bppRGB, 24bppBGR, 32bppRGB, 32bppBGR, 16bppBGR555, 16bppBGR565 | `Rgb24` |
| 32bppRGBA, 32bppBGRA, 32bppPRGBA, 32bppPBGRA | `Rgba32` |
| 48bppRGB, 32bppBGR101010 | `Rgb48` |
| 64bppRGBA, 64bppPRGBA | `Rgba64` |
| Half-precision gray; RGB and RGBA | `GrayHalf`; `RgbaHalf` |
| Single-precision and fixed-point gray; RGB and RGBA; 32bppRGBE | `GrayFloat`; `RgbaFloat` |
| 32bppCMYK, 64bppCMYK (and the CMYKDIRECT ones) | `Cmyk32`, `Cmyk64` |

Lossless files decode to the samples that were encoded, and lossy ones to the samples of jxrlib. The standard leaves the
interpolation of the 4:2:0 and 4:2:2 chroma to the decoder: the one of the library is the example of the standard, which
jxrlib uses too, and the Windows codec (WIC) uses another one, so its colors differ a little for these files. WIC also
turns the pixels of a file with an orientation, which the library only reports in `Metadata.Orientation`.

`JpegXrEncoder` writes one image in spatial order. `Compression` is lossless by default. `Quality` is on the scale of
`JpegEncoder.Quality`. The opacity is always lossless. Half-precision samples are stored as integers of their sign and
magnitude, so a lossless file gives them back exactly, except that a negative zero becomes a positive one.
Single-precision samples keep 13 bits of mantissa, and need `JpegXrCompression.Lossy`. An image of at most 16 pixels wide
with subsampled chroma cannot have two levels of overlap: `JpegXrOverlap.TwoLevels` is then written as one level.

## Limitations

Everything below is rejected explicitly (never decoded or encoded approximately) or documented as lossy.

| Area | Behavior |
| --- | --- |
| JPEG decoding | JPEG-LS mapping tables, sample precisions other than 8 and 12 bits in a frame that is not lossless, heights defined by DNL, other component counts than 1, 3 or 4, non-integral sampling ratios: `UnsupportedImageFeatureException` (also from `Identify`). CMYK/YCCK (four components): loaded as CMYK pixels by a typed load, or with `CmykConversion` (an ICC conversion to RGB; `UnsupportedImageFeatureException` for an untyped load without it, and for a file without CMYK profile when no profile is assumed) |
| JPEG encoding | CMYK only as 8-bit Huffman-coded baseline, no hierarchical or JPEG-LS output, no RGB except for lossless output, no point transform for lossless output; the progression of the progressive process is fixed. Optimized Huffman tables (`OptimizeHuffmanTables`), 12-bit and arithmetic-coded output keep the coefficients of the whole image in memory. One frame: animated images and posters are rejected (save one with `Frames[i].Save`); alpha requires `BackgroundColor`; `Rgba64`/`Gray16` require `AllowBitDepthReduction`; a gain map (`GainMap`) requires 8-bit Huffman-coded output |
| GIF decoding | Plain-text extensions (they require text rendering) are `UnsupportedImageFeatureException` (skipped without their text in [lenient decoding](#lenient-decoding)); the XMP and ICC application extensions are read as metadata and other unknown extensions are skipped; the background color index is never painted (cleared areas are transparent black) |
| GIF encoding | Lossy by design: at most 256 colors per frame (deterministic quantization, optional dithering), one transparent index (alpha thresholded or flattened, never partial); a local color table per frame, also with a shared palette (no global color table); full-canvas frames unless `OptimizeFrames` (no merging of equal frames, no reordering of frames); comments, an RGB ICC profile, an XMP packet and the pixel aspect ratios in 1/64 (no EXIF or resolution); at most 65,535 pixels per side, 655.35 s per frame and 65,536 plays |
| WebP decoding | VP8 interframes and frames that are not shown (never produced by WebP encoders): `UnsupportedImageFeatureException`; the `ANIM` background color is a hint and is never painted (disposed areas are transparent black); metadata of simple-layout files and text/resolution do not exist in WebP |
| WebP encoding | 8-bit RGB(A) only, a property of the format (gray written as RGB, 16-bit after explicit reduction, rounded or dithered); lossy output is 4:2:0, as VP8 defines it, and not pixel-exact; animations are full-canvas frames unless `OptimizeFrames` (one compression for every frame: no per-frame choice of lossy or lossless); an animation written to a non-seekable stream is kept in memory until completion (at most 2 GiB); at most 16,383 (lossy) or 16,384 (lossless) pixels per side, 16,777,215 ms per frame, 65,535 plays and 4 GiB per file |
| QOI | 8-bit RGB(A) only (gray written as RGB, 16-bit after explicit reduction); one still image; no metadata; the colorspace field is a label (no linear-to-sRGB conversion exists) |
| BMP | Decoding: no embedded JPEG/PNG payloads, no OS/2 Huffman 1D, no linked ICC profile; OS/2 bitmap arrays (`BA`) are not recognized; a 40-byte header is always a Windows header (an OS/2 2.x header of that length with Huffman 1D or RLE24 is read as `BI_BITFIELDS` or `BI_JPEG`); run-length streams are read strictly (nothing is clamped, the end-of-bitmap marker is required). Encoding: one still image; Windows headers only; run-length output for 4-bit and 8-bit indexed layouts only, bottom-up; indexed output needs one byte per pixel of working memory; no alpha below 32 bits (no 1-5-5-5 output); the resolution and an RGB ICC profile are the only metadata; the file must fit the 32-bit `bfSize` field |
| TGA | Decoding: 16-bit grayscale is always an 8-bit gray sample and an attribute byte, so a file that stores a 16-bit luminance is not read as one; premultiplied alpha (attributes type 4) is rejected and no other attributes type changes the decoded representation (an alpha channel the extension area calls absent or undefined is still decoded when the image descriptor declares it); the other fields of the extension area and the developer area are not interpreted; the input is read to its end and the bytes after the image data are buffered; truncation is only detected before the end of the image data. Encoding: true-color and grayscale only, bottom-up, one still image, at most 65,535 pixels per side; no color map, no 15/16-bit output, no metadata |
| Netpbm | Decoding: `Image.Load` reads the first image of a concatenation (`ImageCollection.Load` reads them all); tuple types other than the standard grayscale, RGB and alpha forms, and PAM headers without a tuple type, are rejected; the header is bounded at 65,536 bytes; truncation of a plain raster is not detectable. Encoding: one image, no metadata; the variant follows the pixel format, and a portable bitmap (`P1`/`P4`) is only written on request, from pixels that are exactly black or white (no threshold, no dithering); plain output and portable bitmaps have no alpha (PAM has no plain form) |
| TIFF | Decoding: the lossless process of old-style JPEG compression (6) and its samples other than 8 or 12 bits, the transparency-mask photometric interpretation, 16-bit ICC L\*a\*b\* data, JPEG-compressed YCbCr data in separate planes, the reversed fill order of JPEG and JPEG 2000 compressed data, sample widths other than 1, 2, 4, 8 and 16 bits (8 and 16 for RGB and CMYK, 8 for YCbCr, at most 8 for palette indexes; with JPEG compression, any width from 8 to 16 bits; signed samples of 8 or 16 bits and floating-point samples of 16, 24 or 32 bits, gray and RGB only, without JPEG or JPEG 2000 compression; no 64-bit floating-point samples), JPEG compression of samples of less than 8 bits, more than one extra sample, associated (premultiplied) or unspecified extra samples, alpha next to palette, YCbCr or packed grayscale samples, horizontal differencing (predictor 2) of floating-point samples (`tiffcp -c lzw:2` writes it; only predictor 3 is read for them) and the floating-point predictor of integer samples, the uncompressed mode of the CCITT compressions, the LZW bit order of TIFF 5.0 drafts, and JPEG-compressed YCbCr data that is not the full-range BT.601 data of JFIF, and JPEG 2000 compression of samples that are not 8 or 16 bits wide, of palette indexes, or of YCbCr data are all rejected with `UnsupportedImageFeatureException`; a CMYK page with alpha is loaded only with `CmykConversion`, and L\*a\*b\* pages only with `CieLabConversion`. Compressed data is never repaired (a damaged fax row is an error, not a white row). Subsampled chroma of pages that are not JPEG-compressed is replicated. No EXIF block, no sub-IFD, no unknown-tag round trip. Encoding: one page per `Image.Save` (use `ImageCollection.Save`), chunky samples or separate planes (`SeparatePlanes`; chunky samples only with JPEG compression), horizontal differencing only with Deflate or LZW, no tiles with JPEG compression, CMYK with the lossless compressions only, no signed samples, no half-precision or 24-bit floating-point samples (`RgbaHalf` pixels are written as 32-bit floats), no thresholding and no color reduction (the bilevel and palette layouts store a page exactly or reject it; 16-bit palette colors that are all multiples of 256 without being all multiples of 257 are rejected, since readers take them for 8-bit colors), Group 3 in one dimension only, one strip per JPEG page (at most 65,535 pixels per side, 8-bit samples, opaque pixels), a seekable destination required unless the document is one uncompressed page |
| ICO/CUR | Decoding: a top-down DIB payload, a DIB whose stored height is not doubled, an animated PNG payload, a DIB representation larger than 256 pixels per side and the DIB variants an icon payload cannot use (run-length encoding, embedded codecs, OS/2 headers) are rejected. Encoding: 32-bit DIB or still PNG payloads only (16-bit pixels need a PNG payload: `IconPayloadFormat.Dib` is rejected for them), at most 256 pixels per side, no metadata; an icon cannot store a hotspot |
| ANI | Decoding: raw bitmap frames (no icon flag), a frame without a representation of the canvas size and everything the ICO/CUR decoder rejects are `UnsupportedImageFeatureException`; the geometry fields and the sequence flag of the header are not used (the payloads and the `seq ` chunk are authoritative); PNG frames with different ICC profiles (a frame without profile, such as a DIB, differs from one that has a profile) or a grayscale one, unless `PixelConversionOptions.DiscardIncompatibleColorProfile` removes the profiles, are `UnsupportedImageFeatureException`; text and the other metadata inside a PNG frame are not retained, and an identification does not report the profile; `Image.OpenReader` does not read it. Encoding: one representation per frame, at most 256 pixels per side, whole jiffies, an infinite play count only, a title and an author as the only metadata, a seekable destination, at most 4 GiB per file |
| PNG/APNG | Default output follows the pixel format, including RGB 16-bit and gray+alpha 8/16-bit; grayscale below 8 bits requires `PngEncoder.Effort` 9, APNG delta rectangles `PngEncoder.OptimizeFrames` or the effort 9. Palettes are selected by `PngPixelLayout.Indexed`, `PngPixelLayout.Narrowest` (still images) or the effort 9, exact unless `AllowColorReduction` (a sequential writer fixes its palette from the first image; later frames must fit it, or are mapped to it with `AllowColorReduction`). Unknown critical chunks are rejected; unknown ancillary chunks that are not safe to copy are only written with `WriteUnsafeToCopyChunks`; Apple CgBI files are decoded with the precision their premultiplied colors keep (lossy for low alpha values) and never written |
| Metadata | Profiles are preserved and labeled, never applied implicitly (colors are converted only by `ConvertColorProfile` and `IccColorTransform`); EXIF orientation is reported, applied only by `AutoOrient`; extended XMP in JPEG is not supported; per-format storage limits are listed in [Metadata, color profiles and orientation](#metadata-color-profiles-and-orientation); unsupported items follow `MetadataHandling` (`Strict` throws by default) |
| Color management | ICC version 2, 4 and 5 (iccMAX, colorimetric connection space) grayscale, RGB and CMYK profiles (matrix-based, table-based and multi-process elements in `AToBx`/`BToAx` tags), device-link and abstract profiles in sequences of profiles, named color profiles through `IccNamedColorTransform` (full tint only for version 5): no spectral connection space, custom connection conditions, BRDF or multiplex connection, no color appearance, emission or reflectance element, no `D2Bx`/`B2Dx` tag, no other data color space; `ConvertColorProfile` keeps the pixel format (an RGB image cannot become grayscale or CMYK this way); CMYK pixels (`Cmyk32`, `Cmyk64`) are only read by JPEG, TIFF and PSD and written by JPEG and TIFF, and only moved (crop, flip, quarter turns, orientation) by the processing operations; the untyped load of a CMYK file needs `CmykConversionOptions`; CMYK JPEG output is baseline only; gamut mapping is per-channel clipping or a chroma reduction in Oklab, never a perceptual compression of in-gamut colors |
| Drawing | The sweep of a shape runs on one thread (the coverages of large shapes are computed and composited by several workers); past 1,048,576 crossings of its edges plus 64 per edge, the rows of a shape that remain are sampled on 16 lines per row, within 1/16 of the area of a pixel, instead of measured exactly; under a projective transformation of the canvas (or, for filters, one that turns or skews), shadows, blurs, filters and the glyphs a font draws with its own colors are drawn on an image of the plane at one resolution (the scale of the transformation at its origin, at most 4,194,304 pixels), and the end of the plane next to the horizon, where a drawing is at least 16 times smaller than at its nearest, is not drawn when that image would have less than a quarter of that resolution with it (a clip that leaves the horizon out keeps more), curves are cut no finer than for a factor of 65536 near the horizon, and a pen that does not scale strokes the parts of a closed contour that crosses the horizon as open contours; a filter graph has no input `BackgroundImage`, `BackgroundAlpha`, `FillPaint` or `StrokePaint`, and its region defaults to the canvas (not to the box of the drawing); a marker has no hole, and a stroke on one side of its path costs a clip; linear light is the light of the transfer function the image declares (sRGB when it declares none) or of the tone curves of its ICC profile, and a profile without tone curves has none; a color matrix is applied to the encoded sample values, also in linear light; the colors of a profile (`PaintProfile`) are those of the paints only (an image that is drawn is not converted), an RGB profile only, and never on PQ or HLG samples; without antialiasing, the glyphs a font draws with its own colors stay antialiased; a clip multiplies coverages; combined and simplified paths are made of segments; coordinates are limited to ±16,777,216 (what a transformation sends beyond is cut by that range); on a floating-point canvas, paints have 16-bit colors in [0, 1], layers, patterns, filters, shadows, blurs, masks and groups are drawn on images of 16-bit samples (what is drawn in them is clipped to [0, 1]), and what reads the canvas back (a backdrop layer, a backdrop blur, a group that is not isolated) or draws a floating-point image combines it through 16-bit colors, so its samples must be in [0, 1] (others are rejected with an `UnsupportedImageFeatureException`, never clipped) and are quantized to 1/65535 |
| Floating-point pixels | `RgbaFloat`, `RgbaHalf` and the gray `GrayFloat`, `GrayHalf`, `LaFloat` and `LaHalf`; OpenEXR, TIFF and DPX store them (Radiance HDR the color ones), the other encoders reduce them to 16-bit integers with `ImageEncoder.FloatingPointConversion`; Netpbm has no PFM support; HDR samples of the integer formats are 16-bit integers, converted to a standard dynamic range by an explicit tone mapping |
| Processing | `LinearSrgb` resizing and convolution accept untagged images, recognized sRGB/sGray profiles and CICP transfer characteristics that have a function; histograms, equalization and auto-levels work on the encoded samples (floating-point samples are binned to 65,536 levels from 0 to 1), and CLAHE does not pad a frame whose size is not a multiple of the tile grid (its tiles divide it as evenly as possible) |
| AVIF encoding | An image of a sequence is predicted from the previous image only, with one motion vector per block and the regular interpolation filter: no compound prediction (two references), global, warped or overlapped motion, or temporal motion vector prediction. Three tools were implemented, measured with the `avif-quality` report and left out because they did not make its sequences smaller: key frames at scene changes (the key frame of an image that follows a cut is 0.3 to 1.7% larger than the inter frame whose blocks are all intra, since it gives up the probabilities that the previous images adapted; `KeyFrameInterval` is how a sequence gets seek points), the split of the transform blocks of an inter block (0.01% in total: it keeps the largest transform of its size) and an interpolation filter per block (the same size at equal quality, for several times the encoding time). Two refinements of the motion search were measured the same way, on the bytes of the predicted images of its sequences at 256x192 and at equal quality (qualities 35 to 90), and left out: the motion vectors are refined to a quarter of a sample and compared by the sum of the absolute differences of their prediction. Comparing them by the absolute values of the Hadamard transform of the differences (SATD) went from 1.4% smaller to 0.8% larger depending on the sequence and the effort (2, 5 and 9; 0.1% larger on average); motion vectors in eighths of a sample (`allow_high_precision_mv`) were, at the efforts 5 and 9, 0.2 to 0.8% smaller on the motions by fractions of a sample (`drift`, `glide`) but 0.1 to 1.8% larger on the others (`pan`, `cut`, `zoom`), since every coded vector pays for the bit of its eighth. Each one also took about 15% more encoding time at effort 5. Intra block copy is for lossless images (only of identical blocks in an image sequence) and for lossy still images from effort 5 (a frame that copies blocks has no in-loop filter, so that below effort 9 an image of which less than half looks like the content of a screen has no copies), and its delay of five superblocks leaves small images out. The loop restoration has units of 256x256 samples. It is the Wiener filter at the efforts 0 to 2, nothing at the efforts 3 to 8 (the Wiener filter recovered nothing there in the report), and the Wiener or the self-guided filter for a lossy still image at the effort 9. Not used: quantizer deltas (a chroma delta was measured: it only trades luma for chroma, -1.3% at equal luma PSNR for +1.1% at equal RGB PSNR with +6, the reverse with -6), quantization matrices, CDEF strengths per block (one pair per frame, except for a lossy still image at the effort 9), super-resolution and film grain. No layered (progressive) output, and no grid for an image sequence. An image sequence of one image cannot store animation settings (it is read back as a still image): a single frame with animation settings is rejected. An image sequence needs a seekable destination and its frame count. The level of the stream is the lowest one whose picture size holds the image; the other limits of a level are not checked |
| AVIF decoding | Rejected with `UnsupportedImageFeatureException`: more than eight nested derivations, an image built from images of several color descriptions, an overlay whose sRGB fill color shows on an image that is not an sRGB one, an alpha plane of an overlay or of a grid of derived images, a derived image with more than 1,024 input images, an image built from more than 16,384 images (an image counts once for each derivation that uses it, since it is decoded for each), an alpha plane that is not presented as its derived color image, movie fragments that do not follow each other, have composition time offsets, precede their `moov` box or follow their samples, an edit list that selects a part of a fragmented sequence, edit lists that do not play the media forward at its rate (empty edits, a media rate other than 1, edits out of order or overlapping), an alpha track with another edit list than its color track, image sequences whose images change size, clean apertures that do not select whole samples, grid tiles that declare other transformations than their grid, large scale tile streams, reserved matrix coefficients, and matrix coefficients without the transfer characteristics or the primaries they are defined with (constant luminance without a transfer function, ICtCp with other transfer characteristics than PQ and HLG, chromaticity-derived coefficients without chromaticities). Not read: the images that are not the primary item (`AuxiliaryImageCollection` lists the thumbnails, auxiliary images and gain maps of the primary item), a `tkhd` matrix that is not a quarter turn or a mirror (the images are returned as stored), the content color volume (`cclv`) and the light levels and the mastering display of AV1 metadata units. A layered image is returned at its full quality only: its lower layers are not exposed as a progressive rendering. HDR samples are returned as stored: tone mapping is an explicit `ConvertColorProfile` with `ToneMapping` options |
| HEIC encoding | One slice per picture, without tiles: a picture is coded by one worker, and only the pictures of the tiles of a grid (`GridTileSize`) are coded concurrently. Only the large still images have wavefront streams, which decoders decode concurrently; the pictures of a sequence and the tiles of a grid have none. An image of a sequence is a P picture predicted from the previous image only: no B pictures, no second reference, no bi-prediction, no weighted prediction, no long-term reference, no scene change detection. Not used: intra coding blocks of 64x64 samples, PCM blocks, scaling lists, rate control (`Quality` is a quantizer, not a size: a still image of effort 3 or more adapts it to the smooth areas and the textures, an image sequence does not), searched deblocking offsets, and the tools of the range extensions (lossless output is the plain transform bypass of version 1, which every HEVC decoder reads: residual DPCM and cross-component prediction would make it smaller). No screen content tools: a lossless screenshot is larger than its PNG. An image is one picture unless `GridTileSize` asks for a grid. No premultiplied alpha, no `pasp`, mastering display or content light level box, no orientation for an image sequence, and the decoded picture hash is not written. An image of an odd size with subsampled chroma relies on the clean aperture of the file: libheif ignores the one of a sequence and shows one more column or row, which repeats the last one, and FFmpeg reports the even size of the coded pictures (its command-line tool then crops them to an even size). The readers upsample subsampled chroma each in their own way: the edges of a 4:2:0 or 4:2:2 image differ visibly from one reader to another, as they do for the files of any HEVC encoder. FFmpeg 9 decodes 12-bit lossy output of the coarsest quantizers (`Quality` 0 to 2) to other pictures than libde265, the HM reference decoder and this library, which agree. libheif reports the edit list of a sequence that plays once as unsupported, and plays it once. An image sequence of one image cannot store animation settings. An image sequence needs a seekable destination and its frame count |
| HEIC decoding | The container limitations of AVIF decoding apply (the two formats share their container), and the container features that only AVIF reads so far are rejected: derived images (`iden`, `iovl`, grids of derived images), fragmented files and edit lists that do not play the whole track (premultiplied alpha and the matrix coefficients that are not a linear matrix of the coded samples are read as for AVIF). Rejected with `UnsupportedImageFeatureException`: the screen content coding, multilayer and 3D extensions of HEVC, inter pictures of more than 12 bits (only the intra profiles allow 16 bits), luma and chroma samples of different bit depths, separate color planes, field sequences, extended precision processing, the alignment of the CABAC bypass bins (`cabac_bypass_alignment_enabled_flag`), the chroma sample positions of types 3 to 5, and an image sequence whose pictures change size. Only the base layer of a layered stream is decoded, and a layer selector (`lsel`) is rejected. Not presented: the other images of a file (thumbnails, depth maps and gain maps, which `AuxiliaryImageCollection` lists; the other photos of a burst; the video of a live photo, which is another file), the supplemental information of the bitstream other than its picture hashes (mastering display, content light level), and the `tkhd` matrix of an image sequence. A file whose bitstream has no video signal description and no `colr` box is read in limited range, as H.265 infers, with the BT.601 matrix: Apple ImageIO reads the same file with the BT.709 matrix, and libheif does not expand the samples of a monochrome image. The tiles and the rows of the wavefront of a picture are decoded concurrently only when they start at an entry point of a slice segment that holds several of them |
| JPEG XL | Decoding, rejected with `UnsupportedImageFeatureException` (also from `Identify` when the image header tells): integer samples of more than 24 bits, which a single-precision number cannot hold, grayscale floating-point samples with an ICC profile (the floating-point pixel formats are RGB), spot colors, CMYK with floating-point samples, samples of more than 16 bits, XYB color channels or premultiplied alpha, the layers of an image with premultiplied alpha (`JpegXlLayeredImage`; `Image.Load` composes them), a CMYK image loaded without `CmykConversion`, an XYB image whose ICC profile converts from the profile connection space with lookup tables (`BToA0` to `BToA2`) or from CIELAB (the samples of an XYB image are rendered to the color space of its profile through the colorants and the tone curves of any other matrix-based or monochrome profile), the PQ or HLG transfer function with primaries or a white point that CICP cannot express, a Modular frame stored as YCbCr with subsampled channels, restoration filters on a grayscale Modular frame, an upsampled frame with patches or splines whose extra channels have another resolution. Ignored: the preview frame, frame names, the intrinsic size, the JPEG reconstruction data (`jbrd`: `Image.Load` decodes a recompressed JPEG file to pixels, `JpegXlTranscoder` rebuilds the JPEG file), `jumb` and unknown boxes; depth, selection mask, thermal and the other extra channels than alpha and black are decoded and dropped. Samples of 1 to 16 bits other than 8 and 16 are scaled exactly to 8 or 16 bits. A lossy frame is decoded in floating point: the result is within a few sixteen-bit units of the reference decoders, not bit-exact. Progressive reading: whole sections only (the data of a section that is not complete are not shown), none for a frame of one section, for a Modular frame that is not squeezed, or for the frames that are not shown; an alpha channel that is not squeezed is opaque until it is decoded; the pixels of an intermediate rendering are not part of the contract. Encoding: no patches; `Image.Save` writes frames that replace the image, cropped only with `JpegXlEncoder.OptimizeFrames`, and layers with their offsets and blend modes are written by `JpegXlLayeredImage`, as a still image only; frame durations in whole milliseconds, no frame of an animation without duration; an EXIF orientation is written to the image header. Lossy encoding: DCTs of 8x8 to 64x64 samples only (no smaller transform, no identity or AFV transform), a quantization factor per block that is computed from the image once (the encoder does not decode its output to refine it), no patches, splines or noise; an ICC profile that is not sRGB, and the PQ and HLG transfer functions, are rejected (use lossless output, or convert the image) |
| JPEG recompression | `JpegXlTranscoder.RecompressJpeg` rejects with `UnsupportedImageFeatureException` what a JPEG XL frame cannot hold: four components (CMYK, YCCK), a sampling factor other than 1 or 2 (4:1:1), subsampled RGB components, arithmetic, lossless, hierarchical and 12-bit files, restart intervals of several lengths (the description of the file has one), a quantization table that no component uses unless it repeats the table defined before it, a Huffman table that uses the code of all ones, more than 65,535 bytes between two markers or 4,260,096 bytes after the end of image, more than 16,384 markers or 89 Huffman tables, more than 65,555 runs of blocks in a scan that an encoder would not write, and entropy-coded data that would not be rebuilt byte for byte (the output is always checked). The whole file is held in memory, with two bytes per coefficient. The reconstruction data (`jbrd`) are read wherever the container has them: every encoder writes them before the codestream; when they follow it, the frame is held as it is coded until they are read, and `HasJpegReconstructionData` reads the file to its end |
| JPEG 2000 | Decoding, rejected with `UnsupportedImageFeatureException` (also from `Identify` when the headers tell): samples of more than 16 bits, signed palette indexes, sYCC or CMYK channels of different depths (their colors are converted together; the channels of other images are each scaled from their own depth), a sub-sampled first component and sub-sampled components that are not the chrominances of an image of three components, more than four components without color specification, a premultiplied opacity, several opacity channels, an opacity of one color, channels that are not defined, the extensions of ISO/IEC 15444-2 (other wavelet filters, other component transformations, other regions of interest), files of the `jpm ` and `mjp2` brands, files of several codestreams or of a fragmented codestream, more than 30 bit-planes in a sub-band; for the high-throughput block coder: tile-components that mix both block coders, a code-block with several HT sets, and placeholder passes in another packet than the HT cleanup pass. CMYK is loaded only with `CmykConversion`. Not read: the intellectual property and XML boxes, the comments of the codestream. Signed samples are read offset by half their range; `Jpeg2000DecodingOptions.QualityLayerLimit` decodes the first quality layers only. Not available: a region decode reads the whole compressed data of each tile it meets. Encoding: code-blocks of 64x64 coefficients (fewer in small precincts), no SOP or EPH markers, no regions of interest, no progression order changes, no palette, no sub-sampling, no CMYK, no animation; the layers of an HTJ2K output hold whole code-blocks (one HT set each, without placeholder passes); a codestream stores no metadata |
| OpenEXR | Decoding, rejected with `UnsupportedImageFeatureException` (also from `Identify`): multi-part files unless `OpenExrDecodingOptions.Part` selects a part, deep data unless `OpenExrDecodingOptions.DeepData` flattens them (and deep data without `Z` or `A`), the LJ2K compression, the HTJ2K256 and HTJ2K32 compressions of FLOAT or UINT channels, channels other than R, G, B, A and Y (layers, depth, `RY`/`BY` chroma, extra channels: they would be lost) unless `OpenExrDecodingOptions.Layer` selects a layer, the chroma channels `RY` and `BY` also in a layer, sub-sampled color channels (a sub-sampled channel that a layer ignores is fine), a data window that leaves the display window (its pixels would be lost) unless `OpenExrDecodingOptions.WindowMode` crops it or decodes the data window, UINT samples that a float cannot hold exactly, and versions other than 2. The lower levels of mipmaps and ripmaps are decoded only on request (`OpenExrDecodingOptions.LevelX` and `LevelY`, `AuxiliaryImageCollection`), and the preview image by `AuxiliaryImageCollection` only. Not decoded: the attributes other than the windows, the chromaticities and the preview. Encoding: one still image, half or float samples (no UINT), mipmap and ripmap levels generated by the encoder only (no levels given by the caller), no preview image, no attributes other than the required ones, the chromaticities and the DWA level, linear light only
| DPX | Decoding: the first image element only (the others are counted, not read); run-length encoded and encrypted elements (no reference decoder reads the first), signed components, the depth, composite, color difference and user-defined descriptors, 1-bit and floating-point Cb, Y, Cr; 64-bit components single precision does not hold exactly; the transfer characteristic is reported, never applied (no implicit log-to-linear conversion; no logarithmic conversion helper). Encoding: one uncompressed RGB, RGBA or luma element, no Cb, Y, Cr, no 1-bit components, no packed (method 0) or method B output, no run-length encoding; the headers of a source file (`Metadata.DpxHeader`: time code, edge code, ...) are not written again |
| Cineon | Decoding: gray and RGB images of 1 to 16-bit samples, pixel interleaved: other channel counts, line and channel interleaving, channels of different sizes or depths, signed samples, designators that contradict RGB or gray and bit fields of samples other than 8 and 16 bits are rejected; printing densities are never converted to linear light. Encoding: 8, 10 and 16-bit gray and RGB, one frame, no alpha, packing 5 for 10 bits, no cells for 8 and 16-bit RGB |
| Radiance HDR | Decoding: XYZE pictures (identified, rejected by a load: no conversion of their CIE XYZ samples to RGB), `FORMAT` values other than RGBE and XYZE (hyperspectral pictures, other data); the exposure and the color correction are reported, never applied. Encoding: RGBE only, one still image in the standard orientation, no alpha (a background composites it), no negative or non-finite colors, no exposure, color correction, view or other header variable but the primaries, linear light only; the precision is that of RGBE, 8 bits of mantissa shared by the three colors |
| PSD | Decoding: the composite image only (layers, masks, adjustment layers, effects and blend modes are not rendered); a file without composite (`No composite image`), ZIP image data with a prediction of 1-bit samples, multichannel documents, 32-bit CMYK, 16 and 32-bit Lab and 32-bit duotone are `UnsupportedImageFeatureException` (the last four also from `Identify`); duotone documents are read as gray; CMYK needs a typed CMYK load or `CmykConversion`, and `CmykConversion` with transparency; Lab needs `CieLabConversion`; the extra channels that are not the merged alpha are skipped; the thumbnail, IPTC and the other image resources are not read; no scaled or region decoding. Encoding: flat gray, RGB and CMYK documents (one layer only for transparency), raw or PackBits: no layers of the caller, no ZIP, no bitmap, indexed, duotone or Lab documents; the colors of partly transparent pixels are matted over white in the composite, as Photoshop stores them |
| DNG | Decoding: vendor raw formats (CR2/CR3, NEF, ARW, RAF, ORF, ...) are not read: they are not documented. Rejected with `UnsupportedImageFeatureException` (also from `Identify`): staggered color filter arrays (`CFALayout` other than 1), non-square pixels (`DefaultScale`), a third calibration and custom illuminants (DNG 1.6), signed and 17- to 32-bit integer samples, planar raw data, `SubTileBlockSize`, a `DNGBackwardVersion` newer than 1.7.1, and the required opcodes WarpFisheye, TrimBounds, WarpRectilinear2 and those of later versions (skipped when optional, and in [lenient decoding](#lenient-decoding)). The rendering is colorimetric: the hue/saturation maps, look table, tone curve and gain table map of the profile, the default user crop and the noise and sharpening hints are not applied. The demosaicing is bilinear (documented, deterministic): it matches no other reader pixel for pixel (the DNG SDK differs by up to 12 levels of 8-bit sRGB at the edges and in the gradients of the test scenes, LibRaw more); the stages before it are exact (`DngRawImage`). The previews are decoded as TIFF pages without their `PreviewColorSpace`. Lossless JPEG frames of DNG 1.0 (the 16-bit deviation of their encoder) are read as the JPEG specification codes them. Encoding: linear raw data only: no color filter array, no transparency, no CMYK, no preview, no EXIF |
| DDS | Encoding: no volume textures, no partial cube maps, and the formats listed in the support matrix only (no packed 16-bit, 10-bit, shared-exponent or typeless formats). Decoding, rejected with `UnsupportedImageFeatureException`: premultiplied alpha (`DXT2`, `DXT4`, `DDS_ALPHA_MODE_PREMULTIPLIED`; the library never divides colors by their alpha), video and palette formats (YUY2, NV12, P8...), depth and stencil formats, integer (`_UINT`, `_SINT`) and most signed normalized formats, the typeless formats without a single reading (`BC6H_TYPELESS`, `R32G32B32A32_TYPELESS`...), channels wider than 16 bits; the masks of a legacy header are read as written (DirectXTex swaps red and blue in the 10:10:10:2 layouts) |
| KTX 2.0 | Encoding: no 3D textures, no ASTC HDR blocks (the ASTC encoder writes LDR endpoint modes only), no Basis Universal (ETC1S, UASTC), no Zstandard (ZLIB only), no packed formats. Decoding, rejected with `UnsupportedImageFeatureException` (also from `Identify`): PVRTC; the YCbCr formats (subsampled and multi-planar); 3D ASTC blocks; depth and stencil formats; the uncompressed SNORM, integer, `SCALED` and 64-bit formats; vendor supercompression schemes; premultiplied alpha (`KHR_DF_FLAG_ALPHA_PREMULTIPLIED`: dividing by alpha would lose precision); `VK_FORMAT_UNDEFINED` with a color model other than ETC1S and UASTC; primaries or transfer functions H.273 does not enumerate (ACES, Adobe RGB, PAL 525, BT.1886, S-Log, ...), and floating-point samples with a non-linear transfer function. The UASTC HDR files of basisu 2 (`ASTC_4x4_SFLOAT` with the color model 167, which the specification does not define) are rejected too. `KTXastcDecodeMode` `rgb9e5` is reported only (halves are kept). The ASTC error color and the UASTC reserved mode are `InvalidImageContentException`. The depth axis of `KTXorientation` (`i`, `o`) is reported, not applied |
| JPEG XR | Decoding, rejected with `UnsupportedImageFeatureException` (also from `Identify`): CMYK with an alpha channel, the N-channel pixel formats, unknown pixel formats, other versions of the codestream than the standard and its preliminary one, tile stretching. 32-bit fixed-point samples are rounded to single precision, and premultiplied colors are divided by their alpha and rounded. The image is always decoded whole, on one thread, and a sequential `ImageReader` does not read the format. Encoding: no lossless single-precision samples, no gray with alpha (written as RGBA), no frequency order, no trimmed bands, no premultiplied alpha; of EXIF, the thumbnail, the interoperability directory and the tags of the layout of a TIFF image are dropped |
| Text | In vertical lines, no compression of punctuation; ruby annotations only over their base, without overhang; a synthetic bold is not in the path of a layout nor in a stroked text; the pen of a style (`TextStyle.Outline`) strokes glyphs, not decorations, and has a width in pixels that a text fitted to a box does not scale; a text is fitted to a box by trying sizes, each with a whole layout; greedy line breaking by default, optimal (total-fit) breaking without fitness classes; justification without kashida and without priorities; no device adjustment of positions; hinting is opt-in (`TextLayoutOptions.Hinting`), without the variations of the control values (`cvar`) and without the hints of CFF outlines; subpixel (LCD) rendering is opt-in (`TextLayoutOptions.SubpixelRendering`), for layouts filled at a point with a solid color on 8- and 16-bit RGB images; an installed font is never used by itself: it is loaded with `Font.LoadInstalled`, or used for the characters the fonts of a stack lack with `FontStack.WithInstalledFallback`, whose choice depends on the fonts of the machine; along a path, glyphs are turned but not warped; see [Text](#text) |
| Fonts | No font of the system unless one is asked for (`Font.LoadInstalled`, `FontStack.WithInstalledFallback`, `SystemFontCollection`), no bitmap font outside OpenType (BDF, PCF, `.fon`), no bitmap glyph of several bits per pixel without colors, no multiple master, CID-keyed or stroked Type 1 font and no Type 3 font, no hints of CFF outlines and Type 1 fonts; see [Fonts](#fonts) |
| API | Custom pixel types (`ICustomPixel<TSelf>`) convert from and to a built-in storage format, which the image stores: `Image<TPixel>`, the codecs, the readers and writers and the processing operations take the built-in pixel types only; the extension points are custom codecs and encoders, custom pixel operations, custom pixel types and a buffer allocator ([Extension points](#extension-points)); implementation types are internal |
