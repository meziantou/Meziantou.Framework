using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Conformance;

/// <summary>
/// The checks of PDF/A on the output intents, the actions, the annotations, the interactive form and the device color
/// spaces. The rules are those of ISO 19005 as the validation profiles of veraPDF test them.
/// </summary>
internal static partial class ConformanceWriter
{
    private const int MaxDepth = 32;

    private static readonly PdfName OutputIntentName = PdfName.Create("OutputIntent");
    private static readonly PdfName PdfAOutputIntentName = PdfName.Create("GTS_PDFA1");
    private static readonly PdfName OutputConditionIdentifierName = PdfName.Create("OutputConditionIdentifier");
    private static readonly PdfName OutputConditionName = PdfName.Create("OutputCondition");
    private static readonly PdfName RegistryNameName = PdfName.Create("RegistryName");
    private static readonly PdfName InfoName = PdfName.Create("Info");
    private static readonly PdfName DestOutputProfileName = PdfName.Create("DestOutputProfile");
    private static readonly PdfName AdditionalActionsName = PdfName.Create("AA");
    private static readonly PdfName OpenActionName = PdfName.Create("OpenAction");
    private static readonly PdfName JavaScriptName = PdfName.Create("JavaScript");
    private static readonly PdfName TemplatesName = PdfName.Create("Templates");
    private static readonly PdfName FieldsName = PdfName.Create("Fields");
    private static readonly PdfName FieldTypeName = PdfName.Create("FT");
    private static readonly PdfName FieldNameName = PdfName.Create("T");
    private static readonly PdfName DefaultAppearanceName = PdfName.Create("DA");
    private static readonly PdfName DefaultResourcesName = PdfName.Create("DR");
    private static readonly PdfName NeedAppearancesName = PdfName.Create("NeedAppearances");
    private static readonly PdfName InteriorColorName = PdfName.Create("IC");
    private static readonly PdfName PatternTypeName = PdfName.Create("PatternType");
    private static readonly PdfName DefaultRgbName = PdfName.Create("DefaultRGB");
    private static readonly PdfName DefaultCmykName = PdfName.Create("DefaultCMYK");
    private static readonly PdfName InlineImageMaskName = PdfName.Create("IM");
    private static readonly PdfName OCGsName = PdfName.Create("OCGs");
    private static readonly PdfName OrderName = PdfName.Create("Order");
    private static readonly PdfName Subtype2Name = PdfName.Create("Subtype2");
    private static readonly PdfName[] ExternalDataNames = [PdfNames.F, PdfName.Create("FFilter"), PdfName.Create("FDecodeParms")];
    private static readonly PdfName[] ForbiddenImageEntries = [PdfName.Create("Alternates"), PdfName.Create("OPI")];
    private static readonly PdfName[] ForbiddenFormEntries = [PdfName.Create("Ref"), PdfName.Create("PS"), PdfName.Create("OPI")];

    /// <summary>
    /// Checks the output intents the document already has (ISO 19005-2, 6.2.3; ISO 19005-4, 6.2.3): they share one
    /// profile, of a printer or a monitor, in gray, RGB or CMYK, of version 2 for PDF/A-1 and below 5 for the other parts.
    /// </summary>
    /// <returns>The color space of the profile of the PDF/A output intent (<c>RGB </c>, <c>CMYK</c> or <c>GRAY</c>).</returns>
    private static string CheckOutputIntents(PdfDocument document, int part, List<string> errors)
    {
        const string Srgb = "RGB ";
        if (document.Catalog.Get<PdfArray>(OutputIntentsName) is not { } intents)
            return Srgb;

        PdfObject? first = null;
        var pdfAIntents = 0;
        foreach (var item in intents)
        {
            if (PdfReference.ResolveIfReference(item) is not PdfDictionary intent)
                continue;

            if (IsPdfAOutputIntent(intent))
            {
                pdfAIntents++;
                if (intent[DestOutputProfileName] is null)
                {
                    errors.Add("The PDF/A output intent needs a profile (DestOutputProfile)");
                }
            }

            if (intent[DestOutputProfileName] is not { } profile)
                continue;

            if (first is null)
            {
                first = profile;
            }
            else if (!IsSameObject(first, profile))
            {
                errors.Add($"PDF/A-{part} needs the same profile for every output intent (ISO 19005-{part}, {(part == 1 ? "6.2.2" : "6.2.3")}): the output intents of the document have different profiles");
            }
        }

        if (part == 4 && pdfAIntents > 1)
        {
            errors.Add("PDF/A-4 allows one PDF/A output intent (ISO 19005-4, 6.2.3)");
        }

        // Without a profile, the save adds the sRGB output intent
        if (Resolve(first) is not PdfStream stream)
            return Srgb;

        byte[] data;
        try
        {
            data = stream.GetDecodedData();
        }
        catch (PdfException)
        {
            errors.Add("The profile of the output intents cannot be decoded");
            return Srgb;
        }

        if (!IsValidIccProfile(data, out var profileError))
        {
            errors.Add("The profile of the output intents is not a valid ICC profile: " + profileError);
            if (data.Length < 20)
                return Srgb;
        }

        var deviceClass = Encoding.Latin1.GetString(data, 12, 4);
        var colorSpace = Encoding.Latin1.GetString(data, 16, 4);
        if (deviceClass is not ("prtr" or "mntr") || colorSpace is not ("RGB " or "CMYK" or "GRAY"))
        {
            errors.Add($"PDF/A needs an output profile of a printer or a monitor in gray, RGB or CMYK: the profile of the output intents is a '{deviceClass.TrimEnd()}' profile in '{colorSpace.TrimEnd()}'");
        }

        // A profile of another version (0, 1 or 3 do not exist) is not one a renderer reads: its tags are not validated
        if (part == 1 ? data[8] is not 2 : data[8] is not (2 or 4))
        {
            errors.Add(part == 1
                ? $"PDF/A-1 needs an output profile of version 2 (PDF 1.4): the profile of the output intents is of version {data[8]}"
                : $"PDF/A-{part} needs an output profile of version 2 or 4: the profile of the output intents is of version {data[8]}");
        }

        return colorSpace;
    }

