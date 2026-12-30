using System.Globalization;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Optimization;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Makes documents smaller or removes what they do not need, in two steps: <see cref="CreatePlan"/> lists the changes
/// without making them, and <see cref="Apply"/> makes the changes of the plan that are enabled.
/// </summary>
/// <remarks>
/// The changes are made to the document model: save the document to write them. A full save writes only the objects
/// reachable from the trailer, so the removed objects are not written.
/// </remarks>
public static class PdfOptimizer
{
    private const int MinCompressedLength = 32;

    private static readonly PdfName NamesName = PdfName.Create("Names");
    private static readonly PdfName JavaScriptName = PdfName.Create("JavaScript");
    private static readonly PdfName EmbeddedFilesName = PdfName.Create("EmbeddedFiles");
    private static readonly PdfName AssociatedFilesName = PdfName.Create("AF");
    private static readonly PdfName EmbeddedDataName = PdfName.Create("EF");
    private static readonly PdfName[] EmbeddedDataKeys = [PdfNames.F, PdfName.Create("UF"), PdfName.Create("DOS"), PdfName.Create("Mac"), PdfName.Create("Unix")];
    private static readonly PdfName RelatedFilesName = PdfName.Create("RF");
    private static readonly PdfName FileSpecificationName = PdfName.Create("FS");
    private static readonly PdfName AdditionalActionsName = PdfName.Create("AA");
    private static readonly PdfName ActionName = PdfName.Create("A");
    private static readonly PdfName NextName = PdfName.Create("Next");
    private static readonly PdfName PreviousActionName = PdfName.Create("PA");
    private static readonly PdfName NextActionName = PdfName.Create("NA");
    private static readonly PdfName OnInstantiateName = PdfName.Create("OnInstantiate");
    private static readonly PdfName RichMediaSettingsName = PdfName.Create("RichMediaSettings");
    private static readonly PdfName ActivationName = PdfName.Create("Activation");
    private static readonly PdfName ScriptsName = PdfName.Create("Scripts");
    private static readonly PdfName ThumbName = PdfName.Create("Thumb");
    private static readonly PdfName OpenActionName = PdfName.Create("OpenAction");
    private static readonly PdfName AcroFormName = PdfName.Create("AcroForm");
    private static readonly PdfName OutlinesName = PdfName.Create("Outlines");
    private static readonly PdfName PageModeName = PdfName.Create("PageMode");
    private static readonly PdfName FieldsName = PdfName.Create("Fields");
    private static readonly PdfName ObjStmName = PdfName.Create("ObjStm");
    private static readonly PdfName XRefName = PdfName.Create("XRef");
    private static readonly PdfName LinearizedName = PdfName.Create("Linearized");
    private static readonly PdfName MaskName = PdfName.Create("Mask");
    private static readonly PdfName ImageMaskName = PdfName.Create("ImageMask");
    private static readonly PdfName DecodeName = PdfName.Create("Decode");
    private static readonly PdfName SMaskInDataName = PdfName.Create("SMaskInData");
    private static readonly PdfName IntentName = PdfName.Create("Intent");
    private static readonly PdfName FieldNameKey = PdfName.Create("T");
    private static readonly PdfName UriName = PdfName.Create("URI");
    private static readonly PdfName BaseName = PdfName.Create("Base");
    private static readonly PdfName MatteName = PdfName.Create("Matte");

    /// <summary>The lists of fields of the form: its fields, and those it calculates.</summary>
    private static readonly PdfName[] FieldListNames = [FieldsName, PdfName.Create("CO")];

    /// <summary>The markup annotations (12.5.6.2, table 171) and the pop-ups that show their text.</summary>
    private static readonly HashSet<string> CommentSubtypes = new(StringComparer.Ordinal)
    {
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly",
        "StrikeOut", "Caret", "Stamp", "Ink", "Sound", "Redact", "Popup",
    };

    /// <summary>The entries of an image kept when it is resampled.</summary>
    private static readonly PdfName[] KeptImageEntries = [PdfNames.Interpolate, IntentName, PdfName.Create("OC"), PdfNames.StructParent, PdfNames.Metadata, PdfName.Create("Alt"), PdfName.Create("Name")];

    /// <summary>Lists the changes the options ask for, without changing the document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="options">The changes to plan.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="PdfException">The document cannot be read.</exception>
    public static PdfOptimizationPlan CreatePlan(PdfDocument document, PdfOptimizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);

        var actions = new List<PdfOptimizationAction>();
        var catalog = document.Catalog;
        if (options.RemoveMetadata)
        {
            PlanMetadata(document, actions);
        }

        if (options.RemoveJavaScript)
        {
            PlanJavaScript(document, options, actions);
        }

        if (options.RemoveAttachments)
        {
            PlanAttachments(document, actions);
        }

