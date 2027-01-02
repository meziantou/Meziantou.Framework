# Meziantou.Framework.Pdf

A fully managed PDF library: an object model, a reader that repairs broken files, the standard filters, full and
incremental writers, a document API (pages, content builder, standard 14 fonts and embedded font subsets, images,
metadata, outline, links, text extraction), the renderer of the pages (`Rendering/`) and the signatures (`Signing/`).
The renderer and the signatures were separate packages: they are part of this one so that no package depends on the
internals of another (see the sections below).

These instructions complete the repository-level `AGENTS.md`. The user guide is [readme.md](readme.md): keep the code,
the XML documentation and `readme.md` consistent in the same change.

## Hard constraints

- **Clean room.** Write the code from ISO 32000-2 (the PDF Association distributes it free of charge), the Adobe
  technical notes (CMaps, AFM, Type 1) and the specifications it references. Never copy or port code from other PDF
  libraries (PDFsharp, PdfPig, PeachPDF, pdf.js, PDFium, Poppler, MuPDF, qpdf, PDFBox, ...): they are design references
  and test oracles only. Cite the clause in the comments of the code that implements it.
- Fully managed, trimmable and NativeAOT-compatible (`IsTrimmable`): no reflection. The dependencies of the
  repository are `Meziantou.Framework.Imaging` (the image codecs and the ICC profiles), `Meziantou.Framework.Fonts`
  (the fonts to embed: the reader, the shaper and the subsetter `FontSubsetter`, the AFM metrics of the standard fonts)
  and `Meziantou.Framework.Unicode` (the line breaking and the hyphenation of the content builder, the normalization of
  the passwords, the decomposition of the characters of the text search, so that it does not depend on ICU).
  The library uses their public API only, so it depends on them with normal (minimum) versions: never give it access to
  their internals again (`InternalsVisibleTo`); make a type public in Fonts or
  Imaging, or compile its source into this library, instead.
- **Bilevel filters** (`Filters/CcittFaxFilter.cs`, `Filters/Jbig2/`): `CCITTFaxDecode` reads the rows with the CCITT
  decoder of the TIFF codec of Imaging, and JBIG2 decodes with the MQ decoder of its JPEG 2000 codec. Their sources
  (`TiffBitReader`, `TiffCcittCode(s)`, `TiffCcittDecoder`, `Jpeg2000MqDecoder`, `Jpeg2000MqTables`) are compiled into
  this library in its namespace (`MEZIANTOU_FRAMEWORK_PDF`, see the project file): a change to them changes both. JBIG2 follows T.88 with the context bit order of its figures: the typical prediction
  contexts alias the contexts of particular templates, so the order matters. Both were checked pixel by pixel against
  MuPDF, Poppler and PDFium on the corpora (`expectations/bilevel-images.txt` of the corpus tests records the digests).
  The encoders of `PdfImage.FromBilevel` (`CcittFaxFilter.EncodeGroup4`, `Jbig2Encoder`: one lossless generic region)
  are checked the same way by `RenderingInteropTests.BilevelImagesAreDecodedByOtherReaders`.
- **Conformance** (`Conformance/`, `Structure/`): the save checks what it can of the PDF/A and PDF/UA levels and writes
  what they need (output intent, XMP identification with the extension schema of PDF/UA for PDF/A-2 and -3, viewer
  preferences, annotation flags; PDF/A-4 leaves the document information dictionary out of the trailer; PDF/A-1 is
  written as PDF 1.4 with a cross-reference table, a version 2 sRGB profile (`SrgbV2Profile`) and the `CIDSet` of the
  font subsets; PDF/UA-2 puts the PDF 2.0 standard types in the PDF 2.0 namespace and needs structure destinations).
  `PdfAConformance` is a published enum: new levels are appended, never inserted. Embedded files
  (`Navigation/PdfEmbeddedFile*.cs`) write the name tree as one flat sorted node and associate the document files with
  the catalog (`/AF`). The electronic invoices (`PdfDocument.ElectronicInvoice.cs`, Factur-X 1.0 / ZUGFeRD 2) embed
  the XML and write the `fx` properties with their PDF/A extension schema when the invoice is attached
  (`XmpPacketWriter` replaces the extension schemas of the same namespace); the save keeps them, and the
  title, author, dates... that only the packet has (`XmpInformation`), as a PDF/A-4 file has no information dictionary. The
  structure tree keeps its parent tree in objects as the content is tagged (`/StructParents` of the pages,
  `/StructParent` of the annotations) and writes it as one flat number tree. `ConformanceInteropTests` validates the
  documents with the veraPDF of the Meziantou.Prebuilt release: the rules they are known to fail are listed in
  `tests/Meziantou.Framework.Pdf.InteropTests/verapdf-known-failures.txt`, which must stay empty unless a rule cannot
  be met.
