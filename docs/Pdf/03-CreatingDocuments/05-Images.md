---
title: Images
description: Draw JPEG, PNG, black and white and other images in a page, keep their aspect ratio and their transparency, and reuse them.
---

[PdfImage.Load](cref:Meziantou.Framework.Pdf.PdfImage.Load) reads an image file, and [DrawImage](cref:Meziantou.Framework.Pdf.PdfContentBuilder.DrawImage) draws it in a rectangle of the page:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfContentBuilderTests.cs;region=Pdf_DrawImage;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawImage(string imagePath, string outputPath)
{
    // A JPEG file is embedded as it is; another format (PNG, WebP...) is decoded, with its transparency
    var image = PdfImage.Load(imagePath);

    var document = new PdfDocument();
    var builder = document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder()
        .SetFillRgb(0.9, 0.93, 0.97).Rectangle(0, 0, 300, 150).Fill();

    // The image is stretched to the rectangle it is drawn in: compute the width that keeps its aspect ratio
    var height = 120.0;
    var width = height * image.Width / image.Height;
    builder.DrawImage(image, 15, 15, width, height)
        .DrawImage(image, 30 + width, 15, width / 2, height / 2); // drawn again: the file stores it once

    document.Save(outputPath);
}
```
<!-- endref -->

![A landscape picture with rounded transparent corners on a light blue background, and a smaller copy of it](images/DrawImage.png)

- The image fills the rectangle it is drawn in: compute the width or the height from [Width](cref:Meziantou.Framework.Pdf.PdfImage.Width) and [Height](cref:Meziantou.Framework.Pdf.PdfImage.Height), its size in pixels, to keep its aspect ratio.
- An image drawn several times, on one page or on several, is stored once in the file.
- A [PdfImage](cref:Meziantou.Framework.Pdf.PdfImage) does not belong to a document and is thread-safe: each document that uses it gets its own copy.

## Where images come from

| Method | Stores |
| --- | --- |
| `PdfImage.Load(path)`, `PdfImage.Load(bytes)` | A JPEG file as it is; any other format `Meziantou.Framework.Imaging` reads (PNG, WebP, GIF, TIFF...) decoded, as with [FromImage](cref:Meziantou.Framework.Pdf.PdfImage.FromImage) |
| `PdfImage.FromJpeg(bytes)` | A JPEG file as it is (gray, YCbCr or CMYK, 8 bits per sample), without decoding it |
| `PdfImage.FromImage(image)` | The first frame of an [Image](cref:Meziantou.Framework.Imaging.Image) of `Meziantou.Framework.Imaging`, whose pixels are copied |
| `PdfImage.FromImage(image, file)` | The same image, with the PNG file it was decoded from: see [PNG files](#png-files) |
| `PdfImage.FromAlphaMask(alpha, width, height, color)` | A single color and the alpha of each pixel, compressed without loss: see [Shadows and glows](#shadows-and-glows) |
| `PdfImage.FromImageAsJpeg(image, encoder)` | The first frame of an [Image](cref:Meziantou.Framework.Imaging.Image), compressed as JPEG: see [Photos](#photos) |

- A JPEG file is kept as it is: it is not decoded and compressed again, so no quality is lost.
- The other images are stored as gray or RGB samples of 8 or 16 bits, compressed without loss. The save applies the PNG predictors to the samples when they make them smaller, as they do for most photos and gradients, and it can choose from a sample of the rows. Their transparent pixels become a soft mask ([HasSoftMask](cref:Meziantou.Framework.Pdf.PdfImage.HasSoftMask)), so the page shows through them as in the example.
- The ICC profile of an image is kept, so that its colors are shown as they were meant.
- [FromImage](cref:Meziantou.Framework.Pdf.PdfImage.FromImage) throws `ArgumentException` for an image with floating-point pixels: convert it to an integer pixel format first.

A shadow or a glow, whose pixels have one color, is smaller with [FromAlphaMask](cref:Meziantou.Framework.Pdf.PdfImage.FromAlphaMask): see [Shadows and glows](#shadows-and-glows).

To resize, crop or convert an image before drawing it, process it with `Meziantou.Framework.Imaging`, then pass it to [FromImage](cref:Meziantou.Framework.Pdf.PdfImage.FromImage). A large photo drawn small still stores all its pixels: resize it to the resolution the page needs.

## PNG files

Compressing the samples takes most of the time of saving a document with images. The data of a PNG file is compressed in a way that PDF supports: give the content of the file with the image it was decoded from, and the save stores this data as it is when it can.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_FromImageWithSource;format=md-fenced-code-block;dedent=true -->
```csharp
// The image is decoded, and the content of its file is given with it
using var image = Image.Load(file);
var pdfImage = PdfImage.FromImage(image, file);

var document = new PdfDocument();
document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(pdfImage, 50, 500, 400, 300);

