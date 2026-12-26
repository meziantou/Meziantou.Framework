---
title: Reading and modifying
description: Open existing PDF documents, extract their text, change their pages and metadata, and save them in full or incrementally.
---

[PdfDocument.Open](cref:Meziantou.Framework.Pdf.PdfDocument.Open) reads an existing document: every member of [PdfDocument](cref:Meziantou.Framework.Pdf.PdfDocument) then works on it as on a document you create. Pages can be read, drawn on, added and removed; the metadata, the outline and the attachments can be changed; and the document is saved again.

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ReadDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var pageCount = document.Pages.Count;
var text = document.Pages[0].ExtractText();
```
<!-- endref -->

## What the reader supports

- Cross-reference tables and streams, hybrid files, object streams, incremental updates and linearized files.
- Every standard filter of the streams: `FlateDecode` and `LZWDecode` (with their predictors), `ASCIIHexDecode`, `ASCII85Decode`, `RunLengthDecode`, `CCITTFaxDecode`, `JBIG2Decode`, and `DCTDecode` and `JPXDecode` through the codecs of `Meziantou.Framework.Imaging`.
- `BrotliDecode` (with its predictors), an extension of PDF 2.0 that the PDF Association publishes. The raw dictionaries (`/D`) are supported, except for the data whose first bytes are encoded in a way that depends on the end of the dictionary, which is common for binary data compressed at the highest levels: decoding it throws an `UnsupportedPdfFeatureException`. The serialized dictionaries of RFC 9841 are not supported. PDF/A does not allow `BrotliDecode`: the conversion to PDF/A compresses these streams with `FlateDecode`.
- Encrypted documents of the standard security handler, with the user or the owner password.
- Damaged files: a file whose cross-reference information is wrong is repaired by scanning it, a stream whose length is wrong ends where its data ends, and the damaged data of a filter (`FlateDecode`, `ASCII85Decode`, `ASCIIHexDecode`, a truncated row of a predictor) gives the bytes decoded before the damage. [Diagnostics](cref:Meziantou.Framework.Pdf.PdfDocument.Diagnostics) lists what was repaired.

The objects of a file are parsed when they are first used, not when the document is opened, and the document keeps the data of the file it was read from.

## In this section

- [Opening documents](02-OpeningDocuments.md): files, streams and arrays, passwords, read options, repaired files and the list of what was repaired.
- [Extracting text](03-ExtractingText.md): the text of a page, search a document, and extract ruled tables.
- [Modifying documents](04-ModifyingDocuments.md): stamp the pages, draw under their content, add watermarks, add and remove pages, full and incremental saves.
- [The object model](05-ObjectModel.md): read and change the objects of a document directly.
- [Errors and limits](06-ErrorsAndLimits.md): the exceptions, and how to open the files of untrusted users.
- [Managing pages](07-ManagingPages.md): move, duplicate, remove and merge pages, page boxes, display coordinates, and stamp a page on others.
- [Extracting images](08-ExtractingImages.md): the images of a page, where they are, and their pixels.
- [Forms](09-Forms.md): create, read, fill and flatten the fields of an interactive form.
- [Form scripts](10-FormScripts.md): read the scripts of a form, and run its calculations in a sandbox.
- [Editing content](11-EditingContent.md): replace and delete text, replace and remove images, convert the colors, and compress scanned pages.
