using Meziantou.Framework.Imaging.Metadata;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Conformance;

/// <summary>
/// The conversion of an existing document to PDF/A (ISO 19005-1, -2, -3 and -4): it removes what PDF/A does not allow
/// and completes what it needs, without moving anything on the pages, then checks the document as the save does.
/// </summary>
internal static partial class ConformanceWriter
{
    private static readonly PdfName AlternatePresentationsName = PdfName.Create("AlternatePresentations");
    private static readonly PdfName PresStepsName = PdfName.Create("PresSteps");
    private static readonly PdfName RequirementsName = PdfName.Create("Requirements");
    private static readonly PdfName XfaName = PdfName.Create("XFA");
    private static readonly PdfName NeedsRenderingName = PdfName.Create("NeedsRendering");
    private static readonly PdfName PSName = PdfName.Create("PS");
    private static readonly PdfName DefaultName = PdfName.Create("Default");
    private static readonly PdfName ConfigsName = PdfName.Create("Configs");
    private static readonly PdfName ASName = PdfName.Create("AS");
    private static readonly PdfName UnspecifiedName = PdfName.Create("Unspecified");
    private static readonly PdfName OctetStreamName = PdfName.Create("application/octet-stream");
    private static readonly PdfName ICCBasedName = PdfName.Create("ICCBased");

    // The entries that associate files with an object (ISO 32000-2, 14.13), MCAF being the one of a marked-content sequence
    private static readonly PdfName[] AssociatedFilesNames = [PdfEmbeddedFile.AFName, PdfName.Create("MCAF")];

    public static PdfAConversionResult ConvertToPdfA(PdfDocument document, PdfAConformance conformance, PdfAConversionOptions options)
    {
        var part = PdfALevel.GetPart(conformance);
        var changes = new List<string>();
        var violations = new List<string>();
        void Change(string text)
        {
            if (!changes.Contains(text, StringComparer.Ordinal))
            {
                changes.Add(text);
            }
        }

        // The fonts of the content a document that is being built shows are only written when it is saved: the checks and
        // the fixes read their objects
        document.WriteEmbeddedFonts();
        if (document.Encryption is not null)
        {
            document.Encryption = null;
            Change("Removed the encryption");
        }

        SetVersion(document, part, Change);
        RemoveForbiddenActions(document, conformance, Change);
        RemoveDynamicForms(document, Change);
        RemovePresentations(document, part, Change);
        GenerateFieldAppearances(document, Change);
        FixAnnotations(document, conformance, Change, violations);
        FixEmbeddedFiles(document, conformance, Change);
        ReencodeForbiddenStreams(document, Change, violations);
        FixInlineImages(document, Change, violations);
        FixResources(document, Change);
        if (part == 1)
        {
            RemoveOptionalContent(document, Change, violations);
        }
        else
        {
            FixOptionalContent(document, Change);
        }

        EmbedSubstituteFonts(document, Change);
        if (part == 1)
        {
            FixPdfA1(document, Change, violations);
        }

        // The appearances the conversion generated can show other glyphs, or be the first ones to use a font
        document.WriteEmbeddedFonts();

        // The content does not change after this point: the checks use what is read here
        var contentUsage = ContentUsage.Read(document);
        FixColorSpaces(document, part, options, contentUsage, Change, violations);
        FixInformation(document, Change);
        if (!options.KeepXmpMetadata && document.Catalog.ContainsKey(PdfNames.Metadata))
        {
            document.Catalog.Remove(PdfNames.Metadata);
            Change("Removed the XMP metadata: the save writes it again from the document information");
        }

        // The level a includes the level u: the text of every glyph (ISO 19005-1, 6.3.8; ISO 19005-2, 6.2.11.7.2)
        if (conformance is PdfAConformance.PdfA2U or PdfAConformance.PdfA3U or PdfAConformance.PdfA1A or PdfAConformance.PdfA2A or PdfAConformance.PdfA3A)
        {
            var pageNumber = 0;
            foreach (var page in document.Pages)
            {
                pageNumber++;
                if (TextExtractor.CountGlyphsWithoutText(page) > 0)
                {
                    violations.Add($"Page {pageNumber} shows glyphs whose fonts give no Unicode text: the levels u and a need the text of every glyph (use the level b)");
                }
            }
        }

        // The checks of the save: what the fixes did not solve
        var previous = document.PdfAConformance;
        document.PdfAConformance = conformance;
        foreach (var error in Validate(document, contentUsage))
        {
            if (!violations.Contains(error, StringComparer.Ordinal))
            {
                violations.Add(error);
            }
        }

        if (violations.Count > 0)
        {
            document.PdfAConformance = previous;
        }

        return new PdfAConversionResult(changes, violations);
    }

    /// <summary>
    /// Sets the version of the document to the version of PDF the part is based on (ISO 19005-1, 6.1.2: PDF 1.4;
    /// ISO 19005-2, 6.1.2: PDF 1.7 at most; ISO 19005-4, 6.1.2 and 6.1.12: PDF 2.0), and removes the version of the
    /// catalog when it is another one.
    /// </summary>
    private static void SetVersion(PdfDocument document, int part, Action<string> change)
    {
        var (version, text) = part switch
        {
            1 => (PdfVersion.Pdf14, "1.4"),
            4 => (PdfVersion.Pdf20, "2.0"),
            _ => (document.Version > PdfVersion.Pdf17 ? PdfVersion.Pdf17 : document.Version, "1.7"),
        };
        var changed = document.Version != version;
        if (changed)
        {
            document.Version = version;
            change($"Set the version of the document to PDF {text}");
        }

        // PDF/A-2 and PDF/A-3 keep a version of the catalog of PDF 1.7 at most: the version of the document is the later one.
        // PDF/A-4 keeps only a version 2.0: a later one (2.7) would be the version of the document when it is read back
        var removeCatalogVersion = part switch
        {
            1 => true,
            4 => !HasPdf20CatalogVersion(document),
            _ => changed,
        };
        if (removeCatalogVersion && document.Catalog.ContainsKey(PdfNames.Version))
        {
            document.Catalog.Remove(PdfNames.Version);
            change($"Removed the version of the catalog: the document is a PDF {text} document");
        }
    }

