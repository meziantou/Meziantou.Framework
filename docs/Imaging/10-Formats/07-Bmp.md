---
title: BMP
description: Read Windows and OS/2 bitmaps, and write 24-bit, 32-bit, indexed, run-length or 16-bit BMP files.
---

BMP is the uncompressed bitmap format of Windows. [BmpEncoder](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder) writes the most widely readable layouts by default, and
the indexed, run-length and 16-bit layouts on request. Nothing is lost silently: a layout that drops alpha, colors or
precision needs an explicit setting.

## What is read and written

| | Reading | Writing |
| --- | --- | --- |
| Headers | Windows headers up to V5, OS/2 1.x and 2.x headers | Windows headers |
| Layouts | 1, 2 (Windows CE), 4 and 8-bit indexed, 16, 24 and 32 bits, bit fields | 24-bit, 32-bit with alpha, 1, 4 and 8-bit indexed, 16-bit 5-6-5 and 5-5-5 |
| Compression | RLE4, RLE8 and the OS/2 RLE24 | RLE4 and RLE8 |
| Rows | Bottom-up and top-down | Bottom-up (default) or top-down |
| Metadata | Resolution, embedded ICC profile (V5 header) | The same |

A 32-bit file is transparent only when it declares an alpha mask: the fourth byte of a plain 32-bit file is padding, so
such a file loads as opaque [Rgb24](cref:Meziantou.Framework.Imaging.Rgb24).

## Save a BMP file

By default ([BmpPixelLayout.Auto](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Auto)), pixel formats with alpha are written as 32-bit with an explicit alpha mask, and the
others as 24-bit. Another layout is chosen explicitly, with the settings for what it drops:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveAssetFormats;format=md-fenced-code-block;dedent=true -->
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

## Write an indexed bitmap

The indexed layouts store the colors of the image exactly when the palette can hold them (2, 16 or 256 colors), and reject
the image otherwise, unless [AllowColorReduction](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.AllowColorReduction) is set. [Indexed4](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed4) and [Indexed8](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed8) can be run-length encoded:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_SaveBmpIndexed;format=md-fenced-code-block;dedent=true -->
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

A BMP palette has no alpha, so an image with pixels that are not opaque needs [BackgroundColor](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.BackgroundColor). Run-length output is
lossless, but can be larger than uncompressed output.

## Options

| Option | What it does | Default |
| --- | --- | --- |
| [PixelLayout](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.PixelLayout) | [Auto](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Auto), [Bgr24](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Bgr24), [Bgra32](cref:Meziantou.Framework.Imaging.Bgra32), [Indexed1](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed1), [Indexed4](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed4), [Indexed8](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed8), [Bgr565](cref:Meziantou.Framework.Imaging.Bgr565) or [Bgr555](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Bgr555) | [Auto](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Auto) |
| [Compression](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.Compression) | [RunLength](cref:Meziantou.Framework.Imaging.Formats.BmpCompression.RunLength) encodes [Indexed4](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed4) and [Indexed8](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed8) bottom-up layouts | [None](cref:Meziantou.Framework.Imaging.Formats.BmpCompression.None) |
| [RowOrder](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.RowOrder) | [BottomUp](cref:Meziantou.Framework.Imaging.Formats.BmpRowOrder.BottomUp) or [TopDown](cref:Meziantou.Framework.Imaging.Formats.BmpRowOrder.TopDown) | [BottomUp](cref:Meziantou.Framework.Imaging.Formats.BmpRowOrder.BottomUp) |
| [BackgroundColor](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.BackgroundColor) | The opaque color pixels that are not opaque are composited over, by every layout but [Bgra32](cref:Meziantou.Framework.Imaging.Bgra32); `null` rejects them | `null` |
| [AllowBitDepthReduction](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.AllowBitDepthReduction) | Lets 16-bit pixel formats be rounded to 8 bits, and any pixel format to the 5 or 6 bits of the 16-bit layouts | `false` |
| [AllowColorReduction](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.AllowColorReduction) | Lets an indexed layout reduce the colors that do not fit its palette | `false` |
| [Quantization](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.Quantization) | How the colors are reduced: number of colors, dithering, fixed palette (see [Color reduction](../06-Processing/08-ColorReduction.md)) | 256 colors (limited by the layout), no dithering |
| [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling) | What to do with metadata BMP cannot store | [Strict](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strict) |

[MaxColors](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.MaxColors) and [Dithering](cref:Meziantou.Framework.Imaging.Formats.BmpEncoder.Dithering) are obsolete aliases of `Quantization.MaxColors` and `Quantization.Dithering`.

## Pitfalls

- BMP stores one frame: save one frame of an animation with `image.Frames[i].Save`.
- `Compression = RunLength` with another layout than [Indexed4](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed4) or [Indexed8](cref:Meziantou.Framework.Imaging.Formats.BmpPixelLayout.Indexed8), or with top-down rows, throws an
  `ArgumentException`.
- BMP stores no EXIF, XMP, orientation or text: they follow [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling), which rejects them by default.
- An RGB ICC profile is written after the pixel data, with a `BITMAPV5HEADER` instead of the header of the layout: old
  readers that only know `BITMAPINFOHEADER` cannot read such a file. A gray profile cannot label the RGB samples of a BMP
  file and follows [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling). Linked profiles (a file name) are not read.
- [Image.Identify](cref:Meziantou.Framework.Imaging.Image.Identify) reads the header only, which is before the embedded profile: a full scan
  ([ImageIdentifyMode.FullScan](cref:Meziantou.Framework.Imaging.ImageIdentifyMode.FullScan)) or a load reports it.
- A file whose bit fields have a channel wider than 8 bits (10-10-10-2) loads as [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48), or [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) with
  alpha: the largest value of each channel is its full value, where some viewers shift the samples and show a 2-bit alpha
  of 3 as 75 % opaque.
- A file with a channel wider than 16 bits loads as [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat), as the integer samples of 17 to 24 bits of JPEG XL: each
  value divided by the largest value of its channel, which gives the value back when multiplied by it for a channel of
  up to 24 bits (a wider channel keeps the 24 most significant bits of a single-precision number). The samples stay in
  sRGB: [TransferFunction](cref:Meziantou.Framework.Imaging.Metadata.ImageMetadata.TransferFunction) is [Srgb](cref:Meziantou.Framework.Imaging.Metadata.ColorTransferFunction.Srgb), and [BitsPerComponent](cref:Meziantou.Framework.Imaging.ImageInfo.BitsPerComponent) reports the widest channel.
- The decoder rejects embedded JPEG or PNG payloads and OS/2 Huffman compression
  with an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException). Run-length data is read strictly: a run past its row or a missing
  end-of-bitmap marker is an [InvalidImageContentException](cref:Meziantou.Framework.Imaging.InvalidImageContentException).
- The indexed layouts keep one byte per pixel of working memory while they encode.
