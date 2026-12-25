using System.Globalization;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf.Metadata;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Conformance;

/// <summary>
/// Prepares a document for the conformance levels it claims when it is saved: PDF/A (ISO 19005-2, -3 and -4) and PDF/UA
/// (ISO 14289-1). The requirements the library can check are checked (encryption, embedded fonts, tagging, title and
/// language, actions, annotation appearances, device color spaces); the entries the levels need are written (output
/// intent, XMP identification, viewer preferences, the flags of the annotations).
/// </summary>
internal static partial class ConformanceWriter
{
    private const string PdfAIdNamespace = "http://www.aiim.org/pdfa/ns/id/";
    private const string PdfUAIdNamespace = "http://www.aiim.org/pdfua/ns/id/";

    private static readonly PdfName OutputIntentsName = PdfName.Create("OutputIntents");
    private static readonly PdfName ViewerPreferencesName = PdfName.Create("ViewerPreferences");
    private static readonly PdfName DisplayDocTitleName = PdfName.Create("DisplayDocTitle");
    private static readonly PdfName TabsName = PdfName.Create("Tabs");
    private static readonly PdfName OCPropertiesName = PdfName.Create("OCProperties");
    private static readonly PdfName AppearanceName = PdfName.Create("AP");
    private static readonly PdfName CaName = PdfName.Create("ca");
    private static readonly PdfName StrokeAlphaName = PdfName.Create("CA");
    private static readonly PdfName BMName = PdfName.Create("BM");
    private static readonly PdfName SoftMaskGroupName = PdfName.Create("G");
    private static readonly PdfName TRName = PdfName.Create("TR");
    private static readonly PdfName TR2Name = PdfName.Create("TR2");

    /// <summary>Checks the requirements of the conformance levels the document claims, without changing it.</summary>
    /// <returns>The requirements the document does not meet, without duplicates.</returns>
    public static List<string> Validate(PdfDocument document) => Validate(document, contentUsage: null);

    /// <summary>Checks the requirements of the conformance levels the document claims, without changing it.</summary>
    /// <param name="document">The document.</param>
    /// <param name="contentUsage">What the content streams use, when they were read since they last changed, or <see langword="null"/> to read them.</param>
    /// <returns>The requirements the document does not meet, without duplicates.</returns>
    private static List<string> Validate(PdfDocument document, ContentUsage? contentUsage)
    {
        var pdfA = document.PdfAConformance;
        var pdfUA = document.PdfUAConformance;
        var errors = new List<string>();
        if (pdfA == PdfAConformance.None && pdfUA == PdfUAConformance.None)
            return errors;

        var part = PdfALevel.GetPart(pdfA);
        if (pdfA != PdfAConformance.None && document.Encryption is not null)
        {
            errors.Add("PDF/A does not allow encryption");
        }

        foreach (var font in GetFontsNotEmbedded(document))
        {
            errors.Add($"The font '{font}' is not embedded: PDF/A and PDF/UA need the fonts embedded (use PdfFont.Load)");
        }

        if (pdfA != PdfAConformance.None)
        {
            var outputColorSpace = CheckOutputIntents(document, part, errors);
            CheckActions(document, pdfA, errors);
            CheckAnnotations(document, part, outputColorSpace, errors);
            CheckInteractiveForm(document, part, errors);
            CheckStreams(document, part, errors);
            contentUsage ??= ContentUsage.Read(document);
            contentUsage.CheckInlineImages(document, part, errors);
            CheckTransferFunctions(document, part, errors);
            contentUsage.CheckDeviceColorSpaces(part, outputColorSpace, errors);
            if (part is 1 or 2 or 3)
            {
                CheckInformationIsXmlText(document, part, errors);
            }
        }

        if ((PdfALevel.IsTagged(pdfA) || pdfUA != PdfUAConformance.None) && !document.StructureTree.Exists)
        {
            errors.Add("The conformance level needs a tagged document: add the elements of its structure (PdfDocument.StructureTree)");
        }

        if (pdfUA != PdfUAConformance.None)
        {
            if (!HasTitle(document))
            {
                errors.Add("PDF/UA needs the title of the document (PdfDocument.Information.Title)");
            }

            if (string.IsNullOrEmpty(document.Language))
            {
                errors.Add("PDF/UA needs the language of the document (PdfDocument.Language)");
            }
        }

        if (pdfUA == PdfUAConformance.PdfUA2)
        {
            if (part is 1 or 2 or 3)
            {
                errors.Add($"PDF/UA-2 is based on PDF 2.0: it cannot be combined with PDF/A-{part}, which is based on PDF {(part == 1 ? "1.4" : "1.7")} (use PDF/A-4)");
            }

            CheckPdfUA2(document, errors);
        }

        CheckOptionalContent(document, part, errors);
        CheckEmbeddedFiles(document, errors);
        if (part == 1)
        {
            CheckPdfA1(document, errors);
        }

        if (part is 1 or 2 or 3 && document.Version > PdfVersion.Pdf17)
        {
            errors.Add(part == 1
                ? $"PDF/A-1 is based on PDF 1.4: the version of the document is {document.Version}"
                : $"PDF/A-2 and PDF/A-3 are based on PDF 1.7: the version of the document is {document.Version}");
        }

        return [.. errors.Distinct(StringComparer.Ordinal)];
    }

