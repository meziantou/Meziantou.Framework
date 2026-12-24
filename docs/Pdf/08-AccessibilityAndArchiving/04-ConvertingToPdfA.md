---
title: Converting to PDF/A
description: Turn an existing PDF document into a PDF/A-1, PDF/A-2, PDF/A-3 or PDF/A-4 document, see what the conversion changed, and what it cannot fix.
---

[PdfDocument.ConvertToPdfA](cref:Meziantou.Framework.Pdf.PdfDocument.ConvertToPdfA) changes an existing document, such as a file a user sends, so that it can be saved as PDF/A-1b, PDF/A-2b, PDF/A-2u, PDF/A-3b, PDF/A-3u, PDF/A-4, PDF/A-4e or PDF/A-4f, and PDF/A-1a, PDF/A-2a or PDF/A-3a when it is tagged ([Tagging existing documents](06-AutoTagging.md) tags one). It removes what PDF/A does not allow and completes what it needs, without moving anything on the pages, then checks the document as the save does:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ConvertToPdfA;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);

// When the conversion succeeds, the save writes a PDF/A-2b document; otherwise, the violations tell what it could
// not fix, such as a font that is not embedded and has no substitute
var pdf = result.Succeeded ? document.ToByteArray() : null;
var reasons = string.Join(Environment.NewLine, result.Violations);
```
<!-- endref -->

When [Succeeded](cref:Meziantou.Framework.Pdf.PdfAConversionResult.Succeeded) is `true`, [PdfAConformance](cref:Meziantou.Framework.Pdf.PdfDocument.PdfAConformance) is set to the level, and the save writes a PDF/A document. [Changes](cref:Meziantou.Framework.Pdf.PdfAConversionResult.Changes) lists what the conversion did, and [Violations](cref:Meziantou.Framework.Pdf.PdfAConversionResult.Violations) what it could not fix. The fixes change the document even when some requirements cannot be met: open the file again to start over.

## What the conversion fixes

- **Encryption**: removed. Open the document with its password first.
- **Version**: the document gets the version of PDF of its part: PDF 1.4 for PDF/A-1, PDF 1.7 at most for PDF/A-2 and PDF/A-3 (a document of PDF 2.0 is set to PDF 1.7), PDF 2.0 for PDF/A-4. The `/Version` entry of the catalog is removed when it gives another version, such as `/2.7` for PDF/A-4.
- **Actions**: the JavaScript of the document, the actions PDF/A does not allow (Launch, JavaScript, Sound, Movie, ResetForm, ImportData, Hide, ...), the actions of the widgets and every additional action (`/AA`) are removed. The links to pages and to web sites are kept. PDF/A-4 allows the JavaScript actions and the additional actions of the fields: they are kept, as are the cursor and focus triggers of the other annotations; the additional actions of the document and of the pages are removed.
- **Presentations**: the alternate presentations and the presentation steps of the pages (from PDF/A-2), and the requirements of the document (PDF/A-4), are removed.
- **Forms**: the XFA form is removed; when the form asks the viewer to generate the appearances of the fields, they are generated and the flag is removed.
- **Annotations**: the annotations of a type the level does not allow are removed (Sound, Screen, Movie, those of a type that is not standard, 3D and RichMedia except in PDF/A-4e, file attachments in PDF/A-1, PDF/A-4 and PDF/A-4e), as are the annotations that the page does not show (the Hidden and NoView flags, which PDF/A does not allow). A hidden field stays in the form with its value, without size and with an empty appearance. The appearances other than the normal one are removed, and the missing appearances are generated for the shapes, the lines, the ink, the text markups and the fields. PDF/A-1 does not need the appearances: they are not generated.
- **Fonts**: a standard font that is not embedded (Helvetica, Times, Courier and their styles, and the names readers accept for them, such as Arial) gets an embedded substitute: Liberation Sans, Serif or Mono, which have the widths of the standard fonts, so the text does not move. It is embedded as a subset of the glyphs of its encoding, with a `ToUnicode` map.
- **Streams**: the streams encoded with LZWDecode, which PDF/A-2 does not allow, are decoded; the save compresses them with FlateDecode.
- **Images and graphics states**: the alternate images, the OPI entries, the PostScript XObjects and the transfer functions are removed, and the interpolation of the images is turned off.
- **Embedded files**: PDF/A-1 has none, and PDF/A-2 and PDF/A-4 embed PDF/A documents only, so the other files are removed (use PDF/A-3, PDF/A-4e or PDF/A-4f to keep them), with the references of the pages and of the other objects associated with them (`AF`). PDF/A-3 and PDF/A-4 get their missing names, MIME type (`application/octet-stream`) and relationship (`Unspecified`), and associate them with the document, unless they are only files of one of its parts.
- **Colors**: a document without output intent gets the sRGB one (of version 2 for PDF/A-1), or the profile of [OutputIntentProfile](cref:Meziantou.Framework.Pdf.PdfAConversionOptions.OutputIntentProfile), a valid ICC profile of a printer or a monitor in gray, RGB or CMYK, of version 2 (PDF/A-1) or of version 2 or 4. When the output intent is not RGB, an sRGB `DefaultRGB` color space gives DeviceRGB its meaning.
- **Metadata**: the XMP metadata is removed, and the save writes it again from the document information, whose characters that XML does not allow are removed. Set [KeepXmpMetadata](cref:Meziantou.Framework.Pdf.PdfAConversionOptions.KeepXmpMetadata) to keep it when it has no property of another schema: the title and the other values that only the XMP metadata has are then kept. PDF/A-4 keeps the document information in the XMP metadata only: the save writes no document information dictionary.
- **Optional content**: each configuration gets a name of its own, its order gets the groups it does not have, and none keeps automatic states (`AS`). PDF/A-1 has no optional content: see below.

## Converting to PDF/A-4

PDF/A-4 is based on PDF 2.0 and has no level u or a: the identification of the XMP metadata gives the part and the revision (`2020`), and the letter of PDF/A-4e (engineering documents, with 3D and rich media content) and PDF/A-4f. PDF/A-4f needs at least one embedded file in the files of the document:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ConvertToPdfA4F;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
document.EmbeddedFiles.Add("data.csv", "Product,Price\nBook,12\n"u8, new PdfEmbeddedFileOptions
{
    MimeType = "text/csv",
    Relationship = PdfAssociatedFileRelationship.Data,
});

// PDF/A-4f embeds files of any format. PDF/A-4 is based on PDF 2.0: the save writes the document information in
// the XMP metadata only
var result = document.ConvertToPdfA(PdfAConformance.PdfA4F);
var pdf = result.Succeeded ? document.ToByteArray() : null;
```
<!-- endref -->

