---
title: Pixel formats
description: The twenty-two pixel formats, which one a file loads as, how to convert, and how alpha and precision are kept.
---

Every image stores its pixels in one pixel format, such as [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) or [Gray16](cref:Meziantou.Framework.Imaging.Gray16). This page lists the formats, tells which one a file loads as, and shows how to convert between them without losing information by accident.

## The formats

| Format | Bytes per pixel | Holds |
| --- | --- | --- |
| [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) | 4 | 8-bit red, green, blue and alpha: the usual choice for color images |
| [Bgra32](cref:Meziantou.Framework.Imaging.Bgra32) | 4 | The same, in blue, green, red, alpha order, for APIs that expect it |
| [Rgb24](cref:Meziantou.Framework.Imaging.Rgb24) | 3 | 8-bit color without alpha |
| [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) | 8 | 16-bit color and alpha |
| [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48) | 6 | 16-bit color without alpha |
| [Gray8](cref:Meziantou.Framework.Imaging.Gray8) | 1 | 8-bit gray levels |
| [Gray16](cref:Meziantou.Framework.Imaging.Gray16) | 2 | 16-bit gray levels |
| [La16](cref:Meziantou.Framework.Imaging.La16) | 2 | 8-bit gray and alpha |
| [La32](cref:Meziantou.Framework.Imaging.La32) | 4 | 16-bit gray and alpha |
| [A8](cref:Meziantou.Framework.Imaging.A8) | 1 | An alpha mask: no color, its pixels read as black with their alpha |
| [Argb32](cref:Meziantou.Framework.Imaging.Argb32) | 4 | 8-bit color and alpha in alpha, red, green, blue order, for APIs that expect it |
| [Abgr32](cref:Meziantou.Framework.Imaging.Abgr32) | 4 | 8-bit color and alpha in alpha, blue, green, red order, for APIs that expect it |
| [Bgr565](cref:Meziantou.Framework.Imaging.Bgr565) | 2 | 5-bit red and blue and 6-bit green packed in 16 bits, for display buffers |
| [Rgba1010102](cref:Meziantou.Framework.Imaging.Rgba1010102) | 4 | 10-bit color and 2-bit alpha packed in 32 bits, for GPU and HDR display buffers |
| [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) | 8 | Half-precision floating-point color and alpha, in linear light |
| [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) | 16 | Single-precision floating-point color and alpha, in linear light |
| [GrayHalf](cref:Meziantou.Framework.Imaging.GrayHalf) | 2 | Half-precision floating-point gray level, in linear light |
| [GrayFloat](cref:Meziantou.Framework.Imaging.GrayFloat) | 4 | Single-precision floating-point gray level, in linear light |
| [LaHalf](cref:Meziantou.Framework.Imaging.LaHalf) | 4 | Half-precision floating-point gray level and alpha |
| [LaFloat](cref:Meziantou.Framework.Imaging.LaFloat) | 8 | Single-precision floating-point gray level and alpha |
| [Cmyk32](cref:Meziantou.Framework.Imaging.Cmyk32) | 4 | 8-bit cyan, magenta, yellow and black ink amounts, for print |
| [Cmyk64](cref:Meziantou.Framework.Imaging.Cmyk64) | 8 | 16-bit ink amounts |

Alpha is always straight (not premultiplied), and 16-bit samples and packed values are in the native byte order of the machine. [PixelFormats](cref:Meziantou.Framework.Imaging.PixelFormats) describes each format ([HasAlpha](cref:Meziantou.Framework.Imaging.PixelFormats.HasAlpha), [HasColor](cref:Meziantou.Framework.Imaging.PixelFormats.HasColor), [IsGrayscale](cref:Meziantou.Framework.Imaging.PixelFormats.IsGrayscale), [IsFloatingPoint](cref:Meziantou.Framework.Imaging.PixelFormats.IsFloatingPoint), [IsCmyk](cref:Meziantou.Framework.Imaging.PixelFormats.IsCmyk), [GetBytesPerPixel](cref:Meziantou.Framework.Imaging.PixelFormats.GetBytesPerPixel), …).