    /// <exception cref="InvalidOperationException">The document does not meet a requirement of its conformance levels.</exception>
    public static void Apply(PdfDocument document, PdfSaveOptions options, bool incremental)
    {
        var pdfA = document.PdfAConformance;
        var pdfUA = document.PdfUAConformance;
        if (pdfA == PdfAConformance.None && pdfUA == PdfUAConformance.None)
            return;

        var part = PdfALevel.GetPart(pdfA);
        var errors = Validate(document);
        CheckFile(document, options.Version, incremental, errors);
        if (errors.Count > 0)
            throw new InvalidOperationException("The document does not conform to the levels it claims:\n" + string.Join('\n', errors));

        if (part == 4 || pdfUA == PdfUAConformance.PdfUA2)
        {
            // ISO 19005-4, 6.1.12: the version of the catalog, when there is one, is a version 2.x. The document is a PDF 2.0
            // document: a later version of the catalog (2.7) would be the version of the document when it is read back
            document.Version = PdfVersion.Pdf20;
            if (document.Catalog.ContainsKey(PdfNames.Version) && !HasPdf20CatalogVersion(document))
            {
                document.Catalog.Remove(PdfNames.Version);
            }

            // An incremental update keeps the header: the version of the catalog makes the file a PDF 2.0 file (PDF/UA-2)
            if (incremental && document.Reader is { } reader && reader.HeaderVersion < PdfVersion.Pdf20)
            {
                document.Catalog[PdfNames.Version] = PdfName.Create(PdfVersion.Pdf20.ToString());
            }
        }
        else if (part == 1)
        {
            // PDF/A-1 is PDF 1.4 (ISO 19005-1, 6.1.2): the writer writes a cross-reference table, without object streams
            document.Version = PdfVersion.Pdf14;
            document.Catalog.Remove(PdfNames.Version);
        }

        if (pdfA != PdfAConformance.None)
        {
            AddOutputIntent(document, part);
            SetAnnotationFlags(document);
        }

        // Every configuration of the optional content has a name (ISO 19005-2, 6.9; ISO 14289-1, 7.10)
        NameOptionalContentConfigurations(document);
        if (pdfUA != PdfUAConformance.None)
        {
            if (document.Catalog.GetResolved(ViewerPreferencesName) is not PdfDictionary preferences)
            {
                preferences = [];
                document.Catalog[ViewerPreferencesName] = preferences;
            }

            preferences[DisplayDocTitleName] = PdfBoolean.True;

            // The annotations of every page are in the order of the structure (ISO 14289-1, 7.18.3; ISO 14289-2, 8.9.3.3)
            foreach (var page in document.Pages)
            {
                if (page.Annotations.Count > 0)
                {
                    page.Dictionary[TabsName] = PdfNames.S;
                }
            }
        }

        if (pdfUA == PdfUAConformance.PdfUA2)
        {
            document.StructureTree.UsePdf2Namespace();
        }

        // The identification of the levels: the XMP metadata, built from the document information so that both agree
        var properties = new List<XmpProperty>();
        if (pdfA != PdfAConformance.None)
        {
            properties.Add(new XmpProperty("pdfaid", PdfAIdNamespace, "part", part.ToString(CultureInfo.InvariantCulture)));
            if (part == 4)
            {
                properties.Add(new XmpProperty("pdfaid", PdfAIdNamespace, "rev", "2020"));
            }

            if (PdfALevel.GetConformance(pdfA) is { } conformance)
            {
                properties.Add(new XmpProperty("pdfaid", PdfAIdNamespace, "conformance", conformance));
            }
        }

        if (pdfUA == PdfUAConformance.PdfUA1)
        {
            properties.Add(new XmpProperty("pdfuaid", PdfUAIdNamespace, "part", "1"));
        }
        else if (pdfUA == PdfUAConformance.PdfUA2)
        {
            // ISO 14289-2, 5: the part and the revision
            properties.Add(new XmpProperty("pdfuaid", PdfUAIdNamespace, "part", "2"));
            properties.Add(new XmpProperty("pdfuaid", PdfUAIdNamespace, "rev", "2024"));
        }

        // PDF/A-1, -2 and -3 only know the schemas of XMP 2004 and 2005: the PDF/UA identification is described by an extension schema
        var describePdfUA = pdfUA != PdfUAConformance.None && part is 1 or 2 or 3;

        // The other properties of the existing packet, such as the custom schemas of an invoice, are kept
        var replaced = new List<string>();
        if (pdfA != PdfAConformance.None)
        {
            replaced.Add(PdfAIdNamespace);
        }

        if (pdfUA != PdfUAConformance.None)
        {
            replaced.Add(PdfUAIdNamespace);
        }

        // PDF 2.0 deprecates the document information, and PDF/A-4 omits it: the title and the other values can be in the
        // packet only. They are kept, and copied to the information of the levels that have one, so that both agree
        var packet = XmpPacketWriter.Parse(document.TryGetXmpMetadata());
        if (part is 1 or 2 or 3 && packet is not null)
        {
            document.Information.AddMissingValues(XmpInformation.Read(packet));
        }

        document.SetXmpMetadata(XmpPacketWriter.Write(document.Information, properties, describePdfUA, packet, replaced, options.XmpPadding, keepMissingInformation: true));
    }

