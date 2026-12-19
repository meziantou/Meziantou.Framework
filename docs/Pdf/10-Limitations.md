---
title: Limitations
description: What the library does not do, so that you can plan around it.
---

## Creating documents

- The content builder breaks the lines of a text box and of the cells of a table with the Unicode line breaking
  algorithm, without a dictionary: the languages written without spaces between their words (Thai, Lao, Khmer,
  Burmese) are broken between their characters only when a word does not fit. It does not apply the bidirectional
  algorithm to the lines.
- The cells of a table of the content builder ([PdfTable](cref:Meziantou.Framework.Pdf.PdfTable)) hold text: no image, nested table or cell that spans
  several rows; the tables of a flow document have them. The justified lines stretch the spaces only.
- A flow document ([PdfFlowDocument](cref:Meziantou.Framework.Pdf.PdfFlowDocument)) hyphenates only the words that do not fit at the end of a line, and does not
  break the languages written without spaces with a dictionary. A drawing does not break across pages. It reorders the
  runs of a right-to-left paragraph, not the characters of different directions inside a run of a standard font. A
  table row taller than a page goes beyond the bottom margin. It has no form fields.
- The standard 14 fonts show the characters of `WinAnsiEncoding` (Symbol and ZapfDingbats their own); other characters
  need an embedded font.