The CMYK formats hold inks, not light (0 is no ink): only JPEG, TIFF and PSD read and write them, the operations that move pixels (crop, flip, quarter turns, orientation) keep them, and the other operations reject them. A conversion between them and the other formats converts colors, so it needs [PixelConversionOptions.CmykConversion](cref:Meziantou.Framework.Imaging.PixelConversionOptions.CmykConversion): see [Color management](../09-Color/03-ColorManagement.md#keep-cmyk-images).

## `Image` and `Image<TPixel>`

[Image.Load](cref:Meziantou.Framework.Imaging.Image.Load) returns an [Image](cref:Meziantou.Framework.Imaging.Image) whose [PixelFormat](cref:Meziantou.Framework.Imaging.PixelFormat) is the smallest format that holds the file without loss. It is an [Image\<TPixel\>](cref:Meziantou.Framework.Imaging.Image{TPixel}) underneath, which you can test with a type pattern. Examples:

| Source | Untyped [Load](cref:Meziantou.Framework.Imaging.Image.Load) gives |
| --- | --- |
| 8-bit PNG with alpha, palettes, GIF | [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) |
| 16-bit PNG | [Gray16](cref:Meziantou.Framework.Imaging.Gray16), [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48) or [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) |
| Gray PNG with alpha | [La16](cref:Meziantou.Framework.Imaging.La16) or [La32](cref:Meziantou.Framework.Imaging.La32) |
| JPEG | [Gray8](cref:Meziantou.Framework.Imaging.Gray8) or [Rgb24](cref:Meziantou.Framework.Imaging.Rgb24) ([Gray16](cref:Meziantou.Framework.Imaging.Gray16) or [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48) for samples of more than 8 bits) |
| OpenEXR, floating-point TIFF pages and JPEG XR files | [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) or [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) |
| Floating-point gray: OpenEXR luminance, TIFF, JPEG XL, 32-bit PSD, monochrome DNG, DPX luma, JPEG XR | [GrayHalf](cref:Meziantou.Framework.Imaging.GrayHalf), [GrayFloat](cref:Meziantou.Framework.Imaging.GrayFloat), [LaHalf](cref:Meziantou.Framework.Imaging.LaHalf) or [LaFloat](cref:Meziantou.Framework.Imaging.LaFloat) |

[Image.Identify](cref:Meziantou.Framework.Imaging.Image.Identify) tells the format before decoding ([ImageInfo.PixelFormat](cref:Meziantou.Framework.Imaging.ImageInfo.PixelFormat)): see [Identifying images](../05-LoadingAndSaving/03-IdentifyingImages.md).

When your code works on pixels of a known type, load in that type with [Image.Load\<TPixel\>](cref:Meziantou.Framework.Imaging.Image.Load), or convert with [CloneAs\<TPixel\>](cref:Meziantou.Framework.Imaging.Image.CloneAs). A type that is not one of the twenty-two formats throws a `NotSupportedException` before anything is read.

## Convert between formats

[CloneAs\<TPixel\>](cref:Meziantou.Framework.Imaging.Image.CloneAs) returns a converted copy, and [Load\<TPixel\>](cref:Meziantou.Framework.Imaging.Image.Load) converts while loading:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvertPrecision;format=md-fenced-code-block;dedent=true -->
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

- 8 to 16 bits is exact; 16 to 8 bits rounds to the nearest value. A 16-bit conversion never goes through 8 bits.
- Color to gray uses the Rec. 709 luma of the encoded values.
- Gray to RGBA and back, opaque [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48) to [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) and back, and an alpha mask to any format with alpha and back are exact.
- A conversion never converts colors between color spaces: the ICC profile of the image is kept when it can still describe the pixels. [DiscardIncompatibleColorProfile](cref:Meziantou.Framework.Imaging.PixelConversionOptions.DiscardIncompatibleColorProfile) drops a profile that cannot, such as an RGB profile on gray pixels. To convert colors, see [Color management](../09-Color/03-ColorManagement.md).

## Nothing is lost silently

An operation that would lose information throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException), unless you say how to convert:

| Loss | Control |
| --- | --- |
| Alpha, when converting or loading into a format without alpha | [PixelConversionOptions.BackgroundColor](cref:Meziantou.Framework.Imaging.PixelConversionOptions.BackgroundColor): the pixels are composited over it. Opaque pixels never need one. |
| Alpha, when saving JPEG, BMP in a layout other than 32-bit, plain Netpbm or a portable bitmap | The [BackgroundColor](cref:Meziantou.Framework.Imaging.PixelConversionOptions.BackgroundColor) of the encoder |
| Partial alpha, when saving GIF (one transparent color) | [GifEncoder.AlphaMode](cref:Meziantou.Framework.Imaging.Formats.GifEncoder.AlphaMode): a threshold (the default) or compositing over a background |
| 16-bit precision, when saving JPEG, WebP, QOI, BMP or TGA | `AllowBitDepthReduction` on the encoder |
| 16-bit precision, when saving AVIF or HEIC (at most 12 bits) | `BitDepth` or `AllowBitDepthReduction` on the encoder |
| 16-bit precision, when loading or converting | Request the narrower type explicitly ([Load\<Rgba32\>](cref:Meziantou.Framework.Imaging.Image.Load), [CloneAs\<Gray8\>](cref:Meziantou.Framework.Imaging.Image.CloneAs)) |
| Colors beyond the palette, when saving an indexed PNG or BMP | [AllowColorReduction](cref:Meziantou.Framework.Imaging.Formats.PngEncoder.AllowColorReduction) on the encoder. GIF always reduces each frame to 256 colors, deterministically: see [Color reduction](../06-Processing/08-ColorReduction.md) |
| Floating-point samples outside the range of the destination | [PixelConversionOptions.OutOfRangeSamples](cref:Meziantou.Framework.Imaging.PixelConversionOptions.OutOfRangeSamples) or [ToneMapping](cref:Meziantou.Framework.Imaging.PixelConversionOptions.ToneMapping) |
| Floating-point samples, when saving a format that stores integers | [ImageEncoder.FloatingPointConversion](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.FloatingPointConversion) |
| Metadata the output cannot store | [ImageEncoder.MetadataHandling](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.MetadataHandling): see [Saving images](../05-LoadingAndSaving/04-SavingImages.md) |

To know whether an image needs a background color before you convert or save it, call [IsOpaque](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.IsOpaque) on the image or on one frame. It reads the pixels, every frame and the poster for an image, and returns `true` when every alpha is the largest value of the pixel format (exactly 1 for floating-point alpha). A format without alpha is always opaque. The [MayHaveTransparency](cref:Meziantou.Framework.Imaging.ImageInfo.MayHaveTransparency) of an identified file only says what its header declares: a PNG file with an alpha channel whose pixels are all opaque reports that it may have transparency, while [IsOpaque](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.IsOpaque) returns `true`.

For example, a JPEG stores neither alpha nor 16-bit samples nor every kind of metadata, so exporting a frame of any image to JPEG sets the three controls:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ExportJpegFrame;format=md-fenced-code-block;dedent=true -->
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

## Compact formats

[La16](cref:Meziantou.Framework.Imaging.La16), [La32](cref:Meziantou.Framework.Imaging.La32), [Rgb48](cref:Meziantou.Framework.Imaging.Rgb48) and [A8](cref:Meziantou.Framework.Imaging.A8) hold what many images need in less memory: a gray image with alpha in half the memory of [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) or [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64), 16-bit color without alpha in three quarters of the memory of [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64), an alpha mask in one byte per pixel. A conversion to [A8](cref:Meziantou.Framework.Imaging.A8) keeps the alpha of the source and drops its color:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_CompactFormats;format=md-fenced-code-block;dedent=true -->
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

Every processing operation and the drawing canvas accept these formats, except [Flatten](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Flatten) on an [A8](cref:Meziantou.Framework.Imaging.A8) mask, which has no color to hold the result. The PNG and TIFF encoders store them as they are (a mask as black gray with alpha); the other encoders receive a copy widened without loss to [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) or [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64), then apply their own rules, such as the background color a JPEG needs for pixels that are not opaque.

## Formats for other APIs

