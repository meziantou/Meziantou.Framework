---
title: Normalizing documents
description: Remove the dates, identifiers and producer names that make a library write other bytes each time it generates the same document.
---

The files this library writes are reproducible: the same document gives the same bytes. Many other producers stamp each file with the current time, new identifiers and random names, so the same document never gives the same bytes twice. [PdfNormalizer](cref:Meziantou.Framework.Pdf.PdfNormalizer) removes these values, so that you can hash, compare or cache the files another library generates:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_NormalizeDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var first = PdfDocument.Open(firstFile);
var changes = PdfNormalizer.Normalize(first); // what was removed or replaced, such as /ID and /CreationDate
var firstBytes = first.ToByteArray();

// The same document, generated later: it has other dates and identifiers
var second = PdfDocument.Open(secondFile);
PdfNormalizer.Normalize(second);
var secondBytes = second.ToByteArray();
Assert.Equal(firstBytes, secondBytes);
```
<!-- endref -->

[Normalize](cref:Meziantou.Framework.Pdf.PdfNormalizer.Normalize) changes the document: save it in full to write the changes. An incremental save is not enough: it keeps the original file, with these values, and appends the changes.

## What is removed or replaced

| [PdfNormalizationChangeKind](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind) | Change |
| --- | --- |
| [FileIdentifier](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.FileIdentifier) | The `/ID` of the trailer is removed: the save writes a new one, a hash of the content |
| [Date](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.Date) | The dates are removed from the document information (`/CreationDate`, `/ModDate`) and from the XMP metadata (`xmp:CreateDate`, `xmp:ModifyDate`, `xmp:MetadataDate`, `dc:date`, `stEvt:when`, `stRef:lastModifyDate`). The dates of the embedded files, of the annotations and of the private data of the applications (`/LastModified`) become 1970-01-01, as some of them are required |
| [Producer](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.Producer) | The name and version of the library that wrote the file (`/Producer`, `pdf:Producer`) and its XMP metadata (`x:xmptk`) are removed |
| [XmpIdentifier](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.XmpIdentifier) | The identifiers of the document and of its versions are removed from the XMP metadata: `xmpMM:DocumentID`, `xmpMM:InstanceID`, `xmpMM:OriginalDocumentID`, those of `xmpMM:History` and `xmpMM:DerivedFrom`, and a `uuid:` in `rdf:about` |
| [XmpSerialization](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.XmpSerialization) | The XMP metadata had nothing to remove, but is written with the same indentation, without padding or compression |
| [FontSubsetTag](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.FontSubsetTag) | The tag of the name of a font subset (`IIJUVL+OpenSans`) becomes `AAAAAA` for the first tag, `AAAAAB` for the second one, and so on |

The other values are kept, such as the title, the author and the application that created the original document (`/Creator`), and the pages show the same content.

## Find why files differ

The changes returned tell which values the producer changes: each [PdfNormalizationChange](cref:Meziantou.Framework.Pdf.PdfNormalizationChange) has its [kind](cref:Meziantou.Framework.Pdf.PdfNormalizationChange.Kind), the [name](cref:Meziantou.Framework.Pdf.PdfNormalizationChange.Name) of the value and a [description](cref:Meziantou.Framework.Pdf.PdfNormalizationChange.Description). A document already normalized only has its [FileIdentifier](cref:Meziantou.Framework.Pdf.PdfNormalizationChangeKind.FileIdentifier).

When two files still differ once normalized, [compare what their pages show](04-ComparingDocuments.md). The normalizer does not change:

- the fonts: a producer that embeds the fonts of the system gives other files on a machine that has other versions of them, and some write the random tag of the subset inside the font file too;
- the data of the streams: the same content compressed another way gives other bytes;
- the structure of the document, such as the order of the entries of a dictionary.

## Encrypted and signed documents

- The encryption uses random keys, so [Normalize](cref:Meziantou.Framework.Pdf.PdfNormalizer.Normalize) throws `InvalidOperationException` for an encrypted document. Set [Encryption](cref:Meziantou.Framework.Pdf.PdfDocument.Encryption) to `null` first, to save the document without encryption.
- Normalizing a signed document invalidates its signatures: it throws `InvalidOperationException`, unless [AllowSignatureInvalidation](cref:Meziantou.Framework.Pdf.PdfNormalizationOptions.AllowSignatureInvalidation) is `true`. The values of the signatures, their dates included, are kept.
