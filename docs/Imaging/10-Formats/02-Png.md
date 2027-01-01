---
title: PNG and APNG
description: Read and write lossless PNG images and APNG animations, write palettes, and find the smallest file.
---

PNG stores lossless still images, and APNG (animated PNG) lossless animations with full alpha. [PngEncoder](cref:Meziantou.Framework.Imaging.Formats.PngEncoder) writes both: nothing is ever reduced, unless you ask for a palette with color reduction.

## What is read and written

| | Reading | Writing |
| --- | --- | --- |
| Pixels | Every color type and bit depth (1 to 16 bits), palettes with transparency, Adam7 interlacing (also at 1/2, 1/4 or 1/8 of the size, see [Decode a thumbnail](#decode-a-thumbnail)) | Gray, gray and alpha, RGB and RGBA at 8 or 16 bits; palettes of 1, 2, 4 or 8 bits on request; Adam7 |
| Animations | APNG animations and their poster frame, composited into full frames with exact delays | APNG with exact delays, play count and poster frame |
| Metadata | ICC profile, color description (`cICP`), EXIF, XMP, text, resolution or pixel aspect ratio (`pHYs`), HDR light levels | The same; the pixel aspect ratio when there is no resolution, whose densities give it otherwise; language tags that are well-formed (RFC 5646) |
| Other chunks | The ancillary chunks the library does not interpret, in [ImageMetadata.PngChunks](cref:Meziantou.Framework.Imaging.Metadata.ImageMetadata.PngChunks) | The ones that are safe to copy, at their position |
| Other | Apple CgBI files (the iOS-optimized PNG files of `xcrun pngcrush -iphone`) | Standard PNG only |

By default, the layout follows the pixel format of the image: [Gray8](cref:Meziantou.Framework.Imaging.Gray8) and [Gray16](cref:Meziantou.Framework.Imaging.Gray16) become grayscale, [Rgb24](cref:Meziantou.Framework.Imaging.Rgb24) and [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48) RGB, [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32), [Bgra32](cref:Meziantou.Framework.Imaging.Bgra32) and [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) RGBA, and 16-bit pixel formats keep their 16 bits. The encoder never looks at the pixel values to reduce them: an opaque [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) image is written as RGBA.

## Options

| Option | What it does | Default |
| --- | --- | --- |
| [AnimationMode](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.AnimationMode) | [Auto](cref:Meziantou.Framework.Imaging.Formats.PngAnimationMode.Auto) writes an APNG when the image is animated (several frames, a poster or animation settings); [Animated](cref:Meziantou.Framework.Imaging.Formats.PngAnimationMode.Animated) always writes an APNG; [Static](cref:Meziantou.Framework.Imaging.Formats.PngAnimationMode.Static) rejects animated images | [Auto](cref:Meziantou.Framework.Imaging.Formats.PngAnimationMode.Auto) |
| [PixelLayout](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.PixelLayout) | [Indexed](cref:Meziantou.Framework.Imaging.Formats.PngPixelLayout.Indexed) writes a palette of the colors of the image, each with its own alpha; [Narrowest](cref:Meziantou.Framework.Imaging.Formats.PngPixelLayout.Narrowest) writes the narrowest exact layout that the pixels of a still image allow | [Auto](cref:Meziantou.Framework.Imaging.Formats.PngAnimationMode.Auto) |
| [AllowColorReduction](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.AllowColorReduction) | Lets [Indexed](cref:Meziantou.Framework.Imaging.Formats.PngPixelLayout.Indexed) reduce the colors of an image that does not fit in 256 colors | `false` |
| [Quantization](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.Quantization) | How [Indexed](cref:Meziantou.Framework.Imaging.Formats.PngPixelLayout.Indexed) reduces colors: number of colors, dithering, fixed palette (see [Color reduction](../06-Processing/08-ColorReduction.md)) | 256 colors, no dithering |
| [Effort](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.Effort) | The compression effort, from 0 (fastest, largest output) to 9 (slowest, smallest output): 0 does not compress, 1 to 8 select the zlib levels 2 to 9 (level 1 writes fixed Huffman codes, a third larger on photographs) and skip the search for matches in noisy photographs, which makes them smaller, and 9 searches the lossless options and writes the smallest file it finds | 5 |
| [Filter](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.Filter) | The row filter strategy, or one fixed filter for every row | [Adaptive](cref:Meziantou.Framework.Imaging.Formats.PngFilter.Adaptive) |
| [Interlaced](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.Interlaced) | Adam7 interlacing: a viewer can show the image while it downloads (see [Show an image while it downloads](../05-LoadingAndSaving/06-ShowImagesWhileTheyDownload.md)) | `false` |
| [DurationRounding](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.DurationRounding) | [RoundToNearest](cref:Meziantou.Framework.Imaging.Formats.FrameDurationRounding.RoundToNearest) rounds the delays an APNG cannot store exactly (16-bit fractions); [RequireExact](cref:Meziantou.Framework.Imaging.Formats.FrameDurationRounding.RequireExact) throws | [RequireExact](cref:Meziantou.Framework.Imaging.Formats.FrameDurationRounding.RequireExact) |
| [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling) | What to do with metadata PNG cannot store | [Strict](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strict) |

The `.png` extension selects [PngEncoder](cref:Meziantou.Framework.Imaging.Formats.PngEncoder) with its defaults, and `.apng` always writes an APNG.

## Write a palette

An indexed PNG is usually smaller for images with few colors (icons, charts, pixel art). `PixelLayout = Indexed` stores the colors exactly, or fails before writing anything when there are more than 256 of them, or 16-bit samples that are not exactly 8-bit values:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SavePngIndexed;format=md-fenced-code-block;dedent=true -->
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

With [AllowColorReduction](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.AllowColorReduction), an image that does not fit is reduced with the quantizer of [Quantize](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Quantize), and dithered as [Quantization](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.Quantization) says. An image that fits is still stored exactly:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SavePngColorReduction;format=md-fenced-code-block;dedent=true -->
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

- Fully transparent pixels keep their color, so they count as colors too.
- A file has one palette. [Save](cref:Meziantou.Framework.Imaging.Image.Save) computes it from every frame and the poster of an animation; a sequential writer takes it from the first image it is given, and maps the later frames to it.
- The palette order is deterministic. An indexed file loads as [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32).

## Write the smallest file

`Effort = 9` tries the layouts the pixels need (grayscale, a transparent color key, a palette, 8 instead of 16 bits), several filter strategies and several ways to compress the data, and for an animation the rectangle that changed in each frame. The pixels, alpha values, frames, durations and metadata stay exact; encoding takes many times longer and uses up to about 35 MB of memory in addition to the image, whatever its size:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SavePngMinimumSize;format=md-fenced-code-block;dedent=true -->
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

The file may load with another pixel format than the one it was written from ([Rgb24](cref:Meziantou.Framework.Imaging.Rgb24) for an opaque [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) image, [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) for a palette or a color key), with the same pixel values. A sequential writer chooses the layout from the first image and rejects a later frame that the layout cannot store.

`PixelLayout = PngPixelLayout.Narrowest` is the inexpensive part of that search: it reads the pixels of a still image once and writes the narrowest exact layout they allow (grayscale of 1 to 16 bits, no alpha for an opaque image, 8 instead of 16 bits, or a palette with `tRNS` for at most 256 colors), with the filters and the effort of the settings. The palette is chosen when its indexes and its `PLTE` and `tRNS` chunks are smaller than the samples. It costs about one more pass over the pixels, and the file loads with the pixel format of its layout too. An animation is written as with [Auto](cref:Meziantou.Framework.Imaging.Formats.PngPixelLayout.Auto).

## Animations

Every frame of an image is written as a full frame with new control data, so the delta rectangles and disposal methods of the source file never survive an edit. [OptimizeFrames](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.OptimizeFrames) writes each frame after the first one as the rectangle that differs from the canvas it is drawn on instead, with the disposal of the previous frame (`NONE`, `BACKGROUND` or `PREVIOUS`) that gives the smallest rectangle, and `OVER` blending (its unchanged pixels transparent) when the layout has a transparent value and it gives the frame exactly; the layout, the filters and the effort are those of the other settings, and palette indexes have 8 bits. The frames, their durations and the play count are the same; the frame data is kept until the next frame is given. The effort 9 always writes such rectangles, chosen by compressing the candidates. Delays are stored exactly by default: a duration that is not a fraction with 16-bit numerator and denominator throws, unless [DurationRounding](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.DurationRounding) is [RoundToNearest](cref:Meziantou.Framework.Imaging.Formats.FrameDurationRounding.RoundToNearest). A poster frame ([PosterFrame](cref:Meziantou.Framework.Imaging.Image.PosterFrame)) is written as the default image, which viewers that do not play APNG show.

An APNG streams to any destination, including non-seekable streams, but a writer created with [Image.CreateWriter](cref:Meziantou.Framework.Imaging.Image.CreateWriter) needs [ImageWriterOptions.ExpectedFrameCount](cref:Meziantou.Framework.Imaging.ImageWriterOptions.ExpectedFrameCount), because the frame count precedes the frames. See [Streaming readers and writers](../05-LoadingAndSaving/05-StreamingReadersAndWriters.md).

## Decode a thumbnail

An interlaced (Adam7) image stores a reduced copy of itself in its first passes: the first pass holds one pixel of each block of 8x8 pixels, the first three one pixel of each block of 4x4, and the first five one of each block of 2x2. [ImageDecodeOptions.TargetSize](cref:Meziantou.Framework.Imaging.ImageDecodeOptions.TargetSize) and [ScaleDenominator](cref:Meziantou.Framework.Imaging.ImageDecodeOptions.ScaleDenominator) = 2, 4 or 8 decode these passes alone, for a thumbnail of a large image at a fraction of the memory and the time of a full decode:

- Each pixel is the pixel at the top left of its block, exactly as a full decode has it: the image is sampled, not averaged, so fine details and thin lines can alias. Resize the result for a smoother thumbnail.
- The data of the other passes is not decompressed, so an error in it is not reported, and the checksum of the image data is not checked. The chunks that follow the image data are read: the metadata is the one of the file.
- An image that is not interlaced, and an APNG animation, are decoded at full size for a target size, and an exact scale throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException). So does a scale below 1/8.
- Readers ([ImageReaderOptions](cref:Meziantou.Framework.Imaging.ImageReaderOptions)) give frames of the reduced size, without renderings of the passes before the frame. An icon or cursor representation stored as PNG is always decoded at full size.

See [Decode a smaller image](../05-LoadingAndSaving/02-LoadingImages.md#decode-a-smaller-image).

## Malformed files

A malformed file is rejected with an [InvalidImageContentException](cref:Meziantou.Framework.Imaging.InvalidImageContentException). The image data must be one complete zlib datastream that decompresses to exactly the scanlines of the image: a valid header, deflate data that ends with its final block, then its Adler-32 checksum, and no byte after it. The decoder knows where the deflate data ends, so it also rejects bytes between the deflate data and the checksum that happen to end with a matching checksum. With [lenient decoding](../05-LoadingAndSaving/08-ErrorHandling.md#accept-the-files-browsers-accept), the deviations that browsers and the reference decoders all tolerate are accepted:

- A grayscale or RGB transparency key (`tRNS`) that is too short is ignored: the pixels are opaque.
- An APNG with fewer frames than it declares (one at least) is the frames it has. Identifying its header still reports the declared count; a full scan reports the frames present.
- A resolution chunk (`pHYs`) of the wrong length and the palette (`PLTE`) of a grayscale image are ignored.
- An ancillary chunk whose checksum is wrong is ignored, such as a text, `gAMA` or a private chunk. The checksums of the critical chunks and of the chunks that change the image or its colors (transparency, EXIF, color profile and description, light levels, animation) are still required.
- The image data may be longer than the image: bytes after the zlib datastream, and scanlines after the last one, are ignored. The datastream must still end with a valid checksum.
- Data in the last chunk (`IEND`) is ignored. A file without that chunk is still rejected; to show what a truncated file has, see [Partial downloads](../05-LoadingAndSaving/06-ShowImagesWhileTheyDownload.md#partial-downloads).

In both modes, a text chunk is read as an entry that can be saved again: the text ends at its first NUL character, the characters that a keyword cannot have are replaced with one space, or removed at its ends, and an invalid language tag is dropped.

## Keep the chunks of other applications

The ancillary chunks that the library does not interpret (private chunks of an application, and public chunks such as `gAMA`, `bKGD` or `tIME`) are kept in [ImageMetadata.PngChunks](cref:Meziantou.Framework.Imaging.Metadata.ImageMetadata.PngChunks) with their type, their data and their position: before the palette, before the image data, or after it. The encoder writes them back at their position:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/FormatExamples.cs;region=Imaging_PngPrivateChunks;format=md-fenced-code-block;dedent=true -->
```csharp
public static PngChunk SavePngWithPrivateChunk(string outputPath)
{
    using var image = new Image<Rgba32>(4, 4);

    // A private chunk of an application (lowercase second letter) that is safe to copy (lowercase fourth letter): the
    // PNG encoder writes it before the image data, and the decoder reads it back with its type, data and position
    image.Metadata.PngChunks.Add(new PngChunk("myAp", new MetadataBlob("settings"u8)));
    image.Save(outputPath, new PngEncoder());

    using var loaded = Image.Load(outputPath);
    return loaded.Metadata.PngChunks.Single(chunk => chunk.Type == "myAp");
}
```
<!-- endref -->

- The case of the letters of the type says what the chunk is: a lowercase first letter for an ancillary chunk (critical chunks cannot be stored), a lowercase second letter for a private chunk, and a lowercase fourth letter for a chunk that is safe to copy ([IsSafeToCopy](cref:Meziantou.Framework.Imaging.Metadata.PngChunk.IsSafeToCopy)).
- The chunks are metadata: they count toward [MaxMetadataBytes](cref:Meziantou.Framework.Imaging.ImageResourceLimits.MaxMetadataBytes), [MetadataHandling.Strip](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strip) writes none, and the other formats ignore them. Identifying the header of a file stops at the image data, before the chunks that follow it.

## Pitfalls

- PNG has no lossy mode: for photos, use a lossy format ([JPEG](04-Jpeg.md), [WebP](05-WebP.md), [AVIF](13-Avif.md) or [JPEG XL](15-JpegXl.md)).
- `AnimationMode = Static` throws for an animated image instead of dropping its frames: save one frame with `image.Frames[i].Save` to write a still image.
- The bits of a `tRNS` color key above the bit depth of the image are ignored, as the PNG specification requires and libpng and the browsers do: a key of `FFFF` in an 8-bit grayscale image makes white transparent.
- Unknown critical chunks are rejected with an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException).
- A chunk that is not safe to copy (an uppercase fourth letter, such as `gAMA` or `tIME`) depends on the image data. The encoder always encodes the image data again, so it does not write such chunks unless [WriteUnsafeToCopyChunks](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.WriteUnsafeToCopyChunks) says they still describe the image.
- Apple CgBI files store premultiplied colors: they are decoded, but the colors of nearly transparent pixels are lossy. They are never written.