- **Encryption** (`Security/`): `SecurityHandler` holds the file key and the crypt filters. The standard security
  handler (7.6.4), revisions 2 to 6, computes the key from a password; the public-key security handler (7.6.5,
  `SecurityHandler.PublicKey.cs`, `adbe.pkcs7.s3`/`s4`/`s5`) from a seed decrypted with `EnvelopedCms` and the private
  key of `PdfReadOptions.Certificate`, and writes `adbe.pkcs7.s5` with one enveloped data per set of permissions. Its
  fixtures are written by pyHanko (`eng/pdf/generate-pubsec-fixtures.py`, `TestData/PubSec` of the tests). The reader decrypts each
  object when it is loaded (`PdfFileReader.Security`), except the encryption dictionary, the cross-reference streams,
  the metadata when `/EncryptMetadata` is false and the signature of a signature dictionary; the objects of an object
  stream are decrypted with their container. The writer encrypts the strings through the serializer and the streams
  after compression, with the keys of the file the document was read from or new ones (`PdfEncryption.Handler`). RC4 is
  implemented here (the base class library has none); the passwords of revision 6 go through SASLprep with the managed
  normalization of `Meziantou.Framework.Unicode`, so that the reading does not depend on ICU. Every variant is checked
  against qpdf in both directions (interop tests).
- **Graphics objects** (`Graphics/`): the values that do not belong to a document (`PdfFunction`, `PdfShading`,
  `PdfExtGState`, `PdfShadingPattern`, `PdfSoftMask`) create their objects in each document that uses them, once
  (`PdfDocument.SharedResources`); the objects with content (`PdfForm`, `PdfTilingPattern`) belong to their document and
  are created by it. The meshes are written with 32-bit coordinates and 16-bit components mapped by `/Decode`.
- **Pages and forms** (`PdfPageCollection.cs`, `PdfObjectImporter.cs`, `PdfPageReferenceRemover.cs`, `Forms/`): a page
  imported from another document is deep-copied by the importer of that source (one per pair of documents, so that the
  shared objects are copied once); the copy stops at the page objects, whose references are patched when their page is
  imported. Removing a page removes the references of the document to it (destinations, named destinations, structure
  tree, form fields). The caches of the document model (annotations of a page, resource names of a builder) are
  invalidated by the `Version` of `PdfArray` and `PdfDictionary`, incremented by every change. The appearances the
  library writes for markup annotations use the standard 14 fonts; those of form fields use the font of their default
  appearance when the form knows it (an embedded font of the document, or one given to `AddFont`), a standard 14 font
  otherwise. The fields the form creates (`PdfInteractiveForm.Create.cs`) put their fonts in `/DR`, embedded whole
  for the editable fields (`EmbeddedFontUsage.EmbedAllGlyphs`), and draw the symbols of the buttons as paths.
- **Embedded fonts** (`Fonts/EmbeddedPdfFont.cs`, `Fonts/EmbeddedFontUsage.cs`): a `Type0` font with `Identity-H`
  codes that are the glyph identifiers (the subset keeps them: CID = GID), a `ToUnicode` CMap of the glyphs that show
  one cluster, and `/ActualText` around the texts whose glyphs cannot give them back. The content builder shapes the
  text and writes `TJ` arrays; the font objects are written when the document is saved, so the subset grows with the
  content until then. The subsetter lives in `Meziantou.Framework.Fonts` (`FontSubsetter`, `CffSubsetWriter`); it makes a
  static font of an instance of a variable font. The invisible text (`DrawInvisibleText`) has a font of its own in each
  document (`Fonts/GlyphlessFont.cs`): one CID for each text, all of them shown with one glyph. The glyph paints nothing
  but must have a size: some readers measure a text with the outlines of its glyphs, not with their widths, and leave the
  texts narrower than 0.01 point out of the selection, the search and the copy. A word has a glyph for each of its
  characters: they compare the gap between two glyphs with their width to find the spaces.