    /// <summary>Checks that the file the save writes can meet the levels: its version, and what an incremental update keeps of the original file.</summary>
    private static void CheckFile(PdfDocument document, PdfVersion? requestedVersion, bool incremental, List<string> errors)
    {
        var part = PdfALevel.GetPart(document.PdfAConformance);
        if (requestedVersion is { } requested)
        {
            if (part == 1 && requested != PdfVersion.Pdf14)
            {
                errors.Add($"PDF/A-1 is PDF 1.4: the requested version is {requested}");
            }
            else if (part is 2 or 3 && requested > PdfVersion.Pdf17)
            {
                errors.Add($"PDF/A-{part} is based on PDF 1.7: the requested version is {requested}");
            }
            else if ((part == 4 || document.PdfUAConformance == PdfUAConformance.PdfUA2) && requested != PdfVersion.Pdf20)
            {
                errors.Add($"{(part == 4 ? "PDF/A-4" : "PDF/UA-2")} is based on PDF 2.0: the requested version is {requested}");
            }
        }

        if (!incremental || document.Reader is not { } reader)
            return;

        // The header of PDF/A-1 to -3 is %PDF-1.n and the one of PDF/A-4 %PDF-2.n (ISO 19005-2, 6.1.2; ISO 19005-4, 6.1.2),
        // whatever the version of the catalog
        const string SaveInFull = ", which an incremental update keeps: save the document in full";
        if (part is 1 or 2 or 3 && reader.HeaderVersion.Major != 1)
        {
            errors.Add($"PDF/A-{part} needs a header of PDF 1: the header of the file is the one of PDF {reader.HeaderVersion}" + SaveInFull);
        }
        else if (part == 4 && reader.HeaderVersion.Major != 2)
        {
            errors.Add($"PDF/A-4 needs a header of PDF 2: the header of the file is the one of PDF {reader.HeaderVersion}" + SaveInFull);
        }

        // ISO 19005-1, 6.1.4
        if (part == 1 && reader.HasXrefStream)
        {
            errors.Add("PDF/A-1 does not allow cross-reference streams: the file has one" + SaveInFull);
        }
    }

    /// <summary>Gets a value indicating whether the XMP metadata has a title after the save: the one of the information, or the one it has when the information has none.</summary>
    private static bool HasTitle(PdfDocument document)
    {
        if (document.Information.Title is { } title)
            return title.Length > 0;

        return !document.Information.IsRemoved(PdfNames.Title)
            && XmpPacketWriter.Parse(document.TryGetXmpMetadata()) is { } packet
            && XmpInformation.Read(packet).Title is not null;
    }

    /// <summary>
    /// Checks what PDF/A-1 (ISO 19005-1, based on PDF 1.4) forbids in the resources of the pages, of the forms and of
    /// the annotation appearances: transparency (6.4), optional content (6.1.13), 16-bit images and ICC profiles of
    /// version 4 (6.2.3).
    /// </summary>
    private static void CheckPdfA1(PdfDocument document, List<string> errors) => CheckPdfA1(document, errors, groups: null);