[Argb32](cref:Meziantou.Framework.Imaging.Argb32), [Abgr32](cref:Meziantou.Framework.Imaging.Abgr32), [Bgr565](cref:Meziantou.Framework.Imaging.Bgr565) and [Rgba1010102](cref:Meziantou.Framework.Imaging.Rgba1010102) exist to exchange pixel buffers with graphics and display APIs without copying them in another layout. [Bgr565](cref:Meziantou.Framework.Imaging.Bgr565) has blue in its low bits (`DXGI_FORMAT_B5G6R5_UNORM`, Android `RGB_565`), and [Rgba1010102](cref:Meziantou.Framework.Imaging.Rgba1010102) red in its low bits and alpha in its two high bits (`DXGI_FORMAT_R10G10B10A2_UNORM`, Android `RGBA_1010102`). No file loads in these formats: import a buffer with [Image.ImportPixelData](cref:Meziantou.Framework.Imaging.Image.ImportPixelData), or convert an image with [CloneAs](cref:Meziantou.Framework.Imaging.Image.CloneAs).

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_InteropFormats;format=md-fenced-code-block;dedent=true -->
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

- A packed component converts to the nearest sample of the other formats, and back exactly from 8 bits ([Bgr565](cref:Meziantou.Framework.Imaging.Bgr565)) or 16 bits ([Rgba1010102](cref:Meziantou.Framework.Imaging.Rgba1010102)). Converting to a packed format keeps fewer levels: 32 or 64 per color for [Bgr565](cref:Meziantou.Framework.Imaging.Bgr565), 1024 per color and 4 for the alpha for [Rgba1010102](cref:Meziantou.Framework.Imaging.Rgba1010102).
- Every operation, the drawing canvas and every encoder accept them. They work on [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) (for [Argb32](cref:Meziantou.Framework.Imaging.Argb32) and [Abgr32](cref:Meziantou.Framework.Imaging.Abgr32)), [Rgb24](cref:Meziantou.Framework.Imaging.Rgb24) (for [Bgr565](cref:Meziantou.Framework.Imaging.Bgr565)) or [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) (for [Rgba1010102](cref:Meziantou.Framework.Imaging.Rgba1010102)) and store the result back, in a temporary copy of each frame, so prefer one of these formats for a long series of edits.

## Floating-point and high dynamic range

[RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) and [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) hold linear light, where 1 is the reference white: a component above 1 is a highlight, a negative one is outside the gamut of the primaries, and alpha is a coverage from 0 to 1. [GrayHalf](cref:Meziantou.Framework.Imaging.GrayHalf), [GrayFloat](cref:Meziantou.Framework.Imaging.GrayFloat), [LaHalf](cref:Meziantou.Framework.Imaging.LaHalf) and [LaFloat](cref:Meziantou.Framework.Imaging.LaFloat) hold a gray level with the same meaning, in a quarter or half of the memory: they are what a floating-point gray file loads as. A color converts to them as its Rec. 709 luma (a gray color keeps its level exactly), and they convert to the color formats with their level in the three colors, exactly. OpenEXR files and the floating-point pages of TIFF files load in these formats; [Load\<RgbaFloat\>](cref:Meziantou.Framework.Imaging.Image.Load) converts any other file.

