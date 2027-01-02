---
title: Saving images
description: Save to a file or a stream, choose the format and its settings, handle what the format cannot store.
---

[Save](cref:Meziantou.Framework.Imaging.Image.Save) encodes an image to a file or a stream. This page shows how the format is chosen, what is checked before anything is written, and how to tell the library what to do with what the format cannot store.

## Choose the format from the extension

`image.Save(path)` chooses the encoder from the extension of the file, case-insensitively, with default settings:

| Extension | Format |
| --- | --- |
| `.png` | PNG, or APNG when the image is animated |
| `.apng` | APNG, always |
| `.gif` | GIF |
| `.jpg`, `.jpeg` | JPEG |
| `.webp` | WebP, lossless |
| `.avif`, `.avifs` | AVIF, lossless |
| `.heic`, `.heif`, `.heics`, `.heifs` | HEIC, lossless |
| `.jxl` | JPEG XL, lossless |
| `.jp2` | JPEG 2000 file, lossless |
| `.j2k`, `.j2c`, `.jpc` | JPEG 2000 codestream, lossless |
| `.jph`, `.jhc` | HTJ2K (high-throughput JPEG 2000) file or codestream, lossless |
| `.jxr`, `.wdp`, `.hdp` | JPEG XR, lossless |
| `.tif`, `.tiff` | TIFF |
| `.bmp`, `.dib` | BMP |
| `.tga`, `.icb`, `.vda`, `.vst` | TGA |
| `.qoi` | QOI |
| `.pnm`, `.pam`, `.ppm`, `.pgm` | Netpbm |
| `.pbm` | Netpbm portable bitmap, from black and white pixels only |
| `.ico` | Icon |
| `.cur` | Cursor |
| `.ani` | Animated cursor |
| `.exr` | OpenEXR, ZIP compression |
| `.psd`, `.psb` | Adobe Photoshop flat document, PackBits; `.psb` is the large document format |
| `.dng` | DNG linear raw data, lossless JPEG |
| `.cin` | Kodak Cineon, 10 bits for 8-bit pixels |

Any other extension throws an `ArgumentException`. The JPEG 2000 extensions `.jpx` and `.jpf` are read, not written.

To choose the format from a name or a request rather than from the path of the file:

- [ImageEncoder.FromFileExtension](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.FromFileExtension) returns the encoder of this table for an extension, with or without its period (`.png` or `png`).
- [ImageEncoder.Create](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.Create) returns the default encoder of an [ImageFormat](cref:Meziantou.Framework.Imaging.ImageFormat).
- [ImageFormatInfo](cref:Meziantou.Framework.Imaging.ImageFormatInfo) gives the name of a format, its media type (to set a `Content-Type`), its other media types and its extensions, the preferred one first. [TryGetByFileExtension](cref:Meziantou.Framework.Imaging.ImageFormatInfo.TryGetByFileExtension) and [TryGetByMimeType](cref:Meziantou.Framework.Imaging.ImageFormatInfo.TryGetByMimeType) find the format of an extension or of a media type, such as the value of an `Accept` or `Content-Type` header item. Each extension and each media type belongs to one format only.

## Choose the format and its settings

Pass an encoder to choose the format and its options. The encoder decides the format, whatever the extension:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/ReadmeSnippets.cs;region=Imaging_QuickStartWithEncoders;format=md-fenced-code-block;dedent=true -->
```csharp
using var image = Image.Load("animation.gif");          // every displayed frame, exact timing
image.Resize(new ResizeOptions(320, 240));               // all frames, atomically
image.Save("thumbnail.png", new PngEncoder());           // APNG, because the image is animated

image.Frames[0].Save("first.jpg",                         // JPEG stores one frame: export it explicitly
    new JpegEncoder { Quality = 85, BackgroundColor = new Rgba32(255, 255, 255) });
```
<!-- endref -->

The encoders are in the [Meziantou.Framework.Imaging.Formats](cref:Meziantou.Framework.Imaging.Formats) namespace. They are immutable: create one and reuse it for every image, from any thread. Each format page lists the settings of its encoder: see [Supported formats](../10-Formats/01-Overview.md).

## What is checked before writing

A save checks the whole image against the output before writing anything: the animation, the poster frame, the durations, the alpha, the precision and the metadata. When the format cannot store the image as it is, the save throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException) and writes nothing:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/LoadingExamples.cs;region=Imaging_SaveValidation;format=md-fenced-code-block;dedent=true -->
```csharp
public static bool TrySaveAsJpeg(Image image, string path)
{
    try
    {
        image.Save(path, new JpegEncoder { Quality = 90 });
        return true;
    }
    catch (UnsupportedImageFeatureException)
    {
        // JPEG cannot store this image as it is (an animation, transparency, 16-bit samples, metadata...).
        // Nothing was written: a file that already exists at path is left untouched
        return false;
    }
}
```
<!-- endref -->

The exception names the format and the feature ([Format](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException.Format), [Feature](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException.Feature)). The settings that allow a conversion are on the encoder:

