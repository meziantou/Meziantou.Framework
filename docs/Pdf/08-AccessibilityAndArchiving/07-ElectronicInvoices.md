---
title: Electronic invoices
description: Attach the XML of a Factur-X, ZUGFeRD or XRechnung invoice to a PDF/A-3 document, and read the invoice of a hybrid electronic invoice.
---

A hybrid electronic invoice is a PDF/A-3 document that people read and that carries the invoice as structured data: an
XML file (a UN/CEFACT cross industry invoice) that accounting software imports. Factur-X 1.0 (France) and ZUGFeRD 2.1
and later (Germany) are the same specification; XRechnung is one of its profiles.
[AttachElectronicInvoice](cref:Meziantou.Framework.Pdf.PdfDocument.AttachElectronicInvoice) turns a document into one:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_AttachElectronicInvoice;format=md-fenced-code-block;dedent=true -->
```csharp
var font = PdfFont.Load(fontData);
var document = new PdfDocument();
document.Information.Title = "Invoice 2026-001";
document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Invoice 2026-001", font, 18, 60, 760);

// Embeds factur-x.xml, describes it in the XMP metadata, and saves the document as PDF/A-3b
document.AttachElectronicInvoice(invoiceXml, PdfElectronicInvoiceProfile.EN16931, new PdfElectronicInvoiceOptions
{
    Description = "Factur-X invoice",
    ModificationDate = new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero),
});

var pdf = document.ToByteArray();
```
<!-- endref -->

The method:

- embeds the XML as `factur-x.xml` (`xrechnung.xml` for the XRechnung profile), with the MIME type `text/xml`, and
  associates it with the document, as PDF/A-3 requires;
- describes the invoice in the XMP metadata: the properties `DocumentType` (`INVOICE`), `DocumentFileName`, `Version`
  and `ConformanceLevel` of the `fx` schema, with the PDF/A extension schema that declares them;
- sets [PdfAConformance](cref:Meziantou.Framework.Pdf.PdfDocument.PdfAConformance) to PDF/A-3: see below;
- replaces the invoice the document already has, of Factur-X or of ZUGFeRD.

The library does not build the XML and does not check it: generate it with your invoicing software, and validate it
against the rules of its profile. A `Stream` overload reads the XML from a stream.

## Profiles

The profile tells how much data the XML carries. It is written in the `ConformanceLevel` property of the metadata:

| [PdfElectronicInvoiceProfile](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile) | `ConformanceLevel` | File |
| --- | --- | --- |
| [Minimum](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile.Minimum) | `MINIMUM` | `factur-x.xml` |
| [BasicWL](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile.BasicWL) | `BASIC WL` | `factur-x.xml` |
| [Basic](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile.Basic) | `BASIC` | `factur-x.xml` |
| [EN16931](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile.EN16931) | `EN 16931` | `factur-x.xml` |
| [Extended](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile.Extended) | `EXTENDED` | `factur-x.xml` |
| [XRechnung](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceProfile.XRechnung) | `XRECHNUNG` | `xrechnung.xml` |

MINIMUM and BASIC WL have no lines: they are not complete invoices in every country. Check which profiles the
recipient accepts.

## Options

[PdfElectronicInvoiceOptions](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceOptions) sets:

- [Relationship](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceOptions.Relationship): how the XML relates to the
  pages. [Alternative](cref:Meziantou.Framework.Pdf.PdfAssociatedFileRelationship.Alternative) (the default),
  [Data](cref:Meziantou.Framework.Pdf.PdfAssociatedFileRelationship.Data) or
  [Source](cref:Meziantou.Framework.Pdf.PdfAssociatedFileRelationship.Source); the other relationships throw an
  `ArgumentException`.
- [Version](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceOptions.Version): the version of the metadata, `1.0` by
  default.
- [Description](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceOptions.Description) and
  [ModificationDate](cref:Meziantou.Framework.Pdf.PdfElectronicInvoiceOptions.ModificationDate) of the embedded file.
  The date is written only when it is given.

## PDF/A-3

A hybrid invoice is a PDF/A-3 document. When [PdfAConformance](cref:Meziantou.Framework.Pdf.PdfDocument.PdfAConformance)
is [None](cref:Meziantou.Framework.Pdf.PdfAConformance.None), the method sets the PDF/A-3 level that matches the PDF/A
identification of the XMP metadata, so that a document opened from a PDF/A-2u file becomes PDF/A-3u, and PDF/A-3b when
the document claims none. [PdfA3B](cref:Meziantou.Framework.Pdf.PdfAConformance.PdfA3B),
[PdfA3U](cref:Meziantou.Framework.Pdf.PdfAConformance.PdfA3U) and
[PdfA3A](cref:Meziantou.Framework.Pdf.PdfAConformance.PdfA3A) are kept. Any other level, or a document whose metadata
claims PDF/A-4, throws an `InvalidOperationException` before the document changes.

The save then checks the rules of PDF/A, such as the embedded fonts: see [PDF/A](03-PdfA.md). To turn an existing
document into an invoice, convert it first with [ConvertToPdfA](cref:Meziantou.Framework.Pdf.PdfDocument.ConvertToPdfA)
(see [Converting to PDF/A](04-ConvertingToPdfA.md)), then attach the invoice: the conversion rewrites the XMP metadata,
which would lose the description of the invoice.

## Read the invoice of a document

[GetElectronicInvoice](cref:Meziantou.Framework.Pdf.PdfDocument.GetElectronicInvoice) returns the invoice of a
document, or `null` when it has none:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_ReadElectronicInvoice;format=md-fenced-code-block;dedent=true -->
```csharp
var read = PdfDocument.Open(file);

// null when the document carries no invoice. The profile comes from the XMP metadata, or from the XML when the
// metadata does not describe the invoice
var invoice = read.GetElectronicInvoice();
var profile = invoice?.Profile;
var xml = invoice?.GetData();
```
<!-- endref -->

The documents of other producers do not all follow the specification to the letter, so the method:

- reads the properties of the Factur-X schema, of ZUGFeRD 2.0 and of ZUGFeRD 1.0, whether written as attributes or
  as elements, with or without the final `#` of their namespace;
- looks for the file the metadata names, then for a file named `factur-x.xml`, `xrechnung.xml`,
  `zugferd-invoice.xml` or `ZUGFeRD-invoice.xml` in any case, among the embedded files and the files associated with the
  document;
- when the metadata gives no conformance level, reads the profile from the guideline the XML declares
  (`GuidelineSpecifiedDocumentContextParameter`). The XML is parsed without its DTD.

[PdfElectronicInvoice](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice) gives:

- [Standard](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.Standard): Factur-X (and ZUGFeRD 2.1 and later),
  ZUGFeRD 2.0 or ZUGFeRD 1.0;
- [Profile](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.Profile), `null` when it is not known and for ZUGFeRD 1.0,
  whose profiles (BASIC, COMFORT, EXTENDED) are not those of Factur-X;
- [ConformanceLevel](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.ConformanceLevel),
  [Version](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.Version) and
  [DocumentType](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.DocumentType), as the metadata writes them;
- [IsDeclaredInMetadata](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.IsDeclaredInMetadata), `false` when the
  invoice was found from the name of its file only;
- [File](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.File), the embedded file, and
  [GetData](cref:Meziantou.Framework.Pdf.PdfElectronicInvoice.GetData), the XML.

The XML comes from the document: parse it as untrusted input, without resolving its DTD or its external entities.