- Public namespaces: `Meziantou.Framework.Pdf` (document API) and `Meziantou.Framework.Pdf.Objects` (object model).
  Implementation types are `internal`, in sub-namespaces by folder (`Parsing`, `Writing`, `Filters`, `Fonts`, `Text`,
  `Content`, `Metadata`). Every public member is documented (`DisableDocumentationWarnings` is `false`).
- The text of glyph names comes from `AdobeGlyphList` of Meziantou.Framework.Fonts, which owns the Adobe Glyph List. The
  vendored fonts are embedded as resources and listed in `THIRD-PARTY-NOTICES.md`.
  Do not modify them. The metrics of the standard 14 fonts come from `AfmFontMetrics.GetStandardFont` of
  Meziantou.Framework.Fonts, which embeds the Adobe AFM files: do not add another copy.

## Behavior rules

- **Errors** are distinct: `InvalidPdfContentException` (malformed beyond repair), `UnsupportedPdfFeatureException`
  (valid but not supported), `PdfResourceLimitException` (a limit of `PdfReadOptions`), all deriving from
  `PdfException`; argument and state errors use the `ArgumentException` family and `InvalidOperationException`. No other
  exception may escape the reader: the fuzz tests and the corpus tests check it.
- **Readers repair.** Real files are damaged: the lexer accepts what readers accept (signs and points in numbers,
  unknown escapes, invalid hexadecimal digits), a wrong cross-reference entry falls back to a scan of the file
  (`PdfRecoveryScanner`), a missing or broken cross-reference rebuilds everything (`PdfFileReader.Repair`,
  `PdfDocument.IsRepaired`), a stream whose `/Length` is wrong ends at `endstream` (or at the `endobj` of its object when it comes first, so that the bytes an update appends do not change it), a damaged Flate stream gives the data
  before the damage. A reference to an object that does not exist is the null object (7.3.10).
- **Bounded work.** Everything a file can make expand is bounded: the decoded length of a stream
  (`MaxDecodedStreamLength`, checked as the output grows), the nesting of objects (`MaxNestingDepth`), the page tree and
  the outline (depth and visited sets), chains of references and of `/Prev` sections, the objects of a repaired file (parsed up to the next object or trailer the scan found, `PdfRecoveryScanner.GetBoundary`), the decoded object streams kept (`ObjectStreamCache`), the names shared by a reader (`PdfNameCache`), the `/W` arrays of CID fonts (an
  entry per range, whatever its length), the filters of a stream (`PdfFilterPipeline.MaxFilters`). A malformed file must take time and memory in proportion to its size.
- **Shared objects are read once.** Any array, dictionary or stream can be referenced by many objects, so reading it for
  each of them multiplies the work. A walk of a tree also marks the arrays of children (`/Kids`, `/K`) as visited, not only
  the nodes. What is derived from an object (a CMap, widths, an encoding, a color table) is immutable and kept by the
  reference of the object in a `DerivedObjectCache`, or in the `RenderCache` of a session.
- **Objects are loaded lazily** (`PdfIndirectObjectCollection`): an object of the file is parsed when a reference to it
  is first resolved, and from a seekable stream (`PdfDocument.OpenSeekable`, `StreamPdfInput`) the data of a stream is
  read when it is first used. When an object is loaded, its fingerprint (`PdfObjectFingerprint`) records the instance and
  the version of the data of a stream; `PdfDictionary` and `PdfArray` record that a public member modified them after
  they were parsed. An incremental save writes the objects that were replaced or whose containers were modified, and the
  new ones: mutating an object through the public API needs no other bookkeeping, but code that loads objects (the
  parser, the decryption) uses the internal `SetParsed` members, which do not mark them modified.
- **The high-level API writes the objects.** `PdfPage`, `PdfDocumentInformation`, `PdfAnnotationCollection` read and
  write the dictionaries directly; the outline is the exception (`PdfOutlineCollection` is a model written back by
  `PdfDocument.PrepareForSave`, which only rewrites what changed).
- **Deterministic output.** A save depends only on the document and the options: objects are numbered in the order
  they are reached from the trailer, dictionaries keep the order of their entries, the file identifier is a hash of the
  content, numbers are written without exponent with at most six decimals (those read from a file, `PdfReal.IsExact`,
  with the decimals that keep their value). Never write a date, a random value or the version of the library implicitly.