- The glyphs of the `SVG ` table of a font are drawn as their outlines. In the other color glyphs, the parts that have
  the color of the text take it only in solid colors: in a gradient, they are black. The `plus` composition mode of
  `COLR` is drawn as `source over`, and the translucent overlap of the two layers of the `source atop`,
  `destination atop` and `xor` modes is fainter than it should be (PDF has no additive composition). The grayscale
  bitmaps of a font without outlines are drawn in black. A variable font is embedded as static fonts, one per instance used, and CFF2 outlines as
  CFF: see [Variable fonts](03-CreatingDocuments/04-Fonts.md#variable-fonts).
- The appearances the API writes for the values of form fields use the font of their default appearance when the form
  knows it, otherwise the standard 14 fonts: the fields of a saved document that use an embedded font need the font
  again to be filled ([Use an embedded font](05-ReadingAndModifying/09-Forms.md#use-an-embedded-font)).
- A page copied from another document is not tagged: the structure tree belongs to the document of the page.

## Reading and extracting

- The documents encrypted for certificates (the public-key security handler) need RSA certificates: the elliptic-curve
  recipients (key agreement) are not supported. Their crypt filters share one key: when the recipients are in several
  crypt filters, those of the streams are used.
- The text extraction does not recognize the text of scanned pages. Its reading order of the layout
  ([Read the columns in order](05-ReadingAndModifying/03-ExtractingText.md#read-the-columns-in-order)) finds the columns
  from the blank spaces of the page: it reads them from left to right, and keeps the order of the content for the text
  written vertically.
- The replacement of text ([Replace text](05-ReadingAndModifying/11-EditingContent.md#replace-text)) leaves the text
  written vertically, the replacement texts (`/ActualText`) and the glyphs of Type 3 fonts as they are. Its
  [MoveFollowingText](cref:Meziantou.Framework.Pdf.PdfTextReplacementFit.MoveFollowingText) moves the glyphs of the same text operator only: the text does not flow again. The
  conversion of colors keeps the vertex colors of the mesh shadings without a function and the default appearance
  strings of the form fields. The compression of scanned pages finds the text by its contrast with the paper: a light
  text on a dark background stays in the background image.
- The text search ([Search a document](05-ReadingAndModifying/03-ExtractingText.md#search-a-document)) ignores the case
  with the simple case mapping of Unicode, not the rules of a language ("ß" does not match "SS"), and ignores the
  diacritics by removing the nonspacing marks of the canonical
  decomposition, not with a linguistic comparison. A match does not span two pages, and a compound word cut at its
  hyphen at the end of a line is joined without its hyphen unless
  [JoinHyphenatedWords](cref:Meziantou.Framework.Pdf.PdfTextSearchOptions.JoinHyphenatedWords) is `false`.
- The library reports the permissions of an encrypted document, but does not enforce them.
- The folders of a portfolio are read, not created, and the files are not associated with their folder. The actions
  without a class of their own (threads, sounds, movies, renditions, transitions, 3D views, rich media) are read as
  dictionaries. The library does not run the actions, except the scripts of the form fields
  ([Form scripts](05-ReadingAndModifying/10-FormScripts.md)).
- The XFA forms are read and written as data only ([XFA forms](05-ReadingAndModifying/09-Forms.md#xfa-forms)): the
  template is not laid out and its scripts do not run, so the pages of a dynamic form are not rendered from it. The
  paths of [GetValue](cref:Meziantou.Framework.Pdf.PdfXfaForm.GetValue) are names and indexes, not the other SOM expressions (`[*]`, `..`, predicates).
  [SynchronizeXfaData](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.SynchronizeXfaData) skips the rich text fields, the list boxes with several choices, the global bindings and
  the bindings that are not paths of names, and does not write the values of the data back to the fields.
- A document opened over HTTP reads its whole page tree, so the dictionaries of all its pages are downloaded when the
  pages are first used; the hint tables of a linearized file are not read.
- A file larger than 2 GB is read with [OpenSeekable](cref:Meziantou.Framework.Pdf.PdfDocument.OpenSeekable): `Open(path)`, `Open(stream)` and `OpenAsync` read the
  file into one array, which cannot be larger than 2 GB. One stream cannot be larger than 2 GB.
- A file larger than 2 GB is written by [Save](cref:Meziantou.Framework.Pdf.PdfDocument.Save), [SaveAsync](cref:Meziantou.Framework.Pdf.PdfDocument.SaveAsync), [SaveIncremental](cref:Meziantou.Framework.Pdf.PdfDocument.SaveIncremental) and
  [SaveIncrementalAsync](cref:Meziantou.Framework.Pdf.PdfDocument.SaveIncrementalAsync). [ToByteArray](cref:Meziantou.Framework.Pdf.PdfDocument.ToByteArray) and the signatures are built in one array, so
  they are limited to 2 GB. A linearized file is limited to 4 GB by the offsets of its hint tables. The offsets of a cross-reference table have 10 digits: a file whose objects are after
  9,999,999,999 bytes needs a cross-reference stream ([UseObjectStreams](cref:Meziantou.Framework.Pdf.PdfSaveOptions.UseObjectStreams)), and cannot be updated incrementally if
  it has a table.

## Conformance and signatures

- The save checks what the conformance levels require of the document as a whole. The content (the order of the
  structure, the alternate descriptions, the colors of the annotations of PDF/A-1, the values of the numbers) must follow
  the other rules of the level: validate the documents with veraPDF.
- A visible signature is a new signature field: an existing signature field that is not signed yet keeps its widget,
  and the library does not draw an appearance for it.
- The trust checks of the verification ([Check the trust](07-Security/04-DigitalSignatures.md#check-the-trust)) build
  the certificate chains with the platform and check the revocation with the OCSP responses and the full revocation
  lists of the document: the delta and indirect revocation lists, the distribution points of a list, the revocation of
  the OCSP responders, the key usages of the certificates and the signature policies are not checked. Without
  [CheckRevocationOnline](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureVerificationOptions.CheckRevocationOnline), nothing is downloaded; online, the system checks the revocation at the current time.
- The PAdES level of a signature is computed from the structure of the document: B-LT needs the chains and the
  revocation evidence of the signer and of the time stamp authority of the signature in the document security store,
  whether or not the evidence is valid; B-LTA needs a valid document time stamp that covers such a store.
- A key outside the process ([Sign with a key outside the process](07-Security/04-DigitalSignatures.md#sign-with-a-key-outside-the-process))
  signs with RSA and the PKCS #1 v1.5 or PSS padding (a salt of the length of the digest), or with ECDSA. DSA and EdDSA
  keys are not supported, here or with a private key.
- The remote signer ([Sign with a remote signing service](07-Security/04-DigitalSignatures.md#sign-with-a-remote-signing-service-csc))
  implements the API v2 of the Cloud Signature Consortium for one digest per request: the application gets the OAuth 2.0
  access token, and the signature activation data of the `oauth2code` mode, itself. The asynchronous operations of the
  API and the `signatures/signDoc` operation are not used.
- The trusted lists ([Trusted lists](07-Security/06-TrustedLists.md)) are read for their trust
  services: the qualification of a certificate is computed from the type, the status and the qualifiers of its service,
  not from the QC statements of the certificate. The services of the lists are trust anchors of the time stamp
  authorities too, but the service of a time stamp is not reported. A criterion of a qualification the library does
  not evaluate (other than key usages and policies) withholds the qualification. The certificates that sign the list of
  trusted lists are not included: the application pins them. The lists in PDF are not read.
- Removing the signatures ([Remove signatures](07-Security/04-DigitalSignatures.md#remove-signatures)) keeps the
  read-only flags that the viewers set on the fields a signature locked, and the revisions of the file until it is saved in full.
- The writer encrypts the embedded files with the method of the other streams.
- A linearized file cannot be encrypted, has no object streams, and its objects are serialized twice above 64 MB. It has no
  thumbnail hint table: the thumbnails of the pages, if any, are counted with the objects of their pages.

## Converting to PDF/A

- [ConvertToPdfA](cref:Meziantou.Framework.Pdf.PdfDocument.ConvertToPdfA) converts to PDF/A-1, PDF/A-2 and PDF/A-3, levels b and u, level a for a document
  that is tagged ([AutoTag](cref:Meziantou.Framework.Pdf.PdfDocument.AutoTag) tags one, from a guess of its layout), and to PDF/A-4, PDF/A-4e and PDF/A-4f.
- It does not flatten transparency: a document whose pages show transparency (opacity, blend modes, soft masks) cannot
  be converted to PDF/A-1, nor one whose hidden layers would show, whose images are JPEG 2000, or whose font subsets
  lack the `CharSet` or `CIDSet` PDF/A-1 needs. Convert these to PDF/A-2 or later: see
  [Converting to PDF/A-1](08-AccessibilityAndArchiving/04-ConvertingToPdfA.md#converting-to-pdfa-1).
- [AutoTag](cref:Meziantou.Framework.Pdf.PdfDocument.AutoTag) puts a text operator in one element, does not reorder the content, and finds the tables from their
  rules only: see [Tagging existing documents](08-AccessibilityAndArchiving/06-AutoTagging.md#limits).
- It embeds substitutes for the Latin standard fonts only, and has no CMYK profile: see
  [What it cannot fix](08-AccessibilityAndArchiving/04-ConvertingToPdfA.md#what-it-cannot-fix).

## Redaction

- [Redact](cref:Meziantou.Framework.Pdf.PdfPage.Redact) does not change the content of the tiling patterns, the soft masks, the glyphs of Type 3
  fonts and the appearances of the annotations it keeps, nor the text outside the pages (metadata, bookmarks, the
  alternate descriptions of the structure elements): see [Redaction](07-Security/05-Redaction.md#what-is-not-removed).
- A path that crosses an area is clipped, not cut: its coordinates stay in the file. A redacted image is stored again in
  sRGB.
- A form, an image or a content stream that something else than the redacted placement uses keeps its content, which is in the
  saved file: see [Shared resources](07-Security/05-Redaction.md#shared-resources).
- The redaction of text ([Redact text](07-Security/05-Redaction.md#redact-text)) uses rectangles: for text that is neither
  horizontal nor vertical, they can reach the glyphs next to a match, which are removed too. A glyph whose outline
  reaches into the box of a match is removed with it.

## Rendering

- The renderer composites the page in sRGB, for a screen; overprinting is simulated when the options ask for it
  ([Print production](06-Rendering/06-PrintProduction.md)), with a simple model of the inks, and the colors of images
  and shadings are separated from their RGB colors. The other parameters of the output device (black generation,
  undercolor removal) are ignored.
- The halftones are ignored unless the options ask for them. They are then applied to the red, green and blue
  components of the image, to fully opaque objects only; the screens of the other colorants, `AccurateScreens` and the
  named device halftones are not used (see [Halftones](06-Rendering/05-Halftones.md)).
- [FlattenAnnotations](cref:Meziantou.Framework.Pdf.PdfDocument.FlattenAnnotations) draws the appearances in the rectangles of the annotations: the `NoZoom` and
  `NoRotate` flags are not applied. The appearances [UpdateAppearance](cref:Meziantou.Framework.Pdf.PdfAnnotation.UpdateAppearance) draws for the free texts use the standard 14
  fonts, and draw the borders of the shapes without their cloudy effect.
- The appearances generated for the annotations that have none are simple: their text is not wrapped, a rich text value
  is drawn with the standard 14 fonts, and the alignment of a text is estimated without the metrics of its font (see
  [Layers and annotations](06-Rendering/04-LayersAndAnnotations.md)).
