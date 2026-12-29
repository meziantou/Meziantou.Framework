---
title: Errors and limits
description: The exceptions the library throws, and how to open the files of untrusted users with bounded memory and time.
---

## Handle the errors of a file

Each kind of problem throws its own exception, and they all derive from [PdfException](cref:Meziantou.Framework.Pdf.PdfException). An application that accepts files from its users can tell them what is wrong:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_DescribeUpload;format=md-fenced-code-block;dedent=true -->
```csharp
public static async Task<string> DescribeUploadAsync(Stream upload, CancellationToken cancellationToken)
{
    // Lower limits for the files of unknown users: 16 MiB per decoded stream
    var options = new PdfReadOptions { MaxDecodedStreamLength = 16 * 1024 * 1024 };
    try
    {
        var document = await PdfDocument.OpenAsync(upload, options, cancellationToken);
        return $"{document.Pages.Count} pages";
    }
    catch (PdfPasswordException)
    {
        return "The document needs a password";
    }
    catch (PdfResourceLimitException)
    {
        return "The document is too large";
    }
    catch (PdfException)
    {
        // InvalidPdfContentException: not a PDF document, or damaged beyond repair
        // UnsupportedPdfFeatureException: a feature the library does not support
        return "The file is not a PDF document that can be read";
    }
}
```
<!-- endref -->

| Exception | Thrown when |
| --- | --- |
| [InvalidPdfContentException](cref:Meziantou.Framework.Pdf.InvalidPdfContentException) | The data is not a PDF document, or it is damaged beyond repair |
| [UnsupportedPdfFeatureException](cref:Meziantou.Framework.Pdf.UnsupportedPdfFeatureException) | The document uses a feature the library does not support, such as a security handler other than the standard one or a stream filter the library does not know; or a font cannot be embedded |
| [PdfResourceLimitException](cref:Meziantou.Framework.Pdf.PdfResourceLimitException) | The document exceeds a limit of [PdfReadOptions](cref:Meziantou.Framework.Pdf.PdfReadOptions), or a page exceeds a limit of the rendering |
| [PdfPasswordException](cref:Meziantou.Framework.Pdf.PdfPasswordException) | The document is encrypted, and the password of the options is neither its user nor its owner password |

The mistakes of the code that uses the library throw the usual exceptions: `ArgumentException` and its derived types for a wrong argument, `InvalidOperationException` for a call that is not allowed in the current state (a text operator outside a text object, an incremental save of a repaired document).

A damaged file that can be repaired throws nothing: [PdfDocument.Diagnostics](cref:Meziantou.Framework.Pdf.PdfDocument.Diagnostics) lists what was repaired, see [List what was repaired](02-OpeningDocuments.md#list-what-was-repaired).

## Untrusted files

A file can be written to make a reader use a lot of memory or time: a small stream that decodes to gigabytes, objects nested very deeply, a page tree or an outline that loops. Everything a file can make grow is bounded, so that a file takes time and memory in proportion to its size, and the loops are detected.

- Lower [MaxDecodedStreamLength](cref:Meziantou.Framework.Pdf.PdfReadOptions.MaxDecodedStreamLength) (256 MiB by default) to the size of the documents you expect: it is checked while a stream is decoded, so the data is never decoded past the limit. It also bounds the bitmaps and the Huffman tables of a JBIG2 image, and the work of their decoding: a few bytes of JBIG2 data cannot make the reader decode billions of pixels. A stream without filter is checked too, and the content streams of a page share the limit: together, they cannot be longer. The outputs of the filters of a stream share the limit too, and so do the packets of an XFA form. It is a limit per stream, not per document: an application that reads many streams, such as all the [embedded files](../04-MetadataAndNavigation/04-EmbeddedFiles.md), adds up the lengths itself.
- The elements of the XML packets of a document are read 128 levels deep in the XMP metadata, and 512 in an XFA form. A packet nested deeper is read as one that is not well-formed XML: the XMP metadata is ignored, and the XFA form throws [InvalidPdfContentException](cref:Meziantou.Framework.Pdf.InvalidPdfContentException).
- Some limits have no option, as no valid file comes near them. A file throws [PdfResourceLimitException](cref:Meziantou.Framework.Pdf.PdfResourceLimitException) when its cross-reference information has more objects than the file has bytes, when its cross-reference streams decode to more than 16 MiB and 64 times its length, or when its objects overlap, so that reading them parses many times the length of the file and of its object streams. The same exception is thrown for a stream that has more than 32 filters, and for an FDF or XFDF file whose fields have names of more than 67,108,864 characters in total.
- The objects read from decoded data take more memory than the data: a number of two bytes takes up to 40. The objects of the object streams of a document take up to 256 MiB and 256 times the length of the file, measured roughly: 512 MiB for a file of 1 MiB. A `MaxDecodedStreamLength` over 256 MiB adds 4 times the difference: raise it for a trusted small file that holds more objects. The operations of the contents of a page that is redacted, edited or tagged take up to 4 times `MaxDecodedStreamLength`, and at least 256 MiB. The operands of one operation of a content stream take up to 64 MiB, which is an array of more than a million items. Over these limits, the library throws [PdfResourceLimitException](cref:Meziantou.Framework.Pdf.PdfResourceLimitException).
- Objects can be shared: many fonts can have the same CMap, and many nodes the same array. The arrays and the tables are read once for all the objects that refer to them. A node of the page tree, of a name tree, of the structure or of a form belongs to one parent: the children that a node shares with another one are read only the first time, and [PdfDocument.Diagnostics](cref:Meziantou.Framework.Pdf.PdfDocument.Diagnostics) reports the ones of the page tree.
- A page that is rendered is bounded by [PdfRenderOptions.MaxOperations](cref:Meziantou.Framework.Pdf.Rendering.PdfRenderOptions.MaxOperations), and the extraction of its text by a limit of its own: see [Rendering](../06-Rendering/01-Overview.md).
- No other exception than those above escapes the reader on a damaged or hostile file: the library is tested against public corpora of broken files and by fuzzing.
- The embedded files and the text of a document are data: never execute them, and escape them before showing them in a web page. The name of an embedded file can be a path: see [Names of the files](../04-MetadataAndNavigation/04-EmbeddedFiles.md#names-of-the-files).