- A full save writes the objects reachable from `/Root`, `/Info` and the private entries of the trailer, with the
  `/Length` of the streams written direct (the indirect length objects of a file become unreachable). An incremental
  save keeps the kind of cross-reference of the original file (object streams with cross-reference streams), writes the
  removed objects as free entries, writes the original file alone when nothing changed, and refuses a repaired file.
  A reference to an object of another document is an error in both.
- **Bounded output buffers.** A save streams the file through `PdfByteWriter` with a `PdfOutputSink`: a stream for the
  synchronous saves, blocks of memory for `SaveAsync` and `ToByteArray`. The file identifier is an incremental hash of
  what is written, so nothing reads the output back; the original file of an incremental save is passed as one block.
  The data of the file a seekable stream is read from (`PdfStream.PendingRange`, the original file of an incremental
  save) is copied from the input in chunks (`PdfByteWriter.Write(PdfInput, ...)`), or kept as a range by the segments
  of the asynchronous saves and read when they are written: a save of a file larger than 2 GB never holds it in memory.

## Renderer (`Rendering/`, namespace `Meziantou.Framework.Pdf.Rendering`)

The renderer of the pages: a content stream interpreter that draws on the `DrawingCanvas` of
`Meziantou.Framework.Imaging`. It reads the embedded font programs with the public `CffFont` and `TrueTypeGlyphOutlines`
of `Meziantou.Framework.Fonts`; the errors of the font programs it parses itself are `InvalidPdfContentException`.

- **Clean room**: write the code from ISO 32000-2, the Adobe technical notes (Type 1, CFF, Type 2 charstrings) and the
  specifications they reference. PDFium, pdf.js, Poppler and MuPDF are test oracles only.
- `DrawingCanvas` is a `ref struct`: the canvas is a parameter of the methods that draw, never a field; the callbacks
  of `Clip`, `Layer`, `Mask` and `Filter` receive the canvas they draw on.
- **Bounded work.** Every operator, glyph, image and shading is charged to `PdfRenderOptions.MaxOperations`
  (`RenderCache.Charge`); the nesting of forms, patterns, Type 3 glyphs and soft masks is limited (`MaxDepth`), as are
  the pixels of images and shadings, the meshes and the clips. The errors of the content are skipped where they occur
  (`RenderCache.IsContentError`): a damaged object does not stop the page.
- **Bundled fonts** (`Rendering/Fonts/Substitution/`): the Liberation fonts (SIL Open Font License 1.1) and the DejaVu
  Sans of Symbol and ZapfDingbats (Bitstream Vera license) are generated by
  `dotnet run eng/pdf/update-substitution-fonts.cs` from the pinned releases; never edit them by hand. Keep
  `THIRD-PARTY-NOTICES.md` in sync with them.
- **Bounded layers.** A drawing is clipped to the pixels it can change before the clip, the soft mask and the blend
  mode of the graphics state are applied (`PaintWithState` with bounds): the layers of the canvas are as large as the
  clip they are created in.
- Tests: `PdfRendererTests` (the pixels of small documents built with the content builder), and
  `tests/Meziantou.Framework.Pdf.Corpus` (`PdfJsRenderedPages`): the pages of the reference tests of pdf.js are
  rendered at 36 dpi and compared with PDFium (`pdfium_test` of the Meziantou.Prebuilt release). The pages that differ
  by more than 5% of their pixels are recorded in `expectations/rendering.txt`; run the test on Windows with
  `PDF_UPDATE_EXPECTATIONS=1` (one target framework) to record them.

## Character collections

- `Text/CharacterCollections/*.bin` (the characters of the CIDs of the Adobe collections, BSD license) are generated by
  `dotnet run eng/pdf/update-character-collections.cs` from a pinned commit, and compiled in `CidCollectionData.g.cs` by the
  embedded-data step of `eng/update-all.cs`; never edit them by hand. Keep `THIRD-PARTY-NOTICES.md` in sync with them.

## Performance notes

Measured with `benchmarks/Meziantou.Framework.Pdf.Benchmarks`; each kept an output identical to the code before it.

- The paint pipeline (`ContentRenderer.Painting.cs`) passes a state to static lambdas (`Paint<TState>`,
  `PaintWithState<TState>`): a glyph or a path painted without a layer allocates its brush only. The closures are made
  in the methods of the layers (`PaintWithLayers`, `PaintKnockoutElement`, `ApplyClipPath`): a lambda that captures a
  parameter makes the compiler allocate its closure when the method starts, even on the paths that do not use it.