    /// <summary>
    /// Validates an ICC profile as a whole: its header, its size, its tag table, and the tags that give a meaning to its
    /// colors, as a renderer reads them. A valid profile Imaging does not support is valid.
    /// </summary>
    private static bool IsValidIccProfile(ReadOnlySpan<byte> data, [NotNullWhen(false)] out string? error)
    {
        error = null;
        try
        {
            _ = IccColorTransform.Create(new IccProfile(new MetadataBlob(data)), IccProfile.Srgb);
        }
        catch (UnsupportedImageFeatureException)
        {
        }
        catch (ImageException ex)
        {
            error = ex.Message;
        }

        return error is null;
    }

    /// <summary>Resolves a value that may be missing.</summary>
    private static PdfObject? Resolve(PdfObject? value) => value is null ? null : PdfReference.ResolveIfReference(value);

    private static bool IsPdfAOutputIntent(PdfDictionary intent) => intent.GetName(PdfNames.S) == PdfAOutputIntentName;

    /// <summary>Gets the first output intent that has a profile, and the profile as it is written in the intent (a reference).</summary>
    private static (PdfDictionary Intent, PdfObject Value)? FindOutputProfile(PdfDocument document)
    {
        if (document.Catalog.Get<PdfArray>(OutputIntentsName) is not { } intents)
            return null;

        foreach (var item in intents)
        {
            if (PdfReference.ResolveIfReference(item) is PdfDictionary intent && intent[DestOutputProfileName] is { } value)
                return (intent, value);
        }

        return null;
    }

    private static bool IsSameObject(PdfObject left, PdfObject right) => (left, right) switch
    {
        (PdfReference a, PdfReference b) => a.ObjectNumber == b.ObjectNumber && a.Generation == b.Generation,
        _ => ReferenceEquals(PdfReference.ResolveIfReference(left), PdfReference.ResolveIfReference(right)),
    };

    /// <summary>
    /// Gets the types of actions a conformance level allows (ISO 19005-1, 6.6.1; ISO 19005-2, 6.5.1; ISO 19005-4,
    /// 6.6.1): PDF/A-4 allows the JavaScript actions, and PDF/A-4e the SetOCGState and GoTo3DView actions of its 3D
    /// content (ISO 19005-4, Annex B).
    /// </summary>
    private static string[] GetAllowedActions(PdfAConformance conformance) => PdfALevel.GetPart(conformance) switch
    {
        1 => ["GoTo", "GoToR", "Thread", "URI", "Named", "SubmitForm"],
        2 or 3 => ["GoTo", "GoToR", "GoToE", "Thread", "URI", "Named", "SubmitForm"],
        _ when conformance == PdfAConformance.PdfA4E => ["GoTo", "GoToR", "GoToE", "Thread", "URI", "Named", "SubmitForm", "JavaScript", "RichMediaExecute", "GoToDp", "SetOCGState", "GoTo3DView"],
        _ => ["GoTo", "GoToR", "GoToE", "Thread", "URI", "Named", "SubmitForm", "JavaScript", "RichMediaExecute", "GoToDp"],
    };