// The compressed data of the PNG file is stored as it is, unless the library compresses the pixels better
var data = document.ToByteArray();
```
<!-- endref -->

- The data is used for the gray and RGB images of 8 or 16 bits without alpha channel or interlacing, of more than 64 KB of samples. It must decode to the pixels of the image: the data of a file whose image was resized, or whose colors were converted, is not used.
- The data must be about as small as what the library would write, which a sample of the rows and the compression level of the file tell: it is at most a few percent larger. The data of an optimized PNG file gives a smaller document.
- When the data is not used, or when the content is not a PNG file, the pixels are compressed as with `PdfImage.FromImage(image)`.
- The content of the file must not change until the document is saved.

## Photos

The samples of a photo compressed without loss are large. [FromImageAsJpeg](cref:Meziantou.Framework.Pdf.PdfImage.FromImageAsJpeg) compresses the image as JPEG instead, with the settings of a [JpegEncoder](cref:Meziantou.Framework.Imaging.Formats.JpegEncoder) (quality, chroma subsampling, progressive coding):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_FromImageAsJpeg;format=md-fenced-code-block;dedent=true -->
```csharp
private static void DrawPhotoAsJpeg(Image photo, string outputPath)
{
    // A photo is much smaller as JPEG than as samples compressed without loss; its transparency stays a soft mask
    var image = PdfImage.FromImageAsJpeg(photo, new Imaging.Formats.JpegEncoder { Quality = 85 });

    var document = new PdfDocument();
    document.Pages.Add(new PdfSize(300, 150)).CreateContentBuilder().DrawImage(image, 10, 10, 128, 128);
    document.Save(outputPath);
}
```
<!-- endref -->

- JPEG loses details, and blurs sharp edges: keep [FromImage](cref:Meziantou.Framework.Pdf.PdfImage.FromImage) for drawings, screenshots and text.
- The samples of 16 bits are rounded to 8 bits, the precision of JPEG in PDF.
- The transparent pixels still become a soft mask, compressed without loss, and the ICC profile of the image is kept.
- A JPEG file you already have is better drawn with [Load](cref:Meziantou.Framework.Pdf.PdfImage.Load) or [FromJpeg](cref:Meziantou.Framework.Pdf.PdfImage.FromJpeg): it is kept as it is, without a second loss.

## Black and white images

A scan, a fax or a line drawing has one bit per pixel. [FromBilevel](cref:Meziantou.Framework.Pdf.PdfImage.FromBilevel) stores it in one bit per pixel with a compression made for such images, which is much smaller than the gray samples of [FromImage](cref:Meziantou.Framework.Pdf.PdfImage.FromImage):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=PdfImage_FromBilevel;format=md-fenced-code-block;dedent=true -->
```csharp
// A 16 x 2 image, one bit per pixel: a set bit is a black pixel
byte[] pixels = [0b1111_0000, 0b0000_1111, 0b1010_1010, 0b0101_0101];
var image = PdfImage.FromBilevel(pixels, width: 16, height: 2, PdfBilevelCompression.CcittGroup4);

var document = new PdfDocument();
document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(image, 50, 700, 160, 20);
var data = document.ToByteArray();
```
<!-- endref -->

The pixels are the rows of the image from top to bottom, each of `(width + 7) / 8` bytes, the most significant bit of a byte first: a set bit is a black pixel. The bits after the last pixel of a row are ignored.

| [PdfBilevelCompression](cref:Meziantou.Framework.Pdf.PdfBilevelCompression) | Stores |
| --- | --- |
| [CcittGroup4](cref:Meziantou.Framework.Pdf.PdfBilevelCompression.CcittGroup4) (default) | The Group 4 coding of fax machines and scanners (`CCITTFaxDecode`), which every reader decodes |
| [Jbig2](cref:Meziantou.Framework.Pdf.PdfBilevelCompression.Jbig2) | JBIG2 arithmetic coding (`JBIG2Decode`, PDF 1.4): usually smaller, especially for dithered images and halftones |
| [Flate](cref:Meziantou.Framework.Pdf.PdfBilevelCompression.Flate) | The rows of bits compressed with `FlateDecode` |

- Every compression is lossless: a reader shows the pixels of the image. The JBIG2 image is one generic region; the symbol coding of text, which some encoders use to replace similar glyphs by one another, is not used.
- The image is compressed when [FromBilevel](cref:Meziantou.Framework.Pdf.PdfImage.FromBilevel) is called. Group 4 coding supports images of up to 1048576 pixels per row.

## Shadows and glows

The pixels of a shadow have the same color: only their alpha changes. [FromAlphaMask](cref:Meziantou.Framework.Pdf.PdfImage.FromAlphaMask) stores the color once, and one byte per pixel for the alpha:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=PdfImage_FromAlphaMask;format=md-fenced-code-block;dedent=true -->
```csharp
// A black band that fades out to the right: only the alpha of its pixels changes
const int Width = 256;
const int Height = 32;
var alpha = new byte[Width * Height];
for (var i = 0; i < alpha.Length; i++)
{
    alpha[i] = (byte)(255 - (i % Width));
}

var image = PdfImage.FromAlphaMask(alpha, Width, Height, new Rgb24(0, 0, 0));

var document = new PdfDocument();
document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(image, 50, 700, Width, Height);
var data = document.ToByteArray();
```
<!-- endref -->

- The alpha values are the rows of the image from top to bottom: 0 is transparent and 255 is opaque.
- The image draws the same pixels as [FromImage](cref:Meziantou.Framework.Pdf.PdfImage.FromImage) with an image of this color, with less data.
- The mask is a soft mask, a transparency that PDF/A-1 does not allow. It is compressed when [FromAlphaMask](cref:Meziantou.Framework.Pdf.PdfImage.FromAlphaMask) is called.