- The lexer (`PdfLexer.NextCore`) reads the bytes of a token with a local position and span, and stores the position
  once per token. The literal strings of a CMap stay tokens until the block that uses them ends (`CMap.ParseInto`): a
  CMap of a large character collection would otherwise be tens of thousands of string objects alive at once.
- The text extraction reads the glyphs in place (`ref readonly`, `in`: a glyph is a 72-byte structure), computes the
  cosine and sine of the angle of a line once (`GetOffset`), takes the text of a word from the line it was appended to,
  and reuses the lists of `AppendLine` for every line.
- JBIG2 (`Jbig2GenericRegion.DecodeRow`): without a skip bitmap and with the adaptive pixels at their default positions,
  the context is the sliding windows only, and the pixels of a row are gathered by bytes (1.8 times faster on a scanned
  page). The other cases read the pixels of the bitmap as before.
- The writer checks the capacity of its buffer in `PdfByteWriter.WriteByte` itself, and writes the runs of a literal
  string that need no escape as blocks. The content builder formats the glyph identifiers of the `TJ` arrays in place;
  `EmbeddedFontUsage` records the glyphs in a bit set before its sorted set.
- A tagged document of an application is a large graph of small objects: most of the time of a collection is spent on it, so
  that what a page, a run of glyphs or a structure element allocates matters more than the instructions. `ShowGlyphs` records
  a text whose glyphs each show one character without a list of their texts (`EmbeddedPdfFont.ShowsCharacters`), the
  marked content is written without a dictionary, the buffer of a page has the length of the content of the page before it
  (`PdfDocument.GetExpectedContentLength`), and a full save numbers the objects in an array (`ObjectNumbers`).
- Arrays of 85,000 bytes or more are large objects, which only the collections of all the generations release. The buffer
  of the object streams comes from the shared pool (`PdfByteWriter.CreatePooled`) and is returned when the save ends: the
  bytes given to the caller never come from it.
- The PNG predictors (`Predictor.Unfilter`) reverse the Sub, Average and Paeth rows after the first one with the
  vectorized filters of the PNG codec of Imaging (`PngFilters`, compiled into this library like the CCITT decoder): the
  row is copied, then reconstructed in place. `Predictor.UnfilterScalar` is the reference they are compared with
  (`PdfFilterTests`, the `pdf-png-predictor` fuzz target), and `PdfVectorizedFallbackTests` runs the filter tests again
  with the instruction sets turned off. Reversing the rows of a 1024x1024 image of random bytes (`DecodePng` alone, AVX-512
  machine) takes 0.05 to 0.07 times as long with Paeth for 3 and 4 bytes per pixel, 0.2 to 0.3 times with Sub, 0.8 with
  Average (1.0 for 1 byte per pixel, which has no vector path) and 0.65 with Paeth for 1 byte per pixel.
- Most of the time of a save with images is their compression. `PngPredictorSelector` compresses bands of the rows (an
  eighth of the image, 1 MB at most) to choose between the samples and the PNG predictors instead of compressing the whole
  image both ways, and to use the Huffman codes only (`ZLibCompressionStrategy.HuffmanOnly`) for the noisy photos: 5 to 15%
  smaller in about a third of the time. The thresholds were chosen with about 1,900 images (photos, screenshots, drawings,
  symbols, soft masks): none was more than 1% larger than the smaller of the two ways. Measure the sizes of such a set again
  before changing them: with a ratio of 0.9 for the samples that compress very well, some drawings were 30% larger. The level 5
  would save a quarter of the time of the other photos, for files 1 to 3.5% larger. A count of the bytes that are the ones
  of the pixel before, or above, finds the flat drawings first: compressing their bands only to learn that they compress well
  made the save of a page with a logo 25% slower. No image whose bands decide has as many of them.
- `PngImageData` stores the data of a PNG file as it is (`PdfImage.FromImage(image, source)`, which the PDF output of
  WebPlatform uses). The file is not trusted: each of its rows must be the samples of the image after the filter of the row,
  and the end of the data and its checksum are checked. Its size is the hard part: the bands of `PngPredictorSelector` are
  compressed without the rows before them, so comparing them with the part of the data that gives the same rows favors the
  file, and accepted data up to 25% larger than what the writer makes. Three conditions together kept every one of 7,000
  files (345 images, each written with several filters and levels) less than 3% larger, and 1.3% of the accepted ones more
  than 1% larger: this comparison, a declared compression level of at least 2, and filters as good as the ones of the writer
  once the same bands are compressed the same way. `PdfImage.Load` does not use it: it would keep a copy
  of the data until the save. The chunks of a file are joined only when they are stored: a copy of every refused file raised
  the peak memory of a page with a large photo. The `pdf-png-image-data` fuzz target checks that the accepted data decodes to the samples.