Integer formats cannot hold values outside [0, 1], so a conversion to them throws on such samples unless you compress the highlights with a tone mapping or clip them. Encoders work the same way: [some of them](../05-LoadingAndSaving/04-SavingImages.md#floating-point-images) store floating-point samples, such as OpenEXR, TIFF, DNG or JPEG XR, and the others need [FloatingPointConversion](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.FloatingPointConversion):

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_FloatingPoint;format=md-fenced-code-block;dedent=true -->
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

| Conversion | Result |
| --- | --- |
| Integer to [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) | Exact, and back to the same integer for every sample |
| Integer to [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) | Exact back for 8-bit samples, not for 16-bit ones (a half has 11 significant bits) |
| [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) to [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) | Exact |
| [RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat) to [RgbaHalf](cref:Meziantou.Framework.Imaging.RgbaHalf) | Nearest; a finite sample beyond ±65,504 is rejected unless [OutOfRangeSamples](cref:Meziantou.Framework.Imaging.PixelConversionOptions.OutOfRangeSamples) is [Clip](cref:Meziantou.Framework.Imaging.OutOfRangeSampleHandling.Clip) |
| Floating point to integer | A sample outside [0, 1] is rejected unless [ToneMapping](cref:Meziantou.Framework.Imaging.PixelConversionOptions.ToneMapping) is set or [OutOfRangeSamples](cref:Meziantou.Framework.Imaging.PixelConversionOptions.OutOfRangeSamples) is [Clip](cref:Meziantou.Framework.Imaging.OutOfRangeSampleHandling.Clip); a sample that is not a number is always rejected |

Every check runs on every frame before anything is allocated. A conversion keeps the transfer function label of its source: an sRGB [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) image becomes sRGB-encoded floats, not linear light. See [Color management](../09-Color/03-ColorManagement.md) and [OpenEXR](../10-Formats/17-OpenExr.md).

## Custom pixel types

A pixel type of your application, such as the layout of another API, implements [ICustomPixel\<TSelf\>](cref:Meziantou.Framework.Imaging.ICustomPixel{TSelf}): it names the built-in format it converts from and to ([StorageFormat](cref:Meziantou.Framework.Imaging.ICustomPixel{TSelf}.StorageFormat)) and converts whole rows. The library then imports its pixels ([Image.ImportCustomPixelData](cref:Meziantou.Framework.Imaging.Image.ImportCustomPixelData)), copies the pixels of a frame of any format to it ([CopyCustomPixelDataTo](cref:Meziantou.Framework.Imaging.ImageFrame.CopyCustomPixelDataTo), which converts them to the storage format first, with the rules of [CloneAs](cref:Meziantou.Framework.Imaging.Image.CloneAs)), and gives the rows of a frame of the storage format to edit ([ProcessCustomPixelRows](cref:Meziantou.Framework.Imaging.ImageFrame.ProcessCustomPixelRows)):

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/ExtensibilityExamples.cs;region=Imaging_CustomPixel;format=md-fenced-code-block;dedent=true -->
```csharp
public static Yuv8[] ToYuv(string path)
{
    // The pixels of any image are converted to Rgb24, the storage format of Yuv8, then to Yuv8
    using var image = Image.Load(path);
    var pixels = new Yuv8[image.Width * image.Height];
    image.Frames[0].CopyCustomPixelDataTo<Yuv8>(pixels, options: new PixelConversionOptions { BackgroundColor = new Rgba64(65535, 65535, 65535) });

    // An image is made from Yuv8 pixels, and its frames are edited as Yuv8 pixels, row by row
    using var copy = Image.ImportCustomPixelData<Yuv8>(pixels, image.Width, image.Height);
    copy.Frames[0].ProcessCustomPixelRows<Yuv8>(static (row, y) =>
    {
        foreach (ref var pixel in row)
        {
            pixel = pixel with { U = 128, V = 128 };
        }
    });

    return pixels;
}

/// <summary>A full-range BT.601 Y'CbCr pixel, converted from and to the 8-bit RGB of the library.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Yuv8(byte Y, byte U, byte V) : ICustomPixel<Yuv8>
{
    public static PixelFormat StorageFormat => PixelFormat.Rgb24;

    public static void FromStorage(ReadOnlySpan<byte> source, Span<Yuv8> destination)
    {
        for (var i = 0; i < destination.Length; i++)
        {
            double r = source[3 * i], g = source[(3 * i) + 1], b = source[(3 * i) + 2];
            var y = (0.299 * r) + (0.587 * g) + (0.114 * b);
            destination[i] = new(Clamp(y), Clamp(128 + ((b - y) * 0.564)), Clamp(128 + ((r - y) * 0.713)));
        }
    }

    public static void ToStorage(ReadOnlySpan<Yuv8> source, Span<byte> destination)
    {
        for (var i = 0; i < source.Length; i++)
        {
            var (y, u, v) = (source[i].Y, source[i].U - 128.0, source[i].V - 128.0);
            destination[3 * i] = Clamp(y + (1.402 * v));
            destination[(3 * i) + 1] = Clamp(y - (0.344136 * u) - (0.714136 * v));
            destination[(3 * i) + 2] = Clamp(y + (1.772 * u));
        }
    }

    private static byte Clamp(double value) => (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
}
```
<!-- endref -->

The members of the interface are static, so the calls are bound when the code is compiled, which works with trimming and native AOT. An image always stores the built-in format: [Image\<TPixel\>](cref:Meziantou.Framework.Imaging.Image{TPixel}), the codecs, the readers and writers and the processing operations only take the built-in pixel types.

## See also

- [Color values](../09-Color/04-ColorValues.md): named colors, hexadecimal notations and the other color types.