    /// <summary>Checks what PDF/A-1 forbids, and counts the uses of transparency.</summary>
    /// <param name="document">The document.</param>
    /// <param name="errors">The list the errors are added to.</param>
    /// <param name="groups">
    /// The list the dictionaries of the pages, forms and appearances that are transparency groups are added to, instead
    /// of an error, or <see langword="null"/>.
    /// </param>
    /// <returns>The number of uses of transparency other than the transparency groups.</returns>
    private static int CheckPdfA1(PdfDocument document, List<string> errors, List<PdfDictionary>? groups)
    {
        var transparency = 0;
        void Transparency(string error)
        {
            errors.Add(error);
            transparency++;
        }

        if (document.Catalog.ContainsKey(OCPropertiesName))
        {
            errors.Add("PDF/A-1 does not allow optional content (OCProperties)");
        }

        var visitedColorSpaces = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        void CheckColorSpace(PdfObject? value, int depth)
        {
            if (value is null || depth > 8 || PdfReference.ResolveIfReference(value) is not PdfArray { Count: > 1 } array || !visitedColorSpaces.Add(array))
                return;

            switch (array.GetResolved(0) is PdfName family ? family.Value : null)
            {
                case "ICCBased" when array.GetResolved(1) is PdfStream profile:
                    var data = profile.GetDecodedData();
                    if (data.Length >= 12 && data[8] >= 3)
                    {
                        errors.Add($"PDF/A-1 needs ICC profiles of version 2 (PDF 1.4): a profile is of version {data[8]}");
                    }

                    break;
                case "Indexed" or "Pattern":
                    CheckColorSpace(array[1], depth + 1);
                    break;
                case "Separation" or "DeviceN" when array.Count > 2:
                    CheckColorSpace(array[2], depth + 1);
                    break;
            }
        }

        void CheckGroup(PdfDictionary dictionary, string what)
        {
            if (dictionary.Get<PdfDictionary>(PdfNames.Group) is { } group && group.GetName(PdfNames.S)?.Value == "Transparency")
            {
                if (groups is null)
                {
                    errors.Add($"PDF/A-1 does not allow transparency: {what} is a transparency group");
                }
                else if (!groups.Contains(dictionary, ReferenceEqualityComparer.Instance))
                {
                    groups.Add(dictionary);
                }
            }
        }

        foreach (var page in document.Pages)
        {
            CheckGroup(page.Dictionary, "a page");
            foreach (var annotation in page.Annotations)
            {
                if (annotation.Dictionary.Get<PdfNumber>(StrokeAlphaName) is { } alpha && alpha.DoubleValue != 1)
                {
                    Transparency("PDF/A-1 does not allow transparency: an annotation has a constant alpha other than 1 (CA)");
                }
            }
        }

        ForEachResources(document, resources =>
        {
            if (resources.Get<PdfDictionary>(PdfNames.ExtGState) is { } states)
            {
                foreach (var (_, value) in states)
                {
                    if (PdfReference.ResolveIfReference(value) is not PdfDictionary state)
                        continue;

                    if (state.GetResolved(PdfNames.SMask) is { } mask && mask is not PdfName { Value: "None" })
                    {
                        Transparency("PDF/A-1 does not allow transparency: a graphics state has a soft mask (SMask)");
                    }

                    foreach (var key in new[] { StrokeAlphaName, CaName })
                    {
                        if (state.Get<PdfNumber>(key) is { } alpha && alpha.DoubleValue != 1)
                        {
                            Transparency($"PDF/A-1 does not allow transparency: a graphics state has a constant alpha other than 1 ({key.Value})");
                        }
                    }

                    var blendMode = state.GetResolved(BMName) switch
                    {
                        PdfName name => name.Value,
                        PdfArray { Count: > 0 } modes => (modes.GetResolved(0) as PdfName)?.Value,
                        _ => null,
                    };
                    if (blendMode is not null and not ("Normal" or "Compatible"))
                    {
                        Transparency($"PDF/A-1 does not allow transparency: a graphics state has the blend mode {blendMode}");
                    }

                }
            }

            if (resources.Get<PdfDictionary>(PdfNames.ColorSpace) is { } colorSpaces)
            {
                foreach (var (_, value) in colorSpaces)
                {
                    CheckColorSpace(value, depth: 0);
                }
            }

            if (resources.Get<PdfDictionary>(PdfNames.XObject) is { } xobjects)
            {
                foreach (var (_, value) in xobjects)
                {
                    if (PdfReference.ResolveIfReference(value) is not PdfStream xobject)
                        continue;

                    var dictionary = xobject.Dictionary;
                    if (dictionary.GetName(PdfNames.Subtype) == PdfNames.Form)
                    {
                        CheckGroup(dictionary, "a form");

                        // ISO 19005-1, 6.4: no XObject has a soft mask
                        if (dictionary.ContainsKey(PdfNames.SMask))
                        {
                            Transparency("PDF/A-1 does not allow transparency: a form has a soft mask (SMask)");
                        }

                        continue;
                    }

                    if (dictionary.ContainsKey(PdfNames.SMask))
                    {
                        Transparency("PDF/A-1 does not allow transparency: an image has a soft mask (SMask), such as an alpha channel");
                    }

                    if (dictionary.GetInteger(PdfNames.BitsPerComponent, 8) > 8)
                    {
                        errors.Add("PDF/A-1 does not allow images of more than 8 bits per component");
                    }

                    CheckColorSpace(dictionary[PdfNames.ColorSpace], depth: 0);
                }
            }
        });

        foreach (var annotation in document.Pages.SelectMany(page => page.Annotations))
        {
            foreach (var appearance in GetAppearanceStreams(annotation))
            {
                CheckGroup(appearance.Dictionary, "an annotation appearance");
            }
        }

        return transparency;
    }