- The Adler-32 of `FlateDecode` is `Meziantou.Framework.Hashing.Adler32` (vectorized); the password hash of revision 6
  (`SecurityHandler.HashAes256`) reuses its buffers across its rounds.
- `PdfRenderOptions.GlyphRendering = PdfGlyphRendering.Cached` fills the glyphs with `DrawingCanvas.FillGlyphOutline`:
  a mask for each outline of `RenderFont` (found by reference), linear part of the device transformation and quarter of
  a pixel, kept in `RenderCache.GlyphMasks` (16 MiB, emptied with the cached objects, which hold the fonts). It is
  opt-in because the glyphs move by up to an eighth of a pixel; the default (`Exact`) keeps the pixels of the fill of
  each transformed outline. With masks, a page of text of the benchmark document renders 2-2.7 times faster (72 to
  300 dpi). A mask costs about what the fill of the outline costs: all the gain comes from reusing them, so a finer
  position in a pixel (1/16) gains nothing at the resolutions of print. The strokes, the clips of the text rendering
  modes and the glyphs of Type 3 fonts are not cached.
- The file identifier is the 128-bit XXH3 of the content written (`System.IO.Hashing.XxHash128`), not MD5: the
  identifier only tells files apart (ISO 32000-2, 14.4 suggests MD5 but requires no algorithm), and MD5 took a fifth of
  `Save` for a document of text and nine tenths for a document with large streams of data, which a save only copies.
  Keep hashing the whole content: a hash of less would give two files the same identifier.

## Signatures (`Signing/`, namespace `Meziantou.Framework.Pdf.Signing`)

Signs and verifies the signatures of documents, with `System.Security.Cryptography.Pkcs`.

- **Clean room**: write the code from ISO 32000-2, ETSI EN 319 142-1 (PAdES), RFC 5652 (CMS), RFC 5035 (ESS),
  RFC 3161, RFC 5280 (certificates and revocation lists) and RFC 6960 (OCSP). Apache PDFBox and Poppler are test oracles only.
- The signature is appended as an incremental update: the bytes of the file it is added to never change, so that the
  earlier signatures stay valid. The byte ranges and the signature are written in place of placeholders of fixed
  widths; the writer does not encrypt the `/Contents` of a signature dictionary.
- PAdES baseline: the signed attributes are content-type, message-digest and ESS signing-certificate-v2; the
  signing-time attribute is not written (the time is `/M`).
- The CMS signed data is encoded and checked by `CmsSignature`, not by `SignedCms`, so that the digest of the file is
  computed range by range without a copy of the file; `SignedCms` decodes the signatures and checks the algorithms
  `CmsSignature` does not know, and the signatures without signed attributes, with a copy of the signed bytes.
- The signature values computed outside the process (`PdfExternalSigner`, `PdfPreparedSignature`) are checked with the
  public key of the certificate before they are written (an ECDSA value in the IEEE P1363 format is converted to DER).
  The space reserved for a signature is computed from the largest signature value of the key, without signing.
- The trust checks (`SignatureTrustEvaluator`) build the chains with `X509Chain` without revocation, and check the
  revocation with the OCSP responses (RFC 6960, `OcspResponseData`) and the revocation lists (RFC 5280,
  `CertificateRevocationListData`) the document embeds, whose readers the `pdf-revocation-data` fuzz target covers.
- The verifier reads a signature dictionary from the revision the signature covers (a prefix of the file opened as a
  document), and `PdfModificationAnalyzer` compares that revision with the document to list and classify the changes
  made after it, for the DocMDP and FieldMDP permissions. A revision is opened only for a signature that is valid for
  the bytes of the file, one revision is kept at a time, and their number is limited: the cost is the number of
  signatures times the size of the file.
- The addresses of the validation data come from the document: `BoundedHttpClient` sends all the requests of the
  signatures, with a maximum size, a timeout until the last byte, and one type of exception.
