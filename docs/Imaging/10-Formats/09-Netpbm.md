---
title: Netpbm
description: Read and write PBM, PGM, PPM and PAM files, binary or plain, without loss.
---

The Netpbm formats are minimal uncompressed formats for tools and test fixtures: PBM (portable bitmap, black and white), PGM (graymap), PPM (pixmap, RGB) and PAM (arbitrary map, here RGB with alpha). [PnmEncoder](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder) always writes them without loss: the variant follows the pixel format of the image, and 16-bit images keep their 16 bits.

## What is read and written

| | Reading | Writing |
| --- | --- | --- |
| Variants | `P1` to `P7`: PBM, PGM and PPM, plain and binary, and PAM | `P5` (PGM), `P6` (PPM) and `P7` (PAM), or `P2` and `P3` in plain form; PBM (`P4`, `P1`) on request |
| Samples | 8 and 16 bits (`MAXVAL` up to 65,535) | `MAXVAL` 255 or 65,535 |
| Tuple types | Black and white, gray, RGB, each with or without alpha | `RGB_ALPHA` for pixel formats with alpha |
| Metadata | None | None |

## Save a Netpbm file

With the default settings, gray pixel formats are written as PGM, pixel formats with alpha as PAM, and the others ([Rgb24](cref:Meziantou.Framework.Imaging.Rgb24) and the 16-bit [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48)) as PPM:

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

The plain forms write decimal samples, which a text editor and a diff can show. They have no alpha, and neither has a portable bitmap, so pixels that are not opaque need [BackgroundColor](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder.BackgroundColor):

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/FormatExamples.cs;region=Imaging_SavePlainNetpbm;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SavePlainNetpbm(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // Netpbm stores one still image: save the first frame. Decimal samples that a text editor and a diff can show. The
    // variant still follows the pixel format: P2 (PGM) for gray pixels, P3 (PPM) otherwise. The plain forms have no
    // alpha, so pixels that are not opaque are composited over the background color.
    image.Frames[0].Save(outputPath, new PnmEncoder { Encoding = PnmEncoding.Plain, BackgroundColor = new Rgba32(255, 255, 255) });
}
```
<!-- endref -->

## Options

| Option | What it does | Default |
| --- | --- | --- |
| [Encoding](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder.Encoding) | [Binary](cref:Meziantou.Framework.Imaging.Formats.PnmEncoding.Binary), or [Plain](cref:Meziantou.Framework.Imaging.Formats.PnmEncoding.Plain) (decimal samples, lines within 70 characters) | [Binary](cref:Meziantou.Framework.Imaging.Formats.PnmEncoding.Binary) |
| [PixelLayout](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder.PixelLayout) | [Auto](cref:Meziantou.Framework.Imaging.Formats.PnmPixelLayout.Auto) follows the pixel format; [Bitmap](cref:Meziantou.Framework.Imaging.Formats.PnmPixelLayout.Bitmap) writes a portable bitmap | [Auto](cref:Meziantou.Framework.Imaging.Formats.PnmPixelLayout.Auto) |
| [ColorInterpretation](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder.ColorInterpretation) | The color description that the image must have (see [What the samples measure](#what-the-samples-measure)) | [Srgb](cref:Meziantou.Framework.Imaging.PnmColorInterpretation.Srgb) |
| [BackgroundColor](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder.BackgroundColor) | The opaque color pixels that are not opaque are composited over when the output has no alpha; `null` rejects them | `null` |
| [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling) | What to do with metadata, which Netpbm cannot store | [Strict](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strict) |

## Write a portable bitmap

A portable bitmap stores one bit per pixel, and every pixel must be exactly black or exactly white: any other pixel throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException), because the encoder never thresholds nor dithers. Binarize the image first:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Threshold;format=md-fenced-code-block;dedent=true -->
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

The thresholding methods are described in [Binarization](../06-Processing/09-Binarization.md). A portable bitmap loads back as [Gray8](cref:Meziantou.Framework.Imaging.Gray8), with one bit per component.

## What the samples measure

A Netpbm file does not store the color space of its samples. The PGM and PPM specifications define samples encoded with the BT.709 transfer function, but they name sRGB samples and linear-light samples as common variants. You choose the variant that the library assumes, with [PnmDecodingOptions.ColorInterpretation](cref:Meziantou.Framework.Imaging.PnmDecodingOptions.ColorInterpretation) (set on [ImageConfiguration.PnmDecoding](cref:Meziantou.Framework.Imaging.ImageConfiguration.PnmDecoding)) to read a file, and with [PnmEncoder.ColorInterpretation](cref:Meziantou.Framework.Imaging.Formats.PnmEncoder.ColorInterpretation) to write one:

| Value | Reading | Writing accepts |
| --- | --- | --- |
| [Srgb](cref:Meziantou.Framework.Imaging.PnmColorInterpretation.Srgb) (default) | The image has no color description | Images without color description, or with an sRGB one |
| [Bt709](cref:Meziantou.Framework.Imaging.PnmColorInterpretation.Bt709) | The image has the CICP color description of BT.709 | Images whose CICP color description has the BT.709 primaries and transfer function |
| [Linear](cref:Meziantou.Framework.Imaging.PnmColorInterpretation.Linear) | The image is labeled as linear light | Images labeled as linear light, with the BT.709 primaries |

The choice only changes the label of the image. The samples are never converted, and a portable bitmap has no label, since black and white are the same in every variant. When the image does not have the description that the encoder declares, [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling) applies: the save is rejected by default.

sRGB is the default because other programs read the samples that way (ImageMagick and Apple ImageIO do). An image labeled BT.709 also cannot be saved as JPEG, for example, without discarding its label.

## Pitfalls

- An encoder never looks at the file extension: `Save("page.pbm")` without an encoder writes a portable bitmap, but `Save("page.pbm", new PnmEncoder())` writes the variant of the pixel format. Set `PixelLayout = PnmPixelLayout.Bitmap` explicitly.
- Netpbm stores one frame: save one frame of an animation with `image.Frames[i].Save`. [Image.Load](cref:Meziantou.Framework.Imaging.Image.Load) reads the first image of a file that holds several; [ImageCollection.Load](cref:Meziantou.Framework.Imaging.ImageCollection.Load) gives each of them as a page (see [Pages and representations](../04-Concepts/03-PagesAndRepresentations.md)). White space between the images is skipped. The plain formats allow text after the image, so text that starts with white space or a comment ends the collection, unless it starts with the magic number of another image. Any other byte after an image is rejected.
- Netpbm stores no metadata: an ICC profile, EXIF, XMP, an orientation, a resolution or text entries follow [MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling), which rejects them by default.
- PAM tuple types other than the standard black and white, gray and RGB forms are rejected, and so is a PAM file without `TUPLTYPE`. The depth of a PAM file does not tell what its samples are, and other decoders do not agree on a guess. Several `TUPLTYPE` lines make one tuple type, their values separated by a space, as the PAM specification defines it: since no standard tuple type contains a space, such a file is rejected as unsupported, not as invalid.
- A comment can follow a number of the header without a space (`255#comment`). The line feed or carriage return that ends the comment then ends the number, and the raster of a binary file starts right after it.
- The truncation of a plain file cannot always be detected: its prefix can be a valid file with a smaller last sample.
