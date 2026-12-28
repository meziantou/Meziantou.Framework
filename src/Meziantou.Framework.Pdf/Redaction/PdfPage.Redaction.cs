using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Redaction;

namespace Meziantou.Framework.Pdf;

public sealed partial class PdfPage
{
    private static readonly PdfName PieceInfo = PdfName.Create("PieceInfo");

    // What can show the page before its redaction: its thumbnail, the private data of the producer (for some drawing
    // applications, an editable copy of the artwork), its metadata and the files it was made from
    private static readonly PdfName[] DescriptionKeys = [PdfName.Create("Thumb"), PieceInfo, PdfNames.Metadata, PdfName.Create("AF")];

    /// <summary>
    /// Removes what the page shows in areas: the content is rewritten without the glyphs whose box or outline touches an area
    /// (the invisible text included), the subpaths inside an area (the paths that cross one are clipped), and the pixels of
    /// the images under an area, in the content of the page and of the forms it paints; the annotations that touch an
    /// area are removed, with the values of their form fields. The areas are then painted with
    /// <see cref="PdfRedactionOptions.FillColor"/>.
    /// </summary>
    /// <param name="areas">The areas, in the default user space of the page (points, from the lower-left corner of the media box). The empty areas are ignored.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="PdfRedactionOptions.Default"/>.</param>
    /// <returns>What was removed.</returns>
    /// <remarks>
    /// <para>
    /// The thumbnail of the page, its metadata, its associated files and the private data of the application that made it
    /// (<c>/Thumb</c>, <c>/Metadata</c>, <c>/AF</c>, <c>/PieceInfo</c>) can show what is removed: the page loses them, as do the
    /// redacted copies of the forms, and the catalog loses its <c>/PieceInfo</c>. The forms and the images that a content that
    /// changes does not paint are removed from its resources, and so are the strings that none of its operators uses. The elements of the structure tree whose content is an image or a
    /// form that no page paints anymore get the redacted copy.
    /// </para>
    /// <para>
    /// A font that is not a standard one and gives no widths does not tell where its glyphs are: its text, and what follows it
    /// on the line, are removed when an area touches the line after the start of the text.
    /// </para>
    /// <para>
    /// The removed content is no longer referenced by the page, so a full save (<see cref="PdfDocument.Save(Stream, PdfSaveOptions?)"/>)
    /// does not write it. The document cannot be saved incrementally anymore: the original bytes an incremental update
    /// keeps contain what was removed.
    /// </para>
    /// <para>
    /// The glyphs kept stay in place: the displacement of a removed glyph is replaced by a number of a <c>TJ</c> array when
    /// a glyph kept follows it, so the position of the text kept after an area shows the width of what was removed.
    /// A form XObject that loses content or an image the areas touch is replaced on this page by a redacted copy, so that the
    /// other pages that paint it are unchanged. The text and the pixels a form clips out of its bounding box are removed
    /// too, as they can be extracted; the paths of a form whose bounding box touches no area are not changed. A redacted image is stored again in sRGB (as JPEG when it was JPEG), with the erased pixels
    /// transparent. The marked-content sequences that lose content lose their replacement texts, alternate descriptions,
    /// expansions and private properties. The content of patterns, soft masks, Type 3 glyphs and the appearances of the annotations that
    /// are kept is not changed.
    /// </para>
    /// <para>
    /// A form, an image or a content stream that something else uses (another placement on the page, another page, an
    /// annotation) keeps all its content, and a full save writes it: what was removed from this page can then still be
    /// extracted from the file. <see cref="PdfRedactionResult.FindRetainedResources"/> lists these resources once all the
    /// pages are redacted. To remove the content from the whole document, redact every place that shows it.
    /// </para>
    /// <para>
    /// A form field whose widgets are all removed is removed with its values. When a widget is removed, the XFA form
    /// (<see cref="PdfInteractiveForm.Xfa"/>) is removed as a whole, as its data holds the values of the fields too. A
    /// field that has another widget is kept with its value.
    /// </para>
    /// <para>The page is not changed when the method throws.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="areas"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidPdfContentException">A content stream, or an image the areas touch, cannot be decoded.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">An image the areas touch uses a feature the library does not support.</exception>
    /// <exception cref="PdfResourceLimitException">The content runs more operators and glyphs than the limit, its forms are nested too deep, or an image the areas touch is larger than the limits of the image configuration, or has more than 16,777,216 pixels and data for less than a quarter of them.</exception>
    /// <exception cref="InvalidOperationException">No object number is left for the new content: the file uses the highest numbers (see <see cref="PdfIndirectObjectCollection.Add"/>).</exception>
    public PdfRedactionResult Redact(IEnumerable<PdfRectangle> areas, PdfRedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(areas);
        using var batch = new RedactionBatch(Document, hasSeveralPages: false);
        return RedactCore(areas, options ?? PdfRedactionOptions.Default, batch);
    }