    /// <summary>
    /// Checks the structure and the navigation of PDF/UA-2 (ISO 14289-2): one <c>Document</c> element at the top of the
    /// structure tree (8.2.5.2), no <c>H</c> (8.2.5.12) or <c>Note</c> (8.2.5.14) element, and structure destinations
    /// for the destinations in the document (8.8).
    /// </summary>
    private static void CheckPdfUA2(PdfDocument document, List<string> errors)
    {
        var tree = document.StructureTree;
        if (!tree.Exists)
            return;

        var roleMap = tree.RoleMap;
        string GetStandardType(string type)
        {
            for (var i = 0; i < 16 && roleMap.TryGetValue(type, out var mapped); i++)
            {
                type = mapped;
            }

            return type;
        }

        var top = tree.Elements;
        if (top.Count != 1 || GetStandardType(top[0].Type) != "Document")
        {
            errors.Add("PDF/UA-2 needs a single Document element at the top of the structure tree (ISO 14289-2, 8.2.5.2)");
        }

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Visit(IReadOnlyList<PdfStructureElement> elements, int depth)
        {
            if (depth > 64)
                return;

            foreach (var element in elements)
            {
                if (!visited.Add(element.Dictionary))
                    continue;

                switch (GetStandardType(element.Type))
                {
                    case "H":
                        errors.Add("PDF/UA-2 does not allow the H structure type: use H1 to H6 (ISO 14289-2, 8.2.5.12)");
                        break;
                    case "Note":
                        errors.Add("PDF/UA-2 does not allow the Note structure type: use FENote (ISO 14289-2, 8.2.5.14)");
                        break;
                }

                Visit(element.Children, depth + 1);
            }
        }

        Visit(top, depth: 0);

        void VisitOutline(IEnumerable<PdfOutlineItem> items, int depth)
        {
            if (depth > 64)
                return;

            foreach (var item in items)
            {
                if (item.Destination is { StructureElement: null })
                {
                    errors.Add($"PDF/UA-2 needs structure destinations: the outline item '{item.Title}' goes to a page (use PdfDestination.WithStructureElement, ISO 14289-2, 8.8)");
                }

                VisitOutline(item.Children, depth + 1);
            }
        }

        VisitOutline(document.Outlines, depth: 0);
        foreach (var page in document.Pages)
        {
            foreach (var annotation in page.Annotations)
            {
                if (annotation is PdfLinkAnnotation { Destination.StructureElement: null })
                {
                    errors.Add("PDF/UA-2 needs structure destinations: a link goes to a page (use PdfDestination.WithStructureElement, ISO 14289-2, 8.8)");
                }
            }
        }

        // ISO 14289-2, 8.14.1 and 8.9.2.4.10: the files of the document have a description, the attached files a relationship
        foreach (var file in document.EmbeddedFiles)
        {
            if (file.Description is null)
            {
                errors.Add($"PDF/UA-2 needs the description of the embedded file '{file.FileName}' (PdfEmbeddedFileOptions.Description)");
            }
        }

        foreach (var annotation in document.Pages.SelectMany(page => page.Annotations).OfType<PdfFileAttachmentAnnotation>())
        {
            if (annotation.File is { } file && file.Dictionary.GetName(PdfEmbeddedFile.AFRelationshipName) is null)
            {
                errors.Add($"PDF/UA-2 needs the AFRelationship entry of the file '{file.FileName}' of a file attachment annotation");
            }
        }
    }

    /// <summary>
    /// Checks the embedded files (ISO 19005-1, 6.1.11; ISO 19005-2, 6.8; ISO 19005-3, 6.8; ISO 19005-4, 6.9): PDF/A-1
    /// has none, PDF/A-2 and PDF/A-4 embed PDF/A documents only, PDF/A-3, PDF/A-4e and PDF/A-4f any file whose file
    /// specification has a name, a MIME type and a relationship, and PDF/A-4f has at least one.
    /// </summary>
    private static void CheckEmbeddedFiles(PdfDocument document, List<string> errors)
    {
        var pdfA = document.PdfAConformance;
        var part = PdfALevel.GetPart(pdfA);
        if (part == 0)
            return;

        var files = GetEmbeddedFiles(document, GetReachableObjects(document));
        if (part == 1)
        {
            if (files.Count > 0 || document.EmbeddedFiles.Count > 0)
            {
                errors.Add("PDF/A-1 does not allow embedded files (ISO 19005-1, 6.1.11)");
            }

            return;
        }

        if (pdfA == PdfAConformance.PdfA4F && document.EmbeddedFiles.Count == 0)
        {
            errors.Add("PDF/A-4f needs at least one embedded file in PdfDocument.EmbeddedFiles (ISO 19005-4, 6.9)");
        }

        foreach (var file in files)
        {
            var name = file.FileName;
            if (file.Dictionary.GetText(PdfNames.F) is null || file.Dictionary.GetText(PdfEmbeddedFile.UFName) is null)
            {
                errors.Add($"The file specification of the embedded file '{name}' needs the F and UF entries");
            }

            if (GetEmbeddableParts(pdfA) is { } parts)
            {
                // ISO 19005-2, 6.8 and ISO 19005-4, 6.9: the embedded files are PDF/A documents
                var embeddedPart = GetPdfAPart(document, file);
                if (embeddedPart is null || !parts.Contains(embeddedPart.Value))
                {
                    errors.Add($"The embedded file '{name}' is not a PDF/A-{string.Join(", PDF/A-", parts)} document: {pdfA} embeds PDF/A documents only");
                }
            }

            if (part is 3 or 4)
            {
                if (file.MimeType is null)
                {
                    errors.Add($"The embedded file '{name}' needs a MIME type (the Subtype of its stream)");
                }

                if (file.Dictionary.GetName(PdfEmbeddedFile.AFRelationshipName) is null)
                {
                    errors.Add($"The file specification of the embedded file '{name}' needs the AFRelationship entry");
                }
            }
        }
    }