    /// <summary>
    /// Removes the actions the level does not allow (ISO 19005-1, 6.6; ISO 19005-2, 6.5 and 6.4.1; ISO 19005-4, 6.6
    /// and 6.4.1): the types of actions the part does not allow (<see cref="GetAllowedActions"/>), the named actions
    /// other than NextPage, PrevPage, FirstPage and LastPage, an action whose next actions have one, the actions of the
    /// widgets, the JavaScript of the document (but in PDF/A-4, which allows the JavaScript actions), and the additional
    /// actions: every one before PDF/A-4; in PDF/A-4, those of the catalog and the pages, and the triggers of the
    /// annotations other than the cursor and the focus.
    /// </summary>
    private static void RemoveForbiddenActions(PdfDocument document, PdfAConformance conformance, Action<string> change)
    {
        var part = PdfALevel.GetPart(conformance);
        var allowedActions = GetAllowedActions(conformance);
        // The result of each action and array of actions, evaluated once: several actions can have the same next actions.
        // A null result is one being evaluated: the actions that lead to it make a loop
        var results = new Dictionary<PdfObject, (bool IsAllowed, string? Type)?>(ReferenceEqualityComparer.Instance);
        bool IsAllowed(PdfObject? value, out string? type)
        {
            var pending = new Stack<(PdfObject Node, int Index)>();
            var root = Resolve(value);
            var (isAllowed, forbiddenType) = Evaluate(root) ?? (false, null);
            while (pending.TryPop(out var item))
            {
                // The result is the one of the next action evaluated last
                var next = isAllowed ? GetNext(item.Node, item.Index) : null;
                if (next is null)
                {
                    results[item.Node] = (isAllowed, forbiddenType);
                    continue;
                }

                pending.Push((item.Node, item.Index + 1));
                (isAllowed, forbiddenType) = Evaluate(Resolve(next)) ?? (false, null);
            }

            type = forbiddenType;
            return isAllowed;

            // Gets the result of a value that needs no next action, or the one of an earlier evaluation. The others are
            // allowed until one of their next actions is not
            (bool IsAllowed, string? Type)? Evaluate(PdfObject? node)
            {
                if (node is not (PdfDictionary or PdfArray))
                    return (true, null);

                if (results.TryGetValue(node, out var known))
                    return known;

                if (node is PdfDictionary action)
                {
                    var actionType = action.GetName(PdfNames.S)?.Value;
                    if ((actionType is not null && !allowedActions.Contains(actionType, StringComparer.Ordinal))
                        || (actionType == "Named" && action.GetName(PdfNames.N)?.Value is not ("NextPage" or "PrevPage" or "FirstPage" or "LastPage")))
                    {
                        results.Add(node, (false, actionType));
                        return (false, actionType);
                    }
                }

                results.Add(node, null);
                pending.Push((node, 0));
                return (true, null);
            }

            static PdfObject? GetNext(PdfObject node, int index) => node switch
            {
                PdfDictionary action when index == 0 => action[PdfNames.Next],
                PdfArray actions when index < actions.Count => actions[index],
                _ => null,
            };
        }

        void RemoveAction(PdfDictionary owner, PdfName key)
        {
            if (owner[key] is { } action && !IsAllowed(action, out var type))
            {
                owner.Remove(key);
                change($"Removed the {type ?? "unknown"} actions");
            }
        }

        // PDF/A-4 keeps the additional actions of the fields and the widgets, and the triggers of the cursor and the
        // focus of the other annotations (ISO 19005-4, 6.6.3), when they run actions it allows
        void RemoveAdditionalActions(PdfDictionary owner, bool isFormField)
        {
            if (!owner.ContainsKey(AdditionalActionsName))
                return;

            if (part != 4 || owner.GetResolved(AdditionalActionsName) is not PdfDictionary additionalActions)
            {
                owner.Remove(AdditionalActionsName);
                change("Removed the additional actions (AA)");
                return;
            }

            foreach (var (trigger, action) in additionalActions.ToList())
            {
                if ((!isFormField && !IsAllowedPdfA4Trigger(trigger)) || !IsAllowed(action, out _))
                {
                    additionalActions.Remove(trigger);
                    change("Removed the additional actions PDF/A-4 does not allow (AA)");
                }
            }

            if (additionalActions.Count == 0)
            {
                owner.Remove(AdditionalActionsName);
            }
        }

        var catalog = document.Catalog;
        if (catalog.GetResolved(OpenActionName) is PdfDictionary)
        {
            RemoveAction(catalog, OpenActionName);
        }

        RemoveAdditionalActions(catalog, isFormField: false);
        if (catalog.Get<PdfDictionary>(PdfNames.Names) is { } names && names.Get<PdfDictionary>(JavaScriptName) is { } scripts
            && (part != 4 || EnumerateNameTreeValues(scripts).Any(action => !IsAllowed(action, out _))))
        {
            names.Remove(JavaScriptName);
            change("Removed the JavaScript of the document");
        }

        void RemovePageActions(PdfDictionary page, IEnumerable<PdfDictionary> annotations)
        {
            RemoveAdditionalActions(page, isFormField: false);
            foreach (var annotation in annotations)
            {
                var isWidget = annotation.GetName(PdfNames.Subtype)?.Value == "Widget";
                if (isWidget)
                {
                    if (annotation.Remove(PdfNames.A))
                    {
                        change("Removed the actions of the widget annotations");
                    }
                }
                else
                {
                    RemoveAction(annotation, PdfNames.A);
                }

                RemoveAdditionalActions(annotation, isFormField: isWidget);
            }
        }

        foreach (var page in document.Pages)
        {
            RemovePageActions(page.Dictionary, page.Annotations.Select(annotation => annotation.Dictionary));
        }

        foreach (var template in EnumerateTemplatePages(document))
        {
            RemovePageActions(template, EnumerateAnnotations(template));
        }

        foreach (var (item, _) in EnumerateOutlineItems(document))
        {
            RemoveAction(item, PdfNames.A);
        }

        foreach (var field in EnumerateFields(document))
        {
            if (field.GetName(PdfNames.Subtype)?.Value != "Widget")
            {
                RemoveAction(field, PdfNames.A);
            }

            RemoveAdditionalActions(field, isFormField: true);
        }
    }