    /// <summary>Redacts areas.</summary>
    /// <param name="areas">The areas whose glyphs and annotations are removed, and that are painted.</param>
    /// <param name="options">The options.</param>
    /// <param name="batch">What the redactions of the pages share.</param>
    /// <param name="graphicsAreas">The areas whose paths, shadings and pixels are removed, or <see langword="null"/> for <paramref name="areas"/>.</param>
    internal PdfRedactionResult RedactCore(IEnumerable<PdfRectangle> areas, PdfRedactionOptions options, RedactionBatch batch, IEnumerable<PdfRectangle>? graphicsAreas = null)
    {
        var list = GetValidAreas(areas);
        var result = new PdfRedactionResult(Document);
        if (list.Length == 0)
            return result;

        var graphicsList = graphicsAreas is null ? list : GetValidAreas(graphicsAreas);

        // The fonts a document that is being built embeds are written when it is saved: their widths and outlines are
        // needed now
        Document.WriteEmbeddedFonts();

        // The rectangle the clipping paths cut the areas out of: everything the page can show
        var world = MediaBox;
        foreach (var area in list.Concat(graphicsList))
        {
            world = new PdfRectangle(Math.Min(world.Left, area.Left), Math.Min(world.Bottom, area.Bottom), Math.Max(world.Right, area.Right), Math.Max(world.Top, area.Top));
        }

        world = new PdfRectangle(world.Left - 10, world.Bottom - 10, world.Right + 10, world.Top + 10);

        RedactedContent? content;
        byte[]? balancedData;
        int unclosedSaveCount;
        IReadOnlyDictionary<PdfStream, PdfReference?> replacements;
        using (var redactor = new ContentRedactor(Document, list, graphicsList, world, result, batch.RenderCache) { KeepsUnusedXObjects = HasAppearanceWithoutResources() })
        {
            content = redactor.Redact(GetContentData(), Resources, PdfMatrix.Identity, depth: 0);
            balancedData = redactor.BalancedData;
            unclosedSaveCount = redactor.UnclosedSaveCount;
            replacements = redactor.Replacements;
        }

        var annotations = options.RemoveAnnotations ? FindAnnotations(list) : [];

        // The resources of the page tree that only this page inherits: found before the page changes, as reading the other
        // pages can fail
        var unusedInheritedResources = content is not null ? batch.FindUnusedInheritedResources(this) : [];
        if (content is not null)
        {
            foreach (var stream in GetContentStreams())
            {
                result.AddSource(stream);
            }
        }

        // The new content: the redacted content, then the areas painted over it. Its object is added before the page
        // changes, so that the page does not change when no object number is left.
        PdfReference? contentReference = null;
        if (content is not null || options.FillColor is not null)
        {
            var data = balancedData ?? GetContentData();
            var overlay = ReadOnlyMemory<byte>.Empty;
            if (options.FillColor is { } color)
            {
                var overlayStream = new PdfStream();
                var builder = new PdfContentBuilder(Document, new PdfDictionary(), overlayStream).SetFillColor(color);
                foreach (var area in list)
                {
                    builder.Rectangle(area);
                }

                builder.Fill().Complete();
                overlay = overlayStream.EncodedData;
            }

            // The states the content does not restore are ended: the areas are painted in the initial one
            var stream = new PdfStream();
            stream.SetData(Concatenate(data, unclosedSaveCount, overlay.Span), compressible: true);
            contentReference = Document.Objects.Add(stream);
        }

        // Nothing failed: the page changes
        if (contentReference is not null)
        {
            if (content is not null)
            {
                content.ApplyTo(GetOrCreateResources());

                // The page has resources of its own now: a full save would still write the redacted images through the nodes
                foreach (var node in unusedInheritedResources)
                {
                    node.Remove(PdfNames.Resources);
                }
            }

            Dictionary[PdfNames.Contents] = contentReference;
            _saveStream = null;
        }

        foreach (var key in DescriptionKeys)
        {
            Dictionary.Remove(key);
        }

        Document.Catalog.Remove(PieceInfo);
        batch.Annotations.Remove(this, annotations);
        foreach (var (source, copy) in replacements)
        {
            batch.StructureContent.AddReplacement(source, copy);
        }

        result.RemovedAnnotationCount = annotations.Count;
        Document.HasRedactions = true;
        return result;
    }