    /// <summary>
    /// Gets the parts of ISO 19005 the embedded files of a level conform to when the level embeds PDF/A documents only
    /// (PDF/A-2 and PDF/A-4), or <see langword="null"/> when it embeds any file (PDF/A-3, PDF/A-4e and PDF/A-4f) or none
    /// (PDF/A-1).
    /// </summary>
    private static int[]? GetEmbeddableParts(PdfAConformance conformance) => conformance switch
    {
        PdfAConformance.PdfA2B or PdfAConformance.PdfA2U or PdfAConformance.PdfA2A => [1, 2],
        PdfAConformance.PdfA4 => [1, 2, 4],
        _ => null,
    };

    /// <summary>
    /// Gets the files a save writes: those of the name tree of the document and of the file attachment annotations of its
    /// pages, then those only another object refers to, such as the files associated with a page (ISO 32000-2, 14.13).
    /// </summary>
    private static List<PdfEmbeddedFile> GetEmbeddedFiles(PdfDocument document, List<(PdfDictionary Dictionary, PdfReference? Reference)> reachable)
    {
        var result = GetDocumentAndAnnotationFiles(document);
        var visited = new HashSet<PdfDictionary>(result.Select(file => file.Dictionary), ReferenceEqualityComparer.Instance);
        foreach (var (dictionary, reference) in reachable)
        {
            if (dictionary.Get<PdfDictionary>(PdfEmbeddedFile.EFName) is null)
                continue;

            var file = new PdfEmbeddedFile(document, dictionary, reference, key: null);
            if (file.Stream is not null && visited.Add(dictionary))
            {
                result.Add(file);
            }
        }

        return result;
    }

    /// <summary>Gets the dictionaries the catalog leads to, those of the streams included, with the reference to them when they are indirect objects.</summary>
    /// <param name="document">The document.</param>
    /// <param name="streams">The list the streams are added to, or <see langword="null"/>.</param>
    private static List<(PdfDictionary Dictionary, PdfReference? Reference)> GetReachableObjects(PdfDocument document, List<PdfStream>? streams = null)
    {
        var result = new List<(PdfDictionary Dictionary, PdfReference? Reference)>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject Value, PdfReference? Reference)>();
        stack.Push((document.Catalog, null));
        while (stack.TryPop(out var item))
        {
            var (value, reference) = item;
            if (value is PdfReference target)
            {
                try
                {
                    value = PdfReference.ResolveIfReference(target);
                    reference = target;
                }
                catch (PdfException)
                {
                    // The save reports the objects that cannot be read
                    continue;
                }
            }

            if (value is not (PdfDictionary or PdfArray or PdfStream) || !visited.Add(value))
                continue;

            switch (value)
            {
                case PdfArray array:
                    foreach (var child in array)
                    {
                        stack.Push((child, null));
                    }

                    break;
                case PdfStream stream:
                    streams?.Add(stream);
                    stack.Push((stream.Dictionary, null));
                    break;
                case PdfDictionary dictionary:
                    result.Add((dictionary, reference));
                    foreach (var (_, child) in dictionary)
                    {
                        stack.Push((child, null));
                    }

                    break;
            }
        }