| The image has | The output cannot store it | Setting |
| --- | --- | --- |
| Several frames | JPEG, a static PNG, and the other still formats | None: save one frame with `image.Frames[i].Save(...)` |
| A poster frame | Every format but animated PNG | None: remove it with [RemovePosterFrame](cref:Meziantou.Framework.Imaging.Image.RemovePosterFrame) |
| A duration the format cannot represent | GIF, APNG, ANI, … | `DurationRounding` |
| Transparency | JPEG, BMP layouts other than 32-bit, … | `BackgroundColor` |
| 16-bit samples | JPEG, WebP, QOI, BMP, TGA, … | `AllowBitDepthReduction` |
| Floating-point samples | Every format but [the ones that store them](#floating-point-images) | [FloatingPointConversion](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.FloatingPointConversion) |
| Metadata | Depends on the format | [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling) |

The complete list is in [Pixel formats](../04-Concepts/05-PixelFormats.md#nothing-is-lost-silently).

## Metadata

[ImageEncoder.MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.MetadataHandling) decides what happens to metadata the output format cannot store, such as an ICC profile in a GIF file, an EXIF orientation in a BMP file or a cursor hotspot in a PNG file:

| Value | Effect |
| --- | --- |
| [MetadataHandling.Strict](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strict) (default) | Throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException) |
| [MetadataHandling.DiscardUnsupported](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.DiscardUnsupported) | Drops what the format cannot store, writes the rest |
| [MetadataHandling.Strip](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strip) | Writes no optional metadata |

The animation settings and the frame durations are never affected. A malformed EXIF, ICC or XMP payload that you set yourself is rejected when you save. Which format stores what is described in [Metadata and orientation](../09-Color/02-MetadataAndOrientation.md).

## Floating-point images

[RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) and [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) images are stored as floating-point samples by these encoders:

| Encoder | Floating-point samples |
| --- | --- |
| [OpenExrEncoder](cref:Meziantou.Framework.Imaging.Formats.OpenExrEncoder) | Always, with the [sample type and alpha conversion](../10-Formats/17-OpenExr.md) of OpenEXR |
| [RadianceEncoder](cref:Meziantou.Framework.Imaging.Formats.RadianceEncoder) | Always, rounded to RGBE pixels |
| [PsdEncoder](cref:Meziantou.Framework.Imaging.Formats.PsdEncoder) | Always, as a 32-bit document |
| [DngEncoder](cref:Meziantou.Framework.Imaging.Formats.DngEncoder) | Always, as 32-bit floating-point linear raw data |
| [TiffEncoder](cref:Meziantou.Framework.Imaging.Formats.TiffEncoder) | As 32-bit floats, with [TiffPixelLayout.Auto](cref:Meziantou.Framework.Imaging.Formats.TiffPixelLayout.Auto) and a compression other than JPEG |
| [DpxEncoder](cref:Meziantou.Framework.Imaging.Formats.DpxEncoder) | As 32-bit floats, with the default bit depth or a `BitDepth` of 32 |
| [DdsEncoder](cref:Meziantou.Framework.Imaging.Formats.DdsEncoder), [Ktx2Encoder](cref:Meziantou.Framework.Imaging.Formats.Ktx2Encoder) | With the default texture format (the depth of the pixels) or a floating-point or signed one: 16 and 32-bit floats, BC6H, signed BC4 and BC5 (and signed EAC for KTX 2.0) |
| [JpegXrEncoder](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder) | Always: half precision without loss or with loss, single precision with loss only |

Every other encoder, and these ones with the other settings, rejects them before writing, unless [ImageEncoder.FloatingPointConversion](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.FloatingPointConversion) gives the options of their reduction to 16-bit integers: a tone mapping for the highlights, or clipping. The floating-point gray formats are stored the same way, and are reduced to [Gray16](cref:Meziantou.Framework.Imaging.Gray16) or [La32](cref:Meziantou.Framework.Imaging.La32) (widened to [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) for an encoder that does not store them). See [Pixel formats](../04-Concepts/05-PixelFormats.md#floating-point-and-high-dynamic-range).

## Files are published atomically

A save to a path writes a temporary file in the destination directory, and renames it to the destination only once the encoding succeeded. On a failure or a cancellation, an existing file at the destination is left untouched and the temporary file is deleted, so a reader of the destination never sees a half-written image. The library does not flush the file to the disk (`fsync`): the publication is atomic, but it is not guaranteed to survive a crash of the machine.

The new file keeps the permissions of the file it replaces: its mode on Unix, whatever the umask, and its access control list on Windows. A file that is not readable by others stays so, even while it is written. On Unix, the new file belongs to the user who saves it.

A path that is a symbolic link leads to its target, as when a file is opened for writing: the target is replaced, or created when it does not exist, and the link stays. The temporary file is then written in the directory of the target, which must be writable.

The same holds for [SaveAsync](cref:Meziantou.Framework.Imaging.Image.SaveAsync), for [ImageCollection.Save](cref:Meziantou.Framework.Imaging.ImageCollection.Save) and for the [writers](05-StreamingReadersAndWriters.md) that write to a path.

## Save to a stream

A stream has no extension, so `Save(stream, encoder)` requires an encoder:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/LoadingExamples.cs;region=Imaging_SaveToStream;format=md-fenced-code-block;dedent=true -->
```csharp
public static async Task<byte[]> EncodeAsPngAsync(Image image, CancellationToken cancellationToken)
{
    using var stream = new MemoryStream();

    // Writing starts at the current position of the stream, which is left open
    await image.SaveAsync(stream, new PngEncoder(), cancellationToken);
    return stream.ToArray();
}
```
<!-- endref -->

- Writing starts at the current position of the stream, and the stream is left open.
- Some files need a stream that can seek, because the encoder writes the pixels first, then goes back to write a field at the start of the file: TIFF and OpenEXR files (unless they are not compressed), DNG files, animated cursors (ANI), and the image sequences of AVIF and HEIC. A stream that cannot seek is then rejected before anything is written. A WebP animation is kept in memory for such a stream.
- A stream is written as the encoding goes: after a failure, the bytes already written remain, and nothing is finalized. Write to a `MemoryStream` or a temporary file first when the destination must not receive a partial image.
- [SaveAsync](cref:Meziantou.Framework.Imaging.Image.SaveAsync) writes with asynchronous I/O and accepts a `CancellationToken`.
