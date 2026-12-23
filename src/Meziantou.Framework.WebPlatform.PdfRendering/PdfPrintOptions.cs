using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>The options of the PDF documents printed by <see cref="PdfPrintExtensions"/>.</summary>
public sealed record PdfPrintOptions
{
    /// <summary>Gets the default options.</summary>
    public static PdfPrintOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether the document is a tagged PDF (ISO 32000-2, 14.8): a structure tree made from the
    /// elements of the document (headings, paragraphs, lists, tables, figures, links), so that assistive technologies can
    /// read it, and the decorations (backgrounds, borders, page-margin boxes) marked as artifacts. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>The document is always tagged when <see cref="PdfUAConformance"/> is set, or when <see cref="PdfAConformance"/> is a level A conformance.</remarks>
    public bool Tagged { get; init; } = true;

    /// <summary>Gets a value indicating whether the links of the document (<c>a</c> elements with an <c>href</c>) are link annotations. The default is <see langword="true"/>.</summary>
    public bool IncludeLinks { get; init; } = true;

    /// <summary>Gets a value indicating whether the headings of the document (<c>h1</c> to <c>h6</c>) are the outline (bookmarks) of the document. The default is <see langword="true"/>.</summary>
    public bool IncludeOutlines { get; init; } = true;

    /// <summary>
    /// Gets a method called with the place in the PDF document of each element a link can go to: the elements with an
    /// <c>id</c>, and the <c>a</c> elements with a <c>name</c>. The first argument is the fragment of the URLs of the links,
    /// without its <c>#</c> and not percent-encoded. The default is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Use it to merge several printed documents that link to each other into one PDF document. It is called when the pages
    /// are written, once for each name, in the order of the document. An element that paints nothing, such as an empty anchor,
    /// has the place of the content after it.
    /// </remarks>
    public Action<string, PdfDestination>? AnchorCallback { get; init; }

    /// <summary>Gets the PDF/UA conformance of the document. The document needs a title (<see cref="Title"/> or the <c>title</c> element) and a language (the <c>lang</c> attribute of the root element).</summary>
    public PdfUAConformance PdfUAConformance { get; init; }

    /// <summary>Gets the PDF/A conformance of the document.</summary>
    public PdfAConformance PdfAConformance { get; init; }

    /// <summary>Gets the title of the document, or <see langword="null"/> for the title of the HTML document (its <c>title</c> element).</summary>
    public string? Title { get; init; }

    /// <summary>
    /// Gets a value indicating whether the fonts whose embedding permissions (<c>fsType</c> in the <c>OS/2</c> table) do
    /// not allow embedding their outlines are embedded anyway. The default is <see langword="false"/>: their text is drawn
    /// as paths, over an invisible text that can be selected, searched and extracted.
    /// </summary>
    /// <remarks>The permissions are those the fonts declare. The caller is responsible for having the right to embed the fonts.</remarks>
    public bool IgnoreFontEmbeddingRestrictions { get; init; }

    /// <summary>
    /// Gets the number of image pixels per CSS pixel of the parts of the pages that PDF cannot draw as vector graphics
    /// (blurred shadows, filters, some compositing operators, 3D transforms), which are drawn as images. The default is 2
    /// (192 pixels per inch).
    /// </summary>
    public double RasterizationScale { get; init; } = 2;
}