    /// <summary>Gets a value indicating whether PDF/A-4 allows a trigger of the additional actions of an annotation that is not a widget (ISO 19005-4, 6.6.3): the cursor and the focus.</summary>
    private static bool IsAllowedPdfA4Trigger(PdfName trigger) => trigger.Value is "E" or "X" or "D" or "U" or "Fo" or "Bl";

    /// <summary>
    /// Checks the actions (ISO 19005-1, 6.6; ISO 19005-2, 6.5 and 6.4.1; ISO 19005-4, 6.6 and 6.4.1): the types of
    /// actions each part allows, the four named actions of navigation, no action on the widgets, and no additional
    /// actions on the catalog, the pages, the fields and the widgets (PDF/A-4: only those of the annotations, which do
    /// not run on their own).
    /// </summary>
    private static void CheckActions(PdfDocument document, PdfAConformance conformance, List<string> errors)
    {
        var part = PdfALevel.GetPart(conformance);
        var allowed = GetAllowedActions(conformance);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject?>();

        // Checks an action and all the ones that follow it, whatever the length of the chain
        void CheckAction(PdfObject? value, string where)
        {
            pending.Push(value);
            while (pending.TryPop(out var item))
            {
                CheckActionItem(item, where);
            }
        }

        void CheckActionItem(PdfObject? value, string where)
        {
            switch (Resolve(value))
            {
                case PdfDictionary action when visited.Add(action):
                    if (action.GetName(PdfNames.S)?.Value is { } type)
                    {
                        if (!allowed.Contains(type, StringComparer.Ordinal))
                        {
                            errors.Add($"PDF/A-{part} does not allow the {type} actions: {where} has one");
                        }
                        else if (type == "Named" && action.GetName(PdfNames.N)?.Value is var name && name is not ("NextPage" or "PrevPage" or "FirstPage" or "LastPage"))
                        {
                            errors.Add($"PDF/A-{part} allows the NextPage, PrevPage, FirstPage and LastPage named actions only: {where} has the {name} named action");
                        }
                    }

                    pending.Push(action[PdfNames.Next]);
                    break;
                case PdfArray actions when visited.Add(actions):
                    for (var i = actions.Count - 1; i >= 0; i--)
                    {
                        pending.Push(actions[i]);
                    }

                    break;
            }
        }

        // The additional actions of the fields and the widgets follow the rules of the interactive forms
        void CheckAdditionalActions(PdfDictionary owner, string where, bool isFormField)
        {
            if (owner.GetResolved(AdditionalActionsName) is not PdfDictionary additionalActions)
                return;

            if (part == 4)
            {
                // ISO 19005-4, 6.6.3: the triggers of the annotations only (cursor and focus)
                if (!isFormField && additionalActions.Any(entry => !IsAllowedPdfA4Trigger(entry.Key)))
                {
                    errors.Add($"PDF/A-4 allows the E, X, D, U, Fo and Bl additional actions only: {where} has others (AA)");
                }
            }
            else
            {
                errors.Add($"PDF/A-{part} does not allow additional actions: {where} has some (AA)");
            }

            foreach (var (_, action) in additionalActions)
            {
                CheckAction(action, where);
            }
        }

        var catalog = document.Catalog;
        CheckAction(catalog.GetResolved(OpenActionName) as PdfDictionary, "the document (OpenAction)");
        CheckAdditionalActions(catalog, "the document", isFormField: false);
        if (catalog.Get<PdfDictionary>(PdfNames.Names)?.Get<PdfDictionary>(JavaScriptName) is { } scripts)
        {
            foreach (var action in EnumerateNameTreeValues(scripts))
            {
                CheckAction(action, "the JavaScript of the document");
            }
        }

        var pageNumber = 0;
        foreach (var page in document.Pages)
        {
            pageNumber++;
            CheckAdditionalActions(page.Dictionary, $"page {pageNumber}", isFormField: false);
            foreach (var annotation in page.Annotations)
            {
                var where = $"a {annotation.Subtype} annotation of page {pageNumber}";
                var isWidget = annotation.Subtype == "Widget";
                if (isWidget && annotation.Dictionary.ContainsKey(PdfNames.A))
                {
                    errors.Add($"PDF/A-{part} does not allow the actions of the widget annotations: {where} has one (A)");
                }

                CheckAction(annotation.Dictionary[PdfNames.A], where);
                CheckAdditionalActions(annotation.Dictionary, where, isFormField: isWidget);
            }
        }

        foreach (var template in EnumerateTemplatePages(document))
        {
            CheckAdditionalActions(template, "a template page", isFormField: false);
            foreach (var annotation in EnumerateAnnotations(template))
            {
                var subtype = annotation.GetName(PdfNames.Subtype)?.Value;
                var where = $"a {subtype} annotation of a template page";
                var isWidget = subtype == "Widget";
                if (isWidget && annotation.ContainsKey(PdfNames.A))
                {
                    errors.Add($"PDF/A-{part} does not allow the actions of the widget annotations: {where} has one (A)");
                }

                CheckAction(annotation[PdfNames.A], where);
                CheckAdditionalActions(annotation, where, isFormField: isWidget);
            }
        }

        foreach (var (item, title) in EnumerateOutlineItems(document))
        {
            CheckAction(item[PdfNames.A], $"the outline item '{title}'");
        }

        foreach (var field in EnumerateFields(document))
        {
            if (field.GetName(PdfNames.Subtype)?.Value == "Widget")
                continue;

            var where = $"the form field '{field.GetText(FieldNameName)}'";
            CheckAction(field[PdfNames.A], where);
            CheckAdditionalActions(field, where, isFormField: true);
        }
    }