        if (options.RemovePageThumbnails)
        {
            ForEachPage(document, (page, index) =>
            {
                if (page.Dictionary.ContainsKey(ThumbName))
                {
                    actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemovePageThumbnail, $"Remove the thumbnail of the page {index + 1}", () => page.Dictionary.Remove(ThumbName), index));
                }
            });
        }

        if (options.RemoveComments)
        {
            PlanAnnotations(document, actions, CommentSubtypes, PdfOptimizationActionKind.RemoveComment, "comment");
        }

        if (options.RemoveOpenAction && catalog.ContainsKey(OpenActionName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveOpenAction, "Remove the open action of the document", () => catalog.Remove(OpenActionName)));
        }

        if (options.RemoveXfa && catalog.GetDictionary(AcroFormName) is { } acroForm && acroForm.ContainsKey(PdfXfaForm.XfaName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveXfa, "Remove the XFA form", () => PdfXfaForm.Remove(catalog, acroForm)));
        }

        if (options.RemoveFormFields && catalog.ContainsKey(AcroFormName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveFormFields, "Remove the interactive form and the widgets of its fields", removals => RemoveFormFields(document, removals)));
        }

        if (options.RemoveBookmarks && catalog.ContainsKey(OutlinesName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveBookmarks, "Remove the outline (bookmarks)", () =>
            {
                document.Outlines.Clear();
                if (catalog.GetName(PageModeName)?.Value == "UseOutlines")
                {
                    catalog.Remove(PageModeName);
                }

                return catalog.Remove(OutlinesName);
            }));
        }

        if (options.FlattenOptionalContent && OptionalContentFlattener.HasOptionalContent(document))
        {
            var flattener = new OptionalContentFlattener(document);
            var pageActions = new List<PdfOptimizationAction>();
            ForEachPage(document, (page, index) => pageActions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.FlattenOptionalContent, $"Flatten the optional content of the page {index + 1}", removals => flattener.FlattenPage(page, removals), index)));
            actions.AddRange(pageActions);
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveOptionalContentProperties, "Remove the optional content properties (layers) of the document, when the optional content of every page was flattened", () =>
            {
                // A page left unflattened still refers to its groups: without the properties, its hidden content would show
                if (flattener.IsIncomplete || !pageActions.TrueForAll(action => action.IsEnabled) || OptionalContentFlattener.IsUsed(document))
                    return false;

                OptionalContentFlattener.RemoveProperties(document);
                return true;
            }));
        }

        ObjectGraph? graph = null;
        if (options.PruneUnusedResources)
        {
            graph ??= ObjectGraph.Build(document);
            PlanUnusedResources(document, graph, actions);
        }

        if (options.MaxImageResolution is not null || options.MaxMaskResolution is not null)
        {
            PlanImages(document, options.MaxImageResolution, options.MaxMaskResolution ?? options.MaxImageResolution!.Value, actions);
        }

        if (options.CompressStreams)
        {
            graph ??= ObjectGraph.Build(document);
            PlanCompression(graph, actions);
        }

        if (options.PruneUnreachableObjects)
        {
            // Last: the objects the other changes leave unreachable are found when the plan is applied
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.PruneUnreachableObject, "Remove the objects that cannot be reached from the trailer", () => PruneUnreachableObjects(document)));
        }

        return new PdfOptimizationPlan(document, options, actions, HasSignatures(document));
    }

    /// <summary>Makes the enabled changes of a plan.</summary>
    /// <param name="plan">The plan, from <see cref="CreatePlan"/>.</param>
    /// <returns>The actions that changed the document; an action whose target was already removed (by another action, or since the plan was created) does not.</returns>
    /// <exception cref="InvalidOperationException">The plan invalidates signatures, and <see cref="PdfOptimizationOptions.AllowSignatureInvalidation"/> is <see langword="false"/>.</exception>
    /// <exception cref="PdfException">The document cannot be read.</exception>
    public static IReadOnlyList<PdfOptimizationAction> Apply(PdfOptimizationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.InvalidatesSignatures && !plan.Options.AllowSignatureInvalidation)
            throw new InvalidOperationException("The document is signed, and the plan changes it: the signatures would no longer be valid. Set AllowSignatureInvalidation to apply it anyway.");

        var applied = new List<PdfOptimizationAction>();
        using var removals = new AnnotationRemovalBatch(plan.Document);
        foreach (var action in plan.Actions)
        {
            if (action.IsEnabled && action.Apply(removals))
            {
                applied.Add(action);
            }
        }

        return applied;
    }

    private static void ForEachPage(PdfDocument document, Action<PdfPage, int> action)
    {
        var index = 0;
        foreach (var page in document.Pages)
        {
            action(page, index);
            index++;
        }
    }

    internal static bool HasSignatures(PdfDocument document)
    {
        try
        {
            return document.Form.Exists && document.Form.GetFields().OfType<PdfSignatureField>().Any(field => field.IsSigned);
        }
        catch (PdfException)
        {
            return false;
        }
    }

    private static void PlanMetadata(PdfDocument document, List<PdfOptimizationAction> actions)
    {
        if (document.Trailer.ContainsKey(PdfNames.Info))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveDocumentInformation, "Remove the document information dictionary", () => document.Trailer.Remove(PdfNames.Info), objectNumber: (document.Trailer[PdfNames.Info] as PdfReference)?.ObjectNumber));
        }

        if (document.Catalog.ContainsKey(PdfNames.Metadata))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveXmpMetadata, "Remove the XMP metadata of the document", () =>
            {
                if (!document.Catalog.ContainsKey(PdfNames.Metadata))
                    return false;

                document.RemoveXmpMetadata();
                return true;
            }, objectNumber: (document.Catalog[PdfNames.Metadata] as PdfReference)?.ObjectNumber));
        }
    }

    private static void PlanJavaScript(PdfDocument document, PdfOptimizationOptions options, List<PdfOptimizationAction> actions)
    {
        var catalog = document.Catalog;
        if (catalog.GetDictionary(NamesName) is { } names && names.ContainsKey(JavaScriptName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, "Remove the scripts of the document (JavaScript name tree)", () => names.Remove(JavaScriptName)));
        }

        // The addresses of the URI actions are relative to it (12.6.4.8)
        if (catalog.GetDictionary(UriName) is { } uri && ScriptActionFinder.IsScriptUri(uri.GetResolved(BaseName)))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, "Remove the javascript: base address of the links", () => uri.Remove(BaseName)));
        }

        if (!options.RemoveXfa && catalog.GetDictionary(AcroFormName) is { } acroForm)
        {
            PlanXfaScripts(catalog, acroForm, actions);
        }

        // The dictionaries whose actions are planned
        var planned = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { catalog };
        var finder = new ScriptActionFinder();
        PlanActions(catalog, "the document", pageIndex: null, finder, actions);
        if (finder.RunsScript(catalog.GetResolved(OpenActionName)))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, "Remove the JavaScript open action of the document", () => catalog.Remove(OpenActionName)));
        }

        var annotations = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        ForEachPage(document, (page, index) =>
        {
            planned.Add(page.Dictionary);
            PlanActions(page.Dictionary, $"the page {index + 1}", index, finder, actions);
            foreach (var annotation in page.Annotations)
            {
                // An annotation can be on several pages
                if (annotations.Add(annotation.Dictionary))
                {
                    PlanActions(annotation.Dictionary, $"a {annotation.Subtype} annotation of the page {index + 1}", index, finder, actions);
                }
            }
        });

        // The fields, except those merged with a widget that is on a page. A field that is on no page still belongs to the
        // form, which runs its scripts, such as those that calculate its value (/CO, 12.7.3).
        if (catalog.GetDictionary(AcroFormName) is { } form)
        {
            var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfArray>();
            foreach (var key in FieldListNames)
            {
                if (form.GetResolved(key) is PdfArray fields)
                {
                    pending.Push(fields);
                }
            }

            while (pending.TryPop(out var items))
            {
                for (var i = 0; i < items.Count; i++)
                {
                    if (LenientDictionaries.AsDictionary(items.GetResolved(i)) is not { } field || !visited.Add(field))
                        continue;

                    planned.Add(field);
                    if (!annotations.Contains(field))
                    {
                        PlanActions(field, field.GetText(FieldNameKey) is { } name ? $"the field {name}" : "a widget that is on no page", pageIndex: null, finder, actions);
                    }

                    if (field.GetResolved(PdfNames.Kids) is PdfArray kids && visited.Add(kids))
                    {
                        pending.Push(kids);
                    }
                }
            }
        }

        var outlineItems = PlanOutlineActions(document, finder, actions);
        planned.UnionWith(annotations);
        PlanOtherScripts(document, planned, outlineItems, finder, actions);
    }

    /// <summary>
    /// Plans the removal of the scripts of the XFA form, which a viewer runs when it shows this form. A form that cannot be
    /// read is removed: its scripts cannot be found, and another reader may find them.
    /// </summary>
    private static void PlanXfaScripts(PdfDictionary catalog, PdfDictionary acroForm, List<PdfOptimizationAction> actions)
    {
        switch (XfaScriptRemover.GetRemoval(acroForm))
        {
            case XfaScriptRemoval.RemoveScripts:
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, "Remove the scripts of the XFA form", () => XfaScriptRemover.RemoveScripts(acroForm)));
                break;

            case XfaScriptRemoval.RemoveForm:
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, "Remove the XFA form: its scripts cannot be removed alone", () => PdfXfaForm.Remove(catalog, acroForm)));
                break;
        }
    }

    /// <summary>
    /// Plans the removal of the scripts of the other objects: the navigation nodes of the presentation steps of the pages
    /// (12.4.4.2), the template pages (12.7.7) and their annotations, the 3D streams (13.6.3) and the rich media annotations
    /// (13.7), and any other object that has actions. They are found from the objects the file is written from, not from
    /// their place in the document.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="planned">The dictionaries whose actions are already planned.</param>
    /// <param name="outlineItems">The items of the outline, whose action <c>/A</c> is already planned.</param>
    /// <param name="finder">What finds the actions that run JavaScript.</param>
    /// <param name="actions">The plan.</param>
    private static void PlanOtherScripts(PdfDocument document, HashSet<PdfDictionary> planned, HashSet<PdfDictionary> outlineItems, ScriptActionFinder finder, List<PdfOptimizationAction> actions)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        ForEachPage(document, (page, _) => pending.Push(page.Dictionary));
        pending.Push(document.Trailer);
        while (pending.TryPop(out var value))
        {
            int? objectNumber = null;
            if (value is PdfReference reference)
            {
                objectNumber = reference.ObjectNumber;
                try
                {
                    value = PdfReference.ResolveIfReference(reference);
                }
                catch (PdfException)
                {
                    continue;
                }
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

            var dictionary = LenientDictionaries.AsDictionary(value)!;
            var description = dictionary.GetName(PdfNames.Type)?.Value switch
            {
                "NavNode" => "a navigation node",
                "Template" => "a template page",
                _ => objectNumber is { } number ? $"the object {number}" : "a direct object",
            };

            if (!planned.Contains(dictionary))
            {
                PlanActions(dictionary, description, pageIndex: null, finder, actions, objectNumber, onlyAdditionalActions: outlineItems.Contains(dictionary));
            }

            foreach (var key in (ReadOnlySpan<PdfName>)[PreviousActionName, NextActionName])
            {
                if (finder.RunsScript(dictionary.GetResolved(key)))
                {
                    actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the JavaScript action /{key.Value} of {description}", () => dictionary.Remove(key), objectNumber: objectNumber));
                }
            }

            if (value is PdfStream && dictionary.ContainsKey(OnInstantiateName))
            {
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the script of the 3D artwork of {description}", () => dictionary.Remove(OnInstantiateName), objectNumber: objectNumber));
            }

            if (dictionary.GetDictionary(RichMediaSettingsName) is { } settings && settings.GetDictionary(ActivationName) is { } activation && activation.ContainsKey(ScriptsName))
            {
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the scripts of the rich media of {description}", () => activation.Remove(ScriptsName), objectNumber: objectNumber));
            }

            foreach (var (_, child) in dictionary)
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>
    /// Plans the removal of the JavaScript actions of the items of the outline (12.3.3): those of the file, read from its
    /// objects so that the outline is not loaded (a loaded outline is written again when the document is saved), and those
    /// the application set on the items of the loaded outline.
    /// </summary>
    /// <returns>The dictionaries of the items of the file.</returns>
    private static HashSet<PdfDictionary> PlanOutlineActions(PdfDocument document, ScriptActionFinder finder, List<PdfOptimizationAction> actions)
    {
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);

        // The document can change between the plan and its application
        var applyFinder = new Lazy<ScriptActionFinder>(() => new ScriptActionFinder());
        var pending = new Stack<PdfDictionary>();
        if (document.Catalog.GetDictionary(OutlinesName) is { } root)
        {
            pending.Push(root);
        }

        // The items of the loaded outline when the plan is applied, by dictionary: they are written over the objects
        var loadedItems = new Lazy<Dictionary<PdfDictionary, PdfOutlineItem>>(() =>
        {
            var result = new Dictionary<PdfDictionary, PdfOutlineItem>(ReferenceEqualityComparer.Instance);
            foreach (var item in GetLoadedOutlineItems(document))
            {
                if (item.Dictionary is { } dictionary)
                {
                    result.TryAdd(dictionary, item);
                }
            }

            return result;
        });

        while (pending.TryPop(out var item))
        {
            if (!visited.Add(item))
                continue;

            if (finder.RunsScript(item.GetResolved(ActionName)))
            {
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the JavaScript action of the bookmark {item.GetText(PdfNames.Title)}", () =>
                {
                    if (!applyFinder.Value.RunsScript(item.GetResolved(ActionName)))
                        return false;

                    item[ActionName] = RemoveJavaScriptActions(item.GetDictionary(ActionName));
                    if (loadedItems.Value.TryGetValue(item, out var loaded))
                    {
                        RemoveJavaScriptActions(document, loaded, applyFinder.Value);
                    }

                    return true;
                }));
            }

            if (item.GetDictionary(PdfNames.First) is { } first)
            {
                pending.Push(first);
            }

            if (item.GetDictionary(PdfNames.Next) is { } next)
            {
                pending.Push(next);
            }
        }

        // The actions that are only in the model: the action of an item that is not saved yet
        foreach (var item in GetLoadedOutlineItems(document))
        {
            if (item.Action is { } action && finder.RunsScript(action.Dictionary) && !(item.Dictionary is { } dictionary && finder.RunsScript(dictionary.GetResolved(ActionName))))
            {
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the JavaScript action of the bookmark {item.Title}", () => RemoveJavaScriptActions(document, item, applyFinder.Value)));
            }
        }

        return visited;
    }

    private static bool RemoveJavaScriptActions(PdfDocument document, PdfOutlineItem item, ScriptActionFinder finder)
    {
        if (item.Action is not { } action || !finder.RunsScript(action.Dictionary))
            return false;

        item.Action = PdfAction.Read(document, RemoveJavaScriptActions(action.Dictionary));
        return true;
    }

    /// <summary>Gets an action without the actions that follow it when one of them runs JavaScript, or <see langword="null"/> when the action itself runs JavaScript.</summary>
    private static PdfDictionary? RemoveJavaScriptActions(PdfDictionary? action)
    {
        if (action is null || ScriptActionFinder.IsScript(action))
            return null;

        var result = action.CloneShallow();
        result.Remove(NextName);
        return result;
    }

    private static IEnumerable<PdfOutlineItem> GetLoadedOutlineItems(PdfDocument document)
    {
        if (document.LoadedOutlines is not { } outlines)
            yield break;

        var pending = new Stack<PdfOutlineItem>(outlines);
        while (pending.TryPop(out var item))
        {
            yield return item;
            foreach (var child in item.Children)
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>Plans the removal of the JavaScript actions of a dictionary: its action (<c>/A</c>) and its additional actions (<c>/AA</c>, 12.6.3).</summary>
    private static void PlanActions(PdfDictionary owner, string description, int? pageIndex, ScriptActionFinder finder, List<PdfOptimizationAction> actions, int? objectNumber = null, bool onlyAdditionalActions = false)
    {
        if (!onlyAdditionalActions && finder.RunsScript(owner.GetResolved(ActionName)))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the JavaScript action of {description}", () => owner.Remove(ActionName), pageIndex, objectNumber));
        }

        var additionalActions = owner.GetResolved(AdditionalActionsName);
        foreach (var additional in LenientDictionaries.GetDictionaries(additionalActions))
        {
            foreach (var trigger in additional.Keys.ToList())
            {
                if (finder.RunsScript(additional.GetResolved(trigger)))
                {
                    actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveJavaScript, $"Remove the JavaScript action /{trigger.Value} of {description}", () =>
                    {
                        var removed = additional.Remove(trigger);

                        // The other dictionaries of an array can still have actions
                        if (additional.Count == 0 && additionalActions is not PdfArray)
                        {
                            owner.Remove(AdditionalActionsName);
                        }

                        return removed;
                    }, pageIndex, objectNumber));
                }
            }
        }
    }

    private static void PlanAttachments(PdfDocument document, List<PdfOptimizationAction> actions)
    {
        var catalog = document.Catalog;
        if (catalog.GetDictionary(NamesName) is { } names && names.ContainsKey(EmbeddedFilesName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveEmbeddedFiles, "Remove the embedded files of the document", () =>
            {
                catalog.Remove(AssociatedFilesName);
                return names.Remove(EmbeddedFilesName);
            }));
        }
        else if (catalog.ContainsKey(AssociatedFilesName))
        {
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveEmbeddedFiles, "Remove the files associated with the document", () => catalog.Remove(AssociatedFilesName)));
        }

        PlanAnnotations(document, actions, new HashSet<string>(StringComparer.Ordinal) { "FileAttachment" }, PdfOptimizationActionKind.RemoveFileAttachmentAnnotation, "file attachment");
        PlanOtherAttachments(document, actions);
    }

    /// <summary>
    /// Plans the removal of the embedded files of the other objects: the files associated with pages, structure elements,
    /// annotations, XObjects... (<c>/AF</c>, 14.13), and the embedded data of the file specifications that are used by
    /// anything else (<c>/EF</c>, 7.11.4), such as the actions and the property lists.
    /// </summary>
    private static void PlanOtherAttachments(PdfDocument document, List<PdfOptimizationAction> actions)
    {
        var pages = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        var attachmentAnnotations = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        ForEachPage(document, (page, index) =>
        {
            pages.TryAdd(page.Dictionary, index);
            foreach (var annotation in page.Annotations)
            {
                if (annotation.Subtype == "FileAttachment")
                {
                    attachmentAnnotations.Add(annotation.Dictionary);
                }
            }
        });

        // The objects reached without the entries that another action removes: a file specification that is also used
        // somewhere else is reached from there
        var names = document.Catalog.GetDictionary(NamesName);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(PdfObject Value, int? ObjectNumber)>();
        pending.Push((document.Trailer, null));
        while (pending.TryPop(out var item))
        {
            var (value, objectNumber) = item;
            if (value is PdfReference reference)
            {
                objectNumber = reference.ObjectNumber;
                try
                {
                    value = PdfReference.ResolveIfReference(reference);
                }
                catch (PdfException)
                {
                    continue;
                }
            }

            if (value is not (PdfDictionary or PdfArray or PdfStream) || !visited.Add(value))
                continue;

            if (value is PdfArray array)
            {
                foreach (var child in array)
                {
                    pending.Push((child, null));
                }

                continue;
            }

            var dictionary = LenientDictionaries.AsDictionary(value)!;
            var isCatalog = ReferenceEquals(dictionary, document.Catalog);
            int? pageIndex = pages.TryGetValue(dictionary, out var index) ? index : null;
            var hasAssociatedFiles = HasAssociatedFiles(dictionary);
            var hasEmbeddedData = HasEmbeddedData(dictionary);
            if (!isCatalog && hasAssociatedFiles)
            {
                var owner = pageIndex is { } page ? $"the page {page + 1}" : objectNumber is { } number ? $"the object {number}" : "a direct object";
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveEmbeddedFiles, $"Remove the files associated with {owner}", () => dictionary.Remove(AssociatedFilesName), pageIndex, objectNumber));
            }

            if (hasEmbeddedData)
            {
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.RemoveEmbeddedFiles, $"Remove the embedded data of {(objectNumber is { } number ? $"the file specification {number}" : "a file specification")}", () =>
                {
                    dictionary.Remove(RelatedFilesName);
                    return dictionary.Remove(EmbeddedDataName);
                }, pageIndex, objectNumber));
            }

            foreach (var (key, child) in dictionary)
            {
                var isRemoved = (key == AssociatedFilesName && (isCatalog || hasAssociatedFiles))
                    || (hasEmbeddedData && (key == EmbeddedDataName || key == RelatedFilesName))
                    || (key == EmbeddedFilesName && ReferenceEquals(dictionary, names))
                    || (key == FileSpecificationName && attachmentAnnotations.Contains(dictionary));
                if (!isRemoved)
                {
                    pending.Push((child, null));
                }
            }
        }
    }

    /// <summary>Gets a value indicating whether the <c>/AF</c> entry of a dictionary is associated files, and not a resource with this name.</summary>
    private static bool HasAssociatedFiles(PdfDictionary dictionary)
    {
        try
        {
            var files = dictionary.GetResolved(AssociatedFilesName);
            if (files is not PdfArray array)
                return LenientDictionaries.AsDictionary(files) is { } file && IsFileSpecification(file);

            for (var i = 0; i < array.Count; i++)
            {
                if (LenientDictionaries.AsDictionary(array.GetResolved(i)) is { } item && IsFileSpecification(item))
                    return true;
            }

            return false;
        }
        catch (PdfException)
        {
            return false;
        }
    }

    private static bool IsFileSpecification(PdfDictionary dictionary) => HasFileSpecificationType(dictionary) || HasEmbeddedData(dictionary);

    private static bool HasFileSpecificationType(PdfDictionary dictionary) => dictionary.GetName(PdfNames.Type)?.Value is "Filespec" or "F";

    /// <summary>Gets a value indicating whether the <c>/EF</c> entry of a dictionary is the embedded data of a file specification, and not a resource with this name.</summary>
    private static bool HasEmbeddedData(PdfDictionary dictionary)
    {
        try
        {
            var value = dictionary.GetResolved(EmbeddedDataName);
            if (LenientDictionaries.AsDictionary(value) is not { } data)
                return false;

            if (Array.Exists(EmbeddedDataKeys, key => data.GetResolved(key) is PdfStream))
                return true;

            // The data itself in place of the dictionary that refers to it: a stream, such as a form or an image, can also be
            // the resource with this name, whose dictionary has no type and no file name
            return value is PdfStream
                && (data.GetName(PdfNames.Type)?.Value == "EmbeddedFile" || HasFileSpecificationType(dictionary) || Array.Exists(EmbeddedDataKeys, key => dictionary.GetResolved(key) is PdfString));
        }
        catch (PdfException)
        {
            return false;
        }
    }

    private static void PlanAnnotations(PdfDocument document, List<PdfOptimizationAction> actions, HashSet<string> subtypes, PdfOptimizationActionKind kind, string description)
    {
        ForEachPage(document, (page, index) =>
        {
            foreach (var annotation in page.Annotations)
            {
                if (!subtypes.Contains(annotation.Subtype))
                    continue;

                var text = annotation.Subtype == "Popup" ? "pop-up" : $"{description} ({annotation.Subtype})";
                actions.Add(new PdfOptimizationAction(kind, $"Remove a {text} annotation of the page {index + 1}", removals => removals.Remove(page, annotation), index, annotation.Reference?.ObjectNumber));
            }
        });
    }

    private static bool RemoveFormFields(PdfDocument document, AnnotationRemovalBatch removals)
    {
        if (!document.Catalog.Remove(AcroFormName))
            return false;

        foreach (var page in document.Pages)
        {
            foreach (var annotation in page.Annotations.Where(annotation => annotation.Subtype == "Widget").ToList())
            {
                removals.Remove(page, annotation);
            }
        }

        return true;
    }

    /// <summary>
    /// Plans the removal of the resources the pages do not use. A dictionary of resources (<c>/Font</c>, <c>/XObject</c>...)
    /// is pruned only when it belongs to the resources of pages alone: a dictionary shared with a form, a pattern or an
    /// annotation is kept as it is. The names it keeps are those the content of any of its pages uses.
    /// </summary>
    private static void PlanUnusedResources(PdfDocument document, ObjectGraph graph, List<PdfOptimizationAction> actions)
    {
        var used = new Dictionary<PdfDictionary, (HashSet<PdfName> Names, PdfName Category, List<int> Pages, bool Unknown)>(ReferenceEqualityComparer.Instance);
        var pageResources = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        ForEachPage(document, (page, index) =>
        {
            if (page.Resources is not { } resources)
                return;

            pageResources.Add(resources);
            var names = new HashSet<(PdfName Category, PdfName Name)>();
            bool known;
            try
            {
                known = ContentResourceUsage.TryCollect(page.GetContentData(), resources, names);
            }
            catch (PdfException)
            {
                known = false;
            }

            foreach (var (category, value) in resources)
            {
                if (resources.GetResolved(category) is not PdfDictionary dictionary)
                    continue;

                if (!used.TryGetValue(dictionary, out var entry))
                {
                    entry = ([], category, [], false);
                }

                entry.Pages.Add(index);
                entry.Unknown |= !known || entry.Category != category;
                entry.Names.UnionWith(names.Where(name => name.Category == category).Select(name => name.Name));
                used[dictionary] = entry;
            }
        });

        foreach (var (dictionary, entry) in used)
        {
            if (entry.Unknown || !IsOwnedByPages(dictionary, pageResources, graph))
                continue;

            var pages = string.Join(", ", entry.Pages.Select(page => (page + 1).ToString(CultureInfo.InvariantCulture)));
            foreach (var name in dictionary.Keys.ToList())
            {
                if (entry.Names.Contains(name))
                    continue;

                var category = entry.Category.Value;
                actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.PruneUnusedResource, $"Remove the unused {category} resource /{name.Value} (pages {pages})", () => dictionary.Remove(name), entry.Pages[0], (dictionary[name] as PdfReference)?.ObjectNumber, name.Value));
            }
        }
    }

    /// <summary>Gets a value indicating whether a dictionary of resources is held by the resources of pages only, whose own holders are pages or nodes of the page tree.</summary>
    private static bool IsOwnedByPages(PdfDictionary dictionary, HashSet<PdfObject> pageResources, ObjectGraph graph)
    {
        var containers = graph.GetContainers(dictionary);
        if (containers.Count == 0)
            return false;

        foreach (var container in containers)
        {
            if (!pageResources.Contains(container))
                return false;

            foreach (var owner in graph.GetContainers(container))
            {
                if (owner is not PdfDictionary node || !(node.IsType(PdfNames.Page) || node.IsType(PdfNames.Pages)))
                    return false;
            }
        }

        return true;
    }

    private static void PlanImages(PdfDocument document, double? maxResolution, double maxMaskResolution, List<PdfOptimizationAction> actions)
    {
        // The lowest resolution of each axis among the placements, the one of the largest placement: an image resampled
        // for a smaller one would be below the requested resolution in the larger one
        var images = new Dictionary<PdfReference, (PdfImageOccurrence Occurrence, double Horizontal, double Vertical)>();

        // The soft masks have their own resolution: a mask with the shape of a text is often sharper than its image
        var masks = new Dictionary<PdfReference, (PdfStream Mask, double Horizontal, double Vertical)>();
        var unmeasured = new UnmeasuredImages();
        foreach (var page in document.Pages)
        {
            IReadOnlyList<PdfImageOccurrence> occurrences;
            try
            {
                occurrences = page.GetImages();
                unmeasured.AddPage(page, isMeasured: true);
            }
            catch (PdfException)
            {
                // The placements of the images of the page are not all known: none of its images is resampled
                unmeasured.AddPage(page, isMeasured: false);
                continue;
            }

            foreach (var occurrence in occurrences)
            {
                if (occurrence.IsInline || occurrence.Reference is not { } reference)
                    continue;

                // The lengths of the sides of the unit square of the image on the page, in points (8.9.4)
                var matrix = occurrence.Matrix;
                var width = Math.Sqrt((matrix.A * matrix.A) + (matrix.B * matrix.B)) * page.UserUnit;
                var height = Math.Sqrt((matrix.C * matrix.C) + (matrix.D * matrix.D)) * page.UserUnit;
                if (width <= 0 || height <= 0 || !double.IsFinite(width) || !double.IsFinite(height))
                    continue;

                Add(images, reference, occurrence, occurrence.Width, occurrence.Height);
                if (GetSoftMask(occurrence) is var (maskReference, mask))
                {
                    Add(masks, maskReference, mask, GetLength(mask, PdfNames.Width), GetLength(mask, PdfNames.Height));
                }

                void Add<T>(Dictionary<PdfReference, (T Image, double Horizontal, double Vertical)> list, PdfReference key, T image, int pixelWidth, int pixelHeight)
                {
                    var horizontal = pixelWidth * 72 / width;
                    var vertical = pixelHeight * 72 / height;
                    list[key] = list.TryGetValue(key, out var current)
                        ? (current.Image, Math.Min(current.Horizontal, horizontal), Math.Min(current.Vertical, vertical))
                        : (image, horizontal, vertical);
                }
            }
        }

        foreach (var (reference, (occurrence, horizontal, vertical)) in images.OrderBy(item => item.Key.ObjectNumber))
        {
            if (unmeasured.Contains(occurrence.Dictionary))
                continue;

            var pageIndex = document.Pages.IndexOf(occurrence.Page);
            var softMask = GetSoftMask(occurrence);

            // The samples of an image whose mask has a matte color were blended with it (11.6.5.3): they need each other
            var hasMatte = softMask is var (_, matteMask) && matteMask.Dictionary.ContainsKey(MatteName);
            if (maxResolution is { } resolution && !masks.ContainsKey(reference) && CanResample(occurrence))
            {
                var name = hasMatte ? $"image {reference.ObjectNumber} and its soft mask {softMask!.Value.Reference.ObjectNumber}" : $"image {reference.ObjectNumber}";
                Plan(name, occurrence.Width, occurrence.Height, horizontal, vertical, resolution, reference, pageIndex, (width, height) => Resample(document, reference, occurrence, keepSoftMask: !hasMatte, width, height));
            }

            // A mask that several images share is planned once
            if (softMask is var (maskReference, mask) && !hasMatte && !images.ContainsKey(maskReference) && !unmeasured.Contains(mask.Dictionary) && CanResampleMask(mask) && masks.Remove(maskReference, out var placement))
            {
                Plan($"soft mask {maskReference.ObjectNumber} of the image {reference.ObjectNumber}", GetLength(mask, PdfNames.Width), GetLength(mask, PdfNames.Height), placement.Horizontal, placement.Vertical, maxMaskResolution, maskReference, pageIndex, (width, height) => ResampleMask(document, maskReference, mask, width, height));
            }
        }

        void Plan(string name, int width, int height, double horizontal, double vertical, double resolution, PdfReference reference, int pageIndex, Func<int, int, bool> resample)
        {
            var newWidth = GetNewLength(width, horizontal, resolution);
            var newHeight = GetNewLength(height, vertical, resolution);
            if (newWidth >= width && newHeight >= height)
                return;

            var description = string.Create(CultureInfo.InvariantCulture, $"Resample the {name} from {Math.Max(horizontal, vertical):0} to {resolution:0} ppi ({width} x {height} to {newWidth} x {newHeight} pixels)");
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.DownsampleImage, description, () => resample(newWidth, newHeight), pageIndex, reference.ObjectNumber));
        }

        static int GetNewLength(int length, double resolution, double maxResolution)
        {
            if (resolution <= maxResolution * 1.01)
                return length;

            return Math.Max(1, (int)Math.Round(length * maxResolution / resolution, MidpointRounding.AwayFromZero));
        }

        static int GetLength(PdfStream image, PdfName key) => (int)Math.Clamp(image.Dictionary.GetInteger(key, 0), 0, int.MaxValue);
    }

    /// <summary>Gets the soft mask of an image (11.6.5.3), or <see langword="null"/> when it has none.</summary>
    private static (PdfReference Reference, PdfStream Mask)? GetSoftMask(PdfImageOccurrence occurrence)
    {
        // The mask that is in the data of a JPEG 2000 image replaces the one of the dictionary
        if (occurrence.IsImageMask || occurrence.Dictionary.GetInteger(SMaskInDataName) != 0)
            return null;

        return occurrence.Dictionary[PdfNames.SMask] is PdfReference reference && occurrence.SoftMask is { } mask ? (reference, mask) : null;
    }

    private static bool CanResampleMask(PdfStream mask)
    {
        var dictionary = mask.Dictionary;
        return dictionary.GetInteger(PdfNames.BitsPerComponent, 0) == 8
            && dictionary.GetResolved(PdfNames.ColorSpace) is PdfName { Value: "DeviceGray" or "G" }
            && !dictionary.ContainsKey(MaskName) && !dictionary.ContainsKey(PdfNames.SMask) && !dictionary.ContainsKey(DecodeName) && !dictionary.ContainsKey(ImageMaskName) && !dictionary.ContainsKey(MatteName)
            && CanDecode(mask.Filters);
    }

    private static bool CanDecode(IReadOnlyList<PdfName> filters)
    {
        foreach (var filter in filters)
        {
            if (filter.Value is not ("FlateDecode" or "Fl" or "DCTDecode" or "DCT" or "LZWDecode" or "LZW"))
                return false;
        }

        return true;
    }

    private static bool CanResample(PdfImageOccurrence occurrence)
    {
        var dictionary = occurrence.Dictionary;
        if (occurrence.BitsPerComponent != 8 || occurrence.IsImageMask || dictionary.ContainsKey(MaskName) || dictionary.ContainsKey(DecodeName) || dictionary.ContainsKey(ImageMaskName) || dictionary.GetInteger(SMaskInDataName) != 0 || !CanDecode(occurrence.Filters))
            return false;

        return occurrence.ColorSpace switch
        {
            PdfName name => name.Value is "DeviceRGB" or "DeviceGray" or "RGB" or "G",
            PdfArray { Count: 2 } array when array.GetResolved(0) is PdfName { Value: "ICCBased" } && array.TryGetResolved<PdfStream>(1, out var profile) => profile.Dictionary.GetInteger(PdfNames.N) is 1 or 3,
            _ => false,
        };
    }

    /// <summary>Resamples an image: without its soft mask, which it keeps, or with it.</summary>
    private static bool Resample(PdfDocument document, PdfReference reference, PdfImageOccurrence occurrence, bool keepSoftMask, int width, int height)
    {
        var isGray = occurrence.ColorSpace is PdfName { Value: "DeviceGray" or "G" } || (occurrence.ColorSpace is PdfArray array && array.TryGetResolved<PdfStream>(1, out var profile) && profile.Dictionary.GetInteger(PdfNames.N) == 1);
        return Resample(document, reference, occurrence.Dictionary, () => keepSoftMask ? occurrence.DecodeWithoutSoftMask() : occurrence.Decode(), isGray, keepSoftMask, width, height);
    }

    private static bool ResampleMask(PdfDocument document, PdfReference reference, PdfStream mask, int width, int height)
        => Resample(document, reference, mask.Dictionary, () => PdfImageOccurrence.DecodeStream(mask, resources: null), isGray: true, keepSoftMask: false, width, height);

    private static bool Resample(PdfDocument document, PdfReference reference, PdfDictionary dictionary, Func<Image<Rgba32>?> decode, bool isGray, bool keepSoftMask, int width, int height)
    {
        // The image can have been replaced since the plan was created
        if (document.Objects.Resolve(reference) is not PdfStream original || !ReferenceEquals(original.Dictionary, dictionary))
            return false;

        Image<Rgba32>? decoded;
        try
        {
            decoded = decode();
        }
        catch (PdfException)
        {
            return false;
        }

        if (decoded is null)
            return false;

        using (decoded)
        {
            decoded.Resize(new ResizeOptions(width, height) { Mode = ResizeMode.Stretch });
            using var gray = isGray && !HasTransparency(decoded) ? decoded.CloneAs<Gray8>() : null;
            Image source = gray ?? (Image)decoded;
            var isJpeg = original.Filters.Any(filter => filter.Value is "DCTDecode" or "DCT");
            var image = isJpeg ? PdfImage.FromImageAsJpeg(source) : PdfImage.FromImage(source);
            var created = image.GetReference(document);
            var stream = (PdfStream)document.Objects.Resolve(created);
            foreach (var key in KeptImageEntries)
            {
                if (original.Dictionary[key] is { } value)
                {
                    stream.Dictionary[key] = value;
                }
            }

            if (keepSoftMask && original.Dictionary[PdfNames.SMask] is { } softMask)
            {
                stream.Dictionary[PdfNames.SMask] = softMask;
            }

            document.Objects.Remove(created);
            document.Objects.Set(reference, stream);
        }

        return true;
    }

    private static bool HasTransparency(Image<Rgba32> image)
    {
        var result = false;
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (ref readonly var pixel in rows.GetRowSpan(y))
                {
                    if (pixel.A != 255)
                    {
                        result = true;
                        return;
                    }
                }
            }
        });
        return result;
    }

    private static void PlanCompression(ObjectGraph graph, List<PdfOptimizationAction> actions)
    {
        foreach (var (stream, reference) in graph.Streams)
        {
            var dictionary = stream.Dictionary;
            if (dictionary.ContainsKey(PdfNames.Filter) || dictionary.ContainsKey(PdfNames.DecodeParms) || dictionary.IsType(PdfNames.Metadata) || dictionary.IsType(XRefName) || dictionary.IsType(ObjStmName))
                continue;

            int length;
            try
            {
                length = stream.EncodedData.Length;
            }
            catch (PdfException)
            {
                continue;
            }

            if (length < MinCompressedLength)
                continue;

            var name = reference is null ? "a direct stream" : $"the stream {reference.ObjectNumber}";
            actions.Add(new PdfOptimizationAction(PdfOptimizationActionKind.CompressStream, $"Compress {name} ({length} bytes) with FlateDecode", () =>
            {
                if (stream.Dictionary.ContainsKey(PdfNames.Filter))
                    return false;

                var data = stream.EncodedData.Span;
                var compressed = FlateFilter.Encode(data);
                if (compressed.Length >= data.Length)
                    return false;

                stream.SetEncodedData(compressed, PdfNames.FlateDecode);
                return true;
            }, objectNumber: reference?.ObjectNumber));
        }
    }

    /// <summary>Removes the indirect objects that cannot be reached from the trailer; the object streams and the cross-reference streams of the file, which hold its other objects, are kept.</summary>
    private static bool PruneUnreachableObjects(PdfDocument document)
    {
        var graph = ObjectGraph.Build(document);
        var removed = false;
        foreach (var reference in document.Objects.GetReferences().ToList())
        {
            if (graph.ReachedObjectNumbers.Contains(reference.ObjectNumber))
                continue;

            PdfObject value;
            try
            {
                value = document.Objects.Resolve(reference);
            }
            catch (PdfException)
            {
                continue;
            }

            var dictionary = value switch
            {
                PdfStream stream => stream.Dictionary,
                PdfDictionary d => d,
                _ => null,
            };
            if (dictionary is not null && (dictionary.IsType(ObjStmName) || dictionary.IsType(XRefName) || dictionary.ContainsKey(LinearizedName)))
                continue;

            removed |= document.Objects.Remove(reference);
        }

        return removed;
    }
}
