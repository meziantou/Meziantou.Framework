---
title: Editing content
description: Replace and delete the text of the pages, replace and remove their images, convert the colors of a document, and compress scanned pages.
---

The content of the pages can be changed in place: the text a page shows, the images it paints, the colors of the whole document, and the scanned pages, which can be stored much smaller. The edits change the content streams of the document; save it with [Save](cref:Meziantou.Framework.Pdf.PdfDocument.Save) to write a file that no longer holds what was replaced.

## Replace text

[ReplaceText](cref:Meziantou.Framework.Pdf.PdfDocument.ReplaceText) shows another text in place of each occurrence of a string, in the same font, size and text state:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_ReplaceText;format=md-fenced-code-block;dedent=true -->
```csharp
// Shows another text in place of every occurrence, in the same font and size
var result = document.ReplaceText("Draft", "Final");
var edited = PdfDocument.Open(document.ToByteArray());

Assert.Equal(2, result.ReplacedCount);
Assert.Equal("Status: Final", edited.Pages[0].ExtractText());
```
<!-- endref -->

The text is found as the [text search](03-ExtractingText.md#search-a-document) finds it, with the same [PdfTextSearchOptions](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions): a match can span several text operators, and a word cut at its hyphen at the end of a line. A regular expression finds the text too, and the replacement can refer to its groups (`$1`, `${name}`):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_ReplaceTextGroups;format=md-fenced-code-block;dedent=true -->
```csharp
// The replacement refers to the groups of the regular expression
var pattern = new Regex(@"(?<amount>[0-9]+) EUR", RegexOptions.None, TimeSpan.FromSeconds(1));
document.ReplaceText(pattern, "${amount} USD");
```
<!-- endref -->

- [PdfPage.ReplaceText](cref:Meziantou.Framework.Pdf.PdfPage.ReplaceText) edits one page, and also takes the matches of a search, so that you can choose which ones to replace. [DeleteText](cref:Meziantou.Framework.Pdf.PdfDocument.DeleteText) removes the text.
- The glyphs around a match stay where they were. When the replacement is wider or narrower, [Fit](cref:Meziantou.Framework.Pdf.PdfTextReplaceOptions.Fit) says what happens to the text that follows:
  - [KeepPosition](cref:Meziantou.Framework.Pdf.PdfTextReplacementFit.KeepPosition) (the default) leaves it in place: a wider replacement can overlap it.
  - [Compress](cref:Meziantou.Framework.Pdf.PdfTextReplacementFit.Compress) squeezes a wider replacement to the width of the text it replaces, down to half its width.
  - [MoveFollowingText](cref:Meziantou.Framework.Pdf.PdfTextReplacementFit.MoveFollowingText) moves the glyphs that follow in the same text operator; the other text stays in place.
- The widths of a font that is not a standard font and gives none (an invalid font) are estimated: the text that follows a match on its line can move a little.
- The replacement uses the font of the replaced text when the font has a glyph for each of its characters. The fonts embedded as subsets often have only the glyphs the document used: set [FallbackFont](cref:Meziantou.Framework.Pdf.PdfTextReplaceOptions.FallbackFont) to show the characters they lack, otherwise these matches are left as they are.
- A match inside a form that other pages also paint is replaced in a copy of the form, on this page only. In a [tagged document](../08-AccessibilityAndArchiving/02-TaggedPdfAndPdfUA.md), the structure tree refers to the copy once no page paints the original, which is then not in the saved file.
- When a text cuts what is painted after it to the shape of its letters (the rendering modes that clip) and it is deleted, what showed through the letters is no longer painted.
- [SkippedMatches](cref:Meziantou.Framework.Pdf.PdfTextReplaceResult.SkippedMatches) lists the matches left as they are, with the reason ([PdfTextReplaceFailureKind](cref:Meziantou.Framework.Pdf.PdfTextReplaceFailureKind)): text written vertically, replacement texts (`/ActualText`), the glyphs of Type 3 fonts, and the characters no font can show.

Replacing text is not redaction: the glyphs are gone from the content, but an incremental save keeps the earlier content in the file, and the text can remain in the metadata, the bookmarks or the annotations. To remove sensitive content, use [redaction](../07-Security/05-Redaction.md).

## Replace and remove images

[ReplaceImage](cref:Meziantou.Framework.Pdf.PdfPage.ReplaceImage) shows another image in the place of an image the page paints, found with [GetImages](cref:Meziantou.Framework.Pdf.PdfPage.GetImages) ([Extracting images](08-ExtractingImages.md)):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_ReplaceImage;format=md-fenced-code-block;dedent=true -->
```csharp
// Shows another image at the place of the first image of the page; Fit keeps its proportions
var page = document.Pages[0];
var logo = page.GetImages()[0];
page.ReplaceImage(logo, PdfImage.FromImage(blue), PdfImageFit.Fit);
```
<!-- endref -->

[PdfImageFit](cref:Meziantou.Framework.Pdf.PdfImageFit) says how the new image fills the place of the old one when their proportions differ: [Fit](cref:Meziantou.Framework.Pdf.PdfImageFit.Fit) keeps the proportions with empty space on two sides, [Fill](cref:Meziantou.Framework.Pdf.PdfImageFit.Fill) keeps them and cuts the image, and [Stretch](cref:Meziantou.Framework.Pdf.PdfImageFit.Stretch) stretches it. [RemoveImage](cref:Meziantou.Framework.Pdf.PdfPage.RemoveImage) removes the image from the page.

These methods change one placement: the other pages, and the other placements on the same page, still paint the old image. To change an image everywhere it is painted, replace the image object of the document:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_ReplaceImageEverywhere;format=md-fenced-code-block;dedent=true -->
```csharp
// Every page that paints the image shows the new one
var reference = document.Pages[0].GetImages()[0].Reference!;
document.ReplaceImage(reference, PdfImage.FromImage(blue));
```
<!-- endref -->

[PdfDocument.RemoveImage](cref:Meziantou.Framework.Pdf.PdfDocument.RemoveImage) removes every placement of an image from the pages and the forms they paint.

An image can be in an optional content group (a layer that the reader shows or hides). The image that replaces it is in the same group: the replacement of a hidden image is hidden too.

In a [tagged document](../08-AccessibilityAndArchiving/02-TaggedPdfAndPdfUA.md), an image can be the content of an element of the structure tree. The image that replaces it is the content of the same element, with its alternate description. An image that is removed, and that no page paints anymore, is removed from its element: the element stays, and the saved file does not contain the image.

## Convert colors

[ConvertColors](cref:Meziantou.Framework.Pdf.PdfDocument.ConvertColors) converts the colors of a document to gray, RGB or CMYK, for instance to print it in black and white or to send it to a printing service:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_ConvertColorsToGray;format=md-fenced-code-block;dedent=true -->
```csharp
// Converts the content, the images and the shadings of every page to shades of gray
var result = document.ConvertColors(PdfDeviceColorSpace.Gray);
```
<!-- endref -->

- The conversion covers the content of the pages, the forms, the patterns, the glyphs of Type 3 fonts and the appearances of the annotations, the images, the shadings, the blending color spaces of the transparency groups and the colors of the annotations.
- A color is converted as the [renderer](../06-Rendering/01-Overview.md) shows it, through the default color spaces of the resources (`DefaultGray`, `DefaultRGB`, `DefaultCMYK`) when there are some; that of the target is removed. The colors already in the target color space do not change, so converting again to the same target changes nothing.
- [PdfColorConversionOptions](cref:Meziantou.Framework.Pdf.PdfColorConversionOptions):
  - [PreserveSpotColors](cref:Meziantou.Framework.Pdf.PdfColorConversionOptions.PreserveSpotColors) (default `true`) keeps the spot colors (`Separation` and `DeviceN`), so that a printer still gets their inks.
  - [PreserveBlack](cref:Meziantou.Framework.Pdf.PdfColorConversionOptions.PreserveBlack) (default `true`) converts black and grays to the black ink alone, when the target is CMYK: text then prints sharp.
  - [ConvertImages](cref:Meziantou.Framework.Pdf.PdfColorConversionOptions.ConvertImages) and [ConvertShadings](cref:Meziantou.Framework.Pdf.PdfColorConversionOptions.ConvertShadings) can leave the images or the shadings as they are.
  - [JpegQuality](cref:Meziantou.Framework.Pdf.PdfColorConversionOptions.JpegQuality) (default 90) is the quality of the images compressed with JPEG, which are compressed with JPEG again.
- [KeptColors](cref:Meziantou.Framework.Pdf.PdfColorConversionResult.KeptColors) lists the colors left as they are, such as the spot colors, the vertex colors of the mesh shadings without a function, the soft masks of the graphics states, and the default appearance strings of the form fields.
- The output intents stay: a PDF/A or PDF/X document converted to a color space other than that of its output intent no longer conforms.

## Compress scanned pages

A page scanned as one color image is large, and compressing it more with JPEG blurs the text. [CompressScannedImages](cref:Meziantou.Framework.Pdf.PdfDocument.CompressScannedImages) stores it as mixed raster content: a mask of the text at the resolution of the scan, compressed without loss, and two small JPEG images, the colors of the text and the paper with its pictures:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfPageTests.cs;region=Pdf_CompressScannedImages;format=md-fenced-code-block;dedent=true -->
```csharp
// Splits the scanned pages into a sharp mask of the text and two small JPEG images
var count = document.CompressScannedImages();
```
<!-- endref -->

- An image is a scanned page when it covers most of the page ([MinPageCoverage](cref:Meziantou.Framework.Pdf.PdfScanCompressionOptions.MinPageCoverage), default 80% of the crop box), has no mask, and has 8 bits per component or is compressed with JPEG or JPEG 2000. It is replaced only when it has text and the new images are smaller. The images of a page that has several of them, such as a scan stored as strips, are compressed together when `MinPageCoverage` allows it.
- An image that several pages paint, such as a background or a letterhead, is compressed once, and the pages share the new images. The new images of an image in an optional content group are in the same group, and those of an image of the structure tree are in the same element.
- [BackgroundResolution](cref:Meziantou.Framework.Pdf.PdfScanCompressionOptions.BackgroundResolution) (default 100 dpi), [ForegroundResolution](cref:Meziantou.Framework.Pdf.PdfScanCompressionOptions.ForegroundResolution) (default 50 dpi) and [JpegQuality](cref:Meziantou.Framework.Pdf.PdfScanCompressionOptions.JpegQuality) (default 50) trade the size of the file for the quality of the paper, the pictures and the colors of the text. The shapes of the text keep the resolution of the scan.
- The text that recognition added to the page (invisible text) does not change.
- The method returns the number of images replaced; [PdfPage.CompressScannedImages](cref:Meziantou.Framework.Pdf.PdfPage.CompressScannedImages) compresses one page.
