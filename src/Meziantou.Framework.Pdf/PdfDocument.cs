using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Parsing;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf;

/// <summary>A PDF document: its pages, metadata and outline over the object model (ISO 32000-2).</summary>
/// <remarks>
/// <para>
/// A document is read with <see cref="Open(byte[], PdfReadOptions?)"/> or created with the constructor, and written with
/// <see cref="Save(Stream, PdfSaveOptions?)"/> or, for a document that was read, appended to with
/// <see cref="SaveIncremental(Stream, PdfSaveOptions?)"/>. The high-level members (<see cref="Pages"/>,
/// <see cref="Information"/>, <see cref="Outlines"/>) read and write the objects of <see cref="Objects"/>: changes made
/// through either are visible through both.
/// </para>
/// <para>A document supports one operation at a time; it is not thread-safe.</para>
/// </remarks>
public sealed partial class PdfDocument
{
    private PdfPageCollection? _pages;
    private PdfDocumentInformation? _information;
    private PdfOutlineCollection? _outlines;
    private PdfStructureTree? _structureTree;
    private PdfStream? _lastPageContent;
    private PdfEmbeddedFileCollection? _embeddedFiles;
    private PdfPageLabelCollection? _pageLabels;
    private PdfInteractiveForm? _form;

    /// <summary>Initializes a new instance of the <see cref="PdfDocument"/> class: an empty PDF 1.7 document without pages.</summary>
    public PdfDocument()
    {
        Objects = new PdfIndirectObjectCollection();
        var pageTree = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Pages,
            [PdfNames.Kids] = new PdfArray(),
            [PdfNames.Count] = PdfInteger.Get(0),
        };
        var catalog = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Catalog,
        };
        var catalogReference = Objects.Add(catalog);
        catalog[PdfNames.Pages] = Objects.Add(pageTree);
        Trailer = new PdfDictionary { [PdfNames.Root] = catalogReference };
        Version = PdfVersion.Pdf17;
    }

    private PdfDocument(PdfFileReader reader)
    {
        Reader = reader;
        Objects = reader.Objects;
        Trailer = reader.Trailer;
        OriginalTrailerFingerprint = PdfObjectFingerprint.Compute(Trailer);
        var version = reader.HeaderVersion;
        if (Catalog.GetName(PdfNames.Version) is { } catalogVersion && PdfVersion.TryParse(catalogVersion.Value, out var parsed) && parsed > version)
        {
            version = parsed;
        }

        Version = version;
        if (reader.Security is { } security)
        {
            Encryption = new PdfEncryption(security);
        }
    }

    private static PdfDocument Create(PdfFileReader reader, PdfReadOptions options)
    {
        var document = new PdfDocument(reader);
        if (options.LoadAllObjects)
        {
            document.ValidateStructure();
        }

        return document;
    }

    /// <summary>Gets the indirect objects of the document.</summary>
    public PdfIndirectObjectCollection Objects { get; }

    /// <summary>Gets the fingerprint of the trailer of the file the document was read from: an incremental save of a document whose objects and trailer did not change writes the file as it is.</summary>
    internal PdfObjectFingerprint? OriginalTrailerFingerprint { get; }

    /// <summary>Gets the trailer dictionary (ISO 32000-2, 7.5.5): <c>/Root</c>, <c>/Info</c> and <c>/ID</c>. The writer computes the other entries.</summary>
    public PdfDictionary Trailer { get; }

    /// <summary>Gets the document catalog (ISO 32000-2, 7.7.2).</summary>
    public PdfDictionary Catalog => Trailer.Get<PdfDictionary>(PdfNames.Root) ?? throw new InvalidOperationException("The document has no catalog: the /Root entry of the trailer is missing");

    /// <summary>Gets a value indicating whether the file the document was read from is encrypted (ISO 32000-2, 7.6).</summary>
    public bool IsEncrypted => Reader?.Security is not null;

    /// <summary>
    /// Gets the operations the password the document was opened with allows: every operation for the owner password or
    /// a file that is not encrypted, the permissions of the file for the user password, and those of the recipient for a
    /// document encrypted for certificates. The library does not enforce them.
    /// </summary>
    public PdfPermissions Permissions => Reader?.Security is { IsOwner: false } security ? security.Permissions : PdfPermissions.All;

    /// <summary>
    /// Gets or sets the encryption the document is saved with, or <see langword="null"/> to save it without encryption.
    /// A document read from an encrypted file has the encryption of the file, which a full save keeps unless it is
    /// replaced or removed; an incremental save cannot change it. The encryption of a document read from a file can be set
    /// on another document, which then opens with the same passwords.
    /// </summary>
    public PdfEncryption? Encryption { get; set; }

    /// <summary>
    /// Gets or sets the PDF/A conformance level the document is saved with. The save checks what it can (no encryption,
    /// embedded fonts, a structure tree for the level A, the actions, the annotation appearances, the device color
    /// spaces) and writes the output intent (sRGB, unless the document has one) and the XMP identification; the content
    /// must follow the other rules of the level.
    /// </summary>
    public PdfAConformance PdfAConformance { get; set; }

    /// <summary>
    /// Gets or sets the PDF/UA conformance level the document is saved with. The save checks the structure tree, the
    /// title, the language and the fonts, and writes the XMP identification and the viewer preferences; every content
    /// must be tagged or an artifact, and every figure must have an alternate description.
    /// </summary>
    public PdfUAConformance PdfUAConformance { get; set; }

    /// <summary>Gets or sets the natural language of the document (<c>/Lang</c> of the catalog, ISO 32000-2, 14.9.2): a BCP 47 tag such as <c>en-US</c>.</summary>
    public string? Language
    {
        get => Catalog.GetText(PdfName.Create("Lang"));
        set => Catalog[PdfName.Create("Lang")] = value is null ? null : PdfString.FromText(value);
    }

    /// <summary>Gets the structure tree of the document (ISO 32000-2, 14.7): the logical structure of a tagged document.</summary>
    public PdfStructureTree StructureTree => _structureTree ??= new PdfStructureTree(this);

    /// <summary>Gets or sets the version of the document: the version of the header, or of the <c>/Version</c> entry of the catalog when it is later.</summary>
    public PdfVersion Version { get; set; }

    /// <summary>Gets a value indicating whether the cross-reference information of the file was wrong and was rebuilt by scanning the file. A repaired document cannot be saved incrementally.</summary>
    public bool IsRepaired => Reader?.IsRepaired ?? false;

    /// <summary>
    /// Gets the problems the reader found in the file and repaired: a header after other bytes, wrong offsets, a damaged
    /// cross-reference table, streams whose length is wrong, objects that cannot be found... An empty list for a document
    /// that was not read from a file, or a file without problems.
    /// </summary>
    /// <remarks>
    /// The objects are read when they are first used, so the list grows as the document is read: it lists the problems
    /// found so far. Call <see cref="ValidateStructure"/>, or open the document with
    /// <see cref="PdfReadOptions.LoadAllObjects"/>, to read the whole file first.
    /// </remarks>
    public IReadOnlyList<PdfDiagnostic> Diagnostics => Reader?.Diagnostics.Items ?? [];

    /// <summary>
    /// Reads every object of the file, the page tree and the data of every stream, so that <see cref="Diagnostics"/> lists
    /// every problem of the file. A stream that cannot be decoded is reported, not thrown.
    /// </summary>
    /// <returns>The diagnostics of the document.</returns>
    /// <exception cref="PdfResourceLimitException">An object is nested more deeply than <see cref="PdfReadOptions.MaxNestingDepth"/>.</exception>
    public IReadOnlyList<PdfDiagnostic> ValidateStructure()
    {
        if (Reader is not { } reader)
            return [];

        var failedContainers = new HashSet<int>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var entry in Objects.Entries.OrderBy(entry => entry.Reference.ObjectNumber).ToArray())
        {
            if (entry.State is not (IndirectObjectState.Unloaded or IndirectObjectState.Loaded))
                continue;

            // An object of an object stream that exceeds the limits cannot be loaded: it is reported once per container,
            // and the other objects are validated
            if (entry.ContainerNumber > 0 && failedContainers.Contains(entry.ContainerNumber))
                continue;

            PdfObject value;
            try
            {
                value = Objects.Load(entry);
            }
            catch (PdfResourceLimitException ex) when (entry.ContainerNumber > 0 && !CanDecodeContainer(entry.ContainerNumber))
            {
                failedContainers.Add(entry.ContainerNumber);
                reader.Diagnostics.Report(PdfDiagnosticKind.UndecodableObjectStream, "The object stream cannot be decoded: " + ex.Message, objectNumber: entry.ContainerNumber);
                continue;
            }

            // The references the object contains: a reference with another generation is reported when it is resolved
            CheckReferences(value, visited, depth: 0);
            if (value is PdfStream stream)
            {
                try
                {
                    _ = stream.GetDecodedData();
                }
                catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException or PdfResourceLimitException)
                {
                    reader.Diagnostics.Report(PdfDiagnosticKind.UndecodableStream, "The stream cannot be decoded: " + ex.Message, objectNumber: entry.Reference.ObjectNumber);
                }
            }
        }

        _ = Pages.Count;
        return Diagnostics;
    }

    /// <summary>Gets a value indicating whether an object stream decodes within the limits: a member that exceeds a limit itself (its nesting) is not a failure of its container.</summary>
    private bool CanDecodeContainer(int objectNumber)
    {
        if (Objects.GetEntry(objectNumber) is not { } container)
            return false;

        try
        {
            return Objects.Load(container) is PdfStream stream && stream.GetDecodedData() is not null;
        }
        catch (PdfException)
        {
            return false;
        }
    }

    /// <summary>Looks up the entries of the references of an object, so that the references with another generation than their object are reported (7.3.10).</summary>
    private void CheckReferences(PdfObject value, HashSet<PdfObject> visited, int depth)
    {
        if (depth > (Reader?.Options.MaxNestingDepth ?? PdfReadOptions.Default.MaxNestingDepth))
            return;

        switch (value)
        {
            case PdfReference reference:
                _ = Objects.GetEntry(reference);
                break;
            case PdfStream stream when visited.Add(stream):
                CheckReferences(stream.Dictionary, visited, depth + 1);
                break;
            case PdfDictionary dictionary when visited.Add(dictionary):
                foreach (var (_, item) in dictionary)
                {
                    if (item is not null)
                    {
                        CheckReferences(item, visited, depth + 1);
                    }
                }

                break;
            case PdfArray array when visited.Add(array):
                foreach (var item in array)
                {
                    CheckReferences(item, visited, depth + 1);
                }

                break;
        }
    }

    /// <summary>Gets the pages of the document.</summary>
    public PdfPageCollection Pages => _pages ??= new PdfPageCollection(this);

    /// <summary>Gets the pages when they were read, or <see langword="null"/>.</summary>
    internal PdfPageCollection? LoadedPages => _pages;

    /// <summary>Gets the page labels of the document (ISO 32000-2, 12.4.2): the labels viewers show instead of the page numbers, such as <c>i</c>, <c>ii</c> for the front matter.</summary>
    public PdfPageLabelCollection PageLabels => _pageLabels ??= new PdfPageLabelCollection(this);

    /// <summary>Gets the interactive form of the document (ISO 32000-2, 12.7): its fields, to read, fill or flatten them.</summary>
    public PdfInteractiveForm Form => _form ??= new PdfInteractiveForm(this);

    /// <summary>Gets the files embedded in the document (ISO 32000-2, 7.11.4): the <c>/EmbeddedFiles</c> name tree of the catalog.</summary>
    public PdfEmbeddedFileCollection EmbeddedFiles => _embeddedFiles ??= new PdfEmbeddedFileCollection(this);

    /// <summary>Gets the document information dictionary (ISO 32000-2, 14.3.3): title, author, dates.</summary>
    public PdfDocumentInformation Information => _information ??= new PdfDocumentInformation(this);

    /// <summary>Creates a form XObject (ISO 32000-2, 8.10): a content painted with <see cref="PdfContentBuilder.DrawForm"/>, or the group of a soft mask.</summary>
    /// <param name="boundingBox">The bounding box of the form, in its own coordinate space: the content is clipped to it.</param>
    /// <param name="matrix">The matrix from the space of the form to the user space it is painted in; <see langword="null"/> for the identity.</param>
    /// <param name="group">The attributes of the transparency group of the form; <see langword="null"/> when it is not a group.</param>
    /// <returns>The form.</returns>
    public PdfForm CreateForm(PdfRectangle boundingBox, PdfMatrix? matrix = null, PdfTransparencyGroup? group = null) => new(this, boundingBox, matrix, group);

    /// <summary>
    /// Creates a form XObject (ISO 32000-2, 8.10) whose content is the content of a page, to stamp it on other pages, as an
    /// overlay or an underlay (<see cref="PdfContentBuilder.DrawForm"/>). The page can be a page of another document: the
    /// objects it uses are copied, once per source document.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <returns>
    /// The form: its bounding box is the visible region of the page (the crop box clipped to the media box), and its
    /// matrix is <see cref="PdfPage.UserSpaceToDisplay"/>, so that it is painted upright, with its lower-left corner at
    /// the origin and the size <see cref="PdfPage.DisplaySize"/>, whatever the rotation of the page. The annotations of
    /// the page are not part of it.
    /// </returns>
    /// <exception cref="InvalidPdfContentException">A content stream of the page cannot be decoded.</exception>
    public PdfForm CreateFormFromPage(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var importer = page.Document == this ? null : PdfObjectImporter.Get(page.Document, this);
        var resources = new PdfDictionary();
        if (page.GetInherited(PdfNames.Resources) is PdfDictionary pageResources)
        {
            // The categories are copied, so that the content builders of the form and of the page do not change each other
            foreach (var (key, value) in pageResources)
            {
                var copy = importer is null ? value : importer.Copy(value);
                resources[key] = PdfReference.ResolveIfReference(copy) is PdfDictionary category ? category.CloneShallow() : copy;
            }
        }

        var box = page.VisibleBox;
        var stream = new PdfStream();
        stream.SetData(page.GetContentData());
        var matrix = page.UserSpaceToDisplay;
        var dictionary = stream.Dictionary;
        dictionary[PdfNames.Type] = PdfNames.XObject;
        dictionary[PdfNames.Subtype] = PdfNames.Form;
        dictionary[PdfNames.BBox] = box.ToArray();
        if (matrix != PdfMatrix.Identity)
        {
            dictionary[PdfNames.Matrix] = PdfArray.FromNumbers(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
        }

        // The transparency group of the page is the group of the form (8.10.3, 11.6.6)
        if (page.Dictionary[PdfNames.Group] is { } group)
        {
            dictionary[PdfNames.Group] = importer is null ? group : importer.Copy(group);
        }

        dictionary[PdfNames.Resources] = resources;
        importer?.ImportOptionalContent();
        return new PdfForm(this, stream, box, resources);
    }

    /// <summary>Creates a tiling pattern (ISO 32000-2, 8.7.3).</summary>
    /// <param name="cell">The bounding box of the cell, in the pattern space: the content of the cell is clipped to it.</param>
    /// <param name="xStep">The horizontal spacing of the cells.</param>
    /// <param name="yStep">The vertical spacing of the cells.</param>
    /// <param name="isColored"><see langword="true"/> when the cell sets its colors; <see langword="false"/> for a stencil painted with the color given when the pattern is set.</param>
    /// <param name="matrix">The matrix from the pattern space to the default coordinate space of the page; <see langword="null"/> for the identity.</param>
    /// <returns>The pattern.</returns>
    public PdfTilingPattern CreateTilingPattern(PdfRectangle cell, double xStep, double yStep, bool isColored = true, PdfMatrix? matrix = null) => new(this, cell, xStep, yStep, isColored, matrix);

    /// <summary>Gets the top-level items of the document outline, the bookmarks (ISO 32000-2, 12.3.3).</summary>
    public PdfOutlineCollection Outlines => _outlines ??= PdfOutlineCollection.Load(this);

    internal PdfFileReader? Reader { get; }

    /// <summary>Gets the outline when it was read, or <see langword="null"/>.</summary>
    internal PdfOutlineCollection? LoadedOutlines => _outlines;

    /// <summary>Gets the importers of the pages of other documents into this one, by source document (<see cref="PdfPageCollection.Insert(int, PdfPage)"/>).</summary>
    internal System.Runtime.CompilerServices.ConditionalWeakTable<PdfDocument, PdfObjectImporter> Importers { get; } = new();

    internal Dictionary<object, PdfReference> SharedResources { get; } = [];

    /// <summary>Gets the embedded fonts the content of the document uses, whose objects are written when it is saved.</summary>
    internal Dictionary<EmbeddedPdfFont, EmbeddedFontUsage> EmbeddedFonts { get; } = [];

    /// <summary>Gets the Type 3 fonts of the glyphs of the embedded fonts that are drawn with their colors, whose objects are written when the document is saved.</summary>
    internal Dictionary<EmbeddedPdfFont, ColorFontUsage> ColorFonts { get; } = [];

    /// <summary>Gets or sets the font of the invisible text of the document, whose objects are written when it is saved.</summary>
    internal GlyphlessFont? InvisibleTextFont { get; set; }

    // Pages of a document being built can be rendered or read on several threads at once
    private readonly Lock _embeddedFontsLock = new();

    /// <summary>
    /// Writes the objects of the embedded fonts whose glyphs changed since they were written (the subset of the
    /// program, the widths, the <c>ToUnicode</c> CMap). The document writes them when it is saved, and the renderer and the
    /// text extraction before they read the fonts of a page, so a document that is being built is drawn and read as it
    /// will be saved.
    /// </summary>
    internal void WriteEmbeddedFonts()
    {
        if (EmbeddedFonts.Count is 0 && ColorFonts.Count is 0 && InvisibleTextFont is null)
            return;

        lock (_embeddedFontsLock)
        {
            foreach (var font in EmbeddedFonts.Values)
            {
                font.Write(this);
            }

            foreach (var font in ColorFonts.Values)
            {
                font.Write(this);
            }

            InvisibleTextFont?.Write(this);
        }
    }

    /// <summary>Gets the decoders of the fonts the text extraction read, shared by the pages of the document.</summary>
    internal Text.TextDecoderCache TextDecoders => field ??= new(Objects);

    /// <summary>Gets or sets a value indicating whether content was redacted: the document can only be saved as a whole.</summary>
    internal bool HasRedactions { get; set; }

    /// <summary>Reads a document.</summary>
    /// <param name="data">The content of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <returns>The document. It keeps <paramref name="data"/>: the array must not change while the document is used.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    public static PdfDocument Open(byte[] data, PdfReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Open(data.AsMemory(), options);
    }

    /// <summary>Reads a document.</summary>
    /// <param name="data">The content of the file. It must not change while the document is used.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <returns>The document.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    public static PdfDocument Open(ReadOnlyMemory<byte> data, PdfReadOptions? options = null)
    {
        options ??= PdfReadOptions.Default;
        var reader = PdfFileReader.Open(data, options);
        return Create(reader, options);
    }

    /// <summary>Reads a document from a stream. The stream is read to its end and is not closed.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <returns>The document.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    public static PdfDocument Open(Stream stream, PdfReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Open(PdfStreamReader.ReadToEnd(stream), options);
    }

    /// <summary>
    /// Reads a document from a seekable stream without copying it to memory: the objects are read from the stream when
    /// they are first used, so that the memory does not grow with the size of the file, and a file can be larger than 2 GB.
    /// </summary>
    /// <param name="stream">
    /// The stream, positioned at the start of the file. It belongs to the caller: the document does not close it. It must
    /// stay open and unchanged while the document is used, and it must not be used by anything else meanwhile: the document
    /// moves its position.
    /// </param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The stream cannot seek or cannot be read.</exception>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    /// <remarks>The errors of the stream (<see cref="IOException"/>, <see cref="ObjectDisposedException"/>) are not caught: they can occur whenever an object is first used.</remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs" ref:region="Pdf_OpenSeekable" ref:dedent="true">
    /// // The objects are read from the stream when they are first used: it stays open while the document is used
    /// using var stream = File.OpenRead(path);
    /// var document = PdfDocument.OpenSeekable(stream);
    /// var text = document.Pages[0].ExtractText();
    /// </code>
    /// </example>
    public static PdfDocument OpenSeekable(Stream stream, PdfReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanRead)
            throw new ArgumentException("The stream must be readable and seekable", nameof(stream));

        options ??= PdfReadOptions.Default;
        var reader = PdfFileReader.Open(new StreamPdfInput(stream), options);
        return Create(reader, options);
    }

    /// <summary>Reads a document from a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <returns>The document.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    public static PdfDocument Open(string path, PdfReadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Open(File.ReadAllBytes(path), options);
    }

    /// <summary>Reads a document from a stream. The stream is read to its end and is not closed.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The document.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    public static async Task<PdfDocument> OpenAsync(Stream stream, PdfReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Open(await PdfStreamReader.ReadToEndAsync(stream, cancellationToken).ConfigureAwait(false), options);
    }

    /// <summary>Reads a document from a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfReadOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The document.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document, or it cannot be recovered.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">The document uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The document exceeds a limit of the options.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and <see cref="PdfReadOptions.Password"/> is neither its user nor its owner password, or <see cref="PdfReadOptions.Certificate"/> is not a recipient.</exception>
    public static async Task<PdfDocument> OpenAsync(string path, PdfReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Open(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false), options);
    }

    /// <summary>Writes the whole document: the objects reachable from the catalog, renumbered in the order they are reached.</summary>
    /// <param name="stream">The stream to write to. It is not closed.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <remarks>The file is written to the stream as it is serialized, through a buffer of bounded size: when the save fails, the stream may contain the beginning of the file.</remarks>
    /// <exception cref="Meziantou.Framework.Fonts.InvalidFontException">The glyphs of an embedded font that the document shows cannot be written: the font file is malformed, which <see cref="PdfFont.Load(ReadOnlySpan{byte}, int)"/> did not find. The next saves fail too.</exception>
    /// <exception cref="PdfResourceLimitException">An object of the file the document was read from that was not used yet exceeds a limit of <see cref="PdfReadOptions"/>: the save reads it.</exception>
    public void Save(Stream stream, PdfSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options = PrepareSave(options, incremental: false);
        WriteSave(new PdfByteWriter(new StreamOutputSink(stream)), options, incremental: false, CancellationToken.None);
    }

    /// <summary>Writes the whole document to a file.</summary>
    /// <param name="path">The path of the file. An existing file is replaced.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <remarks>
    /// The file is written as the document is serialized. When the save fails, a file that did not exist is deleted, and an
    /// existing file is kept: its content is unchanged when the file cannot be opened for writing, and incomplete otherwise.
    /// To replace a file only when the save succeeds, save to another file, then move it.
    /// </remarks>
    /// <exception cref="Meziantou.Framework.Fonts.InvalidFontException">The glyphs of an embedded font that the document shows cannot be written: the font file is malformed, which <see cref="PdfFont.Load(ReadOnlySpan{byte}, int)"/> did not find. The next saves fail too.</exception>
    /// <exception cref="PdfResourceLimitException">An object of the file the document was read from that was not used yet exceeds a limit of <see cref="PdfReadOptions"/>: the save reads it.</exception>
    public void Save(string path, PdfSaveOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options = PrepareSave(options, incremental: false);
        var exists = File.Exists(path);
        using var stream = File.Create(path);
        try
        {
            WriteSave(new PdfByteWriter(new StreamOutputSink(stream)), options, incremental: false, CancellationToken.None);
        }
        catch when (!exists)
        {
            stream.Dispose();
            File.Delete(path);
            throw;
        }
    }

    /// <summary>Writes the whole document to a stream.</summary>
    /// <param name="stream">The stream to write to. It is not closed.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the document is written.</returns>
    /// <remarks>
    /// The document is serialized synchronously, on the calling thread, into blocks of memory, and the blocks are then
    /// written to the stream asynchronously. Cancellation is observed while the objects are serialized, between the
    /// objects, and while the blocks are written: the stream is untouched when the save is canceled before the first
    /// block is written, and may contain the beginning of the file otherwise. The data of the streams of a document read
    /// with <see cref="OpenSeekable"/> that was not loaded is read from the stream of the document when it is written.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The save was canceled.</exception>
    /// <exception cref="Meziantou.Framework.Fonts.InvalidFontException">The glyphs of an embedded font that the document shows cannot be written: the font file is malformed, which <see cref="PdfFont.Load(ReadOnlySpan{byte}, int)"/> did not find. The next saves fail too.</exception>
    /// <exception cref="PdfResourceLimitException">An object of the file the document was read from that was not used yet exceeds a limit of <see cref="PdfReadOptions"/>: the save reads it.</exception>
    public async Task SaveAsync(Stream stream, PdfSaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var output = SaveToSegments(options, incremental: false, cancellationToken);
        await output.WriteToAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the whole document to an array.</summary>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <returns>The content of the file.</returns>
    /// <exception cref="Meziantou.Framework.Fonts.InvalidFontException">The glyphs of an embedded font that the document shows cannot be written: the font file is malformed, which <see cref="PdfFont.Load(ReadOnlySpan{byte}, int)"/> did not find. The next saves fail too.</exception>
    /// <exception cref="PdfResourceLimitException">An object of the file the document was read from that was not used yet exceeds a limit of <see cref="PdfReadOptions"/>: the save reads it.</exception>
    public byte[] ToByteArray(PdfSaveOptions? options = null) => SaveToSegments(options, incremental: false, CancellationToken.None).ToArray();

    /// <summary>
    /// Writes the original file followed by an incremental update (ISO 32000-2, 7.5.6): the objects that were added or
    /// changed, the free entries of the removed objects, a cross-reference section of the kind of the original file, and
    /// a trailer that points to the original one. The bytes of the original file are kept, so its signatures stay valid.
    /// When nothing changed, the original file is written as it is.
    /// </summary>
    /// <param name="stream">The stream to write to. It is not closed.</param>
    /// <param name="options">
    /// The options, or <see langword="null"/> for <see cref="PdfSaveOptions.Default"/>. With
    /// <see cref="PdfSaveOptions.UseObjectStreams"/>, the objects of the update are written in object streams when the
    /// original file has cross-reference streams.
    /// </param>
    /// <remarks>The original file is copied to the stream without being buffered again, and the update is written through a buffer of bounded size: when the save fails, the stream may contain the beginning of the file.</remarks>
    /// <exception cref="InvalidOperationException">The document was not read from a file, its cross-reference information was rebuilt (<see cref="IsRepaired"/>), or a page was redacted (<see cref="PdfPage.Redact"/>).</exception>
    public void SaveIncremental(Stream stream, PdfSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options = PrepareSave(options, incremental: true);
        WriteSave(new PdfByteWriter(new StreamOutputSink(stream)), options, incremental: true, CancellationToken.None);
    }

    /// <summary>Writes the original file followed by an incremental update (ISO 32000-2, 7.5.6).</summary>
    /// <param name="stream">The stream to write to. It is not closed.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the document is written.</returns>
    /// <remarks>
    /// The update is serialized synchronously, on the calling thread, and the original file and the update are then
    /// written to the stream asynchronously; the original file is not copied in memory. Cancellation is observed as for
    /// <see cref="SaveAsync(Stream, PdfSaveOptions?, CancellationToken)"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The document was not read from a file, its cross-reference information was rebuilt (<see cref="IsRepaired"/>), or a page was redacted (<see cref="PdfPage.Redact"/>).</exception>
    /// <exception cref="OperationCanceledException">The save was canceled.</exception>
    public async Task SaveIncrementalAsync(Stream stream, PdfSaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var output = SaveToSegments(options, incremental: true, cancellationToken);
        await output.WriteToAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    internal SegmentedOutputSink SaveToSegments(PdfSaveOptions? options, bool incremental, CancellationToken cancellationToken)
    {
        options = PrepareSave(options, incremental, cancellationToken);
        var sink = new SegmentedOutputSink();
        WriteSave(new PdfByteWriter(sink), options, incremental, cancellationToken);
        return sink;
    }

    /// <summary>
    /// Returns the length expected for the content of a page that is being written: the one of the page written before, as
    /// the pages of a document are often alike. It is limited, so that the buffer of a short page is never a large object.
    /// </summary>
    internal int GetExpectedContentLength(PdfStream stream)
    {
        const int MaxLength = 80_000;
        var length = _lastPageContent?.AppendedLength ?? 0;
        _lastPageContent = stream;
        return Math.Min(length + (length / 8), MaxLength);
    }

    /// <summary>Writes into the objects what the save needs, before the file is written.</summary>
    private PdfSaveOptions PrepareSave(PdfSaveOptions? options, bool incremental, CancellationToken cancellationToken = default)
    {
        options ??= PdfSaveOptions.Default;
        if (incremental && Reader is null)
            throw new InvalidOperationException("Only a document read from a file can be saved incrementally");

        if (incremental && HasRedactions)
            throw new InvalidOperationException("A redacted document cannot be saved incrementally: the original bytes, which an incremental update keeps, contain what was redacted");

        cancellationToken.ThrowIfCancellationRequested();
        PrepareForSave();
        cancellationToken.ThrowIfCancellationRequested();
        _structureTree?.Write();
        Conformance.ConformanceWriter.Apply(this, options, incremental);
        return options;
    }

    private void WriteSave(PdfByteWriter output, PdfSaveOptions options, bool incremental, CancellationToken cancellationToken)
    {
        if (incremental)
        {
            PdfFileWriter.WriteIncremental(this, options, output, cancellationToken);
        }
        else
        {
            PdfFileWriter.WriteFull(this, options, output, cancellationToken);
        }
    }

    /// <summary>Writes what the high-level members keep apart from the objects: the outline and the subsets of the embedded fonts.</summary>
    private void PrepareForSave()
    {
        _outlines?.WriteTo(this);
        WriteEmbeddedFonts();

        if (Reader is not null && Version > Reader.HeaderVersion)
        {
            var current = Catalog.GetName(PdfNames.Version);
            if (current is null || !PdfVersion.TryParse(current.Value, out var catalogVersion) || catalogVersion < Version)
            {
                Catalog[PdfNames.Version] = PdfName.Create(Version.ToString());
            }
        }
    }
}