    /// <summary>
    /// Checks the annotations (ISO 19005-1, 6.5.3; ISO 19005-2, 6.3.3; ISO 19005-4, 6.3.3): an appearance for every
    /// annotation from PDF/A-2 (except the popups, the links, the projections of PDF/A-4 and the annotations without
    /// size), no hidden annotation, only the normal appearance, a stream (a dictionary of states for the buttons), and, for PDF/A-1, colors
    /// only with an RGB output intent. The annotations are of the types the part allows (ISO 19005-1, 6.5.2;
    /// ISO 19005-2, 6.3.1; ISO 19005-4, 6.3.1).
    /// </summary>
    private static void CheckAnnotations(PdfDocument document, int part, string outputColorSpace, List<string> errors)
    {
        var clause = part == 1 ? "6.5.3" : "6.3.3";
        var pageNumber = 0;
        foreach (var page in document.Pages)
        {
            pageNumber++;
            foreach (var annotation in page.Annotations)
            {
                var dictionary = annotation.Dictionary;
                var subtype = annotation.Subtype;
                if (!IsAllowedAnnotation(subtype, document.PdfAConformance))
                {
                    errors.Add($"PDF/A-{part} does not allow the {subtype} annotations (ISO 19005-{part}, {(part == 1 ? "6.5.2" : "6.3.1")})");
                    continue;
                }

                // An annotation without size shows nothing, such as the widget of an invisible signature: the save clears its flags
                if (IsHidden(dictionary) && !HasNoSize(dictionary))
                {
                    errors.Add($"PDF/A-{part} does not allow the hidden annotations (the Hidden and NoView flags, ISO 19005-{part}, {(part == 1 ? "6.5.3" : "6.3.2")}): the {subtype} annotation of page {pageNumber} is hidden (remove it or show it)");
                }

                if (part == 1 && outputColorSpace != "RGB " && (dictionary.ContainsKey(PdfNames.C) || dictionary.ContainsKey(InteriorColorName)))
                {
                    errors.Add($"PDF/A-1 allows the colors of the annotations (C and IC) only with an RGB output intent (ISO 19005-1, 6.5.3): the {subtype} annotation of page {pageNumber} has one");
                }

                if (dictionary.GetResolved(AppearanceName) is not PdfDictionary appearances)
                {
                    if (part > 1 && subtype is not ("Popup" or "Link") && !(part == 4 && subtype == "Projection") && !HasNoSize(dictionary))
                    {
                        errors.Add($"PDF/A-{part} needs the appearance of the annotations (AP, ISO 19005-{part}, 6.3.3): the {subtype} annotation of page {pageNumber} has none");
                    }

                    continue;
                }

                if (appearances.Any(entry => entry.Key != PdfNames.N))
                {
                    errors.Add($"PDF/A-{part} allows only the normal appearance of the annotations (the N entry of AP, ISO 19005-{part}, {clause})");
                }

                var normal = appearances.GetResolved(PdfNames.N);
                if (subtype == "Widget" && GetFieldType(dictionary) == "Btn")
                {
                    if (normal is not PdfDictionary)
                    {
                        errors.Add($"PDF/A-{part} needs the normal appearance of a button to be a dictionary of states (ISO 19005-{part}, {clause}): the button of page {pageNumber} has none");
                    }
                }
                else if (normal is not PdfStream)
                {
                    errors.Add($"PDF/A-{part} needs the normal appearance of an annotation to be a stream (ISO 19005-{part}, {clause}): the {subtype} annotation of page {pageNumber} has none");
                }
            }
        }
    }