- Tests: `PdfSignerTests` (certificates created by the tests and a time stamp authority of the tests, an
  `HttpMessageHandler`, no network); `tests/Meziantou.Framework.Pdf.InteropTests` (`SignatureInteropTests`): Poppler's
  pdfsig checks the signatures (the pinned release has no pdfsig for Windows, so they run on Linux and macOS);
  `tests/Meziantou.Framework.Pdf.Corpus`: the signed files of the corpora are verified (`expectations/signatures.txt`),
  and the documents of the signature tests of Apache PDFBox are signed with their keystore.

## Tests

| Path | Content |
| --- | --- |
| `tests/Meziantou.Framework.Pdf.Tests` | Unit tests: lexer, parser, filters (round trips and the vectors of the specification), reader and recovery (files written by `HandWrittenPdf`, independent of the writer), writer goldens (`__snapshots__`, `Meziantou.Framework.SnapshotTesting`) and round trips, incremental saves, document API, text extraction, fonts, the fixtures and their manifest, and the Arlington PDF Model checks of what the writer produces |
| `tests/Meziantou.Framework.Pdf.TestHarness` | The fixture manifest, the template expander (`PdfTemplate`), the validator of the vendored Arlington PDF Model (`ArlingtonValidator`), and the external tools (qpdf, TestGrammar, Poppler) from the release `Meziantou.Prebuilt` pins |
| `tests/Meziantou.Framework.Pdf.InteropTests` | `qpdf --check` of what the library writes, the objects the parser reads compared with `qpdf --json`, TestGrammar, `pdftotext` and `pdfinfo`, and the invisible texts that other readers extract |
| `tests/Meziantou.Framework.Pdf.Fixtures` | The fixtures, their templates and the manifest ([README](../../tests/Meziantou.Framework.Pdf.Fixtures/README.md)) |
| `tests/Meziantou.Framework.Pdf.Corpus` | No-crash tests over the external corpora pinned in `corpus.json` (`expectations/`, `corpus-skip.txt`), fetched from the snapshots of the mirror of `corpus.mirror.json` |
| `fuzz/Meziantou.Framework.Pdf.Fuzz` | Coverage-guided fuzz targets (`dotnet fuzz`, [fuzz/README.md](../../fuzz/README.md)): reading, rendering and writing documents, the filters, the parser, and the tools that rewrite documents; `dotnet test` replays their seeds and their regressions |

```shell
dotnet test --project tests/Meziantou.Framework.Pdf.Tests/Meziantou.Framework.Pdf.Tests.csproj
dotnet test --project tests/Meziantou.Framework.Pdf.InteropTests/Meziantou.Framework.Pdf.InteropTests.csproj
dotnet run eng/pdf/fetch-tests.cs
dotnet run eng/pdf/fetch-tests.cs -- --publish # after a change of corpus.json: publishes the snapshots and writes corpus.mirror.json (tools/Meziantou.Framework.TestCorpus/readme.md)
dotnet test --project tests/Meziantou.Framework.Pdf.Corpus/Meziantou.Framework.Pdf.Corpus.csproj
dotnet test --project fuzz/Meziantou.Framework.Pdf.Fuzz/Meziantou.Framework.Pdf.Fuzz.csproj
```

- **Expected values come from independent sources**: hand-computed values, the specification, files written by hand
  (`HandWrittenPdf`, the templates of the fixtures) or by qpdf, and the external tools. Never check the reader with a
  file written by the writer alone, except in round-trip tests.
- **Fixtures** are generated by `eng/pdf/generate-fixtures.cs` (see the fixtures README); never edit them or the
  manifest by hand. A valid fixture passes `qpdf --check` without warning and TestGrammar without error.
- **Goldens**: the writer goldens are exact bytes. Change them only when the output changes on purpose, and review the
  diff of the `.verified.*` files.
- **Corpus**: the outcomes that are not a clean read are listed in `expectations/<suite>.txt`; only the documented
  exceptions may be listed. After a change of the reader, run the corpus tests with `PDF_UPDATE_EXPECTATIONS=1` on one
  target framework and review the diff: an expectation that disappears is an improvement, one that appears is a
  regression to explain.
- **Fuzzing**: `eng/run-fuzz.ps1` fuzzes the targets of `fuzz/Meziantou.Framework.Pdf.Fuzz` (see
  [fuzz/README.md](../../fuzz/README.md)). A failure is fixed, and its input committed under
  `Regressions/<type>.<method>/`.