    private static PdfRectangle[] GetValidAreas(IEnumerable<PdfRectangle> areas) => [.. areas.Where(area => area.Width > 0 && area.Height > 0 && double.IsFinite(area.Width) && double.IsFinite(area.Height))];

    /// <summary>Gets a content that restores its graphics states, followed by another one.</summary>
    private static byte[] Concatenate(ReadOnlySpan<byte> content, int unclosedSaveCount, ReadOnlySpan<byte> overlay)
    {
        var start = "q\n"u8;
        var restore = "\nQ"u8;
        var end = "\nQ\n"u8;
        var result = new byte[checked(start.Length + content.Length + (restore.Length * unclosedSaveCount) + end.Length + overlay.Length)];
        var remaining = result.AsSpan();
        Append(start, ref remaining);
        Append(content, ref remaining);
        for (var i = 0; i < unclosedSaveCount; i++)
        {
            Append(restore, ref remaining);
        }

        Append(end, ref remaining);
        Append(overlay, ref remaining);
        return result;

        static void Append(ReadOnlySpan<byte> value, ref Span<byte> destination)
        {
            value.CopyTo(destination);
            destination = destination[value.Length..];
        }
    }

    /// <summary>Indicates whether an annotation has an appearance without resources, which can use those of the page.</summary>
    private bool HasAppearanceWithoutResources()
    {
        if (Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
            return false;

        for (var i = 0; i < annotations.Count; i++)
        {
            if ((annotations.GetResolved(i) as PdfDictionary)?.Get<PdfDictionary>(AnnotationNames.AP) is not { } appearances)
                continue;

            foreach (var key in appearances.Keys)
            {
                switch (appearances.GetResolved(key))
                {
                    case PdfStream stream when UsesOtherResources(stream):
                    case PdfDictionary states when states.Keys.Any(state => states.GetResolved(state) is PdfStream stream && UsesOtherResources(stream)):
                        return true;
                }
            }
        }

        return false;

        static bool UsesOtherResources(PdfStream stream) => stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources) is null;
    }

    /// <summary>Finds the annotations whose rectangle touches an area, and the pop-up annotations of those.</summary>
    private List<(PdfObject Item, PdfDictionary Dictionary)> FindAnnotations(PdfRectangle[] areas)
    {
        var result = new List<(PdfObject Item, PdfDictionary Dictionary)>();
        if (Dictionary.Get<PdfArray>(PdfNames.Annots) is not { } annotations)
            return result;

        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < annotations.Count; i++)
        {
            if (annotations.GetResolved(i) is PdfDictionary annotation && PdfRectangle.TryRead(annotation.Get<PdfArray>(PdfNames.Rect), out var rectangle) && areas.Any(area => ContentRedactor.Intersects(rectangle, area)))
            {
                result.Add((annotations[i], annotation));
                removed.Add(annotation);
            }
        }

        // The pop-up annotation of a removed annotation shows its text
        for (var i = 0; i < annotations.Count; i++)
        {
            if (annotations.GetResolved(i) is PdfDictionary annotation && !removed.Contains(annotation) && annotation.GetResolved(PdfNames.Parent) is PdfDictionary parent && removed.Contains(parent))
            {
                result.Add((annotations[i], annotation));
                removed.Add(annotation);
            }
        }

        return result;
    }
}