    /// <summary>Gets a value indicating whether a conformance level allows the annotations of a type.</summary>
    private static bool IsAllowedAnnotation(string? subtype, PdfAConformance conformance)
    {
        var part = PdfALevel.GetPart(conformance);
        return subtype switch
        {
            "Text" or "Link" or "FreeText" or "Line" or "Square" or "Circle" or "Highlight" or "Underline" or "Squiggly" or "StrikeOut" or "Stamp" or "Ink" or "Popup" or "Widget" or "PrinterMark" or "TrapNet" => true,
            "Polygon" or "PolyLine" or "Caret" or "Watermark" or "Redact" => part > 1,

            // ISO 19005-4, 6.3.1: the file attachments are annotations of PDF/A-4f only
            "FileAttachment" => part is 2 or 3 || conformance == PdfAConformance.PdfA4F,
            "Projection" => part == 4,
            "3D" or "RichMedia" => conformance == PdfAConformance.PdfA4E,
            _ => false,
        };
    }

    private static bool HasNoSize(PdfDictionary annotation)
    {
        return annotation.GetResolved(PdfNames.Rect) is PdfArray { Count: 4 } rectangle
            && rectangle.GetNumber(0) == rectangle.GetNumber(2)
            && rectangle.GetNumber(1) == rectangle.GetNumber(3);
    }

    /// <summary>
    /// Checks the interactive form (ISO 19005-1, 6.9; ISO 19005-2, 6.4.1 and 6.4.2; ISO 19005-4, 6.4.1 and 6.4.2): the
    /// viewer does not generate the appearances of the fields, and the form is not a dynamic form.
    /// </summary>
    private static void CheckInteractiveForm(PdfDocument document, int part, List<string> errors)
    {
        if (document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)?.Get<PdfBoolean>(NeedAppearancesName)?.Value is true)
        {
            errors.Add($"PDF/A-{part} does not allow the NeedAppearances flag of the interactive form: the fields need appearances");
        }