    /// <summary>
    /// Removes the alternate presentations of the document and the presentation steps of its pages (ISO 19005-2, 6.10;
    /// ISO 19005-4, 6.11), and, for PDF/A-4, the requirements of the document (ISO 19005-4, 6.12).
    /// </summary>
    private static void RemovePresentations(PdfDocument document, int part, Action<string> change)
    {
        if (part == 1)
            return;

        if (document.Catalog.Get<PdfDictionary>(PdfNames.Names)?.Remove(AlternatePresentationsName) is true)
        {
            change("Removed the alternate presentations of the document");
        }

        foreach (var page in document.Pages)
        {
            if (page.Dictionary.Remove(PresStepsName))
            {
                change("Removed the presentation steps of the pages (PresSteps)");
            }
        }

        if (part == 4 && document.Catalog.Remove(RequirementsName))
        {
            change("Removed the requirements of the document (Requirements)");
        }
    }

    /// <summary>Removes the XFA form and the NeedsRendering flag (ISO 19005-2, 6.4.2): PDF/A keeps the interactive form only.</summary>
    private static void RemoveDynamicForms(PdfDocument document, Action<string> change)
    {
        if (document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)?.Remove(XfaName) is true)
        {
            change("Removed the XFA form");
        }

        if (document.Catalog.Remove(NeedsRenderingName))
        {
            change("Removed the NeedsRendering flag");
        }
    }

    /// <summary>Writes the appearances of the text and choice fields when the form asks the viewer to make them (<c>/NeedAppearances</c>), then clears the flag.</summary>
    private static void GenerateFieldAppearances(PdfDocument document, Action<string> change)
    {
        if (document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm) is not { } form || form.Get<PdfBoolean>(NeedAppearancesName)?.Value is not true)
            return;

        foreach (var field in document.Form.GetFields())
        {
            if (field is PdfTextField or PdfChoiceField)
            {
                PdfFieldAppearance.Update(field);
            }
        }

        form.Remove(NeedAppearancesName);
        change("Generated the appearances of the fields, and removed the NeedAppearances flag");
    }

    /// <summary>
    /// Removes the annotations the level does not allow (<see cref="IsAllowedAnnotation"/>) and those that are hidden, which
    /// would appear on the page without the flags PDF/A does not allow (ISO 19005-2, 6.3.2), keeps the normal appearance
    /// only, and generates the appearance of the annotations that have none (ISO 19005-2, 6.3; ISO 19005-4, 6.3).
    /// PDF/A-1 does not need the appearances (ISO 19005-1, 6.5.3): they are not generated, as the appearance of a
    /// highlight uses a blend mode, which is transparency.
    /// </summary>
    private static void FixAnnotations(PdfDocument document, PdfAConformance conformance, Action<string> change, List<string> violations)
    {
        var part = PdfALevel.GetPart(conformance);
        var pageNumber = 0;
        using var removals = new AnnotationRemovalBatch(document);
        foreach (var page in document.Pages)
        {
            pageNumber++;
            foreach (var annotation in page.Annotations.ToList())
            {
                var dictionary = annotation.Dictionary;
                var subtype = annotation.Subtype;
                if (!IsAllowedAnnotation(subtype, conformance))
                {
                    removals.Remove(page, annotation);
                    change($"Removed the {subtype} annotations");
                    continue;
                }

                if (IsHidden(dictionary) && !HasNoSize(dictionary))
                {
                    if (subtype != "Widget")
                    {
                        removals.Remove(page, annotation);
                        change($"Removed the hidden {subtype} annotations: PDF/A shows every annotation");
                        continue;
                    }

                    RemoveFromView(document, dictionary);
                    change("Removed the size and the appearance of the hidden form fields, which keep their values: PDF/A shows every annotation");
                }

                if (dictionary.GetResolved(AppearanceName) is PdfDictionary appearances)
                {
                    foreach (var key in appearances.Select(entry => entry.Key).Where(key => key != PdfNames.N).ToList())
                    {
                        appearances.Remove(key);
                        change("Removed the rollover and down appearances of the annotations");
                    }

                    continue;
                }

                if (part == 1 || subtype is "Popup" or "Link" || (part == 4 && subtype == "Projection") || HasNoSize(dictionary))
                    continue;

                // The rectangle of an annotation that does not rotate with its page places it: it stays as it is
                var hasRectangle = PdfRectangle.TryRead(dictionary.Get<PdfArray>(PdfNames.Rect), out var rectangle);
                var keepsRectangle = (dictionary.GetInteger(PdfNames.F, 0) & (long)PdfAnnotationFlags.NoRotate) != 0;
                var bounds = keepsRectangle ? rectangle : AppearanceGenerator.GetBounds(dictionary, rectangle);
                if (hasRectangle && AppearanceGenerator.Generate(page, dictionary, bounds) is { } appearance)
                {
                    AppearanceGenerator.SetBounds(dictionary, rectangle, bounds);
                    dictionary[AppearanceName] = new PdfDictionary { [PdfNames.N] = document.Objects.Add(AnnotationOpacity.Apply(document, dictionary, appearance)) };
                    change($"Generated the appearance of the {subtype} annotations that had none");
                }
                else
                {
                    violations.Add($"The {subtype} annotation of page {pageNumber} has no appearance, and the library cannot generate one: remove it");
                }
            }
        }
    }

    /// <summary>
    /// Makes a widget show nothing without the flags that hide it: it has no size, as the widget of an invisible signature,
    /// and an empty appearance, for each state of a button, whose names are the values of the field.
    /// </summary>
    private static void RemoveFromView(PdfDocument document, PdfDictionary widget)
    {
        widget[PdfNames.F] = PdfInteger.Get((int)PdfAnnotationFlags.Print | (widget.GetInteger(PdfNames.F, 0) & ~(long)(PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)));
        widget[PdfNames.Rect] = PdfRectangle.TryRead(widget.Get<PdfArray>(PdfNames.Rect), out var rectangle)
            ? PdfArray.FromNumbers(rectangle.Left, rectangle.Bottom, rectangle.Left, rectangle.Bottom)
            : PdfArray.FromNumbers(0, 0, 0, 0);

        // PDF/A-1 needs an appearance for each field, even without size (ISO 19005-1, 6.9)
        var empty = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Form,
            [PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 1, 1),
        });
        empty.SetData([]);
        var reference = document.Objects.Add(empty);
        PdfObject appearance = reference;
        if (widget.Get<PdfDictionary>(AppearanceName)?.GetResolved(PdfNames.N) is PdfDictionary states)
        {
            var emptyStates = new PdfDictionary();
            foreach (var (state, _) in states)
            {
                emptyStates[state] = reference;
            }

            appearance = emptyStates;
        }

        widget[AppearanceName] = new PdfDictionary { [PdfNames.N] = appearance };
    }

    /// <summary>
    /// Makes the embedded files meet the level: PDF/A-1 has none (ISO 19005-1, 6.1.11: they are removed, and the file
    /// specifications other objects refer to lose their embedded file), PDF/A-2 and PDF/A-4 embed PDF/A documents only
    /// (ISO 19005-2, 6.8; ISO 19005-4, 6.9: the others are removed); the file specifications have a name, and for
    /// PDF/A-3 and PDF/A-4 a MIME type, a relationship, and an association with the document (ISO 19005-3, 6.8;
    /// ISO 19005-4, 6.9).
    /// </summary>
    private static void FixEmbeddedFiles(PdfDocument document, PdfAConformance conformance, Action<string> change)
    {
        var part = PdfALevel.GetPart(conformance);
        var reachable = GetReachableObjects(document);
        var files = GetEmbeddedFiles(document, reachable);
        if (files.Count == 0 && part != 1)
            return;

        var embeddableParts = GetEmbeddableParts(conformance);
        if (part == 1 || embeddableParts is not null)
        {
            var removed = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            using var removals = new AnnotationRemovalBatch(document);
            foreach (var file in files)
            {
                if (embeddableParts is not null && GetPdfAPart(document, file) is { } embeddedPart && embeddableParts.Contains(embeddedPart))
                    continue;

                document.EmbeddedFiles.Remove(file);
                foreach (var page in document.Pages)
                {
                    foreach (var annotation in page.Annotations.ToList())
                    {
                        if (annotation is PdfFileAttachmentAnnotation { File: { } attached } && ReferenceEquals(attached.Dictionary, file.Dictionary))
                        {
                            removals.Remove(page, annotation);
                        }
                    }
                }

                removed.Add(file.Dictionary);
                change(part switch
                {
                    1 => $"Removed the embedded file '{file.FileName}': PDF/A-1 does not allow embedded files",
                    2 => $"Removed the embedded file '{file.FileName}': PDF/A-2 embeds PDF/A documents only (use PDF/A-3)",
                    _ => $"Removed the embedded file '{file.FileName}': PDF/A-4 embeds PDF/A documents only (use PDF/A-4f)",
                });
            }

            if (removed.Count > 0)
            {
                foreach (var (holder, _) in reachable)
                {
                    foreach (var name in AssociatedFilesNames)
                    {
                        RemoveAssociatedFiles(holder, name, removed);
                    }

                    // Another object, such as an action, may still refer to the file specification: it designates an
                    // external file from now on (ISO 19005-1, 6.1.11: no file specification has the EF entry)
                    if (part == 1 && removed.Contains(holder))
                    {
                        holder.Remove(PdfEmbeddedFile.EFName);
                        holder.Remove(RelatedFilesName);
                    }
                }

                files = [.. files.Where(file => !removed.Contains(file.Dictionary))];
            }
        }

        if (part == 1)
        {
            // The name tree of the embedded files is not allowed either, even without files (ISO 19005-1, 6.1.11)
            if (document.Catalog.Get<PdfDictionary>(PdfNames.Names) is { } names && names.Remove(EmbeddedFilesName))
            {
                if (names.Count == 0)
                {
                    document.Catalog.Remove(PdfNames.Names);
                }

                change("Removed the name tree of the embedded files: PDF/A-1 does not allow embedded files");
            }

            return;
        }

        foreach (var file in files)
        {
            if (file.Dictionary.GetText(PdfNames.F) is null || file.Dictionary.GetText(PdfEmbeddedFile.UFName) is null)
            {
                var name = file.FileName;
                file.Dictionary[PdfNames.F] ??= PdfString.FromText(name);
                file.Dictionary[PdfEmbeddedFile.UFName] ??= PdfString.FromText(name);
                change("Completed the names of the embedded files (F and UF)");
            }
        }

        if (part == 2 || files.Count == 0)
            return;

        // The files associated with a part of the document (a page, a structure element...) are not files of the document
        var associatedWithAPart = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var (holder, _) in reachable)
        {
            foreach (var name in AssociatedFilesNames)
            {
                if (holder.GetResolved(name) is PdfArray array)
                {
                    associatedWithAPart.UnionWith(array.Select(PdfReference.ResolveIfReference));
                }
            }
        }

        var documentFiles = new HashSet<PdfObject>(GetDocumentAndAnnotationFiles(document).Select(file => file.Dictionary), ReferenceEqualityComparer.Instance);
        var associated = document.Catalog.Get<PdfArray>(PdfEmbeddedFile.AFName);
        foreach (var file in files)
        {
            if (file.MimeType is null && file.Stream is { } stream)
            {
                stream.Dictionary[PdfNames.Subtype] = OctetStreamName;
                change("Set the MIME type of the embedded files that had none to application/octet-stream");
            }

            if (file.Dictionary.GetName(PdfEmbeddedFile.AFRelationshipName) is null)
            {
                file.Dictionary[PdfEmbeddedFile.AFRelationshipName] = UnspecifiedName;
                change("Set the relationship of the embedded files that had none to Unspecified (AFRelationship)");
            }

            // The files are associated with the document (ISO 19005-3, 6.8)
            if (!documentFiles.Contains(file.Dictionary) && associatedWithAPart.Contains(file.Dictionary))
                continue;

            if (associated is null || !associated.Any(item => ReferenceEquals(PdfReference.ResolveIfReference(item), file.Dictionary)))
            {
                if (associated is null)
                {
                    associated = [];
                    document.Catalog[PdfEmbeddedFile.AFName] = associated;
                }

                associated.Add(file.Reference ?? document.Objects.Add(file.Dictionary));
                change("Associated the embedded files with the document (AF)");
            }
        }
    }

    /// <summary>Removes files from the files associated with an object (ISO 32000-2, 14.13).</summary>
    private static void RemoveAssociatedFiles(PdfDictionary holder, PdfName name, HashSet<PdfObject> files)
    {
        switch (holder.GetResolved(name))
        {
            case PdfArray array:
                for (var i = array.Count - 1; i >= 0; i--)
                {
                    if (files.Contains(array.GetResolved(i)))
                    {
                        array.RemoveAt(i);
                    }
                }

                if (array.Count == 0)
                {
                    holder.Remove(name);
                }

                break;
            case PdfDictionary file when files.Contains(file):
                holder.Remove(name);
                break;
        }
    }

    /// <summary>Decodes the streams encoded with <c>LZWDecode</c> or <c>BrotliDecode</c>, which PDF/A-2 does not allow (ISO 19005-2, 6.1.7.2): the writer compresses them with <c>FlateDecode</c>.</summary>
    private static void ReencodeForbiddenStreams(PdfDocument document, Action<string> change, List<string> violations)
    {
        foreach (var reference in document.Objects.GetReferences().ToList())
        {
            PdfObject value;
            try
            {
                value = reference.Resolve();
            }
            catch (PdfException)
            {
                continue;
            }

            if (value is not PdfStream stream || PdfFilterPipeline.GetFilterNames(stream.Dictionary).FirstOrDefault(name => name.Value is "LZWDecode" or "LZW" or "BrotliDecode") is not { } forbidden)
                continue;

            var forbiddenFilter = forbidden == PdfNames.BrotliDecode ? "BrotliDecode" : "LZWDecode";

            try
            {
                var data = PdfFilterPipeline.Decode(stream, stopBeforeImageFilters: true, out var imageFilter);
                if (imageFilter is { } filter)
                {
                    stream.SetEncodedData(data, filter.Name, filter.Parameters);
                }
                else
                {
                    stream.SetData(data);
                }

                change($"Decoded the {forbiddenFilter} streams: they are compressed with FlateDecode");
            }
            catch (PdfException)
            {
                violations.Add($"A stream encoded with {forbiddenFilter} cannot be decoded");
            }
        }
    }

    /// <summary>
    /// Fixes the inline images of the content streams (ISO 19005-2, 6.1.7.2 and 6.2.9): the data of an image encoded with
    /// <c>LZWDecode</c> is decoded and written in hexadecimal, and the interpolation is turned off.
    /// </summary>
    private static void FixInlineImages(PdfDocument document, Action<string> change, List<string> violations)
    {
        var limits = document.Reader?.DecodeLimits ?? PdfDecodeLimits.Default;

        // The content streams of a page are one content: an operator and its operands may be in two streams (7.8.2).
        // A page whose content changes gets one stream, shared by the pages that have the same streams.
        var rewritten = new Dictionary<string, PdfReference?>(StringComparer.Ordinal);
        var pageNumber = 0;
        foreach (var page in document.Pages)
        {
            pageNumber++;
            var key = GetContentsKey(page);
            if (key is not null && rewritten.TryGetValue(key, out var shared))
            {
                if (shared is not null)
                {
                    page.Dictionary[PdfNames.Contents] = shared;
                }

                continue;
            }

            byte[] data;
            try
            {
                data = page.GetContentData();
            }
            catch (PdfException)
            {
                violations.Add($"The content of page {pageNumber} cannot be decoded: its inline images cannot be checked");
                continue;
            }

            PdfReference? reference = null;
            if (RewriteInlineImages(data, limits, change, violations) is { } content)
            {
                var stream = new PdfStream();
                stream.SetData(content);
                reference = document.Objects.Add(stream);
                page.Dictionary[PdfNames.Contents] = reference;
            }

            if (key is not null)
            {
                rewritten[key] = reference;
            }
        }

        foreach (var stream in GetContentStreams(document))
        {
            byte[] data;
            try
            {
                data = stream.GetDecodedData();
            }
            catch (PdfException)
            {
                continue;
            }

            if (RewriteInlineImages(data, limits, change, violations) is { } content)
            {
                stream.SetData(content);
            }
        }
    }

    /// <summary>Gets a key of the content streams of a page, the same for the pages that share them, or <see langword="null"/> when they are not indirect objects.</summary>
    private static string? GetContentsKey(PdfPage page)
    {
        var references = PdfReference.ResolveIfReference(page.Dictionary[PdfNames.Contents] ?? PdfNull.Instance) switch
        {
            PdfArray array => array.ToList(),
            _ => [page.Dictionary[PdfNames.Contents] ?? PdfNull.Instance],
        };
        if (!references.TrueForAll(item => item is PdfReference))
            return null;

        return string.Join(' ', references.Cast<PdfReference>().Select(reference => reference.ObjectNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + reference.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Rewrites a content whose inline images need a fix; returns <see langword="null"/> when none does.</summary>
    private static byte[]? RewriteInlineImages(byte[] data, PdfDecodeLimits limits, Action<string> change, List<string> violations)
    {
        if (!MayHaveForbiddenInlineImages(data))
            return null;

        var reader = new ContentStreamReader(data);
        var operands = new List<PdfObject>();
        var writer = new Writing.PdfByteWriter(data.Length + 256);
        var changed = false;
        while (reader.TryRead(operands, out var name))
        {
            if (name == "BI" && operands is [PdfDictionary inline, PdfString imageData])
            {
                var (fixedDictionary, fixedData) = FixInlineImage(inline, imageData.Bytes, limits, change, violations);
                changed |= fixedDictionary is not null;
                ContentStreamWriter.Write(writer, name, [fixedDictionary ?? inline], fixedData ?? imageData.Bytes.ToArray());
                continue;
            }

            ContentStreamWriter.Write(writer, name, CollectionsMarshal.AsSpan(operands));
        }

        return changed ? writer.ToArray() : null;
    }

    /// <summary>Fixes an inline image; returns <see langword="null"/> values when it is kept as it is.</summary>
    private static (PdfDictionary? Dictionary, byte[]? Data) FixInlineImage(PdfDictionary inline, ReadOnlyMemory<byte> data, PdfDecodeLimits limits, Action<string> change, List<string> violations)
    {
        var (lzw, interpolate) = GetForbiddenInlineImageEntries(inline);
        var filterKey = inline.ContainsKey(PdfName.Create("Filter")) ? PdfName.Create("Filter") : PdfName.Create("F");
        var parametersKey = inline.ContainsKey(PdfName.Create("DecodeParms")) ? PdfName.Create("DecodeParms") : PdfName.Create("DP");
        var interpolateKey = inline.ContainsKey(PdfNames.Interpolate) ? PdfNames.Interpolate : PdfName.Create("I");
        if (!lzw && !interpolate)
            return (null, null);

        var dictionary = inline.CloneShallow();
        if (interpolate)
        {
            dictionary[interpolateKey] = PdfBoolean.False;
            change("Turned off the interpolation of the images");
        }

        if (!lzw)
            return (dictionary, null);

        byte[] decoded;
        (PdfName Name, PdfDictionary? Parameters)? imageFilter;
        try
        {
            decoded = PdfFilterPipeline.Decode(data, PdfImageOccurrence.ExpandInlineDictionary(inline), limits, stopBeforeImageFilters: true, out imageFilter);
        }
        catch (PdfException)
        {
            violations.Add("An inline image encoded with LZWDecode cannot be decoded");
            return (null, null);
        }

        // The data is written in hexadecimal: binary data could hold the bytes that end an inline image
        dictionary.Remove(filterKey);
        dictionary.Remove(parametersKey);
        if (imageFilter is { } filter)
        {
            dictionary[filterKey] = new PdfArray(PdfName.Create("AHx"), filter.Name);
            dictionary[parametersKey] = new PdfArray(PdfNull.Instance, (PdfObject?)filter.Parameters ?? PdfNull.Instance);
        }
        else
        {
            dictionary[filterKey] = PdfName.Create("AHx");
        }

        change("Decoded the LZWDecode inline images");
        return (dictionary, Encoding.ASCII.GetBytes(Convert.ToHexString(decoded) + ">"));
    }

    /// <summary>Gets a value indicating whether a content may have inline images that PDF/A does not allow: the others are not read.</summary>
    private static bool MayHaveForbiddenInlineImages(ReadOnlySpan<byte> data) => HasInlineImageData(data) && HasForbiddenInlineImageEntry(data);

    private static bool HasInlineImageData(ReadOnlySpan<byte> data) => data.IndexOf("ID"u8) >= 0;

    /// <summary>Gets a value indicating whether a content may have the entry of an inline image that PDF/A does not allow; a name can be written with escapes (7.3.5).</summary>
    private static bool HasForbiddenInlineImageEntry(ReadOnlySpan<byte> data) => data.IndexOf("LZW"u8) >= 0 || data.IndexOf("/I"u8) >= 0 || data.Contains((byte)'#');

    /// <summary>Gets a value indicating whether an inline image is encoded with <c>LZWDecode</c>, and whether it is interpolated.</summary>
    private static (bool Lzw, bool Interpolate) GetForbiddenInlineImageEntries(PdfDictionary inline)
    {
        var lzw = (inline[PdfNames.Filter] ?? inline[PdfNames.F]) switch
        {
            PdfName name => IsLzw(name),
            PdfArray array => array.Any(IsLzw),
            _ => false,
        };
        return (lzw, (inline[PdfNames.Interpolate] ?? inline[PdfName.Create("I")]) is PdfBoolean { Value: true });

        static bool IsLzw(PdfObject filter) => filter is PdfName { Value: "LZW" or "LZWDecode" };
    }

    /// <summary>Gets the content streams other than those of the pages: of the forms and tiling patterns of their resources, of the groups of the soft masks, of the glyphs of the Type 3 fonts, and of the annotation appearances.</summary>
    /// <param name="document">The document.</param>
    /// <param name="includeSoftMasks">Whether the groups of the soft masks, and the content they use, are returned.</param>
    internal static List<PdfStream> GetContentStreams(PdfDocument document, bool includeSoftMasks = true)
    {
        var result = new List<PdfStream>();
        var visited = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        void Add(PdfObject? value)
        {
            if (Resolve(value) is PdfStream stream && visited.Add(stream))
            {
                result.Add(stream);
            }
        }

        foreach (var page in document.Pages)
        {
            foreach (var annotation in page.Annotations)
            {
                foreach (var stream in GetAppearanceStreams(annotation))
                {
                    Add(stream);
                }
            }
        }

        ForEachResources(document, resources =>
        {
            foreach (var key in new[] { PdfNames.XObject, PdfNames.Pattern })
            {
                if (resources.GetResolved(key) is PdfDictionary items)
                {
                    foreach (var (_, value) in items)
                    {
                        if (Resolve(value) is PdfStream stream && (stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Form || stream.Dictionary.ContainsKey(PatternTypeName)))
                        {
                            Add(stream);
                        }
                    }
                }
            }

            if (resources.GetResolved(PdfNames.Font) is PdfDictionary fonts)
            {
                foreach (var (_, value) in fonts)
                {
                    if (Resolve(value) is PdfDictionary font && font.GetResolved(PdfName.Create("CharProcs")) is PdfDictionary procedures)
                    {
                        foreach (var (_, procedure) in procedures)
                        {
                            Add(procedure);
                        }
                    }
                }
            }

            if (includeSoftMasks && resources.GetResolved(PdfNames.ExtGState) is PdfDictionary states)
            {
                foreach (var (_, value) in states)
                {
                    Add(GetSoftMaskGroup(value));
                }
            }
        }, includeSoftMasks);

        return result;
    }

    /// <summary>
    /// Fixes the resources (ISO 19005-2, 6.2): removes the PostScript XObjects, the reference XObjects, the alternate
    /// images and the OPI entries, turns the interpolation of the images off, and removes the transfer functions of the
    /// graphics states.
    /// </summary>
    private static void FixResources(PdfDocument document, Action<string> change)
    {
        // The forms and the images the document has, wherever they are: the annotation appearances are forms
        var streams = new List<PdfStream>();
        _ = GetReachableObjects(document, streams);
        foreach (var stream in streams)
        {
            var dictionary = stream.Dictionary;
            var entries = GetForbiddenXObjectEntries(dictionary).ToList();
            foreach (var entry in entries)
            {
                dictionary.Remove(entry);
            }

            var isImage = dictionary.GetName(PdfNames.Subtype)?.Value == "Image";
            if (entries.Count > 0)
            {
                change(isImage ? "Removed the alternate images and the OPI entries of the images" : "Removed the Ref, PS and OPI entries of the forms");
            }

            if (isImage && dictionary.Get<PdfBoolean>(PdfNames.Interpolate)?.Value is true)
            {
                dictionary[PdfNames.Interpolate] = PdfBoolean.False;
                change("Turned off the interpolation of the images");
            }
        }

        ForEachResources(document, resources =>
        {
            if (resources.GetResolved(PdfNames.XObject) is PdfDictionary xobjects)
            {
                foreach (var (name, value) in xobjects.ToList())
                {
                    if (Resolve(value) is PdfStream stream && stream.Dictionary.GetName(PdfNames.Subtype)?.Value == "PS")
                    {
                        xobjects.Remove(name);
                        change("Removed the PostScript XObjects");
                    }
                }
            }

            if (resources.GetResolved(PdfNames.ExtGState) is PdfDictionary states)
            {
                foreach (var (_, value) in states)
                {
                    if (Resolve(value) is not PdfDictionary state)
                        continue;

                    var removed = state.Remove(TRName);
                    if (state[TR2Name] is { } transfer && Resolve(transfer) is not PdfName { Value: "Default" })
                    {
                        state[TR2Name] = DefaultName;
                        removed = true;
                    }

                    if (removed)
                    {
                        change("Removed the transfer functions of the graphics states");
                    }
                }
            }
        });
    }

    /// <summary>Fixes the configurations of the optional content (ISO 19005-2, 6.9): each one has a name of its own and every group in its order, and none has the AS entry.</summary>
    private static void FixOptionalContent(PdfDocument document, Action<string> change)
    {
        foreach (var configuration in GetOptionalContentConfigurations(document))
        {
            if (configuration.Remove(ASName))
            {
                change("Removed the automatic states of the optional content (AS)");
            }

            foreach (var group in GetGroupsMissingFromOrder(document, configuration))
            {
                configuration.Get<PdfArray>(OrderName)?.Add(group);
                change("Added the missing groups to the order of the optional content");
            }
        }

        if (NameOptionalContentConfigurations(document))
        {
            change("Named the configurations of the optional content");
        }
    }

    /// <summary>Embeds a substitute for each standard font that is not embedded (<see cref="SubstituteFont"/>); the save reports the other fonts that are not embedded.</summary>
    private static void EmbedSubstituteFonts(PdfDocument document, Action<string> change)
    {
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Embed(PdfObject? value)
        {
            if (Resolve(value) is not PdfDictionary font || !visited.Add(font) || IsEmbedded(font) || SubstituteFont.GetSubstitutableName(font) is not { } name)
                return;

            if (SubstituteFont.Embed(document, font, name))
            {
                change($"Embedded a substitute of the standard font {name} (Liberation, with its widths)");
            }
        }

        ForEachResources(document, resources =>
        {
            if (resources.GetResolved(PdfNames.Font) is PdfDictionary fonts)
            {
                foreach (var (_, value) in fonts)
                {
                    Embed(value);
                }
            }
        });

        if (document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)?.Get<PdfDictionary>(DefaultResourcesName)?.Get<PdfDictionary>(PdfNames.Font) is { } formFonts)
        {
            foreach (var (_, value) in formFonts)
            {
                Embed(value);
            }
        }
    }

    /// <summary>
    /// Gives the device color spaces a meaning (ISO 19005-2, 6.2.4.3): the output intent of the options when the
    /// document has none, and an sRGB <c>DefaultRGB</c> color space when the document paints with <c>DeviceRGB</c> and
    /// the output intent is not RGB (with the profile of version 2 for PDF/A-1, ISO 19005-1, 6.2.3). <c>DeviceCMYK</c>
    /// needs a CMYK output intent: the library has no CMYK profile.
    /// </summary>
    private static void FixColorSpaces(PdfDocument document, int part, PdfAConversionOptions options, ContentUsage contentUsage, Action<string> change, List<string> violations)
    {
        var scratch = new List<string>();
        var hasIntent = FindOutputProfile(document) is not null;
        var intentSpace = CheckOutputIntents(document, part, scratch);
        if (!hasIntent && options.OutputIntentProfile is { } profile)
        {
            var space = profile.Length >= 20 ? System.Text.Encoding.Latin1.GetString(profile.Span.Slice(16, 4)) : "";
            var components = space switch
            {
                "GRAY" => 1,
                "RGB " => 3,
                "CMYK" => 4,
                _ => 0,
            };
            if (components == 0)
            {
                violations.Add("The profile of the options is not an ICC profile in gray, RGB or CMYK");
            }
            else if (!IsValidIccProfile(profile.Span, out var profileError))
            {
                violations.Add("The profile of the options is not a valid ICC profile: " + profileError);
            }
            else
            {
                var stream = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(components) });
                stream.SetData(profile.Span);
                var intent = new PdfDictionary
                {
                    [PdfNames.Type] = OutputIntentName,
                    [PdfNames.S] = PdfAOutputIntentName,
                    [OutputConditionIdentifierName] = PdfString.FromText("Custom"),
                    [DestOutputProfileName] = document.Objects.Add(stream),
                };
                document.Catalog[OutputIntentsName] = new PdfArray(document.Objects.Add(intent));
                intentSpace = space;
                change("Added the output intent with the profile of the options");
            }
        }

        if (intentSpace != "RGB " && contentUsage.UsesDeviceColorSpace(DeviceColorSpace.Rgb))
        {
            var srgb = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(3) });
            srgb.SetData(part == 1 ? SrgbV2Profile.Data : IccProfile.Srgb.Data.Span);
            var colorSpace = new PdfArray(ICCBasedName, document.Objects.Add(srgb));
            ForEachResources(document, resources =>
            {
                if (resources.GetResolved(PdfNames.ColorSpace) is not PdfDictionary colorSpaces)
                {
                    colorSpaces = [];
                    resources[PdfNames.ColorSpace] = colorSpaces;
                }

                colorSpaces[DefaultRgbName] ??= colorSpace;
            });
            change("Added an sRGB DefaultRGB color space: the output intent is not RGB");
        }

        if (intentSpace != "CMYK" && contentUsage.UsesDeviceColorSpace(DeviceColorSpace.Cmyk))
        {
            violations.Add("The document paints with DeviceCMYK: PDF/A needs a CMYK output intent (PdfAConversionOptions.OutputIntentProfile)");
        }
    }

    /// <summary>Removes from the document information the characters XML does not allow, so that the XMP metadata can repeat it.</summary>
    private static void FixInformation(PdfDocument document, Action<string> change)
    {
        var information = document.Information;
        foreach (var key in new[] { PdfNames.Title, PdfNames.Author, PdfNames.Subject, PdfNames.Keywords, PdfNames.Creator, PdfNames.Producer })
        {
            if (information.GetText(key.Value) is { } value && XmpPacketWriter.Sanitize(value) is var sanitized && !ReferenceEquals(sanitized, value))
            {
                information.SetText(key.Value, sanitized);
                change("Removed the characters XML does not allow from the document information");
            }
        }
    }
}
