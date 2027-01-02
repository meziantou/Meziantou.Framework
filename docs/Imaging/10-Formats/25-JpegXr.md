---
title: JPEG XR
description: Read JPEG XR files (.jxr, .wdp, .hdp), such as the HDR screenshots of Windows, and write lossless or lossy ones.
---

JPEG XR stores images without loss or with loss, from 8-bit samples to floating-point ones. Windows writes its HDR screenshots in this format, and Office documents can contain some. It was named Windows Media Photo, then HD Photo, before it became a standard: `.wdp`, `.hdp` and `.jxr` files are the same format. The library reads them all, and [JpegXrEncoder](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder) writes them.

## Convert an HDR screenshot, and save JPEG XR files

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_JpegXr;format=md-fenced-code-block;dedent=true -->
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

## What is read

| In the file | Loaded as |
| --- | --- |
| Black and white, 8-bit gray | [Gray8](cref:Meziantou.Framework.Imaging.Gray8) |
| 16-bit gray | [Gray16](cref:Meziantou.Framework.Imaging.Gray16) |
| 8-bit RGB, 5-5-5, 5-6-5 | [Rgb24](cref:Meziantou.Framework.Imaging.Rgb24), or [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) with alpha |
| 16-bit RGB, 10-10-10 | [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48), or [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) with alpha |
| Half-precision samples | [GrayHalf](cref:Meziantou.Framework.Imaging.GrayHalf) or [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) |
| Single-precision, fixed-point and RGBE samples | [GrayFloat](cref:Meziantou.Framework.Imaging.GrayFloat) or [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) |
| 8 or 16-bit CMYK | [Cmyk32](cref:Meziantou.Framework.Imaging.Cmyk32) or [Cmyk64](cref:Meziantou.Framework.Imaging.Cmyk64), or converted to RGB with [CmykConversion](cref:Meziantou.Framework.Imaging.ImageDecodeOptions.CmykConversion) |

- Floating-point and fixed-point pixels are linear light, and can be above 1 (highlights) or below 0 (colors outside the gamut of BT.709). To display them, map their highlights, as the example does: see [Pixel formats](../04-Concepts/05-PixelFormats.md#floating-point-and-high-dynamic-range).
- Files with premultiplied alpha are converted to straight alpha, which rounds the colors of translucent pixels. 32-bit fixed-point samples are rounded to single precision.
- The orientation is reported in [ImageMetadata.Orientation](cref:Meziantou.Framework.Imaging.Metadata.ImageMetadata.Orientation) and not applied. Some viewers, such as the ones based on the Windows codec, turn the pixels instead.
- The parts of the file are located by offsets, so a stream that cannot seek is read into memory first, and [Image.OpenReader](cref:Meziantou.Framework.Imaging.Image.OpenReader) does not read the format.

CMYK with an alpha channel and the formats whose channels have no color meaning are not supported, and throw an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException).

## Options

| Option | What it does | Default |
| --- | --- | --- |
| [Compression](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder.Compression) | [Lossless](cref:Meziantou.Framework.Imaging.Formats.JpegXrCompression.Lossless) or [Lossy](cref:Meziantou.Framework.Imaging.Formats.JpegXrCompression.Lossy) | Lossless |
| [Quality](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder.Quality) | 1 (smallest) to 100 (best) for lossy output, on the scale of [JpegEncoder.Quality](cref:Meziantou.Framework.Imaging.Formats.JpegEncoder.Quality) | 90 |
| [ChromaSubsampling](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder.ChromaSubsampling) | The chroma resolution of lossy color images: 4:4:4, 4:2:2 or 4:2:0 | 4:4:4 |
| [Overlap](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder.Overlap) | How many levels of the transform blend the edges of the blocks: more hides the blocks of a low quality, fewer is faster | Automatic |
| [TileWidth](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder.TileWidth), [TileHeight](cref:Meziantou.Framework.Imaging.Formats.JpegXrEncoder.TileHeight) | The size of the tiles, a multiple of 16, or 0 for a single tile | 0 |

- Gray, RGB, RGBA and CMYK pixels are stored with the depth they have. JPEG XR has no gray pixels with alpha: they are written as RGBA.
- The opacity is never quantized: it is exact, except that the one of [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) pixels is rounded to 13 bits of mantissa, as their colors are.
- Lossless output gives back every 8-bit and 16-bit sample. In half precision, a negative zero becomes a positive one.
- Single-precision pixels ([RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat), [GrayFloat](cref:Meziantou.Framework.Imaging.GrayFloat)) cannot be stored without loss: a lossless save throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException). Use the lossy compression, or convert the image to [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) first.
- A lossy save of floating-point pixels rejects infinite values and NaN, and a lossy file never decodes to them.
- On photos, 4:4:4 is often as small as 4:2:0 at the same visual quality: change the quality rather than the subsampling to get a smaller file.

## Metadata

The ICC profile, the XMP packet, the resolution and the orientation are read and written. From the EXIF profile, the camera settings, the GPS location and the tags that describe the image (description, make, model, software, date, artist, copyright, rating...) are kept; its thumbnail and the tags that describe the layout of a TIFF image are not. Text entries and a CICP color description follow [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.MetadataHandling): they are rejected by default.