        if (part > 1 && document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)?.ContainsKey(XfaName) is true)
        {
            errors.Add($"PDF/A-{part} does not allow the XFA forms (XFA, ISO 19005-{part}, 6.4.2)");
        }

        if (part > 1 && document.Catalog.ContainsKey(NeedsRenderingName))
        {
            errors.Add($"PDF/A-{part} does not allow the NeedsRendering entry of the catalog (ISO 19005-{part}, 6.4.2)");
        }
    }

    /// <summary>
    /// Checks the streams of the document (ISO 19005-1, 6.1.7, 6.1.10 and 6.2.4 to 6.2.7; ISO 19005-2, 6.1.7 and 6.2.9;
    /// ISO 19005-4, 6.1.6 and 6.2.8): their data is in the file and is not encoded with <c>LZWDecode</c> or <c>BrotliDecode</c>, nor with
    /// <c>JPXDecode</c> in PDF/A-1, and the XObjects have none of the entries PDF/A does not allow.
    /// </summary>
    private static void CheckStreams(PdfDocument document, int part, List<string> errors)
    {
        var streams = new List<PdfStream>();
        _ = GetReachableObjects(document, streams);
        foreach (var stream in streams)
        {
            var dictionary = stream.Dictionary;
            var what = dictionary.GetName(PdfNames.Subtype)?.Value switch
            {
                "Image" => "an image",
                "Form" => "a form",
                _ => "a stream",
            };
            foreach (var filter in stream.Filters)
            {
                if (filter == PdfNames.LZWDecode || filter == PdfNames.LZW)
                {
                    errors.Add($"PDF/A-{part} does not allow the LZWDecode filter ({what})");
                }
                else if (filter == PdfNames.BrotliDecode)
                {
                    errors.Add($"PDF/A-{part} does not allow the BrotliDecode filter, which is not in the PDF specification ({what})");
                }
                else if (part == 1 && filter == PdfNames.JPXDecode)
                {
                    errors.Add($"PDF/A-1 is based on PDF 1.4, which does not have the {filter.Value} filter ({what})");
                }
            }

            foreach (var key in ExternalDataNames)
            {
                if (dictionary.ContainsKey(key))
                {
                    errors.Add($"PDF/A-{part} does not allow the {key.Value} entry of the streams: their data is in the file ({what})");
                }
            }

            foreach (var key in GetForbiddenXObjectEntries(dictionary))
            {
                errors.Add($"PDF/A-{part} does not allow the {key.Value} entry of {what}");
            }

            switch (dictionary.GetName(PdfNames.Subtype)?.Value)
            {
                case "PS" when dictionary.GetName(PdfNames.Type) is null || dictionary.IsType(PdfNames.XObject):
                    errors.Add($"PDF/A-{part} does not allow the PostScript XObjects");
                    break;
                case "Image" when dictionary.Get<PdfBoolean>(PdfNames.Interpolate)?.Value is true:
                    errors.Add($"PDF/A-{part} does not allow the interpolation of images (Interpolate)");
                    break;
            }
        }
    }

    /// <summary>Gets the entries of a form or of an image that no part of PDF/A allows.</summary>
    private static IEnumerable<PdfName> GetForbiddenXObjectEntries(PdfDictionary dictionary)
    {
        switch (dictionary.GetName(PdfNames.Subtype)?.Value)
        {
            case "Image":
                return ForbiddenImageEntries.Where(dictionary.ContainsKey);
            case "Form":
                var keys = ForbiddenFormEntries.Where(dictionary.ContainsKey);
                return dictionary.GetName(Subtype2Name) == PSName ? keys.Append(Subtype2Name) : keys;
            default:
                return [];
        }
    }

    /// <summary>Checks that the graphics states have no transfer functions (ISO 19005-1, 6.2.8; ISO 19005-2 and ISO 19005-4, 6.2.5).</summary>
    private static void CheckTransferFunctions(PdfDocument document, int part, List<string> errors)
    {
        ForEachResources(document, resources =>
        {
            foreach (var (_, value) in resources.Get<PdfDictionary>(PdfNames.ExtGState) ?? [])
            {
                if (Resolve(value) is PdfDictionary state && (state.ContainsKey(TRName) || (state.GetResolved(TR2Name) is { } transfer && transfer is not PdfName { Value: "Default" })))
                {
                    errors.Add($"PDF/A-{part} does not allow transfer functions (TR and TR2 of a graphics state)");
                }
            }
        });
    }

    /// <summary>
    /// Checks the configurations of the optional content (ISO 19005-2, 6.9; ISO 19005-4, 6.10; ISO 14289-1, 7.10): no
    /// automatic states and, for PDF/A, every group in the order of a configuration that has one. The save names them.
    /// </summary>
    private static void CheckOptionalContent(PdfDocument document, int part, List<string> errors)
    {
        // PDF/A-1 does not allow optional content at all
        if (part == 1)
            return;

        var level = part > 0 ? "PDF/A-" + part.ToString(CultureInfo.InvariantCulture) : "PDF/UA";
        foreach (var configuration in GetOptionalContentConfigurations(document))
        {
            if (configuration.ContainsKey(ASName))
            {
                errors.Add($"{level} does not allow the automatic states of the optional content (the AS entry of a configuration)");
            }

            if (part > 0 && GetGroupsMissingFromOrder(document, configuration).Count > 0)
            {
                errors.Add($"{level} needs every optional content group in the Order entry of the configurations that have one");
            }
        }
    }

    /// <summary>Gets the configurations of the optional content, the default one first.</summary>
    private static List<PdfDictionary> GetOptionalContentConfigurations(PdfDocument document)
    {
        var result = new List<PdfDictionary>();
        if (document.Catalog.Get<PdfDictionary>(OCPropertiesName) is not { } properties)
            return result;

        if (properties.Get<PdfDictionary>(PdfNames.D) is { } defaultConfiguration)
        {
            result.Add(defaultConfiguration);
        }

        foreach (var item in properties.Get<PdfArray>(ConfigsName) ?? [])
        {
            if (PdfReference.ResolveIfReference(item) is PdfDictionary configuration && !result.Contains(configuration, ReferenceEqualityComparer.Instance))
            {
                result.Add(configuration);
            }
        }

        return result;
    }

    /// <summary>Gets the groups of the document that the order of a configuration does not have, when it has one.</summary>
    private static List<PdfReference> GetGroupsMissingFromOrder(PdfDocument document, PdfDictionary configuration)
    {
        if (configuration.Get<PdfArray>(OrderName) is not { } order || document.Catalog.Get<PdfDictionary>(OCPropertiesName)?.Get<PdfArray>(OCGsName) is not { } groups)
            return [];

        // The order has the groups, and nested arrays of groups
        var listed = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfArray>();
        pending.Push(order);
        while (pending.TryPop(out var array))
        {
            foreach (var item in array)
            {
                var value = PdfReference.ResolveIfReference(item);
                if (value is (PdfArray or PdfDictionary) && listed.Add(value) && value is PdfArray nested)
                {
                    pending.Push(nested);
                }
            }
        }

        return [.. groups.OfType<PdfReference>().Where(group => PdfReference.ResolveIfReference(group) is PdfDictionary dictionary && !listed.Contains(dictionary))];
    }

    /// <summary>Gives each configuration of the optional content a name of its own, when it has none or the name of another one.</summary>
    /// <returns><see langword="true"/> when a name changed.</returns>
    private static bool NameOptionalContentConfigurations(PdfDocument document)
    {
        var changed = false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var unnamed = new List<(PdfDictionary Configuration, string Name)>();
        var index = 0;

        // The names of the document first, so that they are not given to the configurations without one
        foreach (var configuration in GetOptionalContentConfigurations(document))
        {
            index++;
            var name = configuration.GetText(PdfNames.Name);
            if (string.IsNullOrWhiteSpace(name))
            {
                unnamed.Add((configuration, index == 1 ? "Default" : "Configuration " + index.ToString(CultureInfo.InvariantCulture)));
            }
            else if (!names.Add(name))
            {
                unnamed.Add((configuration, name));
            }
        }

        foreach (var (configuration, name) in unnamed)
        {
            var uniqueName = name;
            for (var i = 2; !names.Add(uniqueName); i++)
            {
                uniqueName = name + " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
            }

            configuration[PdfNames.Name] = PdfString.FromText(uniqueName);
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Gets the fonts of the default resources of the interactive form (<c>/DR</c>) that a viewer renders fields with:
    /// the fonts the default appearance (<c>/DA</c>) of the widgets without an appearance names, or of every widget when
    /// the form asks the viewer to generate the appearances (<c>/NeedAppearances</c>).
    /// </summary>
    private static List<PdfObject> GetFormFonts(PdfDocument document)
    {
        var result = new List<PdfObject>();
        if (document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm) is not { } form || form.Get<PdfDictionary>(DefaultResourcesName)?.Get<PdfDictionary>(PdfNames.Font) is not { } fonts)
            return result;

        var needAppearances = form.Get<PdfBoolean>(NeedAppearancesName)?.Value is true;
        foreach (var field in EnumerateFields(document))
        {
            // The widgets are the leaves of the tree of the fields
            if (field.ContainsKey(PdfNames.Kids))
                continue;

            if (!needAppearances && field.Get<PdfDictionary>(AppearanceName)?.ContainsKey(PdfNames.N) is true)
                continue;

            var defaultAppearance = GetInheritedText(field, DefaultAppearanceName) ?? form.GetText(DefaultAppearanceName);
            if (defaultAppearance is not null && GetFontName(defaultAppearance) is { } name && fonts[name] is { } font)
            {
                result.Add(font);
            }
        }

        return result;
    }

    /// <summary>Gets the font a default appearance selects with the <c>Tf</c> operator.</summary>
    private static PdfName? GetFontName(string defaultAppearance)
    {
        var reader = new ContentStreamReader(Encoding.Latin1.GetBytes(defaultAppearance));
        var operands = new List<PdfObject>();
        PdfName? result = null;
        while (reader.TryRead(operands, out var name))
        {
            if (name == "Tf" && operands is [PdfName font, ..])
            {
                result = font;
            }
        }

        return result;
    }

    private static string? GetFieldType(PdfDictionary field) => GetInherited(field, FieldTypeName) is PdfName type ? type.Value : null;

    private static string? GetInheritedText(PdfDictionary field, PdfName key) => GetInherited(field, key) is PdfString text ? text.ToText() : null;

    /// <summary>Gets an inheritable entry of a field (ISO 32000-2, 12.7.4.1): from the field or its ancestors.</summary>
    private static PdfObject? GetInherited(PdfDictionary field, PdfName key)
    {
        var current = field;
        for (var i = 0; i < MaxDepth && current is not null; i++)
        {
            if (current.GetResolved(key) is { } value)
                return value;

            current = current.GetResolved(PdfNames.Parent) as PdfDictionary;
        }

        return null;
    }

    /// <summary>Gets the dictionaries of the tree of the fields of the interactive form: the fields and their widgets.</summary>
    private static List<PdfDictionary> EnumerateFields(PdfDocument document)
    {
        var result = new List<PdfDictionary>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(PdfArray Fields, int Index)>();
        Push(document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)?.GetResolved(FieldsName));
        while (pending.TryPop(out var item))
        {
            if (item.Index >= item.Fields.Count)
                continue;

            pending.Push((item.Fields, item.Index + 1));
            if (item.Fields.GetResolved(item.Index) is PdfDictionary field && visited.Add(field))
            {
                result.Add(field);
                Push(field.GetResolved(PdfNames.Kids));
            }
        }

        return result;

        void Push(PdfObject? value)
        {
            if (value is PdfArray fields && visited.Add(fields))
            {
                pending.Push((fields, 0));
            }
        }
    }

    /// <summary>Gets the dictionaries of the outline items and their titles, as the catalog has them.</summary>
    private static List<(PdfDictionary Item, string? Title)> EnumerateOutlineItems(PdfDocument document)
    {
        var result = new List<(PdfDictionary, string?)>();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfDictionary>();
        Push(document.Catalog.Get<PdfDictionary>(PdfNames.Outlines)?.GetResolved(PdfNames.First));
        while (pending.TryPop(out var item))
        {
            if (!visited.Add(item))
                continue;

            result.Add((item, item.GetText(PdfNames.Title)));

            // The items under an item come before the one that follows it
            Push(item.GetResolved(PdfNames.Next));
            Push(item.GetResolved(PdfNames.First));
        }

        return result;

        void Push(PdfObject? value)
        {
            if (value is PdfDictionary item)
            {
                pending.Push(item);
            }
        }
    }

    /// <summary>Gets the values of a name tree (ISO 32000-2, 7.9.6).</summary>
    private static List<PdfObject> EnumerateNameTreeValues(PdfDictionary root)
    {
        var result = new List<PdfObject>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfDictionary>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!visited.Add(node))
                continue;

            if (node.GetResolved(PdfNames.Names) is PdfArray names && visited.Add(names))
            {
                for (var i = 1; i < names.Count; i += 2)
                {
                    result.Add(names[i]);
                }
            }

            if (node.GetResolved(PdfNames.Kids) is PdfArray kids && visited.Add(kids))
            {
                for (var i = kids.Count - 1; i >= 0; i--)
                {
                    if (kids.GetResolved(i) is PdfDictionary child)
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Gets the dictionaries of the named pages of the document that are not in its page tree: the template pages (ISO 32000-2, 12.7.7), and the pages of the <c>/Pages</c> name tree (7.7.4).</summary>
    private static List<PdfDictionary> EnumerateTemplatePages(PdfDocument document)
    {
        var result = new List<PdfDictionary>();
        if (document.Catalog.Get<PdfDictionary>(PdfNames.Names) is not { } names)
            return result;

        HashSet<PdfDictionary>? visited = null;
        foreach (var key in (ReadOnlySpan<PdfName>)[TemplatesName, PdfNames.Pages])
        {
            if (names.Get<PdfDictionary>(key) is not { } tree)
                continue;

            visited ??= new HashSet<PdfDictionary>(document.Pages.Select(page => page.Dictionary), ReferenceEqualityComparer.Instance);
            foreach (var value in EnumerateNameTreeValues(tree))
            {
                if (Resolve(value) is PdfDictionary page && visited.Add(page))
                {
                    result.Add(page);
                }
            }
        }

        return result;
    }

    /// <summary>Gets the dictionaries of the annotations of a page that is not in the page tree.</summary>
    private static List<PdfDictionary> EnumerateAnnotations(PdfDictionary page)
    {
        var result = new List<PdfDictionary>();
        if (page.GetResolved(PdfNames.Annots) is PdfArray annotations)
        {
            for (var i = 0; i < annotations.Count; i++)
            {
                if (annotations.GetResolved(i) is PdfDictionary annotation)
                {
                    result.Add(annotation);
                }
            }
        }

        return result;
    }

    /// <summary>Checks the use of the device color spaces: see <see cref="ContentUsage.CheckDeviceColorSpaces"/>.</summary>
    internal static void CheckDeviceColorSpaces(PdfDocument document, int part, string outputColorSpace, List<string> errors) => ContentUsage.Read(document).CheckDeviceColorSpaces(part, outputColorSpace, errors);

    /// <summary>
    /// Checks that the document information can be written to the XMP metadata, which PDF/A-1, PDF/A-2 and PDF/A-3
    /// need to agree with it: XML does not allow the control characters and the lone surrogates.
    /// </summary>
    private static void CheckInformationIsXmlText(PdfDocument document, int part, List<string> errors)
    {
        var information = document.Information;
        foreach (var (key, value) in new[] { ("Title", information.Title), ("Author", information.Author), ("Subject", information.Subject), ("Keywords", information.Keywords), ("Creator", information.Creator), ("Producer", information.Producer) })
        {
            if (value is not null && !ReferenceEquals(XmpPacketWriter.Sanitize(value), value))
            {
                errors.Add($"PDF/A-{part} needs the document information and the XMP metadata to agree: the {key} has a character that XML does not allow (a control character or a lone surrogate)");
            }
        }
    }
}