        return result;
    }

    /// <summary>Gets the files of the name tree of the document and of the file attachment annotations of its pages.</summary>
    private static List<PdfEmbeddedFile> GetDocumentAndAnnotationFiles(PdfDocument document)
    {
        var result = document.EmbeddedFiles.Where(file => file.Stream is not null).ToList();
        var visited = new HashSet<PdfDictionary>(result.Select(file => file.Dictionary), ReferenceEqualityComparer.Instance);
        foreach (var page in document.Pages)
        {
            foreach (var annotation in page.Annotations)
            {
                if (annotation is PdfFileAttachmentAnnotation { File: { } file } && file.Stream is not null && visited.Add(file.Dictionary))
                {
                    result.Add(file);
                }
            }
        }

        return result;
    }

    /// <summary>Gets the part of ISO 19005 an embedded file claims, or <see langword="null"/> when it is not a PDF/A document.</summary>
    private static int? GetPdfAPart(PdfDocument document, PdfEmbeddedFile file)
    {
        // The embedded file is as untrusted as the document: it is read with the same limits
        var options = document.Reader?.Options ?? PdfReadOptions.Default;
        try
        {
            var embedded = PdfDocument.Open(file.GetData(), new PdfReadOptions { MaxDecodedStreamLength = options.MaxDecodedStreamLength, MaxNestingDepth = options.MaxNestingDepth });
            return embedded.GetXmpMetadata() is { } metadata ? XmpIdentification.ReadPdfAPart(metadata) : null;
        }
        catch (PdfException)
        {
            return null;
        }
    }

    /// <summary>
    /// The output intent of PDF/A (ISO 19005-1, 6.2.2; ISO 19005-2, 6.2.3), which gives the meaning of the device color
    /// spaces. The existing output intents, such as the one of PDF/X, are kept: as every output intent of the document
    /// has the same profile, the PDF/A output intent shares theirs. A document without one gets the sRGB profile, of
    /// version 2 for PDF/A-1, whose PDF 1.4 does not know the later versions.
    /// </summary>
    private static void AddOutputIntent(PdfDocument document, int part)
    {
        var intents = document.Catalog.Get<PdfArray>(OutputIntentsName);
        if (intents is not null && intents.Any(intent => PdfReference.ResolveIfReference(intent) is PdfDictionary dictionary && IsPdfAOutputIntent(dictionary)))
            return;

        var intent = new PdfDictionary
        {
            [PdfNames.Type] = OutputIntentName,
            [PdfNames.S] = PdfAOutputIntentName,
        };
        if (FindOutputProfile(document) is { } existing)
        {
            foreach (var key in new[] { OutputConditionIdentifierName, OutputConditionName, RegistryNameName, InfoName })
            {
                if (existing.Intent.GetResolved(key) is PdfString value)
                {
                    intent[key] = value;
                }
            }

            intent[OutputConditionIdentifierName] ??= PdfString.FromText("Custom");
            intent[DestOutputProfileName] = existing.Value;
        }
        else
        {
            var profile = new PdfStream(new PdfDictionary { [PdfNames.N] = PdfInteger.Get(3) });
            profile.SetData(part == 1 ? SrgbV2Profile.Data : IccProfile.Srgb.Data.Span);
            intent[OutputConditionIdentifierName] = PdfString.FromText("sRGB IEC61966-2.1");
            intent[InfoName] = PdfString.FromText("sRGB IEC61966-2.1");
            intent[DestOutputProfileName] = document.Objects.Add(profile);
        }

        var reference = document.Objects.Add(intent);
        if (intents is null)
        {
            document.Catalog[OutputIntentsName] = new PdfArray(reference);
        }
        else
        {
            intents.Add(reference);
        }
    }

    /// <summary>
    /// The annotations of PDF/A are printed and visible (ISO 19005-2, 6.3.2): the Print flag is set, the Hidden, Invisible,
    /// NoView and ToggleNoView flags are cleared. The annotations that this would show on the page are refused before
    /// (<see cref="IsHidden"/>).
    /// </summary>
    private static void SetAnnotationFlags(PdfDocument document)
    {
        const PdfAnnotationFlags Forbidden = PdfAnnotationFlags.Invisible | PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView | PdfAnnotationFlags.ToggleNoView;
        foreach (var page in document.Pages)
        {
            foreach (var annotation in page.Annotations)
            {
                var flags = (int)annotation.Dictionary.GetInteger(PdfNames.F, 0);
                var expected = (flags | (int)PdfAnnotationFlags.Print) & ~(int)Forbidden;
                if (flags != expected)
                {
                    annotation.Dictionary[PdfNames.F] = PdfInteger.Get(expected);
                }
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether an annotation is not shown because of its flags (ISO 32000-2, 12.5.3), which PDF/A
    /// does not allow: without them, it would appear on the page. The Invisible flag hides the annotations of an unknown
    /// type only. A pop-up is a window of the viewer, not a part of the page, unless it has an appearance.
    /// </summary>
    private static bool IsHidden(PdfDictionary annotation)
    {
        var flags = (PdfAnnotationFlags)(int)annotation.GetInteger(PdfNames.F, 0);
        return (flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != PdfAnnotationFlags.None
            && (annotation.GetName(PdfNames.Subtype)?.Value != "Popup" || annotation.ContainsKey(AppearanceName));
    }

    /// <summary>Gets the names of the fonts the pages, forms, patterns and annotation appearances use without embedding them.</summary>
    private static List<string> GetFontsNotEmbedded(PdfDocument document)
    {
        var result = new List<string>();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Check(PdfObject? value)
        {
            if (Resolve(value) is PdfDictionary font && visited.Add(font) && !IsEmbedded(font))
            {
                var name = font.GetName(PdfNames.BaseFont)?.Value ?? "(unnamed)";
                if (!result.Contains(name, StringComparer.Ordinal))
                {
                    result.Add(name);
                }
            }
        }

        ForEachResources(document, resources =>
        {
            if (resources.GetResolved(PdfNames.Font) is not PdfDictionary fonts)
                return;

            foreach (var (_, value) in fonts)
            {
                Check(value);
            }
        });

        // The fonts of the form that a viewer renders the fields with: the default resources of the form are not the
        // resources of a content stream
        foreach (var font in GetFormFonts(document))
        {
            Check(font);
        }

        return result;
    }

    /// <summary>Runs an action on each resource dictionary of the pages, forms, patterns, soft masks, Type 3 fonts and annotation appearances, once.</summary>
    /// <param name="document">The document.</param>
    /// <param name="action">The action.</param>
    /// <param name="includeSoftMasks">Whether the groups of the soft masks of the graphics states are visited.</param>
    internal static void ForEachResources(PdfDocument document, Action<PdfDictionary> action, bool includeSoftMasks = true)
    {
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void VisitResources(PdfDictionary? resources, int depth)
        {
            if (resources is null || depth > 32 || !visited.Add(resources))
                return;

            action(resources);
            if (resources.GetResolved(PdfNames.Font) is PdfDictionary fonts)
            {
                foreach (var (_, value) in fonts)
                {
                    // The glyphs of a Type 3 font have resources of their own
                    if (PdfReference.ResolveIfReference(value) is PdfDictionary type3 && type3.GetName(PdfNames.Subtype) == PdfNames.Type3)
                    {
                        VisitResources(type3.GetResolved(PdfNames.Resources) as PdfDictionary, depth + 1);
                    }
                }
            }

            foreach (var key in new[] { PdfNames.XObject, PdfNames.Pattern })
            {
                if (resources.GetResolved(key) is PdfDictionary items)
                {
                    foreach (var (_, value) in items)
                    {
                        var dictionary = PdfReference.ResolveIfReference(value) switch
                        {
                            PdfStream stream => stream.Dictionary,
                            PdfDictionary d => d,
                            _ => null,
                        };
                        VisitResources(dictionary?.GetResolved(PdfNames.Resources) as PdfDictionary, depth + 1);
                    }
                }
            }

            if (includeSoftMasks && resources.GetResolved(PdfNames.ExtGState) is PdfDictionary states)
            {
                foreach (var (_, value) in states)
                {
                    VisitResources(GetSoftMaskGroup(value)?.Dictionary.GetResolved(PdfNames.Resources) as PdfDictionary, depth + 1);
                }
            }
        }

        foreach (var page in document.Pages)
        {
            // The resources of the page, or those it inherits from the page tree
            VisitResources(page.Resources, depth: 0);
            foreach (var annotation in page.Annotations)
            {
                foreach (var state in GetAppearanceStreams(annotation))
                {
                    VisitResources(state.Dictionary.GetResolved(PdfNames.Resources) as PdfDictionary, depth: 1);
                }
            }
        }
    }

    /// <summary>Gets the form of the soft mask of a graphics state (11.6.5.2), or <see langword="null"/> when it has none.</summary>
    private static PdfStream? GetSoftMaskGroup(PdfObject? graphicsState)
        => ((Resolve(graphicsState) as PdfDictionary)?.GetResolved(PdfNames.SMask) as PdfDictionary)?.GetResolved(SoftMaskGroupName) as PdfStream;

    /// <summary>Gets the appearance streams of an annotation (12.5.5): the normal, rollover and down appearances, and their states.</summary>
    private static List<PdfStream> GetAppearanceStreams(PdfAnnotation annotation)
    {
        if (annotation.Dictionary.GetResolved(AppearanceName) is not PdfDictionary appearances)
            return [];

        var result = new List<PdfStream>();
        foreach (var (_, value) in appearances)
        {
            switch (PdfReference.ResolveIfReference(value))
            {
                case PdfStream stream:
                    result.Add(stream);
                    break;
                case PdfDictionary states:
                    result.AddRange(states.Select(entry => PdfReference.ResolveIfReference(entry.Value)).OfType<PdfStream>());
                    break;
            }
        }

        return result;
    }

    /// <summary>Gets a value indicating whether the version of the catalog (<c>/Version</c>) is PDF 2.0, the version of PDF/A-4 and PDF/UA-2.</summary>
    private static bool HasPdf20CatalogVersion(PdfDocument document)
        => document.Catalog.GetResolved(PdfNames.Version) is PdfName name && PdfVersion.TryParse(name.Value, out var version) && version == PdfVersion.Pdf20;

    private static bool IsEmbedded(PdfDictionary font)
    {
        if (font.GetName(PdfNames.Subtype) == PdfNames.Type3)
            return true;

        if (font.GetName(PdfNames.Subtype) == PdfNames.Type0)
        {
            if (font.GetResolved(PdfNames.DescendantFonts) is not PdfArray { Count: > 0 } descendants || descendants.GetResolved(0) is not PdfDictionary descendant)
                return false;

            font = descendant;
        }

        return font.GetResolved(PdfNames.FontDescriptor) is PdfDictionary descriptor
            && (descriptor.ContainsKey(PdfNames.FontFile) || descriptor.ContainsKey(PdfNames.FontFile2) || descriptor.ContainsKey(PdfNames.FontFile3));
    }
}
