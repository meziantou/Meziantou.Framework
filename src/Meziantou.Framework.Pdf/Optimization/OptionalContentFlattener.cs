using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>
/// Makes the optional content of a document permanent (ISO 32000-2, 8.11): the content of the groups hidden in the
/// default configuration (<c>/D</c> of <c>/OCProperties</c>) is removed, and the content of the visible groups is kept
/// without its group. The marked-content sequences of a visible group become <c>/OC BMC</c>, so that the nesting of the
/// sequences does not change.
/// </summary>
#pragma warning disable CA1001 // The cache only counts the work of the evaluation of the groups: it holds nothing to dispose
internal sealed class OptionalContentFlattener
#pragma warning restore CA1001
{
    private static readonly PdfName OCPropertiesName = PdfName.Create("OCProperties");
    private static readonly PdfName OCName = PdfName.Create("OC");
    private static readonly PdfName OCGName = PdfName.Create("OCG");
    private static readonly PdfName OCMDName = PdfName.Create("OCMD");
    private static readonly PdfName APName = PdfName.Create("AP");
    private static readonly PdfName GroupName = PdfName.Create("G");
    private static readonly PdfName CharProcsName = PdfName.Create("CharProcs");

    // The states of the groups, as the pages are displayed: what is flattened is what they show
    private readonly OptionalContent _optionalContent;

    // The work of the evaluation of the groups, limited for each page
    private readonly RenderCache _cache = new(PdfRenderOptions.Default);
    private readonly HashSet<PdfObject> _processed = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<(PdfStream Stream, PdfDictionary? ParentResources)> _pending = new();
    private readonly PdfDocument _document;
    private PdfReference? _emptyForm;

    public OptionalContentFlattener(PdfDocument document)
    {
        _document = document;
        _optionalContent = new OptionalContent(document, _cache);
    }

    /// <summary>Gets a value indicating whether a content could not be flattened: visible text continues hidden text on the same line, or the content cannot be decoded. The optional content properties must then be kept.</summary>
    public bool IsIncomplete { get; private set; }

    public static bool HasOptionalContent(PdfDocument document) => document.Catalog.ContainsKey(OCPropertiesName);

    /// <summary>
    /// Gets a value indicating whether an object that can be reached still belongs to a group: the document is not flat, and
    /// the content of this object that is hidden would show without the optional content properties.
    /// </summary>
    public static bool IsUsed(PdfDocument document)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        foreach (var (key, value) in document.Catalog)
        {
            if (key != OCPropertiesName)
            {
                pending.Push(value);
            }
        }

        while (pending.TryPop(out var item))
        {
            PdfObject value;
            try
            {
                value = PdfReference.ResolveIfReference(item);
            }
            catch (PdfException)
            {
                continue;
            }

            if (value is not (PdfDictionary or PdfArray or PdfStream) || !visited.Add(value))
                continue;

            if (value is PdfArray array)
            {
                foreach (var child in array)
                {
                    pending.Push(child);
                }

                continue;
            }

            var dictionary = value as PdfDictionary ?? ((PdfStream)value).Dictionary;
            foreach (var (key, child) in dictionary)
            {
                // The property lists of the resources name the groups (8.7.2): the contents that use them were flattened,
                // and a name can be OC
                if (key == PdfNames.Properties)
                    continue;

                if (key == OCName && IsGroup(child))
                    return true;

                pending.Push(child);
            }
        }

        return false;

        static bool IsGroup(PdfObject value)
        {
            try
            {
                return PdfReference.ResolveIfReference(value) is PdfDictionary group && (group.IsType(OCGName) || group.IsType(OCMDName));
            }
            catch (PdfException)
            {
                return false;
            }
        }
    }

    public static void RemoveProperties(PdfDocument document) => document.Catalog.Remove(OCPropertiesName);

    /// <summary>Flattens a page: its content, its forms, its patterns and its annotations, with their appearances.</summary>
    /// <returns><see langword="true"/> when the page changed.</returns>
    public bool FlattenPage(PdfPage page, AnnotationRemovalBatch removals)
    {
        // Another change can have removed annotations of the page
        removals.CompletePage();
        _cache.BeginPage();
        var changed = false;
        var resources = page.Resources;
        if (TryRewrite(page.GetContentData(), resources, out var content))
        {
            var stream = new PdfStream(new PdfDictionary(), content);
            page.Dictionary[PdfNames.Contents] = _document.Objects.Add(stream);
            changed = true;
        }

        changed |= FlattenResources(resources);
        changed |= FlattenPendingStreams();
        foreach (var annotation in page.Annotations.ToList())
        {
            var group = annotation.Dictionary.GetResolved(OCName);
            if (group is null)
            {
                // The appearances of an annotation can have optional content of their own
                changed |= FlattenAppearances(annotation);
                continue;
            }

            if (IsHidden(group))
            {
                removals.Remove(page, annotation);
            }
            else
            {
                annotation.Dictionary.Remove(OCName);
                changed |= FlattenAppearances(annotation);
            }

            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Flattens the XObjects of resources, and adds the contents they lead to to those to flatten: the forms, the cells of
    /// the tiling patterns (8.7.3.1), the groups of the soft masks (11.6.5.2) and the glyphs of the Type 3 fonts (9.6.4).
    /// </summary>
    private bool FlattenResources(PdfDictionary? resources)
    {
        if (resources is null || !_processed.Add(resources))
            return false;

        var changed = false;
        if (resources.GetResolved(PdfNames.XObject) is PdfDictionary xobjects)
        {
            foreach (var name in xobjects.Keys.ToList())
            {
                if (xobjects.GetResolved(name) is not PdfStream xobject)
                    continue;

                if (xobject.Dictionary.GetResolved(OCName) is { } group)
                {
                    changed = true;
                    if (IsHidden(group))
                    {
                        // An empty form draws nothing: the operators that paint it stay valid. The object is not changed: a
                        // soft mask can use it as its group, which is painted whatever its own optional content.
                        xobjects[name] = GetEmptyForm();
                        continue;
                    }

                    xobject.Dictionary.Remove(OCName);
                }

                if (xobject.Dictionary.GetName(PdfNames.Subtype)?.Value == "Form")
                {
                    AddStream(xobject, resources);
                }
            }
        }

        foreach (var pattern in GetValues(resources.GetResolved(PdfNames.Pattern)))
        {
            AddStream(pattern as PdfStream, resources);
        }

        foreach (var font in GetValues(resources.GetResolved(PdfNames.Font)))
        {
            AddGlyphs(font as PdfDictionary, resources);
        }

        foreach (var value in GetValues(resources.GetResolved(PdfNames.ExtGState)))
        {
            if (value is not PdfDictionary state)
                continue;

            if (state.GetResolved(PdfNames.SMask) is PdfDictionary softMask)
            {
                AddStream(softMask.GetResolved(GroupName) as PdfStream, resources);
            }

            if (state.GetResolved(PdfNames.Font) is PdfArray { Count: > 0 } font)
            {
                AddGlyphs(font.GetResolved(0) as PdfDictionary, resources);
            }
        }

        return changed;
    }

    private void AddGlyphs(PdfDictionary? font, PdfDictionary resources)
    {
        if (font is null || !_processed.Add(font) || font.GetName(PdfNames.Subtype)?.Value != "Type3")
            return;

        var fontResources = font.GetResolved(PdfNames.Resources) as PdfDictionary ?? resources;
        foreach (var glyph in GetValues(font.GetResolved(CharProcsName)))
        {
            AddStream(glyph as PdfStream, fontResources);
        }
    }

    private void AddStream(PdfStream? stream, PdfDictionary? parentResources)
    {
        if (stream is not null && _processed.Add(stream))
        {
            _pending.Push((stream, parentResources));
        }
    }

    private static IEnumerable<PdfObject> GetValues(PdfObject? value)
    {
        if (value is not PdfDictionary dictionary)
            yield break;

        foreach (var key in dictionary.Keys.ToList())
        {
            if (dictionary.GetResolved(key) is { } item)
                yield return item;
        }
    }

    /// <summary>Flattens the contents found in the resources, and those they lead to, however deep.</summary>
    private bool FlattenPendingStreams()
    {
        var changed = false;
        while (_pending.TryPop(out var item))
        {
            var (stream, parentResources) = item;
            var resources = stream.Dictionary.GetResolved(PdfNames.Resources) as PdfDictionary ?? parentResources;
            try
            {
                if (TryRewrite(stream.GetDecodedData(), resources, out var content))
                {
                    stream.SetData(content);
                    changed = true;
                }
            }
            catch (PdfException)
            {
                // The content is kept as it is, with its groups
                IsIncomplete = true;
            }

            changed |= FlattenResources(resources);
        }

        return changed;
    }

    /// <summary>Flattens the appearance streams of an annotation (12.5.5): each appearance, and each state of an appearance.</summary>
    private bool FlattenAppearances(PdfAnnotation annotation)
    {
        if (annotation.Dictionary.GetResolved(APName) is not PdfDictionary appearances)
            return false;

        var changed = false;
        foreach (var key in appearances.Keys.ToList())
        {
            switch (appearances.GetResolved(key))
            {
                case PdfStream stream:
                    changed |= FlattenAppearance(appearances, key, stream);
                    break;

                case PdfDictionary states:
                    foreach (var state in states.Keys.ToList())
                    {
                        if (states.GetResolved(state) is PdfStream stateStream)
                        {
                            changed |= FlattenAppearance(states, state, stateStream);
                        }
                    }

                    break;
            }
        }

        return changed;
    }

    private bool FlattenAppearance(PdfDictionary parent, PdfName key, PdfStream stream)
    {
        var changed = false;
        if (stream.Dictionary.GetResolved(OCName) is { } group)
        {
            if (IsHidden(group))
            {
                parent[key] = GetEmptyForm();
                return true;
            }

            stream.Dictionary.Remove(OCName);
            changed = true;
        }

        AddStream(stream, parentResources: null);
        return changed | FlattenPendingStreams();
    }

    private PdfReference GetEmptyForm() => _emptyForm ??= _document.Objects.Add(new PdfStream(new PdfDictionary
    {
        [PdfNames.Type] = PdfNames.XObject,
        [PdfNames.Subtype] = PdfName.Create("Form"),
        [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 0, 0),
    }));

    /// <summary>
    /// Removes the painting of the hidden marked-content sequences of a content, and turns the visible ones into
    /// <c>/OC BMC</c>. A hidden sequence still changes the graphics and text state (8.11.3.3): its state operators are
    /// kept, and its paths are ended without painting (<c>n</c>, which keeps the clipping). Its text is removed, but not
    /// the moves to the next line of <c>'</c> and <c>"</c>: the text position after it is unknown until a new line
    /// (<c>Td</c>, <c>TD</c>, <c>T*</c>, <c>Tm</c>) or a new text object.
    /// </summary>
    /// <param name="data">The content.</param>
    /// <param name="resources">The resources of the content.</param>
    /// <param name="content">The new content.</param>
    /// <returns><see langword="true"/> when the content has optional content and was rewritten. <see langword="false"/> when it has none, or when visible text continues hidden text on the same line, whose position would change (<see cref="IsIncomplete"/> is then set).</returns>
    private bool TryRewrite(ReadOnlyMemory<byte> data, PdfDictionary? resources, out byte[] content)
    {
        var reader = new ContentStreamReader(data);
        var writer = new PdfByteWriter(Math.Max(256, data.Length));
        var operands = new List<PdfObject>();
        var stack = new Stack<bool>();
        var unknownTextPosition = false;
        var changed = false;
        content = [];
        while (reader.TryRead(operands, out var name))
        {
            var hidden = stack.Count > 0 && stack.Peek();
            switch (name)
            {
                case "BMC":
                    stack.Push(hidden);
                    break;

                case "BDC":
                    if (operands is [PdfName tag, var properties, ..] && tag == OCName)
                    {
                        changed = true;
                        var group = properties is PdfName propertyName && resources?.GetResolved(PdfNames.Properties) is PdfDictionary list ? list.GetResolved(propertyName) : properties;
                        var isHidden = hidden || (group is not null && IsHidden(group));
                        stack.Push(isHidden);
                        if (!isHidden)
                        {
                            ContentStreamWriter.Write(writer, "BMC", [OCName]);
                        }

                        continue;
                    }

                    stack.Push(hidden);
                    break;

                case "EMC":
                    if (stack.Count > 0)
                    {
                        stack.Pop();
                    }

                    break;

                case "BT" or "Td" or "TD" or "T*" or "Tm" or "'" or "\"":
                    unknownTextPosition = false;
                    break;

                case "Tj" or "TJ" when !hidden && unknownTextPosition:
                    IsIncomplete = true;
                    return false;
            }

            if (hidden)
            {
                switch (name)
                {
                    // Painting: nothing is drawn, the state does not change
                    case "BMC" or "BDC" or "EMC" or "MP" or "DP" or "sh" or "Do" or "BI":
                        continue;

                    // The path is ended without painting: a clipping (W, W*) still applies
                    case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*":
                        ContentStreamWriter.Write(writer, "n", []);
                        continue;

                    // The text is removed: the position after it is unknown
                    case "Tj" or "TJ":
                        unknownTextPosition = true;
                        continue;

                    case "'":
                        ContentStreamWriter.Write(writer, "T*", []);
                        unknownTextPosition = true;
                        continue;

                    case "\"" when operands is [var wordSpacing, var characterSpacing, ..]:
                        ContentStreamWriter.Write(writer, "Tw", [wordSpacing]);
                        ContentStreamWriter.Write(writer, "Tc", [characterSpacing]);
                        ContentStreamWriter.Write(writer, "T*", []);
                        unknownTextPosition = true;
                        continue;
                }
            }

            if (name == "BI" && operands is [PdfDictionary image, PdfString imageData, ..])
            {
                ContentStreamWriter.Write(writer, name, [image], imageData.Bytes.Span);
            }
            else
            {
                ContentStreamWriter.Write(writer, name, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(operands));
            }
        }

        if (changed)
        {
            content = writer.ToArray();
        }

        return changed;
    }

    /// <summary>Evaluates an optional content group or membership dictionary (8.11.2).</summary>
    private bool IsHidden(PdfObject group) => group is PdfDictionary dictionary && !_optionalContent.IsVisibleGroup(dictionary);
}