## Converting to PDF/A-1

PDF/A-1 is based on PDF 1.4: it has no transparency, no optional content (layers) and no embedded files. The conversion fixes what changes nothing on the pages:

- **Transparency**: the soft masks of the images that are opaque everywhere are removed, a list of blend modes that starts with Normal becomes Normal, and the transparency groups of the pages, the forms and the appearances are removed when nothing in the document is transparent. The graphics states with an opacity of 1 and the Normal blend mode are allowed, and kept.
- **Optional content**: removed (`OCProperties` and the `OC` entries) when every group is visible in the default configuration and no membership dictionary hides content: a PDF 1.4 viewer shows every group.
- **Images**: the images of 16 bits per component are reduced to 8 bits, and the sRGB profiles of version 4 of the library become the sRGB profile of version 2.
- **Embedded files**: removed, with their file attachment annotations and their associations.

The conversion does not flatten the transparency that shows on a page: an opacity other than 1, another blend mode, a soft mask. It reports it, and the document can be converted to PDF/A-2 instead. As a failed conversion changes the document, open the file again:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ConvertToPdfA1;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var result = document.ConvertToPdfA(PdfAConformance.PdfA1B);
if (!result.Succeeded)
{
    // PDF/A-1 has no transparency, no layers and no embedded files. The conversion changed the document: open
    // the file again to convert it to another level
    document = PdfDocument.Open(file);
    result = document.ConvertToPdfA(PdfAConformance.PdfA2B);
}
```
<!-- endref -->

## What it cannot fix

The conversion reports these, and does not set the level:

- A font that is not embedded and is not a Latin standard font (such as Garamond, Symbol, ZapfDingbats or a CID font): the library has no substitute for it. Embed it with the tool that made the document.
- DeviceCMYK without a CMYK output intent: pass the profile of the printing condition in [OutputIntentProfile](cref:Meziantou.Framework.Pdf.PdfAConversionOptions.OutputIntentProfile).
- An output profile that is not a valid ICC profile, such as a truncated one, in [OutputIntentProfile](cref:Meziantou.Framework.Pdf.PdfAConversionOptions.OutputIntentProfile) or in the document.
- An annotation without appearance that the library cannot draw, such as a note or a stamp: remove it.
- For the levels u and a, text whose font gives no Unicode value: convert to the level b.
- A stream whose data is in an external file, or encoded with LZW data that cannot be decoded.
- For PDF/A-1: transparency that shows (an opacity other than 1, a blend mode other than Normal, a soft mask), layers that are hidden (removing the optional content would show them), JPEG 2000 images, ICC profiles of version 4 other than the sRGB profile of the library, 16-bit images with a color key mask, and the font subsets of the file without the `CharSet` (Type 1) or `CIDSet` (CIDFont) PDF/A-1 needs. Convert to PDF/A-2 or later.
- For PDF/A-4f: a document without embedded file in [EmbeddedFiles](cref:Meziantou.Framework.Pdf.PdfDocument.EmbeddedFiles).

The conversion is not a validator: it fixes and checks what the save checks (see [PDF/A](03-PdfA.md#what-the-save-checks)). Validate the converted documents with [veraPDF](https://verapdf.org).
